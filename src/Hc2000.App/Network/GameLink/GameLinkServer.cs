using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Hc2000.App.Network.GameLink;

/// <summary>
/// Universal lockstep game-link service (hc2000-game-link). Runs inside the emulator's own App process (always
/// available when the App runs) or standalone headless with no emulator attached. Never simulates any game:
/// gathers every active player's input for each frame, puts them in canonical slot order (0..3), and broadcasts
/// the frame bundle to all players. Tracks the longest-connected player as authority for late-join snapshots and
/// checksum-based drift repair, and hands authority over seamlessly when the authority leaves.
/// </summary>
public sealed class GameLinkServer : IAsyncDisposable, IDisposable
{
    private sealed class ClientPeer
    {
        public byte Slot { get; }
        public long JoinedOrder { get; }
        public string Name { get; }
        public TcpClient Tcp { get; }
        public NetworkStream Stream { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public bool Active { get; set; }
        public bool Repairing { get; set; }
        public int RttMs { get; set; }
        public bool Disconnected { get; set; }

        public ClientPeer(byte slot, long joinedOrder, string name, TcpClient tcp)
        {
            Slot = slot;
            JoinedOrder = joinedOrder;
            Name = name;
            Tcp = tcp;
            Stream = tcp.GetStream();
        }

        public async Task SendAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
        {
            if (Disconnected) return;
            await WriteLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!Disconnected)
                    await GameLinkProtocol.WriteFrameAsync(Stream, type, payload, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                Disconnected = true;
            }
            finally
            {
                WriteLock.Release();
            }
        }
    }

    private sealed class FrameSlotBuffer
    {
        public readonly Dictionary<byte, byte[]> Inputs = new();
        public byte SpeedTarget = GameLinkProtocol.SpeedUnchanged;
    }

    private readonly object gate = new();
    private readonly TcpListener listener;
    private readonly CancellationTokenSource cts = new();
    private readonly ClientPeer?[] peers = new ClientPeer?[GameLinkProtocol.MaxPlayers];
    private readonly Dictionary<uint, FrameSlotBuffer> frameBuffers = new();
    private readonly Dictionary<uint, Dictionary<byte, ulong>> checksumsByFrame = new();
    private readonly Dictionary<uint, (byte TargetSlot, GameLinkSnapshotReason Reason)> pendingSnapshots = new();

    private Task? acceptLoop;
    private long nextJoinedOrder;
    private uint nextSnapshotRequestId;
    private uint nextBroadcastFrame;
    private byte authoritySlot = 0xff;
    private long sessionEpochUtcTicks = DateTime.UtcNow.Ticks;
    private bool started;
    private bool disposed;

    public int InputDelayFrames { get; }
    public int ChecksumIntervalFrames { get; }
    public IPEndPoint ListenEndPoint { get; private set; }
    public string AddressText => $"{(ListenEndPoint.Address.Equals(IPAddress.Any) ? "127.0.0.1" : ListenEndPoint.Address)}:{ListenEndPoint.Port}";

    // Observable diagnostics for tests & UI.
    public int DriftDetectedCount { get; private set; }
    public int RepairsCompletedCount { get; private set; }
    public int LateJoinsCompletedCount { get; private set; }
    public int AuthorityHandoversCount { get; private set; }
    public uint CurrentFrame { get { lock (gate) return nextBroadcastFrame; } }
    public byte AuthoritySlot { get { lock (gate) return authoritySlot; } }

    public event Action<GameLinkSessionUpdate>? SessionChanged;

    public GameLinkServer(IPAddress? bindAddress = null, int port = 0, int inputDelayFrames = 2, int checksumIntervalFrames = 5)
    {
        if (inputDelayFrames < 0 || inputDelayFrames > 16)
            throw new ArgumentOutOfRangeException(nameof(inputDelayFrames));
        if (checksumIntervalFrames < 1)
            throw new ArgumentOutOfRangeException(nameof(checksumIntervalFrames));
        InputDelayFrames = inputDelayFrames;
        ChecksumIntervalFrames = checksumIntervalFrames;
        listener = new TcpListener(bindAddress ?? IPAddress.Loopback, port);
        ListenEndPoint = new IPEndPoint(bindAddress ?? IPAddress.Loopback, port);
    }

    public void Start()
    {
        lock (gate)
        {
            if (started || disposed) return;
            listener.Start();
            ListenEndPoint = (IPEndPoint)listener.LocalEndpoint;
            started = true;
            acceptLoop = Task.Run(() => AcceptLoopAsync(cts.Token));
        }
    }

    public IReadOnlyList<GameLinkPlayerInfo> GetPlayersSnapshot()
    {
        lock (gate) return BuildPlayersLocked();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                tcp.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(tcp, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; }
            catch { tcp?.Dispose(); }
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        ClientPeer? peer = null;
        try
        {
            var stream = tcp.GetStream();
            var first = await GameLinkProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            if (first is null || first.Value.Type != GameLinkMessageType.Hello)
            {
                tcp.Dispose();
                return;
            }
            var (version, desiredSlot, playerName, _) = GameLinkProtocol.DecodeHello(first.Value.Payload);
            if (version != GameLinkProtocol.ProtocolVersion)
            {
                tcp.Dispose();
                return;
            }

            GameLinkWelcome welcome;
            GameLinkSessionUpdate update;
            ClientPeer? authorityForLateJoin = null;
            GameLinkSnapshotRequest? lateJoinReq = null;
            List<GameLinkFrameBundle> initialBundles = [];

            lock (gate)
            {
                byte slot = 0xff;
                if (desiredSlot < GameLinkProtocol.MaxPlayers && peers[desiredSlot] is null)
                    slot = desiredSlot;
                else
                {
                    for (byte i = 0; i < GameLinkProtocol.MaxPlayers; i++)
                        if (peers[i] is null) { slot = i; break; }
                }
                if (slot == 0xff)
                {
                    tcp.Dispose();
                    return;
                }

                var activeBefore = CountActiveLocked();
                if (activeBefore == 0)
                {
                    nextBroadcastFrame = 0;
                    frameBuffers.Clear();
                    checksumsByFrame.Clear();
                    pendingSnapshots.Clear();
                    sessionEpochUtcTicks = DateTime.UtcNow.Ticks;
                }

                var order = ++nextJoinedOrder;
                peer = new ClientPeer(slot, order, string.IsNullOrWhiteSpace(playerName) ? $"Player {slot + 1}" : playerName, tcp);
                var needsSnapshot = activeBefore > 0 && nextBroadcastFrame > 0 && authoritySlot != 0xff && peers[authoritySlot] is { Active: true };
                peer.Active = !needsSnapshot;
                peers[slot] = peer;

                if (authoritySlot == 0xff || peers[authoritySlot] is null)
                    authoritySlot = slot;

                if (needsSnapshot)
                {
                    authorityForLateJoin = peers[authoritySlot];
                    var reqId = ++nextSnapshotRequestId;
                    pendingSnapshots[reqId] = (slot, GameLinkSnapshotReason.LateJoin);
                    lateJoinReq = new GameLinkSnapshotRequest(reqId, GameLinkSnapshotReason.LateJoin, slot, nextBroadcastFrame);
                }

                var count = CountActiveLocked();
                var mask = BuildActiveMaskLocked();
                welcome = new GameLinkWelcome(
                    slot, order, authoritySlot, count, mask,
                    InputDelayFrames, sessionEpochUtcTicks, nextBroadcastFrame, needsSnapshot);
                update = BuildSessionUpdateLocked();
            }

            await peer.SendAsync(GameLinkMessageType.Welcome, GameLinkProtocol.EncodeWelcome(welcome), ct).ConfigureAwait(false);
            await BroadcastAsync(GameLinkMessageType.SessionUpdate, GameLinkProtocol.EncodeSessionUpdate(update), ct).ConfigureAwait(false);
            SessionChanged?.Invoke(update);

            if (lateJoinReq is not null && authorityForLateJoin is not null)
            {
                await authorityForLateJoin.SendAsync(
                    GameLinkMessageType.SnapshotRequest,
                    GameLinkProtocol.EncodeSnapshotRequest(lateJoinReq), ct).ConfigureAwait(false);
            }

            // Main receive loop for this peer.
            while (!ct.IsCancellationRequested && !peer.Disconnected)
            {
                var frame = await GameLinkProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (frame is null) break;
                var (type, payload) = frame.Value;
                switch (type)
                {
                    case GameLinkMessageType.FrameInput:
                        await HandleFrameInputAsync(peer, GameLinkProtocol.DecodeFrameInput(payload), ct).ConfigureAwait(false);
                        break;
                    case GameLinkMessageType.SnapshotData:
                        await HandleSnapshotDataAsync(GameLinkProtocol.DecodeSnapshotData(payload), ct).ConfigureAwait(false);
                        break;
                    case GameLinkMessageType.LobbyMessage:
                        var (_, msgPayload) = GameLinkProtocol.DecodeLobbyMessage(payload);
                        await BroadcastAsync(GameLinkMessageType.LobbyMessage,
                            GameLinkProtocol.EncodeLobbyMessage(peer.Slot, msgPayload), ct).ConfigureAwait(false);
                        break;
                    case GameLinkMessageType.Ping:
                        await peer.SendAsync(GameLinkMessageType.Pong, payload, ct).ConfigureAwait(false);
                        break;
                    case GameLinkMessageType.Leave:
                        return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidDataException)
        {
        }
        finally
        {
            if (peer is not null)
                await HandleDisconnectAsync(peer).ConfigureAwait(false);
            try { tcp.Dispose(); } catch { }
        }
    }

    private async Task HandleFrameInputAsync(ClientPeer peer, GameLinkFrameInput input, CancellationToken ct)
    {
        List<GameLinkFrameBundle> readyBundles = [];
        List<(ClientPeer Authority, GameLinkSnapshotRequest Req)> repairRequests = [];

        lock (gate)
        {
            if (peer.Disconnected || !peer.Active) return;

            if (!frameBuffers.TryGetValue(input.FrameNumber, out var buf))
            {
                buf = new FrameSlotBuffer();
                frameBuffers[input.FrameNumber] = buf;
            }
            buf.Inputs[peer.Slot] = input.GuestInput;
            if (input.SpeedTarget != GameLinkProtocol.SpeedUnchanged)
                buf.SpeedTarget = input.SpeedTarget;

            // Checksum comparison for drift detection.
            if (input.HasChecksum)
            {
                if (!checksumsByFrame.TryGetValue(input.ChecksumFrame, out var map))
                {
                    map = new Dictionary<byte, ulong>();
                    checksumsByFrame[input.ChecksumFrame] = map;
                }
                map[peer.Slot] = input.Checksum;
                CheckDriftLocked(input.ChecksumFrame, map, repairRequests);

                // Prune old checksum frames.
                if (checksumsByFrame.Count > 64)
                {
                    var minKeep = input.ChecksumFrame > 32 ? input.ChecksumFrame - 32 : 0;
                    foreach (var k in checksumsByFrame.Keys.Where(k => k < minKeep).ToArray())
                        checksumsByFrame.Remove(k);
                }
            }

            TryDrainReadyBundlesLocked(readyBundles);
        }

        foreach (var bundle in readyBundles)
            await BroadcastToActiveAsync(GameLinkMessageType.FrameBundle, GameLinkProtocol.EncodeFrameBundle(bundle), ct).ConfigureAwait(false);

        foreach (var (auth, req) in repairRequests)
            await auth.SendAsync(GameLinkMessageType.SnapshotRequest, GameLinkProtocol.EncodeSnapshotRequest(req), ct).ConfigureAwait(false);
    }

    private void CheckDriftLocked(uint frame, Dictionary<byte, ulong> map, List<(ClientPeer Authority, GameLinkSnapshotRequest Req)> repairRequests)
    {
        if (authoritySlot == 0xff || !map.TryGetValue(authoritySlot, out var authChecksum)) return;
        var authPeer = peers[authoritySlot];
        if (authPeer is null || authPeer.Disconnected) return;

        foreach (var (slot, checksum) in map)
        {
            if (slot == authoritySlot || checksum == authChecksum) continue;
            var drifted = peers[slot];
            if (drifted is null || drifted.Disconnected || drifted.Repairing) continue;
            drifted.Repairing = true;
            DriftDetectedCount++;
            var reqId = ++nextSnapshotRequestId;
            pendingSnapshots[reqId] = (slot, GameLinkSnapshotReason.Repair);
            repairRequests.Add((authPeer, new GameLinkSnapshotRequest(reqId, GameLinkSnapshotReason.Repair, slot, nextBroadcastFrame)));
        }
    }

    private void TryDrainReadyBundlesLocked(List<GameLinkFrameBundle> readyBundles)
    {
        while (true)
        {
            var activePeers = GetActiveNonRepairingPeersLocked();
            if (activePeers.Count == 0) break;
            if (!frameBuffers.TryGetValue(nextBroadcastFrame, out var buf)) break;
            var allPresent = true;
            foreach (var p in activePeers)
            {
                if (!buf.Inputs.ContainsKey(p.Slot)) { allPresent = false; break; }
            }
            if (!allPresent) break;

            var allInputs = new byte[GameLinkProtocol.AllInputsBytes];
            foreach (var p in activePeers)
            {
                if (buf.Inputs.TryGetValue(p.Slot, out var bytes))
                    bytes.AsSpan(0, GameLinkProtocol.InputBytesPerPlayer).CopyTo(allInputs.AsSpan(p.Slot * GameLinkProtocol.InputBytesPerPlayer));
            }
            var bundle = new GameLinkFrameBundle(
                nextBroadcastFrame,
                CountActiveLocked(),
                BuildActiveMaskLocked(),
                authoritySlot,
                buf.SpeedTarget,
                allInputs);
            readyBundles.Add(bundle);
            frameBuffers.Remove(nextBroadcastFrame);
            nextBroadcastFrame++;
        }
    }

    private async Task HandleSnapshotDataAsync(GameLinkSnapshotData snap, CancellationToken ct)
    {
        ClientPeer? target = null;
        GameLinkSessionUpdate? update = null;
        lock (gate)
        {
            if (!pendingSnapshots.Remove(snap.RequestId, out var pending)) return;
            target = peers[pending.TargetSlot];
            if (target is null || target.Disconnected) return;

            if (pending.Reason == GameLinkSnapshotReason.LateJoin)
            {
                target.Active = true;
                LateJoinsCompletedCount++;
            }
            else if (pending.Reason == GameLinkSnapshotReason.Repair)
            {
                target.Repairing = false;
                RepairsCompletedCount++;
            }
            update = BuildSessionUpdateLocked();
        }

        if (target is not null)
        {
            await target.SendAsync(GameLinkMessageType.SnapshotData, GameLinkProtocol.EncodeSnapshotData(snap), ct).ConfigureAwait(false);
        }
        if (update is not null)
        {
            await BroadcastAsync(GameLinkMessageType.SessionUpdate, GameLinkProtocol.EncodeSessionUpdate(update), ct).ConfigureAwait(false);
            SessionChanged?.Invoke(update);
        }
    }

    private async Task HandleDisconnectAsync(ClientPeer peer)
    {
        GameLinkSessionUpdate update;
        List<GameLinkFrameBundle> readyBundles = [];
        lock (gate)
        {
            peer.Disconnected = true;
            if (peers[peer.Slot] == peer)
                peers[peer.Slot] = null;

            if (authoritySlot == peer.Slot)
            {
                // Longest-connected remaining active player takes over.
                ClientPeer? nextAuth = null;
                foreach (var p in peers)
                {
                    if (p is null || p.Disconnected || !p.Active) continue;
                    if (nextAuth is null || p.JoinedOrder < nextAuth.JoinedOrder)
                        nextAuth = p;
                }
                if (nextAuth is null)
                {
                    foreach (var p in peers)
                    {
                        if (p is null || p.Disconnected) continue;
                        if (nextAuth is null || p.JoinedOrder < nextAuth.JoinedOrder)
                            nextAuth = p;
                    }
                }
                var newAuth = nextAuth?.Slot ?? 0xff;
                if (newAuth != 0xff && newAuth != authoritySlot)
                    AuthorityHandoversCount++;
                authoritySlot = newAuth;
            }

            if (CountActiveLocked() == 0)
            {
                nextBroadcastFrame = 0;
                frameBuffers.Clear();
                checksumsByFrame.Clear();
                pendingSnapshots.Clear();
            }
            else
            {
                TryDrainReadyBundlesLocked(readyBundles);
            }
            update = BuildSessionUpdateLocked();
        }

        try
        {
            await BroadcastAsync(GameLinkMessageType.SessionUpdate, GameLinkProtocol.EncodeSessionUpdate(update), CancellationToken.None).ConfigureAwait(false);
            foreach (var b in readyBundles)
                await BroadcastToActiveAsync(GameLinkMessageType.FrameBundle, GameLinkProtocol.EncodeFrameBundle(b), CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
        SessionChanged?.Invoke(update);
    }

    private async Task BroadcastAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
    {
        ClientPeer[] snapshot;
        lock (gate) snapshot = peers.Where(p => p is not null && !p.Disconnected).ToArray()!;
        foreach (var p in snapshot)
            await p.SendAsync(type, payload, ct).ConfigureAwait(false);
    }

    private async Task BroadcastToActiveAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
    {
        ClientPeer[] snapshot;
        lock (gate) snapshot = peers.Where(p => p is not null && !p.Disconnected && p.Active && !p.Repairing).ToArray()!;
        foreach (var p in snapshot)
            await p.SendAsync(type, payload, ct).ConfigureAwait(false);
    }

    private List<ClientPeer> GetActiveNonRepairingPeersLocked()
    {
        var list = new List<ClientPeer>(4);
        foreach (var p in peers)
            if (p is not null && !p.Disconnected && p.Active && !p.Repairing)
                list.Add(p);
        return list;
    }

    private byte CountActiveLocked()
    {
        byte c = 0;
        foreach (var p in peers)
            if (p is not null && !p.Disconnected && p.Active) c++;
        return c;
    }

    private byte BuildActiveMaskLocked()
    {
        byte mask = 0;
        foreach (var p in peers)
            if (p is not null && !p.Disconnected && p.Active)
                mask |= (byte)(1 << p.Slot);
        return mask;
    }

    private List<GameLinkPlayerInfo> BuildPlayersLocked()
    {
        var list = new List<GameLinkPlayerInfo>(4);
        foreach (var p in peers)
            if (p is not null && !p.Disconnected)
                list.Add(new(p.Slot, p.Name, p.RttMs, p.Slot == authoritySlot, p.Active));
        return list;
    }

    private GameLinkSessionUpdate BuildSessionUpdateLocked() =>
        new(authoritySlot, CountActiveLocked(), BuildActiveMaskLocked(), BuildPlayersLocked());

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        cts.Cancel();
        try { listener.Stop(); } catch { }
        ClientPeer[] snapshot;
        lock (gate) snapshot = peers.Where(p => p is not null).ToArray()!;
        foreach (var p in snapshot)
        {
            p.Disconnected = true;
            try { p.Tcp.Dispose(); } catch { }
        }
        if (acceptLoop is not null)
        {
            try { await acceptLoop.ConfigureAwait(false); } catch { }
        }
        cts.Dispose();
    }
}
