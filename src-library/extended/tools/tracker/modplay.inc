; ===========================================================================
; modplay.inc -- HC2000 Main-Z80 Side-Z80 Module Player Library
;
; What it is:  reusable main-Z80 client library for the Side-Z80 ProTracker
;              (.MOD) and FastTracker (.XM) sequencer & >4-channel stereo
;              mixer (modside.asm). Usable by TRACKER.COM and games alike.
;              All sequencing (CIA BPM timing, effects, XM envelopes) and
;              multi-channel (>4 ch) software mixing run off the main CPU on
;              an X0 compute unit (default Unit 16, configurable via
;              mod_unit).
; Requirements:
;              - Must be assembled below 0x8000 (X3 sample window uses
;                0x8000..0xBFFF transiently during mod_x3_write / mod_x3_read).
;              - Embeds modside.asm automatically at ms_job_start..ms_job_end.
; Provenance:  house code (hc2000-emu), hc2000-tracker.
; ===========================================================================

; X0 Root Controller ports
MP_X0_STAT    EQU 0x77FD
MP_X0_DATA    EQU 0x78FD
MP_X0_CTRL    EQU 0x79FD
MP_X0_SELHI   EQU 0x7AFD
MP_X0_SELLO   EQU 0x7BFD

; X3 Sound Card ports & sample window
MP_X3_CTRL    EQU 0x789D
MP_X3_DATA    EQU 0x799D
MP_X3_WEN     EQU 0x7CFD
MP_X3_WHI     EQU 0x7DFD
MP_X3_WLO     EQU 0x7EFD
MP_X3_BASEPG  EQU 896         ; X3 sample RAM pages 896..959 (64 pages = 1 MiB)
MP_X3_MIXL_PG EQU 958         ; stereo mix ping-pong page L (>4 ch)
MP_X3_MIXR_PG EQU 959         ; stereo mix ping-pong page R (>4 ch)
MP_MIX_PERIOD EQU 200         ; 17,734.475 Hz (1000 master ticks/sample)

; ---------------------------------------------------------------------------
; mod_init: probe X3 card and X0 compute unit (mod_unit), reset it, upload
;           modside.asm to 0x0000, start it, and run MS_CMD_INIT.
; Returns:  A = 0 on success, non-zero if X3 or X0 unavailable/failed.
; ---------------------------------------------------------------------------
mod_init:
    XOR A
    LD (mod_present),A
    LD (mod_playing),A
    LD (mod_inflight),A
    LD (mod_looped),A
    LD (mod_pingpong),A
    ; Probe X3 card presence
    LD BC,MP_X3_CTRL
    IN A,(C)
    CP 0xFF
    LD A,1
    RET Z                     ; no X3 card
    ; Ensure X3 port is clean
    LD A,3
    OUT (C),A
    ; Probe X0 root channel idle
    LD BC,MP_X0_STAT
    IN A,(C)
    CP 0xFF
    LD A,2
    RET Z                     ; no X0 expansion
    ; Clear any stale X0 response (bit 1 = response ready)
    BIT 1,A
    JR Z,mi_x0_clean
    LD BC,MP_X0_CTRL
    LD A,5
    OUT (C),A
mi_x0_clean:
    ; Reset unit and upload modside.asm
    CALL mod_reset_unit
    OR A
    RET NZ
    CALL mod_upload_code
    OR A
    RET NZ
    CALL mod_start_unit
    OR A
    RET NZ
    LD A,1
    LD (mod_present),A
    XOR A
    RET

; ---------------------------------------------------------------------------
; mod_reset_unit: QUERY unit epochs, then RESET compute unit to ResetStopped.
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_reset_unit:
    ; Select compute unit (mod_unit)
    CALL mp_sel_unit
    ; QUERY (op 1) with zero epochs to fetch live epochs
    CALL mp_hdr_zero_epochs
    LD A,1                    ; op = QUERY
    LD HL,0                   ; payload len = 0
    CALL mp_x0_begin
    CALL mp_x0_commit
    OR A
    RET NZ
    ; Copy updated epochs from response+16..39
    CALL mp_save_epochs
    ; RESET (op 2) with fetched epochs
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,2                    ; op = RESET
    LD HL,0
    CALL mp_x0_begin
    CALL mp_x0_commit
    OR A
    RET NZ
    CALL mp_save_epochs
    XOR A
    LD (mod_playing),A
    LD (mod_inflight),A
    RET

; ---------------------------------------------------------------------------
; mod_upload_code: upload embedded modside.asm (ms_job_start..ms_job_end) to
;                  compute unit address 0x0000 (unit must be ResetStopped).
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_upload_code:
    LD HL,ms_job_start
    LD DE,0x0000
    LD BC,ms_job_end - ms_job_start
    JP mod_load_mem

; ---------------------------------------------------------------------------
; mod_start_unit: START compute unit (op 7) so it enters its mailbox loop.
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_start_unit:
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,7                    ; op = START
    LD HL,0
    CALL mp_x0_begin
    CALL mp_x0_commit
    OR A
    RET NZ
    CALL mp_save_epochs
    XOR A
    RET

; ---------------------------------------------------------------------------
; mod_load_mem: upload BC bytes from main-Z80 HL to compute-unit address DE
;               using op 4 (REPLACE IMAGE) in <= 2048-byte chunks.
;               Unit must be ResetStopped (or MutableImage) and DE+BC <= 0xC000.
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_load_mem:
    LD A,B
    OR C
    RET Z
mlm_loop:
    PUSH HL                   ; src
    PUSH DE                   ; dst
    PUSH BC                   ; rem
    ; chunk = min(rem, 2048)
    LD HL,2048
    OR A
    SBC HL,BC
    JR C,mlm_use_2048
    LD H,B
    LD L,C                    ; chunk = rem
    JR mlm_have_chunk
mlm_use_2048:
    LD HL,2048
mlm_have_chunk:
    LD (mp_chunk_len),HL
    ; payload_len = chunk + 8
    LD DE,8
    ADD HL,DE
    PUSH HL                   ; payload_len
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    POP HL                    ; payload_len
    LD A,4                    ; op = REPLACE IMAGE
    CALL mp_x0_begin
    ; Write 8-byte REPLACE IMAGE prefix: u16 dst_addr, u16 0, u32 chunk_len
    POP BC                    ; rem
    POP DE                    ; dst
    POP HL                    ; src
    PUSH HL
    PUSH DE
    PUSH BC
    LD BC,MP_X0_DATA
    LD A,E
    OUT (C),A
    LD A,D
    OUT (C),A
    XOR A
    OUT (C),A
    OUT (C),A
    LD A,(mp_chunk_len)
    OUT (C),A
    LD A,(mp_chunk_len+1)
    OUT (C),A
    XOR A
    OUT (C),A
    OUT (C),A
    ; Stream chunk bytes from HL
    LD DE,(mp_chunk_len)
    CALL mp_x0_write_bytes
    CALL mp_x0_commit
    OR A
    JR Z,mlm_ok
    POP BC
    POP DE
    POP HL
    RET
mlm_ok:
    CALL mp_save_epochs
    POP BC                    ; rem
    POP DE                    ; dst
    POP HL                    ; src
    ; Advance HL += chunk, DE += chunk, BC -= chunk
    PUSH DE
    LD DE,(mp_chunk_len)
    ADD HL,DE
    EX (SP),HL                ; stack=new_src, HL=old_dst
    ADD HL,DE
    EX DE,HL                  ; DE = new_dst
    LD HL,(mp_chunk_len)
    ; BC = BC - HL
    LD A,C
    SUB L
    LD C,A
    LD A,B
    SBC A,H
    LD B,A
    POP HL                    ; new_src
    LD A,B
    OR C
    JR NZ,mlm_loop
    XOR A
    RET

; ---------------------------------------------------------------------------
; mod_read_mem: read BC bytes from compute-unit address DE into main-Z80 HL
;               using op 5 (COPY) in <= 2048-byte chunks.
;               Works even while unit is WaitingMailbox (no PAUSE needed!).
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_read_mem:
    LD A,B
    OR C
    RET Z
mrm_loop:
    PUSH HL                   ; dst_main
    PUSH DE                   ; src_unit
    PUSH BC                   ; rem
    LD HL,2048
    OR A
    SBC HL,BC
    JR C,mrm_use_2048
    LD H,B
    LD L,C
    JR mrm_have_chunk
mrm_use_2048:
    LD HL,2048
mrm_have_chunk:
    LD (mp_chunk_len),HL
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,5                    ; op = COPY
    LD HL,8                   ; payload len = 8
    CALL mp_x0_begin
    ; Write 8-byte COPY prefix: u16 src_unit, u16 0, u32 chunk_len
    POP BC                    ; rem
    POP DE                    ; src_unit
    POP HL                    ; dst_main
    PUSH HL
    PUSH DE
    PUSH BC
    LD BC,MP_X0_DATA
    LD A,E
    OUT (C),A
    LD A,D
    OUT (C),A
    XOR A
    OUT (C),A
    OUT (C),A
    LD A,(mp_chunk_len)
    OUT (C),A
    LD A,(mp_chunk_len+1)
    OUT (C),A
    XOR A
    OUT (C),A
    OUT (C),A
    ; Commit and read header + chunk bytes directly into dst_main
    CALL mp_x0_commit_keep
    OR A
    JR Z,mrm_read_body
    CALL mp_x0_ack_resp
    POP BC
    POP DE
    POP HL
    RET
mrm_read_body:
    CALL mp_save_epochs
    POP BC
    POP DE
    POP HL
    PUSH HL
    PUSH DE
    PUSH BC
    ; Stream chunk bytes from X0 data port into HL
    LD DE,(mp_chunk_len)
    LD BC,MP_X0_DATA
mrm_in_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,mrm_in_loop
    CALL mp_x0_ack_resp
    POP BC
    POP DE
    POP HL
    PUSH DE
    LD DE,(mp_chunk_len)
    ADD HL,DE
    EX (SP),HL
    ADD HL,DE
    EX DE,HL
    LD HL,(mp_chunk_len)
    LD A,C
    SUB L
    LD C,A
    LD A,B
    SBC A,H
    LD B,A
    POP HL
    LD A,B
    OR C
    JP NZ,mrm_loop
    XOR A
    RET

; ---------------------------------------------------------------------------
; mod_store_write: write BC bytes from main-Z80 IX to Level Store page DE,
;                  offset HL (root op 21, in <= 1024-byte chunks).
;                  Requires compute units not actively running (ResetStopped
;                  or WaitingMailbox).
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_store_write:
    LD A,B
    OR C
    RET Z
msw_loop:
    PUSH IX                   ; src
    PUSH DE                   ; store_page
    PUSH HL                   ; store_off
    PUSH BC                   ; rem
    ; chunk = min(rem, 1024)
    LD HL,1024
    OR A
    SBC HL,BC
    JR C,msw_u1024
    LD H,B
    LD L,C
    JR msw_hc
msw_u1024:
    LD HL,1024
msw_hc:
    LD (mp_chunk_len),HL
    ; Select root (unit 0)
    CALL mp_sel_root
    CALL mp_hdr_root_epochs
    LD HL,(mp_chunk_len)
    LD DE,8
    ADD HL,DE                 ; payload_len = chunk + 8
    LD A,21                   ; op = STORE WRITE
    CALL mp_x0_begin
    ; Pop args to inspect, keep on stack
    POP BC                    ; rem
    POP HL                    ; store_off
    POP DE                    ; store_page
    POP IX                    ; src
    PUSH IX
    PUSH DE
    PUSH HL
    PUSH BC
    ; Write 8-byte prefix: u16 store_page, u16 store_off, u32 chunk_len
    LD BC,MP_X0_DATA
    LD A,E
    OUT (C),A
    LD A,D
    OUT (C),A
    LD A,L
    OUT (C),A
    LD A,H
    OUT (C),A
    LD A,(mp_chunk_len)
    OUT (C),A
    LD A,(mp_chunk_len+1)
    OUT (C),A
    XOR A
    OUT (C),A
    OUT (C),A
    ; Stream bytes from IX
    PUSH IX
    POP HL
    LD DE,(mp_chunk_len)
    CALL mp_x0_write_bytes
    CALL mp_x0_commit
    OR A
    JR Z,msw_ok
    POP BC
    POP HL
    POP DE
    POP IX
    RET
msw_ok:
    POP BC                    ; rem
    POP HL                    ; store_off
    POP DE                    ; store_page
    POP IX                    ; src
    ; Advance IX += chunk, HL += chunk (wrapping 0x4000 -> INC DE), BC -= chunk
    PUSH DE
    LD DE,(mp_chunk_len)
    ADD IX,DE
    ADD HL,DE
    POP DE
msw_norm:
    LD A,H
    CP 0x40
    JR C,msw_norm_ok
    SUB 0x40
    LD H,A
    INC DE
    JR msw_norm
