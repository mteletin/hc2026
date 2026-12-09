; ===========================================================================
; e3d.level.asm -- the 3D engine's main half for W3D v2 levels, version 1
;
; What it is:  what the main Z80 does for a level compiled from a Quake-style
;              map (hc world level.map): it loads the level from its file
;              (the main part into the game's memory, the store image into
;              the units' level store), checks a main part, puts the camera at
;              the level's start, finds the cell the eye is in from the
;              cells' planes, and moves the player: walking and stepping up
;              stairs, falling, and the level's brushes stop it.
; Builds:      nothing on its own; E3D_CODE (e3d.inc) includes it. Its labels
;              start e3d_ / E3D_P_L / E3D_P_M.
; Runs on:     the full workstation under CP/M 2.2, with the units' level
;              store (identity bit 19).
; Interface:   e3d.inc (e3d_level; e3d_init, e3d_world, e3d_walk, e3d_strafe
;              and e3d_fall on a level). For the core: e3d_check_level,
;              e3d_level_camera, e3d_move2.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine step 4c.
; ===========================================================================
;
; A level's main part (W3D v2; offsets from its first byte, words little-
; endian): 0 "W3D", 2; 4 its length; 6 the store image's pages (16 KiB each);
; 8 cells; 10 the start's cell; 11 the start's yaw; 12, 14, 16 the start x,
; y, z (the player's centre, as Quake's: E3D_EYE2 below the eye); 18
; brushes; 20 the cell table; 22 the brush table; 24 the planes; 26 the
; palette (256 x red, green, blue); 28 the brushes' boxes; 30 the cells'
; brush lists (both 0 in an older file: every brush is tried). A cell or a
; brush (4 bytes): its first plane (u16), its planes' count, and 0 (a brush:
; bit 0 set when it is axis-aligned). A plane (8 bytes): its normal x, y, z
; (s16, 16384 = 1) and its distance d (s16): the inside is n . p <= d. A
; brush's box (12 bytes): x0, x1, y0, y1, z0, z1 (s16), the brush's box
; widened by the player's box, so the player's box overlaps the brush's box
; exactly when the eye is strictly inside it; for an axis-aligned brush that
; is the whole test. A cell's list (4 bytes): where its brush numbers (u16
; each) are, how many, 0: every brush within 32 units of the cell, the only
; ones a frame's tests from inside it can meet. 32 the pictures' sizes (u8
; how many, then width, height each; 0 without pictures); 34 the cells'
; boxes (x0, x1, y0, y1, z0, z1, a unit out each way); 36 a game's entities
; (0 without; the engine does not read them): spawn points (x, y, z the
; player's centre, yaw), pickups (x, y, z, item 1-15), volumes (x0, x1, y0,
; y1, z0, z1, kind 1 a hazard or 2 an air lift, s16 its speed), rocket jumps
; (the takeoff's x, y, z, the ledge's), each list after its count (u8); then
; u16 the length of the bots' graph, the level file's last part.

E3D_P_LFCB   EQU E3D_RAM+0x490   ; u16 the level file's FCB
E3D_P_LDST   EQU E3D_RAM+0x492   ; u16 where its main part goes
E3D_P_LROOM  EQU E3D_RAM+0x494   ; u16 the room there
E3D_P_LMAIN  EQU E3D_RAM+0x496   ; u16 the main part's length
E3D_P_LAT    EQU E3D_RAM+0x498   ; u16 where the next record goes
E3D_P_LBUF   EQU E3D_RAM+0x49A   ; u16 the store image's buffer
E3D_P_LBUFN  EQU E3D_RAM+0x49C   ; u16 its size
E3D_P_LFILL  EQU E3D_RAM+0x49E   ; u16 the bytes in it
E3D_P_LLEFT  EQU E3D_RAM+0x4A0   ; u32 the store image's bytes still to write
E3D_P_LEOF   EQU E3D_RAM+0x4A4   ; 1 once the file has ended
E3D_P_LCOL   EQU E3D_RAM+0x4A5   ; 4 bytes: a colour being set (index, red, green, blue)

E3D_P_MVY    EQU E3D_RAM+0x4B0   ; s16 the player's fall speed (units a frame, down negative)
E3D_P_MGND   EQU E3D_RAM+0x4B2   ; 1 while the player stands on something
E3D_P_QX     EQU E3D_RAM+0x4B4   ; s16 a position being tried: x, y (the eye), z
E3D_P_QY     EQU E3D_RAM+0x4B6
E3D_P_QZ    EQU E3D_RAM+0x4B8
E3D_P_MDOT   EQU E3D_RAM+0x4BA   ; s32 n . p being summed
E3D_P_MHULL  EQU E3D_RAM+0x4BE   ; s32 how far the player's box reaches along the normal (x 16384)
E3D_P_MPLN   EQU E3D_RAM+0x4C2   ; u16 the plane being tested
E3D_P_MCNT   EQU E3D_RAM+0x4C4   ; the planes left
E3D_P_MBR    EQU E3D_RAM+0x4C5   ; u16 the brush (or cell) table entry being tested
E3D_P_MBRN   EQU E3D_RAM+0x4C7   ; u16 the brushes (or cells) left
E3D_P_MSTEP  EQU E3D_RAM+0x4C9   ; s16 the move being made on one axis
E3D_P_MAXIS  EQU E3D_RAM+0x4CB   ; 0 x, 2 z
E3D_P_MMUL   EQU E3D_RAM+0x4CC   ; s32 a product
E3D_P_MLO    EQU E3D_RAM+0x4D0   ; a drop the box fits (units)
E3D_P_MHI    EQU E3D_RAM+0x4D1   ; and one it does not

E3D_HALF     EQU 16       ; the player's box: 16 either side of the eye across,
E3D_FEET     EQU 48       ; its feet 48 below the eye,
E3D_HEAD     EQU 8        ; its head 8 above
E3D_STAIR    EQU 18       ; the highest step it walks up
E3D_GRAVITY  EQU 2        ; the fall speed's growth a frame
E3D_FALLMAX  EQU 24       ; its most

; --- Loading a level ---

; e3d_level: see e3d.inc.
e3d_level:
    LD (E3D_P_LFCB),DE
    LD (E3D_P_LDST),HL
    LD (E3D_P_LROOM),BC
    LD A,(E3D_P_ID+9)
    BIT CAP_UNIT_MEMORY-16,A
    LD A,E3D_ERR_MACHINE
    SCF
    RET Z                 ; no level store
    IF E3D_THINGS
    LD HL,(e3d_world_pg)
    LD A,H
    OR L
    JP NZ,e3d_lv_paged
    ENDIF
    LD HL,(E3D_P_LROOM)
    LD DE,512
    OR A
    SBC HL,DE
    JP C,e3d_lv_bad
    ; the first record: the main part's header
    LD HL,(E3D_P_LDST)
    CALL e3d_lv_read
    OR A
    JP NZ,e3d_lv_bad
    LD IX,(E3D_P_LDST)
    CALL e3d_is_level
    JP C,e3d_lv_bad
    LD L,(IX+4)
    LD H,(IX+5)
    LD (E3D_P_LMAIN),HL
    LD DE,32
    OR A
    SBC HL,DE
    JP C,e3d_lv_bad       ; shorter than its header
    ; the main part and a buffer of two records fit in the room
    LD HL,(E3D_P_LMAIN)
    LD DE,256
    ADD HL,DE
    JP C,e3d_lv_bad
    EX DE,HL
    LD HL,(E3D_P_LROOM)
    OR A
    SBC HL,DE
    JP C,e3d_lv_bad
    ; the store image: pages (1..256) of 16 KiB
    LD L,(IX+6)
    LD H,(IX+7)
    LD A,H
    OR L
    JP Z,e3d_lv_bad
    LD DE,257
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JP NC,e3d_lv_bad
    LD DE,0
    LD B,14
e3d_lv_bytes:
    ADD HL,HL
    RL E
    RL D
    DJNZ e3d_lv_bytes
    LD (E3D_P_LLEFT),HL
    LD (E3D_P_LLEFT+2),DE
    ; the rest of the main part's records
    LD HL,(E3D_P_LDST)
    LD DE,128
    ADD HL,DE
    LD (E3D_P_LAT),HL
e3d_lv_main:
    LD HL,(E3D_P_LDST)
    LD DE,(E3D_P_LMAIN)
    ADD HL,DE             ; the main part's end
    LD DE,(E3D_P_LAT)
    OR A
    SBC HL,DE
    JR C,e3d_lv_mained
    JR Z,e3d_lv_mained
    LD HL,(E3D_P_LAT)
    CALL e3d_lv_read
    OR A
    JP NZ,e3d_lv_bad      ; the file ends inside its main part
    LD HL,(E3D_P_LAT)
    LD DE,128
    ADD HL,DE
    LD (E3D_P_LAT),HL
    JR e3d_lv_main
e3d_lv_mained:
    ; the buffer: the room past the main part, whole records, at most 4096
    LD HL,(E3D_P_LDST)
    LD DE,(E3D_P_LMAIN)
    ADD HL,DE
    LD (E3D_P_LBUF),HL
    LD HL,(E3D_P_LROOM)
    OR A
    SBC HL,DE
    LD DE,4096
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_lv_size
    EX DE,HL
e3d_lv_size:
    LD A,L
    AND 0x80
    LD L,A
    LD (E3D_P_LBUFN),HL
    ; what the main part's last record brought of the store image (0..127)
    LD HL,(E3D_P_LAT)
    LD DE,(E3D_P_LBUF)
    OR A
    SBC HL,DE
    LD (E3D_P_LFILL),HL
    XOR A
    LD (E3D_P_LEOF),A
    LD HL,0
    LD (E3D_STOREAT),HL
    LD (E3D_STOREAT+2),HL
e3d_lv_fill:
    ; more records while one fits, the file goes on and the image wants more
    LD A,(E3D_P_LEOF)
    OR A
    JR NZ,e3d_lv_put
    LD HL,(E3D_P_LLEFT+2)
    LD A,H
    OR L
    JR NZ,e3d_lv_room
    LD HL,(E3D_P_LFILL)
    LD DE,(E3D_P_LLEFT)
    OR A
    SBC HL,DE
    JR NC,e3d_lv_put      ; the buffer holds the image's rest
e3d_lv_room:
    LD HL,(E3D_P_LFILL)
    LD DE,128
    ADD HL,DE
    EX DE,HL
    LD HL,(E3D_P_LBUFN)
    OR A
    SBC HL,DE
    JR C,e3d_lv_put       ; full
    LD HL,(E3D_P_LBUF)
    LD DE,(E3D_P_LFILL)
    ADD HL,DE
    CALL e3d_lv_read
    OR A
    JR Z,e3d_lv_got
    LD A,1
    LD (E3D_P_LEOF),A
    JR e3d_lv_put
e3d_lv_got:
    LD HL,(E3D_P_LFILL)
    LD DE,128
    ADD HL,DE
    LD (E3D_P_LFILL),HL
    JR e3d_lv_fill
e3d_lv_put:
    ; n = the buffer's bytes, at most what the image still wants
    LD HL,(E3D_P_LFILL)
    LD DE,(E3D_P_LLEFT+2)
    LD A,D
    OR E
    JR NZ,e3d_lv_n
    LD DE,(E3D_P_LLEFT)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_lv_n
    EX DE,HL
e3d_lv_n:
    LD A,H
    OR L
    JR Z,e3d_lv_bad       ; the file ends before its store image does
    PUSH HL
    EX DE,HL
    LD HL,(E3D_P_LBUF)
    CALL e3d_store
    POP DE
    JR C,e3d_lv_refused
    LD HL,(E3D_P_LLEFT)
    OR A
    SBC HL,DE
    LD (E3D_P_LLEFT),HL
    LD HL,(E3D_P_LLEFT+2)
    LD DE,0
    SBC HL,DE
    LD (E3D_P_LLEFT+2),HL
    LD HL,0
    LD (E3D_P_LFILL),HL
    LD HL,(E3D_P_LLEFT)
    LD A,H
    OR L
    LD HL,(E3D_P_LLEFT+2)
    OR H
    OR L
    JR Z,e3d_lv_done
    LD A,(E3D_P_LEOF)
    OR A
    JP Z,e3d_lv_fill
e3d_lv_bad:
    LD A,E3D_ERR_WORLD
e3d_lv_refused:
    PUSH AF
    CALL e3d_lv_dma
    POP AF
    SCF
    RET
e3d_lv_done:
    CALL e3d_lv_dma
    LD HL,(E3D_P_LDST)
    IF E3D_THINGS
    LD DE,(e3d_world_pg)
    LD A,D
    OR E
    JR Z,e3d_lvd_base
    LD HL,0x8000
e3d_lvd_base:
    ENDIF
    LD DE,(E3D_P_LMAIN)
    OR A
    RET

    IF E3D_THINGS
; e3d_lv_paged: load main part into paged RAM page (e3d_world_pg) at 0x8000
; (keeping the pager window closed around every BDOS call) and stream the store
; image through the caller's bounce buffer (E3D_P_LDST, E3D_P_LROOM).
e3d_lv_paged:
    CALL e3d_page_close
    LD HL,(E3D_P_LROOM)
    LD DE,256
    OR A
    SBC HL,DE
    JP C,e3d_lv_bad
    LD HL,0x0080
    CALL e3d_lv_read
    OR A
    JP NZ,e3d_lv_bad
    LD IX,0x0080
    CALL e3d_is_level
    JP C,e3d_lv_bad
    LD L,(IX+4)
    LD H,(IX+5)
    LD (E3D_P_LMAIN),HL
    LD DE,32
    OR A
    SBC HL,DE
    JP C,e3d_lv_bad
    LD HL,(E3D_P_LMAIN)
    LD DE,0x4001
    OR A
    SBC HL,DE
    JP NC,e3d_lv_bad      ; main part > 16 KiB
    LD L,(IX+6)
    LD H,(IX+7)
    LD A,H
    OR L
    JP Z,e3d_lv_bad
    LD DE,257
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JP NC,e3d_lv_bad
    LD DE,0
    LD B,14
e3d_lvp_bytes:
    ADD HL,HL
    RL E
    RL D
    DJNZ e3d_lvp_bytes
    LD (E3D_P_LLEFT),HL
    LD (E3D_P_LLEFT+2),DE
    LD HL,0x8000
    LD (E3D_P_LAT),HL
    LD HL,(E3D_P_LMAIN)
    LD (E3D_P_LFILL),HL
    JR e3d_lvp_copy
e3d_lvp_next:
    LD HL,0x0080
    CALL e3d_lv_read
    OR A
    JP NZ,e3d_lv_bad
e3d_lvp_copy:
    LD HL,(E3D_P_LFILL)
    LD DE,128
    OR A
    SBC HL,DE
    JR NC,e3d_lvp_full
    LD BC,(E3D_P_LFILL)
    PUSH BC
    DI
    CALL e3d_page_world
    LD HL,0x0080
    LD DE,(E3D_P_LAT)
    LDIR
    CALL e3d_page_close
    EI
    POP BC
    LD HL,0x0080
    ADD HL,BC
    LD A,128
    SUB C
    LD C,A
    LD B,0
    LD (E3D_P_LFILL),BC
    LD DE,(E3D_P_LDST)
    LDIR
    JR e3d_lvp_store
e3d_lvp_full:
    LD (E3D_P_LFILL),HL
    DI
    CALL e3d_page_world
    LD HL,0x0080
    LD DE,(E3D_P_LAT)
    LD BC,128
    LDIR
    LD (E3D_P_LAT),DE
    CALL e3d_page_close
    EI
    LD HL,(E3D_P_LFILL)
    LD A,H
    OR L
    JR NZ,e3d_lvp_next
e3d_lvp_store:
    LD HL,(E3D_P_LDST)
    LD (E3D_P_LBUF),HL
    LD HL,(E3D_P_LROOM)
    LD DE,4096
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_lvp_bsz
    EX DE,HL
e3d_lvp_bsz:
    LD A,L
    AND 0x80
    LD L,A
    LD (E3D_P_LBUFN),HL
    XOR A
    LD (E3D_P_LEOF),A
    LD HL,0
    LD (E3D_STOREAT),HL
    LD (E3D_STOREAT+2),HL
    JP e3d_lv_fill
    ENDIF

; e3d_lv_read: the file's next record to HL. A = 0 when one was read.
e3d_lv_read:
    EX DE,HL
    LD C,26               ; set the DMA address
    CALL 5
    LD C,20               ; read sequential
    LD DE,(E3D_P_LFCB)
    JP 5

; e3d_lv_dma: the DMA address back at 0x0080, where the CCP keeps it.
e3d_lv_dma:
    LD DE,0x0080
    LD C,26
    JP 5

; e3d_is_level: CF = 1 unless IX points at "W3D", 2.
e3d_is_level:
    LD A,(IX+0)
    CP 'W'
    JR NZ,e3d_il_no
    LD A,(IX+1)
    CP '3'
    JR NZ,e3d_il_no
    LD A,(IX+2)
    CP 'D'
    JR NZ,e3d_il_no
    LD A,(IX+3)
    CP 2
    RET Z
e3d_il_no:
    SCF
    RET

; e3d_check_level: CF = 1 (A the reason) when (WORLDP, WORLDLEN) is not a
; level's main part the engine can draw: its length, 1..255 cells, its start
; cell among them, a store image; the machine needs the level store.
e3d_check_level:
    LD A,(E3D_P_ID+9)
    BIT CAP_UNIT_MEMORY-16,A
    LD A,E3D_ERR_MACHINE
    SCF
    RET Z
    LD IX,(E3D_WORLDP)
    LD L,(IX+4)
    LD H,(IX+5)
    LD DE,(E3D_WORLDLEN)
    OR A
    SBC HL,DE
    JR NZ,e3d_cl_bad
    LD A,(IX+9)
    OR A
    JR NZ,e3d_cl_bad
    LD A,(IX+8)
    OR A
    JR Z,e3d_cl_bad
    LD B,A
    LD A,(IX+10)
    CP B
    JR NC,e3d_cl_bad
    LD A,(IX+6)
    OR (IX+7)
    JR Z,e3d_cl_bad
    LD A,1
    LD (E3D_P_TEXN),A     ; a level always has its textures
    IF E3D_THINGS
    XOR A
    LD (E3D_P_THCCNT),A
    ENDIF
    OR A
    RET
e3d_cl_bad:
    LD A,E3D_ERR_WORLD
    SCF
    RET

; e3d_level_camera: the camera at the level's start (the eye E3D_EYE2 above
; its point), standing.
e3d_level_camera:
    LD IX,(E3D_WORLDP)
    LD L,(IX+12)
    LD H,(IX+13)
    LD (E3D_CAMX),HL
    LD L,(IX+14)
    LD H,(IX+15)
    LD DE,E3D_EYE2
    ADD HL,DE
    LD (E3D_CAMY),HL
    LD L,(IX+16)
    LD H,(IX+17)
    LD (E3D_CAMZ),HL
    LD A,(IX+10)
    LD (E3D_CELL),A
    LD A,(IX+11)
    LD (E3D_YAW),A
    XOR A
    LD (E3D_PITCH),A
    LD HL,0
    LD (E3D_P_MVY),HL
    LD A,1
    LD (E3D_P_MGND),A
    JP e3d_find_cell

; --- The cell the eye is in ---

; e3d_find_cell: CELL = the cell whose planes hold the eye: the one it was in
; when it still does, else the first that does; unchanged when none does.
e3d_find_cell:
    LD HL,(E3D_CAMX)
    LD (E3D_P_QX),HL
    LD HL,(E3D_CAMY)
    LD (E3D_P_QY),HL
    LD HL,(E3D_CAMZ)
    LD (E3D_P_QZ),HL
    LD A,(E3D_CELL)
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    RET C
    LD IX,(E3D_WORLDP)
    LD B,(IX+8)
    LD C,0
e3d_fc_cell:
    PUSH BC
    LD A,C
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    POP BC
    JR C,e3d_fc_found
    INC C
    DJNZ e3d_fc_cell
    RET
e3d_fc_found:
    LD A,C
    LD (E3D_CELL),A
    RET

; e3d_cell_entry: HL = cell A's entry in the cell table.
e3d_cell_entry:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD IX,(E3D_WORLDP)
    LD E,(IX+20)
    LD D,(IX+21)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    RET

; e3d_in_hull0: CF = 1 when the point (QX, QY, QZ) lies inside every plane
; of the cell or brush whose table entry is at HL (n . p <= d + 1/64).
e3d_in_hull0:
    XOR A
    LD (E3D_P_MHULL),A    ; no box: the hull is the point
    LD (E3D_P_MHULL+1),A
    LD (E3D_P_MHULL+2),A
    JR e3d_hull

; e3d_in_brush: CF = 1 when the player's box at (QX, QY, QZ) overlaps the
; brush whose table entry is at HL: for every plane, n . p - d < the box's
; reach along n.
e3d_in_brush:
    LD A,0xFF
    LD (E3D_P_MHULL),A    ; the reach is worked out per plane
; e3d_hull: the planes at HL's entry against the point (MHULL 0) or the
; player's box (MHULL 0xFF).
e3d_hull:
    CALL e3d_planes
    RET Z                 ; none: CF = 0
e3d_hull_plane:
    CALL e3d_plane_side   ; MDOT = n . p - (d << 14)
    LD A,(E3D_P_MHULL)
    CP 0xFF
    JR Z,e3d_hull_box
    ; the point: outside when MDOT > 256 (1/64 of a unit)
    LD HL,(E3D_P_MDOT+2)
    BIT 7,H
    JR NZ,e3d_hull_in     ; negative: inside
    LD A,H
    OR L
    JR NZ,e3d_hull_out    ; >= 65536: outside
    LD HL,(E3D_P_MDOT)
    LD DE,257
    OR A
    SBC HL,DE
    JR C,e3d_hull_in      ; <= 256: inside
e3d_hull_out:
    OR A
    RET
e3d_hull_box:
    ; the box: overlaps the plane's inside while MDOT < reach (MMUL)
    CALL e3d_box_reach    ; MMUL = the box's reach along n, x 16384
    LD HL,(E3D_P_MDOT)
    LD DE,(E3D_P_MMUL)
    OR A
    SBC HL,DE
    LD HL,(E3D_P_MDOT+2)
    LD DE,(E3D_P_MMUL+2)
    SBC HL,DE             ; MDOT - reach
    JP PE,e3d_hull_ovf
    BIT 7,H
    JR Z,e3d_hull_out     ; >= 0: the box is past this plane
    JR e3d_hull_in
e3d_hull_ovf:
    BIT 7,H
    JR NZ,e3d_hull_out    ; overflowed negative: the true difference is positive
e3d_hull_in:
    LD HL,(E3D_P_MPLN)
    LD DE,8
    ADD HL,DE
    LD (E3D_P_MPLN),HL
    LD HL,E3D_P_MCNT
    DEC (HL)
    JR NZ,e3d_hull_plane
    SCF                   ; inside every plane
    RET

; e3d_planes: the planes of the cell or brush whose table entry is at HL:
; MPLN the first, MCNT how many. Z (and CF = 0) when it has none.
e3d_planes:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(HL)             ; the planes' count
    OR A
    RET Z
    LD (E3D_P_MCNT),A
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
    LD (E3D_P_MPLN),HL
    OR A                  ; NZ, CF = 0
    RET

; e3d_view_eye: E3D_VIEW = the camera; on a level, moved 1 unit into its
; cell from each of the cell's planes it lies on or (within the cells' 1/64
; tolerance) past. A unit looks through a portal only from behind its plane:
; an eye in a portal's plane would see nothing through it. The eye is worked
; out in Q and written to E3D_VIEW once: E3D_VIEW never holds the camera
; while the frame's eye is still being found.
e3d_view_eye:
    LD HL,E3D_CAMX
    LD A,(E3D_KIND)
    CP 2
    JR NZ,e3d_ve_set      ; not a level: the camera
    LD DE,E3D_P_QX
    LD BC,6
    LDIR
    LD A,(E3D_CELL)
    CALL e3d_cell_entry
    CALL e3d_planes
    JR Z,e3d_ve_q
e3d_ve_plane:
    CALL e3d_plane_side
    LD A,(E3D_P_MDOT+3)
    RLA
    CALL NC,e3d_ve_nudge  ; on it or past it: 1 unit back
    LD HL,(E3D_P_MPLN)
    LD DE,8
    ADD HL,DE
    LD (E3D_P_MPLN),HL
    LD HL,E3D_P_MCNT
    DEC (HL)
    JR NZ,e3d_ve_plane
e3d_ve_q:
    LD HL,E3D_P_QX
e3d_ve_set:
    LD DE,E3D_VIEWX
    LD BC,6
    LDIR
    RET

; e3d_ve_nudge: Q 1 unit against the plane at MPLN, along its normal's
; largest axis (x, then y, then z on a tie).
e3d_ve_nudge:
    LD IX,0               ; the largest |n| so far
    LD BC,0               ; C: its axis (0, 2, 4), B: this one
    LD HL,(E3D_P_MPLN)
e3d_vn_axis:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    BIT 7,D
    JR Z,e3d_vn_abs
    XOR A
    SUB E
    LD E,A
    SBC A,A
    SUB D
    LD D,A                ; |n|
e3d_vn_abs:
    PUSH IX
    POP HL
    OR A
    SBC HL,DE             ; CF: larger than the largest so far
    JR NC,e3d_vn_less
    PUSH DE
    POP IX
    LD C,B
e3d_vn_less:
    POP HL
    INC B
    INC B
    LD A,B
    CP 6
    JR C,e3d_vn_axis
    LD B,0
    LD HL,(E3D_P_MPLN)
    ADD HL,BC
    INC HL
    LD A,(HL)             ; the component's sign
    LD HL,E3D_P_QX
    ADD HL,BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    DEC DE                ; n > 0: 1 less
    RLA
    JR NC,e3d_vn_set
    INC DE
    INC DE                ; n < 0: 1 more
e3d_vn_set:
    LD (HL),D
    DEC HL
    LD (HL),E
    RET

; e3d_plane_side: MDOT = nx QX + ny QY + nz QZ - (d << 14) for the plane at
; MPLN (s32). An axis-aligned plane (one component +-16384, the others 0) is
; worked out without multiplying: MDOT = (+-q - d) << 14, the same value.
e3d_plane_side:
    LD IX,(E3D_P_MPLN)
    LD A,(IX+0)
    OR (IX+2)
    OR (IX+4)
    JR NZ,e3d_ps_any      ; a low byte: not axis-aligned
    LD A,(IX+3)
    OR (IX+5)
    LD HL,(E3D_P_QX)
    LD C,(IX+1)
    JR Z,e3d_ps_one       ; y and z 0: x is the axis
    LD A,(IX+1)
    OR (IX+5)
    LD HL,(E3D_P_QY)
    LD C,(IX+3)
    JR Z,e3d_ps_one
    LD A,(IX+1)
    OR (IX+3)
    LD HL,(E3D_P_QZ)
    LD C,(IX+5)
    JR NZ,e3d_ps_any
e3d_ps_one:
    LD A,C
    CP 0x40
    JR Z,e3d_ps_pos       ; +16384
    CP 0xC0
    JR NZ,e3d_ps_any
    XOR A                 ; -16384: -q
    SUB L
    LD L,A
    SBC A,A
    SUB H
    LD H,A
e3d_ps_pos:
    LD E,(IX+6)
    LD D,(IX+7)
    OR A
    SBC HL,DE             ; +-q - d
    LD A,L                ; << 14: the low word (it and 3) << 14, the high it >> 2
    AND 3
    RRCA
    RRCA
    LD B,A
    LD C,0
    SRA H
    RR L
    SRA H
    RR L
    LD (E3D_P_MDOT),BC
    LD (E3D_P_MDOT+2),HL
    RET
e3d_ps_any:
    LD HL,(E3D_P_MPLN)
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD BC,(E3D_P_QX)
    CALL e3d_smul         ; MMUL = DE x BC
    LD HL,(E3D_P_MMUL)
    LD (E3D_P_MDOT),HL
    LD HL,(E3D_P_MMUL+2)
    LD (E3D_P_MDOT+2),HL
    LD HL,(E3D_P_MPLN)
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD BC,(E3D_P_QY)
    CALL e3d_smul
    CALL e3d_dot_add
    LD HL,(E3D_P_MPLN)
    LD DE,4
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD BC,(E3D_P_QZ)
    CALL e3d_smul
    CALL e3d_dot_add
    ; less d << 14
    LD HL,(E3D_P_MPLN)
    LD DE,6
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,E                ; d << 14: the low word (d and 3) << 14, the high d >> 2
    AND 3
    RRCA
    RRCA
    LD B,A
    LD C,0
    SRA D
    RR E
    SRA D
    RR E
    LD HL,(E3D_P_MDOT)
    OR A
    SBC HL,BC
    LD (E3D_P_MDOT),HL
    LD HL,(E3D_P_MDOT+2)
    SBC HL,DE
    LD (E3D_P_MDOT+2),HL
    RET

; e3d_dot_add: MDOT += MMUL.
e3d_dot_add:
    LD HL,(E3D_P_MDOT)
    LD DE,(E3D_P_MMUL)
    ADD HL,DE
    LD (E3D_P_MDOT),HL
    LD HL,(E3D_P_MDOT+2)
    LD DE,(E3D_P_MMUL+2)
    ADC HL,DE
    LD (E3D_P_MDOT+2),HL
    RET

; e3d_box_reach: MMUL = |nx| HALF + |nz| HALF + (ny > 0 ? ny FEET : -ny
; HEAD) for the plane at MPLN, x 16384: how far the box reaches from the eye
; against n (its least n . p is n . eye less this). The box overlaps a brush's
; plane's inside while n . eye - d < the reach.
e3d_box_reach:
    LD HL,(E3D_P_MPLN)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    CALL e3d_abs_de
    LD HL,0
    ADD HL,DE             ; |nx| (at most 16384)
    EX (SP),HL
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)             ; nz
    CALL e3d_abs_de
    POP HL
    ADD HL,DE             ; |nx| + |nz|, at most 32768
    ; x HALF (16): a 32-bit shift by 4
    LD DE,0
    LD B,4
e3d_br_half:
    ADD HL,HL
    RL E
    RL D
    DJNZ e3d_br_half
    LD (E3D_P_MMUL),HL
    LD (E3D_P_MMUL+2),DE
    ; ny: down (ny < 0) the box's feet reach FEET below the eye; up its head HEAD
    LD HL,(E3D_P_MPLN)
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD BC,E3D_FEET
    BIT 7,D
    JR Z,e3d_br_up
    CALL e3d_abs_de
    LD BC,E3D_HEAD
e3d_br_up:
    PUSH BC
    LD HL,(E3D_P_MMUL)
    PUSH HL
    LD HL,(E3D_P_MMUL+2)
    PUSH HL
    CALL e3d_smul         ; |ny| x the reach
    POP DE
    POP BC
    POP AF                ; (the reach, dropped)
    LD HL,(E3D_P_MMUL)
    ADD HL,BC
    LD (E3D_P_MMUL),HL
    LD HL,(E3D_P_MMUL+2)
    ADC HL,DE
    LD (E3D_P_MMUL+2),HL
    RET

; e3d_abs_de: DE = |DE|. Clobbers A.
e3d_abs_de:
    BIT 7,D
    RET Z
    LD A,D
    CPL
    LD D,A
    LD A,E
    CPL
    LD E,A
    INC DE
    RET

; e3d_smul: MMUL = DE x BC, signed 16 x 16 -> 32.
e3d_smul:
    LD A,D
    XOR B
    PUSH AF               ; the sign in bit 7
    CALL e3d_abs_de
    LD H,B
    LD L,C
    BIT 7,H
    JR Z,e3d_sm_pos
    CALL e3d_neg_hl
e3d_sm_pos:
    LD B,H
    LD C,L
    CALL e3d_umul16       ; DE:HL = BC x DE
    POP AF
    RLA
    JR NC,e3d_sm_store
    ; negate DE:HL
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
    INC HL
    LD A,H
    OR L
    JR NZ,e3d_sm_store
    INC DE
e3d_sm_store:
    LD (E3D_P_MMUL),HL
    LD (E3D_P_MMUL+2),DE
    RET

; --- Moving the player ---

; e3d_blocked: CF = 1 when the player's box at (QX, QY, QZ) overlaps a
; brush of the level. The brushes tried are the eye's cell's list, each
; first against its widened box: outside it, it is missed; inside, an
; axis-aligned brush is hit and any other is tried against its planes. A
; level without the lists tries every brush against its planes.
e3d_blocked:
    LD IX,(E3D_WORLDP)
    LD L,(IX+30)
    LD H,(IX+31)
    LD A,H
    OR L
    JP Z,e3d_blocked_all
    LD A,(E3D_CELL)
    LD E,A
    LD D,0
    EX DE,HL
    ADD HL,HL
    ADD HL,HL             ; 4 x the cell
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE             ; its list's entry
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(HL)             ; its brushes
    OR A
    RET Z                 ; none near: CF = 0
    LD L,A
    LD H,0
    LD (E3D_P_MBRN),HL
    LD HL,(E3D_WORLDP)
    ADD HL,DE
    LD (E3D_P_MBR),HL     ; the next brush number
e3d_bk_next:
    LD HL,(E3D_P_MBR)
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (E3D_P_MBR),HL
    PUSH DE               ; the brush's number
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 12 x it
    LD IX,(E3D_WORLDP)
    LD E,(IX+28)
    LD D,(IX+29)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    PUSH HL
    POP IX                ; its box
    CALL e3d_box_in
    POP HL
    JR NC,e3d_bk_skip
    ADD HL,HL
    ADD HL,HL             ; 4 x the number
    LD IX,(E3D_WORLDP)
    LD E,(IX+22)
    LD D,(IX+23)
    ADD HL,DE
    LD DE,(E3D_WORLDP)
    ADD HL,DE             ; its brush table entry
    INC HL
    INC HL
    INC HL
    BIT 0,(HL)
    SCF
    RET NZ                ; axis-aligned: its box is the test
    DEC HL
    DEC HL
    DEC HL
    CALL e3d_in_brush
    RET C
e3d_bk_skip:
    LD HL,(E3D_P_MBRN)
    DEC HL
    LD (E3D_P_MBRN),HL
    LD A,H
    OR L
    JR NZ,e3d_bk_next
    RET                   ; CF = 0

; e3d_box_in: CF = 1 when (QX, QY, QZ) lies strictly inside the box at IX
; (x0, x1, y0, y1, z0, z1).
e3d_box_in:
    LD DE,(E3D_P_QX)
    CALL e3d_bx_axis
    RET NC
    LD DE,(E3D_P_QY)
    INC IX
    INC IX
    INC IX
    INC IX
    CALL e3d_bx_axis
    RET NC
    LD DE,(E3D_P_QZ)
    INC IX
    INC IX
    INC IX
    INC IX
; e3d_bx_axis: CF = 1 when (IX+0) < DE < (IX+2) (s16, a difference that fits).
e3d_bx_axis:
    LD L,(IX+0)
    LD H,(IX+1)
    OR A
    SBC HL,DE             ; low - q: negative when q is above it
    JP P,e3d_bx_out
    LD L,(IX+2)
    LD H,(IX+3)
    SCF
    SBC HL,DE             ; high - q - 1: negative (or q = high) when q is not below it
    JP M,e3d_bx_out
    SCF
    RET
e3d_bx_out:
    OR A
    RET

; e3d_blocked_all: e3d_blocked for a level without the lists: every brush
; against its planes.
e3d_blocked_all:
    LD IX,(E3D_WORLDP)
    LD L,(IX+18)
    LD H,(IX+19)
    LD A,H
    OR L
    RET Z                 ; no brushes
    LD (E3D_P_MBRN),HL
    LD L,(IX+22)
    LD H,(IX+23)
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD (E3D_P_MBR),HL
e3d_bl_brush:
    LD HL,(E3D_P_MBR)
    CALL e3d_in_brush
    RET C
    LD HL,(E3D_P_MBR)
    LD DE,4
    ADD HL,DE
    LD (E3D_P_MBR),HL
    LD HL,(E3D_P_MBRN)
    DEC HL
    LD (E3D_P_MBRN),HL
    LD A,H
    OR L
    JR NZ,e3d_bl_brush
    RET                   ; CF = 0

; e3d_try_at: CF = 1 when the box fits at (QX, QY, QZ); then the camera
; goes there.
e3d_try_at:
    CALL e3d_blocked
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

; e3d_here: (QX, QY, QZ) = the camera.
e3d_here:
    LD HL,(E3D_CAMX)
    LD (E3D_P_QX),HL
    LD HL,(E3D_CAMY)
    LD (E3D_P_QY),HL
    LD HL,(E3D_CAMZ)
    LD (E3D_P_QZ),HL
    RET

; e3d_move2: the core's e3d_move on a level: x by DX, then z by DZ, each in
; steps of at most 8; a step a brush stops is tried E3D_STAIR higher (a stair)
; and then lowered back onto what is under it. The eye's cell follows.
e3d_move2:
    LD HL,(E3D_P_DX)
    XOR A
    CALL e3d_mv_axis
    LD HL,(E3D_P_DZ)
    LD A,2
    CALL e3d_mv_axis
    JP e3d_find_cell
e3d_mv_axis:
    LD (E3D_P_MAXIS),A
e3d_mv_more:
    LD A,H
    OR L
    RET Z
    LD DE,8
    BIT 7,H
    JR Z,e3d_mv_pos
    LD DE,-8
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,e3d_mv_last     ; -8 <= HL
    JR e3d_mv_part
e3d_mv_pos:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_mv_last      ; HL < 8
e3d_mv_part:
    OR A
    SBC HL,DE             ; the rest after a step of DE
    PUSH HL
    EX DE,HL
    CALL e3d_mv_step
    POP HL
    JR C,e3d_mv_more
    RET                   ; stopped: the rest stops too
e3d_mv_last:
    ; HL is the last step
e3d_mv_step:
    LD (E3D_P_MSTEP),HL
    CALL e3d_here
    CALL e3d_mv_add
    CALL e3d_try_at
    RET C
    ; a stair: the same step E3D_STAIR higher, when the player stands
    LD A,(E3D_P_MGND)
    OR A
    RET Z
    CALL e3d_here
    LD HL,(E3D_P_QY)
    LD DE,E3D_STAIR
    ADD HL,DE
    LD (E3D_P_QY),HL
    CALL e3d_blocked      ; room above?
    CCF
    RET NC
    CALL e3d_mv_add
    CALL e3d_try_at
    RET NC
    ; and down again onto the step
    LD B,E3D_STAIR
    CALL e3d_drop
    SCF
    RET

; e3d_mv_add: QX or QZ (MAXIS) += MSTEP.
e3d_mv_add:
    LD DE,(E3D_P_MSTEP)
    LD A,(E3D_P_MAXIS)
    OR A
    JR NZ,e3d_ma_z
    LD HL,(E3D_P_QX)
    ADD HL,DE
    LD (E3D_P_QX),HL
    RET
e3d_ma_z:
    LD HL,(E3D_P_QZ)
    ADD HL,DE
    LD (E3D_P_QZ),HL
    RET

; e3d_drop: the player lowered by up to B units (1..127), as far as the
; brushes let it. CF = 1 when one stopped it short: it stands on it.
e3d_drop:
    LD A,B
    LD (E3D_P_MHI),A
    XOR A
    LD (E3D_P_MLO),A
    LD A,1                ; a unit first: standing costs one test
    CALL e3d_drop_free
    JR NC,e3d_dr_short
    LD A,(E3D_P_MHI)
    CP 1
    JR Z,e3d_dr_all
    CALL e3d_drop_free
    JR C,e3d_dr_all
    LD A,1
    LD (E3D_P_MLO),A
    ; free at LO, stopped at HI: halve the gap
e3d_dr_halve:
    LD A,(E3D_P_MLO)
    LD B,A
    LD A,(E3D_P_MHI)
    SUB B
    CP 2
    JR C,e3d_dr_short
    SRL A
    ADD A,B
    PUSH AF
    CALL e3d_drop_free
    POP BC
    LD A,B
    JR NC,e3d_dr_hi
    LD (E3D_P_MLO),A
    JR e3d_dr_halve
e3d_dr_hi:
    LD (E3D_P_MHI),A
    JR e3d_dr_halve
e3d_dr_all:
    LD A,(E3D_P_MHI)
    CALL e3d_drop_go
    OR A
    RET
e3d_dr_short:
    LD A,(E3D_P_MLO)
    CALL e3d_drop_go
    SCF
    RET

; e3d_drop_free: CF = 1 when the box fits A units below the camera.
e3d_drop_free:
    PUSH AF
    CALL e3d_here
    POP AF
    LD E,A
    LD D,0
    LD HL,(E3D_P_QY)
    OR A
    SBC HL,DE
    LD (E3D_P_QY),HL
    CALL e3d_blocked
    CCF
    RET

; e3d_drop_go: the camera A units lower.
e3d_drop_go:
    LD E,A
    LD D,0
    LD HL,(E3D_CAMY)
    OR A
    SBC HL,DE
    LD (E3D_CAMY),HL
    RET

; e3d_fall: see e3d.inc. The fall speed grows by E3D_GRAVITY a frame up to
; E3D_FALLMAX; the player drops a unit at a time until a brush is under it.
e3d_fall:
    LD A,(E3D_KIND)
    CP 2
    RET NZ
    LD A,(E3D_OPTS)
    AND E3D_OPT_FLY
    RET NZ
    LD HL,(E3D_P_MVY)
    LD DE,E3D_GRAVITY
    ADD HL,DE
    LD DE,E3D_FALLMAX+1
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_fl_speed
    LD HL,E3D_FALLMAX
e3d_fl_speed:
    LD (E3D_P_MVY),HL
    LD B,L
    CALL e3d_drop
    JR C,e3d_fl_landed
    XOR A
    LD (E3D_P_MGND),A
    JP e3d_find_cell
e3d_fl_landed:
    LD HL,0
    LD (E3D_P_MVY),HL
    LD A,1
    LD (E3D_P_MGND),A
    JP e3d_find_cell

    IF E3D_THINGS
; --- Things (hc2000-3d-game, doc plan-things): the frame's things for the units ---
E3D_P_THBUF  EQU E3D_RAM+0x600   ; the frame's things as the units read them: how many, 14 bytes each (337); the weapon (8)
E3D_P_THFX   EQU E3D_RAM+0x760   ; s16 the view's forward axis (Q14)
E3D_P_THFY   EQU E3D_RAM+0x762
E3D_P_THFZ   EQU E3D_RAM+0x764
E3D_P_THI    EQU E3D_RAM+0x766   ; the game's things left
E3D_P_THIN   EQU E3D_RAM+0x767   ; u16 the game's thing
E3D_P_THOUT  EQU E3D_RAM+0x769   ; u16 its entry in THBUF
E3D_P_THW    EQU E3D_RAM+0x76B   ; its picture's half width and half height
E3D_P_THH    EQU E3D_RAM+0x76C
E3D_P_THK    EQU E3D_RAM+0x76D   ; the point being placed (0 its centre, 1-8 its box's corners)
E3D_P_THSZ   EQU E3D_RAM+0x76E   ; u16 the level's pictures' sizes
E3D_P_THSV   EQU E3D_RAM+0x770   ; u32 E3D_STOREAT, kept
E3D_P_THBX   EQU E3D_RAM+0x774   ; u16 the cell box being tried
E3D_P_THCWLD EQU E3D_RAM+0x776   ; u16 WORLDP of last frame's THBUF
E3D_P_THCCNT EQU E3D_RAM+0x778   ; valid cached entries in THBUF
E3D_THMAX    EQU 24              ; the things the units draw at most

; e3d_give_things: the game's things (E3D_THINGP, E3D_THINGN) as the units read
; them, to the share page (store page 255, 0x3A00): each one whose picture
; the level has, with its colormap level and its cells (e3d.inc).
e3d_give_things:
    CALL e3d_gt_build
    JP e3d_gt_store

e3d_gt_build:
    XOR A
    LD (E3D_P_THBUF),A
    LD A,(E3D_KIND)
    CP 2
    RET NZ
    LD HL,(E3D_WORLDP)
    LD DE,(E3D_P_THCWLD)
    OR A
    SBC HL,DE
    JR Z,e3d_th_samew
    LD HL,(E3D_WORLDP)
    LD (E3D_P_THCWLD),HL
    XOR A
    LD (E3D_P_THCCNT),A
e3d_th_samew:
    LD IX,(E3D_WORLDP)
    LD L,(IX+32)
    LD H,(IX+33)
    LD A,H
    OR L
    JP Z,e3d_th_write     ; a level without pictures: none
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD (E3D_P_THSZ),HL
    CALL e3d_th_forward
    LD HL,E3D_P_THBUF+1
    LD (E3D_P_THOUT),HL
    LD HL,(E3D_THINGP)
    LD (E3D_P_THIN),HL
    LD A,(E3D_THINGN)
    CP E3D_THMAX+1
    JR C,e3d_th_n
    LD A,E3D_THMAX
e3d_th_n:
    OR A
    JP Z,e3d_th_write
    LD (E3D_P_THI),A
e3d_th_one:
    LD IX,(E3D_P_THIN)
    LD A,(IX+6)           ; its picture
    LD HL,(E3D_P_THSZ)
    CP (HL)
    JR NC,e3d_th_skip     ; none (0xFF), or not one of the level's
    INC HL
    LD E,A
    LD D,0
    ADD HL,DE
    ADD HL,DE
    LD A,(HL)
    SRL A
    LD (E3D_P_THW),A      ; w / 2
    INC HL
    LD A,(HL)
    SRL A
    LD (E3D_P_THH),A      ; h / 2
    ; x, y, z and the picture as the game gave them, then its level, its flags;
    ; reuse THOUT[9..13] when the slot's x, y, z, picture match last frame's
    LD A,(E3D_P_THCCNT)
    LD B,A
    LD A,(E3D_P_THBUF)
    CP B
    JR NC,e3d_th_miss
    PUSH IX
    POP HL
    LD DE,(E3D_P_THOUT)
    LD B,7
e3d_th_cmp:
    LD A,(DE)
    CP (HL)
    JR NZ,e3d_th_miss
    INC HL
    INC DE
    DJNZ e3d_th_cmp
    PUSH DE
    CALL e3d_th_level
    POP DE
    LD (DE),A
    INC DE
    LD IX,(E3D_P_THIN)
    LD A,(IX+8)
    LD (DE),A
    JR e3d_th_kept
e3d_th_miss:
    PUSH IX
    POP HL
    LD DE,(E3D_P_THOUT)
    LD BC,7
    LDIR
    PUSH DE
    CALL e3d_th_level
    POP DE
    LD (DE),A
    INC DE
    LD IX,(E3D_P_THIN)
    LD A,(IX+8)           ; its flags
    LD (DE),A
    INC DE
    XOR A
    LD B,5
e3d_th_zero:
    LD (DE),A
    INC DE
    DJNZ e3d_th_zero
    CALL e3d_th_cells
e3d_th_kept:
    LD HL,(E3D_P_THOUT)
    LD DE,14
    ADD HL,DE
    LD (E3D_P_THOUT),HL
    LD HL,E3D_P_THBUF
    INC (HL)
e3d_th_skip:
    LD HL,(E3D_P_THIN)
    LD DE,9
    ADD HL,DE
    LD (E3D_P_THIN),HL
    LD HL,E3D_P_THI
    DEC (HL)
    JP NZ,e3d_th_one
e3d_th_write:
    LD A,(E3D_P_THBUF)
    LD (E3D_P_THCCNT),A
    ; the weapon in view after the 24 things: picture, x, y, scale, level (its light >> 2), 0
    LD HL,E3D_WEAPON
    LD DE,E3D_P_THBUF+337
    LD BC,6
    LDIR
    LD A,(E3D_WEAPON+6)
    SRL A
    SRL A
    LD (DE),A
    INC DE
    XOR A
    LD (DE),A
    RET

e3d_gt_store:
    LD A,(E3D_KIND)
    CP 2
    RET NZ
    ; to the share page at 0x3A00 (store address 0x3FFA00), E3D_STOREAT kept
    LD HL,(E3D_STOREAT)
    LD (E3D_P_THSV),HL
    LD HL,(E3D_STOREAT+2)
    LD (E3D_P_THSV+2),HL
    LD HL,0xFA00
    LD (E3D_STOREAT),HL
    LD HL,0x003F
    LD (E3D_STOREAT+2),HL
    LD DE,1+14*E3D_THMAX+8
    LD HL,E3D_P_THBUF
    CALL e3d_store
    LD HL,(E3D_P_THSV)
    LD (E3D_STOREAT),HL
    LD HL,(E3D_P_THSV+2)
    LD (E3D_STOREAT+2),HL
    RET

; e3d_th_sine: DE = sin A (Q14, the engine's table).
e3d_th_sine:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,E3D_SINE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    RET

; e3d_th_q14: HL = MMUL >> 14 (its low 16 bits).
e3d_th_q14:
    LD HL,(E3D_P_MMUL)
    LD DE,(E3D_P_MMUL+2)
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D
    EX DE,HL
    RET

; e3d_th_forward: the view's forward axis: (sin y cos p >> 14, sin p, cos y
; cos p >> 14), as the units'.
e3d_th_forward:
    LD A,(E3D_PITCH)
    ADD A,64
    CALL e3d_th_sine      ; cos p
    PUSH DE
    LD A,(E3D_YAW)
    CALL e3d_th_sine
    POP BC
    PUSH BC
    CALL e3d_smul
    CALL e3d_th_q14
    LD (E3D_P_THFX),HL
    LD A,(E3D_YAW)
    ADD A,64
    CALL e3d_th_sine
    POP BC
    CALL e3d_smul
    CALL e3d_th_q14
    LD (E3D_P_THFZ),HL
    LD A,(E3D_PITCH)
    CALL e3d_th_sine
    LD (E3D_P_THFY),DE
    RET

; e3d_th_level: A = the colormap level of the game's thing at IX: its depth
; along the view from E3D_VIEW, f = 256 - clamp((depth - 512) 3 / 32, 0,
; 154), (light f) >> 10 (Hc2000.Asm E3dLevel.ThingLevel).
e3d_th_level:
    LD BC,(E3D_P_THFX)
    LD HL,(E3D_VIEWX)
    PUSH IX
    POP DE
    CALL e3d_th_axis
    LD HL,(E3D_P_MMUL)
    LD (E3D_P_MDOT),HL
    LD HL,(E3D_P_MMUL+2)
    LD (E3D_P_MDOT+2),HL
    LD BC,(E3D_P_THFY)
    LD HL,(E3D_VIEWY)
    PUSH IX
    POP DE
    INC DE
    INC DE
    CALL e3d_th_axis
    CALL e3d_dot_add
    LD BC,(E3D_P_THFZ)
    LD HL,(E3D_VIEWZ)
    PUSH IX
    POP DE
    INC DE
    INC DE
    INC DE
    INC DE
    CALL e3d_th_axis
    CALL e3d_dot_add
    LD HL,(E3D_P_MDOT)
    LD (E3D_P_MMUL),HL
    LD HL,(E3D_P_MDOT+2)
    LD (E3D_P_MMUL+2),HL
    CALL e3d_th_q14       ; the depth
    LD DE,512
    OR A
    SBC HL,DE             ; e = depth - 512
    JP M,e3d_tl_zero      ; nearer than 512: t = 0
    LD A,H
    OR L
    JR Z,e3d_tl_f         ; e = 0: t = 0
    LD DE,2001
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_tl_e
    LD HL,2000            ; e at most 2000
e3d_tl_e:
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE             ; 3 e
    LD B,5
e3d_tl_32:
    SRL H
    RR L
    DJNZ e3d_tl_32        ; / 32
    LD DE,155
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,e3d_tl_f
    LD HL,154             ; t at most 154
    JR e3d_tl_f
e3d_tl_zero:
    LD HL,0
e3d_tl_f:
    EX DE,HL
    LD HL,256
    OR A
    SBC HL,DE             ; f
    LD B,H
    LD C,L
    LD E,(IX+7)           ; its light
    LD D,0
    CALL e3d_smul         ; light f
    LD A,(E3D_P_MMUL+1)
    SRL A
    SRL A                 ; >> 10
    RET

; e3d_th_axis: MMUL = ((DE) - HL) x BC: an axis of the thing at DE less the
; view's, times BC.
e3d_th_axis:
    EX DE,HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    OR A
    SBC HL,DE
    EX DE,HL
    JP e3d_smul

; e3d_th_cells: the thing's cells into its entry (THOUT): the first cell
; holding its centre, then each of its box's corners (y-, y+; z-, z+; x-, x+),
; at most four, each once.
e3d_th_cells:
    XOR A
    LD (E3D_P_THK),A
    CALL e3d_th_point
    CALL e3d_th_find
    CP 0xFF
    JR Z,e3d_tc_corners
    LD IX,(E3D_P_THOUT)
    LD (IX+9),1
    LD (IX+10),A
    ; When every corner of the thing's box lies > 1 unit strictly inside every
    ; plane of its centre's cell C0, no other cell can hold any corner.
    CALL e3d_tc_inside
    RET C
e3d_tc_corners:
    LD A,1
e3d_tc_point:
    LD (E3D_P_THK),A
    CALL e3d_th_point
    ; Most corners stay inside centre cell C0; test C0 first to skip full scan.
    LD IX,(E3D_P_THOUT)
    LD A,(IX+9)
    OR A
    JR Z,e3d_tc_scan
    LD A,(IX+10)
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    JR C,e3d_tc_next
e3d_tc_scan:
    CALL e3d_th_find
    CP 0xFF
    JR Z,e3d_tc_next
    LD IX,(E3D_P_THOUT)
    LD B,(IX+9)
    LD C,A
    LD A,B
    OR A
    JR Z,e3d_tc_add
    PUSH IX
e3d_tc_seen:
    LD A,(IX+10)
    CP C
    JR Z,e3d_tc_had
    INC IX
    DJNZ e3d_tc_seen
    POP IX
e3d_tc_add:
    LD A,(IX+9)
    LD E,A
    LD D,0
    PUSH IX
    POP HL
    ADD HL,DE
    LD DE,10
    ADD HL,DE
    LD (HL),C
    INC (IX+9)
    LD A,(IX+9)
    CP 4
    RET Z
    JR e3d_tc_next
e3d_tc_had:
    POP IX
e3d_tc_next:
    LD A,(E3D_P_THK)
    INC A
    CP 9
    JR C,e3d_tc_point
    RET

; e3d_tc_inside: CF = 1 when the centre (QX, QY, QZ) in cell A has
; floor(MDOT / 16384) + (2 THW + THH + 2) < 0 on every plane of cell A.
e3d_tc_inside:
    CALL e3d_cell_entry
    CALL e3d_planes
    RET Z
    LD A,(E3D_P_THW)
    LD L,A
    LD H,0
    ADD HL,HL
    LD A,(E3D_P_THH)
    LD E,A
    LD D,0
    ADD HL,DE
    INC HL
    INC HL
    LD (E3D_P_THBX),HL    ; R = 2 THW + THH + 2
e3d_ti_plane:
    CALL e3d_plane_side
    LD A,(E3D_P_MDOT+3)
    RLA
    JR NC,e3d_ti_no       ; MDOT >= 0
    LD HL,(E3D_P_MDOT)
    LD DE,(E3D_P_MDOT+2)
    ADD HL,HL
    RL E
    RL D
    ADD HL,HL
    RL E
    RL D                  ; DE = floor(MDOT / 16384) < 0
    LD IX,(E3D_P_MPLN)
    LD A,(IX+0)
    OR (IX+1)
    LD B,A                ; B != 0 when nx != 0
    LD A,(IX+4)
    OR (IX+5)             ; A != 0 when nz != 0
    LD C,A
    OR B
    JR NZ,e3d_ti_nh
    LD A,(E3D_P_THH)      ; horizontal (nx = nz = 0): R = THH + 2
    JR e3d_ti_r1
e3d_ti_nh:
    LD A,(IX+2)
    OR (IX+3)
    JR NZ,e3d_ti_full
    LD A,B
    OR A
    JR Z,e3d_ti_ax
    LD A,C
    OR A
    JR NZ,e3d_ti_full
e3d_ti_ax:
    LD A,(E3D_P_THW)      ; axial wall (ny = 0, one of nx/nz = 0): R = THW + 2
e3d_ti_r1:
    LD L,A
    LD H,0
    INC HL
    INC HL
    JR e3d_ti_chk
e3d_ti_full:
    LD HL,(E3D_P_THBX)
e3d_ti_chk:
    ADD HL,DE
    BIT 7,H
    JR Z,e3d_ti_no        ; >= 0: within R units of this plane
    LD HL,(E3D_P_MPLN)
    LD DE,8
    ADD HL,DE
    LD (E3D_P_MPLN),HL
    LD HL,E3D_P_MCNT
    DEC (HL)
    JR NZ,e3d_ti_plane
    SCF
    RET
e3d_ti_no:
    OR A
    RET

; e3d_th_point: (QX, QY, QZ) = point THK of the thing at THIN: its centre,
; or corner k - 1 (bit 2 y, bit 1 z, bit 0 x: clear the half below, set
; above).
e3d_th_point:
    LD IX,(E3D_P_THIN)
    LD L,(IX+0)
    LD H,(IX+1)
    LD (E3D_P_QX),HL
    LD L,(IX+2)
    LD H,(IX+3)
    LD (E3D_P_QY),HL
    LD L,(IX+4)
    LD H,(IX+5)
    LD (E3D_P_QZ),HL
    LD A,(E3D_P_THK)
    OR A
    RET Z
    DEC A
    LD C,A
    LD A,(E3D_P_THW)
    LD B,C
    LD HL,E3D_P_QX
    CALL e3d_tp_half      ; bit 0: x
    SRL B
    LD HL,E3D_P_QZ
    LD A,(E3D_P_THW)
    CALL e3d_tp_half      ; bit 1: z
    SRL B
    LD HL,E3D_P_QY
    LD A,(E3D_P_THH)
    ; bit 2: y
; e3d_tp_half: the word at HL plus A when bit 0 of B is set, less A when not.
e3d_tp_half:
    LD E,A
    LD D,0
    BIT 0,B
    JR NZ,e3d_tp_add
    XOR A
    SUB E
    LD E,A
    SBC A,A
    LD D,A                ; -A
e3d_tp_add:
    LD A,(HL)
    ADD A,E
    LD (HL),A
    INC HL
    LD A,(HL)
    ADC A,D
    LD (HL),A
    RET

; e3d_th_find: A = the first cell (in the level's order) holding (QX, QY,
; QZ), its box first, then its planes (e3d_in_hull0); 0xFF none.
e3d_th_find:
    LD IX,(E3D_WORLDP)
    LD L,(IX+34)
    LD H,(IX+35)
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD B,(IX+8)
    LD C,0
    LD DE,(E3D_P_QX)
e3d_tf_cell:
    LD A,E
    SUB (HL)
    INC HL
    LD A,D
    SBC A,(HL)
    JP M,e3d_tf_sx11
    INC HL
    LD A,(HL)
    SUB E
    INC HL
    LD A,(HL)
    SBC A,D
    JP M,e3d_tf_sx9
    INC HL
    LD DE,(E3D_P_QY)
    LD A,E
    SUB (HL)
    INC HL
    LD A,D
    SBC A,(HL)
    JP M,e3d_tf_sy7
    INC HL
    LD A,(HL)
    SUB E
    INC HL
    LD A,(HL)
    SBC A,D
    JP M,e3d_tf_sy5
    INC HL
    LD DE,(E3D_P_QZ)
    LD A,E
    SUB (HL)
    INC HL
    LD A,D
    SBC A,(HL)
    JP M,e3d_tf_sz3
    INC HL
    LD A,(HL)
    SUB E
    INC HL
    LD A,(HL)
    SBC A,D
    JP M,e3d_tf_sz1
    INC HL
    PUSH HL
    PUSH BC
    LD A,C
    CALL e3d_cell_entry
    CALL e3d_in_hull0
    POP BC
    POP HL
    JR C,e3d_tf_found
    LD DE,(E3D_P_QX)
    INC C
    DJNZ e3d_tf_cell
    LD A,0xFF
    RET
e3d_tf_found:
    LD A,C
    RET
e3d_tf_sx11:
    LD A,11
    JR e3d_tf_addx
e3d_tf_sx9:
    LD A,9
e3d_tf_addx:
    ADD A,L
    LD L,A
    JR NC,e3d_tf_nextx
    INC H
e3d_tf_nextx:
    INC C
    DEC B
    JP NZ,e3d_tf_cell
    LD A,0xFF
    RET
e3d_tf_sy7:
    LD DE,7
    JR e3d_tf_add
e3d_tf_sy5:
    LD DE,5
    JR e3d_tf_add
e3d_tf_sz3:
    LD DE,3
    JR e3d_tf_add
e3d_tf_sz1:
    LD DE,1
e3d_tf_add:
    ADD HL,DE
    LD DE,(E3D_P_QX)
    INC C
    DEC B
    JP NZ,e3d_tf_cell
    LD A,0xFF
    RET
    ENDIF
