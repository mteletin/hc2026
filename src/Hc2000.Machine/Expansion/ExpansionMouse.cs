using Hc2000.Machine.Io;

namespace Hc2000.Machine.Expansion;

/// <summary>The buttons the host reports, as the device keeps them (and as the latch's first byte gives them).</summary>
[Flags]
public enum MouseButtons : byte
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4,
}

/// <summary>
/// The mouse on the expansion row (hc2000-mouse). The host reports motion, wheel and buttons at an instruction
/// boundary; the device adds the motion into signed accumulators and keeps the buttons.
/// <para>Native ports, exact and main-only:</para>
/// <list type="bullet">
/// <item>0x519D control/status. A write of 1 is TAKE: the accumulated motion, the wheel and the buttons move into
/// the latch in one step, the accumulators clear, the data cursor goes to the latch's first byte and the interrupt
/// re-arms. 2 turns the mouse's interrupt on, 3 turns it off; other values do nothing. A read is the status: bit 0
/// motion or wheel waiting, bit 1 the buttons changed since the last TAKE, bits 2-4 the buttons held now (as in
/// the latch), bit 5 zero, bit 6 the interrupt on, bit 7 one.</item>
/// <item>0x539D data, read-only: the latch, one byte a read: buttons (bit 0 left, 1 right, 2 middle), dx low, dx
/// high, dy low, dy high (signed, x grows to the right and y downward, each saturating at the 16-bit limits), the
/// wheel (signed, positive away from the user); then zero until the next TAKE.</item>
/// </list>
/// <para>The interrupt: while it is on, a report that changes anything raises the row's pointer-changed source
/// (class 0xC0, id 0) once, and no more until the next TAKE, so a moving mouse never floods the row. It is off at
/// power-on, so a program that does not use the mouse never sees the source.</para>
/// <para>The Kempston view, for software written for the Kempston mouse, read-only: 0xFBDF the X counter (8 bits,
/// wrapping, grows to the right), 0xFFDF the Y counter (8 bits, wrapping, grows upward as on that mouse), 0xFADF
/// the buttons, active low (bit 0 right, bit 1 left, bit 2 middle, bit 3 one) with the wheel's 4-bit counter in
/// bits 4-7. Reading it clears nothing; it shares the motion with the native latch.</para>
/// </summary>
public sealed class ExpansionMouse : IPortDevice, ISteadyReadDevice
{
    public const ushort ControlPort = 0x519d;
    public const ushort DataPort = 0x539d;
    public const ushort KempstonButtonsPort = 0xfadf;
    public const ushort KempstonXPort = 0xfbdf;
    public const ushort KempstonYPort = 0xffdf;
    public const int LatchBytes = 6;
    public const byte Take = 1;
    public const byte InterruptOn = 2;
    public const byte InterruptOff = 3;

    private readonly ExpansionRowInterrupt? row;
    private readonly byte[] latch = new byte[LatchBytes];
    private int dx, dy, wheel;
    private MouseButtons buttons;
    private bool buttonsChanged, interruptOn, raised;
    private int cursor = LatchBytes;
    private byte kempstonX, kempstonY, kempstonWheel;

    public ExpansionMouse(ExpansionRowInterrupt? row) => this.row = row;

    /// <summary>The ports a composition adds: the two native rows and the three Kempston rows, all exact.</summary>
    public IReadOnlyList<PortMapping> Mappings() =>
    [
        new(ControlPort, 0xffff, this, PortAccess.ReadWrite),
        new(DataPort, 0xffff, this, PortAccess.Read),
        new(KempstonButtonsPort, 0xffff, this, PortAccess.Read),
        new(KempstonXPort, 0xffff, this, PortAccess.Read),
        new(KempstonYPort, 0xffff, this, PortAccess.Read),
    ];

    /// <summary>The buttons held now.</summary>
    public MouseButtons Buttons => buttons;

    /// <summary>Whether the guest turned the mouse's interrupt on.</summary>
    public bool InterruptEnabled => interruptOn;

    /// <summary>Each report as the host gave it, for the X2's pointer that follows the mouse (hc2000-mouse-cursor-driver).</summary>
    internal Action<int, int, int, MouseButtons>? Reported { get; set; }

    /// <summary>The motion not yet taken (for the host and tests; the guest reads it through TAKE).</summary>
    public (int Dx, int Dy, int Wheel) Waiting => (dx, dy, wheel);

    /// <summary>One host report, applied at an instruction boundary on the emulation owner: motion in machine
    /// counts (x to the right, y downward), the wheel in notches (positive away from the user) and the buttons
    /// held now.</summary>
    public void Report(int deltaX, int deltaY, int deltaWheel, MouseButtons held)
    {
        if (((byte)held & ~7) != 0) throw new ArgumentOutOfRangeException(nameof(held));
        var changed = false;
        if (deltaX != 0 || deltaY != 0)
        {
            dx = Saturate(dx + (long)deltaX, short.MinValue, short.MaxValue);
            dy = Saturate(dy + (long)deltaY, short.MinValue, short.MaxValue);
            kempstonX = unchecked((byte)(kempstonX + deltaX));
            kempstonY = unchecked((byte)(kempstonY - deltaY));
            changed = true;
        }
        if (deltaWheel != 0)
        {
            wheel = Saturate(wheel + (long)deltaWheel, sbyte.MinValue, sbyte.MaxValue);
            kempstonWheel = (byte)((kempstonWheel + deltaWheel) & 0x0f);
            changed = true;
        }
        if (held != buttons)
        {
            buttons = held;
            buttonsChanged = true;
            changed = true;
        }
        if (changed) Arm();
        Reported?.Invoke(deltaX, deltaY, deltaWheel, held);
    }

