using System.Runtime.InteropServices;
using Hc2000.Machine.Video;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// The X2 card's pointer (hc2000-mouse-cursor-driver; identity bit 24 <c>x2-cursor</c>; contract in X2.HCD): a 16 by 16
/// shape the card lays over the picture it sends to the monitor, as the picture leaves the card, so the frame it shows
/// (the ULA's picture in the ULA mode, the card's own in MODE 0-2) is never written. It works the same in every mode.
/// <list type="bullet">
/// <item>The shape is two bits a pixel, four bytes a row, the leftmost pixel in a byte's top two bits: 0 shows the
/// picture through (the transparent colour), 1 black, 2 white, 3 the picture's colour inverted. Five shapes are built
/// in: 0 the arrow (the one at power-on), 1 the hand, 2 the text beam, 3 the cross, 4 busy. A program may load its own,
/// row by row, with its hot spot: the shape's pixel that is the pointer's position.</item>
/// <item>The position is a pixel of the picture shown: 256 by 192 in the ULA mode, 320 by 240, 640 by 480 or 1280 by
/// 1024 in MODE 0-2. A shape pixel covers <see cref="Scale"/> pixels each way (1 in the ULA mode and MODE 0, 2 in MODE 1,
/// 4 in MODE 2), so the pointer looks the same size in every mode. When the picture changes size the position keeps
/// its place on the screen.</item>
/// <item>Following the mouse (on at power-on), the card moves the pointer itself on each of the mouse's reports, with no
/// program and no lag: a count of the mouse is half of <see cref="Scale"/> in pixels (half a pixel in the ULA mode
/// and MODE 0, one in MODE 1, two in MODE 2), so the pointer crosses the screen at the same pace in every mode. The
/// card also keeps the mouse's buttons and counts its wheel.</item>
/// <item>It is hidden at power-on, so a program that never shows it sees the screen as before.</item>
/// </list>
/// </summary>
internal sealed class ExpansionX2Cursor
{
    public const int Size = 16;
    public const int RowBytes = 4;
    public const int ShapeBytes = Size * RowBytes;
    public const int BuiltInShapes = 5;
    /// <summary>The shape number a program's own shape reads as (one loaded row by row, or a hot spot moved).</summary>
    public const byte Custom = 0xff;
    public const int UlaWidth = 256, UlaHeight = 192;
    /// <summary>The HC console's cell in the ULA picture (64 columns of 4 by 8).</summary>
    public const int UlaCellWidth = 4, UlaCellHeight = 8;
    /// <summary>Flag bits (opcode 40, the receipt's flags byte).</summary>
    public const byte Shown = 1, Follows = 2;

    private readonly ExpansionX2Engine engine;
    private readonly byte[] shape = new byte[ShapeBytes];
    private byte shapeNumber, hotX, hotY;
    private bool shown, follows = true;
    // The position in half pixels of the picture it was last measured in, so a count of the mouse may move it by half a
    // pixel, and a picture of another size takes it to the same place.
    private int halfX, halfY, measuredWidth, measuredHeight;
    private MouseButtons buttons;
    private int wheel;

    internal ExpansionX2Cursor(ExpansionX2Engine engine)
    {
        this.engine = engine;
        LoadBuiltIn(0);
        (measuredWidth, measuredHeight) = Picture;
        halfX = measuredWidth;          // the middle of the picture
        halfY = measuredHeight;
    }

    /// <summary>The picture the card shows now, in its own pixels.</summary>
    internal (int Width, int Height) Picture => engine.ShowsUla ? (UlaWidth, UlaHeight) : (engine.Width, engine.Height);

    /// <summary>Picture pixels a shape pixel covers each way: 1 in the ULA mode and MODE 0, 2 in MODE 1, 4 in MODE 2.</summary>
    internal int Scale => engine.ShowsUla ? 1 : engine.Mode switch { 1 => 2, 2 => 4, _ => 1 };

    public bool IsShown => shown;
    public bool FollowsMouse => follows;
    public byte ShapeNumber => shapeNumber;
    public (int X, int Y) HotSpot => (hotX, hotY);
    public MouseButtons Buttons => buttons;

