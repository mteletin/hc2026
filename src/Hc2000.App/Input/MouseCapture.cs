using System.Diagnostics;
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
    public static readonly double[] Sensitivities = [0.25, 0.5, 1, 2, 4];

    private readonly Control surface;
    private readonly Func<InputQueue?> queue;
    private readonly Func<bool> hasMouse;
    private readonly IPointerWarp? warp;
    private IPointer? pointer;
    private Point last;
    private bool warpPending;
    private Point warpTarget;
    private long warpPendingStamp;
    private double restX, restY, restWheel;
    private int pendingDx, pendingDy;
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

    /// <summary>When true, motion-only deltas accumulate on the UI thread and are flushed on
    /// <see cref="FlushPendingMotion"/> (and immediately on button, wheel, or release transitions)
    /// so high-rate OS pointer events do not flood the input queue.</summary>
    public bool CoalesceMotion { get; set; }

    /// <summary>Flushes any accumulated coalesced motion as one report.</summary>
    public void FlushPendingMotion()
    {
        if (pendingDx == 0 && pendingDy == 0) return;
        var dx = pendingDx;
        var dy = pendingDy;
        pendingDx = 0;
        pendingDy = 0;
        Send(dx, dy, 0);
    }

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
            warpPending = false;
            restX = restY = restWheel = 0;
            pendingDx = pendingDy = 0;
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
        double deltaX, deltaY;
        if (warpPending)
        {
            var dwx = position.X - warpTarget.X;
            var dwy = position.Y - warpTarget.Y;
            var dlx = position.X - last.X;
            var dly = position.Y - last.Y;
            var distWarpSq = dwx * dwx + dwy * dwy;
            var distLastSq = dlx * dlx + dly * dly;
            if (distWarpSq <= distLastSq)
            {
                warpPending = false;
                // Ignore sub-pixel DPI rounding on the synthetic warp event itself; keep any real
                // post-warp motion the OS coalesced onto it.
                if (distWarpSq <= 1.0)
                {
                    deltaX = 0;
                    deltaY = 0;
                }
                else
                {
                    deltaX = dwx;
                    deltaY = dwy;
                }
            }
            else
            {
                // Stale pre-warp OS event that was already queued before SetCursorPos/XWarpPointer:
                // measure from the previous pre-warp position instead of jumping from the center.
                deltaX = dlx;
                deltaY = dly;
                if (Stopwatch.GetElapsedTime(warpPendingStamp).TotalMilliseconds > 50.0)
                    warpPending = false;
            }
        }
        else
        {
            deltaX = position.X - last.X;
            deltaY = position.Y - last.Y;
        }
        last = position;
        restX += deltaX * Sensitivity;
        restY += deltaY * Sensitivity;
        var dx = (int)Math.Truncate(restX);
        var dy = (int)Math.Truncate(restY);
        restX -= dx; restY -= dy;
        if (dx != 0 || dy != 0)
        {
            if (CoalesceMotion)
            {
                pendingDx = Math.Clamp(pendingDx + dx, short.MinValue, short.MaxValue);
                pendingDy = Math.Clamp(pendingDy + dy, short.MinValue, short.MaxValue);
            }
            else
            {
                Send(dx, dy, 0);
            }
        }
        if (!warpPending) Recentre();
        e.Handled = true;
    }

    private void Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (pointer is null) return;
        restWheel += e.Delta.Y;
        var notches = (int)Math.Truncate(restWheel);
        restWheel -= notches;
        if (notches != 0)
        {
            var dx = pendingDx;
            var dy = pendingDy;
            pendingDx = 0;
            pendingDy = 0;
            Send(dx, dy, notches);
        }
        e.Handled = true;
    }

    private void Buttons(PointerPointProperties properties)
    {
        var held = (properties.IsLeftButtonPressed ? MouseButtons.Left : 0) |
            (properties.IsRightButtonPressed ? MouseButtons.Right : 0) |
            (properties.IsMiddleButtonPressed ? MouseButtons.Middle : 0);
        if (held == buttons) return;
        buttons = held;
        var dx = pendingDx;
        var dy = pendingDy;
        pendingDx = 0;
        pendingDy = 0;
        Send(dx, dy, 0);
    }

    /// <summary>Give the pointer back: the buttons are let go in the machine, the cursor shows again.</summary>
    public void Release()
    {
        if (pointer is null) return;
        var held = pointer;
        pointer = null;
        warpPending = false;
        var dx = pendingDx;
        var dy = pendingDy;
        pendingDx = 0;
        pendingDy = 0;
        if (buttons != MouseButtons.None || dx != 0 || dy != 0)
        {
            buttons = MouseButtons.None;
            Send(dx, dy, 0);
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
    /// middle half, so the PC's screen edge never stops the motion. Stale pre-warp events still measure from
    /// the pre-warp position until the warp lands near the middle, preventing synthetic jumps.</summary>
    private void Recentre()
    {
        if (warp is null) return;
        var size = surface.Bounds.Size;
        if (size.Width < 8 || size.Height < 8) return;
        if (Math.Abs(last.X - size.Width / 2) < size.Width / 4 && Math.Abs(last.Y - size.Height / 2) < size.Height / 4) return;
        var middle = new Point(Math.Round(size.Width / 2), Math.Round(size.Height / 2));
        var screen = surface.PointToScreen(middle);
        if (warp.MoveTo(screen.X, screen.Y))
        {
            warpPending = true;
            warpTarget = middle;
            warpPendingStamp = Stopwatch.GetTimestamp();
        }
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
