using Avalonia.Controls;
using Hc2000.App.Network.GameLink;
using Hc2000.App.Workspace;

namespace Hc2000.App;

public partial class MainWindow
{
    private GameLinkPanel GameLinkPanel => this.FindControl<GameLinkPanel>("GameLinkControls")!;

    private void SyncGameLinkPanel(MachineSession? session)
    {
        if (this.FindControl<GameLinkPanel>("GameLinkControls") is not { } panel) return;
        var show = session is { HasRuntime: true, HasGameLink: true };
        panel.IsVisible = show;
        panel.Attach(show ? session!.GameLink : null);
    }
}
