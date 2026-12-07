using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LiveMachine = Hc2000.Machine.Machine;

namespace Hc2000.App.Network.GameLink;

/// <summary>Binary framing and payload codecs for the HC2000 universal game-link service (hc2000-game-link).</summary>
public enum GameLinkMessageType : byte
{
    Hello = 0x01,
    Welcome = 0x02,
    SessionUpdate = 0x03,
    FrameInput = 0x04,
    FrameBundle = 0x05,
    SnapshotRequest = 0x06,
    SnapshotData = 0x07,
    LobbyMessage = 0x08,
    Ping = 0x09,
    Pong = 0x0a,
    Leave = 0x0b,
    DirectoryQuery = 0x0c,
    DirectoryReply = 0x0d,
    DirectoryGoodbye = 0x0e,
    WorldHello = 0x40,
    WorldWelcome = 0x41,
    WorldChunkRequest = 0x42,
    WorldChunkData = 0x43,
    WorldPoseUpdate = 0x44,
    WorldPlayersSnapshot = 0x45,
    WorldBlockEdit = 0x46,
    WorldBlockBroadcast = 0x47,
    WorldLeave = 0x48,
}

public sealed record GameHostMetadata(string Game, string Map, string Name, byte MaxPlayers = GameLinkProtocol.MaxPlayers)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Game);

    public static GameHostMetadata Normalize(string? game, string? map, string? name, byte maxPlayers = GameLinkProtocol.MaxPlayers)
    {
        var g = Clean(game, 16);
        var m = Clean(map, 20);
        var n = Clean(name, 20);
        var max = Math.Clamp(maxPlayers, (byte)1, (byte)8);
        return new(g, m, n, max);
    }

    private static string Clean(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var trimmed = value.Trim();
        var sb = new StringBuilder(Math.Min(trimmed.Length, maxLen));
        foreach (var ch in trimmed)
        {
            if (sb.Length >= maxLen) break;
            if (ch >= 0x20 && ch <= 0x7e) sb.Append(ch);
        }
        return sb.ToString().Trim();
    }
}

public sealed record GameDirectoryWireListing(
    string ServiceId,
    string Address,
    string Game,
    string Map,
    string Name,
    byte Players,
    byte MaxPlayers,
    uint AgeMs);

public sealed record GameDirectoryQuery(
    string ServiceId,
    string ListenAddress,
    long ProbeTicks,
    GameDirectoryWireListing? Hosted,
    IReadOnlyList<string> KnownPeers);

public sealed record GameDirectoryReply(
    string ServiceId,
    string ListenAddress,
    long EchoedProbeTicks,
    IReadOnlyList<GameDirectoryWireListing> Listings,
    IReadOnlyList<string> KnownPeers);

public sealed record GameDirectoryGoodbye(string ServiceId, string ListenAddress);

public sealed record GameDirectoryLanPacket(
    bool IsGoodbye,
    string ServiceId,
    ushort ListenPort,
    GameDirectoryWireListing? Hosted);

public enum GameLinkSnapshotReason : byte
{
    LateJoin = 1,
    Repair = 2,
}

public sealed record GameLinkPlayerInfo(byte Slot, string Name, int RttMs, bool IsAuthority, bool Active);

public sealed record GameLinkWelcome(
    byte Slot,
    long JoinedOrder,
    byte AuthoritySlot,
    byte PlayerCount,
    byte ActiveMask,
    int InputDelayFrames,
    long SessionEpochUtcTicks,
    uint CurrentFrame,
    bool NeedsSnapshot);

public sealed record GameLinkSessionUpdate(
    byte AuthoritySlot,
    byte PlayerCount,
    byte ActiveMask,
    IReadOnlyList<GameLinkPlayerInfo> Players);

public sealed record GameLinkFrameInput(
    uint FrameNumber,
    byte Slot,
    byte[] GuestInput,
    byte SpeedTarget, // 0xFF = unchanged, otherwise (byte)MainCpuSpeed
    bool HasChecksum,
    uint ChecksumFrame,
    ulong Checksum);

