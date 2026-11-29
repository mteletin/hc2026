; cpm3boot.layout.inc - the CP/M 3 C:-boot payload layout (hc2000-cpm3-boot,
; design-reset-loader). The guest loader (cpm3boot.boot.asm) installs the
; linked nonbanked system (Cpm3SystemBuilder / CPM3-RAM.BIN) from the payload
; file CPM3IMG.000 on prepared C: and hands off at D300 (the BIOS ?boot entry,
; whose resident BOOT block at 7800 then loads CCP.COM from C: via the
; already-resident BDOS). The layout is byte-for-byte the one the host builder
; (Cpm3CbootImages) writes, so the two must stay in lockstep: the guest loader
; refuses a payload whose region table differs from its built-in table.
;
; File CPM3IMG.000, user 0, one extent, three 16 KiB blocks (BSH 7, 32 sectors
; per block on this volume; block n of the file lives at LBA 32n):
;   block 0 (header):
;     0x0000 magic       8 bytes = "HC2KCPM3"
;     0x0008 version     u16 LE  = 1
;     0x000A regionCount u16 LE  = 2
;     0x000C dataLen     u32 LE  = 0x6660
;     0x0010 hdrCrc      u16 LE  = Fletcher16(bytes 0x0000..0x000F)
;     0x0012 dataCrc     u16 LE  = Fletcher16(data 0x4000..0xA65F)
;     0x0014..0x003F reserved (0)
;     0x0040 region table: 2 x {dest u16 LE, len u16 LE} (8 bytes,
;     0x0040..0x0047)
;     0x0048..0x3FFF padding (0)
;   blocks 1..2: data, 0x6660 bytes at file offsets 0x4000..0xA65F, the
;   regions concatenated in table order (block 2 holds the last 0x2660 data
;   bytes; the remainder of block 3 is padding).
;
; The data is CPM3-RAM.BIN sliced to the install ranges only: the linked
; image is installed at 7800-DAFF and DBA0-DEFF (decision 449 link layout),
; preserving the ROM console state at DB00-DB9F and everything at DF00 and
; above. It is not a second copy of the image: the host builder derives the
; payload from the shared system build output.

Cpm3bootVersion      EQU 1
Cpm3bootRegionCount  EQU 2
Cpm3bootDataLen      EQU 0x6660
Cpm3bootFileBlocks   EQU 3
Cpm3bootFileLen      EQU 0xC000
Cpm3bootRecords      EQU 384      ; 0xC000 / 128

; Region table: {dest, len}, restore order.
Cpm3bootR0Dest EQU 0x7800         ; resident BOOT (7800) + BDOS + system areas
Cpm3bootR0Len  EQU 0x6300         ; 7800..DAFF
Cpm3bootR1Dest EQU 0xDBA0         ; BIOS upper half (the ?boot vector table at D300
Cpm3bootR1Len  EQU 0x360          ; lives below D300..DAFF and is inside R0; R1 is
                                  ; DBA0..DEFF, the BIOS continuation)

; File offsets within block 0.
Cpm3bootMagicOff   EQU 0x0000
Cpm3bootVersionOff EQU 0x0008
Cpm3bootCountOff   EQU 0x000A
Cpm3bootDataLenOff EQU 0x000C
Cpm3bootHdrCrcOff  EQU 0x0010
Cpm3bootDataCrcOff EQU 0x0012
Cpm3bootTableOff   EQU 0x0040

; Guest scratch (CP/M-mode RAM). Everything sits below 7800, outside the
; payload regions and outside the ROM console state (DB00-DB9F, DF00+):
;   Cpm3bootBody  0x4800..0x4FFF  - loader body, LDIR-copied by the F800 stub
;   stack         0x5000..0x57FF  - SP = 0x57FF, grows down, never touches the
;                                   body (kept above 0x4FFF by the depth cap)
;   descriptor    0x6000          - 16-byte BlockDiskPort descriptor
;   DMA           0x6100          - 512-byte sector read / probe-reply buffer
;   directory     0x6400..0x73FF  - 4 KiB directory-chunk buffer
; The CCP loads at 0100 and the TPA may grow over the body region after the
; handoff: the body is dead by then and is never read again.
Cpm3bootBodyRam     EQU 0x4800
Cpm3bootBodyMax     EQU 0x068F
Cpm3bootStackTop    EQU 0x57FF

Cpm3bootDescriptor    EQU 0x6000
Cpm3bootDescriptorLo  EQU 0x00   ; doorbell OUT 0x81 value
Cpm3bootDescriptorHi  EQU 0x60   ; doorbell OUT 0x83 value
Cpm3bootDma           EQU 0x6100
Cpm3bootDirBuf        EQU 0x6400
Cpm3bootDirChunk      EQU 8      ; sectors per 4 KiB directory chunk
Cpm3bootDirChunks     EQU 4      ; the 16 KiB CP/M 3 directory block

; CP/M 3 volume geometry (cpm3.bios.asm HddDpb): 16 KiB blocks (32 sectors),
; one directory block (LBA 0..31, 512 entries), file block n at LBA 32n.
Cpm3bootSectorsPerBlock EQU 32
Cpm3bootDirEntries      EQU 128  ; per 4 KiB chunk (32-byte entries)

; Wire constants (the BlockDiskPort of the guest-ACK disk policy).
Cpm3bootCDrive     EQU 2        ; BlockDiskPort drive number for C:
Cpm3bootProbeOp    EQU 3
Cpm3bootReadOp     EQU 1
Cpm3bootSectors    EQU 0x4000   ; expected C: sector count (16384 = 8 MiB)
Cpm3bootPortPtrLo  EQU 0x81
Cpm3bootPortPtrHi  EQU 0x83
Cpm3bootPortBell   EQU 0x89

; Entry and recovery.
Cpm3bootCpmEntry   EQU 0xD300   ; the CP/M 3 BIOS ?boot entry: the resident BOOT
                                ; block at 7800 opens DRI CCP.COM on C: and
                                ; loads it via the resident BDOS. Not the 2.2
                                ; C05C cold entry.
Cpm3bootStubRom    EQU 0xF800   ; cold-boot entry stub in the extended ROM
Cpm3bootFaithfulBody EQU 0xF80E ; verbatim faithful A:-boot body in the extended ROM
Cpm3bootFaithfulLen  EQU 0x5F
Cpm3bootBodyRom    EQU 0xF870   ; loader body location in the extended ROM

; BIOS console (ROM CpmUpper).
Cpm3bootConsoleOut EQU 0xE107   ; char in C
Cpm3bootConsoleIn  EQU 0xE095   ; key in A / Z flag
