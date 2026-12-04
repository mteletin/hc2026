; ===========================================================================
; ws.switch.asm -- the full workstation's paged-drive switch
;
; What it is:  the BIOS extension that runs the drives of the full
;              workstation (hc2000-full-workstation-default, doc
;              design-paged-drivers) from paged RAM, so CP/M programs keep a
;              TPA close to the stock one. It takes the BIOS vectors HOME,
;              SELDSK, SETTRK, SETSEC, READ, WRITE and WBOOT:
;              - A: and B: go on to the stock BIOS;
;              - C:-F: are the hard disks, through the block port, with a
;                write-through sector cache in paged RAM (WsCachePage);
;              - M: is the RAM disk in pages 0-511, the layout M: v2 has.
;              One shared DPH, DPB and ALV serve every paged drive: SELDSK of
;              another one keeps the shared ALV and the BDOS's DPH scratch in
;              the drive's home on the state page (WsStatePage) and brings
;              the new drive's in. The CP/M 2.2 BDOS copies a drive's DPB and
;              DPH pointers when it selects it and uses only that drive's ALV,
;              so one set at a time is all it sees. Records pass through one
;              128-byte bounce buffer here, because the window at
;              0x8000-0xBFFF can hide the caller's DMA.
; Builds:      the vector words in the BIOS jump table and 0xDB15-0xDEFF; the
;              workstation payload build writes both into BOOTIMG.000.
; Runs on:     hc2000-v2-full-workstation-v1 (workstation paged-RAM policy,
;              guest-ACK HDD policy), on the HC2000's CP/M 2.2 BIOS.
; Interface:   the BIOS entries. WsCallRun, WsCallMap and WsCallDoor
;              (ws.layout.inc) for the boot set-up, ws.init.inc, which fills
;              WsGens and WsFlags and the drives' homes. Ports 0x7CFD, 0x7DFD,
;              0x7EFD (paging) and 0x81, 0x83, 0x89 (block port).
; Provenance:  house code (hc2000-emu), after ram.paged.v2.asm (M: v2) and
;              hdd.resident.asm (the HDD protocol).
; ===========================================================================
INCLUDE "ws.layout.inc"

ORG 0xD304
    DW WsWarm
ORG 0xD30D
    DW WsConOut
ORG 0xD319
    DW WsHome
ORG 0xD31C
    DW WsSelect
ORG 0xD31F
    DW WsSetTrack
ORG 0xD322
    DW WsSetSector
ORG 0xD328
    DW WsRead
ORG 0xD32B
    DW WsWrite

; The common memory, in the order ws.layout.inc gives it.
ORG WsSwitchBase
    DW 0,0,0,0,WsDirBuffer,WsDpb,0,WsAlv
    DEFS WsSelected-WsDpb,0
    DB 0
    DB 0xFF
    DEFS WsCacheUnit-WsNew,0
    DB 0xFF
    DW 0
    DB 0xFF
    DEFS WsCode-WsTapeFirst,0
WsCodeStart:
ASSERT WsCodeStart == WsCode

; WsWarm (WBOOT, and BDOS function 0): close the window, then the ROM's C:
; loader, which reloads the system from C: (the cache is write-through, so
; there is nothing to flush first). Nothing of the warm path is in the TPA.
; The loader copies itself to 0x8100 and calls the ROM before it sets its
; own stack, so the stack goes below it first: a program that ended with its
; stack inside 0x8100-0x86FF had that call overwrite the loader.
; Page zero's jump stays JP D303 to this entry, so (0x0001) names the BIOS.
WsWarm:
    LD SP,0x7FFF
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    JP WsCbootWarm

; WsHome / WsSetTrack / WsSetSector: keep the value for the paged drives, then
; the stock routine, which keeps its own for A: and B:.
WsHome:
    LD HL,0
    LD (WsTrack),HL
    JP WsBiosHome
WsSetTrack:
    LD (WsTrack),BC
    JP WsBiosTrack
WsSetSector:
    LD (WsSector),BC
    JP WsBiosSector

; WsSelect (SELDSK, C = drive): A: and B: go to the stock routine. C:-F: (when
; present) and M: get the shared DPH, holding that drive's tables; any other
; drive HL = 0, and the selection stays as it was.
WsSelect:
    LD A,C
    CP 2
    JR NC,WsSelectPaged
    LD (WsSelected),A
    JP WsBiosSelect
WsSelectPaged:
    CP WsDriveM
    JR Z,WsSelectSlot
    CP 6
    JR C,WsSelectSlot
