; ===========================================================================
; FHMENU.ASM -- FRAGHOLD's startup overlay (assembled at world_area):
;   - FRAGHOLD.CFG load and save (remembers arena, bots, difficulty, limits,
;     mouse speed, invert mouse, sound volume beside the game)
;   - Command-tail parser (FRAGHOLD [1-5] [B0-7] [D0-3] [F0-99] [T0-99]
;     [M1-16] [I0-1] [V0-4])
;   - X2 Mode 0 graphical start menu (320x240, keyboard and hardware mouse
;     pointer): Single player (with live graphical arena previews),
;     Multiplayer, Options (with controls reference), Quit.
;
; Lifecycle: runs at startup before snd_load, fh_keep_job, or e3d_level touch
; paged RAM or world_area; overwritten cleanly when the arena loads.
; Provenance: house code (hc2000-emu).
; ===========================================================================

; --- Menu palette indices ---
MC_BG       EQU 0             ; deep obsidian background
MC_PANEL    EQU 1             ; dark slate panel fill
MC_BTN      EQU 2             ; button / card fill
MC_BDR      EQU 3             ; panel border / divider
MC_MUTED    EQU 4             ; muted grey hint text
MC_TEXT     EQU 5             ; light grey text
MC_WHITE    EQU 6             ; pure white text
MC_RED      EQU 7             ; FRAGHOLD crimson
MC_BRED     EQU 8             ; bright crimson selection border
MC_GOLD     EQU 9             ; gold title / selected value
MC_BLUE     EQU 10            ; steel blue
MC_GREEN    EQU 11            ; emerald green (Start)
MC_STONE    EQU 12            ; warm stone brown
MC_LSTONE   EQU 13            ; light stone floor
MC_AMBER    EQU 14            ; amber crates / chasm glow
MC_CYAN     EQU 15            ; cyan air lift / accent
MC_SELBG    EQU 16            ; dark crimson selected row fill
MC_GOBG     EQU 17            ; dark green Start hover fill
MC_PREVBG   EQU 18            ; arena preview backdrop

; --- Screens ---
MS_MAIN     EQU 0
MS_SINGLE   EQU 1
MS_MULTI    EQU 2
MS_OPTIONS  EQU 3
MS_HOST     EQU 4
MS_JOIN     EQU 5

; ===========================================================================
; FRAGHOLD.CFG load / save (128-byte CP/M record: "FHC1" + 8 config bytes)
; ===========================================================================

fh_cfg_load:
    CALL m_cfg_prep
    LD DE,m_cfg_fcb
    LD C,15                   ; BDOS Open
    CALL 5
    INC A
    JR Z,fcl_done             ; no config file yet: keep defaults
    LD DE,m_cfg_fcb
    LD C,20                   ; BDOS Read Sequential
    CALL 5
    OR A
    JR NZ,fcl_close
    LD HL,m_cfg_buf
    LD A,(HL)
    CP 'F'
    JR NZ,fcl_close
    INC HL
    LD A,(HL)
    CP 'H'
    JR NZ,fcl_close
    INC HL
    LD A,(HL)
    CP 'C'
    JR NZ,fcl_close
    INC HL
    LD A,(HL)
    CP '1'
    JR NZ,fcl_close
    ; byte 4: arena (1..5)
    INC HL
    LD A,(HL)
    DEC A
    CP 5
    JR NC,fcl_b5
    INC A
    LD (fh_map),A
fcl_b5:
    ; byte 5: bots (0..NPL-1)
    INC HL
    LD A,(HL)
    CP NPL
    JR NC,fcl_b6
    LD (CFG_BOTS),A
fcl_b6:
    ; byte 6: difficulty (0..3)
    INC HL
    LD A,(HL)
    CP 4
    JR NC,fcl_b7
    LD (CFG_DIFF),A
fcl_b7:
    ; byte 7: frags (0..99)
    INC HL
    LD A,(HL)
    CP 100
    JR NC,fcl_b8
    LD (CFG_FRAGS),A
fcl_b8:
    ; byte 8: time (0..99)
    INC HL
    LD A,(HL)
    CP 100
    JR NC,fcl_b9
    LD (CFG_TIME),A
fcl_b9:
    ; byte 9: mouse speed (1..16)
    INC HL
    LD A,(HL)
    OR A
    JR Z,fcl_b10
    CP 17
    JR NC,fcl_b10
    LD (CFG_MOUSE),A
fcl_b10:
    ; byte 10: invert mouse (0..1)
    INC HL
    LD A,(HL)
    AND 1
    LD (CFG_INVERT),A
    ; byte 11: volume (0..4)
    INC HL
    LD A,(HL)
    CP 5
    JR NC,fcl_close
    LD (CFG_VOL),A
fcl_close:
    LD DE,m_cfg_fcb
    LD C,16                   ; BDOS Close
    CALL 5
fcl_done:
    LD DE,0x0080              ; restore default DMA
    LD C,26
    JP 5

fh_cfg_save:
    ; zero 128-byte buffer
    LD HL,m_cfg_buf
    LD DE,m_cfg_buf+1
    LD BC,127
    LD (HL),0
    LDIR
    LD HL,m_cfg_buf
    LD (HL),'F'
    INC HL
    LD (HL),'H'
    INC HL
    LD (HL),'C'
    INC HL
    LD (HL),'1'
    INC HL
    LD A,(fh_map)
    LD (HL),A
    INC HL
    LD A,(CFG_BOTS)
    LD (HL),A
    INC HL
    LD A,(CFG_DIFF)
    LD (HL),A
    INC HL
    LD A,(CFG_FRAGS)
    LD (HL),A
    INC HL
    LD A,(CFG_TIME)
    LD (HL),A
    INC HL
    LD A,(CFG_MOUSE)
    LD (HL),A
    INC HL
    LD A,(CFG_INVERT)
    LD (HL),A
    INC HL
    LD A,(CFG_VOL)
    LD (HL),A
    CALL m_cfg_prep
    LD DE,m_cfg_fcb
    LD C,19                   ; BDOS Delete existing
    CALL 5
    CALL m_cfg_prep
    LD DE,m_cfg_fcb
    LD C,22                   ; BDOS Make new
    CALL 5
    INC A
    JR Z,fcs_done
    LD DE,m_cfg_fcb
    LD C,21                   ; BDOS Write Sequential
    CALL 5
    LD DE,m_cfg_fcb
    LD C,16                   ; BDOS Close
    CALL 5
fcs_done:
    LD DE,0x0080
    LD C,26
    JP 5

; m_cfg_prep: reset m_cfg_fcb's extent/record fields and point BDOS DMA at m_cfg_buf.
m_cfg_prep:
    LD HL,m_cfg_fcb+12
    LD B,24
mcp_z:
    LD (HL),0
    INC HL
    DJNZ mcp_z
    LD DE,m_cfg_buf
    LD C,26
    JP 5

; ===========================================================================
; Command-tail parser: FRAGHOLD [1-5] [B0-7] [D0-3] [F0-99] [T0-99]
;                               [M1-16] [I0-1] [V0-4]
; ===========================================================================

fh_options:
    XOR A
    LD (fh_tail_arena),A
    LD HL,TAIL
    LD B,(HL)
    INC HL
fo_next:
    LD A,B
    OR A
    RET Z
    LD A,(HL)
    INC HL
    DEC B
    CP ' '
    JR Z,fo_next
    CP 'B'
    JR Z,fo_bots
    CP 'D'
    JR Z,fo_diff
    CP 'F'
    JR Z,fo_frags
    CP 'T'
    JR Z,fo_time
    CP 'M'
    JR Z,fo_mouse
    CP 'I'
    JR Z,fo_invert
    CP 'V'
    JR Z,fo_vol
    SUB '1'
    CP 5
    JR NC,fo_next
    INC A
    LD (fh_tail_arena),A
    JR fo_next
fo_bots:
    CALL fo_number
    CP NPL
    JR NC,fo_next
    LD (CFG_BOTS),A
    JR fo_next
fo_diff:
    CALL fo_number
    CP 4
    JR NC,fo_next
    LD (CFG_DIFF),A
    JR fo_next
fo_frags:
    CALL fo_number
    CP 100
    JR NC,fo_next
    LD (CFG_FRAGS),A
    JR fo_next
fo_time:
    CALL fo_number
    CP 100
    JR NC,fo_next
    LD (CFG_TIME),A
    JR fo_next
fo_mouse:
    CALL fo_number
    CP 17
    JR C,fo_ms_ok
    LD A,16
fo_ms_ok:
    LD (CFG_MOUSE),A
    JR fo_next
fo_invert:
    CALL fo_number
    AND 1
    LD (CFG_INVERT),A
    JR fo_next
fo_vol:
    CALL fo_number
    CP 5
    JP NC,fo_next
    LD (CFG_VOL),A
    JP fo_next

; fo_number: A = the digits at HL (B left), up to 255.
fo_number:
    LD C,0
fon_digit:
    LD A,B
    OR A
    JR Z,fon_done
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,fon_done
    LD D,A
    LD A,C
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,A                   ; x 10
    ADD A,D
    LD C,A
    INC HL
    DEC B
    JR fon_digit
fon_done:
    LD A,C
    RET

; ===========================================================================
; X2 Graphical Start Menu (320x240 Mode 0, keyboard + X2 hardware pointer)
; Returns: CF = 0, A = arena (1..5) to start; CF = 1 to quit to CP/M.
; ===========================================================================

fh_menu:
    ; Clamp fh_map to 1..5 in case nothing set it
    LD A,(fh_map)
    DEC A
    CP 5
    JR C,fm_map_ok
    LD A,1
    LD (fh_map),A
fm_map_ok:
    CALL e3d_out_take
    JR NC,fm_x2_ok
    ; Fallback if Mode 0 refused: start arena 1
    LD A,(fh_map)
    OR A
    RET
fm_x2_ok:
    ; Load menu palette
    CALL m_load_palette
    ; Save previous X2 pointer flags, show arrow pointer following mouse
    CALL m_ptr_read
    LD A,(m_pflags)
    LD (m_old_pflags),A
    LD A,(m_mb)
    LD (m_mb_prev),A
    LD HL,(m_mx)
    LD (m_mx_prev),HL
    LD HL,(m_my)
    LD (m_my_prev),HL
    LD C,115
    LD E,0x22                 ; PTR_SHAPE: 0 = arrow
    LD D,0
    CALL 5
    LD C,115
    LD E,0x21                 ; PTR_FLAGS: 3 = shown + follows mouse
    LD D,3
    CALL 5
    XOR A
    LD (m_screen),A           ; MS_MAIN
    LD (m_sel),A
    LD (m_drawn),A
    LD A,1
    LD (m_dirty),A
    ; Drain any stale console keypresses before entering loop
fm_drain:
    LD C,6
    LD E,0xFF
    CALL 5
    OR A
    JR NZ,fm_drain

fm_loop:
    LD A,(m_dirty)
    OR A
    JR Z,fm_wait
    XOR A
    LD (m_dirty),A
    CALL m_draw
    CALL m_present
fm_wait:
    HALT                      ; sync cleanly to 50 Hz frame clock
    ; 1. Poll keyboard via BDOS 6
    LD C,6
    LD E,0xFF
    CALL 5
    OR A
    JR Z,fm_chk_mouse
    CALL m_on_key             ; returns A = 0 stay, 1 start, 2 quit
    CP 1
    JP Z,fm_do_start
    CP 2
    JP Z,fm_do_quit
    JP fm_loop
fm_chk_mouse:
    ; 2. Poll X2 pointer state via 0xB5 receipt
    CALL m_ptr_read
    CALL m_on_mouse           ; returns A = 0 stay, 1 start, 2 quit
    CP 1
    JP Z,fm_do_start
    CP 2
    JP Z,fm_do_quit
    ; 3. Poll game link lobby status & start packet when in Host/Join screen
    CALL m_net_poll           ; returns A = 1 if remote host started match
    CP 1
    JP Z,fm_do_start
    JP fm_loop

fm_do_start:
    CALL fh_cfg_save
    ; Hide pointer for 3D play
    LD C,115
    LD E,0x21
    LD D,2
    CALL 5
    ; Drain raw mouse latch so first 3D frame does not jump
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_MOUSE-16)
    JR Z,fm_st_give
    LD BC,0x519D
    LD A,1
    OUT (C),A
    LD B,0x53
    IN A,(C)
    IN A,(C)
    IN A,(C)
    IN A,(C)
    IN A,(C)
    IN A,(C)
fm_st_give:
    CALL e3d_out_give
    LD A,(fh_map)
    OR A                      ; CF = 0: start
    RET

fm_do_quit:
    ; Restore original pointer flags and console mode/attribute
    LD C,115
    LD E,0x21
    LD A,(m_old_pflags)
    LD D,A
    CALL 5
    CALL e3d_out_give
    SCF                       ; CF = 1: quit
    RET

; ===========================================================================
; Menu Palette & X2 Drawing Primitives
; ===========================================================================

m_load_palette:
    LD HL,m_palette
    LD B,19
mlp_one:
    PUSH BC
    CALL e3d_set_colour
    POP BC
    DJNZ mlp_one
    RET

m_palette:
    DB 0,  10, 11, 15         ; 0  MC_BG
    DB 1,  22, 26, 36         ; 1  MC_PANEL
    DB 2,  36, 43, 58         ; 2  MC_BTN
    DB 3,  59, 69, 89         ; 3  MC_BDR
    DB 4,  112,124,148        ; 4  MC_MUTED
    DB 5,  204,212,224        ; 5  MC_TEXT
    DB 6,  255,255,255        ; 6  MC_WHITE
    DB 7,  184, 34, 34        ; 7  MC_RED
    DB 8,  238, 62, 62        ; 8  MC_BRED
    DB 9,  244,188, 48        ; 9  MC_GOLD
    DB 10,  56,144,240        ; 10 MC_BLUE
    DB 11,  56,204, 88        ; 11 MC_GREEN
    DB 12,  76, 64, 52        ; 12 MC_STONE
    DB 13, 128,114, 98        ; 13 MC_LSTONE
    DB 14, 208,108, 40        ; 14 MC_AMBER
    DB 15,  36,192,200        ; 15 MC_CYAN
    DB 16,  58, 22, 24        ; 16 MC_SELBG
    DB 17,  24, 62, 34        ; 17 MC_GOBG
    DB 18,  28, 34, 46        ; 18 MC_PREVBG

; m_clear: clear screen to colour A.
m_clear:
    LD IX,m_cmd
    LD (IX+0),1
    LD (IX+1),1               ; Clear
    LD (IX+2),1
    LD (IX+3),0
    LD (IX+4),0
    LD (IX+5),0
    LD (IX+6),0
    LD (IX+7),0
    LD (IX+8),A
    LD HL,m_cmd
    LD D,9
    JP e3d_x2_submit

; m_present: Present frame (async) and increment m_drawn.
m_present:
    LD HL,e3d_x_present
    LD D,8
    CALL e3d_x2_submit_async
    LD HL,m_drawn
    INC (HL)
    RET

; m_rect: fill rectangle (m_rx, m_ry, m_rw, m_rh, m_rc).
; Helper entry m_rect_ab: HL=x, E=y, B=w (u8), C=h (u8), A=col.
m_rect_ab:
    LD (m_rx),HL
    LD D,0
    LD (m_ry),DE
    LD L,B
    LD H,0
    LD (m_rw),HL
    LD L,C
    LD (m_rh),HL
    LD (m_rc),A
m_rect:
    LD IX,m_cmd
    LD (IX+0),1
    LD (IX+1),2               ; FillRectangle
    LD (IX+2),9
    LD (IX+3),0
    LD (IX+4),0
    LD (IX+5),0
    LD (IX+6),0
    LD (IX+7),0
    LD HL,(m_rx)
    LD (IX+8),L
    LD (IX+9),H
    LD HL,(m_ry)
    LD (IX+10),L
    LD (IX+11),H
    LD HL,(m_rw)
    LD (IX+12),L
    LD (IX+13),H
    LD HL,(m_rh)
    LD (IX+14),L
    LD (IX+15),H
    LD A,(m_rc)
    LD (IX+16),A
    LD HL,m_cmd
    LD D,17
    JP e3d_x2_submit

; m_box: bordered box (m_bx, m_by, m_bw, m_bh), fill D, border E.
m_box:
    PUSH DE
    LD HL,(m_bx)
    LD (m_rx),HL
    LD HL,(m_by)
    LD (m_ry),HL
    LD HL,(m_bw)
    LD (m_rw),HL
    LD HL,(m_bh)
    LD (m_rh),HL
    LD A,D
    LD (m_rc),A
    CALL m_rect               ; fill
    POP DE
    LD A,E
    LD (m_rc),A
    ; top edge: (bx, by, bw, 1)
    LD HL,1
    LD (m_rh),HL
    CALL m_rect
    ; bottom edge: (bx, by+bh-1, bw, 1)
    LD HL,(m_by)
    LD DE,(m_bh)
    ADD HL,DE
    DEC HL
    LD (m_ry),HL
    CALL m_rect
    ; left edge: (bx, by, 1, bh)
    LD HL,(m_by)
    LD (m_ry),HL
    LD HL,(m_bh)
    LD (m_rh),HL
    LD HL,1
    LD (m_rw),HL
    CALL m_rect
    ; right edge: (bx+bw-1, by, 1, bh)
    LD HL,(m_bx)
    LD DE,(m_bw)
    ADD HL,DE
    DEC HL
    LD (m_rx),HL
    JP m_rect

; Compact inline-parameter helpers for menu screens (exact same rendering):
; m_box_set: inline DW x, y, w, h -> m_bx..m_bh.
m_box_set:
    POP HL
    LD DE,m_bx
    LD BC,8
    LDIR
    JP (HL)

; m_box_i: inline DW x, y, w, h; DB fill, bdr -> calls m_box.
m_box_i:
    POP HL
    LD DE,m_bx
    LD BC,8
    LDIR
    LD D,(HL)
    INC HL
    LD E,(HL)
    INC HL
    PUSH HL
    JP m_box

; m_rect_i: inline DW x, y, w, h; DB col -> calls m_rect.
m_rect_i:
    POP HL
    LD DE,m_rx
    LD BC,9
    LDIR
    PUSH HL
    JP m_rect

; m_text_i: inline DW str, x; DB y, ink -> calls m_text (uses current m_scale, m_paper).
m_text_i:
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD C,(HL)
    INC HL
    EX (SP),HL
    JP m_text

; m_btn_box: draw button box at (m_bx..m_bh) with selected style if A == (m_sel);
; sets m_paper and m_ink (and C = m_ink).
m_btn_box:
    LD HL,m_sel
    CP (HL)
    JR Z,mbb_sel
    LD D,MC_BTN
    LD E,MC_BDR
    LD A,MC_BTN
    LD (m_paper),A
    LD A,MC_TEXT
    JR mbb_go
mbb_sel:
    LD D,MC_SELBG
    LD E,MC_BRED
    LD A,MC_SELBG
    LD (m_paper),A
    LD A,MC_GOLD
mbb_go:
    LD (m_ink),A
    CALL m_box
    LD A,(m_ink)
    LD C,A
    RET

; m_set_s1p: set m_scale = 1, m_paper = A.
m_set_s1p:
    LD (m_paper),A
    LD A,1
    LD (m_scale),A
    RET

; m_row_box: draw row box at (m_bx..m_bh); selected if (m_tmp) == (m_sel).
; B = unselected m_ink, C = selected m_ink; m_val_ink = MC_WHITE / MC_GOLD.
m_row_box:
    LD A,(m_tmp)
    LD HL,m_sel
    CP (HL)
    JR Z,mrb_sel
    LD D,MC_BTN
    LD E,MC_BDR
    LD A,MC_BTN
    LD (m_paper),A
    LD A,B
    LD (m_ink),A
    LD A,MC_WHITE
    JR mrb_go
mrb_sel:
    LD D,MC_SELBG
    LD E,MC_BRED
    LD A,MC_SELBG
    LD (m_paper),A
    LD A,C
    LD (m_ink),A
    LD A,MC_GOLD
mrb_go:
    LD (m_val_ink),A
    JP m_box

; m_slash_str: format single-digit "A/B" into m_numbuf (0-terminated), HL = m_numbuf.
m_slash_str:
    ADD A,'0'
    LD (m_numbuf),A
    LD A,'/'
    LD (m_numbuf+1),A
    LD A,B
    ADD A,'0'
    LD (m_numbuf+2),A
    XOR A
    LD (m_numbuf+3),A
    LD HL,m_numbuf
    RET

; m_cfg_val_str: HL = formatted string for match setting A:
; 0=bots, 1=difficulty, 2=frags, 3=time.
m_cfg_val_str:
    OR A
    JR Z,mcv_bots
    DEC A
    JR Z,mcv_diff
    DEC A
    JR Z,mcv_frags
    LD A,(CFG_TIME)
    OR A
    JR Z,mcv_none
    JP m_u8_str
mcv_bots:
    LD A,(CFG_BOTS)
    JP m_u8_str
mcv_diff:
    LD A,(CFG_DIFF)
    AND 3
    LD HL,tab_diff_str
    JP m_tab_ptr
mcv_frags:
    LD A,(CFG_FRAGS)
    OR A
    JR Z,mcv_none
    JP m_u8_str
mcv_none:
    LD HL,str_none
    RET

; m_text: draw 0-terminated string HL at x=DE, y=B, ink=C, paper=(m_paper),
; scale=(m_scale) (1=4x8 step 5, 2=8x16 step 8, 3=12x24 step 14).
m_text:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    PUSH DE
    PUSH BC
    CALL glyph_of             ; HL = 4 glyph bytes (in resident FHVIEW)
    LD IX,m_cmd
    LD (IX+0),1
    LD (IX+1),6               ; DrawGlyph
    LD (IX+2),12
    LD (IX+3),0
    LD (IX+4),0
    LD (IX+5),0
    LD (IX+6),0
    LD (IX+7),0
    POP BC
    POP DE
    PUSH DE
    PUSH BC
    LD (IX+8),E
    LD (IX+9),D
    LD (IX+10),B
    LD (IX+11),0
    LD (IX+12),C
    LD A,(m_paper)
    LD (IX+13),A
    LD A,(HL)
    LD (IX+14),A
    INC HL
    LD A,(HL)
    LD (IX+15),A
    INC HL
    LD A,(HL)
    LD (IX+16),A
    INC HL
    LD A,(HL)
    LD (IX+17),A
    LD A,(m_scale)
    LD (IX+18),A
    LD (IX+19),A
    LD HL,m_cmd
    LD D,20
    CALL e3d_x2_submit
    POP BC
    POP DE
    POP HL
    INC HL
    LD A,(m_scale)
    CP 1
    JR Z,mt_s1
    CP 2
    JR Z,mt_s2
    LD A,14
    JR mt_adv
mt_s1:
    LD A,5
    JR mt_adv
mt_s2:
    LD A,8
mt_adv:
    ADD A,E
    LD E,A
    JP NC,m_text
    INC D
    JP m_text

; m_u8_str: format unsigned A (0..99) into m_numbuf (0-terminated), HL=m_numbuf.
m_u8_str:
    LD HL,m_numbuf
    LD B,0
mu8_tens:
    CP 10
    JR C,mu8_ones
    SUB 10
    INC B
    JR mu8_tens
mu8_ones:
    LD C,A
    LD A,B
    OR A
    JR Z,mu8_u
    ADD A,'0'
    LD (HL),A
    INC HL
mu8_u:
    LD A,C
    ADD A,'0'
    LD (HL),A
    INC HL
    LD (HL),0
    LD HL,m_numbuf
    RET

; ===========================================================================
; Screen Dispatch & Drawing
; ===========================================================================

m_draw:
    LD A,MC_BG
    CALL m_clear
    LD A,(m_screen)
    OR A
    JP Z,m_draw_main
    CP MS_SINGLE
    JP Z,m_draw_single
    CP MS_MULTI
    JP Z,m_draw_multi
    CP MS_HOST
    JP Z,m_draw_host
    CP MS_JOIN
    JP Z,m_draw_join
    JP m_draw_options

; --- Screen 0: Main Menu ---
m_draw_main:
    CALL m_rect_i
    DW 0, 0, 320, 4
    DB MC_RED
    ; Shadow + gold title (8 chars * 14 = 112 px -> x = 104)
    LD A,3
    LD (m_scale),A
    LD A,MC_BG
    LD (m_paper),A
    CALL m_text_i
    DW str_title, 106
    DB 18, MC_RED
    CALL m_text_i
    DW str_title, 104
    DB 16, MC_GOLD
    ; Subtitle (16 chars * 5 = 80 -> x = 120)
    LD A,MC_BG
    CALL m_set_s1p
    CALL m_text_i
    DW str_sub, 120
    DB 46, MC_MUTED
    ; Center card (x=64, y=64, w=192, h=144)
    CALL m_box_i
    DW 64, 64, 192, 144
    DB MC_PANEL, MC_BDR
    ; Four buttons: y = 74, 106, 138, 170 (h=26, x=80, w=160)
    LD B,0
mdm_btn:
    PUSH BC
    LD A,B
    LD HL,tab_main_str
    CALL m_draw_menu_btn
    POP BC
    INC B
    LD A,B
    CP 4
    JR C,mdm_btn
    ; Footer hint
    LD A,MC_BG
    CALL m_set_s1p
    CALL m_text_i
    DW str_hint_main, 36
    DB 222, MC_MUTED
    RET

; m_draw_menu_btn: draw button A (0..3) at x=80, w=160, h=26, y=74+A*32 using label table HL.
m_draw_menu_btn:
    PUSH HL
    LD (m_tmp),A
    CALL m_box_set
    DW 80, 0, 160, 26
    LD A,(m_tmp)
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,74
    LD (m_by),A
    LD A,(m_tmp)
    CALL m_btn_box
    LD A,2
    LD (m_scale),A
    POP HL
    LD A,(m_tmp)
    CALL m_tab_ptr
    LD DE,96
    LD A,(m_by)
    ADD A,5
    LD B,A
    LD A,(m_ink)
    LD C,A
    JP m_text

; --- Screen 1: Single Player Setup ---
m_draw_single:
    CALL m_draw_header_sp
    CALL m_box_i
    DW 10, 28, 140, 148
    DB MC_PANEL, MC_BDR
    CALL m_box_i
    DW 18, 36, 124, 98
    DB MC_PREVBG, MC_BDR
    CALL m_draw_preview
    ; Arena title, tagline & recommended player count inside left card
    LD A,2
    LD (m_scale),A
    LD A,MC_PANEL
    LD (m_paper),A
    LD A,(fh_map)
    DEC A
    LD HL,tab_arena_name
    CALL m_tab_ptr
    LD DE,18
    LD B,138
    LD C,MC_GOLD
    CALL m_text
    LD A,1
    LD (m_scale),A
    LD A,(fh_map)
    DEC A
    LD HL,tab_arena_tag
    CALL m_tab_ptr
    LD DE,18
    LD B,155
    LD C,MC_MUTED
    CALL m_text
    LD A,(fh_map)
    DEC A
    LD HL,tab_arena_rec
    CALL m_tab_ptr
    LD DE,18
    LD B,165
    LD C,MC_CYAN
    CALL m_text
    CALL m_box_i
    DW 156, 28, 154, 148
    DB MC_PANEL, MC_BDR
    ; Draw rows 0..4 (y = 34, 62, 90, 118, 146; h = 24)
    LD B,0
mds_row:
    PUSH BC
    LD A,B
    CALL m_draw_sp_row
    POP BC
    INC B
    LD A,B
    CP 5
    JR C,mds_row
    ; Bottom buttons: 5 = START MATCH, 6 = BACK
    CALL m_box_set
    DW 10, 184, 194, 28
    LD A,(m_sel)
    CP 5
    JR Z,mds_go_sel
    LD D,MC_BTN
    LD E,MC_GREEN
    LD A,MC_BTN
    LD (m_paper),A
    LD C,MC_GREEN
    JR mds_go_box
mds_go_sel:
    LD D,MC_GOBG
    LD E,MC_GREEN
    LD A,MC_GOBG
    LD (m_paper),A
    LD C,MC_WHITE
mds_go_box:
    PUSH BC
    CALL m_box
    POP BC
    LD A,2
    LD (m_scale),A
    LD HL,str_start
    LD DE,58
    LD B,190
    CALL m_text
    CALL m_box_set
    DW 212, 184, 98, 28
    LD A,6
    CALL m_btn_box
    LD A,2
    LD (m_scale),A
    LD HL,str_back
    LD DE,244
    LD B,190
    CALL m_text
    ; Footer hint
    LD A,MC_BG
    CALL m_set_s1p
    CALL m_text_i
    DW str_hint_sp, 24
    DB 222, MC_MUTED
    RET

; m_draw_sp_row: draw Single Player setting row A (0..4).
m_draw_sp_row:
    LD (m_tmp),A
    CALL m_box_set
    DW 162, 0, 142, 24
    LD A,(m_tmp)
    ADD A,A
    ADD A,A
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,C
    ADD A,C
    ADD A,34
    LD (m_by),A
    LD B,MC_MUTED
    LD C,MC_WHITE
    CALL m_row_box
    LD A,1
    LD (m_scale),A
    LD A,(m_tmp)
    LD HL,tab_sp_lbl
    CALL m_tab_ptr
    LD DE,168
    LD A,(m_by)
    ADD A,8
    LD B,A
    LD A,(m_ink)
    LD C,A
    CALL m_text
    LD A,(m_tmp)
    OR A
    JR Z,mdsr_v_arena
    DEC A
    CALL m_cfg_val_str
    JR mdsr_v_draw
mdsr_v_arena:
    LD A,(fh_map)
    LD B,5
    CALL m_slash_str
mdsr_v_draw:
    LD A,2
    LD (m_scale),A
    LD DE,214
    LD A,(m_by)
    ADD A,4
    LD B,A
    LD A,(m_val_ink)
    LD C,A
    JP m_text

; --- Graphical Arena Preview (drawn inside 18..141, 36..133) ---
; Each arena's schematic is a sequence of (dx, dy, w, h, col), terminated by 0xFF.
m_draw_preview:
    LD A,(fh_map)
    DEC A
    LD HL,tab_preview
    CALL m_tab_ptr
mdp_one:
    LD A,(HL)
    CP 0xFF
    RET Z
    PUSH HL
    ; rx = 20 + dx
    LD E,A
    LD D,0
    LD HL,20
    ADD HL,DE
    LD (m_rx),HL
    POP HL
    INC HL
    LD A,(HL)
    INC HL
    PUSH HL
    LD E,A
    LD D,0
    LD HL,38
    ADD HL,DE
    LD (m_ry),HL
    POP HL
    LD A,(HL)
    INC HL
    LD E,A
    LD D,0
    LD (m_rw),DE
    LD A,(HL)
    INC HL
    LD E,A
    LD D,0
    LD (m_rh),DE
    LD A,(HL)
    INC HL
    LD (m_rc),A
    PUSH HL
    CALL m_rect
    POP HL
    JR mdp_one

; --- Screen 2: Multiplayer Hub (Host Match / Join Match / Back) ---
m_draw_multi:
    LD HL,str_hdr_mp
    CALL m_draw_header
    CALL m_box_i
    DW 48, 46, 224, 154
    DB MC_PANEL, MC_BDR
    LD A,MC_PANEL
    CALL m_set_s1p
    CALL m_text_i
    DW str_mp_2, 60
    DB 56, MC_MUTED
    ; Three buttons: 0 HOST MATCH (y=74), 1 JOIN MATCH (y=106), 2 BACK (y=138)
    LD B,0
mdmp_btn:
    PUSH BC
    LD A,B
    LD HL,tab_mp_str
    CALL m_draw_menu_btn
    POP BC
    INC B
    LD A,B
    CP 3
    JR C,mdmp_btn
    ; Game link status line
    LD A,MC_PANEL
    CALL m_set_s1p
    LD A,(E3D_P_ID+10)
    AND 1 << (CAP_GAME_LINK-24)
    JR Z,mdmp_nolink
    LD HL,str_mp_ready
    LD C,MC_GREEN
    JR mdmp_st
mdmp_nolink:
    LD HL,str_mp_nolink
    LD C,MC_BRED
mdmp_st:
    LD DE,80
    LD B,178
    JP m_text

; --- Screen 4: Host Match Lobby ---
m_draw_host:
    LD HL,str_hdr_host
    CALL m_draw_header
    CALL m_box_i
    DW 10, 26, 300, 30
    DB MC_PANEL, MC_BDR
    LD A,MC_PANEL
    CALL m_set_s1p
    CALL m_text_i
    DW str_addr_lbl, 18
    DB 31, MC_MUTED
    CALL m_text_i
    DW m_host_addr, 66
    DB 31, MC_CYAN
    CALL m_text_i
    DW str_ply_lbl, 18
    DB 43, MC_MUTED
    LD A,(m_gl_cnt)
    OR A
    JR NZ,mdh_cnt1
    LD A,1
mdh_cnt1:
    LD B,4
    CALL m_slash_str
    CALL m_text_i
    DW m_numbuf, 66
    DB 43, MC_GOLD
    CALL m_text_i
    DW str_host_you, 96
    DB 43, MC_GREEN
    ; 6 settings rows (x=10, w=300, y=60 + row*20, h=18):
    LD B,0
mdh_row:
    PUSH BC
    LD A,B
    CALL m_draw_host_row
    POP BC
    INC B
    LD A,B
    CP 6
    JR C,mdh_row
    ; Bottom buttons: 6=START MATCH, 7=BACK
    CALL m_box_set
    DW 10, 188, 194, 26
    LD A,(m_sel)
    CP 6
    JR Z,mdh_st_sel
    LD D,MC_GREEN
    LD E,MC_GOLD
    LD A,MC_GREEN
    JR mdh_st_box
mdh_st_sel:
    LD D,MC_GOBG
    LD E,MC_WHITE
    LD A,MC_GOBG
mdh_st_box:
    LD (m_paper),A
    CALL m_box
    LD A,2
    LD (m_scale),A
    CALL m_text_i
    DW str_start, 44
    DB 193, MC_WHITE
    CALL m_box_set
    DW 212, 188, 98, 26
    LD A,7
    CALL m_btn_box
    LD A,2
    LD (m_scale),A
    LD HL,str_back
    LD DE,240
    LD B,193
    JP m_text

m_draw_host_row:
    LD (m_tmp),A
    CALL m_box_set
    DW 10, 0, 300, 18
    LD A,(m_tmp)
    LD E,A
    ADD A,A
    ADD A,A
    ADD A,E
    ADD A,A
    ADD A,A
    ADD A,60
    LD (m_by),A
    LD B,MC_MUTED
    LD C,MC_GOLD
    CALL m_row_box
    LD A,1
    LD (m_scale),A
    LD A,(m_tmp)
    LD HL,tab_host_lbl
    CALL m_tab_ptr
    LD DE,20
    LD A,(m_by)
    ADD A,5
    LD B,A
    LD A,(m_ink)
    LD C,A
    CALL m_text
    LD A,(m_tmp)
    OR A
    JR Z,mdhr_v_name
    CP 1
    JR Z,mdhr_v_arena
    SUB 2
    CALL m_cfg_val_str
    JR mdhr_v_draw
mdhr_v_name:
    LD HL,m_match_name
    JR mdhr_v_draw
mdhr_v_arena:
    LD A,(fh_map)
    DEC A
    LD HL,tab_arena_name
    CALL m_tab_ptr
mdhr_v_draw:
    LD A,1
    LD (m_scale),A
    LD DE,110
    LD A,(m_by)
    ADD A,5
    LD B,A
    LD A,(m_val_ink)
    LD C,A
    JP m_text

; --- Screen 5: Join Match (Live Directory + Manual Address) ---
m_draw_join:
    LD HL,str_hdr_join
    CALL m_draw_header
    CALL m_box_i
    DW 12, 26, 296, 86
    DB MC_PANEL, MC_BDR
    LD A,MC_PANEL
    CALL m_set_s1p
    CALL m_text_i
    DW str_join_live, 18
    DB 30, MC_CYAN
    LD A,(m_dir_cnt)
    OR A
    JR NZ,mdj_list
    CALL m_text_i
    DW str_join_scan, 18
    DB 54, MC_MUTED
    CALL m_text_i
    DW str_join_hint1, 18
    DB 68, MC_MUTED
    JR mdj_manual
mdj_list:
    LD B,0
mdj_row_lp:
    PUSH BC
    LD A,B
    CALL m_draw_dir_row
    POP BC
    INC B
    LD A,(m_dir_cnt)
    CP B
    JR Z,mdj_manual
    JR NC,mdj_row_lp
mdj_manual:
    CALL m_box_i
    DW 12, 116, 296, 42
    DB MC_PANEL, MC_BDR
    LD A,MC_PANEL
    CALL m_set_s1p
    CALL m_text_i
    DW str_join_prompt, 18
    DB 120, MC_MUTED
    CALL m_box_set
    DW 18, 132, 284, 20
    LD D,MC_BG
    LD E,MC_BDR
    LD A,(m_join_addr)
    OR A
    JR NZ,mdj_ab_hi
    LD A,(m_dir_cnt)
    OR A
    JR NZ,mdj_ab_draw
mdj_ab_hi:
    LD E,MC_GOLD
mdj_ab_draw:
    CALL m_box
    LD A,MC_BG
    CALL m_set_s1p
    CALL m_text_i
    DW m_join_addr, 24
    DB 138, MC_WHITE
    ; Live connection status bar (y=166)
    LD A,(m_gl_status)
    AND 2
    JR NZ,mdj_conn
    LD A,(m_join_sent)
    OR A
    JR NZ,mdj_try
    LD HL,str_join_idle
    LD C,MC_MUTED
    JR mdj_st_draw
mdj_try:
    LD HL,str_join_wait
    LD C,MC_GOLD
    JR mdj_st_draw
mdj_conn:
    LD HL,str_join_ok
    LD C,MC_GREEN
mdj_st_draw:
    LD DE,16
    LD B,166
    CALL m_text
    ; Bottom buttons: 0=CONNECT, 1=BACK
    CALL m_box_set
    DW 20, 186, 164, 26
    LD A,(m_sel)
    OR A
    JR Z,mdj_c_sel
    LD D,MC_GREEN
    LD E,MC_GOLD
    LD A,MC_GREEN
    JR mdj_c_box
mdj_c_sel:
    LD D,MC_GOBG
    LD E,MC_WHITE
    LD A,MC_GOBG
mdj_c_box:
    LD (m_paper),A
    CALL m_box
    LD A,2
    LD (m_scale),A
    CALL m_text_i
    DW str_connect, 60
    DB 191, MC_WHITE
    CALL m_box_set
    DW 196, 186, 104, 26
    LD A,1
    CALL m_btn_box
    LD A,2
    LD (m_scale),A
    LD HL,str_back
    LD DE,228
    LD B,191
    JP m_text

; Draw one discovered game row A (0..3) inside live games panel.
m_draw_dir_row:
    LD (m_tmp),A
    CALL m_box_set
    DW 16, 0, 288, 14
    LD A,(m_tmp)
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,42
    LD (m_by),A
    LD A,(m_sel)
    OR A
    JR NZ,mddr_norm
    LD A,(m_join_addr)
    OR A
    JR NZ,mddr_norm
    LD A,(m_tmp)
    LD HL,m_dir_sel
    CP (HL)
    JR Z,mddr_hi
mddr_norm:
    LD D,MC_BTN
    LD E,MC_BDR
    LD A,MC_BTN
    LD (m_paper),A
    LD A,MC_WHITE
    LD (m_ink),A
    JR mddr_box
mddr_hi:
    LD D,MC_SELBG
    LD E,MC_GOLD
    LD A,MC_SELBG
    LD (m_paper),A
    LD A,MC_GOLD
    LD (m_ink),A
mddr_box:
    CALL m_box
    LD A,1
    LD (m_scale),A
    ; Compute IX = m_dir_buf + m_tmp * 64
    LD A,(m_tmp)
    CALL m_dir_slot_ix
    ; Name at x=20
    PUSH IX
    POP HL
    LD DE,4
    ADD HL,DE
    LD DE,20
    LD A,(m_by)
    ADD A,3
    LD B,A
    LD A,(m_ink)
    LD C,A
    CALL m_text
    ; Map at x=104
    PUSH IX
    POP HL
    LD DE,18
    ADD HL,DE
    LD DE,104
    LD A,(m_by)
    ADD A,3
    LD B,A
    LD C,MC_MUTED
    CALL m_text
    ; Players "P/M" at x=196
    LD A,(IX+0)
    LD B,(IX+1)
    CALL m_slash_str
    LD DE,196
    LD A,(m_by)
    ADD A,3
    LD B,A
    LD C,MC_CYAN
    CALL m_text
    ; Ping "NNMS" at x=228 (clamp to 255 for compact 8-bit display)
    LD A,(IX+3)
    OR A
    JR Z,mddr_p8
    LD A,255
    JR mddr_pfmt
mddr_p8:
    LD A,(IX+2)
mddr_pfmt:
    CALL m_u8_str
    ; Append "MS" to m_numbuf
    LD HL,m_numbuf
mddr_pscan:
    LD A,(HL)
    OR A
    JR Z,mddr_pms
    INC HL
    JR mddr_pscan
mddr_pms:
    LD (HL),'M'
    INC HL
    LD (HL),'S'
    INC HL
    LD (HL),0
    LD HL,m_numbuf
    LD DE,228
    LD A,(m_by)
    ADD A,3
    LD B,A
    LD C,MC_GREEN
    JP m_text

; --- Screen 3: Options ---
m_draw_options:
    LD HL,str_hdr_opt
    CALL m_draw_header
    CALL m_box_i
    DW 16, 28, 288, 90
    DB MC_PANEL, MC_BDR
    ; 3 option rows: 0=MOUSE SPEED, 1=INVERT MOUSE, 2=SOUND VOLUME
    LD B,0
mdo_row:
    PUSH BC
    LD A,B
    CALL m_draw_opt_row
    POP BC
    INC B
    LD A,B
    CP 3
    JR C,mdo_row
    CALL m_box_i
    DW 16, 124, 288, 56
    DB MC_PANEL, MC_BDR
    LD A,MC_PANEL
    CALL m_set_s1p
    CALL m_text_i
    DW str_keys_hdr, 24
    DB 130, MC_GOLD
    CALL m_text_i
    DW str_keys_1, 24
    DB 142, MC_TEXT
    CALL m_text_i
    DW str_keys_2, 24
    DB 154, MC_TEXT
    CALL m_text_i
    DW str_keys_3, 24
    DB 166, MC_TEXT
    ; SAVE + BACK button (item 3)
    CALL m_box_set
    DW 88, 186, 144, 28
    LD A,3
    CALL m_btn_box
    LD A,2
    LD (m_scale),A
    LD HL,str_save_back
    LD DE,116
    LD B,192
    CALL m_text
    ; Footer
    LD A,MC_BG
    CALL m_set_s1p
    CALL m_text_i
    DW str_hint_opt, 44
    DB 222, MC_MUTED
    RET

; m_draw_opt_row: draw Options row A (0..2).
m_draw_opt_row:
    LD (m_tmp),A
    CALL m_box_set
    DW 22, 0, 276, 24
    LD A,(m_tmp)
    LD B,A
    ADD A,A
    ADD A,B
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,34
    LD (m_by),A
    LD B,MC_TEXT
    LD C,MC_WHITE
    CALL m_row_box
    LD A,2
    LD (m_scale),A
    LD A,(m_tmp)
    LD HL,tab_opt_lbl
    CALL m_tab_ptr
    LD DE,30
    LD A,(m_by)
    ADD A,4
    LD B,A
    LD A,(m_ink)
    LD C,A
    CALL m_text
    LD A,(m_tmp)
    OR A
    JR Z,mdor_mouse
    CP 1
    JR Z,mdor_inv
    ; 2: Sound volume (0..4)
    LD A,(CFG_VOL)
    CP 5
    JR C,mdor_vok
    LD A,4
mdor_vok:
    LD HL,tab_vol_str
    CALL m_tab_ptr
    JR mdor_vdraw
mdor_mouse:
    ; Draw bar + number for CFG_MOUSE (1..16)
    LD HL,170
    LD (m_rx),HL
    LD A,(m_by)
    ADD A,8
    LD L,A
    LD H,0
    LD (m_ry),HL
    LD HL,64
    LD (m_rw),HL
    LD HL,8
    LD (m_rh),HL
    LD A,MC_BG
    LD (m_rc),A
    CALL m_rect
    LD A,(CFG_MOUSE)
    ADD A,A
    ADD A,A                   ; 4 px per step (max 64)
    LD L,A
    LD H,0
    LD (m_rw),HL
    LD A,MC_GOLD
    LD (m_rc),A
    CALL m_rect
    LD A,(CFG_MOUSE)
    CALL m_u8_str
    LD DE,248
    JR mdor_vat
mdor_inv:
    LD A,(CFG_INVERT)
    OR A
    LD HL,str_off
    JR Z,mdor_vdraw
    LD HL,str_on
mdor_vdraw:
    LD DE,232
mdor_vat:
    LD A,(m_by)
    ADD A,4
    LD B,A
    LD A,(m_val_ink)
    LD C,A
    JP m_text

; Header bar for subscreens (HL = title string).
m_draw_header_sp:
    LD HL,str_hdr_sp
m_draw_header:
    PUSH HL
    CALL m_rect_i
    DW 0, 0, 320, 22
    DB MC_PANEL
    CALL m_rect_i
    DW 0, 21, 320, 1
    DB MC_RED
    LD A,2
    LD (m_scale),A
    LD A,MC_PANEL
    LD (m_paper),A
    POP HL
    LD DE,12
    LD B,3
    LD C,MC_GOLD
    JP m_text

; m_tab_ptr: HL = word table[A].
m_tab_ptr:
    ADD A,A
    LD E,A
    LD D,0
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; ===========================================================================
; Keyboard Input Handler: A = BDOS 6 char -> returns A = 0 stay, 1 start, 2 quit
; ===========================================================================

m_on_key:
    ; Normalize lowercase a-z to A-Z
    CP 'a'
    JR C,mok_norm
    CP 'z'+1
    JR NC,mok_norm
    AND 0xDF
mok_norm:
    LD C,A
    ; Classify: Up (0x0B, 0x05, W), Down (0x0A, 0x18, S),
    ;           Left (0x08, 0x13, A, -), Right (0x09, 0x04, D, +),
    ;           Enter/Space (0x0D, 0x20), Esc/EDIT (0x1B, 0x07), 1..5
    LD A,(m_screen)
    OR A
    JR Z,mok_main
    CP MS_SINGLE
    JP Z,mok_single
    CP MS_MULTI
    JP Z,mok_multi
    CP MS_HOST
    JP Z,mok_host
    CP MS_JOIN
    JP Z,mok_join
    JP mok_options

; --- Main Menu keys ---
mok_main:
    LD A,C
    CP 0x1B
    JR Z,mok_quit
    CP 0x07
    JR Z,mok_quit
    CP 'Q'
    JR Z,mok_quit
    CP 0x0D
    JR Z,mok_main_act
    CP ' '
    JR Z,mok_main_act
    CALL m_is_up
    JR Z,mok_main_up
    CALL m_is_down
    JR Z,mok_main_dn
    XOR A
    RET
mok_main_up:
    LD A,(m_sel)
    DEC A
    AND 3
    LD (m_sel),A
    JR mok_dirty
mok_main_dn:
    LD A,(m_sel)
    INC A
    AND 3
    LD (m_sel),A
    JR mok_dirty
mok_main_act:
    LD A,(m_sel)
    OR A
    JR Z,mok_go_sp
    CP 1
    JR Z,mok_go_mp
    CP 2
    JR Z,mok_go_opt
mok_quit:
    LD A,2
    RET
mok_go_sp:
    LD A,MS_SINGLE
    LD (m_screen),A
    XOR A
    LD (m_sel),A
    JR mok_dirty
mok_go_mp:
    LD A,MS_MULTI
    LD (m_screen),A
    XOR A
    LD (m_sel),A
    JR mok_dirty
mok_go_opt:
    LD A,MS_OPTIONS
    LD (m_screen),A
    XOR A
    LD (m_sel),A
mok_dirty:
    LD A,1
    LD (m_dirty),A
    XOR A
    RET

; --- Single Player keys ---
mok_single:
    LD A,C
    CP 0x1B
    JP Z,mok_to_main
    CP 0x07
    JP Z,mok_to_main
    ; Direct arena keys 1-5
    SUB '1'
    CP 5
    JR NC,moks_nav
    INC A
    LD (fh_map),A
    JR mok_dirty
moks_nav:
    LD A,C
    CALL m_is_up
    JR Z,moks_up
    CALL m_is_down
    JR Z,moks_dn
    CALL m_is_left
    JR Z,moks_left
    CALL m_is_right
    JR Z,moks_right
    CP 0x0D
    JR Z,moks_enter
    CP ' '
    JR Z,moks_enter
    XOR A
    RET
moks_up:
    LD A,(m_sel)
    OR A
    JR NZ,moks_u1
    LD A,7
moks_u1:
    DEC A
    LD (m_sel),A
    JR mok_dirty
moks_dn:
    LD A,(m_sel)
    INC A
    CP 7
    JR C,moks_d1
    XOR A
moks_d1:
    LD (m_sel),A
    JR mok_dirty
moks_left:
    LD A,(m_sel)
    LD B,-1
    CALL m_sp_adjust
    JR mok_dirty
moks_right:
    LD A,(m_sel)
    LD B,1
    CALL m_sp_adjust
    JR mok_dirty
moks_enter:
    LD A,(m_sel)
    CP 5
    JR Z,mok_start
    CP 6
    JR Z,mok_to_main
    LD B,1
    CALL m_sp_adjust
    JR mok_dirty
mok_start:
    XOR A
    LD (CFG_NET),A
    LD (CFG_ME),A
    INC A
    LD (CFG_HUMANS),A
    RET
mok_to_main:
    XOR A
    LD (m_screen),A
    LD (m_sel),A
    JP mok_dirty

; --- Multiplayer Hub keys ---
mok_multi:
    LD A,C
    CP 0x1B
    JP Z,mok_to_main
    CP 0x07
    JP Z,mok_to_main
    CALL m_is_up
    JR Z,mokm_up
    CALL m_is_down
    JR Z,mokm_dn
    CP 0x0D
    JR Z,mokm_act
    CP ' '
    JR Z,mokm_act
    XOR A
    RET
mokm_up:
    LD A,(m_sel)
    OR A
    JR NZ,mokm_u1
    LD A,3
mokm_u1:
    DEC A
    LD (m_sel),A
    JP mok_dirty
mokm_dn:
    LD A,(m_sel)
    INC A
    CP 3
    JR C,mokm_d1
    XOR A
mokm_d1:
    LD (m_sel),A
    JP mok_dirty
mokm_act:
    LD A,(m_sel)
    OR A
    JR Z,mokm_host
    CP 1
    JR Z,mokm_join
    JP mok_to_main
mokm_host:
    LD A,(E3D_P_ID+10)
    AND 1 << (CAP_GAME_LINK-24)
    JP Z,mok_dirty
    CALL m_enter_host
    JP mok_dirty
mokm_join:
    LD A,(E3D_P_ID+10)
    AND 1 << (CAP_GAME_LINK-24)
    JP Z,mok_dirty
    CALL m_enter_join
    JP mok_dirty

