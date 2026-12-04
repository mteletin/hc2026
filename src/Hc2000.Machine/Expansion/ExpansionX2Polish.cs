using System.Runtime.CompilerServices;

namespace Hc2000.Machine.Expansion;

/// <summary>Upscaler filter used by X2 Mode 5 (polished ULA, hc2000-display-polish).</summary>
public enum X2PolishFilter : byte
{
    Nearest = 0,
    Xbr4x = 1,
}

/// <summary>CRT phosphor persistence level for X2 Mode 5 (Off, Low ~2 frames, Heavy ~4 frames).</summary>
public enum X2PhosphorFade : byte
{
    Off = 0,
    Low = 1,
    Heavy = 2,
}

/// <summary>Deterministic configuration for X2 Mode 5 polished ULA rendering.</summary>
public sealed record X2PolishSettings(
    X2PolishFilter Filter = X2PolishFilter.Xbr4x,
    bool CalibratedColours = true,
    bool CrtLook = false,
    X2PhosphorFade PhosphorFade = X2PhosphorFade.Off)
{
    public static X2PolishSettings Default { get; } = new();

    public bool IsDefault =>
        Filter == X2PolishFilter.Xbr4x &&
        CalibratedColours &&
        !CrtLook &&
        PhosphorFade == X2PhosphorFade.Off;

    internal static bool IsValid(X2PolishSettings? settings) =>
        settings is not null &&
        Enum.IsDefined(settings.Filter) &&
        Enum.IsDefined(settings.PhosphorFade);
}

/// <summary>
/// Card-side polished ULA pipeline (X2 Mode 5, hc2000-display-polish): each frame DMAs the ULA's 6,144-byte bitmap,
/// 768 attributes and border colour from main RAM into the card, builds the 320x240 ULA picture with calibrated period
/// monitor colours, upscales 4x to 1280x960 through a 4x xBR pixel-art upscaler (smooth diagonal edges, zero blur),
/// and applies optional CRT look (scanlines, shadow mask, glow) and CRT phosphor fade (Off / Low / Heavy).
/// </summary>
internal sealed class ExpansionX2Polish
{
    public const int UlaBitmapBytes = 6144;
    public const int UlaAttrBytes = 768;
    public const int UlaTotalDmaBytes = UlaBitmapBytes + UlaAttrBytes; // 6,912 bytes (~0.39 ms at 17.734 MHz)
    public const int SourceWidth = 320;
    public const int SourceHeight = 240;
    public const int DisplayWidth = 256;
    public const int DisplayHeight = 192;
    public const int BorderLeft = 32;
    public const int BorderTop = 24;
    public const int Scale = 4;
    public const int OutputWidth = SourceWidth * Scale;   // 1280
    public const int OutputHeight = SourceHeight * Scale; // 960

    // Decay fixed-point multipliers (/ 256):
    // Low = 128/256 (0.50/frame -> ~2 frames to 25%); Heavy = 181/256 (~0.707 = sqrt(0.50) -> ~4 frames, 2x half-life).
    private const int FadeLowDecay = 128;
    private const int FadeHeavyDecay = 181;

    // Raw digital Spectrum/HC2000 palette (matches VideoProfile default).
    internal static readonly uint[] RawPalette =
    [
        0xff000000, 0xff0000cd, 0xffcd0000, 0xffcd00cd,
        0xff00cd00, 0xff00cdcd, 0xffcdcd00, 0xffcdcdcd,
        0xff000000, 0xff0000ff, 0xffff0000, 0xffff00ff,
        0xff00ff00, 0xff00ffff, 0xffffff00, 0xffffffff,
    ];

    // Calibrated HC2000 on a period PAL/RGB colour monitor: lifted black pedestal, warm balanced phosphors,
    // no harsh digital clipping, distinct normal vs bright levels.
    internal static readonly uint[] CalibratedPalette =
    [
        0xff0e1014, // 0 black (CRT black pedestal)
        0xff1b33b8, // 1 blue
        0xffc42826, // 2 red
        0xffbc2ca8, // 3 magenta
        0xff24b838, // 4 green
        0xff26b6be, // 5 cyan
        0xffc8be2a, // 6 yellow
        0xffd4d0c6, // 7 white (warm phosphor)
        0xff0e1014, // 8 bright black
        0xff2e52f0, // 9 bright blue
        0xfff03c36, // 10 bright red
        0xffe846d4, // 11 bright magenta
        0xff3ae252, // 12 bright green
        0xff40e2ec, // 13 bright cyan
        0xfff4ea48, // 14 bright yellow
        0xfff6f2e8, // 15 bright white
    ];

    private readonly byte[] dmaBuffer = new byte[UlaTotalDmaBytes];
    private readonly uint[] source320 = new uint[SourceWidth * SourceHeight];
    private uint[]? phosphorHistory;
    private X2PolishSettings settings = X2PolishSettings.Default;

    public X2PolishSettings Settings => settings;
    public uint DmaCopyCount { get; private set; }
    public long LastDmaTick { get; private set; }
    public byte CapturedBorder { get; private set; }
    public bool CapturedFlash { get; private set; }
    public ReadOnlySpan<byte> CapturedUlaBytes => dmaBuffer;

    public void Configure(X2PolishSettings next)
    {
        if (!X2PolishSettings.IsValid(next)) throw new ArgumentException("Invalid X2 polish settings.", nameof(next));
        if (next.PhosphorFade == X2PhosphorFade.Off) phosphorHistory = null;
        settings = next;
    }

    public void ResetHistory()
    {
        if (phosphorHistory is not null) Array.Clear(phosphorHistory);
    }

    public void Reset()
    {
        Array.Clear(dmaBuffer);
        Array.Clear(source320);
        phosphorHistory = null;
        settings = X2PolishSettings.Default;
        DmaCopyCount = 0;
        LastDmaTick = 0;
        CapturedBorder = 0;
        CapturedFlash = false;
    }

    /// <summary>Captures one frame's 6,144-byte bitmap + 768 attributes + border from main ULA RAM.</summary>
    public void CopyFromUla(ReadOnlySpan<byte> ulaRam, byte borderColour, bool flashInverted, long masterTick)
    {
        if (ulaRam.Length < UlaTotalDmaBytes)
            throw new ArgumentException("ULA screen source must contain at least 6,912 bytes.", nameof(ulaRam));
        ulaRam[..UlaTotalDmaBytes].CopyTo(dmaBuffer);
        CapturedBorder = (byte)(borderColour & 7);
        CapturedFlash = flashInverted;
        DmaCopyCount++;
        LastDmaTick = masterTick;
    }

    /// <summary>Renders the currently DMA-captured ULA screen into <paramref name="dest1280x960"/>.</summary>
    public void Render(Span<uint> dest1280x960)
    {
        if (dest1280x960.Length < OutputWidth * OutputHeight)
            throw new ArgumentException("Polished ULA destination must hold 1280x960 pixels.", nameof(dest1280x960));
        BuildSource320(dmaBuffer, CapturedBorder, CapturedFlash,
            settings.CalibratedColours ? CalibratedPalette : RawPalette, source320);

        if (settings.Filter == X2PolishFilter.Nearest)
            UpscaleNearest4x(source320, dest1280x960);
        else
            UpscaleXbr4x(source320, dest1280x960);

        if (settings.CrtLook)
            ApplyCrtLook(dest1280x960);

        if (settings.PhosphorFade != X2PhosphorFade.Off)
        {
            phosphorHistory ??= new uint[OutputWidth * OutputHeight];
            ApplyPhosphorFade(dest1280x960, phosphorHistory, settings.PhosphorFade);
        }
    }

    internal static void BuildSource320(ReadOnlySpan<byte> ula6912, byte border, bool flashInverted,
        uint[] palette, Span<uint> dest320)
    {
        var borderRgb = palette[border & 7];
        // Top and bottom borders
        dest320[..(BorderTop * SourceWidth)].Fill(borderRgb);
        dest320[((BorderTop + DisplayHeight) * SourceWidth)..(SourceWidth * SourceHeight)].Fill(borderRgb);

        for (var y = 0; y < DisplayHeight; y++)
        {
            var rowBase = (BorderTop + y) * SourceWidth;
            dest320.Slice(rowBase, BorderLeft).Fill(borderRgb);
            dest320.Slice(rowBase + BorderLeft + DisplayWidth, BorderLeft).Fill(borderRgb);

            var bitmapRow = ((y & 0xc0) << 5) | ((y & 7) << 8) | ((y & 0x38) << 2);
            var attrRow = UlaBitmapBytes + (y >> 3) * 32;
            var dst = rowBase + BorderLeft;
            for (var col = 0; col < 32; col++)
            {
                var bits = ula6912[bitmapRow + col];
                var attr = ula6912[attrRow + col];
                var bright = (attr & 0x40) >> 3;
                var ink = palette[(attr & 7) + bright];
                var paper = palette[((attr >> 3) & 7) + bright];
                if ((attr & 0x80) != 0 && flashInverted) (ink, paper) = (paper, ink);
                for (var bit = 0; bit < 8; bit++)
                    dest320[dst++] = (bits & (0x80 >> bit)) != 0 ? ink : paper;
            }
        }
    }

