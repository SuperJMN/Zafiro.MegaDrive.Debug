using Zafiro.MegaDrive.Debug.Core;

namespace Zafiro.MegaDrive.Debug.Emulator;

internal static class Disassembler
{
    private static readonly string[] Cc = ["T", "F", "HI", "LS", "CC", "CS", "NE", "EQ", "VC", "VS", "PL", "MI", "GE", "LT", "GT", "LE"];
    private static readonly string[] Bcc = ["BRA", "BSR", "BHI", "BLS", "BCC", "BCS", "BNE", "BEQ", "BVC", "BVS", "BPL", "BMI", "BGE", "BLT", "BGT", "BLE"];
    private static readonly string[] Sizes = ["B", "W", "L", "?"];

    public static DisassembledInstruction[] DisassembleM68k(Func<uint, byte> peek, uint startAddress, int count)
    {
        var result = new List<DisassembledInstruction>(count);
        uint pc = startAddress & 0x00FF_FFFEu;
        for (var i = 0; i < count; i++)
        {
            var (mnemonic, length) = DecodeM68k(peek, pc);
            var bytes = new byte[length];
            for (var b = 0; b < length; b++) bytes[b] = peek((pc + (uint)b) & 0x00FF_FFFFu);
            result.Add(new("m68k", pc, bytes, mnemonic));
            pc = (pc + (uint)length) & 0x00FF_FFFFu;
        }
        return result.ToArray();
    }

    public static int M68kInstructionLength(Func<uint, byte> peek, uint pc) => DecodeM68k(peek, pc & 0x00FF_FFFEu).Length;

    private static (string Mnemonic, int Length) DecodeM68k(Func<uint, byte> peek, uint pc)
    {
        int offset = 0;
        ushort ReadWord()
        {
            uint a = (pc + (uint)offset) & 0x00FF_FFFFu;
            offset += 2;
            return (ushort)((peek(a) << 8) | peek((a + 1) & 0x00FF_FFFFu));
        }
        uint ReadLong() => ((uint)ReadWord() << 16) | ReadWord();

        string FormatEa(int mode, int reg, int sizeBytes) => mode switch
        {
            0 => $"D{reg}",
            1 => $"A{reg}",
            2 => $"(A{reg})",
            3 => $"(A{reg})+",
            4 => $"-(A{reg})",
            5 => $"{(short)ReadWord()}(A{reg})",
            6 => FormatIndexed(ReadWord(), $"A{reg}"),
            7 => reg switch
            {
                0 => $"(${(short)ReadWord():X4}).W",
                1 => $"(${ReadLong():X6}).L",
                2 => FormatPcRel(pc + (uint)offset, (short)ReadWord()),
                3 => FormatIndexed(ReadWord(), "PC"),
                4 => sizeBytes switch
                {
                    1 => $"#${ReadWord() & 0xFF:X2}",
                    2 => $"#${ReadWord():X4}",
                    _ => $"#${ReadLong():X8}"
                },
                _ => $"EA(7,{reg})"
            },
            _ => "?"
        };

        static string FormatIndexed(ushort ext, string baseReg)
        {
            var idx = ((ext & 0x8000) != 0 ? "A" : "D") + ((ext >> 12) & 7);
            var sz = (ext & 0x0800) != 0 ? ".L" : ".W";
            var disp = (sbyte)(ext & 0xFF);
            return $"{disp}({baseReg},{idx}{sz})";
        }

        static string FormatPcRel(uint extPc, short disp) => $"${(extPc + (uint)disp) & 0x00FF_FFFFu:X6}(PC)";

        ushort op = ReadWord();
        int top = (op >> 12) & 0xF;

        switch (top)
        {
            case 0x0:
                if (op is 0x003C or 0x007C or 0x023C or 0x027C or 0x0A3C or 0x0A7C)
                {
                    var name = (op >> 8) switch { 0x00 => "ORI", 0x02 => "ANDI", _ => "EORI" };
                    var reg = (op & 0x40) != 0 ? "SR" : "CCR";
                    var imm = (op & 0x40) != 0 ? $"#${ReadWord():X4}" : $"#${ReadWord() & 0xFF:X2}";
                    return ($"{name} {imm}, {reg}", offset);
                }
                if ((op & 0x0100) != 0)
                {
                    int srcReg = (op >> 9) & 7;
                    var bOp = ((op >> 6) & 3) switch { 0 => "BTST", 1 => "BCHG", 2 => "BCLR", _ => "BSET" };
                    return ($"{bOp} D{srcReg}, {FormatEa((op >> 3) & 7, op & 7, 1)}", offset);
                }
                if ((op & 0x0F00) == 0x0800)
                {
                    var bOp = ((op >> 6) & 3) switch { 0 => "BTST", 1 => "BCHG", 2 => "BCLR", _ => "BSET" };
                    ushort bit = ReadWord();
                    return ($"{bOp} #{bit & 0xFF}, {FormatEa((op >> 3) & 7, op & 7, 1)}", offset);
                }
                {
                    int sz = (op >> 6) & 3;
                    if (sz <= 2)
                    {
                        var iOp = ((op >> 9) & 7) switch { 0 => "ORI", 1 => "ANDI", 2 => "SUBI", 3 => "ADDI", 5 => "EORI", 6 => "CMPI", _ => null };
                        if (iOp != null)
                        {
                            int sb = sz == 0 ? 1 : sz == 1 ? 2 : 4;
                            var imm = sb == 4 ? $"#${ReadLong():X8}" : sb == 2 ? $"#${ReadWord():X4}" : $"#${ReadWord() & 0xFF:X2}";
                            return ($"{iOp}.{Sizes[sz]} {imm}, {FormatEa((op >> 3) & 7, op & 7, sb)}", offset);
                        }
                    }
                }
                break;

            case 0x1:
            case 0x2:
            case 0x3:
                {
                    int sb = top == 1 ? 1 : top == 3 ? 2 : 4;
                    string sfx = top == 1 ? "B" : top == 3 ? "W" : "L";
                    int dstMode = (op >> 6) & 7;
                    int dstReg = (op >> 9) & 7;
                    string src = FormatEa((op >> 3) & 7, op & 7, sb);
                    string dst = FormatEa(dstMode, dstReg, sb);
                    return ($"{(dstMode == 1 ? "MOVEA" : "MOVE")}.{sfx} {src}, {dst}", offset);
                }

            case 0x4:
                if (op == 0x4E71) return ("NOP", offset);
                if (op == 0x4E75) return ("RTS", offset);
                if (op == 0x4E73) return ("RTE", offset);
                if (op == 0x4E77) return ("RTR", offset);
                if (op == 0x4E70) return ("RESET", offset);
                if (op == 0x4E72) return ($"STOP #${ReadWord():X4}", offset);
                if (op == 0x4E76) return ("TRAPV", offset);
                if ((op & 0xFFF0) == 0x4E40) return ($"TRAP #{op & 0xF}", offset);
                if ((op & 0xFFF8) == 0x4E50) return ($"LINK A{op & 7}, #{(short)ReadWord()}", offset);
                if ((op & 0xFFF8) == 0x4E58) return ($"UNLK A{op & 7}", offset);
                if ((op & 0xFFF8) == 0x4840) return ($"SWAP D{op & 7}", offset);
                if ((op & 0xFFF8) == 0x4880) return ($"EXT.W D{op & 7}", offset);
                if ((op & 0xFFF8) == 0x48C0) return ($"EXT.L D{op & 7}", offset);
                if ((op & 0xFFC0) == 0x4E80) return ($"JSR {FormatEa((op >> 3) & 7, op & 7, 4)}", offset);
                if ((op & 0xFFC0) == 0x4EC0) return ($"JMP {FormatEa((op >> 3) & 7, op & 7, 4)}", offset);
                if ((op & 0xFFC0) == 0x4840) return ($"PEA {FormatEa((op >> 3) & 7, op & 7, 4)}", offset);
                if ((op & 0xF1C0) == 0x41C0) return ($"LEA {FormatEa((op >> 3) & 7, op & 7, 4)}, A{(op >> 9) & 7}", offset);
                if ((op & 0xFFC0) == 0x40C0) return ($"MOVE SR, {FormatEa((op >> 3) & 7, op & 7, 2)}", offset);
                if ((op & 0xFFC0) == 0x44C0) return ($"MOVE {FormatEa((op >> 3) & 7, op & 7, 2)}, CCR", offset);
                if ((op & 0xFFC0) == 0x46C0) return ($"MOVE {FormatEa((op >> 3) & 7, op & 7, 2)}, SR", offset);
                if ((op & 0xFB80) == 0x4880)
                {
                    bool toReg = (op & 0x0400) != 0;
                    string sz = (op & 0x0040) != 0 ? "L" : "W";
                    ushort mask = ReadWord();
                    string ea = FormatEa((op >> 3) & 7, op & 7, sz == "L" ? 4 : 2);
                    return (toReg ? $"MOVEM.{sz} {ea}, #${mask:X4}" : $"MOVEM.{sz} #${mask:X4}, {ea}", offset);
                }
                if ((op & 0xFF00) == 0x4200 && ((op >> 6) & 3) <= 2)
                {
                    int sz = (op >> 6) & 3;
                    return ($"CLR.{Sizes[sz]} {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                }
                if ((op & 0xFF00) == 0x4A00 && ((op >> 6) & 3) <= 2)
                {
                    int sz = (op >> 6) & 3;
                    return ($"TST.{Sizes[sz]} {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                }
                if ((op & 0xFF00) == 0x4400 && ((op >> 6) & 3) <= 2)
                {
                    int sz = (op >> 6) & 3;
                    return ($"NEG.{Sizes[sz]} {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                }
                if ((op & 0xFF00) == 0x4600 && ((op >> 6) & 3) <= 2)
                {
                    int sz = (op >> 6) & 3;
                    return ($"NOT.{Sizes[sz]} {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                }
                break;

            case 0x5:
                if ((op & 0x00F8) == 0x00C8)
                {
                    uint target = (pc + 2 + (uint)(short)ReadWord()) & 0x00FF_FFFFu;
                    return ($"DB{Cc[(op >> 8) & 0xF]} D{op & 7}, ${target:X6}", offset);
                }
                if ((op & 0x00C0) == 0x00C0)
                    return ($"S{Cc[(op >> 8) & 0xF]} {FormatEa((op >> 3) & 7, op & 7, 1)}", offset);
                {
                    int data = (op >> 9) & 7; if (data == 0) data = 8;
                    int sz = (op >> 6) & 3;
                    string opName = (op & 0x0100) != 0 ? "SUBQ" : "ADDQ";
                    return ($"{opName}.{Sizes[sz]} #{data}, {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                }

            case 0x6:
                {
                    int cond = (op >> 8) & 0xF;
                    int disp = (sbyte)(op & 0xFF);
                    string sz = "S";
                    if (disp == 0) { disp = (short)ReadWord(); sz = "W"; }
                    uint target = (pc + 2 + (uint)disp) & 0x00FF_FFFFu;
                    return ($"{Bcc[cond]}.{sz} ${target:X6}", offset);
                }

            case 0x7:
                if ((op & 0x0100) == 0)
                    return ($"MOVEQ #{(sbyte)(op & 0xFF)}, D{(op >> 9) & 7}", offset);
                break;

            case 0x8:
            case 0x9:
            case 0xB:
            case 0xC:
            case 0xD:
                {
                    int reg = (op >> 9) & 7;
                    int opmode = (op >> 6) & 7;
                    string baseOp = top switch { 0x8 => "OR", 0x9 => "SUB", 0xB => "CMP", 0xC => "AND", _ => "ADD" };
                    if ((top is 0x8 or 0xC) && opmode is 3 or 7)
                    {
                        var mulDiv = top == 0x8 ? (opmode == 3 ? "DIVU" : "DIVS") : (opmode == 3 ? "MULU" : "MULS");
                        return ($"{mulDiv}.W {FormatEa((op >> 3) & 7, op & 7, 2)}, D{reg}", offset);
                    }
                    if ((top is 0x9 or 0xB or 0xD) && opmode is 3 or 7)
                    {
                        string sz = opmode == 3 ? "W" : "L";
                        return ($"{baseOp}A.{sz} {FormatEa((op >> 3) & 7, op & 7, opmode == 3 ? 2 : 4)}, A{reg}", offset);
                    }
                    if (top == 0xB && opmode is 4 or 5 or 6)
                    {
                        int sz = opmode - 4;
                        return ($"EOR.{Sizes[sz]} D{reg}, {FormatEa((op >> 3) & 7, op & 7, sz == 0 ? 1 : sz == 1 ? 2 : 4)}", offset);
                    }
                    int s = opmode & 3;
                    if (s <= 2)
                    {
                        int sb = s == 0 ? 1 : s == 1 ? 2 : 4;
                        string ea = FormatEa((op >> 3) & 7, op & 7, sb);
                        return ((opmode & 4) == 0 ? $"{baseOp}.{Sizes[s]} {ea}, D{reg}" : $"{baseOp}.{Sizes[s]} D{reg}, {ea}", offset);
                    }
                }
                break;

            case 0xE:
                {
                    string dir = (op & 0x0100) != 0 ? "L" : "R";
                    int sz = (op >> 6) & 3;
                    if (sz == 3)
                    {
                        var sh = ((op >> 9) & 3) switch { 0 => "AS", 1 => "LS", 2 => "ROX", _ => "RO" };
                        return ($"{sh}{dir}.W {FormatEa((op >> 3) & 7, op & 7, 2)}", offset);
                    }
                    var kind = ((op >> 3) & 3) switch { 0 => "AS", 1 => "LS", 2 => "ROX", _ => "RO" };
                    int cnt = (op >> 9) & 7;
                    string src = (op & 0x0020) != 0 ? $"D{cnt}" : $"#{(cnt == 0 ? 8 : cnt)}";
                    return ($"{kind}{dir}.{Sizes[sz]} {src}, D{op & 7}", offset);
                }
        }

        return ($"DC.W ${op:X4}", offset);
    }

    private static readonly string[] Z80R8 = ["B", "C", "D", "E", "H", "L", "(HL)", "A"];
    private static readonly string[] Z80R16 = ["BC", "DE", "HL", "SP"];
    private static readonly string[] Z80R16Af = ["BC", "DE", "HL", "AF"];
    private static readonly string[] Z80Alu = ["ADD A,", "ADC A,", "SUB", "SBC A,", "AND", "XOR", "OR", "CP"];
    private static readonly string[] Z80Cc = ["NZ", "Z", "NC", "C", "PO", "PE", "P", "M"];

    public static DisassembledInstruction[] DisassembleZ80(Func<ushort, byte> peek, ushort startAddress, int count)
    {
        var result = new List<DisassembledInstruction>(count);
        ushort pc = startAddress;
        for (var i = 0; i < count; i++)
        {
            var (mnemonic, length) = DecodeZ80(peek, pc);
            var bytes = new byte[length];
            for (var b = 0; b < length; b++) bytes[b] = peek((ushort)(pc + b));
            result.Add(new("z80", pc, bytes, mnemonic));
            pc = (ushort)(pc + length);
        }
        return result.ToArray();
    }

    private static (string Mnemonic, int Length) DecodeZ80(Func<ushort, byte> peek, ushort pc)
    {
        byte B(int o) => peek((ushort)(pc + o));
        ushort W(int o) => (ushort)(B(o) | (B(o + 1) << 8));
        byte op = B(0);
        if (op == 0xCB)
        {
            byte cb = B(1);
            int y = (cb >> 3) & 7, z = cb & 7;
            string[] rot = ["RLC", "RRC", "RL", "RR", "SLA", "SRA", "SLL", "SRL"];
            return ((cb >> 6) switch
            {
                0 => $"{rot[y]} {Z80R8[z]}",
                1 => $"BIT {y}, {Z80R8[z]}",
                2 => $"RES {y}, {Z80R8[z]}",
                _ => $"SET {y}, {Z80R8[z]}"
            }, 2);
        }
        if (op == 0xED)
        {
            byte ed = B(1);
            return ed switch
            {
                0x44 => ("NEG", 2), 0x45 => ("RETN", 2), 0x46 => ("IM 0", 2), 0x47 => ("LD I, A", 2),
                0x4D => ("RETI", 2), 0x4F => ("LD R, A", 2), 0x56 => ("IM 1", 2), 0x57 => ("LD A, I", 2),
                0x5E => ("IM 2", 2), 0x5F => ("LD A, R", 2), 0xA0 => ("LDI", 2), 0xA1 => ("CPI", 2),
                0xB0 => ("LDIR", 2), 0xB1 => ("CPIR", 2), 0xB8 => ("LDDR", 2), 0xB9 => ("CPDR", 2),
                _ when (ed & 0xCF) == 0x43 => ($"LD (${W(2):X4}), {Z80R16[(ed >> 4) & 3]}", 4),
                _ when (ed & 0xCF) == 0x4B => ($"LD {Z80R16[(ed >> 4) & 3]}, (${W(2):X4})", 4),
                _ => ($"DB $ED, ${ed:X2}", 2)
            };
        }
        if (op is 0xDD or 0xFD)
        {
            string ix = op == 0xDD ? "IX" : "IY";
            byte sub = B(1);
            return sub switch
            {
                0x21 => ($"LD {ix}, ${W(2):X4}", 4),
                0x22 => ($"LD (${W(2):X4}), {ix}", 4),
                0x2A => ($"LD {ix}, (${W(2):X4})", 4),
                0x23 => ($"INC {ix}", 2), 0x2B => ($"DEC {ix}", 2),
                0xE1 => ($"POP {ix}", 2), 0xE5 => ($"PUSH {ix}", 2), 0xE9 => ($"JP ({ix})", 2),
                0x36 => ($"LD ({ix}+{(sbyte)B(2)}), ${B(3):X2}", 4),
                _ when (sub & 0xC7) == 0x46 => ($"LD {Z80R8[(sub >> 3) & 7]}, ({ix}+{(sbyte)B(2)})", 3),
                _ when (sub & 0xF8) == 0x70 => ($"LD ({ix}+{(sbyte)B(2)}), {Z80R8[sub & 7]}", 3),
                _ => ($"DB ${op:X2}, ${sub:X2}", 2)
            };
        }

        return op switch
        {
            0x00 => ("NOP", 1), 0x07 => ("RLCA", 1), 0x08 => ("EX AF, AF'", 1), 0x0F => ("RRCA", 1),
            0x10 => ($"DJNZ ${(ushort)(pc + 2 + (sbyte)B(1)):X4}", 2),
            0x17 => ("RLA", 1), 0x18 => ($"JR ${(ushort)(pc + 2 + (sbyte)B(1)):X4}", 2), 0x1F => ("RRA", 1),
            0x20 or 0x28 or 0x30 or 0x38 => ($"JR {Z80Cc[(op - 0x20) >> 3]}, ${(ushort)(pc + 2 + (sbyte)B(1)):X4}", 2),
            0x22 => ($"LD (${W(1):X4}), HL", 3), 0x2A => ($"LD HL, (${W(1):X4})", 3),
            0x32 => ($"LD (${W(1):X4}), A", 3), 0x3A => ($"LD A, (${W(1):X4})", 3),
            0x76 => ("HALT", 1),
            0xC3 => ($"JP ${W(1):X4}", 3), 0xC9 => ("RET", 1), 0xCD => ($"CALL ${W(1):X4}", 3),
            0xD3 => ($"OUT (${B(1):X2}), A", 2), 0xD9 => ("EXX", 1), 0xDB => ($"IN A, (${B(1):X2})", 2),
            0xE3 => ("EX (SP), HL", 1), 0xE9 => ("JP (HL)", 1), 0xEB => ("EX DE, HL", 1),
            0xF3 => ("DI", 1), 0xF9 => ("LD SP, HL", 1), 0xFB => ("EI", 1),
            _ when (op & 0xCF) == 0x01 => ($"LD {Z80R16[(op >> 4) & 3]}, ${W(1):X4}", 3),
            _ when (op & 0xCF) == 0x03 => ($"INC {Z80R16[(op >> 4) & 3]}", 1),
            _ when (op & 0xCF) == 0x0B => ($"DEC {Z80R16[(op >> 4) & 3]}", 1),
            _ when (op & 0xCF) == 0x09 => ($"ADD HL, {Z80R16[(op >> 4) & 3]}", 1),
            _ when (op & 0xC7) == 0x04 => ($"INC {Z80R8[(op >> 3) & 7]}", 1),
            _ when (op & 0xC7) == 0x05 => ($"DEC {Z80R8[(op >> 3) & 7]}", 1),
            _ when (op & 0xC7) == 0x06 => ($"LD {Z80R8[(op >> 3) & 7]}, ${B(1):X2}", 2),
            _ when op is >= 0x40 and <= 0x7F => ($"LD {Z80R8[(op >> 3) & 7]}, {Z80R8[op & 7]}", 1),
            _ when op is >= 0x80 and <= 0xBF => ($"{Z80Alu[(op >> 3) & 7]} {Z80R8[op & 7]}", 1),
            _ when (op & 0xC7) == 0xC0 => ($"RET {Z80Cc[(op >> 3) & 7]}", 1),
            _ when (op & 0xCF) == 0xC1 => ($"POP {Z80R16Af[(op >> 4) & 3]}", 1),
            _ when (op & 0xC7) == 0xC2 => ($"JP {Z80Cc[(op >> 3) & 7]}, ${W(1):X4}", 3),
            _ when (op & 0xC7) == 0xC4 => ($"CALL {Z80Cc[(op >> 3) & 7]}, ${W(1):X4}", 3),
            _ when (op & 0xCF) == 0xC5 => ($"PUSH {Z80R16Af[(op >> 4) & 3]}", 1),
            _ when (op & 0xC7) == 0xC6 => ($"{Z80Alu[(op >> 3) & 7]} ${B(1):X2}", 2),
            _ when (op & 0xC7) == 0xC7 => ($"RST ${op & 0x38:X2}", 1),
            _ => ($"DB ${op:X2}", 1)
        };
    }
}
