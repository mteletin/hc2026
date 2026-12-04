using System.Collections.Concurrent;
using System.Net;
using Hc2000.Machine;
using Hc2000.Machine.Expansion;
using LiveMachine = Hc2000.Machine.Machine;

namespace Hc2000.App.Network.GameLink;

/// <summary>
/// Per-App / per-machine host controller for the HC2000 game link (hc2000-game-link).
/// Keeps an always-on in-process <see cref="GameLinkServer"/> so any game that opens the link device (JOIN) is
/// immediately online and reachable by another App with zero setup (playing alone is a session of one).
/// Also supports joining a remote session by host:port, deterministic session clock override on 0x709D,
/// synchronized speed switches, periodic state checksums, late-join snapshots, and drift repair.
/// </summary>
public sealed class GameLinkHost : IAsyncDisposable, IDisposable
{
    private readonly GameLinkServer localServer;
    private readonly ConcurrentQueue<Action<LiveMachine>> pendingActions = new();
    private readonly string playerName;
    private GameLinkClient? client;
    private LiveMachine? boundMachine;
    private Action<byte[]>? externalSnapshotRestorer;
    private uint lastDeliveredFrame;
    private uint lastChecksumFrame;
    private ulong lastChecksum;
    private bool hasLastChecksum;
    private bool onlineByDefaultTriggered;
    private bool disposed;

    public GameLinkServer LocalServer => localServer;
    public string LocalAddress => localServer.AddressText;
    public GameLinkClient? Client => client;
    public bool IsConnected => client?.Connected == true;
    public bool IsHostingLocally { get; private set; }
    public string StatusText { get; private set; } = "Ready (online by default when a game opens the link)";
    public IReadOnlyList<GameLinkPlayerInfo> Players => client?.Players ?? [];
    public byte AuthoritySlot => client?.AuthoritySlot ?? 0xff;
    public byte LocalSlot => client?.Slot ?? 0xff;

    public event Action? StateChanged;

    public GameLinkHost(string playerName = "Player", IPAddress? bindAddress = null, int port = 0, int inputDelayFrames = 2, int checksumIntervalFrames = 5)
    {
        this.playerName = playerName;
        localServer = new GameLinkServer(bindAddress, port, inputDelayFrames, checksumIntervalFrames);
        localServer.Start();
        localServer.SessionChanged += _ => StateChanged?.Invoke();
    }

    /// <summary>Binds a live machine's ExpansionGameLink and HostClockPort to this host controller.
    /// <paramref name="snapshotRestorer"/> replaces an already-running machine with a fresh cold machine loaded
    /// from compressed .hcs bytes (since Machine.Load requires a fresh cold machine).</summary>
    public void BindMachine(LiveMachine machine, Action<byte[]>? snapshotRestorer = null)
    {
        ArgumentNullException.ThrowIfNull(machine);
        boundMachine = machine;
        if (snapshotRestorer is not null) externalSnapshotRestorer = snapshotRestorer;
        if (machine.GameLink is { } link)
        {
            link.LocalAddress = LocalAddress;
            link.OnJoinRequested = () =>
            {
                if (!IsConnected && !onlineByDefaultTriggered)
                {
                    onlineByDefaultTriggered = true;
                    _ = Task.Run(() => JoinLocalSessionAsync());
                }
            };
            link.OnJoinAddressRequested = address =>
            {
                if (string.IsNullOrWhiteSpace(address))
                {
                    onlineByDefaultTriggered = true;
                    _ = Task.Run(() => JoinLocalSessionAsync());
                }
                else
                {
                    onlineByDefaultTriggered = true;
                    _ = Task.Run(async () =>
                    {
                        try { await JoinAsync(address).ConfigureAwait(false); }
                        catch (Exception ex)
                        {
                            StatusText = $"Join failed: {ex.Message}";
                            StateChanged?.Invoke();
                        }
                    });
                }
            };
            link.OnLeaveRequested = () =>
            {
                onlineByDefaultTriggered = false;
                _ = Task.Run(() => LeaveAsync());
            };
            link.OnInputSubmitted = (frame, inputBytes) =>
            {
                var c = client;
                if (c is null || !c.Connected) return;
                var sendChecksum = !link.InputOnlyLockstep && hasLastChecksum && (frame % (uint)localServer.ChecksumIntervalFrames == 0);
                _ = c.SendInputAsync(frame, inputBytes, GameLinkProtocol.SpeedUnchanged, sendChecksum, lastChecksumFrame, lastChecksum);
            };
            link.OnMessageSent = payload =>
            {
                var c = client;
                if (c is not null && c.Connected)
                    _ = c.SendLobbyMessageAsync(payload);
            };
        }
        UpdateMachineClock(machine);
    }

    /// <summary>Starts or attaches to this App's own in-process session (online by default).</summary>
    public async Task<GameLinkWelcome> JoinLocalSessionAsync(CancellationToken ct = default)
    {
        IsHostingLocally = true;
        return await JoinAsync(localServer.ListenEndPoint.Address.ToString(), localServer.ListenEndPoint.Port, ct).ConfigureAwait(false);
    }

    /// <summary>Joins a session at host:port (either another App's in-process service or a headless server).</summary>
    public async Task<GameLinkWelcome> JoinAsync(string address, CancellationToken ct = default)
    {
        if (!TryParseAddress(address, out var host, out var port))
            throw new ArgumentException($"Invalid game-link address '{address}'. Expected host:port.", nameof(address));
        IsHostingLocally = false;
        return await JoinAsync(host, port, ct).ConfigureAwait(false);
    }

    public async Task<GameLinkWelcome> JoinAsync(string host, int port, CancellationToken ct = default)
    {
        await LeaveAsync(ct).ConfigureAwait(false);
        var c = new GameLinkClient();
        c.SessionUpdated += update =>
        {
            pendingActions.Enqueue(m =>
            {
                m.GameLink?.UpdateSession(true, c.Slot, update.PlayerCount, update.ActiveMask, c.IsAuthority, m.GameLink.FrameNumber);
            });
            StatusText = $"Connected to {c.RemoteAddress} · Slot {c.Slot + 1} · {update.PlayerCount} player(s)" + (c.IsAuthority ? " · Authority" : "");
            StateChanged?.Invoke();
        };
        c.FrameReceived += bundle =>
        {
            pendingActions.Enqueue(m =>
            {
                if (bundle.SpeedTarget != GameLinkProtocol.SpeedUnchanged && Enum.IsDefined((MainCpuSpeed)bundle.SpeedTarget))
                {
                    try { m.SetMainCpuTarget((MainCpuSpeed)bundle.SpeedTarget); } catch { }
                }
                lastDeliveredFrame = bundle.FrameNumber;
                UpdateMachineClock(m);
                m.GameLink?.DeliverFrame(bundle.FrameNumber, bundle.PlayerCount, bundle.ActiveMask,
                    bundle.AuthoritySlot, bundle.AllInputs);
                if (m.GameLink?.InputOnlyLockstep != true)
                {
                    lastChecksum = m.ComputeStateChecksum();
                    lastChecksumFrame = bundle.FrameNumber;
                    hasLastChecksum = true;
                }
            });
        };
        c.SnapshotRequested += req =>
        {
            pendingActions.Enqueue(m =>
            {
                var compressed = GameLinkProtocol.CaptureCompressedSnapshot(m);
                var data = new GameLinkSnapshotData(req.RequestId, req.AtFrame, req.TargetSlot, c.SessionEpochUtc.Ticks, compressed);
                _ = c.SendSnapshotDataAsync(data);
            });
        };
        c.SnapshotReceived += snap =>
        {
            if (externalSnapshotRestorer is { } restorer)
            {
                lastDeliveredFrame = snap.AtFrame;
                restorer(snap.CompressedHcs);
                return;
            }
            pendingActions.Enqueue(m =>
            {
                GameLinkProtocol.RestoreCompressedSnapshot(m, snap.CompressedHcs);
                m.GameLink?.AdoptLocalIdentity(c.Slot, c.IsAuthority);
                lastDeliveredFrame = snap.AtFrame;
                UpdateMachineClock(m);
                lastChecksum = m.ComputeStateChecksum();
                lastChecksumFrame = snap.AtFrame;
                hasLastChecksum = true;
            });
        };
        c.LobbyMessageReceived += (sender, payload) =>
        {
            pendingActions.Enqueue(m => m.GameLink?.DeliverMessage(sender, payload));
        };
        c.Disconnected += () =>
        {
            pendingActions.Enqueue(m =>
            {
                if (m.HostClock is not null) m.HostClock.SessionTimeOverride = null;
            });
            StatusText = "Disconnected";
            StateChanged?.Invoke();
        };

        var welcome = await c.ConnectAsync(host, port, playerName, ct: ct).ConfigureAwait(false);
        client = c;
        StatusText = $"Connected to {c.RemoteAddress} · Slot {c.Slot + 1} · {welcome.PlayerCount} player(s)" + (c.IsAuthority ? " · Authority" : "");
        pendingActions.Enqueue(m =>
        {
            m.GameLink?.UpdateSession(true, welcome.Slot, welcome.PlayerCount, welcome.ActiveMask, c.IsAuthority, welcome.CurrentFrame);
            UpdateMachineClock(m);
        });
        StateChanged?.Invoke();
        return welcome;
    }

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        if (client is { } old)
        {
            client = null;
            await old.LeaveAsync(ct).ConfigureAwait(false);
            await old.DisposeAsync().ConfigureAwait(false);
        }
        onlineByDefaultTriggered = false;
        IsHostingLocally = false;
        pendingActions.Enqueue(m =>
        {
            if (m.HostClock is not null) m.HostClock.SessionTimeOverride = null;
        });
        StatusText = $"Ready ({LocalAddress})";
        StateChanged?.Invoke();
    }

    /// <summary>Drains queued host-to-machine actions on the emulation owner thread at a safe instruction/frame boundary.</summary>
    public void PumpMachineBoundary(LiveMachine machine)
    {
        while (pendingActions.TryDequeue(out var action))
            action(machine);
    }

    private void UpdateMachineClock(LiveMachine machine)
    {
        if (machine.HostClock is null) return;
        if (client is { Connected: true } c)
        {
            var epoch = c.SessionEpochUtc;
            var frame = lastDeliveredFrame;
            machine.HostClock.SessionTimeOverride = () => epoch.AddMilliseconds(frame * 20L);
        }
        else
        {
            machine.HostClock.SessionTimeOverride = null;
        }
    }

    public static bool TryParseAddress(string? text, out string host, out int port)
    {
        host = "";
        port = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        var sep = trimmed.LastIndexOf(':');
        if (sep <= 0 || sep == trimmed.Length - 1) return false;
        host = trimmed[..sep].Trim();
        return int.TryParse(trimmed[(sep + 1)..], out port) && port is > 0 and <= 65535;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        if (client is not null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            client = null;
        }
        await localServer.DisposeAsync().ConfigureAwait(false);
    }
}
