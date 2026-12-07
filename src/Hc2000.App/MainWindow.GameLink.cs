using Avalonia.Controls;
using Hc2000.App.Network.GameLink;
using Hc2000.App.Workspace;

namespace Hc2000.App;

public partial class MainWindow
{
    private bool gameLinkPanelWired;
    private GameLinkPanel GameLinkPanel => this.FindControl<GameLinkPanel>("GameLinkControls")!;

    private void SyncGameLinkPanel(MachineSession? session)
    {
        if (this.FindControl<GameLinkPanel>("GameLinkControls") is not { } panel) return;
        if (!gameLinkPanelWired)
        {
            gameLinkPanelWired = true;
            panel.PeersSaved += SaveGameLinkPeersFromPanel;
        }
        var show = session is { HasRuntime: true, HasGameLink: true };
        panel.IsVisible = show;
        panel.Attach(show ? session!.GameLink : null);
    }

    private void ApplyGameLinkSettings(string[] peers, bool lanDiscovery)
    {
        foreach (var session in AllSessions())
        {
            if (!session.HasGameLinkInstance) continue;
            session.GameLink.SetPeerAddresses(peers);
            session.GameLink.SetLanDiscoveryEnabled(lanDiscovery);
        }
    }

    private void SaveGameLinkPeersFromPanel(string[] peers)
    {
        try
        {
            var loaded = configurationStore.Load();
            var updated = loaded.Settings with { GameLinkPeers = peers.Length > 0 ? peers : null };
            if (loaded.Warning is null)
                configurationStore.Save(updated);
            ApplyGameLinkSettings(peers, updated.GameLinkLanDiscovery);
        }
        catch { }
    }
}
