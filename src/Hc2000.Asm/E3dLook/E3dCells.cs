namespace Hc2000.Asm.E3dLook;

/// <summary>A half-space: the points p with Normal . p - Dist &lt;= 0 (behind the plane).</summary>
public readonly record struct HalfSpace(V3 Normal, double Dist)
{
    public double Distance(V3 p) => Normal.Dot(p) - Dist;
    public HalfSpace Flipped => new(-Normal, -Dist);
    public bool SamePlane(HalfSpace other) =>
        Normal.Dot(other.Normal) > 0.9999 && Math.Abs(Dist - other.Dist) < 0.01;
}

/// <summary>An opening between two cells: a convex polygon on a plane, facing out of the cell that holds it (its
/// normal points into <see cref="To"/>).</summary>
public sealed record LookPortal(int To, List<V3> Points, V3 Normal, double Dist);

/// <summary>A convex part of the empty space (a cell): the half-spaces whose intersection it is, the faces on its
/// boundary (indices into <see cref="LookCells.Faces"/>), and its portals to the cells beside it. From inside a cell,
/// or through one of its portals, every point of its boundary is seen once: a renderer needs no depth buffer.</summary>
public sealed class LookCell
{
    public required List<HalfSpace> Planes { get; init; }
    public List<int> Faces { get; } = [];
    public List<LookPortal> Portals { get; } = [];
    /// <summary>The detail faces inside the cell (indices into <see cref="LookCells.Faces"/>, after its boundary's),
    /// cut by its own small BSP so that they can be drawn back to front from any eye (step 7b).</summary>
    public List<int> DetailFaces { get; } = [];
    public List<DetailNode> Detail { get; } = [];
    /// <summary>The corners of the cell (its polytope's vertices), for its bounds and the merge test.</summary>
    public List<V3> Corners { get; init; } = [];

    public bool Contains(V3 p, double slack = 0.01) => Planes.All(h => h.Distance(p) <= slack);
}

/// <summary>A node of a cell's detail BSP: its plane (a detail face's), the detail faces on it (a run of the cell's
/// <see cref="LookCell.DetailFaces"/>), and the nodes in front of it and behind it (-1 none). Back to front from an eye:
/// the far side, the node's faces, the near side.</summary>
public sealed record DetailNode(HalfSpace Plane, int First, int Count, int Front, int Back);

/// <summary>The empty space of a <see cref="LookWorld"/> carved into convex cells joined by portals (any
/// orientation), with the world's faces split onto the cells they bound.</summary>
public sealed class LookCells
{
    public required List<LookCell> Cells { get; init; }
    public required List<LookFace> Faces { get; init; }
    /// <summary>The cell holding the world's start.</summary>
    public required int StartCell { get; init; }
    /// <summary>The world the cells were carved from (its textures, palette and lights).</summary>
    public LookWorld World { get; init; } = null!;
    public required int Leaves { get; init; }

    public int CellAt(V3 p)
    {
        for (var i = 0; i < Cells.Count; i++) if (Cells[i].Contains(p)) return i;
        return -1;
    }
}

/// <summary>
/// The cell-and-portal compiler (hc2000-3d-engine, step 3): Quake's way, simplified. A BSP tree is built with the
/// faces' planes as splitters; each leaf is solid (its centre inside a brush) or empty. The empty leaves the start can
/// reach are the space; each leaf is the box cut by the planes on its path. Two leaves that share a face are joined by
/// a portal (their shared polygon). Each face, split by the tree, goes to the leaf in front of it (a fragment with a
/// solid leaf in front lies between brushes and goes). Then neighbouring leaves are merged while the union stays
/// convex, so the cells are few and large: a room is often one cell.
/// </summary>
public static class E3dCells
{
    private const double Epsilon = 0.01;

    private abstract class Node;
    private sealed class Split(HalfSpace plane, Node front, Node back) : Node
    {
        public HalfSpace Plane { get; } = plane;   // front: Distance > 0
        public Node Front { get; } = front;
        public Node Back { get; } = back;
    }
    private sealed class Leaf(int index) : Node { public int Index { get; } = index; }

    private sealed class LeafInfo
    {
        public required List<HalfSpace> Bounds;   // the leaf is behind every one
        public required List<(HalfSpace Plane, List<V3> Polygon)> Sides;
        public List<V3> Corners = [];
        public bool Solid;
        public bool Reached;
        public int Cell = -1;
    }

    public static LookCells Build(LookWorld world)
    {
        // the box around everything, a little larger
        var all = world.Faces.SelectMany(f => f.Points).ToList();
        var lo = new V3(all.Min(p => p.X) - 64, all.Min(p => p.Y) - 64, all.Min(p => p.Z) - 64);
        var hi = new V3(all.Max(p => p.X) + 64, all.Max(p => p.Y) + 64, all.Max(p => p.Z) + 64);
        List<HalfSpace> box =
        [
            new(new V3(1, 0, 0), hi.X), new(new V3(-1, 0, 0), -lo.X),
            new(new V3(0, 1, 0), hi.Y), new(new V3(0, -1, 0), -lo.Y),
            new(new V3(0, 0, 1), hi.Z), new(new V3(0, 0, -1), -lo.Z),
        ];

        var leaves = new List<LeafInfo>();
        var splitters = world.Faces.Where(f => !f.Detail).Select(f => (Plane: new HalfSpace(f.Normal, f.Dist), Polygon: f.Points)).ToList();
        var root = BuildNode(splitters, box, leaves, world);

        // Reach: from the start through shared sides between empty leaves.
        var startLeaf = LeafAt(root, world.Start);
        if (leaves[startLeaf].Solid) throw new InvalidOperationException("The start is inside a brush.");
        var links = new List<(int A, int B, List<V3> Polygon, HalfSpace Plane)>();
        for (var a = 0; a < leaves.Count; a++)
        {
            if (leaves[a].Solid) continue;
            for (var b = a + 1; b < leaves.Count; b++)
            {
                if (leaves[b].Solid || !BoundsTouch(leaves[a], leaves[b])) continue;
                foreach (var (plane, polygon) in leaves[a].Sides)
                {
                    if (!leaves[b].Bounds.Any(h => h.SamePlane(plane.Flipped))) continue;
                    var shared = Clip(polygon, leaves[b].Bounds.Where(h => !h.SamePlane(plane.Flipped)));
                    if (shared is not null && Area(shared) > 1) links.Add((a, b, shared, plane));
                }
            }
        }
        var queue = new Queue<int>([startLeaf]);
        leaves[startLeaf].Reached = true;
        while (queue.Count > 0)
        {
            var leaf = queue.Dequeue();
            foreach (var link in links)
            {
                var other = link.A == leaf ? link.B : link.B == leaf ? link.A : -1;
                if (other >= 0 && !leaves[other].Reached) { leaves[other].Reached = true; queue.Enqueue(other); }
            }
        }

        // One cell a reached leaf, to start with.
        var cells = new List<LookCell>();
        foreach (var leaf in leaves.Where(l => l.Reached))
        {
            leaf.Cell = cells.Count;
            cells.Add(new LookCell { Planes = [.. leaf.Bounds], Corners = [.. leaf.Corners] });
        }
        foreach (var (a, b, polygon, plane) in links)
        {
            if (leaves[a].Cell < 0 || leaves[b].Cell < 0) continue;
            cells[leaves[a].Cell].Portals.Add(new LookPortal(leaves[b].Cell, polygon, plane.Normal, plane.Dist));
            var back = Enumerable.Reverse(polygon).ToList();
            cells[leaves[b].Cell].Portals.Add(new LookPortal(leaves[a].Cell, back, -plane.Normal, -plane.Dist));
        }

        // The faces, split down the tree to the leaf in front of each piece; a detail face's pieces to the leaves that
        // hold them.
        var faces = new List<LookFace>();
        foreach (var face in world.Faces)
            foreach (var (piece, leaf) in Place(root, face.Points, face.Normal))
            {
                var cell = leaves[leaf].Cell;
                if (cell < 0) continue;                    // between brushes, or outside the space
                (face.Detail ? cells[cell].DetailFaces : cells[cell].Faces).Add(faces.Count);
                faces.Add(Piece(face, piece));
            }

        Merge(cells);
        foreach (var cell in cells.Where(c => c.Planes.Count > 0 && c.DetailFaces.Count > 0)) DetailTree(cell, faces);
        var compact = Compact(cells, faces, out var faceMap);
        var startCell = compact.FindIndex(c => c.Contains(world.Start));
        return new LookCells { Cells = compact, Faces = faceMap, StartCell = startCell, Leaves = leaves.Count(l => l.Reached), World = world };
    }

    // --- The tree ---

