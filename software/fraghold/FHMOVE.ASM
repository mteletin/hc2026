; ===========================================================================
; FHMOVE.ASM -- FRAGHOLD's players: coming in at a spawn point, a tick of
; turning, running, jumping and falling, the arena's volumes (the pit, the
; air lift), and the world's solid parts for points and lines (what a shot
; or a bot's eyes meet).
; How:         a player moves as the engine moves its camera: the player is
;              put in the camera's place (eye, cell, standing), the engine's
;              e3d_move2 slides its box along the brushes and up steps,
;              e3d_drop lowers it, and the player takes the camera's place
;              back. Its speed is in 1/256 units a tick (the spec's numbers:
;              280 units a second running, 140 crouched, jump 270 up,
;              gravity 800), its position keeps the fractions. The box is
;              the engine's (32 across, 56 high, the eye 48 above the feet);
;              crouching lowers the eye 20 and slows; its box is
;              36 high then (FHCROUCH).
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

RUN_SPEED   EQU 2867          ; 280 units a second, in 1/256 units a tick
CROUCH_SPEED EQU 1434         ; 140
JUMP_SPEED  EQU 2765          ; 270 up: about 45 units high
GRAVITY     EQU 328           ; 800 units a second a second
FALL_MOST   EQU -7680         ; 750 units a second down at most
CROUCH_EYE  EQU 20            ; how much lower a crouched eye is

; pl_spawn: player IY comes in at the spawn point farthest from the others
; (the first of equals), facing its way, with 100 health, the pistol, and
; two seconds of a faint shield.
pl_spawn:
    LD A,(G_NSP)
    OR A
    JR NZ,ps_some
    ; no spawn points: the level's start
    LD IX,(E3D_WORLDP)
    LD L,(IX+12)
    LD H,(IX+13)
    LD (G_SX),HL
    LD L,(IX+14)
    LD H,(IX+15)
    LD (G_SY),HL
    LD L,(IX+16)
    LD H,(IX+17)
    LD (G_SZ),HL
    LD A,(IX+11)
    LD (G_T+8),A
    JR ps_put
ps_some:
    LD (G_T+6),A          ; spawn points left
    LD HL,0
    LD (G_T+2),HL         ; the best distance so far
    LD HL,(G_SPAWNP)
    LD (G_T+4),HL         ; the best one
    LD (G_T),HL           ; the one being tried
ps_try:
    CALL ps_nearest       ; HL = how near the nearest other player is to it
    LD DE,(G_T+2)
    OR A
    SBC HL,DE
    JR C,ps_next
    JR Z,ps_next
    ADD HL,DE
    LD (G_T+2),HL
    LD HL,(G_T)
    LD (G_T+4),HL
ps_next:
    LD HL,(G_T)
    LD DE,7
    ADD HL,DE
    LD (G_T),HL
    LD HL,G_T+6
    DEC (HL)
    JR NZ,ps_try
    LD HL,(G_T+4)
    LD DE,G_SX
    LD BC,6
    LDIR
    LD A,(HL)
    LD (G_T+8),A          ; its yaw
ps_put:
    LD HL,(G_SX)
    LD (IY+PL_X),L
    LD (IY+PL_X+1),H
    LD HL,(G_SY)
    LD DE,E3D_EYE2        ; the eye above the point (its centre)
    ADD HL,DE
    LD (IY+PL_Y),L
    LD (IY+PL_Y+1),H
    LD HL,(G_SZ)
    LD (IY+PL_Z),L
    LD (IY+PL_Z+1),H
    LD A,(G_T+8)
    LD (IY+PL_YAW+1),A
    XOR A
    LD (IY+PL_YAW),A
    LD (IY+PL_PIT),A
    LD (IY+PL_FX),A
    LD (IY+PL_FY),A
    LD (IY+PL_FZ),A
    LD (IY+PL_VX),A
    LD (IY+PL_VX+1),A
    LD (IY+PL_VY),A
    LD (IY+PL_VY+1),A
    LD (IY+PL_VZ),A
    LD (IY+PL_VZ+1),A
    LD (IY+PL_GND),A
    LD (IY+PL_HP+1),A
    LD (IY+PL_AR),A
    LD (IY+PL_WPN),A
    LD (IY+PL_COOL),A
    LD (IY+PL_INV),A
    LD (IY+PL_INV+1),A
    LD (IY+PL_SHLD+1),A
    LD (IY+PL_RESP),A
    LD (IY+PL_CROUCH),A
    LD (IY+PL_FIRE),A
    LD (IY+PL_HURT),A
    LD (IY+PL_BRJ),A
    LD (IY+PL_PREV),A
    LD (IY+PL_LASTT),A
    LD B,5
    PUSH IY
    POP HL
    LD DE,PL_AMMO
    ADD HL,DE
