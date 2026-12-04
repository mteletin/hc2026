; XJOB.COM - the bounded side-Z80 job for the combined CP/M workstation
; (hc2000-combined-cpm-workstation, spec v2 criterion 2).
;
; Static CP/M COM: entry 0100, no relocations, well under the reserved TPA
; ceiling. It proves, from guest CP/M, that the sixteen-compute expansion
; foundation carries a real bounded job on unit 1 with an expected result:
;
;   1. IN 76FD must read 1 (the expansion row is present). Anything else
;      prints the honest refusal and exits: XJOB: NO EXPANSION.
;   2. Latch unit 1 (7BFD low, 7AFD high).
;   3. QUERY (op 1, zero epochs): the response must be Accepted, carry the
;      three nonzero epochs (copied into the request header for later ops)
;      and the fixed identity fields of the sixteen-compute roster
;      (latched 1, role compute, 16 units, 64 payload bytes, 0x4000 page).
;   4. FILL (op 3): fill the reset-stopped compute with zero.
;   5. LOAD (op 4): load the bounded byte-mailbox responder (the 312-byte
;      side.asm of the proven examples/expansion-mailbox flow) at offset 0.
;   6. MAIL (op 11): send the 73-byte request frame: length 1, round 1,
;      17*round at byte 9 (the existing side responder's protocol).
;   7. START (op 7): start the loaded responder after the inbox is populated.
;   8. Poll QUERY (op 1) until the lifecycle reads 6 (WaitingMailbox =
;      reply pending), for at most XjobReplyMs by the clock (clock.inc, the
;      same at every speed), the next interrupt passing between two looks.
;      A reply that never comes prints the refusal and never a success:
;      XJOB: TIMEOUT (NO REPLY IN 10 S).
;   9. READ (op 12): the 73-byte reply frame must be exactly
;      {2, 1, 0*7, 1, EE, 0*62} - the responder computed 17*1 and its
;      complement mask. Any deviation is XJOB: FAULT.
;   10. ACK (op 13): release the outbox with the frame id.
;   11. Print the expected result: XJOB: OK ROUND=01 ANS=EE.
;
; Every request frame is the 40-byte expansion header: [0]=1, [1]=op,
; [4..8]=payload length, [8..16]=monotonic request id, [16..40]=the three
; epochs (resource, execution, map). The execution epoch at request+24 is
; incremented after FILL and after LOAD, as the controller retires them.
; Responses mirror the header: [1]=result (0 = Accepted), [2]=lifecycle
; state, [4..8]=payload length, [8..16]=request id, [16..40]=epochs,
; [40..]=payload. A failed or unread response is released (79FD=5) or the
; interrupted collection aborted (79FD=3) before any other request.

org 0x100
    INCLUDE "../../../shared/clock/1/clock.inc"
    INCLUDE "../../../shared/rowwait/1/rowwait.inc"
XjobReplyMs EQU 10000

entry:
    ; Keep work below the combined workstation's 0x4000 TPA ceiling, on its own
    ; stack. The caller's stack (the CCP's, or on the combined workstation its
    ; return trampoline at 0x7EF0) is taken back on exit, so XJOB returns to
    ; its caller under any CP/M, CP/M 3 included.
    LD (caller_sp),SP
    LD SP,0x3FF0
    LD BC,0x76FD
    IN A,(C)
    CP 1
    JP NZ,absent
    LD BC,0x7BFD
    LD A,1
    OUT (C),A
    LD BC,0x7AFD
    XOR A
    OUT (C),A
    ; QUERY: zero epochs, no payload.
    LD A,1
    LD HL,zero_byte
    LD DE,0
    CALL rpc
    JP C,abort
    LD HL,response+16
    CALL nonzero64
    JP C,abort
    LD HL,response+24
    CALL nonzero64
    JP C,abort
    LD HL,response+32
    CALL nonzero64
    JP C,abort
    LD HL,response+16
    LD DE,request+16
    LD BC,24
    LDIR
    ; Fixed identity of the sixteen-compute roster.
