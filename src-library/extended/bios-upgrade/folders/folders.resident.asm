; ===========================================================================
; folders.resident.asm -- the folder resident: folder CCP and BDOS filter (SHELL.SYS)
;
; What it is:  the folder layer of hc2000-cpm-user-folders, as one image:
;              - the folder CCP: it prints "d:/folder>", reads a line, and
;                handles "d:" (select drive), the built-ins USER, DIR, TYPE,
;                CD, ERA, REN and SAVE, and otherwise loads and starts
;                name.COM from the current folder or along the search path.
;                It started as the CP/NET CCP.SPR (cpnet.ccp.asm). Not
;                complete: no SUBMIT yet.
;              - the part that stays above the TPA (FolderTop): a header,
;                the BDOS filter with CP/M 3's user-0 fallback
;                (folders.bdos.inc) and the warm-boot step that keeps the
;                drive and folder across a C: warm boot.
; Builds:      SHELL.SYS for the C:-boot machine, the bytes FolderLoad..FolderLimit-1
;              (folders.layout.inc), loaded whole at every boot and warm boot
;              by the C:-boot hook (folders.boot.asm).
; Runs on:     extended HC2000 on CP/M 2.2, C:-boot with the HDD resident at
;              0x9000; (0x0006) points at FolderTop.
; Interface:   FolderTop header (folders.layout.inc). CcpEnter: C = user * 16
;              + drive; never returns. BDOS: 2 console output, 9 print
;              string, 10 read console buffer, 13 reset disks, 14 select
;              disk, 25 current disk, 32 user, and the file calls of the
;              includes. Own 128-byte stack inside the image.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
INCLUDE "folders.place.inc"
INCLUDE "folders.layout.inc"
INCLUDE "folders.shell.inc"
