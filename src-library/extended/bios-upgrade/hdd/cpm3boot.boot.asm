; hc2000-cpm3-boot: the CP/M 3 C:-boot loader. Two segments:
;   body       ORG 0x4800 - assembled at the RAM execution address; the F800
;                          stub LDIR-copies it to 0x4800 and jumps there. It
;                          runs entirely below 7800: the payload it installs
;                          (7800-DAFF, DBA0-DEFF) would overwrite the 2.2
;                          loader's 0x8100 home.
;   stub       ORG 0xF800 - the cold-boot entry in the extended upper ROM.
; The body is spliced into the extended ROM at 0xF870 (Cpm3bootBodyRom) by the
; builder; the verbatim faithful A:-boot body stays at 0xF80E and is
; preserved but not called by this loader.
;
; Behaviour:
;   1. BIOS init (as the faithful body does), own the stack at 0x57FF, drive
;      latch off (A:/B: are never touched).
;   2. Probe C: (BlockDiskPort op 3). Requires 16384 sectors, present.
;   3. Scan the single 16 KiB CP/M 3 directory block (LBA 0..31, 512 entries)
;      in 4 KiB chunks for CPM3IMG.000 U0. The 16-bit allocation block number
;      is at entry+16; file block n lives at LBA 32n.
;   4. Read file block 0 sector 0; validate magic, version, region count,
;      data length, header CRC and the region table against the built-in
;      table (memory ownership: the file's table is never trusted alone).
;   5. Stream the data sectors, copying each byte to its region destination
;      with a running region pointer, accumulating Fletcher16; compare with
;      the header data CRC. Installs 7800-DAFF and DBA0-DEFF only (the linked
;      nonbanked system, decision 449), preserving DB00-DB9F and DF00+.
;   6. Enter the loaded CP/M 3 at D300 (the BIOS ?boot entry); the resident
;      BOOT block at 7800 opens DRI CCP.COM on C: and loads it via the
;      already-resident BDOS.
;   Failure: print a diagnostic and wait for reset. The loader
;   only ever issues probe and read operations: it cannot modify C:.
INCLUDE "cpm3boot.layout.inc"

; ---------------------------------------------------------------- body -----
ORG 0x4800
Cpm3bootBodyStart:
    CALL 0xE000
    DI
    LD SP, Cpm3bootStackTop
    XOR A
    LD C, 0x07
    OUT (C), A
    CALL Cpm3bootProbe
    OR A
    JP NZ, Cpm3bootFailNoMedia
    ; Probe reply: [0..3] sector count == 0x00004000, [8] present (1 WP, 3 RW).
    LD A, (Cpm3bootDma)
    OR A
    JP NZ, Cpm3bootFailNoMedia
    LD A, (Cpm3bootDma + 1)
    CP 0x40
    JP NZ, Cpm3bootFailNoMedia
    LD HL, Cpm3bootDma + 2
    LD A, (HL)
    INC HL
    OR (HL)
    JP NZ, Cpm3bootFailNoMedia
    LD A, (Cpm3bootDma + 8)
    OR A
    JP Z, Cpm3bootFailNoMedia
    LD HL, (Cpm3bootDma + 4)
    LD DE, (Cpm3bootDma + 6)
    LD (Cpm3bootGeneration), HL
    LD (Cpm3bootGeneration + 2), DE
    ; One 16 KiB directory block (LBA 0..31); scan it in 4 KiB chunks of
    ; Cpm3bootDirEntries 32-byte entries, retaining the next LBA across chunks.
    XOR A
    LD (Cpm3bootBlockLba), A
    LD (Cpm3bootBlockLba + 1), A
    LD A, Cpm3bootDirChunks
    LD (Cpm3bootChunkCnt), A
Cpm3bootDirChunkLoop:
    LD HL, Cpm3bootDirBuf
    LD (Cpm3bootBufPtr), HL
    LD A, Cpm3bootDirChunk
    LD (Cpm3bootSectorCnt), A
Cpm3bootDirSector:
    LD HL, (Cpm3bootBlockLba)
    CALL Cpm3bootReadSector
    OR A
    JP NZ, Cpm3bootFailDir
    LD HL, Cpm3bootDma
    LD DE, (Cpm3bootBufPtr)
    LD BC, 0x0200
    LDIR
    LD (Cpm3bootBufPtr), DE
    CALL Cpm3bootLbaInc
    LD A, (Cpm3bootSectorCnt)
    DEC A
    LD (Cpm3bootSectorCnt), A
    OR A
    JR NZ, Cpm3bootDirSector
    ; Find CPM3IMG.000, user 0.
    LD HL, Cpm3bootDirBuf
    LD DE, 0x0020
    LD B, Cpm3bootDirEntries
Cpm3bootFindEntry:
    PUSH HL
    CALL Cpm3bootEntryMatches
    POP HL
    JP Z, Cpm3bootEntryFound
    ADD HL, DE
    DJNZ Cpm3bootFindEntry
    ; The read loop already advanced to the next chunk.
    LD A, (Cpm3bootChunkCnt)
    DEC A
    LD (Cpm3bootChunkCnt), A
    JP NZ, Cpm3bootDirChunkLoop
    JP Cpm3bootFailNoImage
Cpm3bootEntryFound:
    ; Prepared payload uses three consecutive blocks; validate all three.
    LD DE, 16
    ADD HL, DE
    LD E, (HL)
    INC HL
    LD D, (HL)
    INC HL
    LD A, D
    CP 2
    JP NC, Cpm3bootFailBad
    OR E
    JP Z, Cpm3bootFailBad
    LD A, D
    CP 1
    JR NZ, Cpm3bootCheckBlocks
    LD A, E
    CP 254
    JP NC, Cpm3bootFailBad
Cpm3bootCheckBlocks:
    PUSH DE
    INC DE
    LD A, (HL)
    CP E
    JP NZ, Cpm3bootFailBad
    INC HL
    LD A, (HL)
    CP D
    JP NZ, Cpm3bootFailBad
    INC HL
    INC DE
    LD A, (HL)
    CP E
    JP NZ, Cpm3bootFailBad
    INC HL
    LD A, (HL)
    CP D
    JP NZ, Cpm3bootFailBad
    POP HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    LD (Cpm3bootFileLba), HL
    ; File block 0, sector 0: header + region table.
    LD HL, (Cpm3bootFileLba)
    CALL Cpm3bootReadSector
    OR A
    JP NZ, Cpm3bootFailRead
    LD HL, Cpm3bootMagicBytes
    LD DE, Cpm3bootDma
    LD B, 8
Cpm3bootMagicByte:
    LD A, (DE)
    CP (HL)
    JP NZ, Cpm3bootFailBad
    INC DE
    INC HL
    DJNZ Cpm3bootMagicByte
    LD A, (Cpm3bootDma + 8)
    CP Cpm3bootVersion
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDma + 9)
    OR A
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDma + 10)
    CP Cpm3bootRegionCount
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDma + 11)
    OR A
    JP NZ, Cpm3bootFailBad
    ; dataLen u32 == 0x00006660
    LD A, (Cpm3bootDma + 12)
    CP 0x60
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDma + 13)
    CP 0x66
    JP NZ, Cpm3bootFailBad
    LD HL, Cpm3bootDma + 14
    LD A, (HL)
    INC HL
    OR (HL)
    JP NZ, Cpm3bootFailBad
    ; hdrCrc u16 @16 = Fletcher16(bytes 0..15)
    LD DE, 0
    LD HL, Cpm3bootDma
    LD B, 16
Cpm3bootHdrCrcByte:
    LD A, D
    ADD A, (HL)
    LD D, A
    LD A, E
    ADD A, D
    LD E, A
    INC HL
    DJNZ Cpm3bootHdrCrcByte
    LD A, (Cpm3bootDma + 16)
    LD B, A
    LD A, D
    CP B
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDma + 17)
    LD B, A
    LD A, E
    CP B
    JP NZ, Cpm3bootFailBad
    ; dataCrc u16 @18: the target for the streamed data Fletcher.
    LD HL, (Cpm3bootDma + 18)
    LD (Cpm3bootDataCrc), HL
    ; Region table @0x40 must equal the built-in table exactly.
    LD DE, Cpm3bootRegionTable
    LD HL, Cpm3bootDma + Cpm3bootTableOff
    LD B, Cpm3bootRegionCount * 4
Cpm3bootTblByte:
    LD A, (DE)
    CP (HL)
    JP NZ, Cpm3bootFailBad
    INC DE
    INC HL
    DJNZ Cpm3bootTblByte
    ; Data: file blocks 1..2, Cpm3bootDataLen bytes from LBA fileLba+32.
    LD HL, Cpm3bootDataLen
    LD (Cpm3bootDataRem), HL
    XOR A
    LD (Cpm3bootSum1), A
    LD (Cpm3bootSum2), A
    LD (Cpm3bootRegionIdx), A
    LD HL, Cpm3bootRegionTable
    CALL Cpm3bootLoadRegion
    LD HL, (Cpm3bootFileLba)
    LD DE, Cpm3bootSectorsPerBlock
    ADD HL, DE
    LD (Cpm3bootBlockLba), HL
