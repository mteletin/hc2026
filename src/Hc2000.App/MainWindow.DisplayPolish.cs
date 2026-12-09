using Avalonia;
using Avalonia.Controls;
using Hc2000.App.Configuration;

namespace Hc2000.App;

public partial class MainWindow
{
    private const double DefaultWindowWidth = 1280;
    private const double DefaultWindowHeight = 820;
    // sqrt(2/3) ≈ 0.8165 of working-area width & height fills roughly two-thirds of the screen without maximizing.
    private const double StartupScreenFraction = 0.8165;

    private static readonly (string Value, string Label)[] QuickDisplayChoices =
    [
        (DisplayPolishOptions.PixelExact, "Pixel-exact (Off)"),
        (DisplayPolishOptions.Smooth, "Smooth (xBR)"),
        (DisplayPolishOptions.Dithered4x, "Dithered 4x"),
        (DisplayPolishOptions.Dithered8x, "Dithered 8x"),
        (DisplayPolishOptions.Crt, "CRT"),
        (DisplayPolishOptions.SmoothCrt, "Smooth + CRT"),
        (DisplayPolishOptions.Dithered4xCrt, "Dithered 4x + CRT"),
        (DisplayPolishOptions.Dithered8xCrt, "Dithered 8x + CRT")
    ];

    private static readonly (string Value, string Label)[] QuickPhosphorChoices =
    [
        (DisplayPolishOptions.PhosphorOff, "Phosphor: Off"),
        (DisplayPolishOptions.PhosphorLow, "Phosphor: Low (~2 frames)"),
        (DisplayPolishOptions.PhosphorMedium, "Phosphor: Medium (~3 frames)"),
        (DisplayPolishOptions.PhosphorHeavy, "Phosphor: Heavy (~4 frames)")
    ];

    private readonly List<(string Value, MenuItem Item, string Label)> quickDisplayItems = [];
    private readonly List<(string Value, MenuItem Item, string Label)> quickPhosphorItems = [];

    private void WireDisplayModeMenu()
    {
        var button = this.FindControl<Button>("DisplayModeButton");
        var menu = this.FindControl<ContextMenu>("DisplayModeMenu");
        if (button is null || menu is null) return;

        var items = new List<object>();
        foreach (var (value, label) in QuickDisplayChoices)
        {
            var captured = value;
            var item = new MenuItem { Name = "QuickDisplay-" + value, Header = label };
            item.Click += (_, _) =>
            {
                menu.Close();
                SetSelectedDisplayPolish(captured);
            };
            quickDisplayItems.Add((value, item, label));
            items.Add(item);
        }

        items.Add(new Separator());

        foreach (var (value, label) in QuickPhosphorChoices)
        {
            var captured = value;
            var item = new MenuItem { Name = "QuickPhosphor-" + value, Header = label };
            item.Click += (_, _) =>
            {
                menu.Close();
                SetSelectedPhosphorFade(captured);
            };
            quickPhosphorItems.Add((value, item, label));
            items.Add(item);
        }

        menu.ItemsSource = items;
        button.Click += (_, _) => menu.Open(button);
        SyncDisplayModeIndicator();
    }

    private void SyncDisplayModeIndicator()
    {
        var button = this.FindControl<Button>("DisplayModeButton");
        var screen = this.FindControl<Runtime.VideoSurface>("Screen");
        if (button is null || screen is null) return;

        var display = screen.DisplayPolish;
        var phosphor = screen.PhosphorFade;
        var displayVal = DisplayPolishOptions.FormatDisplay(display);
        var phosphorVal = DisplayPolishOptions.FormatPhosphorFade(phosphor);

        button.Content = phosphor == PhosphorFadeMode.Off
            ? $"Display: {DisplayPolishOptions.DisplayLabel(display)}"
            : $"Display: {DisplayPolishOptions.DisplayLabel(display)} · {DisplayPolishOptions.PhosphorLabel(phosphor)}";

        foreach (var (value, item, label) in quickDisplayItems)
            item.Header = value == displayVal ? "✓ " + label : "   " + label;
        foreach (var (value, item, label) in quickPhosphorItems)
            item.Header = value == phosphorVal ? "✓ " + label : "   " + label;
    }

    /// <summary>
    /// Computes an unmaximized startup window size covering roughly two-thirds of the working area while keeping
    /// the window within the screen bounds and above minimum size.
    /// </summary>
    internal static (double Width, double Height) ComputeStartupWindowSize(double workWidth, double workHeight, double minWidth, double minHeight)
    {
        if (workWidth <= 0 || workHeight <= 0)
            return (DefaultWindowWidth, DefaultWindowHeight);
        var maxW = Math.Max(minWidth, workWidth - 32);
        var maxH = Math.Max(minHeight, workHeight - 32);
        var targetW = Math.Clamp(Math.Round(workWidth * StartupScreenFraction), minWidth, maxW);
        var targetH = Math.Clamp(Math.Round(workHeight * StartupScreenFraction), minHeight, maxH);
        return (targetW, targetH);
    }

    private void ApplyStartupWindowSizing()
    {
        // Respect any explicit Width/Height set by a caller or test before Show().
        if (Math.Abs(Width - DefaultWindowWidth) > 0.5 || Math.Abs(Height - DefaultWindowHeight) > 0.5)
            return;

        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0)
            return;

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var workW = screen.WorkingArea.Width / scaling;
        var workH = screen.WorkingArea.Height / scaling;
        var (targetW, targetH) = ComputeStartupWindowSize(workW, workH, MinWidth, MinHeight);

        Width = targetW;
        Height = targetH;
        lastWindowWidth = targetW;

        var pixelW = (int)Math.Round(targetW * scaling);
        var pixelH = (int)Math.Round(targetH * scaling);
        var x = screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - pixelW) / 2);
        var y = screen.WorkingArea.Y + Math.Max(0, (screen.WorkingArea.Height - pixelH) / 2);
        Position = new PixelPoint(x, y);
    }
}
