; ===========================================================================
; ws.paged.inc -- the paged-drive switch's code that lives in paged RAM
;
; What it is:  the parts of the switch (ws.switch.asm) that do not fit in
;              common memory above the BDOS, each kept in the page it works on
;              and run while that page is mapped in the window
;              (hc2000-full-workstation-default, design-paged-drivers):
;              - on the state page at +0xE00 (WsStateCode): swapping the
;                shared ALV, DPH scratch and DPB when SELDSK changes drive;
;              - on the cache page at +0x200 (WsCacheCode): the hard disks,
;                one 512-byte sector cached at +0, written through, and the
;                block-port descriptor.
;              The common switch maps the page and jumps here; a RET goes back
;              into its paging section, which closes the window.
; Builds:      two images in ws.boot.asm's boot payload (region R1, from
;              0x0100), assembled for their window addresses (PHASE); the boot
;              set-up (ws.init.inc) copies them to their pages at every boot.
; Runs on:     hc2000-v2-full-workstation-v1, with the switch at 0xDB15.
; Interface:   WsSwapPaged, WsHddPaged, WsDoorPaged; the common entries
;              WsCallSlot and WsCallMove (ws.layout.inc).
; Provenance:  house code (hc2000-emu), the HDD protocol after
;              hdd.resident.asm.
; ===========================================================================

WsStateImage:
PHASE WsStateCode
    JP WsSwapPaged
    JP WsTapePaged
; WsSwapPaged: the shared ALV and DPH scratch go back to the owner's home,
; the new drive's ALV, scratch and DPB come in; WsStatus = 0.
WsSwapPaged:
    LD A,(WsOwner)
    CP 0xFF
    JR Z,WsSwapLoad
    CALL WsHomeOf
    EX DE,HL
    LD HL,WsAlv
    LD BC,256
    LDIR
    LD HL,WsDph+2
    LD BC,6
    LDIR
WsSwapLoad:
    LD A,(WsNew)
    CALL WsHomeOf
    LD DE,WsAlv
    LD BC,256
    LDIR
    LD DE,WsDph+2
    LD BC,6
    LDIR
    LD DE,WsHomeDpb-WsHomeScratch-6
    ADD HL,DE
    LD DE,WsDpb
    LD BC,16
    LDIR
    LD A,(WsNew)
    LD (WsOwner),A
    XOR A
    LD (WsStatus),A
    RET
; WsHomeOf: A = a paged drive -> HL = its home on the state page.
WsHomeOf:
    CALL WsCallSlot
    ADD A,A
    ADD A,WsWindow >> 8
    LD H,A
    LD L,0
    RET
; WsTapePaged: SELDSK of drive WsNew as the tape volume. The descriptor must
; be valid and name the drive. The first time this boot the volume's place,
; size, protection and mount epoch are taken and its DPB written: SPT 128,
; BSH 5 / BLM 31 (4 KiB blocks), EXM 3 below 256 blocks else 1, DSM = blocks
; - 1, DRM 255, AL0 0xC0, CKS 0. Later, another mount epoch is refused until
; a warm boot, which logs the drives in again. Then the tables, as for any
; drive; WsStatus = 0.
WsTapePaged:
    LD A,(WsTapeDesc)
    CP 1
    RET NZ
    LD A,(WsTapeDesc+6)
    LD HL,WsNew
    CP (HL)
    RET NZ
    LD HL,WsTapeDrive
    CP (HL)
    JR NZ,WsTapeTake
    LD HL,WsTapeDesc+8
    LD DE,WsTapeEpoch
    LD B,4
WsTapeSame:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC HL
    INC DE
    DJNZ WsTapeSame
    JR WsTapeTables
WsTapeTake:
    LD (WsTapeDrive),A
    LD HL,(WsTapeDesc+2)
    LD (WsTapeFirst),HL
    LD HL,(WsTapeDesc+4)
    LD (WsTapeBlocks),HL
    LD A,(WsTapeDesc+7)
    LD (WsTapeRo),A
    LD HL,WsTapeDesc+8
    LD DE,WsTapeEpoch
    LD BC,4
    LDIR
    LD HL,WsDpbTape
    LD DE,WsTapeHome+WsHomeDpb
    LD BC,16
    LDIR
    LD HL,(WsTapeBlocks)
    DEC HL
    LD (WsTapeHome+WsHomeDpb+5),HL
    LD A,H
    OR A
    LD A,1
    JR NZ,WsTapeExm
    LD A,3
WsTapeExm:
    LD (WsTapeHome+WsHomeDpb+4),A
WsTapeTables:
    LD A,(WsOwner)
    LD HL,WsNew
    CP (HL)
    JP NZ,WsSwapPaged
    XOR A
    LD (WsStatus),A
    RET
WsTapeHome EQU WsWindow+WsSlotTape*0x200
WsDpbTape: DB 0x80,0,5,0x1F,1,0,0,0xFF,0,0xC0,0,0,0,0,0,0
WsStateCodeEnd:
ASSERT WsStateCodeEnd <= WsWindow+0x1000
DEPHASE
WsStateImageEnd:

WsCacheImage:
PHASE WsCacheCode
    JP WsHddPaged
    JP WsDoorPaged
; WsHddPaged: the record of WsTrack/WsSector on hard disk WsSelected between
; the cached sector and the bounce buffer. Sector LBA = track * 16 + record / 4
; (track < 1024, record < 64); the record is at 0x8000 + (record AND 3) * 128.
; A write goes straight on to the disk.
WsHddPaged:
    LD HL,(WsTrack)
    LD A,H
    CP 4
    RET NC
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD A,(WsSector+1)
    OR A
    RET NZ
    LD A,(WsSector)
    CP 64
    RET NC
    LD E,A
    SRL E
    SRL E
    LD D,0
    ADD HL,DE
    LD (WsLba),HL
    AND 3
    RRCA
    LD L,A
    AND 1
    OR WsWindow >> 8
    LD H,A
    LD A,L
    AND 0x80
    LD L,A
    LD (WsWindowAt),HL
    LD A,(WsCacheUnit)
    LD HL,WsSelected
    CP (HL)
    JR NZ,WsHddMiss
    LD HL,(WsCacheLba)
    LD DE,(WsLba)
    OR A
    SBC HL,DE
    JR Z,WsHddHit
WsHddMiss:
    LD A,0xFF
    LD (WsCacheUnit),A
    LD A,WsHddRead
    CALL WsDoorPaged
    OR A
    RET NZ
    LD A,(WsSelected)
    LD (WsCacheUnit),A
    LD HL,(WsLba)
    LD (WsCacheLba),HL
WsHddHit:
    LD A,(WsOp)
    OR A
    JR NZ,WsHddWriteMove
    LD HL,(WsDma)
    LD A,H
    CP 0xC0
    JR NC,WsHddReadDirect
    CP 0x7F
    JR C,WsHddReadDirect
    JR NZ,WsHddReadBounce
    LD A,L
    CP 0x81
    JR C,WsHddReadDirect
WsHddReadBounce:
    CALL WsCallMove
    JR WsHddDone
WsHddReadDirect:
    EX DE,HL
    LD HL,(WsWindowAt)
    LD BC,128
    LDIR
    LD A,1
    LD (WsOp),A
    JR WsHddDone
WsHddWriteMove:
    CALL WsCallMove
    LD A,WsHddWrite
    CALL WsDoorPaged
    OR A
    JR Z,WsHddDone
    LD A,0xFF
    LD (WsCacheUnit),A
    RET
WsHddDone:
    XOR A
    LD (WsStatus),A
    RET
; WsDoorPaged: block-port operation A on unit WsSelected, sector WsLba, DMA
; 0x8000 (the cache page), with the unit's media generation. A = the port's
; status, 0 done.
WsDoorPaged:
    LD HL,WsCacheDesc
    LD (HL),2
    INC HL
    LD (HL),A
    INC HL
    LD A,(WsSelected)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD DE,(WsLba)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD (HL),WsWindow & 0xFF
    INC HL
    LD (HL),WsWindow >> 8
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    EX DE,HL
    SUB 2
    ADD A,A
    ADD A,A
    LD C,A
    LD B,0
    LD HL,WsCacheGens
    ADD HL,BC
    LD BC,4
    LDIR
    LD BC,WsPortLow
    LD A,WsCacheDesc & 0xFF
    OUT (C),A
    LD C,WsPortHigh
    LD A,WsCacheDesc >> 8
    OUT (C),A
    LD C,WsPortBell
    LD A,1
    OUT (C),A
    IN A,(C)
    RET
WsCacheCodeEnd:
ASSERT WsCacheCodeEnd <= WsWindow+0x4000
DEPHASE
WsCacheImageEnd:
