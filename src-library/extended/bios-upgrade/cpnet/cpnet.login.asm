; ===========================================================================
; cpnet.login.asm -- NETLOGIN.COM, log in to a CP/NET server
;
; What it is:  "NETLOGIN n" asks for the password of server n (0-255),
;              reads exactly 8 characters without echo, and calls the
;              CP/NET login function (BDOS 64) of the installed requester.
;              It prints LOGIN OK, LOGIN FAILED, a cancel/invalid message or
;              its usage line, wipes the password from memory on every path
;              that read one, and warm-boots. It refuses to run (and never
;              calls BDOS 64) when the house requester is not installed.
; Builds:      NETLOGIN.COM (NETLOGIN-CANDIDATE.COM, and on HC2000-CPNET.DSK),
;              by tools/CpNetSprBuilder with cpnet.utility.inc pasted in.
; Runs on:     extended HC2000 on CP/M 2.2 after NETINST (the CP/NET
;              requester NDOS.SPR installed); loads at ORG 0x0100 (TPA).
; Interface:   CP/M transient; argument: server id in the command tail.
;              BDOS: 6 direct console I/O (E = 0xFF: read a key, no echo),
;              9 print string, 64 CP/NET login (DE = server id byte followed
;              by the 8-byte password; A = 0 accepted). Own 128-byte stack.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.login.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground login utility for the independently authored requester.
; 0: CP/M 2.2. tools/CpNetSprBuilder sets it to 1 for the CP/M 3 build, whose
; requester check asks the RSX NDOS3 (cpnet.utility.inc).
CpNetRsx EQU 0
ORG 0x0100
; Entry from the CCP. Check the requester first, then the tail: one number
; 0-255 and nothing after it; the number is the first byte of the login
; record (LoginParameter).
NetLogin:
    LD SP,LoginStackTop
    CALL UtilityCheckRequester
    JP C,LoginUnavailable
    CALL UtilityTail
    JP C,LoginUsage
    CALL UtilityNumber
    JP C,LoginUsage
    LD (LoginParameter),A
    CALL UtilitySkipSpaces
    LD A,(HL)
    OR A
    JP NZ,LoginUsage
    LD DE,LoginPrompt
    LD C,9
    CALL 5
; LoginKey: BDOS 6 with E = 0xFF returns a key without echo, or 0 when no
; key is waiting (then poll again). Enter submits, Esc cancels, Backspace
; or DEL erases one character, other control keys cancel, printable keys
; (32-126) are stored. A ninth character cancels too.
LoginKey:
    LD E,0xFF
    LD C,6
    CALL 5
    OR A
    JR Z,LoginKey
    CP 13
    JR Z,LoginEnter
    CP 27
    JR Z,LoginBad
    CP 8
    JR Z,LoginBackspace
    CP 127
    JR Z,LoginBackspace
    CP 32
    JR C,LoginBad
    CP 127
    JR NC,LoginBad
; Store the key at LoginParameter+1+length and count it.
    LD E,A
    LD A,(LoginLength)
    CP 8
    JR NC,LoginBad
    LD L,A
    LD H,0
    LD BC,LoginParameter+1
    ADD HL,BC
    LD (HL),E
    LD A,(LoginLength)
    INC A
    LD (LoginLength),A
    JR LoginKey
LoginBackspace:
    LD A,(LoginLength)
    OR A
    JR Z,LoginKey
    DEC A
    LD (LoginLength),A
    LD L,A
    LD H,0
    LD DE,LoginParameter+1
    ADD HL,DE
    LD (HL),0
    JR LoginKey
; LoginEnter: only exactly 8 characters are submitted. BDOS 64 (CP/NET
; login) with DE = LoginParameter. The password is wiped before the result
; is looked at; A = 0 means the server accepted it.
LoginEnter:
    LD A,(LoginLength)
    CP 8
    JR NZ,LoginBad
    LD DE,LoginParameter
    LD C,64
    CALL 5
    PUSH AF
    CALL LoginClear
    POP AF
    OR A
    JR NZ,LoginDenied
    LD DE,LoginOk
    JR LoginMessage
; LoginBad: cancelled or invalid input, password wiped, nothing sent.
LoginBad:
    CALL LoginClear
    LD DE,LoginInvalid
    JR LoginMessage
LoginUnavailable:
    LD DE,LoginNotInstalled
    JR LoginMessage
LoginUsage:
    LD DE,LoginHelp
    JR LoginMessage
LoginDenied:
    LD DE,LoginFailed
; LoginMessage: BDOS 9 prints the $-terminated text at DE, then warm boot.
LoginMessage:
    LD C,9
    CALL 5
    JP 0
; LoginClear: zero the 8 password bytes and the typed length.
LoginClear:
    LD HL,LoginParameter+1
    LD B,8
LoginClearByte:
    LD (HL),0
    INC HL
    DJNZ LoginClearByte
    XOR A
    LD (LoginLength),A
    RET
; The BDOS 64 login record: byte 0 = server id, bytes 1-8 = password.
LoginParameter: DEFS 9,0
LoginLength: DB 0
LoginPrompt: DB "PASSWORD (8 CHARACTERS): $"
LoginOk: DB 13,10,"LOGIN OK",13,10,'$'
LoginFailed: DB 13,10,"LOGIN FAILED",13,10,'$'
LoginInvalid: DB 13,10,"LOGIN CANCELLED OR INVALID",13,10,'$'
LoginHelp: DB "USE NETLOGIN server-id (0-255)",13,10,'$'
LoginNotInstalled: DB "CP/NET NOT INSTALLED",13,10,'$'
INCLUDE "cpnet.utility.inc"
LoginStack: DEFS 128,0
LoginStackTop:
