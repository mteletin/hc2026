; ===========================================================================
; folders.asm -- FOLDERS.COM, show and change a drive's folder names and path
;
; What it is:  a tool of the folder layer (hc2000-cpm-user-folders):
;                FOLDERS               lists the current drive's 16 folders
;                                      and its search path
;                FOLDERS n /NAME       names user area n (0-15); a name
;                                      starts with "/", may nest ("/opt/tp"),
;                                      at most 15 characters, kept in lower
;                                      case, and no two folders share one
;                FOLDERS PATH /a /b    sets the search path, up to 7 folders
;              MKDIR and RMDIR (mkdir.asm, rmdir.asm) share its body,
;              folders.tool.inc, which says how a change is kept.
; Builds:      FOLDERS.COM, onto the utilities disks and the prepared C:.
; Runs on:     extended HC2000 with the folder resident (SHELL.SYS); loads
;              at ORG 0x0100.
; Interface:   CP/M transient; see folders.tool.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "../../bios-upgrade/folders/folders.layout.inc"
FoldersVerb EQU 0
ORG 0x0100
    INCLUDE "folders.tool.inc"
