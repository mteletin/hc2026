; ===========================================================================
; e3d.world.asm -- 3D Engine World Mode main-CPU driver (16 units + X2 + World Card)
;
; Public calls:
;   e3dw_probe     CF=1 if full workstation + World Card (bit 27) absent.
;   e3dw_init      takes X2 Mode 0, uploads 256-color open-world palette,
;                  initializes World Card assets (Page 1 colormap, Page 2 sky),
;                  loads e3dw_job_image into all 16 compute units, sets 140 MHz
;                  unit clock, installs IM 2 handler for 0x7F9D.
;   e3dw_frame     commits pose/velocity to World Card (frame boundary DMA swap),
;                  mails camera to all 16 compute units via MAIL SEND SET,
;                  waits in HALT for all 16 parks, lends 16 span pages to X2,
;                  executes DrawSpans, calls E3DW_HUD (if non-zero), Presents.
;   e3dw_leave     restores X2 console mode, interrupts, IOBYTE, resets units.
;   e3dw_x2_submit submits an X2 command frame at HL (length D) synchronously.
; Provenance: house code (hc2000-emu), hc2000-open-world.
; ===========================================================================

E3DW_P_MWAIT    EQU E3DW_RAM+0x130
E3DW_P_UDONE    EQU E3DW_RAM+0x131
E3DW_P_PRES     EQU E3DW_RAM+0x132
E3DW_P_SHOWN    EQU E3DW_RAM+0x133
E3DW_P_FDONE    EQU E3DW_RAM+0x134
E3DW_P_STARTED  EQU E3DW_RAM+0x135
E3DW_P_TOOK     EQU E3DW_RAM+0x136
E3DW_P_TOOKOUT  EQU E3DW_RAM+0x137
E3DW_P_OLDI     EQU E3DW_RAM+0x138
E3DW_P_OLDMODE  EQU E3DW_RAM+0x139
E3DW_P_OLDATTR  EQU E3DW_RAM+0x13A
E3DW_P_OLDIOB   EQU E3DW_RAM+0x13B
E3DW_P_CUR      EQU E3DW_RAM+0x13C
E3DW_P_CTLOP    EQU E3DW_RAM+0x13D
E3DW_P_CTLLEN   EQU E3DW_RAM+0x13E ; u16
E3DW_P_SP       EQU E3DW_RAM+0x140 ; u16
E3DW_P_ID       EQU E3DW_RAM+0x148 ; 16-byte identity record
E3DW_P_SMALLP   EQU E3DW_RAM+0x158 ; 16-byte small payload
E3DW_P_XCMD     EQU E3DW_RAM+0x168 ; 32-byte X2 command buffer
E3DW_P_FRAME    EQU E3DW_RAM+0x188 ; 40-byte controller request header
E3DW_P_RCV      EQU E3DW_RAM+0x1B0 ; 120-byte controller receipt buffer
E3DW_P_EPOCHS   EQU E3DW_RAM+0x230 ; 16 * 12 = 192 bytes (resource, exec, map u32)
E3DW_P_MAILP    EQU E3DW_RAM+0x300 ; 73-byte mail frame
E3DW_P_MSETP    EQU E3DW_RAM+0x350 ; 205-byte MAIL SEND SET payload (4 + 73 + 128)
E3DW_P_PALBUF   EQU E3DW_RAM+0x420 ; 16-byte palette build scratch

; --- IM 2 Interrupt Handler (drains 0x7F9D) ---
e3dw_int:
    PUSH AF
    PUSH BC
    PUSH HL
e3dw_int_drain:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,e3dw_int_out
    CP 0xA0                   ; exact FrameShown (ignore 0xA1 X2CardFree)
    LD HL,E3DW_P_SHOWN
    JR Z,e3dw_int_set
    AND 0xE0
    LD HL,E3DW_P_MWAIT
    CP 0x40
    JR Z,e3dw_int_inc
    LD HL,E3DW_P_UDONE
    CP 0x20
    JR Z,e3dw_int_inc
    LD HL,E3DW_P_PRES
    CP 0x80
    JR NZ,e3dw_int_drain
e3dw_int_set:
    LD (HL),1
    JR e3dw_int_drain
e3dw_int_inc:
    INC (HL)
    JR e3dw_int_drain
e3dw_int_out:
    POP HL
    POP BC
    POP AF
    EI
    RETI

; --- e3dw_probe: CF=1 when full workstation + X2 spans + level store + World Card absent ---
e3dw_probe:
    LD C,115
    LD E,3
    CALL 5
    CP 0xFF
    JR NZ,e3dw_probe_no
    LD HL,E3DW_P_ID
    LD BC,ID_PORT_FIRST
    LD E,16
e3dw_pr_rd:
    IN A,(C)
    LD (HL),A
    INC HL
    LD A,B
    ADD A,ID_PORT_STRIDE >> 8
    LD B,A
    DEC E
    JR NZ,e3dw_pr_rd
    ; Verify signature "HC2K"
    LD HL,E3DW_P_ID
    LD A,(HL)
    CP 'H'
    JR NZ,e3dw_probe_no
    INC HL
    LD A,(HL)
    CP 'C'
    JR NZ,e3dw_probe_no
    INC HL
    LD A,(HL)
    CP '2'
    JR NZ,e3dw_probe_no
    INC HL
    LD A,(HL)
    CP 'K'
    JR NZ,e3dw_probe_no
    ; Check required capability bits: X2 (7), X5 (10), side-z80 (11), level-store (19),
    ; x2-spans (21), world-card (27 = byte 10 bit 3).
    LD A,(E3DW_P_ID+7)
    AND 0x80                  ; bit 7 (X2)
    JR Z,e3dw_probe_no
    LD A,(E3DW_P_ID+8)
    AND 0x0C                  ; bits 10, 11 (X5, side-z80)
    CP 0x0C
    JR NZ,e3dw_probe_no
    LD A,(E3DW_P_ID+9)
    AND 0x28                  ; bits 19 (unit-memory), 21 (x2-spans)
    CP 0x28
    JR NZ,e3dw_probe_no
    LD A,(E3DW_P_ID+10)
    AND 0x08                  ; bit 27 (world-card)
    JR Z,e3dw_probe_no
    ; Also verify World Card status port present bit (bit 7).
    LD BC,WLD_CTL
    IN A,(C)
    AND WLD_ST_PRESENT
    JR Z,e3dw_probe_no
    OR A
    RET
e3dw_probe_no:
    SCF
    RET

; --- e3dw_init: initialize X2 Mode 0, palette, World Card assets, 16 render units, IM 2 ---
e3dw_init:
    LD (E3DW_P_SP),SP
    XOR A
    LD (E3DW_STATE),A
    LD (E3DW_P_FDONE),A
    LD (E3DW_P_STARTED),A
    LD (E3DW_P_TOOK),A
    LD (E3DW_P_TOOKOUT),A
    LD HL,0
    LD (E3DW_FRAMES),HL
    ; Zero the 16 units' epoch cells (192 bytes) so op 1 QUERY sends all-zero epochs!
    LD HL,E3DW_P_EPOCHS
    LD B,192
