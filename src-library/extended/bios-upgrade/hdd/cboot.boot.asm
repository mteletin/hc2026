; hc2000-direct-c-boot: the C:-boot loader. Three segments:
;   body       ORG 0x8100 - assembled at the RAM execution address; the F800
;                          stub LDIR-copies it to 0x8100 and jumps there.
;   warm       ORG 0x3080 - the CP/M WBOOT trampoline inside the restored
;                          bootstrap region (payload R3, 3000-30FF). The
;                          builder patches the BIOS jump table's WBOOT entry
;                          (D303) to JP 3080, so warm boot / CCP reload reloads from C:
;                          (the documented C:-boot lifecycle) instead of the
;                          on-disk BIOS A: system-track reload.
;   stub       ORG 0xF800 - the cold-boot entry in the extended upper ROM.
; The body is spliced into the extended ROM at 0xF870 (CbootBodyRom) by the
; builder; the verbatim faithful A:-boot body stays at 0xF80E and is the only
; recovery route (explicit recovery floppy).
;
; Behaviour:
;   1. BIOS init (as the faithful body does), own the stack at 0x7FFF, drive
;      latch off (A:/B: are never touched).
;   2. Probe C: (BlockDiskPort op 3). Requires 16384 sectors, present.
;   3. Search all eight directory blocks (LBA 0..63) for BOOTIMG.000 U0 extent 0.
;   4. Read file block 0 sector 0; validate magic, version, region count,
;      data length, header CRC and the region table against the built-in
;      table (memory ownership: the file's table is never trusted alone).
;   5. Stream the data blocks sector by sector, copying each byte to its
;      region destination with a running region pointer, accumulating
;      Fletcher16; compare with the header data CRC.
;   6. Enter the loaded CP/M at D300 (the bootstrap's final jump).
;   Failure: actionable console message, wait for a key, then run the
;   verbatim faithful A:-boot body (explicit recovery floppy). The loader
;   only ever issues probe and read operations: it cannot modify C:.
INCLUDE "cboot.layout.inc"

; ---------------------------------------------------------------- body -----
ORG 0x8100
CbootBodyStart:
    CALL 0xE000
    DI
    LD SP, 0x7FFF
    XOR A
    LD C, 0x07
    OUT (C), A
    CALL CbootProbe
    OR A
    JP NZ, CbootFailNoMedia
    ; Probe reply: [0..3] sector count == 0x00004000, [8] present (1 WP, 3 RW).
    LD A, (CbootDma)
    OR A
    JP NZ, CbootFailNoMedia
    LD A, (CbootDma + 1)
    CP 0x40
    JP NZ, CbootFailNoMedia
    LD HL, CbootDma + 2
    LD A, (HL)
    INC HL
    OR (HL)
    JP NZ, CbootFailNoMedia
    LD A, (CbootDma + 8)
    OR A
    JP Z, CbootFailNoMedia
    LD HL, (CbootDma + 4)
    LD DE, (CbootDma + 6)
    LD (CbootGeneration), HL
    LD (CbootGeneration + 2), DE
    ; HDD DPB reserves 8 directory blocks (1024 entries): scan each 4 KiB
    ; block in turn, retaining the next LBA across the directory search.
    XOR A
    LD (CbootBlockLba), A
    LD (CbootBlockLba + 1), A
CbootDirBlock:
    LD HL, CbootDirBuf
    LD (CbootBufPtr), HL
    LD A, 8
    LD (CbootSectorCnt), A
CbootDirSector:
    LD HL, (CbootBlockLba)
    CALL CbootReadSector
    OR A
    JP NZ, CbootFailDir
    LD HL, CbootDma
    LD DE, (CbootBufPtr)
    LD BC, 0x0200
    LDIR
    LD (CbootBufPtr), DE
    CALL CbootLbaInc
    LD A, (CbootSectorCnt)
    DEC A
    LD (CbootSectorCnt), A
    OR A
    JR NZ, CbootDirSector
    ; Find BOOTIMG.000, user 0, extent 0.
    LD HL, CbootDirBuf
    LD DE, 0x0020
    LD B, 128
CbootFindEntry:
    PUSH HL
    CALL CbootEntryMatches
    POP HL
    JP Z, CbootEntryFound
    ADD HL, DE
    DJNZ CbootFindEntry
    LD A, (CbootBlockLba)
    CP 64                      ; end of the 8-block HDD directory
    JP C, CbootDirBlock
    JP CbootFailNoImage
CbootEntryFound:
    ; 16 data-block words (entry+16..31) -> CbootBlockNums.
    LD DE, 16
    ADD HL, DE
    LD DE, CbootBlockNums
    LD BC, 32
    LDIR
    ; File block 0, sector 0: header + region table.
    LD HL, (CbootBlockNums)
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    LD (CbootBlockLba), HL
    LD HL, (CbootBlockLba)
    CALL CbootReadSector
    OR A
    JP NZ, CbootFailRead
    LD HL, CbootMagicBytes
    LD DE, CbootDma
    LD B, 8
CbootMagicByte:
    LD A, (DE)
    CP (HL)
    JP NZ, CbootFailBad
    INC DE
    INC HL
    DJNZ CbootMagicByte
    LD A, (CbootDma + 8)
    CP CbootVersion
    JP NZ, CbootFailBad
    LD A, (CbootDma + 9)
    OR A
    JP NZ, CbootFailBad
    LD A, (CbootDma + 10)
    CP CbootRegionCount
    JP NZ, CbootFailBad
    LD A, (CbootDma + 11)
    OR A
    JP NZ, CbootFailBad
    ; dataLen u32 == 0x00006100
    LD A, (CbootDma + 12)
    OR A
    JP NZ, CbootFailBad
    LD A, (CbootDma + 13)
    CP 0x61
    JP NZ, CbootFailBad
    LD HL, CbootDma + 14
    LD A, (HL)
    INC HL
    OR (HL)
    JP NZ, CbootFailBad
    ; hdrCrc u16 @16 = Fletcher16(bytes 0..15)
    LD DE, 0
    LD HL, CbootDma
    LD B, 16
CbootHdrCrcByte:
    LD A, D
    ADD A, (HL)
    LD D, A
    LD A, E
    ADD A, D
    LD E, A
    INC HL
    DJNZ CbootHdrCrcByte
    ; hdrCrc u16 @16 = (sum1, sum2) LE of the computed header Fletcher.
    LD A, (CbootDma + 16)
    LD B, A
    LD A, D
    CP B
    JP NZ, CbootFailBad
    LD A, (CbootDma + 17)
    LD B, A
    LD A, E
    CP B
    JP NZ, CbootFailBad
    ; dataCrc u16 @18: the target for the streamed data Fletcher.
    LD HL, (CbootDma + 18)
    LD (CbootDataCrc), HL
    ; Region table @0x40 must equal the built-in table exactly.
    LD DE, CbootRegionTable
    LD HL, CbootDma + CbootTableOff
    LD B, 28
CbootTblByte:
    LD A, (DE)
    CP (HL)
    JP NZ, CbootFailBad
    INC DE
    INC HL
    DJNZ CbootTblByte
    ; Data: file blocks 1..7, 0x6100 bytes total.
    LD HL, 0x6100
    LD (CbootDataRem), HL
    XOR A
    LD (CbootSum1), A
    LD (CbootSum2), A
    LD (CbootRegionIdx), A
    LD HL, CbootRegionTable
    CALL CbootLoadRegion
    LD A, 1
    LD (CbootBlockCnt), A
CbootNextBlock:
    LD A, (CbootBlockCnt)
    ADD A, A
    LD E, A
    LD D, 0
    LD HL, CbootBlockNums
    ADD HL, DE
    LD E, (HL)
    INC HL
    LD D, (HL)
    PUSH DE
    POP HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    LD (CbootBlockLba), HL
    LD A, 8
    LD (CbootSectorCnt), A
CbootNextSector:
    LD HL, (CbootBlockLba)
    CALL CbootReadSector
    OR A
    JP NZ, CbootFailRead
    LD DE, CbootDma
    LD BC, 0x0200
    LD (CbootSectorRem), BC
CbootSectorLoop:
    LD HL, (CbootDataRem)
    LD A, L
    OR H
    JP Z, CbootDataDone
    LD HL, (CbootCurLen)
    LD A, L
    OR H
    JR NZ, CbootFletcher
    LD A, (CbootRegionIdx)
    INC A
    CP CbootRegionCount
    JP NC, CbootFailBad
    LD (CbootRegionIdx), A
    LD HL, CbootRegionTable
    CALL CbootLoadRegion
CbootFletcher:
    LD A, (DE)
    LD (CbootByte), A
    LD B, A
    LD A, (CbootSum1)
    ADD A, B
    LD (CbootSum1), A
    LD B, A
    LD A, (CbootSum2)
    ADD A, B
    LD (CbootSum2), A
    LD A, (CbootByte)
    LD HL, (CbootCurDest)
    LD (HL), A
    LD A, L
    ADD A, 1
    LD L, A
    LD A, H
    ADC A, 0
    LD H, A
    LD (CbootCurDest), HL
    LD A, (CbootCurLen)
    SUB 1
    LD (CbootCurLen), A
    LD A, (CbootCurLen + 1)
    SBC A, 0
    LD (CbootCurLen + 1), A
    LD A, (CbootDataRem)
    SUB 1
    LD (CbootDataRem), A
    LD A, (CbootDataRem + 1)
    SBC A, 0
    LD (CbootDataRem + 1), A
    INC DE
    LD A, (CbootSectorRem)
    SUB 1
    LD (CbootSectorRem), A
    LD A, (CbootSectorRem + 1)
    SBC A, 0
    LD (CbootSectorRem + 1), A
    LD HL, (CbootSectorRem)
    LD A, L
    OR H
    JP NZ, CbootSectorLoop
    CALL CbootLbaInc
    LD A, (CbootSectorCnt)
    DEC A
    LD (CbootSectorCnt), A
    OR A
    JP NZ, CbootNextSector
    LD A, (CbootBlockCnt)
    ADD A, 1
    LD (CbootBlockCnt), A
    CP 8
    JP C, CbootNextBlock
CbootDataDone:
    LD A, (CbootDataCrc)
    LD B, A
    LD A, (CbootSum1)
    CP B
    JP NZ, CbootFailBad
    LD A, (CbootDataCrc + 1)
    LD B, A
    LD A, (CbootSum2)
    CP B
    JP NZ, CbootFailBad
    ; Enter CP/M at the CCP cold entry (C05C), the way the HDINST-resident cold
    ; boot does: 9000 -> 954F (resident check) -> JP BD00 (JP C05C). The CCP entry
    ; takes user and drive in C: the high nibble selects the CP/M user through
    ; BDOS function 0x20 (BE15), and the low nibble selects the prompt drive.
    ; C = 0x02 starts user 0 on C:. 0x22 instead selects user 2 and hides user-0
    ; directory entries. The ROM CONIN/CONOUT
    ; (EB0A/E107) is an interrupt-driven console using IY=DF00 and the DFxx buffer,
    ; serviced under EI (IM2 I=FE, FEFF=EE58); traced A: boot at the prompt:
    ; IY=DF00, IFF1=1, I=FE, IM=2. The payload is a snapshot of a running system;
    ; its console can carry a stale key (DF08) / queue (DF06/DF07) from capture,
    ; which CCP would consume as a stray line, so clear it on cold entry.
    XOR A
    LD (0xDF06), A
    LD (0xDF07), A
    LD (0xDF08), A
    LD (0xDF18), A
    LD (0xBD07), A   ; banner/prompt flag = 0 so the CCP entry prints the prompt (the
                      ; captured snapshot carries BD07=0x02, which makes C05C skip the
                      ; first prompt print via LD A,(BD07); OR A; JP NZ,C098)
    LD (0xC841), A   ; BDOS current user = 0, not the drive number.
    LD C, 0x02       ; CCP entry: user 0 in the high nibble, C: in the low nibble.
    LD E, 0x02
    ; The captured BIOS drive byte can still refer to absent A:. Select C:.
    LD A, 2
    LD (0xD871), A   ; BIOS drive byte = C:
    LD IY, 0xDF00
    EI
    JP CbootCpmEntry

CbootProbe:
    LD HL, CbootDescriptor
    XOR A
    LD C, 16
CbootProbeZero:
    LD (HL), A
    INC HL
    DEC C
    JR NZ, CbootProbeZero
    LD A, 2
    LD (CbootDescriptor), A
    LD A, CbootProbeOp
    LD (CbootDescriptor + 1), A
    LD A, CbootCDrive
    LD (CbootDescriptor + 2), A
    LD HL, CbootDma
    LD A, L
    LD (CbootDescriptor + 8), A
    LD A, H
    LD (CbootDescriptor + 9), A
    CALL CbootDoorbell
    OR A
    RET
CbootReadSector:
    LD D, H
    LD E, L
    LD HL, CbootDescriptor
    XOR A
    LD C, 16
CbootDescZero:
    LD (HL), A
    INC HL
    DEC C
    JR NZ, CbootDescZero
    LD A, 2
    LD (CbootDescriptor), A
    LD A, CbootReadOp
    LD (CbootDescriptor + 1), A
    LD A, CbootCDrive
    LD (CbootDescriptor + 2), A
    LD A, E
    LD (CbootDescriptor + 4), A
    LD A, D
    LD (CbootDescriptor + 5), A
    LD HL, CbootDma
    LD A, L
    LD (CbootDescriptor + 8), A
    LD A, H
    LD (CbootDescriptor + 9), A
    LD HL, CbootGeneration
    LD DE, CbootDescriptor + 12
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
    CALL CbootDoorbell
    OR A
    RET
CbootDoorbell:
    LD B, 0
    LD A, CbootDescriptorLo
    LD C, CbootPortPtrLo
    OUT (C), A
    LD A, CbootDescriptorHi
    LD C, CbootPortPtrHi
    OUT (C), A
    LD A, 1
    LD C, CbootPortBell
    OUT (C), A
    LD B, 0
    LD C, CbootPortBell
    IN A, (C)
    RET
CbootLbaInc:
    LD A, (CbootBlockLba)
    ADD A, 1
    LD (CbootBlockLba), A
    LD A, (CbootBlockLba + 1)
    ADC A, 0
    LD (CbootBlockLba + 1), A
    RET
CbootLoadRegion:
    PUSH DE
    LD A, (CbootRegionIdx)
    ADD A, A
    ADD A, A
    LD E, A
    LD D, 0
    LD HL, CbootRegionTable
    ADD HL, DE
    LD E, (HL)
    INC HL
    LD D, (HL)
    LD (CbootCurDest), DE
    INC HL
    LD E, (HL)
    INC HL
    LD D, (HL)
    LD (CbootCurLen), DE
    POP DE
    RET
CbootEntryMatches:
    LD A, (HL)
    OR A
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'B'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'O'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'O'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'T'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'I'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'M'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP 'G'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    CP ' '
    JR NZ, CbootEntryFail
    ; Extension "000": CpmFs ors attribute flags into bytes +9 (read-only) and
    ; +10 (system), so compare the clear low 7 bits of each.
    INC HL
    LD A, (HL)
    AND 0x7F
    CP '0'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    AND 0x7F
    CP '0'
    JR NZ, CbootEntryFail
    INC HL
    LD A, (HL)
    AND 0x7F
    CP '0'
    JR NZ, CbootEntryFail
    ; +12 extent low: extent 0 (single-extent payload, v1); bit 0 is the Exm
    ; mask bit of the volume DPB (Exm 1) and may be set.
    INC HL
    LD A, (HL)
    AND 0x7E
    OR A
    JR NZ, CbootEntryFail
    INC HL
    ; +14 extent high must be 0 (extent 0..31).
    INC HL
    LD A, (HL)
    AND 0x3F
    OR A
    JR NZ, CbootEntryFail
    ; +15 records must be non-zero.
    INC HL
    LD A, (HL)
    OR A
    JR Z, CbootEntryFail
    XOR A
    RET
CbootEntryFail:
    LD A, 1
    OR A
    RET
CbootFailNoMedia:
    LD HL, CbootMsgNoMedia
    JP CbootFailCommon
CbootFailDir:
    LD HL, CbootMsgDir
    JP CbootFailCommon
CbootFailRead:
    LD HL, CbootMsgRead
    JP CbootFailCommon
CbootFailNoImage:
    LD HL, CbootMsgNoImage
    JP CbootFailCommon
CbootFailBad:
    LD HL, CbootMsgBad
    JP CbootFailCommon
CbootFailCommon:
    ; HL is the message pointer of the failed check: record it for the host.
    LD (CbootFailMsgPtr), HL
    LD C, 0x0D
    CALL CbootConsoleOut
    LD C, 0x0A
    CALL CbootConsoleOut
    LD HL, (CbootFailMsgPtr)
    CALL CbootFailMsg
    LD C, 0x0D
    CALL CbootConsoleOut
    LD C, 0x0A
    CALL CbootConsoleOut
    LD HL, CbootMsgRecovery
    CALL CbootFailMsg
    JP CbootWaitKey
CbootWaitKey:
    CALL CbootConsoleIn
    OR A
    JR Z, CbootWaitKey
    ; Explicit recovery: the verbatim faithful A:-boot body, run from 0x8000.
    LD HL, CbootFaithfulBody
    LD DE, 0x8000
    LD BC, CbootFaithfulLen
    LDIR
    EI
    JP 0x8000
CbootFailMsg:
    LD A, (HL)
    CP '$'
    RET Z
    LD C, A
    CALL CbootConsoleOut
    INC HL
    JR CbootFailMsg

CbootRegionTable:
    DW CbootR0Dest, CbootR0Len
    DW CbootR1Dest, CbootR1Len
    DW CbootR2Dest, CbootR2Len
    DW CbootR3Dest, CbootR3Len
    DW CbootR4Dest, CbootR4Len
    DW CbootR5Dest, CbootR5Len
    DW CbootR6Dest, CbootR6Len
CbootMagicBytes:
    DB "HC2KBOOT"
CbootVariables:
CbootGeneration:
    DEFS 4, 0
CbootBlockNums:
    DEFS 32, 0
CbootBlockLba:
    DEFS 2, 0
CbootBufPtr:
    DEFS 2, 0
CbootSectorCnt:
    DEFS 1, 0
CbootSectorRem:
    DEFS 2, 0
CbootBlockCnt:
    DEFS 1, 0
CbootDataRem:
    DEFS 2, 0
CbootSum1:
    DEFS 1, 0
CbootSum2:
    DEFS 1, 0
CbootRegionIdx:
    DEFS 1, 0
CbootCurDest:
    DEFS 2, 0
CbootCurLen:
    DEFS 2, 0
CbootDataCrc:
    DEFS 2, 0
CbootByte:
    DEFS 1, 0
CbootMsgNoMedia:
    DB "C: NO BOOT MEDIA$"
CbootMsgDir:
    DB "C: BOOT DIR READ ERROR$"
CbootMsgRead:
    DB "C: BOOT READ ERROR$"
CbootMsgNoImage:
    DB "C: NO BOOT IMAGE$"
CbootMsgBad:
    DB "C: BAD BOOT IMAGE$"
CbootMsgRecovery:
    DB "INSERT RECOVERY FLOPPY IN A: PRESS ANY KEY$"
CbootFailMsgPtr:
    DEFS 2, 0
CbootBodyEnd:

; ------------------------------------------------------- warm trampoline ---
; Restored inside the bootstrap region (R3, 3000-30FF) by the payload. The
; builder patches the BIOS jump table's WBOOT entry (D303) to JP here, while page
; zero keeps JP D303, so (0x0001) still names the BIOS jump table: CP/M WBOOT flushes the resident write cache and reloads the system from C:
; instead of the on-disk BIOS A: system-track reload.
ORG 0x3080
CbootWarm:
    CALL CbootFlushTarget
    OR A
    JP NZ, CbootWarmFlushFail
    JP CbootStubRom
CbootWarmFlushFail:
    LD HL, CbootMsgFlushFail
CbootWarmChar:
    LD A, (HL)
    CP '$'
    JR Z, CbootWarmWaitKey
    LD C, A
    CALL CbootConsoleOut
    INC HL
    JR CbootWarmChar
CbootWarmWaitKey:
    CALL CbootConsoleIn
    OR A
    JR Z, CbootWarmWaitKey
    JP CbootStubRom
; The builder patches in the resident HddFlush address (from hdd.init.asm
; symbols, PHASE 0x9000); the resident is write-through so this is a
; safety flush, not a data path.
CbootFlushTarget EQU 0
CbootMsgFlushFail:
    DB "C: FLUSH FAILED - PRESS ANY KEY TO CONTINUE$"

; ---------------------------------------------------------------- stub -----
; Cold-boot entry: copy the body (ROM CbootBodyRom -> RAM 0x8100), run it.
ORG 0xF800
CbootStub:
    LD HL, CbootBodyRom
    LD DE, CbootBodyRam
    LD BC, CbootStubLen
    LDIR
    JP CbootBodyRam
CbootStubLen EQU CbootBodyEnd - CbootBodyStart
