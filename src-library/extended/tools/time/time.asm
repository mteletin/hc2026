; ===========================================================================
; time.asm -- TIME.COM, print the host's current date and time
;
; What it is:  a CP/M command with no arguments. On an extended HC2000 with
;              host clock support, it reads the clock port and prints the
;              current date and time (YYYY-MM-DD HH:MM:SS DOW). On a machine
;              without a clock (the original HC2000), it reports that no
;              clock is available and returns cleanly to the CCP.
; Builds:      TIME.COM, assembled with Hc2000.Asm.
; Runs on:     any CP/M 2.2 machine. Loads at ORG 0x0100 (CP/M TPA) and
;              returns to the CCP.
; Interface:   CP/M transient, no arguments. BDOS at 0x0005: 9 = print string.
; ===========================================================================

    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"
    INCLUDE "time/1/time.inc"

ORG 0x0100

    LD (CcpSp),SP
    LD SP,Stack

    ; Read time from clock port into TimeBuf
    LD HL,TimeBuf
    CALL TimeRead
    JR C,NoClock

    ; Format time buffer into StrBuf
    LD HL,TimeBuf
    LD DE,StrBuf
    CALL TimeFormat

    ; Append CR, LF, '$'
    ; TimeFormat produces 23 characters: "YYYY-MM-DD HH:MM:SS DOW"
    LD HL,StrBuf + 23
    LD (HL),CHAR_CR
    INC HL
    LD (HL),CHAR_LF
    INC HL
    LD (HL),'$'

    LD DE,StrBuf
    CALL Print
    JR Exit

NoClock:
    LD DE,MsgNoClock
    CALL Print

Exit:
    LD SP,(CcpSp)
    RET

Print:
    LD C,C_WRITESTR
    JP BDOS

; ---------------------------------------------------------------------------
; Routines from time.inc
    TIME_CODE

; ---------------------------------------------------------------------------
; Data and storage

MsgNoClock:
    DB "No clock available.",CHAR_CR,CHAR_LF,'$'

CcpSp:
    DW 0

TimeBuf:
    DS 8

StrBuf:
    DS 32

    DS 64
Stack:

    ASSERT $ < 0x2000
