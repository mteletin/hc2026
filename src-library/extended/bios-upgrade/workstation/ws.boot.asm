; ===========================================================================
; ws.boot.asm -- the full workstation's C:-boot hook and boot payload
;
; What it is:  region R1 of the workstation's BOOTIMG.000
;              (hc2000-full-workstation-default):
;              - from 0x0100, the boot payload: the paged drives' set-up
;                (ws.init.inc) and the images of the switch's paged code
;                (ws.paged.inc), which the set-up copies to their pages;
;              - at 0x0700, the folder hook (../folders/folders.boot.inc),
;                which runs the set-up first, then brings in SHELL.SYS from C:.
;              R1 is TPA, so programs overwrite it; every boot restores it
;              from BOOTIMG.000 before the hook runs.
; Builds:      the workstation payload build writes it into region R1 and
;              points 0xC05C at the hook.
; Runs on:     hc2000-v2-full-workstation-v1, with the switch at 0xDB15.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
INCLUDE "ws.layout.inc"
INCLUDE "ws.place.inc"
INCLUDE "../folders/folders.layout.inc"
INCLUDE "../v2/v2.layout.inc"
ORG WsBootPayload
INCLUDE "ws.init.inc"
INCLUDE "ws.paged.inc"
INCLUDE "ws.bdos.inc"
INCLUDE "../v2/vga.inc"
INCLUDE "../v2/vga.set.inc"
INCLUDE "ws.vga.inc"
INCLUDE "ws.screen.inc"
WsPayloadEnd:
ASSERT WsPayloadEnd <= FolderHook
INCLUDE "../folders/folders.boot.inc"
