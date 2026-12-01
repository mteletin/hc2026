namespace Hc2000.Machine.Io;

[Flags]
public enum PortAccess { Read = 1, Write = 2, ReadWrite = Read | Write }

public enum CpuPortRole { Main, Compute, Driver }

/// <summary>Host-owned identity, not a guest selector or a permission capability.</summary>
public readonly record struct CpuPortOrigin(uint UnitId, ulong Epoch, CpuPortRole Role,
    ulong OwnershipEpoch = 0, ulong Incarnation = 0);

/// <summary>
/// Pure, bounded owner-thread admission. Implementations validate current identity,
/// epoch, role, direction and endpoint ownership from host-owned facts on every call.
/// </summary>
public interface IPortOriginPolicy
{
    bool Allows(in CpuPortOrigin origin, ushort port, PortAccess access);
}

/// <summary>An immutable host-origin binding to one decoder, with no raw endpoint access.</summary>
public sealed class CpuPortView
{
    private readonly PortDecoder decoder;
    private readonly CpuPortOrigin origin;

    internal CpuPortView(PortDecoder decoder, CpuPortOrigin origin)
    {
        this.decoder = decoder;
        this.origin = origin;
    }

    internal CpuPortView BindTo(PortDecoder ports)
    {
        if (!ReferenceEquals(decoder, ports))
            throw new ArgumentException("Port view belongs to another decoder.", nameof(ports));
        return this;
    }

    public byte Read(ushort port, long masterTick, bool m1 = false) =>
        decoder.Read(in origin, port, masterTick, m1);

    public void Write(ushort port, byte value, long masterTick, bool m1 = false) =>
        decoder.Write(in origin, port, value, masterTick, m1);

    /// <summary>Whether this origin's read of <paramref name="port"/> is steady (see <see cref="ISteadyReadDevice"/>).</summary>
    public bool ReadIsSteady(ushort port) => decoder.ReadIsSteady(in origin, port);

    /// <summary>Whether this origin's write to <paramref name="port"/> is steady (see <see cref="ISteadyWriteDevice"/>).</summary>
    public bool WriteIsSteady(ushort port) => decoder.WriteIsSteady(in origin, port);
}

/// <summary>Called on the emulation thread after the caller drains device time to masterTick.</summary>
public interface IPortDevice
{
    byte Read(ushort port, long masterTick);
    void Write(ushort port, byte value, long masterTick);
}

/// <summary>A device some of whose port reads are steady: the value a read gives follows from the device's state alone,
/// which changes only in the device's own scheduled events, in the main's accesses to it and in host operations, and the
/// read uses no time and changes nothing but what only the main's own later accesses read (a response cursor of its
/// own, say). Between two events of the machine such a read gives what the frontier path would, so the main may take it
/// inside a quantum that ends before the next event (hc2000-fast-emulation, the main's quanta). A read that depends on
/// the time, or that moves state another CPU or an event reads (an interrupt line, a shared FIFO), is not steady.</summary>
public interface ISteadyReadDevice
{
    bool ReadIsSteady(ushort port);
}

/// <summary>A device some of whose port writes are steady: the write uses no time (a tick it is given only checks that
/// the device is drained), schedules nothing and raises no line, and what it changes is read only by the main's own later
/// accesses or by the device's events. Made anywhere between two events of the machine it leaves the device as the
/// frontier path would, so the main may make it inside a quantum (hc2000-fast-emulation: a request goes to the expansion
/// root, and a frame to the X2, one OUT a byte).</summary>
public interface ISteadyWriteDevice
{
    bool WriteIsSteady(ushort port);
}

public sealed class PortDevice(Func<ushort, long, byte>? read = null,
    Action<ushort, byte, long>? write = null) : IPortDevice
{
    public byte Read(ushort port, long masterTick) => read?.Invoke(port, masterTick) ?? 0xff;
    public void Write(ushort port, byte value, long masterTick) => write?.Invoke(port, value, masterTick);
}

public sealed record PortMapping(ushort Match, ushort Mask, IPortDevice Device, PortAccess Access);

/// <summary>One admitted port access as a device saw it: who, which port, the byte and when.</summary>
public readonly record struct PortAccessRecord(CpuPortOrigin Origin, ushort Port, byte Value, long MasterTick, PortAccess Access);

/// <summary>Profile-supplied partial decode. Directional overlaps are construction errors, not priority rules.</summary>
public sealed class PortDecoder
{
    private readonly PortMapping[] mappings;
    private readonly IPortOriginPolicy policy;
    private readonly CpuPortOrigin mainOrigin;

    public PortDecoder(IEnumerable<PortMapping> mappings)
        : this(mappings, new LegacyMainPolicy(), new CpuPortOrigin(0, 0, CpuPortRole.Main))
    {
    }

