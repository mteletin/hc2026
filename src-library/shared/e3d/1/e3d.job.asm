; ===========================================================================
; e3d.job.asm -- the 3D engine's side job: one band of the frame, version 1
;
; What it is:  the half of the engine that runs on each compute unit (side
;              Z80) of the X5 expansion. A request carries the eye (x, y, z,
;              yaw, pitch), the cell it stands in and the unit's band of the
;              320x240 frame; the job draws that band into its own memory at
;              0x4000 (the page the main lends to the X2) and parks until the
;              next request. The world (W3D, e3d.inc) sits at 0x9000.
;              Drawing: the eye's cell in the whole band; through each portal
;              of a cell, the cell behind it, inside the window the portal's
;              spans leave (one interval a row, per level); a portal the eye
;              stands in draws its cell with the whole window first. A face
;              turned away (its plane's inside away from the eye) is left
;              out, so the convex cells tile the screen without a depth
;              buffer. Each face is clipped by the near plane and a guard
;              band four times the view (the spans keep the rest to the
;              screen); a crossing on an edge is worked from that edge's two
;              corners, lower number first, so faces that share an edge get
;              the same point and meet without gap.
; Builds:      nothing on its own: E3D_CODE (e3d.inc) assembles it in place
;              with PHASE 0, so its image is the bytes from e3d_job_image to
;              e3d_job_end; its labels start e3j_ / E3J_.
; Runs on:     a compute unit (side Z80) of the X5 expansion; the main loads
;              the image at 0x0000 and the world at E3J_WORLD.
; Interface:   the request frame (73 bytes, side job ABI v1): [9] = 0xE3,
;              [10..15] the eye x, y, z (s16), [16] the band's number (MAIL
;              SEND SET writes each unit's ordinal there), [17] the rows of a
;              band (15, 30 or 60), [18] flags (bit 0: clear the band to
;              colour 0 first; bit 1 textures; bit 2 the unit's math port
;              does the arithmetic), [19] yaw (256 a turn, 0 looks along +z, 64
;              along +x), [20] pitch (signed, up positive), [21] the eye's
;              cell. No reply; a wrong job id halts the unit.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine; the band renderer
;              of the study's job-room.asm.
; ===========================================================================

E3J_ID     EQU 0xE3
E3J_BAND   EQU 0x4000     ; the band: row r at E3J_BAND + 320 r
E3J_WORLD  EQU 0x9000     ; the world image (W3D v1)
E3J_ZN     EQU 16         ; the near plane
E3J_FOCAL  EQU 160        ; 90 degrees across 320 pixels (e3j_scale_div multiplies by it with shifts)
E3J_NEAR   EQU 32         ; a portal this close, with the eye in its opening, draws its cell whole
E3J_TSTEP  EQU 32         ; a textured span's exact texture place every this many pixels (e3j_sra5 divides by it)
E3J_DEPTH  EQU 8          ; portal levels

; Work variables (the stack is below 0xC000).
E3J_V      EQU 0xC000
E3J_CAMX   EQU E3J_V+0    ; the eye: x, y, z (s16), in this order
E3J_CAMY   EQU E3J_V+2
E3J_CAMZ   EQU E3J_V+4
E3J_YAW    EQU E3J_V+6
E3J_PITCH  EQU E3J_V+7
E3J_CELL0  EQU E3J_V+8
E3J_FLAGS  EQU E3J_V+9
E3J_R0     EQU E3J_V+10   ; u16 the band's first row
E3J_REND   EQU E3J_V+12   ; u16 the first row after it
E3J_ROWS   EQU E3J_V+14
E3J_SINY   EQU E3J_V+16
E3J_COSY   EQU E3J_V+18
E3J_SINP   EQU E3J_V+20
E3J_COSP   EQU E3J_V+22
E3J_QHI    EQU E3J_V+24
E3J_T1     EQU E3J_V+26
E3J_T2     EQU E3J_V+28
E3J_T3     EQU E3J_V+30
E3J_T4     EQU E3J_V+32
E3J_TX     EQU E3J_V+34
E3J_TY     EQU E3J_V+36
E3J_TZ     EQU E3J_V+38
E3J_VCUR   EQU E3J_V+40
E3J_COLOUR EQU E3J_V+41
E3J_NPTS   EQU E3J_V+42
E3J_NEDGE  EQU E3J_V+43
E3J_PZ     EQU E3J_V+44
E3J_PY     EQU E3J_V+46
E3J_MDB    EQU E3J_V+48
E3J_MDS    EQU E3J_V+50
E3J_EX0    EQU E3J_V+52
E3J_EY0    EQU E3J_V+54
E3J_EX1    EQU E3J_V+56
E3J_EY1    EQU E3J_V+58
E3J_EDX    EQU E3J_V+60
E3J_EDY    EQU E3J_V+62
E3J_SGN    EQU E3J_V+64
E3J_SLO    EQU E3J_V+66
E3J_SHI    EQU E3J_V+68
E3J_KROW   EQU E3J_V+70
E3J_YROW   EQU E3J_V+72
E3J_NACT   EQU E3J_V+74
E3J_XA     EQU E3J_V+76
E3J_XB     EQU E3J_V+78
E3J_EDGEP  EQU E3J_V+80
E3J_YMIN   EQU E3J_V+82   ; u16 the drawn rows: YMIN .. YMAX - 1
E3J_YMAX   EQU E3J_V+84
E3J_MODE   EQU E3J_V+86   ; 0 fill the spans, 1 make the next window of them
E3J_WANY   EQU E3J_V+87   ; 1 when the next window has a row
E3J_WCUR   EQU E3J_V+88   ; u16 this level's window
E3J_WNEXT  EQU E3J_V+90   ; u16 the next level's
E3J_CID    EQU E3J_V+92   ; the cell being drawn
E3J_LEVEL  EQU E3J_V+93
E3J_FROM   EQU E3J_V+94   ; the cell it was entered from (0xFF the eye's)
E3J_PASS   EQU E3J_V+95
E3J_CELLP  EQU E3J_V+96   ; u16 its record
E3J_POLYP  EQU E3J_V+98   ; u16 the face being looked at
E3J_PCOUNT EQU E3J_V+100
E3J_NIN    EQU E3J_V+101
E3J_NOUT   EQU E3J_V+102
E3J_PLANE  EQU E3J_V+103
E3J_SRC    EQU E3J_V+104  ; u16 clip buffers
E3J_DST    EQU E3J_V+106
E3J_UP     EQU E3J_V+108  ; u16 the points of the edge being clipped
E3J_VP     EQU E3J_V+110
E3J_FU     EQU E3J_V+112
E3J_FA     EQU E3J_V+114
E3J_DEN    EQU E3J_V+116
E3J_PA     EQU E3J_V+118  ; u16
E3J_PB     EQU E3J_V+120  ; u16
E3J_KEYA   EQU E3J_V+122
E3J_KEYB   EQU E3J_V+123
E3J_OAND   EQU E3J_V+124
E3J_OOR    EQU E3J_V+125
E3J_VOFF   EQU E3J_V+126  ; u16 the world's vertex table (absolute)
E3J_COFF   EQU E3J_V+128  ; u16 its cell table (absolute)
E3J_CNT    EQU E3J_V+130
E3J_TCOL   EQU E3J_V+132  ; a textured face: its texture's column (32 x its number)
E3J_TAXIS  EQU E3J_V+133  ; its plane's axis
E3J_TPLANE EQU E3J_V+134  ; s16 its plane
E3J_TNUM   EQU E3J_V+136  ; s16 the plane less the eye, on that axis
E3J_TLEFT  EQU E3J_V+138  ; s16 the span's left
E3J_TLEN   EQU E3J_V+140  ; u16 its pixels still to draw
E3J_TDEST  EQU E3J_V+142  ; u16 where the next pixel goes
E3J_TROW   EQU E3J_V+144  ; u16 the row's E3J_DROW entry
E3J_U0     EQU E3J_V+146  ; the texture place at the segment's start: u, v x 32
E3J_V0     EQU E3J_V+148
E3J_U1     EQU E3J_V+150  ; at its end
E3J_V1     EQU E3J_V+152
E3J_R14X   EQU E3J_V+154  ; the camera's right, up and forward in the world (Q14)
E3J_R14Z   EQU E3J_V+156
E3J_U14X   EQU E3J_V+158
E3J_U14Y   EQU E3J_V+160
E3J_U14Z   EQU E3J_V+162
E3J_F14X   EQU E3J_V+164
E3J_F14Y   EQU E3J_V+166
E3J_F14Z   EQU E3J_V+168
E3J_ACC    EQU E3J_V+170  ; 32-bit
E3J_TX16   EQU E3J_V+174  ; u16 the x of the next sample
E3J_MATHON EQU E3J_V+176  ; not 0: the unit's math port does the multiplies and divisions (request flags bit 2)
E3J_MWIN   EQU 0xFFF8     ; the math port's result window: R >> 14, status, R low word, R high word
E3J_TDX    EQU 0xC2D0     ; s16 the view ray at a sample: x, y, z (Q6)
E3J_TDY    EQU 0xC2D2
E3J_TDZ    EQU 0xC2D4
E3J_TAXP   EQU 0xC2D6     ; u16 the face's axes: where the ray's part on its plane's axis is,
E3J_TPU    EQU 0xC2D8     ;   on the texture's u axis,
E3J_TPV    EQU 0xC2DA     ;   on its v axis,
E3J_TCAMUP EQU 0xC2DC     ;   the eye's coordinate on u and on v (addresses),
E3J_TCAMVP EQU 0xC2DE
E3J_TNEG   EQU 0xC2E0     ;   1 when v runs down (a wall)
E3J_TCAMU  EQU 0xC2E2     ; s16 the eye on u, on v
E3J_TCAMV  EQU 0xC2E4
E3J_TS     EQU 0xC2E6     ; s16 the hit's distance along the ray, Q14
E3J_TDU    EQU 0xC2E8     ; s16 the texture place's steps a pixel: u, v
E3J_TDV    EQU 0xC2EA
E3J_RX     EQU 0xC0C0     ; the request (73 bytes)
E3J_PTX    EQU 0xC110     ; the clipped face on the screen: up to 24 points
E3J_PTY    EQU 0xC140
E3J_EDGES  EQU 0xC180     ; up to 24 edges x 12 bytes: ys, ye, x (16.16), slope (16.16)
E3J_TPA    EQU 0xC2A0     ; two scratch points (16 bytes each)
E3J_TPB    EQU 0xC2B0
E3J_TPC    EQU 0xC2C0
E3J_CLA    EQU 0xC300     ; clip buffers: 24 points x 16 bytes:
E3J_CLB    EQU 0xC480     ;   x, y, z (s16), -, key a, key b, flags
E3J_VXS    EQU 0xC600     ; per vertex (256): camera-space x, y, z, screen x, y (s16)
E3J_VYS    EQU 0xC800
E3J_VZS    EQU 0xCA00
E3J_SXS    EQU 0xCC00
E3J_SYS    EQU 0xCE00
E3J_STAMP  EQU 0xD000     ; 1 once a vertex is transformed this frame
E3J_OUTC   EQU 0xD100     ; its outcode: bit n outside plane n
E3J_WIN    EQU 0xD800     ; the windows: level n at E3J_WIN + 256 n, a row (left, right) each 4 bytes
E3J_TEX    EQU 0x2000     ; the textures: their row r at E3J_TEX + 256 r, texture t from column 32 t
E3J_RTX    EQU 0xE000     ; per x (0..351): the view ray's change from x = 160 to x, x and z (Q6)
E3J_RTZ    EQU 0xE300
E3J_DROW   EQU 0xE600     ; per band row: the view ray at x = 160, x, y and z (Q6)

; A point in the clip buffers.
E3J_PT_X   EQU 0
E3J_PT_Y   EQU 2
E3J_PT_Z   EQU 4
E3J_PT_KA  EQU 10         ; the corner it is (KA = KB), or the edge KA-KB (KA < KB) it lies on; 0xFF none
E3J_PT_KB  EQU 11
E3J_PT_FL  EQU 12         ; on plane: bit 1 left, 2 right, 3 top, 4 bottom (bit 0 near)

e3d_job_image:
    PHASE 0x0000
; The skeleton (side job ABI v1): read the frame, run, park until the next.
e3j_entry:
    LD SP,0xBFFF
e3j_receive:
    LD BC,0x74FD
    IN A,(C)
    AND 1
    JP Z,e3j_bad
    LD A,4                ; RX_REWIND
    OUT (C),A
    LD HL,E3J_RX
    LD E,73
    LD BC,0x75FD
e3j_read:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,e3j_read
    LD BC,0x74FD
    LD A,5                ; RX_CLEAR
    OUT (C),A
    CALL e3j_run
    LD BC,0x74FD
    LD A,6                ; WAIT: park until the next frame
    OUT (C),A
    JP e3j_receive
e3j_bad:
    HALT
    JP e3j_bad

e3j_run:
    LD A,(E3J_RX+9)
    CP E3J_ID
    JP NZ,e3j_bad
    LD HL,E3J_RX+10
    LD DE,E3J_CAMX
    LD BC,6
    LDIR
    LD A,(E3J_RX+17)
    LD (E3J_ROWS),A
    LD E,A
    LD D,0
    LD A,(E3J_RX+16)
    LD B,A
    LD HL,0
    INC B
e3j_first:
    DEC B
    JR Z,e3j_first_done
    ADD HL,DE
    JR e3j_first
e3j_first_done:
    LD (E3J_R0),HL
    ADD HL,DE
    LD (E3J_REND),HL
    LD A,(E3J_RX+18)
    LD (E3J_FLAGS),A
    AND 4
    LD (E3J_MATHON),A
    LD A,(E3J_RX+19)
    LD (E3J_YAW),A
    LD A,(E3J_RX+20)
    LD (E3J_PITCH),A
    LD A,(E3J_RX+21)
    LD (E3J_CELL0),A
    ; the world's tables
    LD HL,(E3J_WORLD+6)
    LD DE,E3J_WORLD
    ADD HL,DE
    LD (E3J_VOFF),HL
    LD HL,(E3J_WORLD+8)
    ADD HL,DE
    LD (E3J_COFF),HL
    LD A,(E3J_FLAGS)
    AND 1
    CALL NZ,e3j_clear_band
    CALL e3j_trig
    LD A,(E3J_FLAGS)
    AND 2
    CALL NZ,e3j_tex_frame
    ; no vertex transformed yet
    LD HL,E3J_STAMP
    LD DE,E3J_STAMP+1
    LD BC,255
    LD (HL),0
    LDIR
    ; the first level's window: every row whole
    LD HL,E3J_WIN
    LD A,(E3J_ROWS)
    LD B,A
e3j_win0:
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD (HL),320 & 0xFF
    INC HL
    LD (HL),320 >> 8
    INC HL
    DJNZ e3j_win0
    LD A,(E3J_CELL0)
    LD B,0xFF
    LD C,0
    JP e3j_cell

; e3j_clear_band: the band's rows to colour 0.
e3j_clear_band:
    LD A,(E3J_ROWS)
    CALL e3j_row_offset
    LD B,H
    LD C,L
    LD HL,E3J_BAND
    XOR A
    JP e3j_fill

; --- Cells and portals ---

; e3j_cell: draw cell A at level C (its window at E3J_WIN + 256 C), entered
; from cell B (0xFF: the eye's own).
e3j_cell:
    LD (E3J_CID),A
    LD A,B
    LD (E3J_FROM),A
    LD A,C
    LD (E3J_LEVEL),A
    CALL e3j_ctx
    CALL e3j_cell_verts
    LD A,1
    CALL e3j_portals      ; the portals the eye stands in: their cells in this whole window
    LD A,2
    CALL e3j_portals      ; the others: their cells in what their spans leave of it
    JP e3j_solids

; e3j_ctx: CELLP and WCUR from CID and LEVEL.
e3j_ctx:
    LD A,(E3J_CID)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(E3J_COFF)
    ADD HL,DE
    LD (E3J_CELLP),HL
    LD A,(E3J_LEVEL)
    ADD A,E3J_WIN >> 8
    LD H,A
    LD L,0
    LD (E3J_WCUR),HL
    INC H
    LD (E3J_WNEXT),HL
    RET

; e3j_first_poly: POLYP and PCOUNT for the cell at CELLP.
e3j_first_poly:
    LD HL,(E3J_CELLP)
    LD DE,12
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(HL)
    LD (E3J_PCOUNT),A
    LD HL,E3J_WORLD
    ADD HL,DE
    LD (E3J_POLYP),HL
    RET

; e3j_next_poly: POLYP past this face (5 + corners, + 12 for a portal);
; PCOUNT one less, Z when none is left.
e3j_next_poly:
    LD HL,(E3J_POLYP)
    LD A,(HL)
    PUSH AF
    LD DE,4
    ADD HL,DE
    LD E,(HL)
    INC HL
    ADD HL,DE
    POP AF
    BIT 7,A
    JR Z,e3j_np_solid
    LD DE,12
    ADD HL,DE
e3j_np_solid:
    LD (E3J_POLYP),HL
    LD HL,E3J_PCOUNT
    DEC (HL)
    RET

; e3j_cell_verts: every corner of the cell's faces transformed.
e3j_cell_verts:
    CALL e3j_first_poly
    LD A,(E3J_PCOUNT)
    OR A
    RET Z
e3j_cv_poly:
    LD HL,(E3J_POLYP)
    LD DE,4
    ADD HL,DE
    LD B,(HL)
    INC HL
e3j_cv_corner:
    LD A,(HL)
    PUSH HL
    PUSH BC
    CALL e3j_vertex
    POP BC
    POP HL
    INC HL
    DJNZ e3j_cv_corner
    CALL e3j_next_poly
    JR NZ,e3j_cv_poly
    RET

; e3j_side: HL = how far the eye is on the inside of the face at POLYP's
; plane (negative: behind it).
e3j_side:
    LD HL,(E3J_POLYP)
    LD A,(HL)
    LD C,A                ; flags
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)             ; the plane's coordinate
    LD A,C
    AND 3
    ADD A,A
    LD HL,E3J_CAMX
    ADD A,L
    LD L,A
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A                ; the eye's coordinate on that axis
    OR A
    SBC HL,DE
    BIT 2,C
    RET NZ                ; the inside toward +axis: eye - plane
    JP e3j_neg_hl

; e3j_portals: pass A (1: the portals the eye stands in, 2: the others) over
; the cell's portals, each one's cell drawn a level down.
e3j_portals:
    LD (E3J_PASS),A
    LD A,(E3J_LEVEL)
    INC A
    CP E3J_DEPTH
    RET NC
    CALL e3j_first_poly
    LD A,(E3J_PCOUNT)
    OR A
    RET Z
e3j_po_poly:
    LD HL,(E3J_POLYP)
    BIT 7,(HL)
    JP Z,e3j_po_next
    INC HL
    LD A,(E3J_FROM)
    CP (HL)
    JP Z,e3j_po_next      ; not straight back
    CALL e3j_side
    BIT 7,H
    JP NZ,e3j_po_next     ; the eye is behind it
    CALL e3j_in_portal         ; CF = the eye stands in it
    LD A,(E3J_PASS)
    JR C,e3j_po_near
    CP 2
    JP NZ,e3j_po_next
    ; its spans in this window make the next one
    LD HL,(E3J_WNEXT)
    LD A,(E3J_ROWS)
    ADD A,A
    ADD A,A
    LD C,A
    LD B,0
    PUSH HL
    POP DE
    INC DE
    DEC BC
    LD (HL),0
    LDIR
    XOR A
    LD (E3J_WANY),A
    INC A
    LD (E3J_MODE),A
    CALL e3j_draw_poly
    LD A,(E3J_WANY)
    OR A
    JP Z,e3j_po_next
    JR e3j_po_enter
e3j_po_near:
    CP 1
    JP NZ,e3j_po_next
    ; the whole window
    LD HL,(E3J_WCUR)
    LD DE,(E3J_WNEXT)
    LD A,(E3J_ROWS)
    ADD A,A
    ADD A,A
    LD C,A
    LD B,0
    LDIR
e3j_po_enter:
    ; draw its cell a level down; this cell's place comes back after
    LD HL,(E3J_POLYP)
    PUSH HL
    LD A,(E3J_PCOUNT)
    LD H,A
    LD A,(E3J_PASS)
    LD L,A
    PUSH HL
    LD A,(E3J_CID)
    LD H,A
    LD A,(E3J_LEVEL)
    LD L,A
    PUSH HL
    LD A,(E3J_FROM)
    LD H,A
    PUSH HL
    LD HL,(E3J_POLYP)
    INC HL
    LD A,(HL)             ; the cell behind it
    LD HL,E3J_CID
    LD B,(HL)
    LD HL,E3J_LEVEL
    LD C,(HL)
    INC C
    CALL e3j_cell
    POP HL
    LD A,H
    LD (E3J_FROM),A
    POP HL
    LD A,H
    LD (E3J_CID),A
    LD A,L
    LD (E3J_LEVEL),A
    POP HL
    LD A,H
    LD (E3J_PCOUNT),A
    LD A,L
    LD (E3J_PASS),A
    POP HL
    LD (E3J_POLYP),HL
    CALL e3j_ctx
e3j_po_next:
    CALL e3j_next_poly
    JP NZ,e3j_po_poly
    RET

; e3j_in_portal: CF when the portal at POLYP is closer than E3J_NEAR (HL its
; distance, from e3j_side) and the eye is inside its opening on the other two
; axes.
e3j_in_portal:
    LD DE,E3J_NEAR
    OR A
    SBC HL,DE
    RET NC                ; far: CF = 0
    ; the opening's box after the corners: x0, x1, y0, y1, z0, z1
    LD HL,(E3J_POLYP)
    LD A,(HL)
    AND 3
    LD C,A                ; the plane's axis
    LD DE,4
    ADD HL,DE
    LD E,(HL)
    INC HL
    ADD HL,DE             ; HL = the box
    LD IX,E3J_CAMX
    LD B,0
e3j_ne_axis:
    LD A,B
    CP C
    JR Z,e3j_ne_skip
    ; min <= eye <= max
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD L,(IX+0)
    LD H,(IX+1)
    PUSH HL
    CALL e3j_cmp_s16      ; CF = eye < min
    POP DE                ; DE = eye
    POP HL
    JR C,e3j_ne_out
    PUSH HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A                ; HL = max
    CALL e3j_cmp_s16      ; CF = max < eye
    POP HL
    JR C,e3j_ne_out
    INC HL
    INC HL
    JR e3j_ne_next
e3j_ne_skip:
    LD DE,4
    ADD HL,DE
e3j_ne_next:
    INC IX
    INC IX
    INC B
    LD A,B
    CP 3
    JR NZ,e3j_ne_axis
    SCF
    RET
e3j_ne_out:
    OR A
    RET

; e3j_solids: the cell's faces that are not portals and face the eye.
e3j_solids:
    CALL e3j_first_poly
    LD A,(E3J_PCOUNT)
    OR A
    RET Z
e3j_so_poly:
    LD HL,(E3J_POLYP)
    BIT 7,(HL)
    JR NZ,e3j_so_next
    CALL e3j_side
    BIT 7,H
    JR NZ,e3j_so_next
    LD A,H
    OR L
    JR Z,e3j_so_next      ; edge-on
    LD HL,(E3J_POLYP)
    INC HL
    LD A,(HL)
    LD (E3J_COLOUR),A
    XOR A
    LD (E3J_MODE),A
    LD A,(E3J_FLAGS)
    AND 2
    CALL NZ,e3j_tex_face  ; MODE 2 when the face has a texture
    CALL e3j_draw_poly
e3j_so_next:
    CALL e3j_next_poly
    JR NZ,e3j_so_poly
    RET

; --- Vertices ---

; e3j_vertex: vertex A into camera space (yaw about y, then pitch about x),
; its outcode, and onto the screen when it is inside the view; once a frame.
e3j_vertex:
    LD (E3J_VCUR),A
    LD L,A
    LD H,E3J_STAMP >> 8
    LD A,(HL)
    OR A
    RET NZ
    LD (HL),1
    LD A,(E3J_VCUR)
    LD L,A
    LD H,0
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL             ; 6 x the vertex
    LD DE,(E3J_VOFF)
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    LD DE,(E3J_CAMX)
    OR A
    SBC HL,DE
    LD (E3J_T1),HL
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    LD DE,(E3J_CAMY)
    OR A
    SBC HL,DE
    LD (E3J_T2),HL
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    LD DE,(E3J_CAMZ)
    OR A
    SBC HL,DE
    LD (E3J_T3),HL
    ; X = dx cos(yaw) - dz sin(yaw)
    LD HL,(E3J_T1)
    LD DE,(E3J_COSY)
    CALL e3j_q14mul
    PUSH HL
    LD HL,(E3J_T3)
    LD DE,(E3J_SINY)
    CALL e3j_q14mul
    EX DE,HL
    POP HL
    OR A
    SBC HL,DE
    LD (E3J_TX),HL
    ; Z1 = dx sin(yaw) + dz cos(yaw)
    LD HL,(E3J_T1)
    LD DE,(E3J_SINY)
    CALL e3j_q14mul
    PUSH HL
    LD HL,(E3J_T3)
    LD DE,(E3J_COSY)
    CALL e3j_q14mul
    POP DE
    ADD HL,DE
    LD (E3J_T4),HL
    ; level (pitch 0): Y = dy, Z = Z1, no multiplies
    LD A,(E3J_PITCH)
    OR A
    JR NZ,e3j_vx_pitch
    LD HL,(E3J_T2)
    LD (E3J_TY),HL
    LD HL,(E3J_T4)
    LD (E3J_TZ),HL
    JR e3j_vx_keep
e3j_vx_pitch:
    ; Y = dy cos(pitch) - Z1 sin(pitch)
    LD HL,(E3J_T2)
    LD DE,(E3J_COSP)
    CALL e3j_q14mul
    PUSH HL
    LD HL,(E3J_T4)
    LD DE,(E3J_SINP)
    CALL e3j_q14mul
    EX DE,HL
    POP HL
    OR A
    SBC HL,DE
    LD (E3J_TY),HL
    ; Z = dy sin(pitch) + Z1 cos(pitch)
    LD HL,(E3J_T2)
    LD DE,(E3J_SINP)
    CALL e3j_q14mul
    PUSH HL
    LD HL,(E3J_T4)
    LD DE,(E3J_COSP)
    CALL e3j_q14mul
    POP DE
    ADD HL,DE
    LD (E3J_TZ),HL
e3j_vx_keep:
    LD A,(E3J_VCUR)
    LD HL,E3J_VXS
    LD DE,(E3J_TX)
    CALL e3j_store_w
    LD A,(E3J_VCUR)
    LD HL,E3J_VYS
    LD DE,(E3J_TY)
    CALL e3j_store_w
    LD A,(E3J_VCUR)
    LD HL,E3J_VZS
    LD DE,(E3J_TZ)
    CALL e3j_store_w
    ; its outcode
    LD HL,(E3J_TX)
    LD (E3J_TPC+0),HL
    LD HL,(E3J_TY)
    LD (E3J_TPC+2),HL
    LD HL,(E3J_TZ)
    LD (E3J_TPC+4),HL
    LD IX,E3J_TPC
    LD C,0
    LD B,4
e3j_vx_plane:
    LD A,B
    PUSH BC
    CALL e3j_f
    POP BC
    LD A,H
    RLA                   ; CF = outside
    RL C
    DEC B
    JP P,e3j_vx_plane
    LD A,(E3J_VCUR)
    LD L,A
    LD H,E3J_OUTC >> 8
    LD (HL),C
    LD A,C
    OR A
    RET NZ
    LD HL,(E3J_TX)
    LD DE,(E3J_TY)
    LD BC,(E3J_TZ)
    CALL e3j_project
    PUSH DE
    EX DE,HL
    LD A,(E3J_VCUR)
    LD HL,E3J_SXS
    CALL e3j_store_w
    POP DE
    LD A,(E3J_VCUR)
    LD HL,E3J_SYS
    JP e3j_store_w

; e3j_f: HL = the point at IX against plane A (0 near, 1 left, 2 right, 3 top,
; 4 bottom), inside when not negative. The side planes are a guard band four
; times the view's width and height (|x|, |y| <= 4 z, the screen 640 pixels
; out each way): only faces reaching beyond it are cut there; the spans keep
; the rest to the screen. Clobbers DE, A.
e3j_f:
    LD L,(IX+E3J_PT_Z)
    LD H,(IX+E3J_PT_Z+1)
    OR A
    JR NZ,e3j_f_side
    LD DE,E3J_ZN
    SBC HL,DE
    RET
e3j_f_side:
    CP 3
    JR C,e3j_f_x
    LD E,(IX+E3J_PT_Y)
    LD D,(IX+E3J_PT_Y+1)
    JR e3j_f_quarter
e3j_f_x:
    LD E,(IX+E3J_PT_X)
    LD D,(IX+E3J_PT_X+1)
e3j_f_quarter:
    SRA D
    RR E
    SRA D
    RR E                  ; a quarter of x (left, right) or of y (top, bottom)
    CP 2
    JR Z,e3j_f_less
    CP 3
    JR Z,e3j_f_less
    ADD HL,DE             ; left: z + x/4, bottom: z + y/4
    RET
e3j_f_less:
    OR A
    SBC HL,DE             ; right: z - x/4, top: z - y/4
    RET

; e3j_vpoint: the scratch point at IX <- vertex A (camera space, key A, A).
e3j_vpoint:
    LD (IX+E3J_PT_KA),A
    LD (IX+E3J_PT_KB),A
    LD (IX+E3J_PT_FL),0
    PUSH AF
    LD HL,E3J_VXS
    CALL e3j_load_w
    LD (IX+E3J_PT_X),L
    LD (IX+E3J_PT_X+1),H
    POP AF
    PUSH AF
    LD HL,E3J_VYS
    CALL e3j_load_w
    LD (IX+E3J_PT_Y),L
    LD (IX+E3J_PT_Y+1),H
    POP AF
    LD HL,E3J_VZS
    CALL e3j_load_w
    LD (IX+E3J_PT_Z),L
    LD (IX+E3J_PT_Z+1),H
    RET

; --- Drawing a face ---

; e3j_draw_poly: the face at POLYP clipped, projected and its spans filled
; (MODE 0) or made into the next window (MODE 1).
e3j_draw_poly:
    CALL e3j_clip
    LD A,(E3J_NPTS)
    CP 3
    RET C
    CALL e3j_build_edges
    JP e3j_raster

; e3j_clip: the face's corners, clipped by the view's planes, into PTX, PTY
; (NPTS points; under 3: nothing to draw).
e3j_clip:
    XOR A
    LD (E3J_NPTS),A
    LD (E3J_OOR),A
    DEC A
    LD (E3J_OAND),A
    LD HL,(E3J_POLYP)
    LD DE,4
    ADD HL,DE
    LD B,(HL)
    INC HL
    LD A,B
    LD (E3J_NIN),A
    LD IX,E3J_CLA
e3j_cl_corner:
    LD A,(HL)
    PUSH HL
    PUSH BC
    PUSH AF
    CALL e3j_vpoint
    POP AF
    LD L,A
    LD H,E3J_OUTC >> 8
    LD C,(HL)
    LD A,(E3J_OAND)
    AND C
    LD (E3J_OAND),A
    LD A,(E3J_OOR)
    OR C
    LD (E3J_OOR),A
    LD DE,16
    ADD IX,DE
    POP BC
    POP HL
    INC HL
    DJNZ e3j_cl_corner
    LD A,(E3J_OAND)
    OR A
    RET NZ                ; all outside one plane
    LD HL,E3J_CLA
    LD (E3J_SRC),HL
    LD HL,E3J_CLB
    LD (E3J_DST),HL
    LD A,(E3J_OOR)
    OR A
    JR Z,e3j_cl_project
    LD C,A
    XOR A
e3j_cl_plane:
    LD (E3J_PLANE),A
    BIT 0,C
    JR Z,e3j_cl_skip      ; bit n of the outcode is plane n (e3j_vertex)
    PUSH BC
    CALL e3j_clip_pass
    POP BC
    LD HL,(E3J_SRC)
    LD DE,(E3J_DST)
    LD (E3J_SRC),DE
    LD (E3J_DST),HL
    LD A,(E3J_NOUT)
    LD (E3J_NIN),A
    CP 3
    RET C
e3j_cl_skip:
    SRL C
    LD A,(E3J_PLANE)
    INC A
    CP 5
    JR C,e3j_cl_plane
e3j_cl_project:
    ; onto the screen: a corner from its vertex, the others worked out, a point
    ; on a side plane exactly on that edge of the screen
    LD IX,(E3J_SRC)
    LD A,(E3J_NIN)
    LD (E3J_NPTS),A
    LD B,A
    LD HL,0
    LD (E3J_CNT),HL
e3j_cl_point:
    PUSH BC
    LD A,(IX+E3J_PT_KA)
    CP (IX+E3J_PT_KB)
    JR NZ,e3j_cl_work
    CP 0xFF
    JR Z,e3j_cl_work
    PUSH AF
    LD HL,E3J_SXS
    CALL e3j_load_w
    EX DE,HL
    POP AF
    PUSH DE
    LD HL,E3J_SYS
    CALL e3j_load_w
    EX DE,HL
    POP HL
    JR e3j_cl_snap
e3j_cl_work:
    LD L,(IX+E3J_PT_X)
    LD H,(IX+E3J_PT_X+1)
    LD E,(IX+E3J_PT_Y)
    LD D,(IX+E3J_PT_Y+1)
    LD C,(IX+E3J_PT_Z)
    LD B,(IX+E3J_PT_Z+1)
    CALL e3j_project
e3j_cl_snap:
    ; PTX, PTY [CNT]
    PUSH DE
    PUSH HL
    LD HL,(E3J_CNT)
    ADD HL,HL
    LD DE,E3J_PTX
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    LD DE,E3J_PTY-E3J_PTX-1
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    LD HL,(E3J_CNT)
    INC HL
    LD (E3J_CNT),HL
    LD DE,16
    ADD IX,DE
    POP BC
    DJNZ e3j_cl_point
    RET

; e3j_clip_pass: the NIN points at SRC clipped by PLANE into DST (Sutherland-
; Hodgman: a point inside goes on, and where an edge crosses, the crossing).
e3j_clip_pass:
    XOR A
    LD (E3J_NOUT),A
    LD HL,(E3J_SRC)
    LD (E3J_UP),HL
    LD A,(E3J_NIN)
    LD B,A
e3j_pa_edge:
    PUSH BC
    ; V: the next point, the first after the last
    LD HL,(E3J_UP)
    LD DE,16
    ADD HL,DE
    DEC B
    JR NZ,e3j_pa_v
    LD HL,(E3J_SRC)
e3j_pa_v:
    LD (E3J_VP),HL
    LD IX,(E3J_UP)
    LD A,(E3J_PLANE)
    CALL e3j_f
    LD (E3J_FU),HL
    BIT 7,H
    CALL Z,e3j_emit_u
    LD IX,(E3J_VP)
    LD A,(E3J_PLANE)
    CALL e3j_f
    LD A,(E3J_FU+1)
    XOR H
    CALL M,e3j_cross      ; one inside, one out
    LD HL,(E3J_VP)
    LD (E3J_UP),HL
    POP BC
    DJNZ e3j_pa_edge
    RET

; e3j_emit_u: the point at UP to DST.
e3j_emit_u:
    LD HL,(E3J_UP)
; e3j_emit: the 16-byte point at HL to DST.
e3j_emit:
    PUSH HL
    LD A,(E3J_NOUT)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(E3J_DST)
    ADD HL,DE
    EX DE,HL
    POP HL
    LD BC,16
    LDIR
    LD HL,E3J_NOUT
    INC (HL)
    RET

; e3j_cross: where the edge UP-VP crosses PLANE, to DST. On an edge of the
; face's own (both ends that edge's corners or points on it) it is worked from
; that edge's corners, lower number first; else from UP and VP.
e3j_cross:
    CALL e3j_edge_of      ; CF = no original edge; else KEYA < KEYB
    JR C,e3j_cr_points
    LD IX,E3J_TPA
    LD A,(E3J_KEYA)
    CALL e3j_vpoint
    LD IX,E3J_TPB
    LD A,(E3J_KEYB)
    CALL e3j_vpoint
    LD HL,E3J_TPA
    LD (E3J_PA),HL
    LD HL,E3J_TPB
    LD (E3J_PB),HL
    JR e3j_cr_go
