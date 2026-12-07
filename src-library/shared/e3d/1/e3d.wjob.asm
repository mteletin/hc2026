; ===========================================================================
; e3d.wjob.asm -- 3D Engine World Mode side-Z80 compute unit renderer
;
; Runs on all 16 compute units in parallel (unitOrd 0..15).
; Each unit renders a 20px-wide vertical strip (10 column rays x 2px wide)
; directly from Level Store Page 0 (World Ring Directory, mapped in Slot 1
; at 0x4000) and Level Store Pages 16..207 (16x16x32 chunk pages, mapped
; dynamically in Slot 2 at 0x8000), overlays depth-tested remote players,
; and emits a coalesced X2SpanProgram (SKY + FLAT + SPAN) into 0xC000.
; Unarrived chunks (slot page 0xFF) draw cleanly as horizon fog (0xDC).
; Provenance: house code (hc2000-emu), hc2000-open-world.
; ===========================================================================

WJ_ID          EQU 0xE7
WJ_PORT_W1     EQU 0x37       ; Slot 1 (0x4000) store window port
WJ_PORT_W2     EQU 0x57       ; Slot 2 (0x8000) store window port
WJ_DIR         EQU 0x4000     ; Page 0 mapped here
WJ_DIR_CX      EQU 0x4004     ; s16 ringCenterCx
WJ_DIR_CZ      EQU 0x4006     ; s16 ringCenterCz
WJ_DIR_RING    EQU 0x4100     ; 81 * [storePage, flags]
WJ_DIR_PLAYERS EQU 0x4200     ; 8 * 32-byte player records
WJ_DIR_MATS    EQU 0x4300     ; 16 * 4-byte [top, ns, ew, cave]

WJ_CHUNK       EQU 0x8000     ; Current chunk mapped here
WJ_CH_HMAP     EQU 0xA000     ; 256-byte HeightMap
WJ_CH_TOP      EQU 0xA100     ; 256-byte TopBlock
WJ_CH_LIGHT    EQU 0xA200     ; 256-byte LightMap
WJ_CH_CAVE     EQU 0xA300     ; 256-byte CaveRoof

WJ_STRIP       EQU 0x2000     ; 10 columns x 256-byte stride (0x2000..0x29FF)
WJ_DEPTH       EQU 0x2A00     ; 10-byte nearest solid step per column
WJ_VAR         EQU 0x2B00     ; Working variables
WJ_RX          EQU WJ_VAR+0x00 ; 73-byte received mail frame
WJ_CAMX8       EQU WJ_VAR+0x50 ; s16
WJ_CAMY8       EQU WJ_VAR+0x52 ; s16
WJ_CAMZ8       EQU WJ_VAR+0x54 ; s16
WJ_UNIT        EQU WJ_VAR+0x56 ; u8 0..15
WJ_YAW         EQU WJ_VAR+0x57 ; u8
WJ_PITCH       EQU WJ_VAR+0x58 ; s8
WJ_FLAGS       EQU WJ_VAR+0x59 ; u8
WJ_TGTX        EQU WJ_VAR+0x5A ; s16
WJ_TGTY        EQU WJ_VAR+0x5C ; s16
WJ_TGTZ        EQU WJ_VAR+0x5E ; s16
WJ_FWDX        EQU WJ_VAR+0x60 ; s16 (-128..+128)
WJ_FWDZ        EQU WJ_VAR+0x62 ; s16 (-128..+128)
WJ_RGX         EQU WJ_VAR+0x64 ; s16
WJ_RGZ         EQU WJ_VAR+0x66 ; s16
WJ_HORIZ       EQU WJ_VAR+0x68 ; u8 horizon screen row (24..216)
WJ_CURPAGE     EQU WJ_VAR+0x69 ; u8 currently mapped Slot 2 store page
WJ_COL         EQU WJ_VAR+0x6A ; u8 column 0..9
WJ_STRIPX      EQU WJ_VAR+0x6B ; u16 unitOrd * 20
WJ_STEPX       EQU WJ_VAR+0x6D ; s16 ray step X (8.8)
WJ_STEPZ       EQU WJ_VAR+0x6F ; s16 ray step Z (8.8)
WJ_FX          EQU WJ_VAR+0x71 ; u8 fractional X
WJ_BX          EQU WJ_VAR+0x72 ; s16 integer block X
WJ_FZ          EQU WJ_VAR+0x74 ; u8 fractional Z
WJ_BZ          EQU WJ_VAR+0x75 ; s16 integer block Z
WJ_PB_X        EQU WJ_VAR+0x77 ; s16 previous block X
WJ_PB_Z        EQU WJ_VAR+0x79 ; s16 previous block Z
WJ_OPENTOP     EQU WJ_VAR+0x7B ; u8
WJ_OPENBOT     EQU WJ_VAR+0x7C ; u8 (exclusive, 0..240)
WJ_PREVH       EQU WJ_VAR+0x7D ; u8
WJ_STEP        EQU WJ_VAR+0x7E ; u8 1..84
WJ_SCALE       EQU WJ_VAR+0x7F ; u16 current projection scale
WJ_NSFACE      EQU WJ_VAR+0x81 ; u8 1=N/S face, 0=E/W face
WJ_FOG         EQU WJ_VAR+0x82 ; u8 distance fog shade (0..10)
WJ_COLIDX      EQU WJ_VAR+0x83 ; u8 lz*16 + lx
WJ_COLH        EQU WJ_VAR+0x84 ; u8
WJ_TOPMAT      EQU WJ_VAR+0x85 ; u8
WJ_COLLGT      EQU WJ_VAR+0x86 ; u8
WJ_CAVE        EQU WJ_VAR+0x87 ; u8
WJ_RCX         EQU WJ_VAR+0x88 ; s16 ringCenterCx
WJ_RCZ         EQU WJ_VAR+0x8A ; s16 ringCenterCz
WJ_EYEY        EQU WJ_VAR+0x8C ; s8 eye block Y (0..31)
WJ_COLBASE     EQU WJ_VAR+0x8D ; u16 column voxel base pointer in Slot 2
WJ_YTOP        EQU WJ_VAR+0x8F ; u8
WJ_YBOT        EQU WJ_VAR+0x90 ; u8
WJ_CEIL_B      EQU WJ_VAR+0x91 ; u8
WJ_FLOOR_Y     EQU WJ_VAR+0x92 ; u8
WJ_FLOOR_M     EQU WJ_VAR+0x93 ; u8
WJ_CEIL_M      EQU WJ_VAR+0x94 ; u8
WJ_TMP1        EQU WJ_VAR+0x95 ; u16
WJ_TMP2        EQU WJ_VAR+0x97 ; u16
WJ_SPPTR       EQU WJ_VAR+0x99 ; u16 span program write ptr
WJ_SPMODE      EQU WJ_VAR+0x9B ; u8 0=none, 1=FLAT, 2=SKY
WJ_SPCOL       EQU WJ_VAR+0x9C ; u8 current FLAT color
WJ_ROW         EQU WJ_VAR+0x9D ; u8 current span row 0..239
WJ_PL_PTR      EQU WJ_VAR+0x9E ; u16 player record ptr
WJ_PL_ID       EQU WJ_VAR+0xA0 ; u8
WJ_PL_STEP     EQU WJ_VAR+0xA1 ; u8
WJ_PL_SX       EQU WJ_VAR+0xA2 ; s16 screen column (0..159)
WJ_PL_HW       EQU WJ_VAR+0xA4 ; u8 half-width in 2px cols
WJ_PL_YT       EQU WJ_VAR+0xA5 ; u8 head top Y
WJ_PL_YM       EQU WJ_VAR+0xA6 ; u8 torso top Y
WJ_PL_YL       EQU WJ_VAR+0xA7 ; u8 legs top Y
WJ_PL_YB       EQU WJ_VAR+0xA8 ; u8 feet bottom Y

