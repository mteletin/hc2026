; ===========================================================================
; ROOM.ASM -- ROOM.COM: walk a 3D world on the full workstation
;
; What it is:  the 3D engine's demo, and the smallest game on it: it loads a
;              world from a file, hands it to the engine (e3d, src-library/
;              shared/e3d) and runs the engine's frame loop with its default
;              controls until EDIT. ROOM alone loads ROOM.W3D; ROOM HOUSE
;              loads HOUSE.W3D; ROOM HOUSE ROOM loads both, and N switches
;              between them (e3d_world). A file may be a level (W3D v2, from
;              a Quake-style map): ROOM LOOK loads LOOK.W3D, its store image
;              into the units' level store (e3d_level); one of the two at
;              most. Keys: Q forward, A back, O turn left, P turn right, W
;              look up, S look down, Z and X step left and right, N the
;              other world, EDIT leave. The mouse turns (sideways) and looks
;              up and down (away and towards), CFG_MOUSE its sensitivity.
; Builds:      hc asm ROOM.ASM -o ROOM.COM --target hc2000-v2 (the engine is
;              src-library/shared/e3d); the worlds with hc world: ROOM.W3D,
;              HOUSE.W3D and KEEP.W3D from examples/three-d/room.world,
;              house.world and keep.world, the level LOOK.W3D from
;              examples/three-d/look/look.map and its textures.
; Installed:   on the full workstation, ROOM.COM and the four worlds in
;              C:/prog/games (cd there: ROOM finds its worlds in the current
;              folder), this source in C:/src.
; Runs on:     the full workstation (hc2000-v2-full-workstation-v1) under its
;              CP/M 2.2. Elsewhere it says so and returns.
; Interface:   configuration bytes at 0x0110: CFG_UNITS (4, 8 or 16),
;              CFG_FRAMES (0 runs until EDIT), CFG_CLOCK (the units' clock,
;              0..5; 5 = 140 MHz), CFG_OPTS (e3d_init's options),
;              CFG_MOUSE (the mouse's sensitivity, E3D_MSENS: sixteenths of a
;              step a count, 0 the mouse does not look, at most 16). The
;              engine's variables (E3D_*, e3d.inc) tell where the camera is.
; Provenance:  house code (hc2000-emu), hc2000-3d-engine.
; ===========================================================================

    INCLUDE "targets.inc"
E3D_RAM   EQU 0x5B00      ; the engine's 2 KB right after the program, below 8000h (CP/M 3.9's TPA ends at A3FFh)
E3D_THINGS EQU 0          ; the units draw no things (and keep their own pixels)
    INCLUDE "e3d/e3d.inc"

ORG 0x0100
    JP start
    DB "ROOMCPM2",0

ORG 0x0110
CFG_UNITS:  DB 16
CFG_FRAMES: DB 0
CFG_CLOCK:  DB 5          ; 140 MHz
CFG_OPTS:   DB 0
CFG_MOUSE:  DB 4          ; a turn is 1024 counts

FCB       EQU 0x005C      ; the command line's first name, parsed by the CCP
FCB2NAME  EQU 0x006D      ; and its second
STACK     EQU E3D_RAM_END+512 ; 512 bytes just above the engine's RAM
world_area EQU STACK      ; the worlds, from above the stack up to the system's BDOS entry (top, from (0006))

start:
    ; The engine's RAM and the stack reach up to STACK-1, the worlds from there
    ; up to the system's BDOS entry (0006): CP/M 2.9's TPA ends at C9FF, 3.9's
    ; at A3FF. Asked on the shell's stack.
    LD HL,(6)
    LD (top),HL
    LD DE,STACK
    OR A
    SBC HL,DE
    JP C,no_tpa
    LD SP,STACK
    CALL e3d_probe
    JP C,no_card
    ; the second name first: the first file's FCB covers it
    LD HL,FCB2NAME
    LD DE,name2
    LD BC,11
    LDIR
    LD HL,FCB+1
    LD DE,world_area
    CALL load_named
    JP C,no_world
    LD (world1),HL
    LD (len1),DE
    ; a second world when named: N switches between them (e3d_world)
    LD A,(name2)
    CP ' '
    JR Z,run
    ADD HL,DE
    EX DE,HL
    LD HL,name2
    CALL load_named
    JP C,no_world
    LD (world2),HL
    LD (len2),DE
run:
    LD HL,(world1)
    LD DE,(len1)
    LD A,(CFG_UNITS)
    LD B,A
    LD A,(CFG_CLOCK)
    LD C,A
    LD A,(CFG_OPTS)
    CALL e3d_init
    JR C,refused
    LD A,(CFG_MOUSE)
    LD (E3D_MSENS),A
frame_loop:
    CALL e3d_keys
    JR C,finished         ; EDIT
    CALL switch_key
    JR C,refused
    CALL e3d_frame
    JR C,refused
    LD A,(CFG_FRAMES)
    OR A
    JR Z,frame_loop
    LD HL,E3D_FRAMES
    CP (HL)
    JR NZ,frame_loop
finished:
    CALL e3d_leave
    JP 0

refused:
    PUSH AF
    CALL e3d_leave        ; given back already, or (a world refused) still running
    POP AF
    CP E3D_ERR_WORLD
    LD DE,msg_not_world
    JR Z,say
    CP E3D_ERR_MACHINE
    LD DE,msg_no_card
    JR Z,say
    CP E3D_ERR_BUSY
    LD DE,msg_busy
    JR Z,say
    LD DE,msg_refused
    JR say
no_tpa:
    LD DE,msg_no_tpa
    LD C,9
    JP 5                  ; on the shell's stack: back to it
no_card:
    LD DE,msg_no_card
    JR say
no_world:
    LD DE,msg_no_world
say:
    LD C,9
    CALL 5
    JP 0

; switch_key: N pressed (not held from before): the other world. CF = 1 when
; the engine refused it (A its reason).
switch_key:
    LD BC,0x7FFE          ; B N M SYMBOL SPACE
    IN A,(C)
    CPL
    AND 0x08              ; N
    LD HL,nprev
    LD B,(HL)
    LD (HL),A
    OR A
    RET Z
    LD A,B
    OR A
    RET NZ                ; still held
    LD HL,(len2)
    LD A,H
    OR L
    RET Z                 ; one world only
    LD A,(current)
    XOR 1
    LD (current),A
    LD HL,(world2)
    LD DE,(len2)
    JR NZ,switch_go
    LD HL,(world1)
    LD DE,(len1)
switch_go:
    JP e3d_world

; load_named: the world file named at HL (8 + 3 characters, the type taken
; as W3D; a blank name ROOM) into DE. HL = where it is, DE = its length (its
; header's); CF = 1 when it is missing, not a world or past the top.
load_named:
    PUSH DE
    PUSH HL
    LD HL,fcb_own
    LD DE,fcb_own+1
    LD BC,35
    LD (HL),0
    LDIR                  ; drive 0 (the current one), extent and record 0
    POP HL
    LD A,(HL)
    CP ' '
    JR NZ,ln_name
    LD HL,default_name
ln_name:
    LD DE,fcb_own+1
    LD BC,8
    LDIR
    LD HL,world_type
    LD BC,3
    LDIR
    LD C,15               ; open
    LD DE,fcb_own
    CALL 5
    POP HL                ; the destination
    CP 0xFF
    SCF
    RET Z
    ; the first record says what it is
    PUSH HL
    CALL ln_read
    POP HL
    OR A
    SCF
    RET NZ                ; empty
    PUSH HL
    INC HL
    INC HL
    INC HL
    LD A,(HL)
    POP HL
    CP 2
    JR NZ,ln_world
    ; a level: the engine reads it, its store image straight to the units
    LD A,(levels)
    OR A
    SCF
    RET NZ                ; one level at a time: the store holds one
    INC A
    LD (levels),A
    XOR A
    LD (fcb_own+32),A     ; from its first record again
    PUSH HL
    EX DE,HL
    LD HL,(top)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L                ; the room up to the top
    POP HL
    LD DE,fcb_own
    JP e3d_level          ; HL, DE and CF as ours
ln_world:
    PUSH HL               ; where it is
    LD DE,128
    ADD HL,DE
ln_record:
    PUSH HL
    EX DE,HL
    LD C,26               ; set the DMA address
    CALL 5
    LD C,20               ; read sequential
    LD DE,fcb_own
    CALL 5
    POP HL
    OR A
    JR NZ,ln_end
    LD DE,128
    ADD HL,DE
    PUSH HL
    LD DE,(top)
    OR A
    SBC HL,DE
    POP HL
    JR C,ln_record
    POP HL
    SCF                   ; past the top
    RET
ln_read:
    EX DE,HL
    LD C,26               ; set the DMA address
    CALL 5
    LD C,20               ; read sequential
    LD DE,fcb_own
    JP 5
ln_end:
    LD DE,0x0080
    LD C,26
    CALL 5                ; the DMA back where the CCP had it
    POP HL                ; where it is
    PUSH HL
    LD DE,12
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)             ; its length, from its header
    POP HL
    OR A
    RET

default_name:
    DB "ROOM    "
world_type:
    DB "W3D"
msg_no_card:
    DB "ROOM: NEEDS THE FULL WORKSTATION (X2 CARD, EXPANSION).",13,10,'$'
msg_no_world:
    DB "ROOM: NO WORLD FILE (ROOM.W3D, OR ROOM <NAME> [<NAME>] FOR <NAME>.W3D),",13,10
    DB "OR NOT ONE ROOM CAN LOAD (ONE LEVEL AT MOST, AND IT MUST FIT).",13,10,'$'
msg_not_world:
    DB "ROOM: THAT FILE IS NOT A WORLD THE ENGINE CAN LOAD.",13,10,'$'
msg_refused:
    DB "ROOM: THE EXPANSION REFUSED A REQUEST; BACK TO CP/M.",13,10,'$'
msg_busy:
    DB "ROOM: A SIDE PROCESS HOLDS A COMPUTE UNIT; STOP IT FIRST (PS, KILL).",13,10,'$'
msg_no_tpa:
    DB "ROOM: NEEDS THE TPA UP TO 64FF.",13,10,'$'

world1:   DW 0
len1:     DW 0
world2:   DW 0
len2:     DW 0
current:  DB 0
nprev:    DB 0
levels:   DB 0
name2:    DS 11,' '
fcb_own:  DS 36,0
top:      DW 0            ; where the worlds end: the system's BDOS entry (0006)

    E3D_CODE
prog_end:
    ASSERT prog_end <= E3D_RAM
