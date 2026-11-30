; ===========================================================================
; bench.asm -- the 3D engine study's frame benchmark (boot ROM)
;
; What it is:  the frame pipeline a 3D engine on the extended HC2000 would
;              run, timed. N side Z80s (compute units) each own one band of a
;              320x240 frame: every frame the main Z80 mails each unit its
;              job (job-band.asm: fill the band with a colour), the units park
;              when done (row interrupt, unit-mailbox-wait), the main Z80 lends
;              the band pages to the X2 card, the card pulls every band up by
;              DMA (one upload segment per page) and Presents the frame. The
;              main Z80 copies no pixel; it runs the controller and X2 traffic
;              and waits on interrupts. The test counts machine frames from
;              PHASE 1 to PHASE 0xFF for the configured number of frames.
; Builds:      a raw binary with the house assembler (hc asm bench.asm), at
;              offset 0 of the 16 KiB boot ROM; ThreeDFrameBenchmarkTests
;              assembles it and job-band.asm, places the job image at
;              JOB_AT and patches the configuration bytes. Not installed.
; Runs on:     extended HC2000, profile hc2000-v2-paged-expansion-x5-v1, with
;              the X2 VGA card (card id 3).
; Interface:   configuration bytes at 0x0010 (patched in the ROM image):
;              CFG_UNITS (4, 8 or 16), CFG_FRAMES (1..255), CFG_CLOCK (the
;              units' clock target, MainCpuSpeed 0..4), CFG_FILL (1 fill the
;              bands, 0 one byte each: the pipeline alone), CFG_PRESENT (1
;              Present every frame, 0 never: work throughput without the
;              50 Hz boundary), JOB_LEN (u16, the job image's length).
;              RAM 0x9000: PHASE (1 the frame loop runs, 0xFF finished, 0xEE
;              failed), FAIL_OP 0x9001, FAIL_CODE 0x9002, FDONE 0x900A
;              (frames done).
; Provenance:  house code (hc2000-emu), hc2000-3d-engine-study; built from
;              examples/lending-frame/oneframe.asm (the lending contract) and
;              examples/side-worker (the mailbox job cycle).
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
    DB "3DBENCH1",0

ORG 0x10
CFG_UNITS:   DB 16
CFG_FRAMES:  DB 10
CFG_CLOCK:   DB 0
CFG_FILL:    DB 1
CFG_PRESENT: DB 1
             DB 0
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
    CP 0x80
    JR NZ,int_drain
    LD A,1
    LD (PRESENTED),A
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
    ; Mail every unit its job for this frame; on the first frame START it.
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
wait_shown:
    LD A,(PRESENTED)
    OR A
    JR NZ,lend
    HALT
    JR wait_shown
lend:
    XOR A
    LD (PRESENTED),A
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
    LD A,(FDONE)
    INC A
    LD (FDONE),A
    LD HL,CFG_FRAMES
    CP (HL)
    JP NZ,frame_loop
    LD A,(CFG_PRESENT)
    OR A
    JR Z,finished
last_shown:
    LD A,(PRESENTED)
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
    CP 4
    JR Z,geometry_split
    LD HL,9600
    CP 8
    JR Z,geometry_split
    LD HL,4800
    CP 16
    JR Z,geometry_split
    LD (FAIL_CODE),A
    LD A,0xC0
    LD (FAIL_OP),A
    JP fail
geometry_split:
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

; palette: indexes 0..15, a ramp from red through green to blue.
palette:
    XOR A
pal_loop:
    LD HL,XCMD
    LD (HL),1
    INC HL
    LD (HL),4
    INC HL
    LD (HL),4
    INC HL
    LD (HL),0
    INC HL
    LD B,4
pal_tag:
    LD (HL),0
    INC HL
    DJNZ pal_tag
    LD (HL),A             ; index
    INC HL
    LD B,A
    RLCA
    RLCA
    RLCA
    RLCA
    LD (HL),A             ; red = index x 16
    INC HL
    CPL
    LD (HL),A             ; green = 255 - red
    INC HL
    LD A,B
    ADD A,A
    ADD A,B
    RLCA
    RLCA
    RLCA
    RLCA
    LD (HL),A             ; blue = index x 48
    PUSH BC
    LD HL,XCMD
    LD D,12
    CALL submit_checked
    POP BC
    LD A,B
    INC A
    CP 16
    JR NZ,pal_loop
    RET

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

; mail_job: op 11 MAIL SEND to CUR: the 73-byte frame [0] payload length 5,
; [1..8] a nonzero id (frame + 1, unit), [9] 0x3D, [10] the colour
; ((frame + unit) mod 16), [11..12] the band length, [13] the fill flag.
mail_job:
    LD HL,MAILP
    LD DE,MAILP+1
    LD BC,72
    LD (HL),0
    LDIR
    LD A,5
    LD (MAILP),A
    LD A,(FDONE)
    INC A
    LD (MAILP+1),A
    LD A,(CUR)
    LD (MAILP+2),A
    LD A,0x3D
    LD (MAILP+9),A
    LD A,(FDONE)
    LD B,A
    LD A,(CUR)
    ADD A,B
    AND 15
    LD (MAILP+10),A
    LD HL,(BANDLEN)
    LD (MAILP+11),HL
    LD A,(CFG_FILL)
    LD (MAILP+13),A
    LD A,11
    LD HL,MAILP
    LD DE,73
    CALL ctl_send
    LD B,11
    JP check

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
