using MdCore = MdSharp.Core.MegaDrive;
using MdSharp.Core.Audio;
using MdSharp.Core.Bus;
using MdSharp.Core.Cartridge;
using MdSharp.Core.Input;
using MdSharp.Core.Video;
using Zafiro.MegaDrive.Debug.Core;

namespace Zafiro.MegaDrive.Debug.Emulator;

public sealed class MegaDriveMachine
{
    public byte[] Rom { get; }
    public string Standard { get; }
    public bool IsPal => Standard == "pal";
    public CartridgeImage Cartridge { get; }
    public MdCore Core { get; }
    public long Instructions { get; private set; }
    public long Cycles { get; private set; }
    public long Frames => Core.Frames;

    internal BusMonitor? Monitor { get; private set; }
    private readonly List<short> capturedAudio = [];
    private bool capturingAudio;

    public MegaDriveMachine(byte[] rom, string standard = "auto")
    {
        Rom = rom;
        Cartridge = CartridgeImage.FromBytes(rom);
        Standard = standard.ToLowerInvariant() switch
        {
            "auto" => Cartridge.Header.PrefersPal ? "pal" : "ntsc",
            "ntsc" => "ntsc",
            "pal" => "pal",
            _ => throw new ArgumentException("Standard must be auto, ntsc or pal.")
        };
        Core = new MdCore(Cartridge, pal: IsPal);
        Core.Reset();
        Core.ResetDebugStepState();
    }

    internal void RestoreCounters(long instructions, long cycles)
    {
        Instructions = instructions;
        Cycles = cycles;
    }