WJ_SPANS       EQU 0xC000     ; Output X2SpanProgram (lent page 3)
WJ_SPAN_CAP    EQU 0xF700     ; Safety cap well below stack
WJ_STACK       EQU 0xFFEC

WJ_FOG_COLOR   EQU 0xDC       ; Pale atmospheric horizon fog
WJ_SKY_SENT    EQU 0xFF       ; Sentinel in STRIP meaning SKY opcode
WJ_MAX_STEP    EQU 80         ; 40 blocks view horizon

e3dw_job_image:
    PHASE 0x0000

wj_entry:
    DI
    LD SP,WJ_STACK

wj_receive:
    LD BC,0x74FD
    IN A,(C)
    AND 1
    JP Z,wj_halt
    LD A,4                    ; RX_REWIND
    OUT (C),A
    LD HL,WJ_RX
    LD E,73
    LD BC,0x75FD
wj_rx_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,wj_rx_loop
    LD BC,0x74FD
    LD A,5                    ; RX_CLEAR
    OUT (C),A

    CALL wj_run

    ; Unmap both level-store windows before parking so no store page stays pinned.
    LD BC,0xFF00 | WJ_PORT_W1
    LD A,0xFF
    OUT (C),A
    LD BC,0xFF00 | WJ_PORT_W2
    OUT (C),A

    LD BC,0x74FD
    LD A,6                    ; WAIT (park until next frame)
    OUT (C),A
    JP wj_receive

wj_halt:
    HALT
    JP wj_halt

; ---------------------------------------------------------------------------
; wj_run: render 10 column rays (20px strip) + remote players -> X2SpanProgram
; ---------------------------------------------------------------------------
wj_run:
    LD A,(WJ_RX+9)
    CP WJ_ID
    JP NZ,wj_halt

    ; Unpack camera frame parameters.
    LD HL,WJ_RX+10
    LD DE,WJ_CAMX8
    LD BC,16
    LDIR

    ; Compute eye block Y = clamp(camY8 >> 3, 0, 31).
    LD HL,(WJ_CAMY8)
    LD A,H
    BIT 7,A
    JR Z,wj_ey_pos
    XOR A
    JR wj_ey_set
wj_ey_pos:
    ; HL >> 3
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD A,H
    OR A
    JR NZ,wj_ey_max
    LD A,L
    CP 32
    JR C,wj_ey_set
wj_ey_max:
    LD A,31
wj_ey_set:
    LD (WJ_EYEY),A

    ; Compute unit strip X = unitOrd * 20.
    LD A,(WJ_UNIT)
    LD L,A
    LD H,0
    ADD HL,HL                 ; *2
    ADD HL,HL                 ; *4
    LD D,H
    LD E,L
    ADD HL,HL                 ; *8
    ADD HL,HL                 ; *16
    ADD HL,DE                 ; *20
    LD (WJ_STRIPX),HL

    ; Compute horizonY = clamp(120 + pitch * 2, 24, 216).
    LD A,(WJ_PITCH)
    LD L,A
    RLCA
    SBC A,A
    LD H,A
    ADD HL,HL                 ; pitch * 2
    LD DE,120
    ADD HL,DE
    LD A,H
    BIT 7,A
    JR NZ,wj_h_min
    OR A
    JR NZ,wj_h_max
    LD A,L
    CP 24
    JR C,wj_h_min
    CP 217
    JR C,wj_h_ok
wj_h_max:
    LD A,216
    JR wj_h_ok
wj_h_min:
    LD A,24
wj_h_ok:
    LD (WJ_HORIZ),A

    ; Compute camera basis (fwdX, fwdZ) = (sin(yaw), cos(yaw)) >> 7 -> (-128..+128).
    LD A,(WJ_YAW)
    CALL wj_sin7
    LD (WJ_FWDX),HL
    LD A,(WJ_YAW)
    ADD A,64
    CALL wj_sin7
    LD (WJ_FWDZ),HL
    ; right = (fwdZ, -fwdX)
    LD (WJ_RGX),HL
    LD HL,(WJ_FWDX)
    CALL wj_neg_hl
    LD (WJ_RGZ),HL

    ; Map Level Store Page 0 (World Ring Directory) into Slot 1 (0x4000).
    LD BC,0x0000 | WJ_PORT_W1
    XOR A
    OUT (C),A
    LD A,0xFF
    LD (WJ_CURPAGE),A

    ; Read ringCenterCx, ringCenterCz from Page 0 header.
    LD HL,(WJ_DIR_CX)
    LD (WJ_RCX),HL
    LD HL,(WJ_DIR_CZ)
    LD (WJ_RCZ),HL

    ; Render 10 vertical columns (c = 0..9).
    XOR A
wj_col_loop:
    LD (WJ_COL),A
    CALL wj_trace_col
    LD A,(WJ_COL)
    INC A
    CP 10
    JR C,wj_col_loop

    ; Overlay remote players from Page 0 table (0x4200).
    CALL wj_draw_players

    ; Coalesce 10 x 240 strip buffer into X2SpanProgram at 0xC000.
    JP wj_emit_spans

; ---------------------------------------------------------------------------
; wj_trace_col: trace one 2px column ray (WJ_COL in 0..9)
; ---------------------------------------------------------------------------
wj_trace_col:
    ; colOff = (unitOrd * 10 + col) - 80  (signed -80..+79)
    LD A,(WJ_UNIT)
    LD B,A
    ADD A,A                   ; *2
    ADD A,A                   ; *4
    ADD A,B                   ; *5
    ADD A,A                   ; *10
    LD HL,WJ_COL
    ADD A,(HL)
    SUB 80                    ; signed offset in A

    ; stepX = fwdX + ((rgX * colOff * 3) >> 8)
    PUSH AF
    LD DE,(WJ_RGX)
    CALL wj_mul_s8_scale3     ; HL = (DE * A * 3) >> 8
    LD DE,(WJ_FWDX)
    ADD HL,DE
    LD (WJ_STEPX),HL
    POP AF

    ; stepZ = fwdZ + ((rgZ * colOff * 3) >> 8)
    LD DE,(WJ_RGZ)
    CALL wj_mul_s8_scale3
    LD DE,(WJ_FWDZ)
    ADD HL,DE
    LD (WJ_STEPZ),HL

    ; Initialize 16.8 position: (bx, fx) = camX8 << 5 -> bx = camX8 >> 3, fx = (camX8 & 7) << 5.
    LD HL,(WJ_CAMX8)
    LD A,L
    AND 7
    RRCA
    RRCA
    RRCA                      ; << 5
    LD (WJ_FX),A
    CALL wj_sra3_hl
    LD (WJ_BX),HL
    LD (WJ_PB_X),HL

    LD HL,(WJ_CAMZ8)
    LD A,L
    AND 7
    RRCA
    RRCA
    RRCA
    LD (WJ_FZ),A
    CALL wj_sra3_hl
    LD (WJ_BZ),HL
    LD (WJ_PB_Z),HL

    XOR A
    LD (WJ_OPENTOP),A
    LD A,240
    LD (WJ_OPENBOT),A
    LD A,(WJ_EYEY)
    OR A
    JR Z,wj_ph_zero
    DEC A
wj_ph_zero:
    LD (WJ_PREVH),A

    ; Default column depth = WJ_MAX_STEP (for player Z-test).
    LD A,(WJ_COL)
    LD L,A
    LD H,WJ_DEPTH >> 8
    LD (HL),WJ_MAX_STEP

    ; Step k = 1 .. WJ_MAX_STEP (0.5 .. 40.0 blocks depth).
    LD A,1
wj_step_loop:
    LD (WJ_STEP),A

    ; Advance 16.8 X by WJ_STEPX.
    LD DE,(WJ_STEPX)
    LD A,(WJ_FX)
    ADD A,E
    LD (WJ_FX),A
    LD HL,(WJ_BX)
    LD A,D
    ADC A,L
    LD L,A
    LD A,D
    RLCA
    SBC A,A                   ; sign-extend D
    ADC A,H
    LD H,A
    LD (WJ_BX),HL

    ; Advance 16.8 Z by WJ_STEPZ.
    LD DE,(WJ_STEPZ)
    LD A,(WJ_FZ)
    ADD A,E
    LD (WJ_FZ),A
    LD HL,(WJ_BZ)
    LD A,D
    ADC A,L
    LD L,A
    LD A,D
    RLCA
    SBC A,A
    ADC A,H
    LD H,A
    LD (WJ_BZ),HL

    ; Did we enter a new (bx, bz) block column?
    LD HL,(WJ_BX)
    LD DE,(WJ_PB_X)
    OR A
    SBC HL,DE
    LD A,H
    OR L
    JR NZ,wj_entered_x
    LD HL,(WJ_BZ)
    LD DE,(WJ_PB_Z)
    OR A
    SBC HL,DE
    LD A,H
    OR L
    JP Z,wj_step_next         ; still in same block column
    LD A,1                    ; crossed Z boundary -> N/S wall
    LD (WJ_NSFACE),A
    JR wj_have_block
wj_entered_x:
    XOR A                     ; crossed X boundary -> E/W wall
    LD (WJ_NSFACE),A

wj_have_block:
    ; Update prev block coords.
    LD HL,(WJ_BX)
    LD (WJ_PB_X),HL
    LD HL,(WJ_BZ)
    LD (WJ_PB_Z),HL

    ; Look up chunk (cx = bx >> 4, cz = bz >> 4) in Page 0 ring table.
    LD HL,(WJ_BX)
    CALL wj_sra4_hl
    LD DE,(WJ_RCX)
    OR A
    SBC HL,DE
    LD DE,4
    ADD HL,DE
    LD A,H
    OR A
    JP NZ,wj_hit_fog
    LD A,L
    CP 9
    JP NC,wj_hit_fog
    LD E,A                    ; E = dxRing (0..8)

    PUSH DE
    LD HL,(WJ_BZ)
    CALL wj_sra4_hl
    LD DE,(WJ_RCZ)
    OR A
    SBC HL,DE
    LD DE,4
    ADD HL,DE
    POP DE
    LD A,H
    OR A
    JP NZ,wj_hit_fog
    LD A,L
    CP 9
    JP NC,wj_hit_fog

    ; slot = dzRing * 9 + dxRing
    LD B,A
    ADD A,A                   ; *2
    ADD A,A                   ; *4
    ADD A,A                   ; *8
    ADD A,B                   ; *9
    ADD A,E                   ; + dxRing (0..80)
    ADD A,A                   ; *2 bytes per entry
    LD L,A
    LD H,WJ_DIR_RING >> 8
    LD A,(HL)                 ; storePage
    CP 0xFF
    JP Z,wj_hit_fog           ; UNARRIVED CHUNK -> DRAW FOG!

    ; Map chunk page into Slot 2 (0x8000) if changed.
    LD HL,WJ_CURPAGE
    CP (HL)
    JR Z,wj_page_mapped
    LD (HL),A
    LD BC,0x0000 | WJ_PORT_W2
    OUT (C),A
wj_page_mapped:

    ; Compute colIdx = ((bz & 15) << 4) | (bx & 15).
    LD A,(WJ_BZ)
    AND 15
    RLCA
    RLCA
    RLCA
    RLCA
    LD B,A
    LD A,(WJ_BX)
    AND 15
    OR B
    LD (WJ_COLIDX),A
    LD L,A
    LD H,WJ_CH_HMAP >> 8
    LD A,(HL)
    LD (WJ_COLH),A
    INC H                     ; WJ_CH_TOP
    LD A,(HL)
    LD (WJ_TOPMAT),A
    INC H                     ; WJ_CH_LIGHT
    LD A,(HL)
    LD (WJ_COLLGT),A
    INC H                     ; WJ_CH_CAVE
    LD A,(HL)
    LD (WJ_CAVE),A

    ; Fetch projection scale = wj_scale_tbl[step * 2].
    LD A,(WJ_STEP)
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,wj_scale_tbl
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (WJ_SCALE),DE

    ; Distance fog shift = step >> 3 (0..10).
    LD A,(WJ_STEP)
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD (WJ_FOG),A

    ; Branch to full 3D column handler if this column has caves/overhangs/trees!
    LD A,(WJ_CAVE)
    CP 0xFF
    JP NZ,wj_column_3d

    ; --- Fast solid column path (terrain, hills, cliffs, rivers, coasts) ---
    LD A,(WJ_COLH)
    INC A                     ; top surface is at Y = colH + 1
    CALL wj_proj_y            ; A = yTop (0..240)
    LD (WJ_YTOP),A
    LD HL,WJ_OPENBOT
    CP (HL)
    JP NC,wj_update_prevh     ; completely hidden behind closer terrain

    ; Record nearest column depth once terrain rises past horizon-12.
    LD B,A
    LD A,(WJ_HORIZ)
    ADD A,12
    CP B
    JR C,wj_no_depth
    CALL wj_mark_depth
wj_no_depth:

    ; Check if this column rises above prevH -> draw vertical wall face!
    LD A,(WJ_PREVH)
    LD B,A
    LD A,(WJ_COLH)
    CP B
    JR Z,wj_draw_top_only
    JR C,wj_draw_top_only

    ; Vertical cliff/wall from yTop down to min(openBot, projY(prevH + 1)).
    LD A,(WJ_PREVH)
    INC A
    CALL wj_proj_y
    LD B,A
    LD A,(WJ_OPENBOT)
    CP B
    JR C,wj_wall_bot_ok
    LD A,B
wj_wall_bot_ok:
    LD (WJ_YBOT),A
    ; Compute wall material color (ns or ew wall face).
    LD A,(WJ_TOPMAT)
    LD C,1
    LD HL,WJ_NSFACE
    BIT 0,(HL)
    JR NZ,wj_wface_ok
    INC C                     ; C = 2 (E/W wall)
wj_wface_ok:
    CALL wj_mat_color         ; A = lit + fogged palette byte
    LD B,A
    LD A,(WJ_YTOP)
    LD D,A
    LD A,(WJ_YBOT)
    LD E,A
    LD A,B
    CALL wj_fill_run          ; fill [D .. E-1] with color A

    ; Give grass-topped cliffs a crisp 2px green grass rim at yTop.
    LD A,(WJ_TOPMAT)
    CP 1
    JR NZ,wj_wall_below
    LD C,0
    CALL wj_mat_color
    LD B,A
    LD A,(WJ_YTOP)
    LD D,A
    ADD A,2
    JR NC,wj_gr_eok
    LD A,240
wj_gr_eok:
    LD HL,WJ_YBOT
    CP (HL)
    JR C,wj_gr_clamp
    LD A,(HL)
wj_gr_clamp:
    LD E,A
    LD A,B
    CALL wj_fill_run

wj_wall_below:
    ; Draw remaining ground slope below wall if yBot < openBot.
    LD A,(WJ_YBOT)
    LD HL,WJ_OPENBOT
    CP (HL)
    JR NC,wj_set_openbot
    LD A,(WJ_TOPMAT)
    LD C,0                    ; top face
    CALL wj_mat_color
    LD B,A
    LD A,(WJ_YBOT)
    LD D,A
    LD A,(WJ_OPENBOT)
    LD E,A
    LD A,B
    CALL wj_fill_run
    JR wj_set_openbot

wj_draw_top_only:
    LD A,(WJ_TOPMAT)
    LD C,0                    ; top face
    CALL wj_mat_color
    LD HL,WJ_YTOP
    LD D,(HL)
    LD HL,WJ_OPENBOT
    LD E,(HL)
    CALL wj_fill_run

wj_set_openbot:
    LD A,(WJ_YTOP)
    LD HL,WJ_OPENTOP
    CP (HL)
    JR C,wj_bot_closed
    LD (WJ_OPENBOT),A
    LD A,(WJ_OPENBOT)
    CP (HL)
    JR Z,wj_col_done
    JR NC,wj_update_prevh
wj_bot_closed:
    LD A,(WJ_OPENTOP)
    LD (WJ_OPENBOT),A
    JR wj_col_done

wj_update_prevh:
    LD A,(WJ_COLH)
    LD (WJ_PREVH),A

wj_step_next:
    LD A,(WJ_STEP)
    INC A
    CP WJ_MAX_STEP+1
    JP C,wj_step_loop

wj_hit_fog:
    ; Fill remaining open rows: sky above horizon, smooth horizon fog below!
    LD A,(WJ_OPENTOP)
    LD D,A
    LD A,(WJ_OPENBOT)
    LD E,A
    CP D
    JR Z,wj_col_done
    JR C,wj_col_done

    LD A,(WJ_HORIZ)
    CP D
    JR C,wj_all_fog           ; openTop > horizon -> all fog
    JR Z,wj_all_fog
    CP E
    JR NC,wj_all_sky          ; horizon >= openBot -> all sky

    ; Split at horizon: [openTop .. horiz-1] = SKY, [horiz .. openBot-1] = FOG
    PUSH DE
    LD E,A
    LD A,WJ_SKY_SENT
    CALL wj_fill_run
    POP DE
    LD A,(WJ_HORIZ)
    LD D,A
    LD A,WJ_FOG_COLOR
    CALL wj_fill_run
    JR wj_col_done

wj_all_sky:
    LD A,WJ_SKY_SENT
    CALL wj_fill_run
    JR wj_col_done

wj_all_fog:
    LD A,WJ_FOG_COLOR
    CALL wj_fill_run

wj_col_done:
    RET

; ---------------------------------------------------------------------------
; wj_column_3d: full 3D voxel column for caves, overhangs, trees & bridges!
; Finds solid floor below/at eye AND solid ceiling/canopy above eye.
; ---------------------------------------------------------------------------
wj_column_3d:
    ; Compute column voxel base in Slot 2: 0x8000 + (lz << 9) + (lx << 5).
    LD A,(WJ_COLIDX)
    LD B,A
    AND 0xF0                  ; lz << 4
    RRCA
    RRCA
    RRCA                      ; lz << 1
    ADD A,0x80
    LD H,A
    LD A,B
    AND 0x0F                  ; lx
    LD L,A
    LD D,0
    ; L << 5 -> high 3 bits into H, low 5 bits in L
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A                   ; L = (lx & 7) << 5
    LD L,A
    LD A,B
    AND 0x08
    JR Z,wj_cb_ok
    INC H
wj_cb_ok:
    LD (WJ_COLBASE),HL

    ; 1. Scan downward from eyeY to find highest solid floor block.
    LD A,(WJ_EYEY)
    LD B,A
    LD E,A
    LD D,0
    ADD HL,DE
wj_f_scan:
    LD A,(HL)
    OR A
    JR NZ,wj_f_found
    LD A,B
    OR A
    JR Z,wj_f_none
    DEC HL
    DEC B
    JR wj_f_scan
wj_f_none:
    XOR A
    LD (WJ_FLOOR_Y),A
    LD (WJ_FLOOR_M),A
    JR wj_f_draw_done
wj_f_found:
    LD (WJ_FLOOR_M),A
    LD A,B
    LD (WJ_FLOOR_Y),A

    ; Draw floor segment up to projY(floorY + 1).
    INC A
    CALL wj_proj_y
    LD (WJ_YTOP),A
    LD HL,WJ_OPENBOT
    CP (HL)
    JR NC,wj_f_draw_done
    LD A,(WJ_FLOOR_M)
    LD C,0
    CALL wj_mat_color
    LD B,A
    LD A,(WJ_YTOP)
    LD D,A
    LD A,(WJ_OPENBOT)
    LD E,A
    LD A,B
    CALL wj_fill_run
    LD A,(WJ_YTOP)
    LD HL,WJ_OPENTOP
    CP (HL)
    JP C,wj_3d_closed
    LD (WJ_OPENBOT),A
    CP (HL)
    JP Z,wj_3d_closed
wj_f_draw_done:

    ; 2. Scan upward from eyeY+1 to colH for any ceiling / overhang / tree canopy!
    LD A,(WJ_EYEY)
    INC A
    LD B,A
    LD A,(WJ_COLH)
    CP B
    JP C,wj_3d_next           ; nothing above eye
    LD HL,(WJ_COLBASE)
    LD E,B
    LD D,0
    ADD HL,DE
wj_c_scan:
    LD A,(HL)
    OR A
    JR NZ,wj_c_found
    LD A,(WJ_COLH)
    CP B
    JR Z,wj_3d_next
    INC HL
    INC B
    JR wj_c_scan
wj_c_found:
    LD (WJ_CEIL_M),A
    LD A,B
    LD (WJ_CEIL_B),A
    ; Project ceiling bottom (ceilB) and overhang top (colH + 1).
    CALL wj_proj_y
    LD (WJ_YBOT),A
    LD A,(WJ_COLH)
    INC A
    CALL wj_proj_y
    LD (WJ_YTOP),A
    ; Check visibility against [openTop .. openBot].
    LD A,(WJ_YBOT)
    LD HL,WJ_OPENTOP
    CP (HL)
    JR C,wj_3d_next
    JR Z,wj_3d_next
    LD A,(WJ_YTOP)
    LD HL,WJ_OPENBOT
    CP (HL)
    JR NC,wj_3d_next

    ; Draw ceiling / overhang wall in [yTop .. yBot].
    LD A,(WJ_CEIL_M)
    LD C,3                    ; underside/cave shade
    LD HL,WJ_NSFACE
    BIT 0,(HL)
    JR Z,wj_c_col_ok
    LD C,1
wj_c_col_ok:
    CALL wj_mat_color
    LD HL,WJ_YTOP
    LD D,(HL)
    LD HL,WJ_YBOT
    LD E,(HL)
    CALL wj_fill_run

    ; If overhang reaches up to/above openTop, lower openTop to yBot!
    LD A,(WJ_YTOP)
    LD HL,WJ_OPENTOP
    CP (HL)
    JR Z,wj_c_clip
    JR NC,wj_3d_next
wj_c_clip:
    LD A,(WJ_YBOT)
    LD HL,WJ_OPENBOT
    CP (HL)
    JR NC,wj_3d_closed
    LD (WJ_OPENTOP),A
    JR wj_3d_next

wj_3d_closed:
    LD A,(WJ_OPENTOP)
    LD (WJ_OPENBOT),A
    JP wj_col_done

wj_3d_next:
    LD A,(WJ_FLOOR_Y)
    LD (WJ_PREVH),A
    JP wj_step_next

; ---------------------------------------------------------------------------
; wj_draw_players: overlay depth-tested remote players from Page 0 (0x4200)
; ---------------------------------------------------------------------------
wj_draw_players:
    LD HL,WJ_DIR_PLAYERS
    LD B,8
