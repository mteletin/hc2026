using System.Globalization;

namespace Hc2000.Asm.E3dLook;

/// <summary>A point or direction in a brush map (Quake axes: x east, y north, z up).</summary>
public readonly record struct V3(double X, double Y, double Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static V3 operator -(V3 a) => new(-a.X, -a.Y, -a.Z);
    public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public V3 Cross(V3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public V3 Unit => this * (1 / Length);
    /// <summary>The three numbers only: the record's own text would print Unit, which is a V3 again, without end.</summary>
    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Y:0.###}, {Z:0.###})");
}

/// <summary>A brush's plane: its outward normal and distance (inside: n.p &lt; d), and the face's texture and how it
/// is laid on (Quake's offset, rotation and scale).</summary>
public sealed record MapPlane(V3 Normal, double Dist, string Texture, double OffsetU, double OffsetV, double Rotate, double ScaleU, double ScaleV);

/// <summary>A brush: a convex solid, the planes that bound it. A detail brush (in a func_detail entity, as Quake's:
/// stairs, pillars, rails) is drawn and collided with like any other but does not shape the cells.</summary>
public sealed record MapBrush(IReadOnlyList<MapPlane> Planes, int Line)
{
    public bool Detail { get; init; }
}

/// <summary>An entity: its keys, and the brushes of worldspawn.</summary>
public sealed record MapEntity(IReadOnlyDictionary<string, string> Keys, IReadOnlyList<MapBrush> Brushes)
{
    public string Class => Keys.GetValueOrDefault("classname", "");
    public V3 Origin
    {
        get
        {
            var parts = Keys.GetValueOrDefault("origin", "0 0 0").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new(Num(parts[0]), Num(parts[1]), Num(parts[2]));
        }
    }
    internal static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}

/// <summary>
/// A brush map in Quake's .map form: entities in braces, keys in quotes, worldspawn's brushes in braces, each brush
/// face a line <c>( x y z ) ( x y z ) ( x y z ) TEXTURE xoff yoff rotation xscale yscale</c>, the three points in the
/// order that makes the normal (p0 - p1) x (p2 - p1) point out of the brush.
/// </summary>
public static class MapFile
{
    public static IReadOnlyList<MapEntity> Parse(string text)
    {
        var tokens = Tokens(text).ToList();
        var at = 0;
        (string Token, int Line) Next() => at < tokens.Count ? tokens[at++] : throw new FormatException("The map ends inside a brace.");
        var entities = new List<MapEntity>();
        while (at < tokens.Count)
        {
            var (open, line) = Next();
            if (open != "{") throw new FormatException($"line {line}: expected {{, found {open}");
            var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var brushes = new List<MapBrush>();
            while (true)
            {
                var (token, tokenLine) = Next();
                if (token == "}") break;
                if (token == "{")
                {
                    var planes = new List<MapPlane>();
                    while (true)
                    {
                        var (t, _) = Next();
                        if (t == "}") break;
                        at--;
                        var p = new V3[3];
                        for (var i = 0; i < 3; i++)
                        {
                            if (Next().Token != "(") throw new FormatException($"line {tokenLine}: expected (");
                            p[i] = new(MapEntity.Num(Next().Token), MapEntity.Num(Next().Token), MapEntity.Num(Next().Token));
                            if (Next().Token != ")") throw new FormatException($"line {tokenLine}: expected )");
                        }
                        var texture = Next().Token;
                        double xo = MapEntity.Num(Next().Token), yo = MapEntity.Num(Next().Token), rot = MapEntity.Num(Next().Token),
                            xs = MapEntity.Num(Next().Token), ys = MapEntity.Num(Next().Token);
                        var normal = (p[0] - p[1]).Cross(p[2] - p[1]).Unit;
                        planes.Add(new(normal, normal.Dot(p[1]), texture, xo, yo, rot, xs == 0 ? 1 : xs, ys == 0 ? 1 : ys));
                    }
                    brushes.Add(new(planes, tokenLine));
                }
                else
                {
                    var value = Next().Token;
                    keys[token] = value;
                }
            }
            entities.Add(new(keys, brushes));
        }
        return entities;
    }

    private static IEnumerable<(string, int)> Tokens(string text)
    {
        var line = 1;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/') { while (i < text.Length && text[i] != '\n') i++; continue; }
            if (c == '"')
            {
                var end = text.IndexOf('"', i + 1);
                yield return (text[(i + 1)..end], line);
                i = end + 1;
                continue;
            }
            if (c is '{' or '}' or '(' or ')') { yield return (c.ToString(), line); i++; continue; }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '(' or ')' or '"')) i++;
            yield return (text[start..i], line);
        }
    }
}
