    ASSERT LIB_ROWWAIT_VERSION == 1
; ===========================================================================
; rowwait.inc -- wait in HALT for an expansion row interrupt (7F9D), version 1
;
; What it is:  the shared interrupt-driven wait for the extended HC2000
;              (hc2000-interrupt-driven-waits, D:/docs/dev/X0.HCD and
;              D:/docs/dev/TIMING.HCD). Instead of busy-polling a status
;              port at 140/280 MHz, a program arms the row interrupt (verb 6
;              on 79FDh), sleeps in HALT until the wanted 7F9Dh source
;              arrives, and restores the previous interrupt setup on exit.
; Builds:      nothing on its own; a program INCLUDEs it and expands
;              ROWWAIT_CODE (auto-aligned 257-byte vector slot) or
;              ROWWAIT_CODE_AT vec_addr (caller-supplied 2-byte address
;              ending in 0xFF, for tight residents) once where its code and
;              data may sit in writable RAM.
; Runs on:     any Z80 machine. Works under CP/M 2.2 (IM 2, I=0xFE), CP/M 2.9
;              timed runs (IM 2, I=0xD0), BASIC (IM 1, I=0x3F), and bare-metal
;              ROMs owning their own 0x0038 handler (passive HALT mode). When
;              interrupts are off (DI), the expansion row is absent (76FDh != 1),
;              or the row interrupt is unsupported (79FDh verb 6 -> 77FDh
;              result 6), rowwait_begin returns CF=1 so the caller falls back
;              to its bounded polling loop cleanly.
; Interface:   rowwait_begin:
;                In:  A = wanted source 1 (class in bits 5-7; if bits 0-4 are
;                         0 any id in that class matches, else exact match);
;                     E = optional wanted source 2 (0 = none; same rule).
;                Out: CF = 0 armed (active IM 2 or passive HALT);
;                     CF = 1 unavailable (use polling fallback).
;                Clobbers AF, BC, DE, HL.
;              rowwait_sleep:
;                Wait until a matching row event or a 50 Hz frame interrupt
;                arrives (zero-race atomic DI -> check -> EI; HALT).
;                Out: CF = 0 woke: A = matched 7F9Dh source byte, or 0 if
;                         woken by a 50 Hz frame tick (or passive mode);
;                     CF = 1 not armed (caller must poll).
;                Clobbers AF, B.
;              rowwait_end:
;                Disable the row interrupt (verb 7 on 79FDh) and restore the
;                saved I register and IM 1/IM 2 mode. Preserves AF.
;                Clobbers BC, HL.
; Provenance:  house code (hc2000-emu), written for hc2000-interrupt-driven-waits.
; ===========================================================================
LIB_ROWWAIT_VERSION EQU 1
ROWWAIT_PRESENT_PORT    EQU 0x76FD
ROWWAIT_STATUS_PORT     EQU 0x77FD
ROWWAIT_CONTROL_PORT    EQU 0x79FD
ROWWAIT_REG_PORT        EQU 0x7F9D

ROWWAIT_CLASS_UNIT_DONE EQU 0x20    ; class 1 (bits 5-7), id 1..16
ROWWAIT_CLASS_MWAIT     EQU 0x40    ; class 2 (bits 5-7), id 1..16
ROWWAIT_CLASS_DMA_DONE  EQU 0x60    ; class 3 (bits 5-7), id 1..16
ROWWAIT_CLASS_PRESENTED EQU 0x80    ; class 4 (bits 5-7), id 0
ROWWAIT_CLASS_SHOWN     EQU 0xA0    ; class 5 (bits 5-7), id 0
ROWWAIT_CLASS_POINTER   EQU 0xC0    ; class 6 (bits 5-7), id 0
ROWWAIT_CLASS_X2_FREE   EQU 0xA1    ; X2 class 5 (0xA0), sub-id 1

ROWWAIT_CODE MACRO
    ROWWAIT_CORE rw_vec_buf
rw_vec_buf:
    DEFS 257,0                      ; guarantees (HIGH(rw_vec_buf)<<8)|0xFF .. +1 lies inside
ENDM

ROWWAIT_CODE_AT MACRO vec_addr
    ASSERT (vec_addr & 0xFF) == 0xFF
    ROWWAIT_CORE vec_addr
ENDM

ROWWAIT_CORE MACRO vec_base

; rowwait_begin: In A = want1, E = want2. Out CF=0 armed, CF=1 fallback.
rowwait_begin:
    LD (rw_want1),A
    LD A,E
    LD (rw_want2),A
    XOR A
    LD (rw_mode),A
    LD (rw_hit),A
    LD (rw_last),A
    LD (rw_frames),A
    ; Expansion row must be present (76FDh == 1).
    LD BC,ROWWAIT_PRESENT_PORT
    IN A,(C)
    CP 1
    SCF
    RET NZ
    ; Check IFF2 safely (NMOS LD A,I race guarded with a stack witness word).
    LD HL,-2
    ADD HL,SP
    LD (HL),0
    INC HL
    LD (HL),0
    DEC HL
    LD A,I
    DI
    JP PE,rw_iff_on
    LD A,(HL)
    INC HL
    OR (HL)
    JR NZ,rw_iff_on
    ; Interrupts were off: keep DI and signal polling fallback.
    SCF
    RET