    /// <summary>The pointer's position: a pixel of the picture shown.</summary>
    public (int X, int Y) Position
    {
        get
        {
            Measure();
            return (halfX >> 1, halfY >> 1);
        }
    }

    /// <summary>The console cell under the hot spot: the card's console cell in MODE 0-2, the HC console's 4 by 8 cell
    /// in the ULA mode.</summary>
    public (int Column, int Row) Cell
    {
        get
        {
            var (x, y) = Position;
            return engine.ShowsUla
                ? (x / UlaCellWidth, y / UlaCellHeight)
                : (x / engine.Console.FontWidth, y / engine.Console.FontHeight);
        }
    }

    public ReadOnlySpan<byte> ShapeRows => shape;

    /// <summary>Opcode 40: the flags (bit 0 shown, bit 1 follows the mouse).</summary>
    internal void SetFlags(byte flags)
    {
        shown = (flags & Shown) != 0;
        follows = (flags & Follows) != 0;
    }

    /// <summary>Opcode 41: the pointer to a pixel of the picture, held inside it.</summary>
    internal void Place(int x, int y)
    {
        Measure();
        halfX = Math.Clamp(x, 0, measuredWidth - 1) * 2;
        halfY = Math.Clamp(y, 0, measuredHeight - 1) * 2;
    }

    /// <summary>Opcode 42: one of the built-in shapes with its hot spot; false for a number not built in.</summary>
    internal bool LoadBuiltIn(int number)
    {
        if (number is < 0 or >= BuiltInShapes) return false;
        BuiltInRows(number).CopyTo(shape, 0);
        (hotX, hotY) = ((byte)Shapes[number].Hot.X, (byte)Shapes[number].Hot.Y);
        shapeNumber = (byte)number;
        return true;
    }

    /// <summary>Opcode 43: rows of the program's own shape, four bytes each, from row <paramref name="first"/>.</summary>
    internal void LoadRows(int first, ReadOnlySpan<byte> rows)
    {
        rows.CopyTo(shape.AsSpan(first * RowBytes));
        shapeNumber = Custom;
    }

    /// <summary>Opcode 44: the hot spot, a pixel of the shape (0-15 each way).</summary>
    internal void SetHotSpot(int x, int y)
    {
        (hotX, hotY) = ((byte)x, (byte)y);
        shapeNumber = Custom;
    }

    /// <summary>The mouse's report (wired by the composition): following, the pointer moves by half of
    /// <see cref="Scale"/> in pixels a count; the buttons and the wheel are kept either way.</summary>
    internal void Report(int deltaX, int deltaY, int deltaWheel, MouseButtons held)
    {
        buttons = held;
        wheel = Math.Clamp(wheel + deltaWheel, sbyte.MinValue, sbyte.MaxValue);
        if (!follows || deltaX == 0 && deltaY == 0) return;
        Measure();
        var scale = Scale;
        halfX = (int)Math.Clamp(halfX + (long)deltaX * scale, 0, measuredWidth * 2 - 1);
        halfY = (int)Math.Clamp(halfY + (long)deltaY * scale, 0, measuredHeight * 2 - 1);
    }

    /// <summary>The wheel's notches since the last time they were read (the 0xB5 receipt reads them), and zero again.</summary>
    internal sbyte TakeWheel()
    {
        var taken = (sbyte)wheel;
        wheel = 0;
        return taken;
    }

    // A picture of another size since the position was measured: the same place on the screen in the new one.
    private void Measure()
    {
        var (width, height) = Picture;
        if (width == measuredWidth && height == measuredHeight) return;
        halfX = (int)((long)halfX * width / measuredWidth);
        halfY = (int)((long)halfY * height / measuredHeight);
        (measuredWidth, measuredHeight) = (width, height);
    }

    internal X2PointerOverlay CaptureOverlay(int left, int top, byte[]? shapeScratch = null)
    {
        if (!shown) return default;
        var scale = Scale;
        var (x, y) = Position;
        var originX = left + x - hotX * scale;
        var originY = top + y - hotY * scale;
        var buffer = shapeScratch ?? new byte[ShapeBytes];
        shape.CopyTo(buffer, 0);
        return new(true, scale, originX, originY, buffer);
    }

    /// <summary>Lays the pointer over a frame of the card's own picture (its pixels are the picture's).</summary>
    internal void DrawOver(VideoFrame frame) => DrawOver(frame, 0, 0);

    /// <summary>Lays the pointer over a scaled ULA picture (Mode 5 polished ULA: 256x192 scaled by <paramref name="scale"/>
    /// inside a larger frame starting at (<paramref name="left"/>, <paramref name="top"/>)).</summary>
    internal void DrawOverScaled(VideoFrame frame, int left, int top, int scale)
    {
        if (!shown) return;
        var pixels = MemoryMarshal.AsMemory(frame.Pixels).Span;
        var (x, y) = Position;
        var originX = left + (x - hotX) * scale;
        var originY = top + (y - hotY) * scale;
        for (var row = 0; row < Size; row++)
            for (var column = 0; column < Size; column++)
            {
                var value = (shape[row * RowBytes + column / 4] >> (6 - 2 * (column % 4))) & 3;
                if (value == 0) continue;
                for (var dy = 0; dy < scale; dy++)
                {
                    var py = originY + row * scale + dy;
                    if (py < 0 || py >= frame.Height) continue;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var px = originX + column * scale + dx;
                        if (px < 0 || px >= frame.Width) continue;
                        ref var pixel = ref pixels[py * frame.Width + px];
                        pixel = value switch { 1 => 0xff000000u, 2 => 0xffffffffu, _ => pixel ^ 0x00ffffffu };
                    }
                }
            }
    }

    /// <summary>Lays the pointer over the ULA's frame, whose picture starts at (<paramref name="left"/>,
    /// <paramref name="top"/>); over its text overlay too, which is cleared under the pointer so its ink does not
    /// cover it.</summary>
    internal void DrawOver(VideoFrame frame, int left, int top)
    {
        if (!shown) return;
        var scale = Scale;
        var (x, y) = Position;
        X2PointerOverlay.DrawOver(frame, scale, left + x - hotX * scale, top + y - hotY * scale, shape);
    }

    internal X2CursorState? CaptureState()
    {
        Measure();
        var state = new X2CursorState(shown, follows, shapeNumber, hotX, hotY, (byte[])shape.Clone(), halfX, halfY,
            measuredWidth, measuredHeight, (byte)buttons, (sbyte)wheel);
        return state.IsPowerOn(engine) ? null : state;
    }

    internal static bool Valid(X2CursorState? state) => state is null ||
        state.Shape is { Length: ShapeBytes } && state.HotX < Size && state.HotY < Size &&
        (state.ShapeNumber < BuiltInShapes || state.ShapeNumber == Custom) && state.Buttons <= 7 &&
        state.PictureWidth is UlaWidth or 320 or 640 or 1280 && state.PictureHeight is UlaHeight or 240 or 480 or 1024 &&
        state.HalfX >= 0 && state.HalfX < state.PictureWidth * 2 && state.HalfY >= 0 && state.HalfY < state.PictureHeight * 2;

    /// <summary>Adopts a validated state; null is the power-on pointer (hidden, following, the arrow, in the middle of
    /// the picture the card shows).</summary>
    internal void AdoptState(X2CursorState? state)
    {
        if (!Valid(state)) throw new ArgumentException("Invalid X2 pointer state.", nameof(state));
        if (state is null)
        {
            LoadBuiltIn(0);
            shown = false; follows = true; buttons = MouseButtons.None; wheel = 0;
            (measuredWidth, measuredHeight) = Picture;
            halfX = measuredWidth; halfY = measuredHeight;
            return;
        }
        state.Shape.CopyTo(shape, 0);
        shapeNumber = state.ShapeNumber; hotX = state.HotX; hotY = state.HotY;
        shown = state.Shown; follows = state.Follows;
        halfX = state.HalfX; halfY = state.HalfY;
        measuredWidth = state.PictureWidth; measuredHeight = state.PictureHeight;
        buttons = (MouseButtons)state.Buttons; wheel = state.Wheel;
    }

    // The built-in shapes: K black, W white, X inverted, anything else the picture through; and the hot spot.
    private static readonly (string[] Rows, (int X, int Y) Hot)[] Shapes =
    [
        ([
            "K",
            "KK",
            "KWK",
            "KWWK",
            "KWWWK",
            "KWWWWK",
            "KWWWWWK",
            "KWWWWWWK",
            "KWWWWWWWK",
            "KWWWWWWWWK",
            "KWWWWWKKKKK",
            "KWWKWWK",
            "KWK.KWWK",
            "KK..KWWK",
            "K....KWWK",
            ".....KKK",
        ], (0, 0)),
        ([
            ".....KK",
            "....KWWK",
            "....KWWK",
            "....KWWK",
            "....KWWKKK",
            "....KWWKWWKKK",
            "....KWWKWWKWWKK",
            "KKK.KWWKWWKWWKWK",
            "KWWKKWWWWWWWWKWK",
            ".KWWKWWWWWWWWWWK",
            "..KWWWWWWWWWWWWK",
            "..KWWWWWWWWWWWK",
            "...KWWWWWWWWWWK",
            "....KWWWWWWWWK",
            ".....KWWWWWWWK",
            ".....KKKKKKKKK",
        ], (5, 0)),
        ([
            "...KKKK.KKKK",
            "...KWWWKWWWK",
            "...KKKKWKKKK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "...KKKKWKKKK",
            "...KWWWKWWWK",
            "...KKKK.KKKK",
        ], (7, 8)),
        ([
            "......KKK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "KKKKKKKWKKKKKKK",
            "KWWWWWWXWWWWWWK",
            "KKKKKKKWKKKKKKK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KWK",
            "......KKK",
        ], (7, 7)),
        ([
            "KKKKKKKKKKKKK",
            "KWWWWWWWWWWWK",
            ".KWWWWWWWWWK",
            ".KWKKKKKKKWK",
            "..KWKKKKKWK",
            "...KWKKKWK",
            "....KWKWK",
            ".....KWK",
            "....KWWWK",
            "...KWWKWWK",
            "..KWWWKWWWK",
            ".KWWWKKKWWWK",
            ".KWWKKKKKWWK",
            "KWWWWWWWWWWWK",
            "KKKKKKKKKKKKK",
        ], (6, 7)),
    ];

    /// <summary>A built-in shape's 64 bytes.</summary>
    internal static byte[] BuiltInRows(int number)
    {
        var rows = Shapes[number].Rows;
        var bytes = new byte[ShapeBytes];
        for (var row = 0; row < rows.Length; row++)
            for (var column = 0; column < rows[row].Length; column++)
            {
                var value = rows[row][column] switch { 'K' => 1, 'W' => 2, 'X' => 3, _ => 0 };
                bytes[row * RowBytes + column / 4] |= (byte)(value << (6 - 2 * (column % 4)));
            }
        return bytes;
    }
}

/// <summary>The pointer's snapshot state, on the X2 engine's, written only when not at power-on: the position in half
/// pixels of the picture (its width and height) it was measured in.</summary>
internal sealed record X2CursorState(bool Shown, bool Follows, byte ShapeNumber, byte HotX, byte HotY, byte[] Shape,
    int HalfX, int HalfY, int PictureWidth, int PictureHeight, byte Buttons, sbyte Wheel)
{
    internal bool IsPowerOn(ExpansionX2Engine engine) =>
        !Shown && Follows && ShapeNumber == 0 && Buttons == 0 && Wheel == 0 &&
        Shape.AsSpan().SequenceEqual(ExpansionX2Cursor.BuiltInRows(0)) &&
        (PictureWidth, PictureHeight) == engine.Cursor.Picture && HalfX == PictureWidth && HalfY == PictureHeight;
}
