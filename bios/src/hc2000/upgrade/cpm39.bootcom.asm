; ===========================================================================
; cpm39.bootcom.asm -- BOOTSCR.COM of CP/M 3.9: the boot screen's setting
;
; What it is:  hc2000-cpm39. The boot screen's 3.9 variant (cpm39.bootscr.inc)
;              as the command, as 2.9's BOOTSCR.COM: BOOTSCR says whether the
;              screen shows at a cold start, BOOTSCR ON and BOOTSCR OFF change
;              that (C:/etc/BOOTSCR.CFG), BOOTSCR SHOW shows it now.
; Builds:      BOOTSCR.COM in CP/M 3.9's C:/bin (Cpm3SystemBuilder.
;              BuildCpm39BootCommand).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG 0x0100
BootScrSys      EQU 0
INCLUDE "cpm39.bootscr.inc"
