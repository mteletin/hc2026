using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Hc2000.App.Network.GameLink;

/// <summary>
/// TCP client connecting one emulator instance to a <see cref="GameLinkServer"/> (local in-process or remote
/// over the house network). Measures RTT via Ping/Pong, submits per-frame inputs and periodic checksums, and
/// delivers ordered frame bundles, session updates, snapshot requests and snapshot syncs.
/// </summary>
public sealed class GameLinkClient : IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentQueue<GameLinkFrameBundle> incomingBundles = new();
    private readonly SemaphoreSlim bundleSignal = new(0);

    private TcpClient? tcp;
    private NetworkStream? stream;
    private Task? readLoop;
    private Task? pingLoop;
    private bool disposed;

    public byte Slot { get; private set; } = 0xff;
    public long JoinedOrder { get; private set; }
    public byte AuthoritySlot { get; private set; } = 0xff;
    public bool IsAuthority => Connected && Slot == AuthoritySlot;
    public byte PlayerCount { get; private set; }
    public byte ActiveMask { get; private set; }
    public int InputDelayFrames { get; private set; }
    public DateTime SessionEpochUtc { get; private set; }
    public bool NeedsInitialSnapshot { get; private set; }
    public bool Connected { get; private set; }
    public int RttMs { get; private set; }
    public string RemoteAddress { get; private set; } = "";
    public IReadOnlyList<GameLinkPlayerInfo> Players { get; private set; } = [];

    public event Action<GameLinkSessionUpdate>? SessionUpdated;
    public event Action<GameLinkFrameBundle>? FrameReceived;
    public event Action<GameLinkSnapshotRequest>? SnapshotRequested;
    public event Action<GameLinkSnapshotData>? SnapshotReceived;
    public event Action<byte, byte[]>? LobbyMessageReceived;
    public event Action? Disconnected;

    public async Task<GameLinkWelcome> ConnectAsync(string host, int port, string playerName, string profileName = "", byte desiredSlot = 0xff, CancellationToken ct = default)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
        tcp = client;
        stream = client.GetStream();
        RemoteAddress = $"{host}:{port}";

        var hello = GameLinkProtocol.EncodeHello(playerName, profileName, desiredSlot);
        await GameLinkProtocol.WriteFrameAsync(stream, GameLinkMessageType.Hello, hello, ct).ConfigureAwait(false);

        var reply = await GameLinkProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false)
            ?? throw new IOException("Game-link server closed before Welcome.");
        if (reply.Type != GameLinkMessageType.Welcome)
            throw new InvalidDataException($"Expected Welcome, got {reply.Type}.");

        var welcome = GameLinkProtocol.DecodeWelcome(reply.Payload);
        Slot = welcome.Slot;
        JoinedOrder = welcome.JoinedOrder;
        AuthoritySlot = welcome.AuthoritySlot;
        PlayerCount = welcome.PlayerCount;
        ActiveMask = welcome.ActiveMask;
        InputDelayFrames = welcome.InputDelayFrames;
        SessionEpochUtc = new DateTime(welcome.SessionEpochUtcTicks, DateTimeKind.Utc);
        NeedsInitialSnapshot = welcome.NeedsSnapshot;
        Connected = true;

        readLoop = Task.Run(() => ReadLoopAsync(cts.Token));
        pingLoop = Task.Run(() => PingLoopAsync(cts.Token));
        return welcome;
    }

    public async Task<GameLinkWelcome> ConnectAsync(IPEndPoint endPoint, string playerName, string profileName = "", byte desiredSlot = 0xff, CancellationToken ct = default)
        => await ConnectAsync(endPoint.Address.ToString(), endPoint.Port, playerName, profileName, desiredSlot, ct).ConfigureAwait(false);

    public bool TryDequeueBundle(out GameLinkFrameBundle? bundle) => incomingBundles.TryDequeue(out bundle);

    public async Task<GameLinkFrameBundle> WaitForBundleAsync(CancellationToken ct = default)
    {
        while (true)
        {
            if (incomingBundles.TryDequeue(out var b)) return b;
            await bundleSignal.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task SendInputAsync(uint frameNumber, byte[] guestInput, byte speedTarget = GameLinkProtocol.SpeedUnchanged,
        bool hasChecksum = false, uint checksumFrame = 0, ulong checksum = 0, CancellationToken ct = default)
    {
        var msg = new GameLinkFrameInput(frameNumber, Slot, guestInput, speedTarget, hasChecksum, checksumFrame, checksum);
        await SendAsync(GameLinkMessageType.FrameInput, GameLinkProtocol.EncodeFrameInput(msg), ct).ConfigureAwait(false);
    }

    public async Task SendSnapshotDataAsync(GameLinkSnapshotData data, CancellationToken ct = default)
        => await SendAsync(GameLinkMessageType.SnapshotData, GameLinkProtocol.EncodeSnapshotData(data), ct).ConfigureAwait(false);

    public async Task SendLobbyMessageAsync(byte[] payload, CancellationToken ct = default)
        => await SendAsync(GameLinkMessageType.LobbyMessage, GameLinkProtocol.EncodeLobbyMessage(Slot, payload), ct).ConfigureAwait(false);

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        if (!Connected) return;
        try { await SendAsync(GameLinkMessageType.Leave, [], ct).ConfigureAwait(false); } catch { }
        Connected = false;
    }

    private async Task SendAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
    {
        if (!Connected || stream is null) return;
        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Connected && stream is not null)
                await GameLinkProtocol.WriteFrameAsync(stream, type, payload, ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && stream is not null)
            {
                var frame = await GameLinkProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (frame is null) break;
                var (type, payload) = frame.Value;
                switch (type)
                {
                    case GameLinkMessageType.SessionUpdate:
                        var u = GameLinkProtocol.DecodeSessionUpdate(payload);
                        AuthoritySlot = u.AuthoritySlot;
                        PlayerCount = u.PlayerCount;
                        ActiveMask = u.ActiveMask;
                        Players = u.Players;
                        SessionUpdated?.Invoke(u);
                        break;
                    case GameLinkMessageType.FrameBundle:
                        var b = GameLinkProtocol.DecodeFrameBundle(payload);
                        AuthoritySlot = b.AuthoritySlot;
                        PlayerCount = b.PlayerCount;
                        ActiveMask = b.ActiveMask;
                        incomingBundles.Enqueue(b);
                        bundleSignal.Release();
                        FrameReceived?.Invoke(b);
                        break;
                    case GameLinkMessageType.SnapshotRequest:
                        SnapshotRequested?.Invoke(GameLinkProtocol.DecodeSnapshotRequest(payload));
                        break;
                    case GameLinkMessageType.SnapshotData:
                        var s = GameLinkProtocol.DecodeSnapshotData(payload);
                        SessionEpochUtc = new DateTime(s.SessionEpochUtcTicks, DateTimeKind.Utc);
                        NeedsInitialSnapshot = false;
                        SnapshotReceived?.Invoke(s);
                        break;
                    case GameLinkMessageType.LobbyMessage:
                        var (sender, msg) = GameLinkProtocol.DecodeLobbyMessage(payload);
                        LobbyMessageReceived?.Invoke(sender, msg);
                        break;
                    case GameLinkMessageType.Pong:
                        var sentTicks = GameLinkProtocol.DecodePingPong(payload);
                        var elapsedMs = (Stopwatch.GetTimestamp() - sentTicks) * 1000.0 / Stopwatch.Frequency;
                        RttMs = Math.Max(0, (int)Math.Round(elapsedMs));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            Connected = false;
            Disconnected?.Invoke();
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Connected)
            {
                await SendAsync(GameLinkMessageType.Ping, GameLinkProtocol.EncodePingPong(Stopwatch.GetTimestamp()), ct).ConfigureAwait(false);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        Connected = false;
        cts.Cancel();
        try { tcp?.Dispose(); } catch { }
        if (readLoop is not null) { try { await readLoop.ConfigureAwait(false); } catch { } }
        if (pingLoop is not null) { try { await pingLoop.ConfigureAwait(false); } catch { } }
        writeLock.Dispose();
        bundleSignal.Dispose();
        cts.Dispose();
    }
}
