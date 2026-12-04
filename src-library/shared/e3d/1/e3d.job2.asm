; ===========================================================================
; e3d.job2.asm -- the 3D engine's side job for W3D v2 levels: one band
;
; What it is:  the half of the engine that runs on each compute unit for a
;              level compiled from a Quake-style map (hc world level.map):
;              convex cells joined by portals at any angle, faces on any
;              plane with textures, lightmaps and a colormap. A request
;              carries the eye, the cell it stands in and the unit's band of
;              the 320x240 frame; the job draws the band into its own memory
;              at 0xC000 and parks until the next request. The level is in
;              the level store (identity bit 19), which the job shows in its
;              slots 1 and 2 through its window ports; its arithmetic is the
;              math port's (bit 18) when the request says so, else its own.
;              It does exactly what Hc2000.Asm.E3dLook.E3dUnitModel does (doc
;              spec-units), byte for byte.
; Builds:      nothing on its own: E3D_CODE (e3d.inc) assembles it in place
;              with PHASE 0, so its image is the bytes from e3d_job2_image to
;              e3d_job2_end; its labels start e4j_ / E4J_.
; Runs on:     a compute unit (side Z80) of the X5 expansion with the level
;              store and the math port; the main loads the image at 0x0000.
; Interface:   the request frame (73 bytes, side job ABI v2): [9] = 0xE4,
;              [10..15] the eye x, y, z (s16), [16] the band's number (MAIL
;              SEND SET writes each unit's ordinal there), [17] the rows of a
;              band (15 or 30), [18] flags (bit 0: clear the band to colour 0
;              first; bit 1 textures; bit 2 the unit's math port does the
;              arithmetic; bit 3 the X2's span engine draws: the job writes
;              the band's span program at 0xC000 instead of its pixels,
;              see ExpansionX2SpanProgram; bit 4 the share round: the
;              frame's caches for the corners, faces and portals whose number
;              is the ordinal [16] mod 16, nothing drawn; bit 5 the draw round
;              with the frame's caches copied from store page [23], where the
;              main gathered them, doc spec-sharing; bit 6 even bands: the
;              band's first row is entry [16] of the table at [24..40], doc
;              spec-bands; bit 7 the unit's cycle counter measures the band),
;              [19] yaw (256 a turn, 0 looks along +z, 64 along +x), [20]
;              pitch (signed, up positive), [21] the eye's cell, [22] the
;              level's first store page, [23] the share page. No reply; a
;              wrong job id halts the unit.
; Memory:      0x0000 the job and its tables; 0x2500 the frame's portals;
;              0x2B00 the window of the cell being drawn; 0x3000 its
;              variables; 0x3200 the frame's faces; 0x4000 (slot 1) the
;              window on a cell's block, a texture or a lightmap; 0x8000
;              (slot 2) the band's walk through the cells (the unit's own
;              RAM; the colormap's window while a textured face is drawn);
;              0xA000 its corners for the frame (in slot 2's own RAM); 0xC000
;              the band (or, with the X2's span engine, its span program),
;              the polygon buffers at 0xF900 and the stack (slot 3, below
;              the math port's result window at 0xFFF8).
; The walk:    each cell the band can see is entered once (step 7a): first a
;              depth-first walk from the eye's cell through the portals the
;              eye looks through orders the cells so that each comes after
;              those that lead into it; then each in turn takes the union of
;              the windows its portals gave it (any number of spans a row),
;              draws its faces in it and gives its portals' windows on.
;              Last (step 7b), the cells' detail (stairs, pillars, rails: in
;              a cell, not on its boundary), the cells far from the eye first,
;              each cell's back to front by its own BSP, in its window, over
;              its walls and what its portals showed.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine step 4.
; ===========================================================================

E4J_ID     EQU 0xE4
E4J_W1     EQU 0x4000     ; slot 1: a cell's block, a texture, a lightmap
E4J_W2     EQU 0x8000     ; slot 2: the walk's pool (own RAM), or the colormap while a textured face is drawn
E4J_PORT1  EQU 0x37       ; slot 1's window port (B:A the store page)
E4J_PORT2  EQU 0x57       ; slot 2's
E4J_BAND   EQU 0xC000     ; the band: row r at E4J_BAND + 320 r (15 rows: sixteen units)
E4J_CHEAD  EQU 0x8000     ; per cell (its number): u16 its waiting window's row heads (0: none)
E4J_CSTATE EQU 0x8200     ; per cell: the walk's mark (0 not reached, 1 on its path, 2 finished)
E4J_ORDER  EQU 0x8300     ; the cells the walk finished, in that order
E4J_DFS    EQU 0x8400     ; the walk's stack: 12 bytes a cell
E4J_CDRAWN EQU 0x8400     ; after the walk: per cell, u16 the row heads of the window it was drawn in
E4J_DREC   EQU 0x8600     ; the detail being drawn: u16 each detail face's record (slot 1)
E4J_HEAP   EQU 0x9000     ; row-head blocks (2 bytes a row) and spans (lo, hi, next: 6 bytes)
E4J_HEAPEND EQU 0xA000
E4J_LWC    EQU 0x2B00     ; the window of the cell being drawn: spans a row (48 rows)
E4J_LWO    EQU 0x2B30     ; u16 where each row's spans start
E4J_LWD    EQU 0x2B90     ; the spans: lo, hi (u16 each), 284 of them
E4J_LWEND  EQU 0x3000
E4J_SPANS  EQU 0xC000     ; with the X2's span engine: the band's span program, up to E4J_SPANEND
E4J_SPANEND EQU 0xF900
E4J_PA     EQU 0xF900     ; clip buffers: 40 points of 8 bytes each
E4J_PB     EQU 0xFA40
E4J_SCR    EQU 0xFB80     ; projected points: x, y (s16, 16ths of a pixel), 40 of them
E4J_RMIN   EQU 0xFC20     ; a band row's leftmost and rightmost crossing (s16), 48 rows
E4J_RMAX   EQU 0xFC80
E4J_PLO    EQU 0xFCE0     ; a band row's first pixel and the one after its last (u16), 48 rows
E4J_PHI    EQU 0xFD40     ; (the stack below 0xFFF0 down to 0xFDA0)
E4J_GC     EQU 0xA000     ; the frame's corners (slot 2's own RAM), by their number in the level (at most 640), 12 bytes each:
                          ; x, y, z (s16, camera space, quarter units), its projection x, y (16ths of a
                          ; pixel, saturated; x 0x8000 behind the near plane), seen (0: not yet), its
                          ; outcode against the five clip planes (bit n: outside plane n)
E4J_GC_PX  EQU 6
E4J_GC_PY  EQU 8
E4J_GC_SEEN EQU 10
E4J_GC_CLIP EQU 11
E4J_STACK  EQU 0xFFF0
E4J_NEAR   EQU 4          ; the near plane: one unit (quarter units)
E4J_STEP   EQU 16         ; exact texture places every 16 pixels
E4J_FACEHDR EQU 38        ; a face record's bytes before its corners
E4J_PORTHDR EQU 10        ; a portal record's

; A point in the clip buffers: x, y, z (s16), the edge it lies on (KA, KB: a
; corner number, or 0xFF none; KA = KB for a corner).
E4J_PT_X   EQU 0
E4J_PT_Y   EQU 2
E4J_PT_Z   EQU 4
E4J_PT_KA  EQU 6
E4J_PT_KB  EQU 7

; Variables.
E4J_V      EQU 0x3000
E4J_RX     EQU E4J_V+0    ; the request (73)
E4J_EX     EQU E4J_V+80   ; the eye x, y, z (s16), in this order
E4J_EY     EQU E4J_V+82
E4J_EZ     EQU E4J_V+84
E4J_YAW    EQU E4J_V+86
E4J_PITCH  EQU E4J_V+87
E4J_CELL0  EQU E4J_V+88
E4J_FLAGS  EQU E4J_V+89
E4J_BASE   EQU E4J_V+90   ; the level's first store page
E4J_ROWS   EQU E4J_V+91
E4J_R0     EQU E4J_V+92   ; u16 the band's first row
E4J_MATHON EQU E4J_V+94
E4J_RIGHT  EQU E4J_V+96   ; Q14 the camera's axes, x, y, z each
E4J_UP     EQU E4J_V+102
E4J_FWD    EQU E4J_V+108
E4J_CMAP   EQU E4J_V+114  ; the colormap's store page
E4J_TEX0   EQU E4J_V+115  ; the first texture's
E4J_CTAB   EQU E4J_V+116  ; u16 the cell table's offset on the level's first page
E4J_BPAGE  EQU E4J_V+122  ; this cell's block: its store page
E4J_CORN   EQU E4J_V+123  ; u16 its corner 0 (in slot 1)
E4J_REC    EQU E4J_V+130  ; u16 the record being drawn (slot 1)
E4J_LEFT   EQU E4J_V+132  ; faces or portals left in this cell
E4J_NPTS   EQU E4J_V+133  ; points in the clip buffer
E4J_SIDE   EQU E4J_V+134  ; s32 n . eye - (d << 14)
E4J_T1     EQU E4J_V+138  ; s32 scratch
E4J_T2     EQU E4J_V+142
E4J_T3     EQU E4J_V+146
E4J_DSIGN  EQU E4J_V+150
E4J_QSIGN  EQU E4J_V+151
E4J_PLANE  EQU E4J_V+152  ; the clip plane being worked
E4J_SRC    EQU E4J_V+153  ; u16 the clip's source buffer
E4J_DST    EQU E4J_V+155  ; u16 its destination
E4J_NOUT   EQU E4J_V+157
E4J_DP     EQU E4J_V+158  ; s32 a point's distance from the plane
E4J_DQ     EQU E4J_V+162  ; s32 the next one's
E4J_PP     EQU E4J_V+166  ; u16 the point p
E4J_PQ     EQU E4J_V+168  ; u16 the point q
E4J_CA     EQU E4J_V+170  ; u16 the crossing's first end
E4J_CB     EQU E4J_V+172  ; u16 its second end
E4J_DA     EQU E4J_V+174  ; s16 its distances, halved to fit
E4J_DEN    EQU E4J_V+176  ; s16
E4J_KA     EQU E4J_V+178  ; the crossing's edge
E4J_KB     EQU E4J_V+179
E4J_TOPX   EQU E4J_V+180  ; an edge: its top x, y and its bottom's
E4J_TOPY   EQU E4J_V+182
E4J_BOTX   EQU E4J_V+184
E4J_BOTY   EQU E4J_V+186
E4J_DX     EQU E4J_V+188
E4J_DY     EQU E4J_V+190
E4J_RF     EQU E4J_V+192  ; u16 the first band row an edge crosses (band-relative)
E4J_RE     EQU E4J_V+194  ; u16 the row after its last
E4J_QX     EQU E4J_V+196  ; s16 the crossing's x, its remainder, the steps a row
E4J_QR     EQU E4J_V+198
E4J_SQ     EQU E4J_V+200
E4J_SR     EQU E4J_V+202
E4J_ANY    EQU E4J_V+204
E4J_FLAT   EQU E4J_V+205
; the face being textured (see e4j_setup)
E4J_NCX    EQU E4J_V+208  ; Q14 its normal in camera space
E4J_NCY    EQU E4J_V+210
E4J_NCZ    EQU E4J_V+212
E4J_DC     EQU E4J_V+214  ; s16 d - n . eye
E4J_SHIFT  EQU E4J_V+216
E4J_CZ     EQU E4J_V+218  ; s32 5 dc 2^(23 - shift)
E4J_AUX    EQU E4J_V+222  ; the u axis's gradient: x, y (s16), z (s32)
E4J_AUY    EQU E4J_V+224
E4J_AUZ    EQU E4J_V+226
E4J_AVX    EQU E4J_V+230  ; the v axis's
E4J_AVY    EQU E4J_V+232
E4J_AVZ    EQU E4J_V+234
E4J_KU     EQU E4J_V+238  ; s32 the texture at the eye's foot (8.8)
E4J_KV     EQU E4J_V+242
E4J_TPAGE  EQU E4J_V+246  ; the face's texture page
E4J_LPAGE  EQU E4J_V+247  ; its lightmap's page
E4J_LOFF   EQU E4J_V+248  ; u16 its lightmap's offset (slot 1)
E4J_LW     EQU E4J_V+250
E4J_LH     EQU E4J_V+251
E4J_LU0    EQU E4J_V+252  ; s16 its first sample's u, v (16-texel steps)
E4J_LV0    EQU E4J_V+254
E4J_SKY    EQU E4J_V+256
E4J_ROW    EQU E4J_V+257  ; the band row being drawn (band-relative)
E4J_Y2     EQU E4J_V+258  ; s16 239 - 2 row
E4J_NROW   EQU E4J_V+260  ; s32 ncy y2 + 320 ncz
E4J_N      EQU E4J_V+264  ; s32 N at the exact point, shifted left by 16 - shift
E4J_NSTEP  EQU E4J_V+268  ; s32 32 ncx, shifted the same
E4J_AU     EQU E4J_V+272  ; s32 the u gradient at the exact point
E4J_AV     EQU E4J_V+276
E4J_ASU    EQU E4J_V+280  ; s32 32 aux
E4J_ASV    EQU E4J_V+284
E4J_U0     EQU E4J_V+288  ; u16 the segment's start: u, v (8.8), level (8.8)
E4J_V0     EQU E4J_V+290
E4J_L0     EQU E4J_V+292
E4J_U1     EQU E4J_V+294  ; its end
E4J_V1     EQU E4J_V+296
E4J_L1     EQU E4J_V+298
E4J_SX     EQU E4J_V+300  ; u16 the segment's first pixel
E4J_EXR    EQU E4J_V+302  ; u16 its end (the next exact point)
E4J_X0     EQU E4J_V+304  ; u16 the pixels drawn: from
E4J_X1     EQU E4J_V+306  ; to (not included)
E4J_SPEND  EQU E4J_V+308  ; u16 the face's span end on this row
E4J_DU     EQU E4J_V+310
E4J_DV     EQU E4J_V+312
E4J_DL     EQU E4J_V+314
E4J_UF     EQU E4J_V+316  ; s32 the exact point's u, unwrapped (8.8)
E4J_VF     EQU E4J_V+320
E4J_Z8     EQU E4J_V+324
E4J_SPSAVE EQU E4J_V+326
E4J_LIGHT  EQU E4J_V+328
E4J_SI     EQU E4J_V+330  ; a lightmap position: sample, fraction (s, then t)
E4J_FS     EQU E4J_V+331
E4J_TI     EQU E4J_V+332
E4J_FT     EQU E4J_V+333
E4J_LTOP   EQU E4J_V+334
E4J_X2     EQU E4J_V+336  ; s16 the exact point's doubled x
E4J_MOST   EQU E4J_V+338  ; s32 the largest |N| over the face's corners
E4J_DVEC   EQU E4J_V+342  ; a corner less the eye: x, y, z (s16)
E4J_BOXL   EQU E4J_V+348  ; this visit's window as a box: 16 lo + 8, 16 hi + 8 (the leftmost and
E4J_BOXR   EQU E4J_V+350  ; rightmost of its rows), 16 top + 8, 16 bottom + 8 (its first and
E4J_BOXT   EQU E4J_V+352  ; last rows with pixels, absolute)
E4J_BOXB   EQU E4J_V+354
E4J_CODE   EQU E4J_V+356  ; the corners' outcodes, and-ed
E4J_PROJK  EQU E4J_V+357  ; the corner being projected
E4J_BOXF   EQU E4J_V+358  ; the window's first and last rows with pixels (band rows)
E4J_BOXE   EQU E4J_V+359
E4J_IDS    EQU E4J_V+360  ; u16 this cell's corner numbers (slot 1)
E4J_NGC    EQU E4J_V+362  ; u16 the level's corners
E4J_OR     EQU E4J_V+364  ; a polygon's corners' clip outcodes, or-ed and and-ed
E4J_AND    EQU E4J_V+365
E4J_FTAB   EQU E4J_V+366  ; u16 the cells' first faces (on the level's first page)
E4J_FACE0  EQU E4J_V+368  ; u16 this cell's first face, and the face being drawn (numbers in the level)
E4J_FK     EQU E4J_V+370
E4J_WL     EQU E4J_V+372  ; this visit's window as a box in pixels and rows: its leftmost lo, rightmost
E4J_WR     EQU E4J_V+374  ; hi, first and last rows with pixels (absolute)
E4J_RT     EQU E4J_V+376
E4J_RB     EQU E4J_V+378
E4J_FC     EQU 0x3200     ; the frame's faces, by their number in the level (at most 600), 6 bytes each:
                          ; flags (bit 0 seen, 1 it looks at the eye, 2 a corner behind the near plane),
                          ; its corners' box: x from, to (half pixels + 1), rows from, to (+ 1)
E4J_NFC    EQU 560
E4J_PC     EQU 0x2500     ; the frame's portals, by their number in the level (at most 256), 6 bytes each:
                          ; flags (bit 0 seen, 1 the eye is behind it, 2 a corner behind the near plane, 3
                          ; the eye stands in its opening), its corners' box as a face's
E4J_NPC    EQU 256
E4J_PR0    EQU E4J_V+380  ; the polygon's band rows: from, to (band-relative; PLO/PHI hold only these)
E4J_PR1    EQU E4J_V+381
E4J_FBX    EQU E4J_V+382  ; a face's corners' box being found: x from, to; y from, to (s16; e4j_corner
E4J_FBY    EQU E4J_V+386  ; uses T1 and T2)
E4J_PTAB   EQU E4J_V+390  ; u16 the cells' first portals (on the level's first page)
E4J_PK     EQU E4J_V+392  ; u16 the portal being drawn (its number in the level)
E4J_LU0F   EQU E4J_V+394  ; s32 the lightmap's first sample's u, v in 8.8 texels (LU0 << 12, LV0 << 12)
E4J_LV0F   EQU E4J_V+398
E4J_Z4     EQU E4J_V+402  ; s32 4 z of the corner being coded
E4J_NORD   EQU E4J_V+406  ; cells in ORDER
E4J_HEAPP  EQU E4J_V+407  ; u16 the heap's next free byte
E4J_DFSP   EQU E4J_V+409  ; u16 the walk's stack top
E4J_TCELL  EQU E4J_V+411  ; the cell a span goes to
E4J_SPN    EQU E4J_V+412  ; u16 the row's next span (the window being drawn)
E4J_SPC    EQU E4J_V+414  ; spans left on the row
E4J_PLX    EQU E4J_V+415  ; u16 the polygon's lo and hi on the row
E4J_PHX    EQU E4J_V+417
E4J_NCELLS EQU E4J_V+419  ; the level's cells
E4J_CUR    EQU E4J_V+420  ; the cell being walked or drawn
E4J_ORDI   EQU E4J_V+421  ; the place in ORDER being drawn
E4J_PRTAB  EQU E4J_V+422  ; u16 the cells' first portal records (on the level's first page)
E4J_DREW   EQU E4J_V+424  ; a cell drawn on this pass
E4J_IVL    EQU E4J_V+425  ; u16 a span being given on: lo, hi
E4J_IVH    EQU E4J_V+427
E4J_NODEAT EQU E4J_V+429  ; u16 the cell's detail nodes (slot 1)
E4J_DFACE0 EQU E4J_V+431  ; u16 its first detail face's number in the level
E4J_SPP    EQU E4J_V+433  ; u16 with the X2's span engine: where the span program's next record goes
E4J_SPK    EQU E4J_V+435  ; the span record being written (SPAN or TSPAN)
E4J_SHGC   EQU 0x0000     ; the share page (doc spec-sharing): the corners, 12 bytes each, at most 640
E4J_SHFC   EQU 0x1E00     ; the faces, 6 bytes each, 560
E4J_SHPC   EQU 0x2C00     ; the portals, 6 bytes each, 256
E4J_SHCOST EQU 0x3800     ; the share page: what each band cost, 4 bytes each (step 11)
E4J_FSA    EQU 0xC000     ; the share round: per face, NCX..DC (8) and AUX..AVZ (16), gathered to SharePage-1
E4J_FSB    EQU 0x8000     ; the share round: per face, SHIFT+CZ (6, things) and KU+KV (8), gathered to SharePage-2
    IF E3D_THINGS
E4J_FSBSZ  EQU 14
    ELSE
E4J_FSBSZ  EQU 8
    ENDIF
E4J_SHCELL EQU E4J_V+436  ; the share round: the cell being gone through
E4J_SHPORT EQU E4J_V+437  ; and its portals
E4J_CNTF   EQU E4J_V+438  ; u16 the faces the band went through (its cost, doc spec-bands)
E4J_COSTS  EQU E4J_V+440  ; at 4 x its ordinal: u32 the T-states it ran (the cycle counter), else u16 the faces it
                          ; went through and u16 its span program's bytes (64)
E4J_PREC   EQU E4J_V+504  ; u16 this cell's first portal record (in slot 1)
    IF E3D_THINGS
E4J_YBM    EQU E4J_V+506  ; s16 16 RF + 8 (edge bottom y at or below it crosses no band row)
E4J_YTM    EQU E4J_V+508  ; s16 16 RE - 7 (edge top y at or above it crosses no band row)
E4J_GCOK   EQU E4J_V+510  ; 1 when phase 1b already loaded GC into this unit's RAM
E4J_QOUT   EQU E4J_V+511  ; e4j_clip: next point's outside flag
    ENDIF

e3d_job2_image:
    PHASE 0x0000
; The skeleton (side job ABI v2): read the frame, run, park until the next.
e4j_entry:
    DI
    LD SP,E4J_STACK
e4j_receive:
    LD BC,0x74FD
    IN A,(C)
    AND 1
    JP Z,e4j_bad
    LD A,4                ; RX_REWIND
    OUT (C),A
    LD HL,E4J_RX
    LD E,73
    LD BC,0x75FD
e4j_read:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,e4j_read
    LD BC,0x74FD
    LD A,5                ; RX_CLEAR
    OUT (C),A
    CALL e4j_run
    LD BC,0x74FD
    LD A,6                ; WAIT: park until the next frame
    OUT (C),A
    JP e4j_receive
e4j_bad:
    HALT
    JP e4j_bad

e4j_run:
    ; the cycle counter's point (step 12): what the band costs runs from here
    ; (a machine without the counter takes no notice)
    LD BC,0x001B
    OUT (C),A
    LD A,(E4J_RX+9)
    CP E4J_ID
    JP NZ,e4j_bad
    LD HL,E4J_RX+10
    LD DE,E4J_EX
    LD BC,6
    LDIR
    LD A,(E4J_RX+17)
    LD (E4J_ROWS),A
    ; the band's first row: its number x its rows
    LD A,(E4J_RX+17)
    LD E,A
    LD D,0
    LD A,(E4J_RX+16)
    LD HL,0
    OR A
    JR Z,e4j_r0_done
    LD B,A
e4j_first_row:
    ADD HL,DE
    DJNZ e4j_first_row
e4j_r0_done:
    LD (E4J_R0),HL
    LD A,(E4J_RX+18)
    LD (E4J_FLAGS),A
    ; even bands (flags bit 6, doc spec-bands): the band's first row and rows
    ; from the table at [24], the next band's first row its end
    AND 64
    JR Z,e4j_r0_kept
    LD A,(E4J_RX+16)
    LD E,A
    LD D,0
    LD HL,E4J_RX+24
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD A,(HL)
    SUB E
    LD (E4J_ROWS),A
    LD L,E
    LD H,0
    LD (E4J_R0),HL
e4j_r0_kept:
    LD HL,0
    LD (E4J_CNTF),HL      ; the band's cost, counted as it goes
    LD HL,E4J_SPANS+8
    LD (E4J_SPP),HL       ; a span program starts after its header
    IF E3D_THINGS == 0
    LD A,(E4J_FLAGS)
    AND 4
    LD (E4J_MATHON),A
    ; the arithmetic: the math port's or the job's own, chosen here once
    LD HL,e4j_muls_hw
    LD DE,e4j_mulu_hw
    LD BC,e4j_divs_hw
    JR NZ,e4j_run_port
    LD HL,e4j_muls_sw
    LD DE,e4j_mulu_hl
    LD BC,e4j_divs_sw
e4j_run_port:
    LD (e4j_muls+1),HL
    LD (e4j_mulu+1),DE
    LD (e4j_divs+1),BC
    ENDIF
    LD A,(E4J_RX+19)
    LD (E4J_YAW),A
    LD A,(E4J_RX+20)
    LD (E4J_PITCH),A
    LD A,(E4J_RX+21)
    LD (E4J_CELL0),A
    LD A,(E4J_RX+22)
    LD (E4J_BASE),A
    ; the level's directory (its first page): the colormap, the textures, the cell table
    CALL e4j_map_page0
    LD A,(E4J_BASE)
    LD HL,E4J_W1+4
    ADD A,(HL)
    LD (E4J_CMAP),A
    INC HL
    LD A,(E4J_BASE)
    ADD A,(HL)
    LD (E4J_TEX0),A
    LD HL,(E4J_W1+8)
    LD (E4J_CTAB),HL
    LD HL,(E4J_W1+12)
    LD (E4J_NGC),HL
    LD HL,(E4J_W1+14)
    LD (E4J_FTAB),HL
    LD HL,(E4J_W1+16)
    LD (E4J_PTAB),HL
    LD HL,(E4J_W1+18)
    LD (E4J_PRTAB),HL
    LD A,(E4J_W1+2)
    LD (E4J_NCELLS),A
    CALL e4j_slot2_own    ; slot 2: the walk's pool
    IF E3D_THINGS == 0
    LD A,(E4J_FLAGS)
    AND 9                 ; clear only when writing pixels (not a span program)
    DEC A
    CALL Z,e4j_clear_band
    ENDIF
    CALL e4j_camera
    IF E3D_THINGS
    LD A,(E4J_FLAGS)
    AND 16
    CALL Z,e4j_th_load    ; the frame's things (draw rounds only)
    ENDIF
    ; the draw round with the shared caches: the three from the share page
    IF E3D_THINGS
    LD A,(E4J_FLAGS)
    AND 48
    CP 32
    JR NZ,e4j_not_drawsh
    CALL e4j_load_caches
    JP e4j_caches_ready
e4j_not_drawsh:
    CP 48
    JR NZ,e4j_caches_clear
    CALL e4j_load_gc      ; phase 1b: shared corners already gathered; clear this unit's PC & FC only
    LD A,1
    LD (E4J_GCOK),A
    LD A,(E4J_RX+16)
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL             ; 6 * ordinal
    PUSH HL
    LD DE,E4J_PC
    ADD HL,DE
    LD BC,E4J_NPC/16
    LD DE,6*16
    CALL e4j_clear_stride
    POP HL
    LD DE,E4J_FC
    ADD HL,DE
    LD BC,E4J_NFC/16
    LD DE,6*16
    CALL e4j_clear_stride
    JP e4j_share
e4j_caches_clear:
    XOR A
    LD (E4J_GCOK),A
    LD A,(E4J_FLAGS)
    AND 16
    JR Z,e4j_cc_all
    ; phase 1a: clear only this unit's corners (ordinal mod 16)
    LD A,(E4J_RX+16)
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    ADD HL,HL             ; 12 * ordinal
    LD DE,E4J_GC+E4J_GC_SEEN
    ADD HL,DE
    LD BC,640/16
    LD DE,12*16
    CALL e4j_clear_stride
    JP e4j_share
e4j_cc_all:
    ; single-round: no corner, portal or face seen yet
    LD HL,E4J_GC+E4J_GC_SEEN
    LD BC,(E4J_NGC)
    LD DE,12
    CALL e4j_clear_stride
    LD HL,E4J_PC
    LD BC,E4J_NPC
    LD DE,6
    CALL e4j_clear_stride
    LD HL,E4J_FC
    LD BC,E4J_NFC
    CALL e4j_clear_stride
    JR e4j_caches_ready
    ELSE
    LD A,(E4J_FLAGS)
    AND 32
    JR Z,e4j_caches_clear
    CALL e4j_load_caches
    JP e4j_caches_ready
e4j_caches_clear:
    ; no corner seen yet this frame
    LD HL,E4J_GC+E4J_GC_SEEN
    LD BC,(E4J_NGC)
    LD DE,12
    CALL e4j_clear_stride
    LD HL,E4J_PC
    LD BC,E4J_NPC
    LD DE,6
    CALL e4j_clear_stride
    LD HL,E4J_FC
    LD BC,E4J_NFC
    CALL e4j_clear_stride
    ; the share round: this unit's part of the caches, nothing drawn
    LD A,(E4J_FLAGS)
    AND 16
    JP NZ,e4j_share
    JR e4j_caches_ready
    ENDIF
e4j_clear_stride:
    LD A,B
    OR C
    RET Z
    LD (HL),0
    ADD HL,DE
    DEC BC
    JR e4j_clear_stride
e4j_caches_ready:
    ; the walk: the cells the band can reach, in order
    CALL e4j_walk
    ; no cell drawn yet (CDRAWN: the walk's stack is done with)
    LD A,(E4J_NCELLS)
    LD B,A
    LD HL,E4J_CDRAWN
e4j_cd_clear:
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    DJNZ e4j_cd_clear
    ; the eye's cell: every row whole
    LD A,(E4J_CELL0)
    LD (E4J_TCELL),A
    XOR A
e4j_win0:
    LD (E4J_ROW),A
    LD HL,0
    LD DE,320
    CALL e4j_add_iv
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_ROW)
    INC A
    CP B
    JR C,e4j_win0
    CALL e4j_draw_cells
    IF E3D_THINGS
    CALL e4j_th_weapon    ; the weapon in view, over everything
    ENDIF
    LD A,(E4J_FLAGS)
    AND 8
    RET Z
; e4j_span_end: the span program's END and its header: its length, the band's
; first row and rows, yaw and pitch, the colormap's page.
e4j_span_end:
    LD HL,(E4J_SPP)
    LD (HL),0             ; END
    INC HL
    LD DE,E4J_SPANS
    OR A
    SBC HL,DE
    LD (E4J_SPANS),HL     ; the length
    LD A,(E4J_R0)
    LD (E4J_SPANS+2),A
    LD A,(E4J_ROWS)
    LD (E4J_SPANS+3),A
    LD A,(E4J_YAW)
    LD (E4J_SPANS+4),A
    LD A,(E4J_PITCH)
    LD (E4J_SPANS+5),A
    LD A,(E4J_CMAP)
    LD (E4J_SPANS+6),A
    XOR A
    LD (E4J_SPANS+7),A
    ; what the band cost (doc spec-bands), at E4J_COSTS + 4 x the ordinal for
    ; the main: with the cycle counter (flags bit 7) the T-states it ran (32
    ; bits, from 0x1B, 0x3B, 0x5B, 0x7B); else the faces it went through and its
    ; span program's bytes
    LD A,(E4J_RX+16)
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,E4J_COSTS
    ADD HL,DE
    LD A,(E4J_FLAGS)
    RLA
    JR NC,e4j_ct_counts
    LD BC,0x041B
e4j_ct_byte:
    IN A,(C)
    LD (HL),A
    INC HL
    LD A,C
    ADD A,0x20
    LD C,A
    DJNZ e4j_ct_byte
    RET
e4j_ct_counts:
    LD DE,(E4J_CNTF)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_SPANS)
    LD (HL),E
    INC HL
    LD (HL),D
    RET
; e4j_draw_cells: each cell with a window waiting, in the walk's order reversed
; (each after those that lead into it); again while a pass draws one (a window
; that came round a cycle of portals).
e4j_draw_cells:
    XOR A
    LD (E4J_DREW),A
    LD A,(E4J_NORD)
e4j_dc_next:
    OR A
    JR Z,e4j_dc_pass
    DEC A
    LD (E4J_ORDI),A
    LD L,A
    LD H,0
    LD DE,E4J_ORDER
    ADD HL,DE
    LD A,(HL)
    CALL e4j_cell
    JR C,e4j_dc_none
    LD A,1
    LD (E4J_DREW),A
e4j_dc_none:
    LD A,(E4J_ORDI)
    JR e4j_dc_next
e4j_dc_pass:
    LD A,(E4J_DREW)
    OR A
    JR NZ,e4j_draw_cells
; e4j_draw_detail: each drawn cell's detail, in the walk's finishing order (the
; cells far from the eye first: a cell's detail is in front of every cell beyond
; it), in the window the cell was drawn in.
e4j_draw_detail:
    XOR A
e4j_dd_next:
    LD (E4J_ORDI),A
    LD HL,E4J_NORD
    CP (HL)
    RET NC
    LD L,A
    LD H,0
    LD DE,E4J_ORDER
    ADD HL,DE
    LD A,(HL)
    CALL e4j_detail
    LD A,(E4J_ORDI)
    INC A
    JR e4j_dd_next

; e4j_detail: cell A's detail, when it has some and was drawn.
e4j_detail:
    LD (E4J_CUR),A
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_CDRAWN
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,D
    OR E
    RET Z                 ; not drawn
    PUSH DE
    LD A,(E4J_CUR)
    CALL e4j_wk_open      ; its block; REC on its first portal; LEFT its portals
    POP HL
    LD IX,(E4J_CORN)
    LD A,(IX-1)           ; its detail nodes
    OR A
    IF E3D_THINGS
    JP Z,e4j_th_nodetail  ; none: its things alone
    ELSE
    RET Z
    ENDIF
    PUSH AF
    CALL e4j_copy_window  ; the window it was drawn in, from its row heads at HL
    CALL e4j_window_box
    ; past its portals: the nodes, then the detail faces' records
e4j_dt_portals:
    LD A,(E4J_LEFT)
    OR A
    JR Z,e4j_dt_nodes
    DEC A
    LD (E4J_LEFT),A
    CALL e4j_next_portal
    JR e4j_dt_portals
e4j_dt_nodes:
    LD HL,(E4J_REC)
    LD (E4J_NODEAT),HL
    POP AF
    LD B,A
    LD DE,12
e4j_dt_skip:
    ADD HL,DE
    DJNZ e4j_dt_skip
    ; each detail face's record: as many as the nodes' runs reach
    PUSH HL
    LD IX,(E4J_NODEAT)
    LD IY,(E4J_CORN)
    LD B,(IY-1)
    LD C,0                ; the most first + count
e4j_dt_count:
    LD A,(IX+10)
    ADD A,(IX+11)
    CP C
    JR C,e4j_dt_less
    LD C,A
e4j_dt_less:
    LD DE,12
    ADD IX,DE
    DJNZ e4j_dt_count
    POP HL
    LD A,C
    OR A
    RET Z
    IF E3D_THINGS
    PUSH HL
    PUSH BC
    LD HL,(E4J_FACE0)
    LD IX,(E4J_CORN)
    LD E,(IX-3)
    LD D,0
    ADD HL,DE
    LD (E4J_DFACE0),HL
    CALL e4j_th_cell      ; its things, placed as the nodes are walked
    LD HL,(E4J_THMASK)
    LD A,H
    OR L
    LD HL,E4J_THMASK+2
    OR (HL)
    POP BC
    JR NZ,e4j_dt_build
    LD HL,(E4J_DFACE0)
    LD (E4J_FK),HL
    CALL e4j_fc_entry
    LD B,C
e4j_dt_chk:
    LD A,(IY+0)
    RRA
    JR NC,e4j_dt_build
    RRA
    JR NC,e4j_dt_chnext
    RRA
    JR C,e4j_dt_build
    PUSH BC
    CALL e4j_box_out
    POP BC
    JR NC,e4j_dt_build
e4j_dt_chnext:
    LD DE,6
    ADD IY,DE
    DJNZ e4j_dt_chk
    LD L,C
    LD H,0
    LD DE,(E4J_CNTF)
    ADD HL,DE
    LD (E4J_CNTF),HL
    POP HL
    RET
e4j_dt_build:
    POP HL
    LD B,C
    ELSE
    LD B,A
    ENDIF
    LD DE,E4J_DREC
e4j_dt_rec:
    EX DE,HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    EX DE,HL
    INC HL
    LD A,(HL)             ; its corners
    DEC HL
    PUSH DE
    LD E,A
    LD D,0
    ADD HL,DE
    LD DE,E4J_FACEHDR
    ADD HL,DE
    POP DE
    DJNZ e4j_dt_rec
    IF E3D_THINGS == 0
    ; its first detail face's number: the cell's first face's, past its boundary's
    LD HL,(E4J_FACE0)
    LD IX,(E4J_CORN)
    LD E,(IX-3)
    LD D,0
    ADD HL,DE
    LD (E4J_DFACE0),HL
    ENDIF
    XOR A
; e4j_dnode: node A of the cell's detail BSP (0xFF none): the side of its plane
; the eye is not on, its faces, then the side the eye is on.
e4j_dnode:
    CP 0xFF
    IF E3D_THINGS
    JP Z,e4j_th_leaf      ; a leaf: the things that came down to it
    ELSE
    RET Z
    ENDIF
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 A
    LD DE,(E4J_NODEAT)
    ADD HL,DE
    PUSH HL
    CALL e4j_plane_side
    POP IX
    ; in front: SIDE > 0
    LD HL,(E4J_SIDE+2)
    LD C,0
    BIT 7,H
    JR NZ,e4j_dn_side
    LD A,H
    OR L
    LD HL,(E4J_SIDE)
    OR H
    OR L
    JR Z,e4j_dn_side
    INC C
e4j_dn_side:
    IF E3D_THINGS
    ; the things on the far side go down first, those on the near side after
    CALL e4j_th_split     ; THF in front of the plane, THB the others
    LD A,C
    OR A
    LD HL,E4J_THB         ; the eye in front: the far side is behind
    JR NZ,e4j_dn_tfar
    LD HL,E4J_THF
e4j_dn_tfar:
    LD DE,E4J_THMASK
    PUSH BC
    LD BC,4
    LDIR
    POP BC
    LD A,C
    OR A
    LD HL,(E4J_THF)
    LD DE,(E4J_THF+2)
    JR NZ,e4j_dn_tnear
    LD HL,(E4J_THB)
    LD DE,(E4J_THB+2)
e4j_dn_tnear:
    PUSH DE
    PUSH HL               ; the near side's, for after the far side and the faces
    ENDIF
    PUSH IX
    PUSH BC
    LD A,(IX+9)           ; in front: the back first
    DEC C
    JR Z,e4j_dn_far
    LD A,(IX+8)
e4j_dn_far:
    CALL e4j_dnode
    POP BC
    POP IX
    PUSH IX
    PUSH BC
    ; its faces
    LD A,(IX+10)
    LD B,(IX+11)
e4j_dn_face:
    LD C,A
    LD A,B
    OR A
    JR Z,e4j_dn_near
    PUSH BC
    LD L,C
    LD H,0
    PUSH HL
    ADD HL,HL
    LD DE,E4J_DREC
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_REC),DE
    POP HL
    LD DE,(E4J_DFACE0)
    ADD HL,DE
    LD (E4J_FK),HL
    CALL e4j_face
    POP BC
    LD A,C
    INC A
    DEC B
    JR e4j_dn_face
e4j_dn_near:
    POP BC
    POP IX
    IF E3D_THINGS
    POP HL
    LD (E4J_THMASK),HL
    POP HL
    LD (E4J_THMASK+2),HL
    ENDIF
    LD A,(IX+8)           ; in front: the front last
    DEC C
    IF E3D_THINGS
    JP Z,e4j_dnode
    LD A,(IX+9)
    JP e4j_dnode
    ELSE
    JR Z,e4j_dnode
    LD A,(IX+9)
    JR e4j_dnode
    ENDIF

; e4j_share: the share round (doc spec-sharing): the frame's caches for the
; corners, faces and portals whose number in the level is this unit's ordinal
; mod 16, worked out into its own caches as a band would (a face's box asks for
; its corners: those it works out too), detail faces included, for the main to
; gather into the store. Returns to park.
e4j_share:
    XOR A
e4j_sh_cell:
    LD (E4J_SHCELL),A
    CALL e4j_cell_open
    LD (E4J_SHPORT),A
    IF E3D_THINGS
    LD A,(E4J_FLAGS)
    AND 32
    JR NZ,e4j_sh_faces    ; phase 1b: corners already in GC
    ENDIF
    ; its corners (their count 4 bytes before CORN), by their numbers at IDS
    LD IX,(E4J_CORN)
    LD A,(IX-4)
    OR A
    IF E3D_THINGS
    JP Z,e4j_sh_next      ; phase 1a: corners only
    ELSE
    JR Z,e4j_sh_faces
    ENDIF
    LD B,A
    LD C,0
    LD HL,(E4J_IDS)
    LD A,(E4J_RX+16)
    LD D,A
    LD E,15
e4j_sh_corner:
    LD A,(HL)             ; its number's low byte
    INC HL
    INC HL
    AND E
    CP D
    JR NZ,e4j_sh_cnext
    PUSH BC
    PUSH DE
    PUSH HL
    LD A,C
    CALL e4j_corner
    POP HL
    POP DE
    POP BC
e4j_sh_cnext:
    INC C
    DJNZ e4j_sh_corner
    IF E3D_THINGS
    JP e4j_sh_next        ; phase 1a: corners only
    ENDIF
e4j_sh_faces:
    CALL e4j_sh_faces_of
    JR e4j_sh_portals0
; e4j_sh_faces_of: LEFT faces from REC, numbered from FK: this unit's into its
; cache; REC left past them.
e4j_sh_faces_of:
    LD A,(E4J_LEFT)
    OR A
    RET Z
    LD B,A
    LD HL,(E4J_REC)
    LD DE,(E4J_FK)
    LD A,(E4J_RX+16)
    LD C,A
e4j_sh_floop:
    LD A,E
    AND 15
    CP C
    JR NZ,e4j_sh_fskip
    LD (E4J_REC),HL
    LD (E4J_FK),DE
    PUSH BC
    PUSH DE
    PUSH HL
    CALL e4j_sh_face
    POP HL
    POP DE
    POP BC
e4j_sh_fskip:
    INC DE
    INC HL
    LD A,E4J_FACEHDR-1
    ADD A,(HL)
    ADD A,L
    LD L,A
    ADC A,H
    SUB L
    LD H,A
    DJNZ e4j_sh_floop
    LD (E4J_REC),HL
    LD (E4J_FK),DE
    XOR A
    LD (E4J_LEFT),A
    RET
e4j_sh_portals0:
    LD A,(E4J_SHPORT)
    OR A
    JR Z,e4j_sh_detail
    LD B,A
    LD HL,(E4J_REC)
    LD DE,(E4J_PK)
    LD A,(E4J_RX+16)
    LD C,A
e4j_sh_portals:
    LD A,E
    AND 15
    CP C
    JR NZ,e4j_sh_portal_on
    LD (E4J_REC),HL
    LD (E4J_PK),DE
    PUSH BC
    PUSH DE
    PUSH HL
    CALL e4j_pk_entry
    BIT 0,(IY+0)
    CALL Z,e4j_portal_cache
    POP HL
    POP DE
    POP BC
e4j_sh_portal_on:
    INC DE
    INC HL
    LD A,E4J_PORTHDR-1
    ADD A,(HL)
    ADD A,L
    LD L,A
    ADC A,H
    SUB L
    LD H,A
    DJNZ e4j_sh_portals
    LD (E4J_REC),HL
    LD (E4J_PK),DE
    XOR A
    LD (E4J_LEFT),A
e4j_sh_detail:
    ; its detail faces, past its portals and its nodes (CORN-1 of them, 12
    ; bytes each), as many as the nodes' runs reach, numbered on from its
    ; boundary faces (CORN-3 of them)
    LD IX,(E4J_CORN)
    LD B,(IX-1)
    LD A,B
    OR A
    JR Z,e4j_sh_next
    LD E,(IX-3)
    LD D,0
    LD HL,(E4J_FACE0)
    ADD HL,DE
    LD (E4J_FK),HL
    LD IX,(E4J_REC)
    LD C,0
e4j_sh_count:
    LD A,(IX+10)
    ADD A,(IX+11)
    CP C
    JR C,e4j_sh_less
    LD C,A
e4j_sh_less:
    LD DE,12
    ADD IX,DE
    DJNZ e4j_sh_count
    LD (E4J_REC),IX
    LD A,C
    LD (E4J_LEFT),A
    CALL e4j_sh_faces_of
e4j_sh_next:
    LD A,(E4J_SHCELL)
    INC A
    LD HL,E4J_NCELLS
    CP (HL)
    JP C,e4j_sh_cell
    RET

; e4j_sh_face: the face at REC (number FK) into its frame cache entry.
e4j_sh_face:
    CALL e4j_fc_entry
    BIT 0,(IY+0)
    RET NZ
    CALL e4j_face_cache
    LD A,(E4J_FLAGS)
    AND 2
    RET Z
    BIT 1,(IY+0)
    RET Z
    LD IX,(E4J_REC)
    BIT 0,(IX+0)
    RET NZ
    IF E3D_THINGS
    BIT 2,(IY+0)
    JR NZ,e4j_sh_near
    LD B,(IX+1)
    LD A,B
    LD (E4J_NPTS),A
    LD HL,(E4J_REC)
    LD DE,E4J_FACEHDR
    ADD HL,DE
    LD C,0
    LD A,0xFF
    LD (E4J_AND),A
    LD DE,E4J_SCR
e4j_sh_scr:
    LD A,(HL)
    INC HL
    PUSH HL
    PUSH BC
    PUSH DE
    CALL e4j_cache_at
    LD DE,E4J_GC_PX
    ADD HL,DE
    POP DE
    LDI
    LDI
    LDI
    LDI
    INC HL
    POP BC
    LD A,(HL)
    OR C
    LD C,A
    LD A,(E4J_AND)
    AND (HL)
    LD (E4J_AND),A
    POP HL
    DJNZ e4j_sh_scr
    LD A,(E4J_AND)
    OR A
    RET NZ                ; all corners outside one clip plane: never drawn
    SET 4,(IY+0)
    PUSH BC
    PUSH IY
    CALL e4j_su_frame
    POP IY
    POP BC
    LD A,C
    OR A
    JR NZ,e4j_sh_put
    PUSH IY
    CALL e4j_su_band
    POP IY
    SET 5,(IY+0)
    JR e4j_sh_put
e4j_sh_near:
    LD B,(IX+1)
    LD HL,(E4J_REC)
    LD DE,E4J_FACEHDR
    ADD HL,DE
    LD C,0xFF
e4j_sh_nc:
    LD A,(HL)
    INC HL
    PUSH HL
    PUSH BC
    PUSH IY
    CALL e4j_corner
    POP IY
    LD DE,E4J_GC_CLIP
    ADD HL,DE
    LD A,(HL)
    POP BC
    AND C
    LD C,A
    POP HL
    JR Z,e4j_sh_near_go
    DJNZ e4j_sh_nc
    RET                   ; all corners outside one clip plane (e.g. behind near): never drawn
e4j_sh_near_go:
    SET 4,(IY+0)
    PUSH IY
    CALL e4j_su_frame
    POP IY
e4j_sh_put:
    CALL e4j_fsa_hl
    LD DE,E4J_FSA
    ADD HL,DE
    EX DE,HL
    LD HL,E4J_NCX
    LD BC,8
    LDIR
    LD HL,E4J_AUX
    LD C,16
    LDIR
    CALL e4j_fsb_hl
    LD DE,E4J_FSB
    ADD HL,DE
    EX DE,HL
    LD HL,E4J_SHIFT
    LD C,6
    LDIR
    LD HL,E4J_KU
    LD C,8
    LDIR
    RET
e4j_fsb_hl:
    LD HL,(E4J_FK)
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE
    RET
    ELSE
    SET 4,(IY+0)
    CALL e4j_su_frame
    CALL e4j_fsa_hl
    PUSH DE
    LD DE,E4J_FSA
    ADD HL,DE
    EX DE,HL
    LD HL,E4J_NCX
    LD BC,8
    LDIR
    LD HL,E4J_AUX
    LD C,16
    LDIR
    POP HL
    LD DE,E4J_FSB
    ADD HL,DE
    EX DE,HL
    LD HL,E4J_KU
    LD C,8
    LDIR
    RET
    ENDIF
e4j_fsa_hl:
    LD HL,(E4J_FK)
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    RET
; e4j_fc_entry: IY = the frame's face cache entry of face FK (FC + 6 FK).
e4j_fc_entry:
    LD HL,(E4J_FK)
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    LD DE,E4J_FC
    ADD HL,DE
    PUSH HL
    POP IY
    RET

