using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Hc2000.App.Network.GameLink;

/// <summary>Host / Join game-link panel for the selected extended HC2000 machine: shows the local listening address
/// (always on while the App runs), live discovered games across the house network, peer address configuration,
/// manual host:port join, session leave, and the connected player roster with round-trip time and authority role.</summary>
public sealed class GameLinkPanel : StackPanel
{
    private readonly TextBlock addressLine;
    private readonly TextBox joinAddress;
    private readonly Button hostButton, joinButton, leaveButton;
    private readonly TextBlock statusLine, rosterLine;
    private readonly TextBlock directoryHeader;
    private readonly StackPanel discoveredGamesList;
    private readonly TextBox peersInput;
    private readonly Button savePeersButton;
    private GameLinkHost? host;
    private bool peersInputSynced;

    public event Action<string[]>? PeersSaved;

    public GameLinkPanel()
    {
        Spacing = 6;
        Children.Add(new TextBlock { Text = "Network · Game Link", FontSize = 18 });
        Children.Add(new TextBlock
        {
            Text = "Universal lockstep multiplayer (2-4 players). Every game that opens the link device is online by default; join a discovered network game below or enter a host:port address.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "caption" }
        });

        addressLine = new TextBlock
        {
            Name = "GameLinkLocalAddress",
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            Classes = { "caption" }
        };
        Children.Add(addressLine);

        var sessionButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sessionButtons.Children.Add(hostButton = new Button { Name = "GameLinkHost", Content = "Host session" });
        sessionButtons.Children.Add(leaveButton = new Button { Name = "GameLinkLeave", Content = "Leave" });
        Children.Add(sessionButtons);

        directoryHeader = new TextBlock
        {
            Name = "GameLinkDirectorySummary",
            Text = "No network games discovered yet.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "caption" }
        };
        Children.Add(directoryHeader);

        discoveredGamesList = new StackPanel
        {
            Name = "GameLinkDiscoveredGames",
            Spacing = 4
        };
        Children.Add(discoveredGamesList);

        joinAddress = new TextBox { Name = "GameLinkJoinAddress", PlaceholderText = "host:port (e.g. 127.0.0.1:41234)" };
        Children.Add(joinAddress);
        joinButton = new Button { Name = "GameLinkJoin", Content = "Join session" };
        Children.Add(joinButton);

        Children.Add(new TextBlock
        {
            Text = "Known peers (comma-separated host:port):",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "caption" }
        });
        var peerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        peersInput = new TextBox
        {
            Name = "GameLinkPeersInput",
            PlaceholderText = "192.0.2.20:41234, pc2:41234",
            MinWidth = 180
        };
        savePeersButton = new Button { Name = "GameLinkSavePeers", Content = "Set peers" };
        peerRow.Children.Add(peersInput);
        peerRow.Children.Add(savePeersButton);
        Children.Add(peerRow);

        statusLine = new TextBlock { Name = "GameLinkStatus", TextWrapping = TextWrapping.Wrap };
        Children.Add(statusLine);

        rosterLine = new TextBlock
        {
            Name = "GameLinkRoster",
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            Classes = { "caption" }
        };
        Children.Add(rosterLine);

        hostButton.Click += async (_, _) => await HostAsync();
        joinButton.Click += async (_, _) => await JoinAsync();
        leaveButton.Click += async (_, _) => await LeaveAsync();
        savePeersButton.Click += (_, _) => ApplyPeers();

        Render();
    }

    public void Attach(GameLinkHost? target)
    {
        if (ReferenceEquals(host, target))
        {
            Render();
            return;
        }
        if (host is not null)
        {
            host.StateChanged -= OnHostStateChanged;
            host.DirectoryChanged -= OnHostStateChanged;
        }
        host = target;
        peersInputSynced = false;
        if (host is not null)
        {
            host.StateChanged += OnHostStateChanged;
            host.DirectoryChanged += OnHostStateChanged;
        }
        Render();
    }

    private void OnHostStateChanged() => Dispatcher.UIThread.Post(Render);

    public void ApplyPeers()
    {
        if (host is null) return;
        var parsed = GameDirectoryService.ParsePeerAddressList(peersInput.Text);
        host.SetPeerAddresses(parsed);
        peersInput.Text = string.Join(", ", parsed);
        peersInputSynced = true;
        PeersSaved?.Invoke(parsed);
        Render();
    }

    public async Task HostAsync()
    {
        if (host is null) return;
        try
        {
            statusLine.Text = "Starting local game-link session...";
            await host.JoinLocalSessionAsync();
            Render();
        }
        catch (Exception ex)
        {
            statusLine.Text = "Host failed: " + ex.Message;
        }
    }

    public async Task JoinAsync(string? explicitAddress = null)
    {
        if (host is null) return;
        var addr = (explicitAddress ?? joinAddress.Text)?.Trim();
        if (string.IsNullOrEmpty(addr))
        {
            statusLine.Text = "Enter a host:port address to join.";
            return;
        }
        try
        {
            joinAddress.Text = addr;
            statusLine.Text = $"Joining {addr}...";
            await host.JoinAsync(addr);
            Render();
        }
        catch (Exception ex)
        {
            statusLine.Text = "Join failed: " + ex.Message;
        }
    }

    public async Task LeaveAsync()
    {
        if (host is null) return;
        try
        {
            await host.LeaveAsync();
            Render();
        }
        catch (Exception ex)
        {
            statusLine.Text = "Leave failed: " + ex.Message;
        }
    }

    public void Render()
    {
        var active = host is not null;
        hostButton.IsEnabled = active;
        joinButton.IsEnabled = active;
        joinAddress.IsEnabled = active;
        peersInput.IsEnabled = active;
        savePeersButton.IsEnabled = active;
        leaveButton.IsEnabled = active && host!.IsConnected;

        if (host is null)
        {
            addressLine.Text = "Listening: (no extended machine running)";
            statusLine.Text = "Unavailable";
            rosterLine.Text = "";
            directoryHeader.Text = "No network games discovered yet.";
            discoveredGamesList.Children.Clear();
            return;
        }

        if (!peersInputSynced)
        {
            peersInput.Text = string.Join(", ", host.GetPeerAddresses());
            peersInputSynced = true;
        }

        addressLine.Text = $"Listening: {host.LocalAddress}";
        statusLine.Text = host.StatusText;

        var discovered = host.DiscoveredGames;
        discoveredGamesList.Children.Clear();
        if (discovered.Count == 0)
        {
            directoryHeader.Text = "No network games discovered yet.";
        }
        else
        {
            directoryHeader.Text = $"Discovered games ({discovered.Count}):";
            foreach (var entry in discovered)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                var title = string.IsNullOrWhiteSpace(entry.Name) ? entry.Game : entry.Name;
                var mapPart = string.IsNullOrWhiteSpace(entry.Map) ? "" : $" · {entry.Map}";
                var label = new TextBlock
                {
                    Text = $"{title} [{entry.Game}{mapPart}] · {entry.Players}/{entry.MaxPlayers} · {entry.PingMs} ms ({entry.Address})",
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("monospace"),
                    Classes = { "caption" }
                };
                var addr = entry.Address;
                var btn = new Button { Content = "Join" };
                btn.Click += async (_, _) => await JoinAsync(addr);
                row.Children.Add(btn);
                row.Children.Add(label);
                discoveredGamesList.Children.Add(row);
            }
        }

        var players = host.Players;
        if (!host.IsConnected || players.Count == 0)
        {
            rosterLine.Text = host.IsConnected ? $"Connected (slot {host.LocalSlot + 1})" : "No active session.";
            return;
        }

        var lines = players.Select(p =>
        {
            var you = p.Slot == host.LocalSlot ? " (you)" : "";
            var auth = p.Slot == host.AuthoritySlot ? " [AUTHORITY]" : "";
            return $"P{p.Slot + 1}: {p.Name}{you} · {p.RttMs} ms{auth}";
        });
        rosterLine.Text = string.Join(Environment.NewLine, lines);
    }
}
