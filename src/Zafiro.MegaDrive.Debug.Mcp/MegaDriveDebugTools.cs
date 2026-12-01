using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Zafiro.MegaDrive.Debug.Core;
using Zafiro.MegaDrive.Debug.Emulator;

namespace Zafiro.MegaDrive.Debug.Mcp;

[McpServerToolType]
public static class MegaDriveDebugTools
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // All calls, including images and snapshots, see an atomic paused machine state.
    private static CallToolResult Call(MegaDriveDebugSession session, Func<object?> operation)
    {
        lock (session.SyncRoot)
        {
            try
            {
                var result = operation();
                if (result is ContentBlock content) return new() { Content = [content] };
                return new() { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, Json) }] };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException or FormatException or OverflowException or JsonException
                or NotSupportedException or KeyNotFoundException)
            {
                return new()
                {
                    IsError = true,
                    Content =
                    [
                        new TextContentBlock
                        {
                            Text = JsonSerializer.Serialize(new
                            {
                                Error = new
                                {
                                    Code = ex is InvalidOperationException ? "invalid_state" : ex is NotSupportedException ? "not_supported" : "invalid_request",
                                    Message = ex.Message
                                }
                            }, Json)
                        }
                    ]
                };
            }
        }
    }

    private static uint Address(string text) => Condition.Address(text);
    private static byte[] HexBytes(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
    private static object Png(byte[] bytes, string? path) => path == null ? ImageContentBlock.FromBytes(bytes, "image/png") : Artifacts.Write(path, ".png", bytes);

    [McpServerTool(Name = "load_rom", Destructive = false)]
    [Description("Loads a local .md/.bin/.gen/.smd ROM or ZIP with one ROM. Standard: auto (from header), ntsc or pal. Resets debug configuration.")]
    public static CallToolResult LoadRom(MegaDriveDebugSession session, string path, string standard = "auto")
        => Call(session, () => session.LoadRom(path, standard));

    [McpServerTool(Name = "get_state", ReadOnly = true, Destructive = false)]
    [Description("Reads ROM identity, cartridge header, timing, frame/cycle/instruction counters, 68000 and Z80 registers and VDP state without running the machine.")]
    public static CallToolResult GetState(MegaDriveDebugSession session) => Call(session, session.GetState);

    [McpServerTool(Name = "reset", Destructive = false)]
    [Description("Deterministically resets 68000, Z80, VDP, PSG and YM2612. Preserves cartridge SRAM and breakpoints/watchpoints; clears writer history.")]
    public static CallToolResult Reset(MegaDriveDebugSession session) => Call(session, session.Reset);

    [McpServerTool(Name = "read_registers", ReadOnly = true, Destructive = false)]
    [Description("Reads Motorola 68000 D0-D7, A0-A7/SP, PC, SR, USP, flags and STOP state.")]
    public static CallToolResult ReadRegisters(MegaDriveDebugSession session) => Call(session, session.ReadRegisters);

    [McpServerTool(Name = "read_z80_registers", ReadOnly = true, Destructive = false)]
    [Description("Reads Z80 primary/alternate registers, interrupt flip-flops, mode, HALT, BusRequested and ResetAsserted lines.")]
    public static CallToolResult ReadZ80Registers(MegaDriveDebugSession session) => Call(session, session.ReadZ80Registers);

    [McpServerTool(Name = "step_instruction", Destructive = false)]
    [Description("Executes 1..10000 Motorola 68000 instructions. Ignores execution breakpoints; honors watchpoints. Advances VDP, Z80, PSG and YM2612 with the 68000.")]
    public static CallToolResult StepInstruction(MegaDriveDebugSession session, int count = 1, CancellationToken cancellationToken = default)
        => Call(session, () => session.StepInstruction(count, cancellationToken));

    [McpServerTool(Name = "step_over", Destructive = false)]
    [Description("Steps over 68000 JSR/BSR using return PC and stack depth; honors breakpoints/watchpoints and execution limits.")]
    public static CallToolResult StepOver(MegaDriveDebugSession session, int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
        => Call(session, () => session.StepOver(maxInstructions, cancellationToken));

    [McpServerTool(Name = "step_out", Destructive = false)]
    [Description("Runs to the 32-bit return address at SP (A7) and restored stack depth; bounded to maxInstructions or 50 million cycles.")]
    public static CallToolResult StepOut(MegaDriveDebugSession session, int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
        => Call(session, () => session.StepOut(maxInstructions, cancellationToken));

    [McpServerTool(Name = "continue_until_break", Destructive = false)]
    [Description("Runs until a breakpoint/watchpoint or explicit instruction/cycle/time/cancellation limit. Continues past a breakpoint just hit once.")]
    public static CallToolResult ContinueUntilBreak(MegaDriveDebugSession session, int maxInstructions = 1_000_000, long maxCycles = 50_000_000, CancellationToken cancellationToken = default)
        => Call(session, () => session.Continue(maxInstructions, maxCycles, cancellationToken));

    [McpServerTool(Name = "run_until_condition", Destructive = false)]
    [Description("Runs to a comparison such as D0 == 0x10, PC == 0x000200, [A0] != 0, [0xFF0000] >= 2, Z80.PC == 0x0038, SCANLINE > 224 or FRAME >= 60. Supports == != < <= > >=.")]
    public static CallToolResult RunUntilCondition(MegaDriveDebugSession session, string condition, int maxInstructions = 1_000_000, CancellationToken cancellationToken = default)
        => Call(session, () => session.RunUntilCondition(condition, maxInstructions, cancellationToken));

    [McpServerTool(Name = "run_frame", Destructive = false)]
    [Description("Advances 1..600 completed VDP frames, stopping early on breakpoints/watchpoints or bounds. Reports actual completed frames and stop reason.")]
    public static CallToolResult RunFrame(MegaDriveDebugSession session, int frames = 1, CancellationToken cancellationToken = default)
        => Call(session, () => session.RunFrame(frames, cancellationToken));

    [McpServerTool(Name = "set_breakpoint", Destructive = false)]
    [Description("Adds an execution breakpoint at a 68000 (24-bit) or Z80 (16-bit) address (decimal, 0xHEX or $HEX), optionally conditioned. cpu: m68k (default) or z80.")]
    public static CallToolResult SetBreakpoint(MegaDriveDebugSession session, string address, string? condition = null, string cpu = "m68k")
        => Call(session, () => session.SetBreakpoint(Address(address), condition, cpu));

    [McpServerTool(Name = "clear_breakpoint", Destructive = false)]
    [Description("Removes the breakpoint with the given ID.")]
    public static CallToolResult ClearBreakpoint(MegaDriveDebugSession session, int id) => Call(session, () => new { Removed = session.ClearBreakpoint(id) });

    [McpServerTool(Name = "list_breakpoints", ReadOnly = true, Destructive = false)]
    [Description("Lists configured execution breakpoints.")]
    public static CallToolResult ListBreakpoints(MegaDriveDebugSession session) => Call(session, session.ListBreakpoints);

    [McpServerTool(Name = "set_watchpoint", Destructive = false)]
    [Description("Watches an address or range in m68k/wram/z80/vram/cram/vsram/vdp/audio/io space. Access: read/write/readwrite; VDP/audio direct spaces support writes.")]
    public static CallToolResult SetWatchpoint(MegaDriveDebugSession session, string address, int length = 1, string space = "m68k", string access = "write")
        => Call(session, () => session.SetWatchpoint(Address(address), length, space, access));

    [McpServerTool(Name = "clear_watchpoint", Destructive = false)]
    [Description("Removes a watchpoint by ID.")]
    public static CallToolResult ClearWatchpoint(MegaDriveDebugSession session, int id) => Call(session, () => new { Removed = session.ClearWatchpoint(id) });

    [McpServerTool(Name = "list_watchpoints", ReadOnly = true, Destructive = false)]
    [Description("Lists configured memory and hardware watchpoints.")]
    public static CallToolResult ListWatchpoints(MegaDriveDebugSession session) => Call(session, session.ListWatchpoints);

    [McpServerTool(Name = "read_memory", ReadOnly = true, Destructive = false)]
    [Description("Reads up to 65536 bytes without bus side effects from m68k/wram/z80/z80ram/vram/cram/vsram/vdp/rom/cartram. Returns hex and base64 bytes.")]
    public static CallToolResult ReadMemory(MegaDriveDebugSession session, string address, int length = 64, string space = "m68k")
        => Call(session, () => session.ReadMemory(Address(address), length, space));

    [McpServerTool(Name = "write_memory", Destructive = false)]
    [Description("Writes hex bytes into m68k/wram/z80/z80ram/vram/cram/vsram/vdp/cartram without triggering watchpoints or writer history.")]
    public static CallToolResult WriteMemory(MegaDriveDebugSession session, string address, string hex, string space = "m68k")
        => Call(session, () => session.WriteMemory(Address(address), HexBytes(hex), space));

    [McpServerTool(Name = "disassemble", ReadOnly = true, Destructive = false)]
    [Description("Disassembles 1..256 instructions for cpu m68k (default) or z80 starting at address.")]
    public static CallToolResult Disassemble(MegaDriveDebugSession session, string address, int count = 16, string cpu = "m68k")
        => Call(session, () => session.Disassemble(Address(address), count, cpu));

    [McpServerTool(Name = "set_controller", Destructive = false)]
    [Description("Sets held buttons for player 1/2: up down left right a b c start x y z mode. Using x/y/z/mode enables 6-button mode. Empty releases all buttons for that player.")]
    public static CallToolResult SetController(MegaDriveDebugSession session, string buttons = "", int player = 1)
        => Call(session, () => { session.SetController(buttons, player); return session.GetState(); });

    [McpServerTool(Name = "set_joypad", Destructive = false)]
    [Description("Alias of set_controller, for workflows shared with Game Boy/NES/SMS MCPs.")]
    public static CallToolResult SetJoypad(MegaDriveDebugSession session, string buttons = "", int player = 1) => SetController(session, buttons, player);

    [McpServerTool(Name = "press_buttons", Destructive = false)]
    [Description("Holds buttons for a bounded number of frames, then releases them even if interrupted by a breakpoint.")]
    public static CallToolResult PressButtons(MegaDriveDebugSession session, string buttons, int frames = 1, int player = 1, CancellationToken cancellationToken = default)
        => Call(session, () => session.RunInputTimeline([new(frames, buttons, player)], cancellationToken: cancellationToken));

    [McpServerTool(Name = "run_input_timeline", Destructive = false)]
    [Description("Executes deterministic {frames, buttons, player} segments. 1..120 segments totaling <=600 frames; stops on debug traps and releases controls by default.")]
    public static CallToolResult RunInputTimeline(MegaDriveDebugSession session, InputSegment[] segments, bool release = true, CancellationToken cancellationToken = default)
        => Call(session, () => session.RunInputTimeline(segments, release, cancellationToken));

    [McpServerTool(Name = "read_vdp_state", ReadOnly = true, Destructive = false)]
    [Description("Inspects VDP registers, status, scanline, resolution, plane/SAT/HScroll bases, display, DMA and pending interrupts without acknowledgement.")]
    public static CallToolResult ReadVdpState(MegaDriveDebugSession session) => Call(session, session.ReadVdpState);

    [McpServerTool(Name = "read_ppu_state", ReadOnly = true, Destructive = false)]
    [Description("Compatibility alias for read_vdp_state.")]
    public static CallToolResult ReadPpuState(MegaDriveDebugSession session) => ReadVdpState(session);

    [McpServerTool(Name = "capture_screen", ReadOnly = true, Destructive = false)]
    [Description("Returns the paused active screen as an inline PNG (320x224, 256x224 or PAL 240). Optional new relative .png artifact path under server working directory.")]
    public static CallToolResult CaptureScreen(MegaDriveDebugSession session, string? path = null)
        => Call(session, () => Png(session.CaptureScreen(), path));

    [McpServerTool(Name = "read_screen_region", ReadOnly = true, Destructive = false)]
    [Description("Reads a bounded active-screen rectangle as RGB24 integer pixels without executing.")]
    public static CallToolResult ReadScreenRegion(MegaDriveDebugSession session, int x, int y, int width, int height)
        => Call(session, () => new { X = x, Y = y, Width = width, Height = height, Pixels = session.ReadScreenRegion(x, y, width, height) });

    [McpServerTool(Name = "dump_palette", ReadOnly = true, Destructive = false)]
    [Description("Decodes all 64 CRAM colors (4 palettes x 16 entries) from Genesis BGR333 to RGB24.")]
    public static CallToolResult DumpPalette(MegaDriveDebugSession session) => Call(session, session.DumpPalette);

    [McpServerTool(Name = "dump_sprites", ReadOnly = true, Destructive = false)]
    [Description("Decodes the VDP Sprite Attribute Table link chain (up to 80 sprites in H40 / 64 in H32): coordinates, tile size, pattern, palette, flips, priority and link.")]
    public static CallToolResult DumpSprites(MegaDriveDebugSession session) => Call(session, session.DumpSprites);

    [McpServerTool(Name = "dump_oam", ReadOnly = true, Destructive = false)]
    [Description("Compatibility alias for dump_sprites (Mega Drive sprites reside in VRAM's SAT).")]
    public static CallToolResult DumpOam(MegaDriveDebugSession session) => DumpSprites(session);

    [McpServerTool(Name = "dump_tilemap", ReadOnly = true, Destructive = false)]
    [Description("Decodes a VDP scroll/window plane name table (plane: a, b or window): tile indices, palette, flip flags and priority.")]
    public static CallToolResult DumpTilemap(MegaDriveDebugSession session, string plane = "a") => Call(session, () => session.DumpTilemap(plane));

    [McpServerTool(Name = "capture_tilemap", ReadOnly = true, Destructive = false)]
    [Description("Renders an entire unscrolled VDP plane (a, b or window) as inline PNG, honoring tile flips and palettes. Optional new relative .png artifact.")]
    public static CallToolResult CaptureTilemap(MegaDriveDebugSession session, string plane = "a", string? path = null)
        => Call(session, () => Png(session.CaptureTilemap(plane), path));

    [McpServerTool(Name = "dump_tileset", ReadOnly = true, Destructive = false)]
    [Description("Returns 4bpp VRAM tiles as inline PNG: start 0..2047, count up to remaining tiles, palette 0..3. Optional new relative .png artifact.")]
    public static CallToolResult DumpTileset(MegaDriveDebugSession session, int start = 0, int count = 256, int palette = 0, string? path = null)
        => Call(session, () => Png(session.DumpTileset(start, count, palette), path));

    [McpServerTool(Name = "observe_execution", Destructive = false)]
    [Description("Correlates 68000/Z80/VDP/PSG/YM2612, up to 32 68000 memory probes and screen hash every sampleEvery frames for <=600 frames, honoring all traps.")]
    public static CallToolResult ObserveExecution(MegaDriveDebugSession session, int frames = 60, int sampleEvery = 1, uint[]? addresses = null, CancellationToken cancellationToken = default)
        => Call(session, () => session.ObserveExecution(frames, sampleEvery, addresses, cancellationToken));

    [McpServerTool(Name = "observe_screen", Destructive = false)]
    [Description("Alias of observe_execution; includes screen hashes correlated with 68000, Z80, RAM, VDP, PSG and YM2612.")]
    public static CallToolResult ObserveScreen(MegaDriveDebugSession session, int frames = 60, int sampleEvery = 1, uint[]? addresses = null, CancellationToken cancellationToken = default)
        => ObserveExecution(session, frames, sampleEvery, addresses, cancellationToken);

    [McpServerTool(Name = "trace_writes", Destructive = false)]
    [Description("Traces m68k/wram/z80/vram/cram/vsram/vdp/audio writes for <=600 frames, with writer CPU, PC, master cycle, frame and scanline. Truncates at maxEntries (1..16384).")]
    public static CallToolResult TraceWrites(MegaDriveDebugSession session, string space = "audio", int frames = 1, int maxEntries = 4096, CancellationToken cancellationToken = default)
        => Call(session, () => session.TraceWrites(space, frames, maxEntries, cancellationToken));

    [McpServerTool(Name = "trace_video_writes", Destructive = false)]
    [Description("Traces hardware VRAM writes with PC/cycle/frame/scanline correlation; bounded and breakpoint-aware.")]
    public static CallToolResult TraceVideoWrites(MegaDriveDebugSession session, int frames = 1, int maxEntries = 4096, CancellationToken cancellationToken = default)
        => TraceWrites(session, "vram", frames, maxEntries, cancellationToken);

    [McpServerTool(Name = "trace_psg_writes", Destructive = false)]
    [Description("Traces SN76489 PSG writes from both 68000 and Z80 with exact master cycle, writer CPU/PC, frame and scanline.")]
    public static CallToolResult TracePsgWrites(MegaDriveDebugSession session, int frames = 1, int maxEntries = 4096, CancellationToken cancellationToken = default)
        => Call(session, () => session.TraceWrites("audio", frames, maxEntries, cancellationToken, psgOnly: true));

    [McpServerTool(Name = "trace_fm_writes", Destructive = false)]
    [Description("Traces YM2612 FM/DAC port writes from both 68000 and Z80 with port, register, value, exact master cycle, writer CPU/PC, frame and scanline.")]
    public static CallToolResult TraceFmWrites(MegaDriveDebugSession session, int frames = 1, int maxEntries = 4096, CancellationToken cancellationToken = default)
        => Call(session, () => session.TraceWrites("audio", frames, maxEntries, cancellationToken, fmOnly: true));

    [McpServerTool(Name = "find_last_writer", ReadOnly = true, Destructive = false)]
    [Description("Finds the last CPU-originated write to an address in a space since load/reset/restore. Returns null if none was observed; debugger edits are excluded.")]
    public static CallToolResult FindLastWriter(MegaDriveDebugSession session, string address, string space = "m68k")
        => Call(session, () => session.FindLastWriter(Address(address), space));

    [McpServerTool(Name = "read_psg_state", ReadOnly = true, Destructive = false)]
    [Description("Reads SN76489 PSG tone periods/frequencies, four attenuation levels, noise control/LFSR, sample rate and muted channels.")]
    public static CallToolResult ReadPsgState(MegaDriveDebugSession session) => Call(session, session.ReadPsgState);

    [McpServerTool(Name = "read_fm_state", ReadOnly = true, Destructive = false)]
    [Description("Reads YM2612 status, address latches, DAC enable/sample, timers, port 0/1 registers, per-channel FM parameters and muted channels.")]
    public static CallToolResult ReadFmState(MegaDriveDebugSession session) => Call(session, session.ReadFmState);

    [McpServerTool(Name = "set_audio_channel", Destructive = false)]
    [Description("Enables/mutes a voice in subsequent audio captures. chip fm/ym2612: 1..6 (or fm1..fm6, dac). chip psg: 1..4 (or tone1..tone3, noise).")]
    public static CallToolResult SetAudioChannel(MegaDriveDebugSession session, string channel, bool enabled, string chip = "fm")
        => Call(session, () => session.SetAudioChannel(channel, enabled, chip));

    [McpServerTool(Name = "capture_audio", Destructive = false)]
    [Description("Executes <=600 frames and captures the mixed YM2612 + SN76489 stereo PCM16 WAV at 44100 Hz, honoring traps. Returns base64 WAV or writes a new relative .wav, plus RMS/peak and execution result.")]
    public static CallToolResult CaptureAudio(MegaDriveDebugSession session, int frames = 60, string? path = null, CancellationToken cancellationToken = default)
        => Call(session, () =>
        {
            if (path != null) _ = Artifacts.Resolve(path, ".wav");
            var audio = session.CaptureAudio(frames, cancellationToken);
            return new
            {
                MimeType = "audio/wav",
                SampleRate = 44100,
                Channels = 2,
                SampleValues = audio.Samples.Length,
                audio.Rms,
                audio.Peak,
                audio.Result,
                Artifact = path == null ? null : Artifacts.Write(path, ".wav", audio.Wav),
                WavBase64 = path == null ? Convert.ToBase64String(audio.Wav) : null
            };
        });

    [McpServerTool(Name = "save_state", ReadOnly = true, Destructive = false)]
    [Description("Captures a version-bound complete emulator snapshot including 68000, Z80, VDP, PSG, YM2612, bus, controllers and mid-frame stepping cursor. Returns base64 or writes a new relative .mdstate file.")]
    public static CallToolResult SaveState(MegaDriveDebugSession session, string? path = null)
        => Call(session, () => path == null ? new { StateBase64 = Convert.ToBase64String(session.SaveState()) } : Artifacts.Write(path, ".mdstate", session.SaveState()));

    [McpServerTool(Name = "load_state", Destructive = false)]
    [Description("Restores an emulator snapshot from exactly one of local path or stateBase64. Requires matching ROM hash, standard and version; preserves breakpoints, clears writer history.")]
    public static CallToolResult LoadState(MegaDriveDebugSession session, string? path = null, string? stateBase64 = null)
        => Call(session, () =>
        {
            if ((path == null) == (stateBase64 == null)) throw new ArgumentException("Supply exactly one of path and stateBase64.");
            if (path != null && new FileInfo(path).Length > 16_777_216 || stateBase64?.Length > 22_369_622)
                throw new ArgumentException("Snapshot exceeds 16 MiB.");
            return session.LoadState(path != null ? File.ReadAllBytes(path) : Convert.FromBase64String(stateBase64!));
        });

    [McpServerTool(Name = "load_symbols", Destructive = false)]
    [Description("Loads a local symbol file with hex ADDR Name or CPU:ADDR Name (m68k/z80) lines and ;/# comments. Replaces previous symbols.")]
    public static CallToolResult LoadSymbols(MegaDriveDebugSession session, string path) => Call(session, () => session.LoadSymbols(path));

    [McpServerTool(Name = "resolve_symbol", ReadOnly = true, Destructive = false)]
    [Description("Resolves a loaded symbol's CPU and address.")]
    public static CallToolResult ResolveSymbol(MegaDriveDebugSession session, string name) => Call(session, () => session.ResolveSymbol(name));

    [McpServerTool(Name = "read_symbol", ReadOnly = true, Destructive = false)]
    [Description("Reads memory at a loaded symbol in its target CPU space.")]
    public static CallToolResult ReadSymbol(MegaDriveDebugSession session, string name, int length = 1) => Call(session, () => session.ReadSymbol(name, length));
}
