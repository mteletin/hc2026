    ASSERT LIB_E3D_VERSION == 1
; ===========================================================================
; e3d.inc -- the HC2000 3D engine, version 1: the interface a game uses
;
; What it is:  a 3D engine for the full workstation: rooms (convex cells)
;              joined by doors (portals), textured where the compute units
;              run at 28 MHz or more and flat-coloured below, drawn by the X5
;              expansion's compute units (each one a band of a 320x240x256
;              frame) and shown on the X2 card. The game owns the main loop:
;              it moves the camera with the calls below and asks for frames.
;              Two kinds of map: a W3D v1 world (box rooms, hc world
;              my.world) the game keeps whole in its memory, and a W3D v2
;              level (a Quake-style map: hc world my.map) whose main part
;              the game keeps and whose store image goes to the units' level
;              store (e3d_level), drawn with lightmaps, any plane and portal
;              angle, and walked with gravity, stairs and the level's brushes.
; Builds:      nothing on its own. A program INCLUDEs targets.inc and this
;              file before its code (only EQUs and macros here) and expands
;              E3D_CODE once, where the engine's code may sit (after its
;              own code is fine). Build: hc asm game.asm -o GAME.COM
;              --target hc2000-v2. The world: hc world my.world -o MY.W3D.
; Runs on:     the full workstation (hc2000-v2-full-workstation-v1): the X2
;              card with BDOS 115, the X5 expansion and its compute units.
;              e3d_probe says whether the machine is one.
; Interface:   the calls (each clobbers every register unless it says not;
;              CF = 1 is a failure):
;
;   e3d_probe   CF = 1 when this is not the full workstation.
;   e3d_init    HL = the world (W3D v1, below) in memory, DE = its length,
;               B = compute units (4, 8 or 16; 0 = 16), C = their clock
;               (0 3.5 MHz, 1 7, 2 14, 3 28, 4 280, 5 140; textures from 3
;               up), A = options
;               (E3D_OPT_*). Takes the X2 card (MODE 0) and the interrupts
;               (its own IM 2 table), loads the units, puts the camera at the
;               world's start. CF = 1: A = E3D_ERR_* and the machine is given
;               back. The world stays where it is: the engine reads it.
;               HL, DE may instead be a level's main part (from e3d_level):
;               then sixteen units draw it whatever B says, from the level
;               store, and the camera stands at the level's start.
;   e3d_level   DE = the FCB of a W3D v2 level file, opened (BDOS 15) and at
;               its first record; HL = where its main part goes, BC = the
;               room there (the main part and at least 256 bytes more; up to
;               4 KiB more makes the load faster: it is the store image's
;               buffer). Reads the main part to HL and writes the store image
;               into the level store from address 0 (e3d_store), the store
;               holding one level. After e3d_probe, before e3d_init (or
;               e3d_world). HL = the main part, DE = its length; CF = 1: A =
;               E3D_ERR_WORLD (not a level, cut short, or larger than the
;               room), E3D_ERR_MACHINE (no level store) or E3D_ERR_REFUSED.
;               Leaves the DMA address at 0x0080.
;   e3d_frame   draws one frame from the camera and shows it; waits for the
;               frame before when it is still on its way. CF = 1: the
;               expansion refused (E3D_FAILOP, E3D_FAILCODE); given back.
;   e3d_frame_begin, e3d_frame_end (E3D_THINGS 1): e3d_frame in two halves,
;               so the game works while the units draw: begin sends the frame
;               (its things, its geometry round, its draw round) and returns
;               as the units start drawing; end waits for them, calls the
;               game's E3D_HUD and shows the frame. Between them the game may
;               move the camera and use the level's calls (e3d_move2,
;               e3d_drop, e3d_blocked, e3d_find_cell ...), but not e3d_store
;               or another frame. CF = 1 as e3d_frame.
;   e3d_leave   gives the card (its MODE and colours), the interrupts and the
;               IOBYTE back, resets the units. Safe to call twice. Returns.
;   e3d_world   HL, DE as e3d_init: another world, or a level's main part
;               (its store image already written); the camera at its start.
;   e3d_walk    A = signed distance along the view; the walls stop it, the
;               doors let it through into the next room. On a level: the
;               player's box (16 either side of the eye, its feet 48 below,
;               its head 8 above) slides along the brushes, walks up steps
;               of up to 18, and the eye's cell follows it.
;   e3d_strafe  A = signed distance to the right, as e3d_walk.
;   e3d_fall    one frame of a level's gravity: the player falls (faster
;               each frame, at most 24 a frame) until a brush is under it.
;               Nothing on a world, or with E3D_OPT_FLY. e3d_keys calls it.
;   e3d_turn    A = signed yaw step (256 a turn).
;   e3d_look    A = signed pitch step; the pitch stays in -32..32.
;   e3d_store   HL = bytes, DE = their count (1..65527): writes them into
;               the level store (4 MiB every compute unit can show in a slot,
;               read-only: identity bit 19) at E3D_STOREAT and moves
;               E3D_STOREAT on. After e3d_probe; before or after e3d_init.
;               While the units draw it waits (a HALT a try when interrupts
;               are on). CF = 1: A = E3D_ERR_MACHINE (no level store), or
;               E3D_ERR_REFUSED (E3D_FAILOP 21, E3D_FAILCODE); the machine
;               is not given back.
;   e3d_keys    the default controls, for one frame: Q/A walk, O/P turn, W/S
;               look up and down, Z/X step left and right, and the mouse
;               (e3d_mouse). CF = 1 when EDIT is held (leave wanted).
;   e3d_mouse   the mouse, for one frame (identity bit 20; without it
;               nothing): takes its latch, sideways turns and away/towards
;               looks up/down by E3D_MSENS, the buttons to E3D_MBUTTONS, the
;               wheel added to E3D_MWHEEL. e3d_keys calls it.
;
;              The variables below are the game's to read between calls; the
;              camera's (x, z, yaw, pitch) also to set, when the cell stays
;              the one the eye is in.
;
; RAM:         the program sets E3D_RAM (a multiple of 256) before it
;              INCLUDEs this file: E3D_RAM to E3D_RAM+0x7FF is the engine's
;              (its IM 2 table at E3D_RAM, its jump at E3D_P_IMJUMP, the
;              variables below at their offsets). The game keeps its code,
;              data, world and stack out of it, and a game that opens the
;              paged RAM window (0x8000-0xBFFF) keeps it out of the window:
;              0xC000 is under the full workstation's TPA end (0xC9FF). The
;              interrupt handler uses 6 bytes of the game's stack.
; Build:       the program also sets E3D_THINGS: 0 for the units' job as it
;              always was (it draws a band's pixels itself when the X2 has no
;              span engine); 1 for a game's job that draws things (players,
;              projectiles, pickups) and needs the X2's span engine
;              (identity bit 21), its own pixel path left out for the room;
;              it takes W3D v2 levels only (E3D_ERR_WORLD for a v1 world).
;
; A level, W3D v2 (hc world level.map; doc spec-level): its main part is
; described in e3d.level.asm; its store image is for the units alone.
;
; The world, W3D v1 (made by hc world; offsets from its first byte, words
; little-endian):
;   0  "W3D", 1        4  vertices (1..255)       5  cells (1..64)
;   6  vertex table    8  cell table              10 palette
;   12 length          14 the eye above a floor   16 start x, 18 start z
;   20 start cell      21 start yaw               22 textures (0 none)
;   vertex: x, y, z (s16).  cell (16 bytes): x0, y0 (floor), z0, x1, y1
;   (ceiling), z1, its faces' offset, face count, 0.  face: flags (bits 0-1
;   the plane's axis 0 x, 1 y, 2 z; bit 2 its inside toward +axis; bits 3-6
;   its texture + 1, 0 none; bit 7 a portal), colour (the flat colour; a
;   portal: the cell behind it), the plane (s16), corner
;   count n (3..16), n vertex numbers in order around it; a portal then its
;   opening: x0, x1, y0, y1, z0, z1.  palette: count, then index, red, green,
;   blue each. textures (at the offset in word 22, the file's end): count
;   (1..8), then for each of 32 rows (the top first) each texture's 32
;   texels in turn; a texel is 8 world units, so a texture repeats every 256:
;   on a wall u runs along it and v down from y = 256 k, on a floor or a
;   ceiling u along x and v along z. Coordinates: x and z 0..4095, y 0..1023.
;   The world before its textures is at most E3D_WORLD_MAX bytes.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine.
; ===========================================================================
LIB_E3D_VERSION EQU 1

; Options for e3d_init (A).
E3D_OPT_CLEAR    EQU 1    ; clear each band to colour 0 first (a gap shows black)
E3D_OPT_NOSHOWN  EQU 2    ; do not use the X2's frame-shown source
E3D_OPT_NOSET    EQU 4    ; do not use MAIL SEND SET
E3D_OPT_FLAT     EQU 8    ; flat colours even where the units could draw textures
E3D_OPT_NOMATH   EQU 16   ; the units' software arithmetic even where they have the math port
E3D_OPT_FLY      EQU 32   ; a level without gravity: the eye stays at the height the game gives it
E3D_OPT_NOSPANS  EQU 64   ; a level's units draw their bands' pixels even where the X2 has its span engine
E3D_OPT_NOSHARE  EQU 128  ; each of a level's units works out the whole frame's geometry its band needs, even where the
                          ; controller has STORE GATHER

; Reasons e3d_init gives (A when CF = 1).
E3D_ERR_MACHINE  EQU 1    ; not the full workstation
E3D_ERR_WORLD    EQU 2    ; not a W3D v1 world or a v2 level's main part, or too big for the units
E3D_ERR_REFUSED  EQU 3    ; the expansion refused a request (E3D_FAILOP, E3D_FAILCODE)
E3D_ERR_BUSY     EQU 4    ; a side process holds a compute unit (E3D_FAILCODE: the unit); nothing was taken

E3D_MARGIN       EQU 32       ; how close the eye comes to a wall (hc world checks rooms and doors by it)
E3D_WORLD_MAX    EQU 0x2C00   ; the largest world, its textures apart
E3D_FILE_MAX     EQU 0x2C00+1+8*1024  ; the largest world file, with 8 textures

; The engine's RAM and the variables a game reads (at E3D_RAM, the program's).
E3D_RAM_END      EQU E3D_RAM+0x800   ; E3D_RAM: the program's (see RAM above)
    ASSERT (E3D_RAM & 0xFF) == 0
    ASSERT E3D_THINGS == 0 || E3D_THINGS == 1
E3D_CAMX         EQU E3D_RAM+0x110   ; s16 the eye
E3D_CAMY         EQU E3D_RAM+0x112   ; s16 its height: its cell's floor + the world's eye
E3D_CAMZ         EQU E3D_RAM+0x114   ; s16
E3D_YAW          EQU E3D_RAM+0x116   ; 256 a turn; 0 looks along +z, 64 along +x
E3D_PITCH        EQU E3D_RAM+0x117   ; signed, up positive
E3D_CELL         EQU E3D_RAM+0x118   ; the cell the eye is in
E3D_STATE        EQU E3D_RAM+0x119   ; 0 not started, 1 running, 0xFF given back, 0xEE failed
E3D_FAILOP       EQU E3D_RAM+0x11A   ; the request refused (an opcode; 0xBD a unit halted)
E3D_FAILCODE     EQU E3D_RAM+0x11B   ; and its result
E3D_FRAMES       EQU E3D_RAM+0x11C   ; u16 frames shown
E3D_UNITS        EQU E3D_RAM+0x11E
E3D_UCLOCK       EQU E3D_RAM+0x11F
E3D_OPTS         EQU E3D_RAM+0x120
E3D_HW           EQU E3D_RAM+0x121   ; bit 0 MAIL SEND SET, bit 1 frame-shown, bit 2 the units' math port, bit 3 the X2's
                              ; span engine draws a level's bands (identity bit 21, E3D_OPT_NOSPANS off), bit 4 a
                              ; level's units share the frame's geometry (bit 22, E3D_OPT_NOSHARE off), bit 5 even
                              ; bands (with bits 3 and 4), bit 6 the units' cycle counters measure them (bit 23):
                              ; what the machine has and the options allow
