using Hc2000.Machine.Timing;

namespace Hc2000.Machine.Floppy;

/// <summary>05/07 latch and board wiring. Caller synchronizes the shared scheduler before every port effect.</summary>
public sealed class FloppyController
{
    private readonly DeviceScheduler scheduler;
    private readonly int motorDeviceId;
    /// <summary>The FDC's scheduler device id (the controller's stable base id).</summary>
    public int FdcDeviceId { get; }
    public FloppyDrive DriveA { get; }
    public FloppyDrive DriveB { get; }
    public Fdc8272 Fdc { get; }
    internal long MasterTick => scheduler.Now;
    public byte Latch { get; private set; }
    public bool MotorTimerRunning { get; private set; }
    public bool DriveB80TrackJumper { get; }
    /// <summary>The board's timing at the faithful clock (what a snapshot records).</summary>
    public FdcTiming Timing { get; }
    /// <summary>Opt-in fdc.instant profile upgrade; faithful timing is the default.</summary>
    public bool Instant { get; }

    private readonly CpuDeviceTimeAdapter? cpuClock;
    private (long, long) scaledFor = (5, 1);
    private FdcTiming scaled;

    private static bool IsUnrestrainedMax(long numerator, long denominator) =>
        numerator == MainCpuSpeedInfo.MaxNominalNumerator && denominator == MainCpuSpeedInfo.MaxNominalDenominator;

    private bool IsUnrestrainedMaxClock => cpuClock is { Mapper: var m } && IsUnrestrainedMax(m.Numerator, m.Denominator);

    /// <summary>The timing the board runs at now: <see cref="Timing"/> as the main CPU's current clock sees it
    /// (<see cref="FdcTiming.ForCpu"/>), so a live speed switch carries the drive along. Under unrestrained
    /// <see cref="MainCpuSpeed.Max"/>, master ticks advance in real wall-clock time so the motor monostable
    /// keeps faithful real-time duration while transfers run deadline-free.</summary>
    public FdcTiming CurrentTiming
    {
        get
        {
            var rate = cpuClock is { Mapper: var mapper } && !IsUnrestrainedMax(mapper.Numerator, mapper.Denominator)
                ? (mapper.Numerator, mapper.Denominator)
                : (5L, 1L);
            if (rate != scaledFor) { scaled = Timing.ForCpu(rate.Item1, rate.Item2); scaledFor = rate; }
            return scaled;
        }
    }

    /// <remarks>Reserves stable IDs base..base+5 (FDC, motor, four seek engines). No decoder or DMA path lives here.</remarks>
    /// <param name="cpuClock">The main CPU's clock (null: the faithful clock): the board's mechanics follow its master
    /// ticks per T-state, and a live switch carries what is in flight over (hc2000-accelerated-clock-domains).</param>
    public FloppyController(DeviceScheduler scheduler, int stableDeviceId, FloppyDrive driveA, FloppyDrive driveB,
        FdcTiming? timing = null, bool driveB80TrackJumper = false, bool instant = false,
        CpuDeviceTimeAdapter? cpuClock = null)
    {
        this.scheduler = scheduler;
        Instant = instant;
        FdcDeviceId = stableDeviceId;
        DriveA = driveA; DriveB = driveB;
        DriveB80TrackJumper = driveB80TrackJumper;
        Timing = timing ?? new(); Timing.Validate();
        scaled = Timing;
        this.cpuClock = cpuClock;
        motorDeviceId = checked(stableDeviceId + 1);
        scheduler.RegisterDevice(motorDeviceId, _ => { MotorTimerRunning = false; UpdateMotors(); });
        Fdc = new(scheduler, stableDeviceId, DriveFor, Timing, instant, () => CurrentTiming, () => IsUnrestrainedMaxClock);
        if (cpuClock is not null) cpuClock.MapperInstalled += Retime;
    }

