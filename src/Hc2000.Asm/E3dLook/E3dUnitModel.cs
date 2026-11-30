using Hc2000.Machine.Expansion;
using System.Buffers.Binary;

namespace Hc2000.Asm.E3dLook;

/// <summary>What one band cost the model: cells entered, faces drawn, exact points worked out, pixels written.</summary>
public sealed record UnitModelStats(int Cells, int Faces, int ExactPoints, int Pixels, int Cycles = 0);

/// <summary>How a band walks the level's cells (the pixels are the same either way): <see cref="ByPaths"/> enters a cell
/// once for every path of portals that reaches it, with that path's window, one span a row (step 4);
/// <see cref="OncePerCell"/> enters each cell once a band with the union of the windows all its portals give it, any
/// number of spans a row, in an order where every cell comes after the cells whose portals lead into it (step 7a).</summary>
public enum UnitTraversal { ByPaths, OncePerCell }

/// <summary>
/// The units' renderer for W3D v2 in integers (hc2000-3d-engine, step 4; doc spec-units): every operation as the side
/// job does it on a unit's Z80 with its math port (16 x 16 multiplies, 32 / 16 divisions toward zero, arithmetic shifts),
/// so the job's band can be compared with this one byte for byte, and this one with the floating-point reference
/// (<see cref="E3dPortalRenderer"/>). It reads only what a unit reads: the store image and the mail (the eye, yaw, pitch,
/// the eye's cell, the band).
/// <list type="bullet">
/// <item>Camera: Q14 sines (the engine's table); right = (cos, 0, -sin), up and forward with the pitch; a corner
/// p becomes ((p - eye) . axis) &gt;&gt; 12, in quarter units.</item>
/// <item>Clip: the near plane one unit ahead, then a guard band four views wide; a crossing on an edge of the polygon is
/// worked from that edge's two corners in coordinate order, so neighbours get the same point.</item>
/// <item>Project: x and y in 16ths of a pixel, 2560 + 2560 x / z and 1920 - 2560 y / z.</item>
/// <item>Rows: an edge covers row r when its top &lt;= 16 r + 8 &lt; its bottom; its x there is top.x + floor((16 r + 8 -
/// top.y) (bottom.x - top.x) / (bottom.y - top.y)); a row's pixels run from floor((left + 7) / 16) to floor((right + 7)
/// / 16), clipped to the window.</item>
/// <item>Faces looking at the eye (n . eye &gt; d), portals the eye is behind (n . eye &lt; d) into the next cell's
/// window; a portal the eye stands in (within 16 units, inside its opening) passes the window on whole.</item>
/// <item>Texture: exact every 16 pixels from the face's own span start: z (eighths) = (5 2^23 dc &gt;&gt; s) / (N &gt;&gt; s)
/// with N = n_c . (X2, Y2, 320), then u = k + (z A &gt;&gt; 7) with A the axis's (Q12) gradient; linear between, in 8.8.
/// Light: the lightmap bilinear at the exact points, darker with distance (a table by z / 16), a level 0-63 stepped
/// along the segment; the colour is the colormap's (level, texel).</item>
/// </list>
/// </summary>
public sealed class E3dUnitModel
{
    /// <summary>Camera space is in quarter units (Q2); the near plane is one unit (4) in front of the eye; a portal the
    /// eye is within <see cref="InPortal"/> units of, inside its opening, passes the window on whole.</summary>
    public const int Width = 320, Height = 240, Near = 4, InPortal = 2, Guard = 4, Step = 16, MaxDepth = 16;

    /// <summary>The engine's sine table (src-library/shared/e3d/1/e3d.sine.inc): round(16384 sin(2 pi a / 256)).</summary>
    public static readonly short[] Sine = Enumerable.Range(0, 256).Select(a => (short)Math.Round(16384 * Math.Sin(2 * Math.PI * a / 256))).ToArray();

    /// <summary>The distance factor by z / 16 (0-255): 256 (1.0) up to z 512, then darker to 0.4 at z 3200, as the
    /// reference's fog.</summary>
    public static ushort[] FogTable => X2SpanKernel.Fog;

    private readonly byte[] store;
    private readonly int cellCount, colormapPage, firstTexture, cellTable;
    private readonly List<(int Page, int Offset)> pictures = [];

    /// <summary>A thing as the frame's table gives it (hc2000-3d-game, doc plan-things): its picture standing upright and
    /// facing the eye, centred at (X, Y, Z) (engine axes, y up; a texel a unit), drawn at colormap level
    /// <paramref name="Level"/> (0-63), in each of <paramref name="Cells"/> (the cells its box touches).</summary>
    public sealed record Thing(int X, int Y, int Z, int Picture, int Level, int Flags, int[] Cells);

    /// <summary>The weapon in view (hc2000-3d-game): its picture on the screen over everything, its bottom centre at pixel
    /// (<paramref name="X"/>, <paramref name="Y"/>), <paramref name="Scale"/> sixteenths of a pixel a texel (1-64), at
    /// colormap level <paramref name="Level"/>.</summary>
    public sealed record Weapon(int Picture, int X, int Y, int Scale, int Level);

    /// <summary>How <see cref="Band"/> walks the cells.</summary>
    public UnitTraversal Traversal { get; init; } = UnitTraversal.ByPaths;

    public E3dUnitModel(byte[] storeImage)
    {
        store = storeImage;
        if (store[0] != 'L' || store[1] != '2') throw new InvalidDataException("Not a W3D v2 store image.");
        cellCount = U16(0, 2); colormapPage = store[4]; firstTexture = store[5]; cellTable = U16(0, 8);
        // the things' pictures: the directory's bytes 20-23 (how many, their table's page and offset)
        for (var i = 0; i < store[20]; i++) pictures.Add((U8(store[21], U16(0, 22) + 4 * i), U16(store[21], U16(0, 22) + 4 * i + 1)));
    }

    public static E3dUnitModel FromLevel(byte[] image, UnitTraversal traversal = UnitTraversal.ByPaths)
    {
        var h = E3dLevelReader.ReadHeader(image);
        return new E3dUnitModel(image.AsSpan(h.MainBytes, h.StorePages * E3dLevel.PageBytes).ToArray()) { Traversal = traversal };
    }

    private int U16(int page, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(store.AsSpan(page * E3dLevel.PageBytes + offset));
    private short S16(int page, int offset) => BinaryPrimitives.ReadInt16LittleEndian(store.AsSpan(page * E3dLevel.PageBytes + offset));
    private byte U8(int page, int offset) => store[page * E3dLevel.PageBytes + offset];

    // --- one band ---

    private sealed class Frame
    {
        public required int Ex, Ey, Ez, Yaw, Pitch, Row0, Rows;
        public required bool Textured;
        public required int[] Right, Up, Forward;   // Q14
        public required byte[] Pixels;              // the band, rows x 320
        public required int[] FaceIds;              // the face drawn at each pixel (its index in the level), -1 none
        public IReadOnlyList<Thing> Things { get; init; } = [];   // the frame's things; a thing's pixels are -2 - its index
        public int Cells, Faces, Exact, Written, Cycles;
    }

    private readonly record struct Vertex(int X, int Y, int Z, int A, int B);   // camera space, and the edge it lies on

    /// <summary>One band: rows <paramref name="row0"/> to <paramref name="row0"/> + <paramref name="rows"/> - 1 of the
    /// frame, the palette indexes (0 where nothing was drawn), the face drawn at each pixel.</summary>
    public (byte[] Pixels, int[] FaceIds, UnitModelStats Stats) Band(int ex, int ey, int ez, int yaw, int pitch, int cell,
        int row0, int rows, bool textured, IReadOnlyList<Thing>? things = null, Weapon? weapon = null)
    {
        int sy = Sine[yaw & 255], cy = Sine[(yaw + 64) & 255], sp = Sine[pitch & 255], cp = Sine[(pitch + 64) & 255];
        var f = new Frame
        {
            Ex = ex, Ey = ey, Ez = ez, Yaw = yaw & 255, Pitch = pitch, Row0 = row0, Rows = rows, Textured = textured,
            Right = [cy, 0, -sy],
            Up = [-(sy * sp >> 14), cp, -(cy * sp >> 14)],
            Forward = [sy * cp >> 14, sp, cy * cp >> 14],
            Pixels = new byte[rows * Width], FaceIds = Enumerable.Repeat(-1, rows * Width).ToArray(),
            Things = things ?? [],
        };
        if (Traversal == UnitTraversal.OncePerCell) DrawOncePerCell(f, cell);
        else
        {
            var lo = new int[rows]; var hi = Enumerable.Repeat(Width, rows).ToArray();
            DrawCell(f, cell, lo, hi, 0);
        }
        if (weapon is not null) DrawWeapon(f, weapon);
        return (f.Pixels, f.FaceIds, new UnitModelStats(f.Cells, f.Faces, f.Exact, f.Written, f.Cycles));
    }

    /// <summary>The level's face numbering (the reader's): a cell's faces follow the cells before it.</summary>
    /// <summary>The cell's first face's number in the level (the directory's table; a cell's boundary faces, then its
    /// detail faces).</summary>
    private int FirstFace(int cell) => U16(0, U16(0, 14) + 2 * cell);

    private (int Page, int Offset) Block(int cell) => (U8(0, cellTable + 4 * cell), U16(0, cellTable + 4 * cell + 1));

    private void DrawCell(Frame f, int cell, int[] lo, int[] hi, int depth)
    {
        f.Cells++;
        var (page, offset) = Block(cell);
        int corners = U8(page, offset), faces = U8(page, offset + 1), portals = U8(page, offset + 2);
        var world = new (int X, int Y, int Z)[corners];
        var at = offset + 4;
        for (var i = 0; i < corners; i++, at += 6) world[i] = (S16(page, at), S16(page, at + 2), S16(page, at + 4));
        at += 2 * corners;                                        // their numbers in the level (the units' frame cache)
        var cam = new Vertex?[corners];
        Vertex Corner(int i) => cam[i] ??= Transform(f, world[i], i);
        var faceBase = FirstFace(cell);
        for (var k = 0; k < faces; k++)
        {
            int n = U8(page, at + 1);
            var face = new FaceRecord(this, page, at);
            at += E3dLevel.FaceHeaderBytes + n;
            if (Side(f, face.Nx, face.Ny, face.Nz, face.D) <= 0) continue;
            var rows = Rows(f, face.Corners.Select(Corner).ToList());
            if (rows is null) continue;
            f.Faces++;
            DrawFace(f, face, rows.Value, r => [(lo[r], hi[r])], faceBase + k);
        }
        for (var k = 0; k < portals && depth < MaxDepth; k++)
        {
            int to = U8(page, at), n = U8(page, at + 1);
            short nx = S16(page, at + 2), ny = S16(page, at + 4), nz = S16(page, at + 6), d = S16(page, at + 8);
            var polygon = Enumerable.Range(0, n).Select(i => (int)U8(page, at + E3dLevel.PortalHeaderBytes + i)).ToList();
            at += E3dLevel.PortalHeaderBytes + n;
            var side = Side(f, nx, ny, nz, d);
            if (side >= 0) continue;                                   // the eye is beyond it, or in its plane
            if (side > -((long)InPortal << 14) && InOpening(f, nx, ny, nz, polygon.Select(i => world[i]).ToList()))
            {
                DrawCell(f, to, lo, hi, depth + 1);                    // the eye stands in the opening
                continue;
            }
            var rows = Rows(f, polygon.Select(Corner).ToList());
            if (rows is null) continue;
            var nlo = new int[f.Rows]; var nhi = new int[f.Rows]; var any = false;
            for (var r = 0; r < f.Rows; r++)
            {
                nlo[r] = Math.Max(lo[r], rows.Value.Lo[r]); nhi[r] = Math.Min(hi[r], rows.Value.Hi[r]);
                if (nlo[r] < nhi[r]) any = true;
            }
            if (any) DrawCell(f, to, nlo, nhi, depth + 1);
        }
        DrawDetail(f, cell, r => [(lo[r], hi[r])]);
    }

    /// <summary>Step 7b: the cell's detail faces in the window, back to front by its detail BSP (the far side of a
    /// node's plane, its faces, the near side), over its walls and what its portals showed.</summary>
    private void DrawDetail(Frame f, int cell, Func<int, IReadOnlyList<(int Lo, int Hi)>> window)
    {
        // the cell's things (hc2000-3d-game): placed in its detail BSP by their centres' side of each node's plane, so
        // each is drawn in its place among the detail; without detail, after the walls, far to near
        var mine = Enumerable.Range(0, f.Things.Count).Where(i => f.Things[i].Cells.Contains(cell)).ToList();
        var (corner, _, at, faces, portals, page) = Open(f, cell);
        var (_, offset) = Block(cell);
        int nodes = U8(page, offset + 3);
        if (nodes == 0) { DrawThings(f, mine, window); return; }
        for (var k = 0; k < faces; k++) at += E3dLevel.FaceHeaderBytes + U8(page, at + 1);
        for (var k = 0; k < portals; k++) at += E3dLevel.PortalHeaderBytes + U8(page, at + 1);
        var nodeAt = at;
        at += 12 * nodes;
        var records = new List<int>();
        var count = 0;
        for (var k = 0; k < nodes; k++) count = Math.Max(count, U8(page, nodeAt + 12 * k + 10) + U8(page, nodeAt + 12 * k + 11));
        for (var k = 0; k < count; k++) { records.Add(at); at += E3dLevel.FaceHeaderBytes + U8(page, at + 1); }
        var faceBase = FirstFace(cell) + faces;
        void Node(int node, List<int> things)
        {
            if (node == 0xFF) { DrawThings(f, things, window); return; }
            var n = nodeAt + 12 * node;
            short nx = S16(page, n), ny = S16(page, n + 2), nz = S16(page, n + 4), nd = S16(page, n + 6);
            var front = Side(f, nx, ny, nz, nd) > 0;
            // a thing in front of the plane goes with the front child (n + 8), any other with the back child (n + 9)
            var inFront = things.Where(i => PointSide(f.Things[i], nx, ny, nz, nd) > 0).ToList();
            var behind = things.Where(i => PointSide(f.Things[i], nx, ny, nz, nd) <= 0).ToList();
            Node(front ? U8(page, n + 9) : U8(page, n + 8), front ? behind : inFront);
            for (int k = U8(page, n + 10), end = k + U8(page, n + 11); k < end; k++)
            {
                var face = new FaceRecord(this, page, records[k]);
                if (Side(f, face.Nx, face.Ny, face.Nz, face.D) <= 0) continue;
                var rows = Rows(f, face.Corners.Select(corner).ToList());
                if (rows is null) continue;
                f.Faces++;
                DrawFace(f, face, rows.Value, window, faceBase + k);
            }
            Node(front ? U8(page, n + 8) : U8(page, n + 9), front ? inFront : behind);
        }
        Node(0, mine);
    }

    /// <summary>n . p - (d &lt;&lt; 14) for a thing's centre (Q14).</summary>
    private static long PointSide(Thing t, int nx, int ny, int nz, int d) =>
        (long)nx * t.X + (long)ny * t.Y + (long)nz * t.Z - ((long)d << 14);

    /// <summary>Things far to near (by their depth, then their order in the frame's table), each in the window.</summary>
    private void DrawThings(Frame f, List<int> things, Func<int, IReadOnlyList<(int Lo, int Hi)>> window)
    {
        var placed = things.Select(i => (Index: i, Cam: Transform(f, (f.Things[i].X, f.Things[i].Y, f.Things[i].Z), -1)))
            .Where(t => t.Cam.Z > ThingNear).OrderByDescending(t => t.Cam.Z).ThenBy(t => t.Index).ToList();
        foreach (var (i, cam) in placed) DrawThing(f, i, cam, window);
    }

    /// <summary>The weapon in view: its picture's runs over the whole row, its box in 16ths of a pixel w s wide and h s
    /// high from its bottom centre; a row r its texel row (16 r + 8 - top) / s, a run's pixels from left + u0 s to
    /// left + u1 s, rounded as faces' rows are.</summary>
    private void DrawWeapon(Frame f, Weapon weapon)
    {
        if (weapon.Picture >= pictures.Count || weapon.Scale is < 1 or > 64) return;
        var (page, offset) = pictures[weapon.Picture];
        int w = U8(page, offset), h = U8(page, offset + 1), s = weapon.Scale;
        int width = w * s, height = h * s, left = 16 * weapon.X - width / 2, top = 16 * weapon.Y - height;
        for (var r = 0; r < f.Rows; r++)
        {
            var c = 16 * (f.Row0 + r) + 8 - top;
            if (c < 0 || c >= height) continue;
            var row = offset + U16(page, offset + 2 + 2 * (c / s));
            for (var k = 0; k < U8(page, row); k++)
            {
                int u0 = U8(page, row + 1 + 3 * k), u1 = U8(page, row + 2 + 3 * k), colour = U8(page, row + 3 + 3 * k);
                int lo = Math.Clamp(FloorDiv(left + u0 * s + 7, 16), 0, Width), hi = Math.Clamp(FloorDiv(left + u1 * s + 7, 16), 0, Width);
                var shade = U8(colormapPage, weapon.Level * 256 + colour);
                for (var x = lo; x < hi; x++) { f.Pixels[r * Width + x] = shade; f.FaceIds[r * Width + x] = -1000; }
            }
        }
    }

    /// <summary>A thing nearer than 16 units (64 in camera space) is not drawn: no player comes that close to the eye (their
    /// boxes keep them 32 apart), and so a unit's arithmetic stays in 16 bits. Nor is one whose centre is more than 512
    /// pixels off the screen's centre (8192 16ths), or that would be more than 1,024 pixels wide or high.</summary>
    public const int ThingNear = 64, ThingOff = 8192, ThingMost = 16384;

    /// <summary>A thing: its picture at its depth, its rows' runs as flat spans in the window (the span engine's FLAT),
    /// each run's colour the colormap's at the thing's level. The picture's box in 16ths of a pixel: its centre where
    /// faces' corners are put (x 2560 + 2560 X / Z, y 1920 - 2560 Y / Z), 2560 (4 w) / Z wide and 2560 (4 h) / Z high;
    /// a row r its texel row ((16 r + 8 - top) h) / height, a run's pixels from left + u0 width / w to left + u1 width / w,
    /// both rounded as faces' rows are.</summary>
    private void DrawThing(Frame f, int index, Vertex cam, Func<int, IReadOnlyList<(int Lo, int Hi)>> window)
    {
        var thing = f.Things[index];
        if (thing.Picture >= pictures.Count) return;
        var (page, offset) = pictures[thing.Picture];
        int w = U8(page, offset), h = U8(page, offset + 1);
        long qx = (long)cam.X * 2560 / cam.Z, qy = (long)cam.Y * 2560 / cam.Z;
        if (Math.Abs(qx) > ThingOff || Math.Abs(qy) > ThingOff) return;
        int sx = 2560 + (int)qx, sy = 1920 - (int)qy;
        int width = (int)(4L * w * 2560 / cam.Z), height = (int)(4L * h * 2560 / cam.Z);
        if (width <= 0 || height <= 0 || width > ThingMost || height > ThingMost) return;
        int left = sx - width / 2, top = sy - height / 2;
        for (var r = 0; r < f.Rows; r++)
        {
            var c = 16 * (f.Row0 + r) + 8 - top;
            if (c < 0 || c >= height) continue;
            var v = (int)((long)c * h / height);
            var row = offset + U16(page, offset + 2 + 2 * v);
            for (var k = 0; k < U8(page, row); k++)
            {
                int u0 = U8(page, row + 1 + 3 * k), u1 = U8(page, row + 2 + 3 * k), colour = U8(page, row + 3 + 3 * k);
                int lo = Math.Clamp(FloorDiv(left + (long)u0 * width / w + 7, 16), 0, Width);
                int hi = Math.Clamp(FloorDiv(left + (long)u1 * width / w + 7, 16), 0, Width);
                if (lo >= hi) continue;
                // the flags: ramp 1's texels in the ramp of bits 0-3 (a player's colour); a shimmer draws only the
                // columns whose x & 3 is bits 5-6
                if ((thing.Flags & 0x0F) != 0 && colour >> 4 == 1) colour = (thing.Flags & 0x0F) << 4 | colour & 0x0F;
                var shade = U8(colormapPage, thing.Level * 256 + colour);
                foreach (var (wlo, whi) in window(r))
                    for (int x = Math.Max(lo, wlo), end = Math.Min(hi, whi); x < end; x++)
                    {
                        if ((thing.Flags & 0x80) != 0 && (x & 3) != (thing.Flags >> 5 & 3)) continue;
                        f.Pixels[r * Width + x] = shade;
                        f.FaceIds[r * Width + x] = -2 - index;
                    }
            }
        }
    }

    /// <summary>A portal as one band sees it: the cell beyond, whether the eye stands in its opening (the window goes
    /// through whole), else its pixels a row.</summary>
    private readonly record struct Link(int To, bool Stand, int[]? Lo, int[]? Hi);

    /// <summary>Step 7a: each cell entered once. First the cells the band can reach through portals the eye looks
    /// through, ordered so each comes after those that lead into it (a depth-first walk's finishing order, reversed);
    /// then each in turn draws its faces in the union of the windows it was given and gives its portals' windows on.
    /// A window that reaches a cell already drawn (a cycle of portals, which a BSP's cells do not have) is drawn on a
    /// further pass.</summary>
    private void DrawOncePerCell(Frame f, int eyeCell)
    {
        var links = new Dictionary<int, List<Link>>();
        var order = new List<int>();
        var state = new Dictionary<int, bool>();               // false: on the walk's path, true: finished
        void Walk(int cell)
        {
            state[cell] = false;
            var list = Links(f, cell);
            links[cell] = list;
            foreach (var link in list)
            {
                if (state.TryGetValue(link.To, out var done)) { if (!done) f.Cycles++; continue; }
                Walk(link.To);
            }
            state[cell] = true;
            order.Add(cell);
        }
        Walk(eyeCell);
        order.Reverse();
        var windows = new Dictionary<int, List<(int Lo, int Hi)>[]>
        {
            [eyeCell] = Enumerable.Range(0, f.Rows).Select(_ => new List<(int, int)> { (0, Width) }).ToArray(),
        };
        var drawn = new List<(int Cell, List<(int Lo, int Hi)>[] Window)>();
        while (windows.Count > 0)
            foreach (var cell in order)
            {
                if (!windows.Remove(cell, out var window)) continue;
                f.Cells++;
                drawn.Add((cell, window));
                DrawFaces(f, cell, r => window[r]);
                foreach (var link in links[cell])
                {
                    if (!windows.TryGetValue(link.To, out var into))
                        windows[link.To] = into = Enumerable.Range(0, f.Rows).Select(_ => new List<(int, int)>()).ToArray();
                    for (var r = 0; r < f.Rows; r++)
                        foreach (var (lo, hi) in window[r])
                        {
                            int a = link.Stand ? lo : Math.Max(lo, link.Lo![r]), b = link.Stand ? hi : Math.Min(hi, link.Hi![r]);
                            if (a < b) into[r].Add((a, b));
                        }
                    if (into.All(row => row.Count == 0)) windows.Remove(link.To);
                }
            }
        // the detail last: the cells far from the eye first (a cell's detail is in front of every cell beyond it)
        for (var i = drawn.Count - 1; i >= 0; i--) DrawDetail(f, drawn[i].Cell, r => drawn[i].Window[r]);
    }

    /// <summary>A cell's corners in camera space, as the units' frame cache keeps them.</summary>
    private (Func<int, Vertex> Corner, (int X, int Y, int Z)[] World, int At, int Faces, int Portals, int Page) Open(Frame f, int cell)
    {
        var (page, offset) = Block(cell);
        int corners = U8(page, offset), faces = U8(page, offset + 1), portals = U8(page, offset + 2);
        var world = new (int X, int Y, int Z)[corners];
        var at = offset + 4;
        for (var i = 0; i < corners; i++, at += 6) world[i] = (S16(page, at), S16(page, at + 2), S16(page, at + 4));
        at += 2 * corners;
        var cam = new Vertex?[corners];
        return (i => cam[i] ??= Transform(f, world[i], i), world, at, faces, portals, page);
    }

    private void DrawFaces(Frame f, int cell, Func<int, IReadOnlyList<(int Lo, int Hi)>> window)
    {
        var (corner, _, at, faces, _, page) = Open(f, cell);
        var faceBase = FirstFace(cell);
        for (var k = 0; k < faces; k++)
        {
            int n = U8(page, at + 1);
            var face = new FaceRecord(this, page, at);
            at += E3dLevel.FaceHeaderBytes + n;
            if (Side(f, face.Nx, face.Ny, face.Nz, face.D) <= 0) continue;
            var rows = Rows(f, face.Corners.Select(corner).ToList());
            if (rows is null) continue;
            f.Faces++;
            DrawFace(f, face, rows.Value, window, faceBase + k);
        }
    }

    /// <summary>The portals of a cell the eye looks through, as this band sees them.</summary>
    private List<Link> Links(Frame f, int cell)
    {
        var (corner, world, at, faces, portals, page) = Open(f, cell);
        for (var k = 0; k < faces; k++) at += E3dLevel.FaceHeaderBytes + U8(page, at + 1);
        var links = new List<Link>();
        for (var k = 0; k < portals; k++)
        {
            int to = U8(page, at), n = U8(page, at + 1);
            short nx = S16(page, at + 2), ny = S16(page, at + 4), nz = S16(page, at + 6), d = S16(page, at + 8);
            var polygon = Enumerable.Range(0, n).Select(i => (int)U8(page, at + E3dLevel.PortalHeaderBytes + i)).ToList();
            at += E3dLevel.PortalHeaderBytes + n;
            var side = Side(f, nx, ny, nz, d);
            if (side >= 0) continue;
            if (side > -((long)InPortal << 14) && InOpening(f, nx, ny, nz, polygon.Select(i => world[i]).ToList()))
            {
                links.Add(new Link(to, true, null, null));
                continue;
            }
            var rows = Rows(f, polygon.Select(corner).ToList());
            if (rows is null || !Enumerable.Range(0, f.Rows).Any(r => rows.Value.Lo[r] < rows.Value.Hi[r])) continue;
            links.Add(new Link(to, false, rows.Value.Lo, rows.Value.Hi));
        }
        return links;
    }

    /// <summary>n . eye - (d &lt;&lt; 14): positive when the eye is in front of the plane (Q14 units).</summary>
    private static long Side(Frame f, int nx, int ny, int nz, int d) =>
        (long)nx * f.Ex + (long)ny * f.Ey + (long)nz * f.Ez - ((long)d << 14);

    /// <summary>Whether the eye, seen along the plane's largest normal axis, is inside the polygon.</summary>
    private static bool InOpening(Frame f, int nx, int ny, int nz, List<(int X, int Y, int Z)> points)
    {
        int ax = Math.Abs(nx), ay = Math.Abs(ny), az = Math.Abs(nz);
        (int U, int V) Flat((int X, int Y, int Z) p) => ax >= ay && ax >= az ? (p.Y, p.Z) : ay >= az ? (p.X, p.Z) : (p.X, p.Y);
        var e = Flat((f.Ex, f.Ey, f.Ez));
        var sign = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var a = Flat(points[i]); var b = Flat(points[(i + 1) % points.Count]);
            var cross = (long)(b.U - a.U) * (e.V - a.V) - (long)(b.V - a.V) * (e.U - a.U);
            var s = Math.Sign(cross);
            if (s == 0) continue;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }

    private static Vertex Transform(Frame f, (int X, int Y, int Z) p, int index)
    {
        int dx = p.X - f.Ex, dy = p.Y - f.Ey, dz = p.Z - f.Ez;
        int Dot(int[] axis) => (int)(((long)dx * axis[0] + (long)dy * axis[1] + (long)dz * axis[2]) >> 12);
        return new Vertex(Dot(f.Right), Dot(f.Up), Dot(f.Forward), index, index);
    }

    // --- clip, project, rows ---

    /// <summary>A vertex's distance from a clip plane (inside &gt;= 0), 32 bits: 4 z + x reaches past 16.</summary>
    private static long Distance(Vertex v, int plane) => plane switch
    {
        0 => v.Z - Near,
        1 => v.X + Guard * (long)v.Z,
        2 => Guard * (long)v.Z - v.X,
        3 => Guard * (long)v.Z - v.Y,
        _ => v.Y + Guard * (long)v.Z,
    };

    private static List<Vertex> Clip(List<Vertex> polygon, List<Vertex> corners, Func<int, Vertex> corner)
    {
        var w = polygon;
        for (var plane = 0; plane < 5 && w.Count > 0; plane++)
        {
            if (w.All(v => Distance(v, plane) >= 0)) continue;
            var next = new List<Vertex>();
            for (var i = 0; i < w.Count; i++)
            {
                var p = w[i]; var q = w[(i + 1) % w.Count];
                long dp = Distance(p, plane), dq = Distance(q, plane);
                if (dp >= 0) next.Add(p);
                if ((dp >= 0) != (dq >= 0)) next.Add(Crossing(p, q, plane, corner));
            }
            w = next.Count >= 3 ? next : [];
        }
        return w;
    }

    /// <summary>Where the edge p-q crosses the plane: from the edge's two corners when p and q lie on one edge of the
    /// polygon, else from p and q; the two in coordinate order (x, then y, then z), so the polygons on both sides of an
    /// edge, in this cell or the next, get the same point.</summary>
    private static Vertex Crossing(Vertex p, Vertex q, int plane, Func<int, Vertex> corner)
    {
        Vertex a, b;
        var ids = new[] { p.A, p.B, q.A, q.B }.Distinct().ToArray();
        if (ids.All(i => i != 255) && ids.Length == 2)
        {
            (a, b) = (corner(ids[0]), corner(ids[1]));
            if (!Before(a, b)) (a, b) = (b, a);
        }
        else
        {
            (a, b) = Before(p, q) ? (p, q) : (q, p);
        }
        // the two distances halved together until their difference fits 15 bits (the unit divides 32 by 16)
        long da = Distance(a, plane), db = Distance(b, plane);
        while (Math.Abs(da - db) >= 32768) { da >>= 1; db >>= 1; }
        var den = da - db;
        int Along(int ca, int cb) => ca + (int)((cb - ca) * da / den);
        var origin = ids.All(i => i != 255) && ids.Length == 2 ? (Math.Min(ids[0], ids[1]), Math.Max(ids[0], ids[1])) : (255, 255);
        return new Vertex(Along(a.X, b.X), Along(a.Y, b.Y), Along(a.Z, b.Z), origin.Item1, origin.Item2);
    }

    private static bool Before(Vertex p, Vertex q) => p.X != q.X ? p.X < q.X : p.Y != q.Y ? p.Y < q.Y : p.Z < q.Z;

    private static int FloorDiv(long a, long b) => (int)(a >= 0 ? a / b : -((-a + b - 1) / b));

    /// <summary>The polygon's pixels a band row (Lo &gt;= Hi: none), and its projected corners; null when nothing is in
    /// front of the eye.</summary>
    private (int[] Lo, int[] Hi, List<(int X, int Y)> Screen)? Rows(Frame f, List<Vertex> polygon)
    {
        var clipped = Clip(polygon, polygon, i => polygon.First(v => v.A == i && v.B == i));
        if (clipped.Count < 3) return null;
        var screen = clipped.Select(v => (X: 2560 + (int)((long)v.X * 2560 / v.Z), Y: 1920 - (int)((long)v.Y * 2560 / v.Z))).ToList();
        var min = Enumerable.Repeat(int.MaxValue, f.Rows).ToArray();
        var max = Enumerable.Repeat(int.MinValue, f.Rows).ToArray();
        for (var i = 0; i < screen.Count; i++)
        {
            var (p, q) = (screen[i], screen[(i + 1) % screen.Count]);
            if (p.Y == q.Y) continue;
            var (top, bottom) = p.Y < q.Y ? (p, q) : (q, p);
            int first = Math.Max(f.Row0, FloorDiv(top.Y - 8 + 15, 16)), end = Math.Min(f.Row0 + f.Rows, FloorDiv(bottom.Y - 8 + 15, 16));
            for (var r = first; r < end; r++)
            {
                var x = top.X + FloorDiv((long)(16 * r + 8 - top.Y) * (bottom.X - top.X), bottom.Y - top.Y);
                min[r - f.Row0] = Math.Min(min[r - f.Row0], x); max[r - f.Row0] = Math.Max(max[r - f.Row0], x);
            }
        }
        var lo = new int[f.Rows]; var hi = new int[f.Rows];
        for (var r = 0; r < f.Rows; r++)
        {
            if (min[r] > max[r]) continue;
            lo[r] = Math.Clamp(FloorDiv(min[r] + 7, 16), 0, Width);
            hi[r] = Math.Clamp(FloorDiv(max[r] + 7, 16), 0, Width);
        }
        return (lo, hi, screen);
    }

    // --- faces ---

    private sealed class FaceRecord
    {
        public readonly int Flags, Texture, Flat, LightPage, LightOffset, LightW, LightH, LightU0, LightV0;
        public readonly short Nx, Ny, Nz, D, Ux, Uy, Uz, Uoff, Vx, Vy, Vz, Voff;
        public readonly List<int> Corners;

        public FaceRecord(E3dUnitModel m, int page, int at)
        {
            Flags = m.U8(page, at); var n = m.U8(page, at + 1);
            Nx = m.S16(page, at + 2); Ny = m.S16(page, at + 4); Nz = m.S16(page, at + 6); D = m.S16(page, at + 8);
            Texture = m.U8(page, at + 10); Flat = m.U8(page, at + 11);
            Ux = m.S16(page, at + 12); Uy = m.S16(page, at + 14); Uz = m.S16(page, at + 16); Uoff = m.S16(page, at + 18);
            Vx = m.S16(page, at + 20); Vy = m.S16(page, at + 22); Vz = m.S16(page, at + 24); Voff = m.S16(page, at + 26);
            LightPage = m.U8(page, at + 28); LightOffset = m.U16(page, at + 29); LightW = m.U8(page, at + 31); LightH = m.U8(page, at + 32);
            LightU0 = m.S16(page, at + 34); LightV0 = m.S16(page, at + 36);
            Corners = Enumerable.Range(0, n).Select(i => (int)m.U8(page, at + E3dLevel.FaceHeaderBytes + i)).ToList();
        }
        public bool Sky => (Flags & 1) != 0;
    }

    /// <summary>The per-face constants of the texture's gradients.</summary>
    private sealed class Gradients
    {
        public int Ncx, Ncy, Ncz, Shift, Dc;
        public long Cz;
        public int Aux, Auy, Auz, Avx, Avy, Avz;   // the axes' gradient coefficients (Q19 a doubled pixel), 128 acz
        public long Ku, Kv;                        // the texture at the eye's foot (8.8, unwrapped)
    }

    private void DrawFace(Frame f, FaceRecord face, (int[] Lo, int[] Hi, List<(int X, int Y)> Screen) rows,
        Func<int, IReadOnlyList<(int Lo, int Hi)>> window, int id)
    {
        Gradients? g = f.Textured && !face.Sky ? Setup(f, face, rows.Screen) : null;
        for (var r = 0; r < f.Rows; r++)
        foreach (var (lo, hi) in window(r))
        {
            int x0 = Math.Max(rows.Lo[r], lo), x1 = Math.Min(rows.Hi[r], hi);
            if (x0 >= x1) continue;
            var row = r * Width;
            if (!f.Textured)
            {
                for (var x = x0; x < x1; x++) Put(f, row + x, (byte)face.Flat, id);
                continue;
            }
            if (face.Sky)
                X2SpanKernel.Sky(f.Pixels.AsSpan(row, Width), store, firstTexture + face.Texture, f.Row0 + r, f.Yaw, f.Pitch, x0, x1);
            else
                f.Exact += X2SpanKernel.Textured(f.Pixels.AsSpan(row, Width), store, Kernel(g!, face), f.Row0 + r,
                    rows.Lo[r], rows.Hi[r], x0, x1);
            for (var x = x0; x < x1; x++) Mark(f, row + x, id);
        }
    }

    /// <summary>A face's set-up as the X2's span engine takes it.</summary>
    private X2SpanKernel.Face Kernel(Gradients g, FaceRecord face) => new()
    {
        Ncx = g.Ncx, Ncy = g.Ncy, Ncz = g.Ncz, Shift = g.Shift, Cz = g.Cz,
        Aux = g.Aux, Auy = g.Auy, Auz = g.Auz, Avx = g.Avx, Avy = g.Avy, Avz = g.Avz, Ku = g.Ku, Kv = g.Kv,
        TexturePage = firstTexture + face.Texture, ColormapPage = colormapPage,
        LightPage = face.LightPage, LightOffset = face.LightOffset, LightW = face.LightW, LightH = face.LightH,
        LightU0 = face.LightU0, LightV0 = face.LightV0,
    };

    private void Mark(Frame f, int at, int id)
    {
        if (f.FaceIds[at] < 0) f.Written++;
        f.FaceIds[at] = id;
    }

    private void Put(Frame f, int at, byte colour, int id)
    {
        if (f.FaceIds[at] < 0) f.Written++;
        f.Pixels[at] = colour; f.FaceIds[at] = id;
    }

    private byte Texel(int texture, int u, int v) =>
        U8(firstTexture + texture, v * E3dLevel.TextureRow + u);

    private static int Rotate(Frame f, int[] axis, int x, int y, int z) => (int)(((long)x * axis[0] + (long)y * axis[1] + (long)z * axis[2]) >> 14);

    private static Gradients Setup(Frame f, FaceRecord face, List<(int X, int Y)> screen)
    {
        var g = new Gradients
        {
            Ncx = Rotate(f, f.Right, face.Nx, face.Ny, face.Nz), Ncy = Rotate(f, f.Up, face.Nx, face.Ny, face.Nz),
            Ncz = Rotate(f, f.Forward, face.Nx, face.Ny, face.Nz),
        };
        g.Dc = face.D - (int)(((long)face.Nx * f.Ex + (long)face.Ny * f.Ey + (long)face.Nz * f.Ez) >> 14);
        // the shift that keeps N within 15 bits over the face (its projected corners, in doubled pixels)
        long most = 1;
        foreach (var (x, y) in screen)
        {
            int x2 = (x >> 3) - 320, y2 = 240 - (y >> 3);
            most = Math.Max(most, Math.Abs((long)g.Ncx * x2 + (long)g.Ncy * y2 + 320L * g.Ncz));
        }
        var shift = 0;
        while ((most >> shift) >= 1 << 14) shift++;
        g.Shift = shift;
        long c = (long)g.Dc * 5;
        g.Cz = shift <= 23 ? c << (23 - shift) : c >> (shift - 23);
        int acx = Rotate(f, f.Right, face.Ux, face.Uy, face.Uz), acy = Rotate(f, f.Up, face.Ux, face.Uy, face.Uz), acz = Rotate(f, f.Forward, face.Ux, face.Uy, face.Uz);
        g.Aux = acx * 2 / 5; g.Auy = acy * 2 / 5; g.Auz = acz * 128;
        acx = Rotate(f, f.Right, face.Vx, face.Vy, face.Vz); acy = Rotate(f, f.Up, face.Vx, face.Vy, face.Vz); acz = Rotate(f, f.Forward, face.Vx, face.Vy, face.Vz);
        g.Avx = acx * 2 / 5; g.Avy = acy * 2 / 5; g.Avz = acz * 128;
        g.Ku = (((long)face.Ux * f.Ex + (long)face.Uy * f.Ey + (long)face.Uz * f.Ez) >> 4) + face.Uoff * 256L;
        g.Kv = (((long)face.Vx * f.Ex + (long)face.Vy * f.Ey + (long)face.Vz * f.Ez) >> 4) + face.Voff * 256L;
        return g;
    }
}