    internal static void UpscaleNearest4x(ReadOnlySpan<uint> src, Span<uint> dst)
    {
        for (var y = 0; y < SourceHeight; y++)
        {
            var sRow = y * SourceWidth;
            var dRow0 = (y * 4) * OutputWidth;
            for (var x = 0; x < SourceWidth; x++)
            {
                var c = src[sRow + x];
                var dx = dRow0 + x * 4;
                dst[dx] = dst[dx + 1] = dst[dx + 2] = dst[dx + 3] = c;
            }
            var rowSpan = dst.Slice(dRow0, OutputWidth);
            rowSpan.CopyTo(dst.Slice(dRow0 + OutputWidth, OutputWidth));
            rowSpan.CopyTo(dst.Slice(dRow0 + OutputWidth * 2, OutputWidth));
            rowSpan.CopyTo(dst.Slice(dRow0 + OutputWidth * 3, OutputWidth));
        }
    }

    /// <summary>
    /// 4x xBR edge-directed pixel-art upscaler (Hyllian ruleset on 5x5 neighborhood with uniform-cross fast path).
    /// Smooths 45-degree, steep and shallow diagonal staircases with crisp anti-aliased edges while keeping flat areas
    /// and orthogonal edges razor-sharp with zero blur.
    /// </summary>
    internal static void UpscaleXbr4x(ReadOnlySpan<uint> src, Span<uint> dst)
    {
        for (var y = 0; y < SourceHeight; y++)
        {
            var ym2 = Math.Max(0, y - 2) * SourceWidth;
            var ym1 = Math.Max(0, y - 1) * SourceWidth;
            var y0 = y * SourceWidth;
            var yp1 = Math.Min(SourceHeight - 1, y + 1) * SourceWidth;
            var yp2 = Math.Min(SourceHeight - 1, y + 2) * SourceWidth;

            var d0 = (y * 4) * OutputWidth;
            var d1 = d0 + OutputWidth;
            var d2 = d1 + OutputWidth;
            var d3 = d2 + OutputWidth;

            for (var x = 0; x < SourceWidth; x++)
            {
                var pe = src[y0 + x];
                var xm1 = Math.Max(0, x - 1);
                var xp1 = Math.Min(SourceWidth - 1, x + 1);
                var pb = src[ym1 + x];
                var pd = src[y0 + xm1];
                var pf = src[y0 + xp1];
                var ph = src[yp1 + x];
                var dx = x * 4;

                // Fast path: uniform 5-pixel cross (>80% of typical ULA frames) -> crisp solid 4x4 block.
                if (pe == pb && pe == pd && pe == pf && pe == ph)
                {
                    dst[d0 + dx] = dst[d0 + dx + 1] = dst[d0 + dx + 2] = dst[d0 + dx + 3] = pe;
                    dst[d1 + dx] = dst[d1 + dx + 1] = dst[d1 + dx + 2] = dst[d1 + dx + 3] = pe;
                    dst[d2 + dx] = dst[d2 + dx + 1] = dst[d2 + dx + 2] = dst[d2 + dx + 3] = pe;
                    dst[d3 + dx] = dst[d3 + dx + 1] = dst[d3 + dx + 2] = dst[d3 + dx + 3] = pe;
                    continue;
                }

                var xm2 = Math.Max(0, x - 2);
                var xp2 = Math.Min(SourceWidth - 1, x + 2);

                var pa = src[ym1 + xm1];
                var pc = src[ym1 + xp1];
                var pg = src[yp1 + xm1];
                var pi = src[yp1 + xp1];

                var a1 = src[ym2 + xm1];
                var b1 = src[ym2 + x];
                var c1 = src[ym2 + xp1];
                var a0 = src[ym1 + xm2];
                var d0s = src[y0 + xm2];
                var g0 = src[yp1 + xm2];
                var c4 = src[ym1 + xp2];
                var f4 = src[y0 + xp2];
                var i4 = src[yp1 + xp2];
                var g5 = src[yp2 + xm1];
                var h5 = src[yp2 + x];
                var i5 = src[yp2 + xp1];

                // 4x4 subpixel tile: e00..e33 (row-major)
                uint e00 = pe, e01 = pe, e02 = pe, e03 = pe;
                uint e10 = pe, e11 = pe, e12 = pe, e13 = pe;
                uint e20 = pe, e21 = pe, e22 = pe, e23 = pe;
                uint e30 = pe, e31 = pe, e32 = pe, e33 = pe;

                // Corner 0: bottom-right (pe, pf, ph)
                FilterCorner4x(pe, pi, ph, pf, pg, pc, pd, pb, f4, i4, h5, i5,
                    ref e33, ref e32, ref e23, ref e31, ref e22, ref e13, ref e30, ref e03);
                // Corner 1: bottom-left (rotate 90 deg CW: pf->ph, ph->pd)
                FilterCorner4x(pe, pg, pd, ph, pa, pi, pb, pf, h5, g5, d0s, g0,
                    ref e30, ref e20, ref e31, ref e10, ref e21, ref e32, ref e00, ref e33);
                // Corner 2: top-left (rotate 180 deg)
                FilterCorner4x(pe, pa, pb, pd, pc, pg, pf, ph, d0s, a0, b1, a1,
                    ref e00, ref e01, ref e10, ref e02, ref e11, ref e20, ref e03, ref e30);
                // Corner 3: top-right (rotate 270 deg CW)
                FilterCorner4x(pe, pc, pf, pb, pi, pa, ph, pd, b1, c1, f4, c4,
                    ref e03, ref e13, ref e02, ref e23, ref e12, ref e01, ref e33, ref e00);

                dst[d0 + dx] = e00; dst[d0 + dx + 1] = e01; dst[d0 + dx + 2] = e02; dst[d0 + dx + 3] = e03;
                dst[d1 + dx] = e10; dst[d1 + dx + 1] = e11; dst[d1 + dx + 2] = e12; dst[d1 + dx + 3] = e13;
                dst[d2 + dx] = e20; dst[d2 + dx + 1] = e21; dst[d2 + dx + 2] = e22; dst[d2 + dx + 3] = e23;
                dst[d3 + dx] = e30; dst[d3 + dx + 1] = e31; dst[d3 + dx + 2] = e32; dst[d3 + dx + 3] = e33;
            }
        }
    }

