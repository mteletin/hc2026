using System.Buffers.Binary;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// A span program for the X2's span engine (hc2000-3d-engine step 9; identity bit 21 <c>x2-spans</c>; doc
/// spec-hardware): what a render unit writes, in its own memory, for one band of a frame instead of the band's pixels,
/// and the card runs into its frame. Little-endian.
/// <list type="table">
/// <item>Header, 8 bytes: u16 the program's length (bytes, the header included), u8 the band's first row (0-239), u8
/// its rows, u8 yaw, s8 pitch (the sky's), u8 the colormap's store page, u8 0.</item>
/// <item>1 FLAT, 2 bytes: the colour of the spans that follow.</item>
/// <item>2 SKY, 2 bytes: the sky's texture store page, for the spans that follow.</item>
/// <item>3 FACE, 49 bytes: a textured face's set-up for the spans that follow: s16 ncx, ncy, ncz, dc (not used), u8
/// shift, a byte not used, s32 cz, s16 aux, auy, s32 auz, s16 avx, avy, s32 avz, s32 ku, kv, u8 the texture's store page, u8 the
/// lightmap's store page, u16 its offset (the low 14 bits), u8 its width, height, s16 its first sample's u, v.</item>
/// <item>4 SPAN, 6 bytes: u8 the row in the band, u16 the first pixel, u16 the one after the last (flat or sky).</item>
/// <item>5 TSPAN, 10 bytes: as SPAN, then u16 the face's own span on the row, its first pixel and the one after its
/// last (where the exact points start and stop).</item>
/// <item>6 PICTURE, 12 bytes: a picture's set-up for the picture spans that follow: u8 store page, u16 offset, u8 w, u8
/// h, u8 colormap level (0-63), u8 flags, s16 left, u16 width (1-16384, 16ths of a pixel).</item>
/// <item>7 PSPAN, 7 bytes: u8 the row in the band, u8 the picture's texel row (0 to h-1), u16 the window span's first
/// pixel, u16 the one after its last.</item>
/// <item>0 END.</item>
/// </list>
/// A program that runs past its length, names a record the card does not know, a row past the band, a span
/// outside its row, a span before its face, or a store page past the store, is refused whole: nothing is drawn.
/// </summary>
public static class X2SpanProgram
{
    public const int HeaderBytes = 8, StorePages = 256, PageBytes = 0x4000, MaxPictureWidth = 16384;
    public const byte End = 0, Flat = 1, Sky = 2, Face = 3, Span = 4, TexturedSpan = 5, Picture = 6, PictureSpan = 7;

    private readonly record struct PictureSetup(int Page, int Offset, int W, int H, int Level, byte Flags, short Left, ushort Width);