    private static Node BuildNode(List<(HalfSpace Plane, List<V3> Polygon)> faces, List<HalfSpace> bounds, List<LeafInfo> leaves,
        LookWorld world)
    {
        if (faces.Count == 0)
        {
            var info = new LeafInfo { Bounds = bounds, Sides = Sides(bounds) };
            info.Corners = info.Sides.SelectMany(s => s.Polygon).ToList();
            if (info.Corners.Count == 0) info.Solid = true;     // an empty region (all cut away)
            else
            {
                var centre = info.Corners.Aggregate(new V3(0, 0, 0), (s, p) => s + p) * (1.0 / info.Corners.Count);
                // inside a brush or on its surface: a leaf of solid made of two touching brushes can have its centre
                // on the face they share (the space's leaves never touch a brush inside)
                info.Solid = world.Brushes.Any(b => !b.Detail && b.Planes.All(q => q.Normal.Dot(centre) - q.Dist <= 0.01));
            }
            leaves.Add(info);
            return new Leaf(leaves.Count - 1);
        }
        var splitter = Choose(faces);
        var front = new List<(HalfSpace, List<V3>)>();
        var back = new List<(HalfSpace, List<V3>)>();
        foreach (var (plane, polygon) in faces)
        {
            if (plane.SamePlane(splitter) || plane.SamePlane(splitter.Flipped)) continue;   // on the node: used
            var (f, b) = E3dLookCompiler.Split(polygon, splitter.Normal, splitter.Dist);
            if (f is not null) front.Add((plane, f));
            if (b is not null) back.Add((plane, b));
        }
        var frontNode = BuildNode(front, [.. bounds, splitter.Flipped], leaves, world);
        var backNode = BuildNode(back, [.. bounds, splitter], leaves, world);
        return new Split(splitter, frontNode, backNode);
    }

    /// <summary>The splitter: an axial plane first, then the fewest pieces cut, then the most even sides.</summary>
    private static HalfSpace Choose(List<(HalfSpace Plane, List<V3> Polygon)> faces)
    {
        HalfSpace best = faces[0].Plane; var bestScore = double.MaxValue;
        var tried = new List<HalfSpace>();
        foreach (var (plane, _) in faces)
        {
            if (tried.Any(t => t.SamePlane(plane) || t.SamePlane(plane.Flipped))) continue;
            tried.Add(plane);
            int front = 0, back = 0, cut = 0;
            foreach (var (other, polygon) in faces)
            {
                if (other.SamePlane(plane) || other.SamePlane(plane.Flipped)) continue;
                bool f = false, b = false;
                foreach (var p in polygon)
                {
                    var d = plane.Distance(p);
                    if (d > Epsilon) f = true; else if (d < -Epsilon) b = true;
                }
                if (f && b) cut++; else if (f) front++; else back++;
            }
            var axial = Math.Abs(plane.Normal.X) > 0.9999 || Math.Abs(plane.Normal.Y) > 0.9999 || Math.Abs(plane.Normal.Z) > 0.9999;
            var score = cut * 8 + Math.Abs(front - back) + (axial ? 0 : 4);
            if (score < bestScore) { bestScore = score; best = plane; }
        }
        return best;
    }

    private static int LeafAt(Node node, V3 p)
    {
        while (node is Split s) node = s.Plane.Distance(p) > 0 ? s.Front : s.Back;
        return ((Leaf)node).Index;
    }

    /// <summary>A face's pieces, each with the leaf in front of it (the tree splits the polygon as it goes down).</summary>
    private static IEnumerable<(List<V3> Piece, int Leaf)> Place(Node node, List<V3> polygon, V3 normal)
    {
        if (node is Leaf leaf)
        {
            yield return (polygon, leaf.Index);
            yield break;
        }
        var s = (Split)node;
        var dists = polygon.Select(s.Plane.Distance).ToArray();
        if (dists.All(d => Math.Abs(d) <= Epsilon))
        {
            // on the node's plane: it bounds the side its face looks into
            foreach (var r in Place(normal.Dot(s.Plane.Normal) > 0 ? s.Front : s.Back, polygon, normal)) yield return r;
            yield break;
        }
        var (front, back) = E3dLookCompiler.Split(polygon, s.Plane.Normal, s.Plane.Dist);
        if (front is not null) foreach (var r in Place(s.Front, front, normal)) yield return r;
        if (back is not null) foreach (var r in Place(s.Back, back, normal)) yield return r;
    }

    // --- Polytopes ---

    /// <summary>The polygons of the convex region behind every half-space: one a plane that bounds it.</summary>
    private static List<(HalfSpace Plane, List<V3> Polygon)> Sides(List<HalfSpace> bounds)
    {
        var sides = new List<(HalfSpace, List<V3>)>();
        for (var i = 0; i < bounds.Count; i++)
        {
            if (sides.Any(s => s.Item1.SamePlane(bounds[i]))) continue;
            var polygon = Clip(Winding(bounds[i]), bounds.Where((h, j) => j != i && !h.SamePlane(bounds[i])));
            if (polygon is not null && Area(polygon) > 0.01) sides.Add((bounds[i], polygon));
        }
        return sides;
    }

    /// <summary>A large square on the plane, its corners in order around the plane's normal.</summary>
    private static List<V3> Winding(HalfSpace h)
    {
        var n = h.Normal;
        var up = Math.Abs(n.Z) > 0.9 ? new V3(1, 0, 0) : new V3(0, 0, 1);
        var a = up.Cross(n).Unit * 65536;
        var b = n.Cross(a).Unit * 65536;
        var o = n * h.Dist;
        return [o - a - b, o + a - b, o + a + b, o - a + b];
    }

    private static List<V3>? Clip(List<V3> polygon, IEnumerable<HalfSpace> halfSpaces)
    {
        List<V3>? w = polygon;
        foreach (var h in halfSpaces)
        {
            w = E3dLookCompiler.Split(w, h.Normal, h.Dist).Back;
            if (w is null) return null;
        }
        return w;
    }

    public static double Area(List<V3> polygon)
    {
        var sum = new V3(0, 0, 0);
        for (var i = 1; i + 1 < polygon.Count; i++) sum = sum + (polygon[i] - polygon[0]).Cross(polygon[i + 1] - polygon[0]);
        return sum.Length / 2;
    }

    private static bool BoundsTouch(LeafInfo a, LeafInfo b)
    {
        if (a.Corners.Count == 0 || b.Corners.Count == 0) return false;
        static (V3 Lo, V3 Hi) Box(List<V3> c) =>
            (new V3(c.Min(p => p.X), c.Min(p => p.Y), c.Min(p => p.Z)), new V3(c.Max(p => p.X), c.Max(p => p.Y), c.Max(p => p.Z)));
        var (al, ah) = Box(a.Corners); var (bl, bh) = Box(b.Corners);
        return al.X <= bh.X + 0.1 && bl.X <= ah.X + 0.1 && al.Y <= bh.Y + 0.1 && bl.Y <= ah.Y + 0.1 && al.Z <= bh.Z + 0.1 && bl.Z <= ah.Z + 0.1;
    }

    private static LookFace Piece(LookFace face, List<V3> points) => new()
    {
        Points = points, Normal = face.Normal, Dist = face.Dist, Texture = face.Texture, AxisU = face.AxisU, AxisV = face.AxisV,
        OffsetU = face.OffsetU, OffsetV = face.OffsetV, Sky = face.Sky,
        LightU0 = face.LightU0, LightV0 = face.LightV0, LightW = face.LightW, LightH = face.LightH, Light = face.Light,
    };

    // --- A cell's detail: its own BSP, so its pieces can be drawn back to front ---

    /// <summary>The cell's detail faces cut into a BSP (a splitter: one of their planes, the fewest pieces cut): its
    /// DetailFaces come out in the tree's order (each node's faces a run) and its Detail nodes with them.</summary>
    private static void DetailTree(LookCell cell, List<LookFace> faces)
    {
        var pieces = cell.DetailFaces.Select(f => faces[f]).ToList();
        cell.DetailFaces.Clear();
        Grow(pieces);

        int Grow(List<LookFace> set)
        {
            if (set.Count == 0) return -1;
            HalfSpace best = new(set[0].Normal, set[0].Dist); var bestCut = int.MaxValue;
            foreach (var f in set)
            {
                var plane = new HalfSpace(f.Normal, f.Dist);
                var cut = set.Count(o => !OnPlane(o, plane) && Straddles(o, plane));
                if (cut < bestCut) { bestCut = cut; best = plane; }
            }
            var on = set.Where(f => OnPlane(f, best)).ToList();
            var front = new List<LookFace>(); var back = new List<LookFace>();
            foreach (var f in set.Where(f => !OnPlane(f, best)))
            {
                var (a, b) = E3dLookCompiler.Split(f.Points, best.Normal, best.Dist);
                if (a is not null) front.Add(Piece(f, a));
                if (b is not null) back.Add(Piece(f, b));
            }
            var index = cell.Detail.Count;
            cell.Detail.Add(null!);
            var first = cell.DetailFaces.Count;
            foreach (var f in on) { cell.DetailFaces.Add(faces.Count); faces.Add(f); }
            var frontNode = Grow(front);
            var backNode = Grow(back);
            cell.Detail[index] = new DetailNode(best, first, on.Count, frontNode, backNode);
            return index;
        }
    }

