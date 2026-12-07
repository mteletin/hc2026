using System.Collections.Concurrent;
using System.Net;
using Hc2000.App.Network.GameLink;
using Hc2000.Machine.Expansion;
using LiveMachine = Hc2000.Machine.Machine;

namespace Hc2000.App.Network.World;

/// <summary>
/// Per-emulator host controller for the open-world card (hc2000-open-world).
/// Owns this emulator's in-process <see cref="WorldServer"/> (multiplexed on <see cref="GameLinkServer"/>'s TCP port),
/// advertises hosted worlds in <see cref="GameDirectoryService"/> (Game = "WORLD"), manages the background
/// <see cref="WorldClient"/> streaming with velocity-based fetch-ahead, and stages arriving chunks into unmapped
/// level-store pages on the emulation owner thread so the Z80 never waits on the network or shows a loading screen.
/// </summary>
public sealed class WorldMachineHost : IAsyncDisposable, IDisposable
{
    public const string DirectoryGameId = "WORLD";
    public const int FetchAheadExtraChunks = 2;
    /// <summary>How long a connection to a world server may take before the join gives up.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly GameLinkServer linkServer;
    private readonly GameDirectoryService directory;
    private readonly WorldServer localServer = new();
    private readonly ConcurrentQueue<Action<LiveMachine>> pendingActions = new();
    private readonly object inflightGate = new();
    private readonly HashSet<(short Cx, short Cz)> inflightChunks = new();
    private readonly string playerName;
    // Host, join and leave run one at a time, in the order asked: a LEAVE asked while a JOIN connects waits for it and
    // then ends what it made, and a second JOIN replaces the first client instead of leaking it.
    private readonly SemaphoreSlim sessionGate = new(1, 1);

    private WorldClient? client;
    private bool isHostingLocally;
    private string? customWorldDirectory;
    private bool disposed;

    public WorldServer LocalServer => localServer;
    public WorldClient? Client => client;
    public bool IsConnected => client?.Connected == true;
    public bool IsHostingLocally => isHostingLocally;
    public string LocalAddress => linkServer.AddressText;

    /// <summary>Optional override directory for saved .hcw world files (used by tests and custom workspaces).</summary>
    public string? WorldSaveDirectory
    {
        get => customWorldDirectory;
        set => customWorldDirectory = value;
    }

    public event Action? StateChanged;

    public WorldMachineHost(GameLinkServer linkServer, GameDirectoryService directory, string playerName = "Explorer")
    {
        this.linkServer = linkServer ?? throw new ArgumentNullException(nameof(linkServer));
        this.directory = directory ?? throw new ArgumentNullException(nameof(directory));
        this.playerName = playerName;

        this.linkServer.WorldConnectionHandler = localServer.HandleConnectionAsync;
        localServer.StateChanged += () =>
        {
            if (isHostingLocally && localServer.IsOpen)
                directory.TriggerRefresh();
            StateChanged?.Invoke();
        };
    }

    /// <summary>Binds a live machine's <see cref="ExpansionWorldCard"/> to this host controller.</summary>
    public void BindMachine(LiveMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.WorldCard is not { } card) return;

        card.LocalAddress = LocalAddress;
        card.DirectoryProvider = () => directory.GetDiscoveredGames(gameFilter: DirectoryGameId, includeLocal: true)
            .Select(e => new WorldDirectoryItem(e.Map, e.Name, e.Address, e.Players, e.MaxPlayers, e.PingMs, e.IsLocal))
            .ToArray();

        card.OnHostRequested = (seed, name) =>
        {
            _ = Task.Run(() => HostLocalWorldAsync(seed, name));
        };

