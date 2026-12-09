using System.Text.Json.Serialization;
using Hc2000.Machine.Timing;
using Hc2000.Machine.Video;

namespace Hc2000.Machine.Expansion;

internal enum X2CommandKind { Clear, FillRectangle, CopyRectangle, SetPalette, Present, DrawGlyph, ScrollUp, DrawSpans }
internal enum X2CommandState { Idle, Pending, Done, Cancelled }
internal enum X2CommandResult { Accepted, Busy, Invalid, TimeLimit }

internal readonly record struct X2Command(X2CommandKind Kind, int X = 0, int Y = 0, int Width = 0,
    int Height = 0, int SourceX = 0, int SourceY = 0, byte Colour = 0, int PaletteIndex = 0,
    byte Red = 0, byte Green = 0, byte Blue = 0, uint GlyphRows = 0, byte Background = 0);
// ShowsUla (hc2000-x2-ula-mode): the card's output is the ULA's picture. Written only when set, so the snapshots made before
// the ULA mode existed read back unchanged and mean what they meant then: the card showed its own surface.
// ConsoleFont (hc2000-x2-font): the console's FONT choice plus one, 0 for none (each mode's own cell), written only when
// chosen, so the snapshots made before FONT read back as they were.
// Console (hc2000-x2-snapshot-modes): the console's cursor, colours, window and cells; null in a snapshot made
// before it, which restores the console fresh, as it did then.
// ModeBack and ModeFront (the metadata, hc2000-x2-snapshot-modes): MODE 1 and 2's back and front planes, which are not in
// the arena (only MODE 0's are, in the RAM asset); null in MODE 0.
// Cursor (hc2000-mouse-cursor-driver): the pointer, written only when not at power-on.
// PolishedUla / PolishSettings (hc2000-display-polish): X2 Mode 5 polished ULA state, written only when set / non-default.
internal sealed record X2EngineState(int Version, X2CommandState State, X2Command Active, uint Tag,
    long DueTick, long Token, bool PresentPending, ExpansionX2SurfaceState Back, byte[] Front, ExpansionX2SurfaceState Display,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ShowsUla = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ConsoleFont = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2ConsoleState? Console = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2CursorState? Cursor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PolishedUla = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2PolishSettings? PolishSettings = null);
internal sealed record X2EngineMetadata(int Version, X2CommandState State, X2Command Active, uint Tag,
    long DueTick, long Token, bool PresentPending, uint[] BackPalette, ExpansionX2SurfaceState Display,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ShowsUla = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ConsoleFont = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2ConsoleState? Console = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? ModeBack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? ModeFront = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2CursorState? Cursor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PolishedUla = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] X2PolishSettings? PolishSettings = null);

/// <summary>
/// Internal bounded X2 command engine. V1 timing is a deterministic software policy, not a
/// measured card speed. A port ABI, DMA endpoint, video-boundary hook and HCS wiring are separate.
/// </summary>
internal sealed class ExpansionX2Engine
{
    private const int CompletionKind = 1;
    private readonly DeviceScheduler scheduler;
    private readonly int deviceId;
    private readonly Func<X2CommandKind, bool>? canSubmit;
    private readonly Action<X2CommandKind>? onCommandCompleted;
    private readonly ExpansionX2Surface surface;
    private readonly Memory<byte> front;
    private Memory<byte> activeFront;
    private byte[]? mode1Front;
    private byte[]? mode2Front;
    private ExpansionX2SurfaceState displayed;
    private X2Command active;
    private long token;
    private bool presentPending;
    private ExpansionX2Presenter? presenter;
    internal bool OffloadPresentation { get; set; } = true;
    // The ULA modes (hc2000-x2-ula-mode mode 4 direct; hc2000-display-polish mode 5 polished ULA):
    // The card powers on in Mode 4, the direct scanline-exact ULA picture: the HC screen itself, which the App shows
    // with the person's own display polish and zoom (the owner, 2026-12-03: "the boot screen needs to be... ULA ?! how
    // come it's 1280x960 ?!"). MODE 5 (MODE POLISH, BDOS 115 E=5) gives the polished ULA (once-per-frame ULA DMA copy
    // drawn polished at 1280x960); MODE 0-2 or any card drawing leaves ULA mode back to the card's own VGA surface.
    // The surface and console keep their state underneath.
    private bool showsUla = true;
    private bool polishedUla;

    public ExpansionX2Engine(DeviceScheduler scheduler, int deviceId, Memory<byte> back, Memory<byte> front,
        Func<X2CommandKind, bool>? canSubmit = null, Action<X2CommandKind>? onCommandCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        if (back.Length != ExpansionX2Surface.Width * ExpansionX2Surface.Height || front.Length != back.Length ||
            back.Span.Overlaps(front.Span)) throw new ArgumentException("X2 planes must be distinct and full-sized.");
        this.scheduler = scheduler;
        this.deviceId = deviceId;
        this.canSubmit = canSubmit;
        this.onCommandCompleted = onCommandCompleted;
        this.front = front;
        activeFront = front;
        surface = new(back);
        var initial = surface.Capture();
        displayed = new(front.ToArray(), initial.Palette, 0);
        scheduler.RegisterDevice(deviceId, Complete);
        Console = new ExpansionX2Console(this);
        Cursor = new ExpansionX2Cursor(this);
    }

    public ExpansionX2Console Console { get; }

    /// <summary>The pointer the card lays over its output (hc2000-mouse-cursor-driver).</summary>
    public ExpansionX2Cursor Cursor { get; }

    /// <summary>Card-side polished ULA pipeline (Mode 5, hc2000-display-polish).</summary>
    internal ExpansionX2Polish Polish { get; } = new();
    public int Mode => surface.Mode;

    /// <summary>The mode number of the direct ULA picture (BDOS 115 and the 0xB2 receipt): 4, so 3 stays the invalid value programs
    /// probe call 115 with.</summary>
    public const int UlaMode = 4;

    /// <summary>The mode number of the polished ULA picture (BDOS 115 and the 0xB2 receipt): 5.</summary>
    public const int PolishedUlaMode = 5;

    /// <summary>The card's output is the ULA's picture (either Mode 4 direct or Mode 5 polished), not its VGA surface.</summary>
    public bool ShowsUla => showsUla;

    /// <summary>The card's output is the direct scanline-exact ULA frame (Mode 4).</summary>
    public bool ShowsDirectUla => showsUla && !polishedUla;

    /// <summary>The card's output is the polished ULA frame rendered at 1280x960 (Mode 5).</summary>
    public bool ShowsPolishedUla => showsUla && polishedUla;

    /// <summary>The mode a program reads: <see cref="PolishedUlaMode"/> in Mode 5, <see cref="UlaMode"/> in Mode 4, else the surface's.</summary>
    public int ReportedMode => showsUla ? (polishedUla ? PolishedUlaMode : UlaMode) : Mode;

    /// <summary>A program drew on the card (a command, an upload, console text): its surface is the output again.</summary>
    internal void ShowSurface() { showsUla = false; polishedUla = false; }
    public int Width => surface.ActiveWidth;
    public int Height => surface.ActiveHeight;
    public int Bpp => surface.Bpp;

    public X2CommandState State { get; private set; }
    internal DeviceScheduler Scheduler => scheduler;
    internal bool IsQuiescent => State != X2CommandState.Pending && !presentPending;
    public uint Tag { get; private set; }
    public long DueTick { get; private set; }

    public bool SetMode(int mode)
    {
        if (mode == UlaMode)
        {
            showsUla = true;
            polishedUla = false;
            return true;
        }
        if (mode == PolishedUlaMode)
        {
            showsUla = true;
            polishedUla = true;
            Polish.ResetHistory();
            return true;
        }
        if (mode is < 0 or > 2) return false;
        if (!surface.SetMode(mode)) return false;
        showsUla = false;
        polishedUla = false;
        if (mode == 0)
        {
            activeFront = front;
        }
        else if (mode == 1)
        {
            mode1Front ??= new byte[640 * 480];
            activeFront = mode1Front;
        }
        else
        {
            mode2Front ??= new byte[1280 * 1024 / 2];
            activeFront = mode2Front;
        }
        activeFront.Span.Clear();
        displayed = new(activeFront.ToArray(), surface.CapturePalette(), mode);
        Console.SetMode(mode);
        return true;
    }

    public X2CommandResult Submit(X2Command command, uint tag)
    {
        if (!IsQuiescent || canSubmit is not null && !canSubmit(command.Kind)) return X2CommandResult.Busy;
        if (!TryWorkUnits(command, out var work)) return X2CommandResult.Invalid;
        var duration = 1L + work;
        if (scheduler.Now > long.MaxValue - duration) return X2CommandResult.TimeLimit;
        var due = scheduler.Now + duration;
        var scheduled = scheduler.Schedule(new DeviceEvent(due, EventPhase.Controller, deviceId,
            CompletionKind, scheduler.Generation(deviceId)));
        active = command;
        Tag = tag;
        DueTick = due;
        token = scheduled;
        State = X2CommandState.Pending;
        showsUla = false;
        polishedUla = false;
        return X2CommandResult.Accepted;
    }

    /// <summary>The span engine (hc2000-3d-engine step 9): <paramref name="draw"/> fills the back plane at once (mode 0,
    /// 320 x 240) and returns its work (or -1: refused, nothing drawn); the card is then busy for that work as for any
    /// drawing command, and completes it as one.</summary>
    internal X2CommandResult DrawSpans(Func<Span<byte>, int> draw, uint tag)
    {
        if (!IsQuiescent || canSubmit is not null && !canSubmit(X2CommandKind.DrawSpans)) return X2CommandResult.Busy;
        if (surface.Mode != 0) return X2CommandResult.Invalid;
        var work = draw(surface.CurrentPixels.Span);
        if (work < 0) return X2CommandResult.Invalid;
        return Submit(new X2Command(X2CommandKind.DrawSpans, Width: work), tag);
    }

    internal X2CommandResult DrawSpansDirect(ReadOnlySpan<ushort> pages, ExpansionArena arena, ushort cardId, uint tag)
    {
        if (!IsQuiescent || canSubmit is not null && !canSubmit(X2CommandKind.DrawSpans)) return X2CommandResult.Busy;
        if (surface.Mode != 0) return X2CommandResult.Invalid;
        var frame = surface.CurrentPixels.Span;
        for (var i = 0; i < pages.Length; i++)
            if (!X2SpanProgram.Check(arena.LentPageBytes(pages[i]), X2SpanProgram.StorePages)) return X2CommandResult.Invalid;
        var work = 0;
        var store = arena.StoreBytes;
        for (var i = 0; i < pages.Length; i++)
        {
            X2SpanProgram.Run(arena.LentPageBytes(pages[i]), frame, store, out var pixels, out var exact);
            work += 64 + pixels + 4 * exact;
        }
        for (var i = 0; i < pages.Length; i++) arena.EndLentPage(cardId, pages[i]);
        return Submit(new X2Command(X2CommandKind.DrawSpans, Width: work), tag);
    }

    public bool Cancel()
    {
        if (State != X2CommandState.Pending) return false;
        if (!scheduler.Cancel(token)) throw new InvalidOperationException("Pending X2 event is missing.");
        token = 0;
        State = X2CommandState.Cancelled;
        return true;
    }

    /// <summary>Called when a Presented frame reaches the screen, at the video boundary that shows it (the row's
    /// frame-shown source; hc2000-3d-engine, doc spec-hardware).</summary>
    internal Action? FrameShown { get; set; }

    /// <summary>Called when the card's busy state ends and it can take the next command: after any non-Present
    /// command completes, or after a Present reaches the screen at the video boundary (the row's X2 card-free
    /// source; hc2000-interrupt-driven-waits).</summary>
    internal Action? CardFree { get; set; }

    public void VideoBoundary()
    {
        if (!presentPending) return;
        var src = surface.CurrentPixels.Span;
        src.CopyTo(activeFront.Span);
        if (displayed.Mode == surface.Mode && displayed.Pixels.Length == src.Length)
        {
            src.CopyTo(displayed.Pixels);
            surface.CopyPaletteTo(displayed.Palette);
        }
        else
        {
            displayed = surface.Capture();
        }
        presentPending = false;
        FrameShown?.Invoke();
        CardFree?.Invoke();
    }

    public ExpansionX2SurfaceState CaptureBack() => surface.Capture();
    /// <summary>The card's palette as it is now (ARGB), 256 entries; a copy.</summary>
    internal uint[] CapturePalette() => surface.CapturePalette();

