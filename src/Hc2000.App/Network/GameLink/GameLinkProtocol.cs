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
}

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
