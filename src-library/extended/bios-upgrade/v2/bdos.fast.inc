; ===========================================================================
; bdos.fast.inc -- CP/M 2.9's fast sequential read (hc2000-3d-real-time)
;
; What it is:  code run from BdosPage, as the BDOS is, for what a program
;              loading a file asks over and over. 26 (the DMA) and 20 (read
;              sequential) of a file on a hard disk C:-F:, read inside its
;              current extent with its FCB below the window, skip the BDOS:
;              the record comes from one 512-byte sector kept in the page
;              (FastSectorAt, v2.layout.inc), read straight from the block
;              port. Every other BDOS call and page call drops that sector
;              first (BdosSyncBdos, BdosSyncPageCall), so a write, a close, a
;              new disk or anything else the BDOS does never leaves a stale
;              one behind; 26 keeps it. Each read checks everything from the
;              BDOS's and the FCB's state as they are at that call, and
;              leaves the record to the BDOS when anything is not plain.
;              Also for the BDOS itself: its BIOS calls that only set
;              something (home, track, sector, DMA, translate) go straight to
;              a BIOS entry in common memory, the window left open, and
;              opening a file's next extent tries the directory entry after
;              the one last opened before searching from the first.
; Builds:      no bytes on its own: bdos.sys.asm includes it at FastAt.
; Interface:   with the page in the window, from the stub (bdos.stub.inc):
;              BdosSyncBdos: the BDOS (C, DE); BdosSyncPageCall: BdosPageCall
;              (C, DE); BdosSetDma: 26, DE = the DMA; BdosFastRead: 20, DE =
;              the FCB; L = 0 when it read the record (into the DMA, the FCB's
;              current record stepped), else the BDOS must.
;              From the BDOS (bdos.core.inc, BdosPaged): BdosFastD318, D31E,
;              D321, D324, D330 (its BIOS calls), BdosClearReel (a drive
;              logged in), BdosNoteReel (an extent opened), BdosSearchReel
;              (the next extent's search).
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; BdosSyncBdos / BdosSyncPageCall: the sector dropped, then the BDOS or the
; page's calls. A is not theirs: they take C and DE.
BdosSyncBdos:
    LD A,0xFF
    LD (FastBufUnit),A
    JP BdosBase
BdosSyncPageCall:
    LD A,0xFF
    LD (FastBufUnit),A
    JP BdosPageCall

; BdosSetDma: 26 as the BDOS does it (the word it keeps, then the BIOS's
; SETDMA), with the sector kept.
BdosSetDma:
    LD (BdosDmaAt),DE
    LD B,D
    LD C,E
    JP L_D324

; BdosFastRead: 20 for the FCB at DE. Served when the FCB lies below the window
; (below 0x7F00), names C:-F: (or the current drive is one) and that drive is
; the BIOS's selected one, logged in and present, its current record is below
; the extent's record count, and its block is mapped and below 2048 (the
; workstation's hard disks: 4 KiB blocks, two 16 KiB extents an entry, no
; reserved tracks). The record goes to the DMA: straight when the window does
; not hide it, else through WsBounce with the window closed (StubMove).
BdosFastRead:
    LD A,D
    CP 0x7F
    JP NC,BfrSlow
    LD (FastFcb),DE
    LD A,(DE)
    OR A
    JR NZ,BfrExplicit
    LD A,(BdosBase+0x033C)
    JR BfrDrive
BfrExplicit:
    DEC A
BfrDrive:
    CP 2
    JP C,BfrSlow
    CP 6
    JP NC,BfrSlow
    LD HL,WsSelected
    CP (HL)
    JP NZ,BfrSlow
    LD (FastUnit),A
    LD B,A
    LD C,1
BfrBit:
    SLA C
    DJNZ BfrBit
    LD A,(BdosBase+0x0DA9)
    AND C
    JP Z,BfrSlow
    LD A,(FastUnit)
    SUB 2
    LD C,A
    LD B,0
    LD HL,WsFlags
    ADD HL,BC
    BIT 0,(HL)
    JP Z,BfrSlow
    LD HL,15
    ADD HL,DE
    LD B,(HL)
    LD HL,32
    ADD HL,DE
    LD A,(HL)
    CP B
    JP NC,BfrSlow
    LD (FastCr),A
