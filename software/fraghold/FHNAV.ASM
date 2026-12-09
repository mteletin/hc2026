; ===========================================================================
; FHNAV.ASM -- FRAGHOLD's bots find their way: the arena's navigation graph
; (the level compiler's: points where a player stands, about every 64 units
; on every floor, and the links between them: walk, jump, drop, the air
; lift, the rocket jump), a search for a path, and a bot following it.
; How:         a search is breadth first from the bot's nearest point, so a
;              path has the fewest links; a bot takes a rocket jump only
;              with a rocket in hand and 60 health or more. The path's first
;              24 points go into the bot's record; when it has walked them
;              it searches again from where it is.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

NAV_WALK    EQU 0
NAV_JUMP    EQU 1
NAV_DROP    EQU 2
NAV_LIFT    EQU 3
NAV_RJ      EQU 4

fh_paged_nav: DB 0        ; 1 when bots' graph lives in FH_NAV_PAGE (0 on flat bare Z80)

fh_nav_enter:
    PUSH AF
    LD A,(fh_paged_nav)
    OR A
    JR Z,fne_done
    PUSH HL
    PUSH BC
    LD HL,FH_NAV_PAGE
    CALL e3d_page_open
    POP BC
    POP HL
fne_done:
    POP AF
    RET

fh_nav_leave:
    PUSH AF
    LD A,(fh_paged_nav)
    OR A
    JR Z,fnl_done
    CALL e3d_page_world
fnl_done:
    POP AF
    RET

; nav_setup: the graph at HL (the level's: u16 points, 9 bytes each, then
; the links).
nav_setup:
    CALL fh_nav_enter
    CALL nav_setup_in
    JP fh_nav_leave
nav_setup_in:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (G_NAVP),HL
    LD A,D
    CP NAVMAX >> 8
    JR C,nvs_n
    LD DE,NAVMAX-1        ; (a larger graph: its first points only)
nvs_n:
    LD (G_NAVN),DE
    ; its links after the points
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE             ; 9 x
    POP DE
    ADD HL,DE
    LD (G_NAVL),HL
    RET

; nav_point: IX = point HL's record (x, y, z, its first link, how many).
nav_point:
    PUSH DE
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,(G_NAVP)
    ADD HL,DE
    PUSH HL
    POP IX
    POP DE
    RET

; nav_nearest: HL = the point nearest (G_SX, G_SY, G_SZ): across, and twice
; as much up or down (a floor above is farther than it looks).
nav_nearest:
    CALL fh_nav_enter
    CALL nav_nearest_in
    JP fh_nav_leave
nav_nearest_in:
    LD HL,0xFFFF
    LD (G_T+20),HL        ; the best's distance
    LD HL,0
    LD (G_T+22),HL        ; the best
    LD (G_T+24),HL        ; the point being tried
    LD IX,(G_NAVP)
    LD BC,(G_NAVN)
nn_one:
    LD A,B
    OR C
    JR Z,nn_done
    PUSH BC
    LD L,(IX+0)
    LD H,(IX+1)
    LD DE,(G_SX)
    OR A
    SBC HL,DE
    CALL abs_hl
    PUSH HL
    LD L,(IX+4)
    LD H,(IX+5)
    LD DE,(G_SZ)
    OR A
    SBC HL,DE
    CALL abs_hl
    POP DE
    ADD HL,DE
    PUSH HL
    LD L,(IX+2)
    LD H,(IX+3)
    LD DE,(G_SY)
    OR A
    SBC HL,DE
    CALL abs_hl
    ADD HL,HL
    POP DE
    ADD HL,DE
    JR C,nn_next          ; (far beyond)
    LD DE,(G_T+20)
    OR A
    SBC HL,DE
    JR NC,nn_next
    ADD HL,DE
    LD (G_T+20),HL
    LD HL,(G_T+24)
    LD (G_T+22),HL
nn_next:
    LD HL,(G_T+24)
    INC HL
    LD (G_T+24),HL
    LD DE,9
    ADD IX,DE
    POP BC
    DEC BC
    JR nn_one
nn_done:
    LD HL,(G_T+22)
    RET

; nav_plan: bot IY's path to point DE (G_NAVG), from the point nearest it.
; CF = 1 when there is none.
nav_plan:
    CALL fh_nav_enter
    CALL nav_plan_in
    JP fh_nav_leave
nav_plan_in:
    LD (G_NAVG),DE
    LD (IY+PL_PGOAL),E
    LD (IY+PL_PGOAL+1),D
    XOR A
    LD (IY+PL_PATHN),A
    LD (IY+PL_PATHK),A
    CALL brj_phase0
    LD (IY+PL_RJX+1),0x80
    ; a rocket jump: rockets in hand (or held, with ammunition) and 60 health
    XOR A
    LD (G_NAVB),A
    BIT 7,(IY+PL_BRJ)
    JR NZ,np_rj           ; one failed this life
    LD A,(IY+PL_HAVE)
    AND 1 << 4
    JR Z,np_rj
    LD A,(IY+PL_AMMO+3)
    OR A
    JR Z,np_rj
    LD A,(IY+PL_HP+1)
    OR A
    JR NZ,np_canrj
    LD A,(IY+PL_HP)
    CP 60
    JR C,np_rj
np_canrj:
    LD A,1
    LD (G_NAVB),A
np_rj:
    CALL wp_eye           ; (the graph's points are eyes too)
    CALL nav_nearest_in   ; the start
    PUSH HL
    ; every point unreached
    LD HL,NAVPAR
    LD DE,NAVPAR+1
    LD BC,2*NAVMAX-1
    LD (HL),0xFF
    LDIR
    POP HL
    PUSH HL
    CALL np_par_at
    POP DE
    LD (HL),E             ; the start: its own way in
    INC HL
    LD (HL),D
    LD HL,NAVQ
    LD (G_QHEAD),HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (G_QTAIL),HL
np_next:
    ; the next point out of the queue
    LD HL,(G_QHEAD)
    LD DE,(G_QTAIL)
    OR A
    SBC HL,DE
    SCF
    RET Z                 ; the queue is empty: no path
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (G_QHEAD),HL
    LD HL,(G_NAVG)
    OR A
    SBC HL,DE
    JR Z,np_found
    LD (G_T+26),DE        ; the point
    EX DE,HL
    CALL nav_point
    LD L,(IX+6)
    LD H,(IX+7)           ; its first link
    ADD HL,HL
    LD DE,(G_NAVL)
    ADD HL,DE
    LD B,(IX+8)           ; how many
    LD A,B
    OR A
    JR Z,np_next
np_link:
    PUSH BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    ; a rocket jump only for a bot that can
    LD A,D
    AND 0xE0
    CP NAV_RJ << 5
    JR NZ,np_take
    LD A,(G_NAVB)
    OR A
    JR Z,np_skip
np_take:
    LD A,D
    AND 0xE0
    LD C,A                ; the link's kind (bits 13-15)
    LD A,D
    AND 0x1F
    LD D,A                ; the point it goes to
    LD HL,(G_NAVN)
    SCF
    SBC HL,DE
    JR C,np_skip          ; beyond the graph kept
    PUSH DE
    EX DE,HL
    CALL np_par_at
    LD A,(HL)
    INC HL
    AND (HL)
    INC A
    POP DE
    JR NZ,np_skip         ; reached already
    ; its way in: this point and the link's kind
    PUSH DE
    LD DE,(G_T+26)
    LD (HL),D
    LD A,D
    OR C
    LD (HL),A
    DEC HL
    LD (HL),E
    POP DE
    LD HL,(G_QTAIL)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (G_QTAIL),HL
np_skip:
    POP HL
    POP BC
    DJNZ np_link
    JP np_next
np_found:
    ; back from the goal to the start, into the queue's room (it is not
    ; needed now), then its first NPATH points in order into the bot
    LD HL,NAVQ
    LD (G_QTAIL),HL
    LD DE,(G_NAVG)
npf_back:
    PUSH DE
    EX DE,HL
    CALL np_par_at
    LD E,(HL)
    INC HL
    LD D,(HL)             ; its way in
    POP HL                ; the point
    PUSH DE
    LD A,D
    AND 0x1F
    LD D,A
    OR A
    SBC HL,DE
    ADD HL,DE
    POP BC                ; the way in, kind and all
    JR Z,npf_start        ; its own way in: the start
    ; keep the point with the kind of the link into it
    LD A,B
    AND 0xE0
    OR H
    LD H,A
    PUSH DE
    EX DE,HL
    LD HL,(G_QTAIL)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (G_QTAIL),HL
    POP DE                ; the point before it
    JR npf_back
npf_start:
    ; the points from the queue's end backwards
    LD HL,(G_QTAIL)
    LD DE,NAVQ
    OR A
    SBC HL,DE
    SRL H
    RR L                  ; how many
    LD A,H
    OR A
    JR NZ,npf_most
    LD A,L
    CP NPATH+1
    JR C,npf_n
npf_most:
    LD A,NPATH
npf_n:
    LD (IY+PL_PATHN),A
    OR A
    RET Z                 ; already there
    LD B,A
    PUSH IY
    POP DE
    LD HL,PL_PATH
    ADD HL,DE
    EX DE,HL              ; DE = the bot's path
    LD HL,(G_QTAIL)
npf_copy:
    DEC HL
    LD A,(HL)
    DEC HL
    LD C,(HL)
    EX DE,HL
    LD (HL),C
    INC HL
    LD (HL),A
    INC HL
    EX DE,HL
    DJNZ npf_copy
    OR A
    RET
; np_par_at: HL = point HL's entry in NAVPAR.
np_par_at:
    ADD HL,HL
    LD DE,NAVPAR
    ADD HL,DE
    RET

; bot_follow: bot IY walks its path: toward its next point; there (within
; 24 across and 40 up or down), the one after. A jump link: it jumps as it
; nears the edge; a rocket jump: rockets in hand, it looks down, jumps and
; fires at its feet. CF = 1 when the path is walked (or there is none).
bot_follow:
    CALL fh_nav_enter
    CALL bot_follow_in
    JP fh_nav_leave
bot_follow_in:
    LD A,(IY+PL_PATHK)
    CP (IY+PL_PATHN)
    CCF
    RET C
    ; the next point and the link into it
    LD L,A
    LD H,0
    ADD HL,HL
    PUSH IY
    POP DE
    ADD HL,DE
    LD DE,PL_PATH
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD A,(HL)
    AND 0xE0
    RLCA
    RLCA
    RLCA
    LD (G_T+28),A         ; the link's kind
    LD A,(HL)
    AND 0x1F
    LD D,A
    EX DE,HL
    CALL nav_point
    ; there yet?
    LD L,(IX+0)
    LD H,(IX+1)
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    LD (G_T+18),HL        ; dx
    LD L,(IX+4)
    LD H,(IX+5)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    LD (G_T+20),HL        ; dz
    LD L,(IX+2)
    LD H,(IX+3)
    LD E,(IY+PL_Y)
    LD D,(IY+PL_Y+1)
    OR A
    SBC HL,DE
    LD (G_T+22),HL        ; dy
    CALL abs_hl
    LD DE,41
    OR A
    SBC HL,DE
    JR NC,bfo_go
    LD HL,(G_T+18)
    CALL abs_hl
    PUSH HL
    LD HL,(G_T+20)
    CALL abs_hl
    POP DE
    ADD HL,DE
    LD DE,24
    OR A
    SBC HL,DE
    JR NC,bfo_go
    ; there: the next point
    INC (IY+PL_PATHK)
    CALL brj_phase0
    LD (IY+PL_RJX+1),0x80
    JP bot_follow_in
bfo_go:
    ; a rocket jump: from its takeoff to the ledge
    LD A,(G_T+28)
    CP NAV_RJ
    JR Z,bfo_rj
    ; turn toward it; forward when it faces it within 10 steps (14 degrees:
    ; a bridge is narrow)
    LD DE,(G_T+18)
    LD HL,(G_T+20)
    CALL yaw_of
    CALL bot_turn_to
    ADD A,10
    CP 21
    LD B,0
    JR NC,bfo_keys
    LD B,1 << B_FWD
    ; a jump link: jump at once, facing it (from where the link starts, at a
    ; run: a gap is crossed before its edge is reached)
    LD A,(G_T+28)
    CP NAV_JUMP
    JR NZ,bfo_keys
    SET B_JUMP,B
bfo_keys:
    LD A,(IY+PL_IN+IN_B)
    OR B
    LD (IY+PL_IN+IN_B),A
    XOR A
    CALL bot_look_to
    OR A
    RET
bfo_rj:
    ; a rocket jump, rockets in hand, looking down all the while, standing on
    ; the takeoff. A ledge within 150: facing it; farther: backwards, facing
    ; away so the blast in front pushes it toward the ledge. It jumps and
    ; fires at its feet together, then steers to the ledge in the air
    ; (forward, or back). (A run-up spot short of the takeoff is kept for
    ; maps that want one: G_T+16, 0 here.)
    LD (IY+PL_IN+IN_W),5
    LD A,(IY+PL_RJX+1)
    CP 0x80
    JR NZ,bfr_a
    LD L,(IY+PL_X)        ; the takeoff: where it is as this link comes up
    LD H,(IY+PL_X+1)
    LD (IY+PL_RJX),L
    LD (IY+PL_RJX+1),H
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD (IY+PL_RJZ),L
    LD (IY+PL_RJZ+1),H
bfr_a:
    ; u: the way from the takeoff to the ledge, and how far
    LD L,(IX+0)
    LD H,(IX+1)
    LD E,(IY+PL_RJX)
    LD D,(IY+PL_RJX+1)
    OR A
    SBC HL,DE
    LD (G_T+18),HL
    LD L,(IX+4)
    LD H,(IX+5)
    LD E,(IY+PL_RJZ)
    LD D,(IY+PL_RJZ+1)
    OR A
    SBC HL,DE
    LD (G_T+20),HL
    LD DE,(G_T+18)
    CALL yaw_of
    LD (G_T+24),A
    LD DE,(G_T+18)
    LD BC,0
    LD HL,(G_T+20)
    CALL dist3
    LD (G_T+22),HL        ; d
    LD A,(G_T+24)
    CALL sin_a
    LD (G_T+26),DE        ; sin u
    LD A,(G_T+24)
    CALL cos_a
    LD (G_T+28),DE        ; cos u
    ; the run-up: forward (d - 80, 0-48); backward 0 (and the yaw turned round)
    LD HL,(G_T+22)
    LD DE,151
    OR A
    SBC HL,DE
    LD A,0
    JR C,bfr_fwd
    LD A,(G_T+24)
    ADD A,128
    LD (G_T+24),A         ; facing away
    LD A,1
    LD (G_T+30),A         ; backwards
    LD HL,0
    JR bfr_runup
bfr_fwd:
    LD (G_T+30),A
    LD HL,0               ; standing
bfr_runup:
    LD (G_T+16),HL        ; the run-up
    LD A,-32
    CALL bot_look_to
    LD A,(IY+PL_BRJ)
    AND 3
    CP 1
    JP Z,bfo_flying
    CP 2
    JP Z,bfr_run
    ; to the run-up spot: the takeoff less the run-up along u
    LD HL,(G_T+16)
    CALL neg_hl
    LD B,H
    LD C,L
    LD DE,(G_T+26)
    CALL mul_q14
    LD E,(IY+PL_RJX)
    LD D,(IY+PL_RJX+1)
    ADD HL,DE
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    LD (G_T+18),HL        ; to it: x
    LD HL,(G_T+16)
    CALL neg_hl
    LD B,H
    LD C,L
    LD DE,(G_T+28)
    CALL mul_q14
    LD E,(IY+PL_RJZ)
    LD D,(IY+PL_RJZ+1)
    ADD HL,DE
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    LD (G_T+20),HL        ; z
    CALL abs_hl
    PUSH HL
    LD HL,(G_T+18)
    CALL abs_hl
    POP DE
    ADD HL,DE
    LD DE,12
    OR A
    SBC HL,DE
    JR NC,bfr_walk
    SET 1,(IY+PL_BRJ)     ; there
    JR bfr_run
bfr_walk:
    LD DE,(G_T+18)
    LD HL,(G_T+20)
    CALL yaw_of
    CALL bot_turn_to
    ADD A,24
    CP 49
    JP NC,bfo_wait
    LD A,(IY+PL_IN+IN_B)
    OR 1 << B_FWD
    LD (IY+PL_IN+IN_B),A
    OR A
    RET
bfr_run:
    LD A,(G_T+24)
    CALL bot_turn_to
    LD HL,(G_T+16)
    LD A,H
    OR L
    JR Z,bfr_ready        ; standing: jump when ready
    LD A,(IY+PL_IN+IN_B)
    OR 1 << B_FWD
    LD (IY+PL_IN+IN_B),A
    ; how far past the takeoff along u: (P - A) . u
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD E,(IY+PL_RJX)
    LD D,(IY+PL_RJX+1)
    OR A
    SBC HL,DE
    EX DE,HL
    LD BC,(G_T+26)
    CALL mul_q14
    PUSH HL
    LD L,(IY+PL_Z)
    LD H,(IY+PL_Z+1)
    LD E,(IY+PL_RJZ)
    LD D,(IY+PL_RJZ+1)
    OR A
    SBC HL,DE
    EX DE,HL
    LD BC,(G_T+28)
    CALL mul_q14
    POP DE
    ADD HL,DE             ; s
    LD DE,-8
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JP M,bfo_wait         ; not there yet
    LD DE,40
    OR A
    SBC HL,DE
    JP P,bfr_again        ; past it: round again
bfr_ready:
    LD A,(IY+PL_PIT)
    CP -119
    JR NC,bfo_wait        ; not looking down yet
    CP -128
    JR C,bfo_wait
    LD A,(IY+PL_WPN)
    CP 4
    JR NZ,bfo_wait
    LD A,(IY+PL_GND)
    OR A
    JR Z,bfo_wait
    LD A,(IY+PL_COOL)
    OR A
    JR NZ,bfo_wait
    LD A,(IY+PL_IN+IN_B)
    OR 1 << B_JUMP | 1 << B_FIRE
    LD (IY+PL_IN+IN_B),A
    RES 1,(IY+PL_BRJ)
    SET 0,(IY+PL_BRJ)
bfo_wait:
    OR A
    RET
bfr_again:
    CALL brj_phase0
    OR A
    RET
bfo_flying:
    LD A,(G_T+24)
    CALL bot_turn_to
    CALL bfr_steer
    ; back on the ground short of it: round again
    LD A,(IY+PL_GND)
    OR A
    JR Z,bfo_wait
    LD A,(IY+PL_VY+1)
    OR A
    JR NZ,bfo_wait
    CALL brj_phase0
    SET 7,(IY+PL_BRJ)     ; landed short: no more rocket jumps this life
    OR A
    RET
; bfr_steer: toward the ledge: forward, or (backwards) back.
bfr_steer:
    LD A,(G_T+30)
    OR A
    LD A,1 << B_FWD
    JR Z,bfs_key
    LD A,1 << B_BACK
bfs_key:
    OR (IY+PL_IN+IN_B)
    LD (IY+PL_IN+IN_B),A
    RET

; brj_phase0: bot IY's rocket jump back to its first phase (the bit that
; says one failed this life kept).
brj_phase0:
    LD A,(IY+PL_BRJ)
    AND 0x80
    LD (IY+PL_BRJ),A
    RET