msw_norm_ok:
    PUSH HL
    LD HL,(mp_chunk_len)
    LD A,C
    SUB L
    LD C,A
    LD A,B
    SBC A,H
    LD B,A
    POP HL
    LD A,B
    OR C
    JP NZ,msw_loop
    XOR A
    RET

; ---------------------------------------------------------------------------
; mod_x3_write: copy BC bytes from main-Z80 IX into X3 sample RAM at
;               page DE (896..959), offset HL (0..16383), crossing page
;               boundaries automatically.
;               CALLER GUARANTEE: code, stack, and IX buffer are NOT in 0x8000..0xBFFF.
; ---------------------------------------------------------------------------
mod_x3_write:
    LD A,B
    OR C
    RET Z
    LD (mp_tmp_page),DE
    LD (mp_tmp_off),HL
    LD (mp_tmp_rem),BC
mxw_chunk:
    LD HL,0x4000
    LD DE,(mp_tmp_off)
    OR A
    SBC HL,DE                 ; HL = space left in page
    LD BC,(mp_tmp_rem)
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR C,mxw_use_space        ; space < rem -> chunk = space
    LD H,B
    LD L,C                    ; chunk = rem
mxw_use_space:
    LD (mp_chunk_len),HL
    ; Open X3 page at 0x8000
    LD DE,(mp_tmp_page)
    LD BC,MP_X3_WLO
    LD A,E
    OUT (C),A
    LD BC,MP_X3_WHI
    LD A,D
    OUT (C),A
    LD BC,MP_X3_WEN
    LD A,1
    OUT (C),A
    ; Copy mp_chunk_len bytes from IX -> 0x8000 + mp_tmp_off
    LD DE,(mp_tmp_off)
    LD A,D
    OR 0x80
    LD D,A
    PUSH IX
    POP HL
    LD BC,(mp_chunk_len)
    LDIR
    PUSH HL
    POP IX                    ; updated IX
    ; Close X3 window immediately
    LD BC,MP_X3_WEN
    XOR A
    OUT (C),A
    ; Advance offset/page/rem
    LD HL,(mp_tmp_off)
    LD DE,(mp_chunk_len)
    ADD HL,DE
    LD A,H
    CP 0x40
    JR C,mxw_no_wrap
    SUB 0x40
    LD H,A
    LD DE,(mp_tmp_page)
    INC DE
    LD (mp_tmp_page),DE
mxw_no_wrap:
    LD (mp_tmp_off),HL
    LD HL,(mp_tmp_rem)
    LD DE,(mp_chunk_len)
    OR A
    SBC HL,DE
    LD (mp_tmp_rem),HL
    LD A,H
    OR L
    JR NZ,mxw_chunk
    RET

; ---------------------------------------------------------------------------
; mod_write_sample: write BC bytes from IX to X3 sample RAM (page DE, off HL)
;                   and, if mod_hdr+SH_NUM_CH > 4, mirror to Level Store page
;                   (DE - MP_X3_BASEPG), offset HL so the >4ch Side-Z80 mixer
;                   can read them via port 0x57.
; ---------------------------------------------------------------------------
mod_write_sample:
    PUSH IX
    PUSH DE
    PUSH HL
    PUSH BC
    CALL mod_x3_write
    POP BC
    POP HL
    POP DE
    POP IX
    LD A,(mod_hdr+SH_NUM_CH)
    CP 5
    RET C
    ; Subtract MP_X3_BASEPG (896) from DE -> store page (0..59)
    PUSH HL
    EX DE,HL
    LD DE,MP_X3_BASEPG
    OR A
    SBC HL,DE
    EX DE,HL
    POP HL
    JP mod_store_write

; ---------------------------------------------------------------------------
; mod_x3_read: copy BC bytes from X3 sample RAM at page DE (896..959),
;              offset HL (0..16383) into main-Z80 IX.
; ---------------------------------------------------------------------------
mod_x3_read:
    LD A,B
    OR C
    RET Z
    LD (mp_tmp_page),DE
    LD (mp_tmp_off),HL
    LD (mp_tmp_rem),BC
mxr_chunk:
    LD HL,0x4000
    LD DE,(mp_tmp_off)
    OR A
    SBC HL,DE
    LD BC,(mp_tmp_rem)
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR C,mxr_use_space
    LD H,B
    LD L,C
mxr_use_space:
    LD (mp_chunk_len),HL
    ; Open X3 page at 0x8000
    LD DE,(mp_tmp_page)
    LD BC,MP_X3_WLO
    LD A,E
    OUT (C),A
    LD BC,MP_X3_WHI
    LD A,D
    OUT (C),A
    LD BC,MP_X3_WEN
    LD A,1
    OUT (C),A
    ; Copy from 0x8000 + mp_tmp_off -> IX
    LD HL,(mp_tmp_off)
    LD A,H
    OR 0x80
    LD H,A
    PUSH IX
    POP DE
    LD BC,(mp_chunk_len)
    LDIR
    PUSH DE
    POP IX
    ; Close X3 window
    LD BC,MP_X3_WEN
    XOR A
    OUT (C),A
    LD HL,(mp_tmp_off)
    LD DE,(mp_chunk_len)
    ADD HL,DE
    LD A,H
    CP 0x40
    JR C,mxr_no_wrap
    SUB 0x40
    LD H,A
    LD DE,(mp_tmp_page)
    INC DE
    LD (mp_tmp_page),DE
mxr_no_wrap:
    LD (mp_tmp_off),HL
    LD HL,(mp_tmp_rem)
    LD DE,(mp_chunk_len)
    OR A
    SBC HL,DE
    LD (mp_tmp_rem),HL
    LD A,H
    OR L
    JR NZ,mxr_chunk
    RET

; ---------------------------------------------------------------------------
; mod_upload_song: upload mod_hdr, mod_orders, mod_insts to compute unit
;                  (unit must be ResetStopped before start, OR call
;                  mod_sync_song_tables when running via mailbox).
;                  Call mod_start_unit + mod_cmd_init right after!
; Returns: A = 0 on success.
; ---------------------------------------------------------------------------
mod_upload_song:
    LD HL,mod_hdr
    LD DE,SIDE_HDR
    LD BC,64
    CALL mod_load_mem
    OR A
    RET NZ
    LD HL,mod_orders
    LD DE,SIDE_ORDERS
    LD BC,128
    CALL mod_load_mem
    OR A
    RET NZ
    LD HL,mod_insts
    LD DE,SIDE_INSTS
    LD BC,1536
    JP mod_load_mem

