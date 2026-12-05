    ASSERT LIB_CLOCK_VERSION == 1
; ===========================================================================
; clock.inc -- time a wait by a clock, never by counting, version 1
;
; What it is:  deadlines for the waits and timeouts of the house programs
;              (hc2000-clock-based-timing, D:/docs/dev/TIMING.HCD): how long a
;              program waits is measured by a clock, so it is the same at
;              3.5 MHz, at 140 or 280 MHz and at Max. The clock is the X3
;              card's master clock (17,734,475 ticks a second, machine time)
;              when the card is there, else the frame interrupt (50 a second,
;              waited for with HALT while interrupts are on).
; Builds:      nothing on its own; a program INCLUDEs it and expands
;              CLOCK_CODE once where its routines and data may sit.
; Runs on:     any Z80 machine. Without the X3 and with interrupts off there
;              is no clock: a deadline has then passed as soon as it is asked
;              about, so a wait tries once and gives up rather than hang.
; Interface:   a deadline is 4 bytes the program keeps (DE points at it).
;              clock_find: which clock, once (the others call it): A = 1 the
;                X3 master clock, 2 the frame interrupt, 0 none; kept in
;                clock_kind. Clobbers BC, DE, HL.
;              clock_read: the X3 master clock's low 32 bits to clock_now,
;                low byte first; carry without the X3. Clobbers A, BC, DE,
;                HL.
;              clock_set: DE = a deadline, HL = milliseconds from now
;                (1-65535). Clobbers A, BC, DE, HL.
;              clock_passed: DE = a deadline; carry when it has passed.
;                Clobbers A, BC, HL.
;              clock_pause: DE = a deadline: a short wait toward it, the
;                next interrupt (HALT) when interrupts are on, none when they
;                are off; then carry when it has passed. A poll loop calls it
;                between two looks. With interrupts off only the X3 keeps
;                time: a deadline by the frame interrupt has then passed.
;                Clobbers A, BC, HL.
;              clock_look: DE = a deadline, for a loop that asks again at
;                once (a flow of data, a reply polled for): with the X3
;                every 32nd call looks at the clock (clock_passed); with
;                the frame interrupt every call waits for the next one
;                (clock_pause); carry when the deadline has passed.
;                Clobbers A, BC, HL.
; Provenance:  house code (hc2000-emu), written for hc2000-clock-based-timing;
;              the X3's QUERY is FRAGHOLD's x3_now (software/fraghold).
; ===========================================================================
LIB_CLOCK_VERSION EQU 1
CLOCK_X3_HZ       EQU 17734475
CLOCK_TICKS_MS    EQU 17734       ; X3 master ticks a millisecond (17,734.475)
CLOCK_FRAME_MS    EQU 20          ; a frame of the 50 Hz interrupt
CLOCK_X3_COMMAND  EQU 0x789D      ; the X3's command and status port
CLOCK_X3_DATA     EQU 0x799D      ; its frame data
CLOCK_KIND_NONE   EQU 0
CLOCK_KIND_X3     EQU 1
CLOCK_KIND_FRAMES EQU 2

CLOCK_CODE MACRO

; clock_find: the X3 when it answers a QUERY (its command port reads 0xFF
; without the card), else the frame interrupt when interrupts are on (LD A,I
; copies IFF2 to P/V), else none.
clock_find:
    LD A,(clock_kind)
    INC A
    JR Z,clock_find_look
    DEC A
    RET
clock_find_look:
    CALL clock_read           ; the X3 answers its QUERY, or it is not there
    LD A,CLOCK_KIND_X3
    JR NC,clock_find_done
    LD A,I
    JP PE,clock_find_iff
    LD A,I                ; an interrupt right after LD A,I clears P/V
clock_find_iff:
    LD A,CLOCK_KIND_FRAMES
    JP PE,clock_find_done
    XOR A
clock_find_done:
    LD (clock_kind),A
    RET

; clock_read: a QUERY of channel 0 to the X3, whose report carries the master
; tick at bytes 24-31. The card answers a QUERY at once; the bound on its
; status reads guards the protocol, it is not a time.
clock_read:
    LD BC,CLOCK_X3_COMMAND
    IN A,(C)
    CP 0xFF
    SCF
    RET Z
    LD A,1
    OUT (C),A                 ; begin a frame
    LD HL,clock_query
    LD B,HIGH(CLOCK_X3_DATA)
    LD D,12
clock_read_out:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,clock_read_out
    LD B,HIGH(CLOCK_X3_COMMAND)
    LD A,2
    OUT (C),A                 ; submit
    LD D,0
clock_read_wait:
    IN A,(C)
    BIT 3,A
    JR NZ,clock_read_ready
    DEC D
    JR NZ,clock_read_wait
    JR clock_read_fail
clock_read_ready:
    LD B,HIGH(CLOCK_X3_DATA)
    IN A,(C)
    IN A,(C)
    IN A,(C)                  ; the result
    OR A
    JR NZ,clock_read_fail
    LD D,29
clock_read_skip:
    IN A,(C)
    DEC D
    JR NZ,clock_read_skip
    LD HL,clock_now
    LD D,4
clock_read_tick:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,clock_read_tick
    LD B,HIGH(CLOCK_X3_COMMAND)
    LD A,3
    OUT (C),A                 ; end
    OR A
    RET
