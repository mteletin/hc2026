; ===========================================================================
; e3d.core.asm -- the 3D engine's main half, version 1: units, camera, rooms
;
; What it is:  the calls e3d.inc lists, except the output stage's: it finds
;              the machine, loads the compute units with the side job and the
;              world, mails them the camera every frame (one MAIL SEND SET, or
;              one MAIL SEND a unit), waits in HALT for their parks, hands the
;              finished bands to the output stage (e3d.x2.asm), and moves the
;              camera through the world: a room's walls stop it E3D_MARGIN
;              short, a door lets it through into the room behind.
; Builds:      nothing on its own; E3D_CODE (e3d.inc) includes it. Its labels
;              start e3d_ / E3D_P_.
; Runs on:     the full workstation under CP/M 2.2 (BDOS 115, the X2 card,
;              the X5 expansion); targets.inc gives the identity bank.
; Interface:   e3d.inc. For the output stage: e3d_ctl_send (a controller
;              request to unit E3D_P_CUR), e3d_band_page, e3d_fail (give the
;              machine back, return CF from the public call), and the
;              interrupt flags E3D_P_DMADONE, E3D_P_PRESENTED, E3D_P_SHOWN.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine; the frame pipeline
;              of ROOM.COM (step 1) and the study's bench.
; ===========================================================================
;
; Controller protocol (ExpansionController, port block 7F..): select a unit
; (OUT 7BFD low, OUT 7AFD high), begin (OUT 79FD,1), stream the frame to
; 78FD, submit (OUT 79FD,2). A frame is a 40-byte header (version 1, opcode,
; 0, 0, u32 payload length, the nonzero field, 7 zero bytes, then the unit's
; resource, execution and map epochs as u64) and the payload. Status 77FD:
; bit 1 a receipt waits, bit 3 a unit fault, bits 4-7 the last result. A
; receipt (40-byte header, payload length at +4, epochs at +16/+24/+32, then
; the payload) is read from 78FD and released with OUT 79FD,5. Opcodes: 1
; QUERY, 2 RESET, 4 REPLACE IMAGE, 7 START, 11 MAIL SEND, 17 LEND, 19 SET
; UNIT CLOCK, 20 MAIL SEND SET (from the root, unit 0). Every receipt's
; epochs go back into the unit's cell, so no request goes out stale.

E3D_P_UDONE     EQU E3D_RAM+0x140  ; unit-done sources (a unit halted: a failure)
E3D_P_DMADONE   EQU E3D_RAM+0x141  ; dma-complete sources
E3D_P_PRESENTED EQU E3D_RAM+0x142  ; frame-presented (the card took the Present)
E3D_P_SHOWN     EQU E3D_RAM+0x143  ; frame-shown (the last Present is on screen)
E3D_P_MWAIT     EQU E3D_RAM+0x144  ; unit-mailbox-wait sources this frame (the units' parks)
E3D_P_DMAWANT   EQU E3D_RAM+0x145
E3D_P_FDONE     EQU E3D_RAM+0x146  ; 1 once the units are started
E3D_P_TOOK      EQU E3D_RAM+0x147  ; 1 while the interrupts are the engine's
E3D_P_OLDI      EQU E3D_RAM+0x148
E3D_P_TOOKOUT   EQU E3D_RAM+0x149  ; 1 while the output stage has the card
E3D_P_UNITSUP   EQU E3D_RAM+0x14A  ; 1 once the units were touched
E3D_P_CUR       EQU E3D_RAM+0x14B  ; the unit the controller helpers talk to (0 the root)
E3D_P_CTLOP     EQU E3D_RAM+0x14C
E3D_P_CTLPTR    EQU E3D_RAM+0x14D  ; u16
E3D_P_CTLLEN    EQU E3D_RAM+0x14F  ; u16
E3D_P_ROWS      EQU E3D_RAM+0x151  ; each band's rows: 240 / units
E3D_P_BANDLEN   EQU E3D_RAM+0x152  ; u16 each band's bytes
E3D_P_SEG1      EQU E3D_RAM+0x154  ; u16 the part in the band's first page
E3D_P_SEG2      EQU E3D_RAM+0x156  ; u16 the rest (0: none)
E3D_P_SP        EQU E3D_RAM+0x158  ; u16 the stack at the public call, for e3d_fail
E3D_P_PX        EQU E3D_RAM+0x15A  ; s16 a point being tried
E3D_P_PZ        EQU E3D_RAM+0x15C
E3D_P_POLYP     EQU E3D_RAM+0x15E  ; u16
E3D_P_PCOUNT    EQU E3D_RAM+0x160
E3D_P_CELLP     EQU E3D_RAM+0x161  ; u16
E3D_P_DIST      EQU E3D_RAM+0x163
E3D_P_DX        EQU E3D_RAM+0x164  ; s16
E3D_P_DZ        EQU E3D_RAM+0x166
E3D_P_ID        EQU E3D_RAM+0x168  ; 16 bytes: the identity record
E3D_P_IMGP      EQU E3D_RAM+0x178  ; u16 the image being sent
E3D_P_IMGLEN    EQU E3D_RAM+0x17A  ; u16
E3D_P_IMGAT     EQU E3D_RAM+0x17C  ; u16 where it goes in the unit
E3D_P_KEYS      EQU E3D_RAM+0x17E
E3D_P_BX0       EQU E3D_RAM+0x180  ; s16 a box being tested: x0, z0, x1, z1
E3D_P_BZ0       EQU E3D_RAM+0x182
E3D_P_BX1       EQU E3D_RAM+0x184
E3D_P_BZ1       EQU E3D_RAM+0x186
E3D_P_MX        EQU E3D_RAM+0x188  ; s16 how far in from its x ends (negative: out)
E3D_P_MZ        EQU E3D_RAM+0x18A  ; and from its z ends
E3D_P_TEXN      EQU E3D_RAM+0x193  ; the world's textures (0..8)
E3D_P_PART      EQU E3D_RAM+0x194  ; u16 the world's bytes before its textures
E3D_P_TEXP      EQU E3D_RAM+0x196  ; u16 its first texture row
E3D_P_NEWLV     EQU E3D_RAM+0x198  ; the kind e3d_check_world found: 1 a v1 world, 2 a v2 level
E3D_P_WANTU     EQU E3D_RAM+0x199  ; the units the game asked for (a level always takes 16)
E3D_P_MAXU      EQU E3D_RAM+0x19A  ; the most units loaded since e3d_init (e3d_leave resets them)
E3D_P_SPANOK    EQU E3D_RAM+0x19B  ; 8 when the X2 has its span engine and E3D_OPT_NOSPANS is off
E3D_P_SHAREOK   EQU E3D_RAM+0x19C  ; 16 when the controller has STORE GATHER and E3D_OPT_NOSHARE is off
E3D_P_ROUND     EQU E3D_RAM+0x19D  ; the round being mailed: 0 a frame's only one, 16 the share round, 32 the draw round
E3D_P_STARTED   EQU E3D_RAM+0x19E  ; 1 once the units are started
E3D_P_GATHERP   EQU E3D_RAM+0x19F  ; u16 the STORE GATHER payload being sent
E3D_P_CYCLEOK   EQU E3D_RAM+0x1A4  ; 64 when the units have their cycle counters (step 12)
E3D_P_MFX       EQU E3D_RAM+0x1A5  ; the mouse's turn and pitch not yet made, in sixteenths of a step (0..15)
E3D_P_MFY       EQU E3D_RAM+0x1A6
E3D_P_ASYNC     EQU E3D_RAM+0x1AA  ; 1 in e3d_frame_begin (E3D_THINGS 1): the frame returns once its draw round is mailed
E3D_P_NOWAIT    EQU E3D_RAM+0x1AB  ; 1 while that round is being mailed: e3d_round does not wait for the units
E3D_P_XPEND     EQU E3D_RAM+0x1AC  ; 1 when e3d_frame_end kicked DrawSpans async for the next e3d_frame_begin to Present
; Even bands (step 11, doc spec-bands)
E3D_P_COSTS     EQU E3D_RAM+0x500  ; 16 x u16: the cost each unit counted for its band last frame (8192 T-states a unit)
E3D_P_BFIRST    EQU E3D_RAM+0x520  ; 17 bytes: the bands' first rows the next frame's mails carry (the last 240)
E3D_P_BUSED     EQU E3D_RAM+0x531  ; 17 bytes: the ones the last frame was drawn with
E3D_P_BNEXT     EQU E3D_RAM+0x542  ; 17 bytes: where the costs put the boundaries (before the step)
E3D_P_BSTEP     EQU E3D_RAM+0x553  ; u16 a sixteenth of the whole cost
E3D_P_BTARGET   EQU E3D_RAM+0x555  ; u16 the cost the next boundary is at
E3D_P_BBEFORE   EQU E3D_RAM+0x557  ; u16 the cost of the bands before this one
E3D_P_BK        EQU E3D_RAM+0x559  ; the next boundary
E3D_P_BB        EQU E3D_RAM+0x55A  ; the band
E3D_P_SMALLP    EQU E3D_RAM+0x1B0  ; a short controller payload (16)
E3D_P_XCMD      EQU E3D_RAM+0x1C0  ; an X2 command frame being built (32)
E3D_P_FRAME     EQU E3D_RAM+0x200  ; the 40-byte request header
E3D_P_RCV       EQU E3D_RAM+0x230  ; a receipt: 40-byte header + up to 80 payload bytes
E3D_P_EPOCHS    EQU E3D_RAM+0x2B0  ; per unit: resource, execution, map epochs (3 x u32)
E3D_P_MAILP     EQU E3D_RAM+0x370  ; the 73-byte mail frame
E3D_P_MSETP     EQU E3D_RAM+0x3C0  ; MAIL SEND SET's payload: mask, ordinal at, 0, the frame, the epochs
E3D_P_IMTABLE   EQU E3D_RAM  ; the IM 2 table: 257 bytes, each E3D_P_IMJUMP's low byte
E3D_P_IMJUMP    EQU ((E3D_RAM >> 8) + 5) * 257  ; JP e3d_int: each IM 2 table byte is its high and low byte
    ASSERT E3D_P_IMJUMP >= E3D_RAM+0x560 && E3D_P_IMJUMP <= E3D_RAM+0x5FC
E3D_P_UNITWORLD EQU 0x9000  ; where the units keep the world (e3d.job.asm E3J_WORLD)
E3D_P_UNITTEX   EQU 0x2000  ; and the textures' rows (E3J_TEX)
    IF E3D_THINGS == 0
E3D_P_JOBLEN    EQU e3d_job_end - e3d_job_image
    ENDIF
E3D_P_JOB2LEN   EQU e3d_job2_end - e3d_job2_image

; --- The interrupt handler: the only reader of 7F9D. A read pops one source:
; bits 0-4 the id, the class above (0x20 unit-done, 0x40 unit-mailbox-wait,
; 0x60 dma-complete, 0x80 frame-presented, 0xA0 frame-shown); zero when
; drained. The 50 Hz frame clock wakes us too and drains to zero.
e3d_int:
    PUSH AF
    PUSH BC
    PUSH HL
e3d_int_drain:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,e3d_int_out
    AND 0xE0
    LD HL,E3D_P_MWAIT
    CP 0x40
    JR Z,e3d_int_count
    LD HL,E3D_P_DMADONE
    CP 0x60
    JR Z,e3d_int_count
    LD HL,E3D_P_UDONE
    CP 0x20
    JR Z,e3d_int_count
    LD HL,E3D_P_SHOWN
    CP 0xA0
    JR Z,e3d_int_flag
    LD HL,E3D_P_PRESENTED
    CP 0x80
    JR NZ,e3d_int_drain
e3d_int_flag:
    LD (HL),1
    JR e3d_int_drain
e3d_int_count:
    INC (HL)
    JR e3d_int_drain
e3d_int_out:
    POP HL
    POP BC
    POP AF
    EI
    RETI

; --- Finding the machine ---

; e3d_probe: CF = 1 when this is not the full workstation: BDOS 115 answers
; the invalid E = 3 with 0xFF there (the stock CP/M has no 115), and the
; identity record names the X2, the X5 and its side Z80s. Leaves the record
; at E3D_P_ID.
e3d_probe:
    LD C,115
    LD E,3
    CALL 5
    CP 0xFF
    JR NZ,e3d_probe_no
    ; the identity record: byte n at ID_PORT_FIRST + n ID_PORT_STRIDE
    LD HL,E3D_P_ID
    LD BC,ID_PORT_FIRST
    LD E,16
e3d_probe_read:
    IN A,(C)
    LD (HL),A
    INC HL
    LD A,B
    ADD A,ID_PORT_STRIDE >> 8
    LD B,A
    DEC E
    JR NZ,e3d_probe_read
    LD HL,E3D_P_ID
    LD A,(HL)
    CP 'H'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP 'C'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP '2'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP 'K'
    JR NZ,e3d_probe_no
    ; the checksum: byte 15 = the low byte of the sum of 0-14
    LD HL,E3D_P_ID
    LD B,15
    XOR A
e3d_probe_sum:
    ADD A,(HL)
    INC HL
    DJNZ e3d_probe_sum
    CP (HL)
    JR NZ,e3d_probe_no
    ; X2 (bit 7), X5 (bit 10), side Z80s (bit 11)
    LD A,(E3D_P_ID+7)
    BIT CAP_X2,A
    JR Z,e3d_probe_no
    LD A,(E3D_P_ID+8)
    BIT CAP_X5-8,A
    JR Z,e3d_probe_no
    BIT CAP_SIDE_Z80-8,A
    JR Z,e3d_probe_no
    OR A
    RET
e3d_probe_no:
    SCF
    RET

; --- Starting and leaving ---

; e3d_init: see e3d.inc.
e3d_init:
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    LD HL,E3D_CAMX
    LD DE,E3D_CAMX+1
    LD BC,E3D_P_EPOCHS+192-E3D_CAMX-1
    LD (HL),0
    LDIR                  ; the engine's variables, its controller buffers and epochs zero
    POP HL
    POP DE
    POP BC
    POP AF
    LD (E3D_OPTS),A
    LD (E3D_WORLDP),HL
    LD (E3D_WORLDLEN),DE
    LD A,C
    LD (E3D_UCLOCK),A
    LD A,B
    CP 4
    JR Z,e3d_init_units
    CP 8
    JR Z,e3d_init_units
    LD A,16
e3d_init_units:
    LD (E3D_UNITS),A
    LD (E3D_P_WANTU),A
    CALL e3d_probe
    LD A,E3D_ERR_MACHINE
    RET C
    CALL e3d_check_world  ; CF: A the reason
    RET C
    ; what the machine has: bit 16 frame-shown, bit 17 MAIL SEND SET, bit 18
    ; the units' math port
    LD A,(E3D_P_ID+9)
    LD C,0
    BIT CAP_X2_SHOWN-16,A
    JR Z,e3d_init_noshown
    SET 1,C
e3d_init_noshown:
    BIT CAP_MAIL_SET-16,A
    JR Z,e3d_init_noset
    SET 0,C
e3d_init_noset:
    BIT CAP_UNIT_MATH-16,A
    JR Z,e3d_init_nomath
    SET 2,C
e3d_init_nomath:
    ; bit 21: the X2's span engine, for a level (e3d_load)
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_X2_SPANS-16)
    JR Z,e3d_init_nospans
    LD A,(E3D_OPTS)
    AND E3D_OPT_NOSPANS
    JR NZ,e3d_init_nospans
    LD A,8
    LD (E3D_P_SPANOK),A
e3d_init_nospans:
    ; bit 22: STORE GATHER, for a level's shared geometry (e3d_load)
    XOR A
    LD (E3D_P_SHAREOK),A
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_UNIT_GATHER-16)
    JR Z,e3d_init_noshare
    LD A,(E3D_OPTS)
    AND E3D_OPT_NOSHARE
    JR NZ,e3d_init_noshare
    LD A,16
    LD (E3D_P_SHAREOK),A
e3d_init_noshare:
    ; bit 23: the units' cycle counters, for even bands (e3d_load)
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_UNIT_CYCLES-16)
    JR Z,e3d_init_nocycles
    LD A,64               ; (Z: A is 0)
e3d_init_nocycles:
    LD (E3D_P_CYCLEOK),A
    CALL e3d_mouse        ; E3D_MSENS 0: what the mouse did before the game is dropped
    XOR A
    LD (E3D_MWHEEL),A
    LD A,4
    LD (E3D_MSENS),A
    LD A,(E3D_OPTS)
    BIT 1,A
    JR Z,e3d_init_shown_ok
    RES 1,C
e3d_init_shown_ok:
    BIT 2,A
    JR Z,e3d_init_set_ok
    RES 0,C
e3d_init_set_ok:
    BIT 4,A
    JR Z,e3d_init_math_ok
    RES 2,C               ; E3D_OPT_NOMATH: the units' software arithmetic
e3d_init_math_ok:
    LD A,C
    LD (E3D_HW),A
    CALL e3d_band_geometry
    LD (E3D_P_SP),SP
    CALL e3d_out_take     ; the card: MODE 0, the console's state kept
    JR NC,e3d_init_card
    LD A,E3D_ERR_MACHINE
    SCF
    RET
e3d_init_card:
    ; The interrupts are the engine's while it runs: its own IM 2 table, any
    ; vector byte lands on JP e3d_int; the BIOS's I comes back on the way out.
    DI
    LD A,I
    LD (E3D_P_OLDI),A
    LD HL,E3D_P_IMTABLE
    LD DE,E3D_P_IMTABLE+1
    LD BC,256
    LD (HL),E3D_P_IMJUMP & 0xFF
    LDIR
    LD A,0xC3
    LD (E3D_P_IMJUMP),A
    LD HL,e3d_int
    LD (E3D_P_IMJUMP+1),HL
    LD A,E3D_P_IMTABLE >> 8
    LD I,A
    IM 2
    LD A,1
    LD (E3D_P_TOOK),A
    LD (E3D_STATE),A
    EI
    CALL e3d_load
    LD A,6
    LD BC,0x79FD
    OUT (C),A             ; the row's sources reach the INT line
    OR A
    RET

; e3d_world: see e3d.inc.
e3d_world:
    LD (E3D_P_SP),SP
    LD A,(E3D_STATE)
    CP 1
    JR Z,e3d_world_go
    LD A,E3D_ERR_REFUSED
    SCF
    RET
e3d_world_go:
    LD BC,(E3D_WORLDP)    ; the world before, in case this one is refused
    PUSH BC
    LD BC,(E3D_WORLDLEN)
    PUSH BC
    LD (E3D_WORLDP),HL
    LD (E3D_WORLDLEN),DE
    CALL e3d_check_world
    POP DE
    POP HL
    JR NC,e3d_world_load
    LD (E3D_WORLDP),HL
    LD (E3D_WORLDLEN),DE
    RET                   ; CF and A from e3d_check_world
e3d_world_load:
    IF E3D_THINGS
    CALL e3d_xpend_flush
    ENDIF
    CALL e3d_load
    OR A
    RET

; e3d_store: see e3d.inc. One STORE WRITE (op 21, to the root): u16 the
; store page (STOREAT >> 14), u16 the offset in it, u32 DE, then the bytes.
; Busy (a unit draws) is waited out, a HALT a try while interrupts are on.
e3d_store:
    LD A,(E3D_P_ID+9)
    BIT CAP_UNIT_MEMORY-16,A
    JR NZ,e3d_store_has
    LD A,E3D_ERR_MACHINE
    SCF
    RET
e3d_store_has:
    LD A,D
    OR E
    JR Z,e3d_store_bad
    PUSH HL
    LD HL,0xFFFF-8
    OR A
    SBC HL,DE
    POP HL
    JR NC,e3d_store_len
e3d_store_bad:
    LD A,3                ; InvalidFrame, as the controller would say
    JP e3d_store_refused