        card.OnJoinRequested = address =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(address))
                        await JoinLocalWorldAsync().ConfigureAwait(false);
                    else
                        await JoinWorldAsync(address).ConfigureAwait(false);
                }
                catch
                {
                    // Connection failure leaves card disconnected; guest can retry from menu.
                }
            });
        };

        card.OnLeaveRequested = () =>
        {
            _ = Task.Run(() => LeaveAsync());
        };

        card.OnPoseUpdated = pose =>
        {
            var c = client;
            if (c is null || !c.Connected) return;
            _ = c.SendPoseAsync(pose.Wx8, pose.Wy8, pose.Wz8, pose.Yaw, pose.Pitch);
            RequestMissingAndFetchAheadChunks(card, c, pose);
        };

        card.OnDigRequested = (wx, wy, wz) =>
        {
            var c = client;
            if (c is not null && c.Connected)
                _ = c.SendBlockEditAsync(wx, wy, wz, ExpansionWorldCard.BlockAir);
        };

        card.OnBuildRequested = (wx, wy, wz, mat) =>
        {
            var c = client;
            if (c is not null && c.Connected)
                _ = c.SendBlockEditAsync(wx, wy, wz, mat);
        };
    }

    /// <summary>Starts hosting an authoritative world locally, advertises it via <see cref="GameDirectoryService"/>,
    /// and connects this emulator's client to it.</summary>
    public async Task<WorldWelcome> HostLocalWorldAsync(uint seed, string name = "HC2000 World", string? saveFilePath = null, CancellationToken ct = default)
    {
        await sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { return await HostLocalWorldCoreAsync(seed, name, saveFilePath, ct).ConfigureAwait(false); }
        finally { sessionGate.Release(); }
    }

    private async Task<WorldWelcome> HostLocalWorldCoreAsync(uint seed, string name, string? saveFilePath, CancellationToken ct)
    {
        await LeaveClientOnlyAsync(ct).ConfigureAwait(false);
        var path = saveFilePath ?? (customWorldDirectory is not null
            ? Path.Combine(customWorldDirectory, $"world_{seed:X8}.hcw")
            : WorldPersistence.DefaultWorldFilePath(seed, name));
        localServer.OpenWorld(seed, name, path);
        isHostingLocally = true;
        directory.HostedPlayerCountOverride = () => localServer.IsOpen ? localServer.ConnectedPlayerCount : linkServer.ConnectedPlayerCount;
        directory.SetHostedGame(DirectoryGameId, $"SEED:{localServer.Seed:X8}", localServer.WorldName, (byte)WorldProtocol.MaxPlayers);

        var connectHost = linkServer.ListenEndPoint.Address.Equals(IPAddress.Any) ||
                          linkServer.ListenEndPoint.Address.Equals(IPAddress.IPv6Any)
            ? "127.0.0.1"
            : linkServer.ListenEndPoint.Address.ToString();
        return await ConnectCoreAsync(connectHost, linkServer.ListenEndPoint.Port, hosting: true, ct).ConfigureAwait(false);
    }

    public async Task<WorldWelcome> JoinLocalWorldAsync(CancellationToken ct = default)
    {
        await sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!localServer.IsOpen)
                return await HostLocalWorldCoreAsync(0x48433230u, "HC2000 World", null, ct).ConfigureAwait(false);
            await LeaveClientOnlyAsync(ct).ConfigureAwait(false);
            var connectHost = linkServer.ListenEndPoint.Address.Equals(IPAddress.Any) ||
                              linkServer.ListenEndPoint.Address.Equals(IPAddress.IPv6Any)
                ? "127.0.0.1"
                : linkServer.ListenEndPoint.Address.ToString();
            return await ConnectCoreAsync(connectHost, linkServer.ListenEndPoint.Port, hosting: isHostingLocally, ct).ConfigureAwait(false);
        }
        finally { sessionGate.Release(); }
    }

    public async Task<WorldWelcome> JoinWorldAsync(string address, CancellationToken ct = default)
    {
        if (!GameLinkHost.TryParseAddress(address, out var host, out var port))
            throw new ArgumentException($"Invalid world address '{address}'. Expected host:port.", nameof(address));
        await sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LeaveCoreAsync(ct).ConfigureAwait(false);
            return await ConnectCoreAsync(host, port, hosting: false, ct).ConfigureAwait(false);
        }
        finally { sessionGate.Release(); }
    }

    public Task<WorldWelcome> JoinWorldAsync(string host, int port, CancellationToken ct = default) =>
        JoinWorldAsync($"{host}:{port}", ct);

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        await sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await LeaveCoreAsync(ct).ConfigureAwait(false); }
        finally { sessionGate.Release(); }
    }

    private async Task LeaveCoreAsync(CancellationToken ct)
    {
        await LeaveClientOnlyAsync(ct).ConfigureAwait(false);
        if (isHostingLocally)
        {
            isHostingLocally = false;
            directory.HostedPlayerCountOverride = null;
            directory.ClearHostedGame();
            localServer.CloseWorld();
        }
        StateChanged?.Invoke();
    }

    private async Task LeaveClientOnlyAsync(CancellationToken ct)
    {
        lock (inflightGate) inflightChunks.Clear();
        if (client is { } old)
        {
            client = null;
            await old.LeaveAsync(ct).ConfigureAwait(false);
            await old.DisposeAsync().ConfigureAwait(false);
        }
        pendingActions.Enqueue(m => m.WorldCard?.UpdateConnection(false, false, 0xff, 0, 0, 0, 0, clearChunks: true));
    }

    private async Task<WorldWelcome> ConnectCoreAsync(string host, int port, bool hosting, CancellationToken ct)
    {
        var c = new WorldClient();
        c.ChunkReceived += pkt =>
        {
            // Build full 16 KiB level-store page off the emulation thread so the owner-thread DMA is a single memcpy!
            var page = WorldGenerator.BuildChunkPage(pkt.Cx, pkt.Cz, pkt.Revision, pkt.Voxels8192);
            var flags = page[ExpansionWorldCard.OffsetChunkHeader + 12];
            pendingActions.Enqueue(m =>
            {
                m.WorldCard?.StageIncomingChunk(pkt.Cx, pkt.Cz, pkt.Revision, flags, page);
                lock (inflightGate) inflightChunks.Remove((pkt.Cx, pkt.Cz));
            });
        };
        c.BlockBroadcastReceived += bcast =>
        {
            pendingActions.Enqueue(m =>
            {
                m.WorldCard?.StageBlockEdit(bcast.Wx, bcast.Wy, bcast.Wz, bcast.NewMat, bcast.ChunkRevision);
            });
        };
        c.PlayersReceived += players =>
        {
            pendingActions.Enqueue(m =>
            {
                m.WorldCard?.StagePlayersUpdate(players);
            });
        };
        c.Disconnected += () =>
        {
            lock (inflightGate) inflightChunks.Clear();
            pendingActions.Enqueue(m => m.WorldCard?.UpdateConnection(false, false, 0xff, 0, 0, 0, 0, clearChunks: false));
            StateChanged?.Invoke();
        };

        WorldWelcome welcome;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(ConnectTimeout);
            try { welcome = await c.ConnectAsync(host, port, playerName, timeout.Token).ConfigureAwait(false); }
            catch
            {
                await c.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        client = c;
        lock (inflightGate) inflightChunks.Clear();

        pendingActions.Enqueue(m =>
        {
            if (m.WorldCard is { } card)
            {
                card.UpdateConnection(true, hosting, welcome.PlayerId, welcome.Seed,
                    welcome.SpawnX8, welcome.SpawnY8, welcome.SpawnZ8, clearChunks: true);
                // Immediately prime initial ring chunks around spawn so the very first frames stream in seamlessly!
                var scx = (short)ExpansionWorldCard.FloorDiv16(welcome.SpawnX8 >> 3);
                var scz = (short)ExpansionWorldCard.FloorDiv16(welcome.SpawnZ8 >> 3);
                RequestMissingAndFetchAheadChunks(card, c, new WorldPoseReport(
                    welcome.SpawnX8, welcome.SpawnY8, welcome.SpawnZ8, 0, 0, 0, 0, scx, scz));
            }
        });
        StateChanged?.Invoke();
        return welcome;
    }

    /// <summary>Computes missing chunks in the active 9x9 ring plus velocity-biased fetch-ahead chunks, sorted nearest first.</summary>
    private void RequestMissingAndFetchAheadChunks(ExpansionWorldCard card, WorldClient c, WorldPoseReport pose)
    {
        var candidates = new List<(short Cx, short Cz, int Priority)>();
        var aheadX = Math.Sign(pose.Vx) * FetchAheadExtraChunks;
        var aheadZ = Math.Sign(pose.Vz) * FetchAheadExtraChunks;

        var minDx = -ExpansionWorldCard.RingRadius + Math.Min(0, aheadX);
        var maxDx = ExpansionWorldCard.RingRadius + Math.Max(0, aheadX);
        var minDz = -ExpansionWorldCard.RingRadius + Math.Min(0, aheadZ);
        var maxDz = ExpansionWorldCard.RingRadius + Math.Max(0, aheadZ);

        lock (inflightGate)
        {
            for (var dz = minDz; dz <= maxDz; dz++)
            {
                for (var dx = minDx; dx <= maxDx; dx++)
                {
                    var cx = (short)(pose.CenterCx + dx);
                    var cz = (short)(pose.CenterCz + dz);
                    var key = (cx, cz);
                    if (card.HasChunkResidentOrStaged(cx, cz) || inflightChunks.Contains(key))
                        continue;

                    // Prioritize center + forward direction of travel first.
                    var distSq = dx * dx + dz * dz;
                    var dot = dx * Math.Sign(pose.Vx) + dz * Math.Sign(pose.Vz);
                    var priority = distSq * 4 - dot * 3;
                    candidates.Add((cx, cz, priority));
                }
            }

            if (candidates.Count == 0) return;
            candidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));

            var batch = new List<(short Cx, short Cz)>(Math.Min(candidates.Count, 32));
            foreach (var (cx, cz, _) in candidates)
            {
                if (batch.Count >= 32) break;
                inflightChunks.Add((cx, cz));
                batch.Add((cx, cz));
            }

            if (batch.Count > 0)
            {
                card.SetStreaming(true);
                _ = c.RequestChunksAsync(batch);
            }
        }
    }

    /// <summary>Drains queued host-to-machine DMA chunk staging and updates on the emulation owner thread.</summary>
    public void PumpMachineBoundary(LiveMachine machine)
    {
        while (pendingActions.TryDequeue(out var action))
            action(machine);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await LeaveAsync().ConfigureAwait(false);
        await localServer.DisposeAsync().ConfigureAwait(false);
    }
}