; Compute Side-Z80 pattern address and byte length for pattern A:
; Returns DE = SIDE_PATS + A * (num_ch * 320), BC = num_ch * 320
mod_pat_addr_len:
    PUSH AF
    LD A,(mod_hdr+SH_NUM_CH)
    OR A
    JR NZ,mpal_ok
    LD A,4
mpal_ok:
    ; HL = A * 320 = A * 64 * 5
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE                 ; * 5
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                 ; * 320
    LD B,H
    LD C,L                    ; BC = pat_len
    POP AF
    LD HL,SIDE_PATS
    OR A
    JR Z,mpal_done
mpal_add:
    ADD HL,BC
    DEC A
    JR NZ,mpal_add
mpal_done:
    EX DE,HL                  ; DE = side addr, BC = len
    RET

; Upload pattern A from main-Z80 HL to Side-Z80 (unit must be ResetStopped)
mod_upload_pat:
    PUSH HL
    CALL mod_pat_addr_len     ; DE = side addr, BC = len
    POP HL
    JP mod_load_mem

; Read pattern A from Side-Z80 into main-Z80 HL (works while unit WaitingMailbox!)
mod_read_pat:
    PUSH HL
    CALL mod_pat_addr_len     ; DE = side addr, BC = len
    POP HL
    JP mod_read_mem

; ---------------------------------------------------------------------------
; High-level mailbox commands (unit must be running)
; ---------------------------------------------------------------------------
mod_cmd_init:
    CALL mp_prep_mail
    LD A,1                    ; payload len = 1
    LD (mp_mail_tx),A
    LD A,MS_CMD_INIT
    LD (mp_mail_tx+9),A
    CALL mp_mail_rpc
    OR A
    RET NZ
    CALL mp_parse_info
    XOR A
    RET

; mod_play: A = mode (0=song, 1=pattern loop), B = start order, C = start row
mod_play:
    PUSH BC
    PUSH AF
    CALL mod_x3_stop_all
    CALL mp_prep_mail
    LD A,4
    LD (mp_mail_tx),A
    LD A,MS_CMD_PLAY
    LD (mp_mail_tx+9),A
    POP AF
    LD (mp_mail_tx+10),A
    POP BC
    LD A,B
    LD (mp_mail_tx+11),A
    LD A,C
    LD (mp_mail_tx+12),A
    CALL mp_mail_rpc
    OR A
    RET NZ
    CALL mp_parse_info
    ; Latch X3 master clock as initial deadline so first tick fires immediately
    CALL mp_x3_query_tick
    LD HL,mp_now_tick
    LD DE,mod_deadline
    LD BC,4
    LDIR
    XOR A
    LD (mod_inflight),A
    LD (mod_looped),A
    LD (mod_pingpong),A
    LD (mod_tick_count),A
    LD (mod_tick_count+1),A
    LD A,1
    LD (mod_playing),A
    XOR A
    RET

mod_stop:
    XOR A
    LD (mod_playing),A
    LD (mod_inflight),A
    CALL mod_x3_stop_all
    LD A,(mod_present)
    OR A
    RET Z
    ; Drain any in-flight reply before sending STOP
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,1
    LD (mp_mail_tx),A
    LD A,MS_CMD_STOP
    LD (mp_mail_tx+9),A
    CALL mp_mail_rpc
    XOR A
    RET

; mod_set_cell: A = pat, B = row, C = ch, HL = pointer to 5-byte cell
mod_set_cell:
    PUSH HL
    PUSH BC
    PUSH AF
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,9
    LD (mp_mail_tx),A
    LD A,MS_CMD_SET_CELL
    LD (mp_mail_tx+9),A
    POP AF
    LD (mp_mail_tx+10),A
    POP BC
    LD A,B
    LD (mp_mail_tx+11),A
    LD A,C
    LD (mp_mail_tx+12),A
    POP HL
    LD DE,mp_mail_tx+13
    LD BC,5
    LDIR
    JP mp_mail_rpc

; mod_set_ord: A = sub (0=ord,1=len,2=rst,3=spd,4=bpm,5=npats), B = arg1, C = arg2
mod_set_ord:
    PUSH BC
    PUSH AF
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,4
    LD (mp_mail_tx),A
    LD A,MS_CMD_SET_ORD
    LD (mp_mail_tx+9),A
    POP AF
    LD (mp_mail_tx+10),A
    POP BC
    LD A,B
    LD (mp_mail_tx+11),A
    LD A,C
    LD (mp_mail_tx+12),A
    CALL mp_mail_rpc
    OR A
    RET NZ
    JP mp_parse_info

; mod_set_inst: A = inst (1..31), copies 48-byte descriptor from mod_insts+inst*48
mod_set_inst:
    PUSH AF
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,52                   ; 4 header + 48 desc
    LD (mp_mail_tx),A
    LD A,MS_CMD_SET_INST
    LD (mp_mail_tx+9),A
    POP AF
    AND 31
    LD (mp_mail_tx+10),A
    XOR A
    LD (mp_mail_tx+11),A      ; offset 0
    LD A,48
    LD (mp_mail_tx+12),A      ; count 48
    ; Source = mod_insts + inst * 48
    LD A,(mp_mail_tx+10)
    CALL mp_inst_ptr
    LD DE,mp_mail_tx+13
    LD BC,48
    LDIR
    JP mp_mail_rpc

; mod_set_mute: A = mute bitmask (bit i = ch i muted)
mod_set_mute:
    PUSH AF
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,2
    LD (mp_mail_tx),A
    LD A,MS_CMD_SET_MUTE
    LD (mp_mail_tx+9),A
    POP AF
    LD (mp_mail_tx+10),A
    JP mp_mail_rpc

; mod_audition: A = ch (0..3), B = note (1..96), C = inst (1..31), D = vol (0..64 or 0xFF)
mod_audition:
    PUSH DE
    PUSH BC
    PUSH AF
    CALL mp_drain_reply
    CALL mp_prep_mail
    LD A,5
    LD (mp_mail_tx),A
    LD A,MS_CMD_AUDITION
    LD (mp_mail_tx+9),A
    POP AF
    LD (mp_mail_tx+10),A
    POP BC
    LD A,B
    LD (mp_mail_tx+11),A
    LD A,C
    LD (mp_mail_tx+12),A
    POP DE
    LD A,D
    LD (mp_mail_tx+13),A
    CALL mp_mail_rpc
    OR A
    RET NZ
    ; Apply the returned 4-ch HW START action directly to X3!
    JP mp_apply_hw4

