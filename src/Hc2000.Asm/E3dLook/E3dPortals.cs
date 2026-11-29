namespace Hc2000.Asm.E3dLook;

/// <summary>What one portal-drawn view cost: cells entered, faces drawn, pixels written, pixels written twice (none
/// when the cells are right), pixels left unwritten (holes), the deepest portal level.</summary>
public sealed record PortalStats(int Cells, int Faces, int Pixels, int Overdraw, int Holes, int Depth);

/// <summary>
/// The reference for the units' drawing (hc2000-3d-engine, steps 3 and 4): the look drawn through cells and portals,
/// without a depth buffer. From the eye's cell, its faces that look toward the eye, each row clipped to the window;
/// through each portal the eye is behind, the cell beyond inside the window the portal's rows leave (one interval a
/// row). Pixels as <see cref="E3dLookRenderer"/>: a row's centre, a pixel from ceil(left - 1/2) to ceil(right - 1/2).
/// </summary>
public static class E3dPortalRenderer
{
    public const int Width = E3dLookRenderer.Width, Height = E3dLookRenderer.Height, Focal = E3dLookRenderer.Focal, Step = 16;
    private const int MaxDepth = 64;

    private sealed class View
    {
        public required LookWorld World;
        public required LookCells Cells;
        public required V3 Eye, Right, Up, Forward;
        public required double FogStart, FogEnd;
        public readonly byte[] Pixels = new byte[Width * Height];
        public readonly byte[] Writes = new byte[Width * Height];
        public readonly int[] FaceIds = Enumerable.Repeat(-1, Width * Height).ToArray();
        public int CellsEntered, Faces, Depth;

    }

    public static (byte[] Pixels, PortalStats Stats) Render(LookWorld world, LookCells cells, V3 eye, double yawDegrees,
        double pitchDegrees, double fogStart = 512, double fogEnd = 3200)
    {
        var (pixels, _, stats) = RenderWithFaces(world, cells, eye, yawDegrees, pitchDegrees, fogStart, fogEnd);
        return (pixels, stats);
    }

    /// <summary><see cref="Render"/>, and the face drawn at each pixel (its index in <see cref="LookCells.Faces"/>; -1 none).</summary>
    public static (byte[] Pixels, int[] FaceIds, PortalStats Stats) RenderWithFaces(LookWorld world, LookCells cells, V3 eye,
        double yawDegrees, double pitchDegrees, double fogStart = 512, double fogEnd = 3200)
    {
        double yaw = yawDegrees * Math.PI / 180, pitch = pitchDegrees * Math.PI / 180;
        var forward = new V3(Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
        var right = new V3(Math.Sin(yaw), -Math.Cos(yaw), 0);
        var view = new View
        {
            World = world, Cells = cells, Eye = eye, Right = right, Up = right.Cross(forward), Forward = forward,
            FogStart = fogStart, FogEnd = fogEnd,
        };
        var start = cells.CellAt(eye);
        if (start < 0) throw new ArgumentException("The eye is not in a cell.", nameof(eye));
        var lo = new int[Height]; var hi = Enumerable.Repeat(Width, Height).ToArray();
        DrawCell(view, start, lo, hi, 0);
        var written = view.Writes.Count(w => w > 0);
        return (view.Pixels, view.FaceIds, new PortalStats(view.CellsEntered, view.Faces, written, view.Writes.Count(w => w > 1),
            Width * Height - written, view.Depth));
    }

    private static void DrawCell(View view, int index, int[] lo, int[] hi, int depth)
    {
        view.CellsEntered++;
        view.Depth = Math.Max(view.Depth, depth);
        var cell = view.Cells.Cells[index];
        foreach (var f in cell.Faces)
        {
            var face = view.Cells.Faces[f];
            if ((view.Eye - face.Points[0]).Dot(face.Normal) <= 0.01) continue;
            DrawFace(view, face, lo, hi, f);
        }
        if (depth >= MaxDepth) return;
        foreach (var portal in cell.Portals)
        {
            var d = portal.Normal.Dot(view.Eye) - portal.Dist;
            if (d >= 0.01) continue;                     // the eye is beyond it: the opening looks back
            if (d > -1 && Inside(portal, view.Eye))
            {
                // the eye stands in the opening: the cell beyond, in the same window
                DrawCell(view, portal.To, lo, hi, depth + 1);
                continue;
            }
            var rows = Rows(view, portal.Points);
            if (rows is null) continue;
            var nlo = new int[Height]; var nhi = new int[Height];
            var any = false;
            for (var y = 0; y < Height; y++)
            {
                nlo[y] = Math.Max(lo[y], rows.Value.Lo[y]);
                nhi[y] = Math.Min(hi[y], rows.Value.Hi[y]);
                if (nlo[y] < nhi[y]) any = true;
            }
            if (any) DrawCell(view, portal.To, nlo, nhi, depth + 1);
        }
        // its detail last, back to front, over its walls and over what its portals showed (step 7b)
        if (cell.Detail.Count > 0) DrawDetail(view, cell, 0, lo, hi);
    }

    private static void DrawDetail(View view, LookCell cell, int node, int[] lo, int[] hi)
    {
        if (node < 0) return;
        var n = cell.Detail[node];
        var eyeInFront = n.Plane.Distance(view.Eye) > 0;
        DrawDetail(view, cell, eyeInFront ? n.Back : n.Front, lo, hi);
        for (var i = n.First; i < n.First + n.Count; i++)
        {
            var f = cell.DetailFaces[i];
            var face = view.Cells.Faces[f];
            if ((view.Eye - face.Points[0]).Dot(face.Normal) > 0.01) DrawFace(view, face, lo, hi, f);
        }
        DrawDetail(view, cell, eyeInFront ? n.Front : n.Back, lo, hi);
    }

    /// <summary>Whether the point, put on the portal's plane, lies inside its polygon (a little margin out).</summary>
    private static bool Inside(LookPortal portal, V3 p)
    {
        var q = p - portal.Normal * (portal.Normal.Dot(p) - portal.Dist);
        var points = portal.Points;
        var sign = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var edge = points[(i + 1) % points.Count] - points[i];
            var side = edge.Cross(q - points[i]).Dot(portal.Normal);
            var s = side > 0.5 * edge.Length ? 1 : side < -0.5 * edge.Length ? -1 : 0;
            if (s == 0) continue;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }

    /// <summary>A polygon's pixels a row (an empty row has Lo &gt;= Hi), or null when it is all behind the eye.</summary>
    private static (int[] Lo, int[] Hi)? Rows(View view, List<V3> points)
    {
        var cam = points.Select(p => { var d = p - view.Eye; return new V3(d.Dot(view.Right), d.Dot(view.Up), d.Dot(view.Forward)); }).ToList();
        var clipped = E3dLookCompiler.Split(cam, new V3(0, 0, 1), 1).Front;
        if (clipped is null) return null;
        var screen = clipped.Select(p => (X: Width / 2 + p.X / p.Z * Focal, Y: Height / 2 - p.Y / p.Z * Focal)).ToList();
        var lo = new int[Height]; var hi = new int[Height];
        double top = screen.Min(p => p.Y), bottom = screen.Max(p => p.Y);
        int y0 = Math.Max(0, (int)Math.Ceiling(top - 0.5)), y1 = Math.Min(Height, (int)Math.Ceiling(bottom - 0.5));
        for (var y = y0; y < y1; y++)
        {
            var cy = y + 0.5;
            double left = double.MaxValue, right = double.MinValue;
            for (var i = 0; i < screen.Count; i++)
            {
                var (a, b) = (screen[i], screen[(i + 1) % screen.Count]);
                if ((a.Y <= cy && b.Y > cy) || (b.Y <= cy && a.Y > cy))
                {
                    var x = a.X + (cy - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                    left = Math.Min(left, x); right = Math.Max(right, x);
                }
            }
            if (left > right) continue;
            lo[y] = Math.Max(0, (int)Math.Ceiling(left - 0.5));
            hi[y] = Math.Min(Width, (int)Math.Ceiling(right - 0.5));
        }
        return (lo, hi);
    }

    private static void DrawFace(View view, LookFace face, int[] lo, int[] hi, int id)
    {
        var rows = Rows(view, face.Points);
        if (rows is null) return;
        view.Faces++;
        // 1/z, u/z, v/z linear in the screen, exact every Step pixels and linear between (as E3dLookRenderer)
        var (right, up, forward, eye) = (view.Right, view.Up, view.Forward, view.Eye);
        var nc = new V3(face.Normal.Dot(right), face.Normal.Dot(up), face.Normal.Dot(forward));
        var dc = face.Dist - face.Normal.Dot(eye);
        var iz = (A: nc.X / Focal / dc, B: -nc.Y / Focal / dc, C: (nc.Z - (nc.X * (Width / 2.0) - nc.Y * (Height / 2.0)) / Focal) / dc);
        (double A, double B, double C) Gradient(V3 axis, double offset)
        {
            double k = axis.Dot(eye) + offset;
            return (axis.Dot(right) / Focal + k * iz.A, -axis.Dot(up) / Focal + k * iz.B,
                axis.Dot(forward) - (axis.Dot(right) * (Width / 2.0) - axis.Dot(up) * (Height / 2.0)) / Focal + k * iz.C);
        }
        var uz = Gradient(face.AxisU, face.OffsetU);
        var vz = Gradient(face.AxisV, face.OffsetV);
        for (var y = 0; y < Height; y++)
        {
            int x0 = Math.Max(rows.Value.Lo[y], lo[y]), x1 = Math.Min(rows.Value.Hi[y], hi[y]);
            if (x1 <= x0) continue;
            var cy = y + 0.5;
            // the exact points from the face's own span start, as if it were drawn whole, so the window does not move them
            var spanEnd = rows.Value.Hi[y];
            for (var sx = rows.Value.Lo[y] + (x0 - rows.Value.Lo[y]) / Step * Step; sx < x1; sx += Step)
            {
                var ex = Math.Min(sx + Step, spanEnd);
                (double U, double V) Exact(double px)
                {
                    var z = 1 / (iz.A * px + iz.B * cy + iz.C);
                    return ((uz.A * px + uz.B * cy + uz.C) * z, (vz.A * px + vz.B * cy + vz.C) * z);
                }
                var (u0, v0) = Exact(sx + 0.5);
                var (u1, v1) = Exact(ex + 0.5);
                for (var x = Math.Max(sx, x0); x < Math.Min(ex, x1); x++)
                {
                    var at = y * Width + x;
                    var k = (x - sx) / (double)(ex - sx);
                    double u = u0 + (u1 - u0) * k, v = v0 + (v1 - v0) * k;
                    var z = 1 / (iz.A * (x + 0.5) + iz.B * cy + iz.C);
                    view.Pixels[at] = face.Sky
                        ? E3dLookRenderer.SkyTexel(view.World, face, right, up, forward, x + 0.5, cy)
                        : E3dLookRenderer.LitTexel(view.World, face, u, v, z, view.FogStart, view.FogEnd);
                    if (view.Writes[at] < 255) view.Writes[at]++;
                    view.FaceIds[at] = id;
                }
            }
        }
    }
}
