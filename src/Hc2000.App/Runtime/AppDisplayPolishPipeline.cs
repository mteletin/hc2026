using System.Runtime.CompilerServices;
using Hc2000.App.Configuration;

namespace Hc2000.App.Runtime;

/// <summary>Which execution path rendered the latest polished frame on a <see cref="VideoSurface"/>.</summary>
public enum DisplayPolishBackend
{
    None = 0,
    SkiaGpuShader = 1,
    CpuFallback = 2
}

/// <summary>
/// Deterministic CPU display-polish pipeline (and shared calibration/scale/phosphor math for the Skia GPU shader path).
/// Operates strictly in the App's display stage over the already-composed screen pixels: never mutates the machine's
/// <see cref="Hc2000.Machine.Video.VideoFrame"/>, snapshots or emulated timing.
/// </summary>
public sealed class AppDisplayPolishPipeline
{
    // HC2000 period-monitor colour calibration for the 16 raw ULA colours (0xFF000000 stays pure black so phosphor
    // persistence decays cleanly to zero and dark CRT scanlines remain punchy).
    private static readonly (uint Raw, uint Calibrated)[] UlaCalibrationTable =
    [
        (0xFF000000u, 0xFF000000u), // Black
        (0xFF0000CDu, 0xFF1418B8u), // Blue
        (0xFFCD0000u, 0xFFC4201Au), // Red
        (0xFFCD00CDu, 0xFFBE24B6u), // Magenta
        (0xFF00CD00u, 0xFF1EBF2Au), // Green
        (0xFF00CDCDu, 0xFF1ABAC2u), // Cyan
        (0xFFCDCD00u, 0xFFC8C222u), // Yellow
        (0xFFCDCDCDu, 0xFFC8C5BCu), // White (warm P22 phosphor)
        (0xFF0000FFu, 0xFF2834F0u), // Bright Blue
        (0xFFFF0000u, 0xFFF23428u), // Bright Red
        (0xFFFF00FFu, 0xFFEC3AE6u), // Bright Magenta
        (0xFF00FF00u, 0xFF34EC42u), // Bright Green
        (0xFF00FFFFu, 0xFF34E8F0u), // Bright Cyan
        (0xFFFFFF00u, 0xFFF6EE38u), // Bright Yellow
        (0xFFFFFFFFu, 0xFFF8F4EAu)  // Bright White (warm CRT white)
    ];

    public const float CrtCurvature = 0.045f;
    private const uint CrtBezelColor = 0xFF050508u;

    private uint[]? preparedSource;
    private uint[]? phosphorHistory;
    private int phosphorWidth;
    private int phosphorHeight;
    private bool hasPhosphorHistory;
    private uint[]? upscaledBuffer;
    private uint[]? outputBuffer;

    /// <summary>Width of the last output produced by <see cref="Process"/>.</summary>
    public int OutputWidth { get; private set; }

    /// <summary>Height of the last output produced by <see cref="Process"/>.</summary>
    public int OutputHeight { get; private set; }

    /// <summary>True when the incoming frame is already upscaled/polished (e.g., X2 Mode 5 1280x960).</summary>
    public static bool IsAlreadyPolishedSource(int srcWidth, int srcHeight, bool frameAlreadyPolished) =>
        frameAlreadyPolished || (srcWidth == 1280 && srcHeight == 960);

    /// <summary>Computes the display upscale factor so low-res screens get smooth 4x/2x detail while already-polished
    /// or full-VGA screens (>= 1024x900, including X2 Mode 5 1280x960) are never upscaled twice.</summary>
    public static int ComputeUpscaleFactor(int srcWidth, int srcHeight, DisplayPolishMode mode, bool alreadyPolished)
    {
        if (mode == DisplayPolishMode.PixelExact) return 1;
        if (alreadyPolished || srcWidth >= 1024 || srcHeight >= 900) return 1;
        if (DisplayPolishOptions.DitherFactor(mode) == 8)
        {
            if (srcWidth <= 352 && srcHeight <= 320) return 8;
            if (srcWidth <= 704 && srcHeight <= 600) return 4;
            return 1;
        }
        if (srcWidth <= 352 && srcHeight <= 320) return 4;
        if (srcWidth <= 704 && srcHeight <= 600) return 2;
        return 1;
    }