    // Evaluates one rotated corner of the 4x xBR kernel and writes only the affected corner subpixels.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FilterCorner4x(
        uint pe, uint pi, uint ph, uint pf, uint pg, uint pc, uint pd, uint pb,
        uint f4, uint i4, uint h5, uint i5,
        ref uint n15, ref uint n14, ref uint n11, ref uint n13, ref uint n10, ref uint n7, ref uint n12, ref uint n3)
    {
        if (pe == ph || pe == pf) return;

        var e = ColorDist(pe, pc) + ColorDist(pe, pg) + ColorDist(pi, h5) + ColorDist(pi, f4) + 4 * ColorDist(ph, pf);
        var i = ColorDist(ph, pd) + ColorDist(ph, i5) + ColorDist(pf, i4) + ColorDist(pf, pb) + 4 * ColorDist(pe, pi);
        if (e >= i) return;

        // Continuity check prevents over-rounding isolated 1px dots/serifs.
        var continuous = (pf != pb && ph != pd) ||
                         (pe == pi && pf != i4 && ph != i5) ||
                         pe == pg || pe == pc;
        if (!continuous) return;

        var px = ColorDist(pe, pf) <= ColorDist(pe, ph) ? pf : ph;
        var ke = ColorDist(pf, pg);
        var ki = ColorDist(ph, pc);
        var doLeft = 2 * ki <= ke && pe != pg && pd != pg;
        var doUp = 2 * ke <= ki && pe != pc && pb != pc;

        if (doLeft && !doUp)
        {
            // Shallow horizontal-leaning edge (2:1 slope)
            n15 = px;
            n14 = px;
            n13 = Blend(n13, px, 192);
            n12 = Blend(n12, px, 64);
            n11 = Blend(n11, px, 192);
            n10 = Blend(n10, px, 64);
        }
        else if (doUp && !doLeft)
        {
            // Steep vertical-leaning edge (1:2 slope)
            n15 = px;
            n11 = px;
            n7 = Blend(n7, px, 192);
            n3 = Blend(n3, px, 64);
            n14 = Blend(n14, px, 192);
            n10 = Blend(n10, px, 64);
        }
        else
        {
            // Clean 45-degree diagonal bevel
            n15 = px;
            n14 = Blend(n14, px, 224);
            n11 = Blend(n11, px, 224);
            n10 = Blend(n10, px, 128);
            n13 = Blend(n13, px, 64);
            n7 = Blend(n7, px, 64);
        }
    }

    // Weighted YUV perceptual distance (standard xBR weights: 48*|dY| + 7*|dU| + 6*|dV|).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ColorDist(uint a, uint b)
    {
        if (a == b) return 0;
        var dr = (int)((a >> 16) & 0xff) - (int)((b >> 16) & 0xff);
        var dg = (int)((a >> 8) & 0xff) - (int)((b >> 8) & 0xff);
        var db = (int)(a & 0xff) - (int)(b & 0xff);
        var dy = Math.Abs((299 * dr + 587 * dg + 114 * db) >> 10);
        var du = Math.Abs((-169 * dr - 331 * dg + 500 * db) >> 10);
        var dv = Math.Abs((500 * dr - 419 * dg - 81 * db) >> 10);
        return 48 * dy + 7 * du + 6 * dv;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Blend(uint a, uint b, int weightB256)
    {
        var wA = 256 - weightB256;
        var r = ((((a >> 16) & 0xff) * (uint)wA + ((b >> 16) & 0xff) * (uint)weightB256) >> 8) & 0xff;
        var g = ((((a >> 8) & 0xff) * (uint)wA + ((b >> 8) & 0xff) * (uint)weightB256) >> 8) & 0xff;
        var bl = (((a & 0xff) * (uint)wA + (b & 0xff) * (uint)weightB256) >> 8) & 0xff;
        return 0xff000000u | (r << 16) | (g << 8) | bl;
    }

    /// <summary>Applies period CRT scanlines (4-row beam profile), RGB shadow mask, and subtle horizontal glow.</summary>
    internal static void ApplyCrtLook(Span<uint> frame)
    {
        // Per-row scanline gain (fixed-point / 256) for 4x vertical scaling.
        ReadOnlySpan<int> scanGain = [204, 266, 256, 158];

        for (var y = 0; y < OutputHeight; y++)
        {
            var rowStart = y * OutputWidth;
            var sGain = scanGain[y & 3];
            uint prev = frame[rowStart];

            for (var x = 0; x < OutputWidth; x++)
            {
                var cur = frame[rowStart + x];
                var next = x + 1 < OutputWidth ? frame[rowStart + x + 1] : cur;

                var r = (int)((cur >> 16) & 0xff);
                var g = (int)((cur >> 8) & 0xff);
                var b = (int)(cur & 0xff);

                // Subtle horizontal phosphor bloom from bright neighbors (~10% each side).
                r += (int)(((prev >> 16) & 0xff) + ((next >> 16) & 0xff)) >> 4;
                g += (int)(((prev >> 8) & 0xff) + ((next >> 8) & 0xff)) >> 4;
                b += (int)((prev & 0xff) + (next & 0xff)) >> 4;

                // Scanline modulation.
                r = (r * sGain) >> 8;
                g = (g * sGain) >> 8;
                b = (b * sGain) >> 8;

                // Subtle RGB aperture-grille triad mask (x % 3).
                var triad = x % 3;
                if (triad == 0) { r = (r * 270) >> 8; g = (g * 242) >> 8; b = (b * 242) >> 8; }
                else if (triad == 1) { r = (r * 242) >> 8; g = (g * 270) >> 8; b = (b * 242) >> 8; }
                else { r = (r * 242) >> 8; g = (g * 242) >> 8; b = (b * 270) >> 8; }

                prev = cur;
                frame[rowStart + x] = 0xff000000u |
                    ((uint)Math.Clamp(r, 0, 255) << 16) |
                    ((uint)Math.Clamp(g, 0, 255) << 8) |
                    (uint)Math.Clamp(b, 0, 255);
            }
        }
    }

    /// <summary>Applies per-frame phosphor decay: turning on is instant, turning off lags exponentially.</summary>
    internal static void ApplyPhosphorFade(Span<uint> frame, Span<uint> history, X2PhosphorFade level)
    {
        var decay = level == X2PhosphorFade.Heavy ? FadeHeavyDecay : FadeLowDecay;
        for (var i = 0; i < frame.Length; i++)
        {
            var cur = frame[i];
            var prev = history[i];
            var cr = (int)((cur >> 16) & 0xff);
            var cg = (int)((cur >> 8) & 0xff);
            var cb = (int)(cur & 0xff);

            var pr = ((int)((prev >> 16) & 0xff) * decay) >> 8;
            var pg = ((int)((prev >> 8) & 0xff) * decay) >> 8;
            var pb = ((int)(prev & 0xff) * decay) >> 8;

            var or = cr >= pr ? cr : pr;
            var og = cg >= pg ? cg : pg;
            var ob = cb >= pb ? cb : pb;
            var merged = 0xff000000u | ((uint)or << 16) | ((uint)og << 8) | (uint)ob;
            frame[i] = merged;
            history[i] = merged;
        }
    }
}
