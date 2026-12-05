; ===========================================================================
; x4load.inc -- the X4 maths card for programs that do not know it (call 121)
;
; What it is:  hc2000-x4-workstation. The shell calls 121 right before it
;              starts a program at 0100h. With the X4 card answering, a
;              Turbo Pascal program (the runtime TURBO, TURBOX and TPC put in
;              front of every program they compile) gets its real arithmetic
;              and functions done by the card: glue goes to the top of the
;              program area, which the runtime leaves unused (its end, the
;              compiler's default, is 2B3h under the BDOS), and the runtime's
;              entry points jump to it. The glue asks the card; when the card
;              says no (no card, another program's operation, an error such
;              as a division by zero), it runs the runtime's own code, which
;              gives its own error or result. Nothing changes on the disk.
;              MBASIC 5.2: its single * and /, double +, -, * and /, and SQR,
;              SIN, COS, ATN, LOG and EXP the same way; MBASIC takes all the
;              memory (0006h) names, so its glue goes under the BDOS entry,
;              which then points at a jump to the old one (every warm boot
;              sets it again). The card works in the programs' own formats
;              as their own code does, to the last bit, so the programs print
;              the same with it and without it.
; Builds:      part of BDOS.SYS (bdos.sys.asm), from X4At in the BDOS's page;
;              the glue is assembled for where it runs (PHASE X4TpAt, X4MbAt).
; Interface:   call 121: HL = 0 nothing done, 1 Turbo Pascal's glue put in,
;              2 MBASIC's.
; Provenance:  house code (hc2000-emu); the runtime's entry points and their
;              first bytes are Turbo Pascal 1.00's (turbo.asm).
; ===========================================================================
; X4TpAt (the glue, under the BDOS and above the runtime's end), X4MbAt
; (MBASIC's glue, the new BDOS entry) and X4GlueLimit (the BDOS's entry) are
; the image's layout (v2.layout.inc for CP/M 2.9).
MbFac       EQU 0x0C23            ; MBASIC's FAC: a double from here, a single its last 4 bytes
MbArg       EQU 0x0C30            ; and the second double operand
X4Command   EQU 0x7A9D
X4Data      EQU 0x7B9D

X4Load:
    LD HL,0
    LD BC,X4Command
    IN A,(C)
    AND 0xF0
    CP 0x10
    RET NZ                        ; no card answers this Z80
; Turbo Pascal: its runtime's mark at 0103h, then every entry point as the
; 1.00 runtime has it.
    LD A,(0x0103)
    CP 0x34
    JR NZ,X4LoadBasic
    LD A,(0x0104)
    CP 0x12
    JR NZ,X4LoadBasic
    LD IX,X4TpSites
X4LoadCheck:
    LD L,(IX+0)
    LD H,(IX+1)
    LD A,H
    OR L
    JR Z,X4LoadRoom
    PUSH IX
    POP DE
    INC DE
    INC DE
    LD B,4
X4LoadByte:
    LD A,(DE)
    CP (HL)
    JR NZ,X4LoadNone
    INC DE
    INC HL
    DJNZ X4LoadByte
    LD DE,8
    ADD IX,DE
    JR X4LoadCheck
; The program's end (the word at 1D7Ah is its end less 80h, as the compiler
; starts every program) at or under the glue.
X4LoadRoom:
    LD A,(0x1D79)
    CP 0x21                       ; LD HL,end-80h
    JR NZ,X4LoadNone
    LD HL,(0x1D7A)
    LD DE,0x80
    ADD HL,DE
    JR C,X4LoadNone
    EX DE,HL
    LD HL,X4TpAt
    OR A
    SBC HL,DE
    JR C,X4LoadNone
    LD HL,X4TpImage
    LD DE,X4TpAt
    LD BC,X4TpSize
    LDIR
    LD IX,X4TpSites
X4LoadPatch:
    LD L,(IX+0)
    LD H,(IX+1)
    LD A,H
    OR L
    JR Z,X4LoadDone
    LD (HL),0xC3                  ; JP the glue's entry
    INC HL
    LD A,(IX+6)
    LD (HL),A
    INC HL
    LD A,(IX+7)
    LD (HL),A
    LD DE,8
    ADD IX,DE
    JR X4LoadPatch
X4LoadDone:
    LD HL,1
    RET
X4LoadNone:
    LD HL,0
    RET

; MBASIC 5.2: every patch site as MBASIC.COM has it, and (0006h) the shell's.
X4LoadBasic:
    LD IX,X4MbSites
X4LoadBasicCheck:
    LD L,(IX+0)
    LD H,(IX+1)
    LD A,H
    OR L
    JR Z,X4LoadBasicRoom
    PUSH IX
    POP DE
    INC DE
    INC DE
    LD B,3
X4LoadBasicByte:
    LD A,(DE)
    CP (HL)
    JR NZ,X4LoadNone
    INC DE
    INC HL
    DJNZ X4LoadBasicByte
    LD DE,7
    ADD IX,DE
    JR X4LoadBasicCheck
X4LoadBasicRoom:
    LD HL,(6)
    LD DE,X4MbAt+X4MbSize
    OR A
    SBC HL,DE
    JR C,X4LoadNone               ; the BDOS entry is already lower than the glue's end
    LD HL,X4MbImage
    LD DE,X4MbAt
    LD BC,X4MbSize
    LDIR
    LD HL,(6)
    LD (X4MbAt+1),HL              ; the glue's first jump: on to the BDOS entry as it was
    LD HL,X4MbAt
    LD (6),HL                     ; MBASIC's memory ends under the glue
    LD IX,X4MbSites
X4LoadBasicPatch:
    LD L,(IX+0)
    LD H,(IX+1)
    LD A,H
    OR L
    JR Z,X4LoadBasicDone
    LD (HL),0xC3
    INC HL
    LD A,(IX+5)
    LD (HL),A
    INC HL
    LD A,(IX+6)
    LD (HL),A
    LD DE,7
    ADD IX,DE
    JR X4LoadBasicPatch
X4LoadBasicDone:
    LD HL,2
    RET

; MBASIC 5.2's entry points: the address, its first three bytes, the glue's
; entry. A single + or - stays MBASIC's own: it takes MBASIC about 800
; T-states, less than a trip to the card.
X4MbSites:
    DW 0x2708
    DB 0xCD,0x44,0x28
    DW X4MbFmul
    DW 0x276E
    DB 0xCD,0x44,0x28
    DW X4MbFdiv
    DW 0x2C25
    DB 0x21,0x37,0x0C
    DW X4MbDadd
    DW 0x2C1E
    DB 0x21,0x36,0x0C
    DW X4MbDsub
    DW 0x2D63
    DB 0xCD,0x44,0x28
    DW X4MbDmul
    DW 0x2E47
    DB 0x3A,0x37,0x0C
    DW X4MbDdiv
    DW 0x36FA
    DB 0xCD,0x98,0x28
    DW X4MbSqr
    DW 0x38AC
    DB 0x3A,0x2A,0x0C
    DW X4MbSin
    DW 0x38A6
    DB 0x21,0x1C,0x39
    DW X4MbCos
    DW 0x394E
    DB 0xCD,0x44,0x28
    DW X4MbAtn
    DW 0x26C2
    DB 0xCD,0x44,0x28
    DW X4MbLog
    DW 0x3757
    DB 0x01,0x38,0x81
    DW X4MbExp
    DW 0

; The runtime's entry points: the address, its first four bytes (the glue's
; own copy runs them, then goes on in the runtime), the glue's entry.
X4TpSites:
    DW 0x0976
    DB 0xCD,0x99,0x09,0xD0
    DW X4TpAdd
    DW 0x097F
    DB 0xCD,0x0D,0x0A,0x18
    DW X4TpSub
    DW 0x0987
    DB 0xCD,0x23,0x0A,0x18
    DW X4TpMul
    DW 0x098C
    DB 0xD9,0x7D,0xB7,0xD9
    DW X4TpDiv
    DW 0x0BD2
    DB 0x7D,0xB7,0xC8,0xCB
    DW X4TpSqrt
    DW 0x0C0B
    DB 0xD9,0xCD,0x1A,0x0F
    DW X4TpCos
    DW 0x0C13
    DB 0xD9,0xCD,0x1A,0x0F
    DW X4TpSin
    DW 0x0CB7
    DB 0x2C,0x2D,0x3E,0x04
    DW X4TpLn
    DW 0x0D42
    DB 0xD9,0xCD,0x2E,0x0F
    DW X4TpExp
    DW 0x0DD2
    DB 0x7D,0xB7,0xC8,0xDD
    DW X4TpAtan
    DW 0

