; Experimental nonbanked CP/M 3 BIOS fragment; system integration still required.
; D300h is a provisional test origin; no loader or SPR is supplied.
; The system builder includes cpm3.boot.asm at D9C0h (BootBlock), above this
; BIOS's code and below its clock record, and cpm3.buf.asm at A900h.
; Console requires the HC2000 CP/M ROM mapped at E000h and initialized by
; its E000h entry. It uses RAM at DB00h/DF00h and changes interrupt state.
INCLUDE "time/time.inc"
INCLUDE "cpm3.time-override.inc"
INCLUDE "cpm3.layout.inc"
; The resident BOOT block (cpm3.boot.asm): cold boot at +0, warm boot at +3.
BootBlock EQU 0xD9C0
; The X2 card's data port: a console byte is one OUT while no frame is open.
VgaData EQU 0x769D
; The cold start (cpm3.cold.asm) in the payload the C:-boot loader installs:
; it sets the character devices up, points the BOOT jump back at the BOOT
; block and goes on there. It runs once; the TPA is overwritten after.
ColdStart EQU 0x7800
ORG 0xD300
    JP ColdStart
    JP BootBlock+3
    JP Const
    JP Conin
    JP Conout
    JP List
    JP Auxout
    JP Auxin
    JP Home
    JP Seldsk
    JP Settrk
    JP Setsec
    JP Setdma
    JP Read
    JP Write
    JP Listst
    JP Sectrn
    JP Conost
    JP Auxist
    JP Auxost
    JP Devtbl
    JP Devini
    JP Drvtbl
    JP Multio
    JP Flush
    JP Move
    JP Time
    JP Selmem
    JP Setbnk
    JP Xmove
    JP Userf
    JP Reserv1
    JP Reserv2

; The house signature, right after the 33 vectors at a fixed address: a
; program that reaches the HC2000's ports reads it by memory before any port
; (x6.client.inc's x6_machine), as it reads the stock CP/M 2.2 BIOS's
; warm-boot text at D3AE.
BiosSignature:
    DB "HC2000 CP/M 3$"
ASSERT BiosSignature == 0xD363
; The cold start's interface, at fixed addresses after the signature: the
; cold start (cpm3.cold.asm) and the tape volume drive it installs on the
; workstation name these. The M: gate, set to 0xA5 once the cold start has
; found the paged RAM and emptied M:'s directory; the two hooks for a drive
; this BIOS does not serve itself (absent until the cold start installs the
; tape volume drive's); the current drive; the paged-drive transfer from a
; first page; the record mover and its bounce buffer.
MResidentReady: DB 0
ASSERT MResidentReady == 0xD371
TapeSelectHook: DW SelAbsent
TapeXferHook:   DW IoError
CurrentDrive:   DB 0xFF
ASSERT CurrentDrive == 0xD376
    JP MPagedTransfer
    JP MTransfer
    DW MBuffer
ASSERT $ == 0xD37F

; ROM table in bios/src/hc2000/v2/cpm.asm: status returns A=00/FF,
; input returns A, output takes C. ROM must already be initialized.
; The character devices (DEVTBL, System Guide 3.4.2): 0 CRT, the HC screen
; and keyboard through the console ROM; 1 VGA, the X2 card's own text console,
; output only: one OUT to its data port per character (hc2000-v2-vga-card).
; CONOUT and LIST send the character to every device the SCB's @COVEC or
; @LOVEC selects (bit 15 device 0, bit 14 device 1), as DRI's BIOS does; the
; cold start (cpm3.cold.asm) selects them and DEVICE changes them. Console
; input is the keyboard. No auxiliary device.
Const:
    JP 0xE003
Conin:
    JP 0xE006
Conout:
ScbWord_Covec:
    LD HL,(ScbCovec)
    JR OutScan
List:
ScbWord_Lovec:
    LD HL,(ScbLovec)
OutScan:
    BIT 6,H
    JR Z,OutCrt
    LD A,C
    PUSH BC
    LD BC,VgaData
    OUT (C),A
    POP BC
OutCrt:
    BIT 7,H
    RET Z
    JP 0xE009
; Both devices are always ready for output; with no list device selected the
; list is not ready.
Listst:
ScbWord_LovecSt:
    LD HL,(ScbLovec)
    LD A,H
    OR L
    RET Z
Conost:
    LD A,0xFF
    RET
Auxout:
    RET
Auxin:
    LD A,0x1A
    RET
Auxist:
Auxost:
    XOR A
    RET
; Remember full 16-bit values for the next transfer.  HOME sets track zero.
; HDD transfers are physical 512-byte sectors.
Home:
    LD BC,0
Settrk:
    LD (CurrentTrack),BC
    RET
Setsec:
    LD (CurrentSector),BC
    RET
Setdma:
    LD (CurrentDma),BC
    RET
Seldsk:
    LD A,0xFF
    LD (CurrentDrive),A
    LD A,C
    CP 2
    JP C,SelectDrive         ; A: and B:, the floppies: their media is found at the first transfer
    CP 12
    JP Z,SelectM
    CP 6
    JP NC,SelOther
    ; (DSM/4)+2 must fit within 129 ALV bytes: DSM <= 511.
    ; C still holds the requested drive; inspect the static C-F DPB before
    ; identifying or selecting the device.
    LD A,(HddDpb+6)
    CP 2
    JP NC,SelAbsent
    LD A,C
    LD (Descriptor+2),A
    ; Identify even on later selections, but never replace a pinned generation.
    CALL ClearDescriptor
    LD A,3
    LD (Descriptor+1),A
    LD HL,IdentifyBuffer
    LD (Descriptor+8),HL
    CALL Doorbell
    OR A
    JP NZ,SelAbsent
    LD A,(IdentifyBuffer+8)
    AND 1
    JP Z,SelAbsent
    CALL GenerationAddress
    LD A,(HL)
    OR A
    JR NZ,CompareGeneration
    LD (HL),1
    INC HL
    EX DE,HL
    LD HL,IdentifyBuffer+4
    LD BC,4
    LDIR
    JR SelectReady
CompareGeneration:
    INC HL
    LD DE,IdentifyBuffer+4
    LD B,4
CompareLoop:
    LD A,(DE)
    CP (HL)
    JP NZ,SelAbsent
    INC DE
    INC HL
    DJNZ CompareLoop
SelectReady:
    LD A,(Descriptor+2)
    LD (CurrentDrive),A
SelectDrive:
    LD (CurrentDrive),A
    LD C,A
    LD B,0
    LD HL,DriveTable
    ADD HL,BC
    ADD HL,BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET
; M requires exclusive pages 0..511 and the MBuffer bounce record (in this
; BIOS, outside the TPA and the 8000-BFFF window): the paged RAM's first 8 MiB,
; M:'s pages on the CP/M 2.2 workstation too. The cold start sets
; MResidentReady on the CP/M 3 workstation, whose paged RAM answers; the
; 64K CP/M 3 machine has none and M: stays absent.
; Gate readback rejects machines without the paging base view.
SelectM:
    LD A,(MResidentReady)
    CP 0xA5
    JP NZ,SelAbsent
    LD BC,0x7CFD
    IN A,(C)
    CP 0x40
    JP NZ,SelAbsent
    LD A,12
    JP SelectDrive
SelAbsent:
    LD HL,0
    RET
; HL points to the drive's valid byte followed by four generation bytes.
GenerationAddress:
    LD A,(Descriptor+2)
    SUB 2
    LD E,A
    LD D,0
    LD H,D
    LD L,E
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,Generations
    ADD HL,DE
    RET
ClearDescriptor:
    ; Preserve drive, clear all reserved fields, LBA, DMA and generation.
    XOR A
    LD (Descriptor+3),A
    LD HL,Descriptor+4
    LD B,12
ClearLoop:
    LD (HL),A
    INC HL
    DJNZ ClearLoop
    RET
Doorbell:
    ; HDD-enabled ports decode all 16 bits; OUT (n),A uses A as the high byte.
    LD BC,0x0081
    LD A,Descriptor & 0xFF
    OUT (C),A
    LD BC,0x0083
    LD A,Descriptor >> 8
    OUT (C),A
    LD BC,0x0089
    LD A,1
    OUT (C),A
    IN A,(C)
    RET
Read:
    LD A,1
    JR Transfer
Write:
    LD A,2
Transfer:
    LD (Descriptor+1),A
    LD A,(CurrentDrive)
    CP 2
    JP C,FloppyTransfer
    CP 12
    JP Z,MDriveTransfer
    CP 6
    JP NC,XferOther
    LD (Descriptor+2),A
    LD HL,(CurrentTrack)
    LD A,H
    CP 0x40
    JP NC,IoError
    LD HL,(CurrentSector)
    LD A,H
    OR A
    JP NZ,IoError
    LD A,L
    CP 64
    JP NC,IoError
    ; Restrict the whole 512-byte transfer below the protected BIOS at D300.
    LD HL,(CurrentDma)
    LD DE,0xD101
    OR A
    SBC HL,DE
    JP NC,IoError
    CALL ClearDescriptor
    LD HL,(CurrentDma)
    LD (Descriptor+8),HL
    ; Shift the 16-bit track into A:HL, retaining the upper four bits.
    LD HL,(CurrentTrack)
    XOR A
    ADD HL,HL
    ADC A,A
    ADD HL,HL
    ADC A,A
    ADD HL,HL
    ADC A,A
    ADD HL,HL
    ADC A,A
    ADD HL,HL
    ADC A,A
    ADD HL,HL
    ADC A,A
    LD (Descriptor+6),A
    LD DE,(CurrentSector)
    ADD HL,DE
    LD (Descriptor+4),HL
    CALL GenerationAddress
    LD A,(HL)
    OR A
    JR Z,IoError
    INC HL
    LD DE,Descriptor+12
    LD BC,4
    LDIR
    CALL Doorbell
    JP TransferResult
IoError:
    LD A,1
    RET
 ; M: one track is one page, and each sector is one 128-byte record.
; The caller must supply a stack outside 7800-BFFF with room for BIOS calls;
; The paged copy switches to its own stack on the BIOS page.
MDriveTransfer:
    LD HL,0
; MPagedTransfer: the same for a drive whose pages start at page HL (the tape
; volume), track n in page HL + n.
MPagedTransfer:
    LD (MBase),HL
    LD BC,0x7CFD
    IN A,(C)
    CP 0x40
    JP NZ,IoError
    LD HL,(CurrentTrack)
    LD A,H
    CP 2
    JP NC,IoError
    LD DE,(MBase)
    ADD HL,DE
    EX DE,HL
    LD HL,(CurrentSector)
    LD A,H
    OR A
    JP NZ,IoError
    LD A,L
    CP 128
    JP NC,IoError
    RRCA
    AND 0x80
    LD C,A
    LD A,L
    SRL A
    OR 0x80
    LD H,A
    LD L,C
    ; Preserve page and mapped address while validating/staging the DMA.
    PUSH DE
    PUSH HL
    LD HL,(CurrentDma)
    ; DMA must not overlap the protected BIOS, or wrap. The record is staged
    ; through MBuffer, in the BIOS above the window, so any DMA below works.
    LD DE,0xD281
    OR A
    SBC HL,DE
    JR NC,MDmaError
MDmaReady:
    LD A,(Descriptor+1)
    CP 2
    JR NZ,MCall
    LD HL,(CurrentDma)
    LD DE,MBuffer
    LD BC,128
    LDIR
MCall:
    POP HL
    POP DE
    LD A,(Descriptor+1)
    DEC A
    CALL MTransfer
    OR A
    JP NZ,IoError
    LD A,(Descriptor+1)
    CP 1
    JR NZ,MDone
    LD HL,MBuffer
    LD DE,(CurrentDma)
    LD BC,128
    LDIR
MDone:
    XOR A
    RET
MDmaError:
    POP HL
    POP DE
    JP IoError
; No write cache.
Flush:
    XOR A
    RET
; BC is the sector, DE is a translation table or zero for identity.
Sectrn:
    LD A,D
    OR E
    JR Z,SectIdentity
    LD H,D
    LD L,E
    ADD HL,BC
    LD L,(HL)
    LD H,0
    RET
SectIdentity:
    LD H,B
    LD L,C
    RET
; No device table or device initialization implemented.
Devtbl:
    LD HL,DeviceTable
    RET
Drvtbl:
    LD HL,DriveTable
    RET
Devini:
    LD A,0xFF
    RET
; The BDOS calls READ or WRITE once for each physical sector. No batching.
Multio:
    RET
; CP/M MOVE: HL destination, DE source, BC count; both pointers advance.
; LDIR expects the reverse register order, and BC=0 would copy 64K.
Move:
    LD A,B
    OR C
    RET Z
    EX DE,HL
    LDIR
    EX DE,HL
    RET
; CP/M 3 TIME (SG 3.4.26): C=0 updates the SCB date and BCD time fields from
; the host clock port 709D; C=0FFH means the BDOS has set the SCB fields from
; SET DATE AND TIME (104). The host clock is read-only, so a set clock is kept
; in the volatile override record (cpm3.time-override.inc): while its flag is
; set, C=0 returns the stored guest clock; a cold boot loads it cleared. HL and DE
; are restored on every exit.
; These placeholder SCB stores are labelled so their high-byte image offsets
; can be delivered to the system linker without scanning for FE opcodes.
; The production SCB page and linked relocation are not yet proven.
ScbBase EQU 0xFE00
ScbCovec EQU ScbBase+0x24
ScbLovec EQU ScbBase+0x2A
ScbDate EQU ScbBase+0x58
ScbHour EQU ScbBase+0x5A
ScbMin  EQU ScbBase+0x5B
ScbSec  EQU ScbBase+0x5C
Time:
    PUSH HL
    PUSH DE
    LD A,C
    CP 0xFF
    JR Z,TimeStore
    LD A,(TimeOvFlag)
    OR A
    JR Z,TimeHost
    LD HL,(TimeOvDay)
ScbWord_OvDate:
    LD (ScbDate),HL
    LD A,(TimeOvHour)
ScbWord_OvHour:
    LD (ScbHour),A
    LD A,(TimeOvMin)
ScbWord_OvMin:
    LD (ScbMin),A
    LD A,(TimeOvSec)
ScbWord_OvSec:
    LD (ScbSec),A
    JR TimeExit
TimeHost:
    LD HL,TimeBuffer
    CALL TimeRead
    JR C,TimeExit
    ; buffer: +0/+1 year little-endian, +2 month, +3 day, +4 hour, +5 min, +6 sec
    LD A,(TimeBuffer+1)
    LD H,A
    LD A,(TimeBuffer)
    LD L,A
    LD A,(TimeBuffer+2)
    LD D,A
    LD A,(TimeBuffer+3)
    LD E,A
    CALL TimeToCpmDay
    JR C,TimeExit
ScbWord_Date:
    LD (ScbDate),HL
    LD A,(TimeBuffer+4)
    CALL ByteToBcd
ScbWord_Hour:
    LD (ScbHour),A
    LD A,(TimeBuffer+5)
    CALL ByteToBcd
ScbWord_Min:
    LD (ScbMin),A
    LD A,(TimeBuffer+6)
    CALL ByteToBcd
ScbWord_Sec:
    LD (ScbSec),A
    JR TimeExit
TimeStore:
    ; C=0FFH: the BDOS has written the SCB clock fields (SET DATE AND TIME).
    ; Keep them in the override record so the next TIME(C=00H) returns them.
ScbWord_StDate:
    LD HL,(ScbDate)
    LD (TimeOvDay),HL
ScbWord_StHour:
    LD A,(ScbHour)
    LD (TimeOvHour),A
ScbWord_StMin:
    LD A,(ScbMin)
    LD (TimeOvMin),A
ScbWord_StSec:
    LD A,(ScbSec)
    LD (TimeOvSec),A
    LD A,1
    LD (TimeOvFlag),A
TimeExit:
    POP DE
    POP HL
    RET
; Nonbanked build only: these are no-ops, not bank-switching support.
Selmem:
Setbnk:
Xmove:
Userf:
Reserv1:
Reserv2:
    RET

; Disk state.
CurrentTrack:  DW 0
CurrentSector: DW 0
CurrentDma:    DW 0x0080

; C-F are fixed 8 MiB slots. ALVs, BCBs and buffers are manually allocated
; in the system block (cpm3.buf.asm) at A900h, below the BDOS; directory
; hashing is off (HASH=FFFF, to keep the TPA; the banked BIOS hashes in bank
; 0). A: and B: (the floppies) have their DPHs, CSVs and code in the BIOS's
; upper part (after TIME_CODE_LEAN) and their ALVs in the system block, and
; share C-F's buffers and BCBs: their sectors are 512 bytes too.
; Absolute addresses mirrored from cpm3.buf.asm; tests compare both images.
BufDirCDEF  EQU BufBase+9
BufDataCDEF EQU BufDirCDEF+512
BcbDirCDEF  EQU BufDataCDEF+512
BcbDataCDEF EQU BcbDirCDEF+12
AlvC        EQU BcbDataCDEF+12
AlvD        EQU AlvC+129
AlvE        EQU AlvD+129
AlvF        EQU AlvE+129
AlvM        EQU AlvF+129
AlvA        EQU AlvM+257
AlvB        EQU AlvA+89
IF SharedMBuffers
; CP/M 3.9: M: shares C-F's buffers and BCBs (cpm3.layout.inc).
BcbDirM     EQU BcbDirCDEF
BcbDataM    EQU BcbDataCDEF
ELSE
DirBufM     EQU AlvB+89
DataBufM    EQU DirBufM+128
BcbDirM     EQU DataBufM+128
BcbDataM    EQU BcbDirM+12
ENDIF
; DEVTBL: six-character name, mode (1 input, 2 output), baud (0: none).
DeviceTable:
    DB "CRT   ",3,0
    DB "VGA   ",2,0
    DB 0
DriveTable:
    DW DphA,DphB,DphC,DphD,DphE,DphF,0,0
    DW 0,0,0,0,DphM,0,0,0
; Each 25-byte DPH: XLT, 9 scratch bytes, media flag, then DPB, CSV, ALV,
; DIRBCB, DTABCB, HASH words and the HBANK byte (DRI System Guide 3.3.2).
; DIRBCB/DTABCB/ALV point at the system block; C-F share the fixed BCBs and
; buffers.
DphC:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvC,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
DphD:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvD,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
DphE:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvE,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
DphF:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvF,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
DphM:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW MDpb,0,AlvM,BcbDirM,BcbDataM,0xFFFF
    DB 0
MDpb:
    DW 128
    DB 6,63,1
    DW 1023,255
    DB 0x80,0
    DW 0,0
    DB 0,0
; 256 logical records/track, 16 KiB blocks, one directory block.
HddDpb:
    DW 256
    DB 7,127,7
    DW 511,511
    DB 0x80,0
    DW 0x8000,0
    DB 2,3
HddDpbEnd:

; Device-owned IDENTIFY DMA and descriptor reside in the BIOS reservation.
; The port writes a 16-byte IDENTIFY reply (sector count, generation, flags;
; BlockDiskPort), but takes a DMA only where 512 bytes are RAM: the bytes after
; the reply's 16 are the BIOS's own and are never written.
Generations: DEFS 20,0
Descriptor: DB 2,0,0,0
    DEFS 12,0
IdentifyBuffer: DEFS 16,0
TimeBuffer: DEFS 8,0
; M: bounce record: one 128-byte record staged between the DMA and the mapped
; page (cpm3.m-transfer.inc), above C000 so the page window never hides it.
MBuffer: DEFS 128,0
BiosEnd:
ASSERT IdentifyBuffer+512 <= BootBlock
; CP/M 3.9's common stub (cpm39.sys.asm) owns Cpm39StubBase (cpm3.layout.inc)
; up to the BOOT block in the 3.9 system; the 3.1 system leaves it zero.
ASSERT BiosEnd <= Cpm39StubBase
; The original console ROM uses DB00 state and a downward stack at DB99.
; The volatile guest-clock override record (cpm3.time-override.inc) sits above
; the data so both the TIME entry and the resident BOOT block can name it by
; one absolute address; the boot volume carries this region, so it starts
; zeroed.
; The resident BOOT block (cpm3.boot.asm) follows the code at BootBlock.
ASSERT $ <= BootBlock
ORG 0xDAF0
TimeOverride: DEFS 6,0
ASSERT TimeOverride == TimeOvFlag
ASSERT $ <= 0xDB00
ORG 0xDBA0
; The clock read and the CP/M day count only: TIME needs nothing else.
TIME_CODE_LEAN

; A drive this BIOS does not serve itself goes to the hook the cold start
; installed (the tape volume drive, on the workstation): SELDSK with C = the
; drive, READ/WRITE with B = 1 read, 2 write. The first page of the paged
; drive in transfer: 0 for M:.
SelOther:
    LD HL,(TapeSelectHook)
    JP (HL)
XferOther:
    LD A,(Descriptor+1)
    LD B,A
    LD HL,(TapeXferHook)
    JP (HL)
MBase: DW 0

; Translate either receiver's write-protected status to the CP/M WRITE ABI.
; All other receiver failures remain physical errors.
TransferResult:
    OR A
    RET Z
    CP 8
    JP NZ,IoError
    LD A,(Descriptor+1)
    CP 2
    JP NZ,IoError
    LD A,2
    RET

; A: and B:, the ROM's cpm-hc80 floppies (80 cylinders, 2 sides, 9 sectors of
; 512 bytes; CP/M's track counts sides, T = 2C + H, and four of them are the
; system's). Removable: CKS = 32, so the BDOS checks the directory and logs a
; swapped disk in again. The sectors are skewed as the ROM's CP/M 2.2 writes
; them (its table: 1,3,5,7,9,2,4,6,8), so a disk from either system reads in
; the other.
DphA:
    DW FloppyXlt
    DB 0,0,0,0,0,0,0,0,0,0
    DW FloppyDpb,CsvA,AlvA,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
DphB:
    DW FloppyXlt
    DB 0,0,0,0,0,0,0,0,0,0
    DW FloppyDpb,CsvB,AlvB,BcbDirCDEF,BcbDataCDEF,0xFFFF
    DB 0
FloppyDpb:
    DW 36
    DB 4,15,0
    DW 351,127
    DB 0xC0,0
    DW 32,4
    DB 2,3
FloppyXlt:
    DB 1,3,5,7,9,2,4,6,8
CsvA: DEFS 32,0
CsvB: DEFS 32,0
; The block disk port's floppy descriptor: 1, the drive (0 A:, 1 B:), the
; cylinder, the side, the sector's ID (R), the DMA, 0. The operation is the
; doorbell's value: 1 read, 2 write. A missing disk answers 05, a write-
; protected one 08 (TransferResult).
FloppyDesc: DB 1,0,0,0,0,0,0,0
FloppyTransfer:
    LD (FloppyDesc+1),A
    LD HL,(CurrentTrack)
    LD A,H
    OR A
    JP NZ,IoError
    LD A,L
    CP 160
    JP NC,IoError
    SRL A                    ; the cylinder, the side in carry
    LD (FloppyDesc+2),A
    LD A,0
    RLA
    LD (FloppyDesc+3),A
    LD A,(CurrentSector)
    LD (FloppyDesc+4),A
    ; The whole sector below the protected BIOS, as for C-F.
    LD HL,(CurrentDma)
    LD (FloppyDesc+5),HL
    LD DE,0xD101
    OR A
    SBC HL,DE
    JP NC,IoError
    LD BC,0x0081
    LD A,FloppyDesc & 0xFF
    OUT (C),A
    LD BC,0x0083
    LD A,FloppyDesc >> 8
    OUT (C),A
    LD BC,0x0089
    LD A,(Descriptor+1)
    OUT (C),A
    IN A,(C)
    JP TransferResult

INCLUDE "cpm3.m-transfer.inc"
