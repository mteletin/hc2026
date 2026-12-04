; ===========================================================================
; bootscr.asm -- BOOTSCR.COM: the boot screen's setting, and the screen now
;
; What it is:  BOOTSCR alone says whether the boot screen is on; BOOTSCR OFF
;              and BOOTSCR ON switch it (C:/etc/BOOTSCR.CFG says OFF when it
;              is off); BOOTSCR SHOW shows it now, then the console comes back
;              where it was, cleared. The screen itself: bootscr.inc.
; Builds:      BOOTSCR.COM, in C:/sbin, by hc build (extended tools).
; Runs on:     the full workstation, CP/M 2.9.
; Provenance:  house code (hc2000-emu), written for hc2000-boot-screen.
; ===========================================================================
ORG 0x0100
BootScrSys EQU 0
BootScrCpm3 EQU 0                 ; CP/M 2.9's screen (bootscr.inc: the 3.9 variant)
    JP Start
    INCLUDE "bootscr.inc"
