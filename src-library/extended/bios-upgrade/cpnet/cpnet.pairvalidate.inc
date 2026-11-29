; ===========================================================================
; cpnet.pairvalidate.inc -- identify the house NDOS and CCP before installing
;
; What it is:  checks that the prepared NDOS.SPR and CCP.SPR are the
;              independently authored pair this installer knows (ABI 1),
;              by their 16-byte headers and relocation bits, before anything
;              is written; then commits them. The images are checked as they
;              sit in the file buffers, unrelocated (assembled at origin 0).
;              NDOS header: JP at 0, 3, 6 (BDOS entry, cold init, warm
;              boot), "HCNR", ABI byte 1, two zero bytes. CCP header: JP at
;              0, "HCCP", ABI byte 1, eight zero bytes.
; Builds:      included by cpnet.install.asm (NETINST.COM, built by
;              tools/CpNetSprBuilder); needs cpnet.sprlayout.inc,
;              cpnet.prepare.inc and cpnet.commit.inc.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk; an include
;              with no ORG of its own.
; Interface:   SprValidateIndependentPair: no input; A = 0 accept, A = 0xFF
;              refuse; clobbers AF, BC, DE, HL, IX. SprCommitIndependentPair:
;              the same checks, then the commit to NDOS cold init (NDOS
;              destination + 3) with IX = SprPreparedRecords; returns only
;              with A = 0xFF. Owns PairLength and PairBitmap.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.pairvalidate.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independent-pair ABI 1 validation, before any destination writes. Include
; the three-image preflight. Records and source buffers remain caller-owned.
; The requester and CCP images must be full pages, with zero extra allocation.
; The caller still establishes mapping, interrupts, safe code/stack and source
; stability. A successful independent handoff never returns.
SprCommitIndependentPair:
    CALL SprValidateIndependentPair
    OR A
    RET NZ
; Pair mode makes the commit pass IX = SprPreparedRecords to the entry;
; the entry is the second JP of the NDOS header (cold init).
    LD A,1
    LD (SprCommitPair),A
    LD HL,(SprPrepareNdosDestination)
    INC HL
    INC HL
    INC HL
    JP SprCommitStart

; SprValidateIndependentPair: the layout preflight first, then the NDOS
; header (record 1, file at SprPreparedRecords+6), then the CCP header
; (record 2, file at SprPreparedRecords+12).
SprValidateIndependentPair:
    LD IX,SprPreparedRecords
    LD HL,0x6000
    CALL SprPreflightThree
    OR A
    RET NZ
    LD HL,(SprPreparedRecords+6)
    CALL PairImageHeader
    OR A
    RET NZ
    PUSH HL
    POP IX
; NDOS bytes 0, 3 and 6 must be JP (0xC3): its three entry vectors.
    LD A,(IX+0)
    CP 0xC3
    JP NZ,PairInvalid
    LD A,(IX+3)
    CP 0xC3
    JP NZ,PairInvalid
    LD A,(IX+6)
    CP 0xC3
    JP NZ,PairInvalid
; NDOS bytes 9-13: "HCNR" and ABI version 1; bytes 14-15 zero.
    LD A,(IX+9)
    CP 'H'
    JP NZ,PairInvalid
    LD A,(IX+10)
    CP 'C'
    JP NZ,PairInvalid
    LD A,(IX+11)
    CP 'N'
    JP NZ,PairInvalid
    LD A,(IX+12)
    CP 'R'
    JP NZ,PairInvalid
    LD A,(IX+13)
    CP 1
    JP NZ,PairInvalid
    LD A,(IX+14)
    OR (IX+15)
    JP NZ,PairInvalid
; Relocation bits for NDOS bytes 0-15 must be exactly 0x24, 0x80: only
; bytes 2, 5 and 8 (the high bytes of the three JP targets) move with the
; image; the signature never does.
    LD HL,(PairBitmap)
    LD A,(HL)
    CP 0x24
    JP NZ,PairInvalid
    INC HL
    LD A,(HL)
    CP 0x80
    JP NZ,PairInvalid
; Each JP target (still image-relative) must point past the header and
; inside the image.
    LD L,(IX+1)
    LD H,(IX+2)
    CALL PairTarget
    OR A
    RET NZ
    LD L,(IX+4)
    LD H,(IX+5)
    CALL PairTarget
    OR A
    RET NZ
    LD L,(IX+7)
    LD H,(IX+8)
    CALL PairTarget
    OR A
    RET NZ
    LD HL,(SprPreparedRecords+12)
    CALL PairImageHeader
    OR A
    RET NZ
    PUSH HL
    POP IX
; CCP byte 0 must be JP; bytes 3-7 "HCCP" and ABI version 1; bytes 8-15
; zero.
    LD A,(IX+0)
    CP 0xC3
    JP NZ,PairInvalid
    LD A,(IX+3)
    CP 'H'
    JP NZ,PairInvalid
    LD A,(IX+4)
    CP 'C'
    JP NZ,PairInvalid
    LD A,(IX+5)
    CP 'C'
    JP NZ,PairInvalid
    LD A,(IX+6)
    CP 'P'
    JP NZ,PairInvalid
    LD A,(IX+7)
    CP 1
    JP NZ,PairInvalid
    LD A,(IX+8)
    OR (IX+9)
    OR (IX+10)
    OR (IX+11)
    OR (IX+12)
    OR (IX+13)
    OR (IX+14)
    OR (IX+15)
    JP NZ,PairInvalid
; Relocation bits for CCP bytes 0-15 must be 0x20, 0x00: only byte 2 (the
; high byte of the JP target) is relocated.
    LD HL,(PairBitmap)
    LD A,(HL)
    CP 0x20
    JP NZ,PairInvalid
    INC HL
    LD A,(HL)
    OR A
    JP NZ,PairInvalid
    LD L,(IX+1)
    LD H,(IX+2)
    JP PairTarget

; Requires a whole-page image: header length low byte 0, high byte nonzero.
; Out: A = 0, HL = image (file + 256), PairLength = image length,
; PairBitmap = image + length; or A = 0xFF. Clobbers AF, DE.
; HL=preflighted SPR source. Return HL=image and save image length/bitmap.
PairImageHeader:
    PUSH HL
    INC HL
    LD A,(HL)
    OR A
    JR NZ,PairHeaderBad
    INC HL
    LD A,(HL)
    OR A
    JR Z,PairHeaderBad
    LD H,A
    LD L,0
    LD (PairLength),HL
    POP HL
    LD DE,0x100
    ADD HL,DE
    PUSH HL
    LD DE,(PairLength)
    ADD HL,DE
    LD (PairBitmap),HL
    POP HL
    XOR A
    RET
PairHeaderBad:
    POP HL
    JR PairInvalid

; Accept 0x0010 <= HL < PairLength (A = 0), else A = 0xFF. Clobbers AF, DE,
; HL.
; HL=unrelocated image-relative vector target; JP must not enter the header.
PairTarget:
    LD A,H
    OR A
    JR NZ,PairTargetUpper
    LD A,L
    CP 0x10
    JR C,PairInvalid
PairTargetUpper:
    LD DE,(PairLength)
    OR A
    SBC HL,DE
    JR NC,PairInvalid
    XOR A
    RET
PairInvalid:
    LD A,0xFF
    RET
PairLength: DW 0
PairBitmap: DW 0