    /// <summary>Runs <paramref name="program"/> into the 320 x 240 <paramref name="frame"/>, the textures, lightmaps and
    /// colormap read from <paramref name="store"/> (the level store, 256 pages). False, and the frame untouched, when
    /// the program is refused. <paramref name="pixels"/> counts the pixels drawn, <paramref name="exact"/> the exact
    /// points worked out (the card's work).</summary>
    public static bool Run(ReadOnlySpan<byte> program, Span<byte> frame, ReadOnlySpan<byte> store, out int pixels, out int exact)
    {
        pixels = 0; exact = 0;
        if (!Check(program, store.Length / PageBytes)) return false;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(program), row0 = program[2];
        int yaw = program[4], pitch = (sbyte)program[5], colormap = program[6];
        var kind = End;
        byte colour = 0; var skyPage = 0;
        var face = new X2SpanKernel.Face();
        var pic = default(PictureSetup);
        var at = HeaderBytes;
        while (at < length)
        {
            var op = program[at];
            if (op == End) break;
            switch (op)
            {
                case Flat: kind = Flat; colour = program[at + 1]; at += 2; break;
                case Sky: kind = Sky; skyPage = program[at + 1]; at += 2; break;
                case Face: kind = Face; face = ReadFace(program.Slice(at + 1, 48), colormap); at += 49; break;
                case Picture: kind = Picture; pic = ReadPicture(program.Slice(at + 1, 11)); at += 12; break;
                case PictureSpan:
                {
                    var y = row0 + program[at + 1];
                    int v = program[at + 2];
                    int x0 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 3)..]), x1 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 5)..]);
                    pixels += DrawPictureSpan(frame.Slice(y * X2SpanKernel.Width, X2SpanKernel.Width), store, colormap, in pic, v, x0, x1);
                    at += 7;
                    break;
                }
                case Span:
                case TexturedSpan:
                {
                    var y = row0 + program[at + 1];
                    int x0 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 2)..]), x1 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 4)..]);
                    var row = frame.Slice(y * X2SpanKernel.Width, X2SpanKernel.Width);
                    if (kind == Flat) row[x0..x1].Fill(colour);
                    else if (kind == Sky) X2SpanKernel.Sky(row, store, skyPage, y, yaw, pitch, x0, x1);
                    else
                    {
                        int lo = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 6)..]), hi = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 8)..]);
                        exact += X2SpanKernel.Textured(row, store, face, y, lo, hi, x0, x1);
                    }
                    pixels += x1 - x0;
                    at += op == Span ? 6 : 10;
                    break;
                }
            }
        }
        return true;
    }

    /// <summary>Whether the card takes the program: every record whole and known, every span inside its row and the
    /// band, after a face of its kind, every store page inside the store.</summary>
    public static bool Check(ReadOnlySpan<byte> program, int storePages)
    {
        if (program.Length < HeaderBytes) return false;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(program), row0 = program[2], rows = program[3];
        if (length < HeaderBytes || length > program.Length || program[7] != 0 || rows == 0 || row0 + rows > X2SpanKernel.Height ||
            program[6] >= storePages) return false;
        var kind = End;
        var picH = 0;
        var at = HeaderBytes;
        while (at < length)
        {
            var op = program[at];
            if (op == End) return true;
            int size = op switch { Flat => 2, Sky => 2, Face => 49, Span => 6, TexturedSpan => 10, Picture => 12, PictureSpan => 7, _ => 0 };
            if (size == 0 || at + size > length) return false;
            switch (op)
            {
                case Flat: kind = Flat; break;
                case Sky: if (program[at + 1] >= storePages) return false; kind = Sky; break;
                case Face:
                {
                    var f = program.Slice(at + 1, 48);
                    if (f[38] >= storePages || f[39] >= storePages || f[8] > 31) return false;
                    int offset = BinaryPrimitives.ReadUInt16LittleEndian(f[40..]) & 0x3FFF, w = f[42], h = f[43];
                    if (w > 0 && (h == 0 || offset + w * h > PageBytes)) return false;
                    kind = Face;
                    break;
                }
                case Picture:
                {
                    var p = program.Slice(at + 1, 11);
                    int page = p[0], offset = BinaryPrimitives.ReadUInt16LittleEndian(p[1..]);
                    int w = p[3], h = p[4], level = p[5], width = BinaryPrimitives.ReadUInt16LittleEndian(p[9..]);
                    if (page >= storePages || w == 0 || h == 0 || level >= 64 || width == 0 || width > MaxPictureWidth ||
                        offset + 2 + 2 * h > PageBytes) return false;
                    picH = h;
                    kind = Picture;
                    break;
                }
                case PictureSpan:
                {
                    if (kind != Picture || program[at + 1] >= rows || program[at + 2] >= picH) return false;
                    int x0 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 3)..]), x1 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 5)..]);
                    if (x0 >= x1 || x1 > X2SpanKernel.Width) return false;
                    break;
                }
                default:
                {
                    if (program[at + 1] >= rows) return false;
                    int x0 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 2)..]), x1 = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 4)..]);
                    if (x0 >= x1 || x1 > X2SpanKernel.Width) return false;
                    if (op == Span && kind is not (Flat or Sky)) return false;
                    if (op == TexturedSpan)
                    {
                        int lo = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 6)..]), hi = BinaryPrimitives.ReadUInt16LittleEndian(program[(at + 8)..]);
                        if (kind != Face || lo > x0 || hi < x1 || hi > X2SpanKernel.Width) return false;
                    }
                    break;
                }
            }
            at += size;
        }
        return at == length;
    }

    private static PictureSetup ReadPicture(ReadOnlySpan<byte> p) => new(
        p[0], BinaryPrimitives.ReadUInt16LittleEndian(p[1..]), p[3], p[4], p[5], p[6],
        BinaryPrimitives.ReadInt16LittleEndian(p[7..]), BinaryPrimitives.ReadUInt16LittleEndian(p[9..]));

    private static int DrawPictureSpan(Span<byte> row, ReadOnlySpan<byte> store, int colormap, in PictureSetup pic, int v, int x0, int x1)
    {
        var pageBase = pic.Page * PageBytes;
        int rowRel = BinaryPrimitives.ReadUInt16LittleEndian(store.Slice(pageBase + pic.Offset + 2 + 2 * v, 2));
        var rowAt = pic.Offset + rowRel;
        if ((uint)rowAt >= PageBytes) return 0;
        int runs = store[pageBase + rowAt];
        if (rowAt + 1 + 3 * runs > PageBytes) return 0;
        var cmapBase = colormap * PageBytes + pic.Level * 256;
        var drawn = 0;
        var at = pageBase + rowAt + 1;
        for (var k = 0; k < runs; k++, at += 3)
        {
            int u0 = store[at], u1 = store[at + 1], colour = store[at + 2];
            int lo = Math.Clamp((pic.Left + (int)((long)u0 * pic.Width / pic.W) + 7) >> 4, 0, X2SpanKernel.Width);
            int hi = Math.Clamp((pic.Left + (int)((long)u1 * pic.Width / pic.W) + 7) >> 4, 0, X2SpanKernel.Width);
            if (lo >= hi) continue;
            int a = lo > x0 ? lo : x0, b = hi < x1 ? hi : x1;
            if (a >= b) continue;
            if ((pic.Flags & 0x0F) != 0 && (colour >> 4) == 1)
                colour = ((pic.Flags & 0x0F) << 4) | (colour & 0x0F);
            var shade = store[cmapBase + colour];
            if ((pic.Flags & 0x80) == 0)
            {
                row.Slice(a, b - a).Fill(shade);
                drawn += b - a;
            }
            else
            {
                var want = (pic.Flags >> 5) & 3;
                for (var x = a + ((want - a) & 3); x < b; x += 4)
                {
                    row[x] = shade;
                    drawn++;
                }
            }
        }
        return drawn;
    }

    private static X2SpanKernel.Face ReadFace(ReadOnlySpan<byte> f, int colormap) => new()
    {
        Ncx = BinaryPrimitives.ReadInt16LittleEndian(f), Ncy = BinaryPrimitives.ReadInt16LittleEndian(f[2..]),
        Ncz = BinaryPrimitives.ReadInt16LittleEndian(f[4..]), Shift = f[8], Cz = BinaryPrimitives.ReadInt32LittleEndian(f[10..]),
        Aux = BinaryPrimitives.ReadInt16LittleEndian(f[14..]), Auy = BinaryPrimitives.ReadInt16LittleEndian(f[16..]),
        Auz = BinaryPrimitives.ReadInt32LittleEndian(f[18..]),
        Avx = BinaryPrimitives.ReadInt16LittleEndian(f[22..]), Avy = BinaryPrimitives.ReadInt16LittleEndian(f[24..]),
        Avz = BinaryPrimitives.ReadInt32LittleEndian(f[26..]),
        Ku = BinaryPrimitives.ReadInt32LittleEndian(f[30..]), Kv = BinaryPrimitives.ReadInt32LittleEndian(f[34..]),
        TexturePage = f[38], LightPage = f[39], LightOffset = BinaryPrimitives.ReadUInt16LittleEndian(f[40..]) & 0x3FFF,
        LightW = f[42], LightH = f[43],
        LightU0 = BinaryPrimitives.ReadInt16LittleEndian(f[44..]), LightV0 = BinaryPrimitives.ReadInt16LittleEndian(f[46..]),
        ColormapPage = colormap,
    };
}