    internal void AttachMonitor(BusMonitor? monitor, bool fastFrameMode)
    {
        Monitor = monitor;
        Core.DisableM68kLoopFastPaths = !fastFrameMode;

        if (monitor == null)
        {
            Core.Bus.MemoryWriteObserver = null;
            Core.Bus.MemoryReadObserver = null;
            Core.Bus.Z80MemoryReadObserver = null;
            Core.Bus.Z80MemoryWriteObserver = null;
            Core.Bus.AudioObserver = null;
            Core.Bus.IoObserver = null;
            Core.Vdp.DebugWriteObserver = null;
            return;
        }

        Core.Bus.MemoryWriteObserver = monitor.NeedsM68kWriteObserver
            ? w => monitor.Record(new("m68k", w.Address, w.Value, "write", "m68k", w.Pc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;

        Core.Bus.MemoryReadObserver = monitor.NeedsM68kReadObserver
            ? r => monitor.Record(new("m68k", r.Address, r.Value, "read", "m68k", r.Pc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;

        Core.Bus.Z80MemoryWriteObserver = monitor.NeedsZ80Observer
            ? (addr, val, pc) => monitor.Record(new("z80", addr, val, "write", "z80", pc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;

        Core.Bus.Z80MemoryReadObserver = monitor.HasReadWatchpoints && monitor.HasZ80Watchpoints
            ? (addr, val, pc) => monitor.Record(new("z80", addr, val, "read", "z80", pc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;

        Core.Bus.AudioObserver = monitor.NeedsAudioObserver
            ? a => monitor.Record(new(
                "audio",
                a.Chip == AudioChip.Ym2612 ? (uint)((a.Port << 8) | a.Register) : 0x7F11u,
                a.Value,
                "write",
                a.Source == AudioAccessSource.Z80 ? "z80" : "m68k",
                a.Pc,
                a.MasterCycle,
                Core.Frames,
                Core.Vdp.CurrentScanline,
                a.Port,
                a.Register,
                a.Chip == AudioChip.Ym2612 ? "ym2612" : "psg"))
            : null;

        Core.Bus.IoObserver = monitor.HasWatchpoints
            ? io => monitor.Record(new("io", io.Address, io.Value, io.IsWrite ? "write" : "read", "m68k", io.Pc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;

        Core.Vdp.DebugWriteObserver = monitor.NeedsVdpObserver
            ? (space, addr, val) => monitor.Record(new(space, addr, val, "write", "m68k", Core.Bus.CurrentM68kPc, Core.Bus.CurrentMasterCycle, Core.Frames, Core.Vdp.CurrentScanline))
            : null;
    }

    public void BeginAudioCapture()
    {
        capturedAudio.Clear();
        capturingAudio = true;
    }

    public short[] EndAudioCapture()
    {
        capturingAudio = false;
        var result = capturedAudio.ToArray();
        capturedAudio.Clear();
        return result;
    }

    public int StepInstruction(out bool frameCompleted)
    {
        int cycles = Core.StepDebugInstruction(out frameCompleted);
        Instructions++;
        Cycles += cycles;
        if (frameCompleted && capturingAudio)
            capturedAudio.AddRange(Core.RenderFrameStereoAudioSamples(AudioConstants.DefaultSampleRate));
        return cycles;
    }

    public void RunWholeFrameFast()
    {
        if (Core.IsMidFrame)
        {
            while (true)
            {
                StepInstruction(out bool done);
                if (done) return;
            }
        }

        long beforeCycles = Core.MainCpu.Cycles;
        Core.RunFrameCycles();
        long delta = Core.MainCpu.Cycles - beforeCycles;
        Cycles += Math.Max(0, delta);
        Instructions += Math.Max(1, delta / 10);
        if (capturingAudio)
            capturedAudio.AddRange(Core.RenderFrameStereoAudioSamples(AudioConstants.DefaultSampleRate));
    }

    public byte PeekM68k(uint address) => Core.Bus.DebugPeekM68kByte(address);
    public void PokeM68k(uint address, byte value) => Core.Bus.DebugPokeM68kByte(address, value);
    public byte PeekZ80(ushort address) => Core.Bus.DebugPeekZ80Byte(address);
    public void PokeZ80(ushort address, byte value) => Core.Bus.DebugPokeZ80Byte(address, value);

    public (byte[] Rgb, int Width, int Height) CaptureScreenRgb()
    {
        var state = ChipInspection.InspectVdp(Core.Vdp, IsPal);
        var full = Core.RenderFrameRgb();
        if (state.Width == Vdp.ScreenWidth && state.Height == Vdp.ScreenHeight)
            return (full, Vdp.ScreenWidth, Vdp.ScreenHeight);

        int w = Math.Min(state.Width, Vdp.ScreenWidth);
        int left = (Vdp.ScreenWidth - w) / 2;
        int h = Math.Min(state.Height, Vdp.ScreenHeight);
        var cropped = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
            Array.Copy(full, (y * Vdp.ScreenWidth + left) * 3, cropped, y * w * 3, w * 3);
        return (cropped, w, h);
    }

    public void SetController(string buttons, int player = 1)
    {
        if (player is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(player), "Player must be 1 or 2.");
        var ctrl = player == 1 ? Core.Bus.Controller1 : Core.Bus.Controller2;
        var mask = GenesisButton.None;
        bool sixButton = ctrl.SixButtonEnabled;
        foreach (var raw in buttons.Split([',', ' ', '+', '|'], StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "up": case "u": mask |= GenesisButton.Up; break;
                case "down": case "d": mask |= GenesisButton.Down; break;
                case "left": case "l": mask |= GenesisButton.Left; break;
                case "right": case "r": mask |= GenesisButton.Right; break;
                case "a": mask |= GenesisButton.A; break;
                case "b": mask |= GenesisButton.B; break;
                case "c": mask |= GenesisButton.C; break;
                case "start": case "s": mask |= GenesisButton.Start; break;
                case "x": mask |= GenesisButton.X; sixButton = true; break;
                case "y": mask |= GenesisButton.Y; sixButton = true; break;
                case "z": mask |= GenesisButton.Z; sixButton = true; break;
                case "mode": case "m": mask |= GenesisButton.Mode; sixButton = true; break;
                default: throw new ArgumentException($"Unknown Genesis button: {raw}. Valid: up down left right a b c start x y z mode.");
            }
        }
        ctrl.SixButtonEnabled = sixButton;
        ctrl.Pressed = mask;
    }

    public void ReleaseAllControllers()
    {
        Core.Bus.Controller1.Pressed = GenesisButton.None;
        Core.Bus.Controller2.Pressed = GenesisButton.None;
    }
}
