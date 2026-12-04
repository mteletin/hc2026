; ===========================================================================
; cpnet.thunk.asm -- the staging island: copy a frame into the card's page
;
; What it is:  CpNetStage, which copies one CP/NET message into the CP/NET
;              card's DMA staging page (paged RAM bank 864). That bank is
;              only reachable through the M-transfer window, which maps a
;              bank at CPU 0x8000-0xBFFF and so hides the SNIOS driver pages
;              and perhaps the message itself. So the thunk runs from its own
;              island above the window, copies the message to a bounce buffer
;              there first, maps the bank, copies, and then restores the
;              caller's bank, window, interrupt state and registers exactly.
; Builds:      part of SNIOS.SPR: tools/CpNetSprBuilder pastes this file into
;              cpnet.snios.asm in place of its include line, and the builder
;              and tests vary the NativeIsland address to derive relocation.
; Runs on:     extended HC2000 on CP/M 2.2 (CP/M map on) with the M-transfer
;              paged RAM (port 0x7CFD) and the X0 CP/NET card; ORG
;              NativeIsland = 0xC000, five pages 0xC000-0xC4FF.
; Interface:   CALL 0xC000 with HL = source, BC = length 1..261. Every
;              register (AF too) and the interrupt state are as on entry;
;              the result is the byte at 0xC405: 0 copied, 1 refused. The
;              caller's stack must not be in the island. Ports: 0x7CFD
;              transfer window (reads 0x40 when off and unlocked; write 1 =
;              on, 0 = off), 0x7DFD / 0x7EFD paged bank high / low byte.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.thunk.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; CP/NET staging island candidate. The five pages C000-C4FF must be allocated as
; part of SNIOS.SPR before this code can be installed; this file is not an installer.
; Entry C000: HL = native source, BC = length 1..261. All caller registers and
; IFF are restored. C405 reports 0 on success, 1 on refusal. The caller must not
; place its stack in this reserved island. Source may not overlap the island.
; Island layout, all relative to NativeIsland (the only address the SPR
; builder varies):
;   +0x000  code, CpNetStage .. CpNetStageEnd
;   +0x2F0  GuardVector: where CpNetStage jumps; StageEntryReady when idle,
;           StageNested while a staging runs
;   +0x300  Bounce: the 261-byte message copy (the SNIOS receive buffer too)
;   +0x405  Result: 0 = copied, 1 = refused
;   +0x408  entry HL; +0x420..+0x42B caller SP, source, length, the two
;           saved bank bytes and a second copy of HL
;   +0x500  top of the private stack (it grows down from +0x4FF)
NativeIsland EQU 0xC000
Bounce EQU NativeIsland+0x300
Result EQU NativeIsland+0x405
EntryHL EQU NativeIsland+0x408
SavedSP EQU NativeIsland+0x420
Source EQU NativeIsland+0x424
Length EQU NativeIsland+0x426
SavedLow EQU NativeIsland+0x428
SavedHigh EQU NativeIsland+0x429
SavedHL EQU NativeIsland+0x42A
SniosRwMode EQU NativeIsland+0x410
SniosRwSavedI EQU NativeIsland+0x411
SniosRwWasIm1 EQU NativeIsland+0x412
SniosRwHit EQU NativeIsland+0x413
SniosRwVec EQU NativeIsland+0x1FF
GuardVector EQU NativeIsland+0x2F0

ORG NativeIsland
; CpNetStage: keep HL, then jump through the guard vector: an ordinary call
; goes to StageEntryReady, a nested one to StageNested.
CpNetStage:
    LD (EntryHL),HL
    LD HL,(GuardVector)
    JP (HL)
; StageNested: a call made while a staging is running (from an interrupt
; handler, say) is refused at once: Result = 1, HL restored, nothing else
; touched.
StageNested:
    LD HL,1
    LD (Result),HL
    LD HL,(EntryHL)
    RET
; StageEntryReady: arm the nesting guard, save the caller's SP, switch to
; the private stack at the island's top and save every register.
StageEntryReady:
    LD HL,(EntryHL)
    LD (SavedHL),HL
    LD HL,StageNested
    LD (GuardVector),HL
    LD HL,(SavedHL)
    LD (SavedSP),SP
    LD SP,NativeIsland+0x500
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    ; IRQ entry leaves its nonzero return PC below this private SP. Preserve
    ; that witness until checked: NMOS IRQ after LD A,I can clear its P/V.
; LD A,I copies IFF2 into P/V, but an interrupt accepted during it can
; leave P/V clear although interrupts were on. So a zero word is put just
; below SP: an interrupt taken before the DI pushes its nonzero return
; address there. P/V set, or that word nonzero, means interrupts were on.
; The flags pushed at IffCaptured keep the answer (P/V set = on).
    LD HL,-2
    ADD HL,SP
    LD (HL),0
    INC HL
    LD (HL),0
    DEC HL
    LD A,I
StageInterruptDisable:
    DI
    JP PE,IffCaptured
    LD A,(HL)
    INC HL
    OR (HL)
    JR NZ,IffEnabled
    LD A,1
    OR A
    JR IffCaptured
IffEnabled:
    XOR A
IffCaptured:
    PUSH AF
; Check the request: length 1..261 (B = 0, or B = 1 with C < 6); source +
; length - 1 must not wrap; the source must lie wholly below 0xC000 or
; wholly at or above 0xC500, never in the island.
    LD HL,(SavedHL)
    LD A,B
    CP 2
    JP NC,StageRefused
    OR A
    JR Z,LengthLow
    LD A,C
    CP 6
    JP NC,StageRefused
LengthLow:
    LD A,B
    OR C
    JP Z,StageRefused
    LD (Source),HL
    LD (Length),BC
    DEC BC
    ADD HL,BC
    JP C,StageRefused
    LD A,(Source+1)
    CP HIGH(NativeIsland+0x500)
    JR NC,SourceOK
    LD A,H
    CP HIGH(NativeIsland)
    JP NC,StageRefused
SourceOK:
; Port 0x7CFD (M-transfer control) must read 0x40: window off and the bank
; latch not locked (bit 5). Save the caller's paged bank, low byte
; (0x7EFD) and high byte (0x7DFD), for the restore.
    LD BC,0x7CFD
    IN A,(C)
    CP 0x40
    JP NZ,StageRefused
    LD B,0x7E
    IN A,(C)
    LD (SavedLow),A
    LD B,0x7D
    IN A,(C)
    LD (SavedHigh),A
; Result = 1 until the copy is done. Copy the message to Bounce first,
; while the caller's memory is still mapped: the source may lie in
; 0x8000-0xBFFF, which the window is about to cover.
    LD A,1
    LD (Result),A
    LD HL,(Source)
    LD DE,Bounce
    LD BC,(Length)
    LDIR
; Select bank 0x0360 (864, the card's staging page): high byte 0, low byte
; 0x60, high byte 3, each write read back. A byte that does not read back
; (latch locked, or the write refused) aborts to StageRestore.
    LD BC,0x7DFD
    XOR A
    OUT (C),A
    IN A,(C)
    OR A
    JP NZ,StageRestore
    LD B,0x7E
    LD A,0x60
    OUT (C),A
    IN A,(C)
    CP 0x60
    JP NZ,StageRestore
    LD B,0x7D
    LD A,3
    OUT (C),A
    IN A,(C)
    CP 3
    JP NZ,StageRestore
; Window on (write 1 to 0x7CFD, reads back 0x41): CPU 0x8000-0xBFFF now
; shows bank 864. Copy Bounce to its start (0x8000), then Result = 0.
    LD B,0x7C
    LD A,1
    OUT (C),A
    IN A,(C)
    CP 0x41
    JP NZ,StageRestore
    LD HL,Bounce
    LD DE,0x8000
    LD BC,(Length)
    LDIR
    XOR A
    LD (Result),A
; StageRestore (every path after the bank was saved): window off, which
; must read back 0x40; then, if the bank changed, put the caller's back:
; high byte 0, low byte, high byte, each read back. Any mismatch goes to
; StageUnsafe, because the memory map is not what the caller had.
StageRestore:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    IN A,(C)
    CP 0x40
    JP NZ,StageUnsafe
    LD B,0x7E
    IN A,(C)
    LD HL,SavedLow
    CP (HL)
    JR NZ,RestoreBank
    LD B,0x7D
    IN A,(C)
    INC HL
    CP (HL)
    JR Z,StageRestored
RestoreBank:
    LD BC,0x7DFD
    XOR A
    OUT (C),A
    IN A,(C)
    OR A
    JP NZ,StageUnsafe
    LD B,0x7E
    LD A,(SavedLow)
    OUT (C),A
    IN A,(C)
    LD HL,SavedLow
    CP (HL)
    JP NZ,StageUnsafe
    LD B,0x7D
    LD A,(SavedHigh)
    OUT (C),A
    IN A,(C)
    INC HL
    CP (HL)
    JP NZ,StageUnsafe
StageRestored:
    JR StageReturn
; StageRefused: refused before any mapping change; Result = 1.
StageRefused:
    LD A,1
    LD (Result),A
; StageReturn: re-arm the guard, restore the registers and SP, and EI only
; if interrupts were on at entry (the flags saved at IffCaptured).
StageReturn:
    LD HL,StageEntryReady
    LD (GuardVector),HL
    POP AF
    JP PO,ReturnDisabled
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(SavedSP)
    EI
    RET
ReturnDisabled:
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(SavedSP)
    RET
; StageUnsafe: the paging latches could not be put back; spin here with
; interrupts off rather than return into a wrong memory map.
StageUnsafe:
    JP StageUnsafe
CpNetStageEnd:

; SniosDmaWait: start CP/NET X0 DMA (cmd 0x11 on 0x729D) and wait in HALT for
; DmaComplete (0x60) when row interrupts are available, else bounded 65535-poll
; fallback. Cancels DMA (cmd 0x12) on timeout. Out: CF=0 ready, CF=1 fail.
SniosDmaWait:
    CALL SniosRwBegin
    JR C,SniosDmaStartPoll
    LD BC,0x729D
    LD A,0x11
    OUT (C),A
    LD DE,1500
SniosDmaIntLoop:
    CALL SniosRwSleep
    LD BC,0x739D
    IN A,(C)
    BIT 7,A
    JR NZ,SniosDmaIntFail
    BIT 4,A
    JR NZ,SniosDmaIntReady
    DEC DE
    LD A,D
    OR E
    JR NZ,SniosDmaIntLoop
    CALL SniosRwEnd
    JR SniosDmaCancel
SniosDmaIntReady:
    CALL SniosRwEnd
    OR A
    RET
SniosDmaIntFail:
    CALL SniosRwEnd
    SCF
    RET
SniosDmaStartPoll:
    LD BC,0x729D
    LD A,0x11
    OUT (C),A
    LD B,0x73
    LD DE,0xFFFF
SniosDmaPollLoop:
    IN A,(C)
    BIT 7,A
    JR NZ,SniosDmaFail
    BIT 4,A
    JR NZ,SniosDmaOk
    DEC DE
    LD A,D
    OR E
    JR NZ,SniosDmaPollLoop
SniosDmaCancel:
    LD BC,0x729D
    LD A,0x12
    OUT (C),A
SniosDmaFail:
    SCF
    RET
SniosDmaOk:
    OR A
    RET
SniosDmaWaitEnd:
    ASSERT SniosDmaWaitEnd <= SniosRwVec

; Page-relocatable row-interrupt HALT wait for SNIOS DMA completion (0x60).
; Placed in the island's unused space (+0x1FF..+0x2EF) so SNIOS stays within
; its 8-page SPR budget and every address relocates cleanly on page boundaries.
ORG SniosRwVec
    DW 0

; SniosRwBegin: arm expansion row interrupt for DMA complete (class 0x60).
; Out: CF=0 armed, CF=1 unavailable (caller uses polling fallback).
; Clobbers AF, BC, DE, HL.
SniosRwBegin:
    XOR A
    LD (SniosRwMode),A
    LD (SniosRwHit),A
    LD BC,0x76FD
    IN A,(C)
    CP 1
    SCF
    RET NZ
    ; Guard NMOS LD A,I race with a zero witness word just below SP.
    LD HL,-2
    ADD HL,SP
    LD (HL),0
    INC HL
    LD (HL),0
    DEC HL
    LD A,I
    DI
    JP PE,SniosRwIffOn
    LD A,(HL)
    INC HL
    OR (HL)
    JR NZ,SniosRwIffOn
    SCF
    RET
SniosRwIffOn:
    LD A,I
    LD (SniosRwSavedI),A
    LD BC,0x79FD
    LD A,6
    OUT (C),A
    LD B,0x77
    IN A,(C)
    AND 0xF0
    CP 0x60
    JR NZ,SniosRwOk
    EI
    SCF
    RET
SniosRwOk:
    LD BC,0x7F9D
SniosRwDrain:
    IN A,(C)
    OR A
    JR NZ,SniosRwDrain
    LD A,(SniosRwSavedI)
    CP 0x3F
    JR Z,SniosRwPrevIm1
    OR A
    JR Z,SniosRwPrevIm1
    LD H,A
    LD L,0xFF
    LD E,(HL)
    INC HL
    LD D,(HL)
    XOR A
    LD (SniosRwWasIm1),A
    JR SniosRwInstall
SniosRwPrevIm1:
    LD DE,0x0038
    LD A,1
    LD (SniosRwWasIm1),A
SniosRwInstall:
    LD (SniosRwChain+1),DE
    LD HL,SniosRwIsr
    LD (SniosRwVec),HL
    LD A,HIGH(SniosRwVec)
    LD I,A
    IM 2
    LD A,1
    LD (SniosRwMode),A
    EI
    OR A
    RET

; SniosRwSleep: sleep in HALT until DMA complete (0x60) or a 50 Hz tick wakes.
; Clobbers AF.
SniosRwSleep:
    DI
    LD A,(SniosRwHit)
    OR A
    JR NZ,SniosRwTake
    EI
    HALT
    DI
SniosRwTake:
    XOR A
    LD (SniosRwHit),A
    EI
    RET

; SniosRwEnd: disable row interrupt and restore previous I and IM mode.
; Preserves AF. Clobbers BC.
SniosRwEnd:
    PUSH AF
    LD A,(SniosRwMode)
    OR A
    JR Z,SniosRwEndOut
    DI
    LD BC,0x79FD
    LD A,7
    OUT (C),A
    LD A,(SniosRwSavedI)
    LD I,A
    LD A,(SniosRwWasIm1)
    OR A
    JR Z,SniosRwEndIm2
    IM 1
    JR SniosRwEndEi
SniosRwEndIm2:
    IM 2
SniosRwEndEi:
    XOR A
    LD (SniosRwMode),A
    EI
SniosRwEndOut:
    POP AF
    RET

; SniosRwIsr: IM 2 handler while waiting for DMA; chains 50 Hz ticks.
SniosRwIsr:
    PUSH AF
    PUSH BC
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,SniosRwFrame
SniosRwLoop:
    AND 0xE0
    CP 0x60
    JR NZ,SniosRwNext
    LD A,1
    LD (SniosRwHit),A
SniosRwNext:
    IN A,(C)
    OR A
    JR NZ,SniosRwLoop
    POP BC
    POP AF
    EI
    RETI
SniosRwFrame:
    POP BC
    POP AF
SniosRwChain:
    JP 0x0038
SniosRwCodeEnd:
    ASSERT SniosRwCodeEnd <= GuardVector

; The guard vector's resting value, assembled at NativeIsland+0x2F0.
ORG GuardVector
    DW StageEntryReady
