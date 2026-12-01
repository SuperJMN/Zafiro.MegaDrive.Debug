namespace Zafiro.MegaDrive.Debug.Core;

public sealed record M68kRegisters(
    uint[] D, uint[] A, uint PC, ushort SR, uint USP, bool Stopped, long Cycles)
{
    public uint SP => A.Length > 7 ? A[7] : 0;
    public bool Carry => (SR & 0x0001) != 0;
    public bool Overflow => (SR & 0x0002) != 0;
    public bool Zero => (SR & 0x0004) != 0;
    public bool Negative => (SR & 0x0008) != 0;
    public bool Extend => (SR & 0x0010) != 0;
    public int InterruptMask => (SR >> 8) & 0x07;
    public bool Supervisor => (SR & 0x2000) != 0;
}

public sealed record Z80Registers(
    ushort AF, ushort BC, ushort DE, ushort HL, ushort IX, ushort IY,
    ushort SP, ushort PC, ushort AlternateAF, ushort AlternateBC, ushort AlternateDE, ushort AlternateHL,
    byte I, byte R, bool IFF1, bool IFF2, byte InterruptMode, bool Halted,
    bool BusRequested, bool ResetAsserted, long Cycles)
{
    public byte A => (byte)(AF >> 8);
    public byte F => (byte)AF;
    public byte B => (byte)(BC >> 8);
    public byte C => (byte)BC;
    public byte D => (byte)(DE >> 8);
    public byte E => (byte)DE;
    public byte H => (byte)(HL >> 8);
    public byte L => (byte)HL;
}

public sealed record VdpState(
    byte[] Registers, ushort Status, int Scanline, int Width, int Height,
    int PlaneWidth, int PlaneHeight, ushort PlaneAAddress, ushort PlaneBAddress,
    ushort WindowAddress, ushort SpriteTableAddress, ushort HScrollAddress,
    byte AutoIncrement, bool DisplayEnabled, bool VInterruptEnabled, bool HInterruptEnabled,
    bool VInterruptPending, bool HInterruptPending, bool DmaEnabled, bool H40Mode, bool V30Mode,
    int FifoWords, int DmaCycleDebt);

public sealed record PsgState(
    int[] TonePeriods, int[] Attenuation, double[] ToneFrequencies,
    int NoiseControl, bool WhiteNoise, ushort NoiseShiftRegister, int SampleRate, string[] MutedChannels);

public sealed record Ym2612ChannelState(
    int Channel, byte KeyOn, int Algorithm, int Feedback, int FNumber, int Block,
    double FrequencyHz, int[] TotalLevels, int[] Envelopes, int[] Stages, bool Muted);

public sealed record Ym2612State(
    byte Status, byte SelectedAddress0, byte SelectedAddress1, bool DacEnabled, byte DacSample,
    int TimerACounter, int TimerBCounter, byte[] Port0Registers, byte[] Port1Registers,
    Ym2612ChannelState[] Channels, string[] MutedChannels);

public sealed record SessionState(
    bool Loaded, string? RomPath, string? RomSha256, string? Title, string? ProductCode,
    string? Region, string Standard, bool SramPresent, bool EepromPresent, bool SvpPresent,
    long Cycles, long Instructions, long Frames,
    M68kRegisters? Cpu, Z80Registers? Z80, VdpState? Vdp);

public sealed record Breakpoint(int Id, string Cpu, uint Address, string? Condition);

public sealed record Watchpoint(int Id, string Space, uint Start, uint End, string Access);

public sealed record BusAccess(
    string Space, uint Address, uint Value, string Access, string Source, uint PC,
    long Cycle, long Frame, int Scanline, int? Port = null, byte? Register = null, string? Chip = null);

public sealed record RunResult(
    string Reason, long InstructionsExecuted, long CyclesExecuted, long FramesExecuted,
    int? BreakpointId, int? WatchpointId, BusAccess? Access, SessionState State);

public sealed record MemoryBlock(string Space, uint Address, byte[] Bytes, string Hex);

public sealed record DisassembledInstruction(string Cpu, uint Address, byte[] Bytes, string Mnemonic);

public sealed record SpriteInfo(
    int Index, int X, int Y, int WidthTiles, int HeightTiles, int Tile,
    int Palette, bool FlipX, bool FlipY, bool Priority, int Link);

public sealed record TileInfo(
    int Index, int Tile, bool FlipX, bool FlipY, int Palette, bool Priority, ushort Raw);

public sealed record InputSegment(int Frames, string Buttons = "", int Player = 1);

public sealed record Observation(
    long Frame, M68kRegisters Cpu, Z80Registers Z80, VdpState Vdp, PsgState Psg, Ym2612State Fm,
    MemoryBlock[] Memory, string ScreenSha256);

public sealed record ObservedExecution(Observation[] Samples, RunResult Result);

public sealed record WriteTrace(BusAccess[] Writes, bool Truncated, RunResult Result);

public sealed record AudioCapture(byte[] Wav, short[] Samples, double Rms, int Peak, RunResult Result);

public sealed record SymbolInfo(string Name, string Cpu, uint Address);
