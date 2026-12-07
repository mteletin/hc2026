using System.Buffers.Binary;
using System.Text;

namespace Hc2000.App.Network.World;

/// <summary>
/// Atomic binary persistence for authoritative open-world edits (hc2000-open-world).
/// Stores world seed, name, and every player-modified block delta (wx, wy, wz, mat) in a compact
/// HCW1 file on the hosting machine so builds and digs survive server restarts.
/// </summary>
public sealed class WorldPersistence
{
    private const uint Magic = 0x31574348u; // "HCW1"
    private const byte FormatVersion = 1;

    private readonly object gate = new();
    private readonly string? filePath;
    private readonly Dictionary<(int Wx, int Wy, int Wz), byte> edits = new();

    public uint Seed { get; private set; }
    public string WorldName { get; private set; }
    public string? FilePath => filePath;
    public int EditCount { get { lock (gate) return edits.Count; } }

    public WorldPersistence(uint seed, string worldName, string? filePath = null)
    {
        Seed = seed;
        WorldName = string.IsNullOrWhiteSpace(worldName) ? "HC2000 World" : worldName.Trim();
        this.filePath = filePath;
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            LoadFromFileLocked(filePath);
    }

    public void RecordEdit(int wx, int wy, int wz, byte newMat)
    {
        lock (gate)
        {
            edits[(wx, wy, wz)] = newMat;
            if (!string.IsNullOrWhiteSpace(filePath))
                SaveToFileLocked(filePath);
        }
    }

    public IReadOnlyList<(int Wx, int Wy, int Wz, byte Mat)> GetEditsForChunk(short cx, short cz)
    {
        var minX = cx * WorldGenerator.ChunkWidth;
        var maxX = minX + WorldGenerator.ChunkWidth;
        var minZ = cz * WorldGenerator.ChunkDepth;
        var maxZ = minZ + WorldGenerator.ChunkDepth;
        lock (gate)
        {
            List<(int, int, int, byte)> list = [];
            foreach (var ((wx, wy, wz), mat) in edits)
            {
                if (wx >= minX && wx < maxX && wz >= minZ && wz < maxZ)
                    list.Add((wx, wy, wz, mat));
            }
            return list;
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(filePath))
                SaveToFileLocked(filePath);
        }
    }

    private void SaveToFileLocked(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        var nameBytes = Encoding.UTF8.GetBytes(WorldName);
        var nameLen = Math.Min(nameBytes.Length, 64);
        var totalSize = 4 + 1 + 4 + 1 + nameLen + 4 + edits.Count * 10;
        var buf = new byte[totalSize];
        var pos = 0;

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), Magic); pos += 4;
        buf[pos++] = FormatVersion;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), Seed); pos += 4;
        buf[pos++] = (byte)nameLen;
        nameBytes.AsSpan(0, nameLen).CopyTo(buf.AsSpan(pos, nameLen)); pos += nameLen;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(pos, 4), edits.Count); pos += 4;

        foreach (var ((wx, wy, wz), mat) in edits)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(pos, 4), wx); pos += 4;
            buf[pos++] = (byte)wy;
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(pos, 4), wz); pos += 4;
            buf[pos++] = mat;
        }

        var tmp = path + ".tmp." + Environment.ProcessId;
        File.WriteAllBytes(tmp, buf);
        File.Move(tmp, path, overwrite: true);
    }

    private void LoadFromFileLocked(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 14) return;
        var pos = 0;
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
        var version = data[pos++];
        if (magic != Magic || version != FormatVersion) return;

        var savedSeed = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
        int nameLen = data[pos++];
        if (pos + nameLen + 4 > data.Length) return;
        var savedName = Encoding.UTF8.GetString(data, pos, nameLen); pos += nameLen;
        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
        if (count < 0 || pos + count * 10 > data.Length) return;

        Seed = savedSeed;
        if (!string.IsNullOrWhiteSpace(savedName)) WorldName = savedName;
        edits.Clear();
        for (var i = 0; i < count; i++)
        {
            var wx = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
            var wy = data[pos++];
            var wz = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
            var mat = data[pos++];
            edits[(wx, wy, wz)] = mat;
        }
    }

    public static string DefaultWorldFilePath(uint seed, string worldName)
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Hc2000", "Worlds");
        var safe = new StringBuilder();
        foreach (var ch in worldName ?? "")
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') safe.Append(ch);
        if (safe.Length == 0) safe.Append("world");
        if (safe.Length > 24) safe.Length = 24;
        return Path.Combine(baseDir, $"{safe}_{seed:X8}.hcw");
    }
}
