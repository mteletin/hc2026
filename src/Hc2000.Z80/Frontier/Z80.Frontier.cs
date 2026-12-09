using Hc2000.Z80.Frontier;

namespace Hc2000.Z80;

public sealed partial class Z80
{
    // This is an explicit, finite continuation, not an instruction log or a suspended CLR stack.
    // Storage is lazy: CPUs using the original Step path allocate no frontier temporary buffer.
    private byte[]? frontierTemps;
    private FrontierEffect frontierEffect;
    private FrontierStage frontierStage;
    private PrefixFamily frontierFamily;
    private byte frontierOpcode;
    private bool frontierActive, frontierPrepared, frontierImmediate, frontierRefresh, frontierRetired, frontierOpcodePresent;
    private FrontierReturnKind frontierReturnKind;
    private ushort? frontierCallTarget;
    private ushort z180FrontierStartPc;
    private long z180FrontierStartT;
    private byte z180InternalReadVal;
    private bool z180InternalReadReady;
    private byte z180InternalIntVector;

    private enum FrontierStage : ushort
    {
        None, Fetch, CbFetch, EdFetch, IndexedCbAddress, IndexedCbOpcode,
        WordLow, WordHigh, IndexDisplacement, IndexReady, PushHigh, PushLow, PopLow, PopHigh,
        Retire, InterruptBegin, InterruptVectorLow, InterruptVectorHigh, InterruptDone,
        BaseMemory, BaseMemoryValue, BaseIncDecRead, BaseIncDecIdle, BaseImmediate,
        BaseImmediateWrite, BasePairImmediate, BaseAdd16, BaseIncPair, BaseRelativeBegin,
        BaseRelativeRead, BaseRelativeTaken, BaseAddress, BaseAddressLow, BaseAddressHigh,
        BaseAddressWriteHigh, BaseAddressDone, BaseReturnCondition, BaseReturn, BasePop,
        BaseJump, BasePortImmediate, BasePortValue, BasePortDone, BaseExchangeLow,
        BaseExchangeHigh, BaseExchangeIdle, BaseExchangeWriteHigh, BaseExchangeWriteLow,
        BaseExchangeDone, BaseCall, BaseCallPush, BaseCallDone, BasePush, BaseRestart,
        BaseRestartDone, BaseLoadSp, CbBegin, CbRead, CbIdle, CbWritten,
        EdInput, EdInputDone, EdOutputDone, EdAdd16, EdAddress, EdAddressLow,
        EdAddressHigh, EdAddressWriteHigh, EdAddressDone, EdReturn, EdSpecial,
        EdNibbleRead, EdNibbleIdle, EdNibbleDone,
        EdZ180In0Imm, EdZ180In0Val, EdZ180Out0Imm, EdZ180TstMem, EdZ180TstImm,
        EdZ180TstIoImm, EdZ180TstIoVal, EdZ180OtimRead, EdZ180OtimDone, Z180TrapDone,
        BlockRead, BlockWrite, BlockTransferDone,
        BlockCompareDone, BlockInputBegin, BlockInputValue, BlockInputDone, BlockOutputBegin,
        BlockOutputRead, BlockOutputDone, BlockRepeatDone,
        Ez80Nmi, Ez80IntAck, Ez80Sleep, Ez80Halt, Ez80Bank0Fetch, Ez80AdlStep, Ez80IoComplete, Ez80FinishRetire
    }

    private byte[] FT => frontierTemps ??= new byte[32];
    private ushort FAddress { get => TempWord(4); set => SetTempWord(4, value); }
    private ushort FWord { get => TempWord(6); set => SetTempWord(6, value); }
    private ushort FOld { get => TempWord(8); set => SetTempWord(8, value); }
    private ushort FRepeatAddress { get => TempWord(10); set => SetTempWord(10, value); }
    private ushort FPort { get => TempWord(12); set => SetTempWord(12, value); }
    private ushort TempWord(int index) => (ushort)(FT[index] | (FT[index + 1] << 8));
    private void SetTempWord(int index, ushort value) { FT[index] = (byte)value; FT[index + 1] = (byte)(value >> 8); }
    private int FX => frontierOpcode >> 6;
    private int FY => (frontierOpcode >> 3) & 7;
    private int FZ => frontierOpcode & 7;
    private int FP => FY >> 1;
    private int FQ => FY & 1;
    private bool FIndexed => frontierFamily is PrefixFamily.DD or PrefixFamily.FD;
    private ushort FIR => (ushort)((R.I << 8) | R.R);

