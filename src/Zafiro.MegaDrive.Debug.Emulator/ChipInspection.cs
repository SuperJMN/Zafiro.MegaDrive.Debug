using MdSharp.Core;
using MdSharp.Core.Audio;
using MdSharp.Core.Cpu.M68k;
using MdSharp.Core.Cpu.Z80;
using MdSharp.Core.Video;
using Zafiro.MegaDrive.Debug.Core;

namespace Zafiro.MegaDrive.Debug.Emulator;

internal static class ChipInspection
{
    public static M68kRegisters InspectM68k(M68kCpu cpu) => new(
        (uint[])cpu.D.Clone(), (uint[])cpu.A.Clone(), cpu.PC & 0x00FF_FFFFu, cpu.SR, cpu.USP, cpu.Stopped, cpu.Cycles);

    public static Z80Registers InspectZ80(Z80Core z80)
    {
        var state = z80.CaptureState();
        return new(
            (ushort)((state.A << 8) | state.F),
            (ushort)((state.B << 8) | state.C),
            (ushort)((state.D << 8) | state.E),
            (ushort)((state.H << 8) | state.L),
            state.IX, state.IY, state.SP, state.PC,
            (ushort)((state.AlternateA << 8) | state.AlternateF),
            (ushort)((state.AlternateB << 8) | state.AlternateC),
            (ushort)((state.AlternateD << 8) | state.AlternateE),
            (ushort)((state.AlternateH << 8) | state.AlternateL),
            state.I, state.R, state.Iff1, state.Iff2, state.InterruptMode, state.Halted,
            state.BusRequested, state.ResetAsserted, state.Cycles);
    }

    public static VdpState InspectVdp(Vdp vdp, bool pal)
    {
        var regs = vdp.Registers.ToArray();
        bool h40 = (regs[12] & 0x81) != 0;
        bool v30 = pal && (regs[1] & 0x08) != 0;
        int width = h40 ? 320 : 256;
        int height = v30 ? 240 : 224;
        int planeW = (regs[16] & 0x03) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };
        int planeH = ((regs[16] >> 4) & 0x03) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };
        ushort planeA = (ushort)((regs[2] & 0x38) << 10);
        ushort window = (ushort)((regs[3] & (h40 ? 0x3C : 0x3E)) << 10);
        ushort planeB = (ushort)((regs[4] & 0x07) << 13);
        ushort sat = (ushort)((regs[5] & (h40 ? 0x7E : 0x7F)) << 9);
        ushort hscroll = (ushort)((regs[13] & 0x3F) << 10);
        return new(
            regs, vdp.Status, vdp.CurrentScanline, width, height, planeW, planeH,
            planeA, planeB, window, sat, hscroll, vdp.AutoIncrement,
            (regs[1] & 0x40) != 0, (regs[1] & 0x20) != 0, (regs[0] & 0x10) != 0,
            vdp.VInterruptPending, vdp.HInterruptPending, (regs[1] & 0x10) != 0,
            h40, v30, vdp.FifoWords, vdp.DmaCycleDebt);
    }

    public static PsgState InspectPsg(Psg psg, bool pal)
    {
        int clock = pal ? 3_546_893 : 3_579_545;
        var channels = psg.GetChannelSnapshots();
        var noise = psg.GetNoiseSnapshot();
        var periods = new int[3];
        var freqs = new double[3];
        var atten = new int[4];
        for (var i = 0; i < 3; i++)
        {
            periods[i] = channels[i].Period;
            freqs[i] = psg.ToneFrequencyHz(i, clock);
            atten[i] = channels[i].Volume;
        }
        atten[3] = channels[3].Volume;
        return new(periods, atten, freqs, noise.Control, noise.WhiteNoise, noise.Shift, AudioConstants.DefaultSampleRate, psg.MutedChannels());
    }

    public static Ym2612State InspectYm2612(Ym2612 ym, bool pal)
    {
        double clock = pal ? 7_600_489.0 : 7_670_454.0;
        var p0 = new byte[256];
        var p1 = new byte[256];
        for (var r = 0; r < 256; r++)
        {
            p0[r] = ym.ReadRegister(0, (byte)r);
            p1[r] = ym.ReadRegister(1, (byte)r);
        }

        var snaps = ym.GetChannelSnapshots();
        var channels = snaps.Select(s =>
        {
            // f_out = (FNumber * f_clock) / (144 * 2^(20 - Block))
            double hz = s.FNumber == 0 ? 0.0 : (s.FNumber * clock) / (144.0 * Math.Pow(2.0, 20 - s.Block));
            return new Ym2612ChannelState(
                s.Channel + 1, s.KeyOn, s.Algorithm, s.Feedback, s.FNumber, s.Block,
                Math.Round(hz, 2), s.TotalLevels, s.Envelopes, s.Stages, ym.IsChannelMuted(s.Channel));
        }).ToArray();

        return new(
            ym.Status, ym.SelectedAddress(0), ym.SelectedAddress(1),
            ym.DacEnabled, ym.DacSample, ym.TimerACounter, ym.TimerBCounter,
            p0, p1, channels, ym.MutedChannels());
    }

    public static uint CramToRgb24(ushort cramWord)
    {
        // Genesis CRAM: 0000 BBB0 GGG0 RRR0
        int r3 = (cramWord >> 1) & 0x07;
        int g3 = (cramWord >> 5) & 0x07;
        int b3 = (cramWord >> 9) & 0x07;
        byte r = (byte)((r3 << 5) | (r3 << 2) | (r3 >> 1));
        byte g = (byte)((g3 << 5) | (g3 << 2) | (g3 >> 1));
        byte b = (byte)((b3 << 5) | (b3 << 2) | (b3 >> 1));
        return ((uint)r << 16) | ((uint)g << 8) | b;
    }

    public static object[] DumpPalette(Vdp vdp)
    {
        var cram = vdp.Cram;
        var result = new object[64];
        for (var i = 0; i < 64; i++)
        {
            uint rgb = CramToRgb24(cram[i]);
            result[i] = new
            {
                Index = i,
                Palette = i >> 4,
                Color = i & 0x0F,
                Raw = cram[i],
                R = (byte)(rgb >> 16),
                G = (byte)(rgb >> 8),
                B = (byte)rgb,
                Hex = $"#{rgb:X6}"
            };
        }
        return result;
    }

    public static SpriteInfo[] DumpSprites(Vdp vdp, bool pal)
    {
        var state = InspectVdp(vdp, pal);
        var vram = vdp.Vram;
        int maxSprites = state.H40Mode ? 80 : 64;
        int satBase = state.SpriteTableAddress;
        var list = new List<SpriteInfo>(maxSprites);
        var visited = new HashSet<int>();
        int idx = 0;
        while (idx < maxSprites && visited.Add(idx))
        {
            int addr = (satBase + idx * 8) & 0xFFFF;
            ushort w0 = ReadBe16(vram, addr);
            ushort w1 = ReadBe16(vram, (addr + 2) & 0xFFFF);
            ushort w2 = ReadBe16(vram, (addr + 4) & 0xFFFF);
            ushort w3 = ReadBe16(vram, (addr + 6) & 0xFFFF);

            int y = (w0 & 0x03FF) - 128;
            int widthTiles = ((w1 >> 10) & 0x03) + 1;
            int heightTiles = ((w1 >> 8) & 0x03) + 1;
            int link = w1 & 0x7F;
            bool priority = (w2 & 0x8000) != 0;
            int palette = (w2 >> 13) & 0x03;
            bool flipY = (w2 & 0x1000) != 0;
            bool flipX = (w2 & 0x0800) != 0;
            int tile = w2 & 0x07FF;
            int x = (w3 & 0x01FF) - 128;

            list.Add(new(idx, x, y, widthTiles, heightTiles, tile, palette, flipX, flipY, priority, link));
            if (link == 0) break;
            idx = link;
        }
        return list.ToArray();
    }

    public static TileInfo[] DumpTilemap(Vdp vdp, bool pal, string plane = "a")
    {
        var state = InspectVdp(vdp, pal);
        var vram = vdp.Vram;
        (ushort baseAddr, int w, int h) = plane.ToLowerInvariant() switch
        {
            "a" => (state.PlaneAAddress, state.PlaneWidth, state.PlaneHeight),
            "b" => (state.PlaneBAddress, state.PlaneWidth, state.PlaneHeight),
            "window" => (state.WindowAddress, state.H40Mode ? 64 : 32, 32),
            _ => throw new ArgumentException("Plane must be a, b or window.")
        };

        int count = w * h;
        var tiles = new TileInfo[count];
        for (var i = 0; i < count; i++)
        {
            ushort raw = ReadBe16(vram, (baseAddr + i * 2) & 0xFFFF);
            tiles[i] = new(
                i, raw & 0x07FF, (raw & 0x0800) != 0, (raw & 0x1000) != 0,
                (raw >> 13) & 0x03, (raw & 0x8000) != 0, raw);
        }
        return tiles;
    }

    public static byte[] CaptureTilemapPng(Vdp vdp, bool pal, string plane = "a")
    {
        var state = InspectVdp(vdp, pal);
        (int w, int h) = plane.ToLowerInvariant() switch
        {
            "a" or "b" => (state.PlaneWidth, state.PlaneHeight),
            "window" => (state.H40Mode ? 64 : 32, 32),
            _ => throw new ArgumentException("Plane must be a, b or window.")
        };
        var tiles = DumpTilemap(vdp, pal, plane);
        var vram = vdp.Vram;
        var cram = vdp.Cram;
        uint backdrop = CramToRgb24(cram[state.Registers[7] & 0x3F]);
        int pxW = w * 8, pxH = h * 8;
        var pixels = new uint[pxW * pxH];
        Array.Fill(pixels, backdrop);

        for (var ty = 0; ty < h; ty++)
        {
            for (var tx = 0; tx < w; tx++)
            {
                var info = tiles[ty * w + tx];
                DrawTile(pixels, pxW, tx * 8, ty * 8, vram, cram, info.Tile, info.Palette, info.FlipX, info.FlipY);
            }
        }
        return PngEncoder.EncodeRgb24(pixels, pxW, pxH);
    }

    public static byte[] DumpTilesetPng(Vdp vdp, int start = 0, int count = 256, int palette = 0)
    {
        if (start is < 0 or >= 2048) throw new ArgumentOutOfRangeException(nameof(start), "Start tile must be 0..2047.");
        if (count < 1 || start + count > 2048) throw new ArgumentOutOfRangeException(nameof(count), "Count exceeds 2048 tiles.");
        if (palette is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(palette), "Palette must be 0..3.");

        int cols = Math.Min(16, count);
        int rows = (count + cols - 1) / cols;
        int pxW = cols * 8, pxH = rows * 8;
        var pixels = new uint[pxW * pxH];
        var vram = vdp.Vram;
        var cram = vdp.Cram;
        uint bg = CramToRgb24(cram[palette * 16]);
        Array.Fill(pixels, bg);

        for (var i = 0; i < count; i++)
        {
            int x = (i % cols) * 8;
            int y = (i / cols) * 8;
            DrawTile(pixels, pxW, x, y, vram, cram, start + i, palette, false, false, drawTransparent: true);
        }
        return PngEncoder.EncodeRgb24(pixels, pxW, pxH);
    }

    private static void DrawTile(uint[] pixels, int stride, int ox, int oy, ReadOnlySpan<byte> vram,
        ReadOnlySpan<ushort> cram, int tile, int palette, bool flipX, bool flipY, bool drawTransparent = false)
    {
        int tileBase = (tile & 0x7FF) * 32;
        int palBase = (palette & 3) * 16;
        for (var row = 0; row < 8; row++)
        {
            int srcRow = flipY ? 7 - row : row;
            int rowAddr = (tileBase + srcRow * 4) & 0xFFFF;
            for (var col = 0; col < 8; col++)
            {
                int srcCol = flipX ? 7 - col : col;
                byte b = vram[(rowAddr + (srcCol >> 1)) & 0xFFFF];
                int color = (srcCol & 1) == 0 ? (b >> 4) & 0x0F : b & 0x0F;
                if (color == 0 && !drawTransparent) continue;
                pixels[(oy + row) * stride + ox + col] = CramToRgb24(cram[palBase + color]);
            }
        }
    }

    private static ushort ReadBe16(ReadOnlySpan<byte> mem, int addr)
        => (ushort)((mem[addr & 0xFFFF] << 8) | mem[(addr + 1) & 0xFFFF]);
}
