; ===========================================================================
; FHMATH.ASM -- FRAGHOLD's arithmetic: signs, products, quotients, angles,
; distances and the match's random numbers (all integers, so every machine
; computes the same).
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

; neg_hl: HL = -HL. Clobbers A.
neg_hl:
    XOR A
    SUB L
    LD L,A
    SBC A,A
    SUB H
    LD H,A
    RET

; neg_de: DE = -DE. Clobbers A.
neg_de:
    XOR A
    SUB E
    LD E,A
    SBC A,A
    SUB D
    LD D,A
    RET

; abs_hl: HL = |HL|. Clobbers A.
abs_hl:
    BIT 7,H
    RET Z
    JR neg_hl

; sext_a: HL = A sign-extended.
sext_a:
    LD L,A
    RLA
    SBC A,A
    LD H,A
    RET

; mul_q14: HL = (DE x BC) >> 14, signed. Clobbers everything but IX, IY.
mul_q14:
    CALL e3d_smul
    JP e3d_th_q14

; mul_q8: HL = (DE x BC) >> 8, signed.
mul_q8:
    CALL e3d_smul
    LD HL,(E3D_P_MMUL+1)
    RET

; sin_a: DE = sin A (Q14; A in 256ths of a turn). cos_a: cos A. Clobber HL.
cos_a:
    ADD A,64
sin_a:
    JP e3d_th_sine

; divu: HL = HL / DE, unsigned (DE 1..32767; 0 gives 0xFFFF). Clobbers A, BC.
divu:
    LD A,D
    OR E
    JR NZ,dv_go
    LD HL,0xFFFF
    RET
dv_go:
    LD B,H
    LD C,L
    LD HL,0
    LD A,16
dv_bit:
    SLA C
    RL B
    ADC HL,HL
    SBC HL,DE
    JR NC,dv_fits
    ADD HL,DE
    JR dv_next
dv_fits:
    INC C
dv_next:
    DEC A
    JR NZ,dv_bit
    LD H,B
    LD L,C
    RET

; divs: HL = HL / DE, signed, toward zero (|DE| 1..32767). Clobbers A, BC, DE.
divs:
    LD A,H
    XOR D
    PUSH AF
    CALL abs_hl
    EX DE,HL
    CALL abs_hl
    EX DE,HL
    CALL divu
    POP AF
    RLA
    RET NC
    JR neg_hl

; rand: A = a random byte, HL its 16-bit state (xorshift: the match's seed
; makes the same numbers everywhere). Clobbers nothing else.
rand:
    LD HL,(G_RAND)
    LD A,H
    RRA
    LD A,L
    RRA
    XOR H
    LD H,A
    LD A,L
    RRA
    LD A,H
    RRA
    XOR L
    LD L,A
    XOR H
    LD H,A
    LD (G_RAND),HL
    RET

; rand_spread: A = a random number in -B..B (B 0..63). Clobbers HL, C.
rand_spread:
    LD A,B
    ADD A,A
    INC A
    LD C,A                ; 2 B + 1 values
    CALL rand
    AND 0x7F
rs_mod:
    CP C
    JR C,rs_in
    SUB C
    JR rs_mod
rs_in:
    SUB B
    RET

; dist3: HL = about the length of (DE, BC, HL) (each |v| < 16384): the
; largest of the three plus 11/32 of the middle one plus 1/4 of the
; smallest (within 8 per cent). Clobbers everything but IX, IY.
dist3:
    CALL abs_hl
    PUSH HL
    EX DE,HL
    CALL abs_hl
    EX DE,HL
    LD H,B
    LD L,C
    CALL abs_hl
    LD B,H
    LD C,L
    POP HL                ; HL, DE, BC: three sizes; sort them, largest in HL
    CALL d3_order
    PUSH HL
    LD H,B
    LD L,C
    EX DE,HL
    CALL d3_order         ; HL the middle, DE the smallest
    SRL D
    RR E
    SRL D
    RR E                  ; c / 4
    PUSH DE
    SRL H
    RR L
    SRL H
    RR L                  ; b / 4
    LD D,H
    LD E,L
    SRL D
    RR E
    SRL D
    RR E                  ; b / 16
    ADD HL,DE
    SRL D
    RR E                  ; b / 32
    ADD HL,DE             ; 11 b / 32
    POP DE
    ADD HL,DE
    POP DE
    ADD HL,DE
    RET
; d3_order: HL = the larger of HL and DE, DE the smaller; with BC too: HL the
; largest, DE and BC the others.
d3_order:
    OR A
    SBC HL,DE
    ADD HL,DE
    JR NC,d3_o1
    EX DE,HL
d3_o1:
    OR A
    SBC HL,BC
    ADD HL,BC
    RET NC
    PUSH HL
    LD H,B
    LD L,C
    POP BC
    RET

; yaw_of: A = the yaw (256 a turn, 0 along +z, 64 along +x) of the
; direction (DE = x, HL = z). Clobbers everything but IX, IY.
yaw_of:
    LD A,D
    AND 0x80
    LD B,A                ; x's sign
    LD A,H
    AND 0x80
    RRCA
    OR B
    PUSH AF               ; bit 7 x < 0, bit 6 z < 0
    CALL abs_hl
    EX DE,HL
    CALL abs_hl           ; HL = |x|, DE = |z|
yo_small:
    LD A,H
    OR D
    JR Z,yo_bytes
    SRL H
    RR L
    SRL D
    RR E
    JR yo_small
yo_bytes:
    ; both under 256
    LD A,L
    OR E
    JR NZ,yo_some
    POP AF
    XOR A
    RET
yo_some:
    LD A,L
    CP E
    JR NC,yo_xbig
    ; |x| < |z|: the angle from the z axis, atan(|x| / |z|)
    LD H,L
    LD L,0
    CALL divu             ; r = 256 |x| / |z|
    CALL yo_atan
    JR yo_quadrant
yo_xbig:
    ; |x| >= |z|: 64 less atan(|z| / |x|)
    PUSH HL
    LD H,E
    LD L,0
    POP DE
    LD D,0
    CALL divu
    CALL yo_atan
    LD B,A
    LD A,64
    SUB B
yo_quadrant:
    LD B,A
    POP AF
    BIT 6,A
    JR Z,yo_zpos
    ; z < 0: 128 - a
    LD C,A
    LD A,128
    SUB B
    LD B,A
    LD A,C
yo_zpos:
    BIT 7,A
    LD A,B
    RET Z
    NEG                   ; x < 0: -a
    RET
; yo_atan: A = atan(HL / 256) in 256ths of a turn, HL 0..256: 32 r + 11 r
; (256 - r) / 256, over 256.
yo_atan:
    PUSH HL
    EX DE,HL
    LD HL,256
    OR A
    SBC HL,DE
    LD B,H
    LD C,L                ; 256 - r
    CALL mul_q8           ; r (256 - r) / 256
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    ADD HL,DE             ; x 11
    POP DE
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 32 r
    ADD HL,DE
    LD A,H                ; / 256
    BIT 7,L
    RET Z
    INC A                 ; rounded
    RET

; pitch_of: A = the pitch (256ths of a turn, up positive) of a rise HL over a
; run DE (DE >= 0): the yaw of (HL, DE) as if HL were x.
pitch_of:
    PUSH HL
    EX DE,HL
    POP DE
    JP yaw_of