    /// <summary>Calibrates a raw ARGB pixel to period HC2000 monitor phosphor colours.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint CalibratePixel(uint argb)
    {
        uint opaque = argb | 0xFF000000u;
        if (opaque == 0xFF000000u) return 0xFF000000u;
        // Fast check for the exact 16-colour ULA palette (channels are 0x00, 0xCD or 0xFF).
        byte r = (byte)(opaque >> 16);
        byte g = (byte)(opaque >> 8);
        byte b = (byte)opaque;
        if ((r is 0 or 0xCD or 0xFF) && (g is 0 or 0xCD or 0xFF) && (b is 0 or 0xCD or 0xFF))
        {
            for (int i = 0; i < UlaCalibrationTable.Length; i++)
                if (UlaCalibrationTable[i].Raw == opaque)
                    return UlaCalibrationTable[i].Calibrated;
        }
        // Arbitrary RGB (e.g. X2 256-colour VGA modes): gentle warm P22 CRT phosphor matrix.
        int rOut = ClampByte((r * 244 + g * 8 + b * 4 + 128) >> 8);
        int gOut = ClampByte((r * 4 + g * 240 + b * 6 + 128) >> 8);
        int bOut = ClampByte((r * 4 + g * 6 + b * 234 + 128) >> 8);
        return 0xFF000000u | ((uint)rOut << 16) | ((uint)gOut << 8) | (uint)bOut;
    }

    /// <summary>Clears any retained CRT phosphor persistence history (call on reset, tab switch or mode off).</summary>
    public void ResetPhosphorHistory()
    {
        hasPhosphorHistory = false;
        phosphorWidth = 0;
        phosphorHeight = 0;
    }

    /// <summary>
    /// Prepares the calibrated + phosphor-persisted source buffer at <paramref name="srcWidth"/> x <paramref name="srcHeight"/>.
    /// Used by both the CPU path and the Skia GPU shader path so both share identical colour calibration and phosphor decay.
    /// </summary>
    public ReadOnlySpan<uint> PrepareSource(
        ReadOnlySpan<uint> srcPixels,
        int srcWidth,
        int srcHeight,
        DisplayPolishMode mode,
        PhosphorFadeMode phosphorFade,
        bool alreadyPolished,
        bool advancePhosphor)
    {
        int count = checked(srcWidth * srcHeight);
        if (srcPixels.Length < count)
            throw new ArgumentException("Source pixel buffer is smaller than srcWidth * srcHeight.", nameof(srcPixels));

        bool effectiveAlreadyPolished = IsAlreadyPolishedSource(srcWidth, srcHeight, alreadyPolished);
        bool calibrate = mode != DisplayPolishMode.PixelExact && !effectiveAlreadyPolished;

        if (preparedSource is null || preparedSource.Length < count)
            preparedSource = new uint[count];

        if (calibrate)
        {
            for (int i = 0; i < count; i++)
                preparedSource[i] = CalibratePixel(srcPixels[i]);
        }
        else
        {
            for (int i = 0; i < count; i++)
                preparedSource[i] = srcPixels[i] | 0xFF000000u;
        }

        if (phosphorFade == PhosphorFadeMode.Off)
        {
            hasPhosphorHistory = false;
            return preparedSource.AsSpan(0, count);
        }

        if (phosphorHistory is null || phosphorHistory.Length < count)
            phosphorHistory = new uint[count];

        bool resized = !hasPhosphorHistory || phosphorWidth != srcWidth || phosphorHeight != srcHeight;
        if (resized)
        {
            preparedSource.AsSpan(0, count).CopyTo(phosphorHistory.AsSpan(0, count));
            phosphorWidth = srcWidth;
            phosphorHeight = srcHeight;
            hasPhosphorHistory = true;
            return phosphorHistory.AsSpan(0, count);
        }

        if (advancePhosphor)
        {
            int decayNum = DisplayPolishOptions.DecayNumerator(phosphorFade);
            for (int i = 0; i < count; i++)
            {
                uint cur = preparedSource[i];
                uint prev = phosphorHistory[i];

                int pr = (((int)((prev >> 16) & 0xFF) * decayNum) + 128) >> 8;
                int pg = (((int)((prev >> 8) & 0xFF) * decayNum) + 128) >> 8;
                int pb = (((int)(prev & 0xFF) * decayNum) + 128) >> 8;

                int cr = (int)((cur >> 16) & 0xFF);
                int cg = (int)((cur >> 8) & 0xFF);
                int cb = (int)(cur & 0xFF);

                int r = cr > pr ? cr : pr;
                int g = cg > pg ? cg : pg;
                int b = cb > pb ? cb : pb;

                phosphorHistory[i] = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
            }
        }

        return phosphorHistory.AsSpan(0, count);
    }

    /// <summary>
    /// Executes the full deterministic CPU display polish pipeline (calibration, phosphor fade, xBR/nearest upscale,
    /// and CRT scanlines / RGB shadow mask / slight barrel curvature / phosphor glow).
    /// Returns a span of <see cref="OutputWidth"/> x <see cref="OutputHeight"/> opaque ARGB pixels.
    /// </summary>
    public ReadOnlySpan<uint> Process(
        ReadOnlySpan<uint> srcPixels,
        int srcWidth,
        int srcHeight,
        DisplayPolishMode mode,
        PhosphorFadeMode phosphorFade,
        bool alreadyPolished = false,
        bool advancePhosphor = true)
    {
        bool effectiveAlreadyPolished = IsAlreadyPolishedSource(srcWidth, srcHeight, alreadyPolished);
        var stage1 = PrepareSource(srcPixels, srcWidth, srcHeight, mode, phosphorFade, effectiveAlreadyPolished, advancePhosphor);
        return ProcessPrepared(stage1, srcWidth, srcHeight, mode, effectiveAlreadyPolished);
    }

    /// <summary>Runs the upscaler and optional CRT pass over an already-calibrated/phosphor-persisted source buffer.</summary>
    public ReadOnlySpan<uint> ProcessPrepared(
        ReadOnlySpan<uint> preparedPixels,
        int srcWidth,
        int srcHeight,
        DisplayPolishMode mode,
        bool alreadyPolished = false)
    {
        bool effectiveAlreadyPolished = IsAlreadyPolishedSource(srcWidth, srcHeight, alreadyPolished);
        int scale = ComputeUpscaleFactor(srcWidth, srcHeight, mode, effectiveAlreadyPolished);
        int outW = checked(srcWidth * scale);
        int outH = checked(srcHeight * scale);
        int outCount = checked(outW * outH);
        OutputWidth = outW;
        OutputHeight = outH;

        bool useSmooth = DisplayPolishOptions.UsesSmooth(mode) && scale > 1;
        int ditherOrder = scale > 1 ? DisplayPolishOptions.DitherFactor(mode) : 0;
        bool useCrt = DisplayPolishOptions.UsesCrt(mode);

        ReadOnlySpan<uint> upscaled;
        if (scale == 1)
        {
            upscaled = preparedPixels[..outCount];
        }
        else
        {
            if (upscaledBuffer is null || upscaledBuffer.Length < outCount)
                upscaledBuffer = new uint[outCount];

            if (useSmooth)
            {
                if (scale == 4) UpscaleXbr4x(preparedPixels, srcWidth, srcHeight, upscaledBuffer);
                else UpscaleXbr2x(preparedPixels, srcWidth, srcHeight, upscaledBuffer);
            }
            else if (ditherOrder > 0)
            {
                UpscaleDithered(preparedPixels, srcWidth, srcHeight, scale, ditherOrder, upscaledBuffer);
            }
            else
            {
                UpscaleNearest(preparedPixels, srcWidth, srcHeight, scale, upscaledBuffer);
            }
            upscaled = upscaledBuffer.AsSpan(0, outCount);
        }

        if (!useCrt)
        {
            if (scale == 1)
            {
                if (outputBuffer is null || outputBuffer.Length < outCount)
                    outputBuffer = new uint[outCount];
                upscaled.CopyTo(outputBuffer.AsSpan(0, outCount));
                return outputBuffer.AsSpan(0, outCount);
            }
            return upscaled;
        }

        if (outputBuffer is null || outputBuffer.Length < outCount)
            outputBuffer = new uint[outCount];

        ApplyCrtLook(upscaled, outW, outH, srcHeight, scale, outputBuffer);
        return outputBuffer.AsSpan(0, outCount);
    }

