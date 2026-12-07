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
    public const int MainHeaderBytes = 38, DirectoryBytes = 32, CellEntryBytes = 4, FaceHeaderBytes = 38, PortalHeaderBytes = 10;
    /// <summary>The level's corners, all cells together: a unit keeps each one's camera-space point for the frame.</summary>
    public const int MaxCorners = 640;
    /// <summary>The level's faces: a unit keeps each one's side and screen box for the frame.</summary>
    public const int MaxFaces = 560;
    /// <summary>The level's portals (each side of an opening counts): a unit keeps each one's side and screen box too.</summary>
    public const int MaxPortals = 256;
    public const int NormalOne = 1 << 14, AxisOne = 1 << 12;
    /// <summary>The player's box about the eye (e3d.level.asm): 16 either side, its feet 48 below, its head 8 above.</summary>
    public const int PlayerHalf = 16, PlayerFeet = 48, PlayerHead = 8;
    /// <summary>How far a frame's collision tests reach from the eye's cell: a step (8), a stair (18 up), a fall (24
    /// down), rounded up.</summary>
    public const int MoveReach = 32;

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

    /// <summary>Whether a point (engine axes) is in a cell as the main tests it (e3d_in_hull0): within 1/64 of a unit
    /// behind every one of the cell's planes in the main part (n . p - (d &lt;&lt; 14) &lt;= 256).</summary>
    public static bool InCell(byte[] image, int cell, int x, int y, int z)
    {
        int U16(int at) => image[at] | image[at + 1] << 8;
        short S16(int at) => (short)U16(at);
        var entry = U16(20) + 4 * cell;
        int first = U16(entry), count = image[entry + 2];
        for (var k = 0; k < count; k++)
        {
            var at = U16(24) + 8 * (first + k);
            if ((long)S16(at) * x + (long)S16(at + 2) * y + (long)S16(at + 4) * z - ((long)S16(at + 6) << 14) > 256) return false;
        }
        return true;
    }

    /// <summary>The cells a thing belongs to, as the main finds them (hc2000-3d-game, doc plan-things): the first cell (in
    /// the level's order) holding its centre, then each of its box's eight corners (x and z w/2 either side, y h/2), at
    /// most four, each once. Engine axes.</summary>
    public static int[] ThingCells(byte[] image, int x, int y, int z, int w, int h)
    {
        int cells = image[8] | image[9] << 8;
        var found = new List<int>();
        var points = new List<(int, int, int)> { (x, y, z) };
        foreach (var dy in new[] { -h / 2, h / 2 })
            foreach (var dz in new[] { -w / 2, w / 2 })
                foreach (var dx in new[] { -w / 2, w / 2 })
                    points.Add((x + dx, y + dy, z + dz));
        foreach (var (px, py, pz) in points)
        {
            for (var c = 0; c < cells; c++)
                if (InCell(image, c, px, py, pz)) { if (!found.Contains(c)) found.Add(c); break; }
            if (found.Count == 4) break;
        }
        return [.. found];
    }

    /// <summary>A thing's colormap level for a frame, as the main works it out (e3d_things): its depth along the view
    /// (forward = (sin y cos p &gt;&gt; 14, sin p, cos y cos p &gt;&gt; 14), the engine's sines, the frame's eye), the
    /// distance factor f = 256 - clamp((depth - 512) 3 / 32, 0, 154) (1 to 512 units, 0.4 from about 2,150), and
    /// (light f) &gt;&gt; 10: light 128 at f 256 is level 32, the picture as drawn. Engine axes.</summary>
    public static int ThingLevel(int light, (int X, int Y, int Z) eye, int yaw, int pitch, int x, int y, int z)
    {
        var sine = E3dUnitModel.Sine;
        int sy = sine[yaw & 255], cy = sine[(yaw + 64) & 255], sp = sine[pitch & 255], cp = sine[(pitch + 64) & 255];
        int fx = sy * cp >> 14, fy = sp, fz = cy * cp >> 14;
        var depth = (int)(((long)(x - eye.X) * fx + (long)(y - eye.Y) * fy + (long)(z - eye.Z) * fz) >> 14);
        var e = Math.Min(depth - 512, 2000);
        var f = 256 - (e <= 0 ? 0 : Math.Min(e * 3 >> 5, 154));
        return light * f >> 10;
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
        // the things' pictures (hc2000-3d-game), each a record in one page (PictureRecord); then their table: per
        // picture its page, offset and 0. The directory says where the table is and how many there are.
        var pictureAt = world.Pictures.Select(picture =>
        {
            var record = PictureRecord(picture);
            var at = store.Place(record.Length);
            store.Write(at, record);
            return at;
        }).ToList();
        var pictureTable = (Page: 0, Offset: 0);
        if (pictureAt.Count > 0)
        {
            if (pictureAt.Count > 255) throw new InvalidOperationException($"{pictureAt.Count} pictures (at most 255)");
            var table = new List<byte>();
            foreach (var (page, offset) in pictureAt) { table.Add((byte)page); Word(table, offset); table.Add(0); }
            pictureTable = store.Place(table.Count);
            store.Write(pictureTable, [.. table]);
        }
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
        dir.Add((byte)pictureAt.Count); dir.Add((byte)pictureTable.Page); Word(dir, pictureTable.Offset);   // the pictures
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

        var nav = world.Game.Any ? NavSection(world, cells) : [];
        var main = MainPart(world, cells, store.Pages, nav.Length);
        var image = new byte[main.Length + store.Pages * PageBytes + nav.Length];
        main.CopyTo(image, 0);
        store.CopyTo(image.AsSpan(main.Length));
        nav.CopyTo(image, main.Length + store.Pages * PageBytes);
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
    private static byte[] MainPart(LookWorld world, LookCells cells, int storePages, int navBytes)
    {
        var planes = new List<HalfSpace>();
        var cellTable = new List<byte>();
        foreach (var cell in cells.Cells)
        {
            Word(cellTable, planes.Count); cellTable.Add((byte)cell.Planes.Count); cellTable.Add(0);
            planes.AddRange(cell.Planes);
        }
        var boxes = world.Brushes.Select(Widened).ToList();
        var brushTable = new List<byte>();
        for (var b = 0; b < world.Brushes.Count; b++)
        {
            var brush = world.Brushes[b];
            // its flags: bit 0 axis-aligned; bit 1 detail (a game's levels only: a point in a cell can be inside no
            // other brush, so a game's line of sight tries only these)
            Word(brushTable, planes.Count); brushTable.Add((byte)brush.Planes.Count);
            brushTable.Add((byte)((boxes[b].Axial ? 1 : 0) | (world.Game.Any && brush.Detail ? 2 : 0)));
            planes.AddRange(brush.Planes.Select(p => new HalfSpace(p.Normal, p.Dist)));
        }
        var bytes = new List<byte>(new byte[MainHeaderBytes]);
        var cellAt = bytes.Count; bytes.AddRange(cellTable);
        var brushAt = bytes.Count; bytes.AddRange(brushTable);
        var planeAt = bytes.Count;
        foreach (var plane in planes) Normal(bytes, plane.Normal, plane.Dist);
        var paletteAt = bytes.Count;
        foreach (var rgb in world.Palette) { bytes.Add((byte)(rgb >> 16)); bytes.Add((byte)(rgb >> 8)); bytes.Add((byte)rgb); }
        // Collision: each brush's box widened by the player's box (engine axes: x0, x1, y0, y1, z0, z1), which the box
        // overlaps exactly when the eye is strictly inside; for an axis-aligned brush (bit 0 of its table entry's last
        // byte) that is the whole test. Then each cell's brushes: those whose widened box comes within MoveReach of the
        // cell's box, the only ones a frame's tests from inside that cell can meet (e3d_blocked). A game's level holds
        // each list's detail brushes first, and its entry's last byte is 1 + how many: a point inside a cell can be
        // inside no other brush, so a game's line of sight, which tries a point every 12 units, walks only those few
        // and not the whole list (a cell of a game's level has some 36 brushes near it, a detail brush or two among
        // them). A last byte of 0 (every level before, and any level without a game) says nothing of the order: the
        // whole list is walked, each brush by its flags.
        var boxAt = bytes.Count;
        foreach (var b in boxes) foreach (var v in new[] { b.X0, b.X1, b.Y0, b.Y1, b.Z0, b.Z1 }) Word(bytes, v);
        var nearAt = bytes.Count;
        bool Detail(int b) => world.Game.Any && world.Brushes[b].Detail;
        var near = cells.Cells.Select(c =>
        {
            var box = CellBox(cells, c);
            return Enumerable.Range(0, boxes.Count).Where(i =>
                boxes[i].X0 <= box.X1 + MoveReach && boxes[i].X1 >= box.X0 - MoveReach &&
                boxes[i].Y0 <= box.Y1 + MoveReach && boxes[i].Y1 >= box.Y0 - MoveReach &&
                boxes[i].Z0 <= box.Z1 + MoveReach && boxes[i].Z1 >= box.Z0 - MoveReach).OrderBy(i => Detail(i) ? 0 : 1).ToList();
        }).ToList();
        var listAt = nearAt + CellEntryBytes * near.Count;
        foreach (var list in near)
        {
            if (list.Count > 255) throw new InvalidOperationException($"a cell has {list.Count} brushes near it (at most 255)");
            var detail = world.Game.Any ? list.Count(Detail) + 1 : 0;
            if (detail > 255) throw new InvalidOperationException($"a cell has {detail - 1} detail brushes near it (at most 254)");
            Word(bytes, listAt); bytes.Add((byte)list.Count); bytes.Add((byte)detail);
            listAt += 2 * list.Count;
        }
        foreach (var list in near) foreach (var i in list) Word(bytes, i);
        // the things' pictures' sizes (u8 how many, then u8 width, height each; header word 32, 0 without pictures), for
        // the main's things;
        // each cell's box, a unit out each way (x0, x1, y0, y1, z0, z1; header word 34), which holds every point the
        // main finds in the cell, so it can test a cell's box before its planes
        var sizesAt = world.Pictures.Count == 0 ? 0 : bytes.Count;
        if (sizesAt != 0) bytes.Add((byte)world.Pictures.Count);
        foreach (var picture in world.Pictures) { bytes.Add((byte)picture.Width); bytes.Add((byte)picture.Height); }
        var cellBoxAt = bytes.Count;
        foreach (var cell in cells.Cells)
        {
            var b = CellBox(cells, cell);
            foreach (var v in new[] { b.X0 - 1, b.X1 + 1, b.Y0 - 1, b.Y1 + 1, b.Z0 - 1, b.Z1 + 1 }) Word(bytes, v);
        }

        // a game's entities (header word 36, 0 without them; engine axes): spawn points (x, y, z the player's centre,
        // its yaw), pickups (x, y, z its centre, its item), volumes (x0, x1, y0, y1, z0, z1, kind 1 a hazard or 2 an
        // air lift, value: its speed), rocket jumps (the takeoff's x, y, z, the ledge's), each list after its count (u8);
        // then u16 the length of the bots' graph, the file's last part (NavSection)
        var gameAt = world.Game.Any ? bytes.Count : 0;
        if (gameAt != 0) { GamePart(bytes, world.Game); Word(bytes, navBytes); }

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
        Word(header, boxAt); Word(header, nearAt); Word(header, sizesAt); Word(header, cellBoxAt); Word(header, gameAt);
        while (header.Count < MainHeaderBytes) header.Add(0);
        for (var i = 0; i < MainHeaderBytes; i++) bytes[i] = header[i];
        if (bytes.Count > 0x6000) throw new InvalidOperationException($"the main part is {bytes.Count} bytes (at most 0x6000)");
        return [.. bytes];
    }

    private static void Word(List<byte> bytes, int value) { bytes.Add((byte)value); bytes.Add((byte)(value >> 8)); }

    /// <summary>A game's yaw from a map angle (degrees from east, counter-clockwise): 256 a turn, 0 along +z (north), 64
    /// along +x (east).</summary>
    public static int Yaw(double angle) => ((int)Math.Round(64 - angle * 256 / 360) % 256 + 256) % 256;

    private static void GamePart(List<byte> bytes, LookGame game)
    {
        void Point(V3 p) { var g = Guest(p); Word(bytes, Round(g.X)); Word(bytes, Round(g.Y)); Word(bytes, Round(g.Z)); }
        foreach (var list in new[] { game.Spawns.Count, game.Pickups.Count, game.Volumes.Count, game.Jumps.Count })
            if (list > 255) throw new InvalidOperationException($"a list of {list} game entities (at most 255)");
        bytes.Add((byte)game.Spawns.Count);
        foreach (var (origin, angle) in game.Spawns) { Point(origin); bytes.Add((byte)Yaw(angle)); }
        bytes.Add((byte)game.Pickups.Count);
        foreach (var (origin, item) in game.Pickups) { Point(origin); bytes.Add((byte)Array.IndexOf(LookGame.Items, item)); }
        bytes.Add((byte)game.Volumes.Count);
        foreach (var (min, max, kind, value) in game.Volumes)
        {
            var (a, b) = (Guest(min), Guest(max));
            foreach (var v in new[] { a.X, b.X, a.Y, b.Y, a.Z, b.Z }) Word(bytes, Round(v));
            bytes.Add((byte)(kind == "hazard" ? 1 : 2));
            Word(bytes, value);
        }
        bytes.Add((byte)game.Jumps.Count);
        foreach (var (from, to) in game.Jumps) { Point(from); Point(to); }
    }

    /// <summary>The bots' navigation graph (E3dNav), the file's last part (after the store image; the game part's last
    /// word says how long it is): u16 points, each its eye (x, y, z), its first link (u16) and how many (u8); then the
    /// links, u16 each: the point it goes to (bits 0-12) and its kind (bits 13-15). The game reads it after the engine
    /// has started, into memory the level's main part does not need while it loads.</summary>
    private static byte[] NavSection(LookWorld world, LookCells cells)
    {
        var bytes = new List<byte>();
        void Point(V3 p) { var g = Guest(p); Word(bytes, Round(g.X)); Word(bytes, Round(g.Y)); Word(bytes, Round(g.Z)); }
        var nav = E3dNav.Build(world, cells);
        if (nav.Points.Count > 8191) throw new InvalidOperationException($"{nav.Points.Count} navigation points (at most 8191)");
        Word(bytes, nav.Points.Count);
        var first = 0;
        for (var i = 0; i < nav.Points.Count; i++)
        {
            var p = nav.Points[i];
            Point(new V3(p.X, p.Y, p.Z));
            Word(bytes, first);
            if (nav.Links[i].Count > 255) throw new InvalidOperationException("a navigation point with more than 255 links");
            bytes.Add((byte)nav.Links[i].Count);
            first += nav.Links[i].Count;
        }
        foreach (var links in nav.Links) foreach (var l in links) Word(bytes, l.To | l.Kind << 13);
        return [.. bytes];
    }

    /// <summary>A level's navigation graph as the compiler wrote it (engine axes), for the tests.</summary>
    public static (List<(int X, int Y, int Z)> Points, List<List<(int To, int Kind)>> Links) ReadNav(byte[] image)
    {
        var points = new List<(int, int, int)>(); var links = new List<List<(int To, int Kind)>>();
        if ((image[36] | image[37] << 8) == 0) return (points, links);
        var at = (image[4] | image[5] << 8) + (image[6] | image[7] << 8) * PageBytes;
        if (at >= image.Length) return (points, links);
        int S16() { var v = (short)(image[at] | image[at + 1] << 8); at += 2; return v; }
        var n = (ushort)S16();
        var heads = new List<(int First, int Count)>();
        for (var i = 0; i < n; i++) { points.Add((S16(), S16(), S16())); var f = (ushort)S16(); heads.Add((f, image[at++])); }
        var linkAt = at;
        foreach (var (f, c) in heads)
            links.Add(Enumerable.Range(0, c).Select(k => { var w = image[linkAt + 2 * (f + k)] | image[linkAt + 2 * (f + k) + 1] << 8; return (w & 0x1FFF, w >> 13); }).ToList());
        return (points, links);
    }

    /// <summary>A level's game part as the compiler wrote it (engine axes), for the tests.</summary>
    public static (List<(int X, int Y, int Z, int Yaw)> Spawns, List<(int X, int Y, int Z, int Item)> Pickups,
        List<(int X0, int X1, int Y0, int Y1, int Z0, int Z1, int Kind, int Value)> Volumes,
        List<(int X, int Y, int Z, int ToX, int ToY, int ToZ)> Jumps) ReadGame(byte[] image)
    {
        var at = image[36] | image[37] << 8;
        int S16() { var v = (short)(image[at] | image[at + 1] << 8); at += 2; return v; }
        int U8() => image[at++];
        var spawns = new List<(int, int, int, int)>(); var pickups = new List<(int, int, int, int)>();
        var volumes = new List<(int, int, int, int, int, int, int, int)>(); var jumps = new List<(int, int, int, int, int, int)>();
        if (at == 0) return (spawns, pickups, volumes, jumps);
        for (var n = U8(); n > 0; n--) spawns.Add((S16(), S16(), S16(), U8()));
        for (var n = U8(); n > 0; n--) pickups.Add((S16(), S16(), S16(), U8()));
        for (var n = U8(); n > 0; n--) volumes.Add((S16(), S16(), S16(), S16(), S16(), S16(), U8(), S16()));
        for (var n = U8(); n > 0; n--) jumps.Add((S16(), S16(), S16(), S16(), S16(), S16()));
        return (spawns, pickups, volumes, jumps);
    }

    /// <summary>A picture's record in the store: u8 width, height; u16 each row's offset in the record (the top row first);
    /// each row: u8 its runs, then u8 u0, u1 (the one after its last), colour each, left to right. A see-through texel
    /// makes no run, so a unit draws a row as its runs (the span engine's FLAT spans) and leaves the rest.</summary>
    public static byte[] PictureRecord(LookPicture picture)
    {
        var record = new List<byte> { (byte)picture.Width, (byte)picture.Height };
        var offsets = record.Count;
        for (var v = 0; v < picture.Height; v++) Word(record, 0);
        for (var v = 0; v < picture.Height; v++)
        {
            record[offsets + 2 * v] = (byte)record.Count; record[offsets + 2 * v + 1] = (byte)(record.Count >> 8);
            var runs = new List<(int U0, int U1, int Colour)>();
            for (var u = 0; u < picture.Width;)
            {
                var c = picture.Pixels[v * picture.Width + u];
                var end = u + 1;
                while (end < picture.Width && picture.Pixels[v * picture.Width + end] == c) end++;
                if (c >= 0) runs.Add((u, end, c));
                u = end;
            }
            if (runs.Count > 255) throw new InvalidOperationException($"the picture '{picture.Name}' has a row of {runs.Count} runs");
            record.Add((byte)runs.Count);
            foreach (var (u0, u1, c) in runs) { record.Add((byte)u0); record.Add((byte)u1); record.Add((byte)c); }
        }
        if (record.Count > PageBytes) throw new InvalidOperationException($"the picture '{picture.Name}' takes {record.Count} bytes (at most a page)");
        return [.. record];
    }

    /// <summary>A brush's box widened by the player's box, in engine axes. An axis-aligned brush's comes from its planes
    /// as the main part keeps them (Q14 normals, whole d), so the box test is its plane test exactly; any other brush's
    /// from its corners, a unit out each way, and its planes decide.</summary>
    public static (int X0, int X1, int Y0, int Y1, int Z0, int Z1, bool Axial) Widened(MapBrush brush)
    {
        int lx = int.MinValue, hx = int.MaxValue, ly = int.MinValue, hy = int.MaxValue, lz = int.MinValue, hz = int.MaxValue;
        var axial = true;
        foreach (var plane in brush.Planes)
        {
            var n = Guest(plane.Normal);
            int x = Round(n.X * NormalOne), y = Round(n.Y * NormalOne), z = Round(n.Z * NormalOne), d = Round(plane.Dist);
            if (y == 0 && z == 0 && x == NormalOne) hx = Math.Min(hx, d);
            else if (y == 0 && z == 0 && x == -NormalOne) lx = Math.Max(lx, -d);
            else if (x == 0 && z == 0 && y == NormalOne) hy = Math.Min(hy, d);
            else if (x == 0 && z == 0 && y == -NormalOne) ly = Math.Max(ly, -d);
            else if (x == 0 && y == 0 && z == NormalOne) hz = Math.Min(hz, d);
            else if (x == 0 && y == 0 && z == -NormalOne) lz = Math.Max(lz, -d);
            else axial = false;
        }
        if (!axial || new[] { lx, ly, lz }.Contains(int.MinValue) || new[] { hx, hy, hz }.Contains(int.MaxValue))
        {
            axial = false;
            var points = Enumerable.Range(0, brush.Planes.Count).Select(i => E3dLookCompiler.BrushFace(brush, i))
                .Where(w => w is not null).SelectMany(w => w!).Select(Guest).ToList();
            lx = (int)Math.Floor(points.Min(p => p.X)) - 1; hx = (int)Math.Ceiling(points.Max(p => p.X)) + 1;
            ly = (int)Math.Floor(points.Min(p => p.Y)) - 1; hy = (int)Math.Ceiling(points.Max(p => p.Y)) + 1;
            lz = (int)Math.Floor(points.Min(p => p.Z)) - 1; hz = (int)Math.Ceiling(points.Max(p => p.Z)) + 1;
        }
        return (lx - PlayerHalf, hx + PlayerHalf, ly - PlayerHead, hy + PlayerFeet, lz - PlayerHalf, hz + PlayerHalf, axial);
    }

    /// <summary>A cell's box in engine axes, from its faces' and portals' corners, whole units outward.</summary>
    internal static (int X0, int X1, int Y0, int Y1, int Z0, int Z1) CellBox(LookCells cells, LookCell cell)
    {
        var points = cell.Faces.Concat(cell.DetailFaces).SelectMany(f => cells.Faces[f].Points)
            .Concat(cell.Portals.SelectMany(p => p.Points)).Select(Guest).ToList();
        return ((int)Math.Floor(points.Min(p => p.X)), (int)Math.Ceiling(points.Max(p => p.X)),
                (int)Math.Floor(points.Min(p => p.Y)), (int)Math.Ceiling(points.Max(p => p.Y)),
                (int)Math.Floor(points.Min(p => p.Z)), (int)Math.Ceiling(points.Max(p => p.Z)));
    }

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
