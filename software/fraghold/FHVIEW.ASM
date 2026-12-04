; ===========================================================================
; FHVIEW.ASM -- FRAGHOLD's person at the machine: the keys and the mouse
; made into an input record a tick, the X3's clock, what each frame shows
; (the camera, the things, the weapon in view) and the HUD the engine has
; drawn on the X2 before it shows the frame.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

TURN_KEY    EQU 12            ; the arrows turn 3 steps a tick (quarter steps)
LOOK_KEY    EQU 8
MAX_FRAME_TURN EQU 64         ; max mouse turn/look per drawn frame (quarter steps = 16 yaw steps)
INK_WHITE   EQU 15            ; the palette: ramp 0 (greys) shade 15
INK_RED     EQU 16+13         ; ramp 1 (the first colour)
INK_BLUE    EQU 32+13
INK_GREEN   EQU 48+13
INK_GOLD    EQU 64+13

; --- The keys and the mouse ---

; fh_read_input: the frame's keys and mouse into G_KEYS, G_WANT, G_TURNK,
; G_LOOKK and the mouse's motion added to G_MX, G_MY. CF = 1 when EDIT
; (CAPS SHIFT and 1, SYMBOL SHIFT up) is held: leave.
fh_read_input:
    LD BC,0x7FFE
    IN A,(C)
    CPL
    LD D,A                ; bit 0 SPACE, bit 1 SYMBOL SHIFT
    LD B,0xFE
    IN A,(C)
    CPL
    LD E,A                ; bit 0 CAPS SHIFT, bit 3 C
    LD B,0xF7
    IN A,(C)
    CPL
    LD H,A                ; bits 0-4: 1-5
    LD B,0xEF
    IN A,(C)
    CPL
    LD L,A                ; bit 4 6, bit 3 7, bit 2 8
    ; EDIT
    LD A,E
    AND H
    AND 1
    JR Z,ri_keys
    BIT 1,D
    SCF
    RET Z
ri_keys:
    LD (G_T),HL
    LD (G_T+2),DE
    LD C,0                ; the buttons
    LD A,0xFB
    CALL ri_row           ; Q W E R T
    BIT 1,A
    JR Z,ri_nw
    SET B_FWD,C
ri_nw:
    LD A,0xFD
    CALL ri_row           ; A S D F G
    BIT 1,A
    JR Z,ri_ns
    SET B_BACK,C
ri_ns:
    BIT 0,A
    JR Z,ri_na
    SET B_LEFT,C
ri_na:
    BIT 2,A
    JR Z,ri_nd
    SET B_RIGHT,C
ri_nd:
    LD DE,(G_T+2)
    BIT 0,D
    JR Z,ri_nsp
    SET B_JUMP,C
ri_nsp:
    BIT 3,E
    JR NZ,ri_crouch
    LD A,E
    AND 1
    JR Z,ri_ncr
    BIT 1,D               ; PC Ctrl: both shifts
    JR Z,ri_ncr
ri_crouch:
    SET B_CROUCH,C
ri_ncr:
    ; the arrows (CAPS SHIFT and 5, 6, 7, 8) or the weapons (1-6 alone)
    XOR A
    LD (G_TURNK),A
    LD (G_LOOKK),A
    LD (G_WANT),A
    LD HL,(G_T)
    LD A,E
    AND 1
    JR Z,ri_digits
    BIT 1,D
    JP NZ,ri_mouse        ; both shifts: no arrows
    BIT 4,H
    JR Z,ri_nleft
    LD A,-TURN_KEY
    LD (G_TURNK),A
ri_nleft:
    BIT 2,L
    JR Z,ri_nright
    LD A,TURN_KEY
    LD (G_TURNK),A
ri_nright:
    BIT 3,L
    JR Z,ri_nup
    LD A,LOOK_KEY
    LD (G_LOOKK),A
ri_nup:
    BIT 4,L
    JR Z,ri_mouse
    LD A,-LOOK_KEY
    LD (G_LOOKK),A
    JR ri_mouse
ri_digits:
    LD A,1
    BIT 0,H
    JR NZ,ri_put
    INC A
    BIT 1,H
    JR NZ,ri_put
    INC A
    BIT 2,H
    JR NZ,ri_put
    INC A
    BIT 3,H
    JR NZ,ri_put
    INC A
    BIT 4,H
    JR NZ,ri_put
    INC A
    BIT 4,L
    JR Z,ri_mouse
ri_put:
    LD (G_WANT),A
ri_mouse:
    ; the mouse (identity bit 20): its latch, taken once a frame
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_MOUSE-16)
    JP Z,ri_done
    PUSH BC
    LD BC,0x519D
    LD A,1
    OUT (C),A             ; TAKE
    LD B,0x53
    IN A,(C)
    LD (G_MB),A           ; the buttons
    IN E,(C)
    IN D,(C)
    LD HL,(G_MX)
    ADD HL,DE
    LD (G_MX),HL
    IN E,(C)
    IN D,(C)
    LD HL,(G_MY)
    ADD HL,DE
    LD (G_MY),HL
    IN A,(C)              ; the wheel's count
    LD HL,G_WHEEL
    LD B,(HL)
    LD (HL),A
    POP DE
    LD C,E                ; the buttons so far
    CP B
    JR Z,ri_mbut
    SET B_NEXT,C          ; the wheel turned: the next weapon