    // A live speed switch, at its boundary: every floppy deadline in flight (the controller's phase, a step, the head's
    // unload, the motor's tail) moves to as many of the CPU's T-states away as it was, the byte and step clocks go on at
    // the new rate from there, and each turning disk keeps its angle. A command in flight ends as it would have.
    private void Retime(CpuTimeMapper from, CpuTimeMapper to)
    {
        if (Instant) return;
        var fromMax = IsUnrestrainedMax(from.Numerator, from.Denominator);
        var toMax = IsUnrestrainedMax(to.Numerator, to.Denominator);
        var (fromN, fromD) = fromMax ? (5L, 1L) : (from.Numerator, from.Denominator);
        var (toN, toD) = toMax ? (5L, 1L) : (to.Numerator, to.Denominator);
        // Master ticks at the new clock for one at the old: (toN / toD) / (fromN / fromD).
        var numerator = checked(toN * fromD);
        var denominator = checked(toD * fromN);
        if (numerator == denominator && fromMax == toMax) return;
        var now = scheduler.Now;
        long Scale(long due) => due <= now || numerator == denominator
            ? due
            : checked(now + Math.Max(1, FdcTiming.Ceil((Int128)(due - now) * numerator, denominator)));
        if (numerator != denominator)
        {
            var before = Timing.ForCpu(fromN, fromD);
            foreach (var item in scheduler.PendingEvents.Where(e => e.DeviceId == motorDeviceId))
            {
                scheduler.Cancel(item.InsertionSequence);
                scheduler.Schedule(item with { DueTick = Scale(item.DueTick), InsertionSequence = 0, DueTime = null });
            }
            DriveA.Retime(now, before, CurrentTiming);
            DriveB.Retime(now, before, CurrentTiming);
        }
        Fdc.Retime(Scale, fromMax, toMax);
    }

    private FloppyDrive? DriveFor(int unit) => unit switch
    {
        0 when (Latch & 2) != 0 => DriveA,
        1 when (Latch & 4) != 0 => DriveB,
        _ => null
    };

    public byte ReadLatch() => (byte)(0xfc | (DriveB80TrackJumper ? 2 : 0) |
        (MotorTimerRunning && (Latch & 6) != 0 ? 0 : 1));

    public void WriteLatch(byte value)
    {
        var previous = Latch;
        Latch = (byte)(value & 0x1f);
        // b3 (D3) through a 7406 triggers the LM555 motor monostable and discharges its capacitor
        // (schematics.md §6). While D3 is held the 555 trigger stays asserted: the capacitor cannot
        // recharge, so the 1.7 s one-shot cannot run and the motor stays on. Only after D3 is released
        // does the capacitor recharge over the RC monostable (the 1.7 s discharge tail).
        bool held = (Latch & 8) != 0, wasHeld = (previous & 8) != 0;
        if (held)
        {
            scheduler.InvalidateDevice(motorDeviceId); // trigger held: discharge, cancel any pending tail
            MotorTimerRunning = true;                  // 555 output high while the trigger is asserted
        }
        else if (wasHeld)
        {
            scheduler.InvalidateDevice(motorDeviceId);
            scheduler.Schedule(new(checked(scheduler.Now + CurrentTiming.MotorTicks), EventPhase.Controller,
                motorDeviceId, 0, scheduler.Generation(motorDeviceId))); // discharge tail, due in absolute time
            MotorTimerRunning = true;
        }
        UpdateMotors();
        Fdc.LogLatch((byte)(value & 0x1f));
        Fdc.SetReset((Latch & 0x10) == 0);
        if ((Latch & 1) != 0 && (previous & 1) == 0) Fdc.TerminalCount();
    }

    private void UpdateMotors()
    {
        DriveA.SetMotor(MotorTimerRunning && (Latch & 2) != 0, scheduler.Now);
        DriveB.SetMotor(MotorTimerRunning && (Latch & 4) != 0, scheduler.Now);
    }

    /// <summary>The scheduler id of the common RC motor timer event.</summary>
    public int MotorDeviceId => motorDeviceId;

    /// <summary>Restores the latch and RC-timer mark of a captured idle snapshot onto a fresh
    /// controller (snapshot restore). Drives and the FDC restore around it; no motor update or
    /// reset pulse is raised here, because the restored drives already carry the snapshot state.</summary>
    internal void RestoreIdle(byte latch, bool motorTimerRunning)
    {
        if (Latch != 0 || MotorTimerRunning)
            throw new InvalidOperationException("Controller restore requires a fresh latch.");
        Latch = (byte)(latch & 0x1f);
        MotorTimerRunning = motorTimerRunning;
    }
}