e3j_cr_points:
    LD A,0xFF
    LD (E3J_KEYA),A
    LD (E3J_KEYB),A
    LD HL,(E3J_UP)
    LD (E3J_PA),HL
    LD HL,(E3J_VP)
    LD (E3J_PB),HL
e3j_cr_go:
    LD IX,(E3J_PA)
    LD A,(E3J_PLANE)
    CALL e3j_f
    LD (E3J_FA),HL
    LD IX,(E3J_PB)
    LD A,(E3J_PLANE)
    CALL e3j_f
    EX DE,HL
    LD HL,(E3J_FA)
    OR A
    SBC HL,DE
    LD (E3J_DEN),HL       ; fa - fb
    ; the point: a + (b - a) fa / (fa - fb), each coordinate (on the near
    ; plane z is the plane's)
    LD IY,E3J_TPC
    LD IX,(E3J_PA)
    LD A,(E3J_PLANE)
    OR A
    LD B,3
    JR NZ,e3j_cr_three
    LD B,2
e3j_cr_three:
    LD C,0
e3j_cr_coord:
    PUSH BC
    LD HL,(E3J_PB)
    LD E,C
    LD D,0
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; b's
    LD L,(IX+0)
    LD H,(IX+1)           ; a's
    PUSH HL
    EX DE,HL
    OR A
    SBC HL,DE             ; b - a
    LD DE,(E3J_FA)
    LD BC,(E3J_DEN)
    CALL e3j_muldiv
    POP DE
    ADD HL,DE
    LD (IY+0),L
    LD (IY+1),H
    INC IX
    INC IX
    INC IY
    INC IY
    POP BC
    INC C
    INC C
    DJNZ e3j_cr_coord
    LD A,(E3J_PLANE)
    OR A
    JR NZ,e3j_cr_keys
    LD HL,E3J_ZN
    LD (E3J_TPC+E3J_PT_Z),HL
e3j_cr_keys:
    LD A,(E3J_KEYA)
    LD (E3J_TPC+E3J_PT_KA),A
    LD A,(E3J_KEYB)
    LD (E3J_TPC+E3J_PT_KB),A
    ; on this plane, and on any both ends are on
    LD HL,(E3J_UP)
    LD DE,E3J_PT_FL
    ADD HL,DE
    LD C,(HL)
    LD HL,(E3J_VP)
    ADD HL,DE
    LD A,(HL)
    AND C
    LD C,A
    LD A,(E3J_PLANE)
    LD B,A
    LD A,1
    INC B
e3j_cr_bit:
    DEC B
    JR Z,e3j_cr_bit_done
    ADD A,A
    JR e3j_cr_bit
e3j_cr_bit_done:
    OR C
    LD (E3J_TPC+E3J_PT_FL),A
    LD HL,E3J_TPC
    JP e3j_emit

; e3j_edge_of: KEYA < KEYB, the face's own edge that UP and VP both lie on;
; CF when there is none.
e3j_edge_of:
    LD IX,(E3J_UP)
    LD IY,(E3J_VP)
    LD A,(IX+E3J_PT_KA)
    CP 0xFF
    JR Z,e3j_eo_none
    LD A,(IY+E3J_PT_KA)
    CP 0xFF
    JR Z,e3j_eo_none
    ; both corners: the edge between them
    LD A,(IX+E3J_PT_KA)
    CP (IX+E3J_PT_KB)
    JR NZ,e3j_eo_u_edge
    LD B,A                ; U is corner B
    LD A,(IY+E3J_PT_KA)
    CP (IY+E3J_PT_KB)
    JR NZ,e3j_eo_corner_edge
    ; corner B to corner A
    CP B
    JR Z,e3j_eo_none
    JR C,e3j_eo_ab
    LD C,A
    LD A,B
    JR e3j_eo_set         ; A < C
e3j_eo_ab:
    LD C,B
    JR e3j_eo_set
e3j_eo_corner_edge:
    ; U a corner (B), V on edge KA-KB: B one of its ends
    LD A,B
    CP (IY+E3J_PT_KA)
    JR Z,e3j_eo_v_edge
    CP (IY+E3J_PT_KB)
    JR Z,e3j_eo_v_edge
    JR e3j_eo_none
e3j_eo_v_edge:
    LD A,(IY+E3J_PT_KA)
    LD C,(IY+E3J_PT_KB)
    JR e3j_eo_set
e3j_eo_u_edge:
    ; U on edge KA-KB; V a corner that is one of its ends, or on the same edge
    LD A,(IY+E3J_PT_KA)
    CP (IY+E3J_PT_KB)
    JR NZ,e3j_eo_both_edges
    CP (IX+E3J_PT_KA)
    JR Z,e3j_eo_u_set
    CP (IX+E3J_PT_KB)
    JR Z,e3j_eo_u_set
    JR e3j_eo_none
e3j_eo_both_edges:
    LD A,(IX+E3J_PT_KA)
    CP (IY+E3J_PT_KA)
    JR NZ,e3j_eo_none
    LD A,(IX+E3J_PT_KB)
    CP (IY+E3J_PT_KB)
    JR NZ,e3j_eo_none
e3j_eo_u_set:
    LD A,(IX+E3J_PT_KA)
    LD C,(IX+E3J_PT_KB)
e3j_eo_set:
    LD (E3J_KEYA),A
    LD A,C
    LD (E3J_KEYB),A
    OR A
    RET
e3j_eo_none:
    SCF
    RET

; e3j_project: HL = x, DE = y, BC = z (z >= E3J_ZN, inside the view) to the
; screen: HL = 160 + x F / z, DE = 120 - y F / z.
e3j_project:
    LD (E3J_PZ),BC
    LD (E3J_PY),DE
    CALL e3j_scale_div
    LD DE,160
    ADD HL,DE
    PUSH HL
    LD HL,(E3J_PY)
    CALL e3j_scale_div
    EX DE,HL
    LD HL,120
    OR A
    SBC HL,DE
    EX DE,HL
    POP HL
    RET

; e3j_scale_div: HL = HL x FOCAL / (PZ), toward zero; FOCAL is 160 = 128 +
; 32, so the product is two shifts.
e3j_scale_div:
    LD A,H
    PUSH AF
    BIT 7,H
    CALL NZ,e3j_neg_hl
    XOR A
    ADD HL,HL
    RLA
    ADD HL,HL
    RLA
    ADD HL,HL
    RLA
    ADD HL,HL
    RLA
    ADD HL,HL
    RLA                   ; A:HL = 32 |x|
    LD D,A
    PUSH HL
    ADD HL,HL
    RLA
    ADD HL,HL
    RLA                   ; A:HL = 128 |x|
    POP BC
    ADD HL,BC
    ADC A,D               ; A:HL = 160 |x|
    EX DE,HL
    LD L,A
    LD H,0
    LD BC,(E3J_PZ)
    CALL e3j_div3216
    EX DE,HL
    POP AF
    RLA
    RET NC
    JP e3j_neg_hl

; e3j_build_edges: the polygon's edges that reach into the band, as 16.16 DDA
; records starting at the first band row they cross; YMIN, YMAX the rows they
; cover.
e3j_build_edges:
    XOR A
    LD (E3J_NEDGE),A
    LD HL,E3J_EDGES
    LD (E3J_EDGEP),HL
    LD HL,(E3J_REND)
    LD (E3J_YMIN),HL
    LD HL,(E3J_R0)
    LD (E3J_YMAX),HL
    LD B,0
e3j_be_loop:
    PUSH BC
    LD A,B
    LD HL,E3J_PTX
    CALL e3j_load_w
    LD (E3J_EX0),HL
    POP BC
    PUSH BC
    LD A,B
    LD HL,E3J_PTY
    CALL e3j_load_w
    LD (E3J_EY0),HL
    POP BC
    PUSH BC
    LD A,B
    INC A
    LD C,A
    LD A,(E3J_NPTS)
    CP C
    LD A,C
    JR NZ,e3j_be_next_pt
    XOR A
e3j_be_next_pt:
    PUSH AF
    LD HL,E3J_PTX
    CALL e3j_load_w
    LD (E3J_EX1),HL
    POP AF
    LD HL,E3J_PTY
    CALL e3j_load_w
    LD (E3J_EY1),HL
    CALL e3j_add_edge
    POP BC
    INC B
    LD A,(E3J_NPTS)
    CP B
    JR NZ,e3j_be_loop
    RET

; e3j_add_edge: the edge (EX0,EY0)-(EX1,EY1), upper end first; horizontal
; edges and those outside the band are left out.
e3j_add_edge:
    LD HL,(E3J_EY0)
    LD DE,(E3J_EY1)
    OR A
    SBC HL,DE
    RET Z                 ; horizontal
    ADD HL,DE
    CALL e3j_cmp_s16      ; EY0 < EY1?
    JR C,e3j_ae_ordered
    LD HL,(E3J_EX0)
    LD DE,(E3J_EX1)
    LD (E3J_EX0),DE
    LD (E3J_EX1),HL
    LD HL,(E3J_EY0)
    LD DE,(E3J_EY1)
    LD (E3J_EY0),DE
    LD (E3J_EY1),HL
e3j_ae_ordered:
    ; Outside the band: y1 <= R0 or y0 >= REND.
    LD HL,(E3J_EY1)
    LD DE,(E3J_R0)
    CALL e3j_cmp_s16
    RET C
    LD HL,(E3J_EY1)
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    RET Z
    LD HL,(E3J_EY0)
    LD DE,(E3J_REND)
    CALL e3j_cmp_s16
    RET NC
    ; dy, dx
    LD HL,(E3J_EY1)
    LD DE,(E3J_EY0)
    OR A
    SBC HL,DE
    LD (E3J_EDY),HL
    LD HL,(E3J_EX1)
    LD DE,(E3J_EX0)
    OR A
    SBC HL,DE
    LD (E3J_EDX),HL
    ; |slope| = |dx| x 65536 / dy (32-bit), its sign the sign of dx.
    LD A,H
    LD (E3J_SGN),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    LD DE,0
    LD BC,(E3J_EDY)
    CALL e3j_udiv32       ; HL:DE / BC -> QHI:DE
    LD (E3J_SLO),DE
    LD HL,(E3J_QHI)
    LD (E3J_SHI),HL
    ; The record: ys = max(y0, R0), ye = min(y1, REND).
    LD HL,(E3J_EDGEP)
    PUSH HL
    LD HL,(E3J_EY0)
    LD DE,(E3J_R0)
    CALL e3j_cmp_s16
    LD HL,(E3J_EY0)
    JR NC,e3j_ae_ys
    LD HL,(E3J_R0)
e3j_ae_ys:
    LD (E3J_KROW),HL
    ; YMIN = min(YMIN, ys)
    LD DE,(E3J_YMIN)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,e3j_ae_ymin
    LD (E3J_YMIN),HL
e3j_ae_ymin:
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD HL,(E3J_EY1)
    LD DE,(E3J_REND)
    CALL e3j_cmp_s16
    LD HL,(E3J_EY1)
    JR C,e3j_ae_ye
    LD HL,(E3J_REND)
e3j_ae_ye:
    ; YMAX = max(YMAX, ye)
    LD DE,(E3J_YMAX)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3j_ae_ymax
    LD (E3J_YMAX),HL
e3j_ae_ymax:
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    ; x at ys = x0 x 65536 + (ys - y0) x slope; |k x slope| fits 32 bits.
    LD HL,(E3J_KROW)
    LD DE,(E3J_EY0)
    OR A
    SBC HL,DE
    LD (E3J_KROW),HL      ; k = ys - y0, 0 <= k < dy
    LD B,H
    LD C,L
    LD DE,(E3J_SLO)
    CALL e3j_umul16       ; DE:HL = k x slope low
    PUSH HL
    PUSH DE
    LD BC,(E3J_KROW)
    LD DE,(E3J_SHI)
    CALL e3j_umul16       ; HL = low word of k x slope high
    POP DE
    ADD HL,DE
    EX DE,HL              ; DE = high word of k x |slope|
    POP HL                ; HL = its low word
    LD A,(E3J_SGN)
    RLA
    CALL C,e3j_neg32
    ; + x0 in the high word
    PUSH HL
    LD HL,(E3J_EX0)
    ADD HL,DE
    EX DE,HL
    POP HL
    EX (SP),HL            ; HL = the record pointer, the low word on the stack
    POP BC                ; BC = low word
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    ; slope, signed
    PUSH HL
    LD HL,(E3J_SLO)       ; DE:HL = |slope| (high:low), as neg32 takes it
    LD DE,(E3J_SHI)
    LD A,(E3J_SGN)
    RLA
    CALL C,e3j_neg32
    LD B,H
    LD C,L
    POP HL
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (E3J_EDGEP),HL
    LD HL,E3J_NEDGE
    INC (HL)
    RET

; e3j_raster: each row YMIN .. YMAX - 1: the two edges the row crosses give
; the span [left, right), which e3j_span puts in the window.
e3j_raster:
    LD A,(E3J_NEDGE)
    OR A
    RET Z
    LD HL,(E3J_YMIN)
    LD (E3J_YROW),HL
    LD DE,(E3J_YMAX)
    OR A
    SBC HL,DE
    RET NC
e3j_ra_row:
    XOR A
    LD (E3J_NACT),A
    LD HL,E3J_EDGES
    LD A,(E3J_NEDGE)
    LD B,A
e3j_ra_edge:
    PUSH BC
    PUSH HL
    ; active when ys <= y < ye (small positive numbers: unsigned compares)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD HL,(E3J_YROW)
    OR A
    SBC HL,DE
    POP HL
    JR C,e3j_ra_skip
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD HL,(E3J_YROW)
    OR A
    SBC HL,DE
    POP HL
    JR NC,e3j_ra_skip
    ; HL = the x field: its integer part is the high word
    PUSH HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,(E3J_NACT)
    OR A
    JR NZ,e3j_ra_second
    LD (E3J_XA),DE
    JR e3j_ra_counted
e3j_ra_second:
    LD (E3J_XB),DE
e3j_ra_counted:
    INC A
    LD (E3J_NACT),A
    POP HL
    ; x += slope
    PUSH HL
    LD E,(HL)
    INC HL
    LD D,(HL)             ; DE = x low
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)             ; BC = x high
    INC HL
    PUSH BC
    LD C,(HL)
    INC HL
    LD B,(HL)             ; BC = slope low
    INC HL
    EX DE,HL
    ADD HL,BC             ; low + slope low
    EX DE,HL
    LD C,(HL)
    INC HL
    LD B,(HL)             ; BC = slope high
    POP HL                ; HL = x high
    ADC HL,BC
    LD B,H
    LD C,L                ; BC = new x high
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),C
    INC HL
    LD (HL),B
e3j_ra_skip:
    POP HL
    LD DE,12
    ADD HL,DE
    POP BC
    DJNZ e3j_ra_edge
    LD A,(E3J_NACT)
    CP 2
    CALL Z,e3j_span
    LD HL,(E3J_YROW)
    INC HL
    LD (E3J_YROW),HL
    LD DE,(E3J_YMAX)
    OR A
    SBC HL,DE
    JP C,e3j_ra_row
    RET

; e3j_span: row YROW from min(XA,XB) to max(XA,XB), inside this level's
; window: filled with COLOUR (MODE 0) or made the next window's row (MODE 1).
e3j_span:
    LD HL,(E3J_XA)
    LD DE,(E3J_XB)
    CALL e3j_cmp_s16      ; CF = XA < XB
    LD HL,(E3J_XA)
    LD DE,(E3J_XB)
    JR C,e3j_sp_ordered
    EX DE,HL
e3j_sp_ordered:
    ; HL = left, DE = right; the window's row
    PUSH DE
    PUSH HL
    LD HL,(E3J_YROW)
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    ADD HL,HL
    ADD HL,HL
    LD DE,(E3J_WCUR)
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; DE = the window's left
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)             ; BC = its right
    POP HL                ; the span's left
    PUSH BC
    CALL e3j_cmp_s16      ; CF = left < window left
    POP BC
    JR NC,e3j_sp_l
    EX DE,HL
    JR e3j_sp_l2
e3j_sp_l:
    LD HL,(E3J_XA)
    LD DE,(E3J_XB)
    CALL e3j_cmp_s16
    LD HL,(E3J_XA)
    JR C,e3j_sp_l2
    LD HL,(E3J_XB)
e3j_sp_l2:
    POP DE                ; the span's right
    PUSH HL               ; left
    LD H,B
    LD L,C
    PUSH DE
    CALL e3j_cmp_s16      ; CF = window right < right
    POP DE
    LD H,B
    LD L,C                ; HL = the window's right again
    JR C,e3j_sp_r
    EX DE,HL              ; HL = the span's right
e3j_sp_r:
    POP DE                ; DE = left, HL = right
    PUSH DE
    PUSH HL
    CALL e3j_cmp_s16      ; CF = right < left
    POP HL
    POP DE
    RET C
    OR A
    SBC HL,DE
    RET Z                 ; HL = the length, DE = left
    LD A,(E3J_MODE)
    CP 1
    JR Z,e3j_sp_window
    JP NC,e3j_tex_span    ; MODE 2: DE = left, HL = its length
    PUSH HL
    PUSH DE
    LD HL,(E3J_YROW)
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    LD A,L
    CALL e3j_row_offset
    POP DE
    ADD HL,DE
    LD DE,E3J_BAND
    ADD HL,DE
    POP BC
    LD A,(E3J_COLOUR)
    JP e3j_fill
e3j_sp_window:
    ADD HL,DE             ; right again
    PUSH HL
    PUSH DE
    LD HL,(E3J_YROW)
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    ADD HL,HL
    ADD HL,HL
    LD DE,(E3J_WNEXT)
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    LD A,1
    LD (E3J_WANY),A
    RET

; --- Textures ---
; A textured face's texel at a screen point is where the view ray through
; that point meets the face's plane: the eye + t D, t = (plane - eye on its
; axis) / D on that axis. D, the ray, is the camera's right, up and forward
; in the world times (x - 160, 120 - y, 160), kept in Q6 from two tables made
; once a frame: per band row its part at x = 160 (E3J_DROW), per x the part x
; adds (E3J_RTX, E3J_RTZ; the right has no y). On a floor or a ceiling D's y
; does not change along a row; elsewhere it does. The place is worked out every 16 pixels and
; stepped linearly between, on walls, floors and ceilings alike. Texture places
; are u and v x 32 in 16 bits: the high byte's low 5 bits are the texel (a
; texel is 8 world units, a texture 32 texels, 256 units, repeated).

; e3j_tex_frame: the camera's axes in the world and the tables, when textures
; are drawn this frame. The x table follows the yaw only: kept while it stays.
e3j_tex_frame:
    LD HL,(E3J_COSY)
    LD (E3J_R14X),HL      ; right: (cos y, 0, -sin y)
    LD HL,(E3J_SINY)
    CALL e3j_neg_hl
    LD (E3J_R14Z),HL
    LD HL,(E3J_SINY)      ; up: (-sin y sin p, cos p, -cos y sin p)
    LD DE,(E3J_SINP)
    CALL e3j_q14mul
    CALL e3j_neg_hl
    LD (E3J_U14X),HL
    LD HL,(E3J_COSP)
    LD (E3J_U14Y),HL
    LD HL,(E3J_COSY)
    LD DE,(E3J_SINP)
    CALL e3j_q14mul
    CALL e3j_neg_hl
    LD (E3J_U14Z),HL
    LD HL,(E3J_SINY)      ; forward: (sin y cos p, sin p, cos y cos p)
    LD DE,(E3J_COSP)
    CALL e3j_q14mul
    LD (E3J_F14X),HL
    LD HL,(E3J_SINP)
    LD (E3J_F14Y),HL
    LD HL,(E3J_COSY)
    LD DE,(E3J_COSP)
    CALL e3j_q14mul
    LD (E3J_F14Z),HL
    LD A,(e3j_rt_valid)
    OR A
    JR Z,e3j_tf_rt
    LD A,(e3j_rt_yaw)
    LD B,A
    LD A,(E3J_YAW)
    CP B
    JR Z,e3j_tf_rows
e3j_tf_rt:
    LD A,(E3J_YAW)
    LD (e3j_rt_yaw),A
    LD A,1
    LD (e3j_rt_valid),A
    LD HL,(E3J_R14X)
    LD DE,E3J_RTX
    CALL e3j_rt_table
    LD HL,(E3J_R14Z)
    LD DE,E3J_RTZ
    CALL e3j_rt_table
e3j_tf_rows:
    LD IX,E3J_U14X
    LD IY,E3J_F14X
    LD DE,E3J_DROW
    CALL e3j_drow_table
    LD IX,E3J_U14Y
    LD IY,E3J_F14Y
    LD DE,E3J_DROW+2
    CALL e3j_drow_table
    LD IX,E3J_U14Z
    LD IY,E3J_F14Z
    LD DE,E3J_DROW+4
    JP e3j_drow_table
e3j_rt_valid:
    DB 0                  ; in the image: no table before the first frame
e3j_rt_yaw:
    DB 0

; e3j_rt_table: at DE, for x = 0..351, (HL (x - 160)) >> 8: the part of the ray
; a right component HL (Q14) adds at x.
e3j_rt_table:
    PUSH DE
    LD (E3J_T1),HL
    LD DE,-160
    CALL e3j_smul16
    LD (E3J_ACC),HL
    LD (E3J_ACC+2),DE
    POP HL
    LD BC,352
e3j_rt_entry:
    LD DE,(E3J_ACC+1)     ; the middle bytes: >> 8
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH BC
    LD DE,(E3J_T1)
    LD A,D
    RLA
    SBC A,A
    LD C,A                ; its sign, for the high word
    PUSH HL
    LD HL,(E3J_ACC)
    ADD HL,DE
    LD (E3J_ACC),HL
    LD HL,(E3J_ACC+2)
    LD D,C
    LD E,C
    ADC HL,DE
    LD (E3J_ACC+2),HL
    POP HL
    POP BC
    DEC BC
    LD A,B
    OR C
    JR NZ,e3j_rt_entry
    RET

; e3j_drow_table: at DE, every 6 bytes, for each band row y: (up (120 - y) +
; forward 160) >> 8, the up and forward components at IX, IY (Q14).
e3j_drow_table:
    PUSH DE
    LD HL,120
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    EX DE,HL
    LD L,(IX+0)
    LD H,(IX+1)
    CALL e3j_smul16
    LD (E3J_ACC),HL
    LD (E3J_ACC+2),DE
    LD L,(IY+0)
    LD H,(IY+1)
    LD DE,160
    CALL e3j_smul16
    PUSH DE
    LD DE,(E3J_ACC)
    ADD HL,DE
    LD (E3J_ACC),HL
    POP HL
    LD DE,(E3J_ACC+2)
    ADC HL,DE
    LD (E3J_ACC+2),HL
    LD L,(IX+0)
    LD H,(IX+1)
    LD (E3J_T1),HL
    POP HL
    LD A,(E3J_ROWS)
    LD B,A
e3j_dr_row:
    LD DE,(E3J_ACC+1)
    LD (HL),E
    INC HL
    LD (HL),D
    LD DE,5
    ADD HL,DE
    PUSH BC
    PUSH HL
    LD DE,(E3J_T1)        ; the next row: less up
    LD A,D
    RLA
    SBC A,A
    LD C,A
    LD HL,(E3J_ACC)
    OR A
    SBC HL,DE
    LD (E3J_ACC),HL
    LD HL,(E3J_ACC+2)
    LD D,C
    LD E,C
    SBC HL,DE
    LD (E3J_ACC+2),HL
    POP HL
    POP BC
    DJNZ e3j_dr_row
    RET

; e3j_tex_face: MODE 2 and the face's texture, its axis, plane and distance
; when the face at POLYP has a texture; else nothing.
e3j_tex_face:
    LD HL,(E3J_POLYP)
    LD A,(HL)
    RRCA
    RRCA
    RRCA
    AND 15
    RET Z
    DEC A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD (E3J_TCOL),A
    LD A,(HL)
    AND 3
    LD (E3J_TAXIS),A
    PUSH HL
    LD L,A                ; its row of e3j_tex_axes: 11 bytes each
    ADD A,A
    ADD A,L
    ADD A,A
    ADD A,A
    SUB L
    LD L,A
    LD H,0
    LD DE,e3j_tex_axes
    ADD HL,DE
    LD DE,E3J_TAXP
    LD BC,11
    LDIR
    LD HL,(E3J_TCAMUP)
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3J_TCAMU),DE
    LD HL,(E3J_TCAMVP)
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3J_TCAMV),DE
    POP HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E3J_TPLANE),DE
    LD A,(E3J_TAXIS)
    ADD A,A
    LD HL,E3J_CAMX
    ADD A,L
    LD L,A
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A                ; the eye on that axis
    EX DE,HL
    OR A
    SBC HL,DE
    LD (E3J_TNUM),HL
    LD A,2
    LD (E3J_MODE),A
    RET

; e3j_tex_span: row YROW, HL pixels from DE, of the textured face.
e3j_tex_span:
    LD (E3J_TLEFT),DE
    LD (E3J_TLEN),HL
    LD HL,(E3J_YROW)
    LD DE,(E3J_R0)
    OR A
    SBC HL,DE
    PUSH HL
    LD A,L
    CALL e3j_row_offset
    LD DE,(E3J_TLEFT)
    ADD HL,DE
    LD DE,E3J_BAND
    ADD HL,DE
    LD (E3J_TDEST),HL
    POP HL                ; the band row: its DROW entry, 6 bytes each
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    LD DE,E3J_DROW
    ADD HL,DE
    LD (E3J_TROW),HL
    ; exact every 16 pixels, linear between
    LD HL,(E3J_TLEFT)
    LD (E3J_TX16),HL
    CALL e3j_ts_sample
    LD (E3J_U0),HL
    LD (E3J_V0),DE
e3j_ts_segment:
    LD HL,(E3J_TX16)
    LD DE,E3J_TSTEP
    ADD HL,DE
    LD (E3J_TX16),HL
    CALL e3j_ts_sample
    LD (E3J_U1),HL
    LD (E3J_V1),DE
    LD DE,(E3J_U0)
    OR A
    SBC HL,DE
    CALL e3j_sra5
    LD (E3J_TDU),HL
    LD HL,(E3J_V1)
    LD DE,(E3J_V0)
    OR A
    SBC HL,DE
    CALL e3j_sra5
    LD (E3J_TDV),HL
    CALL e3j_tex_load
    ; this segment: E3J_TSTEP pixels, or what is left
    LD HL,(E3J_TLEN)
    LD DE,E3J_TSTEP
    OR A
    SBC HL,DE
    JR C,e3j_ts_last
    JR Z,e3j_ts_last
    LD (E3J_TLEN),HL
    LD HL,E3J_TSTEP
    CALL e3j_tex_go
    LD HL,(E3J_U1)
    LD (E3J_U0),HL
    LD HL,(E3J_V1)
    LD (E3J_V0),HL
    JR e3j_ts_segment
e3j_ts_last:
    LD HL,(E3J_TLEN)
    JP e3j_tex_go

; e3j_ts_sample: HL = u x 32, DE = v x 32 (negated on a wall: its top row
; first) where the view ray at x = TX16 meets the face's plane.
e3j_ts_sample:
    LD HL,(E3J_TX16)
    LD DE,E3J_RTX
    CALL e3j_rt_at
    LD DE,(E3J_TROW)
    CALL e3j_row_d
    LD (E3J_TDX),HL
    LD HL,(E3J_TX16)
    LD DE,E3J_RTZ
    CALL e3j_rt_at
    LD DE,(E3J_TROW)
    INC DE
    INC DE
    INC DE
    INC DE
    CALL e3j_row_d
    LD (E3J_TDZ),HL
    CALL e3j_row_dy
    LD (E3J_TDY),HL
    ; s = TNUM x 16384 / the ray's part on the plane's axis: t in Q14
    LD HL,(E3J_TAXP)
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD HL,(E3J_TNUM)
    CALL e3j_q14div
    LD (E3J_TS),HL
    LD HL,(E3J_TPU)
    CALL e3j_ts_part      ; t D(u)
    LD DE,(E3J_TCAMU)
    ADD HL,DE
    CALL e3j_times32
    PUSH HL
    LD HL,(E3J_TPV)
    CALL e3j_ts_part      ; t D(v)
    LD DE,(E3J_TCAMV)
    ADD HL,DE
    CALL e3j_times32
    LD A,(E3J_TNEG)
    OR A
    CALL NZ,e3j_neg_hl
    EX DE,HL
    POP HL
    RET

; e3j_ts_part: HL = TS x (the ray's part at HL) >> 14: how far along that part's
; axis the hit is from the eye.
e3j_ts_part:
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E3J_TS)
    JP e3j_q14mul

; e3j_q14div: HL = HL x 16384 / BC, signed, toward zero; +-0x7FFF when it
; would not fit (a hit further than the world reaches) or BC is 0.
e3j_q14div:
    LD A,H
    XOR B
    LD (E3J_MDS),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    BIT 7,B
    JR Z,e3j_qd_b
    PUSH HL
    LD H,B
    LD L,C
    CALL e3j_neg_hl
    LD B,H
    LD C,L
    POP HL
e3j_qd_b:
    ; |a| x 16384 = (|a| >> 2) : (|a| << 14)
    LD D,L
    LD E,0
    SRL H
    RR L
    RR D
    SRL H
    RR L
    RR D                  ; HL = high word, DE = low word
    JP e3j_ms_div

; e3j_tex_axes: per plane axis (x, y, z): the ray's parts on the axis, u and
; v, the eye's u and v, and whether v runs down.
e3j_tex_axes:
    DW E3J_TDX, E3J_TDZ, E3J_TDY, E3J_CAMZ, E3J_CAMY
    DB 1                  ; x plane: u along z, v the height
    DW E3J_TDY, E3J_TDX, E3J_TDZ, E3J_CAMX, E3J_CAMZ
    DB 0                  ; floor or ceiling: u along x, v along z
    DW E3J_TDZ, E3J_TDX, E3J_TDY, E3J_CAMX, E3J_CAMY
    DB 1                  ; z plane: u along x, v the height

; e3j_rt_at: HL = the table at DE's entry for x = HL.
e3j_rt_at:
    ADD HL,HL
    ADD HL,DE
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    RET

; e3j_row_d: HL += the word at DE.
e3j_row_d:
    EX DE,HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    ADD HL,DE
    RET

; e3j_row_dy: HL = D y of the row (TROW + 2).
e3j_row_dy:
    LD HL,(E3J_TROW)
    INC HL
    INC HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    RET

; e3j_times32: HL = HL x 32 (16 bits, wrapping).
e3j_times32:
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    RET

; e3j_sra5, e3j_sra3: HL >> 5, >> 3, signed.
e3j_sra5:
    SRA H
    RR L
    SRA H
    RR L
e3j_sra3:
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET

; e3j_tex_load: U0 into HL', dU into BC', dV into DE', V0 into IX.
e3j_tex_load:
    LD IX,(E3J_V0)
    LD HL,(E3J_U0)
    LD BC,(E3J_TDU)
    LD DE,(E3J_TDV)
    PUSH HL
    PUSH BC
    PUSH DE
    EXX
    POP DE
    POP BC
    POP HL
    EXX
    RET

; e3j_tex_go: HL pixels (1..320) from TDEST, the texture place in HL' (u)
; and IX (v), its steps in BC' and DE'.
e3j_tex_go:
    LD DE,(E3J_TDEST)
    LD A,(E3J_TCOL)
    LD C,A
e3j_tg_chunk:
    LD A,H
    OR A
    JR NZ,e3j_tg_big
    LD A,L
    CP 129
    JR C,e3j_tg_last
e3j_tg_big:
    PUSH HL
    LD B,128
    CALL e3j_tex_run
    POP HL
    PUSH BC
    LD BC,128
    OR A
    SBC HL,BC
    POP BC
    JR e3j_tg_chunk
e3j_tg_last:
    LD B,L
    CALL e3j_tex_run
    LD (E3J_TDEST),DE
    RET

; e3j_tex_run: B texels to DE on, C the texture's column: each from the
; texture place (HL' u, IX v), which then steps by BC' and DE'.
e3j_tex_run:
    LD A,IXH              ; v: the texel row
    AND 31
    ADD A,E3J_TEX >> 8
    LD H,A
    EXX
    LD A,H                ; u: the texel column
    ADD HL,BC
    ADD IX,DE
    EXX
    AND 31
    OR C
    LD L,A
    LD A,(HL)
    LD (DE),A
    INC DE
    DJNZ e3j_tex_run
    RET

; e3j_msat: HL = HL x DE / BC, signed, toward zero; +-0x7FFF when it would
; not fit (or BC is 0).
e3j_msat:
    LD (E3J_MDB),BC
    LD A,H
    XOR D
    LD (E3J_MDS),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    BIT 7,D
    JR Z,e3j_ms_d
    EX DE,HL
    CALL e3j_neg_hl
    EX DE,HL
e3j_ms_d:
    LD B,H
    LD C,L
    CALL e3j_umul16       ; DE:HL = |a| x |b|
    PUSH DE
    PUSH HL
    LD HL,(E3J_MDB)
    LD A,(E3J_MDS)
    XOR H
    LD (E3J_MDS),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    LD B,H
    LD C,L
    POP DE                ; DE = low
    POP HL                ; HL = high
e3j_ms_div:
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR NC,e3j_ms_sat      ; the quotient would not fit 16 bits
    CALL e3j_div3216
    EX DE,HL
    BIT 7,H
    JR Z,e3j_ms_sign
e3j_ms_sat:
    LD HL,0x7FFF
e3j_ms_sign:
    LD A,(E3J_MDS)
    RLA
    RET NC
    JP e3j_neg_hl

; --- Arithmetic (the study's) ---

; e3j_fill: BC bytes of colour A from HL. Clobbers BC, DE, HL.
e3j_fill:
    LD D,A
    LD A,B
    OR C
    RET Z
    LD (HL),D
    DEC BC
    LD A,B
    OR C
    RET Z
    LD D,H
    LD E,L
    INC DE
    LDIR
    RET

; e3j_row_offset: HL = A x 320. Clobbers DE.
e3j_row_offset:
    LD E,A
    LD D,0
    LD H,D
    LD L,E
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD D,E
    LD E,0
    ADD HL,DE
    RET

; e3j_trig: the sines and cosines of the yaw and the pitch.
e3j_trig:
    LD A,(E3J_YAW)
    CALL e3j_sine_of
    LD (E3J_SINY),HL
    LD A,(E3J_YAW)
    ADD A,64
    CALL e3j_sine_of
    LD (E3J_COSY),HL
    LD A,(E3J_PITCH)
    CALL e3j_sine_of
    LD (E3J_SINP),HL
    LD A,(E3J_PITCH)
    ADD A,64
    CALL e3j_sine_of
    LD (E3J_COSP),HL
    RET

; e3j_sine_of: HL = sin(A) in Q14. Clobbers DE.
e3j_sine_of:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,e3j_sine
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; e3j_store_w: word DE at HL + 2A. Clobbers HL, A.
e3j_store_w:
    PUSH DE
    LD E,A
    LD D,0
    ADD HL,DE
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    RET

; e3j_load_w: HL = the word at HL + 2A. Clobbers DE.
e3j_load_w:
    LD E,A
    LD D,0
    ADD HL,DE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; e3j_muldiv: HL = HL x DE / BC, signed, toward zero (|result| < 32768).
e3j_muldiv:
    LD (E3J_MDB),BC
    LD A,H
    XOR D
    LD (E3J_MDS),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    BIT 7,D
    JR Z,e3j_md_d
    EX DE,HL
    CALL e3j_neg_hl
    EX DE,HL
e3j_md_d:
    LD B,H
    LD C,L
    CALL e3j_umul16       ; DE:HL = |a| x |b|
    PUSH DE
    PUSH HL
    LD HL,(E3J_MDB)
    LD A,(E3J_MDS)
    XOR H
    LD (E3J_MDS),A
    BIT 7,H
    CALL NZ,e3j_neg_hl
    LD B,H
    LD C,L
    POP DE                ; DE = low
    POP HL                ; HL = high
    CALL e3j_div3216
    EX DE,HL
    LD A,(E3J_MDS)
    RLA
    RET NC
    JP e3j_neg_hl

; e3j_q14mul: HL = (HL x DE) >> 14, signed.
e3j_q14mul:
    LD A,(E3J_MATHON)
    OR A
    JP NZ,e3j_hw_q14mul
    CALL e3j_smul16
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D
    EX DE,HL
    RET

; e3j_smul16: DE:HL = HL x DE, signed.
e3j_smul16:
    LD A,(E3J_MATHON)
    OR A
    JP NZ,e3j_hw_smul16
    LD A,H
    XOR D
    PUSH AF
    BIT 7,H
    CALL NZ,e3j_neg_hl
    BIT 7,D
    JR Z,e3j_sm_d
    EX DE,HL
    CALL e3j_neg_hl
    EX DE,HL
e3j_sm_d:
    LD B,H
    LD C,L
    CALL e3j_umul16
    POP AF
    RLA
    RET NC
    JP e3j_neg32

; e3j_umul16: DE:HL = BC x DE, unsigned.
e3j_umul16:
    LD A,(E3J_MATHON)
    OR A
    JP NZ,e3j_hw_umul16
    LD HL,0
    LD A,16
e3j_um_loop:
    ADD HL,HL
    RL E
    RL D
    JR NC,e3j_um_next
    ADD HL,BC
    JR NC,e3j_um_next
    INC DE
e3j_um_next:
    DEC A
    JR NZ,e3j_um_loop
    RET

; e3j_udiv32: (HL:DE) / BC, unsigned: QHI = the quotient's high word, DE its
; low word, HL the remainder.
e3j_udiv32:
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR NC,e3j_ud_full
    PUSH HL               ; HL < BC: the high word is 0, one division
    LD HL,0
    LD (E3J_QHI),HL
    POP HL
    JP e3j_div3216
e3j_ud_full:
    PUSH DE
    EX DE,HL
    LD HL,0
    CALL e3j_div3216
    LD (E3J_QHI),DE
    POP DE
    JP e3j_div3216

; e3j_div3216: (HL:DE) / BC with HL < BC: DE = the quotient, HL = the
; remainder.
e3j_div3216:
    LD A,(E3J_MATHON)
    OR A
    JP NZ,e3j_hw_div3216
    LD A,16
e3j_dv_loop:
    EX DE,HL
    ADD HL,HL
    EX DE,HL
    ADC HL,HL
    JR C,e3j_dv_sub
    OR A
    SBC HL,BC
    JR NC,e3j_dv_set
    ADD HL,BC
    DEC A
    JR NZ,e3j_dv_loop
    RET
e3j_dv_sub:
    OR A
    SBC HL,BC
e3j_dv_set:
    INC E
    DEC A
    JR NZ,e3j_dv_loop
    RET

; e3j_neg_hl: HL = -HL. Clobbers A.
e3j_neg_hl:
    LD A,H
    CPL
    LD H,A
    LD A,L
    CPL
    LD L,A
    INC HL
    RET

; e3j_neg32: DE:HL = -DE:HL. Clobbers A.
e3j_neg32:
    LD A,L
    CPL
    LD L,A
    LD A,H
    CPL
    LD H,A
    LD A,E
    CPL
    LD E,A
    LD A,D
    CPL
    LD D,A
    INC L
    RET NZ
    INC H
    RET NZ
    INC E
    RET NZ
    INC D
    RET

; e3j_cmp_s16: CF = HL < DE, signed. Clobbers A, HL.
e3j_cmp_s16:
    LD A,H
    XOR D
    JP M,e3j_cmp_diff
    OR A
    SBC HL,DE
    RET
e3j_cmp_diff:
    LD A,H
    RLA
    RET

; --- The unit's math port (identity bit 18): one OUT (C),r a 16-bit operand, B
; --- its high byte; the result in the window at E3J_MWIN on the next
; --- instruction. 0x13 X low, 0x33 X high, 0x53 MULU, 0x73 MULS, 0x93 DIVU.

; e3j_hw_umul16: DE:HL = BC x DE, unsigned; BC kept, as e3j_umul16 keeps it.
e3j_hw_umul16:
    PUSH BC
    LD A,C
    LD C,0x13
    OUT (C),A             ; X = BC
    LD B,D
    LD C,0x53
    OUT (C),E             ; Y = DE: MULU
    LD HL,(E3J_MWIN+4)
    LD DE,(E3J_MWIN+6)
    POP BC
    RET

; e3j_hw_smul16: DE:HL = HL x DE, signed.
e3j_hw_smul16:
    LD B,H
    LD C,0x13
    OUT (C),L             ; X = HL
    LD B,D
    LD C,0x73
    OUT (C),E             ; Y = DE: MULS
    LD HL,(E3J_MWIN+4)
    LD DE,(E3J_MWIN+6)
    RET

; e3j_hw_q14mul: HL = (HL x DE) >> 14, signed.
e3j_hw_q14mul:
    LD B,H
    LD C,0x13
    OUT (C),L
    LD B,D
    LD C,0x73
    OUT (C),E
    LD HL,(E3J_MWIN)
    RET

; e3j_hw_div3216: (HL:DE) / BC with HL < BC, unsigned: DE = the quotient, HL =
; the remainder; BC kept, as e3j_div3216 keeps it (e3j_udiv32 divides twice by it).
e3j_hw_div3216:
    PUSH BC
    LD B,D
    LD C,0x13
    OUT (C),E             ; X low = DE
    LD B,H
    LD C,0x33
    OUT (C),L             ; X high = HL
    POP BC
    PUSH BC
    LD A,C
    LD C,0x93
    OUT (C),A             ; Y = BC: DIVU
    LD DE,(E3J_MWIN+4)
    LD HL,(E3J_MWIN+6)
    POP BC
    RET

; e3j_sine: 256 steps of round(16384 sin(2 pi a / 256)); the main reads it
; here too (E3D_SINE).
e3j_sine:
    INCLUDE "e3d.sine.inc"
e3j_end:
    DEPHASE
e3d_job_end:
    ASSERT e3j_end <= E3J_TEX     ; below the textures
