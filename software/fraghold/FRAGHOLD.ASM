; ===========================================================================
; FRAGHOLD.ASM -- FRAGHOLD.COM: an arena deathmatch on the 3D engine
;
; What it is:  a first-person deathmatch for the full workstation: you and
;              three bots in one of five arenas, the frag limit wins. WASD
;              walk, the mouse looks, Space jumps, C (or PC Ctrl) crouches,
;              the left button fires, the right button (or the wheel, or
;              1-6) changes the weapon; arrows turn without a mouse; EDIT
;              leaves. Six weapons (pistol, shotgun, nailgun, grenade
;              launcher, rocket launcher, lightning gun), health, armor, a
;              shield and invisibility to pick up; a rocket at your feet
;              throws you high (rocket jump).
; Builds:      hc asm FRAGHOLD.ASM -o FRAGHOLD.COM --target hc2000-v2 (the
;              engine is the e3d library, its things build).
; Runs on:     the full workstation: FRAGHOLD [1-5] in C:/prog/games, the
;              arena's level beside it (GREYKEEP, DOCKSIDE, GORGE, TOWERS,
;              CROSSWAY .W3D).
; How:         the world steps at a fixed 25 ticks a second, timed by the
;              X3 card's master clock, in integers only: every player's
;              input is one record a tick (FHVIEW.ASM), so the same inputs
;              make the same match on any machine. Drawing is outside the
;              ticks: each frame shows the world as the last tick left it.
;              The state lives where the units' job image was: e3d_init
;              has sent it, nothing reads it again.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================
    INCLUDE "targets.inc"
E3D_RAM    EQU 0x7600         ; the engine's 2 KB, below 0x8000 (safe with pager window open & on CP/M 3.9)
E3D_THINGS EQU 1              ; the units draw things
    INCLUDE "e3d/e3d.inc"

FCB        EQU 0x005C
TAIL       EQU 0x0080
STACK      EQU E3D_RAM_END+512 ; 0x7E00..0x7FFF (512 bytes, below 0x8000)

; --- The match's numbers ---
NPL        EQU 8              ; players (you and up to seven bots)
NPR        EQU 16             ; projectiles in flight
NEF        EQU 8              ; effects (explosions, sparks)
NPK        EQU 32             ; pickups
NTH        EQU 24             ; things the units draw
TICKMT     EQU 709379         ; the X3's master ticks a game tick (17,734,475 / 25)

; --- A player (IY points at it in the game's code) ---
PL_ST      EQU 0              ; 0 none, 1 alive, 2 dead
PL_X       EQU 1              ; s16 the eye (engine axes: y up)
PL_Y       EQU 3
PL_Z       EQU 5
PL_FX      EQU 7              ; its fractions (1/256)
PL_FY      EQU 8
PL_FZ      EQU 9
PL_VX      EQU 10             ; s16 its speed (1/256 units a tick)
PL_VY      EQU 12
PL_VZ      EQU 14
PL_YAW     EQU 16             ; u16: the high byte is the engine's yaw (256 a turn)
PL_PIT     EQU 18             ; s8 the pitch in quarter steps (-124..124)
PL_CELL    EQU 19             ; the eye's cell
PL_GND     EQU 20             ; 1 standing on something
PL_HP      EQU 21             ; s16 health
PL_AR      EQU 23             ; armor (0-150)
PL_WPN     EQU 24             ; the weapon in hand, 0-5
PL_HAVE    EQU 25             ; the weapons held, a bit each
PL_AMMO    EQU 26             ; 5 bytes: shells, nails, grenades, rockets, cells
PL_COOL    EQU 31             ; ticks until it fires again
PL_SHLD    EQU 32             ; u16 ticks of shield left
PL_INV     EQU 34             ; u16 ticks of invisibility left
PL_FRAG    EQU 36             ; s16 frags
PL_LAST    EQU 38             ; who hurt it last (0xFF nobody)
PL_LASTT   EQU 39             ; ticks that still counts
PL_RESP    EQU 40             ; ticks until it comes back
PL_ANIM    EQU 41             ; the running frames' count
PL_FIRE    EQU 42             ; ticks the firing picture shows
PL_IN      EQU 43             ; 8 bytes: this tick's input (below)
PL_PREV    EQU 51             ; last tick's buttons
PL_DRAIN   EQU 52             ; ticks to the next point of health over 100 drained
PL_CROUCH  EQU 53             ; 1 crouched
PL_BOT     EQU 54             ; 1 a bot
PL_COLOUR  EQU 55             ; its colour: a ramp for the picture's ramp 1 (0 as drawn)
PL_HURT    EQU 56             ; ticks of the pain flash
PL_NUM     EQU 57             ; its number, 0-3
PL_BTGT    EQU 58             ; a bot: its enemy (0xFF none)
PL_BSEE    EQU 59             ; ticks to its next look round
PL_BSTR    EQU 60             ; its strafe: s8, the sign the side, the size the ticks left
PL_BSTK    EQU 61             ; ticks it has not moved while it meant to
PL_BGX     EQU 62             ; s16 where it goes: x, y, z
PL_BGY     EQU 64
PL_BGZ     EQU 66
PL_BOX     EQU 68             ; s16 where it was: x, z
PL_BOZ     EQU 70
PL_BREACT  EQU 72             ; ticks before it fires at a new enemy
PL_BGOAL   EQU 73             ; the pickup it goes for (0xFF a spawn point)
PL_BAIM    EQU 74             ; s8 its aim's error (yaw steps)
PL_BRJ     EQU 75             ; its rocket jump: 0 none, 1 going to the takeoff, 2 jumped
PL_BEX     EQU 76             ; s16 where its lightning ends: x, y, z
PL_BEY     EQU 78
PL_BEZ     EQU 80
PL_PATHN   EQU 82             ; a bot's path: how many points, the next one, its goal (u16 point)
PL_PATHK   EQU 83
PL_PGOAL   EQU 84
PL_RJX     EQU 86             ; s16 a rocket jump's takeoff: x, z (0x8000: not yet seen)
PL_RJZ     EQU 88
PL_PATH    EQU 90             ; 24 x u16: the points (bits 0-12) and the link into each (bits 13-15)
PL_SIZE    EQU 138
NPATH      EQU 24

; The input record (8 bytes, one a player a tick): buttons, the weapon asked
; for (1-6, 0 none), the turn and the look (s8, quarter steps), the tick
; (u16), 0, 0.
IN_B       EQU 0
IN_W       EQU 1
IN_TURN    EQU 2
IN_LOOK    EQU 3
IN_TICK    EQU 4
B_FWD      EQU 0
B_BACK     EQU 1
B_LEFT     EQU 2
B_RIGHT    EQU 3
B_JUMP     EQU 4
B_CROUCH   EQU 5
B_FIRE     EQU 6
B_NEXT     EQU 7

; --- A projectile (IX) ---
PR_KIND    EQU 0              ; 0 none, 1 a nail, 2 a grenade, 3 a rocket
PR_OWN     EQU 1              ; who fired it
PR_X       EQU 2              ; s16 x, y, z
PR_Y       EQU 4
PR_Z       EQU 6
PR_FX      EQU 8              ; fractions
PR_FY      EQU 9
PR_FZ      EQU 10
PR_VX      EQU 11             ; s16 speed (1/256 units a tick)
PR_VY      EQU 13
PR_VZ      EQU 15
PR_T       EQU 17             ; ticks left
PR_CELL    EQU 18             ; the cell it was last found in
PR_SIZE    EQU 20

; --- An effect (IX): an explosion's frames, a spark ---
EF_T       EQU 0              ; ticks left (0 none)
EF_PIC     EQU 1              ; its picture
EF_X       EQU 2              ; s16 x, y, z
EF_Y       EQU 4
EF_Z       EQU 6
EF_KIND    EQU 8              ; 1 an explosion (its frames), 2 a spark
EF_SIZE    EQU 9

; --- A pickup (IX) ---
PK_X       EQU 0              ; s16 its centre
PK_Y       EQU 2
PK_Z       EQU 4
PK_ITEM    EQU 6              ; 1-15 (the level's numbers)
PK_T       EQU 7              ; u16 ticks until it is back (0 there)
PK_SIZE    EQU 9

; --- The pictures (the arenas' worldspawn "pictures", in this order) ---
PIC_PLAYER EQU 0              ; 3 frames (stand, run, run) x 8 views (0 the front, 2 its right side)
PIC_DEAD   EQU 24
PIC_NAIL   EQU 25
PIC_ROCKET EQU 26
PIC_GREN   EQU 27
PIC_BOOM   EQU 28             ; 3 frames
PIC_SPARK  EQU 31
PIC_HEALTH EQU 32             ; the pickups of items 6-15: item + 26
PIC_WSHOT  EQU 42             ; the weapons of items 1-5: item + 41
PIC_VIEW   EQU 47             ; each weapon in view, then firing: 47 + 2 w (+1)

; --- The state: below the engine's RAM (0x6300..0x74FF) so everything
; resident stays below 0x8000 while paged RAM holds the arena main part
; (FH_WORLD_PAGE) and bots' graph (FH_NAV_PAGE), fitting both CP/M 2.9 and 3.9 ---
STATE      EQU E3D_RAM-0x1300
SND_TABLE  EQU E3D_RAM-256    ; 256-byte sound table (0x7500..0x75FF, below E3D_RAM)
PLAYERS    EQU STATE
PROJ       EQU PLAYERS+NPL*PL_SIZE
EFFECTS    EQU PROJ+NPR*PR_SIZE
PICKS      EQU EFFECTS+NEF*EF_SIZE
THINGTAB   EQU PICKS+NPK*PK_SIZE
GV         EQU THINGTAB+NTH*9
G_TICK     EQU GV+0           ; u16 the match's tick
G_RAND     EQU GV+2           ; u16 the random numbers' state
G_NPK      EQU GV+4           ; pickups
G_NSP      EQU GV+5           ; spawn points
G_SPAWNP   EQU GV+6           ; u16 the level's spawn points
G_NVOL     EQU GV+8           ; volumes
G_VOLP     EQU GV+9           ; u16
G_NJMP     EQU GV+11          ; rocket jumps
G_JMPP     EQU GV+12          ; u16
G_OVER     EQU GV+14          ; ticks the match has been over (0 still on)
G_MSG      EQU GV+15          ; u16 the message shown
G_MSGT     EQU GV+17          ; ticks it still shows
G_MX       EQU GV+18          ; s16 the mouse's motion not yet taken: x, y
G_MY       EQU GV+20
G_KEYS     EQU GV+22          ; the frame's buttons (an input's first byte)
G_WANT     EQU GV+23          ; the frame's weapon key (1-6, 0 none)
G_MB       EQU GV+24          ; the mouse's buttons
G_MBP      EQU GV+25          ; and last frame's
G_CLK      EQU GV+26          ; u32 the X3's master tick when last read
G_ACC      EQU GV+30          ; u32 master ticks not yet stepped
G_NOW      EQU GV+34          ; u32 the one just read
G_X3       EQU GV+38          ; 1 when the X3 keeps the time
G_FRAME    EQU GV+39          ; frames drawn
G_TURNK    EQU GV+40          ; s8 the arrows' turn, look
G_LOOKK    EQU GV+41
G_WHEEL    EQU GV+42          ; the wheel's count when last taken
G_NTH      EQU GV+43          ; things this frame
G_T        EQU GV+44          ; 32 bytes of scratch for the routines below
G_A        EQU GV+76          ; s16 an aim: x, y, z (Q14)
G_AY       EQU GV+78
G_AZ       EQU GV+80
G_SX       EQU GV+82          ; s16 a point: x, y, z
G_SY       EQU GV+84
G_SZ       EQU GV+86
G_EX       EQU GV+88          ; s16 another: x, y, z
G_EY       EQU GV+90
G_EZ       EQU GV+92
G_HIT      EQU GV+94          ; the player a trace hit (0xFF none)
G_HITT     EQU GV+95          ; s16 how far along
G_CELL     EQU GV+97          ; a cell being walked through
G_DMG      EQU GV+98          ; damage being dealt
G_KNOCK    EQU GV+99          ; s16 its knockback (1/256 units a tick)
G_WHO      EQU GV+101         ; the player dealing it
G_LOSN     EQU GV+102         ; u16 a line's samples left
G_LOSTOT   EQU GV+104         ; u16 its samples in all
G_MXF      EQU GV+106         ; mouse turn remainder in sixteenths (0..15)
G_MYF      EQU GV+107         ; mouse look remainder in sixteenths (0..15)
G_VLOS     EQU GV+108         ; a shot's line of sight: the player it was drawn to
                              ; (0xFF none yet), then 0xFF hidden or 0 seen
G_TRIED    EQU GV+110         ; 8 bytes: each bot's look round, whom it found hidden
                              ; (a bit a player; 0 no round going on)
G_LOSLEFT  EQU GV+118         ; lines of sight the look rounds may still draw this tick
G_TRY      EQU GV+119         ; the round being looked at: G_TRIED's byte
G_RLO      EQU GV+120         ; a rise's search
G_RHI      EQU GV+121
G_HUDY     EQU GV+122         ; HUD scratch
G_GLYPH    EQU GV+124         ; 20 bytes: a DrawGlyph frame
G_NUM      EQU GV+144         ; 8 bytes: a number as text
G_KEPT     EQU G_NUM          ; 7 bytes: fh_los's kept point (x, y, z) and whether
                              ; one is kept (the HUD writes its numbers as it draws,
                              ; never during a tick)
G_SEEN     EQU GV+152         ; a bot's enemy candidate
G_SEEND    EQU GV+153         ; s16 its distance
G_TALLY    EQU GV+155         ; 16 bytes: the scoreboard's order
G_BLD      EQU G_TALLY        ; 8 x u16: a bot's look round, each player's key (the
                              ; scoreboard's order is worked out as the HUD draws it,
                              ; never during a tick)
G_LOSX     EQU GV+176         ; 9 bytes an axis of a line: where, the whole step, the rest, its sign, the error
G_LOSY     EQU GV+185
G_LOSZ     EQU GV+194
G_M        EQU GV+204         ; 8 bytes of the arithmetic's scratch
G_MSGBUF   EQU GV+212         ; 24 bytes: the message's text
G_NAVN     EQU GV+236         ; u16 the bots' graph: its points, where they start, where its links start
G_NAVP     EQU GV+238
G_NAVL     EQU GV+240
G_QHEAD    EQU GV+242         ; u16 a search's queue: the next out, the next in
G_QTAIL    EQU GV+244
G_NAVG     EQU GV+246         ; u16 the point a search looks for
G_NAVB     EQU GV+248         ; the bot searching may take rocket jumps
G_START    EQU GV+250         ; u16 the tick the match began on
G_NEXT     EQU GV+252         ; 1: the main loop loads the next arena
G_PLANNED  EQU GV+253         ; 1 once a bot has searched for a path this tick (one a tick)
G_FSE      EQU GV+254         ; u16 fh_solid's brush entry
NAVMAX     EQU 512            ; the most points a search keeps
NAVPAR     EQU GV+256         ; NAVMAX x u16: each point's way in (0xFFFF none)
NAVQ       EQU NAVPAR+2*NAVMAX ; NAVMAX x u16: the search's queue
G_END      EQU NAVQ+2*NAVMAX
    ; (checked at the end: the state fits where the job image was)

    ORG 0x0100
    JP fh_start
; Configuration (a test may patch these): the map (0 from the command tail),
; the bots (0-7), the frag limit, the match's seed, and the ticks each frame
; steps (0 by the X3's clock).
CFG_MAP:    DB 0
CFG_BOTS:   DB 3
CFG_FRAGS:  DB 15
CFG_SEED:   DW 0x2961
CFG_TICKS:  DB 0
CFG_TIME:   DB 10                 ; the time limit, minutes (0 none)
CFG_ROTATE: DB 1                  ; 1: the next arena after each match
CFG_MOUSE:  DB 8                  ; mouse speed: sixteenths of a quarter step a count (1-16; 8 = 2048/turn)
CFG_DIFF:   DB 1                  ; bot difficulty: 0 EASY, 1 NORMAL, 2 HARD, 3 NIGHTMARE
CFG_INVERT: DB 0                  ; invert mouse look: 0 normal, 1 inverted
CFG_VOL:    DB 4                  ; sound volume: 0 off, 1-4 (25%-100%)
CFG_NET:    DB 0                  ; 0 single player, 1 multiplayer over game link
CFG_ME:     DB 0                  ; local player slot (0..3; 0 in single player)
CFG_HUMANS: DB 1                  ; human players in match (1..4; 1 in single player)

GL_CTRL     EQU 0x559D            ; game link control/status port
GL_DATA     EQU 0x579D            ; game link data port

fh_start:
    JP fh_checks          ; the TPA, STACK, the machine, the units (FHMENU.ASM); then on here
fh_started:
    CALL fh_cfg_load      ; load saved choices from FRAGHOLD.CFG if present
    CALL fh_options       ; command tail overrides saved config
    LD A,(CFG_MAP)
    OR A
    JR NZ,fh_have_map
    LD A,(fh_tail_arena)
    OR A
    JR NZ,fh_have_map
    CALL fh_menu          ; no arena named: graphical X2 start menu
    JP C,0                ; Quit
fh_have_map:
    LD (fh_map),A
    PUSH AF
    CALL snd_load         ; the sounds into the X3's pages, first (the window is free)
    POP AF
    LD HL,FH_WORLD_PAGE
    LD (e3d_world_pg),HL
    LD HL,JOB_PAGE
    LD (e3d_job2_pg),HL
    CALL fh_open_level
    JP C,fh_no_level
    LD DE,FCB
    LD HL,world_area      ; 4 KiB bounce buffer in base TPA (below 0xA400) for store image
    LD BC,0x1000
    CALL e3d_level        ; HL = 0x8000 (in FH_WORLD_PAGE), DE = its length
    JP C,fh_failed
    LD B,16
    LD C,5                ; 140 MHz
    XOR A
    CALL e3d_init
    JP C,fh_failed
    CALL fh_load_nav      ; the bots' graph into FH_NAV_PAGE, from the level's file
    CALL e3d_page_world   ; keep FH_WORLD_PAGE open at 0x8000..0xBFFF during the match
    CALL fh_setup
    LD HL,fh_hud
    LD (E3D_HUD),HL
    LD HL,THINGTAB
    LD (E3D_THINGP),HL
    CALL fh_clock_start
    ; In multiplayer, enable game-link input-only mode (0x0C, 1) and row interrupt (0x06)
    LD A,(CFG_NET)
    OR A
    JR Z,fh_loop
    LD BC,GL_CTRL
    LD A,12               ; CmdMode
    OUT (C),A
    LD BC,GL_DATA
    LD A,1                ; input-only lockstep (each player renders own camera)
    OUT (C),A
    LD BC,GL_CTRL
    LD A,6                ; CmdIntOn
    OUT (C),A
    ; Each frame: the world as the last tick left it goes to the units; while
    ; they draw it, the keys and the mouse are read and the ticks due run;
    ; then the frame is shown with the HUD over it.
fh_loop:
    CALL fh_view
    CALL e3d_frame_begin
    JR C,fh_failed
    CALL fh_read_input    ; the keys and the mouse, once a frame
    LD A,0
    RLA
    LD (fh_leaving),A     ; EDIT: once this frame is shown
    LD A,(CFG_NET)
    OR A
    JR NZ,fh_net_step
    CALL fh_clock         ; A = the ticks due
    OR A
    JR Z,fh_show
    LD B,A
fh_ticks:
    PUSH BC
    CALL fh_human_input
    CALL fh_tick
    POP BC
    DJNZ fh_ticks
    JR fh_show
fh_net_step:
    CALL fh_net_tick
fh_show:
    CALL e3d_frame_end
    JR C,fh_failed
    LD HL,G_FRAME
    INC (HL)
    LD A,(fh_leaving)
    OR A
    JR NZ,fh_quit
    LD A,(G_NEXT)
    OR A
    JR Z,fh_loop
    CALL fh_next_arena
    JP C,fh_failed
    JP fh_loop

fh_quit:
    CALL fh_net_leave
    CALL e3d_leave
    LD DE,fh_said_bye
    JP fh_say
fh_failed:
    CALL fh_net_leave
    CALL e3d_leave
    LD DE,fh_said_failed
    JP fh_say

; fh_net_leave: leave the game-link session if CFG_NET is active.
fh_net_leave:
    LD A,(CFG_NET)
    OR A
    RET Z
    LD BC,GL_CTRL
    LD A,13               ; CmdSetMeta (clear advertisement)
    OUT (C),A
    LD BC,GL_DATA
    XOR A
    OUT (C),A
    LD BC,GL_CTRL
    LD A,7                ; CmdIntOff
    OUT (C),A
    LD A,2                ; CmdLeave
    OUT (C),A
    RET

; fh_net_tick: exchange one 8-byte lockstep input record over the game link
; and advance the world by one deterministic tick for all players.
fh_net_tick:
    CALL fh_human_input   ; populates PLAYERS[CFG_ME].PL_IN (8 bytes)
    LD A,(CFG_ME)
    CALL pl_at            ; IX = local player
    LD BC,GL_CTRL
    LD A,4                ; CmdPutInput
    OUT (C),A
    LD BC,GL_DATA
    LD A,8
    OUT (C),A             ; length = 8 bytes
    PUSH IX
    POP HL
    LD DE,PL_IN
    ADD HL,DE
    LD D,8
fnt_put:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,fnt_put
fnt_wait:
    LD BC,GL_CTRL
    IN A,(C)
    BIT 0,A               ; FRAME_READY?
    JR NZ,fnt_ready
    BIT 1,A               ; still JOINED?
    JR Z,fnt_disc
    HALT                  ; sleep until LinkReady (0xE0) or 50 Hz frame
    JR fnt_wait
fnt_disc:
    LD A,1
    LD (fh_leaving),A
    RET
fnt_ready:
    LD BC,GL_CTRL
    LD A,5                ; CmdGetFrame (40 bytes)
    OUT (C),A
    LD BC,GL_DATA
    LD D,8
fnt_hdr:
    IN A,(C)              ; frame(4), count(1), mask(1), auth(1), 0
    DEC D
    JR NZ,fnt_hdr
    XOR A                 ; slot 0..3
fnt_slot:
    PUSH AF
    LD B,A
    LD A,(CFG_HUMANS)
    CP B
    LD HL,G_T             ; discard buffer for unused slots
    JR Z,fnt_rd
    JR C,fnt_rd
    LD A,B
    CALL pl_at            ; IX = PLAYERS[B]
    PUSH IX
    POP HL
    LD DE,PL_IN
    ADD HL,DE
fnt_rd:
    LD BC,GL_DATA
    LD D,8
fnt_copy:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,fnt_copy
    POP AF
    INC A
    CP 4
    JR C,fnt_slot
    JP fh_tick
fh_no_level:
    LD DE,fh_said_nolevel
    JR fh_say
fh_not_here:
    LD DE,fh_said_machine
fh_say:
    LD C,9
    CALL 5
    JP 0

fh_tail_arena: DB 0

fh_map:     DB 1
fh_leaving: DB 0
G_NAVBASE:  DW 0                  ; the bots' graph as loaded (0 none); kept across matches

; fh_open_level: the FCB opened on arena fh_map's file. CF = 1 when it is not
; there.
fh_open_level:
    LD A,(fh_map)
    DEC A
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; 8 x it
    LD DE,fh_names
    ADD HL,DE
    LD DE,FCB+1
    LD BC,8
    LDIR
    LD HL,fh_w3d
    LD BC,3
    LDIR
    XOR A
    LD (FCB),A            ; the current drive
    LD HL,FCB+12
    LD B,24
fol_0:
    LD (HL),A
    INC HL
    DJNZ fol_0
    LD C,15               ; open
    LD DE,FCB
    CALL 5
    CP 0xFF
    SCF
    RET Z
    OR A
    RET

; fh_keep_job: copy the units' job image into paged page JOB_PAGE (900)
; at startup, freeing its room below 0x8000 for STATE, SND_TABLE, E3D_RAM
; and STACK (e3d_init sends the units the copy: e3d_job2_pg).
JOB_PAGE      EQU 900
FH_WORLD_PAGE EQU 901
FH_NAV_PAGE   EQU 902
; Entered by JP from fh_checks, on whatever stack the shell gave (on CP/M 3.9
; that stack may lie in 0x8000-0xBFFF, which the window hides): so no stack
; at all here and the interrupts off while the window is open. The image's
; tail above 0x8000 is bounced through its own start (already kept). Then on
; STACK, on to fh_kept.
fh_keep_job:
    DI
    LD BC,0x7EFD
    LD A,JOB_PAGE & 255
    OUT (C),A
    LD B,0x7D
    LD A,JOB_PAGE >> 8
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A             ; the window: JOB_PAGE
    LD HL,e3d_job2_image
    LD DE,0x8000
    LD BC,0x8000-e3d_job2_image
    LDIR                  ; the part below 0x8000
    XOR A
    LD BC,0x7CFD
    OUT (C),A             ; closed: the base RAM's 0x8000 up
    LD HL,0x8000
    LD DE,e3d_job2_image
    LD BC,e3d_job2_end-0x8000
    LDIR                  ; the tail, down over the part already kept
    LD BC,0x7CFD
    LD A,1
    OUT (C),A
    LD HL,e3d_job2_image
    LD DE,0x8000+(0x8000-e3d_job2_image)
    LD BC,e3d_job2_end-0x8000
    LDIR                  ; and up after it in JOB_PAGE
    XOR A
    LD BC,0x7CFD
    OUT (C),A
    LD SP,STACK
    EI
    JP fh_kept
    ASSERT e3d_job2_end-e3d_job2_image <= 0x4000
    ASSERT e3d_job2_end > 0x8000                       ; (the two parts above)
    ASSERT e3d_job2_end-0x8000 <= 0x8000-e3d_job2_image

; fh_next_arena: the next arena of the five loaded into the running engine
; (pager window closed for BDOS, level loaded into FH_WORLD_PAGE, e3d_world,
; nav loaded into FH_NAV_PAGE), and a new match. CF = 1 when refused.
fh_next_arena:
    XOR A
    LD (G_NEXT),A
    CALL e3d_page_close
    LD A,(fh_map)
    INC A
    CP 6
    JR C,fna_map
    LD A,1
fna_map:
    LD (fh_map),A
    CALL fh_open_level
    JR C,fna_same
    LD DE,FCB
    LD HL,world_area
    LD BC,0x1000
    CALL e3d_level
    RET C
    CALL e3d_world
    RET C
    CALL fh_load_nav
fna_same:
    CALL e3d_page_world
    LD HL,(G_RAND)
    PUSH HL
    LD HL,(G_TICK)
    PUSH HL
    CALL fh_setup
    POP HL
    LD (G_TICK),HL
    LD (G_START),HL
    POP HL
    LD (G_RAND),HL
    CALL fh_clock_start
    OR A
    RET

; fh_load_nav: the bots' graph (the level file's last part, after its store
; image: the game part's last word says how long) read into paged page
; FH_NAV_PAGE at 0x8000 with the file's random reads (keeping the pager window
; closed around every BDOS call); G_NAVBASE = 0x8000, or 0 when none.
fh_load_nav:
    LD HL,0
    LD (G_NAVBASE),HL
    XOR A
    LD (fh_paged_nav),A
    CALL e3d_page_world
    CALL fh_game_end      ; HL = the game part's last word (its graph's length), CF = 1 none
    JR NC,fln_has
    JP e3d_page_close
fln_has:
    LD A,H
    OR L
    JR NZ,fln_nz
    JP e3d_page_close
fln_nz:
    LD (fln_left),HL
    ; must fit in one 16 KiB page (<= 0x4000)
    LD DE,0x4001
    OR A
    SBC HL,DE
    JR C,fln_room
    JP e3d_page_close
fln_room:
    ; its first record: pages x 128 + main part / 128; the byte in it: main part & 127
    LD IX,(E3D_WORLDP)
    LD L,(IX+6)
    LD H,(IX+7)           ; the store image's pages
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL             ; x 128
    LD A,(IX+4)
    LD (fln_byte),A
    LD E,(IX+4)
    LD D,(IX+5)
    SLA E
    RL D                  ; D = main part >> 7
    LD E,D
    LD D,0
    ADD HL,DE
    LD (fln_rec),HL
    LD A,(fln_byte)
    AND 127
    LD (fln_byte),A
    CALL e3d_page_close   ; close pager window before BDOS
    LD HL,0x8000
    LD (fln_to),HL
    ; the file again, from its start
    XOR A
    LD (FCB+12),A
    LD (FCB+13),A
    LD (FCB+14),A
    LD (FCB+15),A
    LD (FCB+32),A
    LD C,15
    LD DE,FCB
    CALL 5
    CP 0xFF
    JR Z,fln_none
    LD C,26
    LD DE,0x0080
    CALL 5                ; the DMA address
fln_record:
    LD HL,(fln_rec)
    LD (FCB+33),HL
    XOR A
    LD (FCB+35),A
    LD C,33               ; read random
    LD DE,FCB
    CALL 5
    OR A
    JR NZ,fln_none
    ; its bytes from fln_byte on, as many as are left
    LD A,(fln_byte)
    LD E,A
    LD D,0
    LD HL,0x0080
    ADD HL,DE
    LD A,128
    SUB E
    LD C,A
    LD B,0                ; this record's bytes
    PUSH HL
    LD HL,(fln_left)
    OR A
    SBC HL,BC
    JR NC,fln_count
    LD BC,(fln_left)      ; the last of them
    LD HL,0
fln_count:
    LD (fln_left),HL
    POP HL
    PUSH HL
    PUSH BC
    LD HL,FH_NAV_PAGE
    CALL e3d_page_open
    POP BC
    POP HL
    LD DE,(fln_to)
    LDIR
    LD (fln_to),DE
    CALL e3d_page_close
    XOR A
    LD (fln_byte),A
    LD HL,(fln_rec)
    INC HL
    LD (fln_rec),HL
    LD HL,(fln_left)
    LD A,H
    OR L
    JR NZ,fln_record
    ; all read into FH_NAV_PAGE at 0x8000
    LD HL,0x8000
    LD (G_NAVBASE),HL
    LD A,1
    LD (fh_paged_nav),A
    RET
fln_none:
    LD HL,0
    LD (G_NAVBASE),HL
    RET
fln_left:   DW 0
fln_to:     DW 0
fln_rec:    DW 0
fln_byte:   DB 0

; fh_game_end: HL = the game part's last word (the bots' graph's length),
; CF = 1 when the level has no game part.
fh_game_end:
    LD IX,(E3D_WORLDP)
    LD L,(IX+36)
    LD H,(IX+37)
    LD A,H
    OR L
    SCF
    RET Z
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD C,7                ; spawn points
    CALL fge_list
    LD C,7                ; pickups
    CALL fge_list
    LD C,15               ; volumes
    CALL fge_list
    LD C,12               ; rocket jumps
    CALL fge_list
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    OR A
    RET
; fge_list: HL past a list at HL: its count, then that many of C bytes.
fge_list:
    LD B,(HL)
    INC HL
    LD A,B
    OR A
    RET Z
    LD E,C
    LD D,0
fgl_one:
    ADD HL,DE
    DJNZ fgl_one
    RET
fh_names:   DB "GREYKEEPDOCKSIDEGORGE   TOWERS  CROSSWAY"
fh_w3d:     DB "W3D"
fh_said_bye:     DB "FRAGHOLD: thanks for playing.",13,10,'$'
fh_said_failed:  DB "FRAGHOLD: the 3D engine stopped.",13,10,'$'

; --- The match ---

; fh_setup: the state cleared, the level's entities read, the players in.
fh_setup:
    LD HL,STATE
    LD DE,STATE+1
    LD BC,G_END-STATE-1
    LD (HL),0
    LDIR
    LD HL,(CFG_SEED)
    LD A,H
    OR L
    JR NZ,fh_su_seed
    INC HL
fh_su_seed:
    LD (G_RAND),HL
    ; the game part (main part word 36)
    LD IX,(E3D_WORLDP)
    LD L,(IX+36)
    LD H,(IX+37)
    LD A,H
    OR L
    JP Z,fh_su_players
    LD DE,(E3D_WORLDP)
    ADD HL,DE
    LD A,(HL)             ; spawn points: 7 bytes each
    LD (G_NSP),A
    INC HL
    LD (G_SPAWNP),HL
    LD E,A
    LD D,0
    CALL fh_skip7
    LD A,(HL)             ; pickups: 7 bytes each, into PICKS
    INC HL
    CP NPK+1
    JR C,fh_su_npk
    LD A,NPK
fh_su_npk:
    LD (G_NPK),A
    OR A
    JR Z,fh_su_vols
    LD B,A
    LD IX,PICKS
fh_su_pick:
    PUSH BC
    PUSH IX
    POP DE
    LD BC,7
    LDIR                  ; x, y, z, item
    LD (IX+PK_T),0
    LD (IX+PK_T+1),0
    LD DE,PK_SIZE
    ADD IX,DE
    POP BC
    DJNZ fh_su_pick
fh_su_vols:
    LD A,(HL)             ; volumes: 15 bytes each
    INC HL
    LD (G_NVOL),A
    LD (G_VOLP),HL
    LD E,A
    LD D,0
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE             ; 15 x
    EX DE,HL
    POP HL
    ADD HL,DE
    LD A,(HL)             ; rocket jumps: 12 bytes each
    INC HL
    LD (G_NJMP),A
    LD (G_JMPP),HL
    ; the bots' graph, when it was loaded (fh_load_nav)
    LD HL,(G_NAVBASE)
    LD A,H
    OR L
    CALL NZ,nav_setup
fh_su_players:
    ; humans (0..CFG_HUMANS-1), then bots (CFG_HUMANS..CFG_HUMANS+CFG_BOTS-1), up to NPL
    LD A,(CFG_HUMANS)
    OR A
    JR NZ,fh_su_h1
    LD A,1
fh_su_h1:
    LD D,A
    LD A,(CFG_BOTS)
    ADD A,D
    CP NPL+1
    JR C,fh_su_n
    LD A,NPL
fh_su_n:
    LD B,A
    LD C,0
    LD IY,PLAYERS
fh_su_pl:
    PUSH BC
    PUSH DE
    LD (IY+PL_NUM),C
    LD A,C
    CP D
    JR C,fh_su_hum
    LD (IY+PL_BOT),1
fh_su_hum:
    LD A,C
    OR A
    JR Z,fh_su_col
    INC A                 ; ramps 2..8
fh_su_col:
    LD (IY+PL_COLOUR),A
    LD (IY+PL_LAST),0xFF
    LD (IY+PL_BTGT),0xFF
    LD (IY+PL_BSEE),C     ; the bots look round on different ticks
    CALL pl_spawn
    LD DE,PL_SIZE
    ADD IY,DE
    POP DE
    POP BC
    INC C
    DJNZ fh_su_pl
    RET

; fh_played: HL = the ticks since the match began. Keeps DE.
fh_played:
    PUSH DE
    LD HL,(G_TICK)
    LD DE,(G_START)
    OR A
    SBC HL,DE
    POP DE
    RET

; fh_skip7: HL += 7 DE.
fh_skip7:
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE
    EX DE,HL
    POP HL
    ADD HL,DE
    RET

; fh_tick: one tick of the world: the bots' inputs, the players, the
; projectiles, the effects, the pickups' timers, the rules.
fh_tick:
    LD HL,(G_TICK)
    INC HL
    LD (G_TICK),HL
    XOR A
    LD (G_PLANNED),A
    LD A,BOT_LOS
    LD (G_LOSLEFT),A
    LD A,(G_OVER)
    OR A
    JP NZ,fh_tk_over
    LD IY,PLAYERS
    LD B,NPL
fh_tk_bots:
    PUSH BC
    LD A,(IY+PL_ST)
    OR A
    JR Z,fh_tk_nb
    LD A,(IY+PL_BOT)
    OR A
    CALL NZ,bot_think
fh_tk_nb:
    LD DE,PL_SIZE
    ADD IY,DE
    POP BC
    DJNZ fh_tk_bots
    LD IY,PLAYERS
    LD B,NPL
fh_tk_pl:
    PUSH BC
    LD A,(IY+PL_ST)
    OR A
    CALL NZ,pl_tick
    LD DE,PL_SIZE
    ADD IY,DE
    POP BC
    DJNZ fh_tk_pl
    CALL pr_tick_all
    CALL ef_tick_all
    CALL pk_tick_all
    LD A,(G_MSGT)
    OR A
    JR Z,fh_tk_rules
    DEC A
    LD (G_MSGT),A
fh_tk_rules:
    ; the time limit: 1,500 ticks a minute
    LD A,(CFG_TIME)
    OR A
    JR Z,fh_tk_frags
    LD B,A
    LD HL,0
    LD DE,1500
fh_tk_min:
    ADD HL,DE
    DJNZ fh_tk_min
    EX DE,HL
    CALL fh_played        ; HL = the match's ticks so far
    EX DE,HL
    OR A
    SBC HL,DE
    JR Z,fh_tk_won
    JR C,fh_tk_won
fh_tk_frags:
    ; the frag limit: the match is over (0: no limit)
    LD A,(CFG_FRAGS)
    OR A
    RET Z
    LD C,A
    LD IY,PLAYERS
    LD B,NPL
fh_tk_lim:
    LD A,(IY+PL_ST)
    OR A
    JR Z,fh_tk_ln
    LD A,(IY+PL_FRAG+1)
    OR A
    JR NZ,fh_tk_ln        ; below zero (or past 255)
    LD A,(IY+PL_FRAG)
    CP C
    JR NC,fh_tk_won
fh_tk_ln:
    LD DE,PL_SIZE
    ADD IY,DE
    DJNZ fh_tk_lim
    RET
fh_tk_won:
    LD A,1
    LD (G_OVER),A
    RET
fh_tk_over:
    ; the scoreboard shows for 8 seconds, then a new match on the same arena
    LD A,(G_OVER)
    CP 200
    RET NC                ; the next arena asked for: the main loop loads it
    INC A
    LD (G_OVER),A
    CP 200
    RET C
    LD A,(CFG_ROTATE)
    OR A
    JR Z,fh_tk_same
    LD A,1
    LD (G_NEXT),A         ; the main loop loads the next arena
    RET
fh_tk_same:
    LD HL,(G_RAND)
    PUSH HL
    LD HL,(G_TICK)
    PUSH HL
    CALL fh_setup
    POP HL
    LD (G_TICK),HL
    LD (G_START),HL
    POP HL
    LD (G_RAND),HL
    JP fh_clock_start

    INCLUDE "FHMATH.ASM"
    INCLUDE "FHMOVE.ASM"
    INCLUDE "FHFIGHT.ASM"
    INCLUDE "FHBOT.ASM"
    INCLUDE "FHNAV.ASM"
    INCLUDE "FHSOUND.ASM"
    INCLUDE "FHCROUCH.ASM"
    INCLUDE "FHVIEW.ASM"

    E3D_CODE
world_area:
    INCLUDE "FHMENU.ASM"
    ASSERT e3d_job2_image <= STATE        ; resident code ends below STATE (0x6300)
    ASSERT G_END <= SND_TABLE             ; game state fits below SND_TABLE (0x7500)
    ASSERT STACK <= 0x8000                ; E3D_RAM and STACK stay below the pager window
    ASSERT world_area+0x1000 <= 0xA400    ; 4 KiB store-image bounce buffer fits inside CP/M 3.9 TPA
    ASSERT fh_menu_end <= 0xA300          ; entire COM fits CP/M 3.9's folder-shell loader (<= A2FF)
