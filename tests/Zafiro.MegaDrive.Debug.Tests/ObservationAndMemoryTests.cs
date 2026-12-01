using Zafiro.MegaDrive.Debug.Core;
using Zafiro.MegaDrive.Debug.Emulator;

namespace Zafiro.MegaDrive.Debug.Tests;

public sealed class ObservationAndMemoryTests
{
    [Fact]
    public void Observe_execution_correlates_frames_memory_audio_and_screen_hashes()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");

        var observed = session.ObserveExecution(frames: 4, sampleEvery: 2, addresses: [TestRom.CounterAddr]);
        Assert.Equal("frames_completed", observed.Result.Reason);
        Assert.Equal(2, observed.Samples.Length);
        Assert.Equal(2, observed.Samples[0].Frame);
        Assert.Equal(4, observed.Samples[1].Frame);
        Assert.Single(observed.Samples[0].Memory);
        Assert.NotEmpty(observed.Samples[0].ScreenSha256);
    }

    [Fact]
    public void Memory_read_write_works_across_wram_z80ram_vram_cram_vsram_and_vdp()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");

        session.WriteMemory(0x0010, [0xAA, 0xBB], "wram");
        Assert.Equal("AABB", session.ReadMemory(0x0010, 2, "wram").Hex);
        Assert.Equal("AABB", session.ReadMemory(0xFF0010, 2, "m68k").Hex);

        session.WriteMemory(0x0200, [0x12, 0x34], "z80ram");
        Assert.Equal("1234", session.ReadMemory(0x0200, 2, "z80").Hex);

        session.WriteMemory(0x0020, [0xDE, 0xAD], "vram");
        Assert.Equal("DEAD", session.ReadMemory(0x0020, 2, "vram").Hex);

        session.WriteMemory(0x0004, [0x0E, 0xEE], "cram");
        Assert.Equal("0EEE", session.ReadMemory(0x0004, 2, "cram").Hex);

        session.WriteMemory(0x0000, [0x01, 0x23], "vsram");
        Assert.Equal("0123", session.ReadMemory(0x0000, 2, "vsram").Hex);

        session.WriteMemory(7, [0x05], "vdp");
        Assert.Equal(0x05, session.ReadVdpState().Registers[7]);
    }

    [Fact]
    public void Reset_clears_writer_history_and_restores_initial_pc()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");
        session.RunFrame(1);
        Assert.NotNull(session.FindLastWriter(TestRom.CounterAddr, "m68k"));

        var state = session.Reset();
        Assert.Equal(TestRom.CodeStart, state.Cpu!.PC);
        Assert.Equal(0, state.Frames);
        Assert.Null(session.FindLastWriter(TestRom.CounterAddr, "m68k"));
    }

    [Fact]
    public void Condition_parser_supports_m68k_z80_and_memory_expressions()
    {
        var c1 = Condition.Parse("D0 == 0x10");
        var c2 = Condition.Parse("Z80.PC != $0038");
        var c3 = Condition.Parse("[0xFF0000] >= 4");
        Assert.NotNull(c1.Describe());
        Assert.NotNull(c2.Describe());
        Assert.NotNull(c3.Describe());
        Assert.Throws<ArgumentException>(() => Condition.Parse("INVALID == 1"));
    }
}
