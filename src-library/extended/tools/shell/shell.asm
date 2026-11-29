; ===========================================================================
; shell.asm -- SHELL.COM, bring the folder shell back
;
; What it is:  on a machine booted from C:, "SHELL" turns the folder shell
;              on again after CCP turned it off: it renames C:SHELL.OFF to
;              SHELL.SYS (user 0) and warm boots (hc2000-cpm-user-folders).
; Builds:      SHELL.COM, from shell.tool.inc; it lives in / so the classic
;              CCP finds it too.
; Runs on:     extended HC2000 booted from C:; loads at ORG 0x0100.
; Interface:   CP/M transient; see shell.tool.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "bdos/1/bdos.inc"
ShellVerb EQU 0
ORG 0x0100
    INCLUDE "shell.tool.inc"