e3d_store_len:
    LD (E3D_P_IMGP),HL
    LD (E3D_P_IMGLEN),DE
    ; the payload's head: page = STOREAT >> 14, offset = STOREAT & 0x3FFF
    LD HL,(E3D_STOREAT+1) ; L bits 8-15, H bits 16-23
    LD A,(E3D_STOREAT+3)  ; bits 24-31
    ADD HL,HL             ; A:H:L two to the left: A:H = bits 14-29
    RLA
    ADD HL,HL
    RLA
    LD (E3D_P_SMALLP+1),A
    LD A,H
    LD (E3D_P_SMALLP),A
    LD A,(E3D_STOREAT)
    LD (E3D_P_SMALLP+2),A
    LD A,(E3D_STOREAT+1)
    AND 0x3F
    LD (E3D_P_SMALLP+3),A
    LD HL,(E3D_P_IMGLEN)
    LD (E3D_P_SMALLP+4),HL
    LD HL,0
    LD (E3D_P_SMALLP+6),HL
    LD A,(E3D_P_CUR)
    PUSH AF
    XOR A
    LD (E3D_P_CUR),A      ; the root
    LD B,0                ; tries
e3d_store_try:
    PUSH BC
    LD A,21
    LD (E3D_P_CTLOP),A
    LD HL,(E3D_P_IMGLEN)
    LD DE,8
    ADD HL,DE
    LD (E3D_P_CTLLEN),HL
    CALL e3d_header
    CALL e3d_ctl_begin
    LD HL,E3D_P_SMALLP
    LD DE,8
    CALL e3d_ctl_stream
    LD HL,(E3D_P_IMGP)
    LD DE,(E3D_P_IMGLEN)
    CALL e3d_ctl_stream
    CALL e3d_ctl_finish
    POP BC
    CP 1                  ; Busy: a unit still draws
    JR NZ,e3d_store_done
    LD A,I                ; P/V = IFF2: wait for an interrupt only when one can come
    JP PO,e3d_store_again
    HALT
e3d_store_again:
    DJNZ e3d_store_try
    LD A,1
e3d_store_done:
    POP BC
    LD C,A
    LD A,B
    LD (E3D_P_CUR),A
    LD A,C
    OR A
    JR NZ,e3d_store_refused
    ; STOREAT += the count
    LD HL,(E3D_STOREAT)
    LD DE,(E3D_P_IMGLEN)
    ADD HL,DE
    LD (E3D_STOREAT),HL
    LD HL,(E3D_STOREAT+2)
    LD DE,0
    ADC HL,DE
    LD (E3D_STOREAT+2),HL
    OR A
    RET
e3d_store_refused:
    LD (E3D_FAILCODE),A
    LD A,21
    LD (E3D_FAILOP),A
    LD A,E3D_ERR_REFUSED
    SCF
    RET

; e3d_check_world: CF = 1 (A the reason, E3D_ERR_*) when (WORLDP, WORLDLEN)
; is neither a W3D v1 world the units can hold nor a W3D v2 level's main part
; (e3d_check_level). NEWLV = 1 or 2. For a world, sets PART (the bytes the
; units keep at 0x9000), TEXN and TEXP (the textures, 32 rows of 32 x TEXN
; bytes, for 0x2000).
e3d_check_world:
    LD HL,(E3D_WORLDP)
    LD A,(HL)
    CP 'W'
    JR NZ,e3d_cw_bad
    INC HL
    LD A,(HL)
    CP '3'
    JR NZ,e3d_cw_bad
    INC HL
    LD A,(HL)
    CP 'D'
    JR NZ,e3d_cw_bad
    INC HL
    LD A,(HL)
    LD (E3D_P_NEWLV),A
    CP 2
    JP Z,e3d_check_level
    IF E3D_THINGS
    JR e3d_cw_bad         ; the things build has levels only (no v1 job)
    ELSE
    CP 1
    JR NZ,e3d_cw_bad
    ENDIF
    ; its length (header word 12) = the length given
    LD HL,(E3D_WORLDP)
    LD DE,12
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E3D_WORLDLEN)
    OR A
    SBC HL,DE
    JR NZ,e3d_cw_bad
    ; its textures (header word 22): none, or 1..8 of them filling the rest
    LD HL,(E3D_WORLDP)
    LD BC,22
    ADD HL,BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD A,B
    OR C
    JR NZ,e3d_cw_textures
    LD (E3D_P_TEXN),A
    LD (E3D_P_PART),DE
    JR e3d_cw_part
e3d_cw_textures:
    LD (E3D_P_PART),BC
    LD HL,(E3D_WORLDP)
    ADD HL,BC
    LD A,(HL)
    INC HL
    LD (E3D_P_TEXP),HL
    OR A
    JR Z,e3d_cw_bad
    CP 9
    JR NC,e3d_cw_bad
    LD (E3D_P_TEXN),A
    ADD A,A
    ADD A,A
    LD H,A
    LD L,0                ; 1024 a texture
    INC HL
    ADD HL,BC
    OR A
    SBC HL,DE             ; the offset + 1 + 1024 n is the length
    JR NZ,e3d_cw_bad
e3d_cw_part:
    LD HL,E3D_WORLD_MAX
    LD DE,(E3D_P_PART)
    LD A,E3D_ERR_WORLD
    OR A
    SBC HL,DE
    RET                   ; CF when longer
e3d_cw_bad:
    LD A,E3D_ERR_WORLD
    SCF
    RET

; e3d_load: every unit reset, its clock, the job's image at 0 and the world at
; E3D_P_UNITWORLD (a level: job2's image, the level is in the store); the
; palette; the camera at the world's start.
e3d_load:
    LD A,(E3D_P_NEWLV)
    LD (E3D_KIND),A
    CP 2
    LD A,16               ; a level: sixteen units, a band of 15 rows each
    JR Z,e3d_load_count
    LD A,(E3D_P_WANTU)
e3d_load_count:
    LD (E3D_UNITS),A
    ; HW bit 3: the span engine draws a level's bands; bit 4: its units share
    ; the frame's geometry
    LD A,(E3D_HW)
    AND 0x87
    LD B,A
    LD A,(E3D_KIND)
    CP 2
    LD A,0
    JR NZ,e3d_load_spans
    LD A,(E3D_P_SHAREOK)
    LD C,A
    LD A,(E3D_P_SPANOK)
    OR C
    CP 24
    JR NZ,e3d_load_spans
    OR 32                 ; bit 5: even bands, with both
    LD C,A
    LD A,(E3D_P_CYCLEOK)
    OR C                  ; bit 6: measured by the units' cycle counters
e3d_load_spans:
    OR B
    LD (E3D_HW),A
    LD A,(E3D_UNITS)
    LD HL,E3D_P_MAXU
    CP (HL)
    JR C,e3d_load_max
    LD (HL),A
e3d_load_max:
    CALL e3d_band_geometry
    LD A,1
    LD (E3D_P_UNITSUP),A
    XOR A
    LD (E3D_P_FDONE),A
    LD (E3D_P_STARTED),A
    LD (E3D_P_XPEND),A
    CALL e3d_bands_uniform
    LD A,1
e3d_load_unit:
    LD (E3D_P_CUR),A
    LD A,1
    LD HL,0
    LD DE,0
    CALL e3d_ctl_send     ; QUERY (all-zero epochs are legal for it)
    LD B,1
    CALL e3d_check
    LD A,2
    LD HL,0
    LD DE,0
    CALL e3d_ctl_send     ; RESET
    LD B,2
    CALL e3d_check
    LD A,(E3D_UCLOCK)
    LD (E3D_P_SMALLP),A
    LD A,19
    LD HL,E3D_P_SMALLP
    LD DE,1
    CALL e3d_ctl_send     ; SET UNIT CLOCK
    LD B,19
    CALL e3d_check
    LD A,(E3D_KIND)
    CP 2
    JR Z,e3d_load_next
e3d_load_world:
    IF E3D_THINGS == 0
    LD HL,e3d_job_image
    LD (E3D_P_IMGP),HL
    LD HL,E3D_P_JOBLEN
    LD (E3D_P_IMGLEN),HL
    LD HL,0
    LD (E3D_P_IMGAT),HL
    CALL e3d_load_image
    LD HL,(E3D_WORLDP)
    LD (E3D_P_IMGP),HL
    LD HL,(E3D_P_PART)
    LD (E3D_P_IMGLEN),HL
    LD HL,E3D_P_UNITWORLD
    LD (E3D_P_IMGAT),HL
    CALL e3d_load_image
    LD A,(E3D_P_TEXN)
    OR A
    JR Z,e3d_load_next
    ; the textures, a row at a time: row r at 0x2000 + 256 r, 32 x TEXN bytes
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD (E3D_P_IMGLEN),HL
    LD HL,(E3D_P_TEXP)
    LD (E3D_P_IMGP),HL
    LD HL,E3D_P_UNITTEX
    LD (E3D_P_IMGAT),HL
    LD B,32
e3d_load_row:
    PUSH BC
    CALL e3d_load_image
    LD HL,(E3D_P_IMGP)
    LD DE,(E3D_P_IMGLEN)
    ADD HL,DE
    LD (E3D_P_IMGP),HL
    LD HL,(E3D_P_IMGAT)
    INC H
    LD (E3D_P_IMGAT),HL
    POP BC
    DJNZ e3d_load_row
    ENDIF
e3d_load_next:
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JP C,e3d_load_unit
    LD A,(E3D_KIND)
    CP 2
    CALL Z,e3d_load_job2_set
    CALL e3d_out_palette
    ; textures drawn when the world has them, the units run at 28 MHz or more
    ; (MainCpuSpeed 3, 4, 5) and the game did not ask for flat colours
    XOR A
    LD (E3D_TEXON),A
    LD A,(E3D_P_TEXN)
    OR A
    JR Z,e3d_load_camera
    LD A,(E3D_OPTS)
    AND E3D_OPT_FLAT
    JR NZ,e3d_load_camera
    LD A,(E3D_UCLOCK)
    CP 3
    JR C,e3d_load_camera
    CP 6
    JR NC,e3d_load_camera
    LD A,1
    LD (E3D_TEXON),A
e3d_load_camera:
    ; the camera at the start
    LD A,(E3D_KIND)
    CP 2
    JP Z,e3d_level_camera
    LD HL,(E3D_WORLDP)
    LD DE,16
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_CAMX),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_CAMZ),DE
    LD A,(HL)
    LD (E3D_CELL),A
    INC HL
    LD A,(HL)
    LD (E3D_YAW),A
    XOR A
    LD (E3D_PITCH),A
    JP e3d_eye_height

; e3d_load_image: op 4 REPLACE IMAGE for CUR: payload u16 IMGAT, u16 0, u32
; IMGLEN, then the IMGLEN bytes from IMGP.
e3d_load_image:
    LD HL,E3D_P_SMALLP
    LD DE,(E3D_P_IMGAT)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    XOR A
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD DE,(E3D_P_IMGLEN)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    LD A,4
    LD (E3D_P_CTLOP),A
    LD HL,(E3D_P_IMGLEN)
    LD DE,8
    ADD HL,DE
    LD (E3D_P_CTLLEN),HL
    CALL e3d_header
    CALL e3d_ctl_begin
    LD HL,E3D_P_SMALLP
    LD DE,8
    CALL e3d_ctl_stream
    LD HL,(E3D_P_IMGP)
    LD DE,(E3D_P_IMGLEN)
    CALL e3d_ctl_stream
    CALL e3d_ctl_finish
    LD B,4
    JP e3d_check

e3d_load_job2_set:
    LD A,(E3D_UNITS)
    LD B,A
    LD HL,0
e3d_lj_mask:
    SCF
    RL L
    RL H
    DJNZ e3d_lj_mask
    LD DE,0
    LD (E3D_P_SMALLP),DE
    LD (E3D_P_SMALLP+2),HL
    LD HL,E3D_P_JOB2LEN
    LD (E3D_P_SMALLP+4),HL
    LD (E3D_P_SMALLP+6),DE
    XOR A
    LD (E3D_P_CUR),A
    LD A,24
    LD (E3D_P_CTLOP),A
    LD DE,8
    ADD HL,DE
    LD (E3D_P_CTLLEN),HL
    CALL e3d_header
    CALL e3d_ctl_begin
    LD HL,E3D_P_SMALLP
    LD DE,8
    CALL e3d_ctl_stream
    LD HL,e3d_job2_image
    LD DE,E3D_P_JOB2LEN
    CALL e3d_ctl_stream
    CALL e3d_ctl_finish
    LD B,24
    CALL e3d_check
    LD HL,E3D_P_EPOCHS+4
    LD A,(E3D_UNITS)
    LD B,A
e3d_lj_ep:
    INC (HL)
    JR NZ,e3d_lj_epn
    INC HL
    INC (HL)
    JR NZ,e3d_lj_epd
    INC HL
    INC (HL)
    DEC HL
e3d_lj_epd:
    DEC HL
e3d_lj_epn:
    LD DE,12
    ADD HL,DE
    DJNZ e3d_lj_ep
    RET

; e3d_eye_height: CAMY = the floor of the eye's cell + the world's eye.
e3d_eye_height:
    LD A,(E3D_CELL)
    CALL e3d_cell_rec
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)             ; y0
    LD HL,(E3D_WORLDP)
    LD BC,14
    ADD HL,BC
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    ADD HL,DE
    LD (E3D_CAMY),HL
    RET

; e3d_leave: see e3d.inc.
e3d_leave:
    XOR A
    LD (E3D_P_XPEND),A
    DI
    LD A,(E3D_P_TOOK)
    OR A
    JR Z,e3d_leave_units
    LD A,7
    LD BC,0x79FD
    OUT (C),A             ; the row's sources off the INT line
e3d_leave_drain:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR NZ,e3d_leave_drain
    LD A,(E3D_P_OLDI)
    LD I,A
    IM 2
    XOR A
    LD (E3D_P_TOOK),A
e3d_leave_units:
    EI
    LD A,(E3D_P_UNITSUP)
    OR A
    JR Z,e3d_leave_card
    XOR A
    LD (E3D_P_UNITSUP),A
    LD A,1
e3d_leave_unit:
    LD (E3D_P_CUR),A
    LD A,2
    LD HL,0
    LD DE,0
    CALL e3d_ctl_send     ; RESET (no check: leaving whatever it answers)
    LD A,(E3D_P_CUR)
    LD HL,E3D_P_MAXU
    CP (HL)
    INC A
    JR C,e3d_leave_unit
e3d_leave_card:
    LD A,(E3D_P_TOOKOUT)
    OR A
    CALL NZ,e3d_out_give
    LD A,(E3D_STATE)
    CP 0xEE
    RET Z
    LD A,0xFF
    LD (E3D_STATE),A
    RET

; e3d_check: A the result of the request whose opcode is B; anything but 0
; (accepted) fails the call in progress (e3d_fail).
e3d_check:
    OR A
    RET Z
    LD (E3D_FAILCODE),A
    LD A,B
    LD (E3D_FAILOP),A
; e3d_fail: the machine given back, CF = 1 and A = E3D_ERR_REFUSED from the
; public call in progress (its stack at E3D_P_SP).
e3d_fail:
    LD A,0xEE
    LD (E3D_STATE),A
    CALL e3d_leave
    LD SP,(E3D_P_SP)
    LD A,E3D_ERR_REFUSED
    SCF
    RET

; e3d_band_geometry: ROWS, BANDLEN = 76800 / units, SEG1 the part in the
; band's first page (at most 16384), SEG2 the rest.
e3d_band_geometry:
    LD A,(E3D_UNITS)
    LD HL,19200
    LD B,60
    CP 4
    JR Z,e3d_bg_split
    LD HL,9600
    LD B,30
    CP 8
    JR Z,e3d_bg_split
    LD HL,4800
    LD B,15
e3d_bg_split:
    LD A,B
    LD (E3D_P_ROWS),A
    LD (E3D_P_BANDLEN),HL
    LD (E3D_P_SEG1),HL
    LD DE,0
    LD (E3D_P_SEG2),DE
    LD DE,0x4000
    OR A
    SBC HL,DE
    RET C
    RET Z
    LD (E3D_P_SEG2),HL
    LD (E3D_P_SEG1),DE
    RET

; e3d_band_page: HL = 509 + 4 x CUR, the page holding the unit's 0x4000 (a
; level: 511 + 4 x CUR, its 0xC000).
e3d_band_page:
    LD A,(E3D_P_CUR)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,509
    ADD HL,DE
    LD A,(E3D_KIND)
    CP 2
    RET NZ
    INC HL
    INC HL
    RET

; --- A frame ---

; e3d_frame: see e3d.inc.
e3d_frame:
    LD (E3D_P_SP),SP
    LD A,(E3D_STATE)
    CP 1
    JR Z,e3d_frame_go
    LD A,E3D_ERR_REFUSED
    SCF
    RET
e3d_frame_go:
    CALL e3d_view_eye     ; the eye the units draw from (E3D_VIEW)
    ; Shared geometry (HW bit 4, doc spec-sharing): a share round first, its
    ; caches gathered into the store, then the draw round reads them there.
    LD A,(E3D_HW)
    AND 16
    JR Z,e3d_frame_one
    IF E3D_THINGS
    LD A,16               ; phase 1a: corners only
    CALL e3d_round
    LD HL,e3d_gather_gc
    CALL e3d_gather_one
    LD A,1
    LD (E3D_P_NOWAIT),A
    LD A,48               ; phase 1b: faces and portals using shared GC
    CALL e3d_round
    XOR A
    LD (E3D_P_NOWAIT),A
    CALL e3d_gt_build     ; runs concurrently with phase 1b
    CALL e3d_round_wait
    CALL e3d_gt_store
    CALL e3d_gather_rest
    LD A,32
    JR e3d_frame_draw
    ELSE
    LD A,16
    CALL e3d_round
e3d_fg_gather:
    CALL e3d_gather
    LD A,32
    JR e3d_frame_draw
    ENDIF
e3d_frame_one:
    IF E3D_THINGS
    CALL e3d_give_things  ; the frame's things to the share page
    ENDIF
    XOR A
e3d_frame_draw:
    IF E3D_THINGS
    LD B,A
    LD A,(E3D_P_ASYNC)
    OR A
    CALL Z,e3d_xpend_flush
    LD A,(E3D_P_ASYNC)
    LD (E3D_P_NOWAIT),A   ; e3d_frame_begin's: the draw round mailed, not waited for
    LD A,B
    ENDIF
    CALL e3d_round
    IF E3D_THINGS
    XOR A
    LD (E3D_P_NOWAIT),A
    LD A,(E3D_P_ASYNC)
    OR A
    JR Z,e3d_frame_after
    CALL e3d_xpend_flush  ; Present the previous frame while the units draw this one
    OR A
    RET
    ENDIF
e3d_frame_after:
    ; even bands (HW bit 5): the next frame's from what this one cost
    LD A,(E3D_HW)
    AND 32
    CALL NZ,e3d_balance
    CALL e3d_out_frame
    LD A,1
    LD (E3D_P_FDONE),A
    LD HL,(E3D_FRAMES)
    INC HL
    LD (E3D_FRAMES),HL
    OR A
    RET

    IF E3D_THINGS
; e3d_frame_begin, e3d_frame_end: see e3d.inc.
e3d_frame_begin:
    LD A,1
    LD (E3D_P_ASYNC),A
    CALL e3d_frame
    PUSH AF
    XOR A
    LD (E3D_P_ASYNC),A
    POP AF
    RET
e3d_frame_end:
    LD (E3D_P_SP),SP
    LD A,(E3D_STATE)
    CP 1
    JR Z,e3d_fe_go
    LD A,E3D_ERR_REFUSED
    SCF
    RET
e3d_fe_go:
    CALL e3d_round_wait
    LD HL,(E3D_FRAMES)
    LD A,H
    OR L
    JP Z,e3d_frame_after
    LD A,(E3D_HW)
    AND 26
    CP 26
    JP NZ,e3d_frame_after
    CALL e3d_out_kick
    LD A,(E3D_HW)
    AND 32
    CALL NZ,e3d_balance
    OR A
    RET
    ENDIF

; e3d_round: every unit mailed this frame's job with E3D_P_ROUND = A (0 a
; frame's only round, 16 the share round, 32 the draw round with the shared
; caches) -- one MAIL SEND SET to them all, or one MAIL SEND each; the first
; round STARTs them -- and back when each has parked.
e3d_round:
    LD (E3D_P_ROUND),A
    XOR A
    LD (E3D_P_MWAIT),A
    LD A,(E3D_HW)
    AND 1
    JR Z,e3d_round_each
    CALL e3d_mail_set
    LD A,(E3D_P_STARTED)
    OR A
    JR NZ,e3d_round_mailed
    LD A,1
e3d_round_start:
    LD (E3D_P_CUR),A
    CALL e3d_start_unit
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JR C,e3d_round_start
    JR e3d_round_started
e3d_round_each:
    LD A,1
e3d_round_unit:
    LD (E3D_P_CUR),A
    CALL e3d_mail_job
    LD A,(E3D_P_STARTED)
    OR A
    CALL Z,e3d_start_unit
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JR C,e3d_round_unit
e3d_round_started:
    LD A,1
    LD (E3D_P_STARTED),A
e3d_round_mailed:
    IF E3D_THINGS
    LD A,(E3D_P_NOWAIT)
    OR A
    RET NZ                ; mailed; the game works while the units draw
    ENDIF
    ; Every unit's part done when it has parked.
e3d_round_wait:
    DI
    LD A,(E3D_P_UDONE)
    OR A
    JR NZ,e3d_rw_halted
    LD A,(E3D_UNITS)
    LD B,A
    LD A,(E3D_P_MWAIT)
    CP B
    JR NC,e3d_rw_done
    EI
    HALT
    JR e3d_round_wait
e3d_rw_done:
    EI
    RET
e3d_rw_halted:
    EI
e3d_round_halted:
    LD A,0xEE
    LD (E3D_FAILCODE),A
    LD A,0xBD
    LD (E3D_FAILOP),A
    JP e3d_fail

; e3d_gather: the share round's caches into the store's share pages, five
; STORE GATHERs (op 23) to the root: the units' corners, faces, portals and
; face setup constants, each table shared round-robin by ordinal mod 16.
e3d_gather:
    LD HL,e3d_gather_gc
    CALL e3d_gather_one
e3d_gather_rest:
    LD HL,e3d_gather_fc
    CALL e3d_gather_one
    LD HL,e3d_gather_pc
    CALL e3d_gather_one
    LD HL,e3d_gather_fsa
    CALL e3d_gather_one
    LD HL,e3d_gather_fsb
; e3d_gather_one: STORE GATHER with the 12-byte payload at HL; Busy (a unit not
; yet back from its burst) waited out, a HALT a try, up to 256 tries.
e3d_gather_one:
    LD (E3D_P_GATHERP),HL
    LD B,0
e3d_go_try:
    PUSH BC
    XOR A
    LD (E3D_P_CUR),A
    LD A,23
    LD HL,(E3D_P_GATHERP)
    LD DE,12
    CALL e3d_ctl_send
    POP BC
    CP 1                  ; Busy
    JR NZ,e3d_go_done
    LD A,I                ; P/V = IFF2: wait for an interrupt only when one can come
    JP PO,e3d_go_again
    HALT
e3d_go_again:
    DJNZ e3d_go_try
    LD A,1
e3d_go_done:
    LD B,23
    JP e3d_check
; the five payloads: unit mask (units 1-16), the table in each unit, its
; element's bytes, the elements, the store page, the place in it
e3d_gather_gc:
    DW 0xFFFF, E4J_GC, 12, 640, E3D_SHARE_PAGE, E4J_SHGC
e3d_gather_fc:
    DW 0xFFFF, E4J_FC, 6, E4J_NFC, E3D_SHARE_PAGE, E4J_SHFC
e3d_gather_pc:
    DW 0xFFFF, E4J_PC, 6, E4J_NPC, E3D_SHARE_PAGE, E4J_SHPC
e3d_gather_fsa:
    DW 0xFFFF, E4J_FSA, 24, E4J_NFC, E3D_SHARE_PAGE-1, 0
e3d_gather_fsb:
    DW 0xFFFF, E4J_FSB, E4J_FSBSZ, E4J_NFC, E3D_SHARE_PAGE-2, 0

; --- Even bands (step 11, doc spec-bands) ---

; e3d_bands_uniform: the bands' first rows 0, 15, ..., 240 for the next frame
; (its mails keep them as the ones it used).
e3d_bands_uniform:
    LD HL,E3D_P_BFIRST
    XOR A
    LD B,17
e3d_bu_next:
    LD (HL),A
    INC HL
    ADD A,15
    DJNZ e3d_bu_next
    RET

; e3d_balance: after a draw round with even bands: what each unit counted for
; its band (one STORE GATHER of the units' E4J_COSTS into the share page, one
; STORE READ of it), its cost, then the next frame's first rows.
e3d_balance:
    LD HL,e3d_gather_costs
    CALL e3d_gather_one
    LD HL,e3d_read_costs
    LD DE,E3D_P_SMALLP
    LD BC,8
    LDIR
    XOR A
    LD (E3D_P_CUR),A
    LD A,22
    LD HL,E3D_P_SMALLP
    LD DE,8
    CALL e3d_ctl_send
    LD B,22
    CALL e3d_check
; e3d_bl_costs: the costs from what the units sent (at E3D_P_RCV+40, 4 bytes
; each), then e3d_bands_next.
e3d_bl_costs:
    LD IX,E3D_P_RCV+40
    LD IY,E3D_P_COSTS
    LD B,16
    LD A,(E3D_HW)
    AND 64
    JR Z,e3d_bl_cost
    ; each band's cost as its unit measured it (HW bit 6): the T-states it ran
    ; (u32) >> 13, in 8192 T-states, 1-2000
e3d_bl_measured:
    LD L,(IX+1)
    LD H,(IX+2)
    LD A,(IX+3)
    LD C,5
e3d_bl_shift:
    SRL A
    RR H
    RR L
    DEC C
    JR NZ,e3d_bl_shift
    OR A
    JR NZ,e3d_bl_most     ; past 16 bits
    LD DE,2001
    PUSH HL
    SBC HL,DE
    POP HL
    JR C,e3d_bl_least
e3d_bl_most:
    LD HL,2000
e3d_bl_least:
    LD A,H
    OR L
    JR NZ,e3d_bl_put
    INC L
e3d_bl_put:
    LD (IY+0),L
    LD (IY+1),H
    LD DE,4
    ADD IX,DE
    INC IY
    INC IY
    DJNZ e3d_bl_measured
    JR e3d_bands_next
    ; each band's cost from what it counted, without the cycle counters:
    ; ((faces + bytes / 8) x 5) / 8 + 105, in 8192 T-states (fitted on every
    ; band of the look's views; at most about 1,600)
e3d_bl_cost:
    LD L,(IX+2)
    LD H,(IX+3)
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD E,(IX+0)
    LD D,(IX+1)
    ADD HL,DE
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD DE,105
    ADD HL,DE
    LD (IY+0),L
    LD (IY+1),H
    LD DE,4
    ADD IX,DE
    INC IY
    INC IY
    DJNZ e3d_bl_cost
; e3d_bands_next: from the first rows the last frame used (BUSED) and the costs
; its units counted (COSTS, 8192 T-states a unit, 1-2000), the next frame's
; (BFIRST): each boundary where the cumulative cost reaches k sixteenths of the
; whole, the cost taken as even along a band's rows; then three quarters of the
; way from the old boundary to it (rounded away from the old one), every band
; 2-48 rows. The tests' E3dBalance.Next is this.
e3d_bands_next:
    LD HL,0
    LD IX,E3D_P_COSTS
    LD B,16
e3d_bn_sum:
    LD E,(IX+0)
    LD D,(IX+1)
    ADD HL,DE
    INC IX
    INC IX
    DJNZ e3d_bn_sum
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD (E3D_P_BSTEP),HL
    LD (E3D_P_BTARGET),HL
    LD HL,0
    LD (E3D_P_BBEFORE),HL
    LD A,1
    LD (E3D_P_BK),A
    XOR A
e3d_bn_band:
    LD (E3D_P_BB),A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,E3D_P_COSTS
    ADD HL,DE
    LD C,(HL)
    INC HL
    LD B,(HL)             ; BC = the band's cost
e3d_bn_while:
    LD A,(E3D_P_BK)
    CP 16
    JR NC,e3d_bn_after
    LD HL,(E3D_P_BTARGET)
    LD DE,(E3D_P_BBEFORE)
    OR A
    SBC HL,DE             ; the target's place in this band's cost
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR Z,e3d_bn_in
    JR NC,e3d_bn_after    ; past this band
e3d_bn_in:
    PUSH BC
    LD A,(E3D_P_BB)
    LD E,A
    LD D,0
    LD IX,E3D_P_BUSED
    ADD IX,DE
    LD A,(IX+1)
    SUB (IX+0)            ; its rows
    CALL e3d_muldiv       ; HL = HL x rows / cost
    LD A,L
    ADD A,(IX+0)
    LD C,A
    LD A,(E3D_P_BK)
    LD E,A
    LD D,0
    LD HL,E3D_P_BNEXT
    ADD HL,DE
    LD (HL),C
    INC A
    LD (E3D_P_BK),A
    LD HL,(E3D_P_BTARGET)
    LD DE,(E3D_P_BSTEP)
    ADD HL,DE
    LD (E3D_P_BTARGET),HL
    POP BC
    JR e3d_bn_while
e3d_bn_after:
    LD HL,(E3D_P_BBEFORE)
    ADD HL,BC
    LD (E3D_P_BBEFORE),HL
    LD A,(E3D_P_BB)
    INC A
    CP 16
    JR C,e3d_bn_band
    ; the step and the limits
    LD IX,E3D_P_BUSED
    LD IY,E3D_P_BNEXT
    LD HL,E3D_P_BFIRST
    LD (HL),0
    LD DE,e3d_bn_lotab
    LD B,15
e3d_bn_limit:
    ; three quarters of the way, rounded away from the old boundary (a one-row
    ; move is made)
    LD A,(IY+1)
    SUB (IX+1)
    JR C,e3d_bn_down
    CALL e3d_bn_most
    ADD A,(IX+1)
    JR e3d_bn_half
e3d_bn_down:
    NEG
    CALL e3d_bn_most
    LD C,A
    LD A,(IX+1)
    SUB C
e3d_bn_half:
    LD C,A
    LD A,(HL)             ; the boundary before
    ADD A,2
    CP C
    JR C,e3d_bn_lo2
    LD C,A                ; at least 2 rows after it
e3d_bn_lo2:
    LD A,(DE)             ; the lowest it may be
    INC DE
    CP C
    JR C,e3d_bn_hi
    JR Z,e3d_bn_hi
    LD C,A                ; enough left for 48 rows each after
e3d_bn_hi:
    LD A,(HL)
    ADD A,48
    JR C,e3d_bn_hi2       ; past 255: no bound
    CP C
    JR NC,e3d_bn_hi2
    LD C,A                ; at most 48 rows after it
e3d_bn_hi2:
    LD A,(DE)             ; the highest
    INC DE
    CP C
    JR NC,e3d_bn_put
    LD C,A                ; enough left for 2 rows each after
e3d_bn_put:
    INC HL
    LD (HL),C
    INC IX
    INC IY
    DJNZ e3d_bn_limit
    INC HL
    LD (HL),240
    RET
; for boundary k = 1..15: the lowest it may be (240 - 48 (16 - k), at least 0)
; and the highest (240 - 2 (16 - k))
e3d_bn_lotab:
    DB 0, 210, 0, 212, 0, 214, 0, 216, 0, 218, 0, 220, 0, 222, 0, 224, 0, 226, 0, 228, 0, 230, 48, 232, 96, 234, 144, 236, 192, 238

; e3d_bn_most: A = (3 A + 3) / 4, A 0-240 (a boundary's move: three quarters,
; rounded up). Keeps BC, DE, HL.
e3d_bn_most:
    PUSH HL
    PUSH DE
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    INC HL
    INC HL
    INC HL
    SRL H
    RR L
    SRL H
    RR L
    LD A,L
    POP DE
    POP HL
    RET

; e3d_muldiv: HL = HL x A / BC (HL x A below 65536, BC 1-65535).
e3d_muldiv:
    EX DE,HL
    LD HL,0
    OR A
    JR Z,e3d_md_div
e3d_md_mul:
    ADD HL,DE
    DEC A
    JR NZ,e3d_md_mul
e3d_md_div:
    EX DE,HL              ; DE the dividend
    LD HL,0               ; the remainder
    LD A,16
e3d_md_bit:
    SLA E
    RL D
    ADC HL,HL
    SBC HL,BC
    JR NC,e3d_md_one
    ADD HL,BC
    JR e3d_md_next
e3d_md_one:
    INC E
e3d_md_next:
    DEC A
    JR NZ,e3d_md_bit
    EX DE,HL
    RET

e3d_gather_costs:
    DW 0xFFFF, E4J_COSTS, 4, 16, E3D_SHARE_PAGE, E4J_SHCOST
e3d_read_costs:
    DW E3D_SHARE_PAGE, E4J_SHCOST, 64, 0

; e3d_start_unit: op 7 START for CUR (its inbox already holds the first job).
e3d_start_unit:
    LD A,7
    LD HL,0
    LD DE,0
    CALL e3d_ctl_send
    LD B,7
    JP e3d_check

; e3d_build_mail: this frame's job in MAILP: [0] payload length 13 (15 in the
; draw round with the shared caches), [1..8] a nonzero id, [9] 0xE3 (a level:
; 0xE4), [10..15] the eye x, y, z, [16] the band's number (0 here: MAIL SEND
; SET writes each unit's), [17] rows, [18] flags (bit 0 clear, bit 1 textures,
; bit 2 the math port, bit 3 the span engine, bit 4 the share round, bit 5 the
; draw round with the shared caches), [19] yaw, [20] pitch, [21] the eye's
; cell, [22] a level's first store page (0), [23] the share page (that round).
e3d_build_mail:
    LD HL,E3D_P_MAILP
    LD DE,E3D_P_MAILP+1
    LD BC,72
    LD (HL),0
    LDIR
    LD A,13
    LD (E3D_P_MAILP),A
    LD A,(E3D_FRAMES)
    INC A
    LD (E3D_P_MAILP+1),A
    LD A,1
    LD (E3D_P_MAILP+3),A
    LD A,(E3D_KIND)
    CP 2
    LD A,0xE3
    JR NZ,e3d_bm_id
    LD A,0xE4             ; a level's job; [22] its first store page, 0
e3d_bm_id:
    LD (E3D_P_MAILP+9),A
    LD HL,E3D_VIEWX
    LD DE,E3D_P_MAILP+10
    LD BC,6
    LDIR
    LD A,(E3D_P_ROWS)
    LD (E3D_P_MAILP+17),A
    LD A,(E3D_OPTS)
    AND E3D_OPT_CLEAR
    LD B,A
    LD A,(E3D_TEXON)
    ADD A,A
    OR B
    LD B,A
    LD A,(E3D_HW)
    AND 12
    OR B
    LD B,A                ; bit 0 clear the band, bit 1 textures, bit 2 the math port, bit 3 the span engine
    LD A,(E3D_P_ROUND)
    BIT 4,A
    JR Z,e3d_bm_draw
    RES 0,B               ; the share round draws nothing
e3d_bm_draw:
    BIT 5,A
    JR Z,e3d_bm_flags
    PUSH AF
    LD A,E3D_SHARE_PAGE
    LD (E3D_P_MAILP+23),A ; [23] where the draw round finds the shared caches
    LD A,15
    LD (E3D_P_MAILP),A    ; the payload: [9..23]
    POP AF
e3d_bm_flags:
    OR B                  ; bit 4 the share round, bit 5 the draw round with the shared caches
    LD (E3D_P_MAILP+18),A
    ; even bands (HW bit 5): bit 6, the bands' first rows at [24..40], the
    ; payload [9..40]; the table kept as the one this frame is drawn with
    LD A,(E3D_HW)
    AND 32
    JR Z,e3d_bm_rest
    LD HL,E3D_P_MAILP+18
    SET 6,(HL)
    LD A,(E3D_HW)
    AND 64
    JR Z,e3d_bm_counted
    SET 7,(HL)            ; bit 7: the units measure their bands
e3d_bm_counted:
    LD HL,E3D_P_BFIRST
    LD DE,E3D_P_MAILP+24
    LD BC,17
    LDIR
    LD HL,E3D_P_BFIRST
    LD DE,E3D_P_BUSED
    LD BC,17
    LDIR
    LD A,32
    LD (E3D_P_MAILP),A
e3d_bm_rest:
    LD A,(E3D_YAW)
    LD (E3D_P_MAILP+19),A
    LD A,(E3D_PITCH)
    LD (E3D_P_MAILP+20),A
    LD A,(E3D_CELL)
    LD (E3D_P_MAILP+21),A
    RET

; e3d_mail_job: op 11 MAIL SEND to CUR, its band number at [16].
e3d_mail_job:
    CALL e3d_build_mail
    LD A,(E3D_P_CUR)
    LD (E3D_P_MAILP+2),A
    DEC A
    LD (E3D_P_MAILP+16),A
    LD A,11
    LD HL,E3D_P_MAILP
    LD DE,73
    CALL e3d_ctl_send
    LD B,11
    JP e3d_check

; e3d_mail_set: op 20 MAIL SEND SET from the root (CUR 0): units 1..UNITS get
; the frame, each with its ordinal at [16]; the payload names each one's
; execution epoch (its cell's second u32, zero-extended).
e3d_mail_set:
    CALL e3d_build_mail
    LD A,(E3D_UNITS)
    LD B,A
    LD HL,0
e3d_ms_mask:
    SCF
    RL L
    RL H
    DJNZ e3d_ms_mask
    LD (E3D_P_MSETP),HL   ; units 1..n
    LD A,16
    LD (E3D_P_MSETP+2),A  ; the ordinal goes to [16]
    XOR A
    LD (E3D_P_MSETP+3),A
    LD HL,E3D_P_MAILP
    LD DE,E3D_P_MSETP+4
    LD BC,73
    LDIR
    LD HL,E3D_P_EPOCHS+4  ; unit 1's execution epoch
    LD A,(E3D_UNITS)
    LD B,A
e3d_ms_epoch:
    PUSH BC
    LD BC,4
    LDIR
    XOR A
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD BC,8               ; the next cell's execution epoch
    ADD HL,BC
    POP BC
    DJNZ e3d_ms_epoch
    ; the length: 4 + 73 + 8 x units
    LD A,(E3D_UNITS)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,77
    ADD HL,DE
    EX DE,HL
    XOR A
    LD (E3D_P_CUR),A
    LD A,20
    LD HL,E3D_P_MSETP
    CALL e3d_ctl_send
    LD B,20
    JP e3d_check

; --- Controller requests ---

; e3d_epochs_of: HL = EPOCHS + 12 x (CUR - 1). Clobbers A, DE.
e3d_epochs_of:
    LD A,(E3D_P_CUR)
    DEC A
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    LD DE,E3D_P_EPOCHS
    ADD HL,DE
    RET

; e3d_header: FRAME <- version 1, CTLOP, 0, 0, CTLLEN as u32, the field 1, 7
; zero bytes, then the three epochs of CUR (u32 cells, zero-extended; the
; root's are 1, 1, 1).
e3d_header:
    LD HL,E3D_P_FRAME
    LD (HL),1
    INC HL
    LD A,(E3D_P_CTLOP)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD DE,(E3D_P_CTLLEN)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD (HL),1
    INC HL
    LD B,7
e3d_hd_zero:
    LD (HL),0
    INC HL
    DJNZ e3d_hd_zero
    LD A,(E3D_P_CUR)
    OR A
    JR NZ,e3d_hd_unit
    LD C,3
e3d_hd_root:
    LD (HL),1
    INC HL
    LD B,7
e3d_hd_root_zero:
    LD (HL),0
    INC HL
    DJNZ e3d_hd_root_zero
    DEC C
    JR NZ,e3d_hd_root
    RET
e3d_hd_unit:
    PUSH HL
    CALL e3d_epochs_of
    POP DE
    LD C,3
e3d_hd_epoch:
    LD B,4
e3d_hd_copy:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    DJNZ e3d_hd_copy
    LD B,4
    XOR A
e3d_hd_pad:
    LD (DE),A
    INC DE
    DJNZ e3d_hd_pad
    DEC C
    JR NZ,e3d_hd_epoch
    RET

; e3d_ctl_send: A the opcode, HL the payload, DE its length; to CUR. Sends the
; request, reads the receipt and takes its epochs. Returns A = the result (0
; accepted; 0xFF a unit faulted; the status port's last result when no
; receipt came).
e3d_ctl_send:
    LD (E3D_P_CTLOP),A
    LD (E3D_P_CTLPTR),HL
    LD (E3D_P_CTLLEN),DE
    CALL e3d_header
    CALL e3d_ctl_begin
    LD HL,(E3D_P_CTLPTR)
    LD DE,(E3D_P_CTLLEN)
    CALL e3d_ctl_stream
    JP e3d_ctl_finish

; e3d_ctl_begin: select CUR, begin a request, stream the 40-byte header.
e3d_ctl_begin:
    LD A,(E3D_P_CUR)
    LD BC,0x7BFD
    OUT (C),A
    XOR A
    LD BC,0x7AFD
    OUT (C),A
    LD A,1
    LD BC,0x79FD
    OUT (C),A
    LD HL,E3D_P_FRAME
    LD DE,40
; e3d_ctl_stream: DE bytes from HL to the request (78FD).
e3d_ctl_stream:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
    SRL D
    RR E
    JR NC,e3d_cs_2
    LD A,(HL)
    OUT (C),A
    INC HL
e3d_cs_2:
    SRL D
    RR E
    JR NC,e3d_cs_4
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
e3d_cs_4:
    SRL D
    RR E
    JR NC,e3d_cs_8
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
e3d_cs_8:
    LD A,D
    OR E
    RET Z
e3d_cs_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,e3d_cs_byte
    RET

; e3d_ctl_finish: submit, then read and release the receipt, keep its epochs.
e3d_ctl_finish:
    LD A,2
    LD BC,0x79FD
    OUT (C),A
    LD BC,0x77FD
    IN A,(C)
    BIT 3,A
    JR Z,e3d_cf_no_fault
    LD A,0xFF
    RET
e3d_cf_no_fault:
    BIT 1,A
    JR NZ,e3d_cf_receipt
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    RET
e3d_cf_receipt:
    LD HL,E3D_P_RCV
    LD DE,40
    LD BC,0x78FD
e3d_cf_head:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,e3d_cf_head
    LD A,(E3D_P_RCV+4)
    OR A
    JR Z,e3d_cf_release
    LD E,A
e3d_cf_payload:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,e3d_cf_payload
e3d_cf_release:
    LD A,5
    LD BC,0x79FD
    OUT (C),A
    LD A,(E3D_P_RCV+1)
    OR A
    RET NZ
    LD A,(E3D_P_CUR)
    OR A
    RET Z                 ; the root keeps no epochs (A = 0: accepted)
    ; Accepted: the unit's epochs after the operation become its cell.
    CALL e3d_epochs_of
    EX DE,HL
    LD HL,E3D_P_RCV+16
    LD BC,4
    LDIR
    LD HL,E3D_P_RCV+24
    LD BC,4
    LDIR
    LD HL,E3D_P_RCV+32
    LD BC,4
    LDIR
    XOR A
    RET

; --- The world, read on the main side ---

; e3d_cell_rec: HL = the record of cell A. Clobbers DE.
e3d_cell_rec:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    PUSH HL
    LD HL,(E3D_WORLDP)
    LD DE,8
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E3D_WORLDP)
    ADD HL,DE
    POP DE
    ADD HL,DE
    RET

; e3d_first_poly: CELLP = cell A's record, POLYP its first face, PCOUNT its
; faces.
e3d_first_poly:
    CALL e3d_cell_rec
    LD (E3D_P_CELLP),HL
    LD DE,12
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(HL)
    LD (E3D_P_PCOUNT),A
    LD HL,(E3D_WORLDP)
    ADD HL,DE
    LD (E3D_P_POLYP),HL
    RET

; e3d_next_poly: POLYP past its face; PCOUNT one less, Z when none is left.
e3d_next_poly:
    LD HL,(E3D_P_POLYP)
    LD A,(HL)
    PUSH AF
    LD DE,4
    ADD HL,DE
    LD E,(HL)
    INC HL
    ADD HL,DE
    POP AF
    BIT 7,A
    JR Z,e3d_np_solid
    LD DE,12
    ADD HL,DE
e3d_np_solid:
    LD (E3D_P_POLYP),HL
    LD HL,E3D_P_PCOUNT
    DEC (HL)
    RET

; e3d_portal_box: HL = the opening of the portal at POLYP (x0, x1, y0, y1, z0,
; z1). Clobbers DE.
e3d_portal_box:
    LD HL,(E3D_P_POLYP)
    LD DE,4
    ADD HL,DE
    LD E,(HL)
    INC HL
    ADD HL,DE
    RET

; e3d_cell_bounds: the box of the cell record at HL to BX0.., A in from every
; side (MX, MZ).
e3d_cell_bounds:
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3D_P_BX0),DE     ; +0 x0
    INC HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3D_P_BZ0),DE     ; +4 z0
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3D_P_BX1),DE     ; +6 x1
    INC HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3D_P_BZ1),DE     ; +10 z1
    LD L,A
    LD H,0
    LD (E3D_P_MX),HL
    LD (E3D_P_MZ),HL
    RET

; e3d_portal_bounds: the passage of the portal at POLYP (its plane's axis A,
; 0 x or 2 z) to BX0..: E3D_MARGIN either side of its plane, E3D_MARGIN
; inside its opening across.
e3d_portal_bounds:
    PUSH AF
    CALL e3d_portal_box
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_P_BX0),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_P_BX1),DE
    INC HL
    INC HL
    INC HL
    INC HL                ; past y0, y1
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_P_BZ0),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3D_P_BZ1),DE
    POP AF
    LD HL,E3D_MARGIN
    LD DE,-E3D_MARGIN
    OR A
    JR NZ,e3d_pb_z
    LD (E3D_P_MX),DE      ; a door in an x plane: along x either side, across z inside
    LD (E3D_P_MZ),HL
    RET
e3d_pb_z:
    LD (E3D_P_MX),HL
    LD (E3D_P_MZ),DE
    RET

; e3d_in_bounds: CF when BX0 + MX <= PX <= BX1 - MX and BZ0 + MZ <= PZ <=
; BZ1 - MZ (signed).
e3d_in_bounds:
    LD HL,(E3D_P_BX0)
    LD DE,(E3D_P_MX)
    ADD HL,DE
    PUSH HL
    LD HL,(E3D_P_BX1)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP DE
    LD HL,(E3D_P_PX)
    CALL e3d_between
    RET NC
    LD HL,(E3D_P_BZ0)
    LD DE,(E3D_P_MZ)
    ADD HL,DE
    PUSH HL
    LD HL,(E3D_P_BZ1)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP DE
    LD HL,(E3D_P_PZ)
    JP e3d_between

; e3d_between: CF = DE <= HL <= BC (signed). Clobbers A.
e3d_between:
    PUSH HL
    CALL e3d_cmp          ; CF = HL < DE
    POP HL
    CCF
    RET NC
    PUSH HL
    PUSH DE
    LD D,B
    LD E,C
    EX DE,HL              ; HL = BC, DE = the value
    CALL e3d_cmp          ; CF = BC < value
    POP DE
    POP HL
    CCF
    RET

; e3d_cmp: CF = HL < DE, signed. Clobbers A, HL.
e3d_cmp:
    LD A,H
    XOR D
    JP M,e3d_cmp_diff
    OR A
    SBC HL,DE
    RET
e3d_cmp_diff:
    LD A,H
    RLA
    RET

; --- Moving ---

; e3d_turn: see e3d.inc.
e3d_turn:
    LD HL,E3D_YAW
    ADD A,(HL)
    LD (HL),A
    RET

; e3d_look: see e3d.inc.
e3d_look:
    LD HL,E3D_PITCH
    ADD A,(HL)
    CP 33
    JR C,e3d_look_set     ; 0..32
    CP 0xE0
    JR NC,e3d_look_set    ; -32..-1
    BIT 7,(HL)            ; past an end: to that end
    LD A,32
    JR Z,e3d_look_set
    LD A,0xE0
e3d_look_set:
    LD (HL),A
    RET

; e3d_walk: see e3d.inc. Forward is (sin yaw, cos yaw) in (x, z).
e3d_walk:
    LD (E3D_P_DIST),A
    LD A,(E3D_YAW)
    CALL e3d_sin_times
    LD (E3D_P_DX),HL
    LD A,(E3D_YAW)
    ADD A,64
    CALL e3d_sin_times
    LD (E3D_P_DZ),HL
    JR e3d_move

; e3d_strafe: see e3d.inc. Right is (cos yaw, -sin yaw).
e3d_strafe:
    LD (E3D_P_DIST),A
    LD A,(E3D_YAW)
    ADD A,64
    CALL e3d_sin_times
    LD (E3D_P_DX),HL
    LD A,(E3D_YAW)
    ADD A,128
    CALL e3d_sin_times
    LD (E3D_P_DZ),HL
; e3d_move: x by DX, then z by DZ, each as far as the world lets it (a
; level: e3d_move2).
e3d_move:
    LD A,(E3D_KIND)
    CP 2
    JP Z,e3d_move2
    LD HL,(E3D_P_DX)
    LD C,0
    CALL e3d_move_axis
    LD HL,(E3D_P_DZ)
    LD C,2
