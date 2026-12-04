using System.Globalization;
using System.IO.Compression;

namespace Hc2000.Tools;

/// <summary>hc logo: the boot screen's picture of the HC2000 (hc2000-boot-screen). A wireframe model (a .wire text:
/// vertices, faces with their shade, edges, the camera and the light) is drawn with its faces shaded and its edges
/// white on black, four times finer than the screen, then averaged down and ordered-dithered (Bayer 8 x 8) to the
/// ULA's one bit a pixel. The result is the picture's rows, 1 bit a pixel, most significant bit leftmost, as BOOTSCR
/// copies them into the HC screen; with --png, a preview of the dithered picture.</summary>
public static class LogoCommand
{
    public const string Usage = "usage: hc logo model.wire -o out.bin [--png preview.png] [--size 112x64]";

    public static int Run(string[] args, TextWriter stdout, TextWriter error)
    {
        string? source = null, output = null, png = null;
        int width = 112, height = 64;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "-o" && i + 1 < args.Length) output = args[++i];
            else if (args[i] == "--png" && i + 1 < args.Length) png = args[++i];
            else if (args[i] == "--size" && i + 1 < args.Length)
            {
                var parts = args[++i].Split('x');
                if (parts.Length != 2 || !int.TryParse(parts[0], out width) || !int.TryParse(parts[1], out height) ||
                    width % 8 != 0 || width is < 8 or > 256 || height is < 8 or > 192) { error.WriteLine(Usage); return 2; }
            }
            else if (args[i].StartsWith('-') || source is not null) { error.WriteLine(Usage); return 2; }
            else source = args[i];
        }
        if (source is null || output is null) { error.WriteLine(Usage); return 2; }
        Model model;
        try { model = Model.Parse(File.ReadAllText(source)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            error.WriteLine($"hc logo: {source}: {ex.Message}");
            return 1;
        }
        var bits = Picture(model, width, height);
        File.WriteAllBytes(output, bits);
        if (png is not null) File.WriteAllBytes(png, Png(bits, width, height));
        stdout.WriteLine($"{Path.GetFileName(output)}: {width} x {height}, {bits.Length} bytes, {model.Faces.Count} faces, {model.Edges.Count} edges");
        return 0;
    }

    /// <summary>The picture: the faces shaded and dithered, then the edges drawn crisp on top, one or two pixels wide,
    /// where no nearer face hides them.</summary>
    public static byte[] Picture(Model model, int width, int height)
    {
        var (grey, depth) = Render(model, width, height);
        var bits = Dither(grey, width, height);
        var (forward, right, up) = model.Basis();
        var scale = height / 2.0 / Math.Tan(model.Fov * Math.PI / 360);
        (double X, double Y, double Z) Project(Vec v)
        {
            var d = v - model.Eye;
            var z = d.Dot(forward);
            return (width / 2.0 + d.Dot(right) * scale / z, height / 2.0 - d.Dot(up) * scale / z, z);
        }
        foreach (var (a, b, style) in model.Edges)
        {
            if (style.Width <= 0) continue;     // "edge 0 0": faces alone
            var (p, q) = (Project(model.Vertices[a]), Project(model.Vertices[b]));
            var steps = (int)Math.Ceiling(Math.Max(Math.Abs(q.X - p.X), Math.Abs(q.Y - p.Y)) * 2) + 1;
            for (var i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                double x = p.X + (q.X - p.X) * t, y = p.Y + (q.Y - p.Y) * t, z = p.Z + (q.Z - p.Z) * t;
                var thick = style.Width >= 1.5 ? 2 : 1;
                for (var dy = 0; dy < thick; dy++)
                    for (var dx = 0; dx < thick; dx++)
                    {
                        int px = (int)Math.Floor(x) + dx, py = (int)Math.Floor(y) + dy;
                        if (px < 0 || py < 0 || px >= width || py >= height) continue;
                        if (z - 6 > depth[py * width + px]) continue;
                        if (style.Shade < 1 && ((px + py) & 1) != 0) continue;   // a grey edge: every other pixel
                        bits[py * (width / 8) + px / 8] |= (byte)(0x80 >> (px & 7));
                    }
            }
        }
        return bits;
    }

    /// <summary>The model's faces, grey levels 0 (black) to 1 (white), and the nearest depth, width x height.</summary>
    public static (double[] Grey, double[] Depth) Render(Model model, int width, int height)
    {
        const int fine = 4;
        int w = width * fine, h = height * fine;
        var canvas = new double[w * h];
        var depth = new double[w * h];
        Array.Fill(depth, double.PositiveInfinity);
        var (forward, right, up) = model.Basis();
        var scale = h / 2.0 / Math.Tan(model.Fov * Math.PI / 360);
        (double X, double Y, double Z) Project(Vec v)
        {
            var d = v - model.Eye;
            var z = d.Dot(forward);
            return (w / 2.0 + d.Dot(right) * scale / z, h / 2.0 - d.Dot(up) * scale / z, z);
        }
        var light = model.Light.Normal();
        foreach (var face in model.Faces)
        {
            var corners = face.Corners.Select(index => model.Vertices[index]).ToArray();
            var normal = (corners[1] - corners[0]).Cross(corners[2] - corners[0]).Normal();
            var centre = corners.Aggregate(new Vec(0, 0, 0), (sum, v) => sum + v) * (1.0 / corners.Length);
            if (normal.Dot(model.Eye - centre) < 0) continue;      // the back of a face
            var lit = face.Shade * (0.35 + 0.65 * Math.Max(0, normal.Dot(light)));
            var points = corners.Select(Project).ToArray();
            for (var t = 1; t + 1 < points.Length; t++) FillTriangle(points[0], points[t], points[t + 1], lit);
        }
        var grey = new double[width * height];
        var nearest = new double[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                double sum = 0, near = double.PositiveInfinity;
                for (var dy = 0; dy < fine; dy++)
                    for (var dx = 0; dx < fine; dx++)
                    {
                        sum += canvas[(y * fine + dy) * w + x * fine + dx];
                        near = Math.Min(near, depth[(y * fine + dy) * w + x * fine + dx]);
                    }
                grey[y * width + x] = sum / (fine * fine);
                nearest[y * width + x] = near;
            }
        return (grey, nearest);

        void FillTriangle((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c, double shade)
        {
            int minX = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
            int maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
            int minY = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (Math.Abs(area) < 1e-9) return;
            for (var y = minY; y <= maxY; y++)
                for (var x = minX; x <= maxX; x++)
                {
                    double px = x + 0.5, py = y + 0.5;
                    var w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                    var w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                    var w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    var z = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                    if (z >= depth[y * w + x]) continue;
                    depth[y * w + x] = z;
                    canvas[y * w + x] = shade;
                }
        }

    }

    /// <summary>Ordered dithering by the 8 x 8 Bayer matrix: rows of width/8 bytes, bit 7 the leftmost pixel.</summary>
    public static byte[] Dither(double[] grey, int width, int height)
    {
        int[,] bayer =
        {
            { 0, 32, 8, 40, 2, 34, 10, 42 }, { 48, 16, 56, 24, 50, 18, 58, 26 },
            { 12, 44, 4, 36, 14, 46, 6, 38 }, { 60, 28, 52, 20, 62, 30, 54, 22 },
            { 3, 35, 11, 43, 1, 33, 9, 41 }, { 51, 19, 59, 27, 49, 17, 57, 25 },
            { 15, 47, 7, 39, 13, 45, 5, 37 }, { 63, 31, 55, 23, 61, 29, 53, 21 },
        };
        var bytes = new byte[width / 8 * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (grey[y * width + x] * 64 > bayer[y & 7, x & 7] + 0.5)
                    bytes[y * (width / 8) + x / 8] |= (byte)(0x80 >> (x & 7));
        return bytes;
    }

    /// <summary>A greyscale PNG of the 1-bit picture, each pixel three times as large.</summary>
    public static byte[] Png(byte[] bits, int width, int height)
    {
        const int zoom = 3;
        var raw = new MemoryStream();
        for (var y = 0; y < height * zoom; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width * zoom; x++)
            {
                int sx = x / zoom, sy = y / zoom;
                raw.WriteByte((bits[sy * (width / 8) + sx / 8] & (0x80 >> (sx & 7))) != 0 ? (byte)255 : (byte)0);
            }
        }
        var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) raw.WriteTo(z);
        var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1A, 10]);
        var header = new byte[13];
        WriteBig(header, 0, width * zoom);
        WriteBig(header, 4, height * zoom);
        header[8] = 8;      // 8-bit grey
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", packed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();

        static void WriteBig(byte[] to, int at, int value)
        {
            to[at] = (byte)(value >> 24); to[at + 1] = (byte)(value >> 16); to[at + 2] = (byte)(value >> 8); to[at + 3] = (byte)value;
        }
        static void Chunk(Stream png, string type, byte[] body)
        {
            var length = new byte[4];
            WriteBig(length, 0, body.Length);
            png.Write(length);
            var typed = System.Text.Encoding.ASCII.GetBytes(type).Concat(body).ToArray();
            png.Write(typed);
            var crc = new byte[4];
            WriteBig(crc, 0, (int)Crc32(typed));
            png.Write(crc);
        }
        static uint Crc32(byte[] data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
    }

    public readonly record struct Vec(double X, double Y, double Z)
    {
        public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec operator *(Vec a, double s) => new(a.X * s, a.Y * s, a.Z * s);
        public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;
        public Vec Cross(Vec b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public Vec Normal() { var length = Math.Sqrt(Dot(this)); return length == 0 ? this : this * (1 / length); }
    }

    public sealed record Face(double Shade, int[] Corners);

    /// <summary>How an edge is drawn: its grey (0-1) and its width in screen pixels.</summary>
    public readonly record struct EdgeStyle(double Shade, double Width);

    /// <summary>The .wire text, one statement a line, '#' starting a comment:
    /// v x y z (a vertex, numbered from 0 in order); f shade a b c [d ...] (a face, its corners anticlockwise seen
    /// from outside, shade 0-1); e a b (an edge); box shade x0 y0 z0 x1 y1 z1 (the six faces and twelve edges of a box);
    /// camera ex ey ez lx ly lz fov (the eye, the point looked at, the vertical field of view in degrees);
    /// light x y z (the direction the light comes from); edge shade width (how the edges that follow are drawn: their
    /// grey and their width in screen pixels; at first white, one pixel).</summary>
    public sealed class Model
    {
        public List<Vec> Vertices { get; } = [];
        public List<Face> Faces { get; } = [];
        public List<(int A, int B, EdgeStyle Style)> Edges { get; } = [];
        private EdgeStyle style = new(1.0, 1.0);
        public Vec Eye { get; private set; } = new(0, 0, 10);
        public Vec Look { get; private set; } = new(0, 0, 0);
        public double Fov { get; private set; } = 40;
        public Vec Light { get; private set; } = new(0.3, 1, 0.5);

        public (Vec Forward, Vec Right, Vec Up) Basis()
        {
            var forward = (Look - Eye).Normal();
            var right = forward.Cross(new Vec(0, 1, 0)).Normal();
            var up = right.Cross(forward).Normal();
            return (forward, right, up);
        }

        public static Model Parse(string text)
        {
            var model = new Model();
            var number = 0;
            foreach (var raw in text.Split('\n'))
            {
                number++;
                var line = raw.Split('#')[0].Trim();
                if (line.Length == 0) continue;
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                double D(int i) => double.Parse(words[i], CultureInfo.InvariantCulture);
                int I(int i)
                {
                    var index = int.Parse(words[i], CultureInfo.InvariantCulture);
                    if (index < 0 || index >= model.Vertices.Count) throw new FormatException($"line {number}: no vertex {index}");
                    return index;
                }
                switch (words[0])
                {
                    case "v": model.Vertices.Add(new(D(1), D(2), D(3))); break;
                    case "f": model.Faces.Add(new(D(1), Enumerable.Range(2, words.Length - 2).Select(I).ToArray())); break;
                    case "e": model.Edges.Add((I(1), I(2), model.style)); break;
                    case "edge": model.style = new(D(1), D(2)); break;
                    case "camera": model.Eye = new(D(1), D(2), D(3)); model.Look = new(D(4), D(5), D(6)); model.Fov = D(7); break;
                    case "light": model.Light = new(D(1), D(2), D(3)); break;
                    case "box": model.Box(D(1), new(D(2), D(3), D(4)), new(D(5), D(6), D(7))); break;
                    default: throw new FormatException($"line {number}: unknown statement '{words[0]}'");
                }
            }
            if (model.Faces.Count == 0 && model.Edges.Count == 0) throw new FormatException("nothing to draw");
            return model;
        }

        private void Box(double shade, Vec low, Vec high)
        {
            var at = Vertices.Count;
            for (var i = 0; i < 8; i++)
                Vertices.Add(new((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z));
            int[][] faces = [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]];
            foreach (var face in faces) Faces.Add(new(shade, face.Select(i => at + i).ToArray()));
            foreach (var (a, b) in new[] { (0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7) })
                Edges.Add((at + a, at + b, style));
        }
    }
}
