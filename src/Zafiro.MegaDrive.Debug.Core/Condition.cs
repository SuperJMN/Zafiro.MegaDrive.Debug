using System.Globalization;
using System.Text.RegularExpressions;

namespace Zafiro.MegaDrive.Debug.Core;

public sealed partial class Condition
{
    private readonly string operand, comparison;
    private readonly long value;

    private static readonly HashSet<string> Registers = new(StringComparer.OrdinalIgnoreCase)
    {
        "D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7",
        "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7",
        "SP", "PC", "SR", "USP",
        "Z80.A", "Z80.F", "Z80.B", "Z80.C", "Z80.D", "Z80.E", "Z80.H", "Z80.L",
        "Z80.AF", "Z80.BC", "Z80.DE", "Z80.HL", "Z80.IX", "Z80.IY", "Z80.SP", "Z80.PC",
        "SCANLINE", "FRAME"
    };

    private Condition(string operand, string comparison, long value)
    {
        this.operand = operand.ToUpperInvariant();
        this.comparison = comparison;
        this.value = value;
    }

    public static Condition Parse(string expression)
    {
        var match = Expression().Match(expression);
        if (!match.Success)
            throw new ArgumentException("Expected REGISTER or [address/register] followed by ==, !=, <, <=, >, >= and an integer.");
        var operand = match.Groups[1].Value.ToUpperInvariant();
        var name = operand.Trim('[', ']');
        if (!Registers.Contains(name) && !(operand.StartsWith('[') && TryNumber(name, out _)))
            throw new ArgumentException($"Unknown condition operand: {operand}.");
        if (operand.StartsWith('[') && TryNumber(name, out var address) && address is < 0 or > 0xFFFFFF)
            throw new ArgumentException("Condition memory address must be 0..0xFFFFFF.");
        return new(operand, match.Groups[2].Value, NumberLong(match.Groups[3].Value));
    }

    public bool Evaluate(M68kRegisters cpu, Z80Registers z80, VdpState vdp, long frame, Func<uint, byte> memory)
        => Compile(name => name switch
        {
            "SCANLINE" => () => vdp.Scanline,
            "FRAME" => () => frame,
            _ => () => Register(cpu, z80, name)
        }, memory)();

    public Func<bool> Compile(Func<string, Func<long>> register, Func<uint, byte> memory)
    {
        Func<long> actual;
        if (!operand.StartsWith('[')) actual = register(operand);
        else if (TryNumber(operand[1..^1], out var number)) { var address = (uint)number; actual = () => memory(address); }
        else { var pointer = register(operand[1..^1]); actual = () => memory((uint)pointer() & 0xFFFFFFu); }
        var expected = value;
        return comparison switch
        {
            "==" => () => actual() == expected,
            "!=" => () => actual() != expected,
            "<" => () => actual() < expected,
            "<=" => () => actual() <= expected,
            ">" => () => actual() > expected,
            ">=" => () => actual() >= expected,
            _ => () => false
        };
    }

    private static long Register(M68kRegisters cpu, Z80Registers z80, string name) => name switch
    {
        "D0" => cpu.D[0], "D1" => cpu.D[1], "D2" => cpu.D[2], "D3" => cpu.D[3],
        "D4" => cpu.D[4], "D5" => cpu.D[5], "D6" => cpu.D[6], "D7" => cpu.D[7],
        "A0" => cpu.A[0], "A1" => cpu.A[1], "A2" => cpu.A[2], "A3" => cpu.A[3],
        "A4" => cpu.A[4], "A5" => cpu.A[5], "A6" => cpu.A[6], "A7" or "SP" => cpu.SP,
        "PC" => cpu.PC, "SR" => cpu.SR, "USP" => cpu.USP,
        "Z80.A" => z80.A, "Z80.F" => z80.F, "Z80.B" => z80.B, "Z80.C" => z80.C,
        "Z80.D" => z80.D, "Z80.E" => z80.E, "Z80.H" => z80.H, "Z80.L" => z80.L,
        "Z80.AF" => z80.AF, "Z80.BC" => z80.BC, "Z80.DE" => z80.DE, "Z80.HL" => z80.HL,
        "Z80.IX" => z80.IX, "Z80.IY" => z80.IY, "Z80.SP" => z80.SP, "Z80.PC" => z80.PC,
        _ => throw new ArgumentException($"Unknown register: {name}.")
    };

    public object Describe() => new
    {
        operand = operand.StartsWith('[') && TryNumber(operand[1..^1], out var address) ? $"[{address}]" : operand,
        comparison,
        value
    };

    public static uint Address(string text)
    {
        var n = NumberLong(text);
        if (n is < 0 or > 0xFFFFFFFFL) throw new ArgumentOutOfRangeException(nameof(text), "Address out of 32-bit range.");
        return (uint)n;
    }

    public static long NumberLong(string text)
    {
        text = text.Trim();
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$');
        return long.Parse(hex ? text[(text[0] == '$' ? 1 : 2)..] : text,
            hex ? NumberStyles.AllowHexSpecifier : NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static bool TryNumber(string text, out long number)
    {
        try { number = NumberLong(text); return true; }
        catch (Exception ex) when (ex is FormatException or OverflowException) { number = 0; return false; }
    }

    [GeneratedRegex(@"^\s*(\[[A-Za-z0-9$x.]+\]|[A-Za-z0-9.]+)\s*(==|!=|<=|>=|<|>)\s*(0[xX][0-9a-fA-F]+|\$[0-9a-fA-F]+|[0-9]+)\s*$")]
    private static partial Regex Expression();
}