; e3d_move_axis: axis C (0 x, 2 z) by HL, in steps of at most 16 (shorter
; than the margin, so no door's passage is stepped over).
e3d_move_axis:
    LD A,H
    OR L
    RET Z
    LD DE,16
    BIT 7,H
    JR Z,e3d_ma_pos
    LD DE,-16
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,e3d_try         ; -16 <= HL: the last step
    JR e3d_ma_part
e3d_ma_pos:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_try          ; HL < 16: the last step
    JR Z,e3d_try
e3d_ma_part:
    OR A
    SBC HL,DE             ; the rest after a step of DE
    PUSH HL
    PUSH BC
    EX DE,HL
    CALL e3d_try
    POP BC
    POP HL
    JR C,e3d_move_axis    ; it went: on with the rest
    RET                   ; a wall: the rest stops too

; e3d_try: the eye moved by HL on axis C (0 x, 2 z), when the world lets it.
; CF = it moved.
e3d_try:
    LD DE,(E3D_CAMX)
    LD (E3D_P_PX),DE
    LD DE,(E3D_CAMZ)
    LD (E3D_P_PZ),DE
    LD A,C
    OR A
    JR NZ,e3d_try_z
    LD DE,(E3D_P_PX)
    ADD HL,DE
    LD (E3D_P_PX),HL
    JR e3d_try_check
e3d_try_z:
    LD DE,(E3D_P_PZ)
    ADD HL,DE
    LD (E3D_P_PZ),HL
e3d_try_check:
    CALL e3d_allowed
    RET NC
    LD HL,(E3D_P_PX)
    LD (E3D_CAMX),HL
    LD HL,(E3D_P_PZ)
    LD (E3D_CAMZ),HL
    CALL e3d_recell
    SCF
    RET

; e3d_allowed: CF when the eye may stand at (PX, PZ): in its cell's box
; E3D_MARGIN in, or in the passage of one of its doors.
e3d_allowed:
    LD A,(E3D_CELL)
    CALL e3d_first_poly
    LD HL,(E3D_P_CELLP)
    LD A,E3D_MARGIN
    CALL e3d_cell_bounds
    CALL e3d_in_bounds
    RET C
    LD A,(E3D_P_PCOUNT)
    OR A
    RET Z
e3d_al_poly:
    LD HL,(E3D_P_POLYP)
    LD A,(HL)
    BIT 7,A
    JR Z,e3d_al_next
    AND 3
    CP 1
    JR Z,e3d_al_next      ; an opening in a floor or ceiling is not walked through
    CALL e3d_portal_bounds
    CALL e3d_in_bounds
    RET C
e3d_al_next:
    CALL e3d_next_poly
    JR NZ,e3d_al_poly
    OR A
    RET

; e3d_recell: the eye's cell after a move: when the eye has left its cell's
; box, the cell behind the door it went through; CAMY follows its floor.
e3d_recell:
    LD A,(E3D_CELL)
    CALL e3d_first_poly
    LD HL,(E3D_P_CELLP)
    XOR A
    CALL e3d_cell_bounds
    CALL e3d_in_bounds
    RET C
    LD A,(E3D_P_PCOUNT)
    OR A
    RET Z
e3d_rc_poly:
    LD HL,(E3D_P_POLYP)
    BIT 7,(HL)
    JR Z,e3d_rc_next
    INC HL
    LD A,(HL)             ; the cell behind it
    PUSH AF
    CALL e3d_cell_rec
    XOR A
    CALL e3d_cell_bounds
    CALL e3d_in_bounds
    POP BC
    JR NC,e3d_rc_next
    LD A,B
    LD (E3D_CELL),A
    JP e3d_eye_height
e3d_rc_next:
    CALL e3d_next_poly
    JR NZ,e3d_rc_poly
    RET

; e3d_sin_times: HL = sin(A) x DIST / 16384, toward zero (DIST signed).
e3d_sin_times:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E3D_SINE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; DE = sin, Q14
    LD A,(E3D_P_DIST)
    XOR D
    PUSH AF               ; the product's sign in bit 7
    BIT 7,D
    JR Z,e3d_st_sin
    EX DE,HL
    CALL e3d_neg_hl
    EX DE,HL
e3d_st_sin:
    LD A,(E3D_P_DIST)
    BIT 7,A
    JR Z,e3d_st_dist
    NEG
e3d_st_dist:
    LD C,A
    LD B,0
    CALL e3d_umul16       ; DE:HL = |dist| x |sin|
    LD A,H                ; >> 14: E x 4 + H >> 6
    RLCA
    RLCA
    AND 3
    LD L,A
    LD A,E
    ADD A,A
    ADD A,A
    OR L
    LD L,A
    LD H,0
    POP AF
    RLA
    RET NC
; e3d_neg_hl: HL = -HL. Clobbers A.
e3d_neg_hl:
    LD A,H
    CPL
    LD H,A
    LD A,L
    CPL
    LD L,A
    INC HL
    RET

; e3d_umul16: DE:HL = BC x DE, unsigned.
e3d_umul16:
    LD HL,0
    LD A,16
e3d_um_loop:
    ADD HL,HL
    RL E
    RL D
    JR NC,e3d_um_next
    ADD HL,BC
    JR NC,e3d_um_next
    INC DE
e3d_um_next:
    DEC A
    JR NZ,e3d_um_loop
    RET

; e3d_keys: see e3d.inc. EDIT is CAPS SHIFT + 1 on the matrix; Z and X step
; left and right.
e3d_keys:
    LD BC,0xFEFE          ; CAPS SHIFT Z X C V
    IN A,(C)
    LD D,A
    LD BC,0xF7FE          ; 1 2 3 4 5
    IN A,(C)
    OR D
    AND 1
    SCF
    RET Z                 ; EDIT: leave wanted
    LD BC,0xFBFE          ; Q W E R T
    IN A,(C)
    CPL
    AND 0x03
    LD D,A                ; bit 0 Q, bit 1 W
    LD BC,0xFDFE          ; A S D F G
    IN A,(C)
    CPL
    AND 0x03
    RLCA
    RLCA
    OR D
    LD D,A                ; bit 2 A, bit 3 S
    LD BC,0xDFFE          ; P O I U Y
    IN A,(C)
    CPL
    AND 0x03
    RLCA
    RLCA
    RLCA
    RLCA
    OR D
    LD D,A                ; bit 4 P, bit 5 O
    LD BC,0xFEFE          ; CAPS SHIFT Z X C V
    IN A,(C)
    CPL
    AND 0x06
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    OR D
    LD (E3D_P_KEYS),A     ; bit 6 Z, bit 7 X
    BIT 5,A
    LD A,-2
    CALL NZ,e3d_turn
    LD A,(E3D_P_KEYS)
    BIT 4,A
    LD A,2
    CALL NZ,e3d_turn
    LD A,(E3D_P_KEYS)
    BIT 1,A
    LD A,1
    CALL NZ,e3d_look
    LD A,(E3D_P_KEYS)
    BIT 3,A
    LD A,-1
    CALL NZ,e3d_look
    LD A,(E3D_P_KEYS)
    BIT 0,A
    LD A,8
    CALL NZ,e3d_walk
    LD A,(E3D_P_KEYS)
    BIT 2,A
    LD A,-8
    CALL NZ,e3d_walk
    LD A,(E3D_P_KEYS)
    BIT 6,A
    LD A,-8
    CALL NZ,e3d_strafe
    LD A,(E3D_P_KEYS)
    BIT 7,A
    LD A,8
    CALL NZ,e3d_strafe
    CALL e3d_mouse
    CALL e3d_fall         ; a level's gravity (a world: nothing)
    OR A
    RET

; e3d_mouse: see e3d.inc. The latch (0x539D after TAKE): buttons, dx, dy
; (s16, y grows towards the user), the wheel (s8).
e3d_mouse:
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_MOUSE-16)
    RET Z
    LD BC,0x519D
    LD A,1
    OUT (C),A             ; TAKE
    LD B,0x53             ; the latch
    IN A,(C)
    LD (E3D_MBUTTONS),A
    IN E,(C)
    IN D,(C)
    PUSH DE               ; dx
    IN E,(C)
    IN D,(C)              ; dy
    IN A,(C)
    LD HL,E3D_MWHEEL
    ADD A,(HL)
    LD (HL),A
    XOR A
    SUB E
    LD E,A
    SBC A,A
    SUB D
    LD D,A                ; -dy: away from the user looks up
    LD HL,E3D_P_MFY
    CALL e3d_mstep
    CALL e3d_look
    POP DE
    LD HL,E3D_P_MFX
    CALL e3d_mstep
    JP e3d_turn

; e3d_mstep: A = the steps DE counts make at E3D_MSENS sixteenths a count,
; the sixteenths left over kept at (HL) for the next frame; held to -32..32.
e3d_mstep:
    LD A,(E3D_MSENS)
    OR A
    RET Z
    CP 17
    JR C,e3d_ms_sens
    LD A,16
e3d_ms_sens:
    LD B,A
    LD A,D                ; DE held to -2048..2047, so 16 x DE fits
    ADD A,8
    CP 16
    JR C,e3d_ms_held
    CP 0x88
    LD DE,0x07FF
    JR C,e3d_ms_held
    LD DE,0xF800
e3d_ms_held:
    LD A,(HL)
    PUSH HL
    LD L,A
    LD H,0
e3d_ms_mul:
    ADD HL,DE
    DJNZ e3d_ms_mul
    POP DE
    LD A,L
    AND 15
    LD (DE),A
    LD B,4
e3d_ms_shift:
    SRA H
    RR L
    DJNZ e3d_ms_shift
    LD A,L
    INC H
    DEC H
    JR Z,e3d_ms_pos       ; 0..255
    BIT 7,H
    JR Z,e3d_ms_top       ; 256 and over
    INC H
    JR NZ,e3d_ms_low      ; below -256
    CP 0xE0
    RET NC                ; -32..-1
e3d_ms_low:
    LD A,0xE0
    RET
e3d_ms_pos:
    CP 33
    RET C
e3d_ms_top:
    LD A,32
    RET
