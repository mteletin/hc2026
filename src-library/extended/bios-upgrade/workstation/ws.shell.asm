; ===========================================================================
; ws.shell.asm -- SHELL.SYS for the full workstation
;
; What it is:  the folder shell (../folders/folders.shell.inc) at the
;              workstation's place (ws.place.inc): CCP part 0xB300-0xC1FF,
;              header, BDOS filter and warm step 0xC200-0xC4FF
;              (hc2000-full-workstation-default).
; Builds:      SHELL.SYS on the workstation's C:, the bytes 0xB300-0xC4FF.
; Runs on:     hc2000-v2-full-workstation-v1, loaded by its boot hook.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
INCLUDE "ws.place.inc"
INCLUDE "../v2/v2.layout.inc"
INCLUDE "../folders/folders.layout.inc"
INCLUDE "../folders/folders.shell.inc"
