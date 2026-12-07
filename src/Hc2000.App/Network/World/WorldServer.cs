using System.Net.Sockets;
using Hc2000.App.Network.GameLink;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Network.World;

/// <summary>
/// Authoritative open-world server running inside the emulator's process (hc2000-open-world).
/// Multiplexes on the emulator's <see cref="GameLinkServer"/> listening port so players discover worlds
/// automatically through <see cref="GameDirectoryService"/> and connect directly to the host address.
/// Generates chunks deterministically from the world seed, applies and persists all block builds and digs
/// via <see cref="WorldPersistence"/>, and broadcasts edits and player positions to all connected clients.
/// </summary>
public sealed class WorldServer : IAsyncDisposable, IDisposable
{
    private sealed class ConnectedPlayer
    {
        public byte PlayerId { get; }
        public string Name { get; }
        public TcpClient Tcp { get; }
        public NetworkStream Stream { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public short Wx8 { get; set; }
        public short Wy8 { get; set; }
        public short Wz8 { get; set; }
        public byte Yaw { get; set; }
        public sbyte Pitch { get; set; }
        public bool Disconnected { get; set; }

        public ConnectedPlayer(byte playerId, string name, TcpClient tcp, NetworkStream stream, short sx8, short sy8, short sz8)
        {
            PlayerId = playerId;
            Name = name;
            Tcp = tcp;
            Stream = stream;
            Wx8 = sx8;
            Wy8 = sy8;
            Wz8 = sz8;
        }

        public async Task SendAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
        {
            if (Disconnected) return;
            // A peer that stops reading is dropped after SendTimeout, so it never holds up the others' broadcasts.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(SendTimeout);
            try
            {
                await WriteLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Drop();
                return;
            }
            try
            {
                if (!Disconnected)
                    await GameLinkProtocol.WriteFrameAsync(Stream, type, payload, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                Drop();
            }
            finally
            {
                WriteLock.Release();
            }
        }

        private void Drop()
        {
            Disconnected = true;
            try { Tcp.Close(); } catch { }
        }
    }

    private sealed class ChunkEntry
    {
        public required byte[] Voxels8192 { get; init; }
        public uint Revision { get; set; } = 1;
    }

    /// <summary>How long one frame to one peer may take before that peer is dropped.</summary>
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);
    /// <summary>The most chunks one request asks for (a client asks for 32 at a time).</summary>
    public const int MaxChunksPerRequest = 64;
    /// <summary>Chunks kept generated (8 KiB each); past it the cache starts again, edits coming back from the save.</summary>
    public const int MaxCachedChunks = 4096;

    private readonly object gate = new();
    private readonly ConnectedPlayer?[] players = new ConnectedPlayer?[WorldProtocol.MaxPlayers];
    private readonly Dictionary<(short Cx, short Cz), ChunkEntry> chunks = new();
    private readonly CancellationTokenSource cts = new();

    private WorldPersistence? persistence;
    private uint seed;
    private string worldName = "HC2000 World";
    private short spawnX8;
    private short spawnY8;
    private short spawnZ8;
    private bool isOpen;
    private bool disposed;

    public bool IsOpen { get { lock (gate) return isOpen; } }
    public uint Seed { get { lock (gate) return seed; } }
    public string WorldName { get { lock (gate) return worldName; } }
    public short SpawnX8 { get { lock (gate) return spawnX8; } }
    public short SpawnY8 { get { lock (gate) return spawnY8; } }
    public short SpawnZ8 { get { lock (gate) return spawnZ8; } }
    public string? SaveFilePath { get { lock (gate) return persistence?.FilePath; } }
    public int PersistedEditCount { get { lock (gate) return persistence?.EditCount ?? 0; } }
    public byte ConnectedPlayerCount
    {
        get
        {
            lock (gate)
            {
                byte count = 0;
                foreach (var p in players)
                    if (p is not null && !p.Disconnected) count++;
                return count;
            }
        }
    }

    public event Action? StateChanged;

    /// <summary>Opens (or reloads from <paramref name="saveFilePath"/>) an authoritative world on this server.</summary>
    public void OpenWorld(uint worldSeed, string? name = null, string? saveFilePath = null)
    {
        List<ConnectedPlayer> toClose = [];
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(WorldServer));
            for (var i = 0; i < players.Length; i++)
            {
                if (players[i] is { } p)
                {
                    p.Disconnected = true;
                    toClose.Add(p);
                    players[i] = null;
                }
            }
            chunks.Clear();

            var effectiveName = string.IsNullOrWhiteSpace(name) ? "HC2000 World" : name.Trim();
            var effectivePath = saveFilePath ?? WorldPersistence.DefaultWorldFilePath(worldSeed, effectiveName);
            persistence = new WorldPersistence(worldSeed, effectiveName, effectivePath);
            seed = persistence.Seed;
            worldName = persistence.WorldName;
            (spawnX8, spawnY8, spawnZ8) = WorldGenerator.ComputeSpawnPoint(seed);
            isOpen = true;
        }
        foreach (var p in toClose)
        {
            try { p.Tcp.Dispose(); } catch { }
        }
        StateChanged?.Invoke();
    }

    public void CloseWorld()
    {
        List<ConnectedPlayer> toClose = [];
        lock (gate)
        {
            persistence?.Flush();
            isOpen = false;
            chunks.Clear();
            for (var i = 0; i < players.Length; i++)
            {
                if (players[i] is { } p)
                {
                    p.Disconnected = true;
                    toClose.Add(p);
                    players[i] = null;
                }
            }
        }
        foreach (var p in toClose)
        {
            try { p.Tcp.Dispose(); } catch { }
        }
        StateChanged?.Invoke();
    }

    /// <summary>Reads the authoritative block at world coordinates (wx, wy, wz).</summary>
    public byte GetBlock(int wx, int wy, int wz)
    {
        if (wy is < 0 or >= WorldGenerator.ChunkHeight) return ExpansionWorldCard.BlockAir;
        var cx = (short)ExpansionWorldCard.FloorDiv16(wx);
        var cz = (short)ExpansionWorldCard.FloorDiv16(wz);
        lock (gate)
        {
            if (!isOpen) return ExpansionWorldCard.BlockAir;
            var entry = GetOrGenerateChunkLocked(cx, cz);
            var lx = wx & 15;
            var lz = wz & 15;
            return entry.Voxels8192[(lz << 9) | (lx << 5) | wy];
        }
    }

    /// <summary>Handles a multiplexed incoming WorldHello TCP connection from <see cref="GameLinkServer"/>.</summary>
    public async Task HandleConnectionAsync(TcpClient tcp, NetworkStream stream, byte[] helloPayload, CancellationToken serverCt)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, serverCt);
        var ct = linked.Token;
        ConnectedPlayer? player = null;

        try
        {
            var (version, playerName) = WorldProtocol.DecodeHello(helloPayload);
            if (version != WorldProtocol.ProtocolVersion)
            {
                tcp.Dispose();
                return;
            }

            WorldWelcome welcome;
            WorldRemotePlayer[] snapshot;
            lock (gate)
            {
                if (!isOpen || disposed)
                {
                    tcp.Dispose();
                    return;
                }
                byte id = 0xff;
                for (byte i = 0; i < players.Length; i++)
                {
                    if (players[i] is null) { id = i; break; }
                }
                if (id == 0xff)
                {
                    tcp.Dispose();
                    return;
                }

                var label = string.IsNullOrWhiteSpace(playerName) ? $"Explorer {id + 1}" : playerName;
                player = new ConnectedPlayer(id, label, tcp, stream, spawnX8, spawnY8, spawnZ8);
                players[id] = player;
                snapshot = BuildPlayersSnapshotLocked();
                welcome = new WorldWelcome(id, seed, spawnX8, spawnY8, spawnZ8, worldName, (byte)snapshot.Length);
            }

            await player.SendAsync(GameLinkMessageType.WorldWelcome, WorldProtocol.EncodeWelcome(welcome), ct).ConfigureAwait(false);
            await BroadcastPlayersAsync(snapshot, ct).ConfigureAwait(false);
            StateChanged?.Invoke();

            while (!ct.IsCancellationRequested && !player.Disconnected)
            {
                var frame = await GameLinkProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (frame is null) break;

                switch (frame.Value.Type)
                {
                    case GameLinkMessageType.WorldChunkRequest:
                    {
                        var coords = WorldProtocol.DecodeChunkRequest(frame.Value.Payload);
                        foreach (var (cx, cz) in coords.Take(MaxChunksPerRequest))
                        {
                            byte[] voxelsCopy;
                            uint rev;
                            lock (gate)
                            {
                                if (!isOpen) break;
                                var entry = GetOrGenerateChunkLocked(cx, cz);
                                voxelsCopy = entry.Voxels8192.ToArray();
                                rev = entry.Revision;
                            }
                            var payload = WorldProtocol.EncodeChunkData(cx, cz, rev, voxelsCopy);
                            await player.SendAsync(GameLinkMessageType.WorldChunkData, payload, ct).ConfigureAwait(false);
                        }
                        break;
                    }

                    case GameLinkMessageType.WorldPoseUpdate:
                    {
                        var (wx8, wy8, wz8, yaw, pitch) = WorldProtocol.DecodePoseUpdate(frame.Value.Payload);
                        WorldRemotePlayer[]? playersToSend = null;
                        lock (gate)
                        {
                            var moved = player.Wx8 != wx8 || player.Wy8 != wy8 || player.Wz8 != wz8 ||
                                        player.Yaw != yaw || player.Pitch != pitch;
                            player.Wx8 = wx8;
                            player.Wy8 = wy8;
                            player.Wz8 = wz8;
                            player.Yaw = yaw;
                            player.Pitch = pitch;
                            if (moved) playersToSend = BuildPlayersSnapshotLocked();
                        }
                        if (playersToSend is not null)
                            await BroadcastPlayersAsync(playersToSend, ct).ConfigureAwait(false);
                        break;
                    }

                    case GameLinkMessageType.WorldBlockEdit:
                    {
                        var (wx, wy, wz, newMat) = WorldProtocol.DecodeBlockEdit(frame.Value.Payload);
                        WorldBlockBroadcast? broadcast = null;
                        lock (gate)
                        {
                            if (isOpen && wy is >= 1 and < WorldGenerator.ChunkHeight && newMat <= 15 && newMat != ExpansionWorldCard.BlockBedrock)
                            {
                                var cx = (short)ExpansionWorldCard.FloorDiv16(wx);
                                var cz = (short)ExpansionWorldCard.FloorDiv16(wz);
                                var entry = GetOrGenerateChunkLocked(cx, cz);
                                var lx = wx & 15;
                                var lz = wz & 15;
                                var idx = (lz << 9) | (lx << 5) | wy;
                                if (entry.Voxels8192[idx] != ExpansionWorldCard.BlockBedrock)
                                {
                                    entry.Voxels8192[idx] = newMat;
                                    entry.Revision++;
                                    persistence?.RecordEdit(wx, wy, wz, newMat);
                                    broadcast = new WorldBlockBroadcast(wx, wy, wz, newMat, entry.Revision, player.PlayerId);
                                }
                            }
                        }
                        if (broadcast is not null)
                            await BroadcastBlockEditAsync(broadcast, ct).ConfigureAwait(false);
                        break;
                    }

                    case GameLinkMessageType.WorldLeave:
                        player.Disconnected = true;
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Normal disconnect or shutdown.
        }
        finally
        {
            if (player is not null)
            {
                WorldRemotePlayer[] snapshot;
                lock (gate)
                {
                    player.Disconnected = true;
                    if (players[player.PlayerId] == player)
                        players[player.PlayerId] = null;
                    snapshot = BuildPlayersSnapshotLocked();
                }
                try { await BroadcastPlayersAsync(snapshot, CancellationToken.None).ConfigureAwait(false); } catch { }
                StateChanged?.Invoke();
            }
            try { tcp.Dispose(); } catch { }
        }
    }

    private ChunkEntry GetOrGenerateChunkLocked(short cx, short cz)
    {
        if (chunks.TryGetValue((cx, cz), out var existing))
            return existing;

        if (chunks.Count >= MaxCachedChunks)
        {
            // Pristine chunks regenerate the same; edited ones come back with their edits only from a save.
            foreach (var key in chunks.Where(c => persistence is not null || c.Value.Revision == 1).Select(c => c.Key).ToArray())
                chunks.Remove(key);
        }
        var voxels = WorldGenerator.GenerateChunkVoxels(seed, cx, cz);
        uint rev = 1;
        if (persistence is not null)
        {
            var savedEdits = persistence.GetEditsForChunk(cx, cz);
            foreach (var (wx, wy, wz, mat) in savedEdits)
            {
                if (wy is >= 1 and < WorldGenerator.ChunkHeight)
                {
                    var lx = wx & 15;
                    var lz = wz & 15;
                    voxels[(lz << 9) | (lx << 5) | wy] = mat;
                    rev++;
                }
            }
        }
        var entry = new ChunkEntry { Voxels8192 = voxels, Revision = rev };
        chunks[(cx, cz)] = entry;
        return entry;
    }

    private WorldRemotePlayer[] BuildPlayersSnapshotLocked()
    {
        var list = new List<WorldRemotePlayer>();
        foreach (var p in players)
        {
            if (p is not null && !p.Disconnected)
                list.Add(new WorldRemotePlayer(p.PlayerId, p.Name, p.Wx8, p.Wy8, p.Wz8, p.Yaw, p.Pitch));
        }
        return list.ToArray();
    }

    private async Task BroadcastPlayersAsync(WorldRemotePlayer[] snapshot, CancellationToken ct)
    {
        var payload = WorldProtocol.EncodePlayersSnapshot(snapshot);
        ConnectedPlayer[] targets;
        lock (gate) targets = players.Where(p => p is not null && !p.Disconnected).Cast<ConnectedPlayer>().ToArray();
        foreach (var target in targets)
            await target.SendAsync(GameLinkMessageType.WorldPlayersSnapshot, payload, ct).ConfigureAwait(false);
    }

    private async Task BroadcastBlockEditAsync(WorldBlockBroadcast broadcast, CancellationToken ct)
    {
        var payload = WorldProtocol.EncodeBlockBroadcast(broadcast);
        ConnectedPlayer[] targets;
        lock (gate) targets = players.Where(p => p is not null && !p.Disconnected).Cast<ConnectedPlayer>().ToArray();
        foreach (var target in targets)
            await target.SendAsync(GameLinkMessageType.WorldBlockBroadcast, payload, ct).ConfigureAwait(false);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        if (disposed) return ValueTask.CompletedTask;
        disposed = true;
        cts.Cancel();
        CloseWorld();
        cts.Dispose();
        return ValueTask.CompletedTask;
    }
}