; The block: map entry (extent AND 1) * 4 + record / 32, two bytes each.
    RLCA
    RLCA
    RLCA
    AND 3
    LD B,A
    LD HL,12
    ADD HL,DE
    LD A,(HL)
    AND 1
    JR Z,BfrEvenEx
    SET 2,B
BfrEvenEx:
    LD A,B
    ADD A,A
    ADD A,16
    LD L,A
    LD H,0
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,D
    OR E
    JP Z,BfrSlow
    LD A,D
    CP 8
    JP NC,BfrSlow
; The sector: block * 8 + (record AND 31) / 4.
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD A,(FastCr)
    AND 0x1C
    RRCA
    RRCA
    OR L
    LD L,A
    LD (FastLba),HL
    LD A,(FastBufUnit)
    LD C,A
    LD A,(FastUnit)
    CP C
    JR NZ,BfrMiss
    LD DE,(FastBufLba)
    OR A
    SBC HL,DE
    JR Z,BfrCopy
BfrMiss:
; The drive's media generation, from IDENTIFY once per login.
    CALL BfrUnitMask
    LD A,(FastGenMask)
    AND B
    JR NZ,BfrDoRead
    PUSH BC
    LD HL,0
    LD DE,FastReply
    LD A,WsHddIdentify
    CALL BdosFastDoor
    POP BC
    OR A
    JP NZ,BfrSlow
    CALL BfrGenPtr
    EX DE,HL
    LD HL,FastReply+4
    LD C,B
    PUSH BC
    LD BC,4
    LDIR
    POP BC
    LD A,(FastGenMask)
    OR C
    LD (FastGenMask),A
BfrDoRead:
    LD A,0xFF
    LD (FastBufUnit),A
    LD HL,(FastLba)
    LD DE,FastSectorAt
    LD A,WsHddRead
    CALL BdosFastDoor
    OR A
    JP NZ,BfrReadErr
    LD A,(FastUnit)
    LD (FastBufUnit),A
    LD HL,(FastLba)
    LD (FastBufLba),HL
BfrCopy:
; The record in the sector: FastSectorAt + (record AND 3) * 128.
    LD A,(FastCr)
    AND 3
    RRCA
    LD L,A
    AND 1
    OR FastSectorAt >> 8
    LD H,A
    LD A,L
    AND 0x80
    LD L,A
    LD DE,(BdosDmaAt)
    LD BC,128
    LD A,D
    CP 0xC0
    JR NC,BfrDirect
    CP 0x7F
    JR C,BfrDirect
    JR NZ,BfrBounce
    LD A,E
    CP 0x81
    JR C,BfrDirect
BfrBounce:
    PUSH DE
    LD DE,WsBounce
    LDIR
    POP DE
    LD HL,WsBounce
    LD BC,128
    CALL StubMove
    JR BfrStep
BfrDirect:
    LDIR
BfrStep:
    LD HL,(FastFcb)
    LD DE,32
    ADD HL,DE
    INC (HL)
    LD L,0
    RET
BfrReadErr:
    CALL BfrUnitMask
    LD A,B
    CPL
    LD HL,FastGenMask
    AND (HL)
    LD (HL),A
BfrSlow:
    LD L,1
    RET

; BfrUnitMask: B = 1 << (FastUnit - 2). Clobbers A.
BfrUnitMask:
    LD A,(FastUnit)
    SUB 2
    LD B,1
    RET Z
BfrUmLoop:
    SLA B
    DEC A
    JR NZ,BfrUmLoop
    RET

; BfrGenPtr: HL = FastGens + (FastUnit - 2) * 4. Clobbers A, DE.
BfrGenPtr:
    LD A,(FastUnit)
    SUB 2
    ADD A,A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,FastGens
    ADD HL,DE
    RET

; BdosFastDoor: block-port operation A on FastUnit, sector HL, DMA DE, with
; the drive's generation from FastGens. A = the port's status, 0 done.
BdosFastDoor:
    PUSH HL
    PUSH DE
    LD HL,FastDesc
    LD (HL),2
    INC HL
    LD (HL),A
    INC HL
    LD A,(FastUnit)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    POP BC                ; BC = DMA
    POP DE                ; DE = sector
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    PUSH HL
    CALL BfrGenPtr
    POP DE
    LD BC,4
    LDIR
    LD BC,WsPortLow
    LD A,FastDesc & 0xFF
    OUT (C),A
    LD C,WsPortHigh
    LD A,FastDesc >> 8
    OUT (C),A
    LD C,WsPortBell
    LD A,1
    OUT (C),A
    IN A,(C)
    RET

