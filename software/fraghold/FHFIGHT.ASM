; ===========================================================================
; FHFIGHT.ASM -- FRAGHOLD's fighting: the six weapons, shots that hit at
; once (pistol, shotgun, lightning) and projectiles that fly (nails,
; grenades, rockets), explosions that hurt and push (a rocket at your own
; feet throws you up: the rocket jump), damage through armor and the
; shield, frags, the pickups and the players' timers.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

; The weapons: the ticks between shots, the ammunition (0xFF none), the
; kind (0 hit at once, 1 a projectile, 2 the beam), the damage, the
; pellets, their spread (in sixteenths of a yaw step: 4 x the most a pellet
; turns, in quarter steps), the projectile.
WT_COOL    EQU 0
WT_AMMO    EQU 1
WT_KIND    EQU 2
WT_DMG     EQU 3
WT_PELL    EQU 4
WT_SPREAD  EQU 5
WT_PROJ    EQU 6
WT_SIZE    EQU 7
wp_table:
    DB 8,0xFF,0,12,1,8,0      ; pistol: 3 a second, a slight spread
    DB 21,0,0,6,7,36,0        ; shotgun: 7 pellets in about 6 degrees
    DB 3,1,1,9,0,0,1          ; nailgun: 8 nails a second
    DB 16,2,1,100,0,0,2       ; grenade launcher
    DB 20,3,1,100,0,0,3       ; rocket launcher
    DB 1,4,2,6,0,0,0          ; lightning gun: 6 a tick, 600 units
; The ammunition a pickup gives and the most a player carries.
ammo_give:  DB 10,40,5,5,30
ammo_most:  DB 50,200,30,30,150
; The projectiles' speeds (1/256 units a tick) and lives (ticks): nail,
; grenade, rocket.
pr_speed:   DW 10240,6144,9216
pr_life:    DB 50,50,125
; The pickups' times to come back (ticks), items 1-15.
pk_back:    DW 375,375,375,375,375, 500,875,625,2250,2250, 500,500,500,500,500

; --- Choosing a weapon ---

; wp_choose: player IY's weapon as its input asks: a number (1-6) it holds,
; or the next one it holds (B_NEXT, as it goes down).
wp_choose:
    LD A,(IY+PL_IN+IN_W)
    OR A
    JR Z,wc_next
    DEC A
    CP 6
    JR NC,wc_next
    LD B,A
    CALL wc_has
    JR Z,wc_next
    LD (IY+PL_WPN),B
wc_next:
    LD A,(IY+PL_PREV)
    CPL
    AND (IY+PL_IN+IN_B)
    LD C,A                ; the buttons that went down
    LD A,(IY+PL_IN+IN_B)
    LD (IY+PL_PREV),A
    BIT B_NEXT,C
    RET Z
    LD B,(IY+PL_WPN)
    LD E,6
wc_try:
    INC B
    LD A,B
    CP 6
    JR C,wc_in
    LD B,0
wc_in:
    CALL wc_has
    JR NZ,wc_take
    DEC E
    JR NZ,wc_try
    RET
wc_take:
    LD (IY+PL_WPN),B
    RET
; wc_has: NZ when player IY holds weapon B (with ammunition, or the pistol).
wc_has:
    LD A,B
    OR A
    JR Z,wch_yes
    LD C,(IY+PL_HAVE)
wch_bit:
    SRL C
    DEC A
    JR NZ,wch_bit
    BIT 0,C
    RET Z
    LD A,B
    CALL wp_ammo_at       ; HL = its ammunition's count
    LD A,(HL)
    OR A
    RET
wch_yes:
    OR 1
    RET

; wp_ammo_at: HL = where player IY keeps weapon A's ammunition (A 1-5).
wp_ammo_at:
    DEC A
    PUSH IY
    POP HL
    LD DE,PL_AMMO
    ADD HL,DE
    LD E,A
    LD D,0
    ADD HL,DE
    RET

; wp_entry: IX = weapon A's row in the table.
wp_entry:
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE             ; 7 x
    LD DE,wp_table
    ADD HL,DE
    PUSH HL
    POP IX
    RET

; --- Firing ---

; wp_tick: player IY's weapon this tick: it fires while the button is held
; and the weapon is ready; out of ammunition, it takes the best it has.
wp_tick:
    LD A,(IY+PL_COOL)
    OR A
    JR Z,wt_ready
    DEC (IY+PL_COOL)
    RET
wt_ready:
    LD A,(IY+PL_IN+IN_B)
    BIT B_FIRE,A
    RET Z
    LD A,(IY+PL_WPN)
    OR A
    JR Z,wp_fire          ; the pistol needs none
    CALL wp_ammo_at
    LD A,(HL)
    OR A
    JR NZ,wt_some
    CALL wp_best
    RET
wt_some:
    DEC (HL)
; wp_fire: player IY fires its weapon.
wp_fire:
    LD A,(IY+PL_WPN)
    CALL wp_entry
    LD A,(IX+WT_COOL)
    DEC A
    LD (IY+PL_COOL),A
    LD (IY+PL_FIRE),4
    LD A,0xFF
    LD (G_VLOS),A         ; no line of sight drawn for this shot yet
    LD A,(IY+PL_NUM)
    LD (G_WHO),A
    CALL wp_sound
    CALL wp_eye           ; G_S: where the shot starts
    LD A,(IX+WT_KIND)
    CP 1
    JP Z,pr_fire
    CP 2
    JP Z,wp_beam
    ; hit at once: each pellet its own way
    LD B,(IX+WT_PELL)
wf_pellet:
    PUSH BC
    PUSH IX
    LD B,(IX+WT_SPREAD)
    CALL wf_aim_spread
    LD HL,2400
    CALL wp_trace
    POP IX
    PUSH IX
    LD A,(G_HIT)
    CP 0xFF
    JR Z,wf_miss
    CALL pl_at            ; IX = the player hit
    POP DE
    PUSH DE
    INC DE
    INC DE
    INC DE
    LD A,(DE)             ; its damage (WT_DMG)
    CALL wp_hurt
wf_miss:
    POP IX
    POP BC
    DJNZ wf_pellet
    RET

; wp_sound: the shot's sound (the lightning's hum every sixth tick of it).
wp_sound:
    PUSH IX
    LD A,(IY+PL_WPN)
    CP 5
    JR NZ,ws_play
    LD A,(G_TICK)
    LD B,6
ws_mod:
    SUB B
    JR NC,ws_mod
    ADD A,B
    OR A
    JR NZ,ws_done
    LD A,5
ws_play:
    CALL snd_player
ws_done:
    POP IX
    RET

; wf_aim_spread: G_A = player IY's aim turned by up to B/256 of a yaw step
; and of a pitch step at random.
wf_aim_spread:
    LD A,B
    OR A
    JR Z,was_none
    SRL B
    SRL B                 ; to rand_spread's range
    CALL rand_spread
    PUSH AF
    CALL rand_spread
    LD C,A
    POP AF
    JR was_go
was_none:
    XOR A
    LD C,A
was_go:
    ; A: the yaw's change, C: the pitch's (in 1/1024 turns)
    CALL sext_a
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; x 64
    LD E,(IY+PL_YAW)
    LD D,(IY+PL_YAW+1)
    ADD HL,DE
    LD (G_T+28),HL
    LD A,C
    ADD A,(IY+PL_PIT)
    JP PO,was_pitch       ; no overflow
    LD A,(IY+PL_PIT)
    RLA
    LD A,127
    JR NC,was_pitch
    LD A,-127
was_pitch:
    CALL aim_pitch
    LD (G_T+30),HL
    JR aim_go

; aim_vec: G_A = player IY's aim (Q14): (sin y cos p, sin p, cos y cos p).
aim_vec:
    LD L,(IY+PL_YAW)
    LD H,(IY+PL_YAW+1)
    LD (G_T+28),HL
    LD A,(IY+PL_PIT)
    CALL aim_pitch
    LD (G_T+30),HL
aim_go:
    LD HL,(G_T+30)
    CALL sin16
    LD (G_AY),DE
    LD HL,(G_T+30)
    CALL cos16
    LD (G_T+26),DE        ; cos p
    LD HL,(G_T+28)
    CALL sin16
    LD BC,(G_T+26)
    CALL mul_q14
    LD (G_A),HL
    LD HL,(G_T+28)
    CALL cos16
    LD BC,(G_T+26)
    CALL mul_q14
    LD (G_AZ),HL
    RET

; aim_pitch: HL = the aim's pitch (65536 a turn) for a look of A quarter
; steps: the same within 24 steps (34 degrees), steeper beyond, so that
; looking all the way down (31 steps, the most the view tilts) aims almost
; straight down: at your own feet, for a rocket jump.
aim_pitch:
    PUSH AF
    BIT 7,A
    JR Z,ap_pos
    NEG
ap_pos:
    LD L,A
    LD H,0
    CP 97
    JR C,ap_scale
    SUB 96
    LD E,A
    LD D,0
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE             ; 96 + 5 (a - 96)
ap_scale:
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; quarter steps to 65536ths
    POP AF
    BIT 7,A
    RET Z
    JP neg_hl

; sin16: DE = sin HL (65536 a turn), between the table's steps by HL's low
; byte. cos16: cos HL.
cos16:
    LD DE,16384
    ADD HL,DE
sin16:
    LD (G_M),HL
    LD A,H
    CALL sin_a
    LD (G_M+2),DE
    LD A,(G_M+1)
    INC A
    CALL sin_a
    LD HL,(G_M+2)
    EX DE,HL
    OR A
    SBC HL,DE
    EX DE,HL              ; the step's change
    LD A,(G_M)
    LD C,A
    LD B,0
    CALL mul_q8
    LD DE,(G_M+2)
    ADD HL,DE
    EX DE,HL
    RET

; wp_eye: G_S = player IY's eye (lower when it crouches).
wp_eye:
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD (G_SX),HL
    LD L,(IY+PL_Y)
    LD H,(IY+PL_Y+1)
    LD A,(IY+PL_CROUCH)
    OR A
    JR Z,we_up
    LD DE,-CROUCH_EYE
    ADD HL,DE
we_up:
    LD (G_SY),HL
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD (G_SZ),HL
    LD A,(IY+PL_CELL)
    LD (G_CELL),A
    RET

; wp_beam: the lightning: 600 units; it hurts the first player on it, 6 a
; tick, and ends there or at the wall.
wp_beam:
    CALL aim_vec
    LD HL,600
    CALL wp_trace
    LD A,(G_HIT)
    CP 0xFF
    JR Z,wb_wall
    CALL pl_at
    LD A,6
    CALL wp_hurt
    JR wb_end
wb_wall:
    ; where the beam meets the wall: the line to its end, the first solid sample
    CALL fh_los
    JR NC,wb_end          ; nothing on it: G_E is its end
    LD HL,(E3D_P_QX)
    LD (G_EX),HL
    LD HL,(E3D_P_QY)
    LD (G_EY),HL
    LD HL,(E3D_P_QZ)
    LD (G_EZ),HL
wb_end:
    LD HL,(G_EX)
    LD (IY+PL_BEX),L
    LD (IY+PL_BEX+1),H
    LD HL,(G_EY)
    LD (IY+PL_BEY),L
    LD (IY+PL_BEY+1),H
    LD HL,(G_EZ)
    LD (IY+PL_BEZ),L
    LD (IY+PL_BEZ+1),H
    RET

; wp_trace: a shot from G_S along G_A, HL units at most, as player IY
; fires it: G_HIT = the first player it meets that the world does not hide
; (0xFF none), G_E = where (or the shot's end).
wp_trace:
    LD (G_HITT),HL
    PUSH HL
    LD A,0xFF
    LD (G_HIT),A
    ; the end, if it hits nobody
    POP BC
    PUSH BC
    LD DE,(G_A)
    CALL mul_q14
    LD DE,(G_SX)
    ADD HL,DE
    LD (G_EX),HL
    POP BC
    PUSH BC
    LD DE,(G_AY)
    CALL mul_q14
    LD DE,(G_SY)
    ADD HL,DE
    LD (G_EY),HL
    POP BC
    LD DE,(G_AZ)
    CALL mul_q14
    LD DE,(G_SZ)
    ADD HL,DE
    LD (G_EZ),HL
    LD IX,PLAYERS
    LD B,NPL
wtr_pl:
    PUSH BC
    LD A,(IX+PL_ST)
    CP 1
    JP NZ,wtr_next
    LD A,(IX+PL_NUM)
    CP (IY+PL_NUM)
    JP Z,wtr_next
    ; its centre less the shot's start
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD DE,(G_SX)
    OR A
    SBC HL,DE
    LD (G_T),HL
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD DE,-20
    ADD HL,DE
    LD DE,(G_SY)
    OR A
    SBC HL,DE
    LD (G_T+2),HL
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD DE,(G_SZ)
    OR A
    SBC HL,DE
    LD (G_T+4),HL
    CALL dot3a            ; how far along the shot it is nearest
    BIT 7,H
    JP NZ,wtr_next        ; behind
    LD A,H
    OR L
    JP Z,wtr_next
    LD (G_T+6),HL
    LD DE,(G_HITT)
    OR A
    SBC HL,DE
    JP NC,wtr_next        ; past the nearest so far
    ; the shot's point there, against its box
    LD DE,(G_A)
    LD BC,(G_T+6)
    CALL mul_q14
    LD DE,(G_T)
    OR A
    SBC HL,DE             ; that point less its centre
    LD DE,16
    CALL wtr_within
    JR NC,wtr_next
    LD DE,(G_AZ)
    LD BC,(G_T+6)
    CALL mul_q14
    LD DE,(G_T+4)
    OR A
    SBC HL,DE
    LD DE,16
    CALL wtr_within
    JR NC,wtr_next
    LD DE,(G_AY)
    LD BC,(G_T+6)
    CALL mul_q14
    LD DE,(G_T+2)
    OR A
    SBC HL,DE
    LD DE,28
    CALL wtr_within
    JR NC,wtr_next
    ; hit, nearer than any before
    LD A,(IX+PL_NUM)
    LD (G_HIT),A
    LD HL,(G_T+6)
    LD (G_HITT),HL
wtr_next:
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    DEC B
    JP NZ,wtr_pl
    LD A,(G_HIT)
    CP 0xFF
    RET Z
    ; the point it hit, and whether the world hides it
    LD BC,(G_HITT)
    LD DE,(G_A)
    CALL mul_q14
    LD DE,(G_SX)
    ADD HL,DE
    LD (G_EX),HL
    LD BC,(G_HITT)
    LD DE,(G_AY)
    CALL mul_q14
    LD DE,(G_SY)
    ADD HL,DE
    LD (G_EY),HL
    LD BC,(G_HITT)
    LD DE,(G_AZ)
    CALL mul_q14
    LD DE,(G_SZ)
    ADD HL,DE
    LD (G_EZ),HL
    ; the pellets of one shot that reach the same player share the first
    ; one's line of sight: seven lines drawn to the same player for one
    ; shotgun blast made its tick outgrow a frame
    LD A,(G_HIT)
    LD HL,G_VLOS
    CP (HL)
    INC HL
    JR NZ,wtr_los
    LD A,(HL)
    RRA                   ; CF = that line's answer
    JR wtr_seen
wtr_los:
    DEC HL
    LD (HL),A
    LD HL,(G_SX)
    PUSH HL
    LD HL,(G_SY)
    PUSH HL
    LD HL,(G_SZ)
    PUSH HL
    CALL fh_los
    POP HL
    LD (G_SZ),HL
    POP HL
    LD (G_SY),HL
    POP HL
    LD (G_SX),HL
    SBC A,A
    LD (G_VLOS+1),A       ; the answer, for the shot's other pellets
wtr_seen:
    RET NC
    LD A,0xFF             ; a wall between
    LD (G_HIT),A
    RET
; wtr_within: CF = 1 when |HL| <= DE.
wtr_within:
    CALL abs_hl
    EX DE,HL
    OR A
    SBC HL,DE
    CCF
    RET

; dot3a: HL = (G_T, G_T+2, G_T+4) . G_A >> 14.
dot3a:
    LD DE,(G_T)
    LD BC,(G_A)
    CALL e3d_smul
    LD HL,(E3D_P_MMUL)
    LD (G_M+4),HL
    LD HL,(E3D_P_MMUL+2)
    LD (G_M+6),HL
    LD DE,(G_T+2)
    LD BC,(G_AY)
    CALL d3a_add
    LD DE,(G_T+4)
    LD BC,(G_AZ)
    CALL d3a_add
    LD HL,(G_M+4)
    LD (E3D_P_MMUL),HL
    LD HL,(G_M+6)
    LD (E3D_P_MMUL+2),HL
    JP e3d_th_q14
d3a_add:
    CALL e3d_smul
    LD HL,(E3D_P_MMUL)
    LD DE,(G_M+4)
    ADD HL,DE
    LD (G_M+4),HL
    LD HL,(E3D_P_MMUL+2)
    LD DE,(G_M+6)
    ADC HL,DE
    LD (G_M+6),HL
    RET

; pl_at: IX = player A's record.
pl_at:
    LD IX,PLAYERS
    OR A
    RET Z
    LD DE,PL_SIZE
pa_next:
    ADD IX,DE
    DEC A
    JR NZ,pa_next
    RET

; wp_hurt: a shot of A damage from G_WHO into player IX, pushing it along
; the aim (2 units a second for each point).
wp_hurt:
    PUSH AF
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    ADD HL,HL             ; x 20: 2 a point in 1/256 units a tick
    LD (G_KNOCK),HL
    LD DE,(G_A)
    CALL kb_axis
    LD (G_T+8),HL
    LD DE,(G_AY)
    CALL kb_axis
    LD (G_T+10),HL
    LD DE,(G_AZ)
    CALL kb_axis
    LD (G_T+12),HL
    CALL kb_push
    POP AF
    JP dmg_deal
; kb_axis: HL = G_KNOCK x DE >> 14.
kb_axis:
    LD BC,(G_KNOCK)
    PUSH IX
    CALL mul_q14
    POP IX
    RET
; kb_push: player IX's speed plus (G_T+8, +10, +12); pushed up, it leaves
; the ground.
kb_push:
    LD L,(IX+PL_VX)
    LD H,(IX+PL_VX+1)
    LD DE,(G_T+8)
    ADD HL,DE
    LD (IX+PL_VX),L
    LD (IX+PL_VX+1),H
    LD L,(IX+PL_VZ)
    LD H,(IX+PL_VZ+1)
    LD DE,(G_T+12)
    ADD HL,DE
    LD (IX+PL_VZ),L
    LD (IX+PL_VZ+1),H
    LD HL,(G_T+10)
    BIT 7,H
    RET NZ
    LD A,H
    OR L
    RET Z
    LD E,(IX+PL_VY)
    LD D,(IX+PL_VY+1)
    BIT 7,D
    JR Z,kp_add
    LD DE,0               ; a push up stops a fall first
kp_add:
    ADD HL,DE
    LD (IX+PL_VY),L
    LD (IX+PL_VY+1),H
    LD (IX+PL_GND),0
    RET

; dmg_deal: A damage from player G_WHO to player IX: none while its shield
; lasts; armor takes two thirds while it lasts; at 0 health it dies.
dmg_deal:
    LD C,A
    LD A,(IX+PL_ST)
    CP 1
    RET NZ
    LD A,(IX+PL_SHLD)
    OR (IX+PL_SHLD+1)
    RET NZ
    LD A,C
    OR A
    RET Z
    ; armor: 2/3 of it, as much as there is
    LD A,(IX+PL_AR)
    OR A
    JR Z,dd_health
    LD L,C
    LD H,0
    LD DE,171             ; 2/3 x 256
    PUSH BC
    EX DE,HL
    LD B,0
    LD C,E
    LD DE,171
    CALL mul_q8
    POP BC
    LD A,(IX+PL_AR)
    CP L
    JR NC,dd_arm
    LD L,A                ; all it has
dd_arm:
    LD A,(IX+PL_AR)
    SUB L
    LD (IX+PL_AR),A
    LD A,C
    SUB L
    LD C,A
dd_health:
    LD L,(IX+PL_HP)
    LD H,(IX+PL_HP+1)
    LD B,0
    OR A
    SBC HL,BC
    LD (IX+PL_HP),L
    LD (IX+PL_HP+1),H
    LD A,(IX+PL_HURT)
    LD (IX+PL_HURT),6
    OR A
    JR NZ,dd_hurting      ; its pain sound only as a hurt begins
    PUSH HL
    PUSH IY
    PUSH IX
    POP IY
    LD A,SND_PAIN
    CALL snd_player
    POP IY
    POP HL
dd_hurting:
    LD A,(G_WHO)
    LD (IX+PL_LAST),A
    LD (IX+PL_LASTT),75
    ; dead at 0 or below
    BIT 7,H
    JR NZ,dd_dies
    LD A,H
    OR L
    RET NZ
dd_dies:
    PUSH IY
    PUSH IX
    POP IY
    LD A,(G_WHO)
    CALL pl_die
    POP IY
    RET

; pl_die: player IY dies, frag to player A (itself or 0xFF: it loses one).
pl_die:
    PUSH AF
    LD A,SND_DEATH
    CALL snd_player
    POP AF
    PUSH AF
    OR A
    JR NZ,pd_nofrag
    CP (IY+PL_NUM)
    JR Z,pd_nofrag
    LD A,SND_FRAG         ; you fragged someone
    LD B,0
    CALL snd_at
pd_nofrag:
    POP AF
    LD (IY+PL_ST),2
    LD (IY+PL_RESP),50    ; back in two seconds
    LD (IY+PL_FIRE),0
    LD (IY+PL_VX),0
    LD (IY+PL_VX+1),0
    LD (IY+PL_VZ),0
    LD (IY+PL_VZ+1),0
    LD B,A
    CP (IY+PL_NUM)
    JR Z,pd_self
    CP 0xFF
    JR Z,pd_self
    PUSH IX
    CALL pl_at
    LD L,(IX+PL_FRAG)
    LD H,(IX+PL_FRAG+1)
    INC HL
    LD (IX+PL_FRAG),L
    LD (IX+PL_FRAG+1),H
    POP IX
    LD A,B
    LD C,(IY+PL_NUM)
    JP msg_frag
pd_self:
    LD L,(IY+PL_FRAG)
    LD H,(IY+PL_FRAG+1)
    DEC HL
    LD (IY+PL_FRAG),L
    LD (IY+PL_FRAG+1),H
    LD A,(IY+PL_NUM)
    LD C,A
    JP msg_frag

; --- Projectiles ---

; pr_fire: player IY fires its weapon's projectile (the row at IX).
pr_fire:
    LD A,(IX+WT_PROJ)
    LD (G_T+14),A
    CALL aim_vec
    ; a free one (else the oldest: the first)
    LD IX,PROJ
    LD B,NPR
pf_free:
    LD A,(IX+PR_KIND)
    OR A
    JR Z,pf_got
    LD DE,PR_SIZE
    ADD IX,DE
    DJNZ pf_free
    LD IX,PROJ
pf_got:
    LD A,(G_T+14)
    LD (IX+PR_KIND),A
    LD A,(IY+PL_NUM)
    LD (IX+PR_OWN),A
    LD A,(IY+PL_CELL)
    LD (IX+PR_CELL),A
    XOR A
    LD (IX+PR_FX),A
    LD (IX+PR_FY),A
    LD (IX+PR_FZ),A
    ; its life and speed
    LD A,(G_T+14)
    DEC A
    LD E,A
    LD D,0
    LD HL,pr_life
    ADD HL,DE
    LD A,(HL)
    LD (IX+PR_T),A
    LD HL,pr_speed
    ADD HL,DE
    ADD HL,DE
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD (G_T+16),BC
    ; from 16 along the aim from the eye, 8 lower
    LD DE,(G_A)
    CALL pf_axis
    LD DE,(G_SX)
    ADD HL,DE
    LD (IX+PR_X),L
    LD (IX+PR_X+1),H
    LD DE,(G_AY)
    CALL pf_axis
    LD DE,(G_SY)
    ADD HL,DE
    LD DE,-8
    ADD HL,DE
    LD (IX+PR_Y),L
    LD (IX+PR_Y+1),H
    LD DE,(G_AZ)
    CALL pf_axis
    LD DE,(G_SZ)
    ADD HL,DE
    LD (IX+PR_Z),L
    LD (IX+PR_Z+1),H
    ; its speed along the aim (a grenade thrown a little up)
    LD DE,(G_A)
    LD BC,(G_T+16)
    PUSH IX
    CALL mul_q14
    POP IX
    LD (IX+PR_VX),L
    LD (IX+PR_VX+1),H
    LD DE,(G_AY)
    LD BC,(G_T+16)
    PUSH IX
    CALL mul_q14
    POP IX
    LD A,(IX+PR_KIND)
    CP 2
    JR NZ,pf_vy
    LD DE,1024
    ADD HL,DE
pf_vy:
    LD (IX+PR_VY),L
    LD (IX+PR_VY+1),H
    LD DE,(G_AZ)
    LD BC,(G_T+16)
    PUSH IX
    CALL mul_q14
    POP IX
    LD (IX+PR_VZ),L
    LD (IX+PR_VZ+1),H
    RET
; pf_axis: HL = DE x 16 >> 14 (16 units along an axis of the aim).
pf_axis:
    EX DE,HL
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L                  ; >> 10
    RET

; pr_tick_all: every projectile's tick.
pr_tick_all:
    LD IX,PROJ
    LD B,NPR
pta_one:
    PUSH BC
    LD A,(IX+PR_KIND)
    OR A
    CALL NZ,pr_tick
    LD DE,PR_SIZE
    ADD IX,DE
    POP BC
    DJNZ pta_one
    RET

; pr_tick: projectile IX: its life, its fall (a grenade), its flight in
; steps of 12 units at most; a wall or a player stops it.
pr_tick:
    DEC (IX+PR_T)
    JR NZ,prt_live
    LD A,(IX+PR_KIND)
    CP 2
    JP Z,pr_explode       ; a grenade's fuse
    LD (IX+PR_KIND),0
    RET
prt_live:
    LD A,(IX+PR_KIND)
    CP 2
    JR NZ,prt_move
    LD L,(IX+PR_VY)
    LD H,(IX+PR_VY+1)
    LD DE,-GRAVITY
    ADD HL,DE
    LD (IX+PR_VY),L
    LD (IX+PR_VY+1),H
prt_move:
    ; this tick's whole units on each axis (G_T+16, +18, +20)
    LD A,(IX+PR_FX)
    LD E,(IX+PR_VX)
    LD D,(IX+PR_VX+1)
    CALL prt_units
    LD (IX+PR_FX),A
    LD (G_T+16),HL
    LD A,(IX+PR_FY)
    LD E,(IX+PR_VY)
    LD D,(IX+PR_VY+1)
    CALL prt_units
    LD (IX+PR_FY),A
    LD (G_T+18),HL
    LD A,(IX+PR_FZ)
    LD E,(IX+PR_VZ)
    LD D,(IX+PR_VZ+1)
    CALL prt_units
    LD (IX+PR_FZ),A
    LD (G_T+20),HL
    ; steps: the longest axis over 12, at least 1
    LD HL,(G_T+16)
    CALL abs_hl
    PUSH HL
    LD HL,(G_T+18)
    CALL abs_hl
    POP DE
    CALL prt_max
    PUSH HL
    LD HL,(G_T+20)
    CALL abs_hl
    POP DE
    CALL prt_max
    LD DE,11
    ADD HL,DE
    LD DE,12
    CALL divu
    LD A,L
    OR A
    JR NZ,prt_n
    INC A
prt_n:
    LD (G_T+22),A         ; the steps
    LD (G_T+23),A         ; and the ones left
    ; each step: the run over the steps (the last takes the rest)
    LD HL,(G_T+16)
    CALL prt_step
    LD (G_T+24),HL
    LD HL,(G_T+18)
    CALL prt_step
    LD (G_T+26),HL
    LD HL,(G_T+20)
    CALL prt_step
    LD (G_T+28),HL
prt_step_go:
    LD A,(G_T+23)
    DEC A
    LD (G_T+23),A
    JR NZ,prt_whole
    ; the last step: what is left of the run
    LD HL,(G_T+16)
    LD DE,(G_T+24)
    CALL prt_last
    LD (G_T+24),HL
    LD HL,(G_T+18)
    LD DE,(G_T+26)
    CALL prt_last
    LD (G_T+26),HL
    LD HL,(G_T+20)
    LD DE,(G_T+28)
    CALL prt_last
    LD (G_T+28),HL
prt_whole:
    ; the point a step on
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD DE,(G_T+24)
    ADD HL,DE
    LD (E3D_P_QX),HL
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    LD DE,(G_T+26)
    ADD HL,DE
    LD (E3D_P_QY),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD DE,(G_T+28)
    ADD HL,DE
    LD (E3D_P_QZ),HL
    LD A,(IX+PR_CELL)
    LD (G_CELL),A
    PUSH IX
    CALL fh_solid
    POP IX
    JP C,pr_wall
    LD A,(G_CELL)
    LD (IX+PR_CELL),A
    LD HL,(E3D_P_QX)
    LD (IX+PR_X),L
    LD (IX+PR_X+1),H
    LD HL,(E3D_P_QY)
    LD (IX+PR_Y),L
    LD (IX+PR_Y+1),H
    LD HL,(E3D_P_QZ)
    LD (IX+PR_Z),L
    LD (IX+PR_Z+1),H
    CALL pr_players
    RET C                 ; it hit someone
    LD A,(G_T+23)
    OR A
    JP NZ,prt_step_go
    RET
; prt_units: HL = the whole units of fraction A plus speed DE, A the new
; fraction.
prt_units:
    LD L,A
    LD H,0
    ADD HL,DE
    LD A,L
    PUSH AF
    LD A,H
    CALL sext_a
    POP AF
    RET
; prt_max: HL = the larger of HL and DE.
prt_max:
    OR A
    SBC HL,DE
    ADD HL,DE
    RET NC
    EX DE,HL
    RET
; prt_step: HL = HL / the steps.
prt_step:
    LD A,(G_T+22)
    LD E,A
    LD D,0
    PUSH IX
    CALL divs
    POP IX
    RET
; prt_last: HL = the run HL less (the steps - 1) of step DE.
prt_last:
    LD A,(G_T+22)
prl_sub:
    DEC A
    RET Z
    OR A
    SBC HL,DE
    JR prl_sub

; pr_players: CF = 1 when projectile IX, where it is now, is in a player's
; box (not the one who fired it): a nail hurts it and is gone, a grenade or
; a rocket explodes.
pr_players:
    LD IY,PLAYERS
    LD B,NPL
ppl_one:
    PUSH BC
    LD A,(IY+PL_ST)
    CP 1
    JP NZ,ppl_next
    LD A,(IY+PL_NUM)
    CP (IX+PR_OWN)
    JP Z,ppl_next
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    LD DE,18
    CALL wtr_within
    JR NC,ppl_next
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    LD DE,18
    CALL wtr_within
    JR NC,ppl_next
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    LD DE,20
    ADD HL,DE             ; less the centre (20 under the eye)
    LD E,(IY+PL_Y)
    LD D,(IY+PL_Y+1)
    OR A
    SBC HL,DE
    LD DE,30
    CALL wtr_within
    JR NC,ppl_next
    POP BC
    ; hit
    LD A,(IX+PR_KIND)
    CP 1
    JP NZ,ppl_boom
    LD A,(IX+PR_OWN)
    LD (G_WHO),A
    LD (IX+PR_KIND),0
    ; a nail: 9, pushing along its flight
    PUSH IX
    PUSH IY
    POP IX                ; the player
    POP HL
    PUSH HL
    PUSH IX
    PUSH HL
    POP IX                ; the nail
    LD HL,180             ; 2 a point x 9
    LD (G_KNOCK),HL
    CALL ppl_nail_dir
    POP IX                ; the player
    CALL kb_push
    LD A,9
    CALL dmg_deal
    POP IX
    LD IY,PLAYERS
    SCF
    RET
ppl_boom:
    CALL pr_explode
    SCF
    RET
ppl_next:
    LD DE,PL_SIZE
    ADD IY,DE
    POP BC
    DEC B
    JP NZ,ppl_one
    OR A
    RET
; ppl_nail_dir: (G_T+8, +10, +12) = G_KNOCK along nail IX's flight (its
; speed over 40 units a tick).
ppl_nail_dir:
    LD L,(IX+PR_VX)
    LD H,(IX+PR_VX+1)
    CALL pnd_axis
    LD (G_T+8),HL
    LD L,(IX+PR_VY)
    LD H,(IX+PR_VY+1)
    CALL pnd_axis
    LD (G_T+10),HL
    LD L,(IX+PR_VZ)
    LD H,(IX+PR_VZ+1)
    CALL pnd_axis
    LD (G_T+12),HL
    RET
pnd_axis:
    ; v (up to 10240) x 180 / 10240 = v x 4.5 / 256
    EX DE,HL
    LD BC,(G_KNOCK)
    PUSH IX
    CALL e3d_smul
    POP IX
    LD HL,(E3D_P_MMUL+1)
    LD DE,40
    PUSH IX
    CALL divs
    POP IX
    RET

; pr_wall: projectile IX meets the world: a nail sparks and is gone, a
; rocket explodes where it was, a grenade bounces off.
pr_wall:
    LD A,(IX+PR_KIND)
    CP 3
    JP Z,pr_explode
    CP 2
    JR Z,pr_bounce
    LD (IX+PR_KIND),0
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD (G_EX),HL
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    LD (G_EY),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD (G_EZ),HL
    LD A,2
    JP ef_add
; pr_bounce: a grenade off the wall: each axis whose step alone meets the
; world turns back at half speed; on a floor it rolls slower.
pr_bounce:
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD (G_EX),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD (G_EZ),HL
    LD A,SND_BOUNCE
    CALL snd_point
    LD HL,(G_T+24)
    LD DE,0
    LD BC,0
    CALL pb_try
    JR NC,pb_y
    LD HL,PR_VX
    CALL pb_turn
pb_y:
    LD HL,0
    LD DE,(G_T+26)
    LD BC,0
    CALL pb_try
    JR NC,pb_z
    LD HL,PR_VY
    CALL pb_turn
    ; a floor: it rolls slower
    LD L,(IX+PR_VX)
    LD H,(IX+PR_VX+1)
    SRA H
    RR L
    LD (IX+PR_VX),L
    LD (IX+PR_VX+1),H
    LD L,(IX+PR_VZ)
    LD H,(IX+PR_VZ+1)
    SRA H
    RR L
    LD (IX+PR_VZ),L
    LD (IX+PR_VZ+1),H
pb_z:
    LD HL,0
    LD DE,0
    LD BC,(G_T+28)
    CALL pb_try
    RET NC
    LD HL,PR_VZ
; pb_turn: the speed at IX + L turned back, halved.
pb_turn:
    PUSH IX
    POP DE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    SRA H
    RR L
    CALL neg_hl
    EX DE,HL
    LD (HL),D
    DEC HL
    LD (HL),E
    RET
; pb_try: CF = 1 when grenade IX moved by (HL, DE, BC) is in the world's
; solid.
pb_try:
    PUSH DE
    LD E,(IX+PR_X)
    LD D,(IX+PR_X+1)
    ADD HL,DE
    LD (E3D_P_QX),HL
    POP DE
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    ADD HL,DE
    LD (E3D_P_QY),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    ADD HL,BC
    LD (E3D_P_QZ),HL
    LD A,(IX+PR_CELL)
    LD (G_CELL),A
    PUSH IX
    CALL fh_solid
    POP IX
    RET

; pr_explode: projectile IX explodes where it is.
pr_explode:
    LD (IX+PR_KIND),0
    LD A,(IX+PR_OWN)
    LD (G_WHO),A
    LD L,(IX+PR_X)
    LD H,(IX+PR_X+1)
    LD (G_EX),HL
    LD L,(IX+PR_Y)
    LD H,(IX+PR_Y+1)
    LD (G_EY),HL
    LD L,(IX+PR_Z)
    LD H,(IX+PR_Z+1)
    LD (G_EZ),HL
    PUSH IX
    PUSH IY
    CALL ex_blast
    POP IY
    POP IX
    RET

; ex_blast: an explosion at G_E, G_WHO's: every player within 120 of it
; takes 100 (1 - d / 120) (a third of it its own), and is pushed away at
; 4 (120 - d) units a second.
ex_blast:
    LD A,SND_BOOM
    CALL snd_point
    LD A,1
    CALL ef_add
    LD IX,PLAYERS
    LD B,NPL
exb_one:
    PUSH BC
    LD A,(IX+PL_ST)
    CP 1
    JP NZ,exb_next
    ; its centre less the blast
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD DE,(G_EX)
    OR A
    SBC HL,DE
    LD (G_T),HL
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD DE,-20
    ADD HL,DE
    LD DE,(G_EY)
    OR A
    SBC HL,DE
    LD (G_T+2),HL
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD DE,(G_EZ)
    OR A
    SBC HL,DE
    LD (G_T+4),HL
    LD DE,(G_T)
    LD BC,(G_T+2)
    PUSH IX
    CALL dist3
    POP IX
    LD DE,120
    OR A
    SBC HL,DE
    JP NC,exb_next        ; out of reach
    ADD HL,DE
    LD (G_T+6),HL         ; d
    ; the push: 41 (120 - d) along (its centre - the blast) / d
    LD DE,120
    EX DE,HL
    OR A
    SBC HL,DE
    LD (G_T+14),HL        ; 120 - d
    LD D,H
    LD E,L
    LD BC,41
    PUSH IX
    CALL e3d_smul
    POP IX
    LD HL,(E3D_P_MMUL)
    LD (G_KNOCK),HL
    LD HL,(G_T+6)
    LD A,H
    OR L
    JR NZ,exb_dir
    ; at its centre: straight up
    LD HL,0
    LD (G_T+8),HL
    LD (G_T+12),HL
    LD HL,(G_KNOCK)
    LD (G_T+10),HL
    JR exb_push
exb_dir:
    LD HL,(G_T)
    CALL exb_axis
    LD (G_T+8),HL
    LD HL,(G_T+2)
    CALL exb_axis
    LD (G_T+10),HL
    LD HL,(G_T+4)
    CALL exb_axis
    LD (G_T+12),HL
exb_push:
    CALL kb_push
    ; the damage: (120 - d) x 5 / 6, a third of it to itself
    LD HL,(G_T+14)
    LD D,H
    LD E,L
    LD BC,213
    PUSH IX
    CALL mul_q8
    POP IX
    LD A,(G_WHO)
    CP (IX+PL_NUM)
    LD A,L
    JR NZ,exb_hurt
    LD L,A
    LD H,0
    LD DE,3
    PUSH IX
    CALL divu
    POP IX
    LD A,L
exb_hurt:
    PUSH IX
    CALL dmg_deal
    POP IX
exb_next:
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    DEC B
    JP NZ,exb_one
    RET
; exb_axis: HL = (HL x 256 / d) x G_KNOCK / 256.
exb_axis:
    LD A,L                ; HL is within 120
    LD H,L
    LD L,0
    BIT 7,A
    JR Z,exa_pos
    ; negative: |HL| x 256 / d, then turned back
    LD A,H
    NEG
    LD H,A
    LD DE,(G_T+6)
    PUSH IX
    CALL divu
    POP IX
    CALL neg_hl
    JR exa_k
exa_pos:
    LD DE,(G_T+6)
    PUSH IX
    CALL divu
    POP IX
exa_k:
    EX DE,HL
    LD BC,(G_KNOCK)
    PUSH IX
    CALL mul_q8
    POP IX
    RET

; --- Effects ---

; ef_add: an effect of kind A (1 an explosion, 2 a spark) at G_E: a free
; slot, else the first.
ef_add:
    PUSH IX
    PUSH AF
    LD IX,EFFECTS
    LD B,NEF
efa_free:
    LD A,(IX+EF_T)
    OR A
    JR Z,efa_got
    LD DE,EF_SIZE
    ADD IX,DE
    DJNZ efa_free
    LD IX,EFFECTS
efa_got:
    POP AF
    LD (IX+EF_KIND),A
    LD (IX+EF_T),9        ; an explosion: three frames of three ticks
    LD (IX+EF_PIC),PIC_BOOM
    CP 1
    JR Z,efa_at
    LD (IX+EF_T),3
    LD (IX+EF_PIC),PIC_SPARK
efa_at:
    LD HL,(G_EX)
    LD (IX+EF_X),L
    LD (IX+EF_X+1),H
    LD HL,(G_EY)
    LD (IX+EF_Y),L
    LD (IX+EF_Y+1),H
    LD HL,(G_EZ)
    LD (IX+EF_Z),L
    LD (IX+EF_Z+1),H
    POP IX
    RET

; ef_tick_all: every effect a tick older; an explosion's picture follows.
ef_tick_all:
    LD IX,EFFECTS
    LD B,NEF
eft_one:
    LD A,(IX+EF_T)
    OR A
    JR Z,eft_next
    DEC A
    LD (IX+EF_T),A
    LD C,A
    LD A,(IX+EF_KIND)
    CP 1
    JR NZ,eft_next
    ; ticks left 8..6 the first frame, 5..3 the second, 2..0 the third
    LD A,PIC_BOOM
    LD (IX+EF_PIC),A
    LD A,C
    CP 6
    JR NC,eft_next
    INC (IX+EF_PIC)
    CP 3
    JR NC,eft_next
    INC (IX+EF_PIC)
eft_next:
    LD DE,EF_SIZE
    ADD IX,DE
    DJNZ eft_one
    RET

; --- Pickups ---

; pk_tick_all: the taken pickups a tick nearer coming back.
pk_tick_all:
    LD A,(G_NPK)
    OR A
    RET Z
    LD B,A
    LD IX,PICKS
pkt_one:
    LD L,(IX+PK_T)
    LD H,(IX+PK_T+1)
    LD A,H
    OR L
    JR Z,pkt_next
    DEC HL
    LD (IX+PK_T),L
    LD (IX+PK_T+1),H
pkt_next:
    LD DE,PK_SIZE
    ADD IX,DE
    DJNZ pkt_one
    RET

; pk_touch: player IY takes the pickups it touches (within 32 across and 48
; up or down of its centre) that it can use.
pk_touch:
    LD A,(G_NPK)
    OR A
    RET Z
    LD B,A
    LD IX,PICKS
