namespace Hc2000.Asm.E3dLook;

/// <summary>A face the eye can see: its polygon (on the boundary between a brush and the empty space), its plane, its
/// texture and how it is laid on, its lightmap (one sample every 16 texels, Quake's), whether it is sky.</summary>
public sealed class LookFace
{
    public required List<V3> Points { get; init; }
    public required V3 Normal { get; init; }
    public required double Dist { get; init; }
    public required int Texture { get; init; }
    public required V3 AxisU { get; init; }   // u = p . AxisU + OffsetU (scale folded in)
    public required V3 AxisV { get; init; }
    public required double OffsetU { get; init; }
    public required double OffsetV { get; init; }
    public bool Sky { get; init; }
    /// <summary>From a detail brush: drawn inside the cell that holds it, over the cell's walls.</summary>
    public bool Detail { get; init; }
    public int LightU0 { get; set; }          // the lightmap's first sample, in 16-texel steps
    public int LightV0 { get; set; }
    public int LightW { get; set; }
    public int LightH { get; set; }
    public byte[] Light { get; set; } = [];
}

/// <summary>A picture for a thing (hc2000-3d-game: players, projectiles, pickups drawn by the units): its texels as
/// palette indexes, -1 where it is see-through.</summary>
public sealed record LookPicture(string Name, int Width, int Height, int[] Pixels);

/// <summary>A compiled look world: faces, 64 x 64 textures as palette indexes, the palette (16 ramps of 16 shades from
/// dark to bright), the lights, the brushes (for traces).</summary>
public sealed class LookWorld
{
    public required List<LookFace> Faces { get; init; }
    public required List<string> TextureNames { get; init; }
    public required List<byte[]> Textures { get; init; }
    public required uint[] Palette { get; init; }
    public required List<(V3 Origin, double Value)> Lights { get; init; }
    public required List<MapBrush> Brushes { get; init; }
    public V3 Start { get; init; }
    /// <summary>The things' pictures (worldspawn's "pictures"), their colours in the palette.</summary>
    public List<LookPicture> Pictures { get; init; } = [];
    /// <summary>The least light anywhere (worldspawn's "light", Quake's minlight).</summary>
    public double MinimumLight { get; init; } = 8;
    /// <summary>A game's entities (the arena maps'): spawn points, pickups, volumes, rocket jumps.</summary>
    public LookGame Game { get; init; } = new([], [], [], []);
    public int LightSamples => Faces.Sum(f => f.Light.Length);
}

/// <summary>A game's entities in a map (map axes): <c>spawn</c> (origin: the player's centre; angle: degrees from east,
/// counter-clockwise), <c>pickup</c> (origin: its centre; item), <c>airlift</c> and <c>hazard</c> volumes (a brush each,
/// its box; an airlift's speed), <c>rocketjump</c> (origin: the takeoff; to: the ledge).</summary>
public sealed record LookGame(List<(V3 Origin, double Angle)> Spawns, List<(V3 Origin, string Item)> Pickups,
    List<(V3 Min, V3 Max, string Kind, int Value)> Volumes, List<(V3 From, V3 To)> Jumps)
{
    /// <summary>A pickup's item as the level file numbers it (1-15).</summary>
    public static readonly string[] Items = ["", "shotgun", "nailgun", "grenades", "rockets", "lightning", "health", "health_big",
        "armor", "shield", "invisible", "ammo_shells", "ammo_nails", "ammo_grenades", "ammo_rockets", "ammo_cells"];
    public bool Any => Spawns.Count + Pickups.Count + Volumes.Count + Jumps.Count > 0;
}

/// <summary>
/// The look work's compiler and reference renderer (hc2000-3d-engine, step A): a Quake-style brush map with point lights
/// and PNG textures made into what the units would draw, and drawn the way a unit would: faces with texture gradients
/// (u/z, v/z, 1/z linear on the screen, exact every 16 pixels), lightmaps, light as a shade along the colour's ramp,
/// darker with distance. A depth buffer stands in for the units' portals (the same picture).
/// </summary>
public static class E3dLookCompiler
{
    public const int TextureSize = 64, Ramps = 16, Shades = 16, LightStep = 16;
    private const double Epsilon = 0.01;