; ---------------------------------------------------------------------------
; The glue, where it runs. A real in the registers: L the exponent, H E D C B
; the fraction from its low byte, the sign in B's bit 7 (as the runtime
; loads one, and as the card's Turbo Pascal format holds it in memory). A
; two-operand routine has the left one in the main registers and the right
; one in the others; the result comes back in the main registers.
X4TpImage:
PHASE X4TpAt
X4TpAdd:
    LD A,1
    JR X4TpTwo
X4TpSub:
    LD A,2
    JR X4TpTwo
X4TpMul:
    LD A,3
    JR X4TpTwo
X4TpDiv:
    LD A,4
    JR X4TpTwo
X4TpSqrt:
    LD A,6
    JR X4TpOne
X4TpSin:
    LD A,8
    JR X4TpOne
X4TpCos:
    LD A,9
    JR X4TpOne
X4TpAtan:
    LD A,10
    JR X4TpOne
X4TpLn:
    LD A,11
    JR X4TpOne
X4TpExp:
    LD A,12
X4TpOne:
    LD (X4TpOp),A
    LD (X4TpLeft),HL
    LD (X4TpLeft+2),DE
    LD (X4TpLeft+4),BC
    LD HL,0
    LD (X4TpRight),HL
    LD (X4TpRight+2),HL
    LD (X4TpRight+4),HL
    JR X4TpGo
