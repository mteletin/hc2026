    ASSERT LIB_TIME_VERSION == 1
; ===========================================================================
; time.inc -- host date and time access, CP/M date conversion, version 1
;
; What it is:  the shared routines for the extended HC2000 clock port (0x709D),
;              converting to and from the CP/M day count (day 1 = 1978-01-01),
;              BCD conversion, and formatting civil date/time strings.
;              Decision hc2000-host-clock-time.
; Builds:      nothing on its own; a program INCLUDEs it after targets.inc and
;              uses the macros/routines where it needs them. Expands
;              TIME_CODE once where its routines may sit.
; Runs on:     any Z80 machine. On the extended HC2000, port 0x709D answers with
;              the host local civil date and time. On faithful machines the port
;              is unmapped and returns 0xFF, which TimeRead detects as no clock.
; Interface:   TIME_READ addr: read 8 bytes from port 0x709D into addr; CF=1 if no clock.
;              TIME_TO_CPM: (HL=Year, D=Month, E=Day) -> HL = CP/M day count (1=1978-01-01).
;              CPM_TO_TIME: (HL=CP/M day count) -> HL=Year, D=Month, E=Day.
;              BYTE_TO_BCD: A (0..99 binary) -> A (BCD).
;              BCD_TO_BYTE: A (BCD) -> A (0..99 binary).
;              TIME_FORMAT: format 8-byte time buffer at HL into DE as ASCII.
; Provenance:  house code (hc2000-emu), written for hc2000-host-clock-time.
; ===========================================================================

LIB_TIME_VERSION EQU 1
CLOCK_PORT       EQU 0x709D
TIME_BYTES       EQU 8

TIME_READ MACRO addr
    LD HL,addr
    CALL TimeRead
ENDM

TIME_TO_CPM MACRO
    CALL TimeToCpmDay
ENDM

CPM_TO_TIME MACRO
    CALL CpmDayToDate
ENDM

TIME_FORMAT MACRO
    CALL TimeFormat
ENDM

; The routines and tables; a program expands one of these once: TIME_CODE has
; them all, TIME_CODE_LEAN only what reading the clock as a CP/M day count and
; BCD needs (TimeRead, ByteToBcd, TimeToCpmDay, TimeMul16), as a BIOS's TIME
; entry does.
TIME_CODE MACRO
    TIME_CODE_PARTS 1
ENDM

TIME_CODE_LEAN MACRO
    TIME_CODE_PARTS 0
ENDM

TIME_CODE_PARTS MACRO full

; ---------------------------------------------------------------------------
; TimeRead: read 8 bytes from port 0x709D into buffer at HL.
;   HL+0: Year low
;   HL+1: Year high
;   HL+2: Month (1..12)
;   HL+3: Day (1..31)
;   HL+4: Hour (0..23)
;   HL+5: Minute (0..59)
;   HL+6: Second (0..59)
;   HL+7: DayOfWeek (0..6: 0=SUN..6=SAT)
; Returns: CF=0 on success, CF=1 on error / no clock.
; Clobbers: A, BC, DE, HL
TimeRead:
    PUSH HL
    LD B,TIME_BYTES
TrLoop:
    PUSH BC
    LD BC,CLOCK_PORT
    IN A,(C)
    LD (HL),A
    INC HL
    POP BC
    DJNZ TrLoop
    POP HL

    ; Validate the read bytes:
    PUSH HL
    ; Year in DE:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    ; If DE == 0xFFFF (unmapped port) -> error
    LD A,D
    AND E
    CP 0xFF
    JR Z,TrErrPop
    ; If DE < 1978 -> error
    LD BC,1978
    EX DE,HL
    OR A
    SBC HL,BC
    EX DE,HL
    JR C,TrErrPop

    ; Month (1..12):
    LD A,(HL)
    INC HL
    OR A
    JR Z,TrErrPop
    CP 13
    JR NC,TrErrPop

    ; Day (1..31):
    LD A,(HL)
    INC HL
    OR A
    JR Z,TrErrPop
    CP 32
    JR NC,TrErrPop

    ; Hour (0..23):
    LD A,(HL)
    INC HL
    CP 24
    JR NC,TrErrPop

    ; Minute (0..59):
    LD A,(HL)
    INC HL
    CP 60
    JR NC,TrErrPop

    ; Second (0..59):
    LD A,(HL)
    INC HL
    CP 60
    JR NC,TrErrPop

    ; DayOfWeek (0..6):
    LD A,(HL)
    CP 7
    JR NC,TrErrPop

    POP HL
    OR A            ; Clear carry
    RET

TrErrPop:
    POP HL
    SCF             ; Set carry
    RET

; ---------------------------------------------------------------------------
; ByteToBcd: convert binary byte in A (0..99) to BCD in A.
; Clobbers: BC
ByteToBcd:
    PUSH BC
    LD B,0
    LD C,A
BtbLoop:
    LD A,C
    CP 10
    JR C,BtbDone
    SUB 10
    LD C,A
    INC B
    JR BtbLoop
BtbDone:
    LD A,B
    RLCA
    RLCA
    RLCA
    RLCA
    OR C
    POP BC
    RET

IF full
; ---------------------------------------------------------------------------
; BcdToByte: convert BCD byte in A to binary byte in A (0..99).
; Clobbers: BC
BcdToByte:
    PUSH BC
    LD C,A
    AND 0x0F
    LD B,A         ; B = low nibble
    LD A,C
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F       ; A = high nibble (tens)
    LD C,A
    RLCA           ; *2
    RLCA           ; *4
    RLCA           ; *8
    ADD A,C        ; *9
    ADD A,C        ; *10
    ADD A,B        ; + units
    POP BC
    RET

ENDIF
; ---------------------------------------------------------------------------
; TimeToCpmDay: convert date to CP/M day count (day 1 = 1978-01-01).
;   In:   HL = Year (1978..2099)
;         D  = Month (1..12)
;         E  = Day (1..31)
;   Out:  HL = CP/M day count (1..N)
;         CF = 0 on success, CF = 1 on error
; Clobbers: A, BC, DE, HL
TimeToCpmDay:
    ; Validate Year >= 1978
    LD BC,1978
    OR A
    SBC HL,BC       ; HL = Year - 1978 (Y_diff)
    RET C           ; Year < 1978 -> CF=1
    ; Validate Month 1..12
    LD A,D
    OR A
    JR Z,TcdErr
    CP 13
    JR NC,TcdErr
    ; Validate Day 1..31
    LD A,E
    OR A
    JR Z,TcdErr
    CP 32
    JR NC,TcdErr

    PUSH DE         ; Save (D=Month, E=Day)
    PUSH HL         ; Save Y_diff

    ; Compute Y_diff * 365:
    LD BC,365
    CALL TimeMul16  ; HL = Y_diff * 365
    EX (SP),HL      ; (SP) = Y_diff * 365, HL = Y_diff

    ; Compute leaps = (Year - 1977) / 4 = (Y_diff + 1) / 4
    PUSH HL         ; Save Y_diff for leap check
    INC HL          ; Y_diff + 1
    SRL H
    RR L
    SRL H
    RR L            ; HL = leaps
    POP BC          ; BC = Y_diff
    ; Is this year a leap year? (Y_diff + 2) & 3 == 0
    LD A,C
    ADD A,2
    AND 3
    LD (TimeIsLeap),A   ; 0 = leap year

    EX (SP),HL      ; (SP) = leaps, HL = Y_diff * 365
    POP BC          ; BC = leaps
    ADD HL,BC       ; HL = Y_diff * 365 + leaps
    POP DE          ; DE = (D=Month, E=Day)

    ; Add cumulative days for month D:
    PUSH DE
    PUSH HL
    LD A,D
    DEC A           ; 0..11
    ADD A,A         ; word offset
    LD C,A
    LD B,0
    LD HL,TimeCumDays
    ADD HL,BC
    LD C,(HL)
    INC HL
    LD B,(HL)       ; BC = cumulative days before month D
    POP HL
    ADD HL,BC
    POP DE

    ; If leap year and Month > 2, add 1:
    LD A,D
    CP 3
    JR C,TcdAddDay
    LD A,(TimeIsLeap)
    OR A
    JR NZ,TcdAddDay
    INC HL          ; leap day!

TcdAddDay:
    LD C,E
    LD B,0
    ADD HL,BC       ; add Day
    OR A            ; Clear carry
    RET

TcdErr:
    SCF
    RET

IF full
; ---------------------------------------------------------------------------
; CpmDayToDate: convert CP/M day count (day 1 = 1978-01-01) to date.
;   In:   HL = CP/M day count (1..N)
;   Out:  HL = Year (1978..2099)
;         D  = Month (1..12)
;         E  = Day (1..31)
;         CF = 0 on success, CF = 1 on error
; Clobbers: A, BC, DE, HL
CpmDayToDate:
    LD A,H
    OR L
    SCF
    RET Z           ; HL == 0 -> CF=1

    LD DE,1978      ; DE = Year
CddYearLoop:
    ; Days in year DE: 366 if DE % 4 == 0, else 365
    LD A,E
    AND 3
    LD BC,365
    JR NZ,CddNotLeap
    INC BC          ; BC = 366
CddNotLeap:
    PUSH HL
    OR A
    SBC HL,BC
    JR C,CddYearDone    ; HL < BC -> this year
    JR Z,CddYearDone    ; HL == BC -> this year
    POP AF          ; discard old HL
    INC DE          ; Year++
    JR CddYearLoop

CddYearDone:
    POP HL          ; HL = day within year (1..366)
    PUSH DE         ; Save Year

    LD A,E
    AND 3
    LD (TimeIsLeap),A   ; 0 = leap year

    LD D,1          ; Month = 1
CddMonthLoop:
    CALL TimeDaysInMonth ; A = days in month D
    LD C,A
    LD B,0
    PUSH HL
    OR A
    SBC HL,BC
    JR C,CddMonthDone   ; HL < BC -> this month
    JR Z,CddMonthDone   ; HL == BC -> this month
    POP AF          ; discard old HL
    INC D           ; Month++
    JR CddMonthLoop

CddMonthDone:
    POP HL          ; HL = Day
    LD E,L          ; E = Day
    POP HL          ; HL = Year
    OR A            ; Clear carry
    RET

; ---------------------------------------------------------------------------
; TimeDaysInMonth: returns A = days in month D (28, 29, 30, 31).
; Uses TimeIsLeap (0 = leap year).
TimeDaysInMonth:
    LD A,D
    CP 2
    JR NZ,TdimNotFeb
    LD A,(TimeIsLeap)
    OR A
    LD A,28
    RET NZ
    INC A           ; 29
    RET
TdimNotFeb:
    PUSH HL
    PUSH BC
    LD C,A
    DEC C           ; 0..11
    LD B,0
    LD HL,TimeDimTable
    ADD HL,BC
    LD A,(HL)
    POP BC
    POP HL
    RET

; ---------------------------------------------------------------------------
; TimeFormat: format 8-byte time buffer at HL into DE as ASCII.
;   Writes: "YYYY-MM-DD HH:MM:SS DOW" (23 characters).
;   Does NOT append '$' or CRLF; caller may add them.
; Clobbers: A, BC, DE, HL
TimeFormat:
    PUSH HL
    ; Year (16-bit little-endian at HL):
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    PUSH HL
    LD H,B
    LD L,C          ; HL = Year
    CALL TimePutYear
    POP HL          ; HL points to Month

    LD A,'-'
    LD (DE),A
    INC DE

    ; Month:
    LD A,(HL)
    INC HL
    CALL TimePut2Digits

    LD A,'-'
    LD (DE),A
    INC DE

    ; Day:
    LD A,(HL)
    INC HL
    CALL TimePut2Digits

    LD A,' '
    LD (DE),A
    INC DE

    ; Hour:
    LD A,(HL)
    INC HL
    CALL TimePut2Digits

    LD A,':'
    LD (DE),A
    INC DE

    ; Minute:
    LD A,(HL)
    INC HL
    CALL TimePut2Digits

    LD A,':'
    LD (DE),A
    INC DE

    ; Second:
    LD A,(HL)
    INC HL
    CALL TimePut2Digits

    LD A,' '
    LD (DE),A
    INC DE

    ; DayOfWeek (0..6):
    LD A,(HL)
    CP 7
    JR C,TfDowOk
    XOR A
TfDowOk:
    LD C,A
    ADD A,A
    ADD A,C         ; A = A * 3
    LD C,A
    LD B,0
    PUSH HL
    LD HL,TimeDowNames
    ADD HL,BC
    LDI
    LDI
    LDI
    POP HL

    POP HL
    RET

; ---------------------------------------------------------------------------
; TimePutYear: write 4-digit Year in HL as ASCII to (DE), advances DE by 4.
; Clobbers: A, BC, HL
TimePutYear:
    LD A,'0'
Py1000:
    LD BC,1000
    OR A
    SBC HL,BC
    JR C,Py1000Done
    INC A
    JR Py1000
Py1000Done:
    ADD HL,BC
    LD (DE),A
    INC DE

    LD A,'0'
Py100:
    LD BC,100
    OR A
    SBC HL,BC
    JR C,Py100Done
    INC A
    JR Py100
Py100Done:
    ADD HL,BC
    LD (DE),A
    INC DE

    LD A,L
    CALL TimePut2Digits
    RET

; ---------------------------------------------------------------------------
; TimePut2Digits: write 2-digit number in A (0..99) to (DE), advances DE by 2.
; Clobbers: A, C
TimePut2Digits:
    LD C,0
P2dLoop:
    CP 10
    JR C,P2dDone
    SUB 10
    INC C
    JR P2dLoop
P2dDone:
    PUSH AF
    LD A,C
    ADD A,'0'
    LD (DE),A
    INC DE
    POP AF
    ADD A,'0'
    LD (DE),A
    INC DE
    RET

ENDIF
; ---------------------------------------------------------------------------
; TimeMul16: HL = HL * BC (16-bit unsigned multiply).
; Preserves DE. Clobbers A, BC, HL.
TimeMul16:
    PUSH DE
    LD D,H
    LD E,L
    LD HL,0
TmLoop:
    LD A,D
    OR E
    JR Z,TmDone
    SRL D
    RR E
    JR NC,TmNoAdd
    ADD HL,BC
TmNoAdd:
    SLA C
    RL B
    JR TmLoop
TmDone:
    POP DE
    RET

; ---------------------------------------------------------------------------
; Data tables and variables
TimeCumDays:
    DW 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334

IF full
TimeDimTable:
    DB 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31

TimeDowNames:
    DB "SUNMONTUEWEDTHUFRISAT"
ENDIF

TimeIsLeap:
    DB 0

ENDM
