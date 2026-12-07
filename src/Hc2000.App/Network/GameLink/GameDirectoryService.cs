using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Hc2000.App.Network.GameLink;

/// <summary>One live game advertised by an emulator's game-link service on the house network.</summary>
public sealed record GameDirectoryEntry(
    string ServiceId,
    string Address,
    string Game,
    string Map,
    string Name,
    byte Players,
    byte MaxPlayers,
    ushort PingMs,
    bool IsLocal,
    DateTime LastSeenUtc);

public sealed record GameDirectoryOptions(
    bool EnableLanDiscovery = false,
    int LanDiscoveryPort = GameDirectoryService.DefaultLanDiscoveryPort,
    string LanMulticastAddress = GameDirectoryService.DefaultLanMulticastAddress,
    TimeSpan? PollInterval = null,
    TimeSpan? EntryTtl = null,
    TimeSpan? PeerConnectTimeout = null)
{
    public TimeSpan EffectivePollInterval => PollInterval ?? TimeSpan.FromMilliseconds(1000);
    public TimeSpan EffectiveEntryTtl => EntryTtl ?? TimeSpan.FromSeconds(5);
    public TimeSpan EffectivePeerConnectTimeout => PeerConnectTimeout ?? TimeSpan.FromMilliseconds(800);
}

/// <summary>
/// Peer-to-peer game directory for HC2000 game-link services (hc2000-game-directory).
/// Discovers peer emulators via both a user-configured peer address list (with transitive gossip)
/// and optional local-network UDP announcements (multicast + subnet broadcast), exchanges live
/// hosted game metadata (game, map, name, players, ping), and drops services promptly when they
/// stop hosting or leave the network.
/// </summary>
public sealed class GameDirectoryService : IAsyncDisposable, IDisposable
{
    public const int DefaultLanDiscoveryPort = 41200;
    public const string DefaultLanMulticastAddress = "239.255.41.200";
    private const int MaxKnownPeers = 64;
    /// <summary>A learned peer that failed this many probes in a row is forgotten (a configured one is kept), so dead
    /// addresses neither get probed forever nor crowd the cap.</summary>
    private const int ForgetPeerAfterFailures = 5;

    private sealed class PeerRecord
    {
        public required string Address { get; set; }
        public string? ServiceId { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public int ConsecutiveFailures { get; set; }
    }

    private sealed class RemoteListingRecord
    {
        public required string ServiceId { get; init; }
        public required string Address { get; set; }
        public required string Game { get; set; }
        public required string Map { get; set; }
        public required string Name { get; set; }
        public byte Players { get; set; }
        public byte MaxPlayers { get; set; }
        public ushort PingMs { get; set; }
        public bool HasDirectPing { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }

    private readonly object gate = new();
    private readonly GameLinkServer server;
    private readonly GameDirectoryOptions options;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wakeSignal = new(0, 1);

    private readonly HashSet<string> configuredPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PeerRecord> learnedPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RemoteListingRecord> remoteListings = new(StringComparer.OrdinalIgnoreCase);

    private GameHostMetadata? localHosted;
    private bool lanEnabled;
    private Socket? lanRecvSocket;
    private Socket? lanSendSocket;
    private Task? gossipLoop;
    private Task? lanRecvLoop;
    private bool disposed;

    public string ServiceId { get; } = Guid.NewGuid().ToString("N")[..12];
    public bool LanDiscoveryEnabled { get { lock (gate) return lanEnabled; } }
    public Func<byte>? HostedPlayerCountOverride { get; set; }

    public event Action? DirectoryChanged;

    public GameDirectoryService(GameLinkServer server, GameDirectoryOptions? options = null)
    {
        this.server = server ?? throw new ArgumentNullException(nameof(server));
        this.options = options ?? new GameDirectoryOptions();
        lanEnabled = this.options.EnableLanDiscovery;

        this.server.DirectoryQueryHandler = HandleIncomingQuery;
        this.server.DirectoryGoodbyeHandler = HandleIncomingGoodbye;
        this.server.SessionChanged += _ => OnLocalSessionChanged();

        if (lanEnabled)
            StartLanSocketsLocked();

        gossipLoop = Task.Run(() => GossipLoopAsync(cts.Token));
    }

