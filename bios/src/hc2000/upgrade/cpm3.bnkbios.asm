; Banked CP/M 3 BIOS for the banked profile (hc2000-v2-banked-cpm3-v1): two
; 64 KiB banks selected by port 8F (00/01 select, FF = the base RAM the reset
; loader fills), common RAM C000-DFFF, the console ROM at E000-FFFF in every
; bank. Linked by Cpm3BankedSystemBuilder with DRI's RESBDOS3 at C000 (SCB at
; C59C) and BNKBDOS3 at 9200 in bank 0; bank 1 is the TPA, 0100-BFFF.
;
; Placement. Every routine is in common, so it runs whichever bank is selected:
; the console (ROM), the bank functions, READ/WRITE (they select the SETBNK bank
; around the disk transfer), the boot code. The disk parameter data the banked
; BDOS walks in bank 0 (DPHs, ALVs, the directory BCB list and buffer) is
; bank-0 data at 7800; the hash tables and D:'s allocation vector are bank 0
; too, below it. The drive table DRVTBL returns and the DPBs are in common,
; where DRI's sample BIOS keeps them (@dtbl in CSEG; "DPB must be resident"),
; so a program in the TPA bank reads the table and the DPB BDOS 31 returns
; (SYSINFO lists the drives and the current drive's size from them). D: takes 8 MiB or 512 MiB media: SELDSK
; picks its DPB from the sector count the device identifies.
; The data buffer and its BCB are in common: this BIOS has no interbank move
; (XMOVE is a RET, like DRI's sample), and the BDOS moves a data buffer to the
; TPA directly only when it is at or above the common base (SCB+5Dh).
;
; Loading. The C:-boot loader installs 7800-DAFF and DBA0-DEFF into the base
; RAM (selector FF) and enters D300. The cold boot copies the staged bank-0
; half, base 7800-BFFF, into bank 0 through a bounce buffer in common, then
; selects the TPA bank, writes page zero and loads CCP.COM from C: through the
; BDOS. The console ROM must already be initialized, as for the nonbanked boot.
INCLUDE "time/time.inc"

BankPort    EQU 0x8F
SystemBank  EQU 0
TpaBank     EQU 1
BaseRam     EQU 0xFF
StageBase   EQU 0x7800       ; staged bank-0 half: 7800-BFFF
CommonBase  EQU 0xC000
ScbBase     EQU 0xC59C       ; RESBDOS3 at C000: the SCB is at offset 59Ch
ScbMxtpa    EQU ScbBase+0x62
ScbDate     EQU ScbBase+0x58
ScbHour     EQU ScbBase+0x5A
ScbMin      EQU ScbBase+0x5B
ScbSec      EQU ScbBase+0x5C
Bdos        EQU 0x0005
Ccp         EQU 0x0100

; ---------------------------------------------------------------------------
; Bank 0: the BDOS's disk parameter data (staged at 7800 in the base RAM).
ORG 0x7800
; 25-byte DPHs: XLT, 9 scratch bytes, media flag, DPB, CSV, ALV, DIRBCB and
; DTABCB (banked: list heads), HASH and HBANK (DRI System Guide 3.3.2).
; C-F are permanently mounted (CKS=8000): no CSV.
DphC:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvC,DirBcbHead,DataBcbHead,HashC
    DB SystemBank
DphD:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
DphDDpb:
    DW HddDpb,0,AlvD,DirBcbHead,DataBcbHead,HashD
    DB SystemBank
DphE:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvE,DirBcbHead,DataBcbHead,HashE
    DB SystemBank
DphF:
    DW 0
    DB 0,0,0,0,0,0,0,0,0,0
    DW HddDpb,0,AlvF,DirBcbHead,DataBcbHead,HashF
    DB SystemBank
; Banked BCBs, 15 bytes: DRV, REC# (3), PEND, SEQ, TRACK, SECTOR, BUFFAD,
; BANK, LINK. Each list head is the address of the first BCB.
DirBcbHead:  DW DirBcb
DataBcbHead: DW DataBcb
DirBcb:
    DB 0xFF,0,0,0,0,0
    DW 0,0,DirBuf
    DB SystemBank
    DW 0
DataBcb:
    DB 0xFF,0,0,0,0,0
    DW 0,0,DataBuf
    DB SystemBank
    DW 0
; Allocation vectors: (DSM/4)+2 bytes (double-bit, as every banked system).
AlvC: DEFS 129,0
AlvE: DEFS 129,0
AlvF: DEFS 129,0
DirBuf: DEFS 512,0
; A: and B:, the ROM's cpm-hc80 floppies: their DPHs, CSVs (removable: the
; BDOS checks the directory, CKS=32) and allocation vectors (DSM=351, double-
; bit: 89 bytes); no hash table. The DPB, the skew table and the transfer are
; in common (FloppyDpb, below the vectors).
DphA:
    DW FloppyXlt
    DB 0,0,0,0,0,0,0,0,0,0
    DW FloppyDpb,CsvA,AlvA,DirBcbHead,DataBcbHead,0xFFFF
    DB SystemBank
DphB:
    DW FloppyXlt
    DB 0,0,0,0,0,0,0,0,0,0
    DW FloppyDpb,CsvB,AlvB,DirBcbHead,DataBcbHead,0xFFFF
    DB SystemBank
CsvA: DEFS 32,0
CsvB: DEFS 32,0
AlvA: DEFS 89,0
AlvB: DEFS 89,0
ASSERT $ <= 0x9200
; Hash tables, 4*(DRM+1) bytes per drive, and D:'s 512 MiB allocation vector,
; (DSM/4)+2 bytes, in bank 0 and not staged: the BDOS builds each when it logs
; the drive in.
HashD EQU 0x0100
AlvD  EQU HashD+4*2048
HashC EQU AlvD+(32767/4)+2
HashE EQU HashC+2048
HashF EQU HashE+2048
ASSERT HashF+2048 <= StageBase

; ---------------------------------------------------------------------------
; Common, below the vectors: buffers, disk state and the boot code.
ORG 0xC600
; The data buffer, one physical sector; the cold boot's bounce buffer before.
DataBuf: DEFS 512,0
IdentifyBuffer: DEFS 512,0
; Device-owned descriptor for the block-disk port, read at the doorbell in
; whichever bank is selected, so it is in common.
Descriptor: DB 2,0,0,0
    DEFS 12,0
Generations: DEFS 20,0
TimeBuffer: DEFS 8,0
CurrentTrack:  DW 0
CurrentSector: DW 0
CurrentDma:    DW 0x0080
CurrentDrive:  DB 0xFF
CurrentBank:   DB SystemBank
DmaBank:       DB SystemBank
NextDma:       DW 0
; The drive table: a DPH address per drive A-P, 0 for a drive the BIOS does not
; serve. A: and B: are the floppies, C-F the HDD slots; M: is not served.
DriveTable:
    DW DphA,DphB,DphC,DphD,DphE,DphF,0,0
    DW 0,0,0,0,0,0,0,0
; The disk parameter blocks are in common too: BDOS 31 hands a program in the
; TPA bank the DPB's address ("DPB must be resident", DRI's sample BIOS).
; 256 logical records/track, 16 KiB blocks, one directory block.
HddDpb:
    DW 256
    DB 7,127,7
    DW 511,511
    DB 0x80,0
    DW 0x8000,0
    DB 2,3
; 512 MiB (D: only): 16 KiB blocks, DSM 32767, 2048 directory entries in four
; blocks, 16384 tracks of 256 records.
BigDpb:
    DW 256
    DB 7,127,7
    DW 32767,2047
    DB 0xF0,0
    DW 0x8000,0
    DB 2,3
; CP/M FCB drive codes are 1-based: 3 is C:, the system drive.
FcbTemplate: DB 3,"CCP     COM"
    DEFS 24,0
Fcb: DEFS 36,0
    DEFS 96,0
BootStack:

; Cold boot, continued from the D300 vector.
ColdBoot:
    LD SP,BootStack
    ; Copy the staged bank-0 half (7800-BFFF of the base RAM) into bank 0,
    ; one page at a time through the bounce buffer in common.
    LD HL,StageBase
StageLoop:
    PUSH HL
    LD A,BaseRam
    OUT (BankPort),A
    LD DE,DataBuf
    LD BC,256
    LDIR
    POP DE
    PUSH DE
    LD A,SystemBank
    OUT (BankPort),A
    LD HL,DataBuf
    LD BC,256
    LDIR
    POP HL
    INC H
    LD A,H
    CP CommonBase >> 8
    JR NZ,StageLoop
    LD A,SystemBank
    CALL Selmem
    JR LoadCcp

