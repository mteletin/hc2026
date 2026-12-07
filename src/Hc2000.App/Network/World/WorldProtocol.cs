using System.Buffers.Binary;
using System.Text;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Network.World;

public sealed record WorldWelcome(
    byte PlayerId,
    uint Seed,
    short SpawnX8,
    short SpawnY8,
    short SpawnZ8,
    string WorldName,
    byte PlayerCount);

public sealed record WorldChunkPacket(
    short Cx,
    short Cz,
    uint Revision,
    byte[] Voxels8192);

public sealed record WorldBlockBroadcast(
    int Wx,
    int Wy,
    int Wz,
    byte NewMat,
    uint ChunkRevision,
    byte ActorPlayerId);

/// <summary>Binary payload codecs and RLE chunk compression for the authoritative open-world protocol
/// (multiplexed over GameLinkServer TCP framing via message types 0x40..0x48).</summary>
public static class WorldProtocol
{
    public const byte ProtocolVersion = 1;
    public const int MaxPlayers = ExpansionWorldCard.MaxPlayers;

    public static byte[] EncodeHello(string playerName)
    {
        var nameBytes = Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(playerName) ? "Explorer" : playerName.Trim());
        var len = Math.Min(nameBytes.Length, 24);
        var buf = new byte[2 + len];
        buf[0] = ProtocolVersion;
        buf[1] = (byte)len;
        nameBytes.AsSpan(0, len).CopyTo(buf.AsSpan(2));
        return buf;
    }

    public static (byte Version, string PlayerName) DecodeHello(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return (0, "Explorer");
        var version = data[0];
        var len = Math.Min((int)data[1], data.Length - 2);
        var name = Encoding.UTF8.GetString(data.Slice(2, len));
        return (version, string.IsNullOrWhiteSpace(name) ? "Explorer" : name);
    }

    public static byte[] EncodeWelcome(WorldWelcome w)
    {
        var nameBytes = Encoding.UTF8.GetBytes(w.WorldName ?? "HC2000 World");
        var len = Math.Min(nameBytes.Length, 32);
        var buf = new byte[13 + len];
        buf[0] = w.PlayerId;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1, 4), w.Seed);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(5, 2), w.SpawnX8);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(7, 2), w.SpawnY8);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(9, 2), w.SpawnZ8);
        buf[11] = w.PlayerCount;
        buf[12] = (byte)len;
        nameBytes.AsSpan(0, len).CopyTo(buf.AsSpan(13));
        return buf;
    }

    public static WorldWelcome DecodeWelcome(ReadOnlySpan<byte> data)
    {
        var playerId = data[0];
        var seed = BinaryPrimitives.ReadUInt32LittleEndian(data[1..5]);
        var sx8 = BinaryPrimitives.ReadInt16LittleEndian(data[5..7]);
        var sy8 = BinaryPrimitives.ReadInt16LittleEndian(data[7..9]);
        var sz8 = BinaryPrimitives.ReadInt16LittleEndian(data[9..11]);
        var count = data[11];
        var len = Math.Min((int)data[12], data.Length - 13);
        var name = Encoding.UTF8.GetString(data.Slice(13, len));
        return new(playerId, seed, sx8, sy8, sz8, name, count);
    }

    public static byte[] EncodeChunkRequest(IReadOnlyList<(short Cx, short Cz)> coords)
    {
        var count = Math.Min(coords.Count, 128);
        var buf = new byte[2 + count * 4];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), (ushort)count);
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(2 + i * 4, 2), coords[i].Cx);
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(4 + i * 4, 2), coords[i].Cz);
        }
        return buf;
    }

    public static List<(short Cx, short Cz)> DecodeChunkRequest(ReadOnlySpan<byte> data)
    {
        var list = new List<(short, short)>();
        if (data.Length < 2) return list;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[0..2]);
        count = Math.Min(count, (data.Length - 2) / 4);
        for (var i = 0; i < count; i++)
        {
            var cx = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(2 + i * 4, 2));
            var cz = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(4 + i * 4, 2));
            list.Add((cx, cz));
        }
        return list;
    }

    public static byte[] EncodeChunkData(short cx, short cz, uint revision, ReadOnlySpan<byte> voxels8192)
    {
        var rle = CompressRle(voxels8192);
        var buf = new byte[8 + rle.Length];
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(0, 2), cx);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(2, 2), cz);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), revision);
        rle.CopyTo(buf.AsSpan(8));
        return buf;
    }

    public static WorldChunkPacket DecodeChunkData(ReadOnlySpan<byte> data)
    {
        var cx = BinaryPrimitives.ReadInt16LittleEndian(data[0..2]);
        var cz = BinaryPrimitives.ReadInt16LittleEndian(data[2..4]);
        var rev = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        var voxels = DecompressRle(data[8..], WorldGenerator.ChunkVoxelBytes);
        return new(cx, cz, rev, voxels);
    }

    public static byte[] EncodePoseUpdate(short wx8, short wy8, short wz8, byte yaw, sbyte pitch)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(0, 2), wx8);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(2, 2), wy8);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(4, 2), wz8);
        buf[6] = yaw;
        buf[7] = unchecked((byte)pitch);
        return buf;
    }

    public static (short Wx8, short Wy8, short Wz8, byte Yaw, sbyte Pitch) DecodePoseUpdate(ReadOnlySpan<byte> data) =>
    (
        BinaryPrimitives.ReadInt16LittleEndian(data[0..2]),
        BinaryPrimitives.ReadInt16LittleEndian(data[2..4]),
        BinaryPrimitives.ReadInt16LittleEndian(data[4..6]),
        data[6],
        unchecked((sbyte)data[7])
    );

    public static byte[] EncodePlayersSnapshot(IReadOnlyList<WorldRemotePlayer> players)
    {
        using var ms = new MemoryStream(128);
        var count = Math.Min(players.Count, MaxPlayers);
        ms.WriteByte((byte)count);
        Span<byte> tmp = stackalloc byte[10];
        for (var i = 0; i < count; i++)
        {
            var p = players[i];
            var nameBytes = Encoding.UTF8.GetBytes(p.Name ?? "");
            var nlen = Math.Min(nameBytes.Length, 16);
            tmp[0] = p.PlayerId;
            BinaryPrimitives.WriteInt16LittleEndian(tmp[1..3], p.Wx8);
            BinaryPrimitives.WriteInt16LittleEndian(tmp[3..5], p.Wy8);
            BinaryPrimitives.WriteInt16LittleEndian(tmp[5..7], p.Wz8);
            tmp[7] = p.Yaw;
            tmp[8] = unchecked((byte)p.Pitch);
            tmp[9] = (byte)nlen;
            ms.Write(tmp);
            ms.Write(nameBytes, 0, nlen);
        }
        return ms.ToArray();
    }

    public static WorldRemotePlayer[] DecodePlayersSnapshot(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1) return [];
        int count = Math.Min((int)data[0], MaxPlayers);
        var list = new List<WorldRemotePlayer>(count);
        var pos = 1;
        for (var i = 0; i < count && pos + 10 <= data.Length; i++)
        {
            var id = data[pos++];
            var wx8 = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(pos, 2)); pos += 2;
            var wy8 = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(pos, 2)); pos += 2;
            var wz8 = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(pos, 2)); pos += 2;
            var yaw = data[pos++];
            var pitch = unchecked((sbyte)data[pos++]);
            int nlen = Math.Min((int)data[pos++], data.Length - pos);
            var name = Encoding.UTF8.GetString(data.Slice(pos, nlen)); pos += nlen;
            list.Add(new WorldRemotePlayer(id, name, wx8, wy8, wz8, yaw, pitch));
        }
        return list.ToArray();
    }

    public static byte[] EncodeBlockEdit(int wx, int wy, int wz, byte newMat)
    {
        var buf = new byte[10];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), wx);
        buf[4] = (byte)wy;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(5, 4), wz);
        buf[9] = newMat;
        return buf;
    }

    public static (int Wx, int Wy, int Wz, byte NewMat) DecodeBlockEdit(ReadOnlySpan<byte> data) =>
    (
        BinaryPrimitives.ReadInt32LittleEndian(data[0..4]),
        data[4],
        BinaryPrimitives.ReadInt32LittleEndian(data[5..9]),
        data[9]
    );

    public static byte[] EncodeBlockBroadcast(WorldBlockBroadcast b)
    {
        var buf = new byte[15];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), b.Wx);
        buf[4] = (byte)b.Wy;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(5, 4), b.Wz);
        buf[9] = b.NewMat;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(10, 4), b.ChunkRevision);
        buf[14] = b.ActorPlayerId;
        return buf;
    }

    public static WorldBlockBroadcast DecodeBlockBroadcast(ReadOnlySpan<byte> data) => new(
        BinaryPrimitives.ReadInt32LittleEndian(data[0..4]),
        data[4],
        BinaryPrimitives.ReadInt32LittleEndian(data[5..9]),
        data[9],
        BinaryPrimitives.ReadUInt32LittleEndian(data[10..14]),
        data[14]);

    /// <summary>Compact byte-RLE: [count (1..255), value] pairs.</summary>
    public static byte[] CompressRle(ReadOnlySpan<byte> raw)
    {
        using var ms = new MemoryStream(raw.Length / 4 + 16);
        var i = 0;
        while (i < raw.Length)
        {
            var val = raw[i];
            var run = 1;
            while (i + run < raw.Length && raw[i + run] == val && run < 255) run++;
            ms.WriteByte((byte)run);
            ms.WriteByte(val);
            i += run;
        }
        return ms.ToArray();
    }

    public static byte[] DecompressRle(ReadOnlySpan<byte> rle, int expectedBytes)
    {
        var dst = new byte[expectedBytes];
        var outPos = 0;
        for (var i = 0; i + 1 < rle.Length && outPos < expectedBytes; i += 2)
        {
            int run = rle[i];
            byte val = rle[i + 1];
            var n = Math.Min(run, expectedBytes - outPos);
            dst.AsSpan(outPos, n).Fill(val);
            outPos += n;
        }
        return dst;
    }
}