identity_check:
    LD A,(response+40)
    CP 1
    JP NZ,fault
    LD A,(response+41)
    OR A
    JP NZ,fault
    LD A,(response+42)
    CP 1
    JP NZ,fault
    LD A,(response+44)
    CP 16
    JP NZ,fault
    LD A,(response+46)
    CP 64
    JP NZ,fault
    LD A,(response+48)
    CP 0
    JP NZ,fault
    LD A,(response+49)
    CP 0x40
    JP NZ,fault
    LD A,(response+50)
    CP 0
    JP NZ,fault
    LD A,(response+51)
    OR A
    JP NZ,fault
identity_checked:
    ; FILL: one zero byte.
    LD A,3
    LD HL,zero_byte
    LD DE,1
    CALL rpc
    JP C,abort
    LD HL,request+24
    CALL increment64
    JP C,fault
    ; LOAD: the responder at offset 0.
    LD A,4
    LD HL,load_payload
    LD DE,load_end-load_payload
    CALL rpc
    JP C,abort
    LD HL,request+24
    CALL increment64
    JP C,fault
    ; MAIL: the 73-byte request frame.
    LD A,11
    LD HL,mail
    LD DE,73
    CALL rpc
    JP C,abort
    ; Arm row interrupt wait for unit 1 WaitingMailbox (0x41) or UnitDone (0x21)
    ; BEFORE START so even an instant reply cannot race past the arming step.
    LD A,ROWWAIT_CLASS_MWAIT|1
    LD E,ROWWAIT_CLASS_UNIT_DONE|1
    CALL rowwait_begin
    ; START: begin the responder now that the request frame is in the inbox. The
    ; responder HALTs on an empty inbox, so the MAIL must precede the START; the
    ; mailbox wake alone does not start a ResetStopped compute (it only leaves
    ; WaitingMailbox), so without this the bounded job never runs and the wait
    ; for its reply times out.
    LD A,7
    LD HL,zero_byte
    LD DE,0
    CALL rpc
    JP C,abort
    LD DE,deadline
    LD HL,XjobReplyMs
    CALL clock_set
    LD A,(rw_mode)
    OR A
    JR Z,poll
wait_int:
    CALL rowwait_sleep
    JR C,poll
    OR A
    JR Z,wait_int_tick
    ; Matching unit-1 row interrupt arrived: disarm and confirm lifecycle once.
    CALL rowwait_end
    LD A,1
    LD HL,zero_byte
    LD DE,0
    CALL rpc
    JP C,polltimeout
    LD A,(response+2)
    CP 6
    JR Z,read_reply
    CP 1
    JP NZ,fault
    ; Still running (spurious/earlier wake): re-arm and continue waiting.
    LD A,ROWWAIT_CLASS_MWAIT|1
    LD E,ROWWAIT_CLASS_UNIT_DONE|1
    CALL rowwait_begin
    JR NC,wait_int
    JR poll
wait_int_tick:
    ; 50 Hz frame tick while unit is still computing: check deadline only (no port poll).
    LD A,(clock_kind)
    CP CLOCK_KIND_FRAMES
    JR NZ,wait_int_tick_x3
    LD HL,(deadline)
    LD BC,CLOCK_FRAME_MS
    OR A
    SBC HL,BC
    JR C,wait_int_tick_exp
    LD (deadline),HL
    LD A,H
    OR L
    JR NZ,wait_int
wait_int_tick_exp:
    CALL rowwait_end
    JR polltimeout
wait_int_tick_x3:
    LD DE,deadline
    CALL clock_passed
    JR NC,wait_int
    CALL rowwait_end
    JR polltimeout
poll:
    LD A,1
    LD HL,zero_byte
    LD DE,0
    CALL rpc
    JP C,polltimeout
    LD A,(response+2)
    CP 6
    JR Z,read_reply
    CP 1
    JP NZ,fault
    LD DE,deadline
    CALL clock_pause
    JR NC,poll
polltimeout:
    CALL rowwait_end
    LD DE,timeout_text
    JP print
read_reply:
    LD A,12
    LD HL,zero_byte
    LD DE,0
    CALL rpc
    JP C,fault
    LD A,(response+40)
    CP 2
    JP NZ,fault
    LD HL,response+41
    LD DE,mail+1
    LD B,8
    CALL equal
    JP C,fault
    LD A,(response+49)
    CP 1
    JP NZ,fault
    LD A,(response+50)
    CP 0xEE
    JP NZ,fault
    LD HL,response+51
    LD B,62
    CALL zeros
    JP C,fault
    LD A,13
    LD HL,mail+1
    LD DE,8
    CALL rpc
    JP C,fault
    LD DE,ok_text
    JP print
abort:
    ; A response or an interrupted collection may still be held: release it
    ; or abort it, then report the refusal.
    LD BC,0x77FD
    IN A,(C)
    AND 2
    JR Z,abort_collect
    LD BC,0x79FD
    LD A,5
    OUT (C),A
    LD DE,timeout_text
    JP print
abort_collect:
    LD BC,0x79FD
    LD A,3
    OUT (C),A
    LD DE,timeout_text
    JP print
fault:
    LD BC,0x77FD
    IN A,(C)
    AND 2
    JR Z,fault_collect
    LD BC,0x79FD
    LD A,5
    OUT (C),A
    LD DE,fault_text
    JP print
fault_collect:
    LD BC,0x79FD
    LD A,3
    OUT (C),A
    LD DE,fault_text
    JP print
absent:
    LD DE,absent_text
print:
    CALL rowwait_end
    LD C,9
    CALL 5
    LD SP,(caller_sp)
    RET
caller_sp: DW 0

; rpc: A=op, HL=payload pointer, DE=payload length (0 allowed).
; Returns C=0 on Accepted with the response read into `response`; C=1 on
; any deviation, with the controller state cleaned (release/abort).
rpc:
    PUSH HL
    PUSH DE
    LD HL,request+8
    CALL increment64
    POP DE
    POP HL
    JP C,rpc_fail
    LD (request+1),A
    LD (request+4),DE
    LD BC,0x79FD
    LD A,1
    OUT (C),A
    PUSH HL
    PUSH DE
    LD HL,request
    LD DE,40
    CALL write_bytes
    POP DE
    POP HL
    CALL write_bytes
    LD BC,0x79FD
    LD A,2
    OUT (C),A
    LD DE,0xFFFF
wait_ready:
    LD BC,0x77FD
    IN A,(C)
    AND 2
    JR NZ,read_header
    DEC DE
    LD A,D
    OR E
    JR NZ,wait_ready
    JP rpc_fail
read_header:
    LD HL,response
    LD DE,40
    CALL read_bytes
    LD A,(response)
    CP 1
    JR NZ,rpc_fail
    LD A,(response+1)
    OR A
    JR NZ,rpc_fail
    LD A,(response+7)
    OR A
    JR NZ,rpc_fail
    LD A,(response+6)
    OR A
    JR NZ,rpc_fail
    LD A,(response+5)
    OR A
    JR NZ,rpc_fail
    LD A,(response+4)
    CP 74
    JR NC,rpc_fail
    LD E,A
    LD A,(response+5)
    LD D,A
    LD HL,response+40
    CALL read_bytes
    LD BC,0x79FD
    LD A,5
    OUT (C),A
    JP validate_response
rpc_fail:
    LD BC,0x77FD
    IN A,(C)
    AND 2
    JR Z,rpc_abort
    LD BC,0x79FD
    LD A,5
    OUT (C),A
    JP rpc_setc
rpc_abort:
    LD BC,0x79FD
    LD A,3
    OUT (C),A
rpc_setc:
    SCF
    RET

; Do not accept stale payload bytes or a different request's response.
; rpc has already checked version, result and all high length bytes.
validate_response:
    LD A,(response+3)
    OR A
    JP NZ,rpc_setc
    LD HL,response+8
    LD DE,request+8
    LD B,8
    CALL equal
    RET C
    LD D,0
    LD A,(request+1)
    CP 1
    JR NZ,validate_not_query
    LD D,32
validate_not_query:
    CP 12
    JR NZ,validate_size
    LD D,73
validate_size:
    LD A,(response+4)
    CP D
    JP NZ,rpc_setc
    OR A
    RET

increment64:
    ; INC (HL) preserves carry: clear the caller's carry before incrementing,
    ; keeping A intact because rpc still needs its operation number.
    OR A
    LD B,8
increment_byte:
    INC (HL)
    RET NZ
    INC HL
    DJNZ increment_byte
    SCF
    RET
nonzero64:
    XOR A
    LD B,8