    public IReadOnlyList<string> GetConfiguredPeers()
    {
        lock (gate) return configuredPeers.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void SetPeerAddresses(IEnumerable<string>? peers)
    {
        bool changed = false;
        lock (gate)
        {
            if (disposed) return;
            var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (peers is not null)
            {
                foreach (var raw in peers)
                {
                    if (TryNormalizePeerAddress(raw, out var clean) && !IsSelfAddressLocked(clean))
                        normalized.Add(clean);
                }
            }
            if (!configuredPeers.SetEquals(normalized))
            {
                configuredPeers.Clear();
                foreach (var p in normalized) configuredPeers.Add(p);
                changed = true;
            }
        }
        if (changed)
        {
            SignalWake();
            DirectoryChanged?.Invoke();
        }
    }

    public void SetLanDiscoveryEnabled(bool enabled)
    {
        bool changed = false;
        lock (gate)
        {
            if (disposed || lanEnabled == enabled) return;
            lanEnabled = enabled;
            changed = true;
            if (enabled) StartLanSocketsLocked();
            else StopLanSocketsLocked();
        }
        if (changed)
        {
            SignalWake();
            DirectoryChanged?.Invoke();
        }
    }

    public GameHostMetadata? HostedGame
    {
        get { lock (gate) return localHosted; }
    }

    public void SetHostedGame(string game, string map, string name, byte maxPlayers = GameLinkProtocol.MaxPlayers)
    {
        var meta = GameHostMetadata.Normalize(game, map, name, maxPlayers);
        if (meta.IsEmpty)
        {
            ClearHostedGame();
            return;
        }
        lock (gate)
        {
            if (disposed) return;
            if (Equals(localHosted, meta)) return;
            localHosted = meta;
        }
        SendLanAnnounceBestEffort(isGoodbye: false);
        SignalWake();
        DirectoryChanged?.Invoke();
    }

    public void ClearHostedGame()
    {
        bool hadHosted;
        lock (gate)
        {
            hadHosted = localHosted is not null;
            localHosted = null;
        }
        if (hadHosted)
        {
            SendLanAnnounceBestEffort(isGoodbye: true);
            _ = Task.Run(() => BroadcastGoodbyeToPeersAsync());
            DirectoryChanged?.Invoke();
        }
    }

    public void TriggerRefresh() => SignalWake();

    public IReadOnlyList<GameDirectoryEntry> GetDiscoveredGames(string? gameFilter = null, bool includeLocal = false)
    {
        var now = DateTime.UtcNow;
        var ttl = options.EffectiveEntryTtl;
        var list = new List<GameDirectoryEntry>();
        lock (gate)
        {
            if (includeLocal && localHosted is { IsEmpty: false } hosted)
            {
                if (MatchesFilter(hosted.Game, gameFilter))
                {
                    var players = Math.Max((byte)1, HostedPlayerCountOverride?.Invoke() ?? server.ConnectedPlayerCount);
                    list.Add(new GameDirectoryEntry(
                        ServiceId,
                        server.AddressText,
                        hosted.Game,
                        hosted.Map,
                        hosted.Name,
                        players,
                        hosted.MaxPlayers,
                        0,
                        IsLocal: true,
                        now));
                }
            }

            foreach (var rec in remoteListings.Values)
            {
                if (now - rec.LastSeenUtc > ttl) continue;
                if (!MatchesFilter(rec.Game, gameFilter)) continue;
                list.Add(new GameDirectoryEntry(
                    rec.ServiceId,
                    rec.Address,
                    rec.Game,
                    rec.Map,
                    rec.Name,
                    rec.Players,
                    rec.MaxPlayers,
                    rec.PingMs,
                    IsLocal: false,
                    rec.LastSeenUtc));
            }
        }
        list.Sort((a, b) =>
        {
            var cmp = a.PingMs.CompareTo(b.PingMs);
            if (cmp != 0) return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Address, b.Address);
        });
        return list;
    }

    public static bool TryNormalizePeerAddress(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        var colon = s.LastIndexOf(':');
        if (colon <= 0 || colon >= s.Length - 1) return false;
        var host = s[..colon].Trim();
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace) || host.Any(char.IsControl)) return false;
        if (!int.TryParse(s[(colon + 1)..], out var port) || port is < 1 or > 65535) return false;
        normalized = $"{host}:{port}";
        return true;
    }

    public static string[] ParsePeerAddressList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var parts = text.Split([',', ';', '\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var part in parts)
        {
            if (TryNormalizePeerAddress(part, out var clean) && seen.Add(clean))
                result.Add(clean);
        }
        return result.ToArray();
    }

    private void OnLocalSessionChanged()
    {
        bool hosting;
        lock (gate) hosting = localHosted is not null;
        if (hosting)
        {
            SendLanAnnounceBestEffort(isGoodbye: false);
            SignalWake();
            DirectoryChanged?.Invoke();
        }
    }

    private GameDirectoryWireListing? BuildLocalWireListingLocked()
    {
        if (localHosted is null || localHosted.IsEmpty) return null;
        var players = Math.Max((byte)1, HostedPlayerCountOverride?.Invoke() ?? server.ConnectedPlayerCount);
        return new GameDirectoryWireListing(
            ServiceId,
            server.AddressText,
            localHosted.Game,
            localHosted.Map,
            localHosted.Name,
            players,
            localHosted.MaxPlayers,
            AgeMs: 0);
    }

    private GameDirectoryReply HandleIncomingQuery(GameDirectoryQuery query, IPEndPoint? remoteEndPoint)
    {
        var now = DateTime.UtcNow;
        var ttl = options.EffectiveEntryTtl;
        var notify = false;
        var triggerProbe = false;
        List<GameDirectoryWireListing> replyListings;
        List<string> replyPeers;

        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(query.ServiceId) &&
                !string.Equals(query.ServiceId, ServiceId, StringComparison.OrdinalIgnoreCase))
            {
                var senderAddr = ResolveRemoteAddress(query.ListenAddress, remoteEndPoint);
                if (senderAddr is not null && !IsSelfAddressLocked(senderAddr))
                {
                    if (!learnedPeers.ContainsKey(senderAddr) && !configuredPeers.Contains(senderAddr))
                        triggerProbe = true;
                    UpsertLearnedPeerLocked(senderAddr, query.ServiceId, now);
                }

                if (query.Hosted is { } hosted && !string.IsNullOrWhiteSpace(hosted.Game))
                {
                    var listingAddr = ResolveRemoteAddress(hosted.Address, remoteEndPoint) ?? senderAddr ?? hosted.Address;
                    var hadDirectPing = remoteListings.TryGetValue(query.ServiceId, out var ex) && ex.HasDirectPing;
                    notify |= UpsertRemoteListingLocked(
                        hosted with { Address = listingAddr },
                        measuredPingMs: null,
                        isDirect: false,
                        now);
                    if (!hadDirectPing) triggerProbe = true;
                }
                else
                {
                    if (remoteListings.Remove(query.ServiceId))
                        notify = true;
                }

                foreach (var peerAddr in query.KnownPeers)
                {
                    if (TryNormalizePeerAddress(peerAddr, out var clean) && !IsSelfAddressLocked(clean))
                    {
                        if (!learnedPeers.ContainsKey(clean) && !configuredPeers.Contains(clean))
                            triggerProbe = true;
                        UpsertLearnedPeerLocked(clean, null, now);
                    }
                }
            }

            replyListings = [];
            if (BuildLocalWireListingLocked() is { } local)
                replyListings.Add(local);

            foreach (var rec in remoteListings.Values)
            {
                var age = now - rec.LastSeenUtc;
                if (age > ttl) continue;
                replyListings.Add(new GameDirectoryWireListing(
                    rec.ServiceId,
                    rec.Address,
                    rec.Game,
                    rec.Map,
                    rec.Name,
                    rec.Players,
                    rec.MaxPlayers,
                    (uint)Math.Max(0, age.TotalMilliseconds)));
            }

            replyPeers = CollectKnownPeersLocked();
        }

        if (triggerProbe) SignalWake();
        if (notify)
            DirectoryChanged?.Invoke();