Cpm3bootNextSector:
    LD HL, (Cpm3bootDataRem)
    LD A, L
    OR H
    JP Z, Cpm3bootDataDone
    LD HL, (Cpm3bootBlockLba)
    CALL Cpm3bootReadSector
    OR A
    JP NZ, Cpm3bootFailRead
    LD DE, Cpm3bootDma
    LD BC, 0x0200
    LD (Cpm3bootSectorRem), BC
Cpm3bootSectorLoop:
    LD HL, (Cpm3bootDataRem)
    LD A, L
    OR H
    JP Z, Cpm3bootDataDone
    LD HL, (Cpm3bootCurLen)
    LD A, L
    OR H
    JR NZ, Cpm3bootFletcher
    LD A, (Cpm3bootRegionIdx)
    INC A
    CP Cpm3bootRegionCount
    JP NC, Cpm3bootFailBad
    LD (Cpm3bootRegionIdx), A
    LD HL, Cpm3bootRegionTable
    CALL Cpm3bootLoadRegion
Cpm3bootFletcher:
    LD A, (DE)
    LD (Cpm3bootByte), A
    LD B, A
    LD A, (Cpm3bootSum1)
    ADD A, B
    LD (Cpm3bootSum1), A
    LD B, A
    LD A, (Cpm3bootSum2)
    ADD A, B
    LD (Cpm3bootSum2), A
    LD A, (Cpm3bootByte)
    LD HL, (Cpm3bootCurDest)
    LD (HL), A
    LD A, L
    ADD A, 1
    LD L, A
    LD A, H
    ADC A, 0
    LD H, A
    LD (Cpm3bootCurDest), HL
    LD A, (Cpm3bootCurLen)
    SUB 1
    LD (Cpm3bootCurLen), A
    LD A, (Cpm3bootCurLen + 1)
    SBC A, 0
    LD (Cpm3bootCurLen + 1), A
    LD A, (Cpm3bootDataRem)
    SUB 1
    LD (Cpm3bootDataRem), A
    LD A, (Cpm3bootDataRem + 1)
    SBC A, 0
    LD (Cpm3bootDataRem + 1), A
    INC DE
    LD A, (Cpm3bootSectorRem)
    SUB 1
    LD (Cpm3bootSectorRem), A
    LD A, (Cpm3bootSectorRem + 1)
    SBC A, 0
    LD (Cpm3bootSectorRem + 1), A
    LD HL, (Cpm3bootSectorRem)
    LD A, L
    OR H
    JP NZ, Cpm3bootSectorLoop
    CALL Cpm3bootLbaInc
    JP Cpm3bootNextSector
Cpm3bootDataDone:
    LD A, (Cpm3bootDataCrc)
    LD B, A
    LD A, (Cpm3bootSum1)
    CP B
    JP NZ, Cpm3bootFailBad
    LD A, (Cpm3bootDataCrc + 1)
    LD B, A
    LD A, (Cpm3bootSum2)
    CP B
    JP NZ, Cpm3bootFailBad
    ; Enter the loaded CP/M 3 at the BIOS ?boot entry (D300): the resident
    ; BOOT block at 7800 opens DRI CCP.COM on C: and loads it via the
    ; already-resident BDOS, then enters the CCP. The fresh image carries no
    ; stale console state (the 2.2 loader's snapshot clearing does not apply).
    LD IY, 0xDF00
    EI
    JP Cpm3bootCpmEntry

Cpm3bootProbe:
    LD HL, Cpm3bootDescriptor
    XOR A
    LD C, 16
Cpm3bootProbeZero:
    LD (HL), A
    INC HL
    DEC C
    JR NZ, Cpm3bootProbeZero
    LD A, 2
    LD (Cpm3bootDescriptor), A
    LD A, Cpm3bootProbeOp
    LD (Cpm3bootDescriptor + 1), A
    LD A, Cpm3bootCDrive
    LD (Cpm3bootDescriptor + 2), A
    LD HL, Cpm3bootDma
    LD A, L
    LD (Cpm3bootDescriptor + 8), A
    LD A, H
    LD (Cpm3bootDescriptor + 9), A
    CALL Cpm3bootDoorbell
    OR A
    RET
Cpm3bootReadSector:
    LD D, H
    LD E, L
    LD HL, Cpm3bootDescriptor
    XOR A
    LD C, 16
Cpm3bootDescZero:
    LD (HL), A
    INC HL
    DEC C
    JR NZ, Cpm3bootDescZero
    LD A, 2
    LD (Cpm3bootDescriptor), A
    LD A, Cpm3bootReadOp
    LD (Cpm3bootDescriptor + 1), A
    LD A, Cpm3bootCDrive
    LD (Cpm3bootDescriptor + 2), A
    LD A, E
    LD (Cpm3bootDescriptor + 4), A
    LD A, D
    LD (Cpm3bootDescriptor + 5), A
    LD HL, Cpm3bootDma
    LD A, L
    LD (Cpm3bootDescriptor + 8), A
    LD A, H
    LD (Cpm3bootDescriptor + 9), A
    LD HL, Cpm3bootGeneration
    LD DE, Cpm3bootDescriptor + 12
    LD A, (HL)
    LD (DE), A
    INC HL
    INC DE
    LD A, (HL)
    LD (DE), A
    INC HL
    INC DE
    LD A, (HL)
    LD (DE), A
    INC HL
    INC DE
    LD A, (HL)
    LD (DE), A
    CALL Cpm3bootDoorbell
    OR A
    RET
Cpm3bootDoorbell:
    LD B, 0
    LD A, Cpm3bootDescriptorLo
    LD C, Cpm3bootPortPtrLo
    OUT (C), A
    LD A, Cpm3bootDescriptorHi
    LD C, Cpm3bootPortPtrHi
    OUT (C), A
    LD A, 1
    LD C, Cpm3bootPortBell
    OUT (C), A
    LD B, 0
    LD C, Cpm3bootPortBell
    IN A, (C)
    RET
Cpm3bootLbaInc:
    LD A, (Cpm3bootBlockLba)
    ADD A, 1
    LD (Cpm3bootBlockLba), A
    LD A, (Cpm3bootBlockLba + 1)
    ADC A, 0
    LD (Cpm3bootBlockLba + 1), A
    RET
Cpm3bootLoadRegion:
    PUSH DE
    LD A, (Cpm3bootRegionIdx)
    ADD A, A
    ADD A, A
    LD E, A
    LD D, 0
    LD HL, Cpm3bootRegionTable
    ADD HL, DE
    LD E, (HL)
    INC HL
    LD D, (HL)
    LD (Cpm3bootCurDest), DE
    INC HL
    LD E, (HL)
    INC HL
    LD D, (HL)
    LD (Cpm3bootCurLen), DE
    POP DE
    RET
Cpm3bootEntryMatches:
    PUSH BC
    PUSH DE
    LD A, (HL)
    OR A
    JR NZ, Cpm3bootEntryDone
    INC HL
    LD DE, Cpm3bootName
    LD B, 11
Cpm3bootNameChar:
    LD A, (HL)
    AND 0x7F
    EX DE, HL
    CP (HL)
    EX DE, HL
    JR NZ, Cpm3bootEntryDone
    INC HL
    INC DE
    DJNZ Cpm3bootNameChar
    ; 48 KiB is 384 logical records: extent 2 and 128 records in it.
    LD A, (HL)
    CP 2
    JR NZ, Cpm3bootEntryDone
    INC HL
    INC HL
    LD A, (HL)
    AND 0x3F
    JR NZ, Cpm3bootEntryDone
    INC HL
    LD A, (HL)
    CP 128
Cpm3bootEntryDone:
    POP DE
    POP BC
    RET
Cpm3bootFailNoMedia:
    LD HL, Cpm3bootMsgNoMedia
    JP Cpm3bootFailCommon
Cpm3bootFailDir:
    LD HL, Cpm3bootMsgDir
    JP Cpm3bootFailCommon
Cpm3bootFailRead:
    LD HL, Cpm3bootMsgRead
    JP Cpm3bootFailCommon
Cpm3bootFailNoImage:
    LD HL, Cpm3bootMsgNoImage
    JP Cpm3bootFailCommon
Cpm3bootFailBad:
    LD HL, Cpm3bootMsgBad
    JP Cpm3bootFailCommon
Cpm3bootFailCommon:
    ; Report failure without booting a different operating system.
    LD SP, Cpm3bootStackTop
    LD IY, 0xDF00
    EI
    CALL Cpm3bootFailMsg
Cpm3bootWaitReset:
    HALT
    JR Cpm3bootWaitReset
Cpm3bootFailMsg:
    LD A, (HL)
    CP '$'
    RET Z
    LD C, A
    CALL Cpm3bootConsoleOut
    INC HL
    JR Cpm3bootFailMsg

Cpm3bootRegionTable:
    DW Cpm3bootR0Dest, Cpm3bootR0Len
    DW Cpm3bootR1Dest, Cpm3bootR1Len
Cpm3bootMagicBytes:
    DB "HC2KCPM3"
Cpm3bootName:
    DB "CPM3IMG 000"

; ------------------------------------------------------------- work space --
; All outside the install regions (7800-DAFF, DBA0-DEFF), the loader body
; (0x4800-0x4FFF), the stack (0x5000-0x57FF) and each other.
Cpm3bootGeneration: DEFS 4, 0
Cpm3bootFileLba:    DEFS 2, 0
Cpm3bootBlockLba:   DEFS 2, 0
Cpm3bootBufPtr:     DEFS 2, 0
Cpm3bootSectorCnt:  DEFS 1, 0
Cpm3bootChunkCnt:   DEFS 1, 0
Cpm3bootSectorRem:  DEFS 2, 0
Cpm3bootDataRem:    DEFS 2, 0
Cpm3bootSum1:       DEFS 1, 0
Cpm3bootSum2:       DEFS 1, 0
Cpm3bootRegionIdx:  DEFS 1, 0
Cpm3bootCurDest:    DEFS 2, 0
Cpm3bootCurLen:     DEFS 2, 0
Cpm3bootDataCrc:    DEFS 2, 0
Cpm3bootByte:       DEFS 1, 0
Cpm3bootMsgNoMedia:
    DB "C: NO BOOT MEDIA$"
Cpm3bootMsgDir:
    DB "C: BOOT DIR READ ERROR$"
Cpm3bootMsgRead:
    DB "C: BOOT READ ERROR$"
Cpm3bootMsgNoImage:
    DB "C: NO BOOT IMAGE$"
Cpm3bootMsgBad:
    DB "C: BAD BOOT IMAGE$"
Cpm3bootBodyEnd:

; ---------------------------------------------------------------- stub -----
ORG 0xF800
Cpm3bootStub:
    LD HL, Cpm3bootBodyRom
    LD DE, Cpm3bootBodyRam
    LD BC, Cpm3bootStubLen
    LDIR
    JP Cpm3bootBodyRam
Cpm3bootStubLen EQU Cpm3bootBodyEnd - Cpm3bootBodyStart
