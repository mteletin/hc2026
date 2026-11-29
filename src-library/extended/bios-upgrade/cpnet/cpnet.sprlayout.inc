; ===========================================================================
; cpnet.sprlayout.inc -- check that SNIOS, NDOS and CCP fit below the BDOS
;
; What it is:  SprPreflightThree, the memory-layout check the installer runs
;              on the three SPR files it has read, when preparing and again
;              before each later step up to the copy. It proves, without
;              writing any file or destination byte, that the modules stack
;              directly under the local BDOS at 0xC500 (SNIOS exactly 0x800
;              bytes, so at 0xBD00; NDOS below it; CCP below that; each a
;              whole number of pages), that nothing reaches below the
;              loader's floor, and that none of the six ranges (three
;              files, three destinations) overlaps another.
; Builds:      included by cpnet.install.asm (NETINST.COM, built by
;              tools/CpNetSprBuilder); needs cpnet.sprload.inc.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk; an include
;              with no ORG of its own.
; Interface:   SprPreflightThree: IX = three 6-byte records (SNIOS, NDOS,
;              CCP), each: file address, available bytes, destination (LE
;              words); HL = floor (first byte above the loader's code,
;              state, records and stack). Out: A = 0 accept, A = 0xFF refuse.
;              Clobbers AF, BC, DE, HL, IX and the SprValidate state
;              (SprLength etc.). Owns SprLayoutFloor .. SprLayoutRanges.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.sprlayout.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground-only, detached CP/NET layout preflight; include cpnet.sprload.inc.
; IX points to three six-byte records in SNIOS, NDOS, CCP order: file address,
; available bytes and page-aligned destination, each a little-endian word.
; HL is the first byte above all loader code, state, descriptors and stack.
; File buffers must already have been read safely without touching that area.
; A=0 accepts; A=FF refuses without changing any file or destination bytes.
; This checks memory layout and SPR metadata, not the CCP's future disk source,
; native mapping, module provenance, initializer ABI or installed behavior.
SprPreflightThree:
    LD (SprLayoutFloor),HL
; The floor must be at least 0x0100, and the 18-byte record table itself
; must end at or below it (it belongs to the loader, not to the buffers).
    LD A,H
    OR A
    JP Z,SprLayoutBad
    PUSH IX
    POP HL
    LD (SprLayoutRecord),HL
    LD DE,18
    ADD HL,DE
    JP C,SprLayoutBad
    LD DE,(SprLayoutFloor)
    OR A
    SBC HL,DE
    JP C,SprLayoutRecordsSafe
    JP NZ,SprLayoutBad
SprLayoutRecordsSafe:
; SprLayoutTop starts at 0xC500, the base of the local CP/M 2.2 BDOS: the
; first module must end exactly there, each next one exactly where the one
; before it starts. SprLayoutWrite fills the range table, 3 modules to go.
    LD HL,0xC500
    LD (SprLayoutTop),HL
    LD HL,SprLayoutRanges
    LD (SprLayoutWrite),HL
    LD A,3
    LD (SprLayoutRemaining),A
; One module: load its record (HL = file, BC = available bytes, DE =
; destination) and run the full SPR file check (SprValidate).
SprLayoutModule:
    LD IX,(SprLayoutRecord)
    LD L,(IX+0)
    LD H,(IX+1)
    LD C,(IX+2)
    LD B,(IX+3)
    LD E,(IX+4)
    LD D,(IX+5)
    CALL SprValidate
    OR A
    JP NZ,SprLayoutBad
; The first module is the SNIOS: its image must be exactly 0x800 bytes
; (three driver pages plus the five-page staging island, cpnet.snios.asm).
    LD A,(SprLayoutRemaining)
    CP 3
    JR NZ,SprLayoutSizeReady
    LD HL,(SprLength)
    LD DE,0x0800
    OR A
    SBC HL,DE
    JP NZ,SprLayoutBad
; Allocation = image length rounded up to whole 256-byte pages.
SprLayoutSizeReady:
    LD HL,(SprLength)
    LD A,L
    OR A
    JR Z,SprLayoutRounded
    INC H
    LD L,0
SprLayoutRounded:
    LD (SprLayoutAllocation),HL
