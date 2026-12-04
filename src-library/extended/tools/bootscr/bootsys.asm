; ===========================================================================
; bootsys.asm -- BOOTSCR.SYS: the boot screen, as the boot hook calls it
;
; What it is:  the screen of bootscr.inc at WsScreenAt, above the boot
;              payload and the hook (both TPA from 0100h, which a .COM would
;              overwrite) and below the paged drives' window. The
;              workstation's boot hook (ws.screen.inc) loads it from C:/sbin
;              on a cold boot and calls its first byte; it shows the screen
;              unless C:/etc/BOOTSCR.CFG says OFF, and returns.
; Builds:      BOOTSCR.SYS, in C:/sbin, by hc build (extended tools).
; Runs on:     the full workstation, from its boot hook only.
; Provenance:  house code (hc2000-emu), written for hc2000-boot-screen.
; ===========================================================================
    INCLUDE "../../bios-upgrade/workstation/ws.layout.inc"
ORG WsScreenAt
BootScrSys EQU 1
BootScrCpm3 EQU 0                 ; CP/M 2.9's screen (bootscr.inc: the 3.9 variant)
    JP Start
    INCLUDE "bootscr.inc"
ScreenEnd:
ASSERT ScreenEnd <= WsScreenLimit