    private static void UpscaleNearest(ReadOnlySpan<uint> src, int srcW, int srcH, int scale, uint[] dst)
    {
        int dstW = srcW * scale;
        for (int y = 0; y < srcH; y++)
        {
            int srcRow = y * srcW;
            int dstRow0 = (y * scale) * dstW;
            for (int x = 0; x < srcW; x++)
            {
                uint c = src[srcRow + x];
                int dx0 = dstRow0 + x * scale;
                for (int sx = 0; sx < scale; sx++)
                    dst[dx0 + sx] = c;
            }
            for (int sy = 1; sy < scale; sy++)
                Array.Copy(dst, dstRow0, dst, dstRow0 + sy * dstW, dstW);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Bayer2(int x, int y)
    {
        int qx = x & 1;
        int qy = y & 1;
        return qy * 3 + qx * (2 - 4 * qy);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BayerThreshold(int x, int y, int order)
    {
        if (order == 8)
        {
            int v = 16 * Bayer2(x, y) + 4 * Bayer2(x >> 1, y >> 1) + Bayer2(x >> 2, y >> 2);
            return (v + 0.5f) * (1f / 64f);
        }
        int v4 = 4 * Bayer2(x, y) + Bayer2(x >> 1, y >> 1);
        return (v4 + 0.5f) * (1f / 16f);
    }

    /// <summary>
    /// High-resolution ordered Bayer sub-pixel dithering upscaler (4x or 8x): keeps flat regions crisp and solid
    /// while synthesizing extra sub-pixel detail along edges and gradients by picking real neighbouring source colours
    /// through decorrelated ordered Bayer matrices.
    /// </summary>
    private static void UpscaleDithered(ReadOnlySpan<uint> src, int srcW, int srcH, int scale, int bayerOrder, uint[] dst)
    {
        int dstW = srcW * scale;
        float invScale = 1f / scale;
        int halfOrder = bayerOrder >> 1;
        int maxX = srcW - 1;
        int maxY = srcH - 1;

        for (int y = 0; y < srcH; y++)
        {
            int ym1 = y > 0 ? y - 1 : 0;
            int yp1 = y < maxY ? y + 1 : maxY;
            int rowM1 = ym1 * srcW;
            int row0 = y * srcW;
            int rowP1 = yp1 * srcW;
            int dy0 = y * scale;

            for (int x = 0; x < srcW; x++)
            {
                uint c = src[row0 + x];
                int xm1 = x > 0 ? x - 1 : 0;
                int xp1 = x < maxX ? x + 1 : maxX;
                int dx0 = x * scale;

                // Fast path: completely flat 3x3 neighbourhood needs no sub-pixel dithering.
                if (src[rowM1 + xm1] == c && src[rowM1 + x] == c && src[rowM1 + xp1] == c &&
                    src[row0 + xm1] == c && src[row0 + xp1] == c &&
                    src[rowP1 + xm1] == c && src[rowP1 + x] == c && src[rowP1 + xp1] == c)
                {
                    for (int sy = 0; sy < scale; sy++)
                    {
                        int outRow = (dy0 + sy) * dstW + dx0;
                        for (int sx = 0; sx < scale; sx++)
                            dst[outRow + sx] = c;
                    }
                    continue;
                }

                for (int sy = 0; sy < scale; sy++)
                {
                    int oy = dy0 + sy;
                    float fySrc = (oy + 0.5f) * invScale - 0.5f;
                    if (fySrc < 0f) fySrc = 0f;
                    else if (fySrc > maxY) fySrc = maxY;
                    int y0 = (int)fySrc;
                    int y1 = y0 < maxY ? y0 + 1 : maxY;
                    float fy = Math.Clamp((fySrc - y0 - 0.10f) * 1.25f, 0f, 1f);
                    int srcRow0 = y0 * srcW;
                    int srcRow1 = y1 * srcW;
                    int outRow = oy * dstW;

                    for (int sx = 0; sx < scale; sx++)
                    {
                        int ox = dx0 + sx;
                        float fxSrc = (ox + 0.5f) * invScale - 0.5f;
                        if (fxSrc < 0f) fxSrc = 0f;
                        else if (fxSrc > maxX) fxSrc = maxX;
                        int x0 = (int)fxSrc;
                        int x1 = x0 < maxX ? x0 + 1 : maxX;
                        float fx = Math.Clamp((fxSrc - x0 - 0.10f) * 1.25f, 0f, 1f);

                        float tx = BayerThreshold(ox, oy, bayerOrder);
                        float ty = BayerThreshold(ox + halfOrder, oy + halfOrder, bayerOrder);
                        int px = fx > tx ? x1 : x0;
                        int srcRow = fy > ty ? srcRow1 : srcRow0;
                        dst[outRow + ox] = src[srcRow + px];
                    }
                }
            }
        }
    }

    /// <summary>Edge-directed xBR 4x pixel-art upscaler (smooth diagonal edges, zero blur on flat regions).</summary>
    private static void UpscaleXbr4x(ReadOnlySpan<uint> src, int srcW, int srcH, uint[] dst)
    {
        int dstW = srcW * 4;
        for (int y = 0; y < srcH; y++)
        {
            int ym2 = y > 1 ? y - 2 : 0;
            int ym1 = y > 0 ? y - 1 : 0;
            int yp1 = y + 1 < srcH ? y + 1 : srcH - 1;
            int yp2 = y + 2 < srcH ? y + 2 : srcH - 1;

            int rowM2 = ym2 * srcW;
            int rowM1 = ym1 * srcW;
            int row0 = y * srcW;
            int rowP1 = yp1 * srcW;
            int rowP2 = yp2 * srcW;

            int dstY = y * 4;
            int d0 = dstY * dstW;
            int d1 = (dstY + 1) * dstW;
            int d2 = (dstY + 2) * dstW;
            int d3 = (dstY + 3) * dstW;

            for (int x = 0; x < srcW; x++)
            {
                uint pe = src[row0 + x];
                int xm1 = x > 0 ? x - 1 : 0;
                int xp1 = x + 1 < srcW ? x + 1 : srcW - 1;

                uint pb = src[rowM1 + x];
                uint pd = src[row0 + xm1];
                uint pf = src[row0 + xp1];
                uint ph = src[rowP1 + x];

                int dx = x * 4;
                // Fast path: flat region (~85% of typical HC2000 frames) needs zero corner blending.
                if (pb == pe && pd == pe && pf == pe && ph == pe)
                {
                    dst[d0 + dx] = pe; dst[d0 + dx + 1] = pe; dst[d0 + dx + 2] = pe; dst[d0 + dx + 3] = pe;
                    dst[d1 + dx] = pe; dst[d1 + dx + 1] = pe; dst[d1 + dx + 2] = pe; dst[d1 + dx + 3] = pe;
                    dst[d2 + dx] = pe; dst[d2 + dx + 1] = pe; dst[d2 + dx + 2] = pe; dst[d2 + dx + 3] = pe;
                    dst[d3 + dx] = pe; dst[d3 + dx + 1] = pe; dst[d3 + dx + 2] = pe; dst[d3 + dx + 3] = pe;
                    continue;
                }

                int xm2 = x > 1 ? x - 2 : 0;
                int xp2 = x + 2 < srcW ? x + 2 : srcW - 1;

                uint a1 = src[rowM2 + xm1], b1 = src[rowM2 + x], c1 = src[rowM2 + xp1];
                uint a0 = src[rowM1 + xm2], pa = src[rowM1 + xm1], pc = src[rowM1 + xp1], c4 = src[rowM1 + xp2];
                uint d0p = src[row0 + xm2], f4 = src[row0 + xp2];
                uint g0 = src[rowP1 + xm2], pg = src[rowP1 + xm1], pi = src[rowP1 + xp1], i4 = src[rowP1 + xp2];
                uint g5 = src[rowP2 + xm1], h5 = src[rowP2 + x], i5 = src[rowP2 + xp1];

                uint e0 = pe, e1 = pe, e2 = pe, e3 = pe;
                uint e4 = pe, e5 = pe, e6 = pe, e7 = pe;
                uint e8 = pe, e9 = pe, e10 = pe, e11 = pe;
                uint e12 = pe, e13 = pe, e14 = pe, e15 = pe;

                // Bottom-Right corner (pe, pf, ph)
                Xbr4xCorner(pe, pc, pf, pg, ph, pi, pb, pd, pa, h5, i4, f4, i5,
                    ref e15, ref e14, ref e11, ref e13, ref e12, ref e10, ref e7, ref e3);
                // Bottom-Left corner (rotated 90° CW)
                Xbr4xCorner(pe, pa, pd, pi, ph, pg, pb, pf, pc, h5, g0, d0p, g5,
                    ref e12, ref e8, ref e13, ref e4, ref e0, ref e9, ref e14, ref e15);
                // Top-Left corner (rotated 180°)
                Xbr4xCorner(pe, pg, pd, pc, pb, pa, ph, pf, pi, b1, a0, d0p, a1,
                    ref e0, ref e1, ref e4, ref e2, ref e3, ref e5, ref e8, ref e12);
                // Top-Right corner (rotated 270° CW)
                Xbr4xCorner(pe, pi, pf, pa, pb, pc, ph, pd, pg, b1, c4, f4, c1,
                    ref e3, ref e7, ref e2, ref e11, ref e15, ref e6, ref e1, ref e0);

                dst[d0 + dx] = e0; dst[d0 + dx + 1] = e1; dst[d0 + dx + 2] = e2; dst[d0 + dx + 3] = e3;
                dst[d1 + dx] = e4; dst[d1 + dx + 1] = e5; dst[d1 + dx + 2] = e6; dst[d1 + dx + 3] = e7;
                dst[d2 + dx] = e8; dst[d2 + dx + 1] = e9; dst[d2 + dx + 2] = e10; dst[d2 + dx + 3] = e11;
                dst[d3 + dx] = e12; dst[d3 + dx + 1] = e13; dst[d3 + dx + 2] = e14; dst[d3 + dx + 3] = e15;
            }
        }
    }

    /// <summary>Edge-directed xBR 2x pixel-art upscaler for medium-resolution frames (544x416, 640x480).</summary>
    private static void UpscaleXbr2x(ReadOnlySpan<uint> src, int srcW, int srcH, uint[] dst)
    {
        int dstW = srcW * 2;
        for (int y = 0; y < srcH; y++)
        {
            int ym2 = y > 1 ? y - 2 : 0;
            int ym1 = y > 0 ? y - 1 : 0;
            int yp1 = y + 1 < srcH ? y + 1 : srcH - 1;
            int yp2 = y + 2 < srcH ? y + 2 : srcH - 1;

            int rowM2 = ym2 * srcW;
            int rowM1 = ym1 * srcW;
            int row0 = y * srcW;
            int rowP1 = yp1 * srcW;
            int rowP2 = yp2 * srcW;

            int d0 = (y * 2) * dstW;
            int d1 = (y * 2 + 1) * dstW;

            for (int x = 0; x < srcW; x++)
            {
                uint pe = src[row0 + x];
                int xm1 = x > 0 ? x - 1 : 0;
                int xp1 = x + 1 < srcW ? x + 1 : srcW - 1;

                uint pb = src[rowM1 + x];
                uint pd = src[row0 + xm1];
                uint pf = src[row0 + xp1];
                uint ph = src[rowP1 + x];

                int dx = x * 2;
                if (pb == pe && pd == pe && pf == pe && ph == pe)
                {
                    dst[d0 + dx] = pe; dst[d0 + dx + 1] = pe;
                    dst[d1 + dx] = pe; dst[d1 + dx + 1] = pe;
                    continue;
                }

                int xm2 = x > 1 ? x - 2 : 0;
                int xp2 = x + 2 < srcW ? x + 2 : srcW - 1;

                uint a1 = src[rowM2 + xm1], b1 = src[rowM2 + x], c1 = src[rowM2 + xp1];
                uint a0 = src[rowM1 + xm2], pa = src[rowM1 + xm1], pc = src[rowM1 + xp1], c4 = src[rowM1 + xp2];
                uint d0p = src[row0 + xm2], f4 = src[row0 + xp2];
                uint g0 = src[rowP1 + xm2], pg = src[rowP1 + xm1], pi = src[rowP1 + xp1], i4 = src[rowP1 + xp2];
                uint g5 = src[rowP2 + xm1], h5 = src[rowP2 + x], i5 = src[rowP2 + xp1];

                uint q0 = pe, q1 = pe, q2 = pe, q3 = pe;
                Xbr2xCorner(pe, pc, pf, pg, ph, pi, pb, pd, pa, h5, i4, f4, i5, ref q3);
                Xbr2xCorner(pe, pa, pd, pi, ph, pg, pb, pf, pc, h5, g0, d0p, g5, ref q2);
                Xbr2xCorner(pe, pg, pd, pc, pb, pa, ph, pf, pi, b1, a0, d0p, a1, ref q0);
                Xbr2xCorner(pe, pi, pf, pa, pb, pc, ph, pd, pg, b1, c4, f4, c1, ref q1);

                dst[d0 + dx] = q0; dst[d0 + dx + 1] = q1;
                dst[d1 + dx] = q2; dst[d1 + dx + 1] = q3;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Xbr4xCorner(
        uint pe, uint pc, uint pf, uint pg, uint ph, uint pi, uint pb, uint pd, uint pa,
        uint h5, uint i4, uint f4, uint i5,
        ref uint n15, ref uint n14, ref uint n11, ref uint n13, ref uint n12, ref uint n10, ref uint n7, ref uint n3)
    {
        if (pe == ph || pe == pf) return;

        int e = WeightedDistance(pe, pc) + WeightedDistance(pe, pg) + WeightedDistance(pi, h5) + WeightedDistance(pi, f4) + 4 * WeightedDistance(ph, pf);
        int i = WeightedDistance(ph, pd) + WeightedDistance(ph, i5) + WeightedDistance(pf, i4) + WeightedDistance(pf, pb) + 4 * WeightedDistance(pe, pi);
        if (e >= i) return;

        uint px = WeightedDistance(pe, pf) <= WeightedDistance(pe, ph) ? pf : ph;
        bool ke = WeightedDistance(pf, pg) * 2 <= WeightedDistance(ph, pc);
        bool ki = WeightedDistance(ph, pc) * 2 <= WeightedDistance(pf, pg);

        if (ke && !ki)
        {
            // Shallow horizontal slope
            n14 = Blend(n14, px, 192);
            n15 = px;
            n11 = Blend(n11, px, 128);
            n13 = Blend(n13, px, 64);
            n12 = Blend(n12, px, 32);
        }
        else if (ki && !ke)
        {
            // Steep vertical slope
            n11 = Blend(n11, px, 192);
            n15 = px;
            n14 = Blend(n14, px, 128);
            n7 = Blend(n7, px, 64);
            n3 = Blend(n3, px, 32);
        }
        else
        {
            // 45-degree diagonal edge
            n15 = px;
            n14 = Blend(n14, px, 192);
            n11 = Blend(n11, px, 192);
            n10 = Blend(n10, px, 64);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Xbr2xCorner(
        uint pe, uint pc, uint pf, uint pg, uint ph, uint pi, uint pb, uint pd, uint pa,
        uint h5, uint i4, uint f4, uint i5,
        ref uint corner)
    {
        if (pe == ph || pe == pf) return;
        int e = WeightedDistance(pe, pc) + WeightedDistance(pe, pg) + WeightedDistance(pi, h5) + WeightedDistance(pi, f4) + 4 * WeightedDistance(ph, pf);
        int i = WeightedDistance(ph, pd) + WeightedDistance(ph, i5) + WeightedDistance(pf, i4) + WeightedDistance(pf, pb) + 4 * WeightedDistance(pe, pi);
        if (e >= i) return;

        uint px = WeightedDistance(pe, pf) <= WeightedDistance(pe, ph) ? pf : ph;
        corner = Blend(corner, px, 192);
    }

    /// <summary>Perceptual YUV weighted colour distance (standard xBR weights: Y=48, U=7, V=6).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WeightedDistance(uint a, uint b)
    {
        if (a == b) return 0;
        int dr = (int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF);
        int dg = (int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF);
        int db = (int)(a & 0xFF) - (int)(b & 0xFF);
        int dy = Math.Abs((299 * dr + 587 * dg + 114 * db) >> 10);
        int du = Math.Abs((-169 * dr - 331 * dg + 500 * db) >> 10);
        int dv = Math.Abs((500 * dr - 419 * dg - 81 * db) >> 10);
        return dy * 48 + du * 7 + dv * 6;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Blend(uint dst, uint src, int alpha256)
    {
        int inv = 256 - alpha256;
        int r = (((int)((dst >> 16) & 0xFF) * inv + (int)((src >> 16) & 0xFF) * alpha256) + 128) >> 8;
        int g = (((int)((dst >> 8) & 0xFF) * inv + (int)((src >> 8) & 0xFF) * alpha256) + 128) >> 8;
        int b = (((int)(dst & 0xFF) * inv + (int)(src & 0xFF) * alpha256) + 128) >> 8;
        return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
    }

    /// <summary>
    /// CRT look: slight barrel curvature with dark tube bezel, phosphor bright-pass glow, horizontal scanlines,
    /// repeating RGB shadow-mask triad, and subtle edge vignette.
    /// </summary>
    private static void ApplyCrtLook(ReadOnlySpan<uint> src, int width, int height, int srcHeight, int scale, uint[] dst)
    {
        float invW = 1f / width;
        float invH = 1f / height;
        float scanPeriod = scale > 1 ? scale : (srcHeight >= 900 ? 2f : 1f);
        int glowStep = Math.Max(1, scale / 2);

        for (int oy = 0; oy < height; oy++)
        {
            float ny = ((oy + 0.5f) * invH) * 2f - 1f;
            float ny2 = ny * ny;
            int outRow = oy * width;

            for (int ox = 0; ox < width; ox++)
            {
                float nx = ((ox + 0.5f) * invW) * 2f - 1f;
                float r2 = nx * nx + ny2;
                float distort = 1f + CrtCurvature * r2;
                float ux = nx * distort;
                float uy = ny * distort;

                float absUx = MathF.Abs(ux);
                float absUy = MathF.Abs(uy);
                if (absUx >= 1f || absUy >= 1f)
                {
                    dst[outRow + ox] = CrtBezelColor;
                    continue;
                }

                // Soft bezel edge roll-off in the outermost 1.5%
                float edgeMax = absUx > absUy ? absUx : absUy;
                float bezelFade = edgeMax > 0.985f ? Math.Clamp((1f - edgeMax) / 0.015f, 0f, 1f) : 1f;

                float fx = (ux * 0.5f + 0.5f) * width;
                float fy = (uy * 0.5f + 0.5f) * height;
                int sx = Math.Clamp((int)fx, 0, width - 1);
                int sy = Math.Clamp((int)fy, 0, height - 1);

                uint center = src[sy * width + sx];
                float r = (center >> 16) & 0xFF;
                float g = (center >> 8) & 0xFF;
                float b = center & 0xFF;

                // Phosphor glow / halation: bright-pass 4-tap cross halo around lit pixels
                int sxL = sx >= glowStep ? sx - glowStep : 0;
                int sxR = sx + glowStep < width ? sx + glowStep : width - 1;
                int syU = sy >= glowStep ? sy - glowStep : 0;
                int syD = sy + glowStep < height ? sy + glowStep : height - 1;

                uint nL = src[sy * width + sxL];
                uint nR = src[sy * width + sxR];
                uint nU = src[syU * width + sx];
                uint nD = src[syD * width + sx];

                float gR = BrightPass(nL >> 16) + BrightPass(nR >> 16) + BrightPass(nU >> 16) + BrightPass(nD >> 16);
                float gG = BrightPass(nL >> 8) + BrightPass(nR >> 8) + BrightPass(nU >> 8) + BrightPass(nD >> 8);
                float gB = BrightPass(nL) + BrightPass(nR) + BrightPass(nU) + BrightPass(nD);

                // Subtle 14% phosphor bloom
                r += gR * 0.055f;
                g += gG * 0.055f;
                b += gB * 0.055f;

                // Scanline modulation aligned to source raster lines
                float scanPhase = (fy / scanPeriod) - MathF.Floor(fy / scanPeriod);
                float scanGain = 0.64f + 0.40f * MathF.Sin(scanPhase * MathF.PI);

                // RGB shadow mask triad
                int triad = ox % 3;
                float maskR = triad == 0 ? 1.06f : 0.90f;
                float maskG = triad == 1 ? 1.06f : 0.90f;
                float maskB = triad == 2 ? 1.06f : 0.90f;

                // Gentle tube vignette + bezel fade
                float vig = (1f - 0.06f * r2) * bezelFade;
                float gain = scanGain * vig;

                int rFinal = ClampByte((int)(r * gain * maskR + 0.5f));
                int gFinal = ClampByte((int)(g * gain * maskG + 0.5f));
                int bFinal = ClampByte((int)(b * gain * maskB + 0.5f));
                dst[outRow + ox] = 0xFF000000u | ((uint)rFinal << 16) | ((uint)gFinal << 8) | (uint)bFinal;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BrightPass(uint channelBits)
    {
        float v = (channelBits & 0xFF) - 96f;
        return v > 0f ? v : 0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampByte(int v) => v < 0 ? 0 : (v > 255 ? 255 : v);
}
