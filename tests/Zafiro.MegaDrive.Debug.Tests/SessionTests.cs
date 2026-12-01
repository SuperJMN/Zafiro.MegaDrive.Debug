using Zafiro.MegaDrive.Debug.Core;
using Zafiro.MegaDrive.Debug.Emulator;

namespace Zafiro.MegaDrive.Debug.Tests;

public sealed class SessionTests
{
    private static MegaDriveDebugSession Loaded(string region = "U", string standard = "auto")
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(region), standard);
        return session;
    }

    [Fact]
    public void Loads_rom_header_detects_standard_and_runs_frames()
    {
        var ntsc = Loaded("U");
        var state = ntsc.GetState();
        Assert.True(state.Loaded);
        Assert.Equal("ntsc", state.Standard);
        Assert.Contains("ZAFIRO SYNTHETIC TEST ROM", state.Title);
        Assert.Equal(TestRom.CodeStart, state.Cpu!.PC);

        var res = ntsc.RunFrame(2);
        Assert.Equal("frames_completed", res.Reason);
        Assert.Equal(2, res.FramesExecuted);
        Assert.True(ntsc.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0] > 0);

        var pal = Loaded("E");
        Assert.Equal("pal", pal.GetState().Standard);
    }

    [Fact]
    public void Deinterleaves_smd_format_roms_with_512_byte_header()
    {
        var raw = TestRom.DisplayAndSound("U");
        // Interleave into a standard 512-byte SMD-headed image (16 KiB blocks, odd bytes first, even bytes second).
        var smd = new byte[0x200 + raw.Length];
        smd[0] = (byte)(raw.Length / 0x4000);
        smd[1] = 0x03;
        smd[8] = 0xAA;
        smd[9] = 0xBB;
        smd[10] = 0x06;
        for (int block = 0; block < raw.Length; block += 0x4000)
        {
            for (int i = 0; i < 0x2000; i++)
            {
                smd[0x200 + block + i] = raw[block + (i * 2) + 1];
                smd[0x200 + block + 0x2000 + i] = raw[block + (i * 2)];
            }
        }

        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        var state = session.LoadRomBytes(smd, "auto");
        Assert.Contains("ZAFIRO SYNTHETIC TEST ROM", state.Title);
        Assert.Equal(TestRom.CodeStart, state.Cpu!.PC);
        session.RunFrame(1);
        Assert.True(session.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0] > 0);
    }

    [Fact]
    public void Breakpoints_step_over_step_out_and_conditions_work()
    {
        var session = Loaded();
        var bp = session.SetBreakpoint(TestRom.LoopAddr);
        var hit = session.Continue(maxInstructions: 5000);
        Assert.Equal("breakpoint", hit.Reason);
        Assert.Equal(bp.Id, hit.BreakpointId);
        Assert.Equal(TestRom.LoopAddr, hit.State.Cpu!.PC);

        // Step over JSR SubAddr should land on ADDQ.B (LoopAddr + 6) and increment D0 once.
        uint d0Before = hit.State.Cpu.D[0];
        var over = session.StepOver();
        Assert.Equal("condition", over.Reason);
        Assert.Equal(TestRom.LoopAddr + 6, over.State.Cpu!.PC);
        Assert.Equal(d0Before + 1, over.State.Cpu.D[0]);

        // Step into JSR SubAddr, then StepOut back to LoopAddr + 6.
        session.ClearBreakpoint(bp.Id);
        var subBp = session.SetBreakpoint(TestRom.SubAddr);
        var subHit = session.Continue(maxInstructions: 5000);
        Assert.Equal(TestRom.SubAddr, subHit.State.Cpu!.PC);
        var stepOut = session.StepOut();
        Assert.Equal("condition", stepOut.Reason);
        Assert.Equal(TestRom.LoopAddr + 6, stepOut.State.Cpu!.PC);

        // Conditional run: clear SubAddr breakpoint and wait until D0 == d0Before + 5
        session.ClearBreakpoint(subBp.Id);
        var target = d0Before + 5;
        var cond = session.RunUntilCondition($"D0 == {target}", maxInstructions: 50_000);
        Assert.Equal("condition", cond.Reason);
        Assert.Equal(target, cond.State.Cpu!.D[0]);
    }

    [Fact]
    public void Watchpoint_and_last_writer_track_wram_writes()
    {
        var session = Loaded();
        var wp = session.SetWatchpoint(TestRom.CounterAddr, 1, space: "m68k", access: "write");
        var res = session.Continue(maxInstructions: 50_000);
        Assert.Equal("watchpoint", res.Reason);
        Assert.Equal(wp.Id, res.WatchpointId);
        Assert.NotNull(res.Access);
        Assert.Equal(TestRom.CounterAddr, res.Access!.Address);
        Assert.Equal("m68k", res.Access.Source);

        var last = session.FindLastWriter(TestRom.CounterAddr, "m68k");
        Assert.NotNull(last);
        Assert.Equal(res.Access.Value, last!.Value);
    }

    [Fact]
    public void Snapshots_restore_exact_state_deterministically()
    {
        var session = Loaded();
        session.RunFrame(1);
        var snap = session.SaveState();
        var afterOne = session.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0];

        session.RunFrame(2);
        var afterThree = session.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0];
        var d0AfterThree = session.ReadRegisters().D[0];

        session.LoadState(snap);
        Assert.Equal(afterOne, session.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0]);

        session.RunFrame(2);
        Assert.Equal(afterThree, session.ReadMemory(TestRom.CounterAddr, 1, "m68k").Bytes[0]);
        Assert.Equal(d0AfterThree, session.ReadRegisters().D[0]);
    }

    [Fact]
    public void Disassembles_both_m68k_and_z80_and_resolves_symbols()
    {
        var session = Loaded();
        session.RunFrame(1);

        var m68k = session.Disassemble(TestRom.LoopAddr, 3, "m68k");
        Assert.Equal(3, m68k.Length);
        Assert.StartsWith("JSR", m68k[0].Mnemonic);
        Assert.StartsWith("ADDQ.B", m68k[1].Mnemonic);
        Assert.StartsWith("BRA.S", m68k[2].Mnemonic);

        var z80 = session.Disassemble(0x0000, 2, "z80");
        Assert.Equal(2, z80.Length);
        Assert.Equal("LD A, $42", z80[0].Mnemonic);
        Assert.Equal("LD ($0100), A", z80[1].Mnemonic);

        var symFile = Path.Combine(Path.GetTempPath(), $"md-sym-{Guid.NewGuid():N}.sym");
        try
        {
            File.WriteAllText(symFile, "; comment\nFF0000 Counter\nz80:0100 Z80Flag\n");
            var loaded = session.LoadSymbols(symFile);
            Assert.Equal(2, loaded.Length);
            Assert.Equal(TestRom.CounterAddr, session.ResolveSymbol("Counter").Address);
            Assert.Equal(0x42, session.ReadSymbol("Z80Flag").Bytes[0]);
        }
        finally
        {
            File.Delete(symFile);
        }
    }
}
