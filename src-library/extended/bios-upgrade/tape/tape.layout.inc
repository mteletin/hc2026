; ===========================================================================
; tape.layout.inc -- addresses shared by TAPEINIT and the tape resident
;
; What it is:  The fixed low-memory addresses of the tape volume driver: its
;              private stack, directory and bounce buffers, ALV, CSV and the
;              binding descriptor the emulator writes. Everything sits below
;              0x8000 because the volume's pages appear at 0x8000-0xBFFF.
; Builds:      no bytes of its own (EQUs only); included by tape.init.asm,
;              whose PHASE 0x6000 block also includes tape.resident.asm
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-paged-tape-v2;
;              position-independent include
; Interface:   symbols only. TapeOriginalBdos is the supplied BDOS entry.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/tape.layout.inc by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Tape v2: a bound, in-range CP/M bank aliases 8000-BFFF.
; Code, state and private stack must therefore live below that window.
;
; Memory map, all below the paged window:
;   6000-6FFF  resident code (tape.resident.asm, PHASE 0x6000)
;   7000-703F  resident variables; 7040 DPH, then DPB
;   7100-717F  BDOS directory buffer    7180-71FF  bounce buffer
;   7200-72FF  ALV (up to 2048 blocks)  7300-733F  CSV (64 bytes)
;   7400-7413  binding descriptor, written by the emulator
;   below 7F00 private stack (TapeStackTop)
TapeOriginalBdos EQU 0xC506
TapeStackTop EQU 0x7F00
TapeDirectory EQU 0x7100
TapeBounce EQU 0x7180
TapeAlv EQU 0x7200
TapeCsv EQU 0x7300
;
; Binding descriptor, written by the emulator when a tape volume is mounted
; (TapeVolumeSession.PublishDescriptor): +0 valid (1, written last), +1 1,
; +2 first 16 KiB page of the volume (2), +4 size in 4 KiB blocks (2),
; +6 CP/M drive number (letter - 'A'), +7 1 = write-protected, +8 mount
; epoch (8), +16 image size in bytes (4).
TapeDescriptor EQU 0x7400
TapeFirstPage EQU TapeDescriptor+2
TapeBlocks EQU TapeDescriptor+4
TapeLetter EQU TapeDescriptor+6
TapeProtected EQU TapeDescriptor+7
; Combined resident chain: the handler word each dispatch site pointed to
; before this resident patched it, saved by the installer (dispatch.sites.inc).
; 0x7408-0x7417 is free (just after the 8-byte descriptor).
TapePrevBdos EQU 0x7408
TapePrevWarm EQU 0x740A
TapePrevHome EQU 0x740C
TapePrevSelect EQU 0x740E
TapePrevTrack EQU 0x7410
TapePrevSector EQU 0x7412
TapePrevRead EQU 0x7414
TapePrevWrite EQU 0x7416
