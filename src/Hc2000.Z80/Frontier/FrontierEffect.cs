namespace Hc2000.Z80.Frontier;

public enum FrontierEffectKind : byte { Internal, M1Read, MemoryRead, MemoryWrite, PortRead, PortWrite, InterruptAck }

/// <summary>A bus effect to be performed once by the machine owner, never by the CPU.</summary>
public readonly record struct FrontierEffect(long AtCpuTState, FrontierEffectKind Kind, ushort Address,
    byte WriteValue = 0, bool InstructionStart = false);

/// <summary>Return instruction that actually popped a target, not inferred from PC or SP.
/// BaseRet includes taken conditional RET; EdRet covers the RETN/RETI opcode family.
/// Neither identifies which call or interrupt frame was unwound.</summary>
public enum FrontierReturnKind : byte { None, BaseRet, EdRet }

public readonly record struct FrontierCommit(bool Retired)
{
    public FrontierReturnKind ReturnKind { get; internal init; }
    public ushort? CallTarget { get; internal init; }
}
