; ===========================================================================
; job-room.asm -- side job 0x3E: draw this unit's band of a 3D room
;
; What it is:  the side half of the 3D engine study's walkable room
;              (room.asm). Each request carries the camera (position, yaw,
;              pitch) and the unit's band of the 320x240 frame (first row,
;              row count). The job transforms the room's eight corners into
;              the camera's space, clips each of the six faces against the
;              near plane, projects it and fills the face's spans in the rows
;              of its band only, in its band buffer at 0x4000 (the page the
;              main Z80 lends to the X2 card), then parks for the next frame.
;              The room is convex and the camera stays inside it, so the
;              faces tile the screen without overlapping: no depth buffer and
;              no sorting. Every unit transforms the eight corners itself
;              (a duplicated transform: eight vertices cost less than sharing
;              them). Shared edges are made the same way by both faces (the
;              upper end first, near-plane crossings from the lower corner
;              number), so the spans meet without gaps or overlaps.
; Builds:      assembled by tests/Hc2000.App.Tests/ThreeDRoomTests.cs
;              (hc asm job-room.asm); the test places the image in room.asm's
;              ROM. Not part of any installed program.
; Runs on:     a compute unit (side Z80) of the X5 expansion; ORG 0x0000 comes
;              from side.inc.
; Interface:   job_run, called by side.inc. Request payload: [9] = 0x3E (job
;              id), [10..11] camera x, [12..13] camera z (s16 LE, room units),
;              [14] yaw (0..255, 256 a turn; 0 looks along +z, 64 along +x),
;              [15] pitch (signed, 256 a turn; up is positive), [16] the
;              band's number (its first row is that times [17]: MAIL SEND
;              SET writes each unit's ordinal there), [17] the rows of a
;              band, [18] 1 to clear the band
;              to colour 0 first. Sends no reply (CF=1); the main Z80 counts
;              the parks. A wrong job id jumps to bad (the unit halts).
; Provenance:  house code (hc2000-emu), hc2000-3d-engine-study.
; ===========================================================================

    INCLUDE "../side-worker/side.inc"

BAND    EQU 0x4000        ; the band buffer: row r of the band at BAND + 320 * r
ZN      EQU 16            ; the near plane, in room units
FOCAL   EQU 160           ; 90 degrees across 320 pixels
ROOMX   EQU 1024          ; the room: x 0..ROOMX, y 0..ROOMY, z 0..ROOMZ
ROOMY   EQU 256
ROOMZ   EQU 768
EYE     EQU 128           ; the eye's height

; Work variables, above the stack (side.inc: SP 0xBFFF down).
VAR     EQU 0xC000
CAMX    EQU VAR+0
CAMZ    EQU VAR+2
YAW     EQU VAR+4
PITCH   EQU VAR+5
R0      EQU VAR+6         ; s16 first row
REND    EQU VAR+8         ; s16 first row after the band
SINY    EQU VAR+10
COSY    EQU VAR+12
SINP    EQU VAR+14
COSP    EQU VAR+16
QHI     EQU VAR+18        ; high word of a 32/16 quotient
T1      EQU VAR+20        ; dx, dy, dz, the yawed z
T2      EQU VAR+22
T3      EQU VAR+24
T4      EQU VAR+26
TX      EQU VAR+28
TY      EQU VAR+30
TZ      EQU VAR+32
VCUR    EQU VAR+34
COLOUR  EQU VAR+35
NPTS    EQU VAR+36
NEDGE   EQU VAR+37
VA      EQU VAR+38
VB      EQU VAR+39
INA     EQU VAR+40
INB     EQU VAR+41
PID     EQU VAR+42
QID     EQU VAR+43
FACEP   EQU VAR+44
PZ      EQU VAR+46
PY      EQU VAR+48
ZP      EQU VAR+50
DEN     EQU VAR+52
NUM     EQU VAR+54
XP      EQU VAR+56
XI      EQU VAR+58
YI      EQU VAR+60
MDB     EQU VAR+62
MDS     EQU VAR+64
EX0     EQU VAR+66
EY0     EQU VAR+68
EX1     EQU VAR+70
EY1     EQU VAR+72
EDX     EQU VAR+74
EDY     EQU VAR+76
SGN     EQU VAR+78
SLO     EQU VAR+80        ; |slope| low, high
SHI     EQU VAR+82
KROW    EQU VAR+84
YROW    EQU VAR+86
NACT    EQU VAR+88
XA      EQU VAR+90
XB      EQU VAR+92
XL      EQU VAR+94
XR      EQU VAR+96
EDGEP   EQU VAR+98
VXS     EQU VAR+0x80      ; 8 x s16 camera-space x, y, z
VYS     EQU VAR+0x90
VZS     EQU VAR+0xA0
SXS     EQU VAR+0xB0      ; 8 x s16 screen x, y (when z >= ZN)
SYS     EQU VAR+0xC0
PTX     EQU VAR+0xD0      ; the clipped polygon on screen: up to 8 points
PTY     EQU VAR+0xE0
EDGES   EQU VAR+0x100     ; up to 8 edges x 12 bytes: ys, ye, x (16.16), slope (16.16)

job_run:
    LD A,(rx_frame+9)
    CP 0x3E
    JP NZ,bad
    LD HL,(rx_frame+10)
    LD (CAMX),HL
    LD HL,(rx_frame+12)
    LD (CAMZ),HL
    LD A,(rx_frame+14)
    LD (YAW),A
    LD A,(rx_frame+15)
    LD (PITCH),A
    ; The band: number [16] (the unit's ordinal), [17] rows each.
    LD A,(rx_frame+16)
    LD B,A
    LD A,(rx_frame+17)
    LD C,A
    XOR A
    INC B
jr_first:
    DEC B
    JR Z,jr_first_done
    ADD A,C
    JR jr_first
jr_first_done:
    LD L,A
    LD H,0
    LD (R0),HL
    LD E,C
    LD D,0
    ADD HL,DE
    LD (REND),HL
    LD A,(rx_frame+18)
    OR A
    CALL NZ,clear_band
    CALL trig
    CALL transform
    LD HL,faces
    LD B,6
face_loop:
    PUSH BC
    PUSH HL
    CALL draw_face
    POP HL
    LD DE,5
    ADD HL,DE
    POP BC
    DJNZ face_loop
    SCF
    RET

; The room's faces: four corners in order around the face, then the colour.
; Corner v: x = ROOMX if bit 0, y = ROOMY if bit 1, z = ROOMZ if bit 2.
faces:
    DB 0,1,5,4, 1         ; floor
    DB 2,3,7,6, 2         ; ceiling
    DB 0,1,3,2, 3         ; the wall at z = 0
    DB 4,5,7,6, 4         ; the wall at z = ROOMZ
    DB 0,4,6,2, 5         ; the wall at x = 0
    DB 1,5,7,3, 6         ; the wall at x = ROOMX

; clear_band: the band's rows to colour 0.
clear_band:
    LD HL,(REND)
    LD DE,(R0)
    OR A
    SBC HL,DE
    LD A,L
    CALL row_offset
    LD B,H
    LD C,L
    LD HL,BAND
    XOR A
    JP fill

; fill: BC bytes of colour A from HL. Clobbers BC, DE, HL.
fill:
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

; row_offset: HL = A x 320. Clobbers DE.
row_offset:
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

; trig: the sines and cosines of the yaw and the pitch.
trig:
    LD A,(YAW)
    CALL sine_of
    LD (SINY),HL
    LD A,(YAW)
    ADD A,64
    CALL sine_of
    LD (COSY),HL
    LD A,(PITCH)
    CALL sine_of
    LD (SINP),HL
    LD A,(PITCH)
    ADD A,64
    CALL sine_of
    LD (COSP),HL
    RET

; sine_of: HL = sin(A) in Q14. Clobbers DE.
sine_of:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,SINE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; transform: each corner into camera space (yaw about y, then pitch about x),
; and onto the screen when it is in front of the near plane.
transform:
    XOR A
tr_loop:
    LD (VCUR),A
    LD HL,0
    BIT 0,A
    JR Z,tr_x
    LD HL,ROOMX
tr_x:
    LD DE,(CAMX)
    OR A
    SBC HL,DE
    LD (T1),HL
    LD A,(VCUR)
    LD HL,0
    BIT 1,A
    JR Z,tr_y
    LD HL,ROOMY
tr_y:
    LD DE,EYE
    OR A
    SBC HL,DE
    LD (T2),HL
    LD A,(VCUR)
    LD HL,0
    BIT 2,A
    JR Z,tr_z
    LD HL,ROOMZ
tr_z:
    LD DE,(CAMZ)
    OR A
    SBC HL,DE
    LD (T3),HL
    ; X = dx cos(yaw) - dz sin(yaw)
    LD HL,(T1)
    LD DE,(COSY)
    CALL q14mul
    PUSH HL
    LD HL,(T3)
    LD DE,(SINY)
    CALL q14mul
    EX DE,HL
    POP HL
    OR A
    SBC HL,DE
    LD (TX),HL
    ; Z1 = dx sin(yaw) + dz cos(yaw)
    LD HL,(T1)
    LD DE,(SINY)
    CALL q14mul
    PUSH HL
    LD HL,(T3)
    LD DE,(COSY)
    CALL q14mul
    POP DE
    ADD HL,DE
    LD (T4),HL
    ; Y = dy cos(pitch) - Z1 sin(pitch)
    LD HL,(T2)
    LD DE,(COSP)
    CALL q14mul
    PUSH HL
    LD HL,(T4)
    LD DE,(SINP)
    CALL q14mul
    EX DE,HL
    POP HL
    OR A
    SBC HL,DE
    LD (TY),HL
    ; Z = dy sin(pitch) + Z1 cos(pitch)
    LD HL,(T2)
    LD DE,(SINP)
    CALL q14mul
    PUSH HL
    LD HL,(T4)
    LD DE,(COSP)
    CALL q14mul
    POP DE
    ADD HL,DE
    LD (TZ),HL
    ; Keep them, and the screen point when in front of the near plane.
    LD A,(VCUR)
    LD HL,VXS
    LD DE,(TX)
    CALL store_w
    LD A,(VCUR)
    LD HL,VYS
    LD DE,(TY)
    CALL store_w
    LD A,(VCUR)
    LD HL,VZS
    LD DE,(TZ)
    CALL store_w
    LD HL,(TZ)
    LD DE,ZN
    CALL cmp_s16
    JR C,tr_next
    LD HL,(TX)
    LD DE,(TY)
    LD BC,(TZ)
    CALL project
    PUSH DE
    EX DE,HL
    LD A,(VCUR)
    LD HL,SXS
    CALL store_w
    POP DE
    LD A,(VCUR)
    LD HL,SYS
    CALL store_w
tr_next:
    LD A,(VCUR)
    INC A
    CP 8
    JP NZ,tr_loop
    RET

; store_w: word DE at HL + 2A. Clobbers HL, A.
store_w:
    ADD A,A
    ADD A,L
    LD L,A
    JR NC,store_w_nc
    INC H
store_w_nc:
    LD (HL),E
    INC HL
    LD (HL),D
    RET

; load_w: HL = the word at HL + 2A. Clobbers DE, A.
load_w:
    ADD A,A
    LD E,A
    LD D,0
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; project: HL = x, DE = y, BC = z (z >= ZN) to the screen: HL = 160 + x F / z,
; DE = 120 - y F / z.
project:
    LD (PZ),BC
    LD (PY),DE
    CALL scale_div
    LD DE,160
    ADD HL,DE
    PUSH HL
    LD HL,(PY)
    CALL scale_div
    EX DE,HL
    LD HL,120
    OR A
    SBC HL,DE
    EX DE,HL
    POP HL
    RET

; scale_div: HL = HL x FOCAL / (PZ), toward zero.
scale_div:
    LD A,H
    PUSH AF
    BIT 7,H
    CALL NZ,neg_hl
    LD B,H
    LD C,L
    LD DE,FOCAL
    CALL umul16
    EX DE,HL
    LD BC,(PZ)
    CALL div3216
    EX DE,HL
    POP AF
    RLA
    RET NC
    JP neg_hl

; draw_face: HL = the face record. Clip it, project it, fill its spans.
draw_face:
    LD (FACEP),HL
    LD DE,4
    ADD HL,DE
    LD A,(HL)
    LD (COLOUR),A
    XOR A
    LD (NPTS),A
    LD B,0
df_edge:
    PUSH BC
    LD HL,(FACEP)
    LD E,B
    LD D,0
    ADD HL,DE
    LD A,(HL)
    LD (VA),A
    LD A,B
    INC A
    AND 3
    LD E,A
    LD HL,(FACEP)
    ADD HL,DE
    LD A,(HL)
    LD (VB),A
    CALL clip_edge
    POP BC
    INC B
    LD A,B
    CP 4
    JR NZ,df_edge
    LD A,(NPTS)
    CP 3
    RET C
    CALL build_edges
    JP raster

; clip_edge: the edge VA -> VB against the near plane (Sutherland-Hodgman):
; VA when it is in front, then the crossing when the edge crosses.
clip_edge:
    LD A,(VA)
    CALL inside
    LD (INA),A
    LD A,(VB)
    CALL inside
    LD (INB),A
    LD A,(INA)
    OR A
    JR Z,ce_cross
    LD A,(VA)
    LD HL,SYS
    CALL load_w
    PUSH HL
    LD A,(VA)
    LD HL,SXS
    CALL load_w
    POP DE
    CALL add_point
ce_cross:
    LD A,(INA)
    LD B,A
    LD A,(INB)
    CP B
    RET Z
    CALL intersect
    JP add_point

; inside: A = 1 when corner A is in front of the near plane, else 0.
inside:
    LD HL,VZS
    CALL load_w
    LD DE,ZN
    CALL cmp_s16
    LD A,0
    RET C
    INC A
    RET

; intersect: where the edge VA-VB crosses the near plane, on the screen
; (HL = x, DE = y). Worked from the lower corner number, so the two faces
; that share the edge get the same point.
intersect:
    LD A,(VA)
    LD B,A
    LD A,(VB)
    CP B
    JR NC,is_ab
    LD (PID),A
    LD A,B
    LD (QID),A
    JR is_go
is_ab:
    LD (QID),A
    LD A,B
    LD (PID),A
is_go:
    LD A,(PID)
    LD HL,VZS
    CALL load_w
    LD (ZP),HL
    LD A,(QID)
    LD HL,VZS
    CALL load_w
    LD DE,(ZP)
    OR A
    SBC HL,DE
    LD (DEN),HL           ; zq - zp
    LD HL,ZN
    LD DE,(ZP)
    OR A
    SBC HL,DE
    LD (NUM),HL           ; ZN - zp
    LD A,(PID)
    LD HL,VXS
    CALL load_w
    LD (XP),HL
    LD A,(QID)
    LD HL,VXS
    CALL load_w
    LD DE,(XP)
    OR A
    SBC HL,DE
    LD DE,(NUM)
    LD BC,(DEN)
    CALL muldiv
    LD DE,(XP)
    ADD HL,DE
    LD (XI),HL
    LD A,(PID)
    LD HL,VYS
    CALL load_w
    LD (XP),HL
    LD A,(QID)
    LD HL,VYS
    CALL load_w
    LD DE,(XP)
    OR A
    SBC HL,DE
    LD DE,(NUM)
    LD BC,(DEN)
    CALL muldiv
    LD DE,(XP)
    ADD HL,DE
    LD (YI),HL
    LD HL,(XI)
    LD DE,(YI)
    LD BC,ZN
    JP project

; add_point: append the screen point HL, DE to the polygon.
add_point:
    PUSH DE
    PUSH HL
    LD A,(NPTS)
    ADD A,A
    LD E,A
    LD D,0
    LD HL,PTX
    ADD HL,DE
    POP BC
    LD (HL),C
    INC HL
    LD (HL),B
    LD HL,PTY
    ADD HL,DE
    POP BC
    LD (HL),C
    INC HL
    LD (HL),B
    LD HL,NPTS
    INC (HL)
    RET

; build_edges: the polygon's edges that reach into the band, as 16.16 DDA
; records starting at the first band row they cross.
build_edges:
    XOR A
    LD (NEDGE),A
    LD HL,EDGES
    LD (EDGEP),HL
    LD B,0
be_loop:
    PUSH BC
    LD A,B
    LD HL,PTX
    CALL load_w
    LD (EX0),HL
    POP BC
    PUSH BC
    LD A,B
    LD HL,PTY
    CALL load_w
    LD (EY0),HL
    POP BC
    PUSH BC
    LD A,B
    INC A
    LD C,A
    LD A,(NPTS)
    CP C
    LD A,C
    JR NZ,be_next_pt
    XOR A
be_next_pt:
    PUSH AF
    LD HL,PTX
    CALL load_w
    LD (EX1),HL
    POP AF
    LD HL,PTY
    CALL load_w
    LD (EY1),HL
    CALL add_edge
    POP BC
    INC B
    LD A,(NPTS)
    CP B
    JR NZ,be_loop
    RET

; add_edge: the edge (EX0,EY0)-(EX1,EY1), upper end first; horizontal edges
; and those outside the band are left out.
add_edge:
    LD HL,(EY0)
    LD DE,(EY1)
    OR A
    SBC HL,DE
    RET Z                 ; horizontal
    ADD HL,DE
    CALL cmp_s16          ; EY0 < EY1?
    JR C,ae_ordered
    LD HL,(EX0)
    LD DE,(EX1)
    LD (EX0),DE
    LD (EX1),HL
    LD HL,(EY0)
    LD DE,(EY1)
    LD (EY0),DE
    LD (EY1),HL
ae_ordered:
    ; Outside the band: y1 <= R0 or y0 >= REND.
    LD HL,(EY1)
    LD DE,(R0)
    CALL cmp_s16
    RET C
    LD HL,(EY1)
    LD DE,(R0)
    OR A
    SBC HL,DE
    RET Z
    LD HL,(EY0)
    LD DE,(REND)
    CALL cmp_s16
    RET NC
    ; dy, dx
    LD HL,(EY1)
    LD DE,(EY0)
    OR A
    SBC HL,DE
    LD (EDY),HL
    LD HL,(EX1)
    LD DE,(EX0)
    OR A
    SBC HL,DE
    LD (EDX),HL
    ; |slope| = |dx| x 65536 / dy (32-bit), its sign the sign of dx.
    LD A,H
    LD (SGN),A
    BIT 7,H
    CALL NZ,neg_hl
    LD DE,0
    LD BC,(EDY)
    CALL udiv32           ; HL:DE / BC -> QHI:DE
    LD (SLO),DE
    LD HL,(QHI)
    LD (SHI),HL
    ; The record: ys = max(y0, R0), ye = min(y1, REND).
    LD HL,(EDGEP)
    PUSH HL
    LD HL,(EY0)
    LD DE,(R0)
    CALL cmp_s16
    LD HL,(EY0)
    JR NC,ae_ys
    LD HL,(R0)
ae_ys:
    LD (KROW),HL
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD HL,(EY1)
    LD DE,(REND)
    CALL cmp_s16
    LD HL,(EY1)
    JR C,ae_ye
    LD HL,(REND)
ae_ye:
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    ; x at ys = x0 x 65536 + (ys - y0) x slope; |k x slope| fits 32 bits.
    LD HL,(KROW)
    LD DE,(EY0)
    OR A
    SBC HL,DE
    LD (KROW),HL          ; k = ys - y0, 0 <= k < dy
    LD B,H
    LD C,L
    LD DE,(SLO)
    CALL umul16           ; DE:HL = k x slope low
    PUSH HL
    PUSH DE
    LD BC,(KROW)
    LD DE,(SHI)
    CALL umul16           ; HL = low word of k x slope high
    POP DE
    ADD HL,DE
    EX DE,HL              ; DE = high word of k x |slope|
    POP HL                ; HL = its low word
    LD A,(SGN)
    RLA
    CALL C,neg32
    ; + x0 in the high word
    PUSH HL
    LD HL,(EX0)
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
    LD HL,(SLO)           ; DE:HL = |slope| (high:low), as neg32 takes it
    LD DE,(SHI)
    LD A,(SGN)
    RLA
    CALL C,neg32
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
    LD (EDGEP),HL
    LD HL,NEDGE
    INC (HL)
    RET

; raster: each band row: the two edges the row crosses give the span
; [left, right), clipped to the screen and filled with the face's colour.
raster:
    LD A,(NEDGE)
    OR A
    RET Z
    LD HL,(R0)
    LD (YROW),HL
ra_row:
    XOR A
    LD (NACT),A
    LD HL,EDGES
    LD A,(NEDGE)
    LD B,A
ra_edge:
    PUSH BC
    PUSH HL
    ; active when ys <= y < ye (small positive numbers: unsigned compares)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD HL,(YROW)
    OR A
    SBC HL,DE
    POP HL
    JR C,ra_skip
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD HL,(YROW)
    OR A
    SBC HL,DE
    POP HL
    JR NC,ra_skip
    ; HL = the x field: its integer part is the high word
    PUSH HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,(NACT)
    OR A
    JR NZ,ra_second
    LD (XA),DE
    JR ra_counted
ra_second:
    LD (XB),DE
ra_counted:
    INC A
    LD (NACT),A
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
ra_skip:
    POP HL
    LD DE,12
    ADD HL,DE
    POP BC
    DJNZ ra_edge
    LD A,(NACT)
    CP 2
    CALL Z,span
    LD HL,(YROW)
    INC HL
    LD (YROW),HL
    LD DE,(REND)
    OR A
    SBC HL,DE
    JP C,ra_row
    RET

; span: fill row YROW from min(XA,XB) to max(XA,XB), clipped to 0..320.
span:
    LD HL,(XA)
    LD DE,(XB)
    CALL cmp_s16          ; CF = XA < XB
    LD HL,(XA)
    LD DE,(XB)
    JR C,sp_ordered
    EX DE,HL
sp_ordered:
    ; HL = left, DE = right
    LD (XR),DE
    BIT 7,H
    JR Z,sp_left_ok
    LD HL,0
sp_left_ok:
    LD (XL),HL
    LD HL,(XR)
    LD DE,320
    CALL cmp_s16          ; CF = right < 320
    JR C,sp_right_ok
    LD HL,320
    LD (XR),HL
sp_right_ok:
    LD HL,(XR)
    LD DE,(XL)
    CALL cmp_s16          ; CF = right < left: nothing on screen
    RET C
    LD HL,(XR)
    LD DE,(XL)
    OR A
    SBC HL,DE
    RET Z
    PUSH HL               ; the span's length
    LD HL,(YROW)
    LD DE,(R0)
    OR A
    SBC HL,DE
    LD A,L
    CALL row_offset
    LD DE,(XL)
    ADD HL,DE
    LD DE,BAND
    ADD HL,DE
    POP BC
    LD A,(COLOUR)
    JP fill

; muldiv: HL = HL x DE / BC, signed, toward zero (|result| < 32768).
muldiv:
    LD (MDB),BC
    LD A,H
    XOR D
    LD (MDS),A
    BIT 7,H
    CALL NZ,neg_hl
    BIT 7,D
    JR Z,md_d
    EX DE,HL
    CALL neg_hl
    EX DE,HL
md_d:
    LD B,H
    LD C,L
    CALL umul16           ; DE:HL = |a| x |b|
    PUSH DE
    PUSH HL
    LD HL,(MDB)
    LD A,(MDS)
    XOR H
    LD (MDS),A
    BIT 7,H
    CALL NZ,neg_hl
    LD B,H
    LD C,L
    POP DE                ; DE = low
    POP HL                ; HL = high
    CALL div3216
    EX DE,HL
    LD A,(MDS)
    RLA
    RET NC
    JP neg_hl

; q14mul: HL = (HL x DE) >> 14, signed.
q14mul:
    CALL smul16
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D
    EX DE,HL
    RET

; smul16: DE:HL = HL x DE, signed.
smul16:
    LD A,H
    XOR D
    PUSH AF
    BIT 7,H
    CALL NZ,neg_hl
    BIT 7,D
    JR Z,sm_d
    EX DE,HL
    CALL neg_hl
    EX DE,HL
sm_d:
    LD B,H
    LD C,L
    CALL umul16
    POP AF
    RLA
    RET NC
    JP neg32

; umul16: DE:HL = BC x DE, unsigned.
umul16:
    LD HL,0
    LD A,16
um_loop:
    ADD HL,HL
    RL E
    RL D
    JR NC,um_next
    ADD HL,BC
    JR NC,um_next
    INC DE
um_next:
    DEC A
    JR NZ,um_loop
    RET

; udiv32: (HL:DE) / BC, unsigned: QHI = the quotient's high word, DE its low
; word, HL the remainder.
udiv32:
    PUSH DE
    EX DE,HL
    LD HL,0
    CALL div3216
    LD (QHI),DE
    POP DE
    JP div3216

; div3216: (HL:DE) / BC with HL < BC: DE = the quotient, HL = the remainder.
div3216:
    LD A,16
dv_loop:
    EX DE,HL
    ADD HL,HL
    EX DE,HL
    ADC HL,HL
    JR C,dv_sub
    OR A
    SBC HL,BC
    JR NC,dv_set
    ADD HL,BC
    DEC A
    JR NZ,dv_loop
    RET
dv_sub:
    OR A
    SBC HL,BC
dv_set:
    INC E
    DEC A
    JR NZ,dv_loop
    RET

; neg_hl: HL = -HL. Clobbers A.
neg_hl:
    LD A,H
    CPL
    LD H,A
    LD A,L
    CPL
    LD L,A
    INC HL
    RET

; neg32: DE:HL = -DE:HL. Clobbers A.
neg32:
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

; cmp_s16: CF = HL < DE, signed. Clobbers A, HL.
cmp_s16:
    LD A,H
    XOR D
    JP M,cmp_diff
    OR A
    SBC HL,DE
    RET
cmp_diff:
    LD A,H
    RLA
    RET

    INCLUDE "sine.inc"
