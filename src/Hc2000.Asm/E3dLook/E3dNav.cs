namespace Hc2000.Asm.E3dLook;

/// <summary>
/// The bots' navigation graph (hc2000-3d-game, spec section 8): points where a player stands, on a 64-unit grid across
/// every floor, joined by the links a player can follow: walk (steps of up to 18 up, any down a step), jump (up to 45
/// higher), drop (off an edge, down only), air lift (from inside a lift to the floors at its top) and rocket jump (the
/// map's rocketjump entity, its takeoff to its ledge). The player is the engine's box (16 across, the eye 48 above the
/// feet, 8 under the head), against the level's brushes as the engine tries them (n.p - d under the box's reach along
/// every plane: inside). Map axes here (z up); the level file keeps engine axes.
/// </summary>
public static class E3dNav
{
    public const int Grid = 64, Reach = 96, Stair = 18, JumpUp = 45, Eye = 48;
    public const int Walk = 0, Jump = 1, Drop = 2, Lift = 3, RocketJump = 4;

    public sealed record Point(int X, int Y, int Z);              // map axes: the eye
    public sealed record Link(int To, int Kind);

    public sealed class Graph
    {
        public List<Point> Points { get; } = [];
        public List<List<Link>> Links { get; } = [];
    }

    /// <summary>A level's space as a player's box meets it (map axes, the eye).</summary>
    public sealed class Space(LookWorld world)
    {
        private readonly List<(MapBrush Brush, (V3 Min, V3 Max) Box)> solids = world.Brushes.Select(b => (b, Box(b))).ToList();

        public bool Fits(V3 eye)
        {
            foreach (var (brush, box) in solids)
            {
                if (eye.X + 16 <= box.Min.X || eye.X - 16 >= box.Max.X || eye.Y + 16 <= box.Min.Y || eye.Y - 16 >= box.Max.Y ||
                    eye.Z + 8 <= box.Min.Z || eye.Z - Eye >= box.Max.Z) continue;
                var inside = true;
                foreach (var p in brush.Planes)
                {
                    var reach = 16 * (Math.Abs(p.Normal.X) + Math.Abs(p.Normal.Y)) + (p.Normal.Z >= 0 ? Eye * p.Normal.Z : -8 * p.Normal.Z);
                    if (p.Normal.Dot(eye) - p.Dist >= reach - 1e-6) { inside = false; break; }
                }
                if (inside) return false;
            }
            return true;
        }

        /// <summary>Standing at x, y from height z down: the eye's height on what is under it (null: nothing within
        /// 'most', or no room at z).</summary>
        public double? Floor(double x, double y, double z, double most)
        {
            if (!Fits(new V3(x, y, z))) return null;
            for (var step = 0.0; step < most; step += 4)
            {
                if (!Fits(new V3(x, y, z - step - 4)))
                {
                    var lo = z - step;
                    for (var k = 1; k <= 4 && Fits(new V3(x, y, lo - 1)); k++) lo -= 1;
                    return lo;
                }
            }
            return null;
        }

        /// <summary>Walking from a to b: steps of 8 along the line; a step blocked is tried a stair higher; then down
        /// onto what is under it. The height it ends at, and the most it fell on one step (null: blocked).</summary>
        public (double End, double Fell)? WalkTo(Point a, Point b)
        {
            var at = new V3(a.X, a.Y, a.Z);
            var d = new V3(b.X - a.X, b.Y - a.Y, 0);
            var n = (int)Math.Ceiling(d.Length / 8);
            double fell = 0;
            for (var i = 1; i <= n; i++)
            {
                var next = new V3(a.X + d.X * i / n, a.Y + d.Y * i / n, at.Z);
                if (!Fits(next))
                {
                    next = next with { Z = at.Z + Stair };
                    if (!Fits(next)) return null;
                }
                var f = Floor(next.X, next.Y, next.Z, 400);
                if (f is null) return null;
                fell = Math.Max(fell, next.Z - f.Value);
                at = next with { Z = f.Value };
            }
            return (at.Z, fell);
        }

        /// <summary>A jump from a to b: up from a to height z, across to b at that height with room all the way, and
        /// down onto b.</summary>
        public bool FliesTo(Point a, Point b, double z)
        {
            for (var h = a.Z; h <= z; h += 4) if (!Fits(new V3(a.X, a.Y, h))) return false;
            var d = new V3(b.X - a.X, b.Y - a.Y, 0);
            var n = (int)Math.Ceiling(d.Length / 8);
            for (var i = 1; i <= n; i++) if (!Fits(new V3(a.X + d.X * i / n, a.Y + d.Y * i / n, z))) return false;
            return Floor(b.X, b.Y, z, 16) is { } f && Math.Abs(f - b.Z) <= 4;
        }
    }

