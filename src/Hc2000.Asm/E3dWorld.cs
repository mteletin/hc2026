using System.Globalization;

namespace Hc2000.Asm;

/// <summary>One room of a world: a box, x0..x1, y0..y1 (floor, ceiling), z0..z1, and the colour of each face (palette
/// indexes): floor, ceiling, west (x0), east (x1), south (z0), north (z1); and each face's texture (0 none, else its
/// number + 1).</summary>
public sealed record E3dRoom(string Name, int X0, int Y0, int Z0, int X1, int Y1, int Z1, byte[] Colours, byte[] Textures, int Line);

/// <summary>A texture: 32 x 32 palette indexes, row 0 at the top.</summary>
public sealed record E3dTexture(string Name, byte[] Texels, int Line);

/// <summary>A door: an opening in the wall two rooms share, from <c>From</c> to <c>To</c> along that wall and
/// <c>Bottom</c> to <c>Top</c> in height.</summary>
public sealed record E3dDoor(int RoomA, int RoomB, int From, int To, int Bottom, int Top, int Line);

/// <summary>A compiled world: the W3D v1 image the engine loads, and the model it was made from.</summary>
public sealed record E3dWorldResult(byte[]? Image, IReadOnlyList<string> Errors, IReadOnlyList<E3dRoom> Rooms,
    IReadOnlyList<E3dDoor> Doors, IReadOnlyList<(string Name, byte R, byte G, byte B)> Colours, int StartRoom,
    int StartX, int StartZ, int StartYaw, int Eye, int Vertices, int Faces, IReadOnlyList<E3dTexture> Textures)
{
    public bool Success => Errors.Count == 0 && Image is not null;
}

/// <summary>
/// The 3D engine's world compiler (hc2000-3d-engine; <c>hc world</c>): a text world of rooms and doors into the packed
/// W3D v1 image both halves of the engine read (src-library/shared/e3d/1/e3d.inc documents the layout).
/// <para>The text, one statement a line, <c>#</c> to the end of a line a comment:</para>
/// <code>
/// colour &lt;name&gt; &lt;red&gt; &lt;green&gt; &lt;blue&gt;          the palette, in order from index 1
/// texture &lt;name&gt; bricks &lt;brick&gt; &lt;mortar&gt;      32 x 32 texels (at most 8 textures); also
///         checks &lt;c&gt; &lt;c&gt; [&lt;size&gt;], stripes &lt;c&gt; &lt;c&gt; [&lt;size&gt;], or
///         rows &lt;char&gt;=&lt;colour&gt; ... and then 32 lines of 32 characters (the top row first)
/// eye &lt;height&gt;                                 the eye above the floor (default 128)
/// room &lt;name&gt; x &lt;x0&gt; &lt;x1&gt; z &lt;z0&gt; &lt;z1&gt; [y &lt;floor&gt; &lt;ceiling&gt;]
///      [walls &lt;c&gt;] [floor &lt;c&gt;] [ceiling &lt;c&gt;] [west|east|south|north &lt;c&gt;]
///      (a face's &lt;c&gt; is a colour, or colour:texture: the texture where the units' clock allows, else the colour)
/// door &lt;room&gt; &lt;room&gt; &lt;from&gt; &lt;to&gt; [y &lt;bottom&gt; &lt;top&gt;]   the two rooms touch; from..to along the wall
/// start &lt;room&gt; &lt;x&gt; &lt;z&gt; [yaw &lt;0..255&gt;]
/// </code>
/// Each room becomes a convex cell; each wall with doors is cut around them into rectangles and the openings become
/// portals; every face edge gets the corners that lie on it (no T-junctions), so faces meet without gaps.
/// </summary>
public static class E3dWorld
{
    /// <summary>The engine's body radius (e3d.inc E3D_MARGIN): how close the eye comes to a wall.</summary>
    public const int Margin = 32;
    /// <summary>The most bytes a world may have (the side job's room for it, e3d.inc E3D_WORLD_MAX).</summary>
    public const int MaxBytes = 0x2C00;
    public const int MaxCells = 64, MaxVertices = 255, MaxCorners = 16, MaxColours = 255;
    public const int MaxXZ = 4095, MaxY = 1023;
    public const int HeaderBytes = 24, CellBytes = 16;
    /// <summary>The most textures a world has (the units keep 8 at 0x2000, 32 rows of 256 bytes).</summary>
    public const int MaxTextures = 8, TextureSize = 32;