e3dw_ze_lp:
    LD (HL),0
    INC HL
    DJNZ e3dw_ze_lp

    ; A side process (hc2000-side-processes) on a unit: the world takes all 16
    ; and resets them, which would end it, and its unit's parks would go to the
    ; process queue. So nothing is taken: E3DW_FAILOP 0xB5, E3DW_FAILCODE the
    ; unit (its QUERY receipt's byte 3, bit 0).
    LD A,1
e3dw_free_u:
    LD (E3DW_P_CUR),A
    LD A,1                    ; op 1 QUERY
    LD HL,E3DW_P_SMALLP
    LD DE,0
    CALL e3dw_ctl_send
    OR A
    JR NZ,e3dw_free_next
    LD A,(E3DW_P_RCV+3)
    RRCA
    JP C,e3dw_busy
e3dw_free_next:
    LD A,(E3DW_P_CUR)
    INC A
    CP 17
    JR C,e3dw_free_u

    ; Initialize World Card level-store assets (Page 1 colormap, Page 2 sky texture).
    LD BC,WLD_CTL
    LD A,WLD_CMD_ASSETS
    OUT (C),A
    LD BC,WLD_DATA
    IN A,(C)
    OR A
    JP Z,e3dw_fail

    ; Take X2 Mode 0 (320x240x256).
    LD C,115
    LD E,0xFF
    CALL 5
    LD (E3DW_P_OLDMODE),A
    LD BC,0x779D
    LD A,0xB3
    OUT (C),A
    LD D,9
e3dw_ra_lp:
    IN A,(C)
    DEC D
    JR NZ,e3dw_ra_lp
    LD (E3DW_P_OLDATTR),A
    LD A,(3)
    LD (E3DW_P_OLDIOB),A
    LD C,115
    LD E,0
    CALL 5
    OR A
    JP NZ,e3dw_fail
    LD A,1
    LD (E3DW_P_TOOKOUT),A

    ; Upload 256-color open-world palette (16 ramps x 16 shades).
    CALL e3dw_upload_palette

    ; Install IM 2 vector table for expansion row interrupt (0x7F9D).
    DI
    LD HL,E3DW_IMTABLE
    LD A,E3DW_IMJUMP & 0xFF
    LD BC,257
e3dw_imt_lp:
    LD (HL),A
    INC HL
    DEC BC
    LD A,B
    OR C
    LD A,E3DW_IMJUMP & 0xFF
    JR NZ,e3dw_imt_lp
    LD A,0xC3                 ; JP e3dw_int
    LD (E3DW_IMJUMP),A
    LD HL,e3dw_int
    LD (E3DW_IMJUMP+1),HL
    LD A,I
    LD (E3DW_P_OLDI),A
    LD A,E3DW_IMTABLE >> 8
    LD I,A
    IM 2
    ; Enable expansion row interrupt (verb 6 on 0x79FD) and drain stale sources.
    LD BC,0x79FD
    LD A,6
    OUT (C),A
e3dw_drain0:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR NZ,e3dw_drain0
    LD A,1
    LD (E3DW_P_TOOK),A
    EI

    ; Query, reset, set clock (140 MHz = 5), and load e3dw_job_image into units 1..16.
    LD A,1
e3dw_load_u:
    LD (E3DW_P_CUR),A
    ; op 1 QUERY -> records resource/exec/map epochs
    LD A,1
    LD HL,E3DW_P_SMALLP
    LD DE,0
    CALL e3dw_ctl_send
    OR A
    JP NZ,e3dw_fail_op
    ; op 2 RESET
    LD A,2
    LD HL,E3DW_P_SMALLP
    LD DE,0
    CALL e3dw_ctl_send
    OR A
    JP NZ,e3dw_fail_op
    ; op 19 SET UNIT CLOCK = 5 (140 MHz)
    LD A,5
    LD (E3DW_P_SMALLP),A
    LD A,19
    LD HL,E3DW_P_SMALLP
    LD DE,1
    CALL e3dw_ctl_send
    ; op 4 REPLACE IMAGE at offset 0x0000
    CALL e3dw_load_job_img
    LD A,(E3DW_P_CUR)
    INC A
    CP 17
    JR C,e3dw_load_u

    LD A,1
    LD (E3DW_STATE),A
    OR A
    RET

; --- e3dw_frame: commit World Card frame boundary, render 16 units -> X2 DrawSpans -> Present ---
e3dw_frame:
    LD (E3DW_P_SP),SP
    LD A,(E3DW_STATE)
    CP 1
    JR Z,e3dw_fr_go
    SCF
    RET
e3dw_fr_go:
    ; 1. Frame boundary: send SET_POSE (0x05) to World Card -> swaps newly DMA-staged chunks into Page 0!
    LD BC,WLD_CTL
    LD A,WLD_CMD_SET_POSE
    OUT (C),A
    LD BC,WLD_DATA
    LD HL,E3DW_CAMX8
    LD D,10
e3dw_pose_tx:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,e3dw_pose_tx
    ; Read 6-byte frame-boundary receipt: [resident, swapped, players, status, seqLo, seqHi]
    IN A,(C)
    LD (E3DW_RESIDENT),A
    IN A,(C)
    LD (E3DW_SWAPPED),A
    IN A,(C)
    LD (E3DW_PLAYERS),A
    IN A,(C)
    LD (E3DW_WSTATUS),A
    IN A,(C)
    IN A,(C)

    ; 2. Mail camera pose to all 16 compute units via MAIL SEND SET (op 20).
    XOR A
    LD (E3DW_P_MWAIT),A
    LD (E3DW_P_UDONE),A
    CALL e3dw_mail_set

    ; Start all 16 units on the very first frame.
    LD A,(E3DW_P_STARTED)
    OR A
    JR NZ,e3dw_wait_units
    LD A,1
e3dw_start_u:
    LD (E3DW_P_CUR),A
    LD A,7                    ; START
    LD HL,E3DW_P_SMALLP
    LD DE,0
    CALL e3dw_ctl_send
    OR A
    JP NZ,e3dw_fail_op
    LD A,(E3DW_P_CUR)
    INC A
    CP 17
    JR C,e3dw_start_u
    LD A,1
    LD (E3DW_P_STARTED),A

e3dw_wait_units:
    DI
    LD A,(E3DW_P_UDONE)
    OR A
    JP NZ,e3dw_unit_fault
    LD A,(E3DW_P_MWAIT)
    CP 16
    JR NC,e3dw_units_done
    EI
    HALT
    JR e3dw_wait_units
e3dw_units_done:
    EI

    ; 3. Wait for previous frame to be shown on screen before lending & DrawSpans.
    LD A,(E3DW_P_FDONE)
    OR A
    JR Z,e3dw_do_lend
e3dw_wait_shown:
    DI
    LD A,(E3DW_P_SHOWN)
    OR A
    JR NZ,e3dw_shown_ok
    EI
    HALT
    JR e3dw_wait_shown
e3dw_shown_ok:
    EI

e3dw_do_lend:
    XOR A
    LD (E3DW_P_PRES),A
    LD (E3DW_P_SHOWN),A
    ; Lend each unit's 0xC000 span page (511 + 4 * u) to X2 card (cardId = 3).
    LD A,1
e3dw_lend_u:
    LD (E3DW_P_CUR),A
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,511
    ADD HL,DE                 ; HL = 511 + 4 * u (515..575)
    LD A,3
    LD (E3DW_P_SMALLP),A
    XOR A
    LD (E3DW_P_SMALLP+1),A
    LD (E3DW_P_SMALLP+2),HL
    LD A,17                   ; LEND
    LD HL,E3DW_P_SMALLP
    LD DE,4
    CALL e3dw_ctl_send
    OR A
    JP NZ,e3dw_fail_op
    LD A,(E3DW_P_CUR)
    INC A
    CP 17
    JR C,e3dw_lend_u

    ; 4. Submit X2 DrawSpans (opcode 13: 16 units, stride 4, first page 515 = 0x0203).
    LD HL,e3dw_x_drawspans
    LD D,12
    CALL e3dw_x2_submit
    OR A
    JP NZ,e3dw_fail_x2

    ; 5. Optional HUD overlay callback before Present.
    LD HL,(E3DW_HUD)
    LD A,H
    OR L
    CALL NZ,e3dw_call_hl

    ; 6. Submit X2 Present (opcode 5) async.
    LD HL,e3dw_x_present
    LD D,8
    CALL e3dw_x2_submit_async
    OR A
    JP NZ,e3dw_fail_x2

    LD A,1
    LD (E3DW_P_FDONE),A
    LD HL,(E3DW_FRAMES)
    INC HL
    LD (E3DW_FRAMES),HL
    OR A
    RET

e3dw_call_hl:
    JP (HL)

e3dw_unit_fault:
    EI
    LD A,0xBD
    LD (E3DW_FAILOP),A
    JR e3dw_fail
e3dw_fail_op:
    LD (E3DW_FAILCODE),A
    LD A,(E3DW_P_CTLOP)
    LD (E3DW_FAILOP),A
    JR e3dw_fail
e3dw_fail_x2:
    LD (E3DW_FAILCODE),A
    LD A,13
    LD (E3DW_FAILOP),A
    JR e3dw_fail
e3dw_busy:
    LD A,(E3DW_P_CUR)
    LD (E3DW_FAILCODE),A
    LD A,0xB5                 ; a side process holds unit E3DW_FAILCODE
    LD (E3DW_FAILOP),A
e3dw_fail:
    CALL e3dw_leave
    LD SP,(E3DW_P_SP)
    SCF
    RET

; --- e3dw_leave: clean shutdown, restore IM 2, reset units, restore X2 console & IOBYTE ---
e3dw_leave:
    DI
    LD A,(E3DW_P_TOOK)
    OR A
    JR Z,e3dw_lv_units
    LD BC,0x79FD
    LD A,7                    ; disable row interrupt
    OUT (C),A
e3dw_lv_drain:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR NZ,e3dw_lv_drain
    LD A,(E3DW_P_OLDI)
    LD I,A
    IM 2
    XOR A
    LD (E3DW_P_TOOK),A
e3dw_lv_units:
    EI
    ; Reset all 16 compute units if started.
    LD A,(E3DW_STATE)
    OR A
    JR Z,e3dw_lv_out
    LD A,1
e3dw_lv_u:
    LD (E3DW_P_CUR),A
    LD A,2
    LD HL,E3DW_P_SMALLP
    LD DE,0
    CALL e3dw_ctl_send
    LD A,(E3DW_P_CUR)
    INC A
    CP 17
    JR C,e3dw_lv_u
e3dw_lv_out:
    LD A,(E3DW_P_TOOKOUT)
    OR A
    JR Z,e3dw_lv_done
e3dw_lv_waitx2:
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,e3dw_lv_x2idle
    HALT
    JR e3dw_lv_waitx2
e3dw_lv_x2idle:
    LD A,(E3DW_P_OLDATTR)
    LD (e3dw_x_attr+8),A
    LD HL,e3dw_x_attr
    LD D,9
    CALL e3dw_x2_submit
    LD C,115
    LD A,(E3DW_P_OLDMODE)
    LD E,A
    CALL 5
    LD A,(E3DW_P_OLDIOB)
    LD (3),A
    XOR A
    LD (E3DW_P_TOOKOUT),A
e3dw_lv_done:
    XOR A
    LD (E3DW_STATE),A
    RET

; --- e3dw_load_job_img: op 4 REPLACE IMAGE (u16 offset=0, u16 0, u32 len, then image bytes) ---
e3dw_load_job_img:
    LD A,4
    LD (E3DW_P_CTLOP),A
    LD HL,e3dw_job_end - e3dw_job_image + 8
    LD (E3DW_P_CTLLEN),HL
    CALL e3dw_ctl_header
    CALL e3dw_ctl_begin
    ; 8-byte REPLACE IMAGE header: u16 offset (0), u16 0, u32 length
    LD HL,E3DW_P_SMALLP
    XOR A
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD DE,e3dw_job_end - e3dw_job_image
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    LD HL,E3DW_P_SMALLP
    LD DE,8
    CALL e3dw_ctl_stream
    LD HL,e3dw_job_image
    LD DE,e3dw_job_end - e3dw_job_image
    CALL e3dw_ctl_stream
    CALL e3dw_ctl_finish
    OR A
    RET Z
    JP e3dw_fail_op

; --- e3dw_mail_set: op 20 MAIL SEND SET to units 1..16 (ordinal at [16]) ---
e3dw_mail_set:
    ; Build 73-byte mail frame at E3DW_P_MAILP.
    LD HL,E3DW_P_MAILP
    LD B,73
    XOR A
e3dw_mz:
    LD (HL),A
    INC HL
    DJNZ e3dw_mz
    LD A,17                   ; [0] payload length (bytes [9..25])
    LD (E3DW_P_MAILP+0),A
    LD A,(E3DW_FRAMES)
    INC A
    LD (E3DW_P_MAILP+1),A     ; [1..8] nonzero correlation id
    LD A,1
    LD (E3DW_P_MAILP+3),A
    LD A,WJ_ID
    LD (E3DW_P_MAILP+9),A     ; job ID 0xE7
    LD HL,E3DW_CAMX8
    LD DE,E3DW_P_MAILP+10
    LD BC,6                   ; camX8, camY8, camZ8
    LDIR
    ; [16] stamped by MAIL SEND SET with unit ordinal 0..15
    LD A,(E3DW_YAW)
    LD (E3DW_P_MAILP+17),A
    LD A,(E3DW_PITCH)
    LD (E3DW_P_MAILP+18),A
    LD A,(E3DW_FLAGS)
    LD (E3DW_P_MAILP+19),A
    LD HL,E3DW_TGT_X
    LD DE,E3DW_P_MAILP+20
    LD BC,6
    LDIR

    ; Build MAIL SEND SET payload: mask=0xFFFF, ordAt=16, 0, 73-byte mail, 16 * u64 execEpoch.
    LD HL,0xFFFF
    LD (E3DW_P_MSETP),HL
    LD A,16
    LD (E3DW_P_MSETP+2),A
    XOR A
    LD (E3DW_P_MSETP+3),A
    LD HL,E3DW_P_MAILP
    LD DE,E3DW_P_MSETP+4
    LD BC,73
    LDIR
    LD HL,E3DW_P_EPOCHS+4
    LD B,16
e3dw_ms_ep:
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
    LD BC,8
    ADD HL,BC
    POP BC
    DJNZ e3dw_ms_ep

    XOR A
    LD (E3DW_P_CUR),A         ; root controller
    LD A,20                   ; MAIL SEND SET
    LD HL,E3DW_P_MSETP
    LD DE,4 + 73 + 128        ; 205 bytes
    CALL e3dw_ctl_send
    OR A
    RET Z
    JP e3dw_fail_op

; --- Controller helper (0x77FD..0x7BFD) ---
e3dw_ctl_send:
    LD (E3DW_P_CTLOP),A
    LD (E3DW_P_CTLLEN),DE
    PUSH HL
    CALL e3dw_ctl_header
    CALL e3dw_ctl_begin
    POP HL
    LD DE,(E3DW_P_CTLLEN)
    CALL e3dw_ctl_stream
    JP e3dw_ctl_finish

e3dw_ctl_header:
    LD HL,E3DW_P_FRAME
    LD B,40
    XOR A
e3dw_ch_z:
    LD (HL),A
    INC HL
    DJNZ e3dw_ch_z
    LD A,1
    LD (E3DW_P_FRAME+0),A
    LD A,(E3DW_P_CTLOP)
    LD (E3DW_P_FRAME+1),A
    LD HL,(E3DW_P_CTLLEN)
    LD (E3DW_P_FRAME+4),HL
    LD A,1
    LD (E3DW_P_FRAME+8),A     ; nonzero tag
    LD A,(E3DW_P_CUR)
    OR A
    JR NZ,e3dw_ch_unit
    ; Root controller (CUR = 0) uses epochs 1, 1, 1!
    LD A,1
    LD (E3DW_P_FRAME+16),A
    LD (E3DW_P_FRAME+24),A
    LD (E3DW_P_FRAME+32),A
    RET
e3dw_ch_unit:
    CALL e3dw_epochs_ptr
    LD DE,E3DW_P_FRAME+16
    LD BC,4
    LDIR
    LD DE,E3DW_P_FRAME+24
    LD BC,4
    LDIR
    LD DE,E3DW_P_FRAME+32
    LD BC,4
    LDIR
    RET

e3dw_ctl_begin:
    LD A,(E3DW_P_CUR)
    LD BC,0x7BFD
    OUT (C),A
    LD BC,0x7AFD
    XOR A
    OUT (C),A
    LD BC,0x79FD
    LD A,1                    ; BEGIN
    OUT (C),A
    LD HL,E3DW_P_FRAME
    LD DE,40
    JP e3dw_ctl_stream

e3dw_ctl_stream:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
e3dw_cs_lp:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,e3dw_cs_lp
    RET

e3dw_ctl_finish:
    LD BC,0x79FD
    LD A,2                    ; SUBMIT
    OUT (C),A
    LD BC,0x77FD
    IN A,(C)
    BIT 3,A
    JR Z,e3dw_cf_nf
    LD A,0xFF
    RET
e3dw_cf_nf:
    BIT 1,A
    JR NZ,e3dw_cf_rcpt
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    RET
e3dw_cf_rcpt:
    ; Read 40-byte receipt header.
    LD HL,E3DW_P_RCV
    LD D,40
    LD BC,0x78FD
e3dw_cf_rd:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,e3dw_cf_rd
    ; Drain any receipt payload.
    LD HL,(E3DW_P_RCV+4)
e3dw_cf_drain:
    LD A,H
    OR L
    JR Z,e3dw_cf_rel
    IN A,(C)
    DEC HL
    JR e3dw_cf_drain
e3dw_cf_rel:
    LD BC,0x79FD
    LD A,5                    ; RELEASE receipt
    OUT (C),A
    ; Result byte is at E3DW_P_RCV+1 (0 = Accepted)!
    LD A,(E3DW_P_RCV+1)
    OR A
    RET NZ
    LD A,(E3DW_P_CUR)
    OR A
    RET Z
    CALL e3dw_epochs_ptr
    EX DE,HL
    LD HL,E3DW_P_RCV+16
    LD BC,4
    LDIR
    LD HL,E3DW_P_RCV+24
    LD BC,4
    LDIR
    LD HL,E3DW_P_RCV+32
    LD BC,4
    LDIR
    XOR A
    RET

; e3dw_epochs_ptr: HL = E3DW_P_EPOCHS + 12 * (CUR - 1).
e3dw_epochs_ptr:
    LD A,(E3DW_P_CUR)
    DEC A
    LD L,A
    LD H,0
    ADD HL,HL                 ; *2
    ADD HL,HL                 ; *4
    LD D,H
    LD E,L
    ADD HL,HL                 ; *8
    ADD HL,DE                 ; *12
    LD DE,E3DW_P_EPOCHS
    ADD HL,DE
    RET

; --- X2 Command Submission (0x759D / 0x769D, matching e3d.x2.asm) ---
e3dw_x2_submit_async:
    PUSH HL
    PUSH DE
    CALL e3dw_x2_wait_idle
    POP DE
    POP HL
    LD BC,0x759D
    LD A,1                    ; open frame
    OUT (C),A
    LD BC,0x769D
e3dw_x2_tx:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,e3dw_x2_tx
    LD BC,0x759D
    LD A,2                    ; submit
    OUT (C),A
    LD BC,0x769D
    IN A,(C)                  ; X2PortResult (0 = Accepted)
    RET

e3dw_x2_submit:
    CALL e3dw_x2_submit_async
    OR A
    RET NZ
    CALL e3dw_x2_wait_idle
    XOR A
    RET

e3dw_x2_wait_idle:
    LD BC,0x759D
e3dw_x2_wi:
    IN A,(C)
    AND 1
    RET Z
    JR e3dw_x2_wi

; --- Upload 256-color open-world palette (16 ramps x 16 shades blending into horizon fog) ---
e3dw_upload_palette:
    ; Ramp 0 (UI / Bedrock / Neutrals): 16 explicit RGB entries.
    LD HL,e3dw_pal_ramp0
    LD C,0
    LD B,16
e3dw_up_r0:
    PUSH BC
    LD A,C
    CALL e3dw_set_pal_hl
    POP BC
    INC C
    DJNZ e3dw_up_r0

    ; Ramps 1..12 (Grass, Dirt, Stone, Sand, Water, Snow, Wood, Leaves, Brick, Cobble, Ore, Planks):
    ; Each ramp smoothly blends from its bright sunlit RGB -> darker mid -> atmospheric fog (168,198,224)!
    LD HL,e3dw_ramp_bases
    LD E,1                    ; ramp index 1..12
e3dw_up_ramp:
    LD A,(HL)
    LD (E3DW_P_PALBUF+0),A    ; base R
    INC HL
    LD A,(HL)
    LD (E3DW_P_PALBUF+1),A    ; base G
    INC HL
    LD A,(HL)
    LD (E3DW_P_PALBUF+2),A    ; base B
    INC HL
    PUSH HL
    LD D,0                    ; shade 0..15
e3dw_up_shade:
    PUSH DE
    ; Color index = (E << 4) | D
    LD A,E
    RLCA
    RLCA
    RLCA
    RLCA
    OR D
    LD (E3DW_P_PALBUF+4),A
    ; Compute shaded/fogged R, G, B for shade D (0..15).
    ; Shades 0..7 darken slightly for slope/wall shading; shades 8..15 blend toward horizon fog (168,198,224)!
    LD A,(E3DW_P_PALBUF+0)
    LD B,168
    CALL e3dw_blend_chan
    LD (E3DW_P_PALBUF+5),A
    LD A,(E3DW_P_PALBUF+1)
    LD B,198
    CALL e3dw_blend_chan
    LD (E3DW_P_PALBUF+6),A
    LD A,(E3DW_P_PALBUF+2)
    LD B,224
    CALL e3dw_blend_chan
    LD (E3DW_P_PALBUF+7),A
    LD HL,E3DW_P_PALBUF+4
    CALL e3dw_send_pal4
    POP DE
    INC D
    LD A,D
    CP 16
    JR C,e3dw_up_shade
    POP HL
    INC E
    LD A,E
    CP 13
    JR C,e3dw_up_ramp

    ; Ramps 13..15 (Sky/Fog, Player Avatars, Special): 48 explicit RGB entries.
    LD HL,e3dw_pal_hi
    LD C,0xD0
    LD B,48
e3dw_up_hi:
    PUSH BC
    LD A,C
    CALL e3dw_set_pal_hl
    POP BC
    INC C
    DJNZ e3dw_up_hi
    RET

; e3dw_blend_chan: A = base channel (0..255), B = fog channel (0..255), D = shade (0..15).
; Preserves D, E. Returns blended channel in A.
; Shades 0..7: base * (16 - D) / 16 (crisp top/side/cave lighting).
; Shades 8..15: linear blend from (base * 10 / 16) toward fog B with weight t = D - 7 (1..8) / 8.
e3dw_blend_chan:
    PUSH DE
    PUSH BC
    LD C,A                    ; C = base, B = fog
    LD A,D
    CP 8
    JR NC,e3dw_bc_fog
    ; Darken: base * (16 - D) >> 4
    LD A,16
    SUB D                     ; A = 16 - D (9..16)
    LD D,0
    LD E,C                    ; DE = base
    LD HL,0
e3dw_bc_m1:
    ADD HL,DE
    DEC A
    JR NZ,e3dw_bc_m1
    ; HL >> 4 -> A
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD A,H
    POP BC
    POP DE
    RET
e3dw_bc_fog:
    ; Mid = (base * 10) >> 4
    LD A,10
    LD E,C
    LD D,0
    LD HL,0
e3dw_bc_m2:
    ADD HL,DE
    DEC A
    JR NZ,e3dw_bc_m2
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD C,H                    ; C = mid (0.625 * base)
    ; Pop original D (shade 8..15) into A without losing stack balance!
    POP HL                    ; H = fog (was B), L = orig C
    POP DE                    ; D = shade (8..15)
    PUSH DE
    PUSH HL
    LD A,D
    SUB 7                     ; A = t (1..8)
    LD B,A                    ; B = t
    ; Result = (C * (8 - t) + H * t) >> 3
    LD A,8
    SUB B                     ; A = 8 - t (0..7)
    LD D,0
    LD E,C                    ; DE = mid
    LD L,0
    LD H,0
    OR A
    JR Z,e3dw_bc_f2
e3dw_bc_f1:
    ADD HL,DE
    DEC A
    JR NZ,e3dw_bc_f1
e3dw_bc_f2:
    POP DE                    ; D = fog (was B in pushed BC)
    PUSH DE
    LD E,D
    LD D,0                    ; DE = fog
    LD A,B                    ; A = t (1..8)
e3dw_bc_f3:
    ADD HL,DE
    DEC A
    JR NZ,e3dw_bc_f3
    ; HL >> 3 -> A
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD A,L
    POP BC
    POP DE
    RET
e3dw_set_pal_hl:
    LD (E3DW_P_PALBUF+4),A
    LD DE,E3DW_P_PALBUF+5
    LD BC,3
    LDIR
    PUSH HL
    LD HL,E3DW_P_PALBUF+4
    CALL e3dw_send_pal4
    POP HL
    RET

e3dw_send_pal4:
    PUSH HL
    LD HL,e3dw_x_palhead
    LD DE,E3DW_P_XCMD
    LD BC,8
    LDIR
    POP HL
    LD BC,4
    LDIR
    LD HL,E3DW_P_XCMD
    LD D,12
    JP e3dw_x2_submit

; --- Constant X2 command frames ---
e3dw_x_palhead:
    DB 1,4,4,0, 0,0,0,0       ; SetPalette (op 4, payload 4)
e3dw_x_drawspans:
    DB 1,13,4,0, 0,0,0,0, 16,4, 0x03,0x02 ; DrawSpans: 16 units, stride 4, page 515
e3dw_x_present:
    DB 1,5,0,0, 0,0,0,0       ; Present (op 5)
e3dw_x_attr:
    DB 1,33,1,0, 0,0,0,0, 0   ; SetConsoleAttr (op 33)

; --- Open-world palette definitions ---
e3dw_pal_ramp0:
    DB   0,  0,  0            ; 00 black
    DB  34, 34, 40            ; 01 dark bedrock / HUD bg
    DB  62, 64, 72            ; 02 bedrock top / HUD border
    DB 128,132,140            ; 03 mid grey
    DB 244,244,248            ; 04 crisp white (text / avatar head)
    DB 252,224, 64            ; 05 bright gold (crosshair highlight / selection)
    DB 232, 64, 64            ; 06 bright red
    DB  64,220, 96            ; 07 bright green
    DB  72,160,248            ; 08 bright sky blue
    DB 244,152, 48            ; 09 warm orange
    DB 184, 96,232            ; 0A violet
    DB  56,216,220            ; 0B cyan
    DB  24, 28, 36            ; 0C deep HUD bar
    DB  44, 52, 68            ; 0D HUD slot fill
    DB 188,196,208            ; 0E light HUD text
    DB 255,255,255            ; 0F pure white

e3dw_ramp_bases:
    DB  74,176, 62            ; 1 Grass (lush sunlit green)
    DB 142, 98, 60            ; 2 Dirt (rich earth brown)
    DB 146,150,158            ; 3 Stone (crisp mountain granite)
    DB 226,204,142            ; 4 Sand (warm golden beach)
    DB  44,136,212            ; 5 Water (clear turquoise azure)
    DB 236,244,252            ; 6 Snow (bright alpine white)
    DB 146,104, 64            ; 7 Wood (warm cedar trunk)
    DB  48,136, 56            ; 8 Leaves (deep forest canopy)
    DB 188, 86, 64            ; 9 Brick (terracotta)
    DB 116,122,134            ; 10 Cobble (cool dark stone)
    DB 224,180, 62            ; 11 Ore (gleaming gold vein)
    DB 208,162,102            ; 12 Planks / Torch warm pine

e3dw_pal_hi:
    ; Ramp 13 (0xD0..0xDF): Sky zenith -> pale horizon fog (0xDC) -> bright clouds (0xDF)
    DB  52,118,214            ; D0 zenith azure
    DB  62,128,218            ; D1
    DB  72,138,220            ; D2
    DB  84,148,222            ; D3
    DB  96,158,224            ; D4
    DB 108,166,226            ; D5
    DB 120,174,226            ; D6
    DB 132,182,226            ; D7
    DB 142,188,226            ; D8
    DB 152,192,226            ; D9
    DB 160,195,225            ; DA
    DB 164,197,224            ; DB
    DB 168,198,224            ; DC HORIZON FOG (matches ramp blend target!)
    DB 204,218,232            ; DD wispy cloud mist
    DB 232,238,246            ; DE soft cloud edge
    DB 250,252,255            ; DF bright cloud top
    ; Ramp 14 (0xE0..0xEF): 8 Player Avatar colors (lit torso + darker legs each)
    DB 230, 58, 58            ; E0 P0 crimson torso
    DB 156, 36, 36            ; E1 P0 legs
    DB  56,120,236            ; E2 P1 cobalt torso
    DB  34, 78,168            ; E3 P1 legs
    DB 242,196, 48            ; E4 P2 gold torso
    DB 170,132, 28            ; E5 P2 legs
    DB  52,204, 96            ; E6 P3 emerald torso
    DB  32,136, 62            ; E7 P3 legs
    DB 184, 82,236            ; E8 P4 violet torso
    DB 122, 48,164            ; E9 P4 legs
    DB 244,132, 48            ; EA P5 orange torso
    DB 170, 86, 28            ; EB P5 legs
    DB  48,208,212            ; EC P6 cyan torso
    DB  28,140,144            ; ED P6 legs
    DB 232, 76,184            ; EE P7 magenta torso
    DB 156, 44,122            ; EF P7 legs
    ; Ramp 15 (0xF0..0xFF): Glass / Ice & Torch Glow
    DB 168,236,248            ; F0 glass bright
    DB 132,210,232            ; F1 glass side
    DB 104,186,216            ; F2 glass dark
    DB 255,232,112            ; F3 torch bright
    DB 244,196, 72            ; F4 torch mid
    DB 224,156, 48            ; F5 torch warm
    DB 180,224,244            ; F6
    DB 168,198,224            ; F7 fog
    DB 168,198,224            ; F8
    DB 168,198,224            ; F9
    DB 168,198,224            ; FA
    DB 168,198,224            ; FB
    DB 168,198,224            ; FC
    DB 168,198,224            ; FD
    DB 168,198,224            ; FE
    DB 255,255,255            ; FF
