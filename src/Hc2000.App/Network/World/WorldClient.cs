using System.Net.Sockets;
using Hc2000.App.Network.GameLink;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Network.World;

/// <summary>
/// Asynchronous TCP client connecting the World Card's host side to an authoritative <see cref="WorldServer"/>
/// (local or remote). Streams requested chunks, sends player poses, relays digs/builds, and receives live
/// block broadcasts and remote player updates without ever blocking the Z80 emulation thread.
/// </summary>
public sealed class WorldClient : IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource cts = new();
    private TcpClient? tcp;
    private NetworkStream? stream;
    private Task? readLoop;
    private bool disposed;

    public bool Connected => tcp?.Connected == true && !disposed;
    public string RemoteAddress { get; private set; } = "";
    public WorldWelcome? Welcome { get; private set; }

    public event Action<WorldChunkPacket>? ChunkReceived;
    public event Action<WorldBlockBroadcast>? BlockBroadcastReceived;
    public event Action<WorldRemotePlayer[]>? PlayersReceived;
    public event Action? Disconnected;

    public async Task<WorldWelcome> ConnectAsync(string host, int port, string playerName = "Explorer", CancellationToken ct = default)
    {
        if (tcp is not null) throw new InvalidOperationException("WorldClient already connected.");
        var client = new TcpClient { NoDelay = true };
        NetworkStream netStream;
        WorldWelcome welcome;
        try
        {
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            netStream = client.GetStream();
            await GameLinkProtocol.WriteFrameAsync(netStream, GameLinkMessageType.WorldHello, WorldProtocol.EncodeHello(playerName), ct).ConfigureAwait(false);
            var reply = await GameLinkProtocol.ReadFrameAsync(netStream, ct).ConfigureAwait(false);
            if (reply is null || reply.Value.Type != GameLinkMessageType.WorldWelcome)
                throw new IOException("World server rejected connection or is not hosting a world.");
            welcome = WorldProtocol.DecodeWelcome(reply.Value.Payload);
        }
        catch
        {
            // A refused, cancelled or malformed connection leaves no socket behind.
            client.Dispose();
            throw;
        }
        tcp = client;
        stream = netStream;
        RemoteAddress = $"{host}:{port}";
        Welcome = welcome;
        readLoop = Task.Run(() => ReadLoopAsync(netStream, cts.Token));
        return welcome;
    }

    public Task RequestChunksAsync(IReadOnlyList<(short Cx, short Cz)> coords, CancellationToken ct = default) =>
        coords.Count == 0 ? Task.CompletedTask : SendAsync(GameLinkMessageType.WorldChunkRequest, WorldProtocol.EncodeChunkRequest(coords), ct);

    public Task SendPoseAsync(short wx8, short wy8, short wz8, byte yaw, sbyte pitch, CancellationToken ct = default) =>
        SendAsync(GameLinkMessageType.WorldPoseUpdate, WorldProtocol.EncodePoseUpdate(wx8, wy8, wz8, yaw, pitch), ct);

    public Task SendBlockEditAsync(int wx, int wy, int wz, byte newMat, CancellationToken ct = default) =>
        SendAsync(GameLinkMessageType.WorldBlockEdit, WorldProtocol.EncodeBlockEdit(wx, wy, wz, newMat), ct);

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        if (stream is null || disposed) return;
        try { await SendAsync(GameLinkMessageType.WorldLeave, [], ct).ConfigureAwait(false); } catch { }
        try { tcp?.Close(); } catch { }
    }

    private async Task SendAsync(GameLinkMessageType type, byte[] payload, CancellationToken ct)
    {
        var s = stream;
        if (s is null || disposed) return;
        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (stream is not null && !disposed)
                await GameLinkProtocol.WriteFrameAsync(stream, type, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Disconnected; readLoop will fire Disconnected.
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(NetworkStream s, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await GameLinkProtocol.ReadFrameAsync(s, ct).ConfigureAwait(false);
                if (frame is null) break;

                switch (frame.Value.Type)
                {
                    case GameLinkMessageType.WorldChunkData:
                        ChunkReceived?.Invoke(WorldProtocol.DecodeChunkData(frame.Value.Payload));
                        break;
                    case GameLinkMessageType.WorldBlockBroadcast:
                        BlockBroadcastReceived?.Invoke(WorldProtocol.DecodeBlockBroadcast(frame.Value.Payload));
                        break;
                    case GameLinkMessageType.WorldPlayersSnapshot:
                        PlayersReceived?.Invoke(WorldProtocol.DecodePlayersSnapshot(frame.Value.Payload));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            Disconnected?.Invoke();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        cts.Cancel();
        try { tcp?.Dispose(); } catch { }
        if (readLoop is not null)
        {
            try { await readLoop.ConfigureAwait(false); } catch { }
        }
        writeLock.Dispose();
        cts.Dispose();
    }
}
