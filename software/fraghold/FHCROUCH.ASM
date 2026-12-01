; ===========================================================================
; FHCROUCH.ASM -- FRAGHOLD's crouching under things: a crouched player's
; box is 36 high (its feet where they were, its top 12 under the standing
; eye), so it passes under what is 40 high; it stands up again only where
; the whole box fits.
; How:         the engine's collision is for the standing box (its brush
;              boxes widened by it when the level is compiled); here the
;              same brushes are tried for the crouched box: a brush's
;              widened box less the 20 it lost at the top, and for a brush
;              that is not axis-aligned its planes, each against how far the
;              crouched box reaches along it (the engine's e3d_plane_side
;              gives n . p - d). The moves mirror the engine's e3d_move2:
;              steps of 8, a step up of 18 tried where one is stopped.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

CROUCH_TOP  EQU 12            ; the crouched box's top under the standing eye
CROUCH_LOST EQU 20            ; and how much lower that is than the standing box's

; fh_blocked_c: CF = 1 when a crouched player's box at (E3D_P_QX, QY, QZ)
; (QY its standing eye) overlaps a brush near the eye's cell (E3D_CELL).
fh_blocked_c:
    LD IX,(E3D_WORLDP)
    LD L,(IX+30)
    LD H,(IX+31)
    LD A,(E3D_CELL)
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
    LD A,(HL)
    OR A
    RET Z                 ; none near: CF = 0
    LD B,A
    LD HL,(E3D_WORLDP)
    ADD HL,DE
fbc_brush:
    PUSH BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    PUSH DE               ; its number
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 x
    LD IX,(E3D_WORLDP)
    LD E,(IX+28)
    LD D,(IX+29)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    PUSH HL
    POP IX                ; its widened box
    CALL fbc_box
    POP HL                ; its number
    JR NC,fbc_skip
    ADD HL,HL
    ADD HL,HL
    LD IX,(E3D_WORLDP)
    LD E,(IX+22)
    LD D,(IX+23)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE             ; its table entry
    INC HL
    INC HL
    INC HL
    BIT 0,(HL)
    DEC HL
    DEC HL
    DEC HL
    JR NZ,fbc_hit         ; axis-aligned: its box is it
    CALL fbc_planes
    JR C,fbc_hit
fbc_skip:
    POP HL
    POP BC
    DJNZ fbc_brush
    OR A
    RET
fbc_hit:
    POP HL
    POP BC
    SCF
    RET

; fbc_box: CF = 1 when (QX, QY, QZ) is strictly inside the widened box at IX
; with its bottom raised CROUCH_LOST (the crouched box reaches that much less
; high).
fbc_box:
    LD HL,(E3D_P_QX)
    LD BC,0
    LD DE,0
    CALL fs_axis
    RET NC
    INC IX
    INC IX
    INC IX
    INC IX
    LD HL,(E3D_P_QY)
    LD BC,CROUCH_LOST
    LD DE,0
    CALL fs_axis
    RET NC
    INC IX
    INC IX
    INC IX
    INC IX
    LD HL,(E3D_P_QZ)
    LD BC,0
    LD DE,0
    JP fs_axis

; fbc_planes: CF = 1 when the crouched box at Q is inside every plane of the
; brush whose table entry is at HL: n . Q - d under 16 (|nx| + |nz|) plus 48
; ny (a plane facing up: the feet) or 12 ny (facing down: the top, 12 under
; the eye), all in the planes' Q14.
fbc_planes:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(HL)
    OR A
    RET Z                 ; (no planes: CF = 0)
    LD (fbc_n),A
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 8 bytes a plane
    LD IX,(E3D_WORLDP)
    LD E,(IX+24)
    LD D,(IX+25)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE
fbp_plane:
    LD (E3D_P_MPLN),HL
    CALL e3d_plane_side   ; MDOT = n . Q - (d << 14)
    LD HL,(E3D_P_MDOT)
    LD (fbc_dot),HL
    LD HL,(E3D_P_MDOT+2)
    LD (fbc_dot+2),HL
    ; the reach: 16 (|nx| + |nz|)
    LD IX,(E3D_P_MPLN)
    LD L,(IX+0)
    LD H,(IX+1)
    CALL abs_hl
    PUSH HL
    LD L,(IX+4)
    LD H,(IX+5)
    CALL abs_hl
    POP DE
    ADD HL,DE
    EX DE,HL
    LD BC,16
    CALL e3d_smul
    LD HL,(E3D_P_MMUL)
    LD (fbc_reach),HL
    LD HL,(E3D_P_MMUL+2)
    LD (fbc_reach+2),HL
    ; plus 48 ny or 12 ny
    LD IX,(E3D_P_MPLN)
    LD E,(IX+2)
    LD D,(IX+3)
    LD BC,48
    BIT 7,D
    JR Z,fbp_up
    LD BC,CROUCH_TOP