; destination + allocation must equal the current top (no gap, no overlap
; with the module above), and must not wrap.
    LD IX,(SprLayoutRecord)
    LD E,(IX+4)
    LD D,(IX+5)
    ADD HL,DE
    JP C,SprLayoutBad
    LD DE,(SprLayoutTop)
    OR A
    SBC HL,DE
    JP NZ,SprLayoutBad
; This destination becomes the top for the next module; it and the file
; address must both be at or above the floor.
    LD L,(IX+4)
    LD H,(IX+5)
    LD (SprLayoutTop),HL
    LD DE,(SprLayoutFloor)
    OR A
    SBC HL,DE
    JP C,SprLayoutBad
    LD L,(IX+0)
    LD H,(IX+1)
    OR A
    SBC HL,DE
    JP C,SprLayoutBad
; The file must also end at or below 0xC500: never inside the BDOS.
    LD L,(IX+0)
    LD H,(IX+1)
    LD C,(IX+2)
    LD B,(IX+3)
    ADD HL,BC
    JP C,SprLayoutBad
    LD DE,0xC500
    OR A
    SBC HL,DE
    JP C,SprLayoutSourceSafe
    JP NZ,SprLayoutBad
; Append two (start, length) entries to SprLayoutRanges: the file range
; (address, available bytes) and the destination range (address,
; allocation). Then step to the next 6-byte record.
SprLayoutSourceSafe:
    LD HL,(SprLayoutWrite)
    LD A,(IX+0)
    LD (HL),A
    INC HL
    LD A,(IX+1)
    LD (HL),A
    INC HL
    LD A,(IX+2)
    LD (HL),A
    INC HL
    LD A,(IX+3)
    LD (HL),A
    INC HL
    LD A,(IX+4)
    LD (HL),A
    INC HL
    LD A,(IX+5)
    LD (HL),A
    INC HL
    LD DE,(SprLayoutAllocation)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (SprLayoutWrite),HL
    LD HL,(SprLayoutRecord)
    LD DE,6
    ADD HL,DE
    LD (SprLayoutRecord),HL
    LD A,(SprLayoutRemaining)
    DEC A
    LD (SprLayoutRemaining),A
    JP NZ,SprLayoutModule
; All six ranges must be pairwise disjoint: the outer loop takes each range
; in turn (5 of them), the inner loop tests it against every later one.
    LD HL,SprLayoutRanges
    LD (SprLayoutFirst),HL
    LD A,5
    LD (SprLayoutOuter),A
SprLayoutOuterLoop:
    LD HL,(SprLayoutFirst)
    LD DE,4
    ADD HL,DE
    LD (SprLayoutSecond),HL
    LD A,(SprLayoutOuter)
    LD (SprLayoutInner),A
; Load the later range into DE (start) / IX (length) and the earlier one
; into HL (start) / BC (length) for SprRangesDisjoint.
SprLayoutInnerLoop:
    LD IX,(SprLayoutSecond)
    LD E,(IX+0)
    LD D,(IX+1)
    LD C,(IX+2)
    LD B,(IX+3)
    PUSH BC
    POP IX
    LD HL,(SprLayoutFirst)
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    PUSH BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    POP HL
    CALL SprRangesDisjoint
    OR A
    JP NZ,SprLayoutBad
    LD HL,(SprLayoutSecond)
    LD DE,4
    ADD HL,DE
    LD (SprLayoutSecond),HL
    LD A,(SprLayoutInner)
    DEC A
    LD (SprLayoutInner),A
    JP NZ,SprLayoutInnerLoop
    LD HL,(SprLayoutFirst)
    LD DE,4
    ADD HL,DE
    LD (SprLayoutFirst),HL
    LD A,(SprLayoutOuter)
    DEC A
    LD (SprLayoutOuter),A
    JP NZ,SprLayoutOuterLoop
    XOR A
    RET
SprLayoutBad:
    LD A,0xFF
    RET
; Private state. SprLayoutRanges: six 4-byte entries (start word, length
; word) in the order SNIOS file, SNIOS destination, NDOS file, NDOS
; destination, CCP file, CCP destination.
SprLayoutFloor:      DW 0
SprLayoutRecord:     DW 0
SprLayoutTop:        DW 0
SprLayoutWrite:      DW 0
SprLayoutAllocation: DW 0
SprLayoutFirst:      DW 0
SprLayoutSecond:     DW 0
SprLayoutRemaining:  DB 0
SprLayoutOuter:      DB 0
SprLayoutInner:      DB 0
SprLayoutRanges:     DEFS 24,0
