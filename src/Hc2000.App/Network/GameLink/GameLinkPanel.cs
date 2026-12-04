using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Hc2000.App.Network.GameLink;

/// <summary>Host / Join game-link panel for the selected extended HC2000 machine: shows the local listening address
/// (always on while the App runs), starts or joins a lockstep session by host:port, leaves a session, and lists the
/// connected players with their round-trip time and authority role.</summary>
public sealed class GameLinkPanel : StackPanel
{
    private readonly TextBlock addressLine;
    private readonly TextBox joinAddress;
    private readonly Button hostButton, joinButton, leaveButton;
    private readonly TextBlock statusLine, rosterLine;
    private GameLinkHost? host;

    public GameLinkPanel()
    {
        Spacing = 6;
        Children.Add(new TextBlock { Text = "Network · Game Link", FontSize = 18 });
        Children.Add(new TextBlock
        {
            Text = "Universal lockstep multiplayer (2-4 players). Every game that opens the link device is online by default in its own session; share your address or join another emulator below.",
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

        joinAddress = new TextBox { Name = "GameLinkJoinAddress", PlaceholderText = "host:port (e.g. 127.0.0.1:41234)" };
        Children.Add(joinAddress);
        joinButton = new Button { Name = "GameLinkJoin", Content = "Join session" };
        Children.Add(joinButton);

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

        Render();
    }

    public void Attach(GameLinkHost? target)
    {
        if (ReferenceEquals(host, target))
        {
            Render();
            return;
        }
        if (host is not null) host.StateChanged -= OnHostStateChanged;
        host = target;
        if (host is not null) host.StateChanged += OnHostStateChanged;
        Render();
    }

    private void OnHostStateChanged() => Dispatcher.UIThread.Post(Render);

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

    public async Task JoinAsync()
    {
        if (host is null) return;
        var addr = joinAddress.Text?.Trim();
        if (string.IsNullOrEmpty(addr))
        {
            statusLine.Text = "Enter a host:port address to join.";
            return;
        }
        try
        {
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
        leaveButton.IsEnabled = active && host!.IsConnected;

        if (host is null)
        {
            addressLine.Text = "Listening: (no extended machine running)";
            statusLine.Text = "Unavailable";
            rosterLine.Text = "";
            return;
        }

        addressLine.Text = $"Listening: {host.LocalAddress}";
        statusLine.Text = host.StatusText;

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
