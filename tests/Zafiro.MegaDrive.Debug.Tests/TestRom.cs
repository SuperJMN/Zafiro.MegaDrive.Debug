using System.Text;

namespace Zafiro.MegaDrive.Debug.Tests;

internal static class TestRom
{
    public const uint CodeStart = 0x0000_0200;
    public const uint CounterAddr = 0x00FF_0000;
    public const uint LoopAddr = 0x0000_0500;
    public const uint SubAddr = 0x0000_0600;
    public const uint RteAddr = 0x0000_0700;

    /// <summary>
    /// Builds a minimal synthetic Mega Drive ROM that initializes VDP display + CRAM color,
    /// writes a PSG tone and YM2612 registers, calls a subroutine at SubAddr, and loops
    /// incrementing a byte at 0xFF0000 while enabling a tiny Z80 program that writes to Z80 RAM + YM2612.
    /// </summary>
    public static byte[] DisplayAndSound(string region = "U")
    {
        var rom = new byte[0x4000];
        // Vector table: SP = 0x00FF_FE00, PC = 0x0000_0200
        PutLong(rom, 0x0000, 0x00FF_FE00);
        PutLong(rom, 0x0004, CodeStart);
        // Default interrupt vectors -> RTE at RteAddr
        for (int v = 2; v < 64; v++) PutLong(rom, v * 4, RteAddr);
        PutWord(rom, (int)RteAddr, 0x4E73); // RTE

        // Header at 0x0100
        PutAscii(rom, 0x0100, "SEGA MEGA DRIVE ");
        PutAscii(rom, 0x0120, "ZAFIRO SYNTHETIC TEST ROM");
        PutAscii(rom, 0x0150, "ZAFIRO SYNTHETIC TEST ROM");
        PutAscii(rom, 0x0180, "GM 00000001-00");
        PutLong(rom, 0x01A0, 0x0000_0000);
        PutLong(rom, 0x01A4, (uint)(rom.Length - 1));
        PutAscii(rom, 0x01F0, region);

        int pc = (int)CodeStart;
        // Request Z80 bus + release Z80 reset: MOVE.W #$0100, $A11100; MOVE.W #$0100, $A11200
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x0100, 0x00A1_1100);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x0100, 0x00A1_1200);

        // Configure VDP: Reg 1 = $44 (display on, MD mode), Reg 7 = $01 (backdrop color 1), Reg 15 = $02 (autoinc 2)
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x8144, 0x00C0_0004);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x8701, 0x00C0_0004);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x8F02, 0x00C0_0004);
        // CRAM write at color 1 (address 2): control long 0xC002_0000, data 0x00E0 (bright green)
        pc = EmitMoveLongImmAbsLong(rom, pc, 0xC002_0000, 0x00C0_0004);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x00E0, 0x00C0_0000);

        // PSG tone 0: latch period 0x080 -> 0x80, data 0x08; volume 0 (full) -> 0x90
        pc = EmitMoveByteImmAbsLong(rom, pc, 0x80, 0x00C0_0011);
        pc = EmitMoveByteImmAbsLong(rom, pc, 0x08, 0x00C0_0011);
        pc = EmitMoveByteImmAbsLong(rom, pc, 0x90, 0x00C0_0011);

        // YM2612 channel 1 basic FM tone on port 0 ($A04000 addr / $A04001 data)
        pc = EmitYmWrite(rom, pc, 0x22, 0x00); // LFO off
        pc = EmitYmWrite(rom, pc, 0xB0, 0x07); // Algo 7 (all 4 operators carriers)
        pc = EmitYmWrite(rom, pc, 0xB4, 0xC0); // L+R panning
        pc = EmitYmWrite(rom, pc, 0x40, 0x00); // TL op 1 = max volume
        pc = EmitYmWrite(rom, pc, 0x50, 0x1F); // AR op 1 = fast attack
        pc = EmitYmWrite(rom, pc, 0x80, 0x0F); // SL/RR op 1
        pc = EmitYmWrite(rom, pc, 0xA4, 0x22); // Block 4, Fnum high
        pc = EmitYmWrite(rom, pc, 0xA0, 0x69); // Fnum low
        pc = EmitYmWrite(rom, pc, 0x28, 0xF0); // Key-on all ops channel 1

        // Load tiny Z80 program at $A00000:
        //   0000: 3E 42       LD A, $42
        //   0002: 32 00 01    LD ($0100), A
        //   0005: 3E 2A       LD A, $2A       ; YM2612 DAC reg
        //   0007: 32 00 40    LD ($4000), A
        //   000A: 3E 80       LD A, $80
        //   000C: 32 01 40    LD ($4001), A
        //   000F: 18 FE       JR $000F
        byte[] z80 = [0x3E, 0x42, 0x32, 0x00, 0x01, 0x3E, 0x2A, 0x32, 0x00, 0x40, 0x3E, 0x80, 0x32, 0x01, 0x40, 0x18, 0xFE];
        // Wait a few NOPs so delayed Z80 bus grant completes before writing Z80 RAM.
        for (int n = 0; n < 8; n++) pc = EmitWord(rom, pc, 0x4E71);
        for (int i = 0; i < z80.Length; i++)
            pc = EmitMoveByteImmAbsLong(rom, pc, z80[i], 0x00A0_0000u + (uint)i);

        // Pulse Z80 reset low then high, and release Z80 bus so Z80 runs.
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x0000, 0x00A1_1200);
        pc = EmitWord(rom, pc, 0x4E71);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x0100, 0x00A1_1200);
        pc = EmitMoveWordImmAbsLong(rom, pc, 0x0000, 0x00A1_1100);

        // Jump to LoopAddr (0x0280) — ensure pc <= LoopAddr.
        if (pc > (int)LoopAddr - 6) throw new InvalidOperationException($"Init code overflowed LoopAddr: 0x{pc:X}");
        pc = EmitWord(rom, pc, 0x4EF9); // JMP abs.l
        pc = EmitLong(rom, pc, LoopAddr);

        // Main loop at LoopAddr:
        //   JSR SubAddr
        //   ADDQ.B #1, ($00FF0000).L
        //   BRA.S LoopAddr
        int lp = (int)LoopAddr;
        lp = EmitWord(rom, lp, 0x4EB9); // JSR abs.l
        lp = EmitLong(rom, lp, SubAddr);
        lp = EmitWord(rom, lp, 0x5239); // ADDQ.B #1, abs.l
        lp = EmitLong(rom, lp, CounterAddr);
        int disp = (int)LoopAddr - (lp + 2);
        lp = EmitWord(rom, lp, (ushort)(0x6000 | (disp & 0xFF))); // BRA.S LoopAddr

        // Subroutine at SubAddr:
        //   ADDQ.L #1, D0
        //   RTS
        int sp = (int)SubAddr;
        sp = EmitWord(rom, sp, 0x5280); // ADDQ.L #1, D0
        EmitWord(rom, sp, 0x4E75);      // RTS

        return rom;
    }

    private static int EmitYmWrite(byte[] rom, int pc, byte reg, byte val)
    {
        pc = EmitMoveByteImmAbsLong(rom, pc, reg, 0x00A0_4000);
        return EmitMoveByteImmAbsLong(rom, pc, val, 0x00A0_4001);
    }

    private static int EmitMoveByteImmAbsLong(byte[] rom, int pc, byte imm, uint addr)
    {
        pc = EmitWord(rom, pc, 0x13FC); // MOVE.B #imm, abs.l
        pc = EmitWord(rom, pc, imm);
        return EmitLong(rom, pc, addr);
    }

    private static int EmitMoveWordImmAbsLong(byte[] rom, int pc, ushort imm, uint addr)
    {
        pc = EmitWord(rom, pc, 0x33FC); // MOVE.W #imm, abs.l
        pc = EmitWord(rom, pc, imm);
        return EmitLong(rom, pc, addr);
    }

    private static int EmitMoveLongImmAbsLong(byte[] rom, int pc, uint imm, uint addr)
    {
        pc = EmitWord(rom, pc, 0x23FC); // MOVE.L #imm, abs.l
        pc = EmitLong(rom, pc, imm);
        return EmitLong(rom, pc, addr);
    }

    private static int EmitWord(byte[] rom, int pc, ushort value)
    {
        PutWord(rom, pc, value);
        return pc + 2;
    }

    private static int EmitLong(byte[] rom, int pc, uint value)
    {
        PutLong(rom, pc, value);
        return pc + 4;
    }

    private static void PutWord(byte[] rom, int offset, ushort value)
    {
        rom[offset] = (byte)(value >> 8);
        rom[offset + 1] = (byte)value;
    }

    private static void PutLong(byte[] rom, int offset, uint value)
    {
        rom[offset] = (byte)(value >> 24);
        rom[offset + 1] = (byte)(value >> 16);
        rom[offset + 2] = (byte)(value >> 8);
        rom[offset + 3] = (byte)value;
    }

    private static void PutAscii(byte[] rom, int offset, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        Array.Copy(bytes, 0, rom, offset, bytes.Length);
    }
}