    /// <summary>All mouse port reads depend only on internal latch/accumulator state (no scheduler, interrupt, or
    /// cross-CPU side effects), so the main CPU can read the mouse inside a fast quantum or parallel slice.</summary>
    public bool ReadIsSteady(ushort port) => port is ControlPort or DataPort or KempstonButtonsPort or KempstonXPort or KempstonYPort;

    public byte Read(ushort port, long masterTick) => port switch
    {
        ControlPort => (byte)(0x80 | (interruptOn ? 0x40 : 0) | ((byte)buttons << 2) |
            (buttonsChanged ? 2 : 0) | (dx != 0 || dy != 0 || wheel != 0 ? 1 : 0)),
        DataPort => cursor < LatchBytes ? latch[cursor++] : (byte)0,
        KempstonXPort => kempstonX,
        KempstonYPort => kempstonY,
        KempstonButtonsPort => (byte)((kempstonWheel << 4) | 0x08 |
            (~(((buttons & MouseButtons.Right) != 0 ? 1 : 0) | ((buttons & MouseButtons.Left) != 0 ? 2 : 0) |
               ((buttons & MouseButtons.Middle) != 0 ? 4 : 0)) & 7)),
        _ => 0xff
    };

    public void Write(ushort port, byte value, long masterTick)
    {
        if (port != ControlPort) return;
        switch (value)
        {
            case Take:
                latch[0] = (byte)buttons;
                latch[1] = (byte)dx; latch[2] = (byte)(dx >> 8);
                latch[3] = (byte)dy; latch[4] = (byte)(dy >> 8);
                latch[5] = (byte)(sbyte)wheel;
                dx = dy = wheel = 0;
                buttonsChanged = false;
                cursor = 0;
                raised = false;
                break;
            case InterruptOn:
                interruptOn = true;
                if (dx != 0 || dy != 0 || wheel != 0 || buttonsChanged) Arm();
                break;
            case InterruptOff:
                interruptOn = false;
                break;
        }
    }

    private void Arm()
    {
        if (!interruptOn || raised || row is null) return;
        raised = true;
        row.Raise(ExpansionRowInterruptSource.PointerChanged, 0);
    }

    private static int Saturate(long value, int min, int max) => (int)Math.Clamp(value, min, max);

    /// <summary>The device's state, or null at its power-on state, so a snapshot of a machine whose mouse was never
    /// used is the same file it was before the mouse existed.</summary>
    internal ExpansionMouseState? CaptureState()
    {
        var state = new ExpansionMouseState(interruptOn, raised, (short)dx, (short)dy, (sbyte)wheel, (byte)buttons,
            buttonsChanged, latch.ToArray(), (byte)cursor, kempstonX, kempstonY, kempstonWheel);
        return state.IsPowerOn ? null : state;
    }

    /// <summary>Adopt a validated state; null is the power-on state.</summary>
    internal void AdoptState(ExpansionMouseState? state)
    {
        state ??= ExpansionMouseState.PowerOn;
        if (!state.Valid) throw new ArgumentException("Invalid mouse state.", nameof(state));
        interruptOn = state.InterruptOn; raised = state.Raised;
        dx = state.Dx; dy = state.Dy; wheel = state.Wheel;
        buttons = (MouseButtons)state.Buttons; buttonsChanged = state.ButtonsChanged;
        state.Latch.CopyTo(latch, 0); cursor = state.Cursor;
        kempstonX = state.KempstonX; kempstonY = state.KempstonY; kempstonWheel = state.KempstonWheel;
    }
}

/// <summary>The mouse's snapshot state (additive on the expansion root, written only when not at power-on).</summary>
internal sealed record ExpansionMouseState(bool InterruptOn, bool Raised, short Dx, short Dy, sbyte Wheel, byte Buttons,
    bool ButtonsChanged, byte[] Latch, byte Cursor, byte KempstonX, byte KempstonY, byte KempstonWheel)
{
    internal static ExpansionMouseState PowerOn { get; } =
        new(false, false, 0, 0, 0, 0, false, new byte[ExpansionMouse.LatchBytes], ExpansionMouse.LatchBytes, 0, 0, 0);

    internal bool Valid => Latch is { Length: ExpansionMouse.LatchBytes } && Cursor <= ExpansionMouse.LatchBytes &&
        Buttons <= 7 && KempstonWheel <= 15 && Latch[0] <= 7;

    internal bool IsPowerOn => !InterruptOn && !Raised && Dx == 0 && Dy == 0 && Wheel == 0 && Buttons == 0 &&
        !ButtonsChanged && Latch.All(b => b == 0) && Cursor == ExpansionMouse.LatchBytes &&
        KempstonX == 0 && KempstonY == 0 && KempstonWheel == 0;
}
