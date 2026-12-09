using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Hc2000.App.Configuration;
using SkiaSharp;

namespace Hc2000.App.Runtime;

/// <summary>
/// Skia (Avalonia 12) GPU shader renderer for App display polish. Uses an SkSL <see cref="SKRuntimeEffect"/> when
/// Avalonia's rendering lease provides a GPU <see cref="GRContext"/>; transparently falls back to the deterministic
/// CPU path (<see cref="AppDisplayPolishPipeline"/>) under headless or software rendering.
/// </summary>
internal static class SkiaDisplayPolishRenderer
{
    private static readonly object Sync = new();
    private static SKRuntimeEffect? cachedEffect;
    private static string? compileError;
    private static bool compiled;

    /// <summary>True when the SkSL runtime shader compiled cleanly and is ready for GPU execution.</summary>
    public static bool IsShaderCompiled
    {
        get
        {
            EnsureCompiled();
            return cachedEffect is not null;
        }
    }

    /// <summary>SkSL compilation error text, or null when compiled cleanly.</summary>
    public static string? CompileError
    {
        get
        {
            EnsureCompiled();
            return compileError;
        }
    }

    private static SKRuntimeEffect? EnsureCompiled()
    {
        if (compiled) return cachedEffect;
        lock (Sync)
        {
            if (compiled) return cachedEffect;
            cachedEffect = SKRuntimeEffect.CreateShader(DisplayPolishSksl, out compileError);
            compiled = true;
            return cachedEffect;
        }
    }

    /// <summary>Builds a GPU-ready <see cref="SKShader"/> from the compiled SkSL effect for a prepared source image.</summary>
    public static SKShader? CreateShader(
        SKImage sourceImage,
        int srcWidth,
        int srcHeight,
        float dstWidth,
        float dstHeight,
        DisplayPolishMode mode,
        bool alreadyPolished)
    {
        var effect = EnsureCompiled();
        if (effect is null) return null;

        bool effectiveAlreadyPolished = AppDisplayPolishPipeline.IsAlreadyPolishedSource(srcWidth, srcHeight, alreadyPolished);
        int scale = AppDisplayPolishPipeline.ComputeUpscaleFactor(srcWidth, srcHeight, mode, effectiveAlreadyPolished);
        bool smooth = DisplayPolishOptions.UsesSmooth(mode) && scale > 1;
        int ditherOrder = scale > 1 ? DisplayPolishOptions.DitherFactor(mode) : 0;
        bool crt = DisplayPolishOptions.UsesCrt(mode);

        using var srcShader = sourceImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["uSrcSize"] = new[] { (float)srcWidth, (float)srcHeight },
            ["uDstSize"] = new[] { MathF.Max(1f, dstWidth), MathF.Max(1f, dstHeight) },
            ["uSmooth"] = smooth ? 1f : 0f,
            ["uDither"] = (float)ditherOrder,
            ["uCrt"] = crt ? 1f : 0f
        };
        var children = new SKRuntimeEffectChildren(effect)
        {
            ["uSource"] = srcShader
        };
        return effect.ToShader(uniforms, children);
    }

    /// <summary>Executes the SkSL shader onto an offscreen <see cref="SKSurface"/> for deterministic testing.</summary>
    internal static bool TryRenderOffscreen(
        ReadOnlySpan<uint> preparedSource,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        DisplayPolishMode mode,
        bool alreadyPolished,
        uint[] destination)
    {
        if (destination.Length < checked(dstWidth * dstHeight))
            throw new ArgumentException("Destination buffer too small.", nameof(destination));

        var effect = EnsureCompiled();
        if (effect is null) return false;

        using var srcImage = CreateBgraImage(preparedSource, srcWidth, srcHeight);
        if (srcImage is null) return false;

        using var shader = CreateShader(srcImage, srcWidth, srcHeight, dstWidth, dstHeight, mode, alreadyPolished);
        if (shader is null) return false;

        var info = new SKImageInfo(dstWidth, dstHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var handle = GCHandle.Alloc(destination, GCHandleType.Pinned);
        try
        {
            using var surface = SKSurface.Create(info, handle.AddrOfPinnedObject(), dstWidth * 4);
            if (surface is null) return false;
            using var paint = new SKPaint { Shader = shader, IsAntialias = false };
            surface.Canvas.DrawRect(0, 0, dstWidth, dstHeight, paint);
            surface.Canvas.Flush();
            return true;
        }
        finally
        {
            handle.Free();
        }
    }

    internal static SKImage? CreateBgraImage(ReadOnlySpan<uint> pixels, int width, int height)
    {
        int count = checked(width * height);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var bytes = new byte[count * 4];
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(pixels[..count]).CopyTo(bytes);
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                uint p = pixels[i];
                int j = i * 4;
                bytes[j] = (byte)p;
                bytes[j + 1] = (byte)(p >> 8);
                bytes[j + 2] = (byte)(p >> 16);
                bytes[j + 3] = (byte)(p >> 24);
            }
        }
        using var data = SKData.CreateCopy(bytes);
        return SKImage.FromPixels(info, data, width * 4);
    }

    // SkSL runtime shader: edge-directed xBR smooth corner upscaling + CRT barrel curvature,
    // phosphor bright-pass glow, horizontal scanlines, RGB shadow mask triad and edge vignette.
    // Colour calibration and phosphor persistence are prepared once per frame in PrepareSource so
    // GPU and CPU paths share identical period-monitor colours and decay curves.
    private const string DisplayPolishSksl = """
uniform shader uSource;
uniform float2 uSrcSize;
uniform float2 uDstSize;
uniform float uSmooth;
uniform float uDither;
uniform float uCrt;

float yuvDist(float3 a, float3 b) {
    float3 d = a - b;
    float dy = abs(0.299 * d.r + 0.587 * d.g + 0.114 * d.b);
    float du = abs(-0.169 * d.r - 0.331 * d.g + 0.500 * d.b);
    float dv = abs(0.500 * d.r - 0.419 * d.g - 0.081 * d.b);
    return dy * 48.0 + du * 7.0 + dv * 6.0;
}

float3 sampleTexel(float2 p) {
    float2 c = clamp(p, float2(0.0), uSrcSize - float2(1.0)) + float2(0.5);
    return uSource.eval(c).rgb;
}

float3 sampleXbr(float2 srcPos) {
    float2 cell = floor(srcPos);
    float2 f = fract(srcPos);

    float3 pe = sampleTexel(cell);
    float3 pb = sampleTexel(cell + float2( 0.0, -1.0));
    float3 pd = sampleTexel(cell + float2(-1.0,  0.0));
    float3 pf = sampleTexel(cell + float2( 1.0,  0.0));
    float3 ph = sampleTexel(cell + float2( 0.0,  1.0));

    if (yuvDist(pb, pe) < 0.001 && yuvDist(pd, pe) < 0.001 &&
        yuvDist(pf, pe) < 0.001 && yuvDist(ph, pe) < 0.001) {
        return pe;
    }

    // Mirror subpixel coordinates into the bottom-right quadrant so one corner evaluator handles all 4 quadrants.
    float sx = f.x >= 0.5 ? 1.0 : -1.0;
    float sy = f.y >= 0.5 ? 1.0 : -1.0;
    float2 q = float2(sx > 0.0 ? f.x : 1.0 - f.x, sy > 0.0 ? f.y : 1.0 - f.y);

    float3 hN = sampleTexel(cell + float2(0.0, sy));
    float3 fN = sampleTexel(cell + float2(sx, 0.0));
    if (yuvDist(pe, hN) < 0.001 || yuvDist(pe, fN) < 0.001) {
        return pe;
    }

    float3 bN = sampleTexel(cell + float2(0.0, -sy));
    float3 dN = sampleTexel(cell + float2(-sx, 0.0));
    float3 cN = sampleTexel(cell + float2(sx, -sy));
    float3 gN = sampleTexel(cell + float2(-sx, sy));
    float3 iN = sampleTexel(cell + float2(sx, sy));
    float3 h5 = sampleTexel(cell + float2(0.0, 2.0 * sy));
    float3 f4 = sampleTexel(cell + float2(2.0 * sx, 0.0));
    float3 i4 = sampleTexel(cell + float2(2.0 * sx, sy));
    float3 i5 = sampleTexel(cell + float2(sx, 2.0 * sy));

    float e = yuvDist(pe, cN) + yuvDist(pe, gN) + yuvDist(iN, h5) + yuvDist(iN, f4) + 4.0 * yuvDist(hN, fN);
    float i = yuvDist(hN, dN) + yuvDist(hN, i5) + yuvDist(fN, i4) + yuvDist(fN, bN) + 4.0 * yuvDist(pe, iN);
    if (e >= i) {
        return pe;
    }

    float3 px = yuvDist(pe, fN) <= yuvDist(pe, hN) ? fN : hN;
    float dFG = yuvDist(fN, gN);
    float dHC = yuvDist(hN, cN);
    float diag = q.x + q.y;
    float edge = 1.5;
    if (dFG * 2.0 <= dHC && dHC * 2.0 > dFG) {
        diag = q.x * 0.5 + q.y;
        edge = 1.25;
    } else if (dHC * 2.0 <= dFG && dFG * 2.0 > dHC) {
        diag = q.x + q.y * 0.5;
        edge = 1.25;
    }
    float blend = clamp((diag - (edge - 0.25)) * 4.0, 0.0, 1.0);
    return mix(pe, px, blend);
}

float bayer2(float2 p) {
    float2 q = floor(mod(p, 2.0));
    return q.y * 3.0 + q.x * (2.0 - 4.0 * q.y);
}

float bayerThreshold(float2 p, float order) {
    if (order > 6.0) {
        float v = 16.0 * bayer2(p) + 4.0 * bayer2(floor(p * 0.5)) + bayer2(floor(p * 0.25));
        return (v + 0.5) / 64.0;
    }
    float v4 = 4.0 * bayer2(p) + bayer2(floor(p * 0.5));
    return (v4 + 0.5) / 16.0;
}

float3 sampleDithered(float2 srcPos, float order) {
    float2 sub = floor(srcPos * order);
    float2 centerPos = clamp((sub + float2(0.5)) / order - float2(0.5), float2(0.0), uSrcSize - float2(1.0));
    float2 cell0 = floor(centerPos);
    float2 cell1 = min(cell0 + float2(1.0), uSrcSize - float2(1.0));
    float2 f = clamp((centerPos - cell0 - float2(0.10)) * 1.25, float2(0.0), float2(1.0));
    float halfOrder = order * 0.5;
    float tx = bayerThreshold(sub, order);
    float ty = bayerThreshold(sub + float2(halfOrder), order);
    float2 picked = float2(f.x > tx ? cell1.x : cell0.x, f.y > ty ? cell1.y : cell0.y);
    return sampleTexel(picked);
}

float3 sampleBase(float2 uv) {
    float2 srcPos = uv * uSrcSize;
    if (uSmooth > 0.5) {
        return sampleXbr(srcPos);
    }
    if (uDither > 0.5) {
        return sampleDithered(srcPos, uDither);
    }
    return sampleTexel(floor(srcPos));
}

float3 brightPass(float3 c) {
    return max(c - float3(96.0 / 255.0), float3(0.0));
}

half4 main(float2 fragCoord) {
    float2 uv = fragCoord / uDstSize;

    if (uCrt < 0.5) {
        float3 col = sampleBase(uv);
        return half4(half3(col), 1.0);
    }

    // Slight barrel curvature (k = 0.045) with dark tube bezel
    float2 n = uv * 2.0 - float2(1.0);
    float r2 = dot(n, n);
    float2 u = n * (1.0 + 0.045 * r2);
    float edgeMax = max(abs(u.x), abs(u.y));
    if (edgeMax >= 1.0) {
        return half4(5.0 / 255.0, 5.0 / 255.0, 8.0 / 255.0, 1.0);
    }
    float bezelFade = edgeMax > 0.985 ? clamp((1.0 - edgeMax) / 0.015, 0.0, 1.0) : 1.0;

    float2 cuv = u * 0.5 + float2(0.5);
    float3 col = sampleBase(cuv);

    // 4-tap phosphor glow / halation
    float2 stepUv = float2(1.0) / max(uSrcSize, float2(1.0)) * 0.5;
    float3 glow = brightPass(sampleBase(cuv + float2(-stepUv.x, 0.0)))
                + brightPass(sampleBase(cuv + float2( stepUv.x, 0.0)))
                + brightPass(sampleBase(cuv + float2(0.0, -stepUv.y)))
                + brightPass(sampleBase(cuv + float2(0.0,  stepUv.y)));
    col = col + glow * 0.055;

    // Scanlines aligned to source raster lines
    float scanLine = cuv.y * uSrcSize.y;
    float scanPhase = fract(scanLine);
    float scanGain = 0.64 + 0.40 * sin(scanPhase * 3.14159265);

    // RGB shadow-mask triad
    float triad = mod(floor(fragCoord.x), 3.0);
    float3 mask = triad < 0.5
        ? float3(1.06, 0.90, 0.90)
        : (triad < 1.5 ? float3(0.90, 1.06, 0.90) : float3(0.90, 0.90, 1.06));

    float vig = (1.0 - 0.06 * r2) * bezelFade;
    col = clamp(col * (scanGain * vig) * mask, float3(0.0), float3(1.0));
    return half4(half3(col), 1.0);
}
""";
}

/// <summary>
/// Avalonia 12 custom draw operation that renders the polished frame on Skia's GPU backend via
/// <see cref="SKRuntimeEffect"/> when a <see cref="GRContext"/> is present, and seamlessly falls back to the
/// deterministic CPU-polished image otherwise (software Skia / headless).
/// </summary>
internal sealed class DisplayPolishDrawOperation : ICustomDrawOperation
{
    private readonly Rect bounds;
    private readonly SKImage? gpuSourceImage;
    private readonly int srcWidth;
    private readonly int srcHeight;
    private readonly DisplayPolishMode mode;
    private readonly bool alreadyPolished;
    private readonly Func<SKImage?> cpuFallbackImageFactory;
    private readonly Action<DisplayPolishBackend> reportBackend;

    public DisplayPolishDrawOperation(
        Rect bounds,
        SKImage? gpuSourceImage,
        int srcWidth,
        int srcHeight,
        DisplayPolishMode mode,
        bool alreadyPolished,
        Func<SKImage?> cpuFallbackImageFactory,
        Action<DisplayPolishBackend> reportBackend)
    {
        this.bounds = bounds;
        this.gpuSourceImage = gpuSourceImage;
        this.srcWidth = srcWidth;
        this.srcHeight = srcHeight;
        this.mode = mode;
        this.alreadyPolished = alreadyPolished;
        this.cpuFallbackImageFactory = cpuFallbackImageFactory;
        this.reportBackend = reportBackend;
    }

    public Rect Bounds => bounds;

    public bool Equals(ICustomDrawOperation? other) => false;

    public bool HitTest(Point p) => bounds.Contains(p);

    public void Render(ImmediateDrawingContext context)
    {
        var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (leaseFeature is null) return;

        using var lease = leaseFeature.Lease();
        var canvas = lease.SkCanvas;
        var dstRect = new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height);

        // GPU path: only run the SkSL shader when Skia is backed by a real GPU GRContext.
        if (lease.GrContext is not null && gpuSourceImage is not null && SkiaDisplayPolishRenderer.IsShaderCompiled)
        {
            using var shader = SkiaDisplayPolishRenderer.CreateShader(
                gpuSourceImage, srcWidth, srcHeight, (float)bounds.Width, (float)bounds.Height, mode, alreadyPolished);
            if (shader is not null)
            {
                using var paint = new SKPaint { Shader = shader, IsAntialias = false };
                canvas.DrawRect(dstRect, paint);
                reportBackend(DisplayPolishBackend.SkiaGpuShader);
                return;
            }
        }

        // Software Skia fallback: draw the deterministic CPU-polished image.
        using var cpuImage = cpuFallbackImageFactory();
        if (cpuImage is not null)
        {
            canvas.DrawImage(cpuImage, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            reportBackend(DisplayPolishBackend.CpuFallback);
        }
    }

    public void Dispose()
    {
        gpuSourceImage?.Dispose();
    }
}