; Any other drive: the tape volume, when its descriptor names this drive.
    LD (WsNew),A
    LD HL,WsTapeSelect
    CALL WsRun
    OR A
    JR NZ,WsNoDrive
    JR WsSelectDone
WsSelectSlot:
    CALL WsSlotOf
    JR C,WsNoDrive
    CP 4
    JR NC,WsSelectHere
    LD E,A
    LD D,0
    LD HL,WsFlags
    ADD HL,DE
    BIT 0,(HL)
    JR Z,WsNoDrive
WsSelectHere:
    LD A,C
    LD (WsNew),A
    LD A,(WsOwner)
    CP C
    JR Z,WsSelectDone
    LD HL,WsSwap
    CALL WsRun
    OR A
    JR NZ,WsNoDrive
WsSelectDone:
    LD A,(WsNew)
    LD (WsSelected),A
    LD HL,WsDph
    RET
WsNoDrive:
    LD HL,0
    RET

; WsSlotOf: A = a drive's home slot (C:-F: 0-3, M: 4, the tape 5); carry when
; the drive is not a paged one.
WsSlotOf:
    CP WsDriveM
    JR Z,WsSlotOfM
    PUSH HL
    LD HL,WsTapeDrive
    CP (HL)
    POP HL
    JR Z,WsSlotOfTape
    SUB 2
    CP 4
    CCF
    RET
WsSlotOfTape:
    LD A,WsSlotTape
    OR A
    RET
WsSlotOfM:
    LD A,WsSlotM
    OR A
    RET

; WsSwap (paging section): the state page in, then its own code
; (WsSwapPaged, ws.paged.inc) swaps the shared tables.
WsSwap:
    LD HL,WsStatePage
    CALL WsMap
    RET C
    JP WsStateCode

; WsTapeSelect (paging section): the state page in, then its own code
; (WsTapePaged, ws.paged.inc) checks the descriptor and swaps the tables.
WsTapeSelect:
    LD HL,WsStatePage
    CALL WsMap
    RET C
    JP WsStateTape

; WsRead / WsWrite: A: and B: go to the stock routines. For a paged drive one
; record moves between the DMA (0xD875, read once) and the drive, through the
; bounce buffer: a write copies the DMA in before the paging section, a read
; copies it out after, with the base view mapped. A = 0 done, 1 refused.
WsRead:
    LD A,(WsSelected)
    CP 2
    JP C,WsBiosRead
    XOR A
    JR WsIo
WsWrite:
    LD A,(WsSelected)
    CP 2
    JP C,WsBiosWrite
    LD A,1
WsIo:
    LD (WsOp),A
    LD HL,(WsBiosDma)
    LD (WsDma),HL
    OR A
    JR Z,WsIoRun
    LD DE,WsBounce
    LD BC,128
    LDIR
WsIoRun:
    LD HL,WsTransfer
    CALL WsRun
    OR A
    RET NZ
    LD A,(WsOp)
    OR A
    LD A,0
    RET NZ
    LD HL,WsBounce
    LD DE,(WsDma)
    LD BC,128
    LDIR
    XOR A
    RET

; WsTransfer (paging section): the record of WsTrack/WsSector on WsSelected
; between its page and the bounce buffer. A hard disk: the cache page in, then
; its own code (WsHddPaged, ws.paged.inc).
WsTransfer:
    LD A,(WsSelected)
    CP WsDriveM
    JR Z,WsTransferM
    LD HL,WsTapeDrive
    CP (HL)
    JR Z,WsTransferTape
    LD HL,WsCachePage
    CALL WsMap
    RET C
    JP WsCacheCode
; The tape: record < 128, its 4 KiB block (track * 4 + record / 32) inside
; the volume, no write to a write-protected one; page = first page + track.
WsTransferTape:
    LD A,(WsTrack+1)
    CP 2
    RET NC
    LD A,(WsSector+1)
    OR A
    RET NZ
    LD A,(WsSector)
    BIT 7,A
    RET NZ
    RLCA
    RLCA
    RLCA
    AND 3
    LD E,A
    LD D,0
    LD HL,(WsTrack)
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,(WsTapeBlocks)
    OR A
    SBC HL,DE
    RET NC
    LD A,(WsOp)
    OR A
    JR Z,WsTapePage
    LD A,(WsTapeRo)
    OR A
    RET NZ
WsTapePage:
    LD HL,(WsTapeFirst)
    LD DE,(WsTrack)
    ADD HL,DE
    LD A,(WsSector)
    JR WsRecordInPage