    public bool AtInstructionBoundary => !frontierActive;

    /// <summary>True when the next instruction's first effect has been peeked (prepared) but nothing of it is committed:
    /// an ordinary M1 fetch, no interrupt or NMI acceptance and no HALT cycle. Such a frontier can be discarded and
    /// begun again later with the same result, because BeginFrontier reads the state and changes none of it.</summary>
    public bool FrontierUnstarted => frontierActive && frontierPrepared && !Halted && (
        (ez80 is not null && !ez80.Sleeping && frontierStage is FrontierStage.Ez80Bank0Fetch or FrontierStage.Ez80AdlStep) ||
        (ez80 is null && frontierStage == FrontierStage.Fetch && frontierFamily == PrefixFamily.Base && !frontierOpcodePresent && FT[22] == 0));

    /// <summary>T-states consumed by one HALT cycle for the active CPU architecture (4 on Z80, 3 on Z180, 2 on eZ80).</summary>
    public int HaltCycleTStates => z180 is not null ? 3 : ez80 is not null ? Ez80Timings.HaltCycle : 4;

    /// <summary>True when the CPU is halted in a steady state: its next effect is an ordinary halt cycle (no interrupt or
    /// NMI being accepted, no EI delay, nothing of an instruction committed, Q and the LD A,I/R flag settled, and for Z180
    /// no active PRT down-counters or internal interrupt pending), so a run of halt cycles changes nothing but T-states,
    /// the refresh register, and (on Z180) the free-running counter.</summary>
    public bool SteadyHalt => Halted && !nmiPending && eiDelay == 0 && R.Q == 0 && !lastLdAiOrR &&
        (z180 is not null
            ? (!z180.Sleeping && !z180.HasPendingInternalInterrupt && (z180.Tcr & 0x03) == 0 &&
               (!frontierActive || (frontierPrepared && frontierStage == FrontierStage.Retire && FT[22] == 0 && FT[31] == 1)))
            : ez80 is not null
                ? (!ez80.Sleeping && (!frontierActive || (frontierPrepared && frontierStage == FrontierStage.Ez80Halt)))
                : (!frontierActive || (frontierPrepared && frontierStage == FrontierStage.Retire && FT[22] == 0 && FT[31] == 1)));

    /// <summary>Commits <paramref name="cycles"/> halt cycles at once (<see cref="HaltCycleTStates"/> T-states and one
    /// refresh each) and leaves the CPU at the boundary after the last; exactly what committing them one by one with the
    /// INT line low gives.</summary>
    public void SkipHaltCycles(long cycles)
    {
        if (!SteadyHalt || IntLine) throw new InvalidOperationException("Only a steady halt with INT low can skip cycles.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cycles);
        frontierActive = frontierPrepared = false;
        frontierImmediate = frontierRefresh = false;
        frontierRetired = true;
        frontierStage = FrontierStage.None;
        frontierEffect = default;
        Array.Clear(FT);
        var addedTStates = checked(HaltCycleTStates * cycles);
        TStates = checked(TStates + addedTStates);
        R.R = (byte)((R.R & 0x80) | ((R.R + (int)(cycles & 0x7f)) & 0x7f));
        z180?.TickFrcOnly(addedTStates);
    }

    /// <summary>Back to the instruction boundary from an unstarted frontier (see <see cref="FrontierUnstarted"/>), so the
    /// plain <see cref="Step"/> path may run the instruction instead (the expansion's compute-unit bursts).</summary>
    public void DiscardUnstartedFrontier()
    {
        if (!FrontierUnstarted) throw new InvalidOperationException("Only an unstarted frontier can be discarded.");
        frontierActive = frontierPrepared = false;
        frontierImmediate = frontierRefresh = false;
        frontierRetired = false;
        frontierStage = FrontierStage.None;
        frontierEffect = default;
        Array.Clear(FT);
    }

    public FrontierEffect PeekNextFrontier() => PeekNextFrontier(null);

    internal FrontierEffect PeekNextFrontier(object? authority)
    {
        VerifyOwnerThread(authority);
        if (!frontierPrepared) BeginFrontier();
        return frontierEffect;
    }

    public FrontierCommit CommitFrontier(byte readValue = 0, bool intLine = false, bool nmiEdge = false) =>
        CommitFrontier(null, readValue, intLine, nmiEdge);

    internal FrontierCommit CommitFrontier(object? authority, byte readValue = 0, bool intLine = false, bool nmiEdge = false)
    {
        VerifyOwnerThread(authority);
        if (!frontierPrepared) throw new InvalidOperationException("Peek a frontier before committing its effect.");
        frontierPrepared = false;
        frontierRetired = false;
        frontierReturnKind = FrontierReturnKind.None;
        frontierCallTarget = null;
        IntLine = intLine;
        if (FT[31] != 0)
        {
            FT[31] = 0;
            if (FT[22] != 0)
            {
                Halted = false;
                if (z180 is not null) z180.Sleeping = false;
                if (FT[22] == 1) { nmiPending = false; R.IFF2 = R.IFF1; R.IFF1 = false; }
                else
                {
                    R.IFF1 = R.IFF2 = false;
                    if (lastLdAiOrR && NmosLdAirInterruptBug) R.F &= unchecked((byte)~Parity);
                }
            }
            FT[0] = R.Q;
            R.Q = 0;
            lastLdAiOrR = false;
        }
        // An edge sampled at this effect is newer than the NMI being acknowledged.
        if (nmiEdge) nmiPending = true;
        TStates = frontierEffect.AtCpuTState;
        if (frontierRefresh) R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
        if (frontierImmediate) R.PC = unchecked((ushort)(R.PC + 1));
        if (z180InternalReadReady)
        {
            z180InternalReadReady = false;
            readValue = z180InternalReadVal;
        }
        DispatchFrontier(frontierStage, readValue);
        return new(frontierRetired) { ReturnKind = frontierReturnKind, CallTarget = frontierCallTarget };
    }

    private void BeginFrontier()
    {
        if (frontierActive) throw new InvalidOperationException("Missing pending frontier.");
        frontierActive = true;
        frontierFamily = PrefixFamily.Base;
        frontierOpcode = 0;
        frontierOpcodePresent = false;
        z180FrontierStartPc = R.PC;
        z180FrontierStartT = TStates;
        Array.Clear(FT);
        if (ez80 is not null)
        {
            BeginEz80Frontier();
            return;
        }
        FT[31] = 1;
        if (nmiPending)
        {
            FT[22] = 1;
            ScheduleFrontier(FrontierEffectKind.Internal, 5, R.PC, FrontierStage.InterruptBegin, refresh: true);
        }
        else if (IntLine && (z180 is null || z180.Ite0) && R.IFF1 && eiDelay == 0)
        {
            FT[22] = 2;
            ScheduleFrontier(FrontierEffectKind.InterruptAck, 7, 0, FrontierStage.InterruptBegin, refresh: true);
        }
        else if (z180 is not null && R.IFF1 && eiDelay == 0 && z180.TryTakeInternalInterrupt(out var z180Vec))
        {
            FT[22] = 3;
            z180InternalIntVector = z180Vec;
            ScheduleFrontier(FrontierEffectKind.Internal, 4, R.PC, FrontierStage.InterruptBegin, refresh: true);
        }
        else if (z180 is { Sleeping: true })
        {
            ScheduleFrontier(FrontierEffectKind.Internal, 3, R.PC, FrontierStage.Retire);
        }
        else ScheduleFrontier(Halted ? FrontierEffectKind.MemoryRead : FrontierEffectKind.M1Read,
            z180 is not null ? 3 : 4, R.PC, Halted ? FrontierStage.Retire : FrontierStage.Fetch,
            immediate: !Halted, refresh: true, instructionStart: !Halted);
    }

    private void ScheduleFrontier(FrontierEffectKind kind, int duration, ushort address, FrontierStage next,
        byte value = 0, bool immediate = false, bool refresh = false, bool instructionStart = false)
    {
        if (duration <= 0) throw new InvalidOperationException("Frontiers must advance CPU time.");
        frontierEffect = new(checked(TStates + duration), kind, address, value, instructionStart);
        frontierStage = next;
        frontierImmediate = immediate;
        frontierRefresh = refresh;
        frontierPrepared = true;
    }
    private void FRead(ushort address, FrontierStage next) => ScheduleFrontier(FrontierEffectKind.MemoryRead, 3, address, next);
    private void FWrite(ushort address, byte value, FrontierStage next) => ScheduleFrontier(FrontierEffectKind.MemoryWrite, 3, address, next, value);
    private void FImmediate(FrontierStage next) => ScheduleFrontier(FrontierEffectKind.MemoryRead, 3, R.PC, next, immediate: true);
    private void FIdle(ushort address, int duration, FrontierStage next) => ScheduleFrontier(FrontierEffectKind.Internal, duration, address, next);
    private void FFetch(FrontierStage next) => ScheduleFrontier(FrontierEffectKind.M1Read, z180 is not null ? 3 : 4, R.PC, next, immediate: true, refresh: true);
    private void FReadWord(FrontierStage next) { SetTempWord(17, (ushort)next); FImmediate(FrontierStage.WordLow); }
    private void FPop(FrontierStage next) { SetTempWord(17, (ushort)next); FRead(R.SP, FrontierStage.PopLow); }
    private void FPush(ushort word, FrontierStage next)
    {
        SetTempWord(17, (ushort)next);
        FOld = word;
        R.SP = unchecked((ushort)(R.SP - 1));
        FWrite(R.SP, (byte)(word >> 8), FrontierStage.PushHigh);
    }
    private void FIndex(int delay, FrontierStage next)
    {
        SetTempWord(19, (ushort)next);
        FT[16] = checked((byte)delay);
        FImmediate(FrontierStage.IndexDisplacement);
    }
    private void FInput(ushort port, FrontierStage next)
    {
        FPort = port;
        if (z180 is { } state && state.IsInternalIoPort(port))
        {
            z180InternalReadVal = state.ReadInternal(port);
            z180InternalReadReady = true;
            ScheduleFrontier(FrontierEffectKind.Internal, 1, port, next);
            return;
        }
        ScheduleFrontier(FrontierEffectKind.PortRead, 1, port, next);
    }
    private void FOutput(ushort port, byte value, FrontierStage next, bool isLegacyOutN = false)
    {
        FPort = port;
        if (z180 is { } state && state.IsInternalIoPort(port, isLegacyOutN))
        {
            state.WriteInternal(port, value, bus);
            ScheduleFrontier(FrontierEffectKind.Internal, 1, port, next);
            return;
        }
        ScheduleFrontier(FrontierEffectKind.PortWrite, 1, port, next, value);
    }
    private void RetireFrontier(FrontierReturnKind returnKind = FrontierReturnKind.None)
    {
        if (FT[22] == 0 && eiDelay > 0) eiDelay--;
        if (z180 is { } state)
        {
            var delta = checked((int)(TStates - z180FrontierStartT));
            state.TickTimers(delta);
        }
        frontierReturnKind = returnKind;
        frontierRetired = true;
        frontierActive = frontierPrepared = false;
        frontierStage = FrontierStage.None;
    }

    private void TriggerFrontierZ180Trap(bool ufo)
    {
        z180!.LatchTrap(ufo);
        R.IFF2 = R.IFF1;
        R.IFF1 = false;
        FPush(z180FrontierStartPc, FrontierStage.Z180TrapDone);
    }

    private void DispatchFrontier(FrontierStage stage, byte value = 0)
    {
        if (ez80 is not null)
        {
            DispatchEz80Frontier(stage, value);
            return;
        }
        switch (stage)
        {
            case FrontierStage.Retire: RetireFrontier(); break;
            case FrontierStage.Fetch:
                if (z180 is not null && FIndexed && value is not 0xCB && !Z180Timings.IndexLegal[value])
                {
                    TriggerFrontierZ180Trap(ufo: false);
                    break;
                }
                if (value is 0xdd or 0xfd)
                {
                    FT[0] = 0;
                    frontierFamily = value == 0xdd ? PrefixFamily.DD : PrefixFamily.FD;
                    FFetch(FrontierStage.Fetch);
                }
                else if (value == 0xcb)
                {
                    if (FIndexed) FIndex(0, FrontierStage.IndexedCbAddress);
                    else { frontierFamily = PrefixFamily.CB; FFetch(FrontierStage.CbFetch); }
                }
                else if (value == 0xed) { frontierFamily = PrefixFamily.ED; FFetch(FrontierStage.EdFetch); }
                else { frontierOpcode = value; frontierOpcodePresent = true; BeginBaseFrontier(); }
                break;
            case FrontierStage.IndexedCbAddress:
                frontierFamily = frontierFamily == PrefixFamily.DD ? PrefixFamily.DDCB : PrefixFamily.FDCB;
                FImmediate(FrontierStage.IndexedCbOpcode);
                break;
            case FrontierStage.IndexedCbOpcode:
                if (z180 is not null && !Z180Timings.IndexCbLegal[value])
                {
                    TriggerFrontierZ180Trap(ufo: true);
                    break;
                }
                frontierOpcode = value;
                frontierOpcodePresent = true;
                FIdle(unchecked((ushort)(R.PC - 1)), 2, FrontierStage.CbBegin);
                break;
            case FrontierStage.CbFetch:
                if (z180 is not null && Z180Timings.Cb[value] == 0)
                {
                    TriggerFrontierZ180Trap(ufo: false);
                    break;
                }
                frontierOpcode = value;
                frontierOpcodePresent = true;
                FAddress = R.HL;
                DispatchCbFrontier(FrontierStage.CbBegin, 0);
                break;
            case FrontierStage.EdFetch: frontierOpcode = value; frontierOpcodePresent = true; BeginEdFrontier(); break;
            case FrontierStage.WordLow: FWord = value; FImmediate(FrontierStage.WordHigh); break;
            case FrontierStage.WordHigh:
                FWord |= (ushort)(value << 8);
                DispatchFrontier((FrontierStage)TempWord(17));
                break;
            case FrontierStage.IndexDisplacement:
                FAddress = unchecked((ushort)(Index(frontierFamily) + (sbyte)value));
                R.WZ = FAddress;
                if (FT[16] != 0) FIdle(unchecked((ushort)(R.PC - 1)), FT[16], FrontierStage.IndexReady);
                else DispatchFrontier((FrontierStage)TempWord(19));
                break;
            case FrontierStage.IndexReady: DispatchFrontier((FrontierStage)TempWord(19)); break;
            case FrontierStage.PushHigh:
                R.SP = unchecked((ushort)(R.SP - 1));
                FWrite(R.SP, (byte)FOld, FrontierStage.PushLow);
                break;
            case FrontierStage.PushLow: DispatchFrontier((FrontierStage)TempWord(17)); break;
            case FrontierStage.PopLow:
                FWord = value;
                R.SP = unchecked((ushort)(R.SP + 1));
                FRead(R.SP, FrontierStage.PopHigh);
                break;
            case FrontierStage.PopHigh:
                FWord |= (ushort)(value << 8);
                R.SP = unchecked((ushort)(R.SP + 1));
                DispatchFrontier((FrontierStage)TempWord(17));
                break;
            case FrontierStage.InterruptBegin:
                if (FT[22] == 1) { FPush(R.PC, FrontierStage.InterruptDone); break; }
                if (FT[22] == 3) { FT[15] = z180InternalIntVector; FPush(R.PC, FrontierStage.InterruptVectorLow); break; }
                FT[15] = value;
                if (R.IM == 0 && (value & 0xc7) != 0xc7)
                    throw new NotSupportedException("IM 0 supports RST bus instructions only.");
                FPush(R.PC, FrontierStage.InterruptVectorLow);
                break;
            case FrontierStage.InterruptVectorLow:
                if (FT[22] == 3 || R.IM == 2)
                {
                    FAddress = (ushort)((R.I << 8) | FT[15]);
                    FRead(FAddress, FrontierStage.InterruptVectorHigh);
                }
                else { R.PC = R.IM == 0 ? (ushort)(FT[15] & 0x38) : (ushort)0x38; R.WZ = R.PC; RetireFrontier(); }
                break;
            case FrontierStage.InterruptVectorHigh:
                FT[1] = value;
                FRead(unchecked((ushort)(FAddress + 1)), FrontierStage.InterruptDone);
                break;
            case FrontierStage.InterruptDone:
                R.PC = R.WZ = FT[22] == 1 ? (ushort)0x66 : (ushort)(FT[1] | (value << 8));
                RetireFrontier();
                break;
            default:
                if (stage >= FrontierStage.BlockRead) DispatchBlockFrontier(stage, value);
                else if (stage >= FrontierStage.EdInput) DispatchEdFrontier(stage, value);
                else if (stage >= FrontierStage.CbBegin) DispatchCbFrontier(stage, value);
                else DispatchBaseFrontier(stage, value);
                break;
        }
    }
}