clock_read_fail:
    LD BC,CLOCK_X3_COMMAND
    LD A,3
    OUT (C),A
    SCF
    RET

; clock_set: with the X3, the tick HL milliseconds from now; with the frame
; interrupt, the milliseconds themselves, which clock_pause counts down by a
; frame's 20 each interrupt it waits for.
clock_set:
    PUSH DE
    PUSH HL
    CALL clock_find
    POP HL
    POP DE
    CP CLOCK_KIND_X3
    JR Z,clock_set_x3
    EX DE,HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    RET
clock_set_x3:
    PUSH DE
    CALL clock_ms_ticks       ; clock_ticks = HL * CLOCK_TICKS_MS
    CALL clock_read
    POP DE
    JR C,clock_set_none
    LD HL,(clock_now)
    LD BC,(clock_ticks)
    ADD HL,BC
    EX DE,HL                  ; HL at the deadline, DE its low word
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD HL,(clock_now+2)
    LD BC,(clock_ticks+2)
    ADC HL,BC                 ; the low word's carry: LD, EX, INC rr and PUSH keep it
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    RET
clock_set_none:
    XOR A
    LD (clock_kind),A
    RET

; clock_passed: with the X3, now minus the deadline taken as a signed 32-bit
; number, passed when it is not negative (deadlines are at most 65 s, far
; inside the 121 s that sign covers); with the frame interrupt, when the
; milliseconds left are spent; with no clock, at once.
clock_passed:
    LD A,(clock_kind)
    CP CLOCK_KIND_X3
    JR Z,clock_passed_x3
    CP CLOCK_KIND_FRAMES
    SCF
    RET NZ
    EX DE,HL
    LD A,(HL)
    INC HL
    OR (HL)
    DEC HL
    EX DE,HL
    SCF
    RET Z
    OR A
    RET
clock_passed_x3:
    PUSH DE
    CALL clock_read
    POP DE
    RET C                     ; the X3 stopped answering: passed
    LD HL,clock_now
    PUSH DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    SUB B
    INC HL
    INC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    SBC A,B
    INC HL
    INC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    SBC A,B
    INC HL
    INC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    SBC A,B                   ; bit 7: the sign of now - deadline
    POP DE
    RLCA
    CCF                       ; carry when not negative
    RET

; clock_pause: the next interrupt when interrupts are on; with the frame
; interrupt as the clock, that is a frame's 20 ms off the deadline.
clock_pause:
    LD A,I
    JP PE,clock_pause_iff
    LD A,I                ; an interrupt right after LD A,I clears P/V
clock_pause_iff:
    JP PE,clock_pause_halt
; Interrupts off: the X3 still keeps time; the frame interrupt does not, so
; such a deadline has passed (a wait tries once rather than hang).
    LD A,(clock_kind)
    CP CLOCK_KIND_X3
    JP Z,clock_passed
    SCF
    RET
clock_pause_halt:
    HALT
    LD A,(clock_kind)
    CP CLOCK_KIND_FRAMES
    JR NZ,clock_passed
    EX DE,HL
    LD A,(HL)
    SUB CLOCK_FRAME_MS
    LD C,A
    INC HL
    LD A,(HL)
    SBC A,0
    JR NC,clock_pause_left
    XOR A
    LD C,A
clock_pause_left:
    LD (HL),A
    DEC HL
    LD (HL),C
    EX DE,HL
    JR clock_passed

; clock_look: with the X3, a look at the clock every 32nd call; with the
; frame interrupt, a wait for the next one (clock_pause) every call.
clock_look:
    LD A,(clock_kind)
    CP CLOCK_KIND_X3
    JP NZ,clock_pause
    LD HL,clock_looks
    INC (HL)
    LD A,(HL)
    AND 31
    RET NZ
    JP clock_passed

; clock_ms_ticks: clock_ticks = HL * CLOCK_TICKS_MS (32 bits), by shifts and
; adds. Clobbers A, BC, HL.
clock_ms_ticks:
    PUSH DE
    LD B,H
    LD C,L                    ; BC = the multiplier
    LD HL,0
    LD (clock_ticks),HL
    LD (clock_ticks+2),HL
    LD HL,CLOCK_TICKS_MS
    LD (clock_addend),HL
    LD HL,0
    LD (clock_addend+2),HL
    LD A,16
clock_ms_bit:
    PUSH AF
    SRL B
    RR C
    JR NC,clock_ms_skip
    LD HL,(clock_ticks)
    LD DE,(clock_addend)
    ADD HL,DE
    LD (clock_ticks),HL
    LD HL,(clock_ticks+2)
    LD DE,(clock_addend+2)
    ADC HL,DE
    LD (clock_ticks+2),HL
clock_ms_skip:
    LD HL,(clock_addend)
    ADD HL,HL
    LD (clock_addend),HL
    LD HL,(clock_addend+2)
    ADC HL,HL
    LD (clock_addend+2),HL
    POP AF
    DEC A
    JR NZ,clock_ms_bit
    POP DE
    RET

clock_kind:   DB 0xFF        ; not looked yet
clock_looks:  DB 0
clock_now:    DS 4,0
clock_ticks:  DS 4,0
clock_addend: DS 4,0
clock_query:  DB 1,4,4,0, 0,0,0,0, 0,0,0,0   ; QUERY channel 0

    ENDM