ps_ammo:
    LD (HL),A
    INC HL
    DJNZ ps_ammo
    LD (IY+PL_HP),100
    LD (IY+PL_HAVE),1     ; the pistol
    LD (IY+PL_SHLD),50    ; two seconds of shield
    LD (IY+PL_LAST),0xFF
    LD (IY+PL_BTGT),0xFF
    LD (IY+PL_ST),1
    LD A,SND_RESPAWN
    CALL snd_player
    ; its cell: found from the level's start cell
    LD IX,(E3D_WORLDP)
    LD A,(IX+10)
    LD (IY+PL_CELL),A
    CALL pl_to_cam
    CALL e3d_find_cell
    JP cam_to_pl

; ps_nearest: HL = the distance from the spawn point at (G_T) to the nearest
; other living player (16383 when there is none), plus a random 0-31 so equal
; points take turns.
ps_nearest:
    LD HL,16383
    LD (G_T+10),HL
    LD IX,PLAYERS
    LD B,NPL
psn_pl:
    PUSH BC
    LD A,(IX+PL_ST)
    CP 1
    JR NZ,psn_next
    PUSH IX
    POP HL
    PUSH IY
    POP DE
    OR A
    SBC HL,DE
    JR Z,psn_next         ; itself
    LD HL,(G_T)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH DE               ; its x
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL                ; its y (the centre)
    LD E,(HL)
    INC HL
    LD D,(HL)             ; its z
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    OR A
    SBC HL,DE
    PUSH HL               ; dz
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    OR A
    SBC HL,BC
    LD B,H
    LD C,L                ; dy
    POP HL
    POP DE
    PUSH HL
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    OR A
    SBC HL,DE
    EX DE,HL              ; dx
    POP HL                ; dz
    PUSH IX
    CALL dist3
    POP IX
    LD DE,(G_T+10)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR NC,psn_next
    LD (G_T+10),HL
psn_next:
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    DJNZ psn_pl
    CALL rand
    AND 31
    LD E,A
    LD D,0
    LD HL,(G_T+10)
    ADD HL,DE
    RET

; pl_to_cam: the engine's camera in player IY's place (eye, cell, standing).
pl_to_cam:
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD (E3D_CAMX),HL
    LD L,(IY+PL_Y)
    LD H,(IY+PL_Y+1)
    LD (E3D_CAMY),HL
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD (E3D_CAMZ),HL
    LD A,(IY+PL_CELL)
    LD (E3D_CELL),A
    LD A,(IY+PL_GND)
    LD (E3D_P_MGND),A
    RET

; cam_to_pl: player IY where the camera is.
cam_to_pl:
    LD HL,(E3D_CAMX)
    LD (IY+PL_X),L
    LD (IY+PL_X+1),H
    LD HL,(E3D_CAMY)
    LD (IY+PL_Y),L
    LD (IY+PL_Y+1),H
    LD HL,(E3D_CAMZ)
    LD (IY+PL_Z),L
    LD (IY+PL_Z+1),H
    LD A,(E3D_CELL)
    LD (IY+PL_CELL),A
    RET

; pl_tick: player IY's tick, from its input: dead, its wait to come back;
; alive, it turns, runs, jumps, falls, meets the arena's volumes, picks up
; what it touches and fires.
pl_tick:
    LD A,(IY+PL_ST)
    CP 2
    JR NZ,pt_alive
    LD A,(IY+PL_RESP)
    DEC A
    LD (IY+PL_RESP),A
    RET NZ
    JP pl_spawn
pt_alive:
    ; the turn and the look (quarter steps)
    LD A,(IY+PL_IN+IN_TURN)
    CALL sext_a
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; x 64: the yaw's 1/65536ths
    LD E,(IY+PL_YAW)
    LD D,(IY+PL_YAW+1)
    ADD HL,DE
    LD (IY+PL_YAW),L
    LD (IY+PL_YAW+1),H
    LD A,(IY+PL_IN+IN_LOOK)
    ADD A,(IY+PL_PIT)
    JP PO,pt_look         ; no overflow
    LD A,(IY+PL_IN+IN_LOOK)
    RLA
    LD A,124
    JR NC,pt_look
    LD A,-124
pt_look:
    CP 125
    JR C,pt_lk_ok
    CP -124
    JR NC,pt_lk_ok
    BIT 7,A
    LD A,124
    JR Z,pt_lk_ok
    LD A,-124
pt_lk_ok:
    LD (IY+PL_PIT),A
    CALL wp_choose        ; the weapon it asks for
    ; crouched while the key is held; up again only where the whole box fits
    LD A,(IY+PL_IN+IN_B)
    AND 1 << B_CROUCH
    JR Z,pt_stand
    LD (IY+PL_CROUCH),1
    JR pt_wish
pt_stand:
    LD A,(IY+PL_CROUCH)
    OR A
    JR Z,pt_wish
    CALL fh_can_stand
    JR NC,pt_wish         ; no room: it stays down
    LD (IY+PL_CROUCH),0
pt_wish:
    CALL pl_wish          ; G_EX, G_EZ: the speed it wants
    LD A,(IY+PL_GND)
    OR A
    JR Z,pt_air
    ; standing: half the way to it each tick
    LD L,(IY+PL_VX)
    LD H,(IY+PL_VX+1)
    LD DE,(G_EX)
    CALL pt_half
    LD (IY+PL_VX),L
    LD (IY+PL_VX+1),H
    LD L,(IY+PL_VZ)
    LD H,(IY+PL_VZ+1)
    LD DE,(G_EZ)
    CALL pt_half
    LD (IY+PL_VZ),L
    LD (IY+PL_VZ+1),H
    LD A,(IY+PL_IN+IN_B)
    AND 1 << B_JUMP
    JR Z,pt_fall
    LD (IY+PL_VY),JUMP_SPEED & 255
    LD (IY+PL_VY+1),JUMP_SPEED >> 8
    LD (IY+PL_GND),0
    LD A,SND_JUMP
    CALL snd_player
    JR pt_fall
pt_air:
    ; in the air: a sixteenth of the way, and only while it steers
    LD A,(IY+PL_IN+IN_B)
    AND 0x0F
    JR Z,pt_fall
    LD L,(IY+PL_VX)
    LD H,(IY+PL_VX+1)
    LD DE,(G_EX)
    CALL pt_sixteenth
    LD (IY+PL_VX),L
    LD (IY+PL_VX+1),H
    LD L,(IY+PL_VZ)
    LD H,(IY+PL_VZ+1)
    LD DE,(G_EZ)
    CALL pt_sixteenth
    LD (IY+PL_VZ),L
    LD (IY+PL_VZ+1),H
pt_fall:
    LD L,(IY+PL_VY)
    LD H,(IY+PL_VY+1)
    LD DE,-GRAVITY
    ADD HL,DE
    LD DE,FALL_MOST
    PUSH HL
    OR A
    SBC HL,DE             ; signed: v - most
    POP HL
    JP P,pt_fl_ok
    LD HL,FALL_MOST
pt_fl_ok:
    LD (IY+PL_VY),L
    LD (IY+PL_VY+1),H
    CALL pl_volumes       ; the air lift's push (and the pit)
    LD A,(IY+PL_ST)
    CP 1
    RET NZ                ; the pit took it
    CALL pl_physics
    CALL pl_volumes
    LD A,(IY+PL_ST)
    CP 1
    RET NZ
    ; the running pictures
    LD A,(IY+PL_IN+IN_B)
    AND 0x0F
    JR Z,pt_still
    INC (IY+PL_ANIM)
    JR pt_items
