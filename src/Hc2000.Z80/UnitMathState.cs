using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80;

/// <summary>
/// Fast-path state for the compute/driver unit math port (ports with low 5 bits == 0x13:
/// 0x13 X low, 0x33 X high, 0x53 MULU, 0x73 MULS, 0x93 DIVU, 0xB3 DIVS).
/// Held by the unit and attached to <see cref="PagedMemory.Math"/> so the TurboCore JIT can execute
/// math-port OUT/IN instructions via direct non-virtual calls instead of boxed interface dispatch.
/// </summary>
public sealed class UnitMathState
{
    public const ushort PortMatch = 0x13;
    public const ushort PortMask = 0x1f;
    public const ushort WindowAddress = 0xfff8;

    private const byte StatusSuccess = 0;
    private const byte StatusDivideByZero = 1;
    private const byte StatusOverflow = 3;
    private const byte StatusInternalFailure = 7;

    public ushort Low;
    public ushort High;
    public byte Status;

    public void Reset()
    {
        Low = 0;
        High = 0;
        Status = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ReadFast(UnitMathState state) => state.Status;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteFast(UnitMathState state, ushort port, byte value, PagedMemory pages)
    {
        var register = (port >> 5) & 7;
        var operand = (ushort)((port & 0xff00) | value);
        if (register == 0) { state.Low = operand; return; }
        if (register == 1) { state.High = operand; return; }
        if ((uint)(register - 2) <= 3u)
            ExecuteAndStore(state, register, operand, pages);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExecuteAndStore(UnitMathState state, int register, ushort y, PagedMemory pages)
    {
        byte status;
        ushort r14, low, high;
        switch (register)
        {
            case 2: // MULU
            {
                var product = (long)state.Low * y;
                status = StatusSuccess;
                r14 = (ushort)(product >> 14);
                low = (ushort)product;
                high = (ushort)(product >> 16);
                break;
            }
            case 3: // MULS
            {
                var product = (int)(short)state.Low * (short)y;
                status = StatusSuccess;
                r14 = (ushort)(product >> 14);
                low = (ushort)product;
                high = (ushort)(product >> 16);
                break;
            }
            case 4: // DIVU
            {
                if (y == 0) { status = StatusDivideByZero; r14 = low = high = 0; break; }
                var dividend = (uint)((state.High << 16) | state.Low);
                var quotient = dividend / y;
                if (quotient > ushort.MaxValue) { status = StatusOverflow; r14 = low = high = 0; break; }
                status = StatusSuccess;
                r14 = (ushort)quotient;
                low = (ushort)quotient;
                high = (ushort)(dividend % y);
                break;
            }
            default: // 5: DIVS
            {
                if (y == 0) { status = StatusDivideByZero; r14 = low = high = 0; break; }
                var dividend = (long)(int)((state.High << 16) | state.Low);
                var divisor = (short)y;
                var quotient = dividend / divisor;
                if (quotient is < short.MinValue or > short.MaxValue) { status = StatusOverflow; r14 = low = high = 0; break; }
                status = StatusSuccess;
                r14 = (ushort)quotient;
                low = (ushort)quotient;
                high = (ushort)(dividend % divisor);
                break;
            }
        }

        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(pages.Writable), 3))
        {
            state.Status = StatusInternalFailure;
            return;
        }
        state.Status = status;
        ulong packed = r14 | ((ulong)status << 16) | ((ulong)low << 32) | ((ulong)high << 48);
        if (!pages.LogUndo)
        {
            var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(pages.Bases), 3) + 0x3ff8;
            ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(pages.Ram), at);
            if (!BitConverter.IsLittleEndian) packed = BinaryPrimitives.ReverseEndianness(packed);
            Unsafe.WriteUnaligned(ref dst, packed);
            pages.Cache?.InvalidatePage(WindowAddress);
            return;
        }
        pages.WriteMathWindow(packed);
    }
}
