; ===========================================================================
; e3d.x2.asm -- the 3D engine's output stage on the X2 card, version 1
;
; What it is:  how the bands the compute units drew reach the screen: the
;              card in MODE 0 (320x240, 256 colours), the world's palette,
;              and every frame each unit's band page lent to the card (LEND),
;              pulled up by DMA (one BeginUpload, an UploadSegment per page,
;              each acknowledged) and Presented. It waits for the frame
;              before to be on the screen first: the frame-shown source when
;              the machine has it, else the frame-presented source and the
;              card's busy bit. On the way out the console's colours, MODE
;              and IOBYTE come back as they were (MODE 4, the X2's ULA mode,
;              included).
; Builds:      nothing on its own; E3D_CODE (e3d.inc) includes it. Another
;              output (another card, another format) replaces this file and
;              keeps its five entries.
; Runs on:     the full workstation's X2 card with BDOS 115 (MODE, E = 0xFF
;              reads it).
; Interface:   for the core: e3d_out_take (CF = 1 refused), e3d_out_palette,
;              e3d_out_frame (fails through e3d_fail), e3d_out_give. Uses
;              the core's e3d_ctl_send, e3d_band_page, e3d_check, e3d_fail
;              and the interrupt flags.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine; ROOM.COM's (step 1)
;              and x2.service.asm's protocol.
; ===========================================================================

E3D_P_OLDMODE   EQU E3D_RAM+0x190  ; the console as it was: MODE, colours, IOBYTE
E3D_P_OLDATTR   EQU E3D_RAM+0x191
E3D_P_OLDIOB    EQU E3D_RAM+0x192

; e3d_out_take: CF = 1 when BDOS 115 will not set MODE 0. Keeps the console's
; MODE (0..4), its attribute and the IOBYTE.
e3d_out_take:
    IF E3D_THINGS
    CALL e3d_page_close
    ENDIF
    LD C,115
    LD E,0xFF
    CALL 5
    LD (E3D_P_OLDMODE),A
    CALL e3d_read_attr
    LD (E3D_P_OLDATTR),A
    LD A,(3)
    LD (E3D_P_OLDIOB),A
    LD C,115
    LD E,0
    CALL 5
    OR A
    SCF
    RET NZ
    LD A,1
    LD (E3D_P_TOOKOUT),A
    OR A
    RET

; e3d_out_give: the card's last command finished, then the console's colours,
; its MODE (MODE 4 last: it gives the screen back to the ULA) and the IOBYTE.
e3d_out_give:
    IF E3D_THINGS
    CALL e3d_page_close
    ENDIF
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,e3d_og_idle
    HALT                  ; the 50 Hz frame wakes it
    JR e3d_out_give
e3d_og_idle:
    LD A,(E3D_P_OLDATTR)
    LD (e3d_attr_frame+8),A
    LD HL,e3d_attr_frame
    LD D,9
    CALL e3d_x2_submit
    LD C,115
    LD A,(E3D_P_OLDMODE)
    LD E,A
    CALL 5
    LD A,(E3D_P_OLDIOB)
    LD (3),A
    XOR A
    LD (E3D_P_TOOKOUT),A
    RET

; e3d_read_attr: A = the X2 console's attribute, the ninth byte of the card's
; 0xB3 receipt on its selector port.
e3d_read_attr:
    LD BC,0x779D
    LD A,0xB3
    OUT (C),A
    LD D,9
e3d_ra_byte:
    IN A,(C)
    DEC D
    JR NZ,e3d_ra_byte
    RET

; e3d_out_palette: index 0 black, then the world's palette (a level: its 256
; colours, main part word 26).
e3d_out_palette:
    LD A,(E3D_KIND)
    CP 2
    JR Z,e3d_out_palette2
    LD HL,e3d_black
    CALL e3d_set_colour
    LD HL,(E3D_WORLDP)
    LD DE,10
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E3D_WORLDP)
    ADD HL,DE
    LD B,(HL)             ; the count
    INC HL
    LD A,B
    OR A
    RET Z
e3d_op_colour:
    PUSH BC
    CALL e3d_set_colour
    POP BC
    DJNZ e3d_op_colour
    RET
e3d_black:
    DB 0,0,0,0

e3d_out_palette2:
    LD IX,(E3D_WORLDP)
    LD L,(IX+26)
    LD H,(IX+27)
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD B,0                ; 256 colours
    LD C,0
e3d_op2_colour:
    PUSH BC
    LD A,C
    LD (E3D_P_LCOL),A
    LD DE,E3D_P_LCOL+1
    LD BC,3
    LDIR
    PUSH HL
    LD HL,E3D_P_LCOL
    CALL e3d_set_colour
    POP HL
    POP BC
    INC C
    DJNZ e3d_op2_colour
    RET

; e3d_set_colour: SetPalette with the index, red, green, blue at HL; HL past
; them.
e3d_set_colour:
    PUSH HL
    LD HL,e3d_pal_head
    LD DE,E3D_P_XCMD
    LD BC,8
    LDIR
    POP HL
    LD BC,4
    LDIR
    PUSH HL
    LD HL,E3D_P_XCMD
    LD D,12
    CALL e3d_submit_checked
    POP HL
    RET
e3d_pal_head:
    DB 1,4,4,0, 0,0,0,0   ; SetPalette, payload 4

; e3d_out_frame: the bands to the screen.
e3d_out_frame:
    ; The frame before must be on the screen before the card takes this one.
    LD A,(E3D_P_FDONE)
    OR A
    JR Z,e3d_of_lend
    LD A,(E3D_HW)
    AND 2
    JR Z,e3d_of_presented
e3d_of_shown:
    DI
    LD A,(E3D_P_SHOWN)    ; frame-shown: on the screen, and the card idle
    OR A
    JR NZ,e3d_of_shown_ok
    EI
    HALT
    JR e3d_of_shown
e3d_of_shown_ok:
    EI
    JR e3d_of_lend
e3d_of_presented:
    DI
    LD A,(E3D_P_PRESENTED)
    OR A
    JR NZ,e3d_of_pres_ok
    EI
    HALT
    JR e3d_of_presented
e3d_of_pres_ok:
    EI
e3d_of_lend:
    XOR A
    LD (E3D_P_PRESENTED),A
    LD (E3D_P_SHOWN),A
    LD (E3D_P_DMADONE),A
    LD (E3D_P_DMAWANT),A
    LD A,1
e3d_of_lend_unit:
    LD (E3D_P_CUR),A
    CALL e3d_band_page
    CALL e3d_lend_page
    LD HL,(E3D_P_SEG2)
    LD A,H
    OR L
    JR Z,e3d_of_lend_next
    CALL e3d_band_page
    INC HL
    CALL e3d_lend_page
e3d_of_lend_next:
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JR C,e3d_of_lend_unit
    ; Without frame-shown the card is busy until the Present before reaches the
    ; screen (frame-presented comes when it takes the Present): wait in HALT,
    ; the 50 Hz frame interrupt wakes us.
    LD A,(E3D_HW)
    AND 2
    JR NZ,e3d_of_upload
e3d_of_card:
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,e3d_of_upload
    HALT
    JR e3d_of_card
e3d_of_upload:
    ; A level drawn by the card's span engine: one DrawSpans of every band's
    ; span program (the pages just lent); the card ends the loans.
    LD A,(E3D_HW)
    AND 8
    JR Z,e3d_of_bands
    CALL e3d_draw_spans
    JR e3d_of_present
e3d_of_bands:
    ; One BeginUpload for the frame, then each band's segments in order.
    LD HL,e3d_x_upload
    LD D,16
    CALL e3d_submit_checked
    LD A,1
e3d_of_seg_unit:
    LD (E3D_P_CUR),A
    CALL e3d_band_page
    LD DE,(E3D_P_SEG1)
    CALL e3d_upload_segment
    LD HL,(E3D_P_SEG2)
    LD A,H
    OR L
    JR Z,e3d_of_seg_next
    CALL e3d_band_page
    INC HL
    LD DE,(E3D_P_SEG2)
    CALL e3d_upload_segment
e3d_of_seg_next:
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JR C,e3d_of_seg_unit
e3d_of_present:
    IF E3D_THINGS
    ; the game's drawing over the frame (E3D_HUD)
    LD HL,(E3D_HUD)
    LD A,H
    OR L
    CALL NZ,e3d_call_hl
    ENDIF
    ; The Present completes at the next 50 Hz boundary; the sources say so.
    LD HL,e3d_x_present
    LD D,8
    CALL e3d_x2_submit_async
    OR A
    RET Z
    LD (E3D_FAILCODE),A
    LD A,5
    LD (E3D_FAILOP),A
    JP e3d_fail

    IF E3D_THINGS
e3d_call_hl:
    JP (HL)

; e3d_out_kick: wait for the previous Present to reach the screen (frame-shown),
; lend all 16 band pages, and submit DrawSpans async so its X2 card work runs
; while the next frame's share round runs on the 16 side units.
e3d_out_kick:
    LD A,(E3D_P_FDONE)
    OR A
    JR Z,e3d_ok_lend
e3d_ok_shown:
    DI
    LD A,(E3D_P_SHOWN)
    OR A
    JR NZ,e3d_ok_shown_ok
    EI
    HALT
    JR e3d_ok_shown
e3d_ok_shown_ok:
    EI
e3d_ok_lend:
    XOR A
    LD (E3D_P_PRESENTED),A
    LD (E3D_P_SHOWN),A
    LD (E3D_P_DMADONE),A
    LD (E3D_P_DMAWANT),A
    LD A,1
e3d_ok_unit:
    LD (E3D_P_CUR),A
    CALL e3d_band_page
    CALL e3d_lend_page
    LD A,(E3D_P_CUR)
    LD HL,E3D_UNITS
    CP (HL)
    INC A
    JR C,e3d_ok_unit
    CALL e3d_ds_async
    LD A,1
    LD (E3D_P_XPEND),A
    RET

; e3d_xpend_flush: complete a kicked DrawSpans, draw the HUD, and Present.
e3d_xpend_flush:
    LD A,(E3D_P_XPEND)
    OR A
    RET Z
    XOR A
    LD (E3D_P_XPEND),A
    CALL e3d_x2_wait_idle
    OR A
    JR NZ,e3d_xf_fail
    LD BC,0x759D
    IN A,(C)
    AND 8
    LD A,0xFE
    JR Z,e3d_xf_fail
    CALL e3d_of_present
    LD A,1
    LD (E3D_P_FDONE),A
    LD HL,(E3D_FRAMES)
    INC HL
    LD (E3D_FRAMES),HL
    RET
e3d_xf_fail:
    LD (E3D_FAILCODE),A
    LD A,13
    LD (E3D_FAILOP),A
    JP e3d_fail
    ENDIF

; e3d_draw_spans: X2 op 13 DrawSpans (identity bit 21): all units' band pages
; (stride 4 from unit 1's page), each holding its span program, run by the card
; into its frame; the card ends the loans at once.
e3d_draw_spans:
    CALL e3d_ds_build
    JP e3d_submit_checked

e3d_ds_async:
    CALL e3d_ds_build
    CALL e3d_x2_submit_async
    OR A
    RET Z
    LD (E3D_FAILCODE),A
    LD A,13
    LD (E3D_FAILOP),A
    JP e3d_fail

e3d_ds_build:
    LD A,1
    LD (E3D_P_CUR),A
    CALL e3d_band_page
    EX DE,HL
    LD HL,E3D_P_XCMD
    LD (HL),1             ; version 1, DrawSpans, payload 4: units, stride 4, first page
    INC HL
    LD (HL),13
    INC HL
    LD (HL),4
    INC HL
    XOR A
    LD B,5
e3d_ds_zero:
    LD (HL),A
    INC HL
    DJNZ e3d_ds_zero
    LD A,(E3D_UNITS)
    LD (HL),A
    INC HL
    LD (HL),4
    INC HL
    LD (HL),E
    INC HL
    LD (HL),D
    LD HL,E3D_P_XCMD
    LD D,12
    RET

; e3d_lend_page: op 17 LEND of page HL by CUR to the X2 card (id 3).
e3d_lend_page:
    LD A,3
    LD (E3D_P_SMALLP),A
    XOR A
    LD (E3D_P_SMALLP+1),A
    LD (E3D_P_SMALLP+2),HL
    LD A,17
    LD HL,E3D_P_SMALLP
    LD DE,4
    CALL e3d_ctl_send
    LD B,17
    JP e3d_check

; e3d_upload_segment: X2 op 9 UploadSegment of DE bytes from page HL, offset
; 0, then its dma-complete source, then the segment acknowledged.
e3d_upload_segment:
    PUSH DE
    PUSH HL
    LD HL,e3d_seg_frame
    LD DE,E3D_P_XCMD
    LD BC,24
    LDIR
    POP HL
    LD (E3D_P_XCMD+12),HL
    POP DE
    LD (E3D_P_XCMD+16),DE
    LD A,(E3D_P_DMADONE)
    INC A
    LD (E3D_P_DMAWANT),A
    LD HL,E3D_P_XCMD
    LD D,24
    CALL e3d_submit_checked
e3d_us_wait:
    LD A,(E3D_P_DMADONE)
    LD B,A
    LD A,(E3D_P_DMAWANT)
    CP B
    JR Z,e3d_us_ack
    HALT
    JR e3d_us_wait
e3d_us_ack:
    LD HL,e3d_ack_frame
    LD D,8
    JP e3d_submit_checked

; --- X2 submission: command port 0x759D (1 begin, 2 submit; IN bit 0 busy,
; --- bit 3 done), data port 0x769D (the frame bytes; IN the submit's result).

; e3d_x2_submit: HL the frame, D its length 1..32. A = 0 done, 0xFE no
; answer, else the card's refusal.
e3d_x2_submit:
    CALL e3d_x2_submit_async
    OR A
    RET NZ
    CALL e3d_x2_wait_idle
    OR A
    RET NZ
    LD BC,0x759D
    IN A,(C)
    AND 8
    JR Z,e3d_x2_timeout
    XOR A
    RET

; e3d_x2_submit_async: as e3d_x2_submit, but returns once the card has taken
; the frame (its submit result), without waiting for the command to finish.
e3d_x2_submit_async:
    PUSH HL
    PUSH DE
    CALL e3d_x2_wait_idle
    POP DE
    POP HL
    OR A
    RET NZ
    LD BC,0x759D
    LD A,1
    OUT (C),A
    LD BC,0x769D
e3d_xa_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,e3d_xa_byte
    LD BC,0x759D
    LD A,2
    OUT (C),A
    LD BC,0x769D
    IN A,(C)
    RET

; e3d_x2_wait_idle: poll the busy bit up to 256 x 65,536 times. Clobbers BC,
; E, HL.
e3d_x2_wait_idle:
    LD BC,0x759D
    LD E,0
    LD HL,0
e3d_xw_loop:
    IN A,(C)
    AND 1
    JR Z,e3d_xw_ready
    DEC HL
    LD A,H
    OR L
    JR NZ,e3d_xw_loop
    DEC E
    JR NZ,e3d_xw_loop
e3d_x2_timeout:
    LD A,0xFE
    RET
e3d_xw_ready:
    XOR A
    RET

; e3d_submit_checked: HL the X2 frame, D its length. A refusal fails the call
; in progress with the frame's opcode and the result.
e3d_submit_checked:
    PUSH HL
    CALL e3d_x2_submit
    POP HL
    OR A
    RET Z
    LD (E3D_FAILCODE),A
    INC HL
    LD A,(HL)
    LD (E3D_FAILOP),A
    JP e3d_fail

; --- X2 command frames: version 1, opcode, payload length, 0, u32 tag, the
; --- payload. Tag 1 chains the upload.
e3d_x_upload:
    DB 1,8,8,0, 1,0,0,0   ; BeginUpload
    DB 0,0,0,0            ; destination 0
    DB 0,0x2C,0x01,0      ; total 76800
e3d_x_present:
    DB 1,5,0,0, 0,0,0,0   ; Present
e3d_ack_frame:
    DB 1,11,0,0, 1,0,0,0  ; AcknowledgeSegment
e3d_seg_frame:
    DB 1,9,16,0, 1,0,0,0  ; UploadSegment, payload 16
    DB 1,1,0,0            ; version 1, ram-to-card
    DB 0,0                ; page (patched)
    DB 0,0                ; offset 0
    DB 0,0,0,0            ; count (patched)
    DB 1,0,0,0            ; segment tag 1
e3d_attr_frame:
    DB 1,33,1,0, 0,0,0,0  ; the console's attribute, payload 1
    DB 0
