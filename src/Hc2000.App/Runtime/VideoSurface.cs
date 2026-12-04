using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Hc2000.App.Configuration;
using Hc2000.Machine.Video;

namespace Hc2000.App.Runtime;

public enum ScreenBorderMode
{
    Thin = 0,
    None = 1,
    Full = 2
}

/// <summary>UI-owned bitmap. Publication copies ARGB values; no worker-owned storage is retained.</summary>
public sealed class VideoSurface : Control, IDisposable
{
    public IImage? Source { get; private set; }
    public Stretch Stretch { get; set; } = Stretch.None;
    public const int FullFrameWidth = 352;
    public const int FullFrameHeight = 296;
    public const int PictureOriginX = 48;
    public const int PictureOriginY = 40;
    public const int PictureWidth = 256;
    public const int PictureHeight = 192;
    public const int ThinBorderPixels = 8;
    public const int ThinOriginX = PictureOriginX - ThinBorderPixels;
    public const int ThinOriginY = PictureOriginY - ThinBorderPixels;
    public const int ThinWidth = PictureWidth + ThinBorderPixels * 2;
    public const int ThinHeight = PictureHeight + ThinBorderPixels * 2;

    public static (int X, int Y, int Width, int Height) CropRect(ScreenBorderMode mode) => mode switch
    {
        ScreenBorderMode.None => (PictureOriginX, PictureOriginY, PictureWidth, PictureHeight),
        ScreenBorderMode.Full => (0, 0, FullFrameWidth, FullFrameHeight),
        _ => (ThinOriginX, ThinOriginY, ThinWidth, ThinHeight)
    };

    public static Size DefaultLogicalSize(ScreenBorderMode mode)
    {
        var (_, _, w, h) = CropRect(mode);
        return new Size(w, h);
    }

    public static ScreenBorderMode ParseBorderMode(string? value) => value?.Trim() switch
    {
        "None" => ScreenBorderMode.None,
        "Full" => ScreenBorderMode.Full,
        _ => ScreenBorderMode.Thin
    };

    public static string FormatBorderMode(ScreenBorderMode mode) => mode switch
    {
        ScreenBorderMode.None => "None",
        ScreenBorderMode.Full => "Full",
        _ => "Thin"
    };

    private WriteableBitmap? bitmap;
    private byte[]? pixelBytes;
    private uint[]? enhancedPixels;
    private uint[]? composedPixels;
    private int composedWidth;
    private int composedHeight;
    private bool composedAlreadyPolished;
    private readonly AppDisplayPolishPipeline polishPipeline = new();
    private WriteableBitmap? polishedBitmap;
    private byte[]? polishedBytes;
    private bool cpuPolishedDirty;
    private bool preparedSourceReady;
    private uint[]? preparedSnapshot;
    // The machine frame's logical size (W x H machine pixels) the surface occupies. The display
    // bitmap is 2W x 2H for the X1 overlay, so its size is not what the control sizes from
    // (hc2000-app-blank-screen-after-cold-start-150).
    private Size _machineLogical = new(ThinWidth, ThinHeight);
    public int Scale { get; private set; } = 2;
    public long? PresentedMasterTick { get; private set; }
    public VideoFrame? LastFrame { get; private set; }
    /// <summary>When true, bypasses the Skia GPU shader path and always uses the deterministic CPU path.</summary>
    public bool ForceCpuPolishPath { get; set; }
    /// <summary>Which polish backend executed on the latest Render pass.</summary>
    public DisplayPolishBackend LastRenderBackend { get; private set; }
    /// <summary>CPU-polished bitmap produced for software/headless rendering or direct test inspection.</summary>
    internal WriteableBitmap? PolishedBitmap => polishedBitmap;
    private DisplayPolishMode displayPolish = DisplayPolishMode.PixelExact;
    public DisplayPolishMode DisplayPolish
    {
        get => displayPolish;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (displayPolish == value) return;
            displayPolish = value;
            RefreshPolishForCurrentFrame(resetPhosphor: false);
            InvalidateVisual();
        }
    }
    private PhosphorFadeMode phosphorFade = PhosphorFadeMode.Off;
    public PhosphorFadeMode PhosphorFade
    {
        get => phosphorFade;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (phosphorFade == value) return;
            phosphorFade = value;
            RefreshPolishForCurrentFrame(resetPhosphor: value == PhosphorFadeMode.Off);
            InvalidateVisual();
        }
    }
    private bool IsPolishActive => displayPolish != DisplayPolishMode.PixelExact || phosphorFade != PhosphorFadeMode.Off;
    private ScreenBorderMode borderMode = ScreenBorderMode.Thin;
    public ScreenBorderMode BorderMode
    {
        get => borderMode;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (borderMode == value) return;
            borderMode = value;
            if (LastFrame is not null)
            {
                Present(LastFrame);
            }
            else
            {
                _machineLogical = DefaultLogicalSize(borderMode);
                SetScale(Scale);
                InvalidateVisual();
            }
        }
    }
    private PresentationMode presentationMode = PresentationMode.Faithful;
    public PresentationMode PresentationMode
    {
        get => presentationMode;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (presentationMode == value) return;
            presentationMode = value;
            if (LastFrame is not null) Present(LastFrame);
            else InvalidateVisual();
        }
    }
    public VideoSurface()
    {
        Width = _machineLogical.Width * Scale; Height = _machineLogical.Height * Scale;
        Stretch = Stretch.None;
        Focusable = true;
        PointerPressed += (_, _) => Focus();
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }
    // Image has no peer of its own, so the default one hides it from accessibility; expose the screen as an image.
    protected override AutomationPeer OnCreateAutomationPeer() => new SurfaceAutomationPeer(this);
    private sealed class SurfaceAutomationPeer(VideoSurface owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
    public void SetScale(int scale)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (scale < 1 || scale > 8) throw new ArgumentOutOfRangeException(nameof(scale));
        Scale = scale;
        // Size the control from the machine frame's logical size (W x H machine pixels), not from
        // the display bitmap's size: at 0.1.150 the overlay path used the 2W x 2H mask's physical
        // pixel count, inflating the overlay-ON surface to 1408 x 1184 at scale 2, so a 704 x 592
        // window showed only a clipped slice and the composed ink rows fell off-screen (blank
        // screen, hc2000-app-blank-screen-after-cold-start-150).
        Width = _machineLogical.Width * scale;
        Height = _machineLogical.Height * scale;
        Stretch = Stretch.Fill;
    }
    /// <summary>Presents <paramref name="frame"/> on the surface bitmap. Returns the previously presented frame
    /// if different from <paramref name="frame"/> so the caller can recycle it.</summary>
    public VideoFrame? Present(VideoFrame frame)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Pixels.Length != checked(frame.Width * frame.Height))
            throw new ArgumentException("Frame dimensions/pixel count mismatch.", nameof(frame));
        // The shipped X1 overlay (0.1.122 Ula.PublishOverlay) is a straight-alpha 2x2 mask of the base frame;
        // the renderer composes it, never decodes guest text. Validated before any mutation: a malformed mask
        // fails closed and the prior presentation stays untouched (ADR hc2000-x1-app-adoption-v1).
        var mask = frame as TextOverlayVideoFrame is { } t ? t.TextOverlay : null;
        if (mask is not null && (mask.Width != frame.Width * 2 || mask.Height != frame.Height * 2
            || mask.Pixels.Length != checked(mask.Width * mask.Height) || mask.MasterTick != frame.MasterTick))
            throw new ArgumentException("TextOverlay mask dimensions, pixel count or MasterTick mismatch.", nameof(frame));

        // When presentation mode is CrispText or SplitComparison on a standard 352x296 frame:
        bool useEnhancement = presentationMode != PresentationMode.Faithful &&
                              frame.Width == CrispTextEnhancer.FrameWidth &&
                              frame.Height == CrispTextEnhancer.FrameHeight;

        var (cropX, cropY, cropW, cropH) = frame.Width == FullFrameWidth && frame.Height == FullFrameHeight
            ? CropRect(borderMode)
            : (0, 0, frame.Width, frame.Height);

        bool twoX = useEnhancement || mask is not null;
        var width = twoX ? cropW * 2 : cropW;
        var height = twoX ? cropH * 2 : cropH;
        // The display bitmap is 96 dpi on both paths: the render path drops the content of
        // non-96-dpi bitmaps (the overlay-ON blank screen at 0.1.150; headless repro in
        // hc2000-app-blank-screen-after-cold-start-150), so the machine-logical W x H the surface
        // occupies rides _machineLogical instead of a 192 dpi display trick. The composed mask
        // bitmap stays 2W x 2H pixels; at scale s it is stretched s/2 onto the s x (W x H) control.
        _machineLogical = new Size(cropW, cropH);
        if (bitmap is null || bitmap.PixelSize != new PixelSize(width, height))
        {
            Source = null; bitmap?.Dispose();
            bitmap = new(new(width, height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            Source = bitmap; SetScale(Scale);
        }
        else if (Width != _machineLogical.Width * Scale || Height != _machineLogical.Height * Scale)
        {
            SetScale(Scale);
        }
        // ARGB uint -> BGRA bytes on little-endian hosts; explicit conversion also supports big endian.
        // Reuse the staging buffer across presents so 50 Hz frames do not churn the Large Object Heap.
        var neededBytes = checked(width * height * 4);
        if (pixelBytes is null || pixelBytes.Length < neededBytes)
            pixelBytes = new byte[neededBytes];
        var bytes = pixelBytes;
        if (useEnhancement)
        {
            var enhancedCount = CrispTextEnhancer.EnhancedWidth * CrispTextEnhancer.EnhancedHeight;
            if (enhancedPixels is null || enhancedPixels.Length != enhancedCount)
                enhancedPixels = new uint[enhancedCount];
            CrispTextEnhancer.Enhance(frame, presentationMode, enhancedPixels);
            var srcOriginX = cropX * 2;
            var srcOriginY = cropY * 2;
            if (BitConverter.IsLittleEndian)
            {
                var rowBytes = width * 4;
                for (var y = 0; y < height; y++)
                {
                    var row = enhancedPixels.AsSpan((srcOriginY + y) * CrispTextEnhancer.EnhancedWidth + srcOriginX, width);
                    MemoryMarshal.AsBytes(row).CopyTo(bytes.AsSpan(y * rowBytes, rowBytes));
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var p = enhancedPixels[(srcOriginY + y) * CrispTextEnhancer.EnhancedWidth + (srcOriginX + x)];
                        int j = (y * width + x) * 4;
                        bytes[j] = (byte)p; bytes[j + 1] = (byte)(p >> 8);
                        bytes[j + 2] = (byte)(p >> 16); bytes[j + 3] = (byte)(p >> 24);
                    }
            }
        }
        else if (mask is null)
        {
            var pixels = frame.Pixels.Span;
            if (BitConverter.IsLittleEndian)
            {
                var rowBytes = width * 4;
                for (var y = 0; y < height; y++)
                {
                    var row = pixels.Slice((cropY + y) * frame.Width + cropX, width);
                    MemoryMarshal.AsBytes(row).CopyTo(bytes.AsSpan(y * rowBytes, rowBytes));
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var p = pixels[(cropY + y) * frame.Width + (cropX + x)];
                        int j = (y * width + x) * 4;
                        bytes[j] = (byte)p; bytes[j + 1] = (byte)(p >> 8);
                        bytes[j + 2] = (byte)(p >> 16); bytes[j + 3] = (byte)(p >> 24);
                    }
            }
        }
        else
        {
            var maskOriginX = cropX * 2;
            var maskOriginY = cropY * 2;
            var pixels = frame.Pixels.Span;
            var maskPixels = mask.Pixels.Span;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var p = Compose(
                        pixels[(cropY + (y / 2)) * frame.Width + (cropX + (x / 2))],
                        maskPixels[(maskOriginY + y) * mask.Width + (maskOriginX + x)]);
                    int j = (y * width + x) * 4;
                    bytes[j] = (byte)p; bytes[j + 1] = (byte)(p >> 8);
                    bytes[j + 2] = (byte)(p >> 16); bytes[j + 3] = (byte)(p >> 24);
                }
        }
        using (var target = bitmap.Lock())
            for (var y = 0; y < height; y++)
                Marshal.Copy(bytes, y * width * 4, target.Address + y * target.RowBytes, width * 4);
        var previous = LastFrame;
        bool isNewFrame = !ReferenceEquals(previous, frame);
        CaptureComposedPixels(bytes, width, height, frame.AlreadyPolished, advancePhosphor: isNewFrame);
        LastFrame = frame;
        PresentedMasterTick = frame.MasterTick; InvalidateVisual();
        return ReferenceEquals(previous, frame) ? null : previous;
    }

    private void CaptureComposedPixels(byte[] bgraBytes, int width, int height, bool alreadyPolished, bool advancePhosphor)
    {
        int count = checked(width * height);
        if (composedPixels is null || composedPixels.Length < count)
            composedPixels = new uint[count];
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.Cast<byte, uint>(bgraBytes.AsSpan(0, count * 4)).CopyTo(composedPixels.AsSpan(0, count));
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                int j = i * 4;
                composedPixels[i] = (uint)bgraBytes[j]
                    | ((uint)bgraBytes[j + 1] << 8)
                    | ((uint)bgraBytes[j + 2] << 16)
                    | ((uint)bgraBytes[j + 3] << 24);
            }
        }
        composedWidth = width;
        composedHeight = height;
        composedAlreadyPolished = alreadyPolished;

        if (IsPolishActive)
        {
            var prepared = polishPipeline.PrepareSource(
                composedPixels.AsSpan(0, count), width, height, displayPolish, phosphorFade, alreadyPolished, advancePhosphor);
            if (preparedSnapshot is null || preparedSnapshot.Length < count)
                preparedSnapshot = new uint[count];
            prepared.CopyTo(preparedSnapshot.AsSpan(0, count));
            preparedSourceReady = true;
            cpuPolishedDirty = true;
        }
        else
        {
            preparedSourceReady = false;
            cpuPolishedDirty = false;
            if (phosphorFade == PhosphorFadeMode.Off)
                polishPipeline.ResetPhosphorHistory();
        }
    }

    private void RefreshPolishForCurrentFrame(bool resetPhosphor)
    {
        if (resetPhosphor)
            polishPipeline.ResetPhosphorHistory();
        if (composedPixels is null || composedWidth <= 0 || composedHeight <= 0)
        {
            preparedSourceReady = false;
            cpuPolishedDirty = false;
            return;
        }
        if (!IsPolishActive)
        {
            preparedSourceReady = false;
            cpuPolishedDirty = false;
            return;
        }
        int count = checked(composedWidth * composedHeight);
        var prepared = polishPipeline.PrepareSource(
            composedPixels.AsSpan(0, count), composedWidth, composedHeight, displayPolish, phosphorFade,
            composedAlreadyPolished, advancePhosphor: false);
        if (preparedSnapshot is null || preparedSnapshot.Length < count)
            preparedSnapshot = new uint[count];
        prepared.CopyTo(preparedSnapshot.AsSpan(0, count));
        preparedSourceReady = true;
        cpuPolishedDirty = true;
    }

    internal WriteableBitmap? EnsureCpuPolishedBitmap()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsPolishActive || composedPixels is null || composedWidth <= 0 || composedHeight <= 0)
            return null;
        if (!cpuPolishedDirty && polishedBitmap is not null)
            return polishedBitmap;

        int count = checked(composedWidth * composedHeight);
        var output = polishPipeline.Process(
            composedPixels.AsSpan(0, count),
            composedWidth,
            composedHeight,
            displayPolish,
            phosphorFade,
            composedAlreadyPolished,
            advancePhosphor: false);
        int outW = polishPipeline.OutputWidth;
        int outH = polishPipeline.OutputHeight;

        if (polishedBitmap is null || polishedBitmap.PixelSize != new PixelSize(outW, outH))
        {
            polishedBitmap?.Dispose();
            polishedBitmap = new WriteableBitmap(new PixelSize(outW, outH), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        int neededBytes = checked(outW * outH * 4);
        if (polishedBytes is null || polishedBytes.Length < neededBytes)
            polishedBytes = new byte[neededBytes];
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(output).CopyTo(polishedBytes.AsSpan(0, neededBytes));
        }
        else
        {
            for (int i = 0; i < output.Length; i++)
            {
                uint p = output[i];
                int j = i * 4;
                polishedBytes[j] = (byte)p;
                polishedBytes[j + 1] = (byte)(p >> 8);
                polishedBytes[j + 2] = (byte)(p >> 16);
                polishedBytes[j + 3] = (byte)(p >> 24);
            }
        }
        using (var target = polishedBitmap.Lock())
            for (int y = 0; y < outH; y++)
                Marshal.Copy(polishedBytes, y * outW * 4, target.Address + y * target.RowBytes, outW * 4);
        cpuPolishedDirty = false;
        return polishedBitmap;
    }

    private bool CanTrySkiaGpuPath()
    {
        var platformImpl = TopLevel.GetTopLevel(this)?.PlatformImpl;
        if (platformImpl is null) return false;
        var typeName = platformImpl.GetType().FullName;
        return typeName is not null && !typeName.Contains("Headless", StringComparison.OrdinalIgnoreCase);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is null)
        {
            LastRenderBackend = DisplayPolishBackend.None;
            return;
        }

        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var destRect = Stretch switch
        {
            Stretch.None => new Rect(0, 0, Source.Size.Width, Source.Size.Height),
            Stretch.Uniform => FitUniform(Source.Size, bounds),
            _ => bounds
        };

        if (!IsPolishActive || !preparedSourceReady || composedWidth <= 0 || composedHeight <= 0)
        {
            LastRenderBackend = DisplayPolishBackend.None;
            context.DrawImage(Source, new Rect(Source.Size), destRect);
            return;
        }

        if (!ForceCpuPolishPath && SkiaDisplayPolishRenderer.IsShaderCompiled && CanTrySkiaGpuPath() && preparedSnapshot is not null)
        {
            int count = checked(composedWidth * composedHeight);
            var gpuSource = SkiaDisplayPolishRenderer.CreateBgraImage(preparedSnapshot.AsSpan(0, count), composedWidth, composedHeight);
            if (gpuSource is not null)
            {
                int capturedW = composedWidth;
                int capturedH = composedHeight;
                var capturedMode = displayPolish;
                var capturedAlready = composedAlreadyPolished;
                var capturedPrepared = new uint[count];
                Array.Copy(preparedSnapshot, capturedPrepared, count);

                context.Custom(new DisplayPolishDrawOperation(
                    destRect,
                    gpuSource,
                    capturedW,
                    capturedH,
                    capturedMode,
                    capturedAlready,
                    cpuFallbackImageFactory: () =>
                    {
                        var fallbackPipeline = new AppDisplayPolishPipeline();
                        var outSpan = fallbackPipeline.ProcessPrepared(
                            capturedPrepared, capturedW, capturedH, capturedMode, capturedAlready);
                        return SkiaDisplayPolishRenderer.CreateBgraImage(
                            outSpan, fallbackPipeline.OutputWidth, fallbackPipeline.OutputHeight);
                    },
                    reportBackend: backend => LastRenderBackend = backend));
                return;
            }
        }

        var cpuBitmap = EnsureCpuPolishedBitmap();
        if (cpuBitmap is null)
        {
            LastRenderBackend = DisplayPolishBackend.None;
            context.DrawImage(Source, new Rect(Source.Size), destRect);
            return;
        }
        LastRenderBackend = DisplayPolishBackend.CpuFallback;
        context.DrawImage(cpuBitmap, new Rect(cpuBitmap.Size), destRect);
    }

    private static Rect FitUniform(Size source, Rect bounds)
    {
        if (source.Width <= 0 || source.Height <= 0) return bounds;
        double scale = Math.Min(bounds.Width / source.Width, bounds.Height / source.Height);
        double w = source.Width * scale;
        double h = source.Height * scale;
        return new Rect((bounds.Width - w) / 2, (bounds.Height - h) / 2, w, h);
    }

    /// <summary>Straight (non-premultiplied) alpha blend of the mask pixel over the base pixel.
    /// The shipped producer emits only alpha 0 (transparent paper) or 0xFF (opaque ink); partial
    /// alpha is blended per channel as a defensive contract, and output alpha is forced opaque
    /// because the surface bitmap is AlphaFormat.Opaque.</summary>
    private static uint Compose(uint basePixel, uint maskPixel)
    {
        var a = maskPixel >> 24;
        if (a == 0) return basePixel;
        if (a == 0xFF) return maskPixel;
        uint Blend(byte m, byte b) => (uint)((m * a + b * (byte)(255 - a) + 127) / 255);
        return 0xFF000000u | (Blend((byte)(maskPixel >> 16), (byte)(basePixel >> 16)) << 16)
                   | (Blend((byte)(maskPixel >> 8), (byte)(basePixel >> 8)) << 8)
                   | Blend((byte)maskPixel, (byte)basePixel);
    }
    /// <summary>Discard the prior session's presentation; this does not synthesize a frame.
    /// Returns the previously presented frame if any, so the caller can recycle it.</summary>
    public VideoFrame? ClearPresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        var previous = LastFrame;
        Source = null; bitmap?.Dispose(); bitmap = null; PresentedMasterTick = null;
        polishedBitmap?.Dispose(); polishedBitmap = null;
        polishPipeline.ResetPhosphorHistory();
        composedWidth = 0; composedHeight = 0; composedAlreadyPolished = false;
        preparedSourceReady = false; cpuPolishedDirty = false;
        LastRenderBackend = DisplayPolishBackend.None;
        LastFrame = null;
        _machineLogical = DefaultLogicalSize(borderMode);
        Width = _machineLogical.Width * Scale;
        Height = _machineLogical.Height * Scale;
        return previous;
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess(); ClearPresentation();
    }
}
