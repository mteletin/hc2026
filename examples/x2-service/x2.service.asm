; ===========================================================================
; x2.service.asm -- X2 VGA command service: submit one frame, wait for it
;
; What it is:  the main-owned X2 command service. x2_submit sends one complete
;              X2 frame (an 8-byte header plus payload, 1..32 bytes in all) to
;              the X2 command VGA card through its command and data ports,
;              then waits, with bounded polling, until the card has finished
;              the command. For use when the main Z80 owns the card (no
;              driver Z80 holds its data port).
; Builds:      included by main.asm (X2VGA.tap, built by
;              tools/ExpansionMailboxBuilder, X2ServiceAssets.cs) and by
;              exercise.asm (tests); you can include it in your own program.
; Runs on:     the main Z80 of an extended HC2000 with the X2 command VGA
;              card; no ORG of its own, it assembles where it is included.
; Interface:   x2_submit, see below. X2 ports:
;                0x759D write: 1 = begin a frame, 2 = submit it, 3 = cancel.
;                0x759D read (status): bit 0 = busy (a command, or a Present
;                  waiting for the next video boundary), bit 1 = a frame is
;                  being collected, bit 2 = the last result was a refusal,
;                  bit 3 = the last command is done, bit 4 = always 1.
;                0x769D write: next frame byte (at most 32).
;                0x769D read: last result: 0 accepted, 1 busy, 2 invalid,
;                  3 time limit, 4 unsupported.
;              Frame: version 1, opcode, payload length, reserved 0, 32-bit
;              little-endian tag, payload. Opcodes: 1 Clear, 2 FillRectangle,
;              3 CopyRectangle, 4 SetPalette, 5 Present, 6 DrawGlyph,
;              7 ScrollUp (payloads in instructions.html).
; Provenance:  house code (hc2000-emu); a public example source, shipped with
;              the installer under examples/x2-service/.
; ===========================================================================
;
; Working RAM for the row-interrupt HALT wait (0x93E0..0x9400, outside stack
; and ROM so ROM callers such as oneframe.asm and benchmark.asm stay clean).
x2s_rw_mode    EQU 0x93E0
x2s_rw_saved_i EQU 0x93E1
x2s_rw_was_im1 EQU 0x93E2
x2s_rw_hit     EQU 0x93E3
x2s_rw_chain   EQU 0x93F0   ; 3-byte JP target in RAM (ROM-safe)
x2s_rw_vec     EQU 0x93FF   ; 2-byte IM 2 vector (0x93FF..0x9400)