; ---------------------------------------------------------------------------
; mod_poll: non-blocking async tick driver (tiny main-Z80 CPU cost!).
;   - If a tick RPC is already in-flight on Side-Z80, tries one MAIL READ.
;     If ready, acks it, applies X3 updates (or mix copy), advances deadline,
;     and returns A = 1.
;   - Otherwise queries X3 master tick; if now >= mod_deadline, sends
;     MS_CMD_TICK to Side-Z80 (without busy-waiting!) and returns A = 0.
; ---------------------------------------------------------------------------
mod_poll:
    LD A,(mod_playing)
    OR A
    RET Z
    LD A,(mod_inflight)
    OR A
    JR NZ,mp_poll_check_rx
    ; Check X3 master tick vs mod_deadline (32-bit signed diff: now - deadline >= 0)
    CALL mp_x3_query_tick
    LD HL,(mp_now_tick)
    LD DE,(mod_deadline)
    OR A
    SBC HL,DE
    LD HL,(mp_now_tick+2)
    LD DE,(mod_deadline+2)
    SBC HL,DE
    JP M,mp_poll_not_due      ; now < deadline (signed 32-bit)
    ; Tick is due! Dispatch MS_CMD_TICK to Side-Z80 asynchronously
    CALL mp_prep_mail
    LD A,1
    LD (mp_mail_tx),A
    LD A,MS_CMD_TICK
    LD (mp_mail_tx+9),A
    CALL mp_mail_send
    OR A
    JR NZ,mp_poll_not_due
    LD A,1
    LD (mod_inflight),A
mp_poll_not_due:
    XOR A
    RET

mp_poll_check_rx:
    CALL mp_mail_try_read
    OR A
    JR NZ,mp_poll_not_due     ; Side-Z80 still working
    CALL mp_mail_ack
    XOR A
    LD (mod_inflight),A
    ; Parse tick reply & apply to X3
    CALL mp_handle_tick_reply
    LD HL,(mod_tick_count)
    INC HL
    LD (mod_tick_count),HL
    LD A,1
    RET

; mod_poll_sync: like mod_poll, but if a tick is due/in-flight, completes it
;                before returning (returns A = 1 if a tick completed).
mod_poll_sync:
    CALL mod_poll
    OR A
    RET NZ
    LD A,(mod_inflight)
    OR A
    RET Z
mps_wait:
    CALL mp_poll_check_rx
    OR A
    JR Z,mps_wait
    RET

; ---------------------------------------------------------------------------
; Tick reply application: 4-ch direct X3 HW OR >4-ch stereo mix ping-pong
; ---------------------------------------------------------------------------
mp_handle_tick_reply:
    ; Reply payload starts at mp_mail_rx + 9:
    ; [0] flags, [1] order, [2] pat, [3] row, [4] tick, [5] speed, [6] bpm,
    ; [7..10] master_ticks (u32), [11] ch_action_mask, [12..47] 4*9 ch states
    LD A,(mp_mail_rx+9)
    LD B,A
    AND 1
    LD (mod_playing),A
    LD A,B
    RRCA
    AND 1
    LD (mod_looped),A
    LD A,B
    RRCA
    RRCA
    AND 1
    LD (mod_mix_mode),A
    LD A,(mp_mail_rx+10)
    LD (mod_order),A
    LD A,(mp_mail_rx+11)
    LD (mod_pat),A
    LD A,(mp_mail_rx+12)
    LD (mod_row),A
    LD A,(mp_mail_rx+13)
    LD (mod_tick),A
    LD A,(mp_mail_rx+14)
    LD (mod_speed),A
    LD A,(mp_mail_rx+15)
    LD (mod_bpm),A
    ; Advance mod_deadline += master_ticks (u32 at mp_mail_rx+16..19)
    LD HL,(mod_deadline)
    LD DE,(mp_mail_rx+16)
    ADD HL,DE
    LD (mod_deadline),HL
    LD HL,(mod_deadline+2)
    LD DE,(mp_mail_rx+18)
    ADC HL,DE
    LD (mod_deadline+2),HL
    ; Branch on mix_mode
    LD A,(mod_mix_mode)
    OR A
    JP NZ,mp_apply_mix

mp_apply_hw4:
    ; Apply 4 hardware channels from mp_mail_rx+20 (mask) & mp_mail_rx+21 (4*9 bytes)
    LD A,(mp_mail_rx+20)
    LD (mp_act_mask),A
    LD IX,mp_mail_rx+21
    XOR A
    LD (mp_cur_ch),A
mah_loop:
    ; Update UI meters
    LD A,(mp_cur_ch)
    LD E,A
    LD D,0
    LD HL,mod_ch_vol
    ADD HL,DE
    LD A,(IX+7)               ; active
    OR A
    JR Z,mah_v0
    LD A,(IX+6)               ; out_vol
mah_v0:
    LD (HL),A
    LD HL,mod_ch_note
    ADD HL,DE
    LD A,(IX+8)               ; note
    LD (HL),A
    ; Extract 2-bit action for this channel
    LD A,(mp_act_mask)
    AND 3
    OR A
    JR Z,mah_next
    CP 1
    JR Z,mah_stop
    CP 2
    JR Z,mah_set
    ; Action == 3: X3 START
    CALL mp_x3_do_start
    JR mah_next
mah_stop:
    LD A,(mp_cur_ch)
    CALL mp_x3_stop_ch
    JR mah_next
mah_set:
    LD A,(mp_cur_ch)
    LD L,(IX+4)               ; out_period
    LD H,(IX+5)
    LD E,(IX+6)               ; out_vol
    CALL mp_x3_set_ch
mah_next:
    LD A,(mp_act_mask)
    RRCA
    RRCA
    LD (mp_act_mask),A
    LD DE,9
    ADD IX,DE
    LD A,(mp_cur_ch)
    INC A
    LD (mp_cur_ch),A
    CP 4
    JR C,mah_loop
    RET

