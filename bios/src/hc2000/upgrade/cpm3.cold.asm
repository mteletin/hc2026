; Cold start of the nonbanked CP/M 3 system (hc2000-cpm3-devices). The BOOT
; vector at D300 enters here once, from the payload the C:-boot loader
; installs (7800-DAFF); the cold start points that vector back at the BOOT
; block and goes on there, which loads the CCP. It sits in the TPA, which the
; CCP and every program overwrite later, so it costs no resident byte.
;
; The character devices (cpm3.bios.asm, DEVTBL): 0 CRT, the HC screen and
; keyboard through the console ROM; 1 VGA, the X2 card's own text console.
; When the card answers, the CP/M 2.2 workstation's boot step (ws.vga.inc,
; with vga.inc and vga.set.inc, the same sources) sets its console up as it
; does there and puts CON: = UC1: in the IOBYTE; the cold start turns that
; into @COVEC = VGA, so the console is on the card, as on the 2.2 workstation.
; The IOBYTE keeps UC1:, which programs written for 2.2 read (SSH). Without
; the card the console is CRT. Console input is CRT; no list or auxiliary
; device is selected until DEVICE assigns one.
;
; M:, the 8 MiB RAM drive on the paged RAM's pages 0-511 (the CP/M 2.2
; workstation's M: v2 layout: 128 records a page, one page a track, the
; directory in page 0's first 8 KiB), when the paging base view answers
; (7CFD reads 0x40): the cold start empties its directory, as the 2.2
; workstation does at power-on, and opens the BIOS's M: gate. A reset composes
; a fresh machine, so M: is empty after it as after power-on.
;
; The tape volume drive, on the same machines (the workstation): a volume the
; App mounts from the cassette (TapeVolumeSession) appears as the drive
; letter it was mounted at, in the 2.2 tape volume's layout (one 16 KiB page
; a track, 4 KiB blocks, 256 directory entries in two blocks). The App
; publishes the mount in a descriptor on page 880 at +0C40 (the 2.2
; workstation's state page), which the drive reads at every select and
; transfer. Its routines and tables take the 512 bytes below the system block
; (TapeArea, A700-A8FF): the cold start copies them there, moves @MXTPA and
; the SCB's real-BDOS word down to the jump to the BDOS at TapeArea+6, so the
; TPA ends at A6FF on the workstation, and puts the routines in the BIOS's
; hooks for a drive it does not serve itself.
ORG 0x7800
BootBlock EQU 0xD9C0         ; cpm3.bios.asm's BOOT block
BootVector EQU 0xD301        ; the operand of the BIOS's BOOT jump
INCLUDE "cpm3.layout.inc"
ScbBase   EQU ScbAt          ; the nonbanked SCB (Cpm3SystemImage.ScbBase)
ScbCivec  EQU ScbBase+0x22
ScbCovec  EQU ScbBase+0x24
ScbAivec  EQU ScbBase+0x26
ScbAovec  EQU ScbBase+0x28
ScbLovec  EQU ScbBase+0x2A
ScbMxtpa  EQU ScbBase+0x62
ScbRealBdos EQU ScbBase-4
; cpm3.bios.asm's interface block, after its signature.
MResidentReady EQU 0xD371    ; the M: gate
TapeSelectHook EQU 0xD372
TapeXferHook EQU 0xD374
CurrentDrive EQU 0xD376
BiosPaged EQU 0xD377         ; JP MPagedTransfer: HL = the first page
BiosMove  EQU 0xD37A         ; JP MTransfer
BiosMBuffer EQU 0xD37D       ; DW MBuffer
; cpm3.bios.asm's M: BCB, shared by the tape volume drive (both 128-byte).
BcbDirCDEF EQU BufBase+9+512+512
IF SharedMBuffers
BcbDirM   EQU BcbDirCDEF       ; CP/M 3.9: C-F's own
ELSE
BcbDirM   EQU BcbDirCDEF+12+12+4*129+257+2*89+128+128   ; after A:'s and B:'s ALVs
ENDIF
BcbDataM  EQU BcbDirM+12
PagingGate EQU 0x7CFD        ; 0x40 the base view, 0x41 the window on
PageLow   EQU 0x7EFD
PageHigh  EQU 0x7DFD
DevCrt    EQU 0x8000         ; @xxVEC bit 15: device 0
DevVga    EQU 0x4000         ; @xxVEC bit 14: device 1

ColdStart:
    LD SP,ColdStack
    LD HL,BootBlock
    LD (BootVector),HL
    XOR A
    LD (VgaIobyte),A
    CALL WsVgaBoot
    LD HL,DevCrt
    CALL VgaIsConsole
    JR NZ,ColdVectors
    LD HL,DevVga
ColdVectors:
    LD (ScbCovec),HL
    LD HL,DevCrt
    LD (ScbCivec),HL
    LD HL,0
    LD (ScbLovec),HL
    LD (ScbAovec),HL
    LD (ScbAivec),HL
    CALL ColdM
; The tape volume drive where M: is: TapeArea is under the window, so only
; once ColdM has taken the page out again.
    LD A,(MResidentReady)
    CP 0xA5
    CALL Z,ColdTape
IF CPM39
    CALL ColdCpm39
ENDIF
    JP BootBlock

; ColdM: M:'s directory emptied through the 8000-BFFF window, with the page
; registers put back as they were and interrupts off while the page is in.
ColdM:
    LD BC,PagingGate
    IN A,(C)
    CP 0x40
    RET NZ
    LD A,I                   ; P/V = IFF2: whether interrupts were on
    JP PE,ColdIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
ColdIff:
    PUSH AF
    DI
    LD BC,PageLow
    IN A,(C)
    LD (ColdPages),A
    LD B,PageHigh >> 8
    IN A,(C)
    LD (ColdPages+1),A
    XOR A
    OUT (C),A
    LD B,PageLow >> 8
    OUT (C),A
    LD B,PagingGate >> 8
    INC A
    OUT (C),A
    IN A,(C)
    CP 0x41
    JR NZ,ColdMOff
    LD HL,0x8000
    LD DE,0x8001
    LD BC,0x1FFF
    LD (HL),0xE5
    LDIR
    LD A,0xA5
    LD (MResidentReady),A
ColdMOff:
    LD BC,PagingGate
    XOR A
    OUT (C),A
    LD B,PageLow >> 8
    LD A,(ColdPages)
    OUT (C),A
    LD B,PageHigh >> 8
    LD A,(ColdPages+1)
    OUT (C),A
    POP AF
    RET PO
    EI
    RET
ColdPages: DW 0

; ColdTape: the tape volume drive into TapeArea, the TPA's top below it, the
; BIOS's hooks to its routines.
ColdTape:
    LD HL,TapeImage
    LD DE,TapeArea
    LD BC,TapeImageEnd-TapeImage
    LDIR
    LD HL,TapeArea+6
    LD (ScbMxtpa),HL
    LD (ScbRealBdos),HL
    LD HL,TapeSelect
    LD (TapeSelectHook),HL
    LD HL,TapeXfer
    LD (TapeXferHook),HL
    RET

; The tape volume drive, assembled for TapeArea and copied there.
TapeDescPage EQU 880         ; TapeVolumeSession.WorkstationDescriptorAddress:
TapeDescRecord EQU 0x8C00    ; page 880 at +0C40, in the record at +0C00
TapeImage:
PHASE TapeArea
    DB 0,0,0,0,0,0
IF CPM39
; CP/M 3.9: the folder shell's FOLD header (../../../../src-library/extended/
; bios-upgrade/folders/folders.layout.inc) at (0006), where the folder tools
; look: the BDOS entry, the CCP and the warm boot (both a warm boot: the BOOT
; block loads the shell), "FOLD" and the ABI, where the BDOS jump's target
; is, and the map and path in the stub.
    JP SystemEntry
    JP 0x0000
    JP 0xD303
    DB "FOLD",1
    DW TapeArea+7
    DW 0
    DW FolderMapAt
    DW FolderPathAt