pkh_one:
    PUSH BC
    LD A,(IX+PK_T)
    OR (IX+PK_T+1)
    JP NZ,pkh_next
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD E,(IX+PK_X)
    LD D,(IX+PK_X+1)
    OR A
    SBC HL,DE
    LD DE,32
    CALL wtr_within
    JR NC,pkh_next
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD E,(IX+PK_Z)
    LD D,(IX+PK_Z+1)
    OR A
    SBC HL,DE
    LD DE,32
    CALL wtr_within
    JR NC,pkh_next
    LD L,(IY+PL_Y)
    LD H,(IY+PL_Y+1)
    LD DE,-20
    ADD HL,DE
    LD E,(IX+PK_Y)
    LD D,(IX+PK_Y+1)
    OR A
    SBC HL,DE
    LD DE,48
    CALL wtr_within
    JR NC,pkh_next
    LD A,(IX+PK_ITEM)
    CALL pk_give
    JR NC,pkh_next
    ; taken: its sound; back after its time
    LD A,(IX+PK_ITEM)
    LD B,SND_WEAPON
    CP 6
    JR C,pkh_snd
    LD B,SND_POWER
    CP 9
    JR Z,pkh_snd
    CP 10
    JR Z,pkh_snd
    LD B,SND_ITEM
pkh_snd:
    LD A,B
    CALL snd_player
    LD A,(IX+PK_ITEM)
    DEC A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,pk_back
    ADD HL,DE
    LD A,(HL)
    LD (IX+PK_T),A
    INC HL
    LD A,(HL)
    LD (IX+PK_T+1),A
pkh_next:
    LD DE,PK_SIZE
    ADD IX,DE
    POP BC
    DEC B
    JP NZ,pkh_one
    RET

; pk_give: player IY takes item A if it can use it: CF = 1 taken.
pk_give:
    CP 6
    JR NC,pg_not_weapon
    ; a weapon (1-5) and its ammunition
    LD B,A
    LD C,1
pg_bit:
    SLA C
    DEC B
    JR NZ,pg_bit
    LD B,A
    LD A,(IY+PL_HAVE)
    AND C
    JR NZ,pg_had
    LD A,(IY+PL_HAVE)
    OR C
    LD (IY+PL_HAVE),A
    LD (IY+PL_WPN),B      ; a new one: in hand
pg_had:
    LD A,B
    CALL pg_ammo
    SCF
    RET
pg_not_weapon:
    CP 11
    JR C,pg_power
    SUB 10                ; ammunition 1-5
    CALL pg_ammo
    RET
pg_power:
    CP 6
    JR Z,pg_health
    CP 7
    JR Z,pg_mega
    CP 8
    JR Z,pg_armor
    CP 9
    JR Z,pg_shield
    ; invisibility: 20 seconds
    LD (IY+PL_INV),500 & 255
    LD (IY+PL_INV+1),500 >> 8
    SCF
    RET
pg_shield:
    LD (IY+PL_SHLD),375 & 255
    LD (IY+PL_SHLD+1),375 >> 8
    SCF
    RET
pg_health:
    LD E,25
    LD D,100
    JR pg_heal
pg_mega:
    LD E,50
    LD D,150
pg_heal:
    ; health + E, up to D (none when it has that already)
    LD L,(IY+PL_HP)
    LD H,(IY+PL_HP+1)
    LD A,H
    OR A
    RET NZ                ; (over 255: not)
    LD A,L
    CP D
    CCF
    CCF
    RET NC                ; has D already: not taken
    ADD A,E
    CP D
    JR C,pg_hp
    LD A,D
pg_hp:
    LD (IY+PL_HP),A
    SCF
    RET
pg_armor:
    LD A,(IY+PL_AR)
    CP 150
    CCF
    CCF
    RET NC
    ADD A,100
    CP 151
    JR C,pg_ar
    LD A,150
pg_ar:
    LD (IY+PL_AR),A
    SCF
    RET
; pg_ammo: player IY's ammunition A (1-5) plus a pickup's, up to its most:
; CF = 1 when there was room.
pg_ammo:
    LD C,A
    CALL wp_ammo_at
    LD A,C
    DEC A
    LD E,A
    LD D,0
    PUSH HL
    LD HL,ammo_most
    ADD HL,DE
    LD B,(HL)             ; the most
    LD HL,ammo_give
    ADD HL,DE
    LD C,(HL)             ; a pickup's
    POP HL
    LD A,(HL)
    CP B
    CCF
    CCF
    RET NC                ; full
    ADD A,C
    JR C,pga_most
    CP B
    JR C,pga_put
pga_most:
    LD A,B
pga_put:
    LD (HL),A
    SCF
    RET

; wp_best: player IY takes the best weapon it holds with ammunition.
wp_best:
    LD B,6
wb_try:
    DEC B
    LD A,B
    OR A
    JR Z,wb_take
    PUSH BC
    CALL wc_has
    POP BC
    JR Z,wb_try
wb_take:
    LD (IY+PL_WPN),B
    RET

; pl_timers: player IY's shield, invisibility, blame, pain and firing
; pictures run down; health over 100 drains a point a second.
pl_timers:
    PUSH IY
    POP HL
    LD DE,PL_SHLD
    ADD HL,DE
    CALL plt_word
    PUSH IY
    POP HL
    LD DE,PL_INV
    ADD HL,DE
    CALL plt_word
    LD A,(IY+PL_LASTT)
    OR A
    JR Z,plt_hurt
    DEC (IY+PL_LASTT)
plt_hurt:
    LD A,(IY+PL_HURT)
    OR A
    JR Z,plt_fire
    DEC (IY+PL_HURT)
plt_fire:
    LD A,(IY+PL_FIRE)
    OR A
    JR Z,plt_drain
    DEC (IY+PL_FIRE)
plt_drain:
    LD A,(IY+PL_HP+1)
    OR A
    JR NZ,plt_over
    LD A,(IY+PL_HP)
    CP 101
    RET C
plt_over:
    INC (IY+PL_DRAIN)
    LD A,(IY+PL_DRAIN)
    CP 25
    RET C
    LD (IY+PL_DRAIN),0
    LD L,(IY+PL_HP)
    LD H,(IY+PL_HP+1)
    DEC HL
    LD (IY+PL_HP),L
    LD (IY+PL_HP+1),H
    RET
; plt_word: the u16 at HL less one, down to 0.
plt_word:
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,D
    OR E
    RET Z
    DEC DE
    LD (HL),D
    DEC HL
    LD (HL),E
    RET