; The BDOS's BIOS calls that only set something: straight to the BIOS while
; its entry jumps into common memory (0xC000 up), else through the gate,
; which closes the window first.
BdosFastD318:
    PUSH AF
    LD A,(0xD31A)
    CP 0xC0
    JR C,BdosSlowD318
    POP AF
    JP 0xD318
BdosSlowD318:
    POP AF
    JP BdosGateD318

BdosFastD31E:
    PUSH AF
    LD A,(0xD320)
    CP 0xC0
    JR C,BdosSlowD31E
    POP AF
    JP 0xD31E
BdosSlowD31E:
    POP AF
    JP BdosGateD31E

BdosFastD321:
    PUSH AF
    LD A,(0xD323)
    CP 0xC0
    JR C,BdosSlowD321
    POP AF
    JP 0xD321
BdosSlowD321:
    POP AF
    JP BdosGateD321

BdosFastD324:
    PUSH AF
    LD A,(0xD326)
    CP 0xC0
    JR C,BdosSlowD324
    POP AF
    JP 0xD324
BdosSlowD324:
    POP AF
    JP BdosGateD324

; SECTRAN without a table is the record itself.
BdosFastD330:
    LD A,D
    OR E
    JP NZ,BdosGateD330
    LD H,B
    LD L,C
    RET

; BdosClearReel (L_CBA3, a drive logged in): no extent remembered, every
; drive's generation asked again; then the BDOS's own load.
BdosClearReel:
    LD A,0xFF
    LD (FastReelDrive),A
    XOR A
    LD (FastGenMask),A
    LD HL,(BdosBase+0x0DC0)
    RET

; BdosNoteReel (L_CD5A, an extent opened): its drive and directory entry.
BdosNoteReel:
    LD A,(BdosBase+0x033C)
    LD (FastReelDrive),A
    LD HL,(BdosBase+0x0DE4)
    LD (FastReelDcnt),HL
    JP L_C9A6

; BdosSearchReel (L_CE8E, the next extent's search, C = 15): the entry after
; the one last opened on this drive first, then the whole directory.
BdosSearchReel:
    LD A,(FastReelDrive)
    LD HL,BdosBase+0x033C
    CP (HL)
    JR NZ,BdosSearchFull
    LD HL,(FastReelDcnt)
    INC HL
    LD A,H
    OR L
    JR Z,BdosSearchFull
    LD (BdosBase+0x0DE4),HL
    CALL L_CA7F
    JR NC,BdosSearchFull
    LD A,0xFF
    LD (BdosBase+0x0DCE),A
    LD A,0x0F
    LD (BdosBase+0x0DD2),A
    LD HL,(BdosBase+0x033D)
    LD (BdosBase+0x0DD3),HL
    CALL L_C8A1
    LD A,(BdosBase+0x0DE4)
    AND 0x03
    JR Z,BdosSearchStep
    CALL L_C8C3
    CALL L_CAD4
    LD C,0
    CALL L_CA9E
BdosSearchStep:
    LD HL,(FastReelDcnt)
    LD (BdosBase+0x0DE4),HL
    CALL L_CC2D
    CALL L_CAF5
    RET NZ
BdosSearchFull:
    LD C,0x0F
    JP L_CC18

; The fast read's state, kept in the page across warm boots.
FastBufUnit:   DB 0xFF        ; the drive whose sector FastSectorAt holds, 0xFF none
FastBufLba:    DW 0
FastGenMask:   DB 0           ; bit n: C:+n's generation is in FastGens
FastUnit:      DB 0           ; the read's drive, 2-5
FastLba:       DW 0
FastCr:        DB 0
FastFcb:       DW 0
FastReelDrive: DB 0xFF        ; the drive and directory entry last opened
FastReelDcnt:  DW 0
FastGens:      DEFS 16,0      ; C:-F:'s media generations, 4 bytes each
FastDesc:      DEFS 16,0      ; the block port's descriptor
FastReply:     DEFS 16,0      ; IDENTIFY's reply