X4TpTwo:
    LD (X4TpOp),A
    LD (X4TpLeft),HL
    LD (X4TpLeft+2),DE
    LD (X4TpLeft+4),BC
    EXX
    LD (X4TpRight),HL
    LD (X4TpRight+2),DE
    LD (X4TpRight+4),BC
    EXX
X4TpGo:
    CALL X4TpRun
    JR C,X4TpOwn
    LD HL,(X4TpResult)
    LD DE,(X4TpResult+2)
    LD BC,(X4TpResult+4)
    RET
; The card said no: the operands back as they came (the right one only for
; the four with two; the others leave the other registers as they were), and
; the runtime's own code for the operation.
X4TpOwn:
    LD A,(X4TpOp)
    CP 5
    JR NC,X4TpOwnOne
    LD HL,(X4TpRight)
    LD DE,(X4TpRight+2)
    LD BC,(X4TpRight+4)
    EXX
X4TpOwnOne:
    LD A,(X4TpOp)
    ADD A,A
    LD HL,X4TpOwnCode-2
    ADD A,L
    LD L,A
    JR NC,X4TpOwnAt
    INC H
X4TpOwnAt:
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    PUSH HL
    LD HL,(X4TpLeft)
    LD DE,(X4TpLeft+2)
    LD BC,(X4TpLeft+4)
    RET                           ; to the runtime's own code
X4TpOwnCode:
    DW X4TpOwnAdd, X4TpOwnSub, X4TpOwnMul, X4TpOwnDiv, 0, X4TpOwnSqrt
    DW 0, X4TpOwnSin, X4TpOwnCos, X4TpOwnAtan, X4TpOwnLn, X4TpOwnExp
; Each routine's first instructions, then on in the runtime.
X4TpOwnAdd:
    CALL 0x0999
    JP 0x0979
X4TpOwnSub:
    CALL 0x0A0D
    JP 0x0982
X4TpOwnMul:
    CALL 0x0A23
    JP 0x098A
X4TpOwnDiv:
    EXX
    LD A,L
    OR A
    JP 0x098F
X4TpOwnSqrt:
    LD A,L
    OR A
    RET Z
    JP 0x0BD5
X4TpOwnCos:
    EXX
    CALL 0x0F1A
    JP 0x0C0F
X4TpOwnSin:
    EXX
    CALL 0x0F1A
    JP 0x0C17
X4TpOwnLn:
    INC L
    DEC L
    LD A,4
    JP 0x0CBB
X4TpOwnExp:
    EXX
    CALL 0x0F2E
    JP 0x0D46
X4TpOwnAtan:
    LD A,L
    OR A
    RET Z
    JP 0x0DD5

; X4TpRun: the request below to the card, the short way: START, wait while it
; is busy, how it stands (6), the result (5). CF when the card did not do it.
; Clobbers A, BC, DE, HL.
X4TpRun:
    LD BC,X4Command
    LD A,1
    OUT (C),A                     ; a request begins
    LD HL,X4TpRequest
    LD B,HIGH(X4Data)
    LD E,32