pt_still:
    LD (IY+PL_ANIM),0
pt_items:
    CALL pk_touch
    CALL wp_tick
    JP pl_timers

; pt_half: HL = HL + (DE - HL) / 2.
pt_half:
    EX DE,HL
    OR A
    SBC HL,DE
    SRA H
    RR L
    ADD HL,DE
    RET

; pt_sixteenth: HL = HL + (DE - HL) / 16.
pt_sixteenth:
    EX DE,HL
    OR A
    SBC HL,DE
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    ADD HL,DE
    RET

; pl_wish: (G_EX, G_EZ) = the speed player IY's keys ask for: forward along
; its yaw, sideways along its right (cos y, -sin y), 280 (140 crouched) units
; a second, 0.71 of it on a diagonal.
pl_wish:
    LD HL,0
    LD (G_EX),HL
    LD (G_EZ),HL
    LD A,(IY+PL_IN+IN_B)
    LD C,0                ; forward: +1, -1, 0
    BIT B_FWD,A
    JR Z,pw_nf
    INC C
pw_nf:
    BIT B_BACK,A
    JR Z,pw_nb
    DEC C
pw_nb:
    LD B,0                ; right
    BIT B_RIGHT,A
    JR Z,pw_nr
    INC B
pw_nr:
    BIT B_LEFT,A
    JR Z,pw_nl
    DEC B
pw_nl:
    LD A,B
    OR C
    RET Z
    LD (G_T+16),BC        ; C forward, B right
    LD HL,RUN_SPEED
    LD A,(IY+PL_CROUCH)
    OR A
    JR Z,pw_speed
    LD HL,CROUCH_SPEED
pw_speed:
    LD A,B
    OR A
    JR Z,pw_one
    LD A,C
    OR A
    JR Z,pw_one
    ; a diagonal: x 181 / 256
    EX DE,HL
    LD BC,181
    CALL mul_q8
pw_one:
    LD (G_T+18),HL        ; the speed
    LD A,(IY+PL_YAW+1)
    CALL sin_a
    LD BC,(G_T+18)
    CALL mul_q14
    LD (G_T+20),HL        ; s = speed sin y
    LD A,(IY+PL_YAW+1)
    CALL cos_a
    LD BC,(G_T+18)
    CALL mul_q14
    LD (G_T+22),HL        ; c = speed cos y
    ; x = f s + r c, z = f c - r s
    LD BC,(G_T+16)
    LD A,C
    LD HL,(G_T+20)
    CALL pw_times
    PUSH HL
    LD BC,(G_T+16)
    LD A,B
    LD HL,(G_T+22)
    CALL pw_times
    POP DE
    ADD HL,DE
    LD (G_EX),HL
    LD BC,(G_T+16)
    LD A,C
    LD HL,(G_T+22)
    CALL pw_times
    PUSH HL
    LD BC,(G_T+16)
    LD A,B
    NEG
    LD HL,(G_T+20)
    CALL pw_times
    POP DE
    ADD HL,DE
    LD (G_EZ),HL
    RET
; pw_times: HL = HL x A (A -1, 0 or 1).
pw_times:
    OR A
    JR NZ,pwt_some
    LD HL,0
    RET
pwt_some:
    RET P
    JP neg_hl

; pl_physics: player IY moved by its speed: across (the engine's slide and
; steps), then up or down; a wall stops the speed against it, a floor or a
; ceiling the vertical speed.
pl_physics:
    CALL pl_to_cam
    ; x: the whole units of the fraction plus the speed
    LD L,(IY+PL_FX)
    LD H,0
    LD E,(IY+PL_VX)
    LD D,(IY+PL_VX+1)
    ADD HL,DE
    LD (IY+PL_FX),L
    LD A,H
    CALL sext_a
    LD (E3D_P_DX),HL
    LD (G_T+24),HL
    LD L,(IY+PL_FZ)
    LD H,0
    LD E,(IY+PL_VZ)
    LD D,(IY+PL_VZ+1)
    ADD HL,DE
    LD (IY+PL_FZ),L
    LD A,H
    CALL sext_a
    LD (E3D_P_DZ),HL
    LD (G_T+26),HL
    LD HL,(E3D_CAMX)
    LD (G_T+28),HL
    LD HL,(E3D_CAMZ)
    LD (G_T+30),HL
    ; skip horizontal slide/collision when stationary on X and Z
    LD HL,(G_T+24)
    LD A,H
    OR L
    LD HL,(G_T+26)
    OR H
    OR L
    JR Z,pp_zok
    LD A,(IY+PL_CROUCH)
    OR A
    JR Z,pp_upright
    CALL fh_move_c        ; crouched: its own box (FHCROUCH)
    JR pp_moved
pp_upright:
    CALL e3d_move2
pp_moved:
    ; stopped short on an axis: no speed along it
    LD HL,(E3D_CAMX)
    LD DE,(G_T+28)
    OR A
    SBC HL,DE
    LD DE,(G_T+24)
    OR A
    SBC HL,DE
    JR Z,pp_xok
    XOR A
    LD (IY+PL_VX),A
    LD (IY+PL_VX+1),A
pp_xok:
    LD HL,(E3D_CAMZ)
    LD DE,(G_T+30)
    OR A
    SBC HL,DE
    LD DE,(G_T+26)
    OR A
    SBC HL,DE
    JR Z,pp_zok
    XOR A
    LD (IY+PL_VZ),A
    LD (IY+PL_VZ+1),A
pp_zok:
    ; y
    LD L,(IY+PL_FY)
    LD H,0
    LD E,(IY+PL_VY)
    LD D,(IY+PL_VY+1)
    ADD HL,DE
    LD (IY+PL_FY),L
    LD A,H
    OR A
    JR Z,pp_done          ; no whole unit this tick
    BIT 7,A
    JR Z,pp_up
    NEG
    CP 128
    JR C,pp_down
    LD A,127
pp_down:
    LD B,A
    CALL e3d_drop
    LD A,0
    JR NC,pp_air          ; fell all the way
    ; landed
    LD (IY+PL_VY),A
    LD (IY+PL_VY+1),A
    LD (IY+PL_FY),A
    INC A
pp_air:
    LD (IY+PL_GND),A
    JR pp_done
pp_up:
    LD (IY+PL_GND),0
    CALL fh_rise
    JR NC,pp_done
    XOR A                 ; its head met something
    LD (IY+PL_VY),A
    LD (IY+PL_VY+1),A
pp_done:
    CALL e3d_find_cell
    JP cam_to_pl

; fh_rise: the camera raised by up to A units (1..127), as far as the
; brushes let it (the engine's e3d_drop the other way). CF = 1 when one
; stopped it short.
fh_rise:
    LD (G_RHI),A
    CALL fr_free
    JR NC,fr_part
    LD A,(G_RHI)
    CALL fr_go
    OR A
    RET
fr_part:
    XOR A
    LD (G_RLO),A
fr_halve:
    LD A,(G_RLO)
    LD B,A
    LD A,(G_RHI)
    SUB B
    CP 2
    JR C,fr_short
    SRL A
    ADD A,B
    PUSH AF
    CALL fr_free
    POP BC
    LD A,B
    JR NC,fr_hi
    LD (G_RLO),A
    JR fr_halve
fr_hi:
    LD (G_RHI),A
    JR fr_halve
fr_short:
    LD A,(G_RLO)
    CALL fr_go
    SCF
    RET
; fr_free: CF = 1 when the box fits A units above the camera.
fr_free:
    PUSH AF
    CALL e3d_here
    POP AF
    LD E,A
    LD D,0
    LD HL,(E3D_P_QY)
    ADD HL,DE
    LD (E3D_P_QY),HL
    CALL e3d_blocked
    CCF
    RET
; fr_go: the camera A units higher.
fr_go:
    LD E,A
    LD D,0
    LD HL,(E3D_CAMY)
    ADD HL,DE
    LD (E3D_CAMY),HL
    RET

; pl_volumes: player IY in the arena's volumes: a hazard (the pit) kills it,
; an air lift pushes it up at the lift's speed. Its centre is what counts.
pl_volumes:
    LD A,(G_NVOL)
    OR A
    RET Z
    LD B,A
    LD HL,(G_VOLP)
pv_vol:
    PUSH BC
    PUSH HL
    POP IX
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    CALL pv_axis
    JR NC,pv_next
    LD L,(IY+PL_Y)
    LD H,(IY+PL_Y+1)
    LD DE,-20             ; the centre: 20 under the eye
    ADD HL,DE
    INC IX
    INC IX
    INC IX
    INC IX
    CALL pv_axis
    DEC IX
    DEC IX
    DEC IX
    DEC IX
    JR NC,pv_next
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD DE,8
    ADD IX,DE
    CALL pv_axis
    PUSH AF
    LD DE,-8
    ADD IX,DE             ; (its carry is not the test's)
    POP AF
    JR NC,pv_next
    LD A,(IX+12)
    CP 1
    JR NZ,pv_lift
    ; the pit
    POP BC
    LD A,(IY+PL_LASTT)
    OR A
    LD A,(IY+PL_LAST)
    JR NZ,pv_blame
    LD A,(IY+PL_NUM)      ; nobody to blame: its own
pv_blame:
    JP pl_die
pv_lift:
    ; up at its speed: 256 / 25 = 10.24 of a unit a second's 1/256 a tick
    LD L,(IX+13)
    LD H,(IX+14)
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL             ; x 10
    SRL D
    RR E
    SRL D
    RR E
    ADD HL,DE             ; x 10.25
    LD E,(IY+PL_VY)
    LD D,(IY+PL_VY+1)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JP M,pv_next          ; already faster
    LD (IY+PL_VY),L
    LD (IY+PL_VY+1),H
    LD (IY+PL_GND),0
pv_next:
    PUSH IX
    POP HL
    LD DE,15
    ADD HL,DE
    POP BC
    DEC B
    JP NZ,pv_vol
    RET
; pv_axis: CF = 1 when lo <= HL <= hi, the pair at IX (s16).
pv_axis:
    LD E,(IX+0)
    LD D,(IX+1)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JP M,pv_out
    LD E,(IX+2)
    LD D,(IX+3)
    EX DE,HL
    OR A
    SBC HL,DE
    JP M,pv_out
    SCF
    RET
pv_out:
    OR A
    RET

; --- The world's solid parts ---

; fh_solid: CF = 1 when the point (E3D_P_QX, QY, QZ) is solid: in no cell,
; or inside one of the detail brushes near its cell (flags bit 1: a point in
; a cell can be in no other brush). A level from hc world has them first in
; each cell's list, its entry's last byte 1 + how many, and only those are
; walked; a last byte of 0 (a level made before) walks the whole list. G_CELL
; is where to look first (0xFF anywhere), and the cell found.
fh_solid:
    LD A,(G_CELL)
    CP 0xFF
    JR Z,fs_find
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    JR C,fs_brushes
fs_find:
    CALL e3d_th_find
    LD (G_CELL),A
    CP 0xFF
    SCF
    RET Z                 ; outside every cell
fs_brushes:
    LD IX,(E3D_WORLDP)
    LD L,(IX+30)
    LD H,(IX+31)
    LD A,(G_CELL)
    LD E,A
    LD D,0
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE             ; its list's entry
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD B,(HL)             ; the brushes near
    INC HL
    LD A,(HL)             ; 1 + its detail brushes, first (0: walk them all)
    SUB 1
    JR C,fs_all
    LD B,A
fs_all:
    LD A,B
    OR A
    RET Z                 ; none to walk: CF = 0
    LD HL,(E3D_WORLDP)
    ADD HL,DE
fs_brush:
    PUSH BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    PUSH HL               ; its number
    ADD HL,HL
    ADD HL,HL
    LD IX,(E3D_WORLDP)
    LD E,(IX+22)
    LD D,(IX+23)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE             ; its table entry
    LD (G_FSE),HL
    INC HL
    INC HL
    INC HL
    LD A,(HL)             ; its flags
    POP HL
    BIT 1,A
    JR Z,fs_skip          ; not a detail brush (a level made before)
    PUSH AF
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 x its number
    LD IX,(E3D_WORLDP)
    LD E,(IX+28)
    LD D,(IX+29)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    PUSH HL
    POP IX                ; its widened box
    CALL fs_inbox
    POP BC                ; its flags (B)
    JR NC,fs_skip
    BIT 0,B
    JR NZ,fs_hit          ; axis-aligned: its box is it
    LD HL,(G_FSE)
    CALL e3d_in_hull0
    JR C,fs_hit
fs_skip:
    POP HL
    POP BC
    DJNZ fs_brush
    OR A
    RET
fs_hit:
    POP HL
    POP BC
    SCF
    RET
; fs_inbox: CF = 1 when the point is strictly inside the brush's own box:
; the widened box at IX (x0, x1, y0, y1, z0, z1) less the player's box (16
; across, 8 above the eye, 48 under it).
fs_inbox:
    LD HL,(E3D_P_QX)
    LD BC,16
    LD DE,16
    CALL fs_axis
    RET NC
    INC IX
    INC IX
    INC IX
    INC IX
    LD HL,(E3D_P_QY)
    LD BC,8
    LD DE,48
    CALL fs_axis
    RET NC
    INC IX
    INC IX
    INC IX
    INC IX
    LD HL,(E3D_P_QZ)
    LD BC,16
    LD DE,16
; fs_axis: CF = 1 when (IX+0) + BC < HL < (IX+2) - DE.
fs_axis:
    PUSH HL
    PUSH DE
    LD E,(IX+0)
    LD D,(IX+1)
    EX DE,HL
    ADD HL,BC             ; lo
    EX DE,HL
    OR A
    SBC HL,DE             ; p - lo
    POP DE
    POP HL
    JP M,pv_out
    JP Z,pv_out
    PUSH HL
    LD L,(IX+2)
    LD H,(IX+3)
    OR A
    SBC HL,DE             ; hi
    POP DE
    OR A
    SBC HL,DE             ; hi - p
    JP M,pv_out
    JP Z,pv_out
    SCF
    RET

; fh_los: CF = 1 when the world blocks the line from (G_SX, G_SY, G_SZ) to
; (G_EX, G_EY, G_EZ): points every 12 units or so along it (the ends left
; out), each tried with fh_solid (the first solid one left in E3D_P_QX, QY,
; QZ). Lines longer than 2,400 units are blocked. Every other point, while
; the cell is known, tries only the cell's brushes and is kept: a cell is
; convex, so when the next point is still in it, so is the line between,
; and only when that one has left it is the kept one tried in full first.
; That halves the cells' planes tried, most of a line's cost.
fh_los:
    LD HL,(G_EX)
    LD DE,(G_SX)
    OR A
    SBC HL,DE
    LD (G_T),HL           ; dx
    LD HL,(G_EY)
    LD DE,(G_SY)
    OR A
    SBC HL,DE
    LD (G_T+2),HL         ; dy
    LD HL,(G_EZ)
    LD DE,(G_SZ)
    OR A
    SBC HL,DE
    LD (G_T+4),HL         ; dz
    LD DE,(G_T)
    LD BC,(G_T+2)
    CALL dist3
    LD DE,2400
    OR A
    SBC HL,DE
    ADD HL,DE
    CCF
    RET C                 ; too far
    LD DE,12
    CALL divu
    INC HL
    LD (G_LOSN),HL        ; the samples
    LD (G_LOSTOT),HL
    ; each axis: its whole step, the rest's sign and size, the error
    LD IX,G_LOSX
    LD HL,(G_T)
    LD DE,(G_SX)
    CALL los_axis
    LD IX,G_LOSY
    LD HL,(G_T+2)
    LD DE,(G_SY)
    CALL los_axis
    LD IX,G_LOSZ
    LD HL,(G_T+4)
    LD DE,(G_SZ)
    CALL los_axis
    LD A,0xFF
    LD (G_CELL),A
    XOR A
    LD (G_KEPT+6),A       ; no point kept
los_sample:
    LD HL,(G_LOSN)
    DEC HL
    LD (G_LOSN),HL
    LD A,H
    OR L
    RET Z                 ; reached the end: CF = 0
    LD IX,G_LOSX
    CALL los_step
    LD (E3D_P_QX),HL
    LD IX,G_LOSY
    CALL los_step
    LD (E3D_P_QY),HL
    LD IX,G_LOSZ
    CALL los_step
    LD (E3D_P_QZ),HL
    LD A,(G_LOSN)
    RRA
    JR C,los_full         ; an odd count left: in full (so the last one is)
    LD A,(G_CELL)
    INC A
    JR Z,los_full         ; no cell yet
    LD HL,E3D_P_QX
    LD DE,G_KEPT
    LD BC,6
    LDIR
    LD A,1
    LD (DE),A             ; kept
    CALL fs_brushes
    RET C
    JR los_sample
los_full:
    LD HL,G_KEPT+6
    LD A,(HL)
    LD (HL),0
    OR A
    JR Z,los_one          ; none kept
    LD A,(G_CELL)
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    JR NC,los_left
    CALL fs_brushes       ; still in the cell, and so was the kept point
    RET C
    JR los_sample
los_left:
    CALL los_swap
    CALL fh_solid         ; the kept point first
    RET C
    CALL los_swap
los_one:
    CALL fh_solid
    RET C
    JR los_sample
; los_swap: the point (E3D_P_QX, QY, QZ) and the kept one swapped.
los_swap:
    LD HL,E3D_P_QX
    LD DE,G_KEPT
    LD B,6
lsw_byte:
    LD C,(HL)
    LD A,(DE)
    LD (HL),A
    LD A,C
    LD (DE),A
    INC HL
    INC DE
    DJNZ lsw_byte
    RET
; los_axis: the axis record at IX (9 bytes: position, step, rest, sign,
; error) for a run HL from DE over G_LOSN samples.
los_axis:
    LD (IX+0),E
    LD (IX+1),D
    PUSH HL
    LD DE,(G_LOSN)
    CALL divs             ; the whole step
    LD (IX+2),L
    LD (IX+3),H
    EX DE,HL
    LD BC,(G_LOSN)
    PUSH IX
    CALL e3d_smul         ; step x n
    POP IX
    POP HL
    LD DE,(E3D_P_MMUL)
    OR A
    SBC HL,DE             ; the rest
    LD (IX+6),1
    BIT 7,H
    JR Z,la_pos
    LD (IX+6),-1
    CALL neg_hl
la_pos:
    LD (IX+4),L
    LD (IX+5),H
    LD (IX+7),0
    LD (IX+8),0
    RET
; los_step: HL = the axis at IX one sample on: the whole step, and one
; more along the rest's sign each time the error passes a whole sample.
los_step:
    LD L,(IX+0)
    LD H,(IX+1)
    LD E,(IX+2)
    LD D,(IX+3)
    ADD HL,DE
    LD (IX+0),L
    LD (IX+1),H
    LD L,(IX+7)
    LD H,(IX+8)
    LD E,(IX+4)
    LD D,(IX+5)
    ADD HL,DE             ; the error grows by the rest
    LD DE,(G_LOSTOT)
    OR A
    SBC HL,DE
    JR NC,ls_carry
    ADD HL,DE
    LD (IX+7),L
    LD (IX+8),H
    JR ls_pos
ls_carry:
    LD (IX+7),L
    LD (IX+8),H
    LD A,(IX+6)
    CALL sext_a
    LD E,(IX+0)
    LD D,(IX+1)
    ADD HL,DE
    LD (IX+0),L
    LD (IX+1),H
ls_pos:
    LD L,(IX+0)
    LD H,(IX+1)
    RET