public sealed record GameLinkFrameBundle(
    uint FrameNumber,
    byte PlayerCount,
    byte ActiveMask,
    byte AuthoritySlot,
    byte SpeedTarget, // 0xFF = unchanged
    byte[] AllInputs); // 32 bytes (4 * 8)

public sealed record GameLinkSnapshotRequest(
    uint RequestId,
    GameLinkSnapshotReason Reason,
    byte TargetSlot,
    uint AtFrame);

public sealed record GameLinkSnapshotData(
    uint RequestId,
    uint AtFrame,
    byte TargetSlot,
    long SessionEpochUtcTicks,
    byte[] CompressedHcs);

public static class GameLinkProtocol
{
    public const byte ProtocolVersion = 1;
    public const int MaxPlayers = 4;
    public const int InputBytesPerPlayer = 8;
    public const int AllInputsBytes = MaxPlayers * InputBytesPerPlayer;
    public const int MaxWireFrameBytes = 64 * 1024 * 1024; // 64 MiB cap (compressed .hcs snapshots fit easily)
    public const byte SpeedUnchanged = 0xff;

    public static async Task WriteFrameAsync(Stream stream, GameLinkMessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var totalLength = 1 + payload.Length;
        if (totalLength > MaxWireFrameBytes)
            throw new InvalidOperationException($"Game-link frame too large: {totalLength} bytes.");
        if (payload.Length <= 65536)
        {
            // Single write avoids TCP split-header / delayed-ACK stalls on small per-frame lockstep packets.
            var packet = new byte[5 + payload.Length];
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), totalLength);
            packet[4] = (byte)type;
            payload.Span.CopyTo(packet.AsSpan(5));
            await stream.WriteAsync(packet, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return;
        }
        var header = new byte[5];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), totalLength);
        header[4] = (byte)type;
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (!payload.IsEmpty)
            await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<(GameLinkMessageType Type, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
            return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > MaxWireFrameBytes)
            throw new InvalidDataException($"Invalid game-link frame length: {length}.");
        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, ct).ConfigureAwait(false))
            return null;
        var type = (GameLinkMessageType)body[0];
        var payload = new byte[length - 1];
        Buffer.BlockCopy(body, 1, payload, 0, payload.Length);
        return (type, payload);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    public static byte[] EncodeHello(string playerName, string profileName, byte desiredSlot = 0xff)
    {
        var nameBytes = Encoding.UTF8.GetBytes(playerName ?? "Player");
        var profBytes = Encoding.UTF8.GetBytes(profileName ?? "");
        if (nameBytes.Length > 64) nameBytes = nameBytes[..64];
        if (profBytes.Length > 64) profBytes = profBytes[..64];
        var buf = new byte[4 + nameBytes.Length + profBytes.Length];
        buf[0] = ProtocolVersion;
        buf[1] = desiredSlot;
        buf[2] = (byte)nameBytes.Length;
        nameBytes.CopyTo(buf, 3);
        buf[3 + nameBytes.Length] = (byte)profBytes.Length;
        profBytes.CopyTo(buf, 4 + nameBytes.Length);
        return buf;
    }

    public static (byte Version, byte DesiredSlot, string PlayerName, string ProfileName) DecodeHello(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw new InvalidDataException("Hello payload truncated.");
        var version = data[0];
        var desiredSlot = data[1];
        var nameLen = data[2];
        if (data.Length < 4 + nameLen) throw new InvalidDataException("Hello name truncated.");
        var name = Encoding.UTF8.GetString(data.Slice(3, nameLen));
        var profLen = data[3 + nameLen];
        if (data.Length < 4 + nameLen + profLen) throw new InvalidDataException("Hello profile truncated.");
        var profile = Encoding.UTF8.GetString(data.Slice(4 + nameLen, profLen));
        return (version, desiredSlot, name, profile);
    }

    public static byte[] EncodeWelcome(GameLinkWelcome w)
    {
        var buf = new byte[29];
        buf[0] = w.Slot;
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(1, 8), w.JoinedOrder);
        buf[9] = w.AuthoritySlot;
        buf[10] = w.PlayerCount;
        buf[11] = w.ActiveMask;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), w.InputDelayFrames);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(16, 8), w.SessionEpochUtcTicks);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), w.CurrentFrame);
        buf[28] = w.NeedsSnapshot ? (byte)1 : (byte)0;
        return buf;
    }

    public static GameLinkWelcome DecodeWelcome(ReadOnlySpan<byte> data)
    {
        if (data.Length < 29) throw new InvalidDataException("Welcome payload truncated.");
        return new(
            data[0],
            BinaryPrimitives.ReadInt64LittleEndian(data.Slice(1, 8)),
            data[9],
            data[10],
            data[11],
            BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12, 4)),
            BinaryPrimitives.ReadInt64LittleEndian(data.Slice(16, 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4)),
            data[28] != 0);
    }

    public static byte[] EncodeSessionUpdate(GameLinkSessionUpdate u)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(u.AuthoritySlot);
        ms.WriteByte(u.PlayerCount);
        ms.WriteByte(u.ActiveMask);
        ms.WriteByte((byte)u.Players.Count);
        Span<byte> rttBuf = stackalloc byte[4];
        foreach (var p in u.Players)
        {
            ms.WriteByte(p.Slot);
            ms.WriteByte((byte)((p.IsAuthority ? 1 : 0) | (p.Active ? 2 : 0)));
            BinaryPrimitives.WriteInt32LittleEndian(rttBuf, p.RttMs);
            ms.Write(rttBuf);
            var nb = Encoding.UTF8.GetBytes(p.Name);
            if (nb.Length > 64) nb = nb[..64];
            ms.WriteByte((byte)nb.Length);
            ms.Write(nb);
        }
        return ms.ToArray();
    }

    public static GameLinkSessionUpdate DecodeSessionUpdate(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw new InvalidDataException("SessionUpdate truncated.");
        var auth = data[0];
        var count = data[1];
        var mask = data[2];
        var listCount = data[3];
        var pos = 4;
        var list = new List<GameLinkPlayerInfo>(listCount);
        for (var i = 0; i < listCount; i++)
        {
            if (pos + 7 > data.Length) throw new InvalidDataException("SessionUpdate player truncated.");
            var slot = data[pos++];
            var flags = data[pos++];
            var rtt = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
            pos += 4;
            var nameLen = data[pos++];
            if (pos + nameLen > data.Length) throw new InvalidDataException("SessionUpdate name truncated.");
            var name = Encoding.UTF8.GetString(data.Slice(pos, nameLen));
            pos += nameLen;
            list.Add(new(slot, name, rtt, (flags & 1) != 0, (flags & 2) != 0));
        }
        return new(auth, count, mask, list);
    }

    public static byte[] EncodeFrameInput(GameLinkFrameInput input)
    {
        var buf = new byte[27];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), input.FrameNumber);
        buf[4] = input.Slot;
        input.GuestInput.AsSpan(0, Math.Min(InputBytesPerPlayer, input.GuestInput.Length)).CopyTo(buf.AsSpan(5, InputBytesPerPlayer));
        buf[13] = input.SpeedTarget;
        buf[14] = input.HasChecksum ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(15, 4), input.ChecksumFrame);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(19, 8), input.Checksum);
        return buf;
    }

    public static GameLinkFrameInput DecodeFrameInput(ReadOnlySpan<byte> data)
    {
        if (data.Length < 27) throw new InvalidDataException("FrameInput truncated.");
        var guest = data.Slice(5, InputBytesPerPlayer).ToArray();
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)),
            data[4],
            guest,
            data[13],
            data[14] != 0,
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(15, 4)),
            BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(19, 8)));
    }

    public static byte[] EncodeFrameBundle(GameLinkFrameBundle b)
    {
        var buf = new byte[8 + AllInputsBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), b.FrameNumber);
        buf[4] = b.PlayerCount;
        buf[5] = b.ActiveMask;
        buf[6] = b.AuthoritySlot;
        buf[7] = b.SpeedTarget;
        b.AllInputs.AsSpan(0, AllInputsBytes).CopyTo(buf.AsSpan(8));
        return buf;
    }

    public static GameLinkFrameBundle DecodeFrameBundle(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 + AllInputsBytes) throw new InvalidDataException("FrameBundle truncated.");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)),
            data[4],
            data[5],
            data[6],
            data[7],
            data.Slice(8, AllInputsBytes).ToArray());
    }

    public static byte[] EncodeSnapshotRequest(GameLinkSnapshotRequest r)
    {
        var buf = new byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), r.RequestId);
        buf[4] = (byte)r.Reason;
        buf[5] = r.TargetSlot;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6, 4), r.AtFrame);
        return buf;
    }

    public static GameLinkSnapshotRequest DecodeSnapshotRequest(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10) throw new InvalidDataException("SnapshotRequest truncated.");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)),
            (GameLinkSnapshotReason)data[4],
            data[5],
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(6, 4)));
    }

    public static byte[] EncodeSnapshotData(GameLinkSnapshotData s)
    {
        var buf = new byte[17 + s.CompressedHcs.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), s.RequestId);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), s.AtFrame);
        buf[8] = s.TargetSlot;
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(9, 8), s.SessionEpochUtcTicks);
        s.CompressedHcs.CopyTo(buf, 17);
        return buf;
    }

    public static GameLinkSnapshotData DecodeSnapshotData(ReadOnlySpan<byte> data)
    {
        if (data.Length < 17) throw new InvalidDataException("SnapshotData truncated.");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)),
            data[8],
            BinaryPrimitives.ReadInt64LittleEndian(data.Slice(9, 8)),
            data.Slice(17).ToArray());
    }

    public static byte[] EncodeLobbyMessage(byte senderSlot, ReadOnlySpan<byte> payload)
    {
        var buf = new byte[2 + payload.Length];
        buf[0] = senderSlot;
        buf[1] = (byte)payload.Length;
        payload.CopyTo(buf.AsSpan(2));
        return buf;
    }

    public static (byte SenderSlot, byte[] Payload) DecodeLobbyMessage(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) throw new InvalidDataException("LobbyMessage truncated.");
        var len = data[1];
        if (data.Length < 2 + len) throw new InvalidDataException("LobbyMessage payload truncated.");
        return (data[0], data.Slice(2, len).ToArray());
    }

    public static byte[] EncodePingPong(long ticks)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, ticks);
        return buf;
    }

    public static long DecodePingPong(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) throw new InvalidDataException("PingPong truncated.");
        return BinaryPrimitives.ReadInt64LittleEndian(data);
    }

    private static readonly byte[] LanMagic = [(byte)'H', (byte)'C', (byte)'G', (byte)'D'];
    public const int MaxDirectoryWireListings = 32;
    public const int MaxDirectoryWirePeers = 64;

    private static void WriteShortString(MemoryStream ms, string value, int maxLen = 64)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? "");
        if (bytes.Length > maxLen) bytes = bytes[..maxLen];
        ms.WriteByte((byte)bytes.Length);
        ms.Write(bytes);
    }

    private static string ReadShortString(ReadOnlySpan<byte> data, ref int pos, int maxLen = 64)
    {
        if (pos >= data.Length) throw new InvalidDataException("Directory string length truncated.");
        var len = data[pos++];
        if (len > maxLen || pos + len > data.Length) throw new InvalidDataException("Directory string truncated.");
        var s = Encoding.UTF8.GetString(data.Slice(pos, len));
        pos += len;
        return s;
    }

    private static void WriteWireListing(MemoryStream ms, GameDirectoryWireListing l)
    {
        WriteShortString(ms, l.ServiceId, 32);
        WriteShortString(ms, l.Address, 64);
        WriteShortString(ms, l.Game, 16);
        WriteShortString(ms, l.Map, 20);
        WriteShortString(ms, l.Name, 20);
        ms.WriteByte(l.Players);
        ms.WriteByte(l.MaxPlayers);
        Span<byte> age = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(age, l.AgeMs);
        ms.Write(age);
    }

    private static GameDirectoryWireListing ReadWireListing(ReadOnlySpan<byte> data, ref int pos)
    {
        var sid = ReadShortString(data, ref pos, 32);
        var addr = ReadShortString(data, ref pos, 64);
        var game = ReadShortString(data, ref pos, 16);
        var map = ReadShortString(data, ref pos, 20);
        var name = ReadShortString(data, ref pos, 20);
        if (pos + 6 > data.Length) throw new InvalidDataException("Directory listing truncated.");
        var players = data[pos++];
        var maxPlayers = data[pos++];
        var ageMs = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        return new(sid, addr, game, map, name, players, maxPlayers, ageMs);
    }

    public static byte[] EncodeDirectoryQuery(GameDirectoryQuery q)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(ProtocolVersion);
        WriteShortString(ms, q.ServiceId, 32);
        WriteShortString(ms, q.ListenAddress, 64);
        Span<byte> ticks = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(ticks, q.ProbeTicks);
        ms.Write(ticks);
        ms.WriteByte(q.Hosted is not null ? (byte)1 : (byte)0);
        if (q.Hosted is not null) WriteWireListing(ms, q.Hosted);
        var peerCount = Math.Min(q.KnownPeers.Count, MaxDirectoryWirePeers);
        ms.WriteByte((byte)peerCount);
        for (var i = 0; i < peerCount; i++) WriteShortString(ms, q.KnownPeers[i], 64);
        return ms.ToArray();
    }

    public static GameDirectoryQuery DecodeDirectoryQuery(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) throw new InvalidDataException("DirectoryQuery truncated.");
        var pos = 0;
        var version = data[pos++];
        if (version != ProtocolVersion) throw new InvalidDataException($"Unsupported directory version {version}.");
        var sid = ReadShortString(data, ref pos, 32);
        var addr = ReadShortString(data, ref pos, 64);
        if (pos + 9 > data.Length) throw new InvalidDataException("DirectoryQuery header truncated.");
        var probeTicks = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(pos, 8));
        pos += 8;
        var hasHosted = data[pos++] != 0;
        GameDirectoryWireListing? hosted = hasHosted ? ReadWireListing(data, ref pos) : null;
        if (pos >= data.Length) throw new InvalidDataException("DirectoryQuery peers count truncated.");
        var peerCount = Math.Min((int)data[pos++], MaxDirectoryWirePeers);
        var peers = new List<string>(peerCount);
        for (var i = 0; i < peerCount; i++) peers.Add(ReadShortString(data, ref pos, 64));
        return new(sid, addr, probeTicks, hosted, peers);
    }

    public static byte[] EncodeDirectoryReply(GameDirectoryReply r)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(ProtocolVersion);
        WriteShortString(ms, r.ServiceId, 32);
        WriteShortString(ms, r.ListenAddress, 64);
        Span<byte> ticks = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(ticks, r.EchoedProbeTicks);
        ms.Write(ticks);
        var listCount = Math.Min(r.Listings.Count, MaxDirectoryWireListings);
        ms.WriteByte((byte)listCount);
        for (var i = 0; i < listCount; i++) WriteWireListing(ms, r.Listings[i]);
        var peerCount = Math.Min(r.KnownPeers.Count, MaxDirectoryWirePeers);
        ms.WriteByte((byte)peerCount);
        for (var i = 0; i < peerCount; i++) WriteShortString(ms, r.KnownPeers[i], 64);
        return ms.ToArray();
    }

    public static GameDirectoryReply DecodeDirectoryReply(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) throw new InvalidDataException("DirectoryReply truncated.");
        var pos = 0;
        var version = data[pos++];
        if (version != ProtocolVersion) throw new InvalidDataException($"Unsupported directory version {version}.");
        var sid = ReadShortString(data, ref pos, 32);
        var addr = ReadShortString(data, ref pos, 64);
        if (pos + 9 > data.Length) throw new InvalidDataException("DirectoryReply header truncated.");
        var echoedTicks = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(pos, 8));
        pos += 8;
        var listCount = Math.Min((int)data[pos++], MaxDirectoryWireListings);
        var listings = new List<GameDirectoryWireListing>(listCount);
        for (var i = 0; i < listCount; i++) listings.Add(ReadWireListing(data, ref pos));
        if (pos >= data.Length) throw new InvalidDataException("DirectoryReply peer count truncated.");
        var peerCount = Math.Min((int)data[pos++], MaxDirectoryWirePeers);
        var peers = new List<string>(peerCount);
        for (var i = 0; i < peerCount; i++) peers.Add(ReadShortString(data, ref pos, 64));
        return new(sid, addr, echoedTicks, listings, peers);
    }

    public static byte[] EncodeDirectoryGoodbye(GameDirectoryGoodbye g)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(ProtocolVersion);
        WriteShortString(ms, g.ServiceId, 32);
        WriteShortString(ms, g.ListenAddress, 64);
        return ms.ToArray();
    }

    public static GameDirectoryGoodbye DecodeDirectoryGoodbye(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3) throw new InvalidDataException("DirectoryGoodbye truncated.");
        var pos = 0;
        var version = data[pos++];
        if (version != ProtocolVersion) throw new InvalidDataException($"Unsupported directory version {version}.");
        var sid = ReadShortString(data, ref pos, 32);
        var addr = ReadShortString(data, ref pos, 64);
        return new(sid, addr);
    }

    public static byte[] EncodeLanPacket(GameDirectoryLanPacket pkt)
    {
        using var ms = new MemoryStream();
        ms.Write(LanMagic);
        ms.WriteByte(ProtocolVersion);
        ms.WriteByte(pkt.IsGoodbye ? (byte)2 : (byte)1);
        WriteShortString(ms, pkt.ServiceId, 32);
        Span<byte> port = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(port, pkt.ListenPort);
        ms.Write(port);
        ms.WriteByte(pkt.Hosted is not null ? (byte)1 : (byte)0);
        if (pkt.Hosted is not null) WriteWireListing(ms, pkt.Hosted);
        return ms.ToArray();
    }

    public static bool TryDecodeLanPacket(ReadOnlySpan<byte> data, out GameDirectoryLanPacket? packet)
    {
        packet = null;
        if (data.Length < 10) return false;
        if (!data[..4].SequenceEqual(LanMagic)) return false;
        if (data[4] != ProtocolVersion) return false;
        var kind = data[5];
        if (kind is not (1 or 2)) return false;
        try
        {
            var pos = 6;
            var sid = ReadShortString(data, ref pos, 32);
            if (pos + 3 > data.Length) return false;
            var listenPort = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2));
            pos += 2;
            var hasHosted = data[pos++] != 0;
            GameDirectoryWireListing? hosted = hasHosted ? ReadWireListing(data, ref pos) : null;
            packet = new(kind == 2, sid, listenPort, hosted);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Captures a live machine snapshot through the normal Machine.Save(Stream) path and compresses it
    /// with GZipStream (Fastest) so even 1 GiB paged snapshots travel quickly over the house network.</summary>
    public static byte[] CaptureCompressedSnapshot(LiveMachine machine)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            machine.Save(gzip);
        return compressed.ToArray();
    }

    /// <summary>Restores a compressed .hcs snapshot onto a live machine through the normal Machine.Load(Stream) path.</summary>
    public static void RestoreCompressedSnapshot(LiveMachine machine, byte[] compressedHcs)
    {
        // Use a temporary seekable file stream so 1 GiB paged snapshots don't double-allocate RAM.
        var tempPath = Path.Combine(Path.GetTempPath(), $"hc2000-link-snap-{Guid.NewGuid():N}.hcs");
        try
        {
            using (var src = new MemoryStream(compressedHcs, writable: false))
            using (var gzip = new GZipStream(src, CompressionMode.Decompress))
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1024 * 1024))
            {
                gzip.CopyTo(fs);
                fs.Position = 0;
                machine.Load(fs);
            }
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }
}
