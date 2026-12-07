using Avalonia.Controls;
using Hc2000.App.Input;

namespace Hc2000.App;

// hc2000-mouse: the PC's mouse in the selected machine. A click in the screen gives it the pointer while the machine has
// the mouse (every machine with the expansion row); the hint over the screen says how to get it back (F12), and
// leaving the window, switching tabs or F12 gives it back. The sensitivity choice is on the Input panel.
public partial class MainWindow
{
    private MouseCapture? mouseCapture;

    internal MouseCapture? Mouse => mouseCapture;

    private void WireMouse()
    {
        var screen = this.FindControl<Runtime.VideoSurface>("Screen")!;
        var hint = this.FindControl<Border>("MouseCaptureHint")!;
        mouseCapture = new MouseCapture(screen,
            () => CurrentSession.Worker is { Completion.IsCompleted: false } ? CurrentSession.InputQueue : null,
            () => CurrentSession.HasMouse)
        {
            CoalesceMotion = true
        };
        mouseCapture.CaptureChanged += captured => hint.IsVisible = captured;
        var sensitivity = this.FindControl<ComboBox>("MouseSensitivityBox")!;
        sensitivity.SelectedIndex = Array.IndexOf(MouseCapture.Sensitivities, mouseCapture.Sensitivity);
        sensitivity.SelectionChanged += (_, _) =>
        {
            if (sensitivity.SelectedIndex >= 0) mouseCapture.Sensitivity = MouseCapture.Sensitivities[sensitivity.SelectedIndex];
        };
        sensitivity.DropDownClosed += (_, _) => screen.Focus();
        Deactivated += (_, _) => mouseCapture.Release();
        Closed += (_, _) => mouseCapture.Release();
        PositionChanged += (_, _) => mouseCapture.RefreshConfinement();
        screen.SizeChanged += (_, _) => mouseCapture.RefreshConfinement();
    }

    /// <summary>F12 while the machine holds the pointer gives it back; true when the key was that.</summary>
    private bool ReleaseMouseKey(Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != MouseCapture.ReleaseKey || mouseCapture is not { Captured: true }) return false;
        mouseCapture.Release();
        e.Handled = true;
        return true;
    }
}