    public static E3dWorldResult Compile(string text, string file = "world")
    {
        var errors = new List<string>();
        var colours = new List<(string Name, byte R, byte G, byte B)>();
        var rooms = new List<E3dRoom>();
        var doors = new List<E3dDoor>();
        var textures = new List<E3dTexture>();
        int eye = 128, startRoom = -1, startX = 0, startZ = 0, startYaw = 0, startLine = 0;
        void Error(int line, string message) => errors.Add($"{file}:{line}: {message}");

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var pendingDoors = new List<(string A, string B, int From, int To, int? Bottom, int? Top, int Line)>();
        string? startName = null;
        for (var n = 0; n < lines.Length; n++)
        {
            var line = n + 1;
            var hash = lines[n].IndexOf('#');
            var words = (hash < 0 ? lines[n] : lines[n][..hash]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            try
            {
                switch (words[0].ToLowerInvariant())
                {
                    case "world": break;
                    case "eye":
                        Need(words, 2);
                        eye = Number(words[1], 16, 512);
                        break;
                    case "colour": case "color":
                        Need(words, 5);
                        if (colours.Any(c => c.Name.Equals(words[1], StringComparison.OrdinalIgnoreCase))) throw new FormatException($"colour '{words[1]}' is defined twice");
                        if (colours.Count == MaxColours) throw new FormatException($"more than {MaxColours} colours");
                        colours.Add((words[1], (byte)Number(words[2], 0, 255), (byte)Number(words[3], 0, 255), (byte)Number(words[4], 0, 255)));
                        break;
                    case "texture":
                    {
                        if (words.Length < 3) throw new FormatException("texture <name> bricks|checks|stripes|rows ...");
                        if (textures.Any(t => t.Name.Equals(words[1], StringComparison.OrdinalIgnoreCase))) throw new FormatException($"texture '{words[1]}' is defined twice");
                        if (textures.Count == MaxTextures) throw new FormatException($"more than {MaxTextures} textures");
                        string[]? rows = null;
                        if (words[2].Equals("rows", StringComparison.OrdinalIgnoreCase))
                        {
                            if (n + TextureSize >= lines.Length) throw new FormatException($"texture '{words[1]}': {TextureSize} rows must follow");
                            rows = lines[(n + 1)..(n + 1 + TextureSize)];
                            n += TextureSize;
                        }
                        textures.Add(new(words[1], Texture(words, rows, line, colours), line));
                        break;
                    }
                    case "room":
                        rooms.Add(Room(words, line, colours, textures));
                        if (rooms.Take(rooms.Count - 1).Any(r => r.Name.Equals(words[1], StringComparison.OrdinalIgnoreCase))) throw new FormatException($"room '{words[1]}' is defined twice");
                        break;
                    case "door":
                    {
                        if (words.Length is not (5 or 8)) throw new FormatException("door <room> <room> <from> <to> [y <bottom> <top>]");
                        int? bottom = null, top = null;
                        if (words.Length == 8)
                        {
                            if (!words[5].Equals("y", StringComparison.OrdinalIgnoreCase)) throw new FormatException($"expected 'y', found '{words[5]}'");
                            bottom = Number(words[6], 0, MaxY); top = Number(words[7], 0, MaxY);
                        }
                        pendingDoors.Add((words[1], words[2], Number(words[3], 0, MaxXZ), Number(words[4], 0, MaxXZ), bottom, top, line));
                        break;
                    }
                    case "start":
                        if (words.Length is not (4 or 6)) throw new FormatException("start <room> <x> <z> [yaw <0..255>]");
                        startName = words[1]; startX = Number(words[2], 0, MaxXZ); startZ = Number(words[3], 0, MaxXZ); startLine = line;
                        if (words.Length == 6)
                        {
                            if (!words[4].Equals("yaw", StringComparison.OrdinalIgnoreCase)) throw new FormatException($"expected 'yaw', found '{words[4]}'");
                            startYaw = Number(words[5], 0, 255);
                        }
                        break;
                    default:
                        throw new FormatException($"unknown statement '{words[0]}' (colour, eye, room, door, start)");
                }
            }
            catch (FormatException ex) { Error(line, ex.Message); }
        }

        int RoomIndex(string name) => rooms.FindIndex(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (rooms.Count == 0) Error(lines.Length, "no room");
        if (rooms.Count > MaxCells) Error(rooms[MaxCells].Line, $"more than {MaxCells} rooms");
        for (var i = 0; i < rooms.Count; i++)
            for (var j = 0; j < i; j++)
                if (Overlap(rooms[i].X0, rooms[i].X1, rooms[j].X0, rooms[j].X1) > 0 && Overlap(rooms[i].Y0, rooms[i].Y1, rooms[j].Y0, rooms[j].Y1) > 0
                    && Overlap(rooms[i].Z0, rooms[i].Z1, rooms[j].Z0, rooms[j].Z1) > 0)
                    Error(rooms[i].Line, $"room '{rooms[i].Name}' overlaps room '{rooms[j].Name}'");
        foreach (var room in rooms)
        {
            var floor = room.Y0 + eye;
            if (floor + Margin > room.Y1) Error(room.Line, $"room '{room.Name}': the eye ({floor}) does not fit under the ceiling ({room.Y1}) with {Margin} to spare");
            if (room.X1 - room.X0 <= 2 * Margin || room.Z1 - room.Z0 <= 2 * Margin) Error(room.Line, $"room '{room.Name}' is narrower than {2 * Margin + 1}");
        }
        foreach (var d in pendingDoors)
        {
            int a = RoomIndex(d.A), b = RoomIndex(d.B);
            if (a < 0 || b < 0) { Error(d.Line, $"door: no room '{(a < 0 ? d.A : d.B)}'"); continue; }
            if (a == b) { Error(d.Line, "door: a room to itself"); continue; }
            var ra = rooms[a]; var rb = rooms[b];
            var bottom = d.Bottom ?? Math.Max(ra.Y0, rb.Y0);
            var top = d.Top ?? Math.Min(ra.Y1, rb.Y1);
            if (SharedWall(ra, rb) is not { } wall) { Error(d.Line, $"door: rooms '{ra.Name}' and '{rb.Name}' do not touch"); continue; }
            var (l0, l1) = wall.Axis == 0 ? (Math.Max(ra.Z0, rb.Z0), Math.Min(ra.Z1, rb.Z1)) : (Math.Max(ra.X0, rb.X0), Math.Min(ra.X1, rb.X1));
            if (d.From >= d.To) { Error(d.Line, "door: from must be less than to"); continue; }
            if (d.From < l0 || d.To > l1) { Error(d.Line, $"door: {d.From}..{d.To} is not inside the wall the rooms share ({l0}..{l1})"); continue; }
            if (d.To - d.From <= 2 * Margin) { Error(d.Line, $"door: narrower than {2 * Margin + 1}, the eye cannot pass"); continue; }
            if (bottom >= top || bottom < Math.Max(ra.Y0, rb.Y0) || top > Math.Min(ra.Y1, rb.Y1)) { Error(d.Line, $"door: y {bottom}..{top} is not inside both walls"); continue; }
            foreach (var r in new[] { ra, rb })
                if (r.Y0 + eye - Margin < bottom || r.Y0 + eye + Margin > top) Error(d.Line, $"door: from room '{r.Name}' the eye ({r.Y0 + eye}) does not pass {bottom}..{top} with {Margin} to spare");
            doors.Add(new(a, b, d.From, d.To, bottom, top, d.Line));
        }
        // Doors on one wall keep apart.
        for (var i = 0; i < doors.Count; i++)
            for (var j = 0; j < i; j++)
            {
                var (p, q) = (doors[i], doors[j]);
                if (SamePair(p, q) && p.From <= q.To && q.From <= p.To) Error(p.Line, $"door overlaps or touches the door on line {q.Line}");
                if (SamePair(p, q) || !Plane(rooms, p).Equals(Plane(rooms, q))) continue;
                if (p.From <= q.To && q.From <= p.To && p.Bottom <= q.Top && q.Bottom <= p.Top)
                    Error(p.Line, $"door overlaps or touches the door on line {q.Line}");
            }
        if (startName is null) Error(lines.Length, "no start");
        else
        {
            startRoom = RoomIndex(startName);
            if (startRoom < 0) Error(startLine, $"start: no room '{startName}'");
            else
            {
                var r = rooms[startRoom];
                if (startX < r.X0 + Margin || startX > r.X1 - Margin || startZ < r.Z0 + Margin || startZ > r.Z1 - Margin)
                    Error(startLine, $"start: ({startX}, {startZ}) is not {Margin} inside room '{r.Name}'");
            }
        }
        if (errors.Count > 0) return new(null, errors, rooms, doors, colours, startRoom, startX, startZ, startYaw, eye, 0, 0, textures);

        var image = Pack(rooms, doors, colours, textures, eye, startRoom, startX, startZ, startYaw, errors, file, out var vertices, out var faces);
        return new(errors.Count == 0 ? image : null, errors, rooms, doors, colours, startRoom, startX, startZ, startYaw, eye, vertices, faces, textures);
    }

    private static bool SamePair(E3dDoor p, E3dDoor q) => (p.RoomA == q.RoomA && p.RoomB == q.RoomB) || (p.RoomA == q.RoomB && p.RoomB == q.RoomA);

    private static (int Axis, int At) Plane(IReadOnlyList<E3dRoom> rooms, E3dDoor door) => SharedWall(rooms[door.RoomA], rooms[door.RoomB])!.Value;

    /// <summary>The plane two rooms share (axis 0 x, 2 z, and where), when they touch there with some length.</summary>
    private static (int Axis, int At)? SharedWall(E3dRoom a, E3dRoom b)
    {
        if (Overlap(a.Y0, a.Y1, b.Y0, b.Y1) <= 0) return null;
        if ((a.X1 == b.X0 || b.X1 == a.X0) && Overlap(a.Z0, a.Z1, b.Z0, b.Z1) > 0) return (0, a.X1 == b.X0 ? a.X1 : a.X0);
        if ((a.Z1 == b.Z0 || b.Z1 == a.Z0) && Overlap(a.X0, a.X1, b.X0, b.X1) > 0) return (2, a.Z1 == b.Z0 ? a.Z1 : a.Z0);
        return null;
    }

    private static int Overlap(int a0, int a1, int b0, int b1) => Math.Min(a1, b1) - Math.Max(a0, b0);

    /// <summary>A texture's 32 x 32 texels from its statement (and, for rows, the 32 lines after it).</summary>
    private static byte[] Texture(string[] words, string[]? rows, int line, List<(string Name, byte R, byte G, byte B)> colours)
    {
        const int size = TextureSize;
        var texels = new byte[size * size];
        byte Colour(string name)
        {
            var index = colours.FindIndex(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new FormatException($"no colour '{name}' (define it with 'colour' first)");
            return (byte)(index + 1);
        }
        // A darker shade of a colour for the patterns, added to the palette once as "<colour>~dark".
        byte Darker(byte index)
        {
            var (name, r, g, b) = colours[index - 1];
            var dark = name + "~dark";
            var found = colours.FindIndex(c => c.Name.Equals(dark, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) return (byte)(found + 1);
            if (colours.Count == MaxColours) throw new FormatException($"more than {MaxColours} colours with the textures' shades");
            colours.Add((dark, (byte)(r * 3 / 4), (byte)(g * 3 / 4), (byte)(b * 3 / 4)));
            return (byte)colours.Count;
        }
        int Size(int at, int fallback)
        {
            if (words.Length <= at) return fallback;
            var value = Number(words[at], 1, size);
            if (size % value != 0) throw new FormatException($"a pattern size of {value} does not divide {size}");
            return value;
        }
        switch (words[2].ToLowerInvariant())
        {
            case "bricks":
            {
                if (words.Length != 5) throw new FormatException("texture <name> bricks <brick colour> <mortar colour>");
                byte brick = Colour(words[3]), mortar = Colour(words[4]), shade = Darker(brick);
                for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                    {
                        var course = y / 8;
                        var along = x + (course % 2) * 8;
                        texels[y * size + x] = y % 8 == 7 || along % 16 == 15 ? mortar : (along / 16 + course) % 2 == 0 ? brick : shade;
                    }
                break;
            }
            case "checks": case "stripes":
            {
                if (words.Length is not (5 or 6)) throw new FormatException($"texture <name> {words[2]} <colour> <colour> [<size>]");
                byte a = Colour(words[3]), b = Colour(words[4]);
                var cell = Size(5, words[2].Equals("checks", StringComparison.OrdinalIgnoreCase) ? 8 : 4);
                var checks = words[2].Equals("checks", StringComparison.OrdinalIgnoreCase);
                for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                        texels[y * size + x] = ((checks ? x / cell : 0) + y / cell) % 2 == 0 ? a : b;
                break;
            }
            case "rows":
            {
                var key = new Dictionary<char, byte>();
                foreach (var pair in words.Skip(3))
                {
                    if (pair.Length < 3 || pair[1] != '=') throw new FormatException($"'{pair}': a row key is <char>=<colour>");
                    key[pair[0]] = Colour(pair[2..]);
                }
                if (key.Count == 0) throw new FormatException("texture rows: no key (<char>=<colour> ...)");
                for (var y = 0; y < size; y++)
                {
                    var row = rows![y].Trim();
                    if (row.Length != size) throw new FormatException($"texture row {y + 1} (line {line + y + 1}) has {row.Length} characters, not {size}");
                    for (var x = 0; x < size; x++)
                        texels[y * size + x] = key.TryGetValue(row[x], out var value) ? value
                            : throw new FormatException($"texture row {y + 1} (line {line + y + 1}): '{row[x]}' is not in the key");
                }
                break;
            }
            default: throw new FormatException($"texture: unknown pattern '{words[2]}' (bricks, checks, stripes, rows)");
        }
        return texels;
    }

    private static E3dRoom Room(string[] words, int line, List<(string Name, byte R, byte G, byte B)> colours, List<E3dTexture> textures)
    {
        if (words.Length < 2) throw new FormatException("room <name> x <x0> <x1> z <z0> <z1> [y <floor> <ceiling>] walls <colour> ...");
        int? x0 = null, x1 = null, z0 = null, z1 = null;
        int y0 = 0, y1 = 256;
        var faces = new int?[6];
        var faceTextures = new int[6];
        var texture = 0;
        for (var i = 2; i < words.Length;)
        {
            var key = words[i].ToLowerInvariant();
            switch (key)
            {
                case "x": case "y": case "z":
                {
                    if (i + 2 >= words.Length) throw new FormatException($"'{key}' needs two numbers");
                    var max = key == "y" ? MaxY : MaxXZ;
                    var a = Number(words[i + 1], 0, max); var b = Number(words[i + 2], 0, max);
                    if (a >= b) throw new FormatException($"'{key}': {a} is not less than {b}");
                    if (key == "x") (x0, x1) = (a, b); else if (key == "z") (z0, z1) = (a, b); else (y0, y1) = (a, b);
                    i += 3;
                    break;
                }
                case "walls": case "floor": case "ceiling": case "west": case "east": case "south": case "north":
                {
                    if (i + 1 >= words.Length) throw new FormatException($"'{key}' needs a colour");
                    var parts = words[i + 1].Split(':');
                    if (parts.Length > 2) throw new FormatException($"'{words[i + 1]}': a face is <colour> or <colour>:<texture>");
                    var index = colours.FindIndex(c => c.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
                    if (index < 0) throw new FormatException($"no colour '{parts[0]}' (define it with 'colour' first)");
                    var value = index + 1;
                    texture = 0;
                    if (parts.Length == 2)
                    {
                        var t = textures.FindIndex(x => x.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
                        if (t < 0) throw new FormatException($"no texture '{parts[1]}' (define it with 'texture' first)");
                        texture = t + 1;
                    }
                    switch (key)
                    {
                        case "walls":
                            for (var f = 2; f < 6; f++)
                                if (faces[f] is null) { faces[f] = value; faceTextures[f] = texture; }
                            break;
                        case "floor": faces[0] = value; faceTextures[0] = texture; break;
                        case "ceiling": faces[1] = value; faceTextures[1] = texture; break;
                        case "west": faces[2] = value; faceTextures[2] = texture; break;
                        case "east": faces[3] = value; faceTextures[3] = texture; break;
                        case "south": faces[4] = value; faceTextures[4] = texture; break;
                        case "north": faces[5] = value; faceTextures[5] = texture; break;
                    }
                    i += 2;
                    break;
                }
                default: throw new FormatException($"room: unknown word '{words[i]}' (x, y, z, walls, floor, ceiling, west, east, south, north)");
            }
        }
        if (x0 is null || z0 is null) throw new FormatException("room: needs x and z");
        var names = new[] { "floor", "ceiling", "west", "east", "south", "north" };
        for (var f = 0; f < 6; f++)
            if (faces[f] is null) throw new FormatException($"room '{words[1]}': no colour for its {names[f]}");
        return new(words[1], x0.Value, y0, z0!.Value, x1!.Value, y1, z1!.Value, faces.Select(f => (byte)f!.Value).ToArray(),
            faceTextures.Select(t => (byte)t).ToArray(), line);
    }

    private static void Need(string[] words, int count)
    {
        if (words.Length != count) throw new FormatException($"'{words[0]}' takes {count - 1} values");
    }

    private static int Number(string word, int min, int max)
    {
        if (!int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) throw new FormatException($"'{word}' is not a number");
        if (value < min || value > max) throw new FormatException($"{value} is outside {min}..{max}");
        return value;
    }

    private sealed record Face(int Cell, int Flags, int Colour, int Plane, List<(int X, int Y, int Z)> Corners, int[]? Box);

    private static byte[]? Pack(List<E3dRoom> rooms, List<E3dDoor> doors, List<(string Name, byte R, byte G, byte B)> colours,
        List<E3dTexture> textures, int eye, int startRoom, int startX, int startZ, int startYaw, List<string> errors, string file, out int vertexCount, out int faceCount)
    {
        var faces = new List<Face>();
        for (var c = 0; c < rooms.Count; c++)
        {
            var r = rooms[c];
            // floor (inside +y), ceiling (inside -y)
            faces.Add(new(c, 1 | 4 | r.Textures[0] << 3, r.Colours[0], r.Y0, [(r.X0, r.Y0, r.Z0), (r.X1, r.Y0, r.Z0), (r.X1, r.Y0, r.Z1), (r.X0, r.Y0, r.Z1)], null));
            faces.Add(new(c, 1 | r.Textures[1] << 3, r.Colours[1], r.Y1, [(r.X0, r.Y1, r.Z0), (r.X1, r.Y1, r.Z0), (r.X1, r.Y1, r.Z1), (r.X0, r.Y1, r.Z1)], null));
            // walls: west x0 (inside +x), east x1 (inside -x), south z0 (inside +z), north z1 (inside -z)
            Wall(faces, doors, rooms, c, axis: 0, at: r.X0, inward: true, r.Colours[2], r.Textures[2]);
            Wall(faces, doors, rooms, c, axis: 0, at: r.X1, inward: false, r.Colours[3], r.Textures[3]);
            Wall(faces, doors, rooms, c, axis: 2, at: r.Z0, inward: true, r.Colours[4], r.Textures[4]);
            Wall(faces, doors, rooms, c, axis: 2, at: r.Z1, inward: false, r.Colours[5], r.Textures[5]);
        }
        // Every corner that lies on a face's edge goes into that edge.
        var all = faces.SelectMany(f => f.Corners).Distinct().ToList();
        foreach (var face in faces)
        {
            var corners = face.Corners;
            var result = new List<(int X, int Y, int Z)>();
            for (var i = 0; i < corners.Count; i++)
            {
                var p = corners[i]; var q = corners[(i + 1) % corners.Count];
                result.Add(p);
                result.AddRange(all.Where(v => Between(p, q, v)).OrderBy(v => Math.Abs(v.X - p.X) + Math.Abs(v.Y - p.Y) + Math.Abs(v.Z - p.Z)));
            }
            corners.Clear();
            corners.AddRange(result);
            if (corners.Count > MaxCorners)
                errors.Add($"{file}:{rooms[face.Cell].Line}: room '{rooms[face.Cell].Name}': a face has {corners.Count} corners (at most {MaxCorners}): fewer doors on its walls");
        }
        var vertices = faces.SelectMany(f => f.Corners).Distinct().ToList();
        vertexCount = vertices.Count; faceCount = faces.Count;
        if (vertices.Count > MaxVertices) errors.Add($"{file}:1: {vertices.Count} corners (at most {MaxVertices})");
        if (errors.Count > 0) return null;
        var index = vertices.Select((v, i) => (v, i)).ToDictionary(p => p.v, p => p.i);

        var bytes = new List<byte>(new byte[HeaderBytes]);
        var vertexOffset = bytes.Count;
        foreach (var v in vertices) { Word(bytes, v.X); Word(bytes, v.Y); Word(bytes, v.Z); }
        var cellOffset = bytes.Count;
        bytes.AddRange(new byte[rooms.Count * CellBytes]);
        for (var c = 0; c < rooms.Count; c++)
        {
            var r = rooms[c];
            var at = cellOffset + c * CellBytes;
            var own = faces.Where(f => f.Cell == c).ToList();
            var record = new List<byte>();
            Word(record, r.X0); Word(record, r.Y0); Word(record, r.Z0); Word(record, r.X1); Word(record, r.Y1); Word(record, r.Z1);
            Word(record, bytes.Count); record.Add((byte)own.Count); record.Add(0);
            for (var i = 0; i < CellBytes; i++) bytes[at + i] = record[i];
            foreach (var f in own)
            {
                bytes.Add((byte)f.Flags); bytes.Add((byte)f.Colour); Word(bytes, f.Plane); bytes.Add((byte)f.Corners.Count);
                foreach (var corner in f.Corners) bytes.Add((byte)index[corner]);
                if (f.Box is { } box) foreach (var value in box) Word(bytes, value);
            }
        }
        var paletteOffset = bytes.Count;
        bytes.Add((byte)colours.Count);
        for (var i = 0; i < colours.Count; i++) { bytes.Add((byte)(i + 1)); bytes.Add(colours[i].R); bytes.Add(colours[i].G); bytes.Add(colours[i].B); }
        if (bytes.Count > MaxBytes) { errors.Add($"{file}:1: the world is {bytes.Count} bytes (at most {MaxBytes}, its textures apart)"); return null; }
        // The textures: their count, then row by row (the top row first) each texture's 32 texels in turn, so each
        // row goes to the units in one piece (0x2000 + 256 x row, the textures side by side).
        var textureOffset = 0;
        if (textures.Count > 0)
        {
            textureOffset = bytes.Count;
            bytes.Add((byte)textures.Count);
            for (var y = 0; y < TextureSize; y++)
                foreach (var texture in textures) bytes.AddRange(texture.Texels.AsSpan(y * TextureSize, TextureSize).ToArray());
        }

        var head = new List<byte> { (byte)'W', (byte)'3', (byte)'D', 1, (byte)vertices.Count, (byte)rooms.Count };
        Word(head, vertexOffset); Word(head, cellOffset); Word(head, paletteOffset); Word(head, bytes.Count); Word(head, eye);
        Word(head, startX); Word(head, startZ); head.Add((byte)startRoom); head.Add((byte)startYaw); Word(head, textureOffset);
        for (var i = 0; i < HeaderBytes; i++) bytes[i] = head[i];
        return bytes.ToArray();
    }

    private static bool Between((int X, int Y, int Z) p, (int X, int Y, int Z) q, (int X, int Y, int Z) v)
    {
        if (v == p || v == q) return false;
        if (p.X != q.X && p.Y == q.Y && p.Z == q.Z) return v.Y == p.Y && v.Z == p.Z && v.X > Math.Min(p.X, q.X) && v.X < Math.Max(p.X, q.X);
        if (p.Y != q.Y && p.X == q.X && p.Z == q.Z) return v.X == p.X && v.Z == p.Z && v.Y > Math.Min(p.Y, q.Y) && v.Y < Math.Max(p.Y, q.Y);
        if (p.Z != q.Z && p.X == q.X && p.Y == q.Y) return v.X == p.X && v.Y == p.Y && v.Z > Math.Min(p.Z, q.Z) && v.Z < Math.Max(p.Z, q.Z);
        return false;
    }

    /// <summary>A wall of room <paramref name="cell"/> in plane <paramref name="axis"/> = <paramref name="at"/>, cut
    /// around its doors: the strips between them full height, under and over each door, and each door a portal.</summary>
    private static void Wall(List<Face> faces, List<E3dDoor> doors, List<E3dRoom> rooms, int cell, int axis, int at, bool inward, int colour, int texture)
    {
        var r = rooms[cell];
        var flags = axis | (inward ? 4 : 0) | texture << 3;
        var (l0, l1) = axis == 0 ? (r.Z0, r.Z1) : (r.X0, r.X1);
        (int X, int Y, int Z) Point(int lateral, int y) => axis == 0 ? (at, y, lateral) : (lateral, y, at);
        void Rect(int a, int b, int y0, int y1, int faceFlags, int value, int[]? box)
        {
            if (a >= b || y0 >= y1) return;
            faces.Add(new(cell, faceFlags, value, at, [Point(a, y0), Point(b, y0), Point(b, y1), Point(a, y1)], box));
        }
        var own = doors.Where(d => (d.RoomA == cell || d.RoomB == cell) && SharedWall(rooms[d.RoomA], rooms[d.RoomB]) is { } w && w.Axis == axis && w.At == at)
            .OrderBy(d => d.From).ToList();
        var previous = l0;
        foreach (var d in own)
        {
            Rect(previous, d.From, r.Y0, r.Y1, flags, colour, null);
            Rect(d.From, d.To, r.Y0, d.Bottom, flags, colour, null);
            Rect(d.From, d.To, d.Top, r.Y1, flags, colour, null);
            var other = d.RoomA == cell ? d.RoomB : d.RoomA;
            var box = axis == 0 ? new[] { at, at, d.Bottom, d.Top, d.From, d.To } : new[] { d.From, d.To, d.Bottom, d.Top, at, at };
            Rect(d.From, d.To, d.Bottom, d.Top, (flags & 7) | 0x80, other, box);
            previous = d.To;
        }
        Rect(previous, l1, r.Y0, r.Y1, flags, colour, null);
    }

    private static void Word(List<byte> bytes, int value) { bytes.Add((byte)value); bytes.Add((byte)(value >> 8)); }
}