    public static Graph Build(LookWorld world, LookCells cells)
    {
        var space = new Space(world);

        double? Floor(double x, double y, double z, double most) => space.Floor(x, y, z, most);
        (double End, double Fell)? WalkTo(Point a, Point b) => space.WalkTo(a, b);
        var graph = new Graph();
        // the points: every column of the grid across the level's cells, from the top down: each floor in it whose
        // standing player's centre is in a cell (a floor on a ramp may lie in another cell than the space over it)
        var boxes = cells.Cells.Select(c => E3dLevel.CellBox(cells, c)).ToList();     // engine axes: x, y up, z
        double wx0 = boxes.Min(b => b.X0), wx1 = boxes.Max(b => b.X1), wy0 = boxes.Min(b => b.Z0), wy1 = boxes.Max(b => b.Z1);
        double wz0 = boxes.Min(b => b.Y0), wz1 = boxes.Max(b => b.Y1);
        for (var gx = Math.Ceiling((wx0 - 32) / Grid) * Grid + 32; gx < wx1; gx += Grid)
            for (var gy = Math.Ceiling((wy0 - 32) / Grid) * Grid + 32; gy < wy1; gy += Grid)
            {
                var z = wz1 - 8;
                while (z > wz0)
                {
                    var f = Floor(gx, gy, z, z - wz0 + 8);
                    if (f is null) { z -= 4; continue; }
                    var eye = new V3(gx, gy, Math.Round(f.Value));
                    if (cells.CellAt(eye - new V3(0, 0, 20)) >= 0) graph.Points.Add(new Point((int)gx, (int)gy, (int)eye.Z));
                    z = f.Value - Eye - 8;              // the next floor under this one
                }
            }
        // the doorways: a point on the floor at the middle of each portal's lowest edge (a door narrower than the grid
        // would otherwise have none in it)
        foreach (var cell in cells.Cells)
            foreach (var portal in cell.Portals)
            {
                if (Math.Abs(portal.Normal.Z) > 0.7) continue;      // a floor's or a ceiling's opening
                var low = portal.Points.Min(q => q.Z);
                var bottom = portal.Points.Where(q => q.Z <= low + 1).ToList();
                double px = bottom.Average(q => q.X), py = bottom.Average(q => q.Y);
                var f = Floor(px, py, low + Eye + 4, 64);
                if (f is null) continue;
                var eye = new Point((int)Math.Round(px), (int)Math.Round(py), (int)Math.Round(f.Value));
                if (cells.CellAt(new V3(eye.X, eye.Y, eye.Z - 20)) < 0) continue;
                if (graph.Points.Any(q => Math.Abs(q.X - eye.X) + Math.Abs(q.Y - eye.Y) < 24 && Math.Abs(q.Z - eye.Z) < 8)) continue;
                graph.Points.Add(eye);
            }
        // none in a hazard (the gorge's pit): a bot must never mean to go there
        var hazards = world.Game.Volumes.Where(v => v.Kind == "hazard").ToList();
        graph.Points.RemoveAll(p => hazards.Any(h => p.X >= h.Min.X - 16 && p.X <= h.Max.X + 16 && p.Y >= h.Min.Y - 16 &&
            p.Y <= h.Max.Y + 16 && p.Z - 48 <= h.Max.Z && p.Z + 8 >= h.Min.Z));
        foreach (var _ in graph.Points) graph.Links.Add([]);

        for (var i = 0; i < graph.Points.Count; i++)
            for (var j = 0; j < graph.Points.Count; j++)
            {
                if (i == j) continue;
                var (a, b) = (graph.Points[i], graph.Points[j]);
                if (Math.Abs(a.X - b.X) > Reach || Math.Abs(a.Y - b.Y) > Reach) continue;
                var walk = WalkTo(a, b);
                if (walk is { } w && Math.Abs(w.End - b.Z) <= 4)
                    graph.Links[i].Add(new Link(j, w.Fell > Stair ? Drop : Walk));
                else if (b.Z > a.Z && b.Z - a.Z <= JumpUp && space.FliesTo(a, b, b.Z + 4))
                    graph.Links[i].Add(new Link(j, Jump));
            }
        // the air lifts: from a point inside one to the points at its top, beside it
        foreach (var (min, max, kind, _) in world.Game.Volumes.Where(v => v.Kind == "airlift"))
        {
            var inside = graph.Points.Select((p, k) => (p, k)).Where(t => t.p.X >= min.X && t.p.X <= max.X && t.p.Y >= min.Y && t.p.Y <= max.Y &&
                t.p.Z - 20 >= min.Z && t.p.Z - 20 <= max.Z).Select(t => t.k).ToList();
            var top = graph.Points.Select((p, k) => (p, k)).Where(t => t.p.Z >= max.Z - 16 && t.p.Z <= max.Z + 96 &&
                t.p.X >= min.X - 96 && t.p.X <= max.X + 96 && t.p.Y >= min.Y - 96 && t.p.Y <= max.Y + 96).Select(t => t.k).ToList();
            foreach (var i in inside) foreach (var j in top) graph.Links[i].Add(new Link(j, Lift));
        }
        // the rocket jumps: the points nearest the takeoff and the ledge
        foreach (var (from, to) in world.Game.Jumps)
        {
            int Nearest(V3 q) => graph.Points.Select((p, k) => (d: (new V3(p.X, p.Y, p.Z - 24) - q).Length, k)).MinBy(t => t.d).k;
            graph.Links[Nearest(from)].Add(new Link(Nearest(to), RocketJump));
        }
        return graph;
    }

    private static (V3 Min, V3 Max) Box(MapBrush b)
    {
        var points = Enumerable.Range(0, b.Planes.Count).Select(i => E3dLookCompiler.BrushFace(b, i)).Where(w => w is not null).SelectMany(w => w!).ToList();
        return (new V3(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new V3(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
    }
}
