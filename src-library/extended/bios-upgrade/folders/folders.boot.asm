; ===========================================================================
; folders.boot.asm -- the C:-boot hook that brings in the folder resident
;
; What it is:  at every C: boot and warm boot the ROM loader restores
;              BOOTIMG.000 and enters the CCP at 0xC05C; the payload capture
;              points that entry here (hc2000-cpm-user-folders). The hook
;              reads SHELL.SYS (C:, user 0) to FolderLoad, puts the BDOS
;              filter in front of the BDOS ((0x0006) -> FolderTop) and the
;              warm-boot step in front of the BIOS's WBOOT entry (the jump
;              table word at (0x0001) + 1; page zero keeps pointing at the
;              BIOS, as CP/M programs expect), and enters the
;              folder CCP in the drive and folder the person was in (kept
;              across a warm boot at FolderStash). Without SHELL.SYS, or
;              with one that is not exactly a folder resident of this ABI, it
;              puts the entry's own three bytes back and enters the stock CCP
;              with the loader's registers, as before.
; Builds:      assembled at FolderHook. The payload capture (CBootPayloadTests)
;              writes it into payload region R1, the three bytes it replaces
;              at 0xC05C into FolderBootOriginal, and JP FolderBoot at 0xC05C.
; Runs on:     extended HC2000, C:-boot, with the HDD resident at 0x9000; from
;              the loader's own stack, so it uses its own.
; Interface:   FolderBoot, entered by a jump; never returns. BDOS 15 open,
;              16 close, 20 read sequential, 26 set DMA, 32 set user.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
INCLUDE "folders.place.inc"
INCLUDE "folders.layout.inc"
INCLUDE "folders.boot.inc"