wj_pl_loop:
    PUSH BC
    LD (WJ_PL_PTR),HL
    LD A,(HL)                 ; active?
    OR A
    JP Z,wj_pl_next
    INC HL
    LD A,(HL)                 ; playerId
    LD (WJ_PL_ID),A
    INC HL
    INC HL
    LD A,(HL)                 ; flags (bit 0 = isSelf)
    BIT 0,A
    JP NZ,wj_pl_next

    ; Read player wx8, wy8, wz8.
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = p.wx8
    PUSH HL
    LD HL,(WJ_CAMX8)
    EX DE,HL
    OR A
    SBC HL,DE                 ; HL = relX8
    LD (WJ_TMP1),HL
    POP HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = p.wy8 (kept on stack)
    PUSH DE
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = p.wz8
    LD HL,(WJ_CAMZ8)
    EX DE,HL
    OR A
    SBC HL,DE                 ; HL = relZ8
    LD (WJ_TMP2),HL

    ; Camera depth camZ8 = (relX8 * fwdX + relZ8 * fwdZ) >> 7.
    LD HL,(WJ_TMP1)
    LD DE,(WJ_FWDX)
    CALL wj_mul_s16_s8_shr7
    PUSH HL
    LD HL,(WJ_TMP2)
    LD DE,(WJ_FWDZ)
    CALL wj_mul_s16_s8_shr7
    POP DE
    ADD HL,DE                 ; HL = camZ8
    ; Must be in front (camZ8 >= 8 -> step >= 2) and within 36 blocks (camZ8 < 288).
    LD A,H
    BIT 7,A
    JP NZ,wj_pl_pop_next
    LD A,H
    CP 2
    JP NC,wj_pl_pop_next
    ; step = camZ8 >> 2 (1/2 block units)
    SRL H
    RR L
    SRL H
    RR L
    LD A,L
    CP 2
    JP C,wj_pl_pop_next
    CP WJ_MAX_STEP
    JP NC,wj_pl_pop_next
    LD (WJ_PL_STEP),A

    ; Fetch scale for this player's step.
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,wj_scale_tbl
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (WJ_SCALE),DE

    ; Camera right camX8 = (relX8 * rgX + relZ8 * rgZ) >> 7.
    LD HL,(WJ_TMP1)
    LD DE,(WJ_RGX)
    CALL wj_mul_s16_s8_shr7
    PUSH HL
    LD HL,(WJ_TMP2)
    LD DE,(WJ_RGZ)
    CALL wj_mul_s16_s8_shr7
    POP DE
    ADD HL,DE                 ; HL = camX8

    ; Screen column sx = 80 + ((camX8 * (scale >> 1)) >> 8)  (in 2px cols, 0..159).
    LD DE,(WJ_SCALE)
    SRL D
    RR E
    CALL wj_mul_s16_u16_shr8
    LD DE,80
    ADD HL,DE
    LD (WJ_PL_SX),HL

    ; Half-width in 2px cols = max(1, min(10, scale >> 8)).
    LD A,(WJ_SCALE+1)
    OR A
    JR NZ,wj_pl_hw_ok
    LD A,1
wj_pl_hw_ok:
    CP 11
    JR C,wj_pl_hw_set
    LD A,10
wj_pl_hw_set:
    LD (WJ_PL_HW),A

    ; Project vertical body bounds from p.wy8 (popped from stack).
    POP HL                    ; p.wy8 (eye height of remote player)
    CALL wj_sra3_hl           ; L = eye block Y
    LD A,L
    LD (WJ_FLOOR_Y),A         ; save remote player eyeY
    INC A                     ; head top = eyeY + 1
    CALL wj_proj_y
    LD (WJ_PL_YT),A
    LD A,(WJ_FLOOR_Y)         ; neck/torso top = eyeY
    CALL wj_proj_y
    LD (WJ_PL_YM),A
    LD A,(WJ_FLOOR_Y)
    SUB 1                     ; waist/legs = eyeY - 1 (SUB updates carry!)
    JR NC,wj_pl_lg_ok
    XOR A
wj_pl_lg_ok:
    CALL wj_proj_y
    LD (WJ_PL_YL),A
    LD A,(WJ_FLOOR_Y)
    SUB 2                     ; feet = eyeY - 2
    JR NC,wj_pl_ft_ok
    XOR A
wj_pl_ft_ok:
    CALL wj_proj_y
    LD (WJ_PL_YB),A

    ; Check each of our 10 columns (c = 0..9) against [sx - hw .. sx + hw].
    XOR A
wj_pl_col:
    LD (WJ_COL),A
    ; globalCol = unitOrd * 10 + c
    LD A,(WJ_UNIT)
    LD B,A
    ADD A,A
    ADD A,A
    ADD A,B
    ADD A,A
    LD HL,WJ_COL
    ADD A,(HL)
    LD L,A
    LD H,0
    LD DE,(WJ_PL_SX)
    OR A
    SBC HL,DE                 ; HL = globalCol - sx
    BIT 7,H
    JR Z,wj_pl_abs_ok
    CALL wj_neg_hl
wj_pl_abs_ok:
    LD A,H
    OR A
    JR NZ,wj_pl_cnext
    LD A,(WJ_PL_HW)
    CP L
    JR C,wj_pl_cnext          ; outside player width

    ; Z-test against column terrain depth.
    LD A,(WJ_COL)
    LD L,A
    LD H,WJ_DEPTH >> 8
    LD A,(WJ_PL_STEP)
    CP (HL)
    JR NC,wj_pl_cnext         ; occluded by closer terrain

    ; Draw head (0x04), torso (0xE0 + 2*id), legs (0xE1 + 2*id).
    LD A,(WJ_PL_YT)
    LD D,A
    LD A,(WJ_PL_YM)
    LD E,A
    LD A,0x04                 ; bright helmet/head
    CALL wj_fill_raw
    LD A,(WJ_PL_ID)
    AND 7
    ADD A,A
    OR 0xE0
    PUSH AF
    LD HL,WJ_PL_YM
    LD D,(HL)
    LD HL,WJ_PL_YL
    LD E,(HL)
    CALL wj_fill_raw
    POP AF
    INC A
    LD HL,WJ_PL_YL
    LD D,(HL)
    LD HL,WJ_PL_YB
    LD E,(HL)
    CALL wj_fill_raw

wj_pl_cnext:
    LD A,(WJ_COL)
    INC A
    CP 10
    JR C,wj_pl_col
    JR wj_pl_next

wj_pl_pop_next:
    POP DE
wj_pl_next:
    LD HL,(WJ_PL_PTR)
    LD DE,32
    ADD HL,DE
    POP BC
    DEC B
    JP NZ,wj_pl_loop
    RET

; ---------------------------------------------------------------------------
; wj_emit_spans: coalesce STRIP[0..9][0..239] into X2SpanProgram at 0xC000
; ---------------------------------------------------------------------------
wj_emit_spans:
    ; Write 8-byte header at 0xC000.
    LD HL,WJ_SPANS
    XOR A
    LD (HL),A                 ; lenLo (patched at end)
    INC HL
    LD (HL),A                 ; lenHi
    INC HL
    LD (HL),A                 ; row0 = 0
    INC HL
    LD (HL),240               ; rows = 240
    INC HL
    LD A,(WJ_YAW)
    LD (HL),A
    INC HL
    LD A,(WJ_PITCH)
    LD (HL),A
    INC HL
    LD (HL),1                 ; colormapPage = 1
    INC HL
    XOR A
    LD (HL),A                 ; reserved = 0
    INC HL
    LD (WJ_SPPTR),HL
    LD (WJ_SPMODE),A          ; 0 = none

    XOR A                     ; row y = 0..239
wj_erow_loop:
    LD (WJ_ROW),A
    ; Safety cap check: if write ptr >= WJ_SPAN_CAP, stop emitting cleanly.
    LD HL,(WJ_SPPTR)
    LD A,H
    CP WJ_SPAN_CAP >> 8
    JP NC,wj_emit_end

    ; Scan c = 0..9 on row y.
    LD C,0
wj_ecol_run:
    LD A,C
    CP 10
    JP NC,wj_erow_next
    LD A,C
    ADD A,WJ_STRIP >> 8
    LD H,A
    LD A,(WJ_ROW)
    LD L,A
    LD B,(HL)                 ; B = run color
    LD D,C                    ; D = cStart
    INC C
wj_ecol_ext:
    LD A,C
    CP 10
    JR NC,wj_ecol_flush
    INC H
    LD A,(HL)
    CP B
    JR NZ,wj_ecol_flush
    INC C
    JR wj_ecol_ext

wj_ecol_flush:
    ; Emit run [D .. C-1] with color B (0xFF = SKY, else FLAT).
    PUSH BC                   ; save C (next col) & B (color)
    LD A,B
    CP WJ_SKY_SENT
    JR Z,wj_emit_sky
    ; FLAT color B
    LD HL,WJ_SPMODE
    LD A,(HL)
    CP 1
    JR NZ,wj_set_flat
    LD A,(WJ_SPCOL)
    CP B
    JR Z,wj_emit_span_rec
wj_set_flat:
    LD (HL),1
    LD A,B
    LD (WJ_SPCOL),A
    LD HL,(WJ_SPPTR)
    LD (HL),1                 ; FLAT opcode
    INC HL
    LD (HL),B
    INC HL
    LD (WJ_SPPTR),HL
    JR wj_emit_span_rec

wj_emit_sky:
    LD HL,WJ_SPMODE
    LD A,(HL)
    CP 2
    JR Z,wj_emit_span_rec
    LD (HL),2
    LD HL,(WJ_SPPTR)
    LD (HL),2                 ; SKY opcode
    INC HL
    LD (HL),2                 ; SkyPage = 2
    INC HL
    LD (WJ_SPPTR),HL

wj_emit_span_rec:
    ; SPAN opcode: [4, y, x0Lo, x0Hi, x1Lo, x1Hi]
    ; x0 = WJ_STRIPX + D*2, x1 = WJ_STRIPX + C*2
    LD HL,(WJ_SPPTR)
    LD (HL),4                 ; SPAN opcode
    INC HL
    LD A,(WJ_ROW)
    LD (HL),A
    INC HL
    EX DE,HL                  ; DE = spptr, H = cStart (was D) -> save properly!
    ; Restore D = cStart from H, C = cEnd from stack!
    LD A,H
    ADD A,A                   ; cStart * 2
    LD HL,(WJ_STRIPX)
    ADD A,L
    LD (DE),A
    INC DE
    LD A,H
    ADC A,0
    LD (DE),A
    INC DE
    POP BC                    ; C = cEnd
    PUSH BC
    LD A,C
    ADD A,A                   ; cEnd * 2
    LD HL,(WJ_STRIPX)
    ADD A,L
    LD (DE),A
    INC DE
    LD A,H
    ADC A,0
    LD (DE),A
    INC DE
    EX DE,HL
    LD (WJ_SPPTR),HL
    POP BC
    JP wj_ecol_run

wj_erow_next:
    LD A,(WJ_ROW)
    INC A
    CP 240
    JP C,wj_erow_loop

wj_emit_end:
    LD HL,(WJ_SPPTR)
    LD (HL),0                 ; END opcode
    INC HL
    LD DE,WJ_SPANS
    OR A
    SBC HL,DE                 ; total program length
    LD (WJ_SPANS),HL
    RET

; ---------------------------------------------------------------------------
; Helper routines
; ---------------------------------------------------------------------------

; wj_mark_depth: store WJ_STEP into WJ_DEPTH[WJ_COL] if still WJ_MAX_STEP.
wj_mark_depth:
    LD A,(WJ_COL)
    LD L,A
    LD H,WJ_DEPTH >> 8
    LD A,(HL)
    CP WJ_MAX_STEP
    RET NZ
    LD A,(WJ_STEP)
    LD (HL),A
    RET

; wj_fill_run: fill STRIP[WJ_COL][max(D,openTop) .. min(E,openBot)-1] with A.
wj_fill_run:
    LD B,A                    ; B = color
    LD A,(WJ_OPENTOP)
    CP D
    JR C,wj_fr_d_ok
    LD D,A
wj_fr_d_ok:
    LD A,(WJ_OPENBOT)
    CP E
    JR NC,wj_fr_e_ok
    LD E,A
wj_fr_e_ok:
    LD A,B
; wj_fill_raw: fill STRIP[WJ_COL][D .. E-1] with A (clamped 0..240).
wj_fill_raw:
    LD C,A                    ; C = color
    LD A,E
    CP 241
    JR C,wj_fraw_eok
    LD E,240
wj_fraw_eok:
    LD A,D
    CP E
    RET NC                    ; empty run (D >= E)
    LD A,E
    SUB D
    LD B,A                    ; B = pixel count (1..240)
    LD A,(WJ_COL)
    ADD A,WJ_STRIP >> 8
    LD H,A
    LD L,D
    LD A,C
wj_fraw_lp:
    LD (HL),A
    INC L
    DJNZ wj_fraw_lp
    RET

; wj_mat_color: A = material (0..15), C = face kind (0=top, 1=ns, 2=ew, 3=cave).
; Returns lit + fogged palette byte in A.
wj_mat_color:
    AND 0x0F
    ADD A,A
    ADD A,A                   ; *4
    ADD A,C
    LD L,A
    LD H,WJ_DIR_MATS >> 8
    LD B,(HL)                 ; base = (ramp << 4) | faceShade
    LD A,B
    AND 0xF0
    JR Z,wj_mc_retb           ; ramp 0 (bedrock) stays fixed
    CP 0xD0
    JR NC,wj_mc_retb          ; ramps 13..15 stay fixed
    LD E,A                    ; E = ramp << 4
    LD A,B
    AND 0x0F                  ; initial shade
    ; Add column slope light (for top faces) and distance fog!
    LD HL,WJ_COLLGT
    BIT 0,C
    JR NZ,wj_mc_nofacel
    BIT 1,C
    JR NZ,wj_mc_nofacel
    ADD A,(HL)                ; top face adds slope light
wj_mc_nofacel:
    LD HL,WJ_FOG
    ADD A,(HL)
    ; Close-up per-block subtle checker ((bx ^ bz) & 1) for crisp block edges.
    LD HL,WJ_STEP
    BIT 5,(HL)
    JR NZ,wj_mc_nocheck
    LD HL,WJ_BX
    LD B,(HL)
    LD HL,WJ_BZ
    LD D,(HL)
    LD H,A
    LD A,B
    XOR D
    AND 1
    ADD A,H
wj_mc_nocheck:
    CP 15
    JR C,wj_mc_clamp
    LD A,15
wj_mc_clamp:
    ; Highlight targeted block if enabled and (bx, bz) matches!
    LD HL,WJ_FLAGS
    BIT 0,(HL)
    JR Z,wj_mc_done
    LD HL,(WJ_BX)
    LD BC,(WJ_TGTX)
    OR A
    SBC HL,BC
    LD B,A
    LD A,H
    OR L
    LD A,B
    JR NZ,wj_mc_done
    LD HL,(WJ_BZ)
    LD BC,(WJ_TGTZ)
    OR A
    SBC HL,BC
    LD B,A
    LD A,H
    OR L
    LD A,B
    JR NZ,wj_mc_done
    ; Highlighted target block: brighten toward 0!
    LD A,0
wj_mc_done:
    OR E
    RET
wj_mc_retb:
    LD A,B
    RET

; wj_proj_y: A = world block Y (0..32), uses WJ_CAMY8, WJ_SCALE, WJ_HORIZ.
; Returns clamped screen Y in A (0..240).
wj_proj_y:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                 ; HL = worldY * 8
    LD DE,(WJ_CAMY8)
    OR A
    SBC HL,DE                 ; HL = dy8 (signed)
    LD DE,(WJ_SCALE)
    CALL wj_mul_s16_u16_shr8  ; HL = (dy8 * scale) >> 8
    EX DE,HL
    LD A,(WJ_HORIZ)
    LD L,A
    LD H,0
    OR A
    SBC HL,DE                 ; HL = horizonY - dyScreen
    LD A,H
    BIT 7,A
    JR NZ,wj_py_zero
    OR A
    JR NZ,wj_py_max
    LD A,L
    CP 241
    RET C
wj_py_max:
    LD A,240
    RET
wj_py_zero:
    XOR A
    RET

; wj_sin7: A = angle (0..255). Returns HL = signed sin(A) in -128..+128.
wj_sin7:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,wj_sine_tbl
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = Q14 signed (-16384..+16384)
    ; Arithmetic shift right 7 = (DE << 1) >> 8!
    SLA E
    RL D
    LD L,D
    LD A,D
    RLCA
    SBC A,A
    LD H,A
    RET

; wj_mul_s8_scale3: DE = signed basis (-128..+128), A = signed colOff (-80..+79).
; Returns HL = (DE * A * 3) >> 8.
wj_mul_s8_scale3:
    ; Sign-extend A into HL, compute A*3 first (fits in signed 16-bit: -240..+237).
    LD L,A
    RLCA
    SBC A,A
    LD H,A
    LD B,H
    LD C,L
    ADD HL,HL
    ADD HL,BC                 ; HL = A * 3 (s16)
    ; Now multiply HL (s16) by DE (s16 in -128..+128), >> 8.
    BIT 7,D
    JR Z,wj_ms3_pos
    EX DE,HL
    CALL wj_neg_hl
    EX DE,HL
    CALL wj_mul_s16_u16_shr8
    JP wj_neg_hl
wj_ms3_pos:
    JP wj_mul_s16_u16_shr8

; wj_mul_s16_s8_shr7: HL = s16, DE = s16 (-128..+128). Returns HL = (HL * DE) >> 7.
wj_mul_s16_s8_shr7:
    ; Shift DE left 1 so >> 8 gives >> 7!
    SLA E
    RL D
    BIT 7,D
    JR Z,wj_ms7_pos
    EX DE,HL
    CALL wj_neg_hl
    EX DE,HL
    CALL wj_mul_s16_u16_shr8
    JP wj_neg_hl
wj_ms7_pos:
    JP wj_mul_s16_u16_shr8

; wj_mul_s16_u16_shr8: HL = signed 16-bit, DE = unsigned 16-bit (0..8191).
; Returns HL = signed (HL * DE) >> 8.
wj_mul_s16_u16_shr8:
    BIT 7,H
    JR Z,wj_mu_pos
    CALL wj_neg_hl
    CALL wj_mu_pos
    JP wj_neg_hl
wj_mu_pos:
    ; Unsigned 16x16 -> 32-bit product (DE:HL = BC * DE), then return bits 8..23 in HL.
    LD B,H
    LD C,L                    ; BC = m1, DE = m2
    LD HL,0                   ; low 16 of product (DE will hold high 16)
    LD A,16
wj_mu_lp:
    ADD HL,HL                 ; shift low 16 left 1 -> carry into DE
    RL E
    RL D                      ; old bit 15 of DE enters carry
    JR NC,wj_mu_noadd
    ADD HL,BC
    JR NC,wj_mu_noadd
    INC DE
wj_mu_noadd:
    DEC A
    JR NZ,wj_mu_lp
    ; Product is in DE:HL; (product >> 8) = (E << 8) | H!
    LD L,H
    LD H,E
    RET
wj_neg_hl:
    XOR A
    SUB L
    LD L,A
    SBC A,A
    SUB H
    LD H,A
    RET

wj_sra3_hl:
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET

wj_sra4_hl:
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET

; 256-entry signed Q14 sine table (from e3d.sine.inc).
wj_sine_tbl:
    INCLUDE "e3d.sine.inc"

; 86-entry perspective projection scale table: scale[k] = round(240 * 32 / k) for k = 0..85.
wj_scale_tbl:
    DW 7680, 7680, 3840, 2560, 1920, 1536, 1280, 1097
    DW  960,  853,  768,  698,  640,  591,  549,  512
    DW  480,  452,  427,  404,  384,  366,  349,  334
    DW  320,  307,  295,  284,  274,  265,  256,  248
    DW  240,  233,  226,  219,  213,  208,  202,  197
    DW  192,  187,  183,  179,  175,  171,  167,  163
    DW  160,  157,  154,  151,  148,  145,  142,  140
    DW  137,  135,  132,  130,  128,  126,  124,  122
    DW  120,  118,  116,  115,  113,  111,  110,  108
    DW  107,  105,  104,  102,  101,  100,   98,   97
    DW   96,   95,   94,   93,   91,   90

    DEPHASE
e3dw_job_end:
