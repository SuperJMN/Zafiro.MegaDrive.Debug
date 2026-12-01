# Third-party notices

## mdSharp

- Author: Paul Demers.
- Source: https://github.com/PaulMDemers/mdSharp
- Vendored revision: `2758fa1d68a3773a403e41d53a6b82e9aadac1b9`.
- License: MIT, copyright (c) 2026 Paul Demers.
- Files: `src/Zafiro.MegaDrive.Debug.Emulator/Vendor/MdSharp/`.
- Complete license: `src/Zafiro.MegaDrive.Debug.Emulator/Vendor/MdSharp/LICENSE.txt`, also packed
  as `MDSHARP-LICENSE.txt` in the NuGet packages.

Only `MdSharp.Core` is vendored; its WinForms desktop frontend, CLI runner and Pico tooling are excluded.

Adaptations:

- Mark `MegaDrive`, `GenesisBus`, `Vdp`, `Ym2612`, `Psg`, `M68kCpu`, `Z80Core` as `partial` so debugger hooks and accessors live cleanly in separate files.
- Report `CurrentZ80Pc` (instead of `0`) on Z80-originated `AudioObserver` events and expose optional zero-overhead Z80 memory read/write observers and VDP VRAM/CRAM/VSRAM write observers.
- Allow disabling M68k loop fast-paths while breakpoints, watchpoints, conditions or traces are active, and support resumable mid-frame single-instruction stepping.
- Expose side-effect-free debugger read/write helpers for Work RAM, Z80 RAM, VRAM, CRAM, VSRAM and VDP registers, plus per-channel audio muting on YM2612 and PSG.
- Fix SMD ROM detection (`0xAA 0xBB` header magic and interleaved `SEGA` signature) and strip uninterleaved 512-byte copier headers.

## Zafiro.MasterSystem.Debug / Zafiro.Nes.Debug

The PNG and WAV encoders and MCP tool conventions follow the sibling `Zafiro.MasterSystem.Debug` and `Zafiro.Nes.Debug` projects by José Manuel Nieto (@SuperJMN), under the MIT license.

No commercial ROMs or ROM-derived graphics/audio are distributed with the source or packages.