    public ExpansionX2SurfaceState CaptureDisplay() => new((byte[])displayed.Pixels.Clone(), (uint[])displayed.Palette.Clone(), Mode);

    // A DrawGlyph's scale from its drawn size (0: the plain glyph).
    private static int GlyphScale(int size, int unit) => size == 0 ? 1 : size / unit;

    internal VideoFrame PublishFrame(long masterTick)
    {
        VideoBoundary();
        return PublishFrameCore(masterTick);
    }

    internal X2PendingFrame SubmitPublishFrame(long masterTick)
    {
        VideoBoundary();
        if (!OffloadPresentation)
            return X2PendingFrame.Completed(PublishFrameCore(masterTick));
        var activePresenter = presenter ??= new ExpansionX2Presenter(Buffers);
        var consoleOverlay = Console.CaptureCursorOverlay(masterTick, displayed.Palette);
        var pointerOverlay = Cursor.IsShown ? Cursor.CaptureOverlay(0, 0, activePresenter.RentShape()) : default;
        return activePresenter.Submit(masterTick, Mode, Width, Height, displayed.Pixels, displayed.Palette,
            consoleOverlay, pointerOverlay);
    }

    internal void DisposePresenter()
    {
        presenter?.Dispose();
        presenter = null;
    }

    private VideoFrame PublishFrameCore(long masterTick)
    {
        var consoleOverlay = Console.CaptureCursorOverlay(masterTick, displayed.Palette);
        var pointerOverlay = Cursor.CaptureOverlay(0, 0);
        return ExpansionX2Presenter.RenderCore(Buffers, masterTick, Mode, Width, Height, displayed.Pixels,
            displayed.Palette, consoleOverlay, pointerOverlay);
    }

    /// <summary>Mode 5 (polished ULA): DMAs the ULA's 6,144-byte bitmap + 768 attributes + border from main RAM,
    /// renders the polished 1280x960 VGA frame and lays the card's pointer over it.</summary>
    internal VideoFrame PublishPolishedUlaFrame(long masterTick, ReadOnlySpan<byte> ulaRam, byte borderColour, bool flashInverted)
    {
        VideoBoundary();
        Polish.CopyFromUla(ulaRam, borderColour, flashInverted, masterTick);
        var pixels = Buffers.Rent(ExpansionX2Polish.OutputWidth * ExpansionX2Polish.OutputHeight);
        Polish.Render(pixels);
        var published = new VideoFrame(masterTick, ExpansionX2Polish.OutputWidth, ExpansionX2Polish.OutputHeight, pixels);
        Cursor.DrawOverScaled(published,
            ExpansionX2Polish.BorderLeft * ExpansionX2Polish.Scale,
            ExpansionX2Polish.BorderTop * ExpansionX2Polish.Scale,
            ExpansionX2Polish.Scale);
        return Buffers.Lend(published);
    }

    internal void ConsoleDrawGlyph(int x, int y, int fontW, int fontH, ReadOnlySpan<byte> bitmap, byte fg, byte bg)
    {
        surface.DrawConsoleGlyph(x, y, fontW, fontH, bitmap, fg, bg);
        DrawToFront(x, y, fontW, fontH, bitmap, fg, bg);
    }

    internal void ConsoleClearRect(int x, int y, int width, int height, byte bg)
    {
        surface.FillRectangle(x, y, width, height, bg);
        FillFront(x, y, width, height, bg);
    }

    /// <summary>Writes one palette-indexed pixel directly to back and front planes (X2 opcodes 35/36) so inline
    /// images share the live console surface in Mode 0, 1, and 2 without requiring a full Present.</summary>
    internal void BlitPixelImmediate(int x, int y, byte colour)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return;
        surface.SetPixel(x, y, colour);
        var dispPixels = displayed.Pixels;
        if (Mode == 2)
        {
            var idx = y * (Width / 2) + (x >> 1);
            if (idx < dispPixels.Length)
            {
                var val = (byte)(colour & 0x0F);
                var cur = dispPixels[idx];
                cur = (x & 1) == 0 ? (byte)((cur & 0x0F) | (val << 4)) : (byte)((cur & 0xF0) | val);
                activeFront.Span[idx] = cur;
                dispPixels[idx] = cur;
            }
        }
        else
        {
            var idx = y * Width + x;
            if (idx < dispPixels.Length)
            {
                activeFront.Span[idx] = colour;
                dispPixels[idx] = colour;
            }
        }
    }

    internal void LoadWebPaletteImmediate()
    {
        surface.LoadWebPalette();
        X2WebPalette.Palette256[X2WebPalette.BaseIndex..].CopyTo(displayed.Palette.AsSpan(X2WebPalette.BaseIndex));
    }

    internal bool SetPaletteImmediate(int index, byte red, byte green, byte blue)
    {
        if (!surface.SetPalette(index, red, green, blue)) return false;
        displayed.Palette[index] = 0xFF000000u | ((uint)red << 16) | ((uint)green << 8) | blue;
        return true;
    }

    internal void ConsoleScrollUp(int col, int row, int widthCols, int heightRows, int fontW, int fontH, byte bg)
    {
        int px = col * fontW, py = row * fontH;
        int pw = widthCols * fontW, ph = heightRows * fontH;
        surface.ScrollUp(px, py, pw, ph, fontH, bg);
        ScrollFront(px, py, pw, ph, fontH, bg);
    }

    internal void ConsoleInsertLine(int col, int row, int widthCols, int heightRows, int fontW, int fontH, byte bg)
    {
        int px = col * fontW, py = row * fontH;
        int pw = widthCols * fontW, ph = heightRows * fontH;
        if (ph > fontH) surface.CopyRectangle(px, py, px, py + fontH, pw, ph - fontH);
        surface.FillRectangle(px, py, pw, fontH, bg);

        if (ph > fontH) CopyFront(px, py, px, py + fontH, pw, ph - fontH);
        FillFront(px, py, pw, fontH, bg);
    }

    private void DrawToFront(int x, int y, int fontW, int fontH, ReadOnlySpan<byte> bitmap, byte fg, byte bg)
    {
        var dispPixels = displayed.Pixels;
        if (Mode == 2)
        {
            var stride = Width / 2;
            var fg4 = (byte)(fg & 0x0F);
            var bg4 = (byte)(bg & 0x0F);
            for (var r = 0; r < fontH; r++)
            {
                var rowBits = bitmap[r * 8 / fontH];
                var lineOffset = (y + r) * stride + (x / 2);
                for (var pair = 0; pair < fontW / 2; pair++)
                {
                    var b0 = (rowBits & (0x80 >> (2 * pair))) != 0;
                    var b1 = (rowBits & (0x80 >> (2 * pair + 1))) != 0;
                    var val = (byte)(((b0 ? fg4 : bg4) << 4) | ((b1 ? fg4 : bg4) & 0x0F));
                    activeFront.Span[lineOffset + pair] = val;
                    if (lineOffset + pair < dispPixels.Length) dispPixels[lineOffset + pair] = val;
                }
            }
        }
        else
        {
            for (var r = 0; r < fontH; r++)
            {
                var rowBits = bitmap[r * 8 / fontH];
                var lineOffset = (y + r) * Width + x;
                for (var b = 0; b < fontW; b++)
                {
                    var val = (rowBits & (0x80 >> b)) != 0 ? fg : bg;
                    activeFront.Span[lineOffset + b] = val;
                    if (lineOffset + b < dispPixels.Length) dispPixels[lineOffset + b] = val;
                }
            }
        }
    }

    private void FillFront(int x, int y, int width, int height, byte bg)
    {
        var dispPixels = displayed.Pixels;
        if (Mode == 2)
        {
            var val = (byte)(bg & 0x0F);
            var stride = Width / 2;
            for (var r = 0; r < height; r++)
            {
                var py = y + r;
                for (var col = 0; col < width; col++)
                {
                    var px = x + col;
                    var idx = py * stride + (px >> 1);
                    if (idx < dispPixels.Length)
                    {
                        byte cur = dispPixels[idx];
                        cur = (px & 1) == 0 ? (byte)((cur & 0x0F) | (val << 4)) : (byte)((cur & 0xF0) | val);
                        activeFront.Span[idx] = cur;
                        dispPixels[idx] = cur;
                    }
                }
            }
        }
        else
        {
            for (var r = 0; r < height; r++)
            {
                var offset = (y + r) * Width + x;
                activeFront.Span.Slice(offset, width).Fill(bg);
                dispPixels.AsSpan(offset, width).Fill(bg);
            }
        }
    }

    // Rows are copied from the far end first when the copy moves down, so an overlapping copy (a line inserted, ESC ^Z
    // and ESC L) does not copy a row it has already written (hc2000-x2-console-terminal: it smeared the first line down).
    private void CopyFront(int sx, int sy, int dx, int dy, int w, int h)
    {
        var dispPixels = displayed.Pixels;
        if (Mode == 2)
        {
            var stride = Width / 2;
            if ((sx & 1) == 0 && (dx & 1) == 0 && (w & 1) == 0)
            {
                var byteW = w / 2;
                for (var i = 0; i < h; i++)
                {
                    var r = dy > sy ? h - 1 - i : i;
                    var srcOff = (sy + r) * stride + (sx / 2);
                    var dstOff = (dy + r) * stride + (dx / 2);
                    activeFront.Span.Slice(srcOff, byteW).CopyTo(activeFront.Span.Slice(dstOff, byteW));
                    dispPixels.AsSpan(srcOff, byteW).CopyTo(dispPixels.AsSpan(dstOff, byteW));
                }
            }
        }
        else
        {
            for (var i = 0; i < h; i++)
            {
                var r = dy > sy ? h - 1 - i : i;
                var srcOff = (sy + r) * Width + sx;
                var dstOff = (dy + r) * Width + dx;
                activeFront.Span.Slice(srcOff, w).CopyTo(activeFront.Span.Slice(dstOff, w));
                dispPixels.AsSpan(srcOff, w).CopyTo(dispPixels.AsSpan(dstOff, w));
            }
        }
    }

    private void ScrollFront(int x, int y, int w, int h, int rows, byte bg)
    {
        if (rows < h) CopyFront(x, y + rows, x, y, w, h - rows);
        FillFront(x, y + h - rows, w, rows, bg);
    }

    /// <summary>The arrays of the frames this X2 publishes, reused once a consumer hands a frame back (Machine.Recycle).</summary>
    internal FrameBuffers Buffers { get; } = new();

    internal X2EngineState CaptureState() => new(1, State, active, Tag, DueTick, token, presentPending,
        surface.Capture(), activeFront.ToArray(), CaptureDisplay(), showsUla, Console.FontChoice + 1, Console.CaptureState(), Cursor.CaptureState(),
        polishedUla, Polish.Settings.IsDefault ? null : Polish.Settings);

    // MODE 0's two live planes belong to the RAM asset. Only palette and the detached displayed frame need their own
    // metadata there; restoring these must not create a second authority for RAM bytes. MODE 1 and 2's planes are the
    // card's own memory, not the arena's, so the metadata carries them (hc2000-x2-snapshot-modes).
    internal X2EngineMetadata CaptureMetadata() => new(1, State, active, Tag, DueTick, token, presentPending,
        surface.CapturePalette(), CaptureDisplay(), showsUla, Console.FontChoice + 1, Console.CaptureState(),
        Mode == 0 ? null : surface.CurrentPixels.ToArray(), Mode == 0 ? null : activeFront.ToArray(), Cursor.CaptureState(),
        polishedUla, Polish.Settings.IsDefault ? null : Polish.Settings);

    // The full state the metadata stands for: MODE 0's planes from the arena (restored with the RAM), MODE 1 and 2's from
    // the metadata (or blank, for a snapshot that has none). The placeholders are sized by the metadata's mode.
    private X2EngineState FromMetadata(X2EngineMetadata state, bool arena)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(state.Display);
        var mode = state.Display.Mode;
        var bytes = ExpansionX2Surface.PlaneBytes(mode);
        if (mode == 0 ? state.ModeBack is not null || state.ModeFront is not null
                : state.ModeBack is { } b && b.Length != bytes || state.ModeFront is { } f && f.Length != bytes)
            throw new ArgumentException("Invalid X2 planes.");
        var back = mode == 0 ? arena ? surface.Mode0Plane.ToArray() : new byte[bytes] : state.ModeBack ?? new byte[bytes];
        var shown = mode == 0 ? arena ? front.ToArray() : new byte[bytes] : state.ModeFront ?? new byte[bytes];
        return new(state.Version, state.State, state.Active, state.Tag, state.DueTick, state.Token, state.PresentPending,
            new(back, state.BackPalette, mode), shown, state.Display, state.ShowsUla, state.ConsoleFont, state.Console, state.Cursor,
            state.PolishedUla, state.PolishSettings);
    }

    internal void ValidateMetadata(X2EngineMetadata state, long now, IReadOnlyList<DeviceEvent> events) =>
        ValidateState(FromMetadata(state, arena: false), now, events);

    internal void AdoptMetadata(X2EngineMetadata state, long now, IReadOnlyList<DeviceEvent> events)
    {
        ValidateMetadata(state, now, events);
        AdoptState(FromMetadata(state, arena: true), now, events);
    }

    // Whether a console state fits the console a mode and font lay out: checked on a scratch console, so validating changes
    // nothing here.
    private static bool ConsoleFits(X2ConsoleState console, int mode, int font)
    {
        var size = ExpansionX2Surface.Width * ExpansionX2Surface.Height;
        var scratch = new ExpansionX2Engine(new DeviceScheduler(), 0, new byte[size], new byte[size]).Console;
        scratch.AdoptFontChoice(font);
        scratch.SetMode(mode);
        return scratch.Fits(console);
    }

    internal void ValidateState(X2EngineState state, long now, IReadOnlyList<DeviceEvent> events)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(events);
        if (state.Version != 1 || now < 0 || !Enum.IsDefined(state.State) || state.ConsoleFont is < 0 or > 3 ||
            state.PolishedUla && !state.ShowsUla ||
            state.PolishSettings is not null && !X2PolishSettings.IsValid(state.PolishSettings) ||
            !ExpansionX2Cursor.Valid(state.Cursor) ||
            !ExpansionX2Surface.ValidState(state.Back) || !ExpansionX2Surface.ValidState(state.Display) ||
            state.Back.Mode != state.Display.Mode ||
            state.Front is null || state.Front.Length != ExpansionX2Surface.PlaneBytes(state.Display.Mode) ||
            state.Console is not null && !ConsoleFits(state.Console, state.Display.Mode, state.ConsoleFont - 1))
            throw new ArgumentException("Invalid X2 state.");
        if (state.PresentPending && (state.State != X2CommandState.Done || state.Active.Kind != X2CommandKind.Present))
            throw new ArgumentException("Invalid X2 present fence.");
        var owned = events.Where(item => item.DeviceId == deviceId).ToArray();
        if (state.State == X2CommandState.Idle)
        {
            if (state.Token != 0 || state.DueTick != 0 || state.Tag != 0 || state.PresentPending || owned.Length != 0)
                throw new ArgumentException("Invalid idle X2 state.");
            return;
        }
        if (!TryWorkUnits(state.Active, out _) || state.DueTick <= 0) throw new ArgumentException("Invalid X2 command.");
        if (state.State == X2CommandState.Pending)
        {
            if (state.DueTick <= now || state.Token <= 0 || owned.Length != 1 ||
                owned[0].DueTick != state.DueTick || owned[0].InsertionSequence != state.Token ||
                owned[0].Phase != EventPhase.Controller || owned[0].Kind != CompletionKind)
                throw new ArgumentException("Invalid pending X2 event.");
        }
        else if (state.Token != 0 || owned.Length != 0 ||
            state.State == X2CommandState.Done && state.DueTick > now)
            throw new ArgumentException("Invalid terminal X2 state.");
    }

    internal void AdoptState(X2EngineState state, long now, IReadOnlyList<DeviceEvent> events)
    {
        ValidateState(state, now, events);
        if (!surface.TryRestore(state.Back)) throw new InvalidOperationException("Validated X2 surface was refused.");
        var mode = state.Display.Mode;
        if (mode == 0)
        {
            activeFront = front;
        }
        else if (mode == 1)
        {
            mode1Front ??= new byte[640 * 480];
            activeFront = mode1Front;
        }
        else
        {
            mode2Front ??= new byte[1280 * 1024 / 2];
            activeFront = mode2Front;
        }
        Console.AdoptFontChoice(state.ConsoleFont - 1);
        Console.SetMode(mode);
        if (state.Console is not null) Console.AdoptState(state.Console);
        state.Front.CopyTo(activeFront.Span);
        displayed = new((byte[])state.Display.Pixels.Clone(), (uint[])state.Display.Palette.Clone(), state.Display.Mode);
        State = state.State;
        active = state.Active;
        Tag = state.Tag;
        DueTick = state.DueTick;
        token = state.Token;
        presentPending = state.PresentPending;
        showsUla = state.ShowsUla;
        polishedUla = state.PolishedUla;
        Polish.Configure(state.PolishSettings ?? X2PolishSettings.Default);
        Polish.ResetHistory();
        Cursor.AdoptState(state.Cursor);
    }

    private void Complete(DeviceEvent item)
    {
        if (State != X2CommandState.Pending || item.InsertionSequence != token || item.Kind != CompletionKind)
            throw new InvalidOperationException("Unexpected X2 completion.");
        switch (active.Kind)
        {
            case X2CommandKind.Clear: surface.Clear(active.Colour); break;
            case X2CommandKind.FillRectangle:
                if (!surface.FillRectangle(active.X, active.Y, active.Width, active.Height, active.Colour))
                    throw new InvalidOperationException("Validated X2 fill was refused.");
                break;
            case X2CommandKind.CopyRectangle:
                if (!surface.CopyRectangle(active.SourceX, active.SourceY, active.X, active.Y, active.Width, active.Height))
                    throw new InvalidOperationException("Validated X2 copy was refused.");
                break;
            case X2CommandKind.SetPalette:
                if (!surface.SetPalette(active.PaletteIndex, active.Red, active.Green, active.Blue))
                    throw new InvalidOperationException("Validated X2 palette entry was refused.");
                break;
            case X2CommandKind.DrawGlyph:
                if (!surface.DrawGlyph(active.X, active.Y, active.GlyphRows, active.Colour, active.Background,
                        GlyphScale(active.Width, 4), GlyphScale(active.Height, 8)))
                    throw new InvalidOperationException("Validated X2 glyph was refused.");
                break;
            case X2CommandKind.ScrollUp:
                if (!surface.ScrollUp(active.X, active.Y, active.Width, active.Height, active.SourceY, active.Background))
                    throw new InvalidOperationException("Validated X2 scroll was refused.");
                break;
            case X2CommandKind.Present: presentPending = true; break;
            case X2CommandKind.DrawSpans: break;   // drawn when it was taken; this is its time
            default: throw new InvalidOperationException("Unexpected X2 command.");
        }
        token = 0;
        State = X2CommandState.Done;
        onCommandCompleted?.Invoke(active.Kind);
        if (active.Kind != X2CommandKind.Present) CardFree?.Invoke();
    }

    private bool TryWorkUnits(X2Command command, out int work)
    {
        work = 0;
        switch (command.Kind)
        {
            case X2CommandKind.Clear: work = surface.ActiveWidth * surface.ActiveHeight; return true;
            case X2CommandKind.FillRectangle:
                if (!surface.ValidRectangle(command.X, command.Y, command.Width, command.Height)) return false;
                work = command.Width * command.Height; return true;
            case X2CommandKind.CopyRectangle:
                if (!surface.ValidRectangle(command.SourceX, command.SourceY, command.Width, command.Height) ||
                    !surface.ValidRectangle(command.X, command.Y, command.Width, command.Height)) return false;
                work = command.Width * command.Height; return true;
            case X2CommandKind.SetPalette: return (uint)command.PaletteIndex < ExpansionX2Surface.PaletteSize;
            case X2CommandKind.DrawGlyph:
            {
                // 0 is the plain 4 x 8 glyph; a scaled one is 4 x 8 times 1-4 in each direction.
                var width = command.Width == 0 ? 4 : command.Width;
                var height = command.Height == 0 ? 8 : command.Height;
                if (width % 4 != 0 || height % 8 != 0 || width / 4 is < 1 or > 4 || height / 8 is < 1 or > 4) return false;
                if (!surface.ValidRectangle(command.X, command.Y, width, height)) return false;
                work = width * height; return true;
            }
            case X2CommandKind.ScrollUp:
                if (!surface.ValidRectangle(command.X, command.Y, command.Width, command.Height) ||
                    command.SourceY <= 0 || command.SourceY > command.Height) return false;
                work = command.Width * command.Height; return true;
            case X2CommandKind.Present: return true;
            case X2CommandKind.DrawSpans: work = command.Width; return command.Width >= 0;
            default: return false;
        }
    }
}