fbp_up:
    CALL e3d_smul
    LD HL,(E3D_P_MMUL)
    LD DE,(fbc_reach)
    ADD HL,DE
    LD (fbc_reach),HL
    LD HL,(E3D_P_MMUL+2)
    LD DE,(fbc_reach+2)
    ADC HL,DE
    LD (fbc_reach+2),HL
    ; outside this plane (dot >= reach): not inside the brush
    LD HL,(fbc_dot)
    LD DE,(fbc_reach)
    OR A
    SBC HL,DE
    LD HL,(fbc_dot+2)
    LD DE,(fbc_reach+2)
    SBC HL,DE             ; the high word of dot - reach
    BIT 7,H
    JR NZ,fbp_in
    OR A                  ; dot - reach >= 0: outside this plane, so the brush
    RET
fbp_in:
    LD HL,(E3D_P_MPLN)
    LD DE,8
    ADD HL,DE
    LD A,(fbc_n)
    DEC A
    LD (fbc_n),A
    JP NZ,fbp_plane
    SCF
    RET
fbc_n:      DB 0
fbc_dot:    DS 4,0
fbc_reach:  DS 4,0

; fh_move_c: the camera moved crouched by (E3D_P_DX, E3D_P_DZ): x then z, in
; steps of at most 8, a step stopped tried 18 higher (a stair) and lowered
; back onto it; the eye's cell follows.
fh_move_c:
    LD HL,(E3D_P_DX)
    XOR A
    CALL fmc_axis
    LD HL,(E3D_P_DZ)
    LD A,2
    CALL fmc_axis
    JP e3d_find_cell
fmc_axis:
    LD (E3D_P_MAXIS),A
fmc_more:
    LD A,H
    OR L
    RET Z
    LD DE,8
    BIT 7,H
    JR Z,fmc_pos
    LD DE,-8
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,fmc_last        ; -8 <= HL
    JR fmc_part
fmc_pos:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,fmc_last
fmc_part:
    OR A
    SBC HL,DE
    PUSH HL
    EX DE,HL
    CALL fmc_step
    POP HL
    JR C,fmc_more
    RET
fmc_last:
fmc_step:
    LD (E3D_P_MSTEP),HL
    CALL e3d_here
    CALL e3d_mv_add
    CALL fbc_try
    RET C
    ; a stair, standing on something
    LD A,(E3D_P_MGND)
    OR A
    RET Z
    CALL e3d_here
    LD HL,(E3D_P_QY)
    LD DE,E3D_STAIR
    ADD HL,DE
    LD (E3D_P_QY),HL
    CALL fh_blocked_c
    CCF
    RET NC
    CALL e3d_mv_add
    CALL fbc_try
    RET NC
    ; and down onto it, a unit at a time
    LD B,E3D_STAIR
fmc_down:
    PUSH BC
    CALL e3d_here
    LD HL,(E3D_P_QY)
    DEC HL
    LD (E3D_P_QY),HL
    CALL fh_blocked_c
    POP BC
    JR C,fmc_on
    LD HL,(E3D_P_QY)
    LD (E3D_CAMY),HL
    DJNZ fmc_down
fmc_on:
    SCF
    RET
; fbc_try: CF = 1 when the crouched box fits at Q; then the camera goes there.
fbc_try:
    CALL fh_blocked_c
    CCF
    RET NC
    LD HL,(E3D_P_QX)
    LD (E3D_CAMX),HL
    LD HL,(E3D_P_QY)
    LD (E3D_CAMY),HL
    LD HL,(E3D_P_QZ)
    LD (E3D_CAMZ),HL
    SCF
    RET

; fh_can_stand: CF = 1 when player IY's standing box fits where it is.
fh_can_stand:
    CALL pl_to_cam
    CALL e3d_here
    CALL e3d_blocked
    CCF
    RET