; --- Host Match Lobby keys ---
; Rows: 0=NAME, 1=ARENA, 2=BOTS, 3=SKILL, 4=FRAGS, 5=TIME, 6=START, 7=BACK
mok_host:
    LD A,C
    CP 0x1B
    JP Z,mokh_back
    CP 0x07
    JP Z,mokh_back
    ; If row 0 (NAME) is selected, handle backspace & printable A-Z/0-9/-
    LD A,(m_sel)
    OR A
    JR NZ,mokh_nav
    LD A,C
    CP 0x08
    JR Z,mokh_name_bs
    CP 0x7F
    JR Z,mokh_name_bs
    CP 'A'
    JR C,mokh_name_num
    CP 'Z'+1
    JR C,mokh_name_add
mokh_name_num:
    CP '0'
    JR C,mokh_nav
    CP '9'+1
    JR C,mokh_name_add
    JR mokh_nav
mokh_name_bs:
    LD HL,m_match_name
    CALL m_str_bs
    CALL m_host_advertise
    JP mok_dirty
mokh_name_add:
    LD HL,m_match_name
    LD B,14
    CALL m_str_append
    CALL m_host_advertise
    JP mok_dirty
mokh_nav:
    LD A,C
    CALL m_is_up
    JR Z,mokh_up
    CALL m_is_down
    JR Z,mokh_dn
    CALL m_is_left
    JR Z,mokh_left
    CALL m_is_right
    JR Z,mokh_right
    CP 0x0D
    JR Z,mokh_enter
    CP ' '
    JR Z,mokh_enter
    XOR A
    RET
mokh_up:
    LD A,(m_sel)
    OR A
    JR NZ,mokh_u1
    LD A,8
mokh_u1:
    DEC A
    LD (m_sel),A
    JP mok_dirty
mokh_dn:
    LD A,(m_sel)
    INC A
    CP 8
    JR C,mokh_d1
    XOR A
mokh_d1:
    LD (m_sel),A
    JP mok_dirty
mokh_left:
    LD A,(m_sel)
    OR A
    JP Z,mok_dirty
    CP 6
    JP NC,mok_dirty
    DEC A                     ; maps host rows 1..5 -> sp_adjust 0..4
    LD B,-1
    CALL m_sp_adjust
    CALL m_host_advertise
    JP mok_dirty
mokh_right:
    LD A,(m_sel)
    OR A
    JP Z,mok_dirty
    CP 6
    JP NC,mok_dirty
    DEC A
    LD B,1
    CALL m_sp_adjust
    CALL m_host_advertise
    JP mok_dirty
mokh_enter:
    LD A,(m_sel)
    CP 6
    JP Z,m_host_start
    CP 7
    JR Z,mokh_back
    OR A
    JP Z,mok_dirty
    DEC A
    LD B,1
    CALL m_sp_adjust
    CALL m_host_advertise
    JP mok_dirty
mokh_back:
    CALL m_net_leave_menu
    LD A,MS_MULTI
    LD (m_screen),A
    XOR A
    LD (m_sel),A
    JP mok_dirty

; --- Join Match keys ---
mok_join:
    LD A,C
    CP 0x1B
    JP Z,mokj_back
    CP 0x07
    JP Z,mokj_back
    CP 0x0D
    JP Z,mokj_enter
    CP 0x08
    JP Z,mokj_bs
    CP 0x7F
    JP Z,mokj_bs
    ; Printable host:port characters: 0-9, '.', ':', '-', A-Z
    CP '.'
    JR Z,mokj_add
    CP ':'
    JR Z,mokj_add
    CP '-'
    JR Z,mokj_add
    CP '0'
    JR C,mokj_nav
    CP '9'+1
    JR C,mokj_add
    CP 'A'
    JR C,mokj_nav
    CP 'Z'+1
    JR C,mokj_add
mokj_nav:
    LD A,C
    CP 0x05
    JR Z,mokj_up
    CP 0x0B
    JR Z,mokj_up
    CP 0x18
    JR Z,mokj_dn
    CP 0x0A
    JR Z,mokj_dn
    XOR A
    RET
mokj_up:
    LD A,(m_dir_cnt)
    OR A
    JR Z,mokj_tog
    LD B,A
    LD A,(m_dir_sel)
    OR A
    JR NZ,mokj_u1
    LD A,B
mokj_u1:
    DEC A
    LD (m_dir_sel),A
    XOR A
    LD (m_sel),A
    JP mok_dirty
mokj_dn:
    LD A,(m_dir_cnt)
    OR A
    JR Z,mokj_tog
    LD B,A
    LD A,(m_dir_sel)
    INC A
    CP B
    JR C,mokj_d1
    XOR A
mokj_d1:
    LD (m_dir_sel),A
    XOR A
    LD (m_sel),A
    JP mok_dirty
mokj_tog:
    LD A,(m_sel)
    XOR 1
    LD (m_sel),A
    JP mok_dirty
mokj_bs:
    LD HL,m_join_addr
    CALL m_str_bs
    XOR A
    LD (m_sel),A
    JP mok_dirty
mokj_add:
    LD HL,m_join_addr
    LD B,26
    CALL m_str_append
    XOR A
    LD (m_sel),A
    JP mok_dirty
mokj_enter:
    LD A,(m_sel)
    CP 1
    JR Z,mokj_back
    CALL m_join_connect_sel
    JP mok_dirty
mokj_back:
    CALL m_net_leave_menu
    LD A,MS_MULTI
    LD (m_screen),A
    LD A,1
    LD (m_sel),A
    JP mok_dirty

; --- Options keys ---
mok_options:
    LD A,C
    CP 0x1B
    JR Z,moko_save_back
    CP 0x07
    JR Z,moko_save_back
    CALL m_is_up
    JR Z,moko_up
    CALL m_is_down
    JR Z,moko_dn
    CALL m_is_left
    JR Z,moko_left
    CALL m_is_right
    JR Z,moko_right
    CP 0x0D
    JR Z,moko_enter
    CP ' '
    JR Z,moko_enter
    XOR A
    RET
moko_up:
    LD A,(m_sel)
    DEC A
    AND 3
    LD (m_sel),A
    JP mok_dirty
moko_dn:
    LD A,(m_sel)
    INC A
    AND 3
    LD (m_sel),A
    JP mok_dirty
moko_left:
    LD A,(m_sel)
    LD B,-1
    CALL m_opt_adjust
    JP mok_dirty
moko_right:
    LD A,(m_sel)
    LD B,1
    CALL m_opt_adjust
    JP mok_dirty
moko_enter:
    LD A,(m_sel)
    CP 3
    JR Z,moko_save_back
    LD B,1
    CALL m_opt_adjust
    JP mok_dirty
moko_save_back:
    CALL fh_cfg_save
    LD A,MS_MAIN
    LD (m_screen),A
    LD A,2                    ; return cursor to OPTIONS
    LD (m_sel),A
    JP mok_dirty

; Key classifiers (Z if matched, preserve A/C)
m_is_up:
    CP 0x0B
    RET Z
    CP 0x05
    RET Z
    CP 'W'
    RET
m_is_down:
    CP 0x0A
    RET Z
    CP 0x18
    RET Z
    CP 'S'
    RET
m_is_left:
    CP 0x08
    RET Z
    CP 0x13
    RET Z
    CP 'A'
    RET Z
    CP '-'
    RET
m_is_right:
    CP 0x09
    RET Z
    CP 0x04
    RET Z
    CP 'D'
    RET Z
    CP '+'
    RET

; ===========================================================================
; Setting Adjusters (A = row index, B = +1 or -1)
; ===========================================================================

m_sp_adjust:
    OR A
    JR Z,msa_arena
    CP 1
    JR Z,msa_bots
    CP 2
    JR Z,msa_diff
    CP 3
    JR Z,msa_frags
    CP 4
    JR Z,msa_time
    RET
msa_arena:
    LD A,(fh_map)
    ADD A,B
    OR A
    JR NZ,msa_a1
    LD A,5
msa_a1:
    CP 6
    JR C,msa_a2
    LD A,1
msa_a2:
    LD (fh_map),A
    RET
msa_bots:
    LD A,(CFG_BOTS)
    ADD A,B
    AND 7                     ; 0..7 wraps cleanly
    LD (CFG_BOTS),A
    RET
msa_diff:
    LD A,(CFG_DIFF)
    ADD A,B
    AND 3                     ; 0..3 wraps cleanly
    LD (CFG_DIFF),A
    RET
msa_frags:
    LD HL,tab_frags
    LD C,7                    ; 7 preset values
    LD A,(CFG_FRAGS)
    CALL m_cycle_preset
    LD (CFG_FRAGS),A
    RET
msa_time:
    LD HL,tab_times
    LD C,6                    ; 6 preset values
    LD A,(CFG_TIME)
    CALL m_cycle_preset
    LD (CFG_TIME),A
    RET

; m_cycle_preset: find A in sorted table HL (length C), step by B (+1 or -1)
; with wrap, return new value in A.
m_cycle_preset:
    PUSH HL                   ; save table base
    LD E,A                    ; E = current value
    LD D,0                    ; D = index
mcp_find:
    LD A,(HL)
    CP E
    JR NC,mcp_found           ; table[D] >= current
    INC HL
    INC D
    LD A,D
    CP C
    JR C,mcp_find
    LD D,C
    DEC D                     ; clamp to last
mcp_found:
    LD A,D
    ADD A,B
    CP 0xFF
    JR NZ,mcp_hi
    LD A,C
    DEC A
    JR mcp_pick
mcp_hi:
    CP C
    JR C,mcp_pick
    XOR A
mcp_pick:
    POP HL
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    RET
m_opt_adjust:
    OR A
    JR Z,moa_mouse
    CP 1
    JR Z,moa_inv
    CP 2
    JR Z,moa_vol
    RET
moa_mouse:
    LD A,(CFG_MOUSE)
    ADD A,B
    OR A
    JR NZ,moa_m1
    LD A,1
moa_m1:
    CP 17
    JR C,moa_m2
    LD A,16
moa_m2:
    LD (CFG_MOUSE),A
    RET
moa_inv:
    LD A,(CFG_INVERT)
    XOR 1
    LD (CFG_INVERT),A
    RET
moa_vol:
    LD A,(CFG_VOL)
    ADD A,B
    CP 0xFF
    JR NZ,moa_v1
    XOR A
moa_v1:
    CP 5
    JR C,moa_v2
    LD A,4
moa_v2:
    LD (CFG_VOL),A
    RET

; ===========================================================================
; Mouse Pointer (X2 Receipt 0xB5) & Hit-Testing
; ===========================================================================

m_ptr_read:
    LD BC,0x779D
    LD A,0xB5
    OUT (C),A
    IN A,(C)                  ; 0xB5
    IN A,(C)                  ; version
    IN A,(C)
    LD (m_mx),A
    IN A,(C)
    LD (m_mx+1),A
    IN A,(C)
    LD (m_my),A
    IN A,(C)
    LD (m_my+1),A
    IN A,(C)                  ; col low
    IN A,(C)                  ; col high
    IN A,(C)                  ; row low
    IN A,(C)                  ; row high
    IN A,(C)
    LD (m_mb),A               ; buttons
    IN A,(C)
    LD (m_wheel),A            ; wheel delta (s8)
    IN A,(C)
    LD (m_pflags),A           ; flags
    ; drain remaining 7 bytes of receipt (shape, hot x/y, w, h)
    LD D,7
mpr_drain:
    IN A,(C)
    DEC D
    JR NZ,mpr_drain
    RET

; m_on_mouse: handle hover, click, wheel -> A = 0 stay, 1 start, 2 quit.
m_on_mouse:
    ; Detect if mouse moved since last frame
    XOR A
    LD (m_moved),A
    LD HL,(m_mx)
    LD DE,(m_mx_prev)
    OR A
    SBC HL,DE
    JR NZ,mom_did_move
    LD HL,(m_my)
    LD DE,(m_my_prev)
    OR A
    SBC HL,DE
    JR Z,mom_chk_click
mom_did_move:
    LD A,1
    LD (m_moved),A
    LD HL,(m_mx)
    LD (m_mx_prev),HL
    LD HL,(m_my)
    LD (m_my_prev),HL
mom_chk_click:
    ; Detect LMB rising edge
    LD A,(m_mb)
    LD B,A
    LD A,(m_mb_prev)
    CPL
    AND B
    AND 1
    LD (m_click),A
    LD A,B
    LD (m_mb_prev),A
    ; Only hit-test if moved or clicked
    LD A,(m_moved)
    LD HL,m_click
    OR (HL)
    RET Z
    LD A,(m_screen)
    OR A
    JR Z,mom_main
    CP MS_SINGLE
    JR Z,mom_single
    CP MS_MULTI
    JP Z,mom_multi
    CP MS_HOST
    JP Z,mom_host
    CP MS_JOIN
    JP Z,mom_join
    JP mom_options

; --- Main menu & Multiplayer Hub mouse hit-test (x: 80..239, buttons y=74+32*i, h=26) ---
mom_main:
    LD D,128
    CALL m_hit_btns
    RET C
    JP mok_main_act

m_hit_btns:
    LD HL,(m_mx)
    LD A,H
    OR A
    JR NZ,mhb_no
    LD A,L
    CP 80
    JR C,mhb_no
    CP 240
    JR NC,mhb_no
    LD A,(m_my)
    SUB 74
    JR C,mhb_no
    CP D
    JR NC,mhb_no
    LD B,A
    AND 31
    CP 26
    JR NC,mhb_no
    LD A,B
    RRCA
    RRCA
    RRCA
    RRCA
    RRCA
    AND 3
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    JR Z,mhb_no
    OR A
    RET
mhb_no:
    XOR A
    SCF
    RET

mom_none:
    XOR A
    RET

; m_mx_lt: CF = 1 if (m_mx) < DE.
m_mx_lt:
    LD HL,(m_mx)
    OR A
    SBC HL,DE
    RET

; --- Single Player mouse hit-test ---
mom_single:
    LD A,(m_my)
    ; Bottom row: y = 184..211
    CP 184
    JR C,moms_top
    CP 212
    JR NC,mom_none
    ; Check x: Start (10..203) vs Back (212..309)
    LD DE,204
    CALL m_mx_lt
    JR C,moms_start_btn
    LD DE,212
    CALL m_mx_lt
    JR C,mom_none
    LD A,6
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    JP mok_to_main
moms_start_btn:
    LD DE,10
    CALL m_mx_lt
    JR C,mom_none
    LD A,5
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    LD A,1                    ; start match!
    RET
moms_top:
    ; Click on preview card (x=10..149, y=28..175) cycles arena
    LD DE,150
    CALL m_mx_lt
    JR NC,moms_rows
    LD A,(m_click)
    OR A
    RET Z
    LD A,(m_my)
    CP 28
    JR C,mom_none
    CP 176
    JR NC,mom_none
    XOR A
    LD B,1
    CALL m_sp_adjust
    JP mok_dirty
moms_rows:
    ; Right panel rows 0..4: x=162..303, y=34 + row*28 (h=24)
    LD DE,162
    CALL m_mx_lt
    JR C,mom_none
    LD A,(m_my)
    SUB 34
    JR C,mom_none
    LD C,A
    LD B,0
moms_div:
    LD A,C
    CP 28
    JR C,moms_rgot
    SUB 28
    LD C,A
    INC B
    LD A,B
    CP 5
    JR C,moms_div
    XOR A
    RET
moms_rgot:
    LD A,C
    CP 24
    JP NC,mom_none
    LD A,B
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    ; Left half of row (< 232) decrements, right half (>= 232) increments
    LD DE,232
    CALL m_mx_lt
    LD B,1
    JR NC,moms_adj
    LD B,-1
moms_adj:
    LD A,(m_sel)
    CALL m_sp_adjust
    JP mok_dirty

; --- Multiplayer Hub mouse hit-test (x: 80..239, 3 buttons y=74, 106, 138, h=26) ---
mom_multi:
    LD D,96
    CALL m_hit_btns
    RET C
    JP mokm_act

; --- Host Match Lobby mouse hit-test ---
mom_host:
    LD A,(m_my)
    CP 188
    JR C,momh_rows
    CP 214
    JP NC,mom_none
    LD DE,204
    CALL m_mx_lt
    JR C,momh_start_btn
    LD DE,212
    CALL m_mx_lt
    JP C,mom_none
    LD A,7
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    JP mokh_back
momh_start_btn:
    LD A,6
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    JP m_host_start
momh_rows:
    SUB 60
    JP C,mom_none
    LD C,A
    LD B,0
momh_div:
    LD A,C
    CP 20
    JR C,momh_got
    SUB 20
    LD C,A
    INC B
    LD A,B
    CP 6
    JR C,momh_div
    XOR A
    RET
momh_got:
    LD A,C
    CP 18
    JP NC,mom_none
    LD A,B
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    LD A,(m_sel)
    OR A
    RET Z
    DEC A
    LD B,1
    LD HL,(m_mx)
    LD DE,180
    OR A
    SBC HL,DE
    JR NC,momh_adj
    LD B,-1
momh_adj:
    CALL m_sp_adjust
    CALL m_host_advertise
    JP mok_dirty

; --- Join Match mouse hit-test ---
mom_join:
    ; Check live discovered rows (y = 42 + i*16, h=14, i < m_dir_cnt)
    LD A,(m_my)
    CP 42
    JR C,momj_btns
    CP 106
    JR NC,momj_btns
    SUB 42
    LD B,A
    AND 15
    CP 14
    JR NC,momj_btns
    LD A,B
    RRCA
    RRCA
    RRCA
    RRCA
    AND 3
    LD B,A
    LD A,(m_dir_cnt)
    CP B
    JR Z,momj_btns
    JR C,momj_btns
    LD A,B
    LD HL,m_dir_sel
    CP (HL)
    JR Z,momj_row_same
    LD (HL),A
    XOR A
    LD (m_sel),A
    LD A,1
    LD (m_dirty),A
momj_row_same:
    LD A,(m_click)
    OR A
    RET Z
    ; Click on discovered game row -> select and connect immediately!
    XOR A
    LD (m_join_addr),A
    LD (m_sel),A
    CALL m_join_connect_sel
    JP mok_dirty
momj_btns:
    LD A,(m_my)
    CP 186
    JP C,mom_none
    CP 212
    JP NC,mom_none
    LD HL,(m_mx)
    LD DE,185
    OR A
    SBC HL,DE
    JR C,momj_conn_btn
    LD A,1
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    JP mokj_back
momj_conn_btn:
    XOR A
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    CALL m_join_connect_sel
    JP mok_dirty

; --- Options mouse hit-test ---
mom_options:
    LD A,(m_my)
    CP 186
    JR C,momo_rows
    CP 214
    JP NC,mom_none
    LD A,3
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    JP moko_save_back
momo_rows:
    SUB 34
    JP C,mom_none
    LD C,A
    LD B,0
momo_div:
    LD A,C
    CP 27
    JR C,momo_rgot
    SUB 27
    LD C,A
    INC B
    LD A,B
    CP 3
    JR C,momo_div
    XOR A
    RET
momo_rgot:
    LD A,C
    CP 24
    JP NC,mom_none
    LD A,B
    CALL m_hover_sel
    LD A,(m_click)
    OR A
    RET Z
    LD HL,(m_mx)
    LD DE,200
    OR A
    SBC HL,DE
    LD B,1
    JR NC,momo_adj
    LD B,-1
momo_adj:
    LD A,(m_sel)
    CALL m_opt_adjust
    JP mok_dirty

m_hover_sel:
    LD HL,m_sel
    CP (HL)
    RET Z
    LD (HL),A
    LD A,1
    LD (m_dirty),A
    RET

; ===========================================================================
; Strings, Tables, and Arena Preview Schematics
; ===========================================================================

str_title:      DB "FRAGHOLD",0
str_sub:        DB "ARENA DEATHMATCH",0
str_hint_main:  DB "ARROWS/MOUSE  ENTER/CLICK  ESC QUIT",0
str_hint_sp:    DB "UP/DOWN SELECT  LEFT/RIGHT CHANGE  1-5 ARENA",0
str_hint_opt:   DB "LEFT/RIGHT CHANGE  ENTER/ESC SAVE + BACK",0

str_hdr_sp:     DB "SINGLE PLAYER",0
str_hdr_mp:     DB "MULTIPLAYER",0
str_hdr_opt:    DB "OPTIONS",0

str_m_sp:       DB "SINGLE PLAYER",0
str_m_mp:       DB "MULTIPLAYER",0
str_m_opt:      DB "OPTIONS",0
str_m_quit:     DB "QUIT",0
tab_main_str:   DW str_m_sp, str_m_mp, str_m_opt, str_m_quit

str_sp_arena:   DB "ARENA",0
str_sp_bots:    DB "BOTS",0
str_sp_diff:    DB "SKILL",0
str_sp_frags:   DB "FRAGS",0
str_sp_time:    DB "TIME",0
tab_sp_lbl:     DW str_sp_arena, str_sp_bots, str_sp_diff, str_sp_frags, str_sp_time

str_d_easy:     DB "EASY",0
str_d_norm:     DB "NORMAL",0
str_d_hard:     DB "HARD",0
str_d_night:    DB "NIGHTMARE",0
tab_diff_str:   DW str_d_easy, str_d_norm, str_d_hard, str_d_night

str_a1_n:       DB "GREYWATCH",0
str_a2_n:       DB "DOCKSIDE",0
str_a3_n:       DB "THE GORGE",0
str_a4_n:       DB "FOUR TOWERS",0
str_a5_n:       DB "CROSSWAYS",0
tab_arena_name: DW str_a1_n, str_a2_n, str_a3_n, str_a4_n, str_a5_n

str_a1_t:       DB "KEEP HALL + WALLED YARD",0
str_a2_t:       DB "CRATES + AIR LIFT SHAFT",0
str_a3_t:       DB "BRIDGES OVER LAVA PIT",0
str_a4_t:       DB "COURTYARD + 4 TOWERS",0
str_a5_t:       DB "LOOPING CORRIDOR HALL",0
tab_arena_tag:  DW str_a1_t, str_a2_t, str_a3_t, str_a4_t, str_a5_t
str_rec_2:      DB "BEST: 2 PLAYERS",0
str_rec_24:     DB "BEST: 2-4 PLAYERS",0
str_rec_4:      DB "BEST: 4 PLAYERS",0
str_rec_46:     DB "BEST: 4-6 PLAYERS",0
tab_arena_rec:  DW str_rec_24, str_rec_2, str_rec_4, str_rec_2, str_rec_46

str_opt_ms:     DB "MOUSE",0
str_opt_inv:    DB "INVERT",0
str_opt_vol:    DB "VOLUME",0
tab_opt_lbl:    DW str_opt_ms, str_opt_inv, str_opt_vol

str_v0:         DB "OFF",0
str_v1:         DB "25",0
str_v2:         DB "50",0
str_v3:         DB "75",0
str_v4:         DB "100",0
tab_vol_str:    DW str_v0, str_v1, str_v2, str_v3, str_v4

str_start:      DB "START MATCH",0
str_back:       DB "BACK",0
str_save_back:  DB "SAVE + BACK",0
str_none:       DB "NONE",0
str_off:        DB "OFF",0
str_on:         DB "ON",0

str_mp_1:       DB "GAME LINK ARENA",0
str_mp_2:       DB "2-4 PLAYERS IN LOCKSTEP OVER GAME LINK",0
str_mp_host:    DB "HOST MATCH",0
str_mp_join:    DB "JOIN MATCH",0
tab_mp_str:     DW str_mp_host, str_mp_join, str_back
str_mp_ready:   DB "GAME LINK: READY",0
str_mp_nolink:  DB "GAME LINK NOT AVAILABLE",0
str_hdr_host:   DB "HOST MATCH",0
str_hdr_join:   DB "JOIN MATCH",0
str_addr_lbl:   DB "ADDRESS:",0
str_ply_lbl:    DB "PLAYERS:",0
str_host_you:   DB "(YOU ARE HOST)",0
str_hl_name:    DB "MATCH NAME",0
tab_host_lbl:   DW str_hl_name, str_sp_arena, str_sp_bots, str_sp_diff, str_sp_frags, str_sp_time
str_join_live:  DB "LIVE GAMES ON NETWORK:",0
str_join_scan:  DB "SEARCHING NETWORK FOR GAMES...",0
str_join_prompt: DB "OR TYPE HOST ADDRESS (HOST:PORT):",0
str_join_idle:  DB "SELECT A LIVE GAME OR TYPE HOST:PORT",0
str_join_wait:  DB "CONNECTING TO HOST...",0
str_join_ok:    DB "CONNECTED - WAITING FOR HOST TO START",0
str_join_hint1: DB "START HOST ON ANOTHER EMULATOR OR TYPE BELOW.",0
str_join_hint2: DB "USE BACKSPACE TO EDIT, ESC TO GO BACK.",0
str_connect:    DB "CONNECT",0
str_game_id:    DB "FRAGHOLD",0

str_keys_hdr:   DB "CONTROLS:",0
str_keys_1:     DB "WASD: MOVE    SPACE: JUMP    C/CTRL: CROUCH",0
str_keys_2:     DB "MOUSE OR ARROWS: LOOK/TURN   LMB: FIRE",0
str_keys_3:     DB "RMB/WHEEL/1-6: WEAPON        EDIT: QUIT",0

tab_frags:      DB 0, 5, 10, 15, 20, 30, 50
tab_times:      DB 0, 3, 5, 10, 15, 20

; Arena schematic previews inside 120 x 94 canvas: (dx, dy, w, h, col), 0xFF end.
tab_preview:    DW prev_keep, prev_dock, prev_gorge, prev_towers, prev_cross