ri_mbut:
    LD A,(G_MB)
    BIT 0,A
    JR Z,ri_nfire
    SET B_FIRE,C
ri_nfire:
    BIT 1,A
    JR Z,ri_done
    SET B_NEXT,C
ri_done:
    LD A,C
    LD (G_KEYS),A
    OR A
    RET
; ri_row: A = the keys down in keyboard row A (the high byte of xxFE).
ri_row:
    LD B,A
    PUSH BC
    LD C,0xFE
    IN A,(C)
    CPL
    POP BC
    RET

; fh_me_iy: IY = local player's struct (PLAYERS[CFG_ME]). Clobbers A, IX.
fh_me_iy:
    LD A,(CFG_ME)
    CALL pl_at
    PUSH IX
    POP IY
    RET

; fh_human_input: local player's input record for this tick: the frame's keys,
; the mouse's motion scaled by CFG_MOUSE (sixteenths of a quarter step a
; count, consumed once per drawn frame and bounded to +/-MAX_FRAME_TURN so a
; late frame never jumps the view), and the arrows.
fh_human_input:
    CALL fh_me_iy
    LD A,(G_KEYS)
    LD (IY+PL_IN+IN_B),A
    LD A,(G_WANT)
    LD (IY+PL_IN+IN_W),A
    LD DE,(G_MX)
    LD HL,0
    LD (G_MX),HL
    LD HL,G_MXF
    CALL hi_scale
    LD HL,G_TURNK
    ADD A,(HL)
    LD (IY+PL_IN+IN_TURN),A
    LD HL,(G_MY)
    LD DE,0
    LD (G_MY),DE
    LD A,(CFG_INVERT)
    OR A
    CALL Z,neg_hl         ; towards the user is down (inverted: up)
    EX DE,HL
    LD HL,G_MYF
    CALL hi_scale
    LD HL,G_LOOKK
    ADD A,(HL)
    LD (IY+PL_IN+IN_LOOK),A
    LD HL,(G_TICK)
    INC HL
    LD (IY+PL_IN+IN_TICK),L
    LD (IY+PL_IN+IN_TICK+1),H
    RET
; hi_scale: A = quarter steps DE counts make at CFG_MOUSE sixteenths a count,
; the sixteenths left over kept at (HL) for the next drawn frame; clamped to
; -MAX_FRAME_TURN..+MAX_FRAME_TURN (remainder cleared when clamped).
hi_scale:
    LD A,(CFG_MOUSE)
    OR A
    RET Z
    CP 17
    JR C,hs_sens
    LD A,16
hs_sens:
    LD B,A
    LD A,D                ; DE held to -2048..2047, so 16 x DE fits
    ADD A,8
    CP 16
    JR C,hs_held
    CP 0x88
    LD DE,0x07FF
    JR C,hs_held
    LD DE,0xF800
hs_held:
    LD A,(HL)
    PUSH HL
    LD L,A
    LD H,0
hs_mul:
    ADD HL,DE
    DJNZ hs_mul
    POP DE
    LD A,L
    AND 15
    LD (DE),A
    LD B,4
hs_shift:
    SRA H
    RR L
    DJNZ hs_shift
    LD A,L
    INC H
    DEC H
    JR Z,hs_pos           ; 0..255
    BIT 7,H
    JR Z,hs_top           ; >= 256
    INC H
    JR NZ,hs_low          ; <= -257
    CP -MAX_FRAME_TURN
    RET NC                ; -MAX_FRAME_TURN..-1
hs_low:
    XOR A
    LD (DE),A
    LD A,-MAX_FRAME_TURN
    RET
hs_pos:
    CP MAX_FRAME_TURN+1
    RET C                 ; 0..MAX_FRAME_TURN
hs_top:
    XOR A
    LD (DE),A
    LD A,MAX_FRAME_TURN
    RET

; --- The clock: the X3 card's master tick (17,734,475 a second) ---

; fh_clock_start: the clock from now.
fh_clock_start:
    XOR A
    LD (G_X3),A
    LD HL,0
    LD (G_ACC),HL
    LD (G_ACC+2),HL
    LD A,(CFG_TICKS)
    OR A
    RET NZ
    CALL x3_now
    RET C
    LD HL,(G_NOW)
    LD (G_CLK),HL
    LD HL,(G_NOW+2)
    LD (G_CLK+2),HL
    LD A,1
    LD (G_X3),A
    RET

; fh_clock: A = the ticks due since the last call (at most 4: a slow frame
; slows the game rather than jumping it). CFG_TICKS fixed: that many; no
; X3: one.
fh_clock:
    LD A,(CFG_TICKS)
    OR A
    RET NZ
    LD A,(G_X3)
    OR A
    JR NZ,fc_x3
fc_one:
    LD A,1
    RET
fc_x3:
    CALL x3_now
    JR C,fc_one
    ; ACC += NOW - CLK; CLK = NOW
    LD HL,(G_NOW)
    LD DE,(G_CLK)
    OR A
    SBC HL,DE
    EX DE,HL
    LD HL,(G_NOW+2)
    LD BC,(G_CLK+2)
    SBC HL,BC             ; HL:DE the master ticks since
    PUSH HL
    LD HL,(G_ACC)
    ADD HL,DE
    LD (G_ACC),HL
    POP DE
    LD HL,(G_ACC+2)
    ADC HL,DE
    LD (G_ACC+2),HL
    LD HL,(G_NOW)
    LD (G_CLK),HL
    LD HL,(G_NOW+2)
    LD (G_CLK+2),HL
    ; at most four ticks' worth
    LD HL,(G_ACC+2)
    LD DE,(4*TICKMT) >> 16
    OR A
    SBC HL,DE
    JR C,fc_count
    LD HL,(4*TICKMT) & 0xFFFF
    LD (G_ACC),HL
    LD HL,(4*TICKMT) >> 16
    LD (G_ACC+2),HL
fc_count:
    XOR A
    LD (G_T),A
fc_tick:
    LD HL,(G_ACC)
    LD DE,TICKMT & 0xFFFF
    OR A
    SBC HL,DE
    EX DE,HL
    LD HL,(G_ACC+2)
    LD BC,TICKMT >> 16
    SBC HL,BC
    JR C,fc_done
    LD (G_ACC+2),HL
    LD (G_ACC),DE
    LD A,(G_T)
    INC A
    LD (G_T),A
    CP 4
    JR C,fc_tick
fc_done:
    LD A,(G_T)
    RET

; x3_now: G_NOW = the low 32 bits of the X3's master tick (a QUERY of
; channel 0, its report's tick). CF = 1 when there is no X3 or it refused.
x3_now:
    LD BC,0x789D
    IN A,(C)
    CP 0xFF
    SCF
    RET Z
    LD A,1
    OUT (C),A             ; begin
    LD HL,x3_query
    LD B,0x79
    LD D,12
x3n_out:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x3n_out
    LD B,0x78
    LD A,2
    OUT (C),A             ; submit
    LD DE,0
x3n_wait:
    IN A,(C)
    BIT 3,A
    JR NZ,x3n_ready
    DEC DE
    LD A,D
    OR E
    JR NZ,x3n_wait
    JR x3n_fail
x3n_ready:
    LD B,0x79
    IN A,(C)
    IN A,(C)
    IN A,(C)              ; the result
    OR A
    JR NZ,x3n_fail
    LD D,29
x3n_skip:
    IN A,(C)
    DEC D
    JR NZ,x3n_skip
    LD HL,G_NOW
    LD D,4
x3n_tick:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,x3n_tick
    LD B,0x78
    LD A,3
    OUT (C),A             ; end
    OR A
    RET
x3n_fail:
    LD BC,0x789D
    LD A,3
    OUT (C),A
    SCF
    RET
x3_query:   DB 1,4,4,0, 0,0,0,0, 0,0,0,0   ; QUERY channel 0

; --- What a frame shows ---

; fh_view: the camera at the local player's eye, the things the units draw, the
; weapon in view.
fh_view:
    CALL fh_me_iy
    CALL pl_to_cam
    LD HL,(E3D_CAMY)
    LD A,(IY+PL_CROUCH)
    OR A
    JR Z,fv_up
    LD DE,-CROUCH_EYE
    ADD HL,DE
fv_up:
    LD A,(IY+PL_ST)
    CP 2
    JR NZ,fv_eye
    LD DE,-36             ; dead: the eye near the floor
    ADD HL,DE
fv_eye:
    LD (E3D_CAMY),HL
    ; E3D_CELL is already current unless crouched or dead shifted the eye Y
    LD A,(IY+PL_CROUCH)
    OR A
    JR NZ,fv_fc
    LD A,(IY+PL_ST)
    CP 2
    JR NZ,fv_nfc
fv_fc:
    CALL e3d_find_cell
fv_nfc:
    LD A,(IY+PL_YAW+1)
    LD (E3D_YAW),A
    LD A,(IY+PL_PIT)
    SRA A
    SRA A
    LD (E3D_PITCH),A
    ; the things: cache camera forward (fx, fz) Q14 for behind-camera culling
    LD A,(E3D_YAW)
    CALL sin_a
    LD (G_T+20),DE
    LD A,(E3D_YAW)
    CALL cos_a
    LD (G_T+22),DE
    XOR A
    LD (G_NTH),A
    LD HL,THINGTAB
    LD (G_T+30),HL
    ; the pickups first (stable slot indices at start of THINGTAB so
    ; e3d_gt_build caches their cells across frames; cap at NTH-10 to keep
    ; 10 slots for in-front players, beams, explosions and projectiles)
    LD A,(G_NPK)
    OR A
    JR Z,fv_players
    LD B,A
    LD IX,PICKS
fv_pk:
    PUSH BC
    LD A,(G_NTH)
    CP NTH-10
    JR NC,fv_pk_end
    LD A,(IX+PK_T)
    OR (IX+PK_T+1)
    JR NZ,fv_pkn
    LD L,(IX+PK_X)
    LD H,(IX+PK_X+1)
    LD (G_SX),HL
    LD L,(IX+PK_Y)
    LD H,(IX+PK_Y+1)
    LD (G_SY),HL
    LD L,(IX+PK_Z)
    LD H,(IX+PK_Z+1)
    LD (G_SZ),HL
    LD A,(IX+PK_ITEM)
    ADD A,PIC_WSHOT-1     ; a weapon: 41 + item
    CP PIC_WSHOT+5
    JR C,fv_pkp
    SUB PIC_WSHOT-1-(PIC_HEALTH-6)   ; the others: 26 + item
fv_pkp:
    LD BC,0x0080
    CALL th_add
fv_pkn:
    LD DE,PK_SIZE
    ADD IX,DE
    POP BC
    DJNZ fv_pk
    JR fv_players
fv_pk_end:
    POP BC
fv_players:
    ; the other players (all slots except local CFG_ME, culled outside 90 deg)
    LD IX,PLAYERS
    LD B,NPL
fv_pl:
    PUSH BC
    LD A,(IX+PL_ST)
    OR A
    JR Z,fv_pln
    LD A,(CFG_ME)
    CP (IX+PL_NUM)
    CALL NZ,fv_player
fv_pln:
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    DJNZ fv_pl
fv_combat:
    ; the lightning: sparks along each beam firing
    LD IX,PLAYERS
    LD B,NPL
fv_beams:
    PUSH BC
    LD A,(IX+PL_ST)
    CP 1
    JR NZ,fv_nb
    LD A,(IX+PL_WPN)
    CP 5
    JR NZ,fv_nb
    LD A,(IX+PL_FIRE)
    OR A
    CALL NZ,fv_beam
fv_nb:
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    DJNZ fv_beams
    ; the explosions and sparks
    LD IX,EFFECTS
    LD B,NEF
fv_ef:
    PUSH BC
    LD A,(IX+EF_T)
    OR A
    JR Z,fv_efn
    LD L,(IX+EF_X)
    LD H,(IX+EF_X+1)
    LD (G_SX),HL
    LD L,(IX+EF_Y)
    LD H,(IX+EF_Y+1)
    LD (G_SY),HL
    LD L,(IX+EF_Z)
    LD H,(IX+EF_Z+1)
    LD (G_SZ),HL
    LD A,(IX+EF_PIC)
    LD BC,0x00FF          ; flags 0, light 255
    CALL th_add_vis
fv_efn:
    LD DE,EF_SIZE
    ADD IX,DE
    POP BC
    DJNZ fv_ef
    ; the projectiles
    LD IX,PROJ
    LD B,NPR
fv_pr:
    PUSH BC
    LD A,(IX+PR_KIND)
    OR A
    JR Z,fv_prn
    LD C,PIC_NAIL
    CP 1
    JR Z,fv_prp
    LD C,PIC_GREN
    CP 2
    JR Z,fv_prp
    LD C,PIC_ROCKET
fv_prp:
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD (G_SX),HL
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    LD (G_SY),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD (G_SZ),HL
    LD A,C
    LD BC,0x00FF
    CALL th_add_vis
fv_prn:
    LD DE,PR_SIZE
    ADD IX,DE
    POP BC
    DJNZ fv_pr
fv_weapon:
    LD A,(G_NTH)
    LD (E3D_THINGN),A
    ; the weapon in view: its picture (firing: the flash), swaying as it runs
    LD A,(IY+PL_ST)
    CP 1
    LD A,0xFF
    JR NZ,fv_wput
    LD A,(IY+PL_WPN)
    ADD A,A
    ADD A,PIC_VIEW
    LD C,A
    LD A,(IY+PL_FIRE)
    CP 3
    LD A,C
    JR C,fv_wput
    INC A
fv_wput:
    LD (E3D_WEAPON),A
    LD A,(IY+PL_ANIM)
    ADD A,A
    ADD A,A
    ADD A,A               ; a step every 8 ticks of running
    CALL sin_a
    SRA D
    SRA D
    SRA D
    SRA D                 ; 4 pixels either way
    LD A,D
    CALL sext_a
    LD DE,160
    ADD HL,DE
    LD (E3D_WEAPON+1),HL
    LD HL,244
    LD A,(IY+PL_FIRE)
    OR A
    JR Z,fv_wy
    LD HL,250             ; the recoil
fv_wy:
    LD (E3D_WEAPON+3),HL
    LD A,48               ; 3 pixels a texel
    LD (E3D_WEAPON+5),A
    LD A,128
    LD (E3D_WEAPON+6),A
    RET

; fv_player: player IX as a thing: its picture for the way it faces the
; camera and whether it runs; its colour; invisible, a faint shimmer.
fv_player:
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD (G_SX),HL
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD (G_SZ),HL
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD A,(IX+PL_ST)
    CP 2
    JR NZ,fvp_alive
    LD DE,-41             ; lying: its picture's centre 7 above its feet
    ADD HL,DE
    LD (G_SY),HL
    LD A,PIC_DEAD
    LD B,(IX+PL_COLOUR)
    LD C,128
    JP th_add_vis
fvp_alive:
    LD DE,-20             ; its centre
    ADD HL,DE
    LD (G_SY),HL
    ; the way it faces the camera: 0 its front, 2 its right side, ...
    LD HL,(E3D_CAMX)
    LD DE,(G_SX)
    OR A
    SBC HL,DE
    EX DE,HL
    LD HL,(E3D_CAMZ)
    LD BC,(G_SZ)
    OR A
    SBC HL,BC
    PUSH IX
    CALL yaw_of
    POP IX
    SUB (IX+PL_YAW+1)
    ADD A,16
    RLCA
    RLCA
    RLCA
    AND 7                 ; the eighth it is in
    LD C,A
    LD A,(IX+PL_ANIM)
    OR A
    JR Z,fvp_pic
    LD A,(IX+PL_ANIM)
    AND 4
    RRCA
    RRCA                  ; 0 or 1
    INC A
    ADD A,A
    ADD A,A
    ADD A,A               ; 8 or 16
fvp_pic:
    ADD A,C
    PUSH AF
    LD B,(IX+PL_COLOUR)
    LD C,128
    LD A,(IX+PL_INV)
    OR (IX+PL_INV+1)
    JR Z,fvp_add
    LD A,(G_FRAME)
    AND 3
    RRCA
    RRCA
    RRCA                  ; bits 5-6
    OR 0x80
    OR B
    LD B,A
    LD C,64
fvp_add:
    POP AF
    JP th_add_vis

; fv_beam: three sparks along player IX's lightning, from its eye to the
; beam's end.
fv_beam:
    LD B,3
    LD C,1
fvb_one:
    PUSH BC
    LD A,C
    LD (G_T+28),A
    ; the point C/4 of the way
    LD L,(IX+PL_BEX)
    LD H,(IX+PL_BEX+1)
    LD E,(IX+PL_X)
    LD D,(IX+PL_X+1)
    CALL fvb_part
    LD (G_SX),HL
    LD L,(IX+PL_BEY)
    LD H,(IX+PL_BEY+1)
    LD E,(IX+PL_Y)
    LD D,(IX+PL_Y+1)
    CALL fvb_part
    LD (G_SY),HL
    LD L,(IX+PL_BEZ)
    LD H,(IX+PL_BEZ+1)
    LD E,(IX+PL_Z)
    LD D,(IX+PL_Z+1)
    CALL fvb_part
    LD (G_SZ),HL
    LD A,PIC_SPARK
    LD BC,0x00FF
    CALL th_add_vis
    POP BC
    INC C
    DJNZ fvb_one
    RET
; fvb_part: HL = DE + (HL - DE) x (G_T+28) / 4.
fvb_part:
    LD A,(G_T+28)
    LD C,A
    OR A
    SBC HL,DE
    SRA H
    RR L
    SRA H
    RR L                  ; a quarter
    PUSH DE
    LD D,H
    LD E,L
    LD HL,0
fvbp_add:
    ADD HL,DE
    DEC C
    JR NZ,fvbp_add
    POP DE
    ADD HL,DE
    RET

; th_add_vis: like th_add, but culls moving things outside the 90-degree
; horizontal frustum (fwd < -48 or |right| > fwd + 64).
th_add_vis:
    PUSH AF
    PUSH BC
    LD HL,(G_SX)
    LD DE,(E3D_CAMX)
    OR A
    SBC HL,DE
    LD (G_T+16),HL        ; dx
    LD B,H
    LD C,L
    LD DE,(G_T+20)        ; fx = sin(yaw) Q14
    CALL mul_q14
    PUSH HL
    LD HL,(G_SZ)
    LD DE,(E3D_CAMZ)
    OR A
    SBC HL,DE
    LD (G_T+18),HL        ; dz
    LD B,H
    LD C,L
    LD DE,(G_T+22)        ; fz = cos(yaw) Q14
    CALL mul_q14
    POP DE
    ADD HL,DE             ; HL = fwd
    LD (G_T+14),HL
    LD DE,48
    ADD HL,DE
    BIT 7,H               ; fwd + 48 < 0?
    JR NZ,tav_skip
    ; right = dx * fz - dz * fx
    LD BC,(G_T+16)
    LD DE,(G_T+22)
    CALL mul_q14
    PUSH HL
    LD BC,(G_T+18)
    LD DE,(G_T+20)
    CALL mul_q14
    POP DE
    EX DE,HL
    OR A
    SBC HL,DE             ; HL = right
    CALL abs_hl           ; HL = |right|
    EX DE,HL              ; DE = |right|
    LD HL,(G_T+14)        ; HL = fwd
    LD BC,64
    ADD HL,BC             ; HL = fwd + 64
    OR A
    SBC HL,DE             ; (fwd + 64) - |right| < 0 -> outside 90-deg cone
    BIT 7,H
    JR NZ,tav_skip
    POP BC
    POP AF
    JR th_add
tav_skip:
    POP BC
    POP AF
    RET

; th_add: a thing at G_S: picture A, flags B, light C (24 at most).
th_add:
    PUSH AF
    LD A,(G_NTH)
    CP NTH
    JR C,ta_room
    POP AF
    RET
ta_room:
    INC A
    LD (G_NTH),A
    POP AF
    LD HL,(G_T+30)
    LD DE,(G_SX)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(G_SY)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(G_SZ)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),A
    INC HL
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD (G_T+30),HL
    RET

; --- The HUD: drawn on the X2 before each frame is shown (E3D_HUD) ---

; fh_hud: the crosshair, health, armor, ammunition and frags, the latest
; message, and the scoreboard once the match is over.
fh_hud:
    CALL fh_me_iy
    LD A,(G_OVER)
    OR A
    JP NZ,hud_scores
    LD A,(IY+PL_ST)
    CP 1
    JR NZ,hud_status
    ; the crosshair
    LD HL,158
    LD DE,119
    LD BC,0x0501          ; 5 x 1
    CALL hud_rect
    LD HL,160
    LD DE,117
    LD BC,0x0105
    CALL hud_rect
hud_status:
    ; health, bottom left (red when low)
    LD A,'+'
    LD (G_NUM),A
    LD L,(IY+PL_HP)
    LD H,(IY+PL_HP+1)
    CALL hud_number
    LD C,INK_WHITE
    LD A,(IY+PL_HP+1)
    OR A
    JR NZ,hud_hp
    LD A,(IY+PL_HP)
    CP 26
    JR NC,hud_hp
    LD C,INK_RED
hud_hp:
    LD HL,4
    CALL hud_text_num
    ; armor
    LD A,(IY+PL_AR)
    OR A
    JR Z,hud_ammo
    LD L,A
    LD H,0
    LD A,'A'
    LD (G_NUM),A
    CALL hud_number
    LD C,INK_GOLD
    LD HL,52
    CALL hud_text_num
hud_ammo:
    ; the weapon's number and its ammunition, bottom right
    LD A,(IY+PL_WPN)
    OR A
    JR Z,hud_frags
    CALL wp_ammo_at
    LD L,(HL)
    LD H,0
    LD A,(IY+PL_WPN)
    LD E,A
    LD D,0
    PUSH HL
    LD HL,hud_wletter
    ADD HL,DE
    LD A,(HL)
    POP HL
    LD (G_NUM),A
    CALL hud_number
    LD C,INK_WHITE
    LD HL,276
    CALL hud_text_num
hud_frags:
    ; frags, top left
    LD L,(IY+PL_FRAG)
    LD H,(IY+PL_FRAG+1)
    LD A,'F'
    LD (G_NUM),A
    CALL hud_number
    LD C,INK_WHITE
    LD HL,4
    LD B,4
    CALL hud_text_at
    ; the time left, top right (m:ss)
    LD A,(CFG_TIME)
    OR A
    JR Z,hud_msg
    LD B,A
    LD HL,0
    LD DE,1500
hud_min:
    ADD HL,DE
    DJNZ hud_min
    EX DE,HL
    CALL fh_played
    EX DE,HL
    OR A
    SBC HL,DE
    JR NC,hud_left
    LD HL,0
hud_left:
    LD DE,25
    CALL divu             ; seconds left (9:59 at most shown)
    LD DE,600
    OR A
    SBC HL,DE
    ADD HL,DE
    JR C,hud_secs
    LD HL,599
hud_secs:
    PUSH HL
    LD DE,60
    CALL divu             ; minutes
    LD A,L
    ADD A,'0'
    LD (G_NUM),A
    LD A,':'
    LD (G_NUM+1),A
    ADD HL,HL
    ADD HL,HL             ; 4 m
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 64 m
    OR A
    SBC HL,DE             ; 60 m
    EX DE,HL
    POP HL
    OR A
    SBC HL,DE             ; the seconds, 0-59
    LD A,L
    LD B,'0'-1
hud_tens:
    INC B
    SUB 10
    JR NC,hud_tens
    ADD A,10+'0'
    LD (G_NUM+3),A
    LD A,B
    LD (G_NUM+2),A
    XOR A
    LD (G_NUM+4),A
    LD HL,G_NUM
    LD DE,284
    LD B,4
    LD C,INK_WHITE
    CALL hud_text
hud_msg:
    ; the message, under it
    LD A,(G_MSGT)
    OR A
    RET Z
    LD HL,G_MSGBUF
    LD DE,4
    LD B,24
    LD C,INK_WHITE
    JP hud_text

hud_wletter: DB "PSNGRL"          ; the weapons' letters

; hud_text_num: the number at G_NUM, at x HL on the bottom line, ink C.
hud_text_num:
    LD B,222
hud_text_at:
    EX DE,HL
    LD HL,G_NUM
    JP hud_text

; hud_number: G_NUM = its first character (already there), then HL as a
; signed number (-999..999), 0-terminated.
hud_number:
    LD IX,G_NUM+1
    XOR A
    LD (G_HUDY),A         ; no digit yet
    BIT 7,H
    JR Z,hn_pos
    LD (IX+0),'-'
    INC IX
    CALL neg_hl
hn_pos:
    LD DE,100
    CALL hn_digit
    LD DE,10
    CALL hn_digit
    LD A,L
    ADD A,'0'
    LD (IX+0),A
    LD (IX+1),0
    RET
; hn_digit: HL's digit for DE, put unless it is a leading 0.
hn_digit:
    LD B,'0'-1
hnd_sub:
    INC B
    OR A
    SBC HL,DE
    JR NC,hnd_sub
    ADD HL,DE
    LD A,B
    CP '0'
    JR NZ,hnd_put
    LD A,(G_HUDY)
    OR A
    RET Z
    LD A,'0'
hnd_put:
    LD (IX+0),A
    INC IX
    LD A,1
    LD (G_HUDY),A
    RET

; hud_scores: the match is over: the winner, then everyone by frags, each
; in their own colour.
hud_scores:
    CALL hs_order
    LD A,(G_TALLY)
    CALL name_of
    LD DE,G_MSGBUF
    CALL mf_copy
    LD HL,hs_wins
    CALL mf_copy
    XOR A
    LD (DE),A
    LD HL,G_MSGBUF
    LD DE,96
    LD B,32
    LD A,(G_TALLY)
    CALL ink_of
    CALL hud_text
    LD C,0                ; the line
hs_one:
    PUSH BC
    LD HL,G_TALLY
    LD B,0
    ADD HL,BC
    LD A,(HL)
    CP 0xFF
    JR Z,hs_next
    PUSH AF
    CALL pl_at
    PUSH IX
    POP IY
    POP AF
    PUSH AF
    CALL name_of          ; HL = the name
    LD DE,G_MSGBUF
    CALL mf_copy
    LD A,' '
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    PUSH DE
    LD L,(IY+PL_FRAG)
    LD H,(IY+PL_FRAG+1)
    LD A,' '
    LD (G_NUM),A
    CALL hud_number
    POP DE
    LD HL,G_NUM+1
hs_num:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JR NZ,hs_num
    POP AF
    CALL ink_of
    POP DE                ; the line (E)
    PUSH DE
    LD A,E
    ADD A,A
    ADD A,A               ; 4 a line
    LD B,A
    ADD A,A
    ADD A,A               ; 16 a line
    ADD A,B               ; 20 a line
    ADD A,60
    LD B,A
    LD HL,G_MSGBUF
    LD DE,104
    CALL hud_text
hs_next:
    POP BC
    INC C
    LD A,C
    CP NPL
    JR C,hs_one
    LD IY,PLAYERS
    RET
hs_wins:    DB " WINS",0

; hs_order: G_TALLY = the players' numbers by frags, most first (those not
; playing last, 0xFF).
hs_order:
    LD HL,G_TALLY
    LD IX,PLAYERS
    LD B,NPL
    LD C,0
hso_fill:
    LD A,(IX+PL_ST)
    OR A
    LD A,C
    JR NZ,hso_in
    LD A,0xFF
hso_in:
    LD (HL),A
    INC HL
    LD DE,PL_SIZE
    ADD IX,DE
    INC C
    DJNZ hso_fill
    ; a bubble sort, NPL - 1 passes
    LD B,NPL-1
hso_pass:
    PUSH BC
    LD HL,G_TALLY
    LD B,NPL-1
hso_pair:
    PUSH BC
    LD A,(HL)
    CALL hso_key          ; DE = the first's
    PUSH DE
    INC HL
    LD A,(HL)
    CALL hso_key          ; DE = the second's
    DEC HL
    EX (SP),HL            ; HL = the first's, the pair kept
    EX DE,HL              ; HL = the second's, DE = the first's
    OR A
    SBC HL,DE
    POP HL
    JR C,hso_keep
    JR Z,hso_keep
    LD A,(HL)             ; the second has more: swap them
    INC HL
    LD C,(HL)
    LD (HL),A
    DEC HL
    LD (HL),C
hso_keep:
    INC HL
    POP BC
    DJNZ hso_pair
    POP BC
    DJNZ hso_pass
    RET
; hso_key: DE = player A's frags as an unsigned order (0 when not playing).
hso_key:
    LD DE,0
    CP 0xFF
    RET Z
    PUSH IX
    CALL pl_at
    LD E,(IX+PL_FRAG)
    LD A,(IX+PL_FRAG+1)
    XOR 0x80
    LD D,A
    POP IX
    RET

; ink_of: C = player A's ink (ramp A+1, shade 13).
ink_of:
    INC A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,13
    LD C,A
    RET

; name_of: HL = player A's name ("YOU" for slot 0 in single player, "RED" in multiplayer).
name_of:
    OR A
    JR NZ,no_other
    LD A,(CFG_NET)
    OR A
    LD HL,names
    RET Z
    LD HL,name_red
    RET
no_other:
    LD HL,names
no_skip:
    LD B,A
no_char:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,no_char
    DJNZ no_char
    RET
name_red:   DB "RED",0
names:      DB "YOU",0,"BLUE",0,"GREEN",0,"GOLD",0,"CYAN",0,"PINK",0,"ORANGE",0,"SILVER",0

; msg_frag: the message for player A fragging player C (A = C: it died by
; its own hand or the arena's).
msg_frag:
    LD B,A
    PUSH BC
    LD DE,G_MSGBUF
    CP C
    JR Z,mf_died
    CALL name_of
    CALL mf_copy
    LD HL,mf_fragged
    CALL mf_copy
    POP BC
    LD A,C
    CALL name_of
    CALL mf_copy
    JR mf_end
mf_died:
    POP BC
    CALL name_of
    CALL mf_copy
    LD HL,mf_died_t
    CALL mf_copy
mf_end:
    XOR A
    LD (DE),A
    LD A,75
    LD (G_MSGT),A
    RET
mf_copy:
    LD A,(HL)
    OR A
    RET Z
    LD (DE),A
    INC HL
    INC DE
    JR mf_copy
mf_fragged: DB " FRAGGED ",0
mf_died_t:  DB " DIED",0

; hud_hdr: fill G_GLYPH[0..7] with (1, A=op, C=len, 0, 0, 0, 0, 0), IX = G_GLYPH.
; Preserves DE, HL.
hud_hdr:
    LD IX,G_GLYPH
    LD (IX+0),1
    LD (IX+1),A
    LD (IX+2),C
    PUSH HL
    LD HL,G_GLYPH+3
    LD B,5
hh_z:
    LD (HL),0
    INC HL
    DJNZ hh_z
    POP HL
    RET

; hud_text: the text at HL (0-terminated) at x DE, y B, ink C, each
; character 8 x 16 (a 4 x 8 glyph twice its size) on black.
hud_text:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    PUSH DE
    PUSH BC
    CALL glyph_of         ; HL = its 4 bytes
    LD A,6                ; DrawGlyph
    LD C,12
    CALL hud_hdr
    POP BC
    POP DE
    PUSH DE
    PUSH BC
    LD (IX+8),E
    LD (IX+9),D
    LD (IX+10),B
    LD (IX+11),0
    LD (IX+12),C
    LD (IX+13),0          ; black
    LD DE,G_GLYPH+14
    LD BC,4
    LDIR
    LD (IX+18),2
    LD (IX+19),2
    LD HL,G_GLYPH
    LD D,20
    CALL e3d_x2_submit
    POP BC
    POP DE
    POP HL
    INC HL
    LD A,E
    ADD A,8
    LD E,A
    JR NC,hud_text
    INC D
    JR hud_text

; hud_rect: a rectangle at (HL, DE), B wide, C high, white.
hud_rect:
    PUSH BC
    LD A,2                ; FillRectangle
    LD C,9
    CALL hud_hdr
    POP BC
    LD (IX+8),L
    LD (IX+9),H
    LD (IX+10),E
    LD (IX+11),D
    LD (IX+12),B
    LD (IX+13),0
    LD (IX+14),C
    LD (IX+15),0
    LD (IX+16),INK_WHITE
    LD HL,G_GLYPH
    LD D,17
    JP e3d_x2_submit

; glyph_of: HL = the glyph of character A (a space when there is none).
glyph_of:
    LD HL,font_sym
    LD B,0
    CP '0'
    JR C,go_sym
    CP '9'+1
    JR NC,go_letter
    SUB '0'-1
    JR go_at
go_letter:
    CP 'A'
    JR C,go_sym
    CP 'Z'+1
    JR NC,go_sym
    SUB 'A'-11
    JR go_at
go_sym:
    ; the others: as the table at font_sym lists them
    LD C,A
    LD B,37
go_sym_next:
    LD A,(HL)
    OR A
    JR Z,go_space
    CP C
    JR Z,go_found
    INC HL
    INC B
    JR go_sym_next
go_space:
    XOR A
    JR go_at
go_found:
    LD A,B
go_at:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,font
    ADD HL,DE
    RET
font_sym:   DB "+-:!/",0

    INCLUDE "FHFONT.ASM"
