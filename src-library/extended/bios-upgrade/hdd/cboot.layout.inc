; hc2000-direct-c-boot: canonical C:-boot payload region table and file format.
; Single source of truth shared by the guest loader (cboot.boot.asm), the host
; payload builder and the guest tests. The regions are the exact non-zero CP/M
; system spans captured from a real guest run (A: CPM22-HC.DSK + HDINST + C:),
; post-HDINST, current drive C:. E000-FFFF is ROM and is never in the payload.
;
; The payload file BOOTIMG.000 (C: user 0, system attribute, one extent) is:
;   block 0 (0x1000 bytes):
;     0x0000 magic "HC2KBOOT" (8 bytes)
;     0x0008 version   u16 LE  = 1
;     0x000A regionCnt u16 LE  = 7
;     0x000C dataLen   u32 LE  = 0x6100
;     0x0010 hdrCrc    u16 LE  = Fletcher16(bytes 0x0000..0x000F)
;     0x0012 dataCrc   u16 LE  = Fletcher16(data 0x1000..0x70FF)
;     0x0014..0x003F reserved (0)
;     0x0040 region table: 7 x {dest u16, len u16} (28 bytes, 0x0040..0x005B)
;     0x005C..0x0FFF padding (0)
;   blocks 1..7: data, 0x6100 bytes at file offsets 0x1000..0x70FF
; (block 7 holds the first 0x100 data bytes; the remainder of block 7 is padding).
; The data is the regions concatenated in table order.
;
; A CP/M block is 0x1000 bytes (BSH 5); block n of a file lives at LBA 8n on the
; HDD volume (512-byte sectors). The directory entry's 16 data-block words
; (offsets 16..31) hold the file's 16-bit block numbers.

CbootVersion      EQU 1
CbootRegionCount  EQU 7
CbootDataLen      EQU 0x6100
CbootFileBlocks   EQU 8
CbootFileLen      EQU 0x8000

; Region table: {dest, len}. Data offset for region i is the running sum of the
; preceding lens. All lens are multiples of 0x200 so region boundaries fall on
; 512-byte data-sector lines only when a region starts at a data-sector boundary;
; the loader maps per-byte with a running region pointer regardless.
CbootR0Dest EQU 0x0000
CbootR0Len  EQU 0x0100
CbootR1Dest EQU 0x0100
CbootR1Len  EQU 0x0800
CbootR2Dest EQU 0x2700
CbootR2Len  EQU 0x0200
CbootR3Dest EQU 0x3000
CbootR3Len  EQU 0x0100
CbootR4Dest EQU 0x5800
CbootR4Len  EQU 0x0500
CbootR5Dest EQU 0x9000
CbootR5Len  EQU 0x2800
CbootR6Dest EQU 0xB800
CbootR6Len  EQU 0x2800

; File offsets within block 0.
CbootMagicOff   EQU 0x0000
CbootVersionOff EQU 0x0008
CbootCountOff   EQU 0x000A
CbootDataLenOff EQU 0x000C
CbootHdrCrcOff  EQU 0x0010
CbootDataCrcOff EQU 0x0012
CbootTableOff   EQU 0x0040

; Guest scratch (RAM, CP/M mode). All outside the payload regions and outside
; the loader code (0x8100+) and the faithful A: boot body (0x8000-0x805F).
CbootDescriptor EQU 0x6000   ; 16-byte BlockDiskPort descriptor
CbootDescriptorLo EQU 0x00   ; doorbell OUT 0x81 value
CbootDescriptorHi EQU 0x60   ; doorbell OUT 0x83 value
CbootDma        EQU 0x6100   ; 512-byte sector read / probe-reply buffer
CbootDirBuf     EQU 0x6400   ; 4 KiB directory block-0 buffer
; Stack: SP = 0x7FFF at loader entry; grows down through the unused 0x7C00-0x7FFF
; (outside the payload regions, the scratch above and the loader code).

; Wire constants.
CbootCDrive     EQU 2        ; BlockDiskPort drive number for C:
CbootProbeOp    EQU 3
CbootReadOp     EQU 1
CbootSectors    EQU 0x4000   ; expected C: sector count (16384)
CbootPortPtrLo  EQU 0x81
CbootPortPtrHi  EQU 0x83
CbootPortBell   EQU 0x89

; Entry and recovery.
CbootCpmEntry   EQU 0xC05C   ; bootstrap final jump; the CCP cold entry (LD SP,C4AB; reads C as cold/warm flag).
                              ; The real HDINST-resident cold boot lands here: 9000 -> 954F (resident
                              ; check) -> JP BD00 (JP C05C). NOT the (0000) reset path D303 -> 900C ->
                              ; 9528 -> D3C1, which reads a first key and prints WARM BOOT ERROR when none.
CbootStubRom    EQU 0xF800   ; cold-boot entry stub (14 bytes) in the extended ROM
CbootFaithfulBody EQU 0xF80E ; verbatim faithful A:-boot body in the extended ROM
CbootFaithfulLen  EQU 0x5F
CbootBodyRom    EQU 0xF870   ; loader body location in the extended ROM
CbootBodyRam    EQU 0x8100   ; where the stub copies the loader body to run

; BIOS console (ROM CpmUpper).
CbootConsoleOut EQU 0xE107   ; char in C
CbootConsoleIn  EQU 0xE095   ; key in A / Z flag
