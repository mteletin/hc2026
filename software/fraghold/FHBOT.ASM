; ===========================================================================
; FHBOT.ASM -- FRAGHOLD's bots: each tick a bot writes its own input record,
; as a person's keys and mouse would, from what it sees.
; How:         every few ticks it looks round: the nearest enemy the world
;              does not hide (and not an invisible one farther than 128)
;              becomes its target. With a target it turns toward it at a
;              limited rate, with a small error, keeps its distance, strafes
;              from side to side, picks the weapon that suits the range and
;              fires once it has had time to react. Without one it walks to
;              a pickup it chooses at random, and when it is stuck it jumps
;              and turns. The bots use the match's random numbers, so every
;              machine computes the same bots.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

BOT_EVERY   EQU 6             ; default (NORMAL) ticks between looks round
BOT_REACT   EQU 9             ; default (NORMAL) ticks before firing at a new target
BOT_TURN    EQU 40            ; default (NORMAL) max turn a tick (quarter steps)
BOT_LOS     EQU 3             ; lines of sight the bots' look rounds draw in a tick

; Difficulty tables indexed by CFG_DIFF & 3: 0=EASY, 1=NORMAL, 2=HARD, 3=NIGHTMARE.
; Entry 1 (NORMAL) matches the baseline constants above.
bd_every:   DB 10, 6, 4, 2    ; ticks between bot_look scans
bd_react:   DB 20, 9, 4, 1    ; reaction ticks before firing at a new target
bd_aim_m:   DB 15, 7, 3, 1    ; aim error RNG mask
bd_aim_s:   DB 7, 3, 1, 0     ; aim error bias subtracted (-7..8, -3..4, -1..2, 0..1)
bd_turn_s:  DB 6, 10, 15, 20  ; max yaw steps/tick (quarter steps = 4x)
bd_fire_w:  DB 6, 3, 3, 2     ; fire aim window +/- steps
bd_plan:    DB 1, 1, 2, 2     ; max path searches per tick

; bot_diff_byte: A = table HL's entry for CFG_DIFF (0..3). Clobbers D, E, HL.
bot_diff_byte:
    LD A,(CFG_DIFF)
    AND 3
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    RET

; bot_think: bot IY's input for this tick.
bot_think:
    XOR A
    LD (IY+PL_IN+IN_B),A
    LD (IY+PL_IN+IN_W),A
    LD (IY+PL_IN+IN_TURN),A
    LD (IY+PL_IN+IN_LOOK),A
    LD HL,(G_TICK)
    LD (IY+PL_IN+IN_TICK),L
    LD (IY+PL_IN+IN_TICK+1),H
    LD A,(IY+PL_ST)
    CP 1
    JR Z,bt_alive
    CALL bot_tried
    LD (HL),0             ; a look round it had going ends with it
    RET
bt_alive:
    ; its target still there?
    LD A,(IY+PL_BTGT)
    CP 0xFF
    JR Z,bt_look
    CALL pl_at
    LD A,(IX+PL_ST)
    CP 1
    JR Z,bt_look
    LD (IY+PL_BTGT),0xFF
bt_look:
    DEC (IY+PL_BSEE)
    JP P,bt_go
    LD HL,bd_every
    CALL bot_diff_byte
    LD B,A
    LD A,(CFG_BOTS)
    CP 5
    LD A,B
    JR C,bt_lset
    ADD A,3               ; 5-7 bots: spread scans across 9+ ticks
bt_lset:
    LD (IY+PL_BSEE),A
    CALL bot_look
bt_go:
    LD A,(IY+PL_BREACT)
    OR A
    JR Z,bt_react
    DEC (IY+PL_BREACT)
bt_react:
    LD A,(IY+PL_BTGT)
    CP 0xFF
    JR Z,bt_roam
    CALL bot_fight
    JR bt_stuck
bt_roam:
    CALL bot_roam