ELSE
    JP SystemEntry           ; TapeArea+6: page zero's and @MXTPA's BDOS entry
ENDIF
; TapeSelect: SELDSK of drive C. HL = the tape DPH when the descriptor names
; drive C, its DPB sized from the volume (DSM = 4 KiB blocks - 1; EXM 3 below
; 256 blocks, else 1); else 0.
TapeSelect:
    CALL TapeLook
    JR NZ,TapeNone
    LD HL,(TapeDesc+4)
    DEC HL
    LD (TapeDpb+5),HL
    LD A,H
    OR A
    LD A,1
    JR NZ,TapeExm
    LD A,3
TapeExm:
    LD (TapeDpb+4),A
    LD A,C
    LD (CurrentDrive),A
    LD HL,TapeDph
    RET
TapeNone:
    LD HL,0
    RET
; TapeXfer: READ/WRITE of CurrentDrive, B = 1 read, 2 write. The volume must
; still be mounted there; a write to a protected one answers 2 (read-only).
TapeXfer:
    LD A,(CurrentDrive)
    LD C,A
    PUSH BC
    CALL TapeLook
    POP BC
    JR NZ,TapeError
    LD A,B
    CP 2
    JR NZ,TapeGo
    LD A,(TapeDesc+7)
    OR A
    LD A,2
    RET NZ
TapeGo:
    LD HL,(TapeDesc+2)
    JP BiosPaged
TapeError:
    LD A,1
    RET
; TapeLook: the descriptor (20 bytes at page 880 +0C40) into TapeDesc. Z when
; it is valid and names drive C. Keeps C.
TapeLook:
    PUSH BC
    XOR A
    LD DE,TapeDescPage
    LD HL,TapeDescRecord
    CALL BiosMove
    POP BC
    OR A
    RET NZ
    LD HL,(BiosMBuffer)
    LD DE,0x40
    ADD HL,DE
    LD DE,TapeDesc
    PUSH BC
    LD BC,8
    LDIR
    POP BC
    LD A,(TapeDesc)
    CP 1
    RET NZ
    LD A,(TapeDesc+6)
    CP C
    RET
TapeDesc: DEFS 8,0
; The DPH: no XLT, scratch, media flag, DPB, CSV, ALV, M:'s directory and
; data BCBs (both drives have 128-byte records), no hash.
TapeDph:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW TapeDpb,TapeCsv,TapeAlv,BcbDirM,BcbDataM,0xFFFF
    DB 0
; SPT 128 (a page a track), BSH 5 / BLM 31, EXM and DSM set at select,
; DRM 255, AL0 0xC0 (two directory blocks), CKS 64 (a removable volume, its
; directory checked), OFF 0, 128-byte physical records.
TapeDpb:
    DW 128
    DB 5,31,1
    DW 0,255
    DB 0xC0,0
    DW 64,0
    DB 0,0
; Up to 1024 blocks (the 4 MiB tape reservation): (DSM/4)+2 bytes.
TapeCsv: DEFS 64,0
TapeAlv: DEFS 257,0
DEPHASE
TapeImageEnd:
ASSERT TapeImageEnd-TapeImage <= 0x200

INCLUDE "../../../../src-library/extended/bios-upgrade/v2/vga.inc"
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/vga.set.inc"
INCLUDE "../../../../src-library/extended/bios-upgrade/workstation/ws.vga.inc"
IF CPM39
; ColdCpm39: CP/M 3.9's page (cpm39.sys.asm), which the image carries at
; BdosPageBase, into BdosPage a record at a time through ColdBounce (the window
; hides BdosPageBase while the page is in), and the BIOS's CONOUT through the
; stub's hook, where paged RAM answers (M:'s gate is open). Without it the stub
; is left out: page zero's entry jumps straight to the BDOS.
ColdCpm39:
    LD A,(MResidentReady)
    CP 0xA5
    JR Z,ColdPage
    LD HL,BdosEntry
    LD (SystemEntry+1),HL
    RET
ColdPage:
    LD A,I
    JP PE,ColdPageIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
ColdPageIff:
    PUSH AF
    DI
    LD BC,PageLow
    IN A,(C)
    LD (ColdPages),A
    LD B,PageHigh >> 8
    IN A,(C)
    LD (ColdPages+1),A
    LD HL,BdosPageBase
ColdPageRecord:
    PUSH HL
    LD DE,ColdBounce
    LD BC,128
    LDIR
    LD BC,PageHigh
    XOR A
    OUT (C),A
    LD B,PageLow >> 8
    LD A,BdosPage & 0xFF
    OUT (C),A
    LD B,PageHigh >> 8
    LD A,BdosPage >> 8
    OUT (C),A
    LD B,PagingGate >> 8
    LD A,1
    OUT (C),A
    POP DE
    PUSH DE
    LD HL,ColdBounce
    LD BC,128
    LDIR
    LD BC,PagingGate
    XOR A
    OUT (C),A
    POP HL
    LD DE,128
    ADD HL,DE
    LD DE,BdosPageBase+PageRecords*128
    OR A
    SBC HL,DE
    ADD HL,DE
    JR C,ColdPageRecord
    LD BC,PageHigh
    XOR A
    OUT (C),A
    LD B,PageLow >> 8
    LD A,(ColdPages)
    OUT (C),A
    LD B,PageHigh >> 8
    LD A,(ColdPages+1)
    OUT (C),A
    LD HL,(0xD30D)
    LD (StubConVectorAt),HL
    LD HL,StubConHookAt
    LD (0xD30D),HL
    POP AF
    RET PO
    EI
    RET
ColdBounce: DEFS 128,0
INCLUDE "cpm39.layout.inc"
ENDIF
    DEFS 64,0
ColdStack:
ASSERT $ <= 0x8000
