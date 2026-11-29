; ===========================================================================
; cpnet.commit.inc -- relocate the prepared SNIOS, NDOS and CCP and start NDOS
;
; What it is:  the point of no return of NETINST. It re-runs the layout
;              preflight on the prepared records, checks the chosen entry
;              lies inside the NDOS image, then relocates SNIOS, NDOS and CCP
;              to their destinations (the first copy overwrites the stock CCP
;              at 0xBD00) and jumps to the NDOS entry. It never returns once a
;              byte has been written.
; Builds:      included by cpnet.install.asm (NETINST.COM, built by
;              tools/CpNetSprBuilder); needs cpnet.sprload.inc,
;              cpnet.sprlayout.inc and cpnet.prepare.inc.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk; an include
;              with no ORG of its own. Code and stack below 0x6000.
; Interface:   SprCommitPrepared: HL = entry address in the relocated NDOS.
;              SprCommitStart is the shared body; cpnet.pairvalidate.inc
;              enters it with SprCommitPair = 1 and the NDOS cold entry.
;              Out: only A = 0xFF (refused, nothing written); otherwise it
;              jumps to the entry (with IX = SprPreparedRecords in pair mode)
;              or halts. Clobbers everything. No BDOS calls.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.commit.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Commit three previously prepared images and transfer to a caller-selected
; requester entry. Include the reader, relocator, layout and preparation code.
; HL is the selected entry address within the actual NDOS image, not a generic
; SPR entry convention. Before calling, the caller establishes the selected
; requester's ABI, safe stack/code below 6000H, stable native mapping, and
; interrupt behavior that leaves the source and destination ranges stable.
; It must also ensure the chosen warm-boot CCP source remains available.
; A=FF returns only when revalidation or entry validation refuses before any
; destination write. Once copying starts, no path returns to the old CCP:
; unexpected relocation failure halts, and success jumps to the entry.
; SprCommitPrepared: plain commit, SprCommitPair = 0 (IX is not set for the
; entry). SprCommitStart: shared body, SprCommitPair already chosen.
SprCommitPrepared:
    XOR A
    LD (SprCommitPair),A
SprCommitStart:
    LD (SprCommitEntry),HL
; Re-run the layout preflight on the records (floor 0x6000): the buffers
; must still be what was checked.
    LD IX,SprPreparedRecords
    LD HL,0x6000
    CALL SprPreflightThree
    OR A
    RET NZ
; BC = NDOS image length (header bytes 1-2 of the NDOS file). The entry must
; satisfy NDOS destination <= entry < NDOS destination + length.
    LD HL,(SprPreparedRecords+6)
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD HL,(SprCommitEntry)
    LD DE,(SprPrepareNdosDestination)
    OR A
    SBC HL,DE
    JP C,SprCommitInvalid
    OR A
    SBC HL,BC
    JP NC,SprCommitInvalid
; From here on destinations are written. Relocate SNIOS (record 0), NDOS
; (record 1) and CCP (record 2). The preflight already passed, so a refusal
; here means memory changed underneath: stop rather than return.
    LD HL,(SprPreparedRecords)
    LD BC,(SprPrepareSniosSize)
    LD DE,(SprPreparedRecords+4)
    CALL SprRelocate
    OR A
    JP NZ,SprCommitStop
SprCommitAfterSnios:
    LD HL,(SprPreparedRecords+6)
    LD BC,(SprPrepareNdosSize)
    LD DE,(SprPrepareNdosDestination)
    CALL SprRelocate
    OR A
    JP NZ,SprCommitStop
    LD HL,(SprPreparedRecords+12)
    LD BC,(SprPrepareCcpSize)
    LD DE,(SprPrepareCcpDestination)
    CALL SprRelocate
    OR A
    JP NZ,SprCommitStop
; In pair mode the NDOS cold entry expects IX = the record table, so it can
; check the allocations and learn where the CCP lives (cpnet.requester.asm).
    LD A,(SprCommitPair)
    OR A
    JR Z,SprCommitTransfer
    LD IX,SprPreparedRecords
SprCommitTransfer:
    LD HL,(SprCommitEntry)
    JP (HL)
SprCommitInvalid:
    LD A,0xFF
    RET
; SprCommitStop: interrupts off and HALT forever. The stock CCP has been
; overwritten, so there is nothing safe left to return to.
SprCommitStop:
    DI
    HALT
    JR SprCommitStop
SprCommitEntry: DW 0
SprCommitPair: DB 0