; Emit X3 START for channel (mp_cur_ch) using IX (9-byte reply entry) + mod_insts
mp_x3_do_start:
    LD A,(IX+0)               ; inst (1..31)
    AND 31
    RET Z
    CALL mp_inst_ptr          ; HL = mod_insts + inst * 48
    ; Read inst page, offset, len, loop_start, loop_len
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = base X3 page
    INC HL
    LD (mp_st_page),DE
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = base offset in page
    INC HL
    LD (mp_st_off),DE
    ; Copy len(4), lp_start(4), lp_len(4)
    LD DE,mp_st_len
    LD BC,12
    LDIR
    ; Check start_off (IX+1..3) for 9xx sample offset
    LD A,(IX+1)
    OR (IX+2)
    OR (IX+3)
    JP Z,mxs_no_off
    ; Apply 24-bit start_off if start_off < len
    LD L,(IX+1)
    LD H,(IX+2)
    LD E,(IX+3)
    LD D,0
    ; Compare E:HL vs mp_st_len (u32)
    LD A,(mp_st_len+3)
    OR A
    JR NZ,mxs_off_ok
    LD A,(mp_st_len+2)
    CP E
    JP C,mxs_no_off           ; start_off > len -> clamp/ignore
    JR NZ,mxs_off_ok
    PUSH HL
    LD BC,(mp_st_len)
    OR A
    SBC HL,BC
    POP HL
    JP NC,mxs_no_off
mxs_off_ok:
    ; Subtract start_off from mp_st_len
    PUSH HL
    PUSH DE
    LD BC,(mp_st_len)
    LD A,C
    SUB L
    LD (mp_st_len),A
    LD A,B
    SBC A,H
    LD (mp_st_len+1),A
    LD A,(mp_st_len+2)
    SBC A,E
    LD (mp_st_len+2),A
    LD A,(mp_st_len+3)
    SBC A,0
    LD (mp_st_len+3),A
    ; Adjust loop_start if loop_len != 0
    PUSH HL
    LD HL,mp_st_lpl
    LD A,(HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    POP HL
    JR Z,mxs_off_addr
    ; If loop_start >= start_off -> loop_start -= start_off; else disable loop
    LD BC,(mp_st_lps)
    LD A,C
    SUB L
    LD C,A
    LD A,B
    SBC A,H
    LD B,A
    LD A,(mp_st_lps+2)
    SBC A,E
    JR NC,mxs_lps_ok
    XOR A
    LD (mp_st_lpl),A
    LD (mp_st_lpl+1),A
    LD (mp_st_lpl+2),A
    LD (mp_st_lpl+3),A
    JR mxs_off_addr
mxs_lps_ok:
    LD (mp_st_lps),BC
    LD (mp_st_lps+2),A
mxs_off_addr:
    POP DE
    POP HL
    ; Advance mp_st_page / mp_st_off by E:HL
    LD BC,(mp_st_off)
    ADD HL,BC
    JR NC,mxs_oa_nc
    INC E
mxs_oa_nc:
    ; pages_add = (E << 2) + (H >> 6)
    LD A,H
    RLCA
    RLCA
    AND 3
    LD B,A
    LD A,E
    ADD A,A
    ADD A,A
    ADD A,B
    LD E,A
    LD D,0
    LD A,H
    AND 0x3F
    LD H,A
    LD (mp_st_off),HL
    LD HL,(mp_st_page)
    ADD HL,DE
    LD (mp_st_page),HL
mxs_no_off:
    ; Ensure len > 0
    LD HL,mp_st_len
    LD A,(HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    RET Z
    ; Fill mp_x3_start_frm (32 bytes)
    LD A,(mp_cur_ch)
    LD (mp_x3_start_frm+8),A
    LD HL,(mp_st_page)
    LD (mp_x3_start_frm+10),HL
    LD HL,(mp_st_off)
    LD (mp_x3_start_frm+12),HL
    LD HL,mp_st_len
    LD DE,mp_x3_start_frm+14
    LD BC,12
    LDIR
    LD L,(IX+4)
    LD H,(IX+5)
    LD (mp_x3_start_frm+26),HL
    LD A,(IX+6)
    LD (mp_x3_start_frm+28),A
    LD HL,mp_x3_start_frm
    LD D,32
    JP mp_x3_tx

; ---------------------------------------------------------------------------
; >4-channel stereo mix output: COPY SIDE_MIX_L/R from Side-Z80 into X3
; ping-pong pages 958 (L) / 959 (R), and X3 START ch 0 (L) & ch 1 (R).
; ---------------------------------------------------------------------------
mp_apply_mix:
    LD HL,(mp_mail_rx+21)     ; SV_MIX_COUNT (173..1000)
    LD A,H
    OR L
    RET Z
    ; Copy count + 8 guard bytes from SIDE_MIX_L and SIDE_MIX_R
    LD DE,8
    ADD HL,DE
    LD (mp_mix_bytes),HL
    ; Toggle ping-pong buffer offset (0x0000 vs 0x2000)
    LD A,(mod_pingpong)
    XOR 1
    LD (mod_pingpong),A
    LD HL,0x0000
    OR A
    JR Z,mam_pp0
    LD HL,0x2000
mam_pp0:
    LD (mp_pp_off),HL
    ; COPY SIDE_MIX_L -> mp_mix_buf -> X3 page 958 + mp_pp_off
    LD HL,mp_mix_buf
    LD DE,SIDE_MIX_L
    LD BC,(mp_mix_bytes)
    CALL mod_read_mem
    OR A
    RET NZ
    LD DE,MP_X3_MIXL_PG
    LD HL,(mp_pp_off)
    LD IX,mp_mix_buf
    LD BC,(mp_mix_bytes)
    CALL mod_x3_write
    ; COPY SIDE_MIX_R -> mp_mix_buf -> X3 page 959 + mp_pp_off
    LD HL,mp_mix_buf
    LD DE,SIDE_MIX_R
    LD BC,(mp_mix_bytes)
    CALL mod_read_mem
    OR A
    RET NZ
    LD DE,MP_X3_MIXR_PG
    LD HL,(mp_pp_off)
    LD IX,mp_mix_buf
    LD BC,(mp_mix_bytes)
    CALL mod_x3_write
    ; Issue X3 START on Ch 0 (Left) and Ch 1 (Right), period 200, vol 64, one-shot
    XOR A
    LD (mp_x3_start_frm+8),A  ; ch 0 (Left)
    LD HL,MP_X3_MIXL_PG
    LD (mp_x3_start_frm+10),HL
    LD HL,(mp_pp_off)
    LD (mp_x3_start_frm+12),HL
    LD HL,(mp_mix_bytes)
    LD (mp_x3_start_frm+14),HL
    XOR A
    LD (mp_x3_start_frm+16),A
    LD (mp_x3_start_frm+17),A
    ; loop_start = 0, loop_len = 0
    LD HL,mp_x3_start_frm+18
    LD B,8
mam_z0:
    LD (HL),A
    INC HL
    DJNZ mam_z0
    LD HL,MP_MIX_PERIOD
    LD (mp_x3_start_frm+26),HL
    LD A,64
    LD (mp_x3_start_frm+28),A
    LD HL,mp_x3_start_frm
    LD D,32
    CALL mp_x3_tx
    ; Now Ch 1 (Right)
    LD A,1
    LD (mp_x3_start_frm+8),A
    LD HL,MP_X3_MIXR_PG
    LD (mp_x3_start_frm+10),HL
    LD HL,mp_x3_start_frm
    LD D,32
    JP mp_x3_tx

; ---------------------------------------------------------------------------
; X3 low-level helpers
; ---------------------------------------------------------------------------
mod_x3_stop_all:
    XOR A
    CALL mp_x3_stop_ch
    LD A,1
    CALL mp_x3_stop_ch
    LD A,2
    CALL mp_x3_stop_ch
    LD A,3
    JP mp_x3_stop_ch

mp_x3_stop_ch:
    LD (mp_x3_stop_frm+8),A
    LD HL,mp_x3_stop_frm
    LD D,12
    JP mp_x3_tx

; A = ch, HL = period, E = vol
mp_x3_set_ch:
    LD (mp_x3_set_frm+8),A
    LD (mp_x3_set_frm+10),HL
    LD A,E
    LD (mp_x3_set_frm+12),A
    LD HL,mp_x3_set_frm
    LD D,16
    JP mp_x3_tx

; Query X3 channel 0 and store low 32 bits of ObservedTick into mp_now_tick
mp_x3_query_tick:
    LD BC,MP_X3_CTRL
    LD A,1
    OUT (C),A
    LD HL,mp_x3_qry_frm
    LD D,12
    LD BC,MP_X3_DATA
mxq_out:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,mxq_out
    LD BC,MP_X3_CTRL
    LD A,2
    OUT (C),A
    ; Read first 36 bytes of 48-byte reply (bytes 32..35 = ObservedTick lo32)
    LD BC,MP_X3_DATA
    LD D,32
mxq_skip:
    IN A,(C)
    DEC D
    JR NZ,mxq_skip
    LD HL,mp_now_tick
    LD D,4
mxq_tick:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,mxq_tick
    LD BC,MP_X3_CTRL
    LD A,3                    ; release/ack
    OUT (C),A
    RET

; Send D-byte X3 command frame at HL and release receipt
mp_x3_tx:
    LD BC,MP_X3_CTRL
    LD A,1
    OUT (C),A
    LD BC,MP_X3_DATA
mxt_lp:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,mxt_lp
    LD BC,MP_X3_CTRL
    LD A,2
    OUT (C),A
    LD A,3
    OUT (C),A
    RET

; ---------------------------------------------------------------------------
; X0 Root Controller & Mailbox low-level helpers
; ---------------------------------------------------------------------------
mp_sel_root:
    LD BC,MP_X0_SELLO
    XOR A
    OUT (C),A
    LD BC,MP_X0_SELHI
    OUT (C),A
    RET

mp_sel_unit:
    LD BC,MP_X0_SELLO
    LD A,(mod_unit)
    OUT (C),A
    LD BC,MP_X0_SELHI
    XOR A
    OUT (C),A
    RET

mp_hdr_zero_epochs:
    LD HL,mp_x0_hdr+16
    LD B,24
    XOR A
mhz_lp:
    LD (HL),A
    INC HL
    DJNZ mhz_lp
    RET

mp_hdr_root_epochs:
    CALL mp_hdr_zero_epochs
    LD A,1
    LD (mp_x0_hdr+16),A
    LD (mp_x0_hdr+24),A
    LD (mp_x0_hdr+32),A
    RET

mp_hdr_unit_epochs:
    LD HL,mp_unit_epochs
    LD DE,mp_x0_hdr+16
    LD BC,24
    LDIR
    RET

; Begin X0 request: A = opcode, HL = payload length (u16)
mp_x0_begin:
    LD (mp_x0_hdr+1),A
    LD (mp_x0_hdr+4),HL
    XOR A
    LD (mp_x0_hdr+6),A
    LD (mp_x0_hdr+7),A
    ; Increment 32-bit request id (always non-zero)
    LD HL,(mp_req_id)
    INC HL
    LD (mp_req_id),HL
    LD A,H
    OR L
    JR NZ,mxb_idok
    LD HL,(mp_req_id+2)
    INC HL
    LD (mp_req_id+2),HL
mxb_idok:
    LD HL,(mp_req_id)
    LD (mp_x0_hdr+8),HL
    LD HL,(mp_req_id+2)
    LD (mp_x0_hdr+10),HL
    ; Begin frame on X0
    LD BC,MP_X0_CTRL
    LD A,1
    OUT (C),A
    ; Write 40-byte header
    LD HL,mp_x0_hdr
    LD DE,40
    JP mp_x0_write_bytes

; Write DE bytes from HL to MP_X0_DATA
mp_x0_write_bytes:
    LD A,D
    OR E
    RET Z
    LD BC,MP_X0_DATA
mxwb_lp:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,mxwb_lp
    RET

; Commit X0 request, wait for response, read 40-byte response header into mp_x0_resp,
; and ACK response. Returns A = response result byte (0 = Accepted).
mp_x0_commit:
    CALL mp_x0_commit_keep
    PUSH AF
    CALL mp_x0_ack_resp
    POP AF
    RET

; Commit X0 request, wait for response, read 40-byte header into mp_x0_resp,
; leaving cursor at payload byte 0. Caller MUST call mp_x0_ack_resp!
mp_x0_commit_keep:
    LD BC,MP_X0_CTRL
    LD A,2
    OUT (C),A
    LD BC,MP_X0_STAT
mxck_wait:
    IN A,(C)
    BIT 1,A                   ; bit 1 = response ready!
    JR Z,mxck_wait
    ; Read 40-byte response header
    LD HL,mp_x0_resp
    LD D,40
    LD BC,MP_X0_DATA
mxck_rh:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,mxck_rh
    LD A,(mp_x0_resp+1)       ; result code (0 = Accepted)
    RET

mp_x0_ack_resp:
    LD BC,MP_X0_CTRL
    LD A,5
    OUT (C),A
    RET

mp_save_epochs:
    LD HL,mp_x0_resp+16
    LD DE,mp_unit_epochs
    LD BC,24
    LDIR
    RET

; Prepare 73-byte mailbox TX frame with fresh non-zero 8-byte reqId & zeroed payload
mp_prep_mail:
    LD HL,mp_mail_tx
    LD DE,mp_mail_tx+1
    LD BC,72
    LD (HL),0
    LDIR
    LD HL,(mp_mail_id)
    INC HL
    LD (mp_mail_id),HL
    LD A,H
    OR L
    JR NZ,mpm_idok
    LD HL,(mp_mail_id+2)
    INC HL
    LD (mp_mail_id+2),HL
mpm_idok:
    LD HL,(mp_mail_id)
    LD (mp_mail_tx+1),HL
    LD HL,(mp_mail_id+2)
    LD (mp_mail_tx+3),HL
    RET

; Send 73-byte mp_mail_tx via op 11 (MAIL SEND)
mp_mail_send:
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,11                   ; MAIL SEND
    LD HL,73
    CALL mp_x0_begin
    LD HL,mp_mail_tx
    LD DE,73
    CALL mp_x0_write_bytes
    JP mp_x0_commit

; Non-blocking MAIL READ (op 12): returns A=0 + fills mp_mail_rx (73 bytes) if ready
mp_mail_try_read:
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,12                   ; MAIL READ
    LD HL,0
    CALL mp_x0_begin
    CALL mp_x0_commit_keep
    OR A
    JR Z,mmtr_got
    PUSH AF
    CALL mp_x0_ack_resp
    POP AF
    RET
mmtr_got:
    LD HL,mp_mail_rx
    LD D,73
    LD BC,MP_X0_DATA
mmtr_lp:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,mmtr_lp
    CALL mp_x0_ack_resp
    XOR A
    RET

; MAIL ACK (op 13) using 8-byte reqId from mp_mail_rx+1..+8
mp_mail_ack:
    CALL mp_sel_unit
    CALL mp_hdr_unit_epochs
    LD A,13                   ; MAIL ACK
    LD HL,8
    CALL mp_x0_begin
    LD HL,mp_mail_rx+1
    LD DE,8
    CALL mp_x0_write_bytes
    JP mp_x0_commit

; Synchronous mailbox RPC: send mp_mail_tx, wait for reply, ack it. Returns A=0 on success.
mp_mail_rpc:
    CALL mp_mail_send
    OR A
    RET NZ
mmr_wait:
    CALL mp_mail_try_read
    OR A
    JR NZ,mmr_wait
    CALL mp_mail_ack
    XOR A
    RET

; Drain any pending async tick reply before issuing a synchronous control command
mp_drain_reply:
    LD A,(mod_inflight)
    OR A
    RET Z
mdr_lp:
    CALL mp_mail_try_read
    OR A
    JR NZ,mdr_lp
    CALL mp_mail_ack
    XOR A
    LD (mod_inflight),A
    JP mp_handle_tick_reply

; Parse MS_CMD_GET_INFO / INIT / PLAY reply into mod_* fields
mp_parse_info:
    LD A,(mp_mail_rx+9)
    LD B,A
    AND 1
    LD (mod_playing),A
    LD A,B
    RRCA
    AND 1
    LD (mod_looped),A
    LD A,B
    RRCA
    RRCA
    AND 1
    LD (mod_mix_mode),A
    LD A,(mp_mail_rx+10)
    LD (mod_order),A
    LD A,(mp_mail_rx+11)
    LD (mod_pat),A
    LD A,(mp_mail_rx+12)
    LD (mod_row),A
    LD A,(mp_mail_rx+13)
    LD (mod_tick),A
    LD A,(mp_mail_rx+14)
    LD (mod_speed),A
    LD A,(mp_mail_rx+15)
    LD (mod_bpm),A
    XOR A
    RET

; A = inst (0..31) -> HL = mod_insts + A * 48
mp_inst_ptr:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                 ; * 16
    LD D,H
    LD E,L
    ADD HL,HL                 ; * 32
    ADD HL,DE                 ; * 48
    LD DE,mod_insts
    ADD HL,DE
    RET

; ---------------------------------------------------------------------------
; Data & state buffers
; ---------------------------------------------------------------------------
mod_unit:       DB 16
mod_present:    DB 0
mod_playing:    DB 0
mod_inflight:   DB 0
mod_looped:     DB 0
mod_mix_mode:   DB 0
mod_pingpong:   DB 0
mod_order:      DB 0
mod_pat:        DB 0
mod_row:        DB 0
mod_tick:       DB 0
mod_speed:      DB 6
mod_bpm:        DB 125
mod_tick_count: DW 0
mod_deadline:   DS 4,0
mod_ch_vol:     DS 4,0
mod_ch_note:    DS 4,0

mp_now_tick:    DS 4,0
mp_req_id:      DW 1,0
mp_mail_id:     DW 1,0
mp_unit_epochs: DS 24,0
mp_chunk_len:   DW 0
mp_tmp_page:    DW 0
mp_tmp_off:     DW 0
mp_tmp_rem:     DW 0
mp_act_mask:    DB 0
mp_cur_ch:      DB 0
mp_st_page:     DW 0
mp_st_off:      DW 0
mp_st_len:      DS 4,0
mp_st_lps:      DS 4,0
mp_st_lpl:      DS 4,0
mp_mix_bytes:   DW 0
mp_pp_off:      DW 0

mp_x0_hdr:      DB 1,0,0,0, 0,0,0,0, 0,0,0,0,0,0,0,0
                DS 24,0
mp_x0_resp:     DS 40,0
mp_mail_tx:     DS 73,0
mp_mail_rx:     DS 73,0

mp_x3_start_frm:
                DB 1,1,24,0, 0,0,0,0
                DB 0,0, 0,0, 0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0
                DW 428
                DB 64,0,0,0
mp_x3_stop_frm: DB 1,2,4,0,  0,0,0,0,  0,0,0,0
mp_x3_set_frm:  DB 1,3,8,0,  0,0,0,0,  0,0, 0,0, 0,0,0,0
mp_x3_qry_frm:  DB 1,4,4,0,  0,0,0,0,  0,0,0,0

; Song metadata mirrors (patterns live in Side-Z80 RAM at SIDE_PATS!)
mod_title:      DS 24,0
mod_hdr:        DS 64,0
mod_orders:     DS 128,0
mod_insts:      DS 1536,0
mod_inst_names: DS 704,0
mp_mix_buf:     DS 1024,0

; Embedded Side-Z80 job binary
ms_job_start:
    INCLUDE "modside.asm"
ms_job_end:
