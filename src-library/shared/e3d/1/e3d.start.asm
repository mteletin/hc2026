; ===========================================================================
; e3d.start.asm -- the HC2000 3D engine: finding the machine and starting
;
; What it is:  e3d_probe and e3d_init (see e3d.inc), which a program calls
;              once, as it starts.
; Builds:      part of E3D_CODE (e3d.inc), after the units' job images, with
;              e3d.units.asm: a program may reuse that room once the engine
;              runs (FRAGHOLD moves its level's main part over the job images
;              once they are sent), so the engine's start takes nothing it
;              keeps below 8000h.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; e3d_probe: CF = 1 when this is not the full workstation: BDOS 115 answers
; the invalid E = 3 with 0xFF there (the stock CP/M has no 115), and the
; identity record names the X2, the X5 and its side Z80s. Leaves the record
; at E3D_P_ID.
e3d_probe:
    IF E3D_THINGS
    CALL e3d_page_close
    ENDIF
    LD C,115
    LD E,3
    CALL 5
    CP 0xFF
    JR NZ,e3d_probe_no
    ; the identity record: byte n at ID_PORT_FIRST + n ID_PORT_STRIDE
    LD HL,E3D_P_ID
    LD BC,ID_PORT_FIRST
    LD E,16
e3d_probe_read:
    IN A,(C)
    LD (HL),A
    INC HL
    LD A,B
    ADD A,ID_PORT_STRIDE >> 8
    LD B,A
    DEC E
    JR NZ,e3d_probe_read
    LD HL,E3D_P_ID
    LD A,(HL)
    CP 'H'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP 'C'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP '2'
    JR NZ,e3d_probe_no
    INC HL
    LD A,(HL)
    CP 'K'
    JR NZ,e3d_probe_no
    ; the checksum: byte 15 = the low byte of the sum of 0-14
    LD HL,E3D_P_ID
    LD B,15
    XOR A
e3d_probe_sum:
    ADD A,(HL)
    INC HL
    DJNZ e3d_probe_sum
    CP (HL)
    JR NZ,e3d_probe_no
    ; X2 (bit 7), X5 (bit 10), side Z80s (bit 11)
    LD A,(E3D_P_ID+7)
    BIT CAP_X2,A
    JR Z,e3d_probe_no
    LD A,(E3D_P_ID+8)
    BIT CAP_X5-8,A
    JR Z,e3d_probe_no
    BIT CAP_SIDE_Z80-8,A
    JR Z,e3d_probe_no
    OR A
    RET
e3d_probe_no:
    SCF
    RET

; e3d_init: see e3d.inc.
e3d_init:
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    LD HL,E3D_CAMX
    LD DE,E3D_CAMX+1
    LD BC,E3D_P_EPOCHS+192-E3D_CAMX-1
    LD (HL),0
    LDIR                  ; the engine's variables, its controller buffers and epochs zero
    POP HL
    POP DE
    POP BC
    POP AF
    LD (E3D_OPTS),A
    LD (E3D_WORLDP),HL
    LD (E3D_WORLDLEN),DE
    LD A,C
    LD (E3D_UCLOCK),A
    LD A,B
    CP 4
    JR Z,e3d_init_units
    CP 8
    JR Z,e3d_init_units
    LD A,16
e3d_init_units:
    LD (E3D_UNITS),A
    LD (E3D_P_WANTU),A
    CALL e3d_probe
    LD A,E3D_ERR_MACHINE
    RET C
    CALL e3d_check_world  ; CF: A the reason
    RET C
    ; The mouse first: what it did before the game is dropped (E3D_MSENS 0).
    ; Here, before C collects what the machine has below: e3d_mouse's port
    ; (519Dh) left C = 9Dh after it, which lost bit 1 (frame-shown) and set
    ; bit 7, so every game ran the X2's slow path.
    CALL e3d_mouse
    XOR A
    LD (E3D_MWHEEL),A
    LD A,4
    LD (E3D_MSENS),A
    ; what the machine has: bit 16 frame-shown, bit 17 MAIL SEND SET, bit 18
    ; the units' math port
    LD A,(E3D_P_ID+9)
    LD C,0
    BIT CAP_X2_SHOWN-16,A
    JR Z,e3d_init_noshown
    SET 1,C
e3d_init_noshown:
    BIT CAP_MAIL_SET-16,A
    JR Z,e3d_init_noset
    SET 0,C
e3d_init_noset:
    BIT CAP_UNIT_MATH-16,A
    JR Z,e3d_init_nomath
    SET 2,C
e3d_init_nomath:
    ; bit 21: the X2's span engine, for a level (e3d_load)
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_X2_SPANS-16)
    JR Z,e3d_init_nospans
    LD A,(E3D_OPTS)
    AND E3D_OPT_NOSPANS
    JR NZ,e3d_init_nospans
    LD A,8
    LD (E3D_P_SPANOK),A
e3d_init_nospans:
    ; bit 22: STORE GATHER, for a level's shared geometry (e3d_load)
    XOR A
    LD (E3D_P_SHAREOK),A
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_UNIT_GATHER-16)
    JR Z,e3d_init_noshare
    LD A,(E3D_OPTS)
    AND E3D_OPT_NOSHARE
    JR NZ,e3d_init_noshare
    LD A,16
    LD (E3D_P_SHAREOK),A
e3d_init_noshare:
    ; bit 23: the units' cycle counters, for even bands (e3d_load)
    LD A,(E3D_P_ID+9)
    AND 1 << (CAP_UNIT_CYCLES-16)
    JR Z,e3d_init_nocycles
    LD A,64               ; (Z: A is 0)
e3d_init_nocycles:
    LD (E3D_P_CYCLEOK),A
    LD A,(E3D_OPTS)
    BIT 1,A
    JR Z,e3d_init_shown_ok
    RES 1,C
e3d_init_shown_ok:
    BIT 2,A
    JR Z,e3d_init_set_ok
    RES 0,C
e3d_init_set_ok:
    BIT 4,A
    JR Z,e3d_init_math_ok
    RES 2,C               ; E3D_OPT_NOMATH: the units' software arithmetic
e3d_init_math_ok:
    LD A,C
    LD (E3D_HW),A
    CALL e3d_band_geometry
    LD (E3D_P_SP),SP
    CALL e3d_units_free   ; CF: a side process holds a unit (A = E3D_ERR_BUSY), nothing taken
    RET C
    CALL e3d_out_take     ; the card: MODE 0, the console's state kept
    JR NC,e3d_init_card
    LD A,E3D_ERR_MACHINE
    SCF
    RET
e3d_init_card:
    ; The interrupts are the engine's while it runs: its own IM 2 table, any
    ; vector byte lands on JP e3d_int; the BIOS's I comes back on the way out.
    DI
    LD A,I
    LD (E3D_P_OLDI),A
    LD HL,E3D_P_IMTABLE
    LD DE,E3D_P_IMTABLE+1
    LD BC,256
    LD (HL),E3D_P_IMJUMP & 0xFF
    LDIR
    LD A,0xC3
    LD (E3D_P_IMJUMP),A
    LD HL,e3d_int
    LD (E3D_P_IMJUMP+1),HL
    LD A,E3D_P_IMTABLE >> 8
    LD I,A
    IM 2
    LD A,1
    LD (E3D_P_TOOK),A
    LD (E3D_STATE),A
    EI
    CALL e3d_load
    LD A,6
    LD BC,0x79FD
    OUT (C),A             ; the row's sources reach the INT line
    OR A
    RET
