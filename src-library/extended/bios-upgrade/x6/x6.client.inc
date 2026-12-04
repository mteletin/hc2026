; ===========================================================================
; x6.client.inc -- reach the X6 network card from CP/M, through driver unit 18
;
; What it is:  the main-side half of the X6 driver (x6.driver.asm is the
;              other half). x6_call carries one X6 request frame to the job
;              on driver unit 18 and brings its reply frame back: a root SEND
;              of the frame to the unit's inbox, RECEIVE polls until the
;              reply is there, an ACK that frees the unit's outbox. Below it
;              sits x6_root, one request to the expansion root, which the
;              installer also uses to load, map, hand off and start the
;              driver.
; Builds:      nothing on its own; NETX6.COM, NETECHO.COM and any CP/M
;              program that talks to the card INCLUDE it once, where its code
;              and data may sit (it has no ORG and its data is part of the
;              program). The program also INCLUDEs
;              src-library/shared/machineid/1/machineid.inc and
;              src-library/shared/clock/1/clock.inc before it and expands
;              MACHINEID_CODE and CLOCK_CODE once.
; Runs on:     any CP/M 2.2 machine, and CP/M 3 on the extended HC2000: on
;              anything but an extended HC2000 with the full X5, x6_call
;              refuses (0xFE) without reading or writing a single port of
;              the root. It reaches the card on such a
;              machine with the X6 card, after NETX6 started the driver on
;              unit 18.
; Interface:   x6_call: HL = request frame, D = its length (4..64).
;                Out: A = 0 the reply frame is in x6_reply (its result byte
;                at x6_reply+2 says what the card made of the request);
;                A = 0xFE timeout or refusal on the way (not this machine,
;                the driver is not running, the root or the mailbox
;                refused, the reply never came); A = 0xFF bad length.
;                Clobbers BC, DE, HL.
;              x6_machine: is this an extended HC2000 with the X5? Out: A =
;                0 yes; 1 not an HC2000 with its supplied BIOS, CP/M 2.2's
;                or the house CP/M 3's (known by memory, no port read); 2 no
;                valid identity record; 3 no X5
;                (capability bit 10). Checked once, then remembered; the
;                record is left at x6_record. Clobbers BC, DE, HL.
;              x6_root: A = root operation, HL = payload, DE = its length,
;                to unit x6_unit with the epochs at x6_hdr+16.
;                Out: A = the root's result (0 accepted, 1 busy, 2 stale
;                epoch, 3 invalid frame, 4 invalid state, 5 denied, 6
;                unsupported, 7 resource limit, 8 not found) or 0xFE (the
;                channel is in use, no reply, a malformed reply). The reply
;                header is at x6_rhdr (+2 the unit's lifecycle), its payload
;                at x6_rdata (the first X6_RDATA_MAX bytes; x6_rlen = its full
;                length). Clobbers BC, DE, HL.
;              x6_query: HL = unit. QUERY with all-zero epochs; on success
;                the unit's current epochs are copied into x6_hdr, so the
;                next x6_root to that unit carries them. Out as x6_root.
;              Ports: the root's 0x7BFD / 0x7AFD unit select, 0x79FD control,
;              0x78FD data, 0x77FD status (src/Hc2000.Machine/Expansion/
;              ExpansionController.cs).
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal;
;              adapted from examples/x2-service/x2.owned.asm.
; ===========================================================================
;
; A root request is a 40-byte header and a payload: version 1, the
; operation, two zero bytes, the payload length (u32), a request id that is
; not zero (u64), then the unit's resource, execution and map epochs (u64
; each). Every reply header carries the unit's current epochs at the same
; offsets; a QUERY with all-zero epochs is the one request admitted without
; knowing them, which is how a program learns them.
;
; The mailbox frame to and from the unit is 73 bytes: the payload length,
; an 8-byte id that is not zero, then 64 payload bytes, zero past the
; payload.

X6_ROOT_UNIT_LO EQU 0x7BFD
X6_ROOT_UNIT_HI EQU 0x7AFD
X6_ROOT_CONTROL EQU 0x79FD
X6_ROOT_DATA    EQU 0x78FD
X6_ROOT_STATUS  EQU 0x77FD

; Root operations.
X6_OP_QUERY     EQU 1
X6_OP_LOAD      EQU 4
X6_OP_START     EQU 7
X6_OP_SEND      EQU 11
X6_OP_RECEIVE   EQU 12
X6_OP_ACK       EQU 13
X6_OP_MAP       EQU 14
X6_OP_HANDOFF   EQU 15
X6_OP_MAP_OBSERVE EQU 16

; Root results and the unit lifecycles a reply header reports at +2.
X6_ROOT_BUSY    EQU 1
X6_ROOT_STALE   EQU 2
X6_ROOT_STATE   EQU 4
X6_ROOT_NOTFOUND EQU 8
X6_LIFE_RESET   EQU 0
X6_LIFE_RUNNING EQU 1
X6_LIFE_WAITING EQU 6

; The driver unit, and how long to wait for its reply: X6_REPLY_MS by the
; clock (clock.inc: the X3's master clock, else the frame interrupt), the
; same at every speed of the main Z80 (hc2000-clock-based-timing).
X6_DRIVER_UNIT  EQU 18
X6_REPLY_MS     EQU 5000
    ASSERT LIB_CLOCK_VERSION == 1
X6_RDATA_MAX    EQU 96
X6_MAIL_BYTES   EQU 73

; X6 card ops (src/Hc2000.App/Network/X6NetRuntime.cs) and reply results.
X6_HELLO        EQU 0x00
X6_PARAM        EQU 0x10
X6_OPEN         EQU 0x11
X6_STATUS       EQU 0x12
X6_SEND         EQU 0x13
X6_RECV         EQU 0x14
X6_RESIZE       EQU 0x15
X6_CLOSE        EQU 0x16

; ---------------------------------------------------------------------------
; x6_call: one X6 request frame to the driver and its reply frame back.
; First the length (4..64) and, once per program, x6_sync: learn unit 18's
; epochs, check its job runs, clear a reply a previous program left behind.
x6_call:
    LD A,D
    CP 4
    JR C,x6_call_length
    CP X6_MAIL_BYTES-9+1
    JR C,x6_call_length_ok
x6_call_length:
    LD A,0xFF
    RET
x6_call_length_ok:
    LD (x6_frame_len),A
    LD (x6_frame_ptr),HL
    LD DE,x6_deadline
    LD HL,X6_REPLY_MS
    CALL clock_set
    LD A,(x6_synced)
    OR A
    JR NZ,x6_call_mail
    CALL x6_sync
    OR A
    JP NZ,x6_call_failed

; Build the mailbox frame: zeros, the payload length, the id, the frame.
x6_call_mail:
    LD HL,x6_mail
    LD DE,x6_mail+1
    LD BC,X6_MAIL_BYTES-1
    LD (HL),0
    LDIR
    LD A,(x6_frame_len)
    LD (x6_mail),A
    LD HL,x6_mail_id
    LD DE,x6_mail+1
    LD BC,8
    LDIR
    LD A,(x6_frame_len)
    LD C,A
    LD B,0
    LD HL,(x6_frame_ptr)
    LD DE,x6_mail+9
    LDIR

; SEND (operation 11) the frame to the unit's inbox. "Busy" means the job
; has not yet taken the previous request; try again, within the reply's time.
x6_call_send:
    LD A,X6_OP_SEND
    LD HL,x6_mail
    LD DE,X6_MAIL_BYTES
    CALL x6_root
    OR A
    JR Z,x6_call_sent
    CP X6_ROOT_BUSY
    JP NZ,x6_call_failed
    CALL x6_count
    JP Z,x6_call_failed
    JR x6_call_send

; RECEIVE (operation 12) until the reply is there: "busy" means not yet.
x6_call_sent:
x6_call_poll:
    LD A,X6_OP_RECEIVE
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    JR Z,x6_call_received
    CP X6_ROOT_BUSY
    JP NZ,x6_call_failed
    CALL x6_count
    JP Z,x6_call_failed
    JR x6_call_poll

; The reply is a 73-byte frame. One with another id is a stale reply: ACK it
; away and keep polling for ours.
x6_call_received:
    LD A,(x6_rlen)
    CP X6_MAIL_BYTES
    JP NZ,x6_call_failed
    LD HL,x6_mail_id
    LD DE,x6_rdata+1
    LD B,8
x6_call_id:
    LD A,(DE)
    CP (HL)
    JR NZ,x6_call_stale
    INC DE
    INC HL
    DJNZ x6_call_id
    JR x6_call_ours
x6_call_stale:
    CALL x6_ack_rdata
    OR A
    JP NZ,x6_call_failed
    CALL x6_count
    JP Z,x6_call_failed
    JR x6_call_poll

; Ours: the payload must be one reply frame, [1, op, result, n] + n bytes,
; 4..64 bytes in all. Copy it to x6_reply, then ACK it (operation 13), which
; frees the unit's outbox for the next reply.
x6_call_ours:
    LD A,(x6_rdata)
    CP 4
    JP C,x6_call_failed
    CP X6_MAIL_BYTES-9+1
    JP NC,x6_call_failed
    LD C,A
    LD A,(x6_rdata+9)
    CP 1
    JP NZ,x6_call_failed
    LD A,(x6_rdata+12)
    ADD A,4
    CP C
    JP NZ,x6_call_failed
    LD B,0
    LD HL,x6_rdata+9
    LD DE,x6_reply
    LDIR
    CALL x6_ack_rdata
    OR A
    JP NZ,x6_call_failed

; Next id (64-bit increment; it never wraps in practice, and a wrap to zero
; restarts at 1 because zero is not an id).
    LD HL,x6_mail_id
    LD B,8
x6_call_next_id:
    INC (HL)
    JR NZ,x6_call_done
    INC HL
    DJNZ x6_call_next_id
    LD A,1
    LD (x6_mail_id),A
x6_call_done:
    XOR A
    RET

; Any failure: sync again on the next call, A = 0xFE.
x6_call_failed:
    XOR A
    LD (x6_synced),A
    LD A,0xFE
    RET

; x6_count: one more poll for the job: Z when the reply's time is up
; (clock_look: with the X3 the clock is read every 32nd poll, a poll being
; quick and a read of the clock a frame to the card; with the frame
; interrupt each poll waits for the next interrupt). Clobbers A, BC, DE, HL.
x6_count:
    LD DE,x6_deadline
    CALL clock_look
    SBC A,A                   ; 0xFF when the time is up
    CPL
    OR A                      ; Z then
    RET

; x6_ack_rdata: ACK the reply at x6_rdata by its own id (x6_rdata+1).
; Out: A = 0 accepted, else the root's refusal. Clobbers BC, DE, HL.
x6_ack_rdata:
    LD HL,x6_rdata+1
    LD DE,x6_ack_id
    LD BC,8
    LDIR
    LD A,X6_OP_ACK
    LD HL,x6_ack_id
    LD DE,8
    CALL x6_root
    OR A
    RET NZ
    LD A,(x6_rlen)
    OR A
    RET

; x6_sync: the machine first (x6_machine), then QUERY unit 18 for its
; epochs. Its job must be running or waiting for mail (a unit that is reset,
; paused or faulted has no driver to answer). Then one RECEIVE: a reply
; already waiting was left by a program that stopped before taking it, and
; is ACKed away. Out: A = 0 ready, 0xFE not. Clobbers BC, DE, HL.
x6_sync:
    CALL x6_machine
    OR A
    JR NZ,x6_sync_failed
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    JR NZ,x6_sync_failed
    LD A,(x6_rhdr+2)
    CP X6_LIFE_RUNNING
    JR Z,x6_sync_running
    CP X6_LIFE_WAITING
    JR NZ,x6_sync_failed
x6_sync_running:
    LD A,X6_OP_RECEIVE
    LD HL,0
    LD DE,0
    CALL x6_root
    CP X6_ROOT_BUSY
    JR Z,x6_sync_clear
    OR A
    JR NZ,x6_sync_failed
    CALL x6_ack_rdata
    OR A
    JR NZ,x6_sync_failed
x6_sync_clear:
    LD A,1
    LD (x6_synced),A
    XOR A
    RET
x6_sync_failed:
    LD A,0xFE
    RET

; ---------------------------------------------------------------------------
; x6_machine: an extended HC2000 with the X5, or why not; the answer is kept
; in x6_machine_state (0xFF until the first call). By memory first, so a
; machine whose ports mean something else (a COBRA's floppy controller
; answers there) is never read: the warm-boot vector at 0x0001 points into
; a BIOS at 0xD300 that is the HC2000's own: the stock CP/M 2.2 BIOS holds
; its warm-boot error text at 0xD3AE, the house CP/M 3 BIOSes (nonbanked and
; banked, bios/src/hc2000/upgrade/cpm3.bios.asm and cpm3.bnkbios.asm) their
; signature right after the 33 vectors, at 0xD363. Then the identity record
; (machineid.inc): signature and checksum, and capability bit 10, the X5
; (record byte 8, bit 2).
x6_machine:
    LD A,(x6_machine_state)
    CP 0xFF
    RET NZ
    LD HL,(0x0001)
    LD DE,0xD303
    OR A
    SBC HL,DE
    LD C,1
    JR NZ,x6_machine_done
    LD HL,0xD3AE
    LD DE,x6_warm_text
    LD B,16
    CALL x6_same
    JR Z,x6_machine_bios
    LD HL,0xD363
    LD DE,x6_cpm3_text
    LD B,14
    CALL x6_same
    JR NZ,x6_machine_done
x6_machine_bios:
    MACHINEID_PROBE
    LD C,2
    JR Z,x6_machine_done
    MACHINEID_READ x6_record
    LD C,2
    JR Z,x6_machine_done
    LD A,(x6_record+8)
    BIT 2,A
    LD C,3
    JR Z,x6_machine_done
    LD C,0
x6_machine_done:
    LD A,C
    LD (x6_machine_state),A
    RET
; x6_same: Z when the B bytes at HL are the B bytes at DE. Clobbers A, B,
; DE, HL.
x6_same:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ x6_same
    RET

; ---------------------------------------------------------------------------
; x6_query: HL = unit. QUERY (operation 1) with all-zero epochs, then take
; the epochs from the reply header. Any later x6_call syncs again, since the
; unit addressed may have changed.
x6_query:
    LD (x6_unit),HL
    XOR A
    LD (x6_synced),A
    LD HL,x6_hdr+16
    LD B,24
x6_query_zero:
    LD (HL),A
    INC HL
    DJNZ x6_query_zero
    LD A,X6_OP_QUERY
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    RET NZ
    LD HL,x6_rhdr+16
    LD DE,x6_hdr+16
    LD BC,24
    LDIR
    XOR A
    RET

; x6_root: one root request to unit x6_unit. First the root's status bits
; 0-2 (frame open, reply unread, control pending): a frame or reply left by
; a program that stopped half-way is cancelled (control 3) or released
; (control 5); a control still pending fails.
x6_root:
    LD (x6_hdr+1),A
    LD (x6_payload_ptr),HL
    LD (x6_hdr+4),DE
    LD BC,X6_ROOT_STATUS
    IN A,(C)
    AND 7
    JR Z,x6_root_free
    LD BC,X6_ROOT_CONTROL
    LD A,3
    OUT (C),A
    LD A,5
    OUT (C),A
    LD BC,X6_ROOT_STATUS
    IN A,(C)
    AND 7
    JR NZ,x6_root_failed
; Select the unit, begin (control 1), write the header and the payload,
; submit (control 2).
x6_root_free:
    LD BC,X6_ROOT_UNIT_LO
    LD A,(x6_unit)
    OUT (C),A
    LD BC,X6_ROOT_UNIT_HI
    LD A,(x6_unit+1)
    OUT (C),A
    LD BC,X6_ROOT_CONTROL
    LD A,1
    OUT (C),A
    LD HL,x6_hdr
    LD DE,40
    CALL x6_write_bytes
    LD HL,(x6_payload_ptr)
    LD DE,(x6_hdr+4)
    CALL x6_write_bytes
    LD BC,X6_ROOT_CONTROL
    LD A,2
    OUT (C),A
; Wait for "reply ready" (status bit 1). The root answers a request at once,
; as it is submitted; the 65535 reads guard the protocol, they are not a time.
    LD BC,X6_ROOT_STATUS
    LD DE,0xFFFF
x6_root_wait:
    IN A,(C)
    AND 2
    JR NZ,x6_root_reply
    DEC DE
    LD A,D
    OR E
    JR NZ,x6_root_wait
x6_root_failed:
    LD A,0xFE
    RET
; Read the 40-byte header. A payload over 64K is malformed; of the rest the
; first X6_RDATA_MAX bytes are kept and releasing the reply (control 5)
; discards the others.
x6_root_reply:
    LD HL,x6_rhdr
    LD DE,40
    CALL x6_read_bytes
    LD HL,(x6_rhdr+4)
    LD (x6_rlen),HL
    LD A,(x6_rhdr+6)
    LD B,A
    LD A,(x6_rhdr+7)
    OR B
    JR NZ,x6_root_release_failed
; DE = the bytes to keep: the length, or X6_RDATA_MAX when it is longer
; (X6_RDATA_MAX - 1 - length borrows exactly when length >= X6_RDATA_MAX).
    EX DE,HL
    LD HL,X6_RDATA_MAX-1
    OR A
    SBC HL,DE
    JR NC,x6_root_keep
    LD DE,X6_RDATA_MAX
x6_root_keep:
    LD HL,x6_rdata
    CALL x6_read_bytes
    LD BC,X6_ROOT_CONTROL
    LD A,5
    OUT (C),A
; A reply is version 1 with byte 3 zero and our request id echoed.
    LD A,(x6_rhdr)
    CP 1
    JR NZ,x6_root_failed
    LD A,(x6_rhdr+3)
    OR A
    JR NZ,x6_root_failed
    LD HL,x6_hdr+8
    LD DE,x6_rhdr+8
    LD B,8
x6_root_id:
    LD A,(DE)
    CP (HL)
    JR NZ,x6_root_failed
    INC DE
    INC HL
    DJNZ x6_root_id
    LD A,(x6_rhdr+1)
    RET
x6_root_release_failed:
    LD BC,X6_ROOT_CONTROL
    LD A,5
    OUT (C),A
    JR x6_root_failed

; x6_write_bytes / x6_read_bytes: DE bytes from HL to the root data port, or
; from it to HL (none when DE = 0). Clobber A, BC, DE, HL.
x6_write_bytes:
    LD A,D
    OR E
    RET Z
    LD BC,X6_ROOT_DATA
x6_write_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,x6_write_loop
    RET
x6_read_bytes:
    LD A,D
    OR E
    RET Z
    LD BC,X6_ROOT_DATA
x6_read_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,x6_read_loop
    RET

; ---------------------------------------------------------------------------
; Client state. x6_unit: the unit x6_root addresses. x6_hdr: the request
; header (version 1; operation and length set per call; the fixed request
; id 0x3658, "X6"; the unit's epochs, from x6_query). x6_rhdr / x6_rdata /
; x6_rlen: the last reply. x6_mail_id: the next mailbox id. x6_synced: set
; once x6_sync has run. x6_mail: the outgoing mailbox frame. x6_reply: the
; last X6 reply frame. x6_machine_state / x6_record / x6_warm_text /
; x6_cpm3_text: what x6_machine found, the identity record, the stock BIOS
; text and the house CP/M 3 BIOS signature it looks for.
x6_unit:        DW X6_DRIVER_UNIT
x6_hdr:
    DB 1,0,0,0, 0,0,0,0
    DB 0x58,0x36,0,0,0,0,0,0
    DS 24,0
x6_rhdr:        DS 40,0
x6_rdata:       DS X6_RDATA_MAX,0
x6_rlen:        DW 0
x6_mail_id:     DB 1,0,0,0,0,0,0,0
x6_ack_id:      DS 8,0
x6_synced:      DB 0
x6_frame_len:   DB 0
x6_frame_ptr:   DW 0
x6_payload_ptr: DW 0
x6_deadline:    DS 4,0
x6_mail:        DS X6_MAIL_BYTES,0
x6_reply:       DS 64,0
x6_machine_state: DB 0xFF
x6_record:      DS 16,0
x6_warm_text:   DB "WARM BOOT ERROR$"
x6_cpm3_text:   DB "HC2000 CP/M 3$"