    private static bool OnPlane(LookFace f, HalfSpace plane) => f.Points.All(p => Math.Abs(plane.Distance(p)) <= Epsilon);

    private static bool Straddles(LookFace f, HalfSpace plane) =>
        f.Points.Any(p => plane.Distance(p) > Epsilon) && f.Points.Any(p => plane.Distance(p) < -Epsilon);

    // --- Merging: two neighbours become one cell while their union is convex ---

    private static void Merge(List<LookCell> cells)
    {
        var alive = Enumerable.Repeat(true, cells.Count).ToArray();
        bool merged;
        do
        {
            merged = false;
            for (var a = 0; a < cells.Count; a++)
            {
                if (!alive[a]) continue;
                foreach (var portal in cells[a].Portals.ToList())
                {
                    var b = portal.To;
                    if (b == a || !alive[b] || !UnionIsConvex(cells[a], cells[b], portal)) continue;
                    Absorb(cells, a, b);
                    alive[b] = false;
                    merged = true;
                    break;
                }
            }
        } while (merged);
        for (var i = 0; i < cells.Count; i++) if (!alive[i]) cells[i].Planes.Clear();
    }

    /// <summary>A and B (convex, sharing the portal's plane) make a convex cell when each one's corners lie behind every
    /// plane of the other but the shared one: then their union is the intersection of those planes.</summary>
    private static bool UnionIsConvex(LookCell a, LookCell b, LookPortal portal)
    {
        var shared = new HalfSpace(portal.Normal, portal.Dist);
        var aPlanes = a.Planes.Where(h => !h.SamePlane(shared)).ToList();
        var bPlanes = b.Planes.Where(h => !h.SamePlane(shared.Flipped)).ToList();
        return b.Corners.All(p => aPlanes.All(h => h.Distance(p) <= 0.05)) &&
               a.Corners.All(p => bPlanes.All(h => h.Distance(p) <= 0.05));
    }

    private static void Absorb(List<LookCell> cells, int a, int b)
    {
        var into = cells[a]; var from = cells[b];
        var shared = from.Portals.First(p => p.To == a);
        var planes = into.Planes.Where(h => !h.SamePlane(new HalfSpace(shared.Normal, shared.Dist).Flipped) &&
                                            !h.SamePlane(new HalfSpace(shared.Normal, shared.Dist))).ToList();
        foreach (var h in from.Planes)
            if (!h.SamePlane(new HalfSpace(shared.Normal, shared.Dist)) && !planes.Any(p => p.SamePlane(h))) planes.Add(h);
        var corners = into.Corners.Concat(from.Corners).ToList();
        var merged = new LookCell { Planes = planes, Corners = corners };
        merged.Faces.AddRange(into.Faces); merged.Faces.AddRange(from.Faces);
        merged.DetailFaces.AddRange(into.DetailFaces); merged.DetailFaces.AddRange(from.DetailFaces);
        foreach (var p in into.Portals) if (p.To != b) merged.Portals.Add(p);
        foreach (var p in from.Portals) if (p.To != a) merged.Portals.Add(p);
        cells[a] = merged;
        cells[b] = new LookCell { Planes = [] };
        // every portal into B now leads into A
        for (var i = 0; i < cells.Count; i++)
            for (var j = 0; j < cells[i].Portals.Count; j++)
                if (cells[i].Portals[j].To == b) cells[i].Portals[j] = cells[i].Portals[j] with { To = a };
    }

    /// <summary>The live cells renumbered from 0, their portals pointed at the new numbers, the faces kept in cell order.</summary>
    private static List<LookCell> Compact(List<LookCell> cells, List<LookFace> faces, out List<LookFace> ordered)
    {
        var map = new int[cells.Count];
        var live = new List<LookCell>();
        for (var i = 0; i < cells.Count; i++)
        {
            map[i] = cells[i].Planes.Count > 0 ? live.Count : -1;
            if (map[i] >= 0) live.Add(cells[i]);
        }
        ordered = [];
        var result = new List<LookCell>();
        foreach (var cell in live)
        {
            var c = new LookCell { Planes = cell.Planes, Corners = cell.Corners };
            foreach (var f in cell.Faces) { c.Faces.Add(ordered.Count); ordered.Add(faces[f]); }
            foreach (var f in cell.DetailFaces) { c.DetailFaces.Add(ordered.Count); ordered.Add(faces[f]); }
            c.Detail.AddRange(cell.Detail);
            foreach (var p in cell.Portals) c.Portals.Add(p with { To = map[p.To] });
            result.Add(c);
        }
        return result;
    }
}
