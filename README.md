# Zafiro.MegaDrive.Debug

A .NET 10 Sega Mega Drive / Genesis debugging MCP, in the style of the sibling
Game Boy, NES and Master System / Game Gear servers. It runs headlessly over stdio
and is **fully managed**: no native libraries, external emulators, SDL, OpenGL or
BIOS are required, so the same build runs on Linux, Windows and macOS.

The emulation core is vendored C# from [mdSharp](https://github.com/PaulMDemers/mdSharp)
(MIT licensed), covering the Motorola 68000, Zilog Z80, VDP, SN76489 PSG,
YM2612 FM/DAC, cartridge SRAM/EEPROM and SVP.

## Install

Once published to NuGet as `Zafiro.MegaDrive.Debug.Mcp`, MCP clients can run it
through `dnx`:

```json
{
  "mcpServers": {
    "megadrive_debug": {
      "command": "dnx",
      "args": ["Zafiro.MegaDrive.Debug.Mcp", "--yes"]
    }
  }
}
```

Or install it globally and use the `zafiro-megadrive-debug-mcp` command:

```bash
dotnet tool install -g Zafiro.MegaDrive.Debug.Mcp
```

Diagnostics use stderr exclusively. Every request is serialized, and execution
always returns to a paused machine, reporting actual frames, instructions, cycles
and stop reason.

## Use the emulator from .NET code

The emulation core and debug session are packaged as `Zafiro.MegaDrive.Debug.Emulator`
and `Zafiro.MegaDrive.Debug.Core`, so tests and tools (such as SoulRipper) can
drive ROMs headlessly in process without the MCP server:

```csharp
var session = new Zafiro.MegaDrive.Debug.Emulator.MegaDriveDebugSession();
session.LoadRomBytes(rom, standard: "ntsc");
session.SetController("start");
session.RunFrame(60);
var wram = session.ReadMemory(0xFF0000, 16, space: "m68k");
var png = session.CaptureScreen();
```

## Build from source

Requires the .NET 10 SDK.

```bash
dotnet build Zafiro.MegaDrive.Debug.slnx -c Release
dotnet test Zafiro.MegaDrive.Debug.slnx -c Release
```

To point an MCP client at a local build:

```json
{
  "mcpServers": {
    "megadrive_debug": {
      "command": "dotnet",
      "args": ["/absolute/path/to/Zafiro.MegaDrive.Debug/src/Zafiro.MegaDrive.Debug.Mcp/bin/Release/net10.0/Zafiro.MegaDrive.Debug.Mcp.dll"]
    }
  }
}
```

## Capabilities

| Area | Behavior |
| --- | --- |
| Systems | Sega Mega Drive / Genesis (NTSC/PAL auto-detected from header or overridden); `.md`, `.bin`, `.gen`, `.smd` and `.zip` |
| CPUs | Motorola 68000 (`D0-D7`, `A0-A7`, `PC`, `SR`, `USP`) and Zilog Z80 (`AF..IY`, `SP`, `PC`, bus/reset lines); disassembly for both |
| Stepping & traps | Instruction step, step over (`JSR`/`BSR`), step out, conditional breakpoints (68000 and Z80), read/write watchpoints |
| Memory | Side-effect-free reads/writes across `m68k`, `wram`, `z80`, `z80ram`, `vram`, `cram`, `vsram`, `vdp`, `rom`, `cartram` |
| Observation | Correlated 68000/Z80/VDP/PSG/YM2612/memory/screen-hash sampling; write traces with CPU, PC and exact master cycle; last writer |
| Graphics | Screen PNG, screen regions, 64-color CRAM palette, Plane A/B/Window tilemaps (decoded + PNG), SAT sprites, 4bpp tileset PNG |
| Sound | YM2612 FM/DAC and SN76489 PSG inspection, per-channel muting, mixed stereo PCM16 WAV at 44.1 kHz, exact-cycle FM/PSG write traces |
| Input | 3-button and 6-button controllers (`up down left right a b c start x y z mode`), deterministic input timelines |
| Snapshots & symbols | Version-bound complete state snapshots (`.mdstate` / base64), symbol files (`ADDR Name` or `cpu:ADDR Name`) |

## License

MIT. Vendored mdSharp code keeps its MIT notice; see
[third-party notices](THIRD-PARTY-NOTICES.md).
