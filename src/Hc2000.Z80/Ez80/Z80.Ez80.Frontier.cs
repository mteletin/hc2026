using Hc2000.Z80.Frontier;

namespace Hc2000.Z80;

public sealed partial class Z80
{
    private long ez80FrontierStartT;
    private byte ez80FrontierFirstByte;
    private bool ez80FrontierHasFirstByte;
    private byte ez80FrontierPrevQ;

    private void BeginEz80Frontier()
    {
        var s = ez80!;
        ez80FrontierStartT = TStates;
        ez80FrontierHasFirstByte = false;
        ez80FrontierPrevQ = R.Q;
        FT[31] = 0; // eZ80 handles its own Q/interrupt bookkeeping cleanly below.

        if (nmiPending)
        {
            ScheduleFrontier(FrontierEffectKind.Internal, 1, (ushort)(s.Pc & 0xFFFF), FrontierStage.Ez80Nmi);
            return;
        }

        if (IntLine && R.IFF1 && eiDelay == 0)
        {
            ScheduleFrontier(FrontierEffectKind.InterruptAck, 2, 0, FrontierStage.Ez80IntAck);
            return;
        }

        if (s.Sleeping)
        {
            ScheduleFrontier(FrontierEffectKind.Internal, Ez80Timings.SleepCycle, (ushort)(s.Pc & 0xFFFF), FrontierStage.Ez80Sleep);
            return;
        }

        if (Halted)
        {
            ScheduleFrontier(FrontierEffectKind.Internal, Ez80Timings.HaltCycle, (ushort)(s.Pc & 0xFFFF), FrontierStage.Ez80Halt);
            return;
        }

        var fetchAddr = s.Adl ? (s.Pc & 0xFFFFFF) : s.Expand16((ushort)(s.Pc & 0xFFFF));
        if (fetchAddr < 0x10000)
        {
            // Bank 0: issue an M1Read so IF1 traps, OnM1Fetch, and retirement hooks work identically to Z80.
            ScheduleFrontier(FrontierEffectKind.M1Read, 1, (ushort)fetchAddr, FrontierStage.Ez80Bank0Fetch, instructionStart: true);
        }
        else
        {
            // Flat 24-bit ADL RAM above Bank 0: inspect I/O directly so port accesses yield PortRead/PortWrite effects.
            if (TryPeekEz80Io(s, out var isRead, out var isWrite, out var port, out var writeVal, out _))
            {
                if (isRead)
                {
                    ScheduleFrontier(FrontierEffectKind.PortRead, 1, port, FrontierStage.Ez80IoComplete);
                    return;
                }
                if (isWrite)
                {
                    ScheduleFrontier(FrontierEffectKind.PortWrite, 1, port, FrontierStage.Ez80IoComplete, writeVal);
                    return;
                }
            }
            ScheduleFrontier(FrontierEffectKind.Internal, 1, (ushort)(fetchAddr & 0xFFFF), FrontierStage.Ez80AdlStep);
        }
    }

    private void DispatchEz80Frontier(FrontierStage stage, byte readValue)
    {
        var s = ez80!;
        switch (stage)
        {
            case FrontierStage.Ez80Nmi:
                nmiPending = false;
                Halted = false;
                s.Sleeping = false;
                R.IFF2 = R.IFF1;
                R.IFF1 = false;
                R.Q = 0;
                lastLdAiOrR = false;
                R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
                PushEz80InterruptFrame(s);
                if (s.Madl) s.Adl = true;
                s.Pc = s.Adl ? 0x000066 : s.Expand16(0x0066);
                s.SyncToZ80(ref R);
                FinishEz80WithTiming(s, ez80FrontierStartT + (s.Adl ? 7 : 6));
                return;

            case FrontierStage.Ez80IntAck:
                Halted = false;
                s.Sleeping = false;
                R.IFF1 = R.IFF2 = false;
                R.Q = 0;
                lastLdAiOrR = false;
                R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
                var intCycles = DeliverEz80MaskableInterrupt(s, readValue);
                s.SyncToZ80(ref R);
                FinishEz80WithTiming(s, ez80FrontierStartT + intCycles);
                return;

            case FrontierStage.Ez80Sleep:
                if (eiDelay > 0) eiDelay--;
                RetireEz80Frontier();
                return;

            case FrontierStage.Ez80Halt:
                R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
                if (eiDelay > 0) eiDelay--;
                RetireEz80Frontier();
                return;

            case FrontierStage.Ez80Bank0Fetch:
                ez80FrontierFirstByte = readValue;
                ez80FrontierHasFirstByte = true;
                FT[1] = readValue;
                FT[2] = 1;
                if (TryPeekEz80Io(s, out var isRead, out var isWrite, out var port, out var writeVal, out _, firstByteOverride: readValue))
                {
                    if (isRead)
                    {
                        ScheduleFrontier(FrontierEffectKind.PortRead, 1, port, FrontierStage.Ez80IoComplete);
                        return;
                    }
                    if (isWrite)
                    {
                        ScheduleFrontier(FrontierEffectKind.PortWrite, 1, port, FrontierStage.Ez80IoComplete, writeVal);
                        return;
                    }
                }
                CompleteEz80FrontierInstruction(s, frontierIo: false, frontierInVal: 0);
                return;

            case FrontierStage.Ez80AdlStep:
                CompleteEz80FrontierInstruction(s, frontierIo: false, frontierInVal: 0);
                return;

            case FrontierStage.Ez80IoComplete:
                if (!ez80FrontierHasFirstByte && FT[2] != 0)
                {
                    ez80FrontierFirstByte = FT[1];
                    ez80FrontierHasFirstByte = true;
                }
                CompleteEz80FrontierInstruction(s, frontierIo: true, frontierInVal: readValue);
                return;

            case FrontierStage.Ez80FinishRetire:
                RetireEz80Frontier();
                return;
        }
    }

    private void FinishEz80WithTiming(Ez80State s, long targetT)
    {
        if (targetT > TStates)
        {
            ScheduleFrontier(FrontierEffectKind.Internal, checked((int)(targetT - TStates)), (ushort)(s.Pc & 0xFFFF), FrontierStage.Ez80FinishRetire);
            return;
        }
        RetireEz80Frontier();
    }

    private void CompleteEz80FrontierInstruction(Ez80State s, bool frontierIo, byte frontierInVal)
    {
        lastLdAiOrR = false;
        R.Q = 0;
        var cycles = ExecuteEz80Instruction(
            s,
            ez80FrontierPrevQ,
            frontierIo,
            frontierInVal,
            ez80FrontierHasFirstByte ? ez80FrontierFirstByte : null);
        if (eiDelay > 0) eiDelay--;
        s.SyncToZ80(ref R);
        FinishEz80WithTiming(s, Math.Max(TStates, ez80FrontierStartT + cycles));
    }

    private void RetireEz80Frontier()
    {
        frontierActive = false;
        frontierPrepared = false;
        frontierImmediate = false;
        frontierRefresh = false;
        frontierRetired = true;
        frontierStage = FrontierStage.None;
        frontierEffect = default;
        ez80FrontierHasFirstByte = false;
    }
}