    public PortDecoder(IEnumerable<PortMapping> mappings, IPortOriginPolicy policy, CpuPortOrigin mainOrigin)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(policy);
        this.policy = policy;
        this.mainOrigin = mainOrigin;
        this.mappings = mappings.ToArray();
        for (var i = 0; i < this.mappings.Length; i++)
        {
            var row = this.mappings[i];
            ArgumentNullException.ThrowIfNull(row);
            ArgumentNullException.ThrowIfNull(row.Device);
            if ((row.Match & ~row.Mask) != 0 || row.Access is < PortAccess.Read or > PortAccess.ReadWrite)
                throw new ArgumentException("Invalid port match/mask/access.", nameof(mappings));
            for (var j = 0; j < i; j++)
            {
                var other = this.mappings[j];
                if ((row.Access & other.Access) != 0 &&
                    ((row.Match ^ other.Match) & row.Mask & other.Mask) == 0)
                    throw new ArgumentException("Overlapping port mappings in the same direction.", nameof(mappings));
            }
        }
    }

    public CpuPortView CreateView(CpuPortOrigin origin) => new(this, origin);

    /// <summary>Measurement and diagnosis only (hc2000-x2-visual-benchmark): told of every access a
    /// device admitted, after the device handled it. It must not touch the machine. Null by default.</summary>
    public Action<PortAccessRecord>? Observer { get; set; }

    public byte Read(ushort port, long masterTick, bool m1 = false) =>
        Read(in mainOrigin, port, masterTick, m1);

    internal byte Read(in CpuPortOrigin origin, ushort port, long masterTick, bool m1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(masterTick);
        if (!m1)
            foreach (var row in mappings)
                if ((row.Access & PortAccess.Read) != 0 && (port & row.Mask) == row.Match)
                {
                    if (policy.Allows(in origin, port, PortAccess.Read))
                    {
                        // Forward the exact admitted origin exactly once; never fall back to the
                        // legacy overload after an origin-aware delivery (see IOriginPortDevice).
                        var value = row.Device is IOriginPortDevice originDevice
                            ? originDevice.Read(in origin, port, masterTick)
                            : row.Device.Read(port, masterTick);
                        Observer?.Invoke(new(origin, port, value, masterTick, PortAccess.Read));
                        return value;
                    }
                    return (byte)0xff;
                }
        return 0xff;
    }

    public void Write(ushort port, byte value, long masterTick, bool m1 = false) =>
        Write(in mainOrigin, port, value, masterTick, m1);

    /// <summary>Whether a read of <paramref name="port"/> by <paramref name="origin"/> is steady: no device answers it
    /// (it floats high), or the device that does says its read is steady (<see cref="ISteadyReadDevice"/>). Never with an
    /// observer, which must see every access in its place.</summary>
    internal bool ReadIsSteady(in CpuPortOrigin origin, ushort port) => Steady(port, PortAccess.Read);

    /// <summary>Whether a write to <paramref name="port"/> by <paramref name="origin"/> is steady: no device takes it, or
    /// the device that does says its write is steady (<see cref="ISteadyWriteDevice"/>). Never with an observer.</summary>
    internal bool WriteIsSteady(in CpuPortOrigin origin, ushort port) => Steady(port, PortAccess.Write);

    private bool Steady(ushort port, PortAccess access)
    {
        if (Observer is not null) return false;
        steady ??= new byte[65536];
        // Per port two bits a direction: looked up, and steady (the mappings never change).
        var shift = access == PortAccess.Read ? 0 : 2;
        var known = steady[port] >> shift & 3;
        if (known == 0)
        {
            var answer = true;
            foreach (var row in mappings)
                if ((row.Access & access) != 0 && (port & row.Mask) == row.Match)
                {
                    answer = access == PortAccess.Read
                        ? row.Device is ISteadyReadDevice reads && reads.ReadIsSteady(port)
                        : row.Device is ISteadyWriteDevice writes && writes.WriteIsSteady(port);
                    break;
                }
            known = answer ? 3 : 1;
            steady[port] |= (byte)(known << shift);
        }
        return known == 3;
    }

    private byte[]? steady;

    internal void Write(in CpuPortOrigin origin, ushort port, byte value, long masterTick, bool m1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(masterTick);
        if (m1) return;
        foreach (var row in mappings)
            if ((row.Access & PortAccess.Write) != 0 && (port & row.Mask) == row.Match)
            {
                if (policy.Allows(in origin, port, PortAccess.Write))
                {
                    // Forward the exact admitted origin exactly once; never fall back to the
                    // legacy overload after an origin-aware delivery (see IOriginPortDevice).
                    if (row.Device is IOriginPortDevice originDevice)
                        originDevice.Write(in origin, port, value, masterTick);
                    else
                        row.Device.Write(port, value, masterTick);
                    Observer?.Invoke(new(origin, port, value, masterTick, PortAccess.Write));
                }
                return;
            }
    }

    /// <summary>INTA floats high; it never invokes port devices.</summary>
    public static byte IntVector() => 0xff;

    private sealed class LegacyMainPolicy : IPortOriginPolicy
    {
        public bool Allows(in CpuPortOrigin origin, ushort port, PortAccess access) =>
            origin == new CpuPortOrigin(0, 0, CpuPortRole.Main);
    }
}
