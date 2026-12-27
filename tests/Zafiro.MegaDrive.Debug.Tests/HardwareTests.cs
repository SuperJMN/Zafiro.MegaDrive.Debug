using Zafiro.MegaDrive.Debug.Emulator;

namespace Zafiro.MegaDrive.Debug.Tests;

public sealed class HardwareTests
{
    [Theory]
    [InlineData(256)]
    [InlineData(320)]
    public void Screen_and_region_keep_both_edges_of_the_active_picture(int width)
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");
        session.RunFrame(2);
        var machine = session.CurrentMachine!;
        var vdp = machine.Core.Vdp;
        vdp.WriteControlPort((ushort)(width == 256 ? 0x8C00 : 0x8C81));
        vdp.WriteControlPort(0x8230); // plane A at C000
        vdp.WriteControlPort(0x9001); // 64 columns
        vdp.WriteControlPort(0xC004);
        vdp.WriteControlPort(0);
        vdp.WriteDataPort(0x000E); // red
        vdp.WriteDataPort(0x0E00); // blue
        // Tile 1 puts red at the very left and blue at the very right, over green.
        vdp.WriteControlPort(0x4020);
        vdp.WriteControlPort(0);
        vdp.WriteDataPort(0x2000);
        vdp.WriteDataPort(0x0003);
        foreach (int column in new[] { 0, width / 8 - 1 })
        {
            vdp.WriteControlPort((ushort)(0x4000 + 2 * column));
            vdp.WriteControlPort(3);
            vdp.WriteDataPort(1);
        }
        session.RunFrame(2);

        var picture = machine.CaptureScreenRgb();
        Assert.Equal(width, picture.Width);
        Assert.Equal(new byte[] { 255, 0, 0 }, picture.Rgb[..3]);
        Assert.Equal(new byte[] { 0, 0, 255 }, picture.Rgb[(3 * width - 3)..(3 * width)]);
        Assert.Equal(0xFF0000u, Assert.Single(session.ReadScreenRegion(0, 0, 1, 1)));
        Assert.Equal(0x0000FFu, Assert.Single(session.ReadScreenRegion(width - 1, 0, 1, 1)));
    }

    [Fact]
    public void Vdp_screen_palette_tileset_and_tilemap_render_valid_pngs()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");
        session.RunFrame(2);

        var vdp = session.ReadVdpState();
        Assert.True(vdp.DisplayEnabled);

        var screenPng = session.CaptureScreen();
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], screenPng[..4]);

        // Backdrop color 1 was written as 0x00E0 (bright green), so pixel (0,0) has high green channel.
        var px = session.ReadScreenRegion(0, 0, 2, 2);
        Assert.Equal(4, px.Length);
        byte g = (byte)((px[0] >> 8) & 0xFF);
        Assert.True(g > 0xC0, $"Expected green backdrop, got 0x{px[0]:X6}");

        var palette = session.DumpPalette();
        Assert.Equal(64, palette.Length);

        var tilemapPng = session.CaptureTilemap("a");
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], tilemapPng[..4]);

        var tilesetPng = session.DumpTileset(0, 16, 0);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], tilesetPng[..4]);
    }

    [Fact]
    public void Traces_fm_and_psg_writes_from_68k_and_z80_and_captures_audio()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");

        var fmTrace = session.TraceWrites("audio", frames: 1, fmOnly: true);
        Assert.NotEmpty(fmTrace.Writes);
        Assert.Contains(fmTrace.Writes, w => w.Chip == "ym2612" && w.Source == "m68k" && w.Register == 0x28 && w.Value == 0xF0);
        Assert.Contains(fmTrace.Writes, w => w.Chip == "ym2612" && w.Source == "z80" && w.Register == 0x2A && w.Value == 0x80 && w.PC == 0x000C);

        // Z80 program wrote 0x42 to Z80 RAM 0x0100.
        Assert.Equal(0x42, session.ReadMemory(0x0100, 1, "z80ram").Bytes[0]);

        var fmState = session.ReadFmState();
        Assert.Equal(6, fmState.Channels.Length);
        Assert.Equal(0xF0 >> 4, fmState.Channels[0].KeyOn);

        var psgState = session.ReadPsgState();
        Assert.Equal(0, psgState.Attenuation[0]);

        var audio = session.CaptureAudio(frames: 2);
        Assert.True(audio.Peak > 0, "Expected audible PSG/FM mix.");
        Assert.Equal("RIFF"u8.ToArray(), audio.Wav[..4]);

        // Muting all active channels silences audio output after the output low-pass/bass-shelf filter decays.
        for (int ch = 1; ch <= 6; ch++) session.SetAudioChannel(ch.ToString(), false, "fm");
        for (int ch = 1; ch <= 4; ch++) session.SetAudioChannel(ch.ToString(), false, "psg");
        _ = session.CaptureAudio(frames: 4); // drain IIR filter tail
        var muted = session.CaptureAudio(frames: 2);
        Assert.True(muted.Peak < 64, $"Expected muted audio to decay to near silence (unmuted={audio.Peak}, muted={muted.Peak}).");
    }

    [Fact]
    public void Z80_breakpoint_and_input_timeline_work()
    {
        var session = new MegaDriveDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(TestRom.DisplayAndSound(), "ntsc");
        var zbp = session.SetBreakpoint(0x000F, cpu: "z80");

        var res = session.RunFrame(2);
        Assert.Equal("breakpoint", res.Reason);
        Assert.Equal(zbp.Id, res.BreakpointId);
        session.ClearBreakpoint(zbp.Id);

        var timeline = session.RunInputTimeline([new(1, "start a"), new(1, "x y mode")]);
        Assert.Equal("frames_completed", timeline.Reason);
        Assert.Equal(2, timeline.FramesExecuted);
        Assert.True(session.CurrentMachine!.Core.Bus.Controller1.SixButtonEnabled);
    }
}
