namespace Hc2000.Asm.E3dLook;

/// <summary>A compiled W3D v2 level: the file's bytes, and what it was made from (for the tests and the tools).</summary>
public sealed record E3dLevelResult(byte[] Image, LookWorld World, LookCells Cells, int MainBytes, int StorePages);

/// <summary>
/// The W3D v2 level compiler (hc2000-3d-engine, step 3; doc spec-level): a Quake-style .map with its PNG textures into
/// the file the engine loads. The file is a <b>main part</b> the main Z80 keeps (the cells' planes to find the eye's
/// cell, the brushes to collide with, the palette) and a <b>store image</b> it copies into the render units' level
/// store (spec-hardware section 4) from store address 0: the cells (each a block of its corners, faces and portals),
/// the faces' lightmaps, the colormap and the textures, every record inside one 16 KiB page so a unit reads it through
/// one window. Coordinates are the engine's (y up): x, y, z = the map's x, z, y.
/// </summary>
public static class E3dLevel
{
    public const int Version = 2, PageBytes = 0x4000, MaxStorePages = 256, Levels = 64;
    /// <summary>A texture is a page of its own: its 64 rows 256 bytes apart, each row's 64 texels four times over, so a
    /// unit finds texel (u, v) at 256 (v and 63) + (u and 255) of the page with no masking of u.</summary>
    public const int TextureSize = 64, TextureRow = 256;
    public const int MainHeaderBytes = 32, DirectoryBytes = 32, CellEntryBytes = 4, FaceHeaderBytes = 38, PortalHeaderBytes = 10;
    /// <summary>The level's corners, all cells together: a unit keeps each one's camera-space point for the frame.</summary>
    public const int MaxCorners = 640;
    /// <summary>The level's faces: a unit keeps each one's side and screen box for the frame.</summary>
    public const int MaxFaces = 560;
    /// <summary>The level's portals (each side of an opening counts): a unit keeps each one's side and screen box too.</summary>
    public const int MaxPortals = 256;
    public const int NormalOne = 1 << 14, AxisOne = 1 << 12;

    public static E3dLevelResult Compile(string mapText, Func<string, byte[]?> texturePng)
    {
        var world = E3dLookCompiler.Compile(mapText, texturePng);
        return Pack(world, E3dCells.Build(world));
    }

    /// <summary>
    /// The eye a frame is drawn from, as the main works it out (e3d_view_eye, e3d.level.asm): the camera, moved 1 unit
    /// into its cell from each of the cell's planes it lies on or past (n . eye - (d &lt;&lt; 14) &gt;= 0, in the main
    /// part's Q14 planes, the cell's order), along the plane's largest normal axis (x, then y, then z on a tie). A unit
    /// looks through a portal only from behind its plane, so an eye in a portal's plane would see nothing through it.
    /// Engine axes (y up), as E3D_CAMX, E3D_CAMY, E3D_CAMZ.
    /// </summary>
    public static (int X, int Y, int Z) ViewEye(byte[] image, int cell, int x, int y, int z)
    {
        int U16(int at) => image[at] | image[at + 1] << 8;
        short S16(int at) => (short)U16(at);
        var entry = U16(20) + 4 * cell;
        int first = U16(entry), count = image[entry + 2];
        var eye = new[] { x, y, z };
        for (var k = 0; k < count; k++)
        {
            var at = U16(24) + 8 * (first + k);
            int[] n = [S16(at), S16(at + 2), S16(at + 4)];
            long side = (long)n[0] * eye[0] + (long)n[1] * eye[1] + (long)n[2] * eye[2] - ((long)S16(at + 6) << 14);
            if (side < 0) continue;
            var axis = 0;
            for (var a = 1; a < 3; a++) if (Math.Abs(n[a]) > Math.Abs(n[axis])) axis = a;
            eye[axis] += n[axis] > 0 ? -1 : 1;
        }
        return (eye[0], eye[1], eye[2]);
    }

