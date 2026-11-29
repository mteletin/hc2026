    ASSERT LIB_CONSOLE_VERSION == 1
; ===========================================================================
; console.inc -- CP/M console text through the BDOS, version 1
;
; What it is:  the console output the tools share instead of keeping their
;              own copies: the text constants, and the Print routine six
;              extended tools carried word for word.
; Builds:      nothing on its own; a program INCLUDEs it after bdos.inc and
;              expands CONSOLE_PRINT_CODE once, where its routine may sit.
; Runs on:     every target (CP/M 2.2 BDOS functions 2 and 9 only).
; Interface:   CONSOLE_PRINT_CODE name: expands "name:", the routine that
;              prints from DE up to a '$' (BDOS 9). It clobbers A, BC, DE, HL.
;              The tools call theirs Print; X2INST calls it Say.
;              CONSOLE_CRLF_TEXT name: "name: DB 13,10,'$'", a line end for it.
; Provenance:  house code (hc2000-emu), written for hc2000-asmlib-build-system;
;              the routine is the one in mfmt, hdfmt, drvsel, ramstat, sum and
;              x2.init, so their bytes do not change.
; ===========================================================================
LIB_CONSOLE_VERSION EQU 1
    ASSERT C_WRITESTR == 9      ; bdos.inc comes first

CHAR_CR      EQU 13       ; carriage return
CHAR_LF      EQU 10       ; line feed
CHAR_EOS     EQU '$'      ; the end of a BDOS 9 string

CONSOLE_PRINT_CODE MACRO name
; name: BDOS 9 (print string), DE = text ending in '$'. Clobbers A, BC, DE, HL.
name:
    LD C,C_WRITESTR
    CALL BDOS
    RET
    ENDM

CONSOLE_CRLF_TEXT MACRO name
name:
    DB CHAR_CR,CHAR_LF,CHAR_EOS
    ENDM
