using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Input;

/// <summary>
/// The PC's mouse in the machine (hc2000-mouse), UI side only: a click in the screen gives the pointer to the machine
/// (the cursor hides and motion is reported as deltas), F12 or leaving the window gives it back. Motion, the wheel and
/// the buttons go to the selected machine's input queue as <see cref="PointerReport"/>s, so they are applied at the
/// next instruction boundary in order with the keys. No machine state is read or written here.
/// </summary>
public sealed class MouseCapture
{
    /// <summary>The key that gives the pointer back. The machine maps no F12, so it never reaches the guest.</summary>
    public const Key ReleaseKey = Key.F12;
    public static readonly double[] Sensitivities = [0.5, 1, 2, 4];

    private readonly Control surface;
    private readonly Func<InputQueue?> queue;
    private readonly Func<bool> hasMouse;
    private readonly IPointerWarp? warp;
    private IPointer? pointer;
    private Point last;
    private double restX, restY, restWheel;
    private MouseButtons buttons;

    public MouseCapture(Control surface, Func<InputQueue?> queue, Func<bool> hasMouse, IPointerWarp? warp = null)
    {
        this.surface = surface ?? throw new ArgumentNullException(nameof(surface));
        this.queue = queue ?? throw new ArgumentNullException(nameof(queue));
        this.hasMouse = hasMouse ?? throw new ArgumentNullException(nameof(hasMouse));
        this.warp = warp ?? PointerWarp.ForThisPlatform();
        surface.AddHandler(InputElement.PointerPressedEvent, Pressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        surface.AddHandler(InputElement.PointerReleasedEvent, Released, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        surface.AddHandler(InputElement.PointerMovedEvent, Moved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        surface.AddHandler(InputElement.PointerWheelChangedEvent, Wheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // The toolkit lets go of a pointer capture when the buttons are released, so holding the pointer is this
        // class's own state; the warp keeps the cursor over the screen, where its motion keeps arriving.
    }

    /// <summary>Whether the machine holds the pointer now.</summary>
    public bool Captured => pointer is not null;

    /// <summary>Machine counts per device-independent pixel of motion: 1 by default.</summary>
    public double Sensitivity { get; set; } = 1;

    /// <summary>Raised when the pointer goes to the machine (true) or comes back (false).</summary>
    public event Action<bool>? CaptureChanged;

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (pointer is null)
        {
            // The click that takes the pointer is not a click in the machine.
            if (e.Pointer.Type != PointerType.Mouse || !hasMouse() || queue() is null) return;
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed) return;
            pointer = e.Pointer;
            e.Pointer.Capture(surface);
            surface.Cursor = new Cursor(StandardCursorType.None);
            last = e.GetPosition(surface);
            restX = restY = restWheel = 0;
            buttons = MouseButtons.None;
            surface.Focus();
            e.Handled = true;
            CaptureChanged?.Invoke(true);
            return;
        }
        Buttons(e.GetCurrentPoint(surface).Properties);
        e.Handled = true;
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (pointer is null) return;
        Buttons(e.GetCurrentPoint(surface).Properties);
        e.Handled = true;
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (pointer is null) return;
        var position = e.GetPosition(surface);
        restX += (position.X - last.X) * Sensitivity;
        restY += (position.Y - last.Y) * Sensitivity;
        last = position;
        var dx = (int)Math.Truncate(restX);
        var dy = (int)Math.Truncate(restY);
        restX -= dx; restY -= dy;
        if (dx != 0 || dy != 0) Send(dx, dy, 0);
        Recentre();
        e.Handled = true;
    }

    private void Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (pointer is null) return;
        restWheel += e.Delta.Y;
        var notches = (int)Math.Truncate(restWheel);
        restWheel -= notches;
        if (notches != 0) Send(0, 0, notches);
        e.Handled = true;
    }

    private void Buttons(PointerPointProperties properties)
    {
        var held = (properties.IsLeftButtonPressed ? MouseButtons.Left : 0) |
            (properties.IsRightButtonPressed ? MouseButtons.Right : 0) |
            (properties.IsMiddleButtonPressed ? MouseButtons.Middle : 0);
        if (held == buttons) return;
        buttons = held;
        Send(0, 0, 0);
    }

    /// <summary>Give the pointer back: the buttons are let go in the machine, the cursor shows again.</summary>
    public void Release()
    {
        if (pointer is null) return;
        var held = pointer;
        pointer = null;
        if (buttons != MouseButtons.None)
        {
            buttons = MouseButtons.None;
            Send(0, 0, 0);
        }
        surface.Cursor = Cursor.Default;
        if (ReferenceEquals(held.Captured, surface)) held.Capture(null);
        CaptureChanged?.Invoke(false);
    }

    private void Send(int dx, int dy, int wheel)
    {
        var target = queue();
        if (target is null) return;
        // Bounded to the device's latch; a host report beyond it would only saturate there.
        target.Enqueue(new PointerReport(Math.Clamp(dx, short.MinValue, short.MaxValue), Math.Clamp(dy, short.MinValue, short.MaxValue),
            Math.Clamp(wheel, sbyte.MinValue, sbyte.MaxValue), buttons));
    }

    /// <summary>Where the platform allows it, the cursor goes back to the screen's middle once it leaves the
    /// middle half, so the PC's screen edge never stops the motion. The warp's own motion event then measures from
    /// the middle and reports nothing.</summary>
    private void Recentre()
    {
        if (warp is null) return;
        var size = surface.Bounds.Size;
        if (size.Width < 8 || size.Height < 8) return;
        if (Math.Abs(last.X - size.Width / 2) < size.Width / 4 && Math.Abs(last.Y - size.Height / 2) < size.Height / 4) return;
        var middle = new Point(Math.Round(size.Width / 2), Math.Round(size.Height / 2));
        var screen = surface.PointToScreen(middle);
        if (warp.MoveTo(screen.X, screen.Y)) last = middle;
    }
}

/// <summary>Moves the PC's cursor to a screen position (device pixels); false when it could not.</summary>
public interface IPointerWarp
{
    bool MoveTo(int x, int y);
}

/// <summary>The platform's cursor warp: SetCursorPos on Windows, XWarpPointer on X11; none elsewhere, where the motion
/// simply stops at the PC's screen edge.</summary>
public static class PointerWarp
{
    public static IPointerWarp? ForThisPlatform()
    {
        if (OperatingSystem.IsWindows()) return new WindowsWarp();
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 }) return new X11Warp();
        return null;
    }

    private sealed class WindowsWarp : IPointerWarp
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);

        public bool MoveTo(int x, int y)
        {
            try { return SetCursorPos(x, y); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    }

    private sealed class X11Warp : IPointerWarp
    {
        [DllImport("libX11.so.6")]
        private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")]
        private static extern IntPtr XDefaultRootWindow(IntPtr display);
        [DllImport("libX11.so.6")]
        private static extern int XWarpPointer(IntPtr display, IntPtr source, IntPtr destination,
            int sourceX, int sourceY, uint sourceWidth, uint sourceHeight, int x, int y);
        [DllImport("libX11.so.6")]
        private static extern int XFlush(IntPtr display);

        private IntPtr display;
        private bool failed;

        public bool MoveTo(int x, int y)
        {
            if (failed) return false;
            try
            {
                if (display == IntPtr.Zero) display = XOpenDisplay(IntPtr.Zero);
                if (display == IntPtr.Zero) { failed = true; return false; }
                XWarpPointer(display, IntPtr.Zero, XDefaultRootWindow(display), 0, 0, 0, 0, x, y);
                XFlush(display);
                return true;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                failed = true;
                return false;
            }
        }
    }
}
