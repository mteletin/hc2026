namespace Hc2000.Machine.Floppy;

/// <summary>Independent device rates. The 4-MHz control clock and RC/index pulse defaults are uncalibrated hardware choices.</summary>
public sealed record FdcTiming(long MasterHz = 17_734_475, long FdcHz = 4_000_000,
    int MfmBitsPerSecond = 250_000, int Rpm = 300, int IndexPulseMicroseconds = 2000)
{
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MasterHz);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(FdcHz);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MfmBitsPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Rpm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(IndexPulseMicroseconds);
        if ((Int128)MasterHz * 8 < MfmBitsPerSecond || (Int128)IndexPulseMicroseconds * Rpm >= 60_000_000)
            throw new ArgumentOutOfRangeException(nameof(MfmBitsPerSecond), "Device periods must be resolvable in master ticks.");
    }
    internal static long Ceil(Int128 numerator, long denominator) => checked((long)((numerator + denominator - 1) / denominator));
    public long ControlCycles(long cycles) => Ceil((Int128)MasterHz * cycles, FdcHz);
    public long Revolutions(long count = 1) => Ceil((Int128)MasterHz * 60 * count, Rpm);
    /// <summary>Master ticks for <paramref name="bytes"/> bytes at the data rate (FM is half the MFM rate).</summary>
    public long ByteTimes(long bytes, bool mfm) => Ceil((Int128)MasterHz * 8 * bytes, mfm ? MfmBitsPerSecond : MfmBitsPerSecond / 2);
    public long MotorTicks => Ceil((Int128)MasterHz * 17, 10); // approximate 1.7-s RC monostable

    /// <summary>This timing as the main CPU's clock sees it (hc2000-accelerated-clock-domains): the board's mechanics
    /// (steps, head load, the disk's turn, its bytes, the motor's monostable) take as many of the CPU's T-states as at
    /// the faithful clock, so a ROM whose waits are counted in its own loops finds the drive where it would have.
    /// <paramref name="numerator"/>/<paramref name="denominator"/> is the CPU's master ticks per T-state; at the
    /// faithful 5/1 this is the timing itself, exact. At a turbo clock the mechanics run proportionally faster: only
    /// the faithful clock is mechanically faithful.</summary>
    public FdcTiming ForCpu(long numerator, long denominator)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(denominator);
        if (numerator == 5 * denominator) return this;
        // MasterHz x (ticks per T-state / 5), rounded to the nearest tick a second.
        var scaled = (long)(((Int128)MasterHz * numerator * 2 + 5 * (Int128)denominator) / (10 * (Int128)denominator));
        return this with { MasterHz = Math.Max(scaled, (MfmBitsPerSecond + 7) / 8) };
    }
}

public sealed record DriveProfile(int Cylinders = 80, int Sides = 2)
{
    internal void Validate()
    {
        // 40/80: the 3.5" mechanisms. 86: the COBRA 5.25" reference-drive profile the shared 8272 core
        // serves (the 860K format is 86 tracks, cpm860k-ro.html); a supported virtual capacity, not a
        // claim that every stock mechanism had 86 physical steps.
        if (Cylinders is not (40 or 80 or 86) || Sides is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(Cylinders));
    }
}