X4TpRunOut:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC E
    JR NZ,X4TpRunOut
    LD B,HIGH(X4Command)
    LD A,2
    OUT (C),A                     ; START
    LD B,HIGH(X4Data)
    IN A,(C)
    IN A,(C)
    IN A,(C)                      ; its admission
    OR A
    JR NZ,X4TpRunNo
    LD B,HIGH(X4Command)
X4TpRunWait:
    IN A,(C)
    RRA
    JR C,X4TpRunWait              ; busy
    LD A,6
    OUT (C),A                     ; how it stands
    LD B,HIGH(X4Data)
    LD E,9
X4TpRunHead:
    IN A,(C)
    DEC E
    JR NZ,X4TpRunHead             ; A = the state
    CP 2
    JR NZ,X4TpRunNo               ; not done: an error, the runtime's own code says which
    LD B,HIGH(X4Command)
    LD A,5
    OUT (C),A                     ; to the result
    LD B,HIGH(X4Data)
    LD HL,X4TpResult
    LD E,6
X4TpRunIn:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,X4TpRunIn
    LD B,HIGH(X4Command)
    LD A,3
    OUT (C),A                     ; the exchange ends
    OR A
    RET
X4TpRunNo:
    LD BC,X4Command
    LD A,3
    OUT (C),A
    SCF
    RET

; START: version 1, operation 1, 24 bytes, 0, the tag; then the operation,
; Turbo Pascal's format (7) in and out, no options, the operands (8 bytes
; each, the real's 6 then 0s) and 4 zeros.
X4TpRequest:  DB 1,1,24,0,"X4TP"
X4TpOp:       DB 0
              DB 7,7,0
X4TpLeft:     DS 8,0
X4TpRight:    DS 8,0
              DS 4,0
X4TpResult:   DS 6,0
DEPHASE
X4TpSize EQU $-X4TpImage
ASSERT X4TpAt+X4TpSize <= X4GlueLimit

