; ===========================================================================
; cpm39.bootscr.inc -- the boot screen's 3.9 variant, shared by BOOTSCR.SYS
;                      (cpm39.bootscr.asm) and BOOTSCR.COM (cpm39.bootcom.asm)
;
; What it is:  hc2000-cpm39. The boot screen (src-library/extended/tools/
;              bootscr/bootscr.inc, the same source as CP/M 2.9's) with
;              BootScrCpm3 = 1: the title "HC2000   CP/M 3.9   (3.1
;              COMPATIBLE)", the CP/M line from call 116's 39h, yellow labels
;              and bar. The includer sets the ORG and BootScrSys: 1 for the
;              screen the shell runs at a cold start (ten seconds, a key
;              pauses it, unless C:/etc/BOOTSCR.CFG says OFF; then the theme
;              of C:/etc/THEME.CFG), 0 for the command (BOOTSCR says the
;              setting, BOOTSCR ON and OFF change it, BOOTSCR SHOW shows the
;              screen now).
; Interface:   what bootscr.inc asks of a 3.9 includer: ConsoleAttr (the ROM
;              console's attribute in the HC screen's bank, as on 2.9),
;              Cpm3ConToHc (CON: onto the HC screen, @COVEC = CRT, keeping
;              what it was) and Cpm3ConBack (@COVEC as it was), both through
;              BDOS 49.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
BootScrCpm3     EQU 1
ConsoleAttr     EQU 0xDB0C
    JP Start
INCLUDE "../../../../src-library/extended/tools/bootscr/bootscr.inc"

; Cpm3ConToHc: @COVEC (SCB 24h) kept, then CRT (bit 15): the console on the HC
; screen while the boot screen draws there.
Cpm3ConToHc:
    LD DE,Cpm3CovecGet
    LD C,49
    CALL Bdos
    LD (Cpm3Covec),HL
    LD HL,0x8000
    LD (Cpm3CovecSet+2),HL
    LD DE,Cpm3CovecSet
    LD C,49
    JP Bdos
; Cpm3ConBack: @COVEC as Cpm3ConToHc found it; nothing when it did not run (no
; card: CON: stayed where it was).
Cpm3ConBack:
    LD HL,(Cpm3Covec)
    LD A,H
    OR L
    RET Z
    LD (Cpm3CovecSet+2),HL
    LD DE,Cpm3CovecSet
    LD C,49
    JP Bdos
Cpm3CovecGet: DB 0x24,0x00
Cpm3CovecSet: DB 0x24,0xFE,0,0
Cpm3Covec:    DW 0