    public static LookWorld Compile(string mapText, Func<string, byte[]?> texturePng)
    {
        var entities = MapFile.Parse(mapText);
        var brushes = entities.Where(e => e.Class == "worldspawn").SelectMany(e => e.Brushes)
            .Concat(entities.Where(e => e.Class == "func_detail").SelectMany(e => e.Brushes).Select(b => b with { Detail = true })).ToList();
        var lights = entities.Where(e => e.Class == "light").Select(e => (e.Origin, MapEntity.Num(e.Keys.GetValueOrDefault("light", "300")))).ToList();
        // the start: info_player_start, or a game map's first spawn point (the arena maps' own class)
        var start = (entities.FirstOrDefault(e => e.Class == "info_player_start") ?? entities.FirstOrDefault(e => e.Class == "spawn"))?.Origin
            ?? new V3(0, 0, 0);
        var minimum = MapEntity.Num(entities.FirstOrDefault(e => e.Class == "worldspawn")?.Keys.GetValueOrDefault("light", "8") ?? "8");

        // Textures: every name a face uses, its PNG made 64 x 64.
        var names = brushes.SelectMany(b => b.Planes).Select(p => p.Texture.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
        var rgb = names.Select(n => LoadTexture(n, texturePng)).ToList();
        // Pictures (things): worldspawn's "pictures", a NAME.png beside the map each, at its own size (up to 255 x 255);
        // a texel with alpha under 128, or pure magenta, is see-through. Their colours go into the palette with the
        // textures', so they have ramps of their own.
        var pictureNames = (entities.FirstOrDefault(e => e.Class == "worldspawn")?.Keys.GetValueOrDefault("pictures", "") ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => n.ToLowerInvariant()).ToList();
        var pictureRgb = pictureNames.Select(n =>
        {
            var file = texturePng(n) ?? throw new FileNotFoundException($"No picture '{n}' (a {n}.png beside the map).");
            var (w, h, pixels) = E3dPng.Read(file);
            if (w is < 1 or > 255 || h is < 1 or > 255) throw new InvalidDataException($"The picture '{n}' is {w} x {h} (at most 255 x 255).");
            return (Name: n, W: w, H: h, Pixels: pixels);
        }).ToList();
        static bool Opaque(uint argb) => argb >> 24 >= 128 && (argb & 0xFFFFFF) != 0xFF00FF;
        // a picture's pixels weigh as much as a texture's (a picture is small, a texture 64 x 64): sixteen times over
        // worldspawn's "colours" (hex RGB, space-separated): hues that take ramps 1, 2, ... before the others, so a game
        // knows its colours' ramps (a thing's flags recolour ramp 1, a player's colour)
        var colours = (entities.FirstOrDefault(e => e.Class == "worldspawn")?.Keys.GetValueOrDefault("colours", "") ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => Convert.ToUInt32(c, 16) & 0xFFFFFF).ToList();
        if (colours.Count > Ramps - 1) throw new InvalidDataException($"{colours.Count} colours (at most {Ramps - 1}).");
        var palette = BuildPalette([.. rgb, .. pictureRgb.Select(p => Enumerable.Repeat(p.Pixels.Where(Opaque).Select(c => c & 0xFFFFFF), 16)
            .SelectMany(x => x).ToArray())], colours);
        var textures = rgb.Select(t => t.Select(p => Nearest(palette, p)).ToArray()).ToList();
        var pictures = pictureRgb.Select(p => new LookPicture(p.Name, p.W, p.H,
            p.Pixels.Select(c => Opaque(c) ? Nearest(palette, c & 0xFFFFFF) : -1).ToArray())).ToList();

        var faces = new List<LookFace>();
        for (var a = 0; a < brushes.Count; a++)
        {
            var brush = brushes[a];
            for (var i = 0; i < brush.Planes.Count; i++)
            {
                var plane = brush.Planes[i];
                var winding = BrushFace(brush, i);
                if (winding is null) continue;
                var pieces = new List<List<V3>> { winding };
                for (var b = 0; b < brushes.Count && pieces.Count > 0; b++)
                {
                    if (b == a || !Touches(winding, brushes[b])) continue;
                    pieces = pieces.SelectMany(p => Subtract(p, plane.Normal, brushes[b], a < b)).ToList();
                }
                var (axisU, axisV) = TextureAxes(plane);
                var texture = names.IndexOf(plane.Texture.ToLowerInvariant());
                foreach (var piece in pieces)
                    faces.Add(new LookFace
                    {
                        Points = piece, Normal = plane.Normal, Dist = plane.Dist, Texture = texture,
                        AxisU = axisU * (1 / plane.ScaleU), AxisV = axisV * (1 / plane.ScaleV), OffsetU = plane.OffsetU, OffsetV = plane.OffsetV,
                        Sky = plane.Texture.StartsWith("sky", StringComparison.OrdinalIgnoreCase), Detail = brush.Detail,
                    });
            }
        }
        static V3 Point(string text)
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new(MapEntity.Num(parts[0]), MapEntity.Num(parts[1]), MapEntity.Num(parts[2]));
        }
        (V3 Min, V3 Max) Box(MapBrush b)
        {
            var points = Enumerable.Range(0, b.Planes.Count).Select(i => BrushFace(b, i)).Where(w => w is not null).SelectMany(w => w!).ToList();
            return (new V3(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                new V3(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }
        var game = new LookGame(
            entities.Where(e => e.Class == "spawn").Select(e => (e.Origin, MapEntity.Num(e.Keys.GetValueOrDefault("angle", "0")))).ToList(),
            entities.Where(e => e.Class == "pickup").Select(e =>
            {
                var item = e.Keys.GetValueOrDefault("item", "");
                if (Array.IndexOf(LookGame.Items, item) < 1) throw new InvalidDataException($"A pickup at {e.Origin} has no item one knows ('{item}').");
                return (e.Origin, item);
            }).ToList(),
            entities.Where(e => e.Class is "airlift" or "hazard").SelectMany(e => e.Brushes.Select(b =>
            {
                var (min, max) = Box(b);
                return (min, max, e.Class, (int)MapEntity.Num(e.Keys.GetValueOrDefault("speed", "0")));
            })).ToList(),
            entities.Where(e => e.Class == "rocketjump").Select(e => (e.Origin, Point(e.Keys.GetValueOrDefault("to", "0 0 0")))).ToList());
        var world = new LookWorld { Faces = faces, TextureNames = names, Textures = textures, Palette = palette, Lights = lights, Brushes = brushes, Start = start, MinimumLight = minimum, Pictures = pictures, Game = game };
        foreach (var face in faces.Where(f => !f.Sky)) Bake(world, face);
        return world;
    }

    private static uint[] LoadTexture(string name, Func<string, byte[]?> texturePng)
    {
        var file = texturePng(name) ?? throw new FileNotFoundException($"No texture '{name}' (a {name}.png beside the map).");
        var (w, h, pixels) = E3dPng.Read(file);
        var result = new uint[TextureSize * TextureSize];
        for (var y = 0; y < TextureSize; y++)
            for (var x = 0; x < TextureSize; x++)
                result[y * TextureSize + x] = pixels[(y * h / TextureSize) * w + x * w / TextureSize] & 0xFFFFFF;
        return result;
    }

    // --- The palette: 16 ramps of 16 shades. Ramp 0 grey; the others the textures' 15 main hues (k-means on colour
    // --- with the brightness taken out); shade s of a ramp is its hue at brightness 8 + 16 s.
    public static uint[] BuildPalette(IReadOnlyList<uint[]> textures, IReadOnlyList<uint>? colours = null)
    {
        static (double R, double G, double B) Hue(uint p)
        {
            double r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255, l = Math.Max(1, (r + g + b) / 3);
            return (r / l, g / l, b / l);
        }
        static double Apart((double R, double G, double B) a, (double R, double G, double B) b) =>
            Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        var reserved = (colours ?? []).Select(Hue).ToList();
        var hues = new List<(double R, double G, double B)>();
        foreach (var t in textures)
            foreach (var p in t)
            {
                double r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255, l = (r + g + b) / 3;
                if (l < 24) continue;
                var c = (r / l, g / l, b / l);
                if (Math.Abs(c.Item1 - 1) + Math.Abs(c.Item2 - 1) + Math.Abs(c.Item3 - 1) < 0.08) continue;   // greys: ramp 0
                if (reserved.Any(h => Apart(h, c) < 0.15)) continue;                                           // a colour's own
                hues.Add(c);
            }
        var centres = reserved.Concat(KMeans(hues, Ramps - 1 - reserved.Count)).ToList();
        var palette = new uint[256];
        for (var ramp = 0; ramp < Ramps; ramp++)
        {
            var (cr, cg, cb) = ramp == 0 ? (1.0, 1.0, 1.0) : centres[Math.Min(ramp - 1, centres.Count - 1)];
            for (var s = 0; s < Shades; s++)
            {
                var l = 8 + 16.0 * s;
                palette[ramp * Shades + s] = Rgb(cr * l, cg * l, cb * l);
            }
        }
        palette[0] = 0;
        return palette;
    }

    private static List<(double, double, double)> KMeans(List<(double R, double G, double B)> points, int k)
    {
        if (points.Count == 0) return [(1, 1, 1)];
        var sorted = points.OrderBy(p => Math.Atan2(p.G - p.B, p.R - p.G)).ToList();
        var centres = Enumerable.Range(0, k).Select(i => sorted[(int)((i + 0.5) * sorted.Count / k)]).ToList();
        for (var round = 0; round < 24; round++)
        {
            var sum = new (double R, double G, double B, int N)[k];
            foreach (var p in points)
            {
                var best = 0; var bestD = double.MaxValue;
                for (var c = 0; c < k; c++)
                {
                    var d = Sq(p.R - centres[c].R) + Sq(p.G - centres[c].G) + Sq(p.B - centres[c].B);
                    if (d < bestD) { bestD = d; best = c; }
                }
                sum[best] = (sum[best].R + p.R, sum[best].G + p.G, sum[best].B + p.B, sum[best].N + 1);
            }
            for (var c = 0; c < k; c++)
                if (sum[c].N > 0) centres[c] = (sum[c].R / sum[c].N, sum[c].G / sum[c].N, sum[c].B / sum[c].N);
        }
        return centres;
    }

    private static double Sq(double x) => x * x;
    private static uint Rgb(double r, double g, double b) =>
        (uint)Math.Clamp(Math.Round(r), 0, 255) << 16 | (uint)Math.Clamp(Math.Round(g), 0, 255) << 8 | (uint)Math.Clamp(Math.Round(b), 0, 255);

    public static byte Nearest(uint[] palette, uint rgb)
    {
        int r = (int)(rgb >> 16 & 255), g = (int)(rgb >> 8 & 255), b = (int)(rgb & 255);
        var best = 0; var bestD = int.MaxValue;
        for (var i = 1; i < palette.Length; i++)
        {
            int pr = (int)(palette[i] >> 16 & 255) - r, pg = (int)(palette[i] >> 8 & 255) - g, pb = (int)(palette[i] & 255) - b;
            var d = 3 * pr * pr + 4 * pg * pg + 2 * pb * pb;
            if (d < bestD) { bestD = d; best = i; }
        }
        return (byte)best;
    }

    /// <summary>The lit colour: palette index <paramref name="texel"/> at light level <paramref name="level"/> (0
    /// black, 32 the texture as drawn, 63 twice as bright): the same ramp, its shade scaled. On a unit this is a
    /// 64 x 16 table: (texel and 0xF0) or table[level][texel and 15].</summary>
    public static byte Lit(int texel, int level)
    {
        var s = texel & 15;
        var lit = (int)Math.Round((s + 0.5) * level / 32.0 - 0.5);
        return (byte)(texel & 0xF0 | Math.Clamp(lit, 0, 15));
    }

    // --- Brushes into faces ---

    internal static List<V3>? BrushFace(MapBrush brush, int index)
    {
        var plane = brush.Planes[index];
        var w = BaseWinding(plane.Normal, plane.Dist);
        for (var j = 0; j < brush.Planes.Count && w is not null; j++)
            if (j != index) w = Split(w, brush.Planes[j].Normal, brush.Planes[j].Dist).Back;
        return w is { Count: >= 3 } ? w : null;
    }

    private static List<V3> BaseWinding(V3 n, double d)
    {
        var up = Math.Abs(n.Z) > 0.9 ? new V3(1, 0, 0) : new V3(0, 0, 1);
        var a = up.Cross(n).Unit * 65536;
        var b = n.Cross(a).Unit * 65536;
        var o = n * d;
        return [o - a - b, o + a - b, o + a + b, o - a + b];
    }

    /// <summary>The polygon cut by a plane: the part in front (n.p > d) and the part behind.</summary>
    public static (List<V3>? Front, List<V3>? Back) Split(List<V3> w, V3 n, double d)
    {
        var dist = w.Select(p => n.Dot(p) - d).ToArray();
        if (dist.All(x => x <= Epsilon)) return (null, w);
        if (dist.All(x => x >= -Epsilon)) return (w, null);
        var front = new List<V3>(); var back = new List<V3>();
        for (var i = 0; i < w.Count; i++)
        {
            var j = (i + 1) % w.Count;
            if (dist[i] >= -Epsilon) front.Add(w[i]);
            if (dist[i] <= Epsilon) back.Add(w[i]);
            if (dist[i] > Epsilon && dist[j] < -Epsilon || dist[i] < -Epsilon && dist[j] > Epsilon)
            {
                var t = dist[i] / (dist[i] - dist[j]);
                var p = w[i] + (w[j] - w[i]) * t;
                front.Add(p); back.Add(p);
            }
        }
        return (front.Count >= 3 ? front : null, back.Count >= 3 ? back : null);
    }

    private static bool Touches(List<V3> w, MapBrush b) =>
        b.Planes.All(p => w.Any(q => p.Normal.Dot(q) - p.Dist <= Epsilon));

    /// <summary>What of a face lies outside brush b: inside goes; a face on b's surface facing the same way is kept by
    /// the earlier brush only; on b's surface facing the other way (two brushes touching) it goes.</summary>
    private static IEnumerable<List<V3>> Subtract(List<V3> w, V3 faceNormal, MapBrush b, bool earlier)
    {
        var result = new List<List<V3>>();
        var rest = w;
        foreach (var p in b.Planes)
        {
            if (rest.All(q => Math.Abs(p.Normal.Dot(q) - p.Dist) <= Epsilon))
            {
                if (p.Normal.Dot(faceNormal) > 0.999 && earlier) { result.Add(rest); return result; }
                continue;
            }
            var (front, back) = Split(rest, p.Normal, p.Dist);
            if (front is not null) result.Add(front);
            if (back is null) return result;
            rest = back;
        }
        return result;
    }

    // --- Texture axes: Quake's ---

    private static readonly V3[] BaseAxis =
    [
        new(0, 0, 1), new(1, 0, 0), new(0, -1, 0),
        new(0, 0, -1), new(1, 0, 0), new(0, -1, 0),
        new(1, 0, 0), new(0, 1, 0), new(0, 0, -1),
        new(-1, 0, 0), new(0, 1, 0), new(0, 0, -1),
        new(0, 1, 0), new(1, 0, 0), new(0, 0, -1),
        new(0, -1, 0), new(1, 0, 0), new(0, 0, -1),
    ];

    private static (V3 U, V3 V) TextureAxes(MapPlane plane)
    {
        var best = 0; var bestDot = double.MinValue;
        for (var i = 0; i < 6; i++)
        {
            var d = plane.Normal.Dot(BaseAxis[i * 3]);
            if (d > bestDot + 1e-9) { bestDot = d; best = i; }
        }
        var vecs = new[] { BaseAxis[best * 3 + 1], BaseAxis[best * 3 + 2] };
        double sinv, cosv;
        if (plane.Rotate == 0) (sinv, cosv) = (0, 1);
        else if (plane.Rotate == 90) (sinv, cosv) = (1, 0);
        else if (plane.Rotate == 180) (sinv, cosv) = (0, -1);
        else if (plane.Rotate == 270) (sinv, cosv) = (-1, 0);
        else (sinv, cosv) = (Math.Sin(plane.Rotate * Math.PI / 180), Math.Cos(plane.Rotate * Math.PI / 180));
        static int Axis(V3 v) => v.X != 0 ? 0 : v.Y != 0 ? 1 : 2;
        static double Get(V3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;
        static V3 Set(V3 v, int i, double x) => i == 0 ? v with { X = x } : i == 1 ? v with { Y = x } : v with { Z = x };
        int sv = Axis(vecs[0]), tv = Axis(vecs[1]);
        for (var i = 0; i < 2; i++)
        {
            double ns = cosv * Get(vecs[i], sv) - sinv * Get(vecs[i], tv), nt = sinv * Get(vecs[i], sv) + cosv * Get(vecs[i], tv);
            vecs[i] = Set(Set(vecs[i], sv, ns), tv, nt);
        }
        return (vecs[0], vecs[1]);
    }

    // --- Light: each face's lightmap, one sample every 16 texels, from the point lights, with shadows ---

    public static void Bake(LookWorld world, LookFace face)
    {
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
        foreach (var p in face.Points)
        {
            double u = p.Dot(face.AxisU) + face.OffsetU, v = p.Dot(face.AxisV) + face.OffsetV;
            minU = Math.Min(minU, u); maxU = Math.Max(maxU, u); minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
        }
        face.LightU0 = (int)Math.Floor(minU / LightStep);
        face.LightV0 = (int)Math.Floor(minV / LightStep);
        face.LightW = (int)Math.Ceiling(maxU / LightStep) - face.LightU0 + 1;
        face.LightH = (int)Math.Ceiling(maxV / LightStep) - face.LightV0 + 1;
        face.Light = new byte[face.LightW * face.LightH];
        var centre = face.Points.Aggregate(new V3(0, 0, 0), (s, p) => s + p) * (1.0 / face.Points.Count);
        for (var t = 0; t < face.LightH; t++)
            for (var s = 0; s < face.LightW; s++)
            {
                var p = OnFace(face, (face.LightU0 + s) * LightStep, (face.LightV0 + t) * LightStep) + face.Normal * 1;
                // a sample point that falls inside a brush (past the face's edge) moves toward the face's centre
                for (var k = 0; k < 4 && InSolid(world, p); k++) p = p + (centre + face.Normal - p) * 0.5;
                var light = world.MinimumLight;
                foreach (var (origin, value) in world.Lights)
                {
                    var to = origin - p;
                    var dist = to.Length;
                    if (dist >= value) continue;
                    var angle = face.Normal.Dot(to) / dist;
                    if (angle <= 0) continue;
                    if (Blocked(world, p, origin)) continue;
                    light += (value - dist) * (0.5 + 0.5 * angle);
                }
                face.Light[t * face.LightW + s] = (byte)Math.Clamp(light, 0, 255);
            }
    }

    /// <summary>The point of the face's plane where the texture is at (u, v).</summary>
    public static V3 OnFace(LookFace f, double u, double v)
    {
        // Rows: AxisU . p = u - OffsetU, AxisV . p = v - OffsetV, Normal . p = Dist (Cramer's rule)
        V3 a = f.AxisU, b = f.AxisV, c = f.Normal;
        double ru = u - f.OffsetU, rv = v - f.OffsetV, rd = f.Dist;
        var det = a.Dot(b.Cross(c));
        var x = new V3(ru, rv, rd);
        V3 col0 = new(a.X, b.X, c.X), col1 = new(a.Y, b.Y, c.Y), col2 = new(a.Z, b.Z, c.Z);
        return new V3(x.Dot(col1.Cross(col2)) / det, col0.Dot(x.Cross(col2)) / det, col0.Dot(col1.Cross(x)) / det);
    }

    private static bool InSolid(LookWorld world, V3 p) =>
        world.Brushes.Any(b => b.Planes.All(q => q.Normal.Dot(p) - q.Dist < -0.1));

    /// <summary>Whether a brush stands between two points.</summary>
    public static bool Blocked(LookWorld world, V3 from, V3 to)
    {
        foreach (var b in world.Brushes)
        {
            double t0 = 0.002, t1 = 0.998;
            var hit = true;
            foreach (var p in b.Planes)
            {
                double d0 = p.Normal.Dot(from) - p.Dist, d1 = p.Normal.Dot(to) - p.Dist;
                if (d0 > 0 && d1 > 0) { hit = false; break; }
                if (d0 <= 0 && d1 <= 0) continue;
                var t = d0 / (d0 - d1);
                if (d0 > 0) t0 = Math.Max(t0, t); else t1 = Math.Min(t1, t);
                if (t0 >= t1) { hit = false; break; }
            }
            if (hit && t0 < t1) return true;
        }
        return false;
    }
}

/// <summary>What one view cost: faces drawn, pixels written (the depth test passed), spans, the exact texture places
/// worked out (a division each), and the pixels nothing covered (holes: none in a sealed map).</summary>
public sealed record LookStats(int Faces, int Pixels, int Spans, int Divisions, int Holes);

/// <summary>The reference renderer: 320 x 240 palette indexes, as a unit's spans would make them.</summary>
public static class E3dLookRenderer
{
    public const int Width = 320, Height = 240, Focal = 160, Step = 16;

    public static (byte[] Pixels, LookStats Stats) Render(LookWorld world, V3 eye, double yawDegrees, double pitchDegrees, double fogStart = 512, double fogEnd = 3200)
    {
        var (pixels, _, stats) = Core(world, eye, yawDegrees, pitchDegrees, fogStart, fogEnd);
        return (pixels, stats);
    }

    /// <summary>The reference with things (hc2000-3d-game): after the faces, each thing's picture upright in camera space
    /// (facing the eye) at its centre's depth, a texel a unit, see-through where the picture is, depth-tested per pixel
    /// against the faces and the things before it. Its colour is the picture's own (unlit); which thing each pixel
    /// shows, -1 none.</summary>
    public static (byte[] Pixels, int[] ThingAt) RenderWithThings(LookWorld world, V3 eye, double yawDegrees, double pitchDegrees,
        IReadOnlyList<(V3 Centre, int Picture)> things)
    {
        var (pixels, depth, _) = Core(world, eye, yawDegrees, pitchDegrees, 512, 3200);
        var (right, up, forward) = Axes(yawDegrees, pitchDegrees);
        var thingAt = Enumerable.Repeat(-1, Width * Height).ToArray();
        for (var i = 0; i < things.Count; i++)
        {
            var picture = world.Pictures[things[i].Picture];
            var d = things[i].Centre - eye;
            double x = d.Dot(right), y = d.Dot(up), z = d.Dot(forward);
            if (z <= 1) continue;
            double left = Width / 2.0 + (x - picture.Width / 2.0) / z * Focal, rightX = Width / 2.0 + (x + picture.Width / 2.0) / z * Focal;
            double top = Height / 2.0 - (y + picture.Height / 2.0) / z * Focal, bottom = Height / 2.0 - (y - picture.Height / 2.0) / z * Focal;
            for (var py = Math.Max(0, (int)Math.Floor(top)); py < Math.Min(Height, (int)Math.Ceiling(bottom)); py++)
                for (var px = Math.Max(0, (int)Math.Floor(left)); px < Math.Min(Width, (int)Math.Ceiling(rightX)); px++)
                {
                    double cx = px + 0.5, cy = py + 0.5;
                    if (cx < left || cx >= rightX || cy < top || cy >= bottom) continue;
                    int u = Math.Min(picture.Width - 1, (int)((cx - left) / (rightX - left) * picture.Width));
                    int v = Math.Min(picture.Height - 1, (int)((cy - top) / (bottom - top) * picture.Height));
                    var texel = picture.Pixels[v * picture.Width + u];
                    var at = py * Width + px;
                    if (texel < 0 || 1 / z <= depth[at]) continue;
                    depth[at] = 1 / z;
                    pixels[at] = (byte)texel;
                    thingAt[at] = i;
                }
        }
        return (pixels, thingAt);
    }

    private static (V3 Right, V3 Up, V3 Forward) Axes(double yawDegrees, double pitchDegrees)
    {
        double yaw = yawDegrees * Math.PI / 180, pitch = pitchDegrees * Math.PI / 180;
        var forward = new V3(Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
        var right = new V3(Math.Sin(yaw), -Math.Cos(yaw), 0);
        return (right, right.Cross(forward), forward);
    }

    private static (byte[] Pixels, double[] Depth, LookStats Stats) Core(LookWorld world, V3 eye, double yawDegrees, double pitchDegrees, double fogStart, double fogEnd)
    {
        double yaw = yawDegrees * Math.PI / 180, pitch = pitchDegrees * Math.PI / 180;
        var forward = new V3(Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
        var right = new V3(Math.Sin(yaw), -Math.Cos(yaw), 0);
        var up = right.Cross(forward);
        var pixels = new byte[Width * Height];
        var depth = new double[Width * Height];
        int faces = 0, drawn = 0, spans = 0, divisions = 0;
        foreach (var face in world.Faces)
        {
            if ((eye - face.Points[0]).Dot(face.Normal) <= 0.01) continue;
            // into camera space, the near plane
            var cam = face.Points.Select(p => { var d = p - eye; return new V3(d.Dot(right), d.Dot(up), d.Dot(forward)); }).ToList();
            var clipped = E3dLookCompiler.Split(cam, new V3(0, 0, 1), 1).Front;
            if (clipped is null) continue;
            var screen = clipped.Select(p => (X: Width / 2 + p.X / p.Z * Focal, Y: Height / 2 - p.Y / p.Z * Focal)).ToList();
            // gradients: 1/z, u/z, v/z linear in (sx, sy)
            var nc = new V3(face.Normal.Dot(right), face.Normal.Dot(up), face.Normal.Dot(forward));
            var dc = face.Dist - face.Normal.Dot(eye);
            (double A, double B, double C) Gradient(V3 axis, double offset)
            {
                // q = axis . (eye + X right + Y up + Z forward) + offset; q / z = axis.forward + (X/Z) axis.right + (Y/Z) axis.up + (axis.eye + offset) / z
                double k = axis.Dot(eye) + offset;
                var izA = nc.X / Focal / dc; var izB = -nc.Y / Focal / dc;
                var izC = (nc.Z - (nc.X * (Width / 2.0) - nc.Y * (Height / 2.0)) / Focal) / dc;
                return (axis.Dot(right) / Focal + k * izA, -axis.Dot(up) / Focal + k * izB,
                    axis.Dot(forward) - (axis.Dot(right) * (Width / 2.0) - axis.Dot(up) * (Height / 2.0)) / Focal + k * izC);
            }
            var iz = (A: nc.X / Focal / dc, B: -nc.Y / Focal / dc, C: (nc.Z - (nc.X * (Width / 2.0) - nc.Y * (Height / 2.0)) / Focal) / dc);
            var uz = Gradient(face.AxisU, face.OffsetU);
            var vz = Gradient(face.AxisV, face.OffsetV);
            faces++;
            double top = screen.Min(p => p.Y), bottom = screen.Max(p => p.Y);
            int y0 = Math.Max(0, (int)Math.Ceiling(top - 0.5)), y1 = Math.Min(Height, (int)Math.Ceiling(bottom - 0.5));
            for (var y = y0; y < y1; y++)
            {
                var cy = y + 0.5;
                double left = double.MaxValue, rightX = double.MinValue;
                for (var i = 0; i < screen.Count; i++)
                {
                    var (a, b) = (screen[i], screen[(i + 1) % screen.Count]);
                    if ((a.Y <= cy && b.Y > cy) || (b.Y <= cy && a.Y > cy))
                    {
                        var x = a.X + (cy - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                        left = Math.Min(left, x); rightX = Math.Max(rightX, x);
                    }
                }
                int x0 = Math.Max(0, (int)Math.Ceiling(left - 0.5)), x1 = Math.Min(Width, (int)Math.Ceiling(rightX - 0.5));
                if (x1 <= x0) continue;
                spans++;
                // exact every Step pixels, linear between: as a unit's span would be
                for (var sx = x0; sx < x1; sx += Step)
                {
                    var ex = Math.Min(sx + Step, x1);
                    (double U, double V) Exact(double px)
                    {
                        var z = 1 / (iz.A * px + iz.B * cy + iz.C);
                        return ((uz.A * px + uz.B * cy + uz.C) * z, (vz.A * px + vz.B * cy + vz.C) * z);
                    }
                    var (u0, v0) = Exact(sx + 0.5);
                    var (u1, v1) = Exact(ex + 0.5);
                    divisions += 2;
                    for (var x = sx; x < ex; x++)
                    {
                        var at = y * Width + x;
                        var inv = iz.A * (x + 0.5) + iz.B * cy + iz.C;
                        if (inv <= depth[at]) continue;
                        depth[at] = inv;
                        var k = (x - sx) / (double)(ex - sx);
                        double u = u0 + (u1 - u0) * k, v = v0 + (v1 - v0) * k;
                        pixels[at] = face.Sky ? SkyTexel(world, face, right, up, forward, x + 0.5, cy) : LitTexel(world, face, u, v, 1 / inv, fogStart, fogEnd);
                        drawn++;
                    }
                }
            }
        }
        return (pixels, depth, new LookStats(faces, drawn, spans, divisions / 2, depth.Count(d => d == 0)));
    }

    internal static byte LitTexel(LookWorld world, LookFace face, double u, double v, double z, double fogStart, double fogEnd)
    {
        var texture = world.Textures[face.Texture];
        int tu = ((int)Math.Floor(u) % 64 + 64) % 64, tv = ((int)Math.Floor(v) % 64 + 64) % 64;
        var texel = texture[tv * 64 + tu];
        // the lightmap, bilinear between its samples
        double ls = u / E3dLookCompiler.LightStep - face.LightU0, lt = v / E3dLookCompiler.LightStep - face.LightV0;
        int s0 = Math.Clamp((int)Math.Floor(ls), 0, face.LightW - 1), t0 = Math.Clamp((int)Math.Floor(lt), 0, face.LightH - 1);
        int s1 = Math.Min(s0 + 1, face.LightW - 1), t1 = Math.Min(t0 + 1, face.LightH - 1);
        double fs = Math.Clamp(ls - s0, 0, 1), ft = Math.Clamp(lt - t0, 0, 1);
        double l00 = face.Light[t0 * face.LightW + s0], l10 = face.Light[t0 * face.LightW + s1], l01 = face.Light[t1 * face.LightW + s0], l11 = face.Light[t1 * face.LightW + s1];
        var light = (l00 * (1 - fs) + l10 * fs) * (1 - ft) + (l01 * (1 - fs) + l11 * fs) * ft;
        // darker with distance
        var fog = Math.Clamp((z - fogStart) / (fogEnd - fogStart), 0, 0.6);
        var level = (int)Math.Clamp(light / 4 * (1 - fog), 0, 63);
        return E3dLookCompiler.Lit(texel, level);
    }

    internal static byte SkyTexel(LookWorld world, LookFace face, V3 right, V3 up, V3 forward, double sx, double sy)
    {
        var dir = forward + right * ((sx - Width / 2.0) / Focal) + up * ((Height / 2.0 - sy) / Focal);
        var k = 96 / (Math.Abs(dir.Z) + 0.25);
        int tu = ((int)Math.Floor(dir.X / dir.Length * k) % 64 + 64) % 64, tv = ((int)Math.Floor(dir.Y / dir.Length * k) % 64 + 64) % 64;
        return world.Textures[face.Texture][tv * 64 + tu];
    }

    public static uint[] ToRgb(LookWorld world, byte[] pixels) => pixels.Select(p => world.Palette[p]).ToArray();
}