; Warm boot: the TPA bank, page zero and a fresh CCP from C:.
WarmBoot:
    LD SP,BootStack
LoadCcp:
    LD A,TpaBank
    CALL Selmem
    LD A,0xC3
    LD (0),A
    LD (5),A
    LD HL,BiosVectors+3
    LD (1),HL
    LD HL,(ScbMxtpa)
    LD (6),HL
    ; Reset the whole FCB on every boot, including BDOS-updated fields.
    LD HL,FcbTemplate
    LD DE,Fcb
    LD BC,36
    LDIR
    LD DE,Fcb
    LD C,15
    CALL Bdos
    INC A
    JP Z,CcpFailure
    LD DE,1
    LD C,44
    CALL Bdos
    LD HL,Ccp
    LD (NextDma),HL
CcpReadLoop:
    LD DE,(NextDma)
    LD C,26
    CALL Bdos
    LD DE,Fcb
    LD C,20
    CALL Bdos
    OR A
    JR Z,CcpReadOk
    CP 1                     ; sequential EOF, not a disk error
    JP NZ,CcpFailure
    LD HL,(NextDma)
    LD DE,Ccp
    OR A
    SBC HL,DE
    JP Z,CcpFailure          ; an empty CCP is not executable
    LD DE,0x0080
    LD C,26
    CALL Bdos
    JP Ccp
CcpReadOk:
    LD HL,(NextDma)
    LD DE,128
    ADD HL,DE
    LD (NextDma),HL
    LD A,H
    CP 0x40                  ; CCP.COM is 3 KiB; never read past 4000
    JR C,CcpReadLoop
CcpFailure:
    ; No usable CCP: retry after a short delay instead of halting, so the
    ; machine boots as soon as the drive has one.
    LD B,0x80
CcpFailDelay:
    DJNZ CcpFailDelay
    JP WarmBoot

; Shared by SELDSK and READ/WRITE.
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
ASSERT $ <= 0xD300

; ---------------------------------------------------------------------------
; Common: the 33-entry jump vector (the 0xFF page of both BDOS parts).
ORG 0xD300
BiosVectors:
    JP ColdBoot
    JP WarmBoot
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

; ROM table in bios/src/hc2000/v2/cpm.asm: status returns A=00/FF, input
; returns A, output takes C. The ROM is mapped in every bank.
Const:
    JP 0xE003
Conin:
    JP 0xE006
Conout:
    JP 0xE009
; No printer/auxiliary device: status not ready, input CP/M EOF, output
; discarded (these calls have no error ABI).
List:
Auxout:
    RET
Auxin:
    LD A,0x1A
    RET
Listst:
Auxist:
Auxost:
    XOR A
    RET
Conost:
    LD A,0xFF
    RET

; SELMEM: select the bank in A. BC, DE and HL are preserved: the resident
; BDOS calls MOVE right after it.
Selmem:
    LD (CurrentBank),A
    OUT (BankPort),A
    RET
; SETBNK: the bank the next READ or WRITE transfers into or from.
Setbnk:
    LD (DmaBank),A
    RET
; XMOVE: no interbank moves (DRI's sample BIOS does the same); the data
; buffer is in common, so the BDOS never needs one.
Xmove:
Userf:
Reserv1:
Reserv2:
    RET
; MOVE: HL destination, DE source, BC count, in the selected bank or common;
; both pointers advance. BC=0 would copy 64K.
Move:
    LD A,B
    OR C
    RET Z
    EX DE,HL
    LDIR
    EX DE,HL
    RET

; Remember full 16-bit values for the next transfer. HOME sets track zero.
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

; SELDSK: C-F are the fixed 8 MiB slots; every other drive is absent. Called
; by the banked BDOS in bank 0, where the DPHs are.
Seldsk:
    LD A,0xFF
    LD (CurrentDrive),A
    LD A,C
    CP 2
    JP C,SelectFloppy        ; A: and B:: their media is found at the first transfer
    CP 6
    JP NC,SelAbsent
    LD (Descriptor+2),A
    ; Identify on every selection, but never replace a pinned generation.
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
    ; Media size: 8 MiB (4000h sectors) on any drive, 512 MiB (100000h) on D:.
    LD HL,(IdentifyBuffer+2)
    LD A,H
    OR A
    JP NZ,SelAbsent
    LD A,L
    CP 0x10
    JR Z,SelBig
    OR A
    JP NZ,SelAbsent
    LD HL,(IdentifyBuffer)
    LD A,L
    OR A
    JP NZ,SelAbsent
    LD A,H
    CP 0x40
    JP NZ,SelAbsent
    LD HL,HddDpb
    JR SelSized
SelBig:
    LD HL,(IdentifyBuffer)
    LD A,H
    OR L
    JP NZ,SelAbsent
    LD A,(Descriptor+2)
    CP 3
    JP NZ,SelAbsent
    LD HL,BigDpb
SelSized:
    LD A,(Descriptor+2)
    CP 3
    JR NZ,SelSizeDone
    LD (DphDDpb),HL
SelSizeDone:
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
SelectFloppy:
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
SelAbsent:
    LD HL,0
    RET

; READ and WRITE: one physical sector of the selected HDD slot, into or from
; the DMA address in the SETBNK bank. The selected bank comes back afterwards.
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
    CP 6
    JP NC,IoError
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
    ; The whole 512-byte transfer stays below the BIOS vectors at D300.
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
    ; The device reads and writes the DMA through the CPU's view of memory:
    ; map the transfer bank for the doorbell, then give the caller its bank.
    LD A,(DmaBank)
    OUT (BankPort),A
    CALL Doorbell
    LD B,A
    LD A,(CurrentBank)
    OUT (BankPort),A
    LD A,B
    JP TransferResult
IoError:
    LD A,1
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
; No character device table and no write cache. MULTIO: the BDOS calls READ
; or WRITE once per physical sector.
Devtbl:
    LD HL,0
    RET
Drvtbl:
    LD HL,DriveTable
    RET
Devini:
    LD A,0xFF
    RET
Multio:
    RET
Flush:
    XOR A
    RET

; TIME (SG 3.4.26): C=0 updates the SCB date and BCD time from the host
; clock port 709D; C=0FFH (the BDOS set the SCB fields) is accepted and
; ignored, since the host clock is read-only. HL and DE are restored.
Time:
    PUSH HL
    PUSH DE
    LD A,C
    CP 0xFF
    JR Z,TimeExit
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
    LD (ScbDate),HL
    LD A,(TimeBuffer+4)
    CALL ByteToBcd
    LD (ScbHour),A
    LD A,(TimeBuffer+5)
    CALL ByteToBcd
    LD (ScbMin),A
    LD A,(TimeBuffer+6)
    CALL ByteToBcd
    LD (ScbSec),A
TimeExit:
    POP DE
    POP HL
    RET

; Translate the receiver's write-protected status to the CP/M WRITE ABI.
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
; system's), skewed as the ROM's CP/M 2.2 writes them, so a disk from either
; system reads in the other. In common: BDOS 31 hands programs the DPB.
FloppyDpb:
    DW 36
    DB 4,15,0
    DW 351,127
    DB 0xC0,0
    DW 32,4
    DB 2,3
FloppyXlt:
    DB 1,3,5,7,9,2,4,6,8
; The block disk port's floppy descriptor, in common like the HDD's: 1, the
; drive (0 A:, 1 B:), the cylinder, the side, the sector's ID (R), the DMA,
; 0. The operation is the doorbell's value: 1 read, 2 write.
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
    ; The whole sector below the BIOS vectors, as for C-F.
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
    ; The port moves the DMA through the CPU's view: the transfer bank mapped
    ; for the doorbell, then the caller's bank back.
    LD A,(DmaBank)
    OUT (BankPort),A
    LD BC,0x0089
    LD A,(Descriptor+1)
    OUT (C),A
    IN A,(C)
    LD B,A
    LD A,(CurrentBank)
    OUT (BankPort),A
    LD A,B
    JP TransferResult
; The console ROM keeps its state at DB00-DB9F and from DF00 up.
ASSERT $ <= 0xDB00

ORG 0xDBA0
TIME_CODE
ASSERT $ <= 0xDF00
