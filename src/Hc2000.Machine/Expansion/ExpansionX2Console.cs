using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Hc2000.Machine.Timing;
using Hc2000.Machine.Video;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// A single cell in the X2 text console grid.
/// </summary>
public readonly record struct TextCell(byte Character, byte Attribute, bool Inverse = false, bool Semigraphics = false);

/// <summary>
/// Hardware text console engine on the X2 VGA card. Speaks hc-term (HC2000 console control codes and
/// escape sequences of the hc-term console), rendered directly into the card's video planes at host speed.
/// </summary>
internal sealed class ExpansionX2Console
{
    private readonly ExpansionX2Engine engine;

    public int Mode { get; private set; }
    public int Columns { get; private set; }
    public int Rows { get; private set; }

    /// <summary>No font chosen (hc2000-x2-font): the cell each mode had before FONT, 8x8 in MODE 0 and 8x16 in 1 and 2.</summary>
    public const int FontAuto = -1;
    /// <summary>The console's font as FONT set it: 0 the 8x8 BASIC ROM font, 1 the same drawn 8x16, 2 the HC2000's own
    /// 4x8 CP/M font; <see cref="FontAuto"/> until a program chooses. It stays across MODE changes.</summary>
    public int FontChoice { get; private set; } = FontAuto;
    /// <summary>The font in use, 0-2.</summary>
    public int Font => FontChoice >= 0 ? FontChoice : Mode == 0 ? 0 : 1;
    public int FontWidth => Font == 2 ? 4 : 8;
    public int FontHeight => Font == 1 ? 16 : 8;

    public int CursorRow { get; internal set; }
    public int CursorCol { get; internal set; }
    public byte Attribute { get; internal set; } = 0x38; // Default: black on white (ink 0, paper 7), as the HC console's
    public bool CursorVisible { get; internal set; } = true;
    public bool Inverse { get; internal set; }
    public bool Semigraphics { get; internal set; }
    public byte BorderColour { get; internal set; }

    public int WindowLeft { get; internal set; }
    public int WindowTop { get; internal set; }
    public int WindowRight { get; internal set; }
    public int WindowBottom { get; internal set; }

    private TextCell[] cells;
    private int escapeState; // 0 = normal, 1 = ESC received, 2 = expecting single arg (I, P, Q, R), 3 = expecting cursor row/col,
                             // 4 = the wide cursor code's four digits, 5 = a terminal code's digits (hc2000-x2-console-terminal)
    private int digitsNeeded;   // escapeState 5: 2 (a count) or 4 (two rows), the code in pendingEscCode
    // The scroll region (ESC T, hc2000-x2-console-terminal): the rows LF scrolls at its bottom and the line codes work in.
    // The whole window until a program sets one, and again after a mode or font change.
    private int regionTop, regionBottom;
    // The main screen while the alternate one is shown (ESC V ... ESC v): its cells, cursor and colours.
    private X2ConsoleSaved? saved;
    // ESC H ... ESC h: the cursor stops at the window's right edge, so a program that does its own wrapping (SSH, as a
    // terminal does) writes the last column without the console moving on or scrolling.
    private bool holdAtEdge;

    /// <summary>Whether a character written at the window's right edge leaves the cursor there (ESC H).</summary>
    public bool HoldsAtEdge => holdAtEdge;

    /// <summary>The scroll region's top and bottom rows.</summary>
    public (int Top, int Bottom) ScrollRegion => (regionTop, regionBottom);

    /// <summary>Whether the alternate screen is shown (ESC V), the main one kept.</summary>
    public bool AlternateScreen => saved is not null;

    /// <summary>The text cursor's blink (hc2000-x2-text-cursor): shown for this many frames, then hidden as long, as the
    /// HC2000's own console blinks it.</summary>
    public const int BlinkFrames = 16;
    /// <summary>Whether the console is what a program last put on the card's picture: console text makes it so, a
    /// drawing, a bulk transfer or the span engine ends it (a program drawing graphics has no text cursor).</summary>
    internal bool TextLive { get; set; }
    // When the console last took text: the blink starts there, so the cursor stays shown while someone types.
    private long textTick;

    /// <summary>Console text at <paramref name="masterTick"/>: the text cursor is shown, its blink starting again.</summary>
    internal void Touched(long masterTick)
    {
        TextLive = true;
        textTick = masterTick;
    }

    /// <summary>The text cursor (hc2000-x2-text-cursor), laid over the picture as it leaves the card, so the planes are
    /// never written: the cursor's cell in inverse video, its ink and paper swapped as the HC2000's own console blinks
    /// its cursor (the console's colours, no new ones), while <see cref="CursorVisible"/> (ESC t, ESC u) and the console
    /// is what a program last showed (<see cref="TextLive"/>). <paramref name="palette"/> is the palette shown.</summary>
    internal void DrawCursorOver(VideoFrame frame, long masterTick, ReadOnlySpan<uint> palette)
    {
        if (!CursorVisible || !TextLive) return;
        if (CursorRow < 0 || CursorRow >= Rows || CursorCol < 0 || CursorCol >= Columns) return;
        var frames = (masterTick - textTick) / FrameTiming.FrameTicks;
        if (frames > 0 && frames / BlinkFrames % 2 == 1) return;
        var cell = cells[CursorRow * Columns + CursorCol];
        var ink = palette[GetForegroundColour(cell.Attribute, cell.Inverse) % palette.Length];
        var paper = palette[GetBackgroundColour(cell.Attribute, cell.Inverse) % palette.Length];
        var pixels = MemoryMarshal.AsMemory(frame.Pixels).Span;
        var left = CursorCol * FontWidth;
        var top = CursorRow * FontHeight;
        for (var y = top; y < top + FontHeight && y < frame.Height; y++)
            for (var x = left; x < left + FontWidth && x < frame.Width; x++)
            {
                ref var pixel = ref pixels[y * frame.Width + x];
                // Ink and paper the same colour (an invisible cell): the picture's colour inverted, so the cursor shows.
                pixel = ink == paper ? pixel ^ 0x00ffffffu : pixel == paper ? ink : paper;
            }
    }
    private byte pendingEscCode;
    private int pendingRow = -1;
    private int wideDigits, wideValue;

    public event Action? OnBell;

    public ExpansionX2Console(ExpansionX2Engine engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        SetGeometry(0);
        cells = new TextCell[Columns * Rows];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new TextCell((byte)' ', Attribute, false, false);
    }

    /// <summary>FONT (hc2000-x2-font): the console takes the font's cell in its current mode and is cleared in its current
    /// colours, the cursor home. <paramref name="font"/> 0-2, or <see cref="FontAuto"/>.</summary>
    internal void SetFont(int font)
    {
        if (font is not (FontAuto or 0 or 1 or 2)) throw new ArgumentOutOfRangeException(nameof(font));
        FontChoice = font;
        SetGeometry(Mode);
        cells = new TextCell[Columns * Rows];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new TextCell((byte)' ', Attribute, false, false);
        escapeState = 0;
        pendingRow = -1;
        engine.ConsoleClearRect(0, 0, Columns * FontWidth, Rows * FontHeight, GetBackgroundColour(Attribute, Inverse));
    }

    /// <summary>A snapshot's font choice, adopted before the mode lays the console out.</summary>
    /// <summary>The console as a snapshot keeps it (hc2000-x2-snapshot-modes): the cursor, the colours, the window, the
    /// escape sequence under way and every cell, so a restored console goes on where it was.</summary>
    internal X2ConsoleState CaptureState()
    {
        var characters = new byte[cells.Length];
        var attributes = new byte[cells.Length];
        var flags = new byte[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            characters[i] = cells[i].Character;
            attributes[i] = cells[i].Attribute;
            flags[i] = (byte)((cells[i].Inverse ? 1 : 0) | (cells[i].Semigraphics ? 2 : 0));
        }
        return new(CursorRow, CursorCol, Attribute, CursorVisible, Inverse, Semigraphics, BorderColour,
            WindowLeft, WindowTop, WindowRight, WindowBottom, escapeState, pendingEscCode, pendingRow, wideDigits, wideValue,
            characters, attributes, flags, digitsNeeded, regionTop, regionBottom,
            saved is { } main ? new(main.CursorRow, main.CursorCol, main.Attribute, main.Inverse, main.Semigraphics,
                Split(main.Cells).Characters, Split(main.Cells).Attributes, Split(main.Cells).Flags) : null, holdAtEdge,
            TextLive, textTick);
    }

    private static (byte[] Characters, byte[] Attributes, byte[] Flags) Split(TextCell[] from)
    {
        var characters = new byte[from.Length];
        var attributes = new byte[from.Length];
        var flags = new byte[from.Length];
        for (var i = 0; i < from.Length; i++)
        {
            characters[i] = from[i].Character;
            attributes[i] = from[i].Attribute;
            flags[i] = (byte)((from[i].Inverse ? 1 : 0) | (from[i].Semigraphics ? 2 : 0));
        }
        return (characters, attributes, flags);
    }

    private static TextCell[] Join(byte[] characters, byte[] attributes, byte[] flags)
    {
        var joined = new TextCell[characters.Length];
        for (var i = 0; i < joined.Length; i++)
            joined[i] = new TextCell(characters[i], attributes[i], (flags[i] & 1) != 0, (flags[i] & 2) != 0);
        return joined;
    }

    /// <summary>Whether <paramref name="state"/> fits this console as its mode and font lay it out now.</summary>
    internal bool Fits(X2ConsoleState state) =>
        state.Characters is { } c && state.Attributes is { } a && state.Flags is { } f &&
        c.Length == Columns * Rows && a.Length == c.Length && f.Length == c.Length && f.All(flag => flag <= 3) &&
        state.WindowLeft >= 0 && state.WindowLeft <= state.WindowRight && state.WindowRight < Columns &&
        state.WindowTop >= 0 && state.WindowTop <= state.WindowBottom && state.WindowBottom < Rows &&
        state.CursorRow >= 0 && state.CursorRow < Rows && state.CursorCol >= 0 && state.CursorCol < Columns &&
        state.EscapeState is >= 0 and <= 5 && state.PendingRow >= -1 && state.PendingRow < 4096 &&
        state.WideDigits is >= 0 and <= 4 && state.WideValue is >= 0 and < 4096 && state.BorderColour <= 7 &&
        state.TextTick >= 0 &&
        (state.EscapeState == 5 ? state.DigitsNeeded is 2 or 4 : state.DigitsNeeded == 0) &&
        (state.RegionBottom == 0 && state.RegionTop == 0 && state.Saved is null && state.EscapeState != 5 ||
         state.RegionTop >= state.WindowTop && state.RegionTop <= state.RegionBottom && state.RegionBottom <= state.WindowBottom) &&
        (state.Saved is not { } main || main.Characters is { } sc && sc.Length == c.Length && main.Attributes is { Length: var sa } &&
         sa == c.Length && main.Flags is { } sf && sf.Length == c.Length && sf.All(flag => flag <= 3) &&
         main.CursorRow >= 0 && main.CursorRow < Rows && main.CursorCol >= 0 && main.CursorCol < Columns);

    /// <summary>Adopts a console state laid out for this console's mode and font (checked with <see cref="Fits"/>).</summary>
    internal void AdoptState(X2ConsoleState state)
    {
        if (!Fits(state)) throw new ArgumentException("Invalid X2 console state.", nameof(state));
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new TextCell(state.Characters[i], state.Attributes[i], (state.Flags[i] & 1) != 0, (state.Flags[i] & 2) != 0);
        CursorRow = state.CursorRow; CursorCol = state.CursorCol;
        Attribute = state.Attribute; CursorVisible = state.CursorVisible; Inverse = state.Inverse;
        Semigraphics = state.Semigraphics; BorderColour = state.BorderColour;
        WindowLeft = state.WindowLeft; WindowTop = state.WindowTop; WindowRight = state.WindowRight; WindowBottom = state.WindowBottom;
        escapeState = state.EscapeState; pendingEscCode = state.PendingEscCode; pendingRow = state.PendingRow;
        wideDigits = state.WideDigits; wideValue = state.WideValue;
        digitsNeeded = state.DigitsNeeded;
        TextLive = state.TextLive; textTick = state.TextTick;
        // A state from before the scroll region (both 0) means the whole window.
        (regionTop, regionBottom) = state.RegionBottom == 0 && state.RegionTop == 0
            ? (WindowTop, WindowBottom) : (state.RegionTop, state.RegionBottom);
        saved = state.Saved is { } main
            ? new(main.CursorRow, main.CursorCol, main.Attribute, main.Inverse, main.Semigraphics, Join(main.Characters, main.Attributes, main.Flags))
            : null;
        holdAtEdge = state.HoldsAtEdge;
    }

    internal void AdoptFontChoice(int font)
    {
        if (font is not (FontAuto or 0 or 1 or 2)) throw new ArgumentOutOfRangeException(nameof(font));
        FontChoice = font;
    }

    internal void SetMode(int mode)
    {
        SetGeometry(mode);
        cells = new TextCell[Columns * Rows];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new TextCell((byte)' ', 0x38, false, false);
        Attribute = 0x38;
        Inverse = false;
        Semigraphics = false;
        escapeState = 0;
        pendingRow = -1;
    }

    private void SetGeometry(int mode)
    {
        Mode = mode;
        // The surface's size in the mode, divided into the font's cells (hc2000-x2-font): MODE 0 320x240 gives 40x30,
        // 40x15 or 80x30; MODE 1 640x480 80x60, 80x30 or 160x60; MODE 2 1280x1024 160x128, 160x64 or 320x128.
        var (width, height) = mode switch { 1 => (640, 480), 2 => (1280, 1024), _ => (320, 240) };
        Columns = width / FontWidth;
        Rows = height / FontHeight;
        WindowLeft = 0;
        WindowTop = 0;
        WindowRight = Columns - 1;
        WindowBottom = Rows - 1;
        CursorRow = 0;
        CursorCol = 0;
        regionTop = WindowTop;
        regionBottom = WindowBottom;
        saved = null;
        digitsNeeded = 0;
        holdAtEdge = false;
    }