; e4j_load_caches: the draw round with the shared caches: the frame's corners
; (the level's, 12 bytes each), faces (560 x 6) and portals (256 x 6) from the
; share page [23], as the main gathered them, into the unit's own caches.
e4j_load_caches:
    IF E3D_THINGS
    LD A,(E4J_GCOK)
    OR A
    JR NZ,e4j_lc_havegc
    CALL e4j_load_gc
    JR e4j_lc_fc
e4j_lc_havegc:
    XOR A
    LD (E4J_GCOK),A
    LD A,(E4J_RX+23)
    CALL e4j_map1
e4j_lc_fc:
    ELSE
    CALL e4j_load_gc
    ENDIF
    LD HL,E4J_W1+E4J_SHFC
    LD DE,E4J_FC
    LD BC,6*E4J_NFC
    LDIR
    LD HL,E4J_W1+E4J_SHPC
    LD DE,E4J_PC
    LD BC,6*E4J_NPC
    LDIR
    RET
e4j_load_gc:
    LD A,(E4J_RX+23)
    CALL e4j_map1
    LD HL,(E4J_NGC)
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 x corners
    LD B,H
    LD C,L
    LD HL,E4J_W1+E4J_SHGC
    LD DE,E4J_GC
    LD A,B
    OR C
    RET Z
    LDIR
    RET

; e4j_map_page0: slot 1 on the level's first page (its directory).
e4j_map_page0:
    LD A,(E4J_BASE)
; e4j_map1: slot 1 on store page A (0-255).
e4j_map1:
    LD BC,E4J_PORT1
    OUT (C),A
    RET

    IF E3D_THINGS == 0
; e4j_clear_band: the band's rows to colour 0.
e4j_clear_band:
    LD A,(E4J_ROWS)
    LD HL,0
    LD DE,320
    LD B,A
e4j_cb_rows:
    ADD HL,DE
    DJNZ e4j_cb_rows
    LD B,H
    LD C,L
    LD HL,E4J_BAND
    LD (HL),0
    LD D,H
    LD E,L
    INC DE
    DEC BC
    LDIR
    RET
    ENDIF

; e4j_camera: the camera's axes (Q14): right = (cos y, 0, -sin y); up =
; (-(sin y sin p >> 14), cos p, -(cos y sin p >> 14)); forward = (sin y cos p
; >> 14, sin p, cos y cos p >> 14).
e4j_camera:
    LD A,(E4J_YAW)
    CALL e4j_sine
    LD (E4J_T1),HL        ; sin y
    LD A,(E4J_YAW)
    ADD A,64
    CALL e4j_sine
    LD (E4J_T1+2),HL      ; cos y
    LD A,(E4J_PITCH)
    CALL e4j_sine
    LD (E4J_T2),HL        ; sin p
    LD A,(E4J_PITCH)
    ADD A,64
    CALL e4j_sine
    LD (E4J_T2+2),HL      ; cos p
    LD HL,(E4J_T1+2)
    LD (E4J_RIGHT),HL
    LD HL,0
    LD (E4J_RIGHT+2),HL
    LD HL,(E4J_T1)
    CALL e4j_neg_hl
    LD (E4J_RIGHT+4),HL
    LD HL,(E4J_T1)
    LD DE,(E4J_T2)
    CALL e4j_q14
    CALL e4j_neg_hl
    LD (E4J_UP),HL
    LD HL,(E4J_T2+2)
    LD (E4J_UP+2),HL
    LD HL,(E4J_T1+2)
    LD DE,(E4J_T2)
    CALL e4j_q14
    CALL e4j_neg_hl
    LD (E4J_UP+4),HL
    LD HL,(E4J_T1)
    LD DE,(E4J_T2+2)
    CALL e4j_q14
    LD (E4J_FWD),HL
    LD HL,(E4J_T2)
    LD (E4J_FWD+2),HL
    LD HL,(E4J_T1+2)
    LD DE,(E4J_T2+2)
    CALL e4j_q14
    LD (E4J_FWD+4),HL
    RET

; e4j_sine: HL = sin(A), Q14 (the engine's table).
e4j_sine:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,e4j_sines
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET

; --- Cells and portals ---

; e4j_cell: cell A, once: its window (the union of what its portals gave it)
; out of the pool, its faces drawn in it, its portals' windows given on. CF = 1
; when no window waited for it.
e4j_cell:
    LD (E4J_CUR),A
    CALL e4j_take
    RET C
    CALL e4j_window_box
    LD A,(E4J_CUR)
    CALL e4j_cell_open
    PUSH AF               ; its portals
e4j_faces:
    LD A,(E4J_LEFT)
    OR A
    JR Z,e4j_faces_done
    DEC A
    LD (E4J_LEFT),A
    CALL e4j_face
    CALL e4j_next_face
    JR e4j_faces
; e4j_next_face: REC past its face, FK the next face's number.
e4j_next_face:
    LD HL,(E4J_FK)
    INC HL
    LD (E4J_FK),HL
    LD HL,(E4J_REC)
    INC HL
    LD E,(HL)
    LD D,0
    LD HL,E4J_FACEHDR-1
    ADD HL,DE
    EX DE,HL
    LD HL,(E4J_REC)
    ADD HL,DE
    INC HL
    LD (E4J_REC),HL
    RET
e4j_faces_done:
    POP AF
    LD (E4J_LEFT),A
e4j_portals:
    LD A,(E4J_LEFT)
    OR A
    RET Z                 ; CF = 0
    DEC A
    LD (E4J_LEFT),A
    CALL e4j_portal
    CALL e4j_next_portal
    JR e4j_portals

; e4j_next_portal: REC past its portal, PK the next portal's number.
e4j_next_portal:
    LD HL,(E4J_PK)
    INC HL
    LD (E4J_PK),HL
    LD HL,(E4J_REC)
    INC HL
    LD E,(HL)
    LD D,0
    LD HL,E4J_PORTHDR-1
    ADD HL,DE
    EX DE,HL
    LD HL,(E4J_REC)
    ADD HL,DE
    INC HL
    LD (E4J_REC),HL
    RET

; e4j_cell_open: cell A's block in slot 1: FACE0 and FK its first face's number,
; PK its first portal's, BPAGE, CORN (its corner 0), IDS (their numbers), REC its
; first face, LEFT its faces; A = its portals.
e4j_cell_open:
    PUSH AF
    CALL e4j_map_page0
    POP AF
    PUSH AF
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_W1
    ADD HL,DE
    LD B,H
    LD C,L
    LD HL,(E4J_FTAB)
    CALL e4j_co_word
    LD (E4J_FACE0),DE
    LD (E4J_FK),DE
    LD HL,(E4J_PTAB)
    CALL e4j_co_word
    LD (E4J_PK),DE
    LD HL,(E4J_PRTAB)
    CALL e4j_co_word
    LD HL,E4J_W1
    ADD HL,DE
    LD (E4J_PREC),HL
    POP AF
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,(E4J_CTAB)
    ADD HL,DE
    LD DE,E4J_W1
    ADD HL,DE
    LD A,(E4J_BASE)
    ADD A,(HL)
    LD (E4J_BPAGE),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,E4J_W1
    ADD HL,DE             ; the block, in slot 1
    LD A,(E4J_BPAGE)
    PUSH HL
    CALL e4j_map1
    POP HL
    LD A,(HL)             ; corners
    PUSH AF
    INC HL
    LD A,(HL)             ; faces
    LD (E4J_LEFT),A
    INC HL
    INC HL
    INC HL
    LD (E4J_CORN),HL
    POP AF
    LD E,A
    LD D,0
    EX DE,HL
    ADD HL,HL
    LD B,H
    LD C,L
    ADD HL,HL
    ADD HL,BC             ; 6 x corners
    ADD HL,DE
    LD (E4J_IDS),HL       ; their numbers
    ADD HL,BC             ; 2 x corners
    LD (E4J_REC),HL       ; the first face
    DEC DE
    DEC DE
    LD A,(DE)             ; the portals
    RET
e4j_co_word:
    ADD HL,BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    RET

; --- The walk ---

; e4j_walk: the cells reachable through the portals the eye looks through (the
; eye behind their plane; where they show is left to the windows), depth first
; from the eye's cell, into ORDER in the order the walk finishes them; the pool
; empty. A portal back to a cell on the walk's path (a cycle; a BSP's cells have
; none) is left to a second pass.
e4j_walk:
    LD A,(E4J_NCELLS)
    LD B,A
    LD HL,E4J_CSTATE
e4j_wk_clear:
    LD (HL),0
    INC HL
    DJNZ e4j_wk_clear
    LD A,(E4J_NCELLS)
    LD B,A
    LD HL,E4J_CHEAD
e4j_wk_heads:
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    DJNZ e4j_wk_heads
    XOR A
    LD (E4J_NORD),A
    LD HL,E4J_HEAP
    LD (E4J_HEAPP),HL
    LD HL,E4J_DFS
    LD (E4J_DFSP),HL
    LD A,(E4J_CELL0)
    CALL e4j_wk_open
e4j_wk_step:
    LD A,(E4J_LEFT)
    OR A
    JP Z,e4j_wk_done
    DEC A
    LD (E4J_LEFT),A
    LD IX,(E4J_REC)
    LD A,(IX+0)
    LD (E4J_TCELL),A      ; the cell beyond
    CALL e4j_pk_entry
    BIT 0,(IY+0)
    JR Z,e4j_wk_side
    CALL e4j_next_portal
    BIT 1,(IY+0)
    JR Z,e4j_wk_step
    JR e4j_wk_edge
e4j_wk_side:
    LD HL,(E4J_REC)
    INC HL
    INC HL
    CALL e4j_plane_side   ; only which side of it the eye is: the walk orders, the windows choose
    CALL e4j_next_portal
    LD HL,(E4J_SIDE+2)
    BIT 7,H
    JR Z,e4j_wk_step      ; the eye is beyond it, or in its plane
e4j_wk_edge:
    LD A,(E4J_TCELL)
    LD L,A
    LD H,0
    LD DE,E4J_CSTATE
    ADD HL,DE
    LD A,(HL)
    OR A
    JR NZ,e4j_wk_step     ; reached already
    ; this cell's place, then on into the next
    LD HL,(E4J_DFSP)
    LD A,(E4J_CUR)
    LD (HL),A
    INC HL
    LD A,(E4J_LEFT)
    LD (HL),A
    INC HL
    LD A,(E4J_BPAGE)
    LD (HL),A
    INC HL
    LD DE,(E4J_REC)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_PK)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_CORN)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_IDS)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    INC HL
    LD (E4J_DFSP),HL
    LD A,(E4J_TCELL)
    CALL e4j_wk_open
    JP e4j_wk_step
e4j_wk_done:
    ; finished: into ORDER, and back to the cell before
    LD A,(E4J_CUR)
    LD L,A
    LD H,0
    LD DE,E4J_CSTATE
    ADD HL,DE
    LD (HL),2
    LD HL,E4J_NORD
    LD L,(HL)
    LD H,0
    LD DE,E4J_ORDER
    ADD HL,DE
    LD (HL),A
    LD HL,E4J_NORD
    INC (HL)
    LD HL,(E4J_DFSP)
    LD DE,E4J_DFS
    OR A
    SBC HL,DE
    RET Z                 ; the eye's cell: the walk is over
    ADD HL,DE
    LD DE,-12
    ADD HL,DE
    LD (E4J_DFSP),HL
    LD A,(HL)
    LD (E4J_CUR),A
    INC HL
    LD A,(HL)
    LD (E4J_LEFT),A
    INC HL
    LD A,(HL)
    LD (E4J_BPAGE),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E4J_REC),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E4J_PK),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E4J_CORN),DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_IDS),DE
    LD A,(E4J_BPAGE)
    CALL e4j_map1
    JP e4j_wk_step

; e4j_wk_open: cell A on the walk: marked, its block open, REC on its first
; portal (the directory's table), LEFT its portals.
e4j_wk_open:
    LD (E4J_CUR),A
    LD L,A
    LD H,0
    LD DE,E4J_CSTATE
    ADD HL,DE
    LD (HL),1
    CALL e4j_cell_open    ; A = its portals; slot 1 on its block
    LD (E4J_LEFT),A
    LD HL,(E4J_PREC)
    LD (E4J_REC),HL
    RET

; e4j_pk_entry: IY = the frame's portal cache entry of portal PK.
e4j_pk_entry:
    LD HL,(E4J_PK)
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    LD DE,E4J_PC
    ADD HL,DE
    PUSH HL
    POP IY
    RET

; --- The pool: the windows waiting for their cells ---

; e4j_add_iv: the span [HL, DE) of band row ROW into the window waiting for cell
; TCELL; joined to a span it touches.
e4j_add_iv:
    LD (E4J_IVL),HL
    LD (E4J_IVH),DE
    ; the cell's row heads, made when its first span comes
    LD A,(E4J_TCELL)
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_CHEAD
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,D
    OR E
    JR NZ,e4j_ai_heads
    PUSH HL
    LD A,(E4J_ROWS)
    ADD A,A
    LD C,A
    LD B,0
    CALL e4j_alloc        ; HL = the block
    POP DE
    EX DE,HL
    LD (HL),D
    DEC HL
    LD (HL),E             ; CHEAD = the block
    LD H,D
    LD L,E
    LD A,(E4J_ROWS)
    ADD A,A
    LD B,A
e4j_ai_zero:
    LD (HL),0
    INC HL
    DJNZ e4j_ai_zero
e4j_ai_heads:
    ; the row's head
    LD A,(E4J_ROW)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,DE
    PUSH HL               ; the head's place
    LD E,(HL)
    INC HL
    LD D,(HL)
e4j_ai_walk:
    LD A,D
    OR E
    JR Z,e4j_ai_new
    ; a span ending where this starts: it reaches on
    EX DE,HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL                ; DE = its lo; HL -> its hi
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; its hi
    PUSH HL
    LD HL,(E4J_IVL)
    OR A
    SBC HL,DE
    POP HL
    JR NZ,e4j_ai_lo
    POP DE
    LD DE,(E4J_IVH)
    LD (HL),D
    DEC HL
    LD (HL),E
    POP HL
    RET
e4j_ai_lo:
    ; a span starting where this ends: it starts earlier
    POP DE                ; its lo
    PUSH HL
    LD HL,(E4J_IVH)
    OR A
    SBC HL,DE
    POP HL
    JR NZ,e4j_ai_next
    DEC HL
    DEC HL
    LD DE,(E4J_IVL)
    LD (HL),D
    DEC HL
    LD (HL),E
    POP HL
    RET
e4j_ai_next:
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    JR e4j_ai_walk
e4j_ai_new:
    LD BC,6
    CALL e4j_alloc
    POP DE                ; the head's place
    PUSH HL
    LD BC,(E4J_IVL)
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD BC,(E4J_IVH)
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD A,(DE)
    LD (HL),A
    INC HL
    INC DE
    LD A,(DE)
    LD (HL),A             ; next = the old head
    POP HL
    LD A,H
    LD (DE),A
    DEC DE
    LD A,L
    LD (DE),A             ; head = this span
    RET

; e4j_alloc: HL = BC bytes from the heap. A heap too small for the band halts the
; unit (the main sees it stop).
e4j_alloc:
    LD HL,(E4J_HEAPP)
    PUSH HL
    ADD HL,BC
    LD (E4J_HEAPP),HL
    LD DE,E4J_HEAPEND
    OR A
    SBC HL,DE
    POP HL
    RET C
    RET Z
    JP e4j_bad

; e4j_take: cell CUR's waiting window out of the pool into the window being drawn
; (LWC, LWO, LWD); CF = 1 when none waited.
e4j_take:
    LD A,(E4J_CUR)
    LD L,A
    LD H,0
    ADD HL,HL
    PUSH HL
    LD DE,E4J_CHEAD
    ADD HL,DE
    LD E,(HL)
    LD (HL),0
    INC HL
    LD D,(HL)
    LD (HL),0
    POP HL
    LD A,D
    OR E
    SCF
    RET Z
    ; kept for its detail (CDRAWN)
    LD BC,E4J_CDRAWN
    ADD HL,BC
    LD (HL),E
    INC HL
    LD (HL),D
    EX DE,HL              ; HL = its row heads
; e4j_copy_window: the window whose row heads are at HL into the window being
; drawn (LWC, LWO, LWD).
e4j_copy_window:
    LD DE,E4J_LWD
    LD IX,E4J_LWC
    LD IY,E4J_LWO
    LD A,(E4J_ROWS)
    LD B,A
e4j_tk_row:
    LD (IY+0),E
    LD (IY+1),D
    LD (IX+0),0
    PUSH HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
e4j_tk_span:
    LD A,H
    OR L
    JR Z,e4j_tk_next
    INC (IX+0)
    PUSH BC
    LD BC,4
    LDIR                  ; lo, hi
    POP BC
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    ; room for another
    PUSH HL
    LD HL,E4J_LWEND-4
    OR A
    SBC HL,DE
    POP HL
    JP C,e4j_bad
    JR e4j_tk_span
e4j_tk_next:
    POP HL
    INC HL
    INC HL
    INC IX
    INC IY
    INC IY
    DJNZ e4j_tk_row
    OR A
    RET

; e4j_slot2_own: slot 2 on the unit's own RAM (the pool).
e4j_slot2_own:
    LD BC,0xFF00 | E4J_PORT2
    LD A,0xFF
    OUT (C),A
    RET

    IF E3D_THINGS == 0
; e4j_slot2_cmap: slot 2 on the colormap.
e4j_slot2_cmap:
    LD A,(E4J_CMAP)
    LD BC,E4J_PORT2
    OUT (C),A
    RET
    ENDIF

; e4j_plane_side: E4J_SIDE = n . eye - (d << 14) for the plane at HL (nx, ny, nz,
; d: s16 each). Returns HL past it. Keeps IX, IY.
e4j_plane_side:
    PUSH HL
    PUSH IY
    LD IY,E4J_EX
    CALL e4j_vdot
    POP IY
    POP HL
    LD BC,6
    ADD HL,BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    LD BC,0
    SRA D
    RR E
    RR B
    SRA D
    RR E
    RR B                  ; DE:BC = d << 14
    LD HL,(E4J_T2)
    OR A
    SBC HL,BC
    LD (E4J_SIDE),HL
    LD HL,(E4J_T2+2)
    SBC HL,DE
    LD (E4J_SIDE+2),HL
    POP HL
    RET

; e4j_vdot: DE:HL (and E4J_T2) = (s16[3] at HL) . (s16[3] at IY); HL += 6.
; Skips zero components. Keeps IX, IY.
e4j_vdot:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    JR Z,e4j_vd_x0
    PUSH HL
    LD L,(IY+0)
    LD H,(IY+1)
    CALL e4j_muls
    LD (E4J_T2),HL
    LD (E4J_T2+2),DE
    POP HL
    JR e4j_vd_y
e4j_vd_x0:
    LD BC,0
    LD (E4J_T2),BC
    LD (E4J_T2+2),BC
e4j_vd_y:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    JR Z,e4j_vd_z
    PUSH HL
    LD L,(IY+2)
    LD H,(IY+3)
    CALL e4j_muls
    CALL e4j_add_t2
    POP HL
e4j_vd_z:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    JR Z,e4j_vd_done
    PUSH HL
    LD L,(IY+4)
    LD H,(IY+5)
    CALL e4j_muls
    CALL e4j_add_t2
    POP HL
e4j_vd_done:
    LD HL,(E4J_T2)
    LD DE,(E4J_T2+2)
    RET

; e4j_face: the face at REC, when it looks at the eye.
e4j_face:
    LD HL,(E4J_CNTF)
    INC HL
    LD (E4J_CNTF),HL
    CALL e4j_fc_entry     ; its entry in the frame's face cache
    BIT 0,(IY+0)
    CALL Z,e4j_face_cache
    BIT 1,(IY+0)
    RET Z                 ; it looks away from the eye
    BIT 2,(IY+0)
    JR NZ,e4j_fc_go       ; a corner behind the near plane: no box test
    CALL e4j_box_out
    RET C
    JR e4j_fc_go

; e4j_box_out: CF = 1 when the box at IY+1..4 lies past this visit's window's
; box: rows to - 1 <= RT, rows from - 1 > RB, 2 (x to - 1) <= WL, 2 (x from - 1) > WR.
e4j_box_out:
    LD A,(E4J_RT)
    INC A
    CP (IY+4)
    CCF
    RET C
    LD A,(E4J_RB)
    INC A
    CP (IY+3)
    RET C
    LD L,(IY+2)
    LD H,0
    DEC HL
    ADD HL,HL
    EX DE,HL
    LD HL,(E4J_WL)
    OR A
    SBC HL,DE
    SCF
    RET P
    LD L,(IY+1)
    LD H,0
    DEC HL
    ADD HL,HL
    EX DE,HL
    LD HL,(E4J_WR)
    OR A
    SBC HL,DE
    LD A,H
    RLA
    RET
e4j_fc_go:
    LD IX,(E4J_REC)
    LD A,(IX+11)
    LD (E4J_FLAT),A
    LD A,(IX+0)
    AND 1
    LD (E4J_SKY),A
    LD HL,(E4J_REC)
    LD DE,E4J_FACEHDR
    ADD HL,DE
    LD B,(IX+1)
    CALL e4j_poly
    RET C
    LD A,(E4J_FLAGS)
    AND 2
    JP Z,e4j_draw_flat
    IF E3D_THINGS
    LD A,(E4J_SKY)
    OR A
    JR Z,e4j_fc_lazy
    CALL e4j_any_row
    RET C
    JP e4j_draw_sky
e4j_fc_lazy:
    XOR A
    LD (E4J_ANY),A
    LD A,5
    JP e4j_emit_spans
e4j_fc_ensure:
    INC A
    LD (E4J_ANY),A
    CALL e4j_fc_entry
    BIT 4,(IY+0)
    JR NZ,e4j_fl_lsh
    LD HL,(E4J_REC)
    INC HL
    INC HL
    CALL e4j_plane_side
    CALL e4j_setup
    JR e4j_fl_lface
e4j_fl_lsh:
    CALL e4j_setup_shared
e4j_fl_lface:
    LD A,(E4J_BPAGE)
    CALL e4j_map1
    LD HL,(E4J_SPP)
    LD (HL),3
    INC HL
    EX DE,HL
    LD HL,E4J_NCX
    LD BC,48
    LDIR
    LD (E4J_SPP),DE
    RET
    ELSE
    CALL e4j_any_row
    RET C
    LD A,(E4J_SKY)
    OR A
    JP NZ,e4j_draw_sky
    CALL e4j_fc_entry
    BIT 4,(IY+0)
    JR NZ,e4j_fc_shared
    LD HL,(E4J_REC)
    INC HL
    INC HL
    CALL e4j_plane_side   ; SIDE, for dc
    CALL e4j_setup
    JR e4j_fc_emit
e4j_fc_shared:
    CALL e4j_setup_shared
e4j_fc_emit:
    LD A,(E4J_FLAGS)
    AND 8
    JR Z,e4j_fc_pixels
    ; the X2 draws it: FACE (opcode, then the set-up from NCX to LV0 as it lies), its spans
    LD HL,(E4J_SPP)
    LD (HL),3
    INC HL
    EX DE,HL
    LD HL,E4J_NCX
    LD BC,48
    LDIR
    LD (E4J_SPP),DE
    LD A,5
    CALL e4j_emit_spans
    JR e4j_fc_back
e4j_fc_pixels:
    CALL e4j_textured
e4j_fc_back:
    ; slot 1 back on the cell's block
    LD A,(E4J_BPAGE)
    JP e4j_map1
    ENDIF

; e4j_face_cache: the face at REC into its frame cache entry at IY: whether it
; looks at the eye and, when it does, its corners' box (or that one is behind
; the near plane).
e4j_face_cache:
    LD HL,(E4J_REC)
    INC HL
    INC HL
    PUSH IY
    CALL e4j_plane_side
    POP IY
    LD (IY+0),1
    LD HL,(E4J_SIDE+2)
    BIT 7,H
    RET NZ
    LD A,H
    OR L
    LD HL,(E4J_SIDE)
    OR H
    OR L
    RET Z
    SET 1,(IY+0)
    LD HL,(E4J_REC)
    LD DE,E4J_FACEHDR
    ADD HL,DE
; e4j_corner_box: the box of the projections of the corners listed at HL (their
; count at REC+1) into IY+1..4, or bit 2 of (IY+0) when one is behind the near
; plane.
e4j_corner_box:
    PUSH HL
    LD HL,0x7FFF
    LD (E4J_FBX),HL        ; x from
    LD (E4J_FBY),HL        ; y from
    LD HL,0x8000
    LD (E4J_FBX+2),HL      ; x to
    LD (E4J_FBY+2),HL      ; y to
    LD IX,(E4J_REC)
    LD B,(IX+1)
    POP HL
e4j_fcc_corner:
    LD A,(HL)
    INC HL
    PUSH HL
    PUSH BC
    PUSH IY
    CALL e4j_corner
    POP IY
    LD DE,E4J_GC_PX
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    CP 0x80
    JR NZ,e4j_fcc_front
    LD A,E
    OR A
    JR NZ,e4j_fcc_front
    SET 2,(IY+0)          ; behind: no box
    POP BC
    POP HL
    RET
e4j_fcc_front:
    PUSH HL
    EX DE,HL              ; x
    LD IX,E4J_FBX
    CALL e4j_fcc_minmax
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL              ; y
    LD IX,E4J_FBY
    CALL e4j_fcc_minmax
    POP BC
    POP HL
    DJNZ e4j_fcc_corner
    ; x in half pixels (floor / 32 from, ceil to), rows (floor / 16, ceil), clamped, + 1
    LD HL,(E4J_FBX)
    LD A,5
    CALL e4j_fcc_floor
    LD BC,161
    CALL e4j_fcc_clamp
    LD (IY+1),L
    LD HL,(E4J_FBX+2)
    LD C,31
    LD A,5
    CALL e4j_fcc_ceil
    LD BC,161
    CALL e4j_fcc_clamp
    LD (IY+2),L
    LD HL,(E4J_FBY)
    LD A,4
    CALL e4j_fcc_floor
    LD BC,240
    CALL e4j_fcc_clamp
    LD (IY+3),L
    LD HL,(E4J_FBY+2)
    LD C,15
    LD A,4
    CALL e4j_fcc_ceil
    LD BC,240
    CALL e4j_fcc_clamp
    LD (IY+4),L
    RET

; e4j_portal_cache: the portal at REC into its frame cache entry at IY: whether
; the eye is behind it, whether it stands in its opening (within 2 units), and
; its corners' box.
e4j_portal_cache:
    LD HL,(E4J_REC)
    INC HL
    INC HL
    PUSH IY
    CALL e4j_plane_side
    POP IY
    LD (IY+0),1
    LD HL,(E4J_SIDE+2)
    BIT 7,H
    RET Z                 ; SIDE >= 0: the eye is beyond it, or in its plane
    SET 1,(IY+0)
    ; within 2 units (SIDE > -(2 << 14)) and in its opening
    LD DE,0xFFFF
    OR A
    SBC HL,DE
    JR NZ,e4j_pcc_box
    LD HL,(E4J_SIDE)
    LD DE,0x8001
    OR A
    SBC HL,DE
    JR C,e4j_pcc_box
    PUSH IY
    CALL e4j_in_opening
    POP IY
    JR NC,e4j_pcc_box
    SET 3,(IY+0)
    RET
e4j_pcc_box:
    LD HL,(E4J_REC)
    LD DE,E4J_PORTHDR
    ADD HL,DE
    JP e4j_corner_box

; e4j_fcc_minmax: the s16 pair at IX (from, to) widened by HL.
e4j_fcc_minmax:
    LD E,(IX+0)
    LD D,(IX+1)
    CALL e4j_cmp16        ; HL < from?
    JR NC,e4j_fmm_to
    LD (IX+0),L
    LD (IX+1),H
e4j_fmm_to:
    LD E,(IX+2)
    LD D,(IX+3)
    EX DE,HL
    CALL e4j_cmp16        ; to < HL?
    RET NC
    LD (IX+2),E
    LD (IX+3),D
    RET

; e4j_fcc_ceil: HL = ceil(HL / 2^A), C = 2^A - 1 (no overflow near 32767).
e4j_fcc_ceil:
    LD B,A
    LD A,L
    AND C
    LD A,B
    PUSH AF
    CALL e4j_fcc_floor
    POP AF
    RET Z
    INC HL
    RET

; e4j_fcc_floor: HL >>= A (arithmetic: the floor). e4j_fcc_clamp: L = clamp(HL,
; -1, BC) + 1.
e4j_fcc_floor:
    SRA H
    RR L
    DEC A
    JR NZ,e4j_fcc_floor
    RET
e4j_fcc_clamp:
    BIT 7,H
    JR NZ,e4j_fcl_low
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR C,e4j_fcl_in
    LD H,B
    LD L,C
e4j_fcl_in:
    INC L
    RET
e4j_fcl_low:
    LD L,0                ; -1 + 1
    RET

; e4j_draw_flat: the face's rows in its flat colour, in the window.
e4j_draw_flat:
    IF E3D_THINGS == 0
    LD A,(E4J_FLAGS)
    AND 8
    JR Z,e4j_fl_pixels
    ENDIF
    LD HL,(E4J_SPP)
    LD (HL),1             ; FLAT, its colour
    INC HL
    LD A,(E4J_FLAT)
    LD (HL),A
    INC HL
    LD (E4J_SPP),HL
    LD A,4
    JP e4j_emit_spans
    IF E3D_THINGS == 0
e4j_fl_pixels:
    XOR A
e4j_fl_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
e4j_fl_span:
    CALL e4j_next_span    ; HL = from, DE = to, CF = 1 none left
    JR C,e4j_fl_next
    EX DE,HL
    OR A
    SBC HL,DE             ; HL = count
    PUSH HL
    LD A,(E4J_ROW)
    CALL e4j_band_at      ; HL = the band's row
    ADD HL,DE
    POP BC
    LD A,(E4J_FLAT)
    CALL e4j_fill
    JR e4j_fl_span
e4j_fl_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_ROW)
    INC A
    CP B
    JR C,e4j_fl_row
    RET

; e4j_fill: BC (> 0) bytes of A from HL.
e4j_fill:
    LD (HL),A
    DEC BC
    LD A,B
    OR C
    RET Z
    LD D,H
    LD E,L
    INC DE
    LDIR
    RET

; e4j_band_at: HL = E4J_BAND + 320 A.
e4j_band_at:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 64 A
    LD B,H
    LD C,L
    ADD HL,HL
    ADD HL,HL             ; 256 A
    ADD HL,BC
    LD BC,E4J_BAND
    ADD HL,BC
    RET
    ENDIF

; e4j_row_spans: band row ROW's spans in the window being drawn, met against
; the polygon's row (PLO, PHI): SPC and SPN for e4j_next_span (none when the
; polygon has no pixels on the row).
e4j_row_spans:
    IF E3D_THINGS
    LD A,(E4J_ROW)
    LD L,A
    LD H,0x2B
    LD B,(HL)
    INC B
    DEC B
    JR Z,e4j_rs_none
    ADD A,A
    LD C,A
    ADD A,0xE0
    LD L,A
    LD A,0xFC
    ADC A,0
    LD H,A
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_PLX),DE
    LD A,0x5F
    ADD A,L
    LD L,A
    JR NC,e4j_rs_phi
    INC H
e4j_rs_phi:
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    LD (E4J_PHX),HL
    OR A
    SBC HL,DE
    JR C,e4j_rs_none
    JR Z,e4j_rs_none
    LD A,B
    LD (E4J_SPC),A
    LD A,C
    ADD A,0x30
    LD L,A
    LD H,0x2B
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_SPN),DE
    RET
e4j_rs_none:
    XOR A
    LD (E4J_SPC),A
    RET
    ELSE
    XOR A
    LD (E4J_SPC),A
    LD A,(E4J_PR1)
    LD B,A
    LD A,(E4J_ROW)
    CP B
    RET NC                ; at or past its last row
    LD B,A
    LD A,(E4J_PR0)
    LD C,A
    LD A,B
    CP C
    RET C                 ; before its first
    LD L,A
    LD H,0
    LD DE,E4J_LWC
    ADD HL,DE
    LD A,(HL)
    OR A
    RET Z
    LD (E4J_SPC),A
    LD A,B
    LD L,A
    LD H,0
    ADD HL,HL
    PUSH HL
    LD DE,E4J_PLO
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_PLX),DE
    POP HL
    PUSH HL
    LD DE,E4J_PHI
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_PHX),DE
    POP HL
    LD DE,E4J_LWO
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_SPN),DE
    RET
    ENDIF

; e4j_emit_spans: the polygon's spans in the window being drawn into the span
; program as records A (4 SPAN: row, from, to; 5 TSPAN: and the polygon's own
; span on the row). A program that would pass E4J_SPANEND halts the unit.
e4j_emit_spans:
    LD (E4J_SPK),A
    LD A,(E4J_PR0)
e4j_em_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
e4j_em_span:
    CALL e4j_next_span
    JR C,e4j_em_next
    PUSH DE
    PUSH HL
    IF E3D_THINGS
    LD A,(E4J_SPK)
    CP 5
    JR NZ,e4j_em_go
    LD A,(E4J_ANY)
    OR A
    CALL Z,e4j_fc_ensure
e4j_em_go:
    ENDIF
    LD HL,(E4J_SPP)
    LD A,(E4J_SPK)
    LD (HL),A
    INC HL
    LD A,(E4J_ROW)
    LD (HL),A
    INC HL
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD A,(E4J_SPK)
    CP 5
    JR NZ,e4j_em_put
    LD DE,(E4J_PLX)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_PHX)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
e4j_em_put:
    LD (E4J_SPP),HL
    LD DE,E4J_SPANEND-60  ; room for a FACE and a span more
    OR A
    SBC HL,DE
    JP NC,e4j_bad
    JR e4j_em_span
e4j_em_next:
    LD A,(E4J_ROW)
    INC A
    LD HL,E4J_PR1
    CP (HL)
    JR C,e4j_em_row
    RET

; e4j_next_span: the row's next span that meets the polygon: HL = from, DE = to;
; CF = 1 when none is left.
e4j_next_span:
    LD A,(E4J_SPC)
    OR A
    SCF
    RET Z
    DEC A
    LD (E4J_SPC),A
    LD HL,(E4J_SPN)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD (E4J_SPN),HL
    ; from = max(lo, the polygon's lo)
    LD HL,(E4J_PLX)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR NC,e4j_ns_lo
    EX DE,HL
e4j_ns_lo:
    ; to = min(hi, the polygon's hi)
    LD DE,(E4J_PHX)
    EX DE,HL
    OR A
    SBC HL,BC
    ADD HL,BC
    JR C,e4j_ns_hi
    LD H,B
    LD L,C
e4j_ns_hi:
    EX DE,HL              ; HL = from, DE = to
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,e4j_next_span   ; empty: the next
    OR A
    RET

; e4j_portal: the portal at REC: what the window being drawn shows through it
; goes to the cell beyond.
e4j_portal:
    CALL e4j_pk_entry
    BIT 0,(IY+0)
    CALL Z,e4j_portal_cache
    BIT 1,(IY+0)
    RET Z                 ; the eye is beyond it
    LD IX,(E4J_REC)
    LD A,(IX+0)
    LD (E4J_TCELL),A
    BIT 3,(IY+0)
    JR NZ,e4j_po_stand
    BIT 2,(IY+0)
    JR NZ,e4j_po_window
    CALL e4j_box_out
    RET C
e4j_po_window:
    LD HL,(E4J_REC)
    LD DE,E4J_PORTHDR
    ADD HL,DE
    LD IX,(E4J_REC)
    LD B,(IX+1)
    CALL e4j_poly
    RET C
    ; the polygon's rows within this window
    LD A,(E4J_PR0)
e4j_pw_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
e4j_pw_span:
    CALL e4j_next_span
    JR C,e4j_pw_next
    CALL e4j_add_iv
    JR e4j_pw_span
e4j_pw_next:
    LD A,(E4J_ROW)
    INC A
    LD HL,E4J_PR1
    CP (HL)
    JR C,e4j_pw_row
    RET
e4j_po_stand:
    ; the eye stands in its opening: the whole window goes through
    XOR A
e4j_ps_row:
    LD (E4J_ROW),A
    LD L,A
    LD H,0
    LD DE,E4J_LWC
    ADD HL,DE
    LD A,(HL)
    LD (E4J_SPC),A
    LD A,(E4J_ROW)
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_LWO
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_SPN),DE
e4j_ps_span:
    LD A,(E4J_SPC)
    OR A
    JR Z,e4j_ps_next
    DEC A
    LD (E4J_SPC),A
    LD HL,(E4J_SPN)
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E4J_SPN),HL
    LD H,B
    LD L,C
    CALL e4j_add_iv
    JR e4j_ps_span
e4j_ps_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_ROW)
    INC A
    CP B
    JR C,e4j_ps_row
    RET

; e4j_window_box: the window being drawn as a box (BOXL, BOXR, BOXT, BOXB in
; 16ths of a pixel, at pixel and row centres; WL, WR, RT, RB in pixels and rows).
e4j_window_box:
    LD HL,0x7FFF
    LD (E4J_BOXL),HL
    LD HL,0
    LD (E4J_BOXR),HL
    LD A,0xFF
    LD (E4J_BOXF),A
    LD IX,E4J_LWC
    LD IY,E4J_LWO
    LD A,(E4J_ROWS)
    LD B,A
    LD C,0
e4j_wb_row:
    LD A,(IX+0)
    OR A
    JR Z,e4j_wb_next
    PUSH BC
    LD B,A
    LD A,(E4J_BOXF)
    CP 0xFF
    JR NZ,e4j_wb_f
    LD A,C
    LD (E4J_BOXF),A
e4j_wb_f:
    LD A,C
    LD (E4J_BOXE),A
    LD L,(IY+0)
    LD H,(IY+1)
e4j_wb_span:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL                ; lo
    PUSH HL
    LD HL,(E4J_BOXL)
    OR A
    SBC HL,DE
    JR C,e4j_wb_l
    LD (E4J_BOXL),DE
e4j_wb_l:
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL                ; hi
    PUSH HL
    LD HL,(E4J_BOXR)
    OR A
    SBC HL,DE
    JR NC,e4j_wb_r
    LD (E4J_BOXR),DE
e4j_wb_r:
    POP HL
    DJNZ e4j_wb_span
    POP BC
e4j_wb_next:
    INC IX
    INC IY
    INC IY
    INC C
    DJNZ e4j_wb_row
    ; in pixels and absolute rows, for the faces' boxes
    LD HL,(E4J_BOXL)
    LD (E4J_WL),HL
    LD HL,(E4J_BOXR)
    LD (E4J_WR),HL
    LD A,(E4J_BOXF)
    LD L,A
    LD H,0
    LD DE,(E4J_R0)
    ADD HL,DE
    LD (E4J_RT),HL
    LD A,(E4J_BOXE)
    LD L,A
    LD H,0
    ADD HL,DE
    LD (E4J_RB),HL
    LD HL,(E4J_BOXL)
    CALL e4j_wb_centre
    LD (E4J_BOXL),HL
    LD HL,(E4J_BOXR)
    CALL e4j_wb_centre
    LD (E4J_BOXR),HL
    LD A,(E4J_BOXF)
    CALL e4j_wb_row_centre
    LD (E4J_BOXT),HL
    LD A,(E4J_BOXE)
    CALL e4j_wb_row_centre
    LD (E4J_BOXB),HL
    RET
e4j_wb_row_centre:
    LD L,A
    LD H,0
    LD DE,(E4J_R0)
    ADD HL,DE
; e4j_wb_centre: HL = 16 HL + 8.
e4j_wb_centre:
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,8
    ADD HL,DE
    RET

; e4j_any_row: CF = 1 when the polygon has no pixel in the window on any band
; row.
e4j_any_row:
    LD A,(E4J_PR0)
e4j_ar_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
    CALL e4j_next_span
    RET NC
    LD A,(E4J_ROW)
    INC A
    LD HL,E4J_PR1
    CP (HL)
    JR C,e4j_ar_row
    SCF
    RET

; e4j_in_opening: CF = 1 when the eye, seen along the portal's largest normal
; axis, is inside its polygon (the crosses of its edges with the eye all of one
; sign, zeros aside).
e4j_in_opening:
    LD IX,(E4J_REC)
    ; |nx|, |ny|, |nz| -> the axis to drop: 0 x, 1 y, 2 z
    LD L,(IX+2)
    LD H,(IX+3)
    CALL e4j_abs_hl
    LD (E4J_T1),HL
    LD L,(IX+4)
    LD H,(IX+5)
    CALL e4j_abs_hl
    LD (E4J_T1+2),HL
    LD L,(IX+6)
    LD H,(IX+7)
    CALL e4j_abs_hl
    LD (E4J_T2),HL
    ; x when |nx| >= |ny| and |nx| >= |nz|
    LD DE,(E4J_T1)
    LD HL,(E4J_T1+2)
    OR A
    SBC HL,DE
    JR Z,e4j_io_x1
    JR NC,e4j_io_notx
e4j_io_x1:
    LD HL,(E4J_T2)
    OR A
    SBC HL,DE
    JR Z,e4j_io_x
    JR NC,e4j_io_notx
e4j_io_x:
    LD A,0
    JR e4j_io_axis
e4j_io_notx:
    ; y when |ny| >= |nz|
    LD DE,(E4J_T1+2)
    LD HL,(E4J_T2)
    OR A
    SBC HL,DE
    LD A,1
    JR Z,e4j_io_axis
    JR C,e4j_io_axis
    LD A,2
e4j_io_axis:
    LD (E4J_PLANE),A
    XOR A
    LD (E4J_ANY),A        ; the sign seen so far: 0 none, 1 +, 0xFF -
    LD B,(IX+1)
    LD HL,(E4J_REC)
    LD DE,E4J_PORTHDR
    ADD HL,DE
    LD (E4J_PP),HL        ; the corner numbers
    LD A,B
    LD (E4J_NPTS),A
    XOR A
    LD (E4J_NOUT),A       ; the edge
e4j_io_edge:
    ; a = corner [edge], b = corner [edge + 1]
    LD A,(E4J_NOUT)
    CALL e4j_io_corner
    LD (E4J_TOPX),HL      ; a.u
    LD (E4J_TOPY),DE      ; a.v
    LD A,(E4J_NOUT)
    INC A
    LD B,A
    LD A,(E4J_NPTS)
    CP B
    LD A,B
    JR NZ,e4j_io_b
    XOR A
e4j_io_b:
    CALL e4j_io_corner
    ; cross = (b.u - a.u)(e.v - a.v) - (b.v - a.v)(e.u - a.u)
    LD BC,(E4J_TOPX)
    OR A
    SBC HL,BC
    LD (E4J_BOTX),HL      ; b.u - a.u
    EX DE,HL
    LD BC,(E4J_TOPY)
    OR A
    SBC HL,BC
    LD (E4J_BOTY),HL      ; b.v - a.v
    LD A,0xFF
    CALL e4j_io_corner    ; the eye
    PUSH HL
    EX DE,HL
    LD BC,(E4J_TOPY)
    OR A
    SBC HL,BC             ; e.v - a.v
    LD DE,(E4J_BOTX)
    CALL e4j_muls
    LD (E4J_T3),HL
    LD (E4J_T3+2),DE
    POP HL
    LD BC,(E4J_TOPX)
    OR A
    SBC HL,BC             ; e.u - a.u
    LD DE,(E4J_BOTY)
    CALL e4j_muls
    CALL e4j_neg32
    LD BC,(E4J_T3)
    ADD HL,BC
    EX DE,HL
    LD BC,(E4J_T3+2)
    ADC HL,BC             ; HL = the cross's high word, DE its low
    LD A,H
    OR L
    OR D
    OR E
    JR Z,e4j_io_next      ; zero: no side
    LD A,1
    BIT 7,H
    JR Z,e4j_io_sign
    LD A,0xFF
e4j_io_sign:
    LD B,A
    LD A,(E4J_ANY)
    OR A
    JR Z,e4j_io_first
    CP B
    JR Z,e4j_io_next
    OR A                  ; another sign: outside
    RET
e4j_io_first:
    LD A,B
    LD (E4J_ANY),A
e4j_io_next:
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_NOUT)
    INC A
    LD (E4J_NOUT),A
    CP B
    JP C,e4j_io_edge
    SCF
    RET

; e4j_io_corner: A = the portal's corner [A] (0xFF: the eye): HL = its u, DE
; its v (the two world coordinates kept). Keeps IX.
e4j_io_corner:
    CP 0xFF
    JR NZ,e4j_ioc_corner
    LD HL,E4J_EX
    JR e4j_ioc_pick
e4j_ioc_corner:
    LD HL,(E4J_PP)
    LD E,A
    LD D,0
    ADD HL,DE
    LD L,(HL)
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL             ; 6 x the corner
    LD DE,(E4J_CORN)
    ADD HL,DE
e4j_ioc_pick:
    ; HL -> x, y, z: drop the axis
    LD A,(E4J_PLANE)
    OR A
    JR NZ,e4j_ioc_not_x
    INC HL
    INC HL                ; (y, z)
    JR e4j_ioc_two
e4j_ioc_not_x:
    DEC A
    JR NZ,e4j_ioc_two     ; z dropped: (x, y)
    ; y dropped: (x, z)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    INC HL
    INC HL
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    RET
e4j_ioc_two:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    RET

; --- A polygon: its corners seen, clipped, projected, into rows ---

; e4j_poly: the polygon whose B corner numbers are at HL (slot 1): PLO/PHI
; per band row (lo >= hi: none) and its projected points at SCR (NPTS of
; them). CF = 1 when nothing of it is in front of the eye. A polygon whose
; corners are all inside the clip planes takes their projections as they are.
e4j_poly:
    LD (E4J_PP),HL
    LD A,B
    LD (E4J_NPTS),A
    LD C,0
    IF E3D_THINGS
    LD A,(E4J_FLAGS)
    AND 32
    JR Z,e4j_pg_unsh
    EXX
    LD DE,E4J_SCR
    EXX
    LD D,0xFF
e4j_pg_sh:
    LD A,(HL)
    INC HL
    EXX
    LD L,A
    LD H,0
    ADD HL,HL
    LD BC,(E4J_IDS)
    ADD HL,BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD H,B
    LD L,C
    ADD HL,HL
    ADD HL,BC
    ADD HL,HL
    ADD HL,HL
    LD BC,E4J_GC+E4J_GC_PX
    ADD HL,BC
    LDI
    LDI
    LDI
    LDI
    INC HL
    LD A,(HL)
    EXX
    LD E,A
    OR C
    LD C,A
    LD A,D
    AND E
    LD D,A
    DJNZ e4j_pg_sh
    LD A,D
    OR A
    SCF
    RET NZ
    LD A,C
    OR A
    JP Z,e4j_raster
    JR e4j_pg_clip
e4j_pg_unsh:
    ENDIF
    LD A,0xFF
    LD (E4J_AND),A
    LD DE,E4J_SCR
e4j_pg_corner:
    LD A,(HL)
    INC HL
    PUSH HL
    PUSH BC
    PUSH DE
    CALL e4j_corner       ; HL = its entry
    LD DE,E4J_GC_PX
    ADD HL,DE
    POP DE
    LDI
    LDI
    LDI
    LDI                   ; HL = entry + 10 (SEEN), DE = next SCR
    INC HL                ; E4J_GC_CLIP
    POP BC
    LD A,(HL)
    OR C
    LD C,A
    LD A,(E4J_AND)
    AND (HL)
    LD (E4J_AND),A
    POP HL
    DJNZ e4j_pg_corner
    LD A,(E4J_AND)
    OR A
    SCF
    RET NZ                ; all outside one plane
    LD A,C
    OR A
    JP Z,e4j_raster       ; inside every plane: SCR is ready, PA not needed
e4j_pg_clip:
    IF E3D_THINGS
    LD A,C
    LD (E4J_OR),A
    ENDIF
    LD HL,(E4J_PP)
    LD A,(E4J_NPTS)
    LD B,A
    LD DE,E4J_PA
e4j_pg_pa:
    LD A,(HL)
    INC HL
    PUSH HL
    PUSH BC
    PUSH DE
    PUSH AF
    CALL e4j_cache_at
    POP AF
    POP DE
    LD BC,6
    LDIR
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    POP BC
    POP HL
    DJNZ e4j_pg_pa
    ; clip: the near plane, then the guard band
    LD HL,E4J_PA
    LD (E4J_SRC),HL
    LD HL,E4J_PB
    LD (E4J_DST),HL
    XOR A
e4j_pg_plane:
    LD (E4J_PLANE),A
    IF E3D_THINGS
    LD HL,E4J_OR
    SRL (HL)
    JR NC,e4j_pg_pnext
    ENDIF
    CALL e4j_clip
    LD A,(E4J_NPTS)
    CP 3
    RET C
e4j_pg_pnext:
    LD A,(E4J_PLANE)
    INC A
    CP 5
    JR C,e4j_pg_plane
    CALL e4j_project
    JP e4j_raster

; e4j_corner: corner A of the cell: HL = its entry in the frame's corner cache
; (camera-space point, projection, clip outcode), worked out now unless the
; frame has it.
e4j_corner:
    CALL e4j_cache_at
    PUSH HL
    LD DE,E4J_GC_SEEN
    ADD HL,DE
    LD A,(HL)
    POP HL
    OR A
    RET NZ
    ; transform: its world point (6 x its number in the cell, from CORN) less
    ; the eye, onto the axes
    PUSH HL
    LD A,(E4J_PROJK)
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    LD DE,(E4J_CORN)
    ADD HL,DE
    LD DE,E4J_DVEC
    LD B,3
    LD IX,E4J_EX
e4j_cn_d:
    LD A,(HL)
    SUB (IX+0)
    LD (DE),A
    INC HL
    INC DE
    LD A,(HL)
    SBC A,(IX+1)
    LD (DE),A
    INC HL
    INC DE
    INC IX
    INC IX
    DJNZ e4j_cn_d         ; DVEC = dx, dy, dz
    POP HL
    PUSH HL
    LD IX,E4J_RIGHT
    CALL e4j_dot12
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD IX,E4J_UP
    CALL e4j_dot12
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD IX,E4J_FWD
    CALL e4j_dot12
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    LD DE,-5
    ADD HL,DE             ; the entry
    PUSH HL
    POP IX
    PUSH HL
    CALL e4j_corner_proj
    ; its outcode against the clip planes (as e4j_dist has them): bit 0 z < 4,
    ; 1 x + 4 z < 0, 2 4 z - x < 0, 3 4 z - y < 0, 4 y + 4 z < 0
    LD L,(IX+E4J_PT_Z)
    LD H,(IX+E4J_PT_Z+1)
    LD C,0
    LD DE,E4J_NEAR
    CALL e4j_cmp16
    JR NC,e4j_cn_far
    SET 0,C
e4j_cn_far:
    CALL e4j_sx_hl
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D
    LD (E4J_Z4),HL
    LD (E4J_Z4+2),DE
    PUSH BC
    LD L,(IX+E4J_PT_X)
    LD H,(IX+E4J_PT_X+1)
    CALL e4j_cn_signs     ; A: bit 0 c + 4z < 0, bit 1 4z - c < 0
    POP BC
    RLCA
    OR C
    LD C,A
    PUSH BC
    LD L,(IX+E4J_PT_Y)
    LD H,(IX+E4J_PT_Y+1)
    CALL e4j_cn_signs
    POP BC
    ; y: bit 4 for y + 4z, bit 3 for 4z - y
    LD B,A
    AND 1
    RLCA
    RLCA
    RLCA
    RLCA
    OR C
    LD C,A
    LD A,B
    AND 2
    RLCA
    RLCA
    OR C
    LD C,A
    LD (IX+E4J_GC_CLIP),C
    LD (IX+E4J_GC_SEEN),1
    POP HL
    RET

; e4j_cn_signs: for c = HL: A bit 0 when c + Z4 < 0, bit 1 when Z4 - c < 0.
; Keeps IX.
e4j_cn_signs:
    LD B,H
    LD C,L
    LD A,B
    ADD A,A
    SBC A,A               ; c's sign, a byte
    LD E,A
    ; c + Z4
    LD HL,(E4J_Z4)
    ADD HL,BC
    LD HL,(E4J_Z4+2)
    LD D,0
    ADC A,L               ; (only the sign of the high word matters: high = Z4 high + ext + carry)
    LD A,H
    ADC A,E
    LD D,A                ; the sum's top byte
    ; Z4 - c
    LD HL,(E4J_Z4)
    OR A
    SBC HL,BC
    LD HL,(E4J_Z4+2)
    LD A,L
    SBC A,E
    LD A,H
    SBC A,E
    ; A = the difference's top byte, D = the sum's
    RLCA
    AND 1                 ; bit 0: Z4 - c < 0
    RLCA                  ; to bit 1
    BIT 7,D
    RET Z
    OR 1
    RET

; e4j_corner_proj: the projection of the camera-space point at IX into its
; entry (+6, +8): saturated, x 0x8000 when it is behind the near plane.
e4j_corner_proj:
    PUSH IX
    POP HL
    LD DE,E4J_GC_PX
    ADD HL,DE
    PUSH HL
    LD L,(IX+E4J_PT_Z)
    LD H,(IX+E4J_PT_Z+1)
    LD DE,E4J_NEAR
    CALL e4j_cmp16
    JR NC,e4j_cp_front
    POP HL
    LD (HL),0x00
    INC HL
    LD (HL),0x80
    RET
e4j_cp_front:
    LD L,(IX+E4J_PT_X)
    LD H,(IX+E4J_PT_X+1)
    CALL e4j_cp_ratio
    LD DE,2560
    CALL e4j_sat_add
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    LD L,(IX+E4J_PT_Y)
    LD H,(IX+E4J_PT_Y+1)
    CALL e4j_cp_ratio
    CALL e4j_neg_hl
    LD DE,1920
    CALL e4j_sat_add
    EX DE,HL
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    RET

; e4j_cp_ratio: HL = 2560 HL / z (z at IX), saturated to +-32767.
e4j_cp_ratio:
    LD A,H
    PUSH AF               ; its sign (z > 0)
    LD DE,2560
    CALL e4j_muls
    LD C,(IX+E4J_PT_Z)
    LD B,(IX+E4J_PT_Z+1)
    CALL e4j_divs
    POP BC
    RET NC
    LD HL,32767
    BIT 7,B
    RET Z
    LD HL,-32767
    RET

; e4j_sat_add: HL = HL + DE, saturated to +-32767 (DE small).
e4j_sat_add:
    OR A
    ADC HL,DE
    RET PO                ; no overflow
    LD HL,32767
    BIT 7,D
    RET Z
    LD HL,-32767
    RET

; e4j_dot12: DE = (DVEC . axis at IX) >> 12, the sum in 32 bits.
e4j_dot12:
    PUSH IY
    PUSH IX
    POP IY
    LD HL,E4J_DVEC
    CALL e4j_vdot
    POP IY
    CALL e4j_sla2
    JP e4j_sla2

e4j_add_t2:
    LD BC,(E4J_T2)
    ADD HL,BC
    LD (E4J_T2),HL
    LD HL,(E4J_T2+2)
    ADC HL,DE
    LD (E4J_T2+2),HL
    RET

; --- 32-bit helpers (DE:HL, DE the high word) ---

; e4j_sx_hl: DE:HL = HL sign-extended.
e4j_sx_hl:
    LD DE,0
    BIT 7,H
    RET Z
    DEC DE
    RET

; e4j_add_bc: DE:HL += BC sign-extended. Clobbers A, BC.
e4j_add_bc:
    LD A,B
    ADD A,A
    SBC A,A
    ADD HL,BC
    LD B,A
    LD C,A
    EX DE,HL
    ADC HL,BC
    EX DE,HL
    RET

; e4j_sub_bc: DE:HL -= BC sign-extended. Clobbers A, BC.
e4j_sub_bc:
    LD A,B
    ADD A,A
    SBC A,A
    OR A
    SBC HL,BC
    LD B,A
    LD C,A
    EX DE,HL
    SBC HL,BC
    EX DE,HL
    RET

; e4j_neg32: DE:HL = -DE:HL. Clobbers A.
e4j_neg32:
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

; e4j_neg_hl: HL = -HL. Clobbers A.
e4j_neg_hl:
    XOR A
    SUB L
    LD L,A
    SBC A,A
    SUB H
    LD H,A
    RET

; e4j_abs_hl: HL = |HL|. Clobbers A.
e4j_abs_hl:
    BIT 7,H
    RET Z
    JR e4j_neg_hl

; e4j_sra32: DE:HL >>= A (arithmetic, A > 0). Clobbers A.
e4j_sra32:
    SRA D
    RR E
    RR H
    RR L
    DEC A
    JR NZ,e4j_sra32
    RET

; e4j_sla32: DE:HL <<= A (A > 0). Clobbers A.
e4j_sla32:
    CP 8
    JR C,e4j_sl_bit
    LD D,E                ; eight bits: a byte up
    LD E,H
    LD H,L
    LD L,0
    SUB 8
    RET Z
    JR e4j_sla32
e4j_sl_bit:
    ADD HL,HL
    RL E
    RL D
    DEC A
    JR NZ,e4j_sl_bit
    RET

; e4j_ld32: DE:HL = the 32-bit value at IX. e4j_st32: the 32-bit value at IX = DE:HL.
e4j_ld32:
    LD L,(IX+0)
    LD H,(IX+1)
    LD E,(IX+2)
    LD D,(IX+3)
    RET
e4j_st32:
    LD (IX+0),L
    LD (IX+1),H
    LD (IX+2),E
    LD (IX+3),D
    RET

; e4j_add32_ix: DE:HL += the 32-bit value at IX. Clobbers BC.
e4j_add32_ix:
    LD C,(IX+0)
    LD B,(IX+1)
    ADD HL,BC
    LD C,(IX+2)
    LD B,(IX+3)
    EX DE,HL
    ADC HL,BC
    EX DE,HL
    RET

; e4j_cmp16: CF = 1 when HL < DE (signed). Keeps HL, DE. Clobbers A.
e4j_cmp16:
    LD A,H
    XOR D
    JP M,e4j_c16_signs
    LD A,L
    SUB E
    LD A,H
    SBC A,D
    RET
e4j_c16_signs:
    ; signs differ: HL < DE when HL is negative
    LD A,H
    RLA
    RET

; --- Arithmetic: the math port's when MATHON, else the job's own ---

; e4j_muls: DE:HL = HL x DE, signed. Clobbers A, BC.
e4j_muls:
    IF E3D_THINGS == 0
    JP e4j_muls_hw        ; (set by e4j_run)
    ENDIF
e4j_muls_hw:
    LD B,H
    LD C,0x13
    OUT (C),L             ; X = HL
    LD B,D
    LD C,0x73
    OUT (C),E             ; MULS by DE
    LD HL,(0xFFFC)
    LD DE,(0xFFFE)
    RET
    IF E3D_THINGS == 0
e4j_muls_sw:
    LD A,H
    XOR D
    PUSH AF               ; the product's sign
    CALL e4j_abs_hl
    EX DE,HL
    CALL e4j_abs_hl
    LD B,H
    LD C,L
    CALL e4j_mulu_sw      ; DE:HL = BC x DE... (BC = |DE|, DE = |HL|)
    POP AF
    RLA
    RET NC
    JP e4j_neg32
    ENDIF

; e4j_mulu: DE:HL = HL x DE, unsigned. Clobbers A, BC.
e4j_mulu:
    IF E3D_THINGS == 0
    JP e4j_mulu_hw        ; (set by e4j_run)
    ENDIF
e4j_mulu_hw:
    LD B,H
    LD C,0x13
    OUT (C),L
    LD B,D
    LD C,0x53
    OUT (C),E             ; MULU
    LD HL,(0xFFFC)
    LD DE,(0xFFFE)
    RET
    IF E3D_THINGS == 0
e4j_mulu_hl:
    LD B,H
    LD C,L
; e4j_mulu_sw: DE:HL = BC x DE, unsigned (shift and add). Clobbers A.
e4j_mulu_sw:
    LD HL,0
    LD A,16
e4j_mu_loop:
    ADD HL,HL
    RL E
    RL D
    JR NC,e4j_mu_skip
    ADD HL,BC
    JR NC,e4j_mu_skip
    INC DE
e4j_mu_skip:
    DEC A
    JR NZ,e4j_mu_loop
    RET
    ENDIF

; e4j_divs: HL = (DE:HL) / BC, signed, toward zero; DE = the remainder (the
; dividend's sign). CF = 1 when the quotient does not fit 16 bits or BC = 0
; (HL, DE then 0). Clobbers A, BC.
e4j_divs:
    IF E3D_THINGS == 0
    JP e4j_divs_hw        ; (set by e4j_run)
    ENDIF
e4j_divs_hw:
    PUSH BC
    LD B,H
    LD C,0x13
    OUT (C),L             ; X low
    LD B,D
    LD C,0x33
    OUT (C),E             ; X high
    POP BC
    LD A,C
    LD C,0xB3
    OUT (C),A             ; DIVS by BC (B the divisor's high byte)
    IN A,(C)              ; the status: 0 done
    LD HL,(0xFFFC)
    LD DE,(0xFFFE)
    OR A
    RET Z
    SCF
    RET
    IF E3D_THINGS == 0
e4j_divs_sw:
    LD A,B
    OR C
    JR Z,e4j_dv_over
    LD A,D
    LD (E4J_DSIGN),A
    XOR B
    LD (E4J_QSIGN),A
    BIT 7,D
    CALL NZ,e4j_neg32     ; |dividend|
    BIT 7,B
    JR Z,e4j_dv_bpos
    XOR A
    SUB C
    LD C,A
    SBC A,A
    SUB B
    LD B,A                ; |divisor|
e4j_dv_bpos:
    ; the high word first: (0:DE) / BC must be 0 for a 16-bit quotient
    PUSH HL
    LD HL,0
    CALL e4j_udiv         ; (HL:DE) / BC: DE = quotient, HL = remainder
    LD A,D
    OR E
    POP DE                ; the low word
    JR NZ,e4j_dv_over
    CALL e4j_udiv         ; (rem:low) / BC
    EX DE,HL              ; HL = |quotient|, DE = |remainder|
    LD A,(E4J_QSIGN)
    RLA
    JR NC,e4j_dv_qpos
    ; negative: |quotient| <= 32768
    LD A,H
    CP 0x80
    JR C,e4j_dv_qneg
    JR NZ,e4j_dv_over
    LD A,L
    OR A
    JR NZ,e4j_dv_over
e4j_dv_qneg:
    CALL e4j_neg_hl
    JR e4j_dv_rem
e4j_dv_qpos:
    BIT 7,H
    JR NZ,e4j_dv_over
e4j_dv_rem:
    LD A,(E4J_DSIGN)
    RLA
    JR NC,e4j_dv_done
    EX DE,HL
    CALL e4j_neg_hl
    EX DE,HL
e4j_dv_done:
    OR A
    RET
e4j_dv_over:
    LD HL,0
    LD DE,0
    SCF
    RET

; e4j_udiv: (HL:DE) / BC, unsigned, HL < BC: DE = the quotient, HL the
; remainder. Clobbers A.
e4j_udiv:
    LD A,16
e4j_ud_loop:
    SLA E
    RL D
    ADC HL,HL
    JR C,e4j_ud_sub
    OR A
    SBC HL,BC
    JR NC,e4j_ud_set
    ADD HL,BC
    DEC A
    JR NZ,e4j_ud_loop
    RET
e4j_ud_sub:
    OR A
    SBC HL,BC
e4j_ud_set:
    INC E
    DEC A
    JR NZ,e4j_ud_loop
    RET
    ENDIF

; e4j_q14: HL = (HL x DE) >> 14, signed (floor). Clobbers A, BC, DE.
e4j_q14:
    CALL e4j_muls
    CALL e4j_sla2
    EX DE,HL
    RET

; e4j_sla2: DE:HL <<= 2.
e4j_sla2:
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D
    RET

; e4j_floordiv: HL = floor((DE:HL) / BC), BC > 0; DE = the remainder (0 to
; BC - 1). CF = 1 when the quotient does not fit. Clobbers A.
e4j_floordiv:
    PUSH BC
    CALL e4j_divs
    POP BC
    RET C
    BIT 7,D
    RET Z                 ; a remainder >= 0: the truncation is the floor
    DEC HL
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    OR A
    RET

; --- Clipping ---

; e4j_dist: DE:HL = the point at HL's distance from clip plane PLANE (inside
; >= 0): z - 4; x + 4 z; 4 z - x; 4 z - y; y + 4 z. Clobbers A, BC, IX.
e4j_dist:
    PUSH HL
    POP IX
    LD L,(IX+E4J_PT_Z)
    LD H,(IX+E4J_PT_Z+1)
    CALL e4j_sx_hl
    LD A,(E4J_PLANE)
    OR A
    JR NZ,e4j_ds_guard
    LD BC,E4J_NEAR
    JP e4j_sub_bc
e4j_ds_guard:
    CALL e4j_sla2         ; 4 z
    LD A,(E4J_PLANE)
    LD C,(IX+E4J_PT_X)
    LD B,(IX+E4J_PT_X+1)
    CP 3
    JR C,e4j_ds_c
    LD C,(IX+E4J_PT_Y)
    LD B,(IX+E4J_PT_Y+1)
e4j_ds_c:
    CP 1
    JP Z,e4j_add_bc
    CP 4
    JP Z,e4j_add_bc
    JP e4j_sub_bc

; e4j_inside: CF = 1 when the point at HL is outside plane PLANE (its distance
; < 0). Keeps HL.
e4j_inside:
    PUSH HL
    CALL e4j_dist
    POP HL
    BIT 7,D
    SCF
    RET NZ
    OR A
    RET

; e4j_clip: the NPTS points at SRC clipped by plane PLANE into DST (when one is
; outside), NPTS the new count (0 when fewer than 3), SRC and DST swapped.
e4j_clip:
    LD HL,(E4J_SRC)
    LD A,(E4J_NPTS)
    LD B,A
e4j_cl_any:
    PUSH BC
    CALL e4j_inside
    POP BC
    JR C,e4j_cl_go
    LD DE,8
    ADD HL,DE
    DJNZ e4j_cl_any
    RET                   ; all inside: unchanged
e4j_cl_go:
    XOR A
    LD (E4J_NOUT),A
    LD (E4J_ANY),A        ; the point index i
    IF E3D_THINGS
    LD HL,(E4J_SRC)
    LD (E4J_PP),HL
    CALL e4j_inside
    LD A,0
    RLA
    LD (E4J_QOUT),A
e4j_cl_point:
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    CP B
    JR C,e4j_cl_qnext
    LD HL,(E4J_SRC)
    JR e4j_cl_qset
e4j_cl_qnext:
    LD HL,(E4J_PP)
    LD DE,8
    ADD HL,DE
e4j_cl_qset:
    LD (E4J_PQ),HL
    LD A,(E4J_QOUT)
    LD (E4J_KA),A
    OR A
    JR NZ,e4j_cl_pout
    LD HL,(E4J_PP)
    CALL e4j_cl_emit
e4j_cl_pout:
    LD HL,(E4J_PQ)
    CALL e4j_inside
    LD A,0
    RLA
    LD (E4J_QOUT),A
    LD B,A
    LD A,(E4J_KA)
    CP B
    CALL NZ,e4j_crossing
    LD HL,(E4J_PQ)
    LD (E4J_PP),HL
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    LD (E4J_ANY),A
    CP B
    JR C,e4j_cl_point
    ELSE
e4j_cl_point:
    ; p = SRC + 8 i, q = SRC + 8 ((i + 1) mod n)
    LD A,(E4J_ANY)
    CALL e4j_cl_at
    LD (E4J_PP),HL
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    CP B
    JR C,e4j_cl_q
    XOR A
e4j_cl_q:
    CALL e4j_cl_at
    LD (E4J_PQ),HL
    LD HL,(E4J_PP)
    CALL e4j_inside
    LD A,0
    RLA
    LD (E4J_KA),A         ; 1 when p is outside
    OR A
    JR NZ,e4j_cl_pout
    ; p inside: keep it
    LD HL,(E4J_PP)
    CALL e4j_cl_emit
e4j_cl_pout:
    LD HL,(E4J_PQ)
    CALL e4j_inside
    LD A,0
    RLA
    LD B,A
    LD A,(E4J_KA)
    CP B
    CALL NZ,e4j_crossing
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    LD (E4J_ANY),A
    CP B
    JR C,e4j_cl_point
    ENDIF
    ; swap the buffers
    LD HL,(E4J_SRC)
    LD DE,(E4J_DST)
    LD (E4J_SRC),DE
    LD (E4J_DST),HL
    LD A,(E4J_NOUT)
    CP 3
    JR NC,e4j_cl_count
    XOR A
e4j_cl_count:
    LD (E4J_NPTS),A
    RET

; e4j_cl_at: HL = SRC + 8 A.
e4j_cl_at:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(E4J_SRC)
    ADD HL,DE
    RET

; e4j_cl_emit: the 8-byte point at HL to DST[NOUT].
e4j_cl_emit:
    PUSH HL
    LD A,(E4J_NOUT)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(E4J_DST)
    ADD HL,DE
    EX DE,HL
    POP HL
    LD BC,8
    LDIR
    LD A,(E4J_NOUT)
    INC A
    LD (E4J_NOUT),A
    RET

; e4j_before: CF = 1 when the point at HL comes before the point at DE (x,
; then y, then z, signed). Keeps HL, DE.
e4j_before:
    PUSH HL
    PUSH DE
    LD B,3
e4j_bf_coord:
    PUSH BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    EX (SP),HL            ; (SP) = the next of DE's point, HL = the next of HL's
    PUSH HL
    LD H,B
    LD L,C
    CALL e4j_cmp16        ; HL's coordinate < DE's?
    JR C,e4j_bf_yes
    OR A
    SBC HL,DE
    POP HL
    POP DE
    POP BC
    JR NZ,e4j_bf_no
    DJNZ e4j_bf_coord
    POP DE
    POP HL
    OR A                  ; equal: not before
    RET
e4j_bf_yes:
    POP HL
    POP DE
    POP BC
    POP DE
    POP HL
    SCF
    RET
e4j_bf_no:
    POP DE
    POP HL
    OR A
    RET

; e4j_crossing: the point where p-q crosses the plane, to DST: worked out from
; the edge's two corners when p and q lie on one edge of the polygon, else from
; p and q; the two in coordinate order.
e4j_crossing:
    LD IX,(E4J_PP)
    LD IY,(E4J_PQ)
    ; the corner numbers: one edge when none is 0xFF and there are two of them
    LD A,(IX+E4J_PT_KA)
    LD (E4J_KA),A
    LD B,(IX+E4J_PT_KB)
    LD C,0xFF             ; the second number seen
    CP 0xFF
    JR Z,e4j_cr_points
    LD A,B
    CP 0xFF
    JR Z,e4j_cr_points
    LD A,(E4J_KA)
    CP B
    JR Z,e4j_cr_p1
    LD C,B
e4j_cr_p1:
    LD A,(IY+E4J_PT_KA)
    CALL e4j_cr_take
    JR C,e4j_cr_points
    LD A,(IY+E4J_PT_KB)
    CALL e4j_cr_take
    JR C,e4j_cr_points
    LD A,C
    CP 0xFF
    JR Z,e4j_cr_points    ; one number only
    ; the edge (KA, C): its corners from the cache, in coordinate order
    LD A,(E4J_KA)
    CP C
    JR C,e4j_cr_order
    LD B,A
    LD A,C
    LD C,B
e4j_cr_order:
    LD (E4J_KA),A         ; the smaller number
    LD A,C
    LD (E4J_KB),A
    LD A,(E4J_KA)
    CALL e4j_cache_at
    PUSH HL
    LD A,(E4J_KB)
    CALL e4j_cache_at
    EX DE,HL
    POP HL
    JR e4j_cr_ends
e4j_cr_points:
    LD A,0xFF
    LD (E4J_KA),A
    LD (E4J_KB),A
    LD HL,(E4J_PP)
    LD DE,(E4J_PQ)
e4j_cr_ends:
    CALL e4j_before
    JR C,e4j_cr_ab
    EX DE,HL
e4j_cr_ab:
    LD (E4J_CA),HL
    LD (E4J_CB),DE
    ; their distances, halved together until their difference fits 15 bits
    CALL e4j_dist
    LD (E4J_DP),HL
    LD (E4J_DP+2),DE
    LD HL,(E4J_CB)
    CALL e4j_dist
    LD (E4J_DQ),HL
    LD (E4J_DQ+2),DE
e4j_cr_fit:
    ; d = da - db
    LD HL,(E4J_DP)
    LD BC,(E4J_DQ)
    OR A
    SBC HL,BC
    EX DE,HL
    LD HL,(E4J_DP+2)
    LD BC,(E4J_DQ+2)
    SBC HL,BC             ; HL:DE = da - db
    ; fits when the high word is the low word's sign
    LD A,D
    ADD A,A
    SBC A,A               ; 0 or 0xFF
    CP H
    JR NZ,e4j_cr_halve
    CP L
    JR NZ,e4j_cr_halve
    LD A,D                ; -32768: |d| = 32768 is too much
    CP 0x80
    JR NZ,e4j_cr_fits
    LD A,E
    OR A
    JR NZ,e4j_cr_fits
e4j_cr_halve:
    LD IX,E4J_DP
    CALL e4j_cr_half
    LD IX,E4J_DQ
    CALL e4j_cr_half
    JR e4j_cr_fit
e4j_cr_fits:
    LD (E4J_DEN),DE
    LD HL,(E4J_DP)
    LD (E4J_DA),HL
    ; x, y, z: a + (b - a) da / den
    LD HL,(E4J_CA)
    LD DE,(E4J_CB)
    LD B,3
    LD A,(E4J_NOUT)
    PUSH AF
    PUSH BC
    PUSH HL
    PUSH DE
    ; the destination
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(E4J_DST)
    ADD HL,DE
    LD (E4J_T3),HL
    POP DE
    POP HL
    POP BC
e4j_cr_coord:
    PUSH BC
    PUSH HL
    PUSH DE
    LD C,(HL)
    INC HL
    LD B,(HL)             ; a
    EX DE,HL
    LD E,(HL)
    INC HL
    LD D,(HL)             ; b
    EX DE,HL
    PUSH BC
    OR A
    SBC HL,BC             ; b - a
    IF E3D_THINGS
    LD A,H
    OR L
    JR Z,e4j_crc_same
    ENDIF
    LD DE,(E4J_DA)
    CALL e4j_muls
    LD BC,(E4J_DEN)
    CALL e4j_divs
e4j_crc_same:
    POP BC
    ADD HL,BC             ; a + ...
    EX DE,HL
    LD HL,(E4J_T3)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (E4J_T3),HL
    POP DE
    POP HL
    INC HL
    INC HL
    INC DE
    INC DE
    POP BC
    DJNZ e4j_cr_coord
    LD HL,(E4J_T3)
    LD A,(E4J_KA)
    LD (HL),A
    INC HL
    LD A,(E4J_KB)
    LD (HL),A
    POP AF
    INC A
    LD (E4J_NOUT),A
    RET

; e4j_cr_take: a corner number A of q into the pair (KA, C); CF = 1 when it is
; 0xFF or a third one.
e4j_cr_take:
    CP 0xFF
    SCF
    RET Z
    LD B,A
    LD A,(E4J_KA)
    CP B
    RET Z                 ; CF = 0
    LD A,C
    CP 0xFF
    JR NZ,e4j_ct_second
    LD C,B
    OR A
    RET
e4j_ct_second:
    CP B
    RET Z
    SCF
    RET

; e4j_cr_half: the s32 at IX >>= 1 (arithmetic).
e4j_cr_half:
    SRA (IX+3)
    RR (IX+2)
    RR (IX+1)
    RR (IX+0)
    RET

; e4j_cache_at: HL = the frame cache's entry of the cell's corner A (its number
; in the level from IDS); PROJK = A.
e4j_cache_at:
    LD (E4J_PROJK),A
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,(E4J_IDS)
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; its number in the level
    EX DE,HL
    ADD HL,HL
    ADD HL,HL             ; 4 n
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 n
    LD DE,E4J_GC
    ADD HL,DE
    RET

; --- Projection and rows ---

; e4j_project: the NPTS points at SRC to SCR: x = 2560 + 2560 px / pz, y =
; 1920 - 2560 py / pz (16ths of a pixel, toward zero).
e4j_project:
    LD HL,(E4J_SRC)
    LD DE,E4J_SCR
    LD A,(E4J_NPTS)
    LD B,A
e4j_pj_point:
    PUSH BC
    PUSH DE
    PUSH HL
    POP IX
    PUSH IX
    LD L,(IX+E4J_PT_X)
    LD H,(IX+E4J_PT_X+1)
    CALL e4j_pj_ratio
    LD DE,2560
    ADD HL,DE
    EX DE,HL
    POP IX
    POP HL                ; the destination
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    PUSH HL
    PUSH IX
    LD L,(IX+E4J_PT_Y)
    LD H,(IX+E4J_PT_Y+1)
    CALL e4j_pj_ratio
    EX DE,HL
    LD HL,1920
    OR A
    SBC HL,DE
    EX DE,HL
    POP IX
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    EX DE,HL              ; DE = the next destination
    PUSH IX
    POP HL
    LD BC,8
    ADD HL,BC
    POP BC
    DJNZ e4j_pj_point
    RET

; e4j_pj_ratio: HL = 2560 HL / z (z at IX), toward zero.
e4j_pj_ratio:
    LD DE,2560
    CALL e4j_muls
    LD C,(IX+E4J_PT_Z)
    LD B,(IX+E4J_PT_Z+1)
    JP e4j_divs

; e4j_raster: the projected polygon's pixels a band row into PLO/PHI. A row r is
; crossed by an edge when its top <= 16 r + 8 < its bottom, at x = top.x +
; floor((16 r + 8 - top.y)(bottom.x - top.x) / (bottom.y - top.y)); a row runs
; from floor((left + 7) / 16) to floor((right + 7) / 16), within 0..320. CF = 1
; when no band row has a crossing (nothing to draw).
e4j_raster:
    ; its top and bottom: the least and greatest y
    LD IX,E4J_SCR
    LD A,(E4J_NPTS)
    LD B,A
    LD HL,0x7FFF
    LD (E4J_T1),HL
    LD HL,0x8000
    LD (E4J_T1+2),HL
e4j_rw_y:
    LD L,(IX+2)
    LD H,(IX+3)
    LD DE,(E4J_T1)
    CALL e4j_cmp16
    JR NC,e4j_rw_ymax
    LD (E4J_T1),HL
e4j_rw_ymax:
    LD DE,(E4J_T1+2)
    EX DE,HL
    CALL e4j_cmp16
    JR NC,e4j_rw_ynext
    LD (E4J_T1+2),DE
e4j_rw_ynext:
    INC IX
    INC IX
    INC IX
    INC IX
    DJNZ e4j_rw_y
    ; its band rows within the cell's window: [max(RT, row(top)), min(RB + 1, row(bottom)))
    LD HL,(E4J_T1)
    CALL e4j_row_of
    LD DE,(E4J_RT)
    CALL e4j_cmp16
    JR NC,e4j_rw_pf
    EX DE,HL
e4j_rw_pf:
    LD (E4J_RF),HL
    LD HL,(E4J_T1+2)
    CALL e4j_row_of
    LD DE,(E4J_RB)
    INC DE
    CALL e4j_cmp16
    JR C,e4j_rw_pe
    EX DE,HL
e4j_rw_pe:
    LD (E4J_RE),HL
    LD DE,(E4J_RF)
    CALL e4j_cmp16
    RET C                 ; end < first: CF, nothing
    OR A
    SBC HL,DE
    SCF
    RET Z                 ; no row
    ; its rows, band-relative (PLO/PHI are written for these only)
    LD HL,(E4J_RF)
    LD DE,(E4J_R0)
    OR A
    SBC HL,DE
    LD A,L
    LD (E4J_PR0),A
    LD HL,(E4J_RE)
    OR A
    SBC HL,DE
    LD A,L
    LD (E4J_PR1),A
    ; the polygon's rows with no crossing yet
    LD HL,(E4J_RF)
    LD DE,(E4J_R0)
    OR A
    SBC HL,DE
    ADD HL,HL
    LD DE,E4J_RMIN
    ADD HL,DE
    IF E3D_THINGS
    PUSH HL
    LD DE,E4J_RMAX-E4J_RMIN
    ADD HL,DE
    EX DE,HL              ; DE = RMAX
    LD HL,(E4J_RE)
    LD BC,(E4J_RF)
    OR A
    SBC HL,BC
    LD B,L
    POP HL                ; HL = RMIN
    LD C,0x80
e4j_rw_init:
    LD (HL),0xFF
    INC HL
    LD (HL),0x7F
    INC HL
    XOR A
    LD (DE),A
    INC DE
    LD A,C
    LD (DE),A
    INC DE
    DJNZ e4j_rw_init
    ELSE
    PUSH HL
    POP IX                ; RMIN at the first row
    LD HL,(E4J_RE)
    LD DE,(E4J_RF)
    OR A
    SBC HL,DE
    LD B,L
e4j_rw_init:
    LD (IX+0),0xFF
    LD (IX+1),0x7F
    LD (IX+E4J_RMAX-E4J_RMIN),0x00
    LD (IX+E4J_RMAX-E4J_RMIN+1),0x80
    INC IX
    INC IX
    DJNZ e4j_rw_init
    ENDIF
    IF E3D_THINGS
    LD HL,(E4J_RF)
    CALL e4j_wb_centre    ; 16 RF + 8
    LD (E4J_YBM),HL
    LD HL,(E4J_RE)
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,-7
    ADD HL,DE
    LD (E4J_YTM),HL
    LD IX,E4J_SCR
    LD A,(E4J_NPTS)
    LD (E4J_ANY),A
e4j_rw_edge:
    PUSH IX
    POP IY
    LD DE,4
    ADD IY,DE
    LD A,(E4J_ANY)
    DEC A
    JR NZ,e4j_rw_qok
    LD IY,E4J_SCR
e4j_rw_qok:
    LD (E4J_PP),IY
    LD L,(IX+2)
    LD H,(IX+3)
    LD E,(IY+2)
    LD D,(IY+3)
    LD A,L
    CP E
    JR NZ,e4j_rw_ynz
    LD A,H
    CP D
    JP Z,e4j_rw_next
e4j_rw_ynz:
    CALL e4j_cmp16
    JR C,e4j_rw_ord
    EX DE,HL
    PUSH IX
    PUSH IY
    POP IX
    POP IY
e4j_rw_ord:
    LD A,D
    RLA
    JP C,e4j_rw_next
    PUSH HL
    LD HL,(E4J_YBM)
    OR A
    SBC HL,DE
    POP HL
    JP NC,e4j_rw_next
    BIT 7,H
    JR NZ,e4j_rw_keep
    PUSH DE
    LD DE,(E4J_YTM)
    OR A
    SBC HL,DE
    ADD HL,DE
    POP DE
    JP NC,e4j_rw_next
e4j_rw_keep:
    LD (E4J_TOPY),HL
    LD (E4J_BOTY),DE
    LD C,(IX+0)
    LD B,(IX+1)
    LD (E4J_TOPX),BC
    LD C,(IY+0)
    LD B,(IY+1)
    LD (E4J_BOTX),BC
    ELSE
    XOR A
    LD (E4J_ANY),A        ; the edge
e4j_rw_edge:
    ; P = SCR[i], Q = SCR[(i + 1) mod n]
    LD A,(E4J_ANY)
    CALL e4j_scr_at
    PUSH HL
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    CP B
    JR C,e4j_rw_q
    XOR A
e4j_rw_q:
    CALL e4j_scr_at
    EX DE,HL              ; DE = Q
    POP HL                ; HL = P
    ; top = the one with the smaller y; equal ys: no rows
    PUSH HL
    PUSH DE
    INC HL
    INC HL
    INC DE
    INC DE
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    EX DE,HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    EX DE,HL              ; HL = P.y, DE = Q.y
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NZ,e4j_rw_sloped
    POP DE
    POP BC
    JP e4j_rw_next
e4j_rw_sloped:
    CALL e4j_cmp16        ; CF: P.y < Q.y
    POP DE
    POP BC                ; BC = P, DE = Q
    JR C,e4j_rw_ptop
    ; Q on top
    PUSH BC
    LD H,D
    LD L,E
    POP DE
    JR e4j_rw_ends
e4j_rw_ptop:
    LD H,B
    LD L,C
e4j_rw_ends:
    ; HL = top, DE = bottom
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD (E4J_TOPX),BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD (E4J_TOPY),BC
    EX DE,HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD (E4J_BOTX),BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD (E4J_BOTY),BC
    ENDIF
    ; its rows: [max(RF, row(top)), min(RE, row(bottom)))
    IF E3D_THINGS
    LD HL,(E4J_TOPY)
    BIT 7,H
    JR NZ,e4j_rwf_rf
    LD DE,(E4J_YBM)
    EX DE,HL
    OR A
    SBC HL,DE
    JR NC,e4j_rwf_rf
    EX DE,HL
    CALL e4j_row_of
    JR e4j_rw_f
e4j_rwf_rf:
    LD HL,(E4J_RF)
e4j_rw_f:
    PUSH HL               ; first
    LD HL,(E4J_BOTY)
    LD DE,(E4J_YTM)
    OR A
    SBC HL,DE
    JR NC,e4j_rwe_re
    ADD HL,DE
    CALL e4j_row_of
    JR e4j_rw_e
e4j_rwe_re:
    LD HL,(E4J_RE)
e4j_rw_e:
    POP DE                ; DE = first, HL = end (both 0..240)
    OR A
    SBC HL,DE
    JP C,e4j_rw_next
    JP Z,e4j_rw_next
    ELSE
    LD HL,(E4J_TOPY)
    CALL e4j_row_of
    LD DE,(E4J_RF)
    CALL e4j_cmp16
    JR NC,e4j_rw_f
    EX DE,HL
e4j_rw_f:
    PUSH HL               ; first
    LD HL,(E4J_BOTY)
    CALL e4j_row_of
    LD DE,(E4J_RE)
    CALL e4j_cmp16
    JR C,e4j_rw_e
    EX DE,HL
e4j_rw_e:
    POP DE                ; DE = first, HL = end
    CALL e4j_cmp16
    JP C,e4j_rw_next
    OR A
    SBC HL,DE
    JP Z,e4j_rw_next
    ENDIF
    LD A,L
    LD (E4J_NOUT),A       ; the rows it crosses
    LD (E4J_T2),DE        ; its first row
    ; dx, dy
    LD HL,(E4J_BOTX)
    LD DE,(E4J_TOPX)
    OR A
    SBC HL,DE
    LD (E4J_DX),HL
    LD HL,(E4J_BOTY)
    LD DE,(E4J_TOPY)
    OR A
    SBC HL,DE
    LD (E4J_DY),HL
    ; the first crossing: floor((16 first + 8 - top.y) dx / dy)
    LD HL,(E4J_T2)
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,8
    ADD HL,DE
    LD DE,(E4J_TOPY)
    OR A
    SBC HL,DE
    LD DE,(E4J_DX)
    CALL e4j_muls
    LD BC,(E4J_DY)
    CALL e4j_floordiv
    LD (E4J_QR),DE
    LD DE,(E4J_TOPX)
    ADD HL,DE
    LD (E4J_QX),HL
    ; the step a row, when it crosses more than one: floor(16 dx / dy)
    LD A,(E4J_NOUT)
    DEC A
    JR Z,e4j_rw_one
    LD HL,(E4J_DX)
    CALL e4j_sx_hl
    LD A,4
    CALL e4j_sla32
    LD BC,(E4J_DY)
    CALL e4j_floordiv
    LD (E4J_SQ),HL
    LD (E4J_SR),DE
e4j_rw_one:
    ; RMIN at its first row
    LD HL,(E4J_T2)
    LD DE,(E4J_R0)
    OR A
    SBC HL,DE
    ADD HL,HL
    LD DE,E4J_RMIN
    ADD HL,DE
    PUSH HL
    POP IX
    ; HL = x; alternate set: HL' = the remainder, DE' = its step, BC' = -dy
    LD HL,(E4J_DY)
    CALL e4j_neg_hl
    PUSH HL
    EXX
    LD HL,(E4J_QR)
    LD DE,(E4J_SR)
    POP BC
    IF E3D_THINGS
    ADD HL,BC             ; biased remainder: QR - DY in [-DY, -1]
    ENDIF
    EXX
    LD HL,(E4J_QX)
    LD A,(E4J_NOUT)
    LD B,A
e4j_rw_row:
    ; min: x < RMIN?
    LD E,(IX+0)
    LD D,(IX+1)
    LD A,H
    XOR D
    JP M,e4j_rw_mins
    LD A,L
    SUB E
    LD A,H
    SBC A,D
    JR NC,e4j_rw_max
    JR e4j_rw_setmin
e4j_rw_mins:
    BIT 7,H
    JR Z,e4j_rw_max
e4j_rw_setmin:
    LD (IX+0),L
    LD (IX+1),H
e4j_rw_max:
    ; max: RMAX < x?
    LD E,(IX+E4J_RMAX-E4J_RMIN)
    LD D,(IX+E4J_RMAX-E4J_RMIN+1)
    LD A,H
    XOR D
    JP M,e4j_rw_maxs
    LD A,E
    SUB L
    LD A,D
    SBC A,H
    JR NC,e4j_rw_step
    JR e4j_rw_setmax
e4j_rw_maxs:
    BIT 7,H
    JR NZ,e4j_rw_step
e4j_rw_setmax:
    LD (IX+E4J_RMAX-E4J_RMIN),L
    LD (IX+E4J_RMAX-E4J_RMIN+1),H
e4j_rw_step:
    DEC B
    JR Z,e4j_rw_next
    INC IX
    INC IX
    LD DE,(E4J_SQ)
    ADD HL,DE             ; x += the step
    EXX
    ADD HL,DE             ; the remainder += its step
    IF E3D_THINGS
    JR C,e4j_rw_carry
    EXX
    JR e4j_rw_row
e4j_rw_carry:
    ADD HL,BC             ; - dy: back into [-dy, -1]
    EXX
    INC HL
    JR e4j_rw_row
    ELSE
    ADD HL,BC             ; - dy: a carry when it reaches dy
    JR C,e4j_rw_carry
    OR A
    SBC HL,BC             ; back
    EXX
    JR e4j_rw_row
e4j_rw_carry:
    EXX
    INC HL
    JR e4j_rw_row
    ENDIF
e4j_rw_next:
    IF E3D_THINGS
    LD IX,(E4J_PP)
    LD HL,E4J_ANY
    DEC (HL)
    JP NZ,e4j_rw_edge
    ELSE
    LD A,(E4J_NPTS)
    LD B,A
    LD A,(E4J_ANY)
    INC A
    LD (E4J_ANY),A
    CP B
    JP C,e4j_rw_edge
    ENDIF
    ; the polygon's rows' pixels
    LD HL,(E4J_RF)
    LD DE,(E4J_R0)
    OR A
    SBC HL,DE
    ADD HL,HL
    PUSH HL
    LD DE,E4J_RMIN
    ADD HL,DE
    PUSH HL
    POP IX
    POP HL
    LD DE,E4J_PLO
    ADD HL,DE
    PUSH HL
    POP IY
    LD HL,(E4J_RE)
    LD DE,(E4J_RF)
    OR A
    SBC HL,DE
    LD B,L
e4j_rw_px:
    IF E3D_THINGS
    LD A,B
    EX AF,AF'
    LD L,(IX+0)
    LD H,(IX+1)           ; min
    LD E,(IX+E4J_RMAX-E4J_RMIN)
    LD D,(IX+E4J_RMAX-E4J_RMIN+1) ; max
    ; max < min (signed)?
    LD A,D
    XOR H
    JP M,e4j_rwp_signs
    LD A,E
    SUB L
    LD A,D
    SBC A,H
    JR C,e4j_rw_none
    JR e4j_rwp_ok
e4j_rwp_signs:
    BIT 7,D
    JR NZ,e4j_rw_none
e4j_rwp_ok:
    PUSH DE
    CALL e4j_px_of
    LD (IY+0),L
    LD (IY+1),H
    POP HL
    CALL e4j_px_of
    LD (IY+E4J_PHI-E4J_PLO),L
    LD (IY+E4J_PHI-E4J_PLO+1),H
    JR e4j_rw_pxnext
e4j_rw_none:
    XOR A
    LD (IY+0),A
    LD (IY+1),A
    LD (IY+E4J_PHI-E4J_PLO),A
    LD (IY+E4J_PHI-E4J_PLO+1),A
e4j_rw_pxnext:
    INC IX
    INC IX
    INC IY
    INC IY
    EX AF,AF'
    LD B,A
    DJNZ e4j_rw_px
    OR A
    RET
    ELSE
    PUSH BC
    LD L,(IX+0)
    LD H,(IX+1)           ; min
    LD E,(IX+E4J_RMAX-E4J_RMIN)
    LD D,(IX+E4J_RMAX-E4J_RMIN+1) ; max
    EX DE,HL
    CALL e4j_cmp16        ; max < min: no crossing
    EX DE,HL
    JR C,e4j_rw_none
    PUSH DE
    CALL e4j_px_of
    POP DE
    PUSH HL
    EX DE,HL
    CALL e4j_px_of
    EX DE,HL
    POP HL
    LD (IY+0),L
    LD (IY+1),H
    LD (IY+E4J_PHI-E4J_PLO),E
    LD (IY+E4J_PHI-E4J_PLO+1),D
    JR e4j_rw_pxnext
e4j_rw_none:
    XOR A
    LD (IY+0),A
    LD (IY+1),A
    LD (IY+E4J_PHI-E4J_PLO),A
    LD (IY+E4J_PHI-E4J_PLO+1),A
e4j_rw_pxnext:
    INC IX
    INC IX
    INC IY
    INC IY
    POP BC
    DJNZ e4j_rw_px
    OR A
    RET
    ENDIF

; e4j_row_of: HL = floor((HL + 7) / 16).
e4j_row_of:
    LD DE,7
    ADD HL,DE
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET

; e4j_px_of: HL = floor((HL + 7) / 16) within 0..320.
e4j_px_of:
    IF E3D_THINGS
    BIT 7,H
    JR NZ,e4j_po_zero
    LD DE,7
    ADD HL,DE
    LD A,H
    CP 0x14
    JR NC,e4j_po_320
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    RET
e4j_po_320:
    LD HL,320
    RET
e4j_po_zero:
    LD HL,0
    RET
    ELSE
    CALL e4j_row_of
    BIT 7,H
    JR NZ,e4j_po_zero
    LD DE,320
    CALL e4j_cmp16
    RET C
    EX DE,HL
    RET
e4j_po_zero:
    LD HL,0
    RET
    ENDIF

    IF E3D_THINGS == 0
; e4j_scr_at: HL = SCR + 4 A.
e4j_scr_at:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,E4J_SCR
    ADD HL,DE
    RET
    ENDIF

; --- Textured faces ---

; e4j_rot: HL = (the vector at HL . the axis at IY) >> 14 (Q14 axes; the sum
; in 32 bits, floor). Clobbers A, BC, DE.
e4j_rot:
    CALL e4j_vdot
    CALL e4j_sla2
    EX DE,HL
    RET

; e4j_eyedot: DE:HL = the vector at HL . the eye (32 bits). Clobbers A, BC.
e4j_eyedot:
    PUSH IY
    LD IY,E4J_EX
    CALL e4j_vdot
    POP IY
    RET

; e4j_setup: the face at REC's constants (doc spec-units): its normal in
; camera space, dc, the shift that keeps N in 15 bits over its corners, Cz,
; the axes' gradients, the texture at the eye's foot, its pages.
e4j_setup:
    CALL e4j_su_frame
    CALL e4j_su_pages
    JR e4j_su_band

e4j_setup_shared:
    CALL e4j_su_pages
    LD A,(E4J_RX+23)
    DEC A
    CALL e4j_map1
    CALL e4j_fsa_hl
    IF E3D_THINGS == 0
    PUSH DE
    ENDIF
    LD DE,E4J_W1
    ADD HL,DE
    LD DE,E4J_NCX
    LD BC,8
    LDIR
    LD DE,E4J_AUX
    LD C,16
    LDIR
    LD A,(E4J_RX+23)
    SUB 2
    CALL e4j_map1
    IF E3D_THINGS
    CALL e4j_fsb_hl
    LD DE,E4J_W1
    ADD HL,DE
    BIT 5,(IY+0)
    JR Z,e4j_sus_ku
    LD DE,E4J_SHIFT
    LD BC,6
    LDIR
    LD DE,E4J_KU
    LD C,8
    LDIR
    RET
e4j_sus_ku:
    LD BC,6
    ADD HL,BC
    LD DE,E4J_KU
    LD C,8
    LDIR
    ELSE
    POP HL
    LD DE,E4J_W1
    ADD HL,DE
    LD DE,E4J_KU
    LD BC,8
    LDIR
    ENDIF

e4j_su_band:
    ; the largest |N| over the corners: N = ncx x2 + ncy y2 + 320 ncz, x2 =
    ; (x >> 3) - 320, y2 = 240 - (y >> 3)
    LD HL,1
    LD (E4J_MOST),HL
    LD HL,0
    LD (E4J_MOST+2),HL
    LD HL,(E4J_NCZ)
    LD DE,320
    CALL e4j_muls
    LD (E4J_T3),HL
    LD (E4J_T3+2),DE      ; 320 ncz
    LD A,(E4J_NPTS)
    LD B,A
    LD HL,E4J_SCR
e4j_su_corner:
    PUSH BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    CALL e4j_sra3
    LD DE,-320
    ADD HL,DE             ; x2
    LD DE,(E4J_NCX)
    CALL e4j_muls
    LD IX,E4J_T3
    CALL e4j_add32_ix
    LD (E4J_T2),HL
    LD (E4J_T2+2),DE
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    CALL e4j_sra3
    EX DE,HL
    LD HL,240
    OR A
    SBC HL,DE             ; y2
    LD DE,(E4J_NCY)
    CALL e4j_muls
    CALL e4j_add_t2       ; T2 = N
    LD HL,(E4J_T2)
    LD DE,(E4J_T2+2)
    BIT 7,D
    CALL NZ,e4j_neg32     ; |N|
    ; most = max(most, |N|)
    PUSH HL
    PUSH DE
    LD BC,(E4J_MOST)
    OR A
    SBC HL,BC
    EX DE,HL
    LD BC,(E4J_MOST+2)
    SBC HL,BC
    POP DE
    POP HL
    JR C,e4j_su_less
    LD (E4J_MOST),HL
    LD (E4J_MOST+2),DE
e4j_su_less:
    POP HL
    POP BC
    DJNZ e4j_su_corner
    ; the shift: the fewest bits that bring most below 2^14
    LD HL,(E4J_MOST)
    LD DE,(E4J_MOST+2)
    LD C,0
e4j_su_shift:
    LD A,D
    OR E
    JR NZ,e4j_su_more
    LD A,H
    CP 0x40
    JR C,e4j_su_shifted
e4j_su_more:
    LD A,1
    CALL e4j_sra32
    INC C
    JR e4j_su_shift
e4j_su_shifted:
    LD A,C
    LD (E4J_SHIFT),A
    ; Cz = 5 dc << (23 - shift)
    LD HL,(E4J_DC)
    LD DE,5
    CALL e4j_muls
    LD A,(E4J_SHIFT)
    LD B,A
    LD A,23
    SUB B
    JR Z,e4j_su_cz
    JR C,e4j_su_czr
    CALL e4j_sla32
    JR e4j_su_cz
e4j_su_czr:
    NEG
    CALL e4j_sra32
e4j_su_cz:
    LD (E4J_CZ),HL
    LD (E4J_CZ+2),DE
    IF E3D_THINGS == 0
    LD A,(E4J_FLAGS)
    AND 8
    RET NZ
    LD HL,(E4J_LU0)
    LD IX,E4J_LU0F
    CALL e4j_su_l0f
    LD HL,(E4J_LV0)
    LD IX,E4J_LV0F
    CALL e4j_su_l0f
    ; the steps a 16-pixel segment: 32 ncx << (16 - shift), 32 aux, 32 avx
    LD HL,(E4J_NCX)
    CALL e4j_sx_hl
    LD A,(E4J_SHIFT)
    LD B,A
    LD A,21
    SUB B
    CALL e4j_sla32
    LD (E4J_NSTEP),HL
    LD (E4J_NSTEP+2),DE
    LD HL,(E4J_AUX)
    LD IX,E4J_ASU
    CALL e4j_su_as
    LD HL,(E4J_AVX)
    LD IX,E4J_ASV
e4j_su_as:
    LD A,5
    JR e4j_su_s32
e4j_su_l0f:
    LD A,12
e4j_su_s32:
    PUSH AF
    CALL e4j_sx_hl
    POP AF
    CALL e4j_sla32
    JP e4j_st32
    ELSE
    RET
    ENDIF

e4j_su_frame:
    LD HL,(E4J_REC)
    INC HL
    INC HL
    PUSH HL
    LD IY,E4J_RIGHT
    CALL e4j_rot
    LD (E4J_NCX),HL
    POP HL
    PUSH HL
    LD IY,E4J_UP
    CALL e4j_rot
    LD (E4J_NCY),HL
    POP HL
    LD IY,E4J_FWD
    CALL e4j_rot
    LD (E4J_NCZ),HL
    LD HL,(E4J_SIDE)
    LD DE,(E4J_SIDE+2)
    CALL e4j_sla2
    EX DE,HL
    CALL e4j_neg_hl
    LD (E4J_DC),HL
    LD HL,(E4J_REC)
    LD DE,12
    ADD HL,DE
    PUSH HL
    LD IX,E4J_AUX
    CALL e4j_su_axis
    POP HL
    PUSH HL
    LD IX,E4J_KU
    CALL e4j_su_k
    POP HL
    LD DE,8
    ADD HL,DE
    PUSH HL
    LD IX,E4J_AVX
    CALL e4j_su_axis
    POP HL
    LD IX,E4J_KV
    JP e4j_su_k

e4j_su_pages:
    LD IX,(E4J_REC)
    LD A,(E4J_TEX0)
    ADD A,(IX+10)
    LD (E4J_TPAGE),A
    LD A,(E4J_BASE)
    ADD A,(IX+28)
    LD (E4J_LPAGE),A
    LD L,(IX+29)
    LD H,(IX+30)
    LD DE,E4J_W1
    ADD HL,DE
    LD (E4J_LOFF),HL
    LD A,(IX+31)
    LD (E4J_LW),A
    LD A,(IX+32)
    LD (E4J_LH),A
    LD L,(IX+34)
    LD H,(IX+35)
    LD (E4J_LU0),HL
    LD L,(IX+36)
    LD H,(IX+37)
    LD (E4J_LV0),HL
    RET

; e4j_sra3: HL >>= 3 (arithmetic).
e4j_sra3:
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET

; e4j_su_axis: the axis at HL (Q12, x y z) in camera space (>> 14): IX+0 =
; (acx 2) / 5, IX+2 = (acy 2) / 5, IX+4 = acz 128 (s32).
e4j_su_axis:
    PUSH HL
    LD IY,E4J_RIGHT
    CALL e4j_rot
    CALL e4j_su_twofifths
    LD (IX+0),L
    LD (IX+1),H
    POP HL
    PUSH HL
    LD IY,E4J_UP
    CALL e4j_rot
    CALL e4j_su_twofifths
    LD (IX+2),L
    LD (IX+3),H
    POP HL
    LD IY,E4J_FWD
    CALL e4j_rot
    CALL e4j_sx_hl
    LD A,7
    CALL e4j_sla32
    LD (IX+4),L
    LD (IX+5),H
    LD (IX+6),E
    LD (IX+7),D
    RET

; e4j_su_twofifths: HL = (2 HL) / 5, toward zero. Keeps IX.
e4j_su_twofifths:
    CALL e4j_sx_hl
    ADD HL,HL
    RL E
    RL D
    LD BC,5
    JP e4j_divs

; e4j_su_k: the s32 at IX = ((the axis at HL . eye) >> 4) + its offset (at HL
; + 6) x 256.
e4j_su_k:
    PUSH HL
    PUSH IX
    CALL e4j_eyedot
    LD A,4
    CALL e4j_sra32
    POP IX
    CALL e4j_st32
    POP HL
    LD DE,6
    ADD HL,DE
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    CALL e4j_sx_hl
    LD A,8
    CALL e4j_sla32
    CALL e4j_add32_ix
    JP e4j_st32

    IF E3D_THINGS == 0
; e4j_textured: the face's rows in the window, its texture, light and the
; colormap: exact every 16 pixels from its own span start, linear between.
e4j_textured:
    CALL e4j_slot2_cmap   ; the colormap while this face is drawn
    XOR A
e4j_tx_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
    CALL e4j_next_span
    JP C,e4j_tx_next
    LD (E4J_X0),HL
    LD (E4J_X1),DE
    ; y2 = 239 - 2 (R0 + row)
    LD A,(E4J_ROW)
    LD L,A
    LD H,0
    LD DE,(E4J_R0)
    ADD HL,DE
    ADD HL,HL
    EX DE,HL
    LD HL,239
    OR A
    SBC HL,DE
    LD (E4J_Y2),HL
    ; NROW = ncy y2 + 320 ncz
    LD DE,(E4J_NCY)
    CALL e4j_muls
    LD (E4J_NROW),HL
    LD (E4J_NROW+2),DE
    LD HL,(E4J_NCZ)
    LD DE,320
    CALL e4j_muls
    LD IX,E4J_NROW
    CALL e4j_add32_ix
    CALL e4j_st32
    JR e4j_tx_body
e4j_tx_span:
    CALL e4j_next_span
    JP C,e4j_tx_next
    LD (E4J_X0),HL
    LD (E4J_X1),DE
e4j_tx_body:
    ; the face's own span: from PLO[row], to PHI[row]
    LD A,(E4J_ROW)
    LD L,A
    LD H,0
    ADD HL,HL
    PUSH HL
    LD DE,E4J_PHI
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (E4J_SPEND),DE
    POP HL
    LD DE,E4J_PLO
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; lo
    ; sx = lo + ((x0 - lo) and not 15)
    LD HL,(E4J_X0)
    OR A
    SBC HL,DE
    LD A,L
    AND 0xF0
    LD L,A
    ADD HL,DE
    LD (E4J_SX),HL
    ; the first exact point
    CALL e4j_x2_of        ; X2 = 2 sx + 1 - 320
    CALL e4j_gradients    ; N, AU, AV at X2
    CALL e4j_exact
    CALL e4j_tx_u1u0
e4j_tx_segment:
    ; the segment's end: min(sx + 16, the span's end)
    LD HL,(E4J_SX)
    LD DE,E4J_STEP
    ADD HL,DE
    LD DE,(E4J_SPEND)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR C,e4j_tx_full
    ; the last segment, to the span's end: the gradients there afresh
    LD (E4J_EXR),DE
    EX DE,HL
    ADD HL,HL
    LD DE,1-320
    ADD HL,DE
    LD (E4J_X2),HL
    CALL e4j_gradients
    JR e4j_tx_exact
e4j_tx_full:
    LD (E4J_EXR),HL
    ; a whole segment: the gradients step
    LD IX,E4J_N
    LD IY,E4J_NSTEP
    CALL e4j_tx_adv
    LD IX,E4J_AU
    LD IY,E4J_ASU
    CALL e4j_tx_adv
    LD IX,E4J_AV
    LD IY,E4J_ASV
    CALL e4j_tx_adv
e4j_tx_exact:
    CALL e4j_exact
    ; the steps a pixel: floor((s16)(end - start) / length)
    LD HL,(E4J_EXR)
    LD DE,(E4J_SX)
    OR A
    SBC HL,DE
    LD C,L                ; the length (1..16)
    LD HL,(E4J_U1)
    LD DE,(E4J_U0)
    OR A
    SBC HL,DE
    CALL e4j_tx_step
    LD (E4J_DU),HL
    LD HL,(E4J_V1)
    LD DE,(E4J_V0)
    OR A
    SBC HL,DE
    CALL e4j_tx_step
    LD (E4J_DV),HL
    LD HL,(E4J_L1)
    LD DE,(E4J_L0)
    OR A
    SBC HL,DE
    CALL e4j_tx_step
    LD (E4J_DL),HL
    CALL e4j_tx_pixels
    ; the next segment
    CALL e4j_tx_u1u0
    LD HL,(E4J_EXR)
    LD (E4J_SX),HL
    LD DE,(E4J_X1)
    OR A
    SBC HL,DE
    JP C,e4j_tx_segment
    JP e4j_tx_span
e4j_tx_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_ROW)
    INC A
    CP B
    JP C,e4j_tx_row
    JP e4j_slot2_own
e4j_tx_u1u0:
    LD HL,E4J_U1
    LD DE,E4J_U0
    LD BC,6
    LDIR
    RET
e4j_tx_adv:
    CALL e4j_ld32
    PUSH IX
    PUSH IY
    POP IX
    CALL e4j_add32_ix
    POP IX
    JP e4j_st32

; e4j_tx_step: HL = floor(HL (s16) / C), C = 1..16. Keeps C.
e4j_tx_step:
    LD A,C
    CP 16
    JR NZ,e4j_ts_div
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    SRA H
    RR L
    RET
e4j_ts_div:
    PUSH BC
    CALL e4j_sx_hl
    LD B,0
    CALL e4j_floordiv
    POP BC
    RET

; e4j_x2_of: X2 = 2 SX + 1 - 320.
e4j_x2_of:
    LD HL,(E4J_SX)
    ADD HL,HL
    LD DE,1-320
    ADD HL,DE
    LD (E4J_X2),HL
    RET

; e4j_gradients: at X2 on this row: N = (ncx X2 + NROW) << (16 - shift), AU =
; aux X2 + auy y2 + auz, AV the same.
e4j_gradients:
    LD HL,(E4J_X2)
    LD DE,(E4J_NCX)
    CALL e4j_muls
    LD IX,E4J_NROW
    CALL e4j_add32_ix
    LD A,(E4J_SHIFT)
    LD B,A
    LD A,16
    SUB B
    JR Z,e4j_gr_n
    CALL e4j_sla32
e4j_gr_n:
    LD IX,E4J_N
    CALL e4j_st32
    LD IX,E4J_AUX
    LD IY,E4J_AU
    CALL e4j_gr_axis
    LD IX,E4J_AVX
    LD IY,E4J_AV
; e4j_gr_axis: the s32 at IY = (IX+0) X2 + (IX+2) y2 + the s32 at IX+4.
e4j_gr_axis:
    LD HL,(E4J_X2)
    LD E,(IX+0)
    LD D,(IX+1)
    CALL e4j_muls
    LD (E4J_T2),HL
    LD (E4J_T2+2),DE
    LD HL,(E4J_Y2)
    LD E,(IX+2)
    LD D,(IX+3)
    CALL e4j_muls
    CALL e4j_add_t2
    LD HL,(E4J_T2)
    LD DE,(E4J_T2+2)
    PUSH IX
    LD BC,4
    ADD IX,BC
    CALL e4j_add32_ix
    POP IX
    LD (IY+0),L
    LD (IY+1),H
    LD (IY+2),E
    LD (IY+3),D
    RET

; e4j_exact: at the exact point (N, AU, AV): U1, V1 (8.8, wrapped) and L1 (the
; light level, 8.8). z (eighths) = Cz / (N >> 16) within 1..32767; u = KU +
; (z (AU >> 7)) >> 7; the light bilinear from the lightmap, times the distance
; factor at z / 16.
e4j_exact:
    LD HL,(E4J_N+2)       ; N >> shift
    LD A,H
    OR L
    LD BC,32767
    JR Z,e4j_ex_z
    LD B,H
    LD C,L
    LD HL,(E4J_CZ)
    LD DE,(E4J_CZ+2)
    LD A,D
    XOR B
    PUSH AF               ; the quotient's sign
    CALL e4j_divs
    JR C,e4j_ex_over
    POP AF
    BIT 7,H
    JR NZ,e4j_ex_one
    LD A,H
    OR L
    JR Z,e4j_ex_one
    LD B,H
    LD C,L
    JR e4j_ex_z
e4j_ex_over:
    POP AF
    LD BC,32767
    RLA
    JR NC,e4j_ex_z
e4j_ex_one:
    LD BC,1
e4j_ex_z:
    LD (E4J_Z8),BC
    ; u
    LD IX,E4J_AU
    LD IY,E4J_KU
    CALL e4j_ex_tex
    LD (E4J_UF),HL
    LD (E4J_UF+2),DE
    LD (E4J_U1),HL
    LD IX,E4J_AV
    LD IY,E4J_KV
    CALL e4j_ex_tex
    LD (E4J_VF),HL
    LD (E4J_VF+2),DE
    LD (E4J_V1),HL
    ; the light
    LD A,(E4J_LW)
    OR A
    LD HL,128
    JR Z,e4j_ex_lit
    LD A,(E4J_LPAGE)
    CALL e4j_map1
    LD IX,E4J_UF
    LD IY,E4J_LU0F
    LD A,(E4J_LW)
    CALL e4j_ex_split
    LD (E4J_SI),HL        ; SI, FS
    LD IX,E4J_VF
    LD IY,E4J_LV0F
    LD A,(E4J_LH)
    CALL e4j_ex_split
    LD (E4J_TI),HL        ; TI, FT
    ; the sample rows: t and min(t + 1, h - 1); the columns s and min(s + 1, w - 1)
    LD A,(E4J_TI)
    CALL e4j_ex_lerp_row
    LD (E4J_LTOP),HL
    LD A,(E4J_LH)
    DEC A
    LD B,A
    LD A,(E4J_TI)
    CP B
    JR NC,e4j_ex_t1
    INC A
e4j_ex_t1:
    CALL e4j_ex_lerp_row  ; HL = bottom
    LD DE,(E4J_LTOP)
    LD A,(E4J_FT)
    CALL e4j_ex_lerp      ; HL = light
e4j_ex_lit:
    ; the level: light x the distance factor >> 2
    PUSH HL
    LD HL,(E4J_Z8)
    ADD HL,HL             ; z8 >> 7: the high byte of z8 << 1
    LD L,H
    LD H,0
    ADD HL,HL
    LD DE,e4j_fog
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    CALL e4j_mulu
    LD A,2
    CALL e4j_sra32
    LD (E4J_L1),HL
    LD A,(E4J_TPAGE)
    JP e4j_map1

; e4j_ex_tex: DE:HL = the s32 at IY + ((Z8 (the s32 at IX >> 7)) >> 7).
e4j_ex_tex:
    CALL e4j_ld32
    ADD HL,HL
    RL E
    RL D
    LD L,H
    LD H,E                ; HL = AU >> 7
    LD DE,(E4J_Z8)
    CALL e4j_muls
    ADD HL,HL
    RL E
    RL D                  ; << 1, then >> 8: the bytes up one
    LD L,H
    LD H,E
    LD E,D
    LD A,D
    ADD A,A
    SBC A,A
    LD D,A
    PUSH IY
    POP IX
    JP e4j_add32_ix

; e4j_ex_split: for a lightmap axis of A samples: the position (the s32 at IX
; less the s32 at IY, 8.8 texels from the first sample) as a sample (L) and a
; fraction 0..255 (H): before the first, (0, 0); past the last, (A - 1, 0).
e4j_ex_split:
    LD B,A
    CALL e4j_ld32
    LD A,L
    SUB (IY+0)
    LD L,A
    LD A,H
    SBC A,(IY+1)
    LD H,A
    LD A,E
    SBC A,(IY+2)
    LD E,A
    LD A,D
    SBC A,(IY+3)
    LD D,A
    BIT 7,D
    JR NZ,e4j_es_zero
    ; the fraction: bits 4-11; the sample: bits 12-19; bits 20 and up: past the last
    LD A,E
    AND 0xF0
    OR D
    JR NZ,e4j_es_last
    LD A,L
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD L,A
    LD A,H
    RLCA
    RLCA
    RLCA
    RLCA
    LD C,A
    AND 0xF0
    OR L
    LD L,A                ; the fraction
    LD A,C
    AND 0x0F
    LD C,A
    LD A,E
    RLCA
    RLCA
    RLCA
    RLCA
    AND 0xF0
    OR C
    LD H,A
    LD C,H                ; the sample
    LD A,B
    DEC A
    CP C
    JR Z,e4j_es_last      ; >= w - 1
    JR C,e4j_es_last
    LD H,L
    LD L,C
    RET
e4j_es_last:
    LD L,B
    DEC L
    LD H,0
    RET
e4j_es_zero:
    LD HL,0
    RET

; e4j_ex_lerp_row: HL = the lightmap's row A between columns SI and min(SI +
; 1, w - 1) at FS.
e4j_ex_lerp_row:
    ; the row's first sample: LOFF + A w
    LD L,A
    LD H,0
    LD A,(E4J_LW)
    LD E,A
    LD D,0
    CALL e4j_mulu
    LD DE,(E4J_LOFF)
    ADD HL,DE
    LD A,(E4J_SI)
    LD E,A
    LD D,0
    ADD HL,DE
    LD E,(HL)             ; L(s, t)
    LD A,(E4J_LW)
    DEC A
    LD B,A
    LD A,(E4J_SI)
    CP B
    JR NC,e4j_elr_last
    INC HL
e4j_elr_last:
    LD L,(HL)
    LD H,0                ; L(s1, t)
    LD D,0
    LD A,(E4J_FS)
; e4j_ex_lerp: HL = DE + (((HL - DE) A + 128) >> 8), floor.
e4j_ex_lerp:
    PUSH DE
    OR A
    SBC HL,DE
    LD E,A
    LD D,0
    CALL e4j_muls
    LD BC,128
    ADD HL,BC
    JR NC,e4j_el_carry
    INC DE
e4j_el_carry:
    LD L,H
    LD H,E                ; >> 8
    POP DE
    ADD HL,DE
    RET

; e4j_tx_pixels: the segment's pixels from max(SX, X0) to min(EXR, X1): u =
; U0 + DU i, v = V0 + DV i, level = L0 + DL i (i from SX); the texel at
; 0x4000 + 256 (v >> 8 and 63) + (u >> 8), its colour at 0x8000 + 256 (level
; >> 8) + texel.
e4j_tx_pixels:
    LD HL,(E4J_SX)
    LD DE,(E4J_X0)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR NC,e4j_tp_from
    EX DE,HL              ; HL = X0
e4j_tp_from:
    LD (E4J_T3),HL        ; the first pixel
    LD DE,(E4J_EXR)
    LD HL,(E4J_X1)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR C,e4j_tp_to
    EX DE,HL              ; HL = EXR
e4j_tp_to:
    LD DE,(E4J_T3)
    OR A
    SBC HL,DE
    RET Z
    RET C                 ; nothing (cannot happen)
    ; the end's low byte, for the loop
    ADD HL,DE
    PUSH DE
    PUSH HL
    LD A,(E4J_ROW)
    CALL e4j_band_at
    POP DE
    ADD HL,DE             ; the band address of the end
    LD A,L
    LD (e4j_px_end+1),A
    POP DE                ; the first pixel
    PUSH DE
    LD A,(E4J_ROW)
    CALL e4j_band_at
    ADD HL,DE
    LD (E4J_T2),HL        ; the band address of the first
    POP HL
    LD DE,(E4J_SX)
    OR A
    SBC HL,DE             ; i
    LD (E4J_T2+2),HL
    ; u, v, level at i
    LD DE,(E4J_DU)
    CALL e4j_muls
    LD DE,(E4J_U0)
    ADD HL,DE
    PUSH HL               ; u
    LD HL,(E4J_T2+2)
    LD DE,(E4J_DV)
    CALL e4j_muls
    LD DE,(E4J_V0)
    ADD HL,DE
    PUSH HL               ; v
    LD HL,(E4J_T2+2)
    LD DE,(E4J_DL)
    CALL e4j_muls
    LD DE,(E4J_L0)
    ADD HL,DE
    LD DE,0x8000
    ADD HL,DE
    PUSH HL
    POP IY                ; 0x8000 + level
    POP IX                ; v
    POP HL                ; u
    LD DE,(E4J_DU)
    EXX
    LD DE,(E4J_T2)        ; the band
    LD BC,(E4J_DL)
    LD (E4J_SPSAVE),SP
    LD SP,(E4J_DV)
e4j_px:
    EXX
    LD A,H                ; u >> 8
    ADD HL,DE             ; u += du
    EXX
    LD L,A
    LD A,IXH              ; v >> 8
    AND 63
    OR 0x40
    LD H,A
    LD L,(HL)             ; the texel
    LD A,IYH              ; 0x80 + level
    LD H,A
    LD A,(HL)             ; its colour
    LD (DE),A
    INC DE
    ADD IX,SP             ; v += dv
    ADD IY,BC             ; level += dl
    LD A,E
e4j_px_end:
    CP 0                  ; the end's low byte (set above)
    JR NZ,e4j_px
    LD SP,(E4J_SPSAVE)
    RET
    ENDIF

; e4j_draw_sky: a sky face's rows: the texel at row (R0 + row + 2 pitch) and 63,
; column (x >> 1) + 2 yaw, as drawn (no light).
e4j_draw_sky:
    LD IX,(E4J_REC)
    LD A,(E4J_TEX0)
    ADD A,(IX+10)
    LD B,A
    IF E3D_THINGS == 0
    LD A,(E4J_FLAGS)
    AND 8
    LD A,B
    JR Z,e4j_sk_pixels
    ELSE
    LD A,B
    ENDIF
    LD HL,(E4J_SPP)
    LD (HL),2             ; SKY, its texture's page
    INC HL
    LD (HL),A
    INC HL
    LD (E4J_SPP),HL
    LD A,4
    JP e4j_emit_spans
    IF E3D_THINGS == 0
e4j_sk_pixels:
    CALL e4j_map1
    XOR A
e4j_sk_row:
    LD (E4J_ROW),A
    CALL e4j_row_spans
e4j_sk_span:
    CALL e4j_next_span
    JR C,e4j_sk_next
    LD (E4J_X0),HL
    LD (E4J_X1),DE
    ; the texel row
    LD A,(E4J_PITCH)
    ADD A,A
    LD HL,(E4J_R0)
    ADD A,L
    LD L,A
    LD A,(E4J_ROW)
    ADD A,L
    AND 63
    OR 0x40
    LD (E4J_T3),A
    LD A,(E4J_ROW)
    CALL e4j_band_at
    LD DE,(E4J_X0)
    ADD HL,DE
    EX DE,HL              ; DE = the band
    LD A,(E4J_YAW)
    ADD A,A
    LD (E4J_T3+1),A
    LD HL,(E4J_X0)
e4j_sk_px:
    PUSH HL
    SRL H
    RR L                  ; x >> 1
    LD A,(E4J_T3+1)
    ADD A,L
    LD L,A
    LD A,(E4J_T3)
    LD H,A
    LD A,(HL)
    LD (DE),A
    INC DE
    POP HL
    INC HL
    PUSH HL
    LD BC,(E4J_X1)
    OR A
    SBC HL,BC
    POP HL
    JR C,e4j_sk_px
    JR e4j_sk_span
e4j_sk_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_ROW)
    INC A
    CP B
    JR C,e4j_sk_row
    LD A,(E4J_BPAGE)
    JP e4j_map1
    ENDIF

    IF E3D_THINGS
; --- Things (hc2000-3d-game, doc plan-things): pictures upright, facing the eye ---
; The frame's things are on the share page (store page 255) at 0x3A00: u8 how
; many (24 at most are drawn), then 14 bytes a thing: x, y, z (s16, its
; centre), picture, colormap level, flags, its cells' count, its cells (4).
; Each is drawn in each of its cells' windows in the detail pass, placed in
; the cell's detail BSP by its centre's side of each node's plane, far to
; near at a leaf, as FLAT runs of its picture's rows: exactly as
; E3dUnitModel.DrawThing.

E4J_THMAX  EQU 24         ; the things a unit draws at most
E4J_THNEAR EQU 64         ; nearer (camera z, quarter units) is not drawn
E4J_THOFF  EQU 8192       ; nor a centre farther off the screen's (16ths)
E4J_THMOST EQU 16384      ; nor wider or higher (16ths)
E4J_THTAB  EQU 0xBE00     ; (slot 2's own RAM, above the corners) u8 how many, then 14 bytes a thing
E4J_THZ    EQU 0xBF51     ; each one's depth (s16)
E4J_THV    EQU 0xBF81
E4J_THMASK EQU E4J_THV+0  ; u32 the things being placed: a bit each
E4J_THF    EQU E4J_THV+4  ; u32 those in front of a node's plane
E4J_THB    EQU E4J_THV+8  ; u32 the others
E4J_THSAVE EQU E4J_THV+12 ; the eye, kept (6)
E4J_THI    EQU E4J_THV+18 ; a thing
E4J_THBI   EQU E4J_THV+19 ; the farthest left
E4J_THBZ   EQU E4J_THV+20 ; s16 its depth
E4J_THPN   EQU E4J_THV+22 ; the level's pictures
E4J_THPP   EQU E4J_THV+23 ; their table's page
E4J_THPO   EQU E4J_THV+24 ; u16 and offset
E4J_THPIC  EQU E4J_THV+26 ; the thing's picture
E4J_THLEV  EQU E4J_THV+27 ; its colormap level
E4J_THZC   EQU E4J_THV+28 ; s16 its depth
E4J_THSX   EQU E4J_THV+30 ; s16 its centre on the screen (16ths)
E4J_THSY   EQU E4J_THV+32
E4J_THPG   EQU E4J_THV+34 ; its picture's page
E4J_THREC  EQU E4J_THV+35 ; u16 its record (in slot 1)
E4J_THPW   EQU E4J_THV+37 ; its width and height (texels)
E4J_THPH   EQU E4J_THV+38
E4J_THWD   EQU E4J_THV+39 ; u16 its width and height on the screen (16ths)
E4J_THHT   EQU E4J_THV+41
E4J_THLF   EQU E4J_THV+43 ; s16 its left and top (16ths)
E4J_THTP   EQU E4J_THV+45
E4J_THR    EQU E4J_THV+47 ; the band row
E4J_THN    EQU E4J_THV+48 ; its runs left
E4J_THRUN  EQU E4J_THV+49 ; u16 the run
E4J_THLO   EQU E4J_THV+51 ; u16 its pixels
E4J_THHI   EQU E4J_THV+53
E4J_THFLG  EQU E4J_THV+55 ; its flags (E3D_TF_*: a ramp for ramp 1, every fourth column)
E4J_THWP   EQU 0xBFC0     ; the weapon in view: picture (0xFF none), x, y (u16, its bottom centre, pixels), scale (16ths of a
                          ; pixel a texel, 1-64), level, 0

; e4j_th_load: the frame's things to THTAB, each one's depth to THZ, where
; the level keeps its pictures. Slot 1 back on the level's first page.
e4j_th_load:
    LD A,255
    CALL e4j_map1
    LD HL,E4J_W1+0x3B51
    LD DE,E4J_THWP
    LD BC,8
    LDIR                  ; the weapon in view, after the things' 24
    LD HL,E4J_W1+0x3A00
    LD A,(HL)
    CP E4J_THMAX+1
    JR C,e4j_tl_n
    LD A,E4J_THMAX
e4j_tl_n:
    LD (E4J_THTAB),A
    OR A
    JR Z,e4j_tl_pics
    LD B,A
    LD DE,14
    LD HL,0
e4j_tl_len:
    ADD HL,DE
    DJNZ e4j_tl_len
    LD B,H
    LD C,L
    LD HL,E4J_W1+0x3A01
    LD DE,E4J_THTAB+1
    LDIR
e4j_tl_pics:
    ; the pictures: the level's directory, bytes 20-23
    CALL e4j_map_page0
    LD A,(E4J_W1+20)
    LD (E4J_THPN),A
    LD A,(E4J_BASE)
    LD HL,E4J_W1+21
    ADD A,(HL)
    LD (E4J_THPP),A
    LD HL,(E4J_W1+22)
    LD (E4J_THPO),HL
    LD A,(E4J_THTAB)
    OR A
    RET Z
    LD A,(E4J_ROWS)
    OR A
    RET Z
    ; Band row-center Y bounds (16ths): minRowY = 16*R0 + 8, maxRowY = 16*(R0 + ROWS - 1) + 8.
    ; Keep minRowY+1 in E4J_THLO and maxRowY in E4J_THHI for per-band culling below.
    LD HL,(E4J_R0)
    CALL e4j_tw_x16
    LD DE,9
    ADD HL,DE
    LD (E4J_THLO),HL      ; minRowY + 1
    LD A,(E4J_ROWS)
    DEC A
    LD L,A
    LD H,0
    CALL e4j_tw_x16
    LD DE,(E4J_THLO)
    DEC DE                ; minRowY
    ADD HL,DE
    LD (E4J_THHI),HL      ; maxRowY
    ; each one's depth: its centre less the eye, onto the forward axis;
    ; cull things behind/nearer than E4J_THNEAR+1, with invalid picture,
    ; vertically outside this band's rows, or horizontally off-screen.
    LD A,(E4J_THTAB)
    LD B,A
    LD IX,E4J_THTAB+1
    LD HL,E4J_THZ
e4j_tl_z:
    PUSH BC
    PUSH HL
    PUSH IX
    CALL e4j_th_dvec
    LD IX,E4J_FWD
    CALL e4j_dot12
    POP IX
    LD (E4J_THZC),DE
    BIT 7,D
    JR NZ,e4j_tl_cull
    LD A,D
    OR A
    JR NZ,e4j_tl_chkpic
    LD A,E
    CP E4J_THNEAR+1
    JR C,e4j_tl_cull
e4j_tl_chkpic:
    LD A,(IX+6)
    LD HL,E4J_THPN
    CP (HL)
    JR NC,e4j_tl_cull
    LD (E4J_THPIC),A
    PUSH IX
    CALL e4j_th_proj_y
    JR C,e4j_tl_popcull
    ; Vertical check against this band's rows [minRowY, maxRowY] before projecting X
    LD HL,(E4J_THHI)      ; maxRowY
    LD DE,(E4J_THTP)      ; top
    CALL e4j_cmp16        ; maxRowY < top? (below band)
    JR C,e4j_tl_popcull
    LD HL,(E4J_THTP)
    LD DE,(E4J_THHT)
    ADD HL,DE             ; top + height
    LD DE,(E4J_THLO)      ; minRowY + 1
    CALL e4j_cmp16        ; top + height <= minRowY? (above band)
    JR C,e4j_tl_popcull
    ; Only things overlapping this band need X projection
    CALL e4j_th_proj_x
    POP IX
    JR C,e4j_tl_cull
    ; Horizontal check against screen [0, 5120]
    LD HL,5119
    LD DE,(E4J_THLF)      ; left
    CALL e4j_cmp16        ; 5119 < left? (left >= 5120, off right)
    JR C,e4j_tl_cull
    LD HL,(E4J_THLF)
    LD DE,(E4J_THWD)
    ADD HL,DE             ; left + width
    LD DE,1
    CALL e4j_cmp16        ; left + width <= 0? (off left)
    JR NC,e4j_tl_ok
    JR e4j_tl_cull
e4j_tl_popcull:
    POP IX
e4j_tl_cull:
    LD (IX+9),0
e4j_tl_ok:
    LD DE,(E4J_THZC)
    LD BC,14
    ADD IX,BC
    POP HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    POP BC
    DEC B
    JP NZ,e4j_tl_z
    JP e4j_map_page0

; e4j_th_entry: IX = thing THI's entry.
e4j_th_entry:
    LD A,(E4J_THI)
    LD L,A
    LD H,0
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 16 i
    OR A
    SBC HL,DE             ; 14 i
    LD DE,E4J_THTAB+1
    ADD HL,DE
    PUSH HL
    POP IX
    RET

; e4j_th_dvec: DVEC = the thing at IX less the eye.
e4j_th_dvec:
    PUSH IX
    POP HL
    LD DE,E4J_DVEC
    LD IY,E4J_EX
    LD B,3
e4j_td_axis:
    LD A,(HL)
    SUB (IY+0)
    LD (DE),A
    INC HL
    INC DE
    LD A,(HL)
    SBC A,(IY+1)
    LD (DE),A
    INC HL
    INC DE
    INC IY
    INC IY
    DJNZ e4j_td_axis
    RET

; e4j_th_cell: THMASK = the things in cell CUR.
e4j_th_cell:
    LD HL,0
    LD (E4J_THMASK),HL
    LD (E4J_THMASK+2),HL
    LD A,(E4J_THTAB)
    OR A
    RET Z
    LD IX,E4J_THTAB+1
    XOR A
e4j_tc_thing:
    LD (E4J_THI),A
    LD B,(IX+9)
    LD A,B
    OR A
    JR Z,e4j_tc_next
    LD A,(E4J_CUR)
    PUSH IX
e4j_tc_cell:
    CP (IX+10)
    JR Z,e4j_tc_in
    INC IX
    DJNZ e4j_tc_cell
    POP IX
    JR e4j_tc_next
e4j_tc_in:
    POP IX
    LD A,(E4J_THI)
    LD HL,E4J_THMASK
    CALL e4j_th_bit
    OR (HL)
    LD (HL),A
e4j_tc_next:
    LD DE,14
    ADD IX,DE
    LD A,(E4J_THTAB)
    LD B,A
    LD A,(E4J_THI)
    INC A
    CP B
    JR C,e4j_tc_thing
    RET

; e4j_th_bit: HL += A >> 3 (the mask's byte), A = its bit (1 << (A and 7)).
e4j_th_bit:
    LD B,A
    RRCA
    RRCA
    RRCA
    AND 31
    ADD A,L
    LD L,A
    JR NC,e4j_tb_h
    INC H
e4j_tb_h:
    LD A,B
    AND 7
    LD B,A
    LD A,1
    RET Z
e4j_tb_shift:
    ADD A,A
    DJNZ e4j_tb_shift
    RET

; e4j_th_split: THMASK's things in front of the plane at IX (the node's)
; into THF, the others into THB. Keeps IX and BC.
e4j_th_split:
    LD HL,0
    LD (E4J_THF),HL
    LD (E4J_THF+2),HL
    LD (E4J_THB),HL
    LD (E4J_THB+2),HL
    LD HL,(E4J_THMASK)
    LD A,H
    OR L
    LD HL,E4J_THMASK+2
    OR (HL)
    RET Z
    PUSH BC
    PUSH IX
    LD HL,E4J_EX
    LD DE,E4J_THSAVE
    LD BC,6
    LDIR                  ; the eye kept
    XOR A
e4j_ts_thing:
    LD (E4J_THI),A
    LD HL,E4J_THMASK
    CALL e4j_th_bit
    LD C,(HL)
    INC C
    DEC C
    JR NZ,e4j_ts_test
    LD A,(E4J_THI)
    OR 7
    LD (E4J_THI),A
    JR e4j_ts_next
e4j_ts_test:
    AND C
    JR Z,e4j_ts_next
    CALL e4j_th_entry
    PUSH IX
    POP HL
    LD DE,E4J_EX
    LD BC,6
    LDIR                  ; its centre as the eye
    POP IX
    PUSH IX
    PUSH IX
    POP HL
    CALL e4j_plane_side
    LD HL,(E4J_SIDE+2)
    BIT 7,H
    JR NZ,e4j_ts_back     ; behind
    LD A,H
    OR L
    LD HL,(E4J_SIDE)
    OR H
    OR L
    JR Z,e4j_ts_back      ; on it
    LD HL,E4J_THF
    JR e4j_ts_put
e4j_ts_back:
    LD HL,E4J_THB
e4j_ts_put:
    LD A,(E4J_THI)
    CALL e4j_th_bit
    OR (HL)
    LD (HL),A
e4j_ts_next:
    LD A,(E4J_THTAB)
    LD B,A
    LD A,(E4J_THI)
    INC A
    CP B
    JR C,e4j_ts_thing
    LD HL,E4J_THSAVE
    LD DE,E4J_EX
    LD BC,6
    LDIR                  ; the eye back
    POP IX
    POP BC
    RET

; e4j_th_nodetail: a cell without detail (HL its window's row heads): its
; things, after its walls.
e4j_th_nodetail:
    PUSH HL
    CALL e4j_th_cell
    POP HL
    LD A,(E4J_THMASK)
    LD B,A
    LD A,(E4J_THMASK+1)
    OR B
    LD B,A
    LD A,(E4J_THMASK+2)
    OR B
    RET Z                 ; (a unit draws 24 at most: the mask's fourth byte is 0)
    CALL e4j_copy_window
    JP e4j_th_leaf

; e4j_th_leaf: a leaf of the detail BSP (or a cell without detail): its
; things (THMASK), far to near (by depth, then their order), each drawn.
e4j_th_leaf:
    LD HL,(E4J_THMASK)
    LD A,H
    OR L
    LD HL,(E4J_THMASK+2)
    OR H
    OR L
    RET Z
    ; the farthest left: the largest depth, the first on a tie
    LD HL,-32768
    LD (E4J_THBZ),HL
    LD A,0xFF
    LD (E4J_THBI),A
    XOR A
e4j_tf_thing:
    LD (E4J_THI),A
    LD HL,E4J_THMASK
    CALL e4j_th_bit
    LD C,(HL)
    INC C
    DEC C
    JR NZ,e4j_tf_test
    LD A,(E4J_THI)
    OR 7
    LD (E4J_THI),A
    JR e4j_tf_next
e4j_tf_test:
    AND C
    JR Z,e4j_tf_next
    LD A,(E4J_THI)
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_THZ
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E4J_THBZ)
    CALL e4j_cmp16        ; best < this?
    JR NC,e4j_tf_next
    LD (E4J_THBZ),DE
    LD A,(E4J_THI)
    LD (E4J_THBI),A
e4j_tf_next:
    LD A,(E4J_THTAB)
    LD B,A
    LD A,(E4J_THI)
    INC A
    CP B
    JR C,e4j_tf_thing
    ; off the mask, and drawn
    LD A,(E4J_THBI)
    LD (E4J_THI),A
    LD HL,E4J_THMASK
    CALL e4j_th_bit
    CPL
    AND (HL)
    LD (HL),A
    CALL e4j_th_one
    LD A,(E4J_BPAGE)
    CALL e4j_map1         ; slot 1 back on the cell's block
    JR e4j_th_leaf

; e4j_th_one: thing THI in the window being drawn (THBZ its depth).
e4j_th_one:
    LD HL,(E4J_THBZ)
    LD DE,E4J_THNEAR+1
    CALL e4j_cmp16        ; depth < 65?
    RET C
    LD (E4J_THZC),HL
    CALL e4j_th_entry
    LD A,(IX+6)
    LD HL,E4J_THPN
    CP (HL)
    RET NC                ; no such picture
    LD (E4J_THPIC),A
    LD A,(IX+7)
    LD (E4J_THLEV),A
    LD A,(IX+8)
    LD (E4J_THFLG),A
    CALL e4j_th_dvec
    CALL e4j_th_proj
    RET C
    ; each band row: c = 16 (R0 + r) + 8 - top, within 0..height-1
    XOR A
    LD (E4J_THN),A
    JP e4j_to_row

; e4j_th_proj: given E4J_DVEC, E4J_THZC, E4J_THPIC, projects the thing into
; E4J_THSX/SY, E4J_THWD/HT, E4J_THLF/THTP and maps its picture in slot 1.
; CF = 1 when off-limits (past +-THOFF or size 0 / past THMOST).
e4j_th_proj:
    CALL e4j_th_proj_y
    RET C
e4j_th_proj_x:
    LD IX,E4J_RIGHT
    CALL e4j_dot12
    CALL e4j_th_q         ; 2560 X / Z
    RET C
    LD DE,2560
    ADD HL,DE
    LD (E4J_THSX),HL
    LD A,(E4J_THPW)
    CALL e4j_th_size
    RET C
    LD (E4J_THWD),HL
    ; left = sx - width / 2
    SRL H
    RR L
    EX DE,HL
    LD HL,(E4J_THSX)
    OR A
    SBC HL,DE
    LD (E4J_THLF),HL
    OR A
    RET

; e4j_th_proj_y: loads picture dims via e4j_th_pic and computes E4J_THSY,
; E4J_THHT, E4J_THTP. CF = 1 when off-limits.
e4j_th_proj_y:
    LD IX,E4J_UP
    CALL e4j_dot12
    CALL e4j_th_q
    RET C
    EX DE,HL
    LD HL,1920
    OR A
    SBC HL,DE
    LD (E4J_THSY),HL
    CALL e4j_th_pic
    LD A,(E4J_THPH)
    CALL e4j_th_size
    RET C
    LD (E4J_THHT),HL
    ; top = sy - height / 2
    SRL H
    RR L
    EX DE,HL
    LD HL,(E4J_THSY)
    OR A
    SBC HL,DE
    LD (E4J_THTP),HL
    OR A
    RET

; e4j_th_pic: picture THPIC's record into slot 1: THPG its page, THREC it,
; THPW and THPH its width and height.
e4j_th_pic:
    LD A,(E4J_THPP)
    CALL e4j_map1
    LD A,(E4J_THPIC)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,(E4J_THPO)
    ADD HL,DE
    LD DE,E4J_W1
    ADD HL,DE
    LD A,(E4J_BASE)
    ADD A,(HL)
    LD (E4J_THPG),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,E4J_W1
    ADD HL,DE
    LD (E4J_THREC),HL
    LD A,(E4J_THPG)
    CALL e4j_map1
    LD HL,(E4J_THREC)
    LD A,(HL)
    LD (E4J_THPW),A
    INC HL
    LD A,(HL)
    LD (E4J_THPH),A
    RET
e4j_to_row:
    LD (E4J_THR),A
    LD L,A
    LD H,0
    LD DE,E4J_LWC
    ADD HL,DE
    LD A,(HL)
    OR A
    JP Z,e4j_to_next
    LD A,(E4J_THR)
    LD HL,(E4J_R0)
    LD E,A
    LD D,0
    ADD HL,DE
    CALL e4j_tw_x16
    LD DE,8
    ADD HL,DE
    LD DE,(E4J_THTP)
    OR A
    SBC HL,DE
    JP M,e4j_to_next      ; above it
    LD DE,(E4J_THHT)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    RET NC                ; below it
    ; v = c h / height
    LD A,(E4J_THPH)
    LD E,A
    LD D,0
    CALL e4j_mulu
    LD BC,(E4J_THHT)
    CALL e4j_divs
    LD A,L
    ADD HL,HL
    LD DE,(E4J_THREC)
    ADD HL,DE
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E4J_THREC)
    ADD HL,DE
    LD B,(HL)
    INC B
    DEC B
    JR Z,e4j_to_next
    LD (E4J_THLO),A       ; v
    CALL e4j_pic_ensure
    LD A,(E4J_THR)
    LD L,A
    LD H,0
    LD DE,E4J_LWC
    ADD HL,DE
    LD B,(HL)
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E4J_LWO
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    LD DE,(E4J_SPP)
e4j_to_span:
    LD A,7                ; PSPAN: row, v, x0, x1
    LD (DE),A
    INC DE
    LD A,(E4J_THR)
    LD (DE),A
    INC DE
    LD A,(E4J_THLO)
    LD (DE),A
    INC DE
    PUSH BC
    LDI
    LDI
    LDI
    LDI
    POP BC
    PUSH HL
    LD HL,E4J_SPANEND-60
    OR A
    SBC HL,DE
    POP HL
    JP C,e4j_bad
    DJNZ e4j_to_span
    LD (E4J_SPP),DE
e4j_to_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_THR)
    INC A
    CP B
    JP C,e4j_to_row
    RET

; e4j_pic_ensure: writes PICTURE (op 6, 12 bytes) once when E4J_THN is 0.
e4j_pic_ensure:
    LD A,(E4J_THN)
    OR A
    RET NZ
    INC A
    LD (E4J_THN),A
    LD HL,(E4J_SPP)
    LD (HL),6
    INC HL
    LD A,(E4J_THPG)
    LD (HL),A
    INC HL
    LD DE,(E4J_THREC)
    RES 6,D
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD A,(E4J_THPW)
    LD (HL),A
    INC HL
    LD A,(E4J_THPH)
    LD (HL),A
    INC HL
    LD A,(E4J_THLEV)
    AND 63
    LD (HL),A
    INC HL
    LD A,(E4J_THFLG)
    LD (HL),A
    INC HL
    LD DE,(E4J_THLF)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(E4J_THWD)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (E4J_SPP),HL
    LD DE,E4J_SPANEND-60
    OR A
    SBC HL,DE
    RET C
    JP e4j_bad

; e4j_th_q: HL = 2560 DE / THZC (toward zero); CF = 1 past +-THOFF.
e4j_th_q:
    EX DE,HL
    LD DE,2560
    CALL e4j_muls
    LD BC,(E4J_THZC)
    CALL e4j_divs
    RET C
    PUSH HL
    LD DE,E4J_THOFF
    ADD HL,DE             ; within: 0..2 THOFF
    LD DE,2*E4J_THOFF+1
    OR A
    SBC HL,DE             ; CF = 1 when within (unsigned)
    CCF
    POP HL
    RET

; e4j_th_size: HL = 10240 A / THZC; CF = 1 when 0 or past THMOST.
e4j_th_size:
    LD L,A
    LD H,0
    LD DE,10240
    CALL e4j_mulu
    LD BC,(E4J_THZC)
    CALL e4j_divs
    RET C
    LD A,H
    OR L
    SCF
    RET Z
    PUSH HL
    LD DE,E4J_THMOST+1
    OR A
    SBC HL,DE
    CCF                   ; CF = 1 when past it
    POP HL
    RET

; e4j_th_weapon: the weapon in view (THWP), its picture's runs over the whole
; row after everything else: w s wide, h s high (16ths) from its bottom
; centre; a row's texel row (16 r + 8 - top) / s (E3dUnitModel.DrawWeapon).
e4j_th_weapon:
    XOR A
    LD (E4J_THFLG),A
    LD A,(E4J_THWP)
    LD HL,E4J_THPN
    CP (HL)
    RET NC                ; none
    LD (E4J_THPIC),A
    LD A,(E4J_THWP+5)
    OR A
    RET Z
    CP 65
    RET NC                ; a scale of 1-64
    LD A,(E4J_THWP+6)
    LD (E4J_THLEV),A
    CALL e4j_th_pic
    LD A,(E4J_THPW)
    CALL e4j_tw_scale
    LD (E4J_THWD),HL
    LD A,(E4J_THPH)
    CALL e4j_tw_scale
    LD (E4J_THHT),HL
    ; left = 16 x - width / 2, top = 16 y - height
    LD HL,(E4J_THWP+1)
    CALL e4j_tw_x16
    LD DE,(E4J_THWD)
    SRL D
    RR E
    OR A
    SBC HL,DE
    LD (E4J_THLF),HL
    LD HL,(E4J_THWP+3)
    CALL e4j_tw_x16
    LD DE,(E4J_THHT)
    OR A
    SBC HL,DE
    LD (E4J_THTP),HL
    XOR A
    LD (E4J_THN),A
e4j_tw_row:
    LD (E4J_THR),A
    LD HL,(E4J_R0)
    LD E,A
    LD D,0
    ADD HL,DE
    CALL e4j_tw_x16
    LD DE,8
    ADD HL,DE
    LD DE,(E4J_THTP)
    OR A
    SBC HL,DE             ; c
    JP M,e4j_tw_next
    LD DE,(E4J_THHT)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    RET NC
    LD DE,0
    LD A,(E4J_THWP+5)
    LD C,A
    LD B,0
    CALL e4j_divs         ; v = c / s
    LD A,L
    ADD HL,HL
    LD DE,(E4J_THREC)
    ADD HL,DE
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(E4J_THREC)
    ADD HL,DE
    LD B,(HL)
    INC B
    DEC B
    JR Z,e4j_tw_next
    LD (E4J_THLO),A       ; v
    CALL e4j_pic_ensure
    LD HL,(E4J_SPP)
    LD (HL),7             ; PSPAN: row, v, 0, 320
    INC HL
    LD A,(E4J_THR)
    LD (HL),A
    INC HL
    LD A,(E4J_THLO)
    LD (HL),A
    INC HL
    XOR A
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),0x40
    INC HL
    LD (HL),0x01
    INC HL
    LD (E4J_SPP),HL
    LD DE,E4J_SPANEND-60
    OR A
    SBC HL,DE
    JP NC,e4j_bad
e4j_tw_next:
    LD A,(E4J_ROWS)
    LD B,A
    LD A,(E4J_THR)
    INC A
    CP B
    JP C,e4j_tw_row
    RET

; e4j_tw_scale: HL = A x the weapon's scale.
e4j_tw_scale:
    LD L,A
    LD H,0
    LD A,(E4J_THWP+5)
    LD E,A
    LD D,0
    JP e4j_mulu

; e4j_tw_x16: HL = 16 HL.
e4j_tw_x16:
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    RET
    ENDIF

; --- Tables ---
e4j_sines:
    INCLUDE "e3d.sine.inc"
    IF E3D_THINGS == 0
e4j_fog:
    INCLUDE "e3d.fog.inc"
    ENDIF
e4j_end:
    DEPHASE
e3d_job2_end:
    ASSERT e4j_end <= E4J_PC      ; below the portal cache