; 1. Greywatch Keep: stone hall, north gallery, west tower, gate, south yard
prev_keep:
    DB 34, 8, 56, 44, MC_STONE       ; hall outer
    DB 38,12, 48, 36, MC_LSTONE      ; hall floor
    DB 38,12, 48, 12, MC_AMBER       ; north gallery
    DB 14,16, 20, 28, MC_STONE       ; west tower
    DB 18,20, 12, 20, MC_LSTONE
    DB 34,24,  4,  8, MC_GOLD        ; door + vent
    DB 54,52, 16, 10, MC_RED         ; gate passage
    DB 26,62, 72, 26, MC_STONE       ; south yard wall
    DB 30,66, 64, 18, MC_BLUE        ; open yard
    DB 44,36,  4,  4, MC_GOLD        ; spawns
    DB 74,16,  4,  4, MC_GOLD
    DB 22,28,  4,  4, MC_GOLD
    DB 48,74,  4,  4, MC_GOLD
    DB 0xFF

; 2. Dockside Store: crate floor, east mezzanine, cyan air lift, south ramp, dock
prev_dock:
    DB  8,12, 86, 70, MC_STONE       ; main warehouse
    DB 12,16, 78, 62, MC_LSTONE
    DB 50,16, 40, 62, MC_BTN         ; east mezzanine
    DB 62,38, 12, 14, MC_CYAN        ; air lift shaft
    DB 20,26, 12, 12, MC_AMBER       ; crate stacks
    DB 26,52, 14, 10, MC_AMBER
    DB 12,68, 42,  8, MC_RED         ; south ramp
    DB 94,24, 18, 46, MC_STONE       ; east loading dock
    DB 98,28, 10, 38, MC_LSTONE
    DB 16,20,  4,  4, MC_GOLD        ; spawns
    DB 78,20,  4,  4, MC_GOLD
    DB 100,44, 4,  4, MC_GOLD
    DB 0xFF

; 3. The Gorge: deep pit, west/east ledges, low & high bridges, south cavern
prev_gorge:
    DB  8, 8,104, 78, MC_STONE       ; cavern walls
    DB 28,12, 64, 52, MC_BG          ; deep pit
    DB 34,18, 52, 40, MC_RED         ; pit hazard glow
    DB 12,12, 16, 52, MC_LSTONE      ; west ledge
    DB 92,12, 16, 52, MC_LSTONE      ; east ledge
    DB 28,22, 64,  8, MC_AMBER       ; high bridge
    DB 28,44, 64, 10, MC_LSTONE      ; low bridge
    DB 12,64, 96, 18, MC_LSTONE      ; south cavern
    DB 54,54, 12,  8, MC_GOLD        ; central island
    DB 16,18,  4,  4, MC_CYAN        ; spawns
    DB 98,18,  4,  4, MC_CYAN
    DB 20,72,  4,  4, MC_CYAN
    DB 94,72,  4,  4, MC_CYAN
    DB 0xFF

; 4. Four Towers: courtyard, 4 corner towers, north wall-walk, central dais, barracks
prev_towers:
    DB 18, 8, 84, 60, MC_STONE       ; courtyard wall
    DB 22,12, 76, 52, MC_BLUE        ; open courtyard
    DB 18, 8, 20, 18, MC_LSTONE      ; NW tower
    DB 82, 8, 20, 18, MC_LSTONE      ; NE tower
    DB 18,50, 20, 18, MC_LSTONE      ; SW tower
    DB 82,50, 20, 18, MC_AMBER       ; SE rocket-jump tower
    DB 38,10, 44,  8, MC_AMBER       ; north wall-walk
    DB 50,30, 20, 16, MC_LSTONE      ; central dais
    DB 40,68, 40, 20, MC_STONE       ; south barracks
    DB 44,72, 32, 12, MC_LSTONE
    DB 58,20,  4,  4, MC_GOLD        ; spawns
    DB 58,56,  4,  4, MC_GOLD
    DB 58,76,  4,  4, MC_GOLD
    DB 0xFF

; 5. Crossways: central hall, 4 cardinal rooms, looping outer corridors
prev_cross:
    DB 44,32, 32, 30, MC_LSTONE      ; central hall
    DB 52, 8, 16, 24, MC_STONE       ; north corridor + room
    DB 48, 6, 24, 14, MC_LSTONE
    DB 52,62, 16, 24, MC_STONE       ; south corridor + room
    DB 48,74, 24, 14, MC_LSTONE
    DB 14,38, 30, 18, MC_AMBER       ; raised west room
    DB 76,38, 30, 18, MC_BLUE        ; sunk east room
    DB 72,10, 28,  6, MC_GREEN       ; NE outer loop
    DB 94,10,  6, 30, MC_GREEN
    DB 20,78, 28,  6, MC_GREEN       ; SW outer loop
    DB 20,56,  6, 28, MC_GREEN
    DB 58,10,  4,  4, MC_GOLD        ; spawns
    DB 58,80,  4,  4, MC_GOLD
    DB 20,44,  4,  4, MC_GOLD
    DB 96,44,  4,  4, MC_GOLD
    DB 0xFF

; ===========================================================================
; Menu State & Buffers (in STATE 0x6300..0x65FF, zeroed at startup and freed
; when fh_setup clears STATE for the match)
; ===========================================================================

M_BSS_START     EQU STATE
m_screen        EQU M_BSS_START+0
m_sel           EQU M_BSS_START+1
m_dirty         EQU M_BSS_START+2
m_drawn         EQU M_BSS_START+3
m_old_pflags    EQU M_BSS_START+4
m_pflags        EQU M_BSS_START+5
m_mx            EQU M_BSS_START+6
m_my            EQU M_BSS_START+8
m_mx_prev       EQU M_BSS_START+10
m_my_prev       EQU M_BSS_START+12
m_mb            EQU M_BSS_START+14
m_mb_prev       EQU M_BSS_START+15
m_wheel         EQU M_BSS_START+16
m_moved         EQU M_BSS_START+17
m_click         EQU M_BSS_START+18
m_scale         EQU M_BSS_START+19
m_paper         EQU M_BSS_START+20
m_ink           EQU M_BSS_START+21
m_val_ink       EQU M_BSS_START+22
m_tmp           EQU M_BSS_START+23
m_rx            EQU M_BSS_START+24
m_ry            EQU M_BSS_START+26
m_rw            EQU M_BSS_START+28
m_rh            EQU M_BSS_START+30
m_rc            EQU M_BSS_START+32
m_bx            EQU M_BSS_START+33
m_by            EQU M_BSS_START+35
m_bw            EQU M_BSS_START+37
m_bh            EQU M_BSS_START+39
m_cmd           EQU M_BSS_START+41      ; 24 bytes
m_numbuf        EQU M_BSS_START+65      ; 8 bytes
m_gl_status     EQU M_BSS_START+73
m_gl_me         EQU M_BSS_START+74
m_gl_cnt        EQU M_BSS_START+75
m_gl_mask       EQU M_BSS_START+76
m_gl_prev_cnt   EQU M_BSS_START+77
m_gl_prev_st    EQU M_BSS_START+78
m_join_sent     EQU M_BSS_START+79
m_dir_cnt       EQU M_BSS_START+80
m_dir_sel       EQU M_BSS_START+81
m_dir_tot       EQU M_BSS_START+82
m_dir_idx       EQU M_BSS_START+83
m_dir_tick      EQU M_BSS_START+84
m_dir_sig       EQU M_BSS_START+85      ; 2 bytes
m_dir_tmp       EQU M_BSS_START+87      ; 4 bytes
m_dir_buf       EQU M_BSS_START+91      ; 256 bytes
m_host_addr     EQU M_BSS_START+347     ; 34 bytes
m_join_addr     EQU M_BSS_START+381     ; 34 bytes
m_msgbuf        EQU M_BSS_START+415     ; 64 bytes
m_cfg_fcb       EQU M_BSS_START+479     ; 36 bytes
m_cfg_buf       EQU M_BSS_START+515     ; 128 bytes
M_BSS_END       EQU M_BSS_START+643
; ===========================================================================
; Game Link Lobby Helpers (Host / Join / Poll / Start Packet)
; ===========================================================================

m_enter_host:
    ; Set input-only lockstep mode (0x0C, 1) and host local session (0x0B, 0)
    LD BC,GL_CTRL
    LD A,12
    OUT (C),A
    LD BC,GL_DATA
    LD A,1
    OUT (C),A
    LD BC,GL_CTRL
    LD A,11
    OUT (C),A
    LD BC,GL_DATA
    XOR A
    OUT (C),A
    ; Read local host address via GET_ADDR (0x0A)
    LD BC,GL_CTRL
    LD A,10
    OUT (C),A
    LD BC,GL_DATA
    IN A,(C)
    CP 32
    JR C,meh_len
    LD A,31
meh_len:
    LD HL,m_host_addr
    OR A
    JR Z,meh_end
    LD D,A
meh_rd:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,meh_rd
meh_end:
    LD (HL),0
    LD A,0xFF
    LD (m_gl_prev_cnt),A
    LD (m_gl_prev_st),A
    LD A,MS_HOST
    LD (m_screen),A
    LD A,1                    ; start highlight on ARENA row
    LD (m_sel),A
    JP m_host_advertise

m_enter_join:
    LD BC,GL_CTRL
    LD A,12
    OUT (C),A
    LD BC,GL_DATA
    LD A,1
    OUT (C),A
    XOR A
    LD (m_join_sent),A
    LD (m_gl_status),A
    LD (m_dir_cnt),A
    LD (m_dir_sel),A
    LD (m_dir_tick),A
    LD HL,0xFFFF
    LD (m_dir_sig),HL
    LD A,0xFF
    LD (m_gl_prev_cnt),A
    LD (m_gl_prev_st),A
    LD A,MS_JOIN
    LD (m_screen),A
    XOR A
    LD (m_sel),A
    JP m_dir_refresh

; Connect to manual address if typed, otherwise selected live discovered game.
m_join_connect_sel:
    LD A,(m_join_addr)
    OR A
    JR NZ,m_join_connect
    LD A,(m_dir_cnt)
    OR A
    RET Z
    LD A,(m_dir_sel)
    CALL m_dir_slot_ix
    PUSH IX
    POP HL
    LD DE,32
    ADD HL,DE
    LD DE,m_join_addr
    LD B,31
    CALL m_copy_z_cap
    JR m_join_connect

m_join_connect:
    ; Compute length of m_join_addr
    LD HL,m_join_addr
    LD D,0
mjc_len:
    LD A,(HL)
    OR A
    JR Z,mjc_go
    INC HL
    INC D
    LD A,D
    CP 32
    JR C,mjc_len
mjc_go:
    LD A,D
    OR A
    RET Z
    LD BC,GL_CTRL
    LD A,11                   ; CmdJoinAddr
    OUT (C),A
    LD BC,GL_DATA
    LD A,D
    OUT (C),A
    LD HL,m_join_addr
mjc_tx:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,mjc_tx
    LD A,1
    LD (m_join_sent),A
    RET

m_net_leave_menu:
    LD BC,GL_CTRL
    LD A,13                   ; CmdSetMeta (clear advertisement)
    OUT (C),A
    LD BC,GL_DATA
    XOR A
    OUT (C),A
    LD BC,GL_CTRL
    LD A,2                    ; CmdLeave
    OUT (C),A
    XOR A
    LD (m_join_sent),A
    LD (m_gl_status),A
    LD (CFG_NET),A
    RET

; Advertise this hosted FRAGHOLD match via CmdSetMeta (13):
; [maxPlayers=4, "FRAGHOLD", 0, arenaName, 0, m_match_name, 0]
m_host_advertise:
    LD DE,m_msgbuf
    LD A,4
    LD (DE),A
    INC DE
    LD HL,str_game_id
    LD B,12
    CALL m_copy_z_cap
    PUSH DE
    LD A,(fh_map)
    DEC A
    LD HL,tab_arena_name
    CALL m_tab_ptr
    POP DE
    LD B,18
    CALL m_copy_z_cap
    LD HL,m_match_name
    LD B,16
    CALL m_copy_z_cap
    ; Total length = DE - m_msgbuf (capped at 60)
    EX DE,HL
    LD DE,m_msgbuf
    OR A
    SBC HL,DE
    LD A,L
    CP 61
    JR C,mha_len
    LD A,60
mha_len:
    OR A
    RET Z
    LD D,A
    LD BC,GL_CTRL
    LD A,13                   ; CmdSetMeta
    OUT (C),A
    LD BC,GL_DATA
    LD A,D
    OUT (C),A
    LD HL,m_msgbuf
mha_tx:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,mha_tx
    RET

; Copy NUL-terminated string from HL into DE, max B bytes, always writing NUL.
; Advances DE past the NUL byte.
m_copy_z_cap:
    LD A,(HL)
    OR A
    JR Z,mcz_end
    LD (DE),A
    INC HL
    INC DE
    DJNZ m_copy_z_cap
mcz_end:
    XOR A
    LD (DE),A
    INC DE
    RET

; Compute IX = m_dir_buf + A * 64 (A = 0..3).
m_dir_slot_ix:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,m_dir_buf
    ADD HL,DE
    PUSH HL
    POP IX
    RET

; Read length-prefixed ASCII string from GL_DATA into HL (max B chars + NUL),
; draining any excess bytes past B from GL_DATA.
m_gl_read_str:
    PUSH BC
    LD BC,GL_DATA
    IN A,(C)
    POP BC
    LD D,A                    ; D = remaining wire bytes
    LD E,B                    ; E = remaining dest capacity
mgrs_lp:
    LD A,D
    OR A
    JR Z,mgrs_done
    PUSH BC
    LD BC,GL_DATA
    IN A,(C)
    POP BC
    DEC D
    LD C,A
    LD A,E
    OR A
    JR Z,mgrs_lp              ; dest full, drain wire byte
    LD (HL),C
    INC HL
    DEC E
    JR mgrs_lp
mgrs_done:
    LD (HL),0
    RET

; Compare NUL-terminated strings at HL and DE; Z if equal.
m_streq:
    LD A,(DE)
    CP (HL)
    RET NZ
    OR A
    RET Z
    INC HL
    INC DE
    JR m_streq

; Refresh live FRAGHOLD games from ExpansionGameLink directory (CmdDirList/CmdDirEntry).
m_dir_refresh:
    LD BC,GL_CTRL
    LD A,14                   ; CmdDirList
    OUT (C),A
    LD BC,GL_DATA
    IN A,(C)
    LD (m_dir_tot),A
    XOR A
    LD (m_dir_cnt),A
    LD (m_dir_idx),A
mdr_loop:
    LD A,(m_dir_cnt)
    CP 4
    JP NC,mdr_finish
    LD HL,m_dir_tot
    LD A,(m_dir_idx)
    CP (HL)
    JP NC,mdr_finish
    ; Query entry index A via CmdDirEntry (15)
    LD BC,GL_CTRL
    LD A,15
    OUT (C),A
    LD BC,GL_DATA
    LD A,(m_dir_idx)
    OUT (C),A
    IN A,(C)                  ; flags
    BIT 0,A
    JP Z,mdr_next
    IN A,(C)
    LD (m_dir_tmp+0),A        ; players
    IN A,(C)
    LD (m_dir_tmp+1),A        ; maxPlayers
    IN A,(C)
    LD (m_dir_tmp+2),A        ; pingLo
    IN A,(C)
    LD (m_dir_tmp+3),A        ; pingHi
    ; Read game id into m_msgbuf and check == "FRAGHOLD"
    LD HL,m_msgbuf
    LD B,16
    CALL m_gl_read_str
    LD HL,m_msgbuf
    LD DE,str_game_id
    CALL m_streq
    JP NZ,mdr_next
    ; Store into slot m_dir_cnt
    LD A,(m_dir_cnt)
    CALL m_dir_slot_ix
    LD A,(m_dir_tmp+0)
    LD (IX+0),A
    LD A,(m_dir_tmp+1)
    LD (IX+1),A
    LD A,(m_dir_tmp+2)
    LD (IX+2),A
    LD A,(m_dir_tmp+3)
    LD (IX+3),A
    ; Map -> IX+18 (max 13)
    PUSH IX
    POP HL
    LD DE,18
    ADD HL,DE
    LD B,13
    CALL m_gl_read_str
    ; Name -> IX+4 (max 13)
    PUSH IX
    POP HL
    LD DE,4
    ADD HL,DE
    LD B,13
    CALL m_gl_read_str
    LD A,(IX+4)
    OR A
    JR NZ,mdr_has_name
    PUSH IX
    POP DE
    INC DE
    INC DE
    INC DE
    INC DE
    LD HL,str_game_id
    LD B,13
    CALL m_copy_z_cap
mdr_has_name:
    ; Addr -> IX+32 (max 31)
    PUSH IX
    POP HL
    LD DE,32
    ADD HL,DE
    LD B,31
    CALL m_gl_read_str
    LD HL,m_dir_cnt
    INC (HL)
mdr_next:
    LD HL,m_dir_idx
    INC (HL)
    JP mdr_loop
mdr_finish:
    ; Clamp m_dir_sel
    LD A,(m_dir_cnt)
    OR A
    JR NZ,mdr_clamp
    LD (m_dir_sel),A
    JR mdr_sig
mdr_clamp:
    LD B,A
    LD A,(m_dir_sel)
    CP B
    JR C,mdr_sig
    LD A,B
    DEC A
    LD (m_dir_sel),A
mdr_sig:
    ; Compute 16-bit signature over (m_dir_cnt, active slots) to trigger redraw only on change
    LD A,(m_dir_cnt)
    LD L,A
    LD H,0
    OR A
    JR Z,mdr_sig_cmp
    LD B,A                    ; B = slot count
    LD DE,m_dir_buf
mdr_sig_slot:
    PUSH BC
    LD B,64
mdr_sig_b:
    LD A,(DE)
    INC DE
    ADD A,L
    LD L,A
    JR NC,mdr_sig_nc
    INC H
mdr_sig_nc:
    LD A,H
    XOR L
    LD H,A
    DJNZ mdr_sig_b
    POP BC
    DJNZ mdr_sig_slot
mdr_sig_cmp:
    LD DE,(m_dir_sig)
    OR A
    PUSH HL
    SBC HL,DE
    POP HL
    RET Z
    LD (m_dir_sig),HL
    LD A,1
    LD (m_dirty),A
    RET

m_host_start:
    ; Refresh INFO so m_gl_me and m_gl_cnt are current
    CALL m_gl_read_info
    LD A,(m_gl_cnt)
    OR A
    JR NZ,mhs_h1
    LD A,1
mhs_h1:
    CP 5
    JR C,mhs_h2
    LD A,4
mhs_h2:
    LD (CFG_HUMANS),A
    LD A,(m_gl_me)
    AND 3
    LD (CFG_ME),A
    LD A,1
    LD (CFG_NET),A
    ; Build 12-byte start packet: "FHM1", arena, bots, diff, frags, time, humans, seed_lo, seed_hi
    LD HL,m_msgbuf
    LD (HL),'F'
    INC HL
    LD (HL),'H'
    INC HL
    LD (HL),'M'
    INC HL
    LD (HL),'1'
    INC HL
    LD A,(fh_map)
    LD (HL),A
    INC HL
    LD A,(CFG_BOTS)
    LD (HL),A
    INC HL
    LD A,(CFG_DIFF)
    LD (HL),A
    INC HL
    LD A,(CFG_FRAGS)
    LD (HL),A
    INC HL
    LD A,(CFG_TIME)
    LD (HL),A
    INC HL
    LD A,(CFG_HUMANS)
    LD (HL),A
    INC HL
    LD DE,(CFG_SEED)
    LD (HL),E
    INC HL
    LD (HL),D
    ; Broadcast via CmdSendMsg (8)
    LD BC,GL_CTRL
    LD A,8
    OUT (C),A
    LD BC,GL_DATA
    LD A,12
    OUT (C),A
    LD HL,m_msgbuf
    LD D,12
mhs_tx:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,mhs_tx
    LD A,1                    ; start match!
    RET

m_gl_read_info:
    LD BC,GL_CTRL
    LD A,3                    ; CmdInfo
    OUT (C),A
    LD BC,GL_DATA
    IN A,(C)
    LD (m_gl_status),A
    IN A,(C)
    LD (m_gl_me),A
    IN A,(C)
    LD (m_gl_cnt),A
    IN A,(C)
    LD (m_gl_mask),A
    IN A,(C)                  ; discard frame0..frame3
    IN A,(C)
    IN A,(C)
    IN A,(C)
    RET

; m_net_poll: called every menu frame; updates lobby count/status and checks
; for host's FHM1 match-start packet on MS_JOIN. Returns A = 1 to start match.
m_net_poll:
    LD A,(m_screen)
    CP MS_HOST
    JR Z,mnp_run
    CP MS_JOIN
    JR Z,mnp_run
    XOR A
    RET
mnp_run:
    CALL m_gl_read_info
    ; Check if player count or joined bit changed -> trigger redraw
    LD A,(m_gl_cnt)
    LD HL,m_gl_prev_cnt
    CP (HL)
    JR Z,mnp_chk_st
    LD (HL),A
    LD A,1
    LD (m_dirty),A
mnp_chk_st:
    LD A,(m_gl_status)
    AND 2
    LD HL,m_gl_prev_st
    CP (HL)
    JR Z,mnp_chk_msg
    LD (HL),A
    LD A,1
    LD (m_dirty),A
mnp_chk_msg:
    LD A,(m_screen)
    CP MS_JOIN
    JP NZ,mnp_stay
    ; Periodically refresh live directory while not yet connected on Join screen
    LD A,(m_gl_status)
    AND 2
    JR NZ,mnp_chk_pkt
    LD HL,m_dir_tick
    INC (HL)
    LD A,(HL)
    AND 15
    CALL Z,m_dir_refresh
mnp_chk_pkt:
    LD A,(m_gl_status)
    AND 4                     ; MSG_READY?
    JP Z,mnp_stay
    ; Pop lobby message via CmdRecvMsg (9)
    LD BC,GL_CTRL
    LD A,9
    OUT (C),A
    LD BC,GL_DATA
    IN A,(C)                  ; sender
    IN A,(C)                  ; len
    LD D,A
    OR A
    JR Z,mnp_stay
    LD HL,m_msgbuf
    LD E,0
mnp_rd:
    IN A,(C)
    LD (HL),A
    INC HL
    INC E
    DEC D
    JR NZ,mnp_rd
    LD A,E
    CP 12
    JR C,mnp_stay
    LD HL,m_msgbuf
    LD A,(HL)
    CP 'F'
    JR NZ,mnp_stay
    INC HL
    LD A,(HL)
    CP 'H'
    JR NZ,mnp_stay
    INC HL
    LD A,(HL)
    CP 'M'
    JR NZ,mnp_stay
    INC HL
    LD A,(HL)
    CP '1'
    JR NZ,mnp_stay
    ; Apply match config from host and launch!
    INC HL
    LD A,(HL)
    LD (fh_map),A
    INC HL
    LD A,(HL)
    LD (CFG_BOTS),A
    INC HL
    LD A,(HL)
    LD (CFG_DIFF),A
    INC HL
    LD A,(HL)
    LD (CFG_FRAGS),A
    INC HL
    LD A,(HL)
    LD (CFG_TIME),A
    INC HL
    LD A,(HL)
    LD (CFG_HUMANS),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (CFG_SEED),DE
    LD A,(m_gl_me)
    AND 3
    LD (CFG_ME),A
    LD A,1
    LD (CFG_NET),A
    RET                       ; A = 1 -> fm_do_start!
mnp_stay:
    XOR A
    RET

; m_str_bs: delete last character from 0-terminated string at HL.
m_str_bs:
    LD A,(HL)
    OR A
    RET Z
msb_scan:
    INC HL
    LD A,(HL)
    OR A
    JR NZ,msb_scan
    DEC HL
    LD (HL),0
    RET

; m_str_append: append char C to 0-terminated string at HL if length < B.
m_str_append:
    LD D,0
msa_scan:
    LD A,(HL)
    OR A
    JR Z,msa_at
    INC HL
    INC D
    LD A,D
    CP B
    JR C,msa_scan
    RET
msa_at:
    LD (HL),C
    INC HL
    LD (HL),0
    RET

m_match_name:   DB "FRAGHOLD",0,0,0,0,0,0,0,0
m_cfg_name:     DB 0,"FRAGHOLDCFG"
fh_said_nolevel: DB "FRAGHOLD: no arena here (GREYKEEP.W3D ... CROSSWAY.W3D).",13,10,'$'
fh_said_machine: DB "FRAGHOLD needs the full workstation.",13,10,'$'
fh_said_busy:    DB "FRAGHOLD: a side process holds a compute unit; stop it first (PS, KILL).",13,10,'$'
fh_said_tpa:     DB "FRAGHOLD needs the TPA up to A3FF.",13,10,'$'

; fh_checks: FRAGHOLD's start (fh_start jumps here, on the shell's stack).
; Back to the shell, saying why, when the system's BDOS entry (0006) is below
; A400h (both CP/M 2.9 and CP/M 3.9 provide at least 0100h-A3FFh), when this
; is not the full workstation, or when a side process holds a compute unit;
; else saves e3d_job2_image to JOB_PAGE, switches to STACK (below 0x8000),
; zeroes menu BSS in STATE, and jumps on to fh_started.
fh_checks:
    LD HL,(6)
    LD DE,0xA400
    OR A
    SBC HL,DE
    LD DE,fh_said_tpa
    JP C,fh_say
    JP fh_keep_job            ; e3d_job2_image to JOB_PAGE, stackless; back on STACK
fh_kept:
    LD HL,M_BSS_START
    LD DE,M_BSS_START+1
    LD BC,M_BSS_END-M_BSS_START-1
    LD (HL),0
    LDIR
    LD A,2
    LD (m_scale),A
    LD A,5
    LD (m_ink),A
    LD A,6
    LD (m_val_ink),A
    LD A,0xFF
    LD (m_gl_prev_cnt),A
    LD (m_gl_prev_st),A
    LD HL,0xFFFF
    LD (m_dir_sig),HL
    LD HL,m_cfg_name
    LD DE,m_cfg_fcb
    LD BC,12
    LDIR
    CALL e3d_probe
    JP C,fh_not_here
    CALL e3d_units_free
    LD DE,fh_said_busy
    JP C,fh_say
    JP fh_started

fh_menu_end:
