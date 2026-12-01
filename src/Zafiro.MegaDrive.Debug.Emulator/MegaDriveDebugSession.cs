using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MdSharp.Core.Audio;
using Zafiro.MegaDrive.Debug.Core;

namespace Zafiro.MegaDrive.Debug.Emulator;

public sealed class MegaDriveDebugSession
{
    public object SyncRoot { get; } = new();

    private MegaDriveMachine? machine;
    private string? romPath, romHash;
    private int nextId = 1;
    private int? lastBreakpoint;
    private readonly Dictionary<int, Breakpoint> breakpoints = [];
    private readonly Dictionary<int, Condition> conditions = [];
    private readonly Dictionary<int, Watchpoint> watchpoints = [];
    private readonly BusMonitor monitor = new();
    private readonly Dictionary<string, SymbolInfo> symbols = new(StringComparer.Ordinal);
    private (MegaDriveMachine Machine, CompiledBreakpoint[] Breakpoints)? compiledBreakpoints;

    private MegaDriveMachine Machine => machine ?? throw new InvalidOperationException("Load a ROM first.");

    /// <summary>
    /// Wall-clock budget of a single run, which then stops with <c>time_limit</c>; 15 seconds by default.
    /// Null removes it, so in-process callers get deterministic stops under any CPU contention.
    /// </summary>
    public TimeSpan? RunTimeLimit { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Direct access to the loaded headless machine for in-process harnesses (such as SoulRipper).
    /// </summary>
    public MegaDriveMachine? CurrentMachine => machine;

    public SessionState GetState() => new(
        machine != null,
        romPath,
        romHash,
        machine == null ? null : (string.IsNullOrWhiteSpace(machine.Cartridge.Header.OverseasName) ? machine.Cartridge.Header.DomesticName : machine.Cartridge.Header.OverseasName),
        machine?.Cartridge.Header.ProductCode,
        machine?.Cartridge.Header.Region,
        machine?.Standard ?? "ntsc",
        machine?.Cartridge.Diagnostics.SaveHardware == "sram",
        machine?.Cartridge.Diagnostics.SaveHardware == "eeprom",
        machine?.Cartridge.Diagnostics.HasSvp == true,
        machine?.Cycles ?? 0,
        machine?.Instructions ?? 0,
        machine?.Frames ?? 0,
        machine == null ? null : ChipInspection.InspectM68k(machine.Core.MainCpu),
        machine == null ? null : ChipInspection.InspectZ80(machine.Core.Z80),
        machine == null ? null : ChipInspection.InspectVdp(machine.Core.Vdp, machine.IsPal));

    public SessionState LoadRom(string path, string standard = "auto")
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("ROM not found.", full);
        var extension = Path.GetExtension(full).ToLowerInvariant();
        byte[] bytes;
        if (extension == ".zip")
        {
            using var archive = ZipFile.OpenRead(full);
            var entries = archive.Entries.Where(e => Path.GetExtension(e.Name).ToLowerInvariant() is ".md" or ".bin" or ".gen" or ".smd").ToArray();
            if (entries.Length != 1) throw new ArgumentException("ZIP must contain exactly one .md/.bin/.gen/.smd ROM.");
            if (entries[0].Length is < 512 or > 16 * 1024 * 1024) throw new ArgumentException("ROM size must be between 512 bytes and 16 MiB.");
            using var input = entries[0].Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            bytes = output.ToArray();
        }
        else
        {
            if (new FileInfo(full).Length is < 512 or > 16 * 1024 * 1024) throw new ArgumentException("ROM size must be between 512 bytes and 16 MiB.");
            bytes = File.ReadAllBytes(full);
        }
        return LoadRomBytes(bytes, standard, full);
    }

    public SessionState LoadRomBytes(byte[] bytes, string standard = "auto", string path = "<memory>")
    {
        if (bytes.Length is < 512 or > 16 * 1024 * 1024)
            throw new ArgumentException("ROM size must be between 512 bytes and 16 MiB.");

        var fresh = new MegaDriveMachine((byte[])bytes.Clone(), standard);
        machine = fresh;
        romPath = path;
        romHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        breakpoints.Clear();
        conditions.Clear();
        watchpoints.Clear();
        monitor.ClearLastWriters();
        monitor.SetWatchpoints([]);
        symbols.Clear();
        compiledBreakpoints = null;
        nextId = 1;
        lastBreakpoint = null;
        return GetState();
    }

    public SessionState Reset()
    {
        var m = Machine;
        var sram = m.Cartridge.CaptureSaveRam();
        var fallback = m.Cartridge.FallbackSaveRamActive;
        var fresh = new MegaDriveMachine(m.Rom, m.Standard);
        fresh.Cartridge.RestoreSaveRam(sram, fallback);
        machine = fresh;
        monitor.ClearLastWriters();
        compiledBreakpoints = null;
        lastBreakpoint = null;
        return GetState();
    }

    public M68kRegisters ReadRegisters() => ChipInspection.InspectM68k(Machine.Core.MainCpu);
    public Z80Registers ReadZ80Registers() => ChipInspection.InspectZ80(Machine.Core.Z80);
    public VdpState ReadVdpState() => ChipInspection.InspectVdp(Machine.Core.Vdp, Machine.IsPal);
    public PsgState ReadPsgState() => ChipInspection.InspectPsg(Machine.Core.Psg, Machine.IsPal);
    public Ym2612State ReadFmState() => ChipInspection.InspectYm2612(Machine.Core.Ym2612, Machine.IsPal);

    private long SpaceSize(string space) => space switch
    {
        "m68k" or "cpu" => 0x100_0000L,
        "wram" or "ram" => 65536L,
        "z80" => 65536L,
        "z80ram" => 8192L,
        "vram" => 65536L,
        "cram" => 128L,
        "vsram" => 80L,
        "vdp" => 24L,
        "rom" => Machine.Cartridge.Length,
        "cartram" => Machine.Cartridge.SaveRam.Length,
        "audio" => 0x10000L,
        "io" => 0x100_0000L,
        _ => throw new ArgumentException("Space must be m68k, wram, z80, z80ram, vram, cram, vsram, vdp, rom, cartram, audio or io.")
    };

    private static string NormalizeSpace(string space) => space.ToLowerInvariant() switch
    {
        "cpu" => "m68k",
        "ram" => "wram",
        var s => s
    };

    private void ValidateRange(string space, uint address, int length)
    {
        _ = Machine;
        if (length < 1 || length > 65536 || (long)address + length > SpaceSize(space))
            throw new ArgumentOutOfRangeException(nameof(address), "Requested range is outside the memory space or exceeds 65536 bytes.");
    }

    public MemoryBlock ReadMemory(uint address, int length = 64, string space = "m68k")
    {
        space = NormalizeSpace(space);
        ValidateRange(space, address, length);
        if (space is "audio" or "io")
            throw new ArgumentException($"Space '{space}' is for watchpoints/traces; use read_fm_state/read_psg_state for chip inspection.");

        var m = Machine;
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            uint a = address + (uint)i;
            bytes[i] = space switch
            {
                "m68k" => m.PeekM68k(a),
                "wram" => m.Core.Bus.DebugReadWorkRam((int)a),
                "z80" => m.PeekZ80((ushort)a),
                "z80ram" => m.Core.Bus.DebugReadZ80Ram((int)a),
                "vram" => m.Core.Vdp.Vram[(int)a],
                "cram" => (a & 1) == 0 ? (byte)(m.Core.Vdp.Cram[(int)(a >> 1)] >> 8) : (byte)m.Core.Vdp.Cram[(int)(a >> 1)],
                "vsram" => (a & 1) == 0 ? (byte)(m.Core.Vdp.Vsram[(int)(a >> 1)] >> 8) : (byte)m.Core.Vdp.Vsram[(int)(a >> 1)],
                "vdp" => m.Core.Vdp.Registers[(int)a],
                "rom" => m.Cartridge.Rom.Span[(int)a],
                "cartram" => m.Cartridge.SaveRam[(int)a],
                _ => 0
            };
        }
        return new(space, address, bytes, Convert.ToHexString(bytes));
    }

    public MemoryBlock WriteMemory(uint address, byte[] bytes, string space = "m68k")
    {
        space = NormalizeSpace(space);
        ValidateRange(space, address, bytes.Length);
        if (space is "rom" or "audio" or "io")
            throw new ArgumentException($"Space '{space}' is not directly writable.");

        var m = Machine;
        if (space == "cartram")
        {
            var sram = m.Cartridge.CaptureSaveRam();
            Array.Copy(bytes, 0, sram, (int)address, bytes.Length);
            m.Cartridge.RestoreSaveRam(sram, m.Cartridge.FallbackSaveRamActive);
            return ReadMemory(address, bytes.Length, space);
        }

        for (var i = 0; i < bytes.Length; i++)
        {
            uint a = address + (uint)i;
            switch (space)
            {
                case "m68k": m.PokeM68k(a, bytes[i]); break;
                case "wram": m.Core.Bus.DebugWriteWorkRam((int)a, bytes[i]); break;
                case "z80": m.PokeZ80((ushort)a, bytes[i]); break;
                case "z80ram": m.Core.Bus.DebugWriteZ80Ram((int)a, bytes[i]); break;
                case "vram": m.Core.Vdp.DebugWriteVramByte((int)a, bytes[i]); break;
                case "cram": m.Core.Vdp.DebugWriteCramByte((int)a, bytes[i]); break;
                case "vsram": m.Core.Vdp.DebugWriteVsramByte((int)a, bytes[i]); break;
                case "vdp": m.Core.Vdp.DebugWriteRegister((int)a, bytes[i]); break;
            }
        }
        return ReadMemory(address, bytes.Length, space);
    }

    public Breakpoint SetBreakpoint(uint address, string? condition = null, string cpu = "m68k")
    {
        cpu = cpu.ToLowerInvariant();
        if (cpu is not ("m68k" or "z80")) throw new ArgumentException("CPU must be m68k or z80.");
        ValidateRange(cpu, address, 1);
        var parsed = condition == null ? null : Condition.Parse(condition);
        var bp = new Breakpoint(nextId++, cpu, address, condition);
        breakpoints[bp.Id] = bp;
        if (parsed != null) conditions[bp.Id] = parsed;
        compiledBreakpoints = null;
        return bp;
    }

    public bool ClearBreakpoint(int id)
    {
        conditions.Remove(id);
        compiledBreakpoints = null;
        if (lastBreakpoint == id) lastBreakpoint = null;
        return breakpoints.Remove(id);
    }

    public Breakpoint[] ListBreakpoints() => breakpoints.Values.OrderBy(b => b.Id).ToArray();

    public Watchpoint SetWatchpoint(uint address, int length = 1, string space = "m68k", string access = "write")
    {
        space = NormalizeSpace(space);
        access = access.ToLowerInvariant();
        ValidateRange(space, address, length);
        if (access is not ("read" or "write" or "readwrite"))
            throw new ArgumentException("Access must be read, write or readwrite.");
        if (space is "vram" or "cram" or "vsram" or "vdp" or "audio" && access != "write")
            throw new ArgumentException($"Space '{space}' supports write watchpoints only.");

        var wp = new Watchpoint(nextId++, space, address, address + (uint)length - 1, access);
        watchpoints[wp.Id] = wp;
        monitor.SetWatchpoints(watchpoints.Values);
        return wp;
    }

    public bool ClearWatchpoint(int id)
    {
        var removed = watchpoints.Remove(id);
        monitor.SetWatchpoints(watchpoints.Values);
        return removed;
    }

    public Watchpoint[] ListWatchpoints() => watchpoints.Values.OrderBy(w => w.Id).ToArray();

    public DisassembledInstruction[] Disassemble(uint address, int count = 16, string cpu = "m68k")
    {
        if (count is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(count), "Count must be 1..256.");
        cpu = cpu.ToLowerInvariant();
        return cpu switch
        {
            "m68k" => Disassembler.DisassembleM68k(Machine.PeekM68k, address, count),
            "z80" => Disassembler.DisassembleZ80(Machine.PeekZ80, (ushort)address, count),
            _ => throw new ArgumentException("CPU must be m68k or z80.")
        };
    }

    public void SetController(string buttons = "", int player = 1) => Machine.SetController(buttons, player);

    public RunResult StepInstruction(int count = 1, CancellationToken cancellationToken = default)
    {
        if (count is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(count), "Count must be 1..10000.");
        return RunLoop(maxInstructions: count, maxCycles: long.MaxValue, targetFrames: null, honorBreakpoints: false,
            stopCondition: null, cancellationToken: cancellationToken);
    }

    public RunResult StepOver(int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
    {
        var m = Machine;
        uint pc = m.Core.MainCpu.PC & 0x00FF_FFFFu;
        ushort op = (ushort)((m.PeekM68k(pc) << 8) | m.PeekM68k((pc + 1) & 0x00FF_FFFFu));
        bool isCall = (op & 0xFFC0) == 0x4E80 || (op & 0xFF00) == 0x6100; // JSR or BSR
        if (!isCall) return StepInstruction(1, cancellationToken);

        uint returnPc = (pc + (uint)Disassembler.M68kInstructionLength(m.PeekM68k, pc)) & 0x00FF_FFFFu;
        uint startSp = m.Core.MainCpu.A[7];
        return RunLoop(maxInstructions, 50_000_000, null, honorBreakpoints: true,
            stopCondition: () => (m.Core.MainCpu.PC & 0x00FF_FFFFu) == returnPc && m.Core.MainCpu.A[7] >= startSp,
            cancellationToken: cancellationToken, stopAfterFirst: true);
    }

    public RunResult StepOut(int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
    {
        var m = Machine;
        uint startSp = m.Core.MainCpu.A[7];
        uint returnPc = ((uint)m.PeekM68k(startSp) << 24)
                      | ((uint)m.PeekM68k(startSp + 1) << 16)
                      | ((uint)m.PeekM68k(startSp + 2) << 8)
                      | m.PeekM68k(startSp + 3);
        returnPc &= 0x00FF_FFFFu;
        return RunLoop(maxInstructions, 50_000_000, null, honorBreakpoints: true,
            stopCondition: () => (m.Core.MainCpu.PC & 0x00FF_FFFFu) == returnPc && m.Core.MainCpu.A[7] >= startSp + 4,
            cancellationToken: cancellationToken, stopAfterFirst: true);
    }

    public RunResult Continue(int maxInstructions = 1_000_000, long maxCycles = 50_000_000, CancellationToken cancellationToken = default)
    {
        if (maxInstructions is < 1 or > 50_000_000) throw new ArgumentOutOfRangeException(nameof(maxInstructions));
        if (maxCycles is < 1 or > 500_000_000) throw new ArgumentOutOfRangeException(nameof(maxCycles));
        return RunLoop(maxInstructions, maxCycles, null, honorBreakpoints: true, stopCondition: null, cancellationToken: cancellationToken);
    }

    public RunResult RunUntilCondition(string expression, int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
    {
        if (maxInstructions is < 1 or > 50_000_000) throw new ArgumentOutOfRangeException(nameof(maxInstructions));
        var parsed = Condition.Parse(expression);
        var compiled = CompileCondition(Machine, parsed);
        return RunLoop(maxInstructions, 50_000_000, null, honorBreakpoints: true, stopCondition: compiled, cancellationToken: cancellationToken);
    }

    public RunResult RunFrame(int frames = 1, CancellationToken cancellationToken = default)
    {
        if (frames is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(frames), "Frames must be 1..600.");
        return RunLoop(long.MaxValue, long.MaxValue, targetFrames: frames, honorBreakpoints: true, stopCondition: null, cancellationToken: cancellationToken);
    }

    public RunResult RunInputTimeline(InputSegment[] segments, bool release = true, CancellationToken cancellationToken = default)
    {
        if (segments.Length is < 1 or > 120) throw new ArgumentException("Timeline must have 1..120 segments.");
        var total = segments.Sum(s => s.Frames);
        if (total is < 1 or > 600 || segments.Any(s => s.Frames < 1))
            throw new ArgumentException("Timeline segments must have positive frames totaling <=600.");

        long totalInstr = 0, totalCycles = 0, totalFrames = 0;
        RunResult? last = null;
        try
        {
            foreach (var seg in segments)
            {
                Machine.SetController(seg.Buttons, seg.Player);
                last = RunFrame(seg.Frames, cancellationToken);
                totalInstr += last.InstructionsExecuted;
                totalCycles += last.CyclesExecuted;
                totalFrames += last.FramesExecuted;
                if (last.Reason != "frames_completed") break;
            }
        }
        finally
        {
            if (release) Machine.ReleaseAllControllers();
        }
        return last! with { InstructionsExecuted = totalInstr, CyclesExecuted = totalCycles, FramesExecuted = totalFrames, State = GetState() };
    }

    public byte[] CaptureScreen()
    {
        var (rgb, w, h) = Machine.CaptureScreenRgb();
        return PngEncoder.EncodeRgb24Bytes(rgb, w, h);
    }

    public uint[] ReadScreenRegion(int x, int y, int width, int height)
    {
        var (rgb, sw, sh) = Machine.CaptureScreenRgb();
        if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > sw || y + height > sh)
            throw new ArgumentOutOfRangeException(nameof(x), $"Region exceeds active screen ({sw}x{sh}).");
        var pixels = new uint[width * height];
        for (var row = 0; row < height; row++)
        {
            for (var col = 0; col < width; col++)
            {
                int idx = ((y + row) * sw + (x + col)) * 3;
                pixels[row * width + col] = ((uint)rgb[idx] << 16) | ((uint)rgb[idx + 1] << 8) | rgb[idx + 2];
            }
        }
        return pixels;
    }

    public object[] DumpPalette() => ChipInspection.DumpPalette(Machine.Core.Vdp);
    public SpriteInfo[] DumpSprites() => ChipInspection.DumpSprites(Machine.Core.Vdp, Machine.IsPal);
    public TileInfo[] DumpTilemap(string plane = "a") => ChipInspection.DumpTilemap(Machine.Core.Vdp, Machine.IsPal, plane);
    public byte[] CaptureTilemap(string plane = "a") => ChipInspection.CaptureTilemapPng(Machine.Core.Vdp, Machine.IsPal, plane);
    public byte[] DumpTileset(int start = 0, int count = 256, int palette = 0) => ChipInspection.DumpTilesetPng(Machine.Core.Vdp, start, count, palette);

    public ObservedExecution ObserveExecution(int frames = 60, int sampleEvery = 1, uint[]? addresses = null, CancellationToken cancellationToken = default)
    {
        if (frames is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(frames), "Frames must be 1..600.");
        if (sampleEvery is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(sampleEvery));
        if (addresses?.Length > 32) throw new ArgumentException("At most 32 memory probe addresses are supported.");

        var samples = new List<Observation>();
        long totalInstr = 0, totalCycles = 0, totalFrames = 0;
        RunResult? last = null;
        for (var i = 1; i <= frames; i++)
        {
            last = RunFrame(1, cancellationToken);
            totalInstr += last.InstructionsExecuted;
            totalCycles += last.CyclesExecuted;
            totalFrames += last.FramesExecuted;
            if (i % sampleEvery == 0 || last.Reason != "frames_completed")
            {
                var mem = (addresses ?? []).Select(a => ReadMemory(a, 1, "m68k")).ToArray();
                var (rgb, _, _) = Machine.CaptureScreenRgb();
                var hash = Convert.ToHexStringLower(SHA256.HashData(rgb));
                samples.Add(new(Machine.Frames, ReadRegisters(), ReadZ80Registers(), ReadVdpState(), ReadPsgState(), ReadFmState(), mem, hash));
            }
            if (last.Reason != "frames_completed") break;
        }
        return new(samples.ToArray(), last! with { InstructionsExecuted = totalInstr, CyclesExecuted = totalCycles, FramesExecuted = totalFrames });
    }

    public WriteTrace TraceWrites(string space = "audio", int frames = 1, int maxEntries = 4096,
        CancellationToken cancellationToken = default, bool fmOnly = false, bool psgOnly = false)
    {
        space = NormalizeSpace(space);
        ValidateRange(space, 0, 1);
        if (frames is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(frames), "Frames must be 1..600.");
        if (maxEntries is < 1 or > 16384) throw new ArgumentOutOfRangeException(nameof(maxEntries), "maxEntries must be 1..16384.");

        monitor.BeginTrace(space, maxEntries, fmOnly, psgOnly);
        try
        {
            var result = RunFrame(frames, cancellationToken);
            return new(monitor.EndTrace(), monitor.TraceTruncated, result);
        }
        catch
        {
            monitor.EndTrace();
            throw;
        }
    }

    public BusAccess? FindLastWriter(uint address, string space = "m68k")
    {
        space = NormalizeSpace(space);
        ValidateRange(space, address, 1);
        return monitor.FindLastWriter(space, address);
    }

    public object SetAudioChannel(string channel, bool enabled, string chip = "fm")
    {
        var m = Machine;
        chip = chip.ToLowerInvariant();
        channel = channel.Trim().ToLowerInvariant();
        if (chip is "fm" or "ym2612")
        {
            int idx = channel switch
            {
                "1" or "fm1" => 0, "2" or "fm2" => 1, "3" or "fm3" => 2,
                "4" or "fm4" => 3, "5" or "fm5" => 4, "6" or "fm6" or "dac" => 5,
                _ => throw new ArgumentException("YM2612 channel must be 1..6 (or fm1..fm6, dac).")
            };
            m.Core.Ym2612.SetChannelMuted(idx, !enabled);
            return new { Chip = "ym2612", Channel = idx + 1, Enabled = enabled, Muted = m.Core.Ym2612.MutedChannels() };
        }
        if (chip == "psg")
        {
            int idx = channel switch
            {
                "1" or "tone1" => 0, "2" or "tone2" => 1, "3" or "tone3" => 2, "4" or "noise" => 3,
                _ => throw new ArgumentException("PSG channel must be 1..4 (or tone1..tone3, noise).")
            };
            m.Core.Psg.SetChannelMuted(idx, !enabled);
            return new { Chip = "psg", Channel = idx + 1, Enabled = enabled, Muted = m.Core.Psg.MutedChannels() };
        }
        throw new ArgumentException("Chip must be fm (or ym2612) or psg.");
    }

    public AudioCapture CaptureAudio(int frames = 60, CancellationToken cancellationToken = default)
    {
        if (frames is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(frames), "Frames must be 1..600.");
        var m = Machine;
        m.BeginAudioCapture();
        RunResult result;
        short[] samples;
        try
        {
            result = RunFrame(frames, cancellationToken);
        }
        finally
        {
            samples = m.EndAudioCapture();
        }
        var wav = WavEncoder.Encode(samples, AudioConstants.DefaultSampleRate, AudioConstants.StereoChannels);
        int peak = 0;
        double sumSq = 0;
        foreach (var s in samples)
        {
            int a = Math.Abs((int)s);
            if (a > peak) peak = a;
            sumSq += (double)s * s;
        }
        double rms = samples.Length == 0 ? 0.0 : Math.Sqrt(sumSq / samples.Length);
        return new(wav, samples, Math.Round(rms, 2), peak, result);
    }

    public byte[] SaveState() => MachineSnapshot.Save(Machine, romHash!);

    public SessionState LoadState(byte[] data)
    {
        MachineSnapshot.Load(Machine, romHash!, data);
        monitor.ClearLastWriters();
        lastBreakpoint = null;
        return GetState();
    }

    public SymbolInfo[] LoadSymbols(string path)
    {
        _ = Machine;
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("Symbol file not found.", full);
        var loaded = new Dictionary<string, SymbolInfo>(StringComparer.Ordinal);
        foreach (var raw in File.ReadLines(full))
        {
            var line = raw.Split([';', '#'])[0].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string cpu = "m68k";
            string addrText = parts[0];
            if (addrText.Contains(':'))
            {
                var pair = addrText.Split(':', 2);
                cpu = pair[0].ToLowerInvariant() is "z80" ? "z80" : "m68k";
                addrText = pair[1];
            }
            if (!uint.TryParse(addrText.TrimStart('$').Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var addr))
                continue;
            var name = parts[1];
            loaded[name] = new(name, cpu, addr);
        }
        symbols.Clear();
        foreach (var kv in loaded) symbols[kv.Key] = kv.Value;
        return symbols.Values.OrderBy(s => s.Address).ToArray();
    }

    public SymbolInfo ResolveSymbol(string name)
        => symbols.TryGetValue(name, out var info) ? info : throw new KeyNotFoundException($"Unknown symbol: {name}.");

    public MemoryBlock ReadSymbol(string name, int length = 1)
    {
        var sym = ResolveSymbol(name);
        return ReadMemory(sym.Address, length, sym.Cpu);
    }

    private sealed record CompiledBreakpoint(int Id, string Cpu, uint Address, Func<bool>? Condition);

    private CompiledBreakpoint[] GetCompiledBreakpoints(MegaDriveMachine m)
    {
        if (compiledBreakpoints is { } cached && ReferenceEquals(cached.Machine, m))
            return cached.Breakpoints;
        var list = breakpoints.Values.Select(bp => new CompiledBreakpoint(
            bp.Id, bp.Cpu, bp.Address,
            conditions.TryGetValue(bp.Id, out var c) ? CompileCondition(m, c) : null)).ToArray();
        compiledBreakpoints = (m, list);
        return list;
    }

    private static Func<bool> CompileCondition(MegaDriveMachine m, Condition c) => c.Compile(name => name switch
    {
        "D0" => () => m.Core.MainCpu.D[0], "D1" => () => m.Core.MainCpu.D[1],
        "D2" => () => m.Core.MainCpu.D[2], "D3" => () => m.Core.MainCpu.D[3],
        "D4" => () => m.Core.MainCpu.D[4], "D5" => () => m.Core.MainCpu.D[5],
        "D6" => () => m.Core.MainCpu.D[6], "D7" => () => m.Core.MainCpu.D[7],
        "A0" => () => m.Core.MainCpu.A[0], "A1" => () => m.Core.MainCpu.A[1],
        "A2" => () => m.Core.MainCpu.A[2], "A3" => () => m.Core.MainCpu.A[3],
        "A4" => () => m.Core.MainCpu.A[4], "A5" => () => m.Core.MainCpu.A[5],
        "A6" => () => m.Core.MainCpu.A[6], "A7" or "SP" => () => m.Core.MainCpu.A[7],
        "PC" => () => m.Core.MainCpu.PC & 0x00FF_FFFFu,
        "SR" => () => m.Core.MainCpu.SR,
        "USP" => () => m.Core.MainCpu.USP,
        "Z80.A" => () => m.Core.Z80.A, "Z80.F" => () => m.Core.Z80.F,
        "Z80.B" => () => m.Core.Z80.B, "Z80.C" => () => m.Core.Z80.C,
        "Z80.D" => () => m.Core.Z80.D, "Z80.E" => () => m.Core.Z80.E,
        "Z80.H" => () => m.Core.Z80.H, "Z80.L" => () => m.Core.Z80.L,
        "Z80.AF" => () => (uint)((m.Core.Z80.A << 8) | m.Core.Z80.F),
        "Z80.BC" => () => (uint)((m.Core.Z80.B << 8) | m.Core.Z80.C),
        "Z80.DE" => () => (uint)((m.Core.Z80.D << 8) | m.Core.Z80.E),
        "Z80.HL" => () => (uint)((m.Core.Z80.H << 8) | m.Core.Z80.L),
        "Z80.IX" => () => m.Core.Z80.IX, "Z80.IY" => () => m.Core.Z80.IY,
        "Z80.SP" => () => m.Core.Z80.SP, "Z80.PC" => () => m.Core.Z80.PC,
        "SCANLINE" => () => m.Core.Vdp.CurrentScanline,
        "FRAME" => () => m.Frames,
        _ => throw new ArgumentException($"Unknown condition register: {name}.")
    }, m.PeekM68k);

    private RunResult RunLoop(long maxInstructions, long maxCycles, int? targetFrames, bool honorBreakpoints,
        Func<bool>? stopCondition, CancellationToken cancellationToken, bool stopAfterFirst = false)
    {
        var m = Machine;
        var bps = honorBreakpoints ? GetCompiledBreakpoints(m) : [];
        var hasM68kBp = bps.Any(b => b.Cpu == "m68k");
        var hasZ80Bp = bps.Any(b => b.Cpu == "z80");

        // Fast whole-frame path when running frames without breakpoints, watchpoints or conditions.
        bool canRunFastFrames = targetFrames != null && !hasM68kBp && !hasZ80Bp && !monitor.HasWatchpoints && stopCondition == null;
        monitor.ClearHit();
        m.AttachMonitor(monitor, fastFrameMode: canRunFastFrames);

        long startInstr = m.Instructions;
        long startCycles = m.Cycles;
        long startFrames = m.Frames;
        var sw = RunTimeLimit != null ? Stopwatch.StartNew() : null;
        int? skipBp = lastBreakpoint;
        lastBreakpoint = null;
        int? hitBp = null;
        string reason = "completed";

        // Optional Z80 breakpoint trap during instruction execution.
        int? z80HitBp = null;
        if (hasZ80Bp)
        {
            m.Core.Z80InstructionObserver = t =>
            {
                if (z80HitBp != null) return;
                foreach (var bp in bps)
                {
                    if (bp.Cpu == "z80" && bp.Address == t.Pc && bp.Id != skipBp && (bp.Condition == null || bp.Condition()))
                    {
                        z80HitBp = bp.Id;
                        break;
                    }
                }
            };
        }

        try
        {
            if (canRunFastFrames)
            {
                for (var f = 0; f < targetFrames!.Value; f++)
                {
                    if (cancellationToken.IsCancellationRequested) { reason = "cancelled"; break; }
                    if (sw != null && sw.Elapsed > RunTimeLimit) { reason = "time_limit"; break; }
                    m.RunWholeFrameFast();
                }
                if (reason == "completed") reason = "frames_completed";
            }
            else
            {
                long executed = 0;
                long cyclesExecuted = 0;
                int framesDone = 0;
                while (true)
                {
                    if (cancellationToken.IsCancellationRequested) { reason = "cancelled"; break; }
                    if (sw != null && (executed & 0x3FF) == 0 && sw.Elapsed > RunTimeLimit) { reason = "time_limit"; break; }

                    if (hasM68kBp && (executed > 0 || skipBp == null))
                    {
                        uint pc = m.Core.MainCpu.PC & 0x00FF_FFFFu;
                        foreach (var bp in bps)
                        {
                            if (bp.Cpu == "m68k" && bp.Address == pc && bp.Id != skipBp && (bp.Condition == null || bp.Condition()))
                            {
                                hitBp = bp.Id;
                                lastBreakpoint = bp.Id;
                                reason = "breakpoint";
                                break;
                            }
                        }
                        if (hitBp != null) break;
                    }
                    skipBp = null;

                    if (stopCondition != null && (!stopAfterFirst || executed > 0) && stopCondition())
                    {
                        reason = "condition";
                        break;
                    }

                    if (executed >= maxInstructions) { reason = "instruction_limit"; break; }
                    if (cyclesExecuted >= maxCycles) { reason = "cycle_limit"; break; }

                    int stepCycles = m.StepInstruction(out bool frameCompleted);
                    executed++;
                    cyclesExecuted += stepCycles;
                    if (frameCompleted) framesDone++;

                    if (monitor.HitWatchpointId != null)
                    {
                        reason = "watchpoint";
                        break;
                    }
                    if (z80HitBp != null)
                    {
                        hitBp = z80HitBp;
                        lastBreakpoint = z80HitBp;
                        reason = "breakpoint";
                        break;
                    }
                    if (targetFrames != null && framesDone >= targetFrames.Value)
                    {
                        reason = "frames_completed";
                        break;
                    }
                }
            }
        }
        finally
        {
            m.Core.Z80InstructionObserver = null;
            m.AttachMonitor(null, fastFrameMode: true);
        }

        return new(
            reason,
            m.Instructions - startInstr,
            m.Cycles - startCycles,
            m.Frames - startFrames,
            hitBp,
            monitor.HitWatchpointId,
            monitor.HitAccess,
            GetState());
    }
}