; Main-origin X2 frame submission. HL points to 1..32 bytes; D is the length.
; Returns A=0 only after device completion, A=1..4 for admission refusal,
; A=0xFE on a bounded wait timeout or non-Done terminal, A=0xFF for bad length.
; Clobbers AF, BC, DE and HL. The caller owns the stack, frame and code placement.
x2_submit:
; Length must be 1..32 (the card's frame limit).
    LD A,D
    OR A
    JR Z,x2_bad_length
    CP 33
    JR NC,x2_bad_length
; Do not begin while the card is still busy with an earlier command.
    PUSH HL
    PUSH DE
    CALL x2_wait_idle
    POP DE
    POP HL
    OR A
    RET NZ
; Begin a frame (command 1) and write its D bytes to the data port.
    LD BC,0x759D
    LD A,1
    OUT (C),A
    LD BC,0x769D
x2_send_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x2_send_byte
; Arm X2 card-free row interrupt (0xA1) BEFORE submitting so the wait HALTs
; with zero race window and at most one status read per wake.
    CALL x2s_rw_begin
    PUSH AF                 ; save CF (0 = armed, 1 = polling fallback)
; Submit (command 2). The data port then reads the admission result:
; nonzero (1..4) means the card refused the frame; return that code.
    LD BC,0x759D
    LD A,2
    OUT (C),A
    LD BC,0x769D
    IN A,(C)
    OR A
    JR Z,x2_admitted
    POP BC                  ; discard saved CF
    CALL x2s_rw_end
    RET
x2_admitted:
    POP AF
    JR C,x2_wait_poll_done
; Admitted with row interrupt armed: HALT until X2CardFree (0xA1) or frame tick.
    LD HL,1500
x2_sub_wait_int:
    CALL x2s_rw_sleep
    LD BC,0x759D
    IN A,(C)
    BIT 0,A
    JR Z,x2_sub_int_done
    DEC HL
    LD A,H
    OR L
    JR NZ,x2_sub_wait_int
    CALL x2s_rw_end
    JR x2_timeout
x2_sub_int_done:
    CALL x2s_rw_end
    AND 8
    JR Z,x2_timeout
    XOR A
    RET
; Admitted without row interrupt (DI or unsupported): bounded polling fallback.
x2_wait_poll_done:
    CALL x2_wait_idle_poll
    OR A
    RET NZ
    LD BC,0x759D
    IN A,(C)
    AND 8
    JR Z,x2_timeout
    XOR A
    RET
; x2_bad_length: D was 0 or more than 32.
x2_bad_length:
    LD A,0xFF
    RET
; x2_wait_idle: wait until status bit 0 is clear. Fast-paths already-idle with
; one status read; otherwise HALTs on X2CardFree (0xA1) or falls back to
; bounded polling (at most 65535 reads). Out: A = 0 idle, 0xFE timeout.
x2_wait_idle:
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,x2_ready
    CALL x2s_rw_begin
    JR C,x2_wait_idle_poll
    LD HL,1500
x2_wait_int_loop:
    CALL x2s_rw_sleep
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,x2_wait_int_ok
    DEC HL
    LD A,H
    OR L
    JR NZ,x2_wait_int_loop
    CALL x2s_rw_end
    JR x2_timeout
x2_wait_int_ok:
    CALL x2s_rw_end
    XOR A
    RET
x2_wait_idle_poll:
    LD BC,0x759D
    LD HL,0xFFFF
x2_wait_loop:
    IN A,(C)
    AND 1
    JR Z,x2_ready
    DEC HL
    LD A,H
    OR L
    JR NZ,x2_wait_loop
x2_timeout:
    LD A,0xFE
    RET
x2_ready:
    XOR A
    RET

; ROM-safe row-interrupt HALT helper for X2CardFree (0xA1), matching rowwait/1.
x2s_rw_begin:
    XOR A
    LD (x2s_rw_mode),A
    LD (x2s_rw_hit),A
    LD BC,0x76FD
    IN A,(C)
    CP 1
    SCF
    RET NZ
    LD HL,-2
    ADD HL,SP
    LD (HL),0
    INC HL
    LD (HL),0
    DEC HL
    LD A,I
    DI
    JP PE,x2s_rw_iff_on
    LD A,(HL)
    INC HL
    OR (HL)
    JR NZ,x2s_rw_iff_on
    SCF
    RET
x2s_rw_iff_on:
    LD A,I
    LD (x2s_rw_saved_i),A
    OR A
    JR NZ,x2s_rw_arm
    LD A,(0x0038)
    CP 0xC3
    JR NZ,x2s_rw_arm
    ; Bare-metal ROM owns 0x0038 (e.g. oneframe.asm): passive HALT only.
    LD A,2
    LD (x2s_rw_mode),A
    EI
    OR A
    RET
x2s_rw_arm:
    LD BC,0x79FD
    LD A,6
    OUT (C),A
    LD B,0x77
    IN A,(C)
    AND 0xF0
    CP 0x60
    JR NZ,x2s_rw_ok
    EI
    SCF
    RET
x2s_rw_ok:
    LD BC,0x7F9D
x2s_rw_drain:
    IN A,(C)
    OR A
    JR NZ,x2s_rw_drain
    LD A,(x2s_rw_saved_i)
    CP 0x3F
    JR Z,x2s_rw_im1
    OR A
    JR Z,x2s_rw_im1
    LD H,A
    LD L,0xFF
    LD E,(HL)
    INC HL
    LD D,(HL)
    XOR A
    LD (x2s_rw_was_im1),A
    JR x2s_rw_install
x2s_rw_im1:
    LD DE,0x0038
    LD A,1
    LD (x2s_rw_was_im1),A
x2s_rw_install:
    LD A,0xC3
    LD (x2s_rw_chain),A
    LD (x2s_rw_chain+1),DE
    LD HL,x2s_rw_isr
    LD (x2s_rw_vec),HL
    LD A,HIGH(x2s_rw_vec)
    LD I,A
    IM 2
    LD A,1
    LD (x2s_rw_mode),A
    EI
    OR A
    RET

x2s_rw_sleep:
    LD A,(x2s_rw_mode)
    CP 2
    JR Z,x2s_rw_passive
    DI
    LD A,(x2s_rw_hit)
    OR A
    JR NZ,x2s_rw_take
    EI
    HALT
    DI
x2s_rw_take:
    XOR A
    LD (x2s_rw_hit),A
    EI
    RET
x2s_rw_passive:
    HALT
    RET

x2s_rw_end:
    PUSH AF
    LD A,(x2s_rw_mode)
    OR A
    JR Z,x2s_rw_end_out
    CP 2
    JR Z,x2s_rw_end_clr
    DI
    LD BC,0x79FD
    LD A,7
    OUT (C),A
    LD A,(x2s_rw_saved_i)
    LD I,A
    LD A,(x2s_rw_was_im1)
    OR A
    JR Z,x2s_rw_end_im2
    IM 1
    JR x2s_rw_end_ei
x2s_rw_end_im2:
    IM 2
x2s_rw_end_ei:
    XOR A
    LD (x2s_rw_mode),A
    EI
    POP AF
    RET
x2s_rw_end_clr:
    XOR A
    LD (x2s_rw_mode),A
x2s_rw_end_out:
    POP AF
    RET

x2s_rw_isr:
    PUSH AF
    PUSH BC
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,x2s_rw_frame
x2s_rw_loop:
    CP 0xA1
    JR NZ,x2s_rw_next
    LD A,1
    LD (x2s_rw_hit),A
x2s_rw_next:
    IN A,(C)
    OR A
    JR NZ,x2s_rw_loop
    POP BC
    POP AF
    EI
    RETI
x2s_rw_frame:
    POP BC
    POP AF
    JP x2s_rw_chain