        return new GameDirectoryReply(
            ServiceId,
            server.AddressText,
            query.ProbeTicks,
            replyListings,
            replyPeers);
    }

    private void HandleIncomingGoodbye(GameDirectoryGoodbye goodbye, IPEndPoint? remoteEndPoint)
    {
        bool changed = false;
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(goodbye.ServiceId))
                changed |= remoteListings.Remove(goodbye.ServiceId);
            if (!string.IsNullOrWhiteSpace(goodbye.ListenAddress))
            {
                var addr = ResolveRemoteAddress(goodbye.ListenAddress, remoteEndPoint) ?? goodbye.ListenAddress;
                foreach (var sid in remoteListings.Values.Where(r => string.Equals(r.Address, addr, StringComparison.OrdinalIgnoreCase)).Select(r => r.ServiceId).ToArray())
                    changed |= remoteListings.Remove(sid);
            }
        }
        if (changed) DirectoryChanged?.Invoke();
    }

    private async Task GossipLoopAsync(CancellationToken ct)
    {
        var interval = options.EffectivePollInterval;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                PruneExpired();
                SendLanAnnounceBestEffort(isGoodbye: false);
                await PollPeersOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }

            try
            {
                await wakeSignal.WaitAsync(interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        var ttl = options.EffectiveEntryTtl;
        var peerTtl = TimeSpan.FromMilliseconds(Math.Max(ttl.TotalMilliseconds * 3, 15000));
        bool changed = false;
        lock (gate)
        {
            foreach (var sid in remoteListings.Values.Where(r => now - r.LastSeenUtc > ttl).Select(r => r.ServiceId).ToArray())
            {
                remoteListings.Remove(sid);
                changed = true;
            }
            foreach (var addr in learnedPeers.Values.Where(p => now - p.LastSeenUtc > peerTtl).Select(p => p.Address).ToArray())
            {
                learnedPeers.Remove(addr);
            }
        }
        if (changed) DirectoryChanged?.Invoke();
    }

    private async Task PollPeersOnceAsync(CancellationToken ct)
    {
        List<string> targets;
        GameDirectoryQuery query;
        lock (gate)
        {
            targets = CollectKnownPeersLocked();
            query = new GameDirectoryQuery(
                ServiceId,
                server.AddressText,
                Stopwatch.GetTimestamp(),
                BuildLocalWireListingLocked(),
                targets);
        }
        if (targets.Count == 0) return;

        var queryBytes = GameLinkProtocol.EncodeDirectoryQuery(query);
        var tasks = targets.Select(addr => ProbePeerAsync(addr, queryBytes, ct)).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task ProbePeerAsync(string address, byte[] queryBytes, CancellationToken ct)
    {
        if (!TryParseHostPort(address, out var host, out var port)) return;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(options.EffectivePeerConnectTimeout);

        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();
            await GameLinkProtocol.WriteFrameAsync(stream, GameLinkMessageType.DirectoryQuery, queryBytes, timeoutCts.Token).ConfigureAwait(false);
            var replyFrame = await GameLinkProtocol.ReadFrameAsync(stream, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (replyFrame is null || replyFrame.Value.Type != GameLinkMessageType.DirectoryReply)
                return;

            var reply = GameLinkProtocol.DecodeDirectoryReply(replyFrame.Value.Payload);
            var pingMs = (ushort)Math.Clamp((int)Math.Round(sw.Elapsed.TotalMilliseconds), 0, ushort.MaxValue);
            ApplyDirectoryReply(address, reply, pingMs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or InvalidDataException)
        {
            var refused = ex is SocketException se && se.SocketErrorCode == SocketError.ConnectionRefused;
            HandlePeerProbeFailure(address, immediateEvict: refused);
        }
    }

    private void ApplyDirectoryReply(string queriedAddress, GameDirectoryReply reply, ushort pingMs)
    {
        var now = DateTime.UtcNow;
        var changed = false;
        var learnedNewPeer = false;

        lock (gate)
        {
            if (string.Equals(reply.ServiceId, ServiceId, StringComparison.OrdinalIgnoreCase))
                return;

            if (learnedPeers.TryGetValue(queriedAddress, out var pr))
            {
                pr.ServiceId = reply.ServiceId;
                pr.LastSeenUtc = now;
                pr.ConsecutiveFailures = 0;
            }
            else if (!IsSelfAddressLocked(queriedAddress))
            {
                learnedPeers[queriedAddress] = new PeerRecord
                {
                    Address = queriedAddress,
                    ServiceId = reply.ServiceId,
                    LastSeenUtc = now,
                };
            }

            var peerHasOwnListing = false;
            foreach (var listing in reply.Listings)
            {
                if (string.Equals(listing.ServiceId, ServiceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(listing.Game))
                    continue;

                var isDirect = string.Equals(listing.ServiceId, reply.ServiceId, StringComparison.OrdinalIgnoreCase);
                if (isDirect) peerHasOwnListing = true;

                var effectiveAddr = isDirect ? queriedAddress : listing.Address;
                if (TryNormalizePeerAddress(effectiveAddr, out var cleanAddr))
                {
                    effectiveAddr = cleanAddr;
                    if (!isDirect && !IsSelfAddressLocked(cleanAddr) && !learnedPeers.ContainsKey(cleanAddr) && !configuredPeers.Contains(cleanAddr))
                        learnedNewPeer = true;
                    if (!isDirect && !IsSelfAddressLocked(cleanAddr))
                        UpsertLearnedPeerLocked(cleanAddr, listing.ServiceId, now);
                }

                changed |= UpsertRemoteListingLocked(
                    listing with { Address = effectiveAddr },
                    isDirect ? pingMs : null,
                    isDirect,
                    now);
            }

            // If this peer is no longer hosting its own game, drop its stale entry immediately.
            if (!peerHasOwnListing && remoteListings.Remove(reply.ServiceId))
                changed = true;

            foreach (var peerAddr in reply.KnownPeers)
            {
                if (!TryNormalizePeerAddress(peerAddr, out var clean) || IsSelfAddressLocked(clean))
                    continue;
                if (!learnedPeers.ContainsKey(clean) && !configuredPeers.Contains(clean))
                    learnedNewPeer = true;
                UpsertLearnedPeerLocked(clean, null, now);
            }
        }

        if (learnedNewPeer) SignalWake();
        if (changed) DirectoryChanged?.Invoke();
    }

    private void HandlePeerProbeFailure(string address, bool immediateEvict)
    {
        bool changed = false;
        lock (gate)
        {
            string? knownSid = null;
            if (learnedPeers.TryGetValue(address, out var pr))
            {
                pr.ConsecutiveFailures++;
                knownSid = pr.ServiceId;
                if (!immediateEvict && pr.ConsecutiveFailures < 2)
                    return;
            }
            if (knownSid is not null && remoteListings.Remove(knownSid))
                changed = true;
            if (pr is not null && pr.ConsecutiveFailures >= ForgetPeerAfterFailures && !configuredPeers.Contains(address))
                learnedPeers.Remove(address);
            foreach (var sid in remoteListings.Values
                         .Where(r => string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase))
                         .Select(r => r.ServiceId)
                         .ToArray())
            {
                changed |= remoteListings.Remove(sid);
            }
        }
        if (changed) DirectoryChanged?.Invoke();
    }

    private bool UpsertRemoteListingLocked(GameDirectoryWireListing listing, ushort? measuredPingMs, bool isDirect, DateTime now)
    {
        var ttlMs = options.EffectiveEntryTtl.TotalMilliseconds;
        if (!isDirect && listing.AgeMs >= ttlMs) return false;
        var seenUtc = isDirect ? now : now - TimeSpan.FromMilliseconds(listing.AgeMs);

        if (remoteListings.TryGetValue(listing.ServiceId, out var existing))
        {
            if (!isDirect && seenUtc < existing.LastSeenUtc)
                return false;

            var changed = existing.Address != listing.Address
                || existing.Game != listing.Game
                || existing.Map != listing.Map
                || existing.Name != listing.Name
                || existing.Players != listing.Players
                || existing.MaxPlayers != listing.MaxPlayers
                || (measuredPingMs.HasValue && Math.Abs(existing.PingMs - measuredPingMs.Value) >= 2);

            existing.Address = listing.Address;
            existing.Game = listing.Game;
            existing.Map = listing.Map;
            existing.Name = listing.Name;
            existing.Players = listing.Players;
            existing.MaxPlayers = listing.MaxPlayers;
            if (measuredPingMs.HasValue)
            {
                existing.PingMs = measuredPingMs.Value;
                existing.HasDirectPing = true;
            }
            existing.LastSeenUtc = seenUtc;
            return changed;
        }

        remoteListings[listing.ServiceId] = new RemoteListingRecord
        {
            ServiceId = listing.ServiceId,
            Address = listing.Address,
            Game = listing.Game,
            Map = listing.Map,
            Name = listing.Name,
            Players = listing.Players,
            MaxPlayers = listing.MaxPlayers,
            PingMs = measuredPingMs ?? 0,
            HasDirectPing = measuredPingMs.HasValue,
            LastSeenUtc = seenUtc,
        };
        return true;
    }

    private void UpsertLearnedPeerLocked(string address, string? serviceId, DateTime now)
    {
        if (learnedPeers.TryGetValue(address, out var existing))
        {
            if (serviceId is not null) existing.ServiceId = serviceId;
            existing.LastSeenUtc = now;
            return;
        }
        if (learnedPeers.Count >= MaxKnownPeers)
        {
            var oldest = learnedPeers.Values.OrderBy(p => p.LastSeenUtc).FirstOrDefault();
            if (oldest is not null) learnedPeers.Remove(oldest.Address);
        }
        learnedPeers[address] = new PeerRecord
        {
            Address = address,
            ServiceId = serviceId,
            LastSeenUtc = now,
        };
    }

    private List<string> CollectKnownPeersLocked()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in configuredPeers)
            if (!IsSelfAddressLocked(p)) set.Add(p);
        foreach (var p in learnedPeers.Keys)
            if (!IsSelfAddressLocked(p)) set.Add(p);
        return set.Take(MaxKnownPeers).ToList();
    }

    private bool IsSelfAddressLocked(string address)
    {
        if (string.Equals(address, server.AddressText, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!TryParseHostPort(address, out var host, out var port))
            return false;
        if (port != server.ListenEndPoint.Port)
            return false;
        return host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.Equals(server.ListenEndPoint.Address.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveRemoteAddress(string advertised, IPEndPoint? remoteEndPoint)
    {
        if (TryNormalizePeerAddress(advertised, out var clean) && TryParseHostPort(clean, out var host, out var port))
        {
            var isLoopbackHost = host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals("0.0.0.0", StringComparison.OrdinalIgnoreCase);
            if (isLoopbackHost && remoteEndPoint is not null && !IPAddress.IsLoopback(remoteEndPoint.Address))
            {
                var ip = remoteEndPoint.Address.IsIPv4MappedToIPv6
                    ? remoteEndPoint.Address.MapToIPv4()
                    : remoteEndPoint.Address;
                return $"{ip}:{port}";
            }
            return clean;
        }
        return null;
    }

    private static bool TryParseHostPort(string address, out string host, out int port)
    {
        host = "";
        port = 0;
        var colon = address.LastIndexOf(':');
        if (colon <= 0 || colon >= address.Length - 1) return false;
        host = address[..colon].Trim();
        return int.TryParse(address[(colon + 1)..], out port) && port is >= 1 and <= 65535;
    }

    private static bool MatchesFilter(string game, string? filter) =>
        string.IsNullOrWhiteSpace(filter) || string.Equals(game, filter.Trim(), StringComparison.OrdinalIgnoreCase);

    private void StartLanSocketsLocked()
    {
        if (lanRecvSocket is not null || lanSendSocket is not null) return;
        var loopbackOnly = IPAddress.IsLoopback(server.ListenEndPoint.Address);
        try
        {
            var send = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            send.EnableBroadcast = true;
            send.MulticastLoopback = true;
            try { send.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1); } catch { }
            if (loopbackOnly)
            {
                try { send.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Loopback.GetAddressBytes()); } catch { }
            }
            lanSendSocket = send;
        }
        catch { }

        try
        {
            var recv = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            recv.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            try { recv.ExclusiveAddressUse = false; } catch { }
            recv.Bind(new IPEndPoint(IPAddress.Any, options.LanDiscoveryPort));
            try
            {
                var mcast = IPAddress.Parse(options.LanMulticastAddress);
                recv.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                    new MulticastOption(mcast, loopbackOnly ? IPAddress.Loopback : IPAddress.Any));
            }
            catch { }
            lanRecvSocket = recv;
            lanRecvLoop = Task.Run(() => LanReceiveLoopAsync(recv, cts.Token));
        }
        catch { }
    }

    private void StopLanSocketsLocked()
    {
        try { lanRecvSocket?.Dispose(); } catch { }
        lanRecvSocket = null;
        try { lanSendSocket?.Dispose(); } catch { }
        lanSendSocket = null;
    }

    private void SendLanAnnounceBestEffort(bool isGoodbye)
    {
        Socket? sock;
        GameDirectoryLanPacket pkt;
        lock (gate)
        {
            if (!lanEnabled || disposed || lanSendSocket is null) return;
            sock = lanSendSocket;
            pkt = new GameDirectoryLanPacket(
                isGoodbye,
                ServiceId,
                (ushort)server.ListenEndPoint.Port,
                isGoodbye ? null : BuildLocalWireListingLocked());
        }

        var bytes = GameLinkProtocol.EncodeLanPacket(pkt);
        try
        {
            var mcastEp = new IPEndPoint(IPAddress.Parse(options.LanMulticastAddress), options.LanDiscoveryPort);
            sock.SendTo(bytes, mcastEp);
        }
        catch { }

        try
        {
            var bcastEp = new IPEndPoint(IPAddress.Broadcast, options.LanDiscoveryPort);
            sock.SendTo(bytes, bcastEp);
        }
        catch { }
    }

    private async Task LanReceiveLoopAsync(Socket recv, CancellationToken ct)
    {
        var buf = new byte[1024];
        EndPoint anyEp = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var res = await recv.ReceiveFromAsync(buf, SocketFlags.None, anyEp, ct).ConfigureAwait(false);
                if (res.ReceivedBytes <= 0) continue;
                if (!GameLinkProtocol.TryDecodeLanPacket(buf.AsSpan(0, res.ReceivedBytes), out var pkt) || pkt is null)
                    continue;
                if (string.Equals(pkt.ServiceId, ServiceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (pkt.ListenPort == 0) continue;

                var remoteIp = (res.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.Loopback;
                if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();
                var peerAddr = $"{remoteIp}:{pkt.ListenPort}";

                var now = DateTime.UtcNow;
                bool changed = false;
                bool triggerProbe = false;
                lock (gate)
                {
                    if (disposed || IsSelfAddressLocked(peerAddr)) continue;
                    if (pkt.IsGoodbye)
                    {
                        changed |= remoteListings.Remove(pkt.ServiceId);
                    }
                    else
                    {
                        var isNewPeer = !learnedPeers.ContainsKey(peerAddr);
                        UpsertLearnedPeerLocked(peerAddr, pkt.ServiceId, now);
                        if (pkt.Hosted is { } hosted && !string.IsNullOrWhiteSpace(hosted.Game))
                        {
                            var hadDirectPing = remoteListings.TryGetValue(pkt.ServiceId, out var ex) && ex.HasDirectPing;
                            changed |= UpsertRemoteListingLocked(hosted with { Address = peerAddr }, null, isDirect: false, now);
                            if (isNewPeer || !hadDirectPing) triggerProbe = true;
                        }
                        else
                        {
                            if (remoteListings.Remove(pkt.ServiceId)) changed = true;
                        }
                    }
                }
                if (triggerProbe) SignalWake();
                if (changed) DirectoryChanged?.Invoke();
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; }
            catch { }
        }
    }

    private async Task BroadcastGoodbyeToPeersAsync()
    {
        List<string> peers;
        lock (gate) peers = CollectKnownPeersLocked();
        if (peers.Count == 0) return;

        var payload = GameLinkProtocol.EncodeDirectoryGoodbye(new GameDirectoryGoodbye(ServiceId, server.AddressText));
        var tasks = peers.Select(async addr =>
        {
            if (!TryParseHostPort(addr, out var host, out var port)) return;
            try
            {
                using var timeout = new CancellationTokenSource(250);
                using var tcp = new TcpClient { NoDelay = true };
                await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
                await GameLinkProtocol.WriteFrameAsync(tcp.GetStream(), GameLinkMessageType.DirectoryGoodbye, payload, timeout.Token).ConfigureAwait(false);
            }
            catch { }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private void SignalWake()
    {
        try
        {
            if (!disposed && wakeSignal.CurrentCount == 0)
                wakeSignal.Release();
        }
        catch { }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        bool hadHosted;
        lock (gate)
        {
            if (disposed) return;
            hadHosted = localHosted is not null;
            localHosted = null;
        }

        // Notify peers before tearing down sockets/tasks so departing hosts drop promptly.
        if (hadHosted)
        {
            SendLanAnnounceBestEffort(isGoodbye: true);
            try { await BroadcastGoodbyeToPeersAsync().ConfigureAwait(false); } catch { }
        }

        lock (gate)
        {
            disposed = true;
            StopLanSocketsLocked();
        }

        server.DirectoryQueryHandler = null;
        server.DirectoryGoodbyeHandler = null;

        cts.Cancel();
        if (gossipLoop is not null)
        {
            try { await gossipLoop.ConfigureAwait(false); } catch { }
        }
        if (lanRecvLoop is not null)
        {
            try { await lanRecvLoop.ConfigureAwait(false); } catch { }
        }
        cts.Dispose();
        wakeSignal.Dispose();
    }
}
