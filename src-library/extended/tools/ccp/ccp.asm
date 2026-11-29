; ===========================================================================
; ccp.asm -- CCP.COM, go back to the classic CP/M CCP
;
; What it is:  on a machine booted from C:, "CCP" turns the folder shell off:
;              it renames C:SHELL.SYS to SHELL.OFF (user 0) and warm boots,
;              so the classic CCP of the HC2000 runs from then on, across
;              reboots, until SHELL turns the shell back on
;              (hc2000-cpm-user-folders). The classic CCP is woven into the
;              BDOS on this machine, so it cannot itself be a .COM.
; Builds:      CCP.COM, from ../shell/shell.tool.inc.
; Runs on:     extended HC2000 booted from C:; loads at ORG 0x0100.
; Interface:   CP/M transient; see ../shell/shell.tool.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "bdos/1/bdos.inc"
ShellVerb EQU 1
ORG 0x0100
    INCLUDE "../shell/shell.tool.inc"