bt_stuck:
    CALL bot_edges        ; not off a ledge it did not mean to leave
    ; every 8 ticks: has it moved since?
    LD A,(G_TICK)
    ADD A,(IY+PL_NUM)
    AND 7
    RET NZ
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD E,(IY+PL_BOX)
    LD D,(IY+PL_BOX+1)
    OR A
    SBC HL,DE
    CALL abs_hl
    PUSH HL
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD E,(IY+PL_BOZ)
    LD D,(IY+PL_BOZ+1)
    OR A
    SBC HL,DE
    CALL abs_hl
    POP DE
    ADD HL,DE
    LD DE,6
    OR A
    SBC HL,DE
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD (IY+PL_BOX),L
    LD (IY+PL_BOX+1),H
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD (IY+PL_BOZ),L
    LD (IY+PL_BOZ+1),H
    JR NC,bt_moved
    ; it meant to move and did not: jump, turn, and go somewhere else
    LD A,(IY+PL_IN+IN_B)
    AND 0x0F
    RET Z
    INC (IY+PL_BSTK)
    LD A,(IY+PL_BSTK)
    CP 2
    RET C
    LD (IY+PL_BSTK),0
    LD A,(IY+PL_IN+IN_B)
    OR 1 << B_JUMP
    LD (IY+PL_IN+IN_B),A
    CALL rand
    AND 0x7F
    SUB 64
    LD (IY+PL_IN+IN_TURN),A
    LD (IY+PL_BGOAL),0xFE ; choose another goal
    RET
bt_moved:
    LD (IY+PL_BSTK),0
    RET

; bot_edges: bot IY standing: each way its keys move it that would step off
; a ledge (a drop of more than 40 within 24) is dropped from them (a strafe
; turns to the other side), unless its path's next link means to leave the
; edge (a jump, a drop, a rocket jump).
bot_edges:
    LD A,(IY+PL_GND)
    OR A
    RET Z
    LD A,(IY+PL_IN+IN_B)
    AND 0x0F
    RET Z
    LD A,(IY+PL_BRJ)
    AND 3
    RET NZ                ; a rocket jump on its way
    LD A,(IY+PL_BTGT)
    CP 0xFF
    JR NZ,be_keys         ; fighting: no path to follow
    LD A,(IY+PL_PATHK)
    CP (IY+PL_PATHN)
    JR NC,be_keys
    LD L,A
    LD H,0
    ADD HL,HL
    PUSH IY
    POP DE
    ADD HL,DE
    LD DE,PL_PATH+1
    ADD HL,DE
    LD A,(HL)
    AND 0xE0
    RET NZ                ; a jump, a drop, a lift or a rocket jump: meant
be_keys:
    CALL pl_to_cam
    LD C,B_FWD
    LD B,0
    CALL be_way
    LD C,B_BACK
    LD B,128
    CALL be_way
    LD C,B_RIGHT
    LD B,64
    CALL be_way
    LD C,B_LEFT
    LD B,192
; be_way: key bit C, the way yaw + B: dropped when it leads off a ledge.
be_way:
    LD A,(IY+PL_IN+IN_B)
    LD E,A
    LD A,C
    LD D,1
be_bit:
    OR A
    JR Z,be_mask
    SLA D
    DEC A
    JR be_bit
be_mask:
    LD A,E
    AND D
    RET Z                 ; not pressed
    PUSH DE
    LD A,(IY+PL_YAW+1)
    ADD A,B
    CALL bot_ledge
    POP DE
    RET NC
    LD A,D
    CPL
    AND (IY+PL_IN+IN_B)
    LD (IY+PL_IN+IN_B),A
    ; a strafe goes the other way next
    LD A,(IY+PL_BSTR)
    NEG
    LD (IY+PL_BSTR),A
    RET

; bot_ledge: CF = 1 when 24 units from bot IY along yaw A the floor is more
; than 40 below (and no wall is there). Expects pl_to_cam already called.
; Checks QY - 40 first: solid floor is the common case and exits in one call
; with the exact same (!wall && !floor) result.
bot_ledge:
    PUSH AF
    CALL e3d_here
    POP AF
    PUSH AF
    CALL sin_a
    LD BC,24
    CALL mul_q14
    LD DE,(E3D_P_QX)
    ADD HL,DE
    LD (E3D_P_QX),HL
    POP AF
    CALL cos_a
    LD BC,24
    CALL mul_q14
    LD DE,(E3D_P_QZ)
    ADD HL,DE
    LD (E3D_P_QZ),HL
    LD HL,(E3D_P_QY)
    LD DE,-40
    ADD HL,DE
    LD (E3D_P_QY),HL
    CALL e3d_blocked
    CCF
    RET NC                ; solid floor under it: no ledge
    LD HL,(E3D_P_QY)
    LD DE,40
    ADD HL,DE
    LD (E3D_P_QY),HL
    CALL e3d_blocked
    CCF                   ; no wall there: a ledge
    RET

; bot_tried: HL = where bot IY keeps whom its look round found hidden.
bot_tried:
    LD HL,G_TRIED
    LD A,(IY+PL_NUM)
    ADD A,L
    LD L,A
    RET NC
    INC H
    RET

; bot_look: bot IY's target: the nearest living enemy it can see. Those in
; reach are tried nearest first, and the first the world does not hide is
; the one. A line of sight is up to 133 points of the world tried, and the
; look rounds of all the bots draw at most BOT_LOS of them a tick: a round
; that needs more goes on the next tick, past those it found hidden, so no
; tick outgrows a frame for it.
bot_look:
    CALL bot_tried
    LD A,(HL)
    LD (G_TRY),A
    OR A
    JR NZ,bl_on           ; its round goes on: the same aim's error
    CALL rand
    LD B,A
    LD HL,bd_aim_m
    CALL bot_diff_byte
    AND B
    LD B,A
    LD HL,bd_aim_s
    CALL bot_diff_byte
    LD C,A
    LD A,B
    SUB C
    LD (IY+PL_BAIM),A     ; its aim's error for a while (yaw steps)
bl_on:
    ; each player's key in G_BLD: 2 x how far it is, its target's one less
    ; (it wins a tie, as it always has), 0xFFFF when it is no candidate
    LD IX,PLAYERS
    LD HL,G_BLD
    LD BC,NPL << 8 | 1    ; C: its bit
bl_one:
    PUSH BC
    PUSH HL
    LD DE,0xFFFF
    LD A,(IX+PL_ST)
    CP 1
    JR NZ,bl_put          ; not alive
    LD A,(IX+PL_NUM)
    CP (IY+PL_NUM)
    JR Z,bl_put           ; itself
    LD A,(G_TRY)
    AND C
    JR NZ,bl_put          ; found hidden earlier in the round
    CALL bot_dist         ; HL = how far
    LD DE,0xFFFF
    LD BC,-1600
    PUSH HL
    ADD HL,BC
    POP HL
    JR C,bl_put           ; 1,600 or more: out of reach
    ; invisible: not seen beyond 128
    LD A,(IX+PL_INV)
    OR (IX+PL_INV+1)
    JR Z,bl_key
    LD A,H
    OR A
    JR NZ,bl_put
    LD A,L
    CP 129
    JR NC,bl_put
bl_key:
    ADD HL,HL
    INC HL
    LD A,(IX+PL_NUM)
    CP (IY+PL_BTGT)
    JR NZ,bl_keyed
    DEC HL
bl_keyed:
    EX DE,HL
bl_put:
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,PL_SIZE
    ADD IX,DE
    POP BC
    RLC C
    DJNZ bl_one
bl_try:
    LD HL,G_BLD
    LD BC,0xFFFF          ; the least key yet
bl_min:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    EX DE,HL
    OR A
    SBC HL,BC
    JR NC,bl_more
    ADD HL,BC
    LD B,H
    LD C,L
    PUSH DE
    POP IX                ; just past its key
bl_more:
    EX DE,HL
    LD A,L
    CP (G_BLD+2*NPL) & 255
    JR NZ,bl_min
    LD A,B
    CP 0xFF
    LD (G_SEEN),A
    JR Z,bl_over          ; no one left: no one seen
    LD HL,G_LOSLEFT
    LD A,(HL)
    OR A
    JR Z,bl_later         ; no line of sight left this tick
    DEC (HL)
    PUSH IX
    POP HL
    DEC HL
    LD (HL),0xFF          ; tried: no candidate now
    DEC HL
    LD (HL),0xFF
    LD A,L
    SUB G_BLD & 255
    RRCA                  ; its player
    LD (G_SEEN),A
    CALL pl_at
    CALL bot_sees
    JR NC,bl_over         ; seen: the round is over
    LD A,(G_SEEN)         ; hidden: noted, and the next nearest
    LD B,A
    INC B
    XOR A
    SCF
bl_bit:
    RLA
    DJNZ bl_bit
    LD HL,G_TRY
    OR (HL)
    LD (HL),A
    JR bl_try
bl_later:
    LD (IY+PL_BSEE),0     ; the round goes on next tick
    CALL bot_tried
    LD A,(G_TRY)
    LD (HL),A
    RET
bl_over:
    CALL bot_tried
    LD (HL),0
    LD A,(G_SEEN)
    CP (IY+PL_BTGT)
    RET Z
    CP 0xFF
    JR NZ,bl_new
    ; it lost sight of its target: it goes where it saw it last
    LD A,(IY+PL_BTGT)
    CALL pl_at
    LD A,(IX+PL_ST)
    CP 1
    JR NZ,bl_lost         ; dead: nothing to chase
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD (IY+PL_BGX),L
    LD (IY+PL_BGX+1),H
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD DE,-E3D_EYE2       ; (the goal is kept as a point under the eye)
    ADD HL,DE
    LD (IY+PL_BGY),L
    LD (IY+PL_BGY+1),H
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD (IY+PL_BGZ),L
    LD (IY+PL_BGZ+1),H
    LD (IY+PL_BGOAL),0xFC ; a chase: a path to there next
bl_lost:
    LD A,0xFF
bl_new:
    LD (IY+PL_BTGT),A
    LD HL,bd_react
    CALL bot_diff_byte
    LD (IY+PL_BREACT),A
    RET

; bot_dist: HL = how far player IX is from bot IY.
bot_dist:
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    PUSH HL
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD E,(IY+PL_Y)
    LD D,(IY+PL_Y+1)
    OR A
    SBC HL,DE
    PUSH HL
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    POP BC
    POP DE
    PUSH IX
    CALL dist3
    POP IX
    RET

; bot_sees: CF = 1 when the world hides player IX's eye from bot IY's.
bot_sees:
    CALL wp_eye
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD (G_EX),HL
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD DE,-8
    ADD HL,DE
    LD (G_EY),HL
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD (G_EZ),HL
    JP fh_los

; bot_fight: bot IY against its target: it turns to it, keeps its distance,
; strafes, takes the weapon for the range and fires when it is on target.
bot_fight:
    LD (IY+PL_BGOAL),0xFE ; after the fight: a new goal, a new path
    LD A,(IY+PL_BTGT)
    CALL pl_at
    CALL bot_dist
    LD (G_T+16),HL        ; the distance
    ; where to aim: its centre, 12 under its eye
    LD L,(IX+PL_X)
    LD H,(IX+PL_X+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    LD (G_T+18),HL        ; dx
    LD L,(IX+PL_Z)
    LD H,(IX+PL_Z+1)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    LD (G_T+20),HL        ; dz
    LD L,(IX+PL_Y)
    LD H,(IX+PL_Y+1)
    LD DE,-12
    ADD HL,DE
    LD E,(IY+PL_Y)
    LD D,(IY+PL_Y+1)
    OR A
    SBC HL,DE
    LD (G_T+22),HL        ; dy
    CALL bot_lead         ; a projectile: where the target will be
    LD DE,(G_T+18)
    LD HL,(G_T+20)
    CALL yaw_of
    ADD A,(IY+PL_BAIM)
    CALL bot_turn_to      ; A = how far off it still is
    LD (G_T+24),A
    ; the pitch
    LD HL,(G_T+18)
    CALL abs_hl
    PUSH HL
    LD HL,(G_T+20)
    CALL abs_hl
    POP DE
    ADD HL,DE             ; about the run
    EX DE,HL
    LD HL,(G_T+22)
    CALL pitch_of
    CALL bot_look_to
    ; the distance it likes: 160-400
    LD HL,(G_T+16)
    LD DE,400
    OR A
    SBC HL,DE
    JR C,bf_near
    LD A,1 << B_FWD
    JR bf_moves
bf_near:
    LD HL,(G_T+16)
    LD DE,160
    OR A
    SBC HL,DE
    LD A,0
    JR NC,bf_moves
    LD A,1 << B_BACK
bf_moves:
    LD B,A
    ; the strafe: a side for a while, then the other
    LD A,(IY+PL_BSTR)
    OR A
    JR NZ,bf_strafing
    CALL rand
    AND 31
    ADD A,12
    BIT 7,H
    JR Z,bf_side
    NEG
bf_side:
    LD (IY+PL_BSTR),A
bf_strafing:
    LD A,(IY+PL_BSTR)
    BIT 7,A
    JR NZ,bf_left
    DEC (IY+PL_BSTR)
    LD A,B
    OR 1 << B_RIGHT
    JR bf_keys
bf_left:
    INC (IY+PL_BSTR)
    LD A,B
    OR 1 << B_LEFT
bf_keys:
    LD B,A
    ; now and then a jump (more often on NIGHTMARE)
    CALL rand
    LD C,6
    LD E,A
    LD A,(CFG_DIFF)
    AND 3
    CP 3
    JR NZ,bf_jchk
    LD C,14
bf_jchk:
    LD A,E
    CP C
    LD A,B
    JR NC,bf_nojump
    OR 1 << B_JUMP
bf_nojump:
    LD B,A
    ; fire: reacted, and on target within the difficulty's aim window
    LD A,(IY+PL_BREACT)
    OR A
    JR NZ,bf_hold
    LD HL,bd_fire_w
    CALL bot_diff_byte
    LD C,A
    ADD A,A
    INC A
    LD E,A
    LD A,(G_T+24)
    ADD A,C
    CP E
    JR NC,bf_hold
    SET B_FIRE,B
bf_hold:
    LD (IY+PL_IN+IN_B),B
    JP bot_weapon

; bot_lead: with a weapon whose shots fly (nails, grenades, rockets), the
; target IX's speed times the shot's time to it added to (G_T+18, G_T+20).
bot_lead:
    LD A,(CFG_DIFF)
    AND 3
    RET Z                 ; EASY: no shot leading
    LD A,(IY+PL_WPN)
    LD E,40               ; nails: 40 units a tick
    CP 2
    JR Z,bld_t
    LD E,24               ; grenades
    CP 3
    JR Z,bld_t
    LD E,36               ; rockets
    CP 4
    RET NZ
bld_t:
    LD D,0
    LD HL,(G_T+16)        ; the distance
    PUSH IX
    CALL divu             ; the ticks it flies
    POP IX
    LD (G_T+26),HL
    LD E,(IX+PL_VX)
    LD D,(IX+PL_VX+1)
    LD BC,(G_T+26)
    PUSH IX
    CALL mul_q8           ; speed (1/256) x ticks
    POP IX
    LD DE,(G_T+18)
    ADD HL,DE
    LD (G_T+18),HL
    LD E,(IX+PL_VZ)
    LD D,(IX+PL_VZ+1)
    LD BC,(G_T+26)
    PUSH IX
    CALL mul_q8
    POP IX
    LD DE,(G_T+20)
    ADD HL,DE
    LD (G_T+20),HL
    RET

; bot_turn_to: bot IY turns toward yaw A, at most the difficulty's max turn a
; tick: A = how far off it was (s8, steps).
bot_turn_to:
    SUB (IY+PL_YAW+1)
    PUSH AF
    LD C,A                ; signed delta in steps
    LD HL,bd_turn_s
    CALL bot_diff_byte
    LD D,A                ; max yaw steps/tick
    BIT 7,C
    JR NZ,btt_is_neg
    LD A,C
    CP D
    JR C,btt_scale
    LD A,D
    JR btt_scale
btt_is_neg:
    LD A,C
    NEG
    CP D
    LD A,C
    JR C,btt_scale
    LD A,D
    NEG
btt_scale:
    ADD A,A
    ADD A,A
    LD (IY+PL_IN+IN_TURN),A
    POP AF
    RET

; bot_look_to: bot IY's pitch toward A (steps, up positive).
bot_look_to:
    CP 31
    JR C,blt_in
    CP -30
    JR NC,blt_in
    BIT 7,A
    LD A,30
    JR Z,blt_in
    LD A,-30
blt_in:
    ADD A,A
    ADD A,A               ; quarter steps
    SUB (IY+PL_PIT)
    CP 17
    JR C,blt_put
    CP -16
    JR NC,blt_put
    BIT 7,A
    LD A,16
    JR Z,blt_put
    LD A,-16
blt_put:
    LD (IY+PL_IN+IN_LOOK),A
    RET

; bot_roam: bot IY walks to a pickup (or a spawn point) it chose: along the
; arena's graph when it has one, else straight.
bot_roam:
    LD HL,(G_NAVN)
    LD A,H
    OR L
    JP Z,br_straight
    LD A,(IY+PL_BGOAL)
    CP 0xFE
    JR NC,brg_new         ; none yet
    CP 0xFC
    JR Z,brg_chase        ; where an enemy was last seen
    CALL bot_follow
    JR NC,brg_done        ; on its way
    ; its path walked: the whole way (a short path), or only its first part
    LD A,(IY+PL_PATHN)
    CP NPATH
    JR C,brg_new
    CALL brg_turn
    JR NZ,brg_done        ; another bot searched this tick: next tick
    LD E,(IY+PL_PGOAL)
    LD D,(IY+PL_PGOAL+1)
    CALL nav_plan
    JR C,brg_lost
    CALL bot_follow
    JR brg_done
brg_new:
    CALL brg_turn
    JR NZ,brg_done
    CALL br_new_goal
    JR brg_plan
brg_chase:
    CALL brg_turn
    JR NZ,brg_done
brg_plan:
    LD (IY+PL_BGOAL),0xFB ; (a goal with a path now)
    LD L,(IY+PL_BGX)
    LD H,(IY+PL_BGX+1)
    LD (G_SX),HL
    LD L,(IY+PL_BGY)
    LD H,(IY+PL_BGY+1)
    LD DE,E3D_EYE2        ; a pickup's centre or a spawn point: the eye above it
    ADD HL,DE
    LD (G_SY),HL
    LD L,(IY+PL_BGZ)
    LD H,(IY+PL_BGZ+1)
    LD (G_SZ),HL
    CALL nav_nearest
    EX DE,HL
    CALL nav_plan
    JR C,brg_lost
    CALL bot_follow
brg_done:
    JP bot_weapon_best
brg_lost:
    LD (IY+PL_BGOAL),0xFE
    JP bot_weapon_best
; brg_turn: Z when this bot may search for a path this tick (EASY: every 4th
; tick, 1/tick; NORMAL: 1/tick; HARD/NIGHTMARE: up to 2/tick).
brg_turn:
    LD A,(CFG_DIFF)
    AND 3
    JR NZ,brgt_chk
    LD A,(G_TICK)
    AND 3
    RET NZ
    JR brgt_cnt
brgt_chk:
    LD A,(CFG_BOTS)
    CP 5
    JR C,brgt_cnt
    LD A,(G_TICK)
    AND 7
    RET NZ                ; 5-7 bots: at most one BFS every 8 ticks (prevents spike)
brgt_cnt:
    LD HL,bd_plan
    CALL bot_diff_byte
    LD C,A
    LD A,(G_PLANNED)
    CP C
    JR C,brgt_ok
    OR 1
    RET
brgt_ok:
    INC A
    LD (G_PLANNED),A
    XOR A
    RET
br_straight:
    LD A,(IY+PL_BGOAL)
    CP 0xFE
    JR NC,br_choose       ; none yet (0xFE, 0xFF)
    ; there yet?
    CALL br_goal_d
    LD DE,40
    OR A
    SBC HL,DE
    JR NC,br_walk
br_choose:
    CALL br_new_goal
br_walk:
    LD L,(IY+PL_BGX)
    LD H,(IY+PL_BGX+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    EX DE,HL
    LD L,(IY+PL_BGZ)
    LD H,(IY+PL_BGZ+1)
    LD C,(IY+PL_Z)
    LD B,(IY+PL_Z+1)
    OR A
    SBC HL,BC
    CALL yaw_of
    CALL bot_turn_to
    ; forward when it faces the goal within 24 steps
    ADD A,24
    CP 49
    LD A,0
    JR NC,br_keys
    LD A,1 << B_FWD
br_keys:
    LD (IY+PL_IN+IN_B),A
    XOR A
    CALL bot_look_to      ; level
    JP bot_weapon_best

; br_goal_d: HL = about how far bot IY is from its goal (across).
br_goal_d:
    LD L,(IY+PL_BGX)
    LD H,(IY+PL_BGX+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    CALL abs_hl
    PUSH HL
    LD L,(IY+PL_BGZ)
    LD H,(IY+PL_BGZ+1)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    CALL abs_hl
    POP DE
    ADD HL,DE
    RET

; br_new_goal: bot IY's next goal: a pickup it wants (a weapon it does not
; hold, ammunition for one it does, health when hurt, armor when it has
; little, a power-up), from a random one on; else a spawn point.
br_new_goal:
    LD A,(G_NPK)
    OR A
    JR Z,bng_spawn
    LD B,A
    CALL rand
    AND 0x7F
bng_mod:
    CP B
    JR C,bng_try
    SUB B
    JR bng_mod
bng_try:
    LD C,A                ; the first tried
    LD A,(G_NPK)
    LD B,A
bng_look:
    PUSH BC
    LD A,C
    CALL bng_pick         ; HL = its record
    PUSH HL
    POP IX
    LD A,(IX+PK_T)
    OR (IX+PK_T+1)
    JR NZ,bng_no          ; taken
    LD A,(IX+PK_ITEM)
    CALL bot_wants
    JR Z,bng_yes
bng_no:
    POP BC
    INC C
    LD A,(G_NPK)
    CP C
    JR NZ,bng_on
    LD C,0                ; round to the first
bng_on:
    DJNZ bng_look
    JR bng_spawn
bng_yes:
    POP BC
    LD A,C
bng_got:
    LD (IY+PL_BGOAL),A
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE             ; 9 x
    LD DE,PICKS
    ADD HL,DE
    JR bng_put
bng_spawn:
    LD A,(G_NSP)
    OR A
    RET Z
    LD B,A
    CALL rand
    AND 0x7F
bng_smod:
    CP B
    JR C,bng_sgot
    SUB B
    JR bng_smod
bng_sgot:
    LD (IY+PL_BGOAL),0xFD
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE             ; 7 x
    LD DE,(G_SPAWNP)
    ADD HL,DE
bng_put:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (IY+PL_BGX),E
    LD (IY+PL_BGX+1),D
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (IY+PL_BGY),E
    LD (IY+PL_BGY+1),D
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (IY+PL_BGZ),E
    LD (IY+PL_BGZ+1),D
    RET

; bng_pick: HL = pickup A's record.
bng_pick:
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE             ; 9 x
    LD DE,PICKS
    ADD HL,DE
    RET

; bot_wants: Z when bot IY wants item A: a weapon it does not hold,
; ammunition for one it holds and is short of, health under 80 (the big one
; under 150), armor under 100, a power-up.
bot_wants:
    CP 6
    JR NC,bwn_other
    LD B,A
    LD C,1
bwn_bit:
    SLA C
    DEC B
    JR NZ,bwn_bit
    LD A,(IY+PL_HAVE)
    AND C
    JR NZ,bwn_no
bwn_yes:
    XOR A
    RET
bwn_no:
    OR 1
    RET
bwn_other:
    CP 11
    JR C,bwn_power
    SUB 10                ; ammunition 1-5: for a weapon it holds, under half its most
    LD B,A
    LD C,1
bwn_abit:
    SLA C
    DEC B
    JR NZ,bwn_abit
    LD B,A
    LD A,(IY+PL_HAVE)
    AND C
    JR Z,bwn_no
    LD A,B
    CALL wp_ammo_at
    LD C,(HL)
    LD A,B
    DEC A
    LD E,A
    LD D,0
    LD HL,ammo_most
    ADD HL,DE
    LD A,(HL)
    SRL A
    CP C
    JR Z,bwn_no
    JR C,bwn_no
    JR bwn_yes
bwn_power:
    CP 9
    JR NC,bwn_yes         ; the shield, invisibility
    LD C,A
    LD A,(IY+PL_HP+1)
    OR A
    JR NZ,bwn_no
    LD A,C
    CP 8
    JR Z,bwn_armor
    LD B,80
    CP 6
    JR Z,bwn_hp
    LD B,150
bwn_hp:
    LD A,(IY+PL_HP)
    CP B
    JR NC,bwn_no
    JR bwn_yes
bwn_armor:
    LD A,(IY+PL_AR)
    CP 100
    JR NC,bwn_no
    JR bwn_yes

; bot_weapon: bot IY asks for the weapon that suits the distance G_T+16.
bot_weapon:
    LD A,(CFG_DIFF)
    AND 3
    JR Z,bw_close         ; EASY: sticks to shotgun/nails/grenades/pistol
    LD DE,550
    CP 2
    JR C,bw_lchk
    LD DE,650             ; HARD/NIGHTMARE: uses lightning farther
bw_lchk:
    LD HL,(G_T+16)
    ; the lightning gun within DE
    OR A
    SBC HL,DE
    JR NC,bw_far
    LD B,5
    CALL bw_try
    RET Z
bw_far:
    ; the rockets beyond 130 (110 on HARD/NIGHTMARE)
    LD A,(CFG_DIFF)
    AND 3
    LD DE,130
    CP 2
    JR C,bw_rchk
    LD DE,110
bw_rchk:
    LD HL,(G_T+16)
    OR A
    SBC HL,DE
    JR C,bw_close
    LD B,4
    CALL bw_try
    RET Z
bw_close:
    ; the shotgun within 300
    LD HL,(G_T+16)
    LD DE,300
    OR A
    SBC HL,DE
    JR NC,bw_nails
    LD B,1
    CALL bw_try
    RET Z
bw_nails:
    LD B,2
    CALL bw_try
    RET Z
    LD B,1
    CALL bw_try
    RET Z
    LD B,3
    CALL bw_try
    RET Z
    LD (IY+PL_IN+IN_W),1  ; the pistol
    RET
; bw_try: Z when bot IY holds weapon B with ammunition; then it asks for it.
bw_try:
    PUSH BC
    CALL wc_has
    POP BC
    JR Z,bwt_no
    LD A,B
    INC A
    LD (IY+PL_IN+IN_W),A
    XOR A
    RET
bwt_no:
    OR 1
    RET

; bot_weapon_best: roaming, bot IY holds its best weapon.
bot_weapon_best:
    LD HL,1000
    LD (G_T+16),HL
    JP bot_weapon