; M:: track = page 0-511, record 0-127.
WsTransferM:
    LD HL,(WsTrack)
    LD A,H
    CP 2
    RET NC
    LD A,(WsSector+1)
    OR A
    RET NZ
    LD A,(WsSector)
    BIT 7,A
    RET NZ
; WsRecordInPage: page HL, record A (0-127) at 0x8000 + A * 128.
WsRecordInPage:
    RRCA
    LD E,A
    AND 0x7F
    OR WsWindow >> 8
    LD D,A
    LD A,E
    AND 0x80
    LD E,A
    LD (WsWindowAt),DE
    CALL WsMap
    RET C
    CALL WsMove
WsDone:
    XOR A
    LD (WsStatus),A
    RET

; WsMove: the record between the window and the bounce buffer, by WsOp.
WsMove:
    LD HL,(WsWindowAt)
    LD DE,WsBounce
    LD A,(WsOp)
    OR A
    JR Z,WsMoveCopy
    EX DE,HL
WsMoveCopy:
    LD BC,128
    LDIR
    RET

; WsMap: page HL in the window; carry when refused.
WsMap:
    CALL WsLatch
    RET C
    LD B,0x7C
    LD A,1
    OUT (C),A
    IN A,(C)
    CP WsGateOpen
    RET Z
    SCF
    RET

; WsLatch: the window closed, then the page latches to HL, the high byte
; through 0 first. A byte at a time the latches name a page in between, and the
; machine refuses some pages (the side and driver Z80s' own, a card's); every
; page 00xxh is M:'s, so the way there and back is always open. Each byte is
; read back (a locked latch or a live side-Z80 exchange ignores the write);
; carry when refused.
WsLatch:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    INC B                    ; 7DFD
    OUT (C),A
    INC B                    ; 7EFD
    OUT (C),L
    IN A,(C)
    CP L
    SCF
    RET NZ
    LD B,0x7D
    OUT (C),H
    IN A,(C)
    CP H
    RET Z
    SCF
    RET

; WsRun: the paging section. Routine HL runs with interrupts off (the ROM
; interrupt handler closes the window), on the switch's own stack, with
; WsStatus = 1 until it sets 0; then the window closes, the caller's page
; latches and interrupt state come back. A = WsStatus.
; The caller's interrupt state is IFF2, read by LD A,I. An NMOS Z80 reads it as
; 0 when an interrupt is taken right after LD A,I; that interrupt has run by
; the second look, which reads it true, so interrupts left on are not left off.
WsRun:
    LD (WsRoutine),HL
    LD A,I
    JP PE,WsRunOn
    LD A,I
WsRunOn:
    DI
    LD A,0
    JP PO,WsRunIff
    INC A
WsRunIff:
    LD (WsIff),A
    LD (WsSp),SP
    LD SP,WsStackTop
    LD BC,0x7EFD
    IN L,(C)
    LD B,0x7D
    IN H,(C)
    LD (WsBank),HL
    LD A,1
    LD (WsStatus),A
    LD HL,(WsRoutine)
    CALL WsJumpHL
    LD HL,(WsBank)
    CALL WsLatch
    LD SP,(WsSp)
    LD A,(WsIff)
    OR A
    LD A,(WsStatus)
    RET Z
    EI
    RET
WsJumpHL:
    JP (HL)

; WsConOut stays where the boot hook and the BDOS expect it.
ASSERT $ <= WsConOutAt
    DEFS WsConOutAt-$,0

; WsConOut: CONOUT, C = the character. CON: = UC1: (IOBYTE bits 0-1 = 3,
; which the boot hook sets when the X2 VGA answers, ws.vga.inc) is the card's
; console: one OUT to its data port (hc2000-v2-system). Every other CON: is
; the BIOS's own HC screen. Keeps BC, DE and HL.
WsConOut:
ASSERT WsConOut == WsConOutAt
    LD A,(0x0003)
    CPL
    AND 3
    JP NZ,WsBiosConOut
    PUSH BC
    LD A,C
    LD BC,0x769D
    OUT (C),A
    POP BC
    RET

WsCodeEnd:
WsStack:
    DEFS WsCallRun-WsCodeEnd,0
WsStackTop:
; The deepest use is about 10 bytes (WsRun, the paged code, WsSlotOf), all
; with interrupts off.
ASSERT WsCallRun-WsCodeEnd >= 15
ORG WsCallRun
    JP WsRun
    JP WsMap
    JP WsSlotOf
    JP WsMove
ASSERT WsCallMap == WsCallRun+3
ASSERT WsCallSlot == WsCallRun+6
ASSERT WsCallMove == WsCallRun+9