E3D_WORLDP       EQU E3D_RAM+0x122   ; u16 the world
E3D_WORLDLEN     EQU E3D_RAM+0x124   ; u16 its length
E3D_TEXON        EQU E3D_RAM+0x126   ; 1 when faces are textured: the world has textures, the units run at
                              ; 28 MHz or more (C = 3, 4 or 5) and E3D_OPT_FLAT is off
E3D_STOREAT      EQU E3D_RAM+0x128   ; u32 where e3d_store writes next: a byte of the level store (0..0x3FFFFF;
                              ; page = it >> 14), the game's to set
E3D_KIND         EQU E3D_RAM+0x12C   ; what is loaded: 1 a W3D v1 world, 2 a W3D v2 level
E3D_MSENS        EQU E3D_RAM+0x12D   ; the mouse's sensitivity, the game's to set: a count turns or pitches by MSENS
                              ; sixteenths of a step (0 the mouse does not look, at most 16); e3d_init sets 4
E3D_MBUTTONS     EQU E3D_RAM+0x12E   ; the mouse's buttons at the last frame (bit 0 left, 1 right, 2 middle); 0 without one
E3D_MWHEEL       EQU E3D_RAM+0x12F   ; s8 the wheel's notches added up (away from the user positive), the game's to clear
E3D_VIEWX        EQU E3D_RAM+0x130   ; s16 x, y, z: the eye the last frame was drawn from: the camera, except on a level when
E3D_VIEWY        EQU E3D_RAM+0x132   ; it lay on (or within 1/64 past) one of its cell's planes: then 1 unit into the cell
E3D_VIEWZ        EQU E3D_RAM+0x134   ; from each such plane, along the plane's largest axis (a unit sees through a portal only
                              ; from behind its plane)
E3D_THINGP       EQU E3D_RAM+0x136   ; u16 (E3D_THINGS 1) the game's things: 9 bytes each, x, y, z (s16, the centre, engine
                              ; axes), picture (the level's; 0xFF none), light (128 as drawn), flags (E3D_TF_*); each
                              ; frame takes them as they are when it starts
E3D_THINGN       EQU E3D_RAM+0x138   ; how many (the units draw the first 24 the level has pictures for)
E3D_WEAPON       EQU E3D_RAM+0x139   ; 7 bytes (E3D_THINGS 1): the weapon in view, its picture drawn over everything: picture,
                              ; x, y (u16, its bottom centre, pixels), scale (16ths of a pixel a texel, 1-64; 0 none),
                              ; light (128 as drawn)
E3D_HUD          EQU E3D_RAM+0x1A8   ; u16 (E3D_THINGS 1) the game's routine for what it draws over each frame (0 none): the
                              ; frame calls it once its picture is on the X2, before the Present; it sends the card
                              ; drawing commands with e3d_x2_submit (HL a command frame, D its length; A = 0 accepted)
                              ; and may clobber every register but SP
; A thing's flags: bits 0-3 a ramp (0 none): the picture's texels of ramp 1 (a level's first colour, worldspawn
; "colours") are drawn in that ramp instead, a player's colour; E3D_TF_SHIMMER: only every fourth column of it is
; drawn, those whose x & 3 is bits 5-6 (the game moves them on for a shimmer).
E3D_TF_RAMP      EQU 0x0F
E3D_TF_PHASE     EQU 0x60
E3D_TF_SHIMMER   EQU 0x80
E3D_EYE2         EQU 24      ; a level's eye above its start point (the player's centre, as Quake's)
; Shared geometry (doc spec-sharing): the store page the main gathers the units' frame caches into (a level keeps
; below it; where each cache lies in it: E4J_SHGC, E4J_SHFC, E4J_SHPC in e3d.job2.asm).
E3D_SHARE_PAGE   EQU 255

; E3D_CODE: the engine's code, once in a program.
; The things build has no W3D v1 worlds: it leaves their side job out (4 KB) and keeps the sine table on its own.
E3D_CODE MACRO
    INCLUDE "e3d.core.asm"
    INCLUDE "e3d.level.asm"
    INCLUDE "e3d.x2.asm"
    IF E3D_THINGS == 0
    INCLUDE "e3d.job.asm"
E3D_SINE EQU e3d_job_image + e3j_sine   ; the sine table, in the job's image
    ELSE
e3d_sine_table:
    INCLUDE "e3d.sine.inc"
E3D_SINE EQU e3d_sine_table
    ENDIF
    INCLUDE "e3d.job2.asm"
    INCLUDE "e3d.start.asm"
    INCLUDE "e3d.units.asm"
    ENDM