    public TextCell GetCell(int row, int col)
    {
        if ((uint)row >= (uint)Rows || (uint)col >= (uint)Columns) return default;
        return cells[row * Columns + col];
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i < data.Length; i++)
            Write(data[i]);
    }

    public void Write(byte value)
    {
        // The wide cursor code (hc2000-x2-font): ESC W, then the row and the column as two digits each, high digit
        // first, each digit a byte 0x20 + 0..63, so every byte is printable: row = (r1 - 32) * 64 + (r2 - 32), up to
        // 4095. It reaches every cell of a console wider than ESC A's one byte can (320 columns in MODE 2 with FONT 2).
        if (escapeState == 4)
        {
            wideValue = wideValue * 64 + Math.Clamp(value - 0x20, 0, 63);
            wideDigits++;
            if (wideDigits == 2)
            {
                pendingRow = wideValue;
                wideValue = 0;
            }
            else if (wideDigits == 4)
            {
                CursorRow = WindowTop + Math.Clamp(pendingRow, 0, WindowBottom - WindowTop);
                CursorCol = WindowLeft + Math.Clamp(wideValue, 0, WindowRight - WindowLeft);
                pendingRow = -1;
                escapeState = 0;
            }
            return;
        }
        // A terminal code's digits (hc2000-x2-console-terminal): counts and rows as pairs of 6-bit digits, high first, as
        // ESC W takes them, so every byte is printable and 7-bit, and a count reaches 4095.
        if (escapeState == 5)
        {
            wideValue = wideValue * 64 + Math.Clamp(value - 0x20, 0, 63);
            wideDigits++;
            if (wideDigits == 2 && digitsNeeded == 4)
            {
                pendingRow = wideValue;
                wideValue = 0;
                return;
            }
            if (wideDigits < digitsNeeded) return;
            escapeState = 0;
            var first = digitsNeeded == 4 ? pendingRow : wideValue;
            pendingRow = -1;
            digitsNeeded = 0;
            Terminal(pendingEscCode, first, wideValue);
            return;
        }
        // ESC A's row and column are taken whole (8 bits), so the 160-column mode is reachable: column c is sent as
        // c + 32 up to 191 (hc2000-fm5). Everything else is masked to 7 bits, as the HC2000 console does.
        if (escapeState == 3)
        {
            if (pendingRow < 0)
            {
                pendingRow = Math.Clamp(value - 0x20, 0, WindowBottom - WindowTop);
                return;
            }
            var targetCol = Math.Clamp(value - 0x20, 0, WindowRight - WindowLeft);
            CursorRow = WindowTop + pendingRow;
            CursorCol = WindowLeft + targetCol;
            pendingRow = -1;
            escapeState = 0;
            return;
        }
        value &= 0x7f; // HC2000 console masks to 7 bits

        switch (escapeState)
        {
            case 1:
                escapeState = 0;
                HandleEscape(value);
                return;
            case 2:
                escapeState = 0;
                HandleEscapeArg(pendingEscCode, value);
                return;
        }

        // Control codes
        switch (value)
        {
            case 0x07: // BEL
                OnBell?.Invoke();
                return;
            case 0x08: // BS: cursor left
                if (CursorCol > WindowLeft) CursorCol--;
                else if (CursorRow > WindowTop) { CursorRow--; CursorCol = WindowRight; }
                return;
            case 0x09: // HT: tab to next multiple of 8
                CursorCol = Math.Min(WindowRight, (CursorCol | 7) + 1);
                return;
            case 0x0a: // LF: cursor down, scroll at bottom
                AdvanceLine();
                return;
            case 0x0b: // VT: cursor up
                if (CursorRow > WindowTop) CursorRow--;
                return;
            case 0x0c: // FF: cursor right (per hc-term table)
                AdvanceCursor();
                return;
            case 0x0d: // CR: to window left
                CursorCol = WindowLeft;
                return;
            case 0x18 or 0x1a: // CAN / SUB: clear window and home
                ClearWindow();
                return;
            case 0x1b: // ESC
                escapeState = 1;
                return;
            case 0x1e: // RS: home without clear
                CursorRow = WindowTop;
                CursorCol = WindowLeft;
                return;
        }

        if (value < 0x20) return; // Drop unhandled control codes below 0x20

        // Printable character (0x20..0x7E, 0x7F)
        PutChar(CursorRow, CursorCol, value, Attribute, Inverse, Semigraphics);
        AdvanceCursor();
    }

    private void HandleEscape(byte value)
    {
        switch (value)
        {
            case (byte)'A': // Direct cursor address (row, then col)
                escapeState = 3;
                pendingRow = -1;
                return;
            case (byte)'W': // The wide cursor code: row and column as two 6-bit digits each
                escapeState = 4;
                wideDigits = 0;
                wideValue = 0;
                pendingRow = -1;
                return;
            case (byte)'B': // Clear to end of line
                ClearToEol();
                return;
            case (byte)'Y': // Clear to end of window
                ClearToEndOfWindow();
                return;
            case (byte)'j': // Inverse ON
                Inverse = true;
                return;
            case (byte)'k': // Inverse OFF
                Inverse = false;
                return;
            case (byte)'p': // Semigraphics ON
                Semigraphics = true;
                return;
            case (byte)'q': // Semigraphics OFF
                Semigraphics = false;
                return;
            case (byte)'t': // Cursor ON
                CursorVisible = true;
                return;
            case (byte)'u': // Cursor OFF
                CursorVisible = false;
                return;
            case (byte)'r' or (byte)'s': // Key click ON / OFF
                return;
            case (byte)'I' or (byte)'P' or (byte)'Q' or (byte)'R': // Set Ink / Paper / Border / Indicator
                pendingEscCode = value;
                escapeState = 2;
                return;
            case (byte)'T': // The scroll region: top and bottom rows, two digits each
                BeginDigits(value, 4);
                return;
            case (byte)'L' or (byte)'M' or (byte)'S' or (byte)'D' or (byte)'N' or (byte)'K' or (byte)'X': // A count, two digits
                BeginDigits(value, 2);
                return;
            case (byte)'V': // To the alternate screen, the main one kept
                EnterAlternate();
                return;
            case (byte)'H': // The cursor stops at the right edge
                holdAtEdge = true;
                return;
            case (byte)'h': // The cursor goes on past the right edge again
                holdAtEdge = false;
                return;
            case (byte)'v': // Back to the main screen
                LeaveAlternate();
                return;
            case 0x13: // ESC ^S: Delete current line, scroll below up
                DeleteLine();
                return;
            case 0x1a: // ESC ^Z: Insert line at current cursor row
                InsertLine();
                return;
            default:
                // Unknown escape sequence: drop escape and print character
                Write(value);
                return;
        }
    }

    private void HandleEscapeArg(byte code, byte arg)
    {
        switch (code)
        {
            case (byte)'I': // Set Ink (the text colour)
                Attribute = (byte)((Attribute & ~0x07) | (arg & 7));
                break;
            case (byte)'P': // Set Paper (the background)
                Attribute = (byte)((Attribute & ~0x38) | ((arg & 7) << 3));
                break;
            case (byte)'Q': // Set Border
                BorderColour = (byte)(arg & 7);
                break;
            case (byte)'R': // Disk activity indicator
                break;
        }
    }

    private void AdvanceCursor()
    {
        if (holdAtEdge && CursorCol >= WindowRight) return;
        CursorCol++;
        if (CursorCol > WindowRight)
        {
            CursorCol = WindowLeft;
            AdvanceLine();
        }
    }

    // LF: at the scroll region's bottom the region scrolls up; elsewhere the cursor goes down, stopping at the window's
    // bottom (below a region that ends above it).
    private void AdvanceLine()
    {
        if (CursorRow == regionBottom)
            ScrollUp();
        else if (CursorRow < WindowBottom)
            CursorRow++;
    }

    /// <summary>The scroll region up one line, a blank line at its bottom.</summary>
    public void ScrollUp() => ScrollLinesUp(regionTop, regionBottom, 1);

    /// <summary>ESC ^S: the cursor's line out, the region's lines below it up, the cursor to the line's start; nothing
    /// outside the region.</summary>
    public void DeleteLine()
    {
        if (CursorRow < regionTop || CursorRow > regionBottom) return;
        ScrollLinesUp(CursorRow, regionBottom, 1);
        CursorCol = WindowLeft;
    }

    /// <summary>ESC ^Z: a blank line in at the cursor's row, the region's lines below it down; nothing outside the
    /// region.</summary>
    public void InsertLine()
    {
        if (CursorRow < regionTop || CursorRow > regionBottom) return;
        ScrollLinesDown(CursorRow, regionBottom, 1);
    }

    // Rows top..bottom of the window's columns up n lines, n blank lines (in the current colours) at the bottom.
    private void ScrollLinesUp(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        if (n <= 0) return;
        var width = WindowRight - WindowLeft + 1;
        for (var r = top; r + n <= bottom; r++)
            Array.Copy(cells, (r + n) * Columns + WindowLeft, cells, r * Columns + WindowLeft, width);
        for (var r = bottom - n + 1; r <= bottom; r++)
            BlankCells(r, WindowLeft, width);
        var bg = GetBackgroundColour(Attribute, Inverse);
        for (var i = 0; i < n; i++)
            engine.ConsoleScrollUp(WindowLeft, top, width, bottom - top + 1, FontWidth, FontHeight, bg);
    }

    // Rows top..bottom down n lines, n blank lines at the top.
    private void ScrollLinesDown(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        if (n <= 0) return;
        var width = WindowRight - WindowLeft + 1;
        for (var r = bottom; r - n >= top; r--)
            Array.Copy(cells, (r - n) * Columns + WindowLeft, cells, r * Columns + WindowLeft, width);
        for (var r = top; r < top + n; r++)
            BlankCells(r, WindowLeft, width);
        var bg = GetBackgroundColour(Attribute, Inverse);
        for (var i = 0; i < n; i++)
            engine.ConsoleInsertLine(WindowLeft, top, width, bottom - top + 1, FontWidth, FontHeight, bg);
    }

    private void BlankCells(int row, int col, int count)
    {
        for (var c = col; c < col + count; c++)
            cells[row * Columns + c] = new TextCell((byte)' ', Attribute, false, false);
    }

    // Draws cells of the model again (after the model moved under them).
    private void Redraw(int row, int col, int count)
    {
        for (var c = col; c < col + count; c++)
        {
            var cell = cells[row * Columns + c];
            engine.ConsoleDrawGlyph(c * FontWidth, row * FontHeight, FontWidth, FontHeight,
                GetGlyphBitmap(cell.Character, cell.Semigraphics), GetForegroundColour(cell.Attribute, cell.Inverse),
                GetBackgroundColour(cell.Attribute, cell.Inverse));
        }
    }

    private void BeginDigits(byte code, int digits)
    {
        pendingEscCode = code;
        digitsNeeded = digits;
        escapeState = 5;
        wideDigits = 0;
        wideValue = 0;
        pendingRow = -1;
    }

    // The terminal codes (hc2000-x2-console-terminal; hc2000 doc hc-term), once their digits are in.
    private void Terminal(byte code, int first, int count)
    {
        switch (code)
        {
            case (byte)'T': // the scroll region, rows first..count (absolute); a bottom not below the top: the whole window
                if (first >= WindowTop && count > first && count <= WindowBottom)
                    (regionTop, regionBottom) = (first, count);
                else
                    (regionTop, regionBottom) = (WindowTop, WindowBottom);
                CursorRow = WindowTop;
                CursorCol = WindowLeft;
                return;
            case (byte)'L': // n lines in at the cursor, inside the region; the cursor to the line's start
                if (CursorRow < regionTop || CursorRow > regionBottom) return;
                ScrollLinesDown(CursorRow, regionBottom, Math.Max(count, 1));
                CursorCol = WindowLeft;
                return;
            case (byte)'M': // n lines out at the cursor, inside the region; the cursor to the line's start
                if (CursorRow < regionTop || CursorRow > regionBottom) return;
                ScrollLinesUp(CursorRow, regionBottom, Math.Max(count, 1));
                CursorCol = WindowLeft;
                return;
            case (byte)'S': // the region up n lines; the cursor stays
                ScrollLinesUp(regionTop, regionBottom, Math.Max(count, 1));
                return;
            case (byte)'D': // the region down n lines; the cursor stays
                ScrollLinesDown(regionTop, regionBottom, Math.Max(count, 1));
                return;
            case (byte)'N': // n blanks in at the cursor, the rest of the line right (what passes the window's edge is lost)
            {
                var width = WindowRight - CursorCol + 1;
                var n = Math.Min(Math.Max(count, 1), width);
                var row = CursorRow * Columns;
                Array.Copy(cells, row + CursorCol, cells, row + CursorCol + n, width - n);
                BlankCells(CursorRow, CursorCol, n);
                Redraw(CursorRow, CursorCol, width);
                return;
            }
            case (byte)'K': // n cells out at the cursor, the rest of the line left, blanks at its end
            {
                var width = WindowRight - CursorCol + 1;
                var n = Math.Min(Math.Max(count, 1), width);
                var row = CursorRow * Columns;
                Array.Copy(cells, row + CursorCol + n, cells, row + CursorCol, width - n);
                BlankCells(CursorRow, WindowRight - n + 1, n);
                Redraw(CursorRow, CursorCol, width);
                return;
            }
            case (byte)'X': // n blanks from the cursor, which stays
            {
                var n = Math.Min(Math.Max(count, 1), WindowRight - CursorCol + 1);
                BlankCells(CursorRow, CursorCol, n);
                engine.ConsoleClearRect(CursorCol * FontWidth, CursorRow * FontHeight, n * FontWidth, FontHeight,
                    GetBackgroundColour(Attribute, Inverse));
                return;
            }
        }
    }

    // ESC V: the main screen kept (its cells, cursor and colours) and a clear one shown, the cursor home. Already there,
    // nothing happens.
    private void EnterAlternate()
    {
        if (saved is not null) return;
        saved = new(CursorRow, CursorCol, Attribute, Inverse, Semigraphics, (TextCell[])cells.Clone());
        ClearWindow();
    }

    // ESC v: the main screen back, as it was; on the main screen, nothing happens.
    private void LeaveAlternate()
    {
        if (saved is not { } main) return;
        saved = null;
        main.Cells.CopyTo(cells, 0);
        (CursorRow, CursorCol, Attribute, Inverse, Semigraphics) = (main.CursorRow, main.CursorCol, main.Attribute, main.Inverse, main.Semigraphics);
        RedrawAll();
    }

    /// <summary>Draws every cell again from the cell model.</summary>
    internal void RedrawAll()
    {
        for (var r = 0; r < Rows; r++)
            Redraw(r, 0, Columns);
    }

    public void ClearWindow()
    {
        for (var r = WindowTop; r <= WindowBottom; r++)
            for (var c = WindowLeft; c <= WindowRight; c++)
                cells[r * Columns + c] = new TextCell((byte)' ', Attribute, false, false);
        CursorRow = WindowTop;
        CursorCol = WindowLeft;
        engine.ConsoleClearRect(WindowLeft * FontWidth, WindowTop * FontHeight, (WindowRight - WindowLeft + 1) * FontWidth, (WindowBottom - WindowTop + 1) * FontHeight, GetBackgroundColour(Attribute, Inverse));
    }

    public void ClearToEol()
    {
        for (var c = CursorCol; c <= WindowRight; c++)
            cells[CursorRow * Columns + c] = new TextCell((byte)' ', Attribute, false, false);
        engine.ConsoleClearRect(CursorCol * FontWidth, CursorRow * FontHeight, (WindowRight - CursorCol + 1) * FontWidth, FontHeight, GetBackgroundColour(Attribute, Inverse));
    }

    public void ClearToEndOfWindow()
    {
        ClearToEol();
        for (var r = CursorRow + 1; r <= WindowBottom; r++)
            for (var c = WindowLeft; c <= WindowRight; c++)
                cells[r * Columns + c] = new TextCell((byte)' ', Attribute, false, false);
        if (CursorRow < WindowBottom)
        {
            engine.ConsoleClearRect(WindowLeft * FontWidth, (CursorRow + 1) * FontHeight, (WindowRight - WindowLeft + 1) * FontWidth, (WindowBottom - CursorRow) * FontHeight, GetBackgroundColour(Attribute, Inverse));
        }
    }

    private void PutChar(int row, int col, byte character, byte attr, bool inv, bool semi)
    {
        cells[row * Columns + col] = new TextCell(character, attr, inv, semi);
        var fg = GetForegroundColour(attr, inv);
        var bg = GetBackgroundColour(attr, inv);
        var glyphBitmap = GetGlyphBitmap(character, semi);
        engine.ConsoleDrawGlyph(col * FontWidth, row * FontHeight, FontWidth, FontHeight, glyphBitmap, fg, bg);
    }

    // The HC console draws a character in the ink colour on the paper, as the Spectrum does (hc2000 doc hc-term: the
    // ROM's glyph writer stores the font's set bits, which the ULA shows as ink); inverse swaps the two, and bright
    // brightens both.
    private static byte GetForegroundColour(byte attr, bool inv)
    {
        var paper = (attr >> 3) & 7;
        var ink = attr & 7;
        var bright = (attr & 0x40) != 0;
        var colour = inv ? paper : ink;
        return (byte)((bright ? 8 : 0) | colour);
    }

    private static byte GetBackgroundColour(byte attr, bool inv)
    {
        var paper = (attr >> 3) & 7;
        var ink = attr & 7;
        var bright = (attr & 0x40) != 0;
        var colour = inv ? ink : paper;
        return (byte)((bright ? 8 : 0) | colour);
    }

    // The alternate set (ESC p): the 12 box drawing shapes of the ROM and ssh.asm (0x20..0x2B), expanded to 8
    // columns, and the VGA console's own (0x2C..0x39).
    private static readonly byte[][] SemigraphicBitmaps =
    [
        [0x18, 0x18, 0x18, 0x18, 0x18, 0x18, 0x18, 0x18], // 0x20: │ vertical
        [0x18, 0x18, 0x18, 0xF8, 0xF8, 0x18, 0x18, 0x18], // 0x21: ┤ tee left
        [0x00, 0x00, 0x00, 0xF8, 0xF8, 0x18, 0x18, 0x18], // 0x22: ┐ top right
        [0x18, 0x18, 0x18, 0x1F, 0x1F, 0x00, 0x00, 0x00], // 0x23: └ bottom left
        [0x18, 0x18, 0x18, 0xFF, 0xFF, 0x00, 0x00, 0x00], // 0x24: ┴ tee up
        [0x00, 0x00, 0x00, 0xFF, 0xFF, 0x18, 0x18, 0x18], // 0x25: ┬ tee down
        [0x18, 0x18, 0x18, 0x1F, 0x1F, 0x18, 0x18, 0x18], // 0x26: ├ tee right
        [0x00, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00], // 0x27: ─ horizontal
        [0x18, 0x18, 0x18, 0xFF, 0xFF, 0x18, 0x18, 0x18], // 0x28: ┼ cross
        [0x18, 0x18, 0x18, 0xF8, 0xF8, 0x00, 0x00, 0x00], // 0x29: ┘ bottom right
        [0x00, 0x00, 0x00, 0x1F, 0x1F, 0x18, 0x18, 0x18], // 0x2A: ┌ top left
        [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], // 0x2B: █ full block
        // The shapes a framed text screen needs beyond the ROM's twelve (hc2000-tpe-as-drawn; hc2000 doc hc-term):
        // double lines and their corners, the four arrows, two shades, the small square and the up-down mark. The VGA
        // console only: the ROM console's alternate font ends at 0x2B.
        [0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66], // 0x2C: ║ double vertical
        [0x00, 0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF, 0x00], // 0x2D: ═ double horizontal
        [0x00, 0x7F, 0x7F, 0x60, 0x60, 0x67, 0x67, 0x66], // 0x2E: ╔ double top left
        [0x00, 0xFE, 0xFE, 0x06, 0x06, 0xE6, 0xE6, 0x66], // 0x2F: ╗ double top right
        [0x66, 0x67, 0x67, 0x60, 0x60, 0x7F, 0x7F, 0x00], // 0x30: ╚ double bottom left
        [0x66, 0xE6, 0xE6, 0x06, 0x06, 0xFE, 0xFE, 0x00], // 0x31: ╝ double bottom right
        [0x00, 0x00, 0x18, 0x3C, 0x7E, 0xFF, 0x00, 0x00], // 0x32: ▲ arrow up
        [0x00, 0x00, 0xFF, 0x7E, 0x3C, 0x18, 0x00, 0x00], // 0x33: ▼ arrow down
        [0x08, 0x18, 0x38, 0x78, 0x78, 0x38, 0x18, 0x08], // 0x34: ◄ arrow left
        [0x10, 0x18, 0x1C, 0x1E, 0x1E, 0x1C, 0x18, 0x10], // 0x35: ► arrow right
        [0x88, 0x22, 0x88, 0x22, 0x88, 0x22, 0x88, 0x22], // 0x36: ░ light shade
        [0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55], // 0x37: ▒ medium shade
        [0x00, 0x00, 0x3C, 0x3C, 0x3C, 0x3C, 0x00, 0x00], // 0x38: ■ small square
        [0x18, 0x3C, 0x7E, 0x18, 0x18, 0x7E, 0x3C, 0x18], // 0x39: ↕ up-down mark
    ];

    private static readonly byte[] DottedBlock = [0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55];

    private ReadOnlySpan<byte> GetGlyphBitmap(byte character, bool semi) =>
        Font == 2 ? Narrow[Math.Clamp(semi && character is >= 0x20 and <= 0x39 ? 0x80 + character - 0x20 : character, 0, 0xFF)]
            : GetWideGlyphBitmap(character, semi);

    private static ReadOnlySpan<byte> GetWideGlyphBitmap(byte character, bool semi)
    {
        if (semi && character is >= 0x20 and <= 0x39)
        {
            return SemigraphicBitmaps[character - 0x20];
        }
        if (character == 0x7F)
        {
            return DottedBlock;
        }
        if (character is >= 0x20 and <= 0x7E)
        {
            return CrispFontCatalog.Basic8x8RomFont.Slice((character - 0x20) * 8, 8);
        }
        return [0, 0, 0, 0, 0, 0, 0, 0];
    }

    // FONT 2's glyphs (hc2000-x2-font), the leftmost pixel in bit 7 as the drawing wants them: the characters 20-7E
    // are the HC2000's own 4x8 CP/M font from its ROM (CrispFontCatalog.Cpm4x8RomFont keeps them in the low nibble);
    // 7F the dotted block; 0x80 + n the alternate set's shape 0x20 + n, each pair of the 8-wide shape's columns
    // folded into one, so the lines keep their joins.
    private static readonly byte[][] Narrow = BuildNarrow();

    private static byte[][] BuildNarrow()
    {
        var glyphs = new byte[256][];
        for (var i = 0; i < glyphs.Length; i++) glyphs[i] = new byte[8];
        var rom = CrispFontCatalog.Cpm4x8RomFont;
        for (var c = 0x20; c <= 0x7E; c++)
            for (var row = 0; row < 8; row++)
                glyphs[c][row] = (byte)((rom[(c - 0x20) * 8 + row] & 0x0F) << 4);
        for (var row = 0; row < 8; row++) glyphs[0x7F][row] = (byte)((row & 1) == 0 ? 0xA0 : 0x50);
        for (var shape = 0; shape < SemigraphicBitmaps.Length; shape++)
            for (var row = 0; row < 8; row++)
            {
                var wide = SemigraphicBitmaps[shape][row];
                var narrow = 0;
                for (var bit = 0; bit < 4; bit++)
                    if ((wide & (0xC0 >> (2 * bit))) != 0) narrow |= 0x80 >> bit;
                glyphs[0x80 + shape][row] = (byte)narrow;
            }
        return glyphs;
    }
}

/// <summary>The X2 console's snapshot state (hc2000-x2-snapshot-modes): its cursor, colours, window, the escape sequence
/// under way, and its cells as three arrays (character, attribute, flags: bit 0 inverse, bit 1 the alternate set).</summary>
internal sealed record X2ConsoleState(int CursorRow, int CursorCol, byte Attribute, bool CursorVisible, bool Inverse,
    bool Semigraphics, byte BorderColour, int WindowLeft, int WindowTop, int WindowRight, int WindowBottom,
    int EscapeState, byte PendingEscCode, int PendingRow, int WideDigits, int WideValue,
    byte[] Characters, byte[] Attributes, byte[] Flags,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int DigitsNeeded = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int RegionTop = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int RegionBottom = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] X2ConsoleMain? Saved = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool HoldsAtEdge = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool TextLive = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long TextTick = 0);

/// <summary>The main screen the alternate one keeps (ESC V, hc2000-x2-console-terminal), as the snapshot holds it.</summary>
internal sealed record X2ConsoleMain(int CursorRow, int CursorCol, byte Attribute, bool Inverse, bool Semigraphics,
    byte[] Characters, byte[] Attributes, byte[] Flags);

/// <summary>The main screen the alternate one keeps, live.</summary>
internal sealed record X2ConsoleSaved(int CursorRow, int CursorCol, byte Attribute, bool Inverse, bool Semigraphics, TextCell[] Cells);
