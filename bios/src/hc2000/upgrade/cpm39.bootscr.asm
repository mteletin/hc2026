; ===========================================================================
; cpm39.bootscr.asm -- BOOTSCR.SYS of CP/M 3.9: the boot screen at a cold start
;
; What it is:  hc2000-cpm39. The boot screen's 3.9 variant (cpm39.bootscr.inc)
;              as the system file CP/M 3.9's shell loads at a cold start and
;              calls at its first byte; it shows the screen for ten seconds
;              (a key pauses it) unless C:/etc/BOOTSCR.CFG says OFF, gives the
;              console the theme of C:/etc/THEME.CFG, and returns.
; Builds:      BOOTSCR.SYS on CP/M 3.9's C: (Cpm3SystemBuilder.
;              BuildCpm39BootScreen), assembled for Cpm39ScreenAt.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
Cpm39ScreenAt   EQU 0x3000        ; above the shell (to 24FFh), under its ls table's end
ORG Cpm39ScreenAt
BootScrSys      EQU 1
INCLUDE "cpm39.bootscr.inc"
Cpm39ScreenEnd:
