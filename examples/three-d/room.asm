; ===========================================================================
; room.asm -- the 3D engine study's walkable room (boot ROM)
;
; What it is:  one room of the Quake-like engine the study proves, drawn by
;              the side Z80s and shown by the X2 card, moving with the keys.
;              Every frame the main Z80 reads the keys and moves the camera,
;              mails each compute unit the camera and its band of the
;              320x240 frame (job-room.asm: transform, clip, project and fill
;              the room's faces in that band), waits for every unit to park,
;              lends the band pages to the X2 card, which pulls them up by DMA
;              and Presents the frame. The main Z80 copies no pixel and never
;              polls: it waits in HALT for the row interrupt and the 50 Hz
;              frame interrupt. Keys: Q forward, A back, O turn left, P turn
;              right, W look up, S look down.
; Builds:      a raw binary with the house assembler (hc asm room.asm), at
;              offset 0 of the 16 KiB boot ROM; ThreeDRoomTests assembles it
;              and job-room.asm, places the job image at JOB_AT and patches
;              the configuration bytes. Not installed.
; Runs on:     extended HC2000, profile hc2000-v2-paged-expansion-x5-v1, with
;              the X2 VGA card (card id 3).
; Interface:   configuration bytes at 0x0010 (patched in the ROM image):
;              CFG_UNITS (4, 8 or 16), CFG_FRAMES (0 runs for ever, else the
;              frames to draw), CFG_CLOCK (the units' clock target,
;              MainCpuSpeed 0..5), CFG_CLEAR (1: each band cleared to colour 0
;              before the room is drawn, so a gap shows), CFG_PRESENT (1),
;              JOB_LEN (u16, the job image's length).
;              RAM 0x9000: PHASE (1 the frame loop runs, 0xFF finished, 0xEE
;              failed), FAIL_OP 0x9001, FAIL_CODE 0x9002; the camera at
;              0x9020: x (s16), z (s16), yaw, pitch; FCOUNT 0x9026 (u16, frames
;              shown); KEYS 0x902A (the keys read for the last frame: bit 0
;              Q, 1 W, 2 A, 3 S, 4 P, 5 O).
; Provenance:  house code (hc2000-emu), hc2000-3d-engine-study; the frame
;              pipeline of bench.asm with the room's job and the camera.
; ===========================================================================
;
; Controller protocol (ExpansionController, port block 7F..): select a unit
; (OUT 7BFD low, OUT 7AFD high), begin (OUT 79FD,1), stream the frame to
; 78FD, submit (OUT 79FD,2). A frame is a 40-byte header (version 1, opcode,
; 0, 0, u32 payload length, the nonzero field, 7 zero bytes, then the unit's
; resource, execution and map epochs as u64) and the payload. Status 77FD:
; bit 1 a receipt waits, bit 3 a unit fault, bits 4-7 the last result. A
; receipt (40-byte header, payload length at +4, epochs at +16/+24/+32, then
; the payload) is read from 78FD and released with OUT 79FD,5. Opcodes used:
; 1 QUERY, 2 RESET, 4 REPLACE IMAGE, 7 START, 11 MAIL SEND, 17 LEND,
; 19 SET UNIT CLOCK. Every receipt's epochs go back into the unit's cell, so
; no request goes out stale.

ORG 0
    JP start
    DB "3DROOM01",0

ORG 0x10
CFG_UNITS:   DB 16
CFG_FRAMES:  DB 0
CFG_CLOCK:   DB 0
CFG_CLEAR:   DB 1
CFG_PRESENT: DB 1
CFG_HW:      DB 3         ; bit 0: one MAIL SEND SET a frame; bit 1: wait for frame-shown
JOB_LEN:     DW 0

JOB_AT  EQU 0x3000        ; the job image, placed by the test.

ORG 0x38
    JP int                ; the row source and the frame clock share this line.

; --- RAM ---
PHASE     EQU 0x9000
FAIL_OP   EQU 0x9001
FAIL_CODE EQU 0x9002
UDONE     EQU 0x9003      ; unit-done sources (a unit that halted: a failure here)
DMADONE   EQU 0x9004      ; dma-complete sources this frame
PRESENTED EQU 0x9005      ; frame-presented (set by the interrupt)
SHOWN     EQU 0x9006      ; frame-shown: the last Present is on screen (set by the interrupt)
MSETP     EQU 0x9600      ; MAIL SEND SET's payload: mask, ordinal offset, 0, the frame, the epochs
DMAWANT   EQU 0x9008
FDONE     EQU 0x900A
MWAIT     EQU 0x900B      ; unit-mailbox-wait sources this frame (the units' parks)
BANDLEN   EQU 0x900C      ; u16: each unit's band, 76800 / units
SEG2      EQU 0x900E      ; u16: the part of the band past its first page (0: none)
CUR       EQU 0x9010      ; the unit the controller helpers talk to
CTL_OP    EQU 0x9011
CTL_PTR   EQU 0x9012      ; u16
CTL_LEN   EQU 0x9014      ; u16
SEG1      EQU 0x9016      ; u16: the band's first segment
FRAME     EQU 0x9200      ; 40-byte request header
RCV       EQU 0x9300      ; 40-byte receipt header + up to 80 payload bytes
CELL      EQU 0x9400      ; per unit: resource, execution, map epochs (3 x u32)
MAILP     EQU 0x9500      ; the 73-byte mail frame
XCMD      EQU 0x9580      ; one X2 command frame being built
SMALLP    EQU 0x95C0      ; a short controller payload (LEND, SET CLOCK, image header)
CAMX      EQU 0x9020      ; s16 the camera, in room units
CAMZ      EQU 0x9022
YAW       EQU 0x9024      ; 256 a turn; 0 looks along +z, 64 along +x
PITCH     EQU 0x9025      ; signed, up positive, -32..32
FCOUNT    EQU 0x9026      ; u16 frames shown
ROWS      EQU 0x9028      ; each band's rows: 240 / units
KEYS      EQU 0x902A
FIRST     EQU 0x902B      ; the first row of CUR's band
ROOMX     EQU 1024        ; the room (job-room.asm): x 0..ROOMX, z 0..ROOMZ
ROOMZ     EQU 768
MARGIN    EQU 64          ; how close the camera comes to a wall

; --- Interrupt handler: the only reader of 7F9D. A read pops one source:
; bits 0-4 the id, the class above (0x20 unit-done, 0x40 unit-mailbox-wait,
; 0x60 dma-complete, 0x80 frame-presented); zero when drained. The 50 Hz
; frame clock also wakes us and drains to zero.
int:
    PUSH AF
    PUSH BC
    PUSH HL
int_drain:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,int_out
    AND 0xE0
    LD HL,MWAIT
    CP 0x40
    JR Z,int_count
    LD HL,DMADONE
    CP 0x60
    JR Z,int_count
    LD HL,UDONE
    CP 0x20
    JR Z,int_count
    CP 0xA0
    JR Z,int_shown
    CP 0x80
    JR NZ,int_drain
    LD A,1
    LD (PRESENTED),A
    JR int_drain
int_shown:
    LD A,1
    LD (SHOWN),A
    JR int_drain
int_count:
    INC (HL)
    JR int_drain
int_out:
    POP HL
    POP BC
    POP AF
    EI
    RETI

; --- Main body ---
start:
    DI
    IM 1
    LD SP,0xFF00
    LD HL,0x9000
    LD DE,0x9001
    LD BC,0x0FFF
    LD (HL),0
    LDIR                  ; 0x9000..0x9FFF zero
    XOR A
    LD BC,0x00FE
    OUT (C),A             ; black border
    LD HL,ROOMX/2
    LD (CAMX),HL
    LD HL,ROOMZ/4
    LD (CAMZ),HL
    CALL band_geometry
    CALL palette
    ; Every unit: its epochs, a reset, its clock, the job image.
    LD A,1
init_units:
    LD (CUR),A
    LD A,1
    LD HL,0
    LD DE,0
    CALL ctl_send         ; QUERY (all-zero epochs are legal for it)
    LD B,1
    CALL check
    LD A,2
    LD HL,0
    LD DE,0
    CALL ctl_send         ; RESET
    LD B,2
    CALL check
    LD A,(CFG_CLOCK)
    LD (SMALLP),A
    LD A,19
    LD HL,SMALLP
    LD DE,1
    CALL ctl_send         ; SET UNIT CLOCK
    LD B,19
    CALL check
    CALL load_image
    LD A,(CUR)
    INC A
    LD HL,CFG_UNITS
    CP (HL)
    JR C,init_units
    JR Z,init_units
    ; The frame loop.
    LD A,1
    LD (PHASE),A
    LD A,6
    LD BC,0x79FD
    OUT (C),A             ; the row's sources reach the INT line
    EI
frame_loop:
    XOR A
    LD (MWAIT),A
    CALL read_keys
    ; Mail every unit its job for this frame: one MAIL SEND SET to them all, or
    ; one MAIL SEND each; on the first frame START them.
    LD A,(CFG_HW)
    AND 1
    JR Z,mail_each
    CALL mail_set
    LD A,(FDONE)
    OR A
    JR NZ,wait_units
    LD A,1
start_units:
    LD (CUR),A
    LD A,7
    LD HL,0
    LD DE,0
    CALL ctl_send         ; START (the inbox already holds the first job)
    LD B,7
    CALL check
    LD A,(CUR)
    INC A
    LD HL,CFG_UNITS
    CP (HL)
    JR C,start_units
    JR Z,start_units
    JR wait_units
mail_each:
    LD A,1
mail_units:
    LD (CUR),A
    CALL mail_job
    LD A,(FDONE)
    OR A
    JR NZ,mail_next
    LD A,7
    LD HL,0
    LD DE,0
    CALL ctl_send         ; START (the inbox already holds the first job)
    LD B,7
    CALL check
mail_next:
    LD A,(CUR)
    INC A
    LD HL,CFG_UNITS
    CP (HL)
    JR C,mail_units
    JR Z,mail_units
    ; Wait until every unit has parked (its band is drawn).
wait_units:
    LD A,(UDONE)
    OR A
    JR NZ,unit_halted
    LD A,(CFG_UNITS)
    LD B,A
    LD A,(MWAIT)
    CP B
    JR NC,units_done
    HALT
    JR wait_units
unit_halted:
    LD A,0xEE
    LD (FAIL_CODE),A
    LD A,0xBD
    LD (FAIL_OP),A
    JP fail
units_done:
    ; The previous frame's Present must have reached the screen before the
    ; card takes this frame's upload.
    LD A,(CFG_PRESENT)
    OR A
    JR Z,lend
    LD A,(FDONE)
    OR A
    JR Z,lend
    LD A,(CFG_HW)
    AND 2
    JR Z,wait_shown
wait_on_screen:
    LD A,(SHOWN)          ; frame-shown: the last frame is on screen and the card idle
    OR A
    JR NZ,lend
    HALT
    JR wait_on_screen
wait_shown:
    LD A,(PRESENTED)
    OR A
    JR NZ,lend
    HALT
    JR wait_shown
lend:
    XOR A
    LD (PRESENTED),A
    LD (SHOWN),A
    LD (DMADONE),A
    LD (DMAWANT),A
    LD A,1
lend_units:
    LD (CUR),A
    CALL band_page        ; HL = the unit's band page (509 + 4 x unit)
    CALL lend_page
    LD HL,(SEG2)
    LD A,H
    OR L
    JR Z,lend_next
    CALL band_page
    INC HL
    CALL lend_page
lend_next:
    LD A,(CUR)
    INC A
    LD HL,CFG_UNITS
    CP (HL)
    JR C,lend_units
    JR Z,lend_units
    ; The card is busy until the Present before reaches the screen at the next 50 Hz boundary (its frame-presented
    ; source comes when the card takes the Present, not when it shows it). Wait for it in HALT: the frame interrupt
    ; at that boundary wakes us; polling the busy bit would spend the main's whole frame on port reads.
    LD A,(CFG_HW)
    AND 2
    JR NZ,card_idle       ; frame-shown said so already
wait_card:
    LD BC,0x759D
    IN A,(C)
    AND 1
    JR Z,card_idle
    HALT
    JR wait_card
card_idle:
    ; One BeginUpload for the frame, then each band's segments in order.
    LD HL,x_upload
    LD D,16
    CALL submit_checked
    LD A,1
seg_units:
    LD (CUR),A
    CALL band_page
    LD DE,(SEG1)
    CALL upload_segment
    LD HL,(SEG2)
    LD A,H
    OR L
    JR Z,seg_next
    CALL band_page
    INC HL
    LD DE,(SEG2)
    CALL upload_segment
seg_next:
    LD A,(CUR)
    INC A
    LD HL,CFG_UNITS
    CP (HL)
    JR C,seg_units
    JR Z,seg_units
    LD A,(CFG_PRESENT)
    OR A
    JR Z,frame_end
    ; The Present completes at the next 50 Hz boundary; its frame-presented interrupt says so (wait_shown).
    ; Waiting for it here by polling the card would spend the main's whole frame on port reads.
    LD HL,x_present
    LD D,8
    CALL x2_submit_async
    OR A
    JR Z,frame_end
    LD (FAIL_CODE),A
    LD A,5
    LD (FAIL_OP),A
    JP fail
frame_end:
    LD A,1
    LD (FDONE),A          ; not the first frame any more (START, the Present wait)
    LD HL,(FCOUNT)
    INC HL
    LD (FCOUNT),HL
    LD A,(CFG_FRAMES)
    OR A
    JP Z,frame_loop
    CP L
    JP NZ,frame_loop
    LD A,(CFG_PRESENT)
    OR A
    JR Z,finished
last_shown:
    LD A,(CFG_HW)
    AND 2
    LD A,(PRESENTED)
    JR Z,last_seen
    LD A,(SHOWN)
last_seen:
    OR A
    JR NZ,finished
    HALT
    JR last_shown
finished:
    LD A,0xFF
    LD (PHASE),A
    LD A,4
    LD BC,0x00FE
    OUT (C),A             ; green border
hold:
    HALT
    JR hold

; check: A the result of the request whose opcode is B; anything but 0
; (accepted) fails the run with that opcode and result.
check:
    OR A
    RET Z
    LD (FAIL_CODE),A
    LD A,B
    LD (FAIL_OP),A
fail:
    LD A,0xEE
    LD (PHASE),A
    DI
fail_hold:
    HALT
    JR fail_hold

; band_geometry: BANDLEN = 76800 / units (4, 8 or 16), SEG1 = the part in
; the band's first page (at most 16384), SEG2 = the rest.
band_geometry:
    LD A,(CFG_UNITS)
    LD HL,19200
    LD B,60
    CP 4
    JR Z,geometry_split
    LD HL,9600
    LD B,30
    CP 8
    JR Z,geometry_split
    LD HL,4800
    LD B,15
    CP 16
    JR Z,geometry_split
    LD (FAIL_CODE),A
    LD A,0xC0
    LD (FAIL_OP),A
    JP fail
geometry_split:
    LD C,A
    LD A,B
    LD (ROWS),A
    LD A,C
    LD (BANDLEN),HL
    LD (SEG1),HL
    LD DE,0x4000
    OR A
    SBC HL,DE
    RET C
    RET Z
    LD (SEG2),HL
    LD (SEG1),DE
    RET

; palette: the room's colours (job-room.asm's faces): 0 black (a gap), 1
; the floor, 2 the ceiling, 3..6 the four walls.
palette:
    LD HL,pal_table
pal_loop:
    LD A,(HL)
    CP 0xFF
    RET Z
    PUSH HL
    LD DE,XCMD
    LD HL,pal_head
    LD BC,8
    LDIR
    POP HL
    LD BC,4
    LDIR                  ; index, red, green, blue
    PUSH HL
    LD HL,XCMD
    LD D,12
    CALL submit_checked
    POP HL
    JR pal_loop
pal_head:
    DB 1,4,4,0, 0,0,0,0   ; SetPalette, payload 4
pal_table:
    DB 0,   0,   0,   0
    DB 1, 110,  80,  50
    DB 2, 170, 170, 190
    DB 3, 190,  60,  60
    DB 4,  60, 160,  70
    DB 5,  70,  90, 200
    DB 6, 200, 180,  60
    DB 0xFF

; load_image: op 4 REPLACE IMAGE for CUR: payload u16 entry 0, u16 0, u32
; count, then the job image from the ROM.
load_image:
    LD HL,SMALLP
    XOR A
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD DE,(JOB_LEN)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    LD A,4
    LD HL,SMALLP
    LD DE,(JOB_LEN)
    CALL ctl_send_image
    LD B,4
    JP check

; mail_job: op 11 MAIL SEND to CUR: the 73-byte frame [0] payload length
; 10, [1..8] a nonzero id (frame + 1, unit), [9] 0x3E, [10..13] the camera's
; x and z, [14] yaw, [15] pitch, [16] the band's first row, [17] its rows,
; [18] the clear flag.
mail_job:
    CALL build_mail
    LD A,(CUR)
    LD (MAILP+2),A
    DEC A
    LD (MAILP+16),A       ; the unit's ordinal: its band's number
    LD A,11
    LD HL,MAILP
    LD DE,73
    CALL ctl_send
    LD B,11
    JP check

; build_mail: the frame's job in MAILP: [0] payload length 10, [1..8] a
; nonzero id, [9] 0x3E, [10..13] the camera's x and z, [14] yaw, [15] pitch,
; [16] the band's number (0 here: MAIL SEND SET writes each unit's), [17]
; the band's rows, [18] the clear flag.
build_mail:
    LD HL,MAILP
    LD DE,MAILP+1
    LD BC,72
    LD (HL),0
    LDIR
    LD A,10
    LD (MAILP),A
    LD A,(FCOUNT)
    INC A
    LD (MAILP+1),A
    LD A,1
    LD (MAILP+3),A
    LD A,0x3E
    LD (MAILP+9),A
    LD HL,(CAMX)
    LD (MAILP+10),HL
    LD HL,(CAMZ)
    LD (MAILP+12),HL
    LD A,(YAW)
    LD (MAILP+14),A
    LD A,(PITCH)
    LD (MAILP+15),A
    LD A,(ROWS)
    LD (MAILP+17),A
    LD A,(CFG_CLEAR)
    LD (MAILP+18),A
    RET

; mail_set: op 20 MAIL SEND SET, from the root (CUR 0): units 1..CFG_UNITS
; get the frame, each with its ordinal at [16]; the payload names each one's
; execution epoch (its cell's second u32, zero-extended).
mail_set:
    CALL build_mail
    LD A,(CFG_UNITS)
    LD B,A
    LD HL,0
mail_set_mask:
    SCF
    RL L
    RL H
    DJNZ mail_set_mask
    LD (MSETP),HL         ; units 1..n
    LD A,16
    LD (MSETP+2),A        ; the ordinal goes to [16]
    XOR A
    LD (MSETP+3),A
    LD HL,MAILP
    LD DE,MSETP+4
    LD BC,73
    LDIR
    LD HL,CELL+4          ; unit 1's execution epoch
    LD A,(CFG_UNITS)
    LD B,A
mail_set_epoch:
    PUSH BC
    LD BC,4
    LDIR
    XOR A
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD BC,8               ; the next cell's execution epoch
    ADD HL,BC
    POP BC
    DJNZ mail_set_epoch
    ; the length: 4 + 73 + 8 x units
    LD A,(CFG_UNITS)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,77
    ADD HL,DE
    EX DE,HL
    XOR A
    LD (CUR),A
    LD A,20
    LD HL,MSETP
    CALL ctl_send
    LD B,20
    JP check

; read_keys: the keys of this frame move the camera. Q forward, A back (8 room
; units a frame), O left, P right (2/256 of a turn), W up, S down (pitch
; -32..32). The camera stays MARGIN inside the walls.
read_keys:
    LD BC,0xFBFE          ; Q W E R T
    IN A,(C)
    CPL
    AND 0x03
    LD D,A                ; bit 0 Q, bit 1 W
    LD BC,0xFDFE          ; A S D F G
    IN A,(C)
    CPL
    AND 0x03
    RLCA
    RLCA
    OR D
    LD D,A                ; bit 2 A, bit 3 S
    LD BC,0xDFFE          ; P O I U Y
    IN A,(C)
    CPL
    AND 0x03
    RLCA
    RLCA
    RLCA
    RLCA
    OR D
    LD D,A                ; bit 4 P, bit 5 O
    LD (KEYS),A
    BIT 5,D
    JR Z,rk_right
    LD A,(YAW)
    SUB 2
    LD (YAW),A
rk_right:
    BIT 4,D
    JR Z,rk_up
    LD A,(YAW)
    ADD A,2
    LD (YAW),A
rk_up:
    BIT 1,D
    JR Z,rk_down
    LD A,(PITCH)
    CP 32
    JR Z,rk_down
    INC A
    LD (PITCH),A
rk_down:
    BIT 3,D
    JR Z,rk_forward
    LD A,(PITCH)
    CP 0xE0
    JR Z,rk_forward
    DEC A
    LD (PITCH),A
rk_forward:
    LD A,(KEYS)
    BIT 0,A
    JR Z,rk_back
    LD B,1
    CALL move
rk_back:
    LD A,(KEYS)
    BIT 2,A
    RET Z
    LD B,0xFF
; move: B = 1 forward, 0xFF back: x += sin(yaw) / 2048, z += cos(yaw) / 2048,
; each kept MARGIN inside the room.
move:
    PUSH BC
    LD A,(YAW)
    CALL step_of
    POP BC
    PUSH BC
    CALL signed_by
    LD DE,(CAMX)
    ADD HL,DE
    LD DE,ROOMX-MARGIN
    CALL clamp
    LD (CAMX),HL
    LD A,(YAW)
    ADD A,64
    CALL step_of
    POP BC
    CALL signed_by
    LD DE,(CAMZ)
    ADD HL,DE
    LD DE,ROOMZ-MARGIN
    CALL clamp
    LD (CAMZ),HL
    RET
; step_of: HL = sin(A) >> 11 (-8..8).
step_of:
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,SINE
    ADD HL,DE
    INC HL
    LD A,(HL)             ; the high byte: sin >> 8
    SRA A
    SRA A
    SRA A
    LD L,A
    ADD A,A
    SBC A,A
    LD H,A
    RET
; signed_by: HL = -HL when B = 0xFF.
signed_by:
    LD A,B
    CP 0xFF
    RET NZ
    LD A,H
    CPL
    LD H,A
    LD A,L
    CPL
    LD L,A
    INC HL
    RET
; clamp: HL into MARGIN..DE (signed).
clamp:
    PUSH DE
    LD A,H
    BIT 7,A
    JR NZ,clamp_low
    LD BC,MARGIN
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR C,clamp_low
    POP DE
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    RET C
    EX DE,HL
    RET
clamp_low:
    POP DE
    LD HL,MARGIN
    RET

; band_page: HL = 509 + 4 x CUR, the page holding the unit's 0x4000.
band_page:
    LD A,(CUR)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,509
    ADD HL,DE
    RET

; lend_page: op 17 LEND of page HL by CUR to the X2 card (id 3).
lend_page:
    LD A,3
    LD (SMALLP),A
    XOR A
    LD (SMALLP+1),A
    LD (SMALLP+2),HL
    LD A,17
    LD HL,SMALLP
    LD DE,4
    CALL ctl_send
    LD B,17
    JP check

; upload_segment: X2 op 9 UploadSegment of DE bytes from page HL, offset 0,
; then wait for its dma-complete source and acknowledge the segment.
upload_segment:
    PUSH DE
    PUSH HL
    LD HL,seg_frame
    LD DE,XCMD
    LD BC,24
    LDIR
    POP HL
    LD (XCMD+12),HL
    POP DE
    LD (XCMD+16),DE
    LD A,(DMADONE)
    INC A
    LD (DMAWANT),A
    LD HL,XCMD
    LD D,24
    CALL submit_checked
wait_dma:
    LD A,(DMADONE)
    LD B,A
    LD A,(DMAWANT)
    CP B
    JR Z,dma_ack
    HALT
    JR wait_dma
dma_ack:
    LD HL,ack_frame
    LD D,8
    JP submit_checked

; --- Controller requests ---

; cell_base: HL = CELL + 12 x (CUR - 1). Clobbers A, DE.
cell_base:
    LD A,(CUR)
    DEC A
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,DE
    LD DE,CELL
    ADD HL,DE
    RET

; header: FRAME <- version 1, CTL_OP, 0, 0, CTL_LEN as u32, the field 1,
; 7 zero bytes, then the three epochs of CUR (u32 cells, zero-extended).
header:
    LD HL,FRAME
    LD (HL),1
    INC HL
    LD A,(CTL_OP)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD DE,(CTL_LEN)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD (HL),1
    INC HL
    LD B,7
header_zero:
    LD (HL),0
    INC HL
    DJNZ header_zero
    LD A,(CUR)
    OR A
    JR NZ,header_unit
    LD C,3                ; the root: its epochs are 1, 1, 1
header_root:
    LD (HL),1
    INC HL
    LD B,7
header_root_zero:
    LD (HL),0
    INC HL
    DJNZ header_root_zero
    DEC C
    JR NZ,header_root
    RET
header_unit:
    PUSH HL
    CALL cell_base
    POP DE
    LD C,3
header_epoch:
    LD B,4
header_copy:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    DJNZ header_copy
    LD B,4
    XOR A
header_pad:
    LD (DE),A
    INC DE
    DJNZ header_pad
    DEC C
    JR NZ,header_epoch
    RET

; ctl_send: A the opcode, HL the payload, DE its length; to CUR. Sends the
; request, reads the receipt and takes its epochs. Returns A = the result
; (0 accepted; 0xFF a unit faulted; the status port's last result when no
; receipt came).
ctl_send:
    LD (CTL_OP),A
    LD (CTL_PTR),HL
    LD (CTL_LEN),DE
    CALL header
    CALL ctl_begin
    LD HL,(CTL_PTR)
    LD DE,(CTL_LEN)
    CALL ctl_stream
    JP ctl_finish

; ctl_send_image: as ctl_send for REPLACE IMAGE: the 8-byte payload head at
; HL, then the job image from JOB_AT; DE the image's length.
ctl_send_image:
    LD (CTL_OP),A
    PUSH HL
    PUSH DE
    LD HL,8
    ADD HL,DE
    LD (CTL_LEN),HL
    CALL header
    CALL ctl_begin
    POP DE
    POP HL
    PUSH DE
    LD DE,8
    CALL ctl_stream
    POP DE
    LD HL,JOB_AT
    CALL ctl_stream
    JP ctl_finish

; ctl_begin: select CUR, begin a request, stream the 40-byte header.
ctl_begin:
    LD A,(CUR)
    LD BC,0x7BFD
    OUT (C),A
    XOR A
    LD BC,0x7AFD
    OUT (C),A
    LD A,1
    LD BC,0x79FD
    OUT (C),A
    LD HL,FRAME
    LD DE,40
; ctl_stream: DE bytes from HL to the request (78FD).
ctl_stream:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
ctl_stream_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,ctl_stream_byte
    RET

; ctl_finish: submit, then read and release the receipt, keep its epochs.
ctl_finish:
    LD A,2
    LD BC,0x79FD
    OUT (C),A
    LD BC,0x77FD
    IN A,(C)
    BIT 3,A
    JR Z,ctl_no_fault
    LD A,0xFF
    RET
ctl_no_fault:
    BIT 1,A
    JR NZ,ctl_receipt
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    RET
ctl_receipt:
    LD HL,RCV
    LD DE,40
    LD BC,0x78FD
ctl_read_head:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,ctl_read_head
    LD A,(RCV+4)
    OR A
    JR Z,ctl_release
    LD E,A
ctl_read_payload:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,ctl_read_payload
ctl_release:
    LD A,5
    LD BC,0x79FD
    OUT (C),A
    LD A,(RCV+1)
    OR A
    RET NZ
    LD A,(CUR)
    OR A
    RET Z                 ; the root keeps no epochs (A = 0: accepted)
    ; Accepted: the unit's epochs after the operation become its cell.
    CALL cell_base
    EX DE,HL
    LD HL,RCV+16
    LD BC,4
    LDIR
    LD HL,RCV+24
    LD BC,4
    LDIR
    LD HL,RCV+32
    LD BC,4
    LDIR
    XOR A
    RET

; --- X2 submission: x2.service.asm's protocol, with a wait long enough for a
; --- Present at the fastest main clock (it completes at the next 50 Hz
; --- boundary, up to 20 ms away; the example's 65,535 polls last 12 ms at
; --- 280 MHz). Command port 0x759D (1 begin, 2 submit; IN bit 0 busy, bit 3
; --- done), data port 0x769D (the frame bytes; IN the submit's result).
; x2_submit: HL the frame, D its length 1..32. A = 0 done, 0xFF a bad
; length, 0xFE no answer, else the card's refusal.
x2_submit:
    LD A,D
    OR A
    JR Z,x2_bad_length
    CP 33
    JR NC,x2_bad_length
    PUSH HL
    PUSH DE
    CALL x2_wait_idle
    POP DE
    POP HL
    OR A
    RET NZ
    LD BC,0x759D
    LD A,1
    OUT (C),A
    LD BC,0x769D
x2_send_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x2_send_byte
    LD BC,0x759D
    LD A,2
    OUT (C),A
    LD BC,0x769D
    IN A,(C)
    OR A
    RET NZ
    CALL x2_wait_idle
    OR A
    RET NZ
    LD BC,0x759D
    IN A,(C)
    AND 8
    JR Z,x2_timeout
    XOR A
    RET
x2_bad_length:
    LD A,0xFF
    RET
; x2_submit_async: as x2_submit, but returns once the card has taken the frame (its submit result), without waiting
; for the command to finish; for a Present, whose end is the frame-presented interrupt.
x2_submit_async:
    PUSH HL
    PUSH DE
    CALL x2_wait_idle
    POP DE
    POP HL
    OR A
    RET NZ
    LD BC,0x759D
    LD A,1
    OUT (C),A
    LD BC,0x769D
x2_async_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x2_async_byte
    LD BC,0x759D
    LD A,2
    OUT (C),A
    LD BC,0x769D
    IN A,(C)
    RET
; x2_wait_idle: poll the busy bit up to 256 x 65,536 times. Clobbers BC, E, HL.
x2_wait_idle:
    LD BC,0x759D
    LD E,0
    LD HL,0
x2_wait_loop:
    IN A,(C)
    AND 1
    JR Z,x2_ready
    DEC HL
    LD A,H
    OR L
    JR NZ,x2_wait_loop
    DEC E
    JR NZ,x2_wait_loop
x2_timeout:
    LD A,0xFE
    RET
x2_ready:
    XOR A
    RET

; submit_checked: HL the X2 frame, D its length. A refusal fails the run
; with the frame's opcode and the result.
submit_checked:
    PUSH HL
    CALL x2_submit
    POP HL
    OR A
    RET Z
    LD (FAIL_CODE),A
    INC HL
    LD A,(HL)
    LD (FAIL_OP),A
    JP fail

; --- X2 command frames: version 1, opcode, payload length, 0, u32 tag,
; --- the payload. Tag 1 chains the upload.
x_upload:
    DB 1,8,8,0, 1,0,0,0   ; BeginUpload
    DB 0,0,0,0            ; destination 0
    DB 0,0x2C,0x01,0      ; total 76800
x_present:
    DB 1,5,0,0, 0,0,0,0   ; Present
ack_frame:
    DB 1,11,0,0, 1,0,0,0  ; AcknowledgeSegment
seg_frame:
    DB 1,9,16,0, 1,0,0,0  ; UploadSegment, payload 16
    DB 1,1,0,0            ; version 1, ram-to-card
    DB 0,0                ; page (patched)
    DB 0,0                ; offset 0
    DB 0,0,0,0            ; count (patched)
    DB 1,0,0,0            ; segment tag 1

    INCLUDE "sine.inc"