rw_iff_on:
    LD A,I
    LD (rw_saved_i),A
    ; Bare-metal ROM owning its own 0x0038 IM 1 handler (I==0 and JP at 0x0038):
    ; stay passive so we never hijack the caller's ISR or swallow its 7F9Dh events.
    OR A
    JR NZ,rw_try_arm
    LD A,(0x0038)
    CP 0xC3
    JR NZ,rw_try_arm
    LD A,2
    LD (rw_mode),A
    EI
    OR A
    RET
rw_try_arm:
    ; Enable row interrupt (verb 6 on 79FDh) and check for Unsupported (6<<4).
    LD BC,ROWWAIT_CONTROL_PORT
    LD A,6
    OUT (C),A
    LD B,HIGH(ROWWAIT_STATUS_PORT)
    IN A,(C)
    AND 0xF0
    CP 0x60
    JR NZ,rw_row_ok
    EI
    SCF
    RET
rw_row_ok:
    ; Drain any stale 7F9Dh entries accumulated before arming.
    LD BC,ROWWAIT_REG_PORT
rw_drain_stale:
    IN A,(C)
    OR A
    JR NZ,rw_drain_stale
    ; Capture the previous interrupt handler to chain 50 Hz frame ticks to.
    ; BASIC runs IM 1 with I=0x3F (or bare ROM IM 1 with I=0x00); CP/M runs
    ; IM 2 with I=0xFE (BIOS) or I=0xD0 (CP/M 2.9 watch timer), bus vector 0xFF.
    LD A,(rw_saved_i)
    CP 0x3F
    JR Z,rw_prev_im1
    OR A
    JR Z,rw_prev_im1
    LD H,A
    LD L,0xFF
    LD E,(HL)
    INC HL
    LD D,(HL)
    XOR A
    LD (rw_was_im1),A
    JR rw_install_vec
rw_prev_im1:
    LD DE,0x0038
    LD A,1
    LD (rw_was_im1),A
rw_install_vec:
    LD (rw_chain_jp+1),DE
    LD H,HIGH(vec_base)
    LD L,0xFF
    LD DE,rw_isr
    LD (HL),E
    INC HL
    LD (HL),D
    LD A,HIGH(vec_base)
    LD I,A
    IM 2
    LD A,1
    LD (rw_mode),A
    EI
    OR A
    RET

; rowwait_sleep: atomic check + HALT. Out CF=0 (A=source or 0 on frame tick), CF=1 fallback.
rowwait_sleep:
    LD A,(rw_mode)
    OR A
    SCF
    RET Z
    CP 2
    JR Z,rw_sleep_passive
    DI
    LD A,(rw_hit)
    OR A
    JR NZ,rw_sleep_take
    EI
    HALT
    DI
rw_sleep_take:
    XOR A
    LD (rw_hit),A
    LD A,(rw_last)
    LD B,A
    XOR A
    LD (rw_last),A
    EI
    LD A,B
    OR A
    RET
rw_sleep_passive:
    HALT
    XOR A
    RET

; rowwait_end: restore previous I / IM mode and disable row interrupt. Preserves AF.
rowwait_end:
    PUSH AF
    LD A,(rw_mode)
    OR A
    JR Z,rw_end_done
    CP 2
    JR Z,rw_end_clear
    DI
    LD BC,ROWWAIT_CONTROL_PORT
    LD A,7
    OUT (C),A
    LD A,(rw_saved_i)
    LD I,A
    LD A,(rw_was_im1)
    OR A
    JR Z,rw_end_im2
    IM 1
    JR rw_end_ei
rw_end_im2:
    IM 2
rw_end_ei:
    XOR A
    LD (rw_mode),A
    EI
    POP AF
    RET
rw_end_clear:
    XOR A
    LD (rw_mode),A
rw_end_done:
    POP AF
    RET

; rw_isr: IM 2 handler while waiting. Drains 7F9Dh; chains 50 Hz ticks (7F9Dh==0)
; to the previous BIOS/BASIC/watch handler with all registers intact.
rw_isr:
    PUSH AF
    PUSH BC
    LD BC,ROWWAIT_REG_PORT
    IN A,(C)
    OR A
    JR Z,rw_isr_frame
rw_isr_check:
    LD B,A
    ; Match against rw_want1 (class-only if low 5 bits == 0, else exact).
    LD A,(rw_want1)
    LD C,A
    AND 0x1F
    LD A,B
    JR NZ,rw_isr_cmp1
    AND 0xE0
rw_isr_cmp1:
    CP C
    JR Z,rw_isr_match
    ; Optional second source rw_want2.
    LD A,(rw_want2)
    OR A
    JR Z,rw_isr_next
    LD C,A
    AND 0x1F
    LD A,B
    JR NZ,rw_isr_cmp2
    AND 0xE0
rw_isr_cmp2:
    CP C
    JR NZ,rw_isr_next
rw_isr_match:
    LD A,B
    LD (rw_last),A
    LD A,1
    LD (rw_hit),A
rw_isr_next:
    LD BC,ROWWAIT_REG_PORT
    IN A,(C)
    OR A
    JR NZ,rw_isr_check
    POP BC
    POP AF
    EI
    RETI
rw_isr_frame:
    LD A,(rw_frames)
    INC A
    LD (rw_frames),A
    POP BC
    POP AF
rw_chain_jp:
    JP 0x0038

rw_mode:    DB 0
rw_saved_i: DB 0
rw_was_im1: DB 0
rw_want1:   DB 0
rw_want2:   DB 0
rw_hit:     DB 0
rw_last:    DB 0
rw_frames:  DB 0

ENDM