nonzero_byte:
    OR (HL)
    INC HL
    DJNZ nonzero_byte
    ; OR already clears carry and sets Z only when all eight bytes are zero.
    RET NZ
    SCF
    RET
write_bytes:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
write_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,write_loop
    RET
read_bytes:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
read_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,read_loop
    RET
equal:
    LD A,(DE)
    CP (HL)
    JP NZ,equal_bad
    INC HL
    INC DE
    DJNZ equal
    RET
equal_bad:
    SCF
    RET
zeros:
    LD A,(HL)
    OR A
    JP NZ,zeros_bad
    INC HL
    DJNZ zeros
    RET
zeros_bad:
    SCF
    RET

; The 40-byte request header: [0]=1, [1]=op (written by rpc), [4..8]=length,
; [8..16]=request id (incremented before each rpc), [16..40]=epochs.
request: DB 1,0,0,0
    DS 36,0
response: DS 113,0
mail: DB 1
    DB 1
    DS 7,0
    DB 0x11  ; 17 * round 1, as expected by the reused side responder
    DS 63,0
load_payload:
    DW 0
    DW 0
    DW side_end-side_start,0
side_start:
    DB 0x31,0xFF,0xBF,0xAF,0x32,0xA5,0x00,0x01
    DB 0xFD,0x74,0xED,0x78,0xE6,0x01,0xCA,0xA1
    DB 0x00,0x3E,0x04,0xED,0x79,0x21,0xA6,0x00
    DB 0x11,0x49,0x00,0x01,0xFD,0x75,0xED,0x78
    DB 0x77,0x23,0x1B,0x7A,0xB3,0x20,0xF7,0x3A
    DB 0xA6,0x00,0xFE,0x01,0xC2,0xA1,0x00,0x3A
    DB 0xA5,0x00,0x3C,0x57,0x3A,0xA7,0x00,0xBA
    DB 0xC2,0xA1,0x00,0x21,0xA8,0x00,0x1E,0x07
    DB 0xCD,0x97,0x00,0x7A,0x87,0x87,0x87,0x87
    DB 0x82,0x57,0x3A,0xAF,0x00,0xBA,0xC2,0xA1
    DB 0x00,0x21,0xB0,0x00,0x1E,0x3F,0xCD,0x97
    DB 0x00,0x01,0xFD,0x74,0x3E,0x05,0xED,0x79
    DB 0x3A,0xA5,0x00,0x3C,0x32,0xA5,0x00,0x32
    DB 0xF0,0x00,0x32,0xF8,0x00,0x7A,0xEE,0xFF
    DB 0x32,0xF9,0x00,0x3E,0x01,0xED,0x79,0x21
    DB 0xEF,0x00,0x11,0x49,0x00,0x01,0xFD,0x75
    DB 0x7E,0xED,0x79,0x23,0x1B,0x7A,0xB3,0x20
    DB 0xF7,0x01,0xFD,0x74,0x3E,0x02,0xED,0x79
    DB 0x3E,0x06,0xED,0x79,0xC3,0x07,0x00,0x7E
    DB 0xB7,0xC2,0xA1,0x00,0x23,0x1D,0x20,0xF7
    DB 0xC9,0x76,0xC3,0xA1,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x02
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00
side_end:
load_end:
ASSERT side_end-side_start <= 312
ASSERT 312 <= side_end-side_start
ASSERT $ <= 0x5F00
deadline: DS 4,0
zero_byte: DB 0
; String terminators are '$' (36), the stop byte of the BDOS fn 9 console
; print in this CP/M (the proven convention of drvsel, ramstat, hdfmt, mfmt).
; A NUL terminator lets the print run past the string into TPA memory until
; it hits a '$' in memory, and the machine stops answering the keyboard
; meanwhile (refusal4, 30 October: ~46 KB overprint, DIR keystrokes lost).
absent_text: DB "XJOB: NO EXPANSION",13,10,36
timeout_text: DB "XJOB: TIMEOUT (NO REPLY IN 10 S)",13,10,36
fault_text: DB "XJOB: FAULT",13,10,36
ok_text: DB "XJOB: OK ROUND=01 ANS=EE",13,10,36
    CLOCK_CODE
    ROWWAIT_CODE
