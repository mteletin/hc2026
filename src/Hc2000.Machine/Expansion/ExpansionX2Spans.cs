namespace Hc2000.Machine.Expansion;

/// <summary>
/// The X2 card's span engine (hc2000-3d-engine step 9; identity bit 21 <c>x2-spans</c>; doc spec-hardware): the
/// arithmetic that fills one row's span of a textured, lit face from the face's set-up, exactly as a render unit's
/// own drawing does it (the integer model, E3dUnitModel). This file is the one source of that arithmetic: the card
/// compiles it, and the model (Hc2000.Asm) links the same file, so the two cannot drift.
/// <para>A face's texture is exact every <see cref="Step"/> pixels from the face's own span start on the row (lo): at
/// each exact point z (eighths of a unit) = Cz / (N &gt;&gt; shift), N = ncx x2 + ncy y2 + 320 ncz, clamped to
/// 1..32767; u = Ku + ((z (AU &gt;&gt; 7)) &gt;&gt; 7) with AU = aux x2 + auy y2 + auz, v the same; the light the
/// face's lightmap bilinear (12-bit fractions, rounded at each step) times the distance factor at z / 128
/// (<see cref="Fog"/>), as a colormap level in 8.8. Between two exact points u, v and the level step by
/// floor((s16)(end - start) / length); a pixel is the colormap's entry (level &gt;&gt; 8) for the texel (u &gt;&gt; 8,
/// v &gt;&gt; 8) of the face's texture page (each row 256 bytes, its 64 texels four times over).</para>
/// <para>The store is the level store as the card and the units see it: page p's byte o at p x 16384 + o.</para>
/// </summary>
internal static class X2SpanKernel
{
    public const int Width = 320, Height = 240, Step = 16, PageBytes = 0x4000, TextureRow = 256;

    /// <summary>The distance factor by z / 128 (0-255): 256 (1.0) up to z 512 units, then darker to 0.4 at 3200.</summary>
    public static readonly ushort[] Fog = Enumerable.Range(0, 256)
        .Select(i => (ushort)Math.Round(256 * (1 - Math.Clamp((i * 16 - 512) / 2688.0, 0, 0.6)))).ToArray();

    /// <summary>A textured face as a unit sets it up for a frame: its perspective gradients (camera space, doubled
    /// pixels) and where its texture, lightmap and the colormap are in the store.</summary>
    public struct Face
    {
        public int Ncx, Ncy, Ncz, Shift;
        public long Cz;
        public int Aux, Auy, Avx, Avy;
        public long Auz, Avz, Ku, Kv;
        public int TexturePage, ColormapPage, LightPage, LightOffset, LightW, LightH, LightU0, LightV0;
    }

    /// <summary>Pixels x0..x1 - 1 of frame row y (absolute, 0-239) of a textured face whose span on the row runs
    /// lo..hi - 1 (x0 &gt;= lo, x1 &lt;= hi). Returns how many exact points it worked out.</summary>
    public static int Textured(Span<byte> row, ReadOnlySpan<byte> store, in Face face, int y, int lo, int hi, int x0, int x1)
    {
        var exact = 0;
        var y2 = 239 - 2 * y;
        var sx = lo + (x0 - lo) / Step * Step;
        var (u0, v0, l0) = Exact(store, face, 2 * sx + 1 - Width, y2);
        exact++;
        for (; sx < x1; sx += Step)
        {
            var ex = Math.Min(sx + Step, hi);
            var (u1, v1, l1) = Exact(store, face, 2 * ex + 1 - Width, y2);
            exact++;
            int length = ex - sx;
            int du = FloorDiv((short)(u1 - u0), length), dv = FloorDiv((short)(v1 - v0), length), dl = FloorDiv(l1 - l0, length);
            var texture = face.TexturePage * PageBytes;
            var colormap = face.ColormapPage * PageBytes;
            for (int x = Math.Max(sx, x0), end = Math.Min(ex, x1); x < end; x++)
            {
                var i = x - sx;
                var u = (ushort)(u0 + du * i); var v = (ushort)(v0 + dv * i); var l = l0 + dl * i;
                var texel = store[texture + ((v >> 8) & 63) * TextureRow + ((u >> 8) & 63)];
                row[x] = store[colormap + (l >> 8) * 256 + texel];
            }
            (u0, v0, l0) = (u1, v1, l1);
        }
        return exact;
    }

    /// <summary>Pixels x0..x1 - 1 of frame row y of the sky: the texel at row (y + 2 pitch) and 63, column (x &gt;&gt;
    /// 1) + 2 yaw and 63 of the sky's texture page, as drawn (no light).</summary>
    public static void Sky(Span<byte> row, ReadOnlySpan<byte> store, int texturePage, int y, int yaw, int pitch, int x0, int x1)
    {
        var tv = (y + 2 * pitch) & 63;
        var at = texturePage * PageBytes + tv * TextureRow;
        for (var x = x0; x < x1; x++) row[x] = store[at + (((x >> 1) + 2 * yaw) & 63)];
    }

    /// <summary>The texture (8.8, wrapped to 16 bits) and the light level (8.8) at the doubled pixel (x2, y2).</summary>
    public static (ushort U, ushort V, int Level) Exact(ReadOnlySpan<byte> store, in Face g, int x2, int y2)
    {
        var n = (long)g.Ncx * x2 + (long)g.Ncy * y2 + 320L * g.Ncz;
        var ns = (int)(n >> g.Shift);
        int z8 = ns == 0 ? 32767 : (int)Math.Clamp(g.Cz / ns, 1, 32767);
        int au = (int)(((long)g.Aux * x2 + (long)g.Auy * y2 + g.Auz) >> 7);
        int av = (int)(((long)g.Avx * x2 + (long)g.Avy * y2 + g.Avz) >> 7);
        var u = g.Ku + ((long)z8 * au >> 7);
        var v = g.Kv + ((long)z8 * av >> 7);
        var light = Light(store, g, u - g.LightU0 * 4096L, v - g.LightV0 * 4096L);
        var fog = Fog[Math.Min(z8 >> 7, 255)];
        var level = Math.Min(light * fog >> 2, 63 * 256 + 255);
        return ((ushort)u, (ushort)v, level);
    }

    private static int Light(ReadOnlySpan<byte> store, in Face face, long s, long t)
    {
        if (face.LightW == 0) return 128;
        static (int I, int F) Split(long at, int size)
        {
            var i = (int)Math.Clamp(at >> 12, -1, 255);
            if (i < 0) return (0, 0);
            if (i >= size - 1) return (size - 1, 0);
            return (i, (int)(at & 4095) >> 4);
        }
        var (si, fs) = Split(s, face.LightW);
        var (ti, ft) = Split(t, face.LightH);
        int s1 = Math.Min(si + 1, face.LightW - 1), t1 = Math.Min(ti + 1, face.LightH - 1);
        var map = face.LightPage * PageBytes + face.LightOffset;
        int top = (store[map + ti * face.LightW + si] * (256 - fs) + store[map + ti * face.LightW + s1] * fs + 128) >> 8;
        int bottom = (store[map + t1 * face.LightW + si] * (256 - fs) + store[map + t1 * face.LightW + s1] * fs + 128) >> 8;
        return (top * (256 - ft) + bottom * ft + 128) >> 8;
    }

    private static int FloorDiv(long a, long b) => (int)(a >= 0 ? a / b : -((-a + b - 1) / b));
}