    /// <summary>The map's axes (z up) to the engine's (y up): a swap of y and z.</summary>
    public static V3 Guest(V3 q) => new(q.X, q.Z, q.Y);

    private static short Round(double v) => checked((short)Math.Round(v));

    public static E3dLevelResult Pack(LookWorld world, LookCells cells)
    {
        if (cells.Cells.Count > 255) throw new InvalidOperationException($"{cells.Cells.Count} cells (at most 255)");
        var store = new StoreImage();
        // the directory, the cell table, each cell's first face and first portal (numbers among the level's) and where
        // its first portal's record is
        var directory = store.Place(DirectoryBytes + (CellEntryBytes + 6) * cells.Cells.Count);

        // the lightmaps, each in one piece
        var lightmaps = new Dictionary<byte[], (int Page, int Offset)>(ReferenceEqualityComparer.Instance);
        foreach (var face in cells.Faces.Where(f => !f.Sky && f.Light.Length > 0))
            if (!lightmaps.ContainsKey(face.Light))
            {
                var at = store.Place(face.Light.Length);
                store.Write(at, face.Light);
                lightmaps[face.Light] = at;
            }

        // the cells; every corner of the level, so an edge is cut where any polygon has a corner on it, in its own cell
        // or the next (the window a portal leaves and the faces beyond it then meet exactly)
        var everyCorner = cells.Cells.SelectMany(c => c.Faces.Select(f => cells.Faces[f].Points).Concat(c.Portals.Select(p => p.Points))
                .Concat(c.DetailFaces.Select(f => cells.Faces[f].Points)))
            .SelectMany(points => points.Select(Rounded)).Distinct().ToList();
        if (everyCorner.Count > MaxCorners) throw new InvalidOperationException($"{everyCorner.Count} corners (at most {MaxCorners})");
        var entries = new List<(int Page, int Offset)>();
        var portalRecords = new List<int>();
        foreach (var cell in cells.Cells)
        {
            var (block, portalsAt) = CellBlock(cells, cell, lightmaps, everyCorner);
            var at = store.Place(block.Length);
            store.Write(at, block);
            entries.Add(at);
            portalRecords.Add(at.Offset + portalsAt);
        }

        // the colormap: level l, texel t -> the lit colour; then the textures, a page each
        var colormap = store.NewPage();
        var map = new byte[PageBytes];
        for (var level = 0; level < Levels; level++)
            for (var texel = 0; texel < 256; texel++) map[level * 256 + texel] = E3dLookCompiler.Lit(texel, level);
        store.Write((colormap, 0), map);
        var firstTexture = -1;
        for (var t = 0; t < world.Textures.Count; t++)
        {
            var page = store.NewPage();
            if (firstTexture < 0) firstTexture = page;
            var rows = new byte[PageBytes];
            for (var v = 0; v < TextureSize; v++)
                for (var u = 0; u < TextureRow; u++) rows[v * TextureRow + u] = world.Textures[t][v * TextureSize + u % TextureSize];
            store.Write((page, 0), rows);
        }
        if (firstTexture < 0) firstTexture = store.NewPage();
        if (store.Pages > MaxStorePages) throw new InvalidOperationException($"{store.Pages} store pages (at most {MaxStorePages})");

        // the directory: "L2", cells, the colormap's page, the first texture's page, textures, levels, the cell table
        var dir = new List<byte> { (byte)'L', (byte)'2' };
        Word(dir, cells.Cells.Count);
        dir.Add((byte)colormap); dir.Add((byte)firstTexture);
        dir.Add((byte)world.Textures.Count); dir.Add(Levels);
        Word(dir, directory.Offset + DirectoryBytes);
        Word(dir, store.Pages);
        Word(dir, everyCorner.Count);
        Word(dir, directory.Offset + DirectoryBytes + CellEntryBytes * cells.Cells.Count);   // the first faces
        Word(dir, directory.Offset + DirectoryBytes + (CellEntryBytes + 2) * cells.Cells.Count);   // the first portals
        Word(dir, directory.Offset + DirectoryBytes + (CellEntryBytes + 4) * cells.Cells.Count);   // their records
        while (dir.Count < DirectoryBytes) dir.Add(0);
        foreach (var (page, offset) in entries) { dir.Add((byte)page); Word(dir, offset); dir.Add(0); }
        var first = 0;
        foreach (var cell in cells.Cells) { Word(dir, first); first += cell.Faces.Count + cell.DetailFaces.Count; }   // its boundary, then its detail
        if (first > MaxFaces) throw new InvalidOperationException($"{first} faces (at most {MaxFaces})");
        first = 0;
        foreach (var cell in cells.Cells) { Word(dir, first); first += cell.Portals.Count; }
        if (first > MaxPortals) throw new InvalidOperationException($"{first} portals (at most {MaxPortals})");
        foreach (var offset in portalRecords) Word(dir, offset);
        store.Write(directory, [.. dir]);

        var main = MainPart(world, cells, store.Pages);
        var image = new byte[main.Length + store.Pages * PageBytes];
        main.CopyTo(image, 0);
        store.CopyTo(image.AsSpan(main.Length));
        return new E3dLevelResult(image, world, cells, main.Length, store.Pages);
    }

    /// <summary>One cell's block: its corners (the engine's axes), their numbers in the level, then its faces, then its
    /// portals. A corner that lies on another polygon's edge goes into that edge too, so the units' fixed-point edges meet
    /// without cracks.</summary>
    private static (short X, short Y, short Z) Rounded(V3 p) { var g = Guest(p); return (Round(g.X), Round(g.Y), Round(g.Z)); }

    private static (byte[] Block, int PortalsAt) CellBlock(LookCells cells, LookCell cell, Dictionary<byte[], (int Page, int Offset)> lightmaps,
        List<(short X, short Y, short Z)> everyCorner)
    {
        var polygons = cell.Faces.Select(f => cells.Faces[f].Points).Concat(cell.Portals.Select(p => p.Points))
            .Concat(cell.DetailFaces.Select(f => cells.Faces[f].Points))
            .Select(points => points.Select(Rounded).ToList())
            .ToList();
        var withEdges = polygons.Select(p => Weld(p, everyCorner)).ToList();
        var corners = withEdges.SelectMany(p => p).Distinct().ToList();
        if (corners.Count > 255) throw new InvalidOperationException($"a cell has {corners.Count} corners (at most 255)");
        var index = corners.Select((c, i) => (c, i)).ToDictionary(p => p.c, p => (byte)p.i);

        if (cell.Detail.Count > 255 || cell.DetailFaces.Count > 255) throw new InvalidOperationException("a cell has more than 255 detail nodes or faces");
        var block = new List<byte> { (byte)corners.Count, (byte)cell.Faces.Count, (byte)cell.Portals.Count, (byte)cell.Detail.Count };
        foreach (var c in corners) { Word(block, c.X); Word(block, c.Y); Word(block, c.Z); }
        foreach (var c in corners) Word(block, everyCorner.IndexOf(c));   // its number in the level
        void Face(LookFace face, List<(short X, short Y, short Z)> polygon)
        {
            if (polygon.Count > 255) throw new InvalidOperationException("a face has more than 255 corners");
            block.Add((byte)(face.Sky ? 1 : 0));
            block.Add((byte)polygon.Count);
            Normal(block, face.Normal, face.Dist);
            block.Add((byte)face.Texture); block.Add(FlatColour(cells, face));
            Axis(block, face.AxisU, face.OffsetU);
            Axis(block, face.AxisV, face.OffsetV);
            var (page, offset) = !face.Sky && face.Light.Length > 0 ? lightmaps[face.Light] : (0, 0);
            block.Add((byte)page); Word(block, offset);
            block.Add((byte)face.LightW); block.Add((byte)face.LightH); block.Add(0);
            Word(block, face.LightU0); Word(block, face.LightV0);
            foreach (var c in polygon) block.Add(index[c]);
        }
        for (var i = 0; i < cell.Faces.Count; i++) Face(cells.Faces[cell.Faces[i]], withEdges[i]);
        var portalsAt = block.Count;
        for (var i = 0; i < cell.Portals.Count; i++)
        {
            var portal = cell.Portals[i];
            var polygon = withEdges[cell.Faces.Count + i];
            block.Add((byte)portal.To);
            block.Add((byte)polygon.Count);
            Normal(block, portal.Normal, portal.Dist);
            foreach (var c in polygon) block.Add(index[c]);
        }
        // the detail BSP's nodes (12 bytes: the plane, the node in front and behind (0xFF none), its faces' first and
        // count among the cell's detail faces), then the detail faces
        foreach (var node in cell.Detail)
        {
            Normal(block, node.Plane.Normal, node.Plane.Dist);
            block.Add((byte)(node.Front < 0 ? 0xFF : node.Front)); block.Add((byte)(node.Back < 0 ? 0xFF : node.Back));
            block.Add((byte)node.First); block.Add((byte)node.Count);
        }
        for (var i = 0; i < cell.DetailFaces.Count; i++)
            Face(cells.Faces[cell.DetailFaces[i]], withEdges[cell.Faces.Count + cell.Portals.Count + i]);
        if (block.Count > PageBytes) throw new InvalidOperationException($"a cell's block is {block.Count} bytes (at most one page)");
        return ([.. block], portalsAt);
    }

    /// <summary>The colour a face is drawn in without its texture: its texture's commonest texel, lit by the face's
    /// mean light (the sky: its commonest texel as drawn).</summary>
    public static byte FlatColour(LookCells cells, LookFace face) => FlatColour(cells.World, face);

    public static byte FlatColour(LookWorld world, LookFace face)
    {
        var texel = world.Textures[face.Texture].GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        if (face.Sky || face.Light.Length == 0) return texel;
        var level = Math.Clamp((int)Math.Round(face.Light.Average(l => (double)l) / 4), 0, Levels - 1);
        return E3dLookCompiler.Lit(texel, level);
    }

    /// <summary>The polygon with every corner of <paramref name="corners"/> that lies on one of its edges put into it.</summary>
    private static List<(short X, short Y, short Z)> Weld(List<(short X, short Y, short Z)> polygon, List<(short X, short Y, short Z)> corners)
    {
        var result = new List<(short X, short Y, short Z)>();
        for (var i = 0; i < polygon.Count; i++)
        {
            var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count];
            if (result.Count == 0 || result[^1] != p) result.Add(p);
            var (dx, dy, dz) = (q.X - p.X, q.Y - p.Y, q.Z - p.Z);
            double length2 = (double)dx * dx + (double)dy * dy + (double)dz * dz;
            if (length2 == 0) continue;
            var on = new List<(double T, (short X, short Y, short Z) C)>();
            foreach (var c in corners)
            {
                if (c == p || c == q) continue;
                var t = ((c.X - p.X) * (double)dx + (c.Y - p.Y) * (double)dy + (c.Z - p.Z) * (double)dz) / length2;
                if (t <= 0 || t >= 1) continue;
                double ex = p.X + t * dx - c.X, ey = p.Y + t * dy - c.Y, ez = p.Z + t * dz - c.Z;
                if (ex * ex + ey * ey + ez * ez <= 0.75 * 0.75) on.Add((t, c));
            }
            foreach (var (_, c) in on.OrderBy(o => o.T)) if (result[^1] != c) result.Add(c);
        }
        if (result.Count > 1 && result[^1] == result[0]) result.RemoveAt(result.Count - 1);
        return result;
    }

    private static void Normal(List<byte> bytes, V3 normal, double dist)
    {
        var n = Guest(normal);
        Word(bytes, Round(n.X * NormalOne)); Word(bytes, Round(n.Y * NormalOne)); Word(bytes, Round(n.Z * NormalOne));
        Word(bytes, Round(dist));
    }

    private static void Axis(List<byte> bytes, V3 axis, double offset)
    {
        var a = Guest(axis);
        Word(bytes, Round(a.X * AxisOne)); Word(bytes, Round(a.Y * AxisOne)); Word(bytes, Round(a.Z * AxisOne));
        Word(bytes, Round(offset));
    }

    /// <summary>The main part: the header, the cells' planes, the brushes' planes, the palette.</summary>
    private static byte[] MainPart(LookWorld world, LookCells cells, int storePages)
    {
        var planes = new List<HalfSpace>();
        var cellTable = new List<byte>();
        foreach (var cell in cells.Cells)
        {
            Word(cellTable, planes.Count); cellTable.Add((byte)cell.Planes.Count); cellTable.Add(0);
            planes.AddRange(cell.Planes);
        }
        var brushTable = new List<byte>();
        foreach (var brush in world.Brushes)
        {
            Word(brushTable, planes.Count); brushTable.Add((byte)brush.Planes.Count); brushTable.Add(0);
            planes.AddRange(brush.Planes.Select(p => new HalfSpace(p.Normal, p.Dist)));
        }
        var bytes = new List<byte>(new byte[MainHeaderBytes]);
        var cellAt = bytes.Count; bytes.AddRange(cellTable);
        var brushAt = bytes.Count; bytes.AddRange(brushTable);
        var planeAt = bytes.Count;
        foreach (var plane in planes) Normal(bytes, plane.Normal, plane.Dist);
        var paletteAt = bytes.Count;
        foreach (var rgb in world.Palette) { bytes.Add((byte)(rgb >> 16)); bytes.Add((byte)(rgb >> 8)); bytes.Add((byte)rgb); }

        var start = Guest(world.Start);
        var header = new List<byte> { (byte)'W', (byte)'3', (byte)'D', Version };
        Word(header, bytes.Count);
        Word(header, storePages);
        Word(header, cells.Cells.Count);
        header.Add((byte)cells.StartCell);
        header.Add(0);                                   // the start's yaw: looking along +z
        Word(header, Round(start.X)); Word(header, Round(start.Y)); Word(header, Round(start.Z));
        Word(header, world.Brushes.Count);
        Word(header, cellAt); Word(header, brushAt); Word(header, planeAt); Word(header, paletteAt);
        while (header.Count < MainHeaderBytes) header.Add(0);
        for (var i = 0; i < MainHeaderBytes; i++) bytes[i] = header[i];
        if (bytes.Count > 0x6000) throw new InvalidOperationException($"the main part is {bytes.Count} bytes (at most 0x6000)");
        return [.. bytes];
    }

    private static void Word(List<byte> bytes, int value) { bytes.Add((byte)value); bytes.Add((byte)(value >> 8)); }

    /// <summary>The store image being laid out: pages filled in order, a record never across a page's end.</summary>
    private sealed class StoreImage
    {
        private readonly List<byte[]> pages = [new byte[PageBytes]];
        private int cursor;

        public int Pages => pages.Count;

        public (int Page, int Offset) Place(int bytes)
        {
            if (bytes > PageBytes) throw new InvalidOperationException($"a record of {bytes} bytes is larger than a page");
            if (cursor + bytes > PageBytes) { pages.Add(new byte[PageBytes]); cursor = 0; }
            var at = (pages.Count - 1, cursor);
            cursor += bytes;
            return at;
        }

        /// <summary>A whole page of its own, after everything placed so far.</summary>
        public int NewPage()
        {
            pages.Add(new byte[PageBytes]);
            cursor = PageBytes;
            return pages.Count - 1;
        }

        public void Write((int Page, int Offset) at, byte[] data) => data.CopyTo(pages[at.Page], at.Offset);

        public void CopyTo(Span<byte> destination)
        {
            for (var i = 0; i < pages.Count; i++) pages[i].CopyTo(destination[(i * PageBytes)..]);
        }
    }
}