; ---------------------------------------------------------------------------
; MBASIC's glue, where it runs. A single: BCDE (E the low byte, B the
; exponent) and the FAC's last four bytes, MBASIC's own format (the card's
; 5); a double: the FAC and the ARG, 8 bytes each (the card's 6). Two
; singles: the left in BCDE, the right in the FAC; two doubles: the FAC and
; the ARG. The result goes to the FAC.
X4MbImage:
PHASE X4MbAt
    JP 0                          ; the BDOS entry as it was (call 121 sets it)
X4MbFmul:
    LD A,3
    JR X4MbSingles
X4MbFdiv:
    LD A,4
X4MbSingles:
    LD (X4MbOp),A
    LD (X4MbLeft),DE
    LD (X4MbLeft+2),BC
    LD HL,(MbFac+4)
    LD (X4MbRight),HL
    LD HL,(MbFac+6)
    LD (X4MbRight+2),HL
    LD HL,0
    LD (X4MbLeft+4),HL
    LD (X4MbLeft+6),HL
    LD (X4MbRight+4),HL
    LD (X4MbRight+6),HL
    LD A,5
    JR X4MbGo
X4MbDadd:
    LD A,1
    JR X4MbDoubles
X4MbDsub:
    LD A,2
    JR X4MbDoubles
X4MbDmul:
    LD A,3
    JR X4MbDoubles
X4MbDdiv:
    LD A,4
X4MbDoubles:
    LD (X4MbOp),A
    LD HL,MbFac
    LD DE,X4MbLeft
    LD BC,8
    LDIR
    LD HL,MbArg
    LD BC,8
    LDIR
    LD A,6
    JR X4MbGo
X4MbSqr:
    LD A,6
    JR X4MbOne
X4MbSin:
    LD A,8
    JR X4MbOne
X4MbCos:
    LD A,9
    JR X4MbOne
X4MbAtn:
    LD A,10
    JR X4MbOne
X4MbLog:
    LD A,11
    JR X4MbOne
X4MbExp:
    LD A,12
X4MbOne:
    LD (X4MbOp),A
    PUSH BC
    PUSH DE
    LD HL,(MbFac+4)
    LD (X4MbLeft),HL
    LD HL,(MbFac+6)
    LD (X4MbLeft+2),HL
    LD HL,0
    LD (X4MbLeft+4),HL
    LD (X4MbLeft+6),HL
    LD (X4MbRight),HL
    LD (X4MbRight+2),HL
    LD (X4MbRight+4),HL
    LD (X4MbRight+6),HL
    POP DE
    POP BC
    LD A,5
X4MbGo:
    LD (X4MbFormat),A
    LD (X4MbFormat+1),A
    PUSH BC
    PUSH DE
    CALL X4MbRun
    POP DE
    POP BC
    JR C,X4MbOwn
    LD A,(X4MbFormat)
    CP 6
    JR Z,X4MbDouble
    LD HL,(X4MbResult)
    LD (MbFac+4),HL
    LD HL,(X4MbResult+2)
    LD (MbFac+6),HL
    RET
X4MbDouble:
    LD HL,X4MbResult
    LD DE,MbFac
    LD BC,8
    LDIR
    RET
; The card said no: MBASIC's own code, BCDE as it came.
X4MbOwn:
    PUSH HL
    PUSH DE
    LD A,(X4MbOp)
    LD E,A
    LD A,(X4MbFormat)
    CP 6
    LD A,E
    JR NZ,X4MbOwnPick
    ADD A,12                      ; the doubles' four after the singles' twelve
X4MbOwnPick:
    ADD A,A
    LD HL,X4MbOwnCode-2
    ADD A,L
    LD L,A
    JR NC,X4MbOwnAt
    INC H
X4MbOwnAt:
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    POP DE
    EX (SP),HL                    ; the code's address on the stack, HL back
    RET
X4MbOwnCode:
    DW 0, 0, X4MbOwnFmul, X4MbOwnFdiv, 0, X4MbOwnSqr
    DW 0, X4MbOwnSin, X4MbOwnCos, X4MbOwnAtn, X4MbOwnLog, X4MbOwnExp
    DW X4MbOwnDadd, X4MbOwnDsub, X4MbOwnDmul, X4MbOwnDdiv
X4MbOwnFmul:
    CALL 0x2844
    JP 0x270B
X4MbOwnFdiv:
    CALL 0x2844
    JP 0x2771
X4MbOwnDadd:
    LD HL,0x0C37
    JP 0x2C28
X4MbOwnDsub:
    LD HL,0x0C36
    JP 0x2C21
X4MbOwnDmul:
    CALL 0x2844
    JP 0x2D66
X4MbOwnDdiv:
    LD A,(0x0C37)
    JP 0x2E4A
X4MbOwnSqr:
    CALL 0x2898
    JP 0x36FD
X4MbOwnSin:
    LD A,(0x0C2A)
    JP 0x38AF
X4MbOwnCos:
    LD HL,0x391C
    JP 0x38A9
X4MbOwnAtn:
    CALL 0x2844
    JP 0x3951
X4MbOwnLog:
    CALL 0x2844
    JP 0x26C5
X4MbOwnExp:
    LD BC,0x8138
    JP 0x375A

; X4MbRun: as X4TpRun, the result's width from the format (4 or 8).
X4MbRun:
    LD BC,X4Command
    LD A,1
    OUT (C),A
    LD HL,X4MbRequest
    LD B,HIGH(X4Data)
    LD E,32
X4MbRunOut:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC E
    JR NZ,X4MbRunOut
    LD B,HIGH(X4Command)
    LD A,2
    OUT (C),A
    LD B,HIGH(X4Data)
    IN A,(C)
    IN A,(C)
    IN A,(C)
    OR A
    JR NZ,X4MbRunNo
    LD B,HIGH(X4Command)
X4MbRunWait:
    IN A,(C)
    RRA
    JR C,X4MbRunWait
    LD A,6
    OUT (C),A
    LD B,HIGH(X4Data)
    LD E,9
X4MbRunHead:
    IN A,(C)
    DEC E
    JR NZ,X4MbRunHead
    CP 2
    JR NZ,X4MbRunNo
    LD B,HIGH(X4Command)
    LD A,5
    OUT (C),A
    LD B,HIGH(X4Data)
    LD HL,X4MbResult
    LD E,8
X4MbRunIn:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,X4MbRunIn
    LD B,HIGH(X4Command)
    LD A,3
    OUT (C),A
    OR A
    RET
X4MbRunNo:
    LD BC,X4Command
    LD A,3
    OUT (C),A
    SCF
    RET

X4MbRequest:  DB 1,1,24,0,"X4MB"
X4MbOp:       DB 0
X4MbFormat:   DB 5,5,0
X4MbLeft:     DS 8,0
X4MbRight:    DS 8,0
              DS 4,0
X4MbResult:   DS 8,0
DEPHASE
X4MbSize EQU $-X4MbImage
ASSERT X4MbAt+X4MbSize <= X4GlueLimit
