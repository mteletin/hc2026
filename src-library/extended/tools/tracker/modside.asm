; ===========================================================================
; modside.asm -- HC2000 Side-Z80 ProTracker/FastTracker sequencer & mixer
;
; What it is:  the side-Z80 compute job (default compute unit 16) that runs
;              all tracker sequencing (CIA BPM timing, ProTracker .MOD and
;              FastTracker .XM effects, XM volume column and envelopes) and
;              multi-channel (>4 ch) stereo software mixing off the main CPU.
;              Used by both TRACKER.COM and games via modplay.inc.
; Runs on:     X0 compute unit 1..16 (64 KiB private RAM + hardware math
;              ports 0x13..0xB3 + level store window port 0x57 for >4ch
;              sample reads). Assembled with PHASE 0 so modplay.inc can embed
;              it directly or tests can assemble it standalone.
; Provenance:  house code (hc2000-emu), hc2000-tracker.
; ===========================================================================

MS_MBOX_CTRL  EQU 0x74FD
MS_MBOX_DATA  EQU 0x75FD
MS_FRAME_LEN  EQU 73
MS_WIN2_PORT  EQU 0x57        ; slot 2 (0x8000..0xBFFF) level-store window
MS_MATH_XLO   EQU 0x13
MS_MATH_XHI   EQU 0x33
MS_MATH_MULU  EQU 0x53
MS_MATH_MULS  EQU 0x73
MS_MATH_DIVU  EQU 0x93
MS_MATH_RESLO EQU 0xFFFC
MS_MATH_RESHI EQU 0xFFFE

; Fixed memory layout in compute unit's 64 KiB RAM (all loadable areas < 0xC000 for op 4):
SIDE_HDR      EQU 0x1800      ; 64 bytes: song header
SIDE_ORDERS   EQU 0x1840      ; 128 bytes: order table
SIDE_INSTS    EQU 0x18C0      ; 32 * 48 = 1536 bytes: instrument descriptors
SIDE_CH       EQU 0x1F00      ; 8 * 64 = 512 bytes: channel runtime states
SIDE_VARS     EQU 0x2100      ; global state + mailbox RX/TX buffers
SIDE_PATS     EQU 0x2400      ; 39 KiB (0x2400..0xBFFF): canonical pattern cells
SIDE_MIX_L    EQU 0xF000      ; 1024 bytes: left stereo mix output (>4ch)
SIDE_MIX_R    EQU 0xF400      ; 1024 bytes: right stereo mix output (>4ch)
SIDE_STACK    EQU 0xFFF0      ; stack top (below 0xFFF8..0xFFFF math window)

; Header field offsets (from SIDE_HDR):
SH_NUM_CH     EQU 0           ; 1..8
SH_SONG_LEN   EQU 1           ; 1..128
SH_RESTART    EQU 2           ; 0..127
SH_INIT_SPD   EQU 3           ; 1..31
SH_INIT_BPM   EQU 4           ; 32..255
SH_FLAGS      EQU 5           ; bit0=XM, bit1=linear, bit2=mix_mode (>4ch)
SH_NUM_PATS   EQU 6           ; 1..35
SH_NUM_INSTS  EQU 7           ; 1..31

; Instrument descriptor offsets (48 bytes each, index 1..31 at SIDE_INSTS + i*48):
SI_PAGE       EQU 0           ; u16 X3 page (896..955; store page = page - 896)
SI_OFFSET     EQU 2           ; u16 offset in page (0..16383)
SI_LEN        EQU 4           ; u32 length in bytes (0..131070)
SI_LP_START   EQU 8           ; u32 loop start in bytes
SI_LP_LEN     EQU 12          ; u32 loop length in bytes (0 = no loop)
SI_VOL        EQU 16          ; u8 default volume (0..64)
SI_FINETUNE   EQU 17          ; s8 finetune (-8..+7 MOD, -128..+127 XM)
SI_REL_NOTE   EQU 18          ; s8 relative note (XM)
SI_PAN        EQU 19          ; u8 panning (0..255)
SI_ENV_FLAGS  EQU 20          ; u8 bit0=on, bit1=sustain, bit2=loop
SI_ENV_NPTS   EQU 21          ; u8 number of envelope points (0..6)
SI_ENV_SUS    EQU 22          ; u8 sustain point index
SI_ENV_LP_S   EQU 23          ; u8 loop start point index
SI_ENV_LP_E   EQU 24          ; u8 loop end point index
SI_FADEOUT    EQU 25          ; u8 fadeout step per tick (0..64)
SI_ENV_PTS    EQU 26          ; 6 * 3 bytes: (u16 tick, u8 val 0..64)

; Channel runtime state offsets (64 bytes each, at SIDE_CH + ch*64):
SC_ACTIVE     EQU 0           ; u8 0=off, 1=playing
SC_INST       EQU 1           ; u8 current instrument (1..31)
SC_PERIOD     EQU 2           ; u16 base period (Amiga 124..3424)
SC_TARGET     EQU 4           ; u16 tone-porta target period
SC_OUT_PER    EQU 6           ; u16 output period after arp/vib
SC_VOL        EQU 8           ; u8 base volume (0..64)
SC_OUT_VOL    EQU 9           ; u8 output volume after tremolo/envelope
SC_PAN        EQU 10          ; u8 panning (0..255)
SC_NOTE       EQU 11          ; u8 last note index (1..96)
SC_EFF        EQU 12          ; u8 current effect
SC_PARAM      EQU 13          ; u8 current effect param
SC_VOLCOL     EQU 14          ; u8 current XM volume column
SC_PORTA_SPD  EQU 15          ; u8 memory for 3xx
SC_VIB_PARAM  EQU 16          ; u8 memory for 4xy
SC_VIB_POS    EQU 17          ; u8 vibrato phase (0..63)
SC_TREM_PARAM EQU 18          ; u8 memory for 7xy
SC_TREM_POS   EQU 19          ; u8 tremolo phase (0..63)
SC_SMP_OFF    EQU 20          ; u8 memory for 9xx
SC_ACTION     EQU 21          ; u8 0=none, 1=STOP, 2=SET, 3=START
SC_START_OFF  EQU 22          ; u24 sample byte offset for START
SC_KEY_OFF    EQU 25          ; u8 0=held, 1=released
SC_ENV_TICK   EQU 26          ; u16 envelope tick counter
SC_FADE_VOL   EQU 28          ; u16 fadeout scale (0..256)
SC_MUTED      EQU 30          ; u8 0=audible, 1=muted
SC_DELAY_T    EQU 31          ; u8 EDx delay tick countdown (0=none)
SC_MIX_POS    EQU 32          ; u32 integer byte pos in sample
SC_MIX_FRAC   EQU 36          ; u16 12-bit frac (0..4095)
SC_MIX_STEP   EQU 38          ; u16 Q4.12 step = 819200 / out_period
SC_MIX_PAGE   EQU 40          ; u16 store page
SC_MIX_OFF    EQU 42          ; u16 in-page offset
SC_MIX_LEN    EQU 44          ; u32 length
SC_MIX_LPS    EQU 48          ; u32 loop start
SC_MIX_LPL    EQU 52          ; u32 loop length
SC_DLY_NOTE   EQU 56          ; u8 delayed cell note
SC_DLY_INST   EQU 57          ; u8 delayed cell inst
SC_DLY_VCOL   EQU 58          ; u8 delayed cell volcol
SC_PLOOP_ROW  EQU 59          ; u8 E6x loop start row
SC_PLOOP_CNT  EQU 60          ; u8 E6x loop remaining count
SC_LAST_PER   EQU 61          ; u16 last emitted period (for dirty check)
SC_LAST_VOL   EQU 63          ; u8 last emitted volume (0xFF = none)

; Mailbox commands (RX payload byte 0):
MS_CMD_INIT     EQU 1         ; reset song state from SIDE_HDR
MS_CMD_PLAY     EQU 2         ; [1]=mode(0=song,1=pat), [2]=order, [3]=row
MS_CMD_STOP     EQU 3         ; stop playback
MS_CMD_TICK     EQU 4         ; advance one tick (+ mix if >4ch)
MS_CMD_SET_CELL EQU 5         ; [1]=pat,[2]=row,[3]=ch,[4..8]=5-byte cell
MS_CMD_SET_ORD  EQU 6         ; [1]=sub(0=ord,1=len,2=rst,3=spd,4=bpm),[2]=a,[3]=b
MS_CMD_SET_INST EQU 7         ; [1]=inst,[2]=off_in_desc,[3]=count,[4..]=bytes
MS_CMD_AUDITION EQU 8         ; [1]=ch,[2]=note,[3]=inst,[4]=vol
MS_CMD_SET_MUTE EQU 9         ; [1]=mute_bitmask (bit i = ch i muted)
MS_CMD_GET_INFO EQU 10        ; query current status & channel meters

; Global variables at SIDE_VARS (0x38C0):
SV_PLAYING    EQU SIDE_VARS + 0
SV_PLAY_MODE  EQU SIDE_VARS + 1
SV_LOOPED     EQU SIDE_VARS + 2
SV_ORDER      EQU SIDE_VARS + 3
SV_PAT        EQU SIDE_VARS + 4
SV_ROW        EQU SIDE_VARS + 5
SV_TICK       EQU SIDE_VARS + 6
SV_SPEED      EQU SIDE_VARS + 7
SV_BPM        EQU SIDE_VARS + 8
SV_JUMP_FLAG  EQU SIDE_VARS + 9
SV_JUMP_ORD   EQU SIDE_VARS + 10
SV_BRK_FLAG   EQU SIDE_VARS + 11
SV_BRK_ROW    EQU SIDE_VARS + 12
SV_PAT_DELAY  EQU SIDE_VARS + 13
SV_TICK_MLO   EQU SIDE_VARS + 14  ; u16 master ticks/tick low
SV_TICK_MHI   EQU SIDE_VARS + 16  ; u16 master ticks/tick high
SV_MIX_COUNT  EQU SIDE_VARS + 18  ; u16 samples per tick in mix mode
SV_CUR_CH     EQU SIDE_VARS + 20  ; loop counter
SV_PAT_ROW_SZ EQU SIDE_VARS + 21  ; u16 bytes per row = num_ch * 5
SV_PAT_SZ     EQU SIDE_VARS + 23  ; u16 bytes per pattern = num_ch * 320
SV_TMP0       EQU SIDE_VARS + 25
SV_TMP1       EQU SIDE_VARS + 27
SV_TMP2       EQU SIDE_VARS + 29
SV_TMP3       EQU SIDE_VARS + 31
SV_MIX_I      EQU SIDE_VARS + 33
SV_MIX_GAIN_L EQU SIDE_VARS + 35
SV_MIX_GAIN_R EQU SIDE_VARS + 36
SV_MIX_ACCL   EQU SIDE_VARS + 37
SV_MIX_ACCR   EQU SIDE_VARS + 39
SV_RX         EQU SIDE_VARS + 64  ; 73 bytes
SV_TX         EQU SIDE_VARS + 144 ; 73 bytes

    PHASE 0

ms_entry:
    LD SP,SIDE_STACK
    CALL ms_reset_all

ms_loop:
    LD BC,MS_MBOX_CTRL
    IN A,(C)
    AND 1
    JR NZ,ms_got_mail
    LD A,6                    ; WAIT for mail
    OUT (C),A
    JR ms_loop

ms_got_mail:
    LD A,4                    ; rewind inbox
    OUT (C),A
    LD HL,SV_RX
    LD D,MS_FRAME_LEN
    LD BC,MS_MBOX_DATA
ms_rx_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,ms_rx_loop
    LD BC,MS_MBOX_CTRL
    LD A,5                    ; release inbox
    OUT (C),A

    ; Copy 8-byte request id from SV_RX+1..+8 to SV_TX+1..+8
    LD HL,SV_RX+1
    LD DE,SV_TX+1
    LD BC,8
    LDIR
    ; Zero TX payload (64 bytes)
    LD HL,SV_TX+9
    LD DE,SV_TX+10
    LD BC,63
    LD (HL),0
    LDIR

    LD A,(SV_RX+9)            ; command byte
    CP MS_CMD_INIT
    JP Z,ms_do_init
    CP MS_CMD_PLAY
    JP Z,ms_do_play
    CP MS_CMD_STOP
    JP Z,ms_do_stop
    CP MS_CMD_TICK
    JP Z,ms_do_tick
    CP MS_CMD_SET_CELL
    JP Z,ms_do_set_cell
    CP MS_CMD_SET_ORD
    JP Z,ms_do_set_ord
    CP MS_CMD_SET_INST
    JP Z,ms_do_set_inst
    CP MS_CMD_AUDITION
    JP Z,ms_do_audition
    CP MS_CMD_SET_MUTE
    JP Z,ms_do_set_mute
    CP MS_CMD_GET_INFO
    JP Z,ms_do_get_info
    ; Unknown command: return 1 byte = 0xFF
    LD A,1
    LD (SV_TX),A
    LD A,0xFF
    LD (SV_TX+9),A
    JP ms_send_reply

ms_send_reply:
    LD BC,MS_MBOX_CTRL
ms_wait_out:
    IN A,(C)
    BIT 1,A
    JR Z,ms_wait_out
    LD A,1                    ; begin reply
    OUT (C),A
    LD HL,SV_TX
    LD D,MS_FRAME_LEN
    LD BC,MS_MBOX_DATA
ms_tx_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,ms_tx_loop
    LD BC,MS_MBOX_CTRL
    LD A,2                    ; commit reply
    OUT (C),A
    JP ms_loop

; ---------------------------------------------------------------------------
; Reset & initialization helpers
; ---------------------------------------------------------------------------
ms_reset_all:
    LD HL,SV_PLAYING
    LD DE,SV_PLAYING+1
    LD BC,47
    LD (HL),0
    LDIR
    CALL ms_clear_channels
    LD A,(SIDE_HDR+SH_NUM_CH)
    OR A
    JR NZ,ms_ra_chok
    LD A,4
    LD (SIDE_HDR+SH_NUM_CH),A
ms_ra_chok:
    CP 9
    JR C,ms_ra_chok2
    LD A,8
    LD (SIDE_HDR+SH_NUM_CH),A
ms_ra_chok2:
    ; Set mix_mode flag (bit 2) iff num_ch > 4
    LD B,A
    LD A,(SIDE_HDR+SH_FLAGS)
    RES 2,A
    LD C,A
    LD A,B
    CP 5
    JR C,ms_ra_nomix
    SET 2,C
ms_ra_nomix:
    LD A,C
    LD (SIDE_HDR+SH_FLAGS),A
    ; SV_PAT_ROW_SZ = num_ch * 5
    LD L,B
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD (SV_PAT_ROW_SZ),HL
    ; SV_PAT_SZ = row_sz * 64
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD (SV_PAT_SZ),HL
    ; Speed & BPM defaults
    LD A,(SIDE_HDR+SH_INIT_SPD)
    OR A
    JR NZ,ms_ra_spdok
    LD A,6
ms_ra_spdok:
    LD (SV_SPEED),A
    LD A,(SIDE_HDR+SH_INIT_BPM)
    CP 32
    JR NC,ms_ra_bpmok
    LD A,125
ms_ra_bpmok:
    LD (SV_BPM),A
    CALL ms_update_bpm_timing
    RET

ms_clear_channels:
    LD HL,SIDE_CH
    LD DE,SIDE_CH+1
    LD BC,511
    LD (HL),0
    LDIR
    ; Default Amiga panning (L,R,R,L,L,R,R,L) and SC_LAST_VOL = 0xFF
    LD IX,SIDE_CH
    LD B,0
ms_cc_loop:
    LD A,B
    AND 3
    LD C,0
    JR Z,ms_cc_pan
    CP 3
    JR Z,ms_cc_pan
    LD C,255
ms_cc_pan:
    LD (IX+SC_PAN),C
    LD (IX+SC_LAST_VOL),0xFF
    LD DE,64
    ADD IX,DE
    INC B
    LD A,B
    CP 8
    JR NZ,ms_cc_loop
    RET

; Compute SV_TICK_MLO/MHI = 44,336,188 / BPM (exact master ticks per CIA tick)
; and SV_MIX_COUNT = 44,336 / BPM (exact mix samples at period 200 = 17,734.475 Hz).
; Uses hardware DIVU: 44,336,188 = 64 * 692,752 + 60.
; Since BPM >= 32, 692,752 / BPM <= 21,648 fits in u16!
ms_update_bpm_timing:
    LD A,(SV_BPM)
    CP 32
    JR NC,ms_ub_ok
    LD A,125
    LD (SV_BPM),A
ms_ub_ok:
    LD E,A
    LD D,0
    ; 692,752 = 0x000A9210 -> X_hi = 0x000A, X_lo = 0x9210
    LD B,0x92
    LD C,MS_MATH_XLO
    LD A,0x10
    OUT (C),A
    LD B,0x00
    LD C,MS_MATH_XHI
    LD A,0x0A
    OUT (C),A
    LD B,D
    LD C,MS_MATH_DIVU
    LD A,E
    OUT (C),A
    LD HL,(MS_MATH_RESLO)     ; q1 = 692752 / BPM
    LD (SV_TMP0),HL
    LD HL,(MS_MATH_RESHI)     ; r1 = 692752 % BPM
    ; r1 * 64 + 60
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD BC,60
    ADD HL,BC
    ; q2 = (r1 * 64 + 60) / BPM
    LD B,H
    LD C,MS_MATH_XLO
    LD A,L
    OUT (C),A
    LD B,0
    LD C,MS_MATH_XHI
    XOR A
    OUT (C),A
    LD B,D
    LD C,MS_MATH_DIVU
    LD A,E
    OUT (C),A
    LD BC,(MS_MATH_RESLO)     ; q2
    ; master_ticks = q1 * 64 + q2 (32-bit)
    LD HL,(SV_TMP0)
    LD DE,0
    LD B,6
ms_ub_shl:
    ADD HL,HL
    RL E
    RL D
    DJNZ ms_ub_shl
    ADD HL,BC
    JR NC,ms_ub_nc
    INC DE
ms_ub_nc:
    LD (SV_TICK_MLO),HL
    LD (SV_TICK_MHI),DE

    ; Mix samples per tick at period 200 (1000 master ticks/sample):
    ; SV_MIX_COUNT = (44,336 + BPM/2) / BPM (exact: 355 at 125 BPM, max 1000)
    LD A,(SV_BPM)
    LD E,A
    LD D,0
    SRL A                     ; BPM / 2
    LD L,A
    LD H,0
    LD BC,44336
    ADD HL,BC
    LD B,H
    LD C,MS_MATH_XLO
    LD A,L
    OUT (C),A
    LD B,0
    LD C,MS_MATH_XHI
    XOR A
    OUT (C),A
    LD B,D
    LD C,MS_MATH_DIVU
    LD A,E
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    ; Clamp SV_MIX_COUNT to 1000 max
    LD DE,1000
    OR A
    SBC HL,DE
    JR C,ms_ub_mok
    LD HL,1000
    JR ms_ub_mstore
ms_ub_mok:
    ADD HL,DE
ms_ub_mstore:
    LD (SV_MIX_COUNT),HL
    RET

; ---------------------------------------------------------------------------
; Command handlers
; ---------------------------------------------------------------------------
ms_do_init:
    CALL ms_reset_all
    JP ms_reply_info

ms_do_play:
    CALL ms_clear_channels
    LD A,(SIDE_HDR+SH_INIT_SPD)
    OR A
    JR NZ,ms_dp_s
    LD A,6
ms_dp_s:
    LD (SV_SPEED),A
    LD A,(SIDE_HDR+SH_INIT_BPM)
    CP 32
    JR NC,ms_dp_b
    LD A,125
ms_dp_b:
    LD (SV_BPM),A
    CALL ms_update_bpm_timing
    LD A,(SV_RX+10)           ; mode: 0=song, 1=pattern loop
    LD (SV_PLAY_MODE),A
    LD A,(SV_RX+11)           ; start order
    LD (SV_ORDER),A
    LD L,A
    LD H,0
    LD DE,SIDE_ORDERS
    ADD HL,DE
    LD A,(HL)
    LD (SV_PAT),A
    LD A,(SV_RX+12)           ; start row
    AND 63
    LD (SV_ROW),A
    LD A,0xFF                 ; first tick will roll over to tick 0 on start row!
    LD (SV_TICK),A
    XOR A
    LD (SV_LOOPED),A
    LD (SV_JUMP_FLAG),A
    LD (SV_BRK_FLAG),A
    LD (SV_PAT_DELAY),A
    LD A,1
    LD (SV_PLAYING),A
    JP ms_reply_info

ms_do_stop:
    XOR A
    LD (SV_PLAYING),A
    CALL ms_clear_channels
    JP ms_reply_info

ms_do_set_cell:
    ; [10]=pat, [11]=row, [12]=ch, [13..17]=5 bytes
    LD A,(SV_RX+10)           ; pat
    LD B,A
    LD A,(SV_RX+11)           ; row
    AND 63
    LD C,A
    LD A,(SV_RX+12)           ; ch
    CALL ms_cell_addr         ; HL = address in SIDE_PATS
    EX DE,HL
    LD HL,SV_RX+13
    LD BC,5
    LDIR
    JP ms_reply_info

ms_do_set_ord:
    ; [10]=sub: 0=order[a]=b, 1=song_len=a, 2=restart=a, 3=speed=a, 4=bpm=a, 5=num_pats=a
    LD A,(SV_RX+10)
    OR A
    JR NZ,ms_so_1
    LD A,(SV_RX+11)
    AND 127
    LD L,A
    LD H,0
    LD DE,SIDE_ORDERS
    ADD HL,DE
    LD A,(SV_RX+12)
    LD (HL),A
    JP ms_reply_info
ms_so_1:
    CP 1
    JR NZ,ms_so_2
    LD A,(SV_RX+11)
    LD (SIDE_HDR+SH_SONG_LEN),A
    JP ms_reply_info
ms_so_2:
    CP 2
    JR NZ,ms_so_3
    LD A,(SV_RX+11)
    LD (SIDE_HDR+SH_RESTART),A
    JP ms_reply_info
ms_so_3:
    CP 3
    JR NZ,ms_so_4
    LD A,(SV_RX+11)
    OR A
    JR Z,ms_so_done
    LD (SIDE_HDR+SH_INIT_SPD),A
    LD (SV_SPEED),A
    JP ms_reply_info
ms_so_4:
    CP 4
    JR NZ,ms_so_5
    LD A,(SV_RX+11)
    CP 32
    JR C,ms_so_done
    LD (SIDE_HDR+SH_INIT_BPM),A
    LD (SV_BPM),A
    CALL ms_update_bpm_timing
    JP ms_reply_info
ms_so_5:
    CP 5
    JR NZ,ms_so_done
    LD A,(SV_RX+11)
    LD (SIDE_HDR+SH_NUM_PATS),A
ms_so_done:
    JP ms_reply_info

ms_do_set_inst:
    ; [10]=inst(1..31), [11]=offset(0..47), [12]=count(1..48), [13..]=bytes
    LD A,(SV_RX+10)
    AND 31
    CALL ms_inst_addr         ; HL = SIDE_INSTS + inst*48
    LD A,(SV_RX+11)
    LD E,A
    LD D,0
    ADD HL,DE
    EX DE,HL
    LD A,(SV_RX+12)
    OR A
    JR Z,ms_si_done
    LD C,A
    LD B,0
    LD HL,SV_RX+13
    LDIR
ms_si_done:
    JP ms_reply_info

ms_do_set_mute:
    LD A,(SV_RX+10)
    LD E,A
    LD IX,SIDE_CH
    LD B,8
ms_sm_loop:
    LD A,E
    AND 1
    LD (IX+SC_MUTED),A
    SRL E
    LD HL,64
    PUSH DE
    EX DE,HL
    ADD IX,DE
    POP DE
    DJNZ ms_sm_loop
    JP ms_reply_info

ms_do_audition:
    ; [10]=ch(0..3), [11]=note(1..96), [12]=inst(1..31), [13]=vol(0..64 or 0xFF=default)
    LD A,(SV_RX+10)
    AND 3
    LD (SV_CUR_CH),A
    CALL ms_ch_ix
    ; Clear actions on all channels first
    PUSH IX
    CALL ms_clear_actions
    POP IX
    LD A,(SV_RX+12)
    AND 31
    JR Z,ms_aud_done
    LD (IX+SC_INST),A
    CALL ms_inst_addr         ; HL = inst descriptor
    LD A,(SV_RX+13)
    CP 65
    JR C,ms_aud_volok
    PUSH HL
    LD DE,SI_VOL
    ADD HL,DE
    LD A,(HL)
    POP HL
ms_aud_volok:
    LD (IX+SC_VOL),A
    LD (IX+SC_OUT_VOL),A
    LD A,(SV_RX+11)
    LD (IX+SC_NOTE),A
    CALL ms_note_to_period    ; IX=ch, A=note -> HL=period
    LD (IX+SC_PERIOD),L
    LD (IX+SC_PERIOD+1),H
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    LD (IX+SC_ACTIVE),1
    LD (IX+SC_KEY_OFF),0
    LD (IX+SC_ACTION),3       ; START
    XOR A
    LD (IX+SC_START_OFF),A
    LD (IX+SC_START_OFF+1),A
    LD (IX+SC_START_OFF+2),A
ms_aud_done:
    JP ms_bt_force_hw4

ms_do_get_info:
ms_reply_info:
    LD A,24
    LD (SV_TX),A
    LD A,(SV_PLAYING)
    LD B,A
    LD A,(SV_LOOPED)
    OR A
    JR Z,ms_ri_nl
    SET 1,B
ms_ri_nl:
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 2,A
    JR Z,ms_ri_nm
    SET 2,B
ms_ri_nm:
    LD A,B
    LD (SV_TX+9),A
    LD A,(SV_ORDER)
    LD (SV_TX+10),A
    LD A,(SV_PAT)
    LD (SV_TX+11),A
    LD A,(SV_ROW)
    LD (SV_TX+12),A
    LD A,(SV_TICK)
    LD (SV_TX+13),A
    LD A,(SV_SPEED)
    LD (SV_TX+14),A
    LD A,(SV_BPM)
    LD (SV_TX+15),A
    LD HL,(SV_TICK_MLO)
    LD (SV_TX+16),HL
    LD HL,(SV_TICK_MHI)
    LD (SV_TX+18),HL
    LD HL,(SV_MIX_COUNT)
    LD (SV_TX+20),HL
    ; 4 channel volumes at TX+22..25, 4 channel active/note at TX+26..29
    LD IX,SIDE_CH
    LD HL,SV_TX+22
    LD B,4
ms_ri_ch:
    LD A,(IX+SC_ACTIVE)
    OR A
    JR Z,ms_ri_ch0
    LD A,(IX+SC_OUT_VOL)
ms_ri_ch0:
    LD (HL),A
    INC HL
    LD DE,64
    ADD IX,DE
    DJNZ ms_ri_ch
    JP ms_send_reply

; ---------------------------------------------------------------------------
; Main Tick Sequencer: MS_CMD_TICK
; ---------------------------------------------------------------------------
ms_do_tick:
    CALL ms_clear_actions
    LD A,(SV_PLAYING)
    OR A
    JP Z,ms_build_tick_reply

    ; Advance tick counter
    LD A,(SV_TICK)
    CP 0xFF
    JR NZ,ms_dt_inc
    ; Very first tick of playback: start at tick 0 on initial SV_ROW
    XOR A
    LD (SV_TICK),A
    CALL ms_process_row
    JP ms_dt_after_seq
ms_dt_inc:
    INC A
    LD B,A
    LD A,(SV_SPEED)
    CP B
    JR Z,ms_dt_new_row
    JR C,ms_dt_new_row
    ; Non-zero tick (1 .. speed-1): run continuous tick effects & envelopes
    LD A,B
    LD (SV_TICK),A
    CALL ms_process_tick_fx
    JP ms_dt_after_seq

ms_dt_new_row:
    XOR A
    LD (SV_TICK),A
    ; Check pattern delay (EEx)
    LD A,(SV_PAT_DELAY)
    OR A
    JR Z,ms_dt_advance
    DEC A
    LD (SV_PAT_DELAY),A
    ; Repeat row effects without advancing row or re-reading notes
    CALL ms_process_tick_fx
    JP ms_dt_after_seq

ms_dt_advance:
    ; Handle Bxx position jump or Dxx pattern break
    LD A,(SV_JUMP_FLAG)
    OR A
    JP NZ,ms_dt_do_jump
    LD A,(SV_BRK_FLAG)
    OR A
    JP NZ,ms_dt_do_break
    ; Normal row++
    LD A,(SV_ROW)
    INC A
    CP 64
    JP C,ms_dt_set_row
    ; End of pattern
    LD A,(SV_PLAY_MODE)
    OR A
    JR Z,ms_dt_next_ord
    ; Pattern-loop mode: wrap row to 0 on same pattern
    XOR A
    JP ms_dt_set_row

ms_dt_next_ord:
    LD A,(SV_ORDER)
    INC A
    LD B,A
    LD A,(SIDE_HDR+SH_SONG_LEN)
    CP B
    JR Z,ms_dt_wrap_song
    JR C,ms_dt_wrap_song
    LD A,B
    JR ms_dt_set_ord
ms_dt_wrap_song:
    LD A,1
    LD (SV_LOOPED),A
    LD A,(SIDE_HDR+SH_RESTART)
    LD B,A
    LD A,(SIDE_HDR+SH_SONG_LEN)
    CP B
    JR NC,ms_dt_rst_ok
    LD B,0
ms_dt_rst_ok:
    LD A,B
ms_dt_set_ord:
    LD (SV_ORDER),A
    LD L,A
    LD H,0
    LD DE,SIDE_ORDERS
    ADD HL,DE
    LD A,(HL)
    LD (SV_PAT),A
    XOR A
    JP ms_dt_set_row

ms_dt_do_jump:
    LD A,(SV_JUMP_FLAG)
    PUSH AF                   ; preserve 1=Bxx vs 2=E6x pattern loop
    XOR A
    LD (SV_JUMP_FLAG),A
    LD A,(SV_BRK_FLAG)
    OR A
    LD C,0
    JR Z,ms_dt_jmp_r0
    XOR A
    LD (SV_BRK_FLAG),A
    LD A,(SV_BRK_ROW)
    AND 63
    LD C,A
ms_dt_jmp_r0:
    LD A,(SV_JUMP_ORD)
    LD B,A
    LD A,(SIDE_HDR+SH_SONG_LEN)
    CP B
    JR Z,ms_dt_jmp_wrap
    JR NC,ms_dt_jmp_ok
ms_dt_jmp_wrap:
    LD B,0
ms_dt_jmp_ok:
    ; Only mark looped on Bxx (flag==1), not E6x pattern loop (flag==2)
    POP AF
    CP 2
    JR Z,ms_dt_jmp_nl
    LD A,(SV_ORDER)
    CP B
    JR C,ms_dt_jmp_nl
    LD A,1
    LD (SV_LOOPED),A
ms_dt_jmp_nl:
    LD A,B
    LD (SV_ORDER),A
    LD L,A
    LD H,0
    LD DE,SIDE_ORDERS
    ADD HL,DE
    LD A,(HL)
    LD (SV_PAT),A
    LD A,C
    JP ms_dt_set_row

ms_dt_do_break:
    XOR A
    LD (SV_BRK_FLAG),A
    LD A,(SV_BRK_ROW)
    AND 63
    PUSH AF
    LD A,(SV_PLAY_MODE)
    OR A
    JR NZ,ms_dt_brk_same
    LD A,(SV_ORDER)
    INC A
    LD B,A
    LD A,(SIDE_HDR+SH_SONG_LEN)
    CP B
    JR Z,ms_dt_brk_wrap
    JR C,ms_dt_brk_wrap
    LD A,B
    JR ms_dt_brk_so
ms_dt_brk_wrap:
    LD A,1
    LD (SV_LOOPED),A
    LD A,(SIDE_HDR+SH_RESTART)
    LD B,A
    LD A,(SIDE_HDR+SH_SONG_LEN)
    CP B
    JR NC,ms_dt_brk_ro
    LD B,0
ms_dt_brk_ro:
    LD A,B
ms_dt_brk_so:
    LD (SV_ORDER),A
    LD L,A
    LD H,0
    LD DE,SIDE_ORDERS
    ADD HL,DE
    LD A,(HL)
    LD (SV_PAT),A
ms_dt_brk_same:
    POP AF
ms_dt_set_row:
    LD (SV_ROW),A
    CALL ms_process_row

ms_dt_after_seq:
    ; Update XM envelopes + mute + finalize dirty SET/STOP actions
    CALL ms_finalize_channels
    ; If mix_mode (>4 channels), render mixed stereo chunk into SIDE_MIX_L/R
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 2,A
    CALL NZ,ms_mix_tick
    JP ms_build_tick_reply

; ---------------------------------------------------------------------------
; Process tick 0 (row fetch & trigger) for all active channels
; ---------------------------------------------------------------------------
ms_process_row:
    XOR A
    LD (SV_CUR_CH),A
ms_pr_loop:
    LD A,(SV_CUR_CH)
    CALL ms_ch_ix             ; IX = SIDE_CH + ch*64
    ; Restore base period at tick 0 so arpeggio/vibrato return cleanly
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    LD A,(SV_PAT)
    LD B,A
    LD A,(SV_ROW)
    LD C,A
    LD A,(SV_CUR_CH)
    CALL ms_cell_addr         ; HL = 5-byte cell (note, inst, volcol, eff, param)
    LD D,(HL)                 ; D = note (0=none, 1..96, 97=keyoff)
    INC HL
    LD E,(HL)                 ; E = inst (0..31)
    INC HL
    LD A,(HL)
    LD (IX+SC_VOLCOL),A
    INC HL
    LD A,(HL)
    LD (IX+SC_EFF),A
    INC HL
    LD A,(HL)
    LD (IX+SC_PARAM),A
    LD (IX+SC_DELAY_T),0

    ; Check for EDx (note delay, x > 0): defer note/inst/volcol until tick x!
    LD A,(IX+SC_EFF)
    CP 0x0E
    JR NZ,ms_pr_no_delay
    LD A,(IX+SC_PARAM)
    AND 0xF0
    CP 0xD0
    JR NZ,ms_pr_no_delay
    LD A,(IX+SC_PARAM)
    AND 0x0F
    JR Z,ms_pr_no_delay
    LD (IX+SC_DELAY_T),A
    LD (IX+SC_DLY_NOTE),D
    LD (IX+SC_DLY_INST),E
    LD A,(IX+SC_VOLCOL)
    LD (IX+SC_DLY_VCOL),A
    JP ms_pr_next_ch

ms_pr_no_delay:
    CALL ms_trigger_cell      ; D=note, E=inst, IX=ch
    CALL ms_row_effects       ; tick-0 effects (8xx, 9xx, Bxx, Cxx, Dxx, Exx, Fxx)

ms_pr_next_ch:
    LD A,(SV_CUR_CH)
    INC A
    LD (SV_CUR_CH),A
    LD HL,SIDE_HDR+SH_NUM_CH
    CP (HL)
    JP C,ms_pr_loop
    RET

; Trigger note D and instrument E on channel IX (also called on EDx tick!)
ms_trigger_cell:
    ; If instrument != 0, load instrument defaults (vol, pan, envelope reset)
    LD A,E
    OR A
    JR Z,ms_tc_no_inst
    AND 31
    LD (IX+SC_INST),A
    PUSH DE
    CALL ms_inst_addr         ; HL = inst desc
    PUSH HL
    LD DE,SI_VOL
    ADD HL,DE
    LD A,(HL)
    LD (IX+SC_VOL),A
    POP HL
    ; In XM mode, apply instrument panning
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 0,A
    JR Z,ms_tc_no_pan
    LD DE,SI_PAN
    ADD HL,DE
    LD A,(HL)
    LD (IX+SC_PAN),A
ms_tc_no_pan:
    ; Reset envelope tick & fadeout
    XOR A
    LD (IX+SC_ENV_TICK),A
    LD (IX+SC_ENV_TICK+1),A
    LD (IX+SC_KEY_OFF),A
    LD (IX+SC_FADE_VOL),A
    LD (IX+SC_FADE_VOL+1),1   ; 256 = full
    POP DE
ms_tc_no_inst:
    ; Check key-off (note == 97)
    LD A,D
    CP 97
    JR NZ,ms_tc_chk_note
    LD (IX+SC_KEY_OFF),1
    ; If no volume envelope enabled on current instrument, cut volume to 0
    LD A,(IX+SC_INST)
    OR A
    JR Z,ms_tc_koff_cut
    CALL ms_inst_addr
    LD DE,SI_ENV_FLAGS
    ADD HL,DE
    BIT 0,(HL)
    JP NZ,ms_tc_volcol
ms_tc_koff_cut:
    LD (IX+SC_VOL),0
    LD (IX+SC_ACTIVE),0
    LD (IX+SC_ACTION),1       ; STOP
    JP ms_tc_volcol

ms_tc_chk_note:
    OR A
    JP Z,ms_tc_volcol         ; no note
    ; Check if effect is 3xx (tone portamento) or 5xy (tone porta + vol slide)
    LD A,(IX+SC_EFF)
    CP 3
    JP Z,ms_tc_tone_porta
    CP 5
    JP Z,ms_tc_tone_porta

    ; Normal note trigger!
    LD (IX+SC_NOTE),D
    LD A,D
    CALL ms_note_to_period    ; HL = period
    LD (IX+SC_PERIOD),L
    LD (IX+SC_PERIOD+1),H
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    LD (IX+SC_VIB_POS),0
    LD (IX+SC_TREM_POS),0
    XOR A
    LD (IX+SC_ENV_TICK),A
    LD (IX+SC_ENV_TICK+1),A
    LD (IX+SC_KEY_OFF),A
    LD (IX+SC_FADE_VOL),A
    LD (IX+SC_FADE_VOL+1),1
    LD (IX+SC_START_OFF),A
    LD (IX+SC_START_OFF+1),A
    LD (IX+SC_START_OFF+2),A
    ; Only activate if instrument has non-zero length
    LD A,(IX+SC_INST)
    OR A
    JR Z,ms_tc_volcol
    CALL ms_inst_addr
    PUSH HL
    LD DE,SI_LEN
    ADD HL,DE
    LD A,(HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    POP HL
    JR Z,ms_tc_volcol
    LD (IX+SC_ACTIVE),1
    LD (IX+SC_ACTION),3       ; START
    ; Initialize software mixer cursors if in mix mode
    CALL ms_mix_load_ch
    JR ms_tc_volcol

ms_tc_tone_porta:
    ; Set target period without retriggering!
    LD A,D
    CALL ms_note_to_period
    LD (IX+SC_TARGET),L
    LD (IX+SC_TARGET+1),H
    ; Update param memory if 3xx with non-zero param
    LD A,(IX+SC_EFF)
    CP 3
    JR NZ,ms_tc_volcol
    LD A,(IX+SC_PARAM)
    OR A
    JR Z,ms_tc_volcol
    LD (IX+SC_PORTA_SPD),A

ms_tc_volcol:
    ; Process XM volume column on tick 0:
    ; 0x10..0x50 = set volume (v - 0x10)
    ; 0x80..0x8F = fine vol down (v & 0x0F)
    ; 0x90..0x9F = fine vol up (v & 0x0F)
    LD A,(IX+SC_VOLCOL)
    OR A
    RET Z
    CP 0x51
    JR NC,ms_tc_vc_hi
    CP 0x10
    RET C
    SUB 0x10
    LD (IX+SC_VOL),A
    RET
ms_tc_vc_hi:
    LD B,A
    AND 0xF0
    CP 0x80
    JR Z,ms_tc_vc_fd
    CP 0x90
    RET NZ
    ; Fine vol up
    LD A,B
    AND 0x0F
    ADD A,(IX+SC_VOL)
    CP 65
    JR C,ms_tc_vc_sv
    LD A,64
ms_tc_vc_sv:
    LD (IX+SC_VOL),A
    RET
ms_tc_vc_fd:
    LD A,B
    AND 0x0F
    LD B,A
    LD A,(IX+SC_VOL)
    SUB B
    JR NC,ms_tc_vc_sv
    XOR A
    JR ms_tc_vc_sv

; ---------------------------------------------------------------------------
; Tick-0 effects (row start)
; ---------------------------------------------------------------------------
ms_row_effects:
    LD A,(IX+SC_EFF)
    OR A
    RET Z
    CP 3
    JR Z,ms_re_3xx
    CP 4
    JR Z,ms_re_4xy
    CP 7
    JP Z,ms_re_7xy
    CP 8
    JP Z,ms_re_8xx
    CP 9
    JP Z,ms_re_9xx
    CP 0x0B
    JP Z,ms_re_Bxx
    CP 0x0C
    JP Z,ms_re_Cxx
    CP 0x0D
    JP Z,ms_re_Dxx
    CP 0x0E
    JP Z,ms_re_Exy
    CP 0x0F
    JP Z,ms_re_Fxx
    RET

ms_re_3xx:
    LD A,(IX+SC_PARAM)
    OR A
    RET Z
    LD (IX+SC_PORTA_SPD),A
    RET

ms_re_4xy:
    LD A,(IX+SC_PARAM)
    LD B,A
    AND 0xF0
    JR Z,ms_re_4lo
    LD C,A
    LD A,(IX+SC_VIB_PARAM)
    AND 0x0F
    OR C
    LD (IX+SC_VIB_PARAM),A
ms_re_4lo:
    LD A,B
    AND 0x0F
    RET Z
    LD C,A
    LD A,(IX+SC_VIB_PARAM)
    AND 0xF0
    OR C
    LD (IX+SC_VIB_PARAM),A
    RET

ms_re_7xy:
    LD A,(IX+SC_PARAM)
    LD B,A
    AND 0xF0
    JR Z,ms_re_7lo
    LD C,A
    LD A,(IX+SC_TREM_PARAM)
    AND 0x0F
    OR C
    LD (IX+SC_TREM_PARAM),A
ms_re_7lo:
    LD A,B
    AND 0x0F
    RET Z
    LD C,A
    LD A,(IX+SC_TREM_PARAM)
    AND 0xF0
    OR C
    LD (IX+SC_TREM_PARAM),A
    RET

ms_re_8xx:
    LD A,(IX+SC_PARAM)
    LD (IX+SC_PAN),A
    RET

ms_re_9xx:
    ; Sample offset: xx * 256 bytes (remembered if xx==0)
    LD A,(IX+SC_PARAM)
    OR A
    JR NZ,ms_re_9set
    LD A,(IX+SC_SMP_OFF)
    JR ms_re_9apply
ms_re_9set:
    LD (IX+SC_SMP_OFF),A
ms_re_9apply:
    LD (IX+SC_START_OFF),0
    LD (IX+SC_START_OFF+1),A
    LD (IX+SC_START_OFF+2),0
    ; Also update mixer start position if START action pending
    LD A,(IX+SC_ACTION)
    CP 3
    RET NZ
    LD A,(IX+SC_SMP_OFF)
    LD (IX+SC_MIX_POS),0
    LD (IX+SC_MIX_POS+1),A
    LD (IX+SC_MIX_POS+2),0
    LD (IX+SC_MIX_POS+3),0
    RET

ms_re_Bxx:
    LD A,1
    LD (SV_JUMP_FLAG),A
    LD A,(IX+SC_PARAM)
    LD (SV_JUMP_ORD),A
    RET

ms_re_Cxx:
    LD A,(IX+SC_PARAM)
    CP 65
    JR C,ms_re_Cok
    LD A,64
ms_re_Cok:
    LD (IX+SC_VOL),A
    RET

ms_re_Dxx:
    ; Pattern break: param is BCD (hi*10 + lo)
    LD A,(IX+SC_PARAM)
    LD B,A
    AND 0xF0
    RRCA
    RRCA
    RRCA
    RRCA
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,A                   ; hi * 10
    LD C,A
    LD A,B
    AND 0x0F
    ADD A,C
    CP 64
    JR C,ms_re_Dok
    XOR A
ms_re_Dok:
    LD (SV_BRK_ROW),A
    LD A,1
    LD (SV_BRK_FLAG),A
    RET

ms_re_Exy:
    LD A,(IX+SC_PARAM)
    LD B,A
    AND 0xF0
    CP 0x10
    JR Z,ms_re_E1
    CP 0x20
    JR Z,ms_re_E2
    CP 0x60
    JR Z,ms_re_E6
    CP 0xA0
    JP Z,ms_re_EA
    CP 0xB0
    JP Z,ms_re_EB
    CP 0xC0
    JP Z,ms_re_EC0
    CP 0xE0
    JP Z,ms_re_EE
    RET
ms_re_E1:                     ; Fine slide up
    LD A,B
    AND 0x0F
    JP ms_porta_up_a
ms_re_E2:                     ; Fine slide down
    LD A,B
    AND 0x0F
    JP ms_porta_dn_a
ms_re_E6:                     ; Pattern loop
    LD A,B
    AND 0x0F
    JR NZ,ms_re_E6_go
    LD A,(SV_ROW)
    LD (IX+SC_PLOOP_ROW),A
    RET
ms_re_E6_go:
    LD C,A
    LD A,(IX+SC_PLOOP_CNT)
    OR A
    JR NZ,ms_re_E6_dec
    LD (IX+SC_PLOOP_CNT),C
    JR ms_re_E6_jmp
ms_re_E6_dec:
    DEC A
    LD (IX+SC_PLOOP_CNT),A
    RET Z
ms_re_E6_jmp:
    LD A,2                    ; 2 = E6x pattern loop (do not set SV_LOOPED)
    LD (SV_JUMP_FLAG),A
    LD A,(SV_ORDER)
    LD (SV_JUMP_ORD),A
    LD A,1
    LD (SV_BRK_FLAG),A
    LD A,(IX+SC_PLOOP_ROW)
    LD (SV_BRK_ROW),A
    RET
ms_re_EA:                     ; Fine volume up
    LD A,B
    AND 0x0F
    ADD A,(IX+SC_VOL)
    CP 65
    JR C,ms_re_EAs
    LD A,64
ms_re_EAs:
    LD (IX+SC_VOL),A
    RET
ms_re_EB:                     ; Fine volume down
    LD A,B
    AND 0x0F
    LD B,A
    LD A,(IX+SC_VOL)
    SUB B
    JR NC,ms_re_EAs
    XOR A
    JR ms_re_EAs
ms_re_EC0:                    ; Note cut at tick 0
    LD A,B
    AND 0x0F
    RET NZ
    LD (IX+SC_VOL),0
    RET
ms_re_EE:                     ; Pattern delay
    LD A,B
    AND 0x0F
    LD (SV_PAT_DELAY),A
    RET

ms_re_Fxx:
    LD A,(IX+SC_PARAM)
    OR A
    RET Z
    CP 32
    JR NC,ms_re_Fbpm
    LD (SV_SPEED),A
    RET
ms_re_Fbpm:
    LD (SV_BPM),A
    JP ms_update_bpm_timing

; ---------------------------------------------------------------------------
; Non-zero tick effects (ticks 1 .. speed-1)
; ---------------------------------------------------------------------------
ms_process_tick_fx:
    XOR A
    LD (SV_CUR_CH),A
ms_ptf_loop:
    LD A,(SV_CUR_CH)
    CALL ms_ch_ix
    ; Reset output period to base period before arpeggio/vibrato
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H

    ; Check delayed note (EDx)
    LD A,(IX+SC_DELAY_T)
    OR A
    JR Z,ms_ptf_no_dly
    LD B,A
    LD A,(SV_TICK)
    CP B
    JP NZ,ms_ptf_next
    LD (IX+SC_DELAY_T),0
    LD D,(IX+SC_DLY_NOTE)
    LD E,(IX+SC_DLY_INST)
    LD A,(IX+SC_DLY_VCOL)
    LD (IX+SC_VOLCOL),A
    CALL ms_trigger_cell
    JP ms_ptf_next

ms_ptf_no_dly:
    ; XM volume column continuous slides (0x60..0x6F down, 0x70..0x7F up)
    LD A,(IX+SC_VOLCOL)
    LD B,A
    AND 0xF0
    CP 0x60
    JR Z,ms_ptf_vcd
    CP 0x70
    JR NZ,ms_ptf_eff
    LD A,B
    AND 0x0F
    ADD A,(IX+SC_VOL)
    CP 65
    JR C,ms_ptf_vcs
    LD A,64
ms_ptf_vcs:
    LD (IX+SC_VOL),A
    JR ms_ptf_eff
ms_ptf_vcd:
    LD A,B
    AND 0x0F
    LD B,A
    LD A,(IX+SC_VOL)
    SUB B
    JR NC,ms_ptf_vcs
    XOR A
    JR ms_ptf_vcs

ms_ptf_eff:
    LD A,(IX+SC_EFF)
    OR A
    JR Z,ms_ptf_0xy
    CP 1
    JP Z,ms_ptf_1xx
    CP 2
    JP Z,ms_ptf_2xx
    CP 3
    JP Z,ms_ptf_3xx
    CP 4
    JP Z,ms_ptf_4xy
    CP 5
    JP Z,ms_ptf_5xy
    CP 6
    JP Z,ms_ptf_6xy
    CP 7
    JP Z,ms_ptf_7xy
    CP 0x0A
    JP Z,ms_ptf_Axy
    CP 0x0E
    JP Z,ms_ptf_Exy
    JP ms_ptf_next

ms_ptf_0xy:                   ; Arpeggio
    LD A,(IX+SC_PARAM)
    OR A
    JP Z,ms_ptf_next
    ; tick % 3
    LD A,(SV_TICK)
ms_arp_mod:
    CP 3
    JR C,ms_arp_m0
    SUB 3
    JR ms_arp_mod
ms_arp_m0:
    OR A
    JP Z,ms_ptf_next
    CP 1
    JR Z,ms_arp_1
    LD A,(IX+SC_PARAM)
    AND 0x0F
    JR ms_arp_add
ms_arp_1:
    LD A,(IX+SC_PARAM)
    AND 0xF0
    RRCA
    RRCA
    RRCA
    RRCA
ms_arp_add:
    LD B,A
    LD A,(IX+SC_NOTE)
    OR A
    JP Z,ms_ptf_next
    ADD A,B
    CP 97
    JR C,ms_arp_ok
    LD A,96
ms_arp_ok:
    CALL ms_note_to_period
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    JP ms_ptf_next

ms_ptf_1xx:
    LD A,(IX+SC_PARAM)
    CALL ms_porta_up_a
    JP ms_ptf_next

ms_ptf_2xx:
    LD A,(IX+SC_PARAM)
    CALL ms_porta_dn_a
    JP ms_ptf_next

ms_ptf_3xx:
    CALL ms_do_tone_porta
    JP ms_ptf_next

ms_ptf_4xy:
    CALL ms_do_vibrato
    JP ms_ptf_next

ms_ptf_5xy:
    CALL ms_do_tone_porta
    LD A,(IX+SC_PARAM)
    CALL ms_vol_slide_a
    JP ms_ptf_next

ms_ptf_6xy:
    CALL ms_do_vibrato
    LD A,(IX+SC_PARAM)
    CALL ms_vol_slide_a
    JP ms_ptf_next

ms_ptf_7xy:
    ; Tremolo handled in ms_finalize_channels (advance phase here)
    LD A,(IX+SC_TREM_PARAM)
    AND 0xF0
    RRCA
    RRCA
    RRCA
    RRCA
    ADD A,(IX+SC_TREM_POS)
    AND 63
    LD (IX+SC_TREM_POS),A
    JP ms_ptf_next

ms_ptf_Axy:
    LD A,(IX+SC_PARAM)
    CALL ms_vol_slide_a
    JP ms_ptf_next

ms_ptf_Exy:
    LD A,(IX+SC_PARAM)
    LD B,A
    AND 0xF0
    CP 0x90
    JR Z,ms_ptf_E9
    CP 0xC0
    JR NZ,ms_ptf_next
    ; ECx: note cut at tick x
    LD A,B
    AND 0x0F
    LD B,A
    LD A,(SV_TICK)
    CP B
    JR NZ,ms_ptf_next
    LD (IX+SC_VOL),0
    JR ms_ptf_next
ms_ptf_E9:                    ; E9x: retrigger note every x ticks
    LD A,B
    AND 0x0F
    JR Z,ms_ptf_next
    LD C,A
    LD A,(SV_TICK)
ms_e9_mod:
    CP C
    JR C,ms_e9_chk
    SUB C
    JR ms_e9_mod
ms_e9_chk:
    OR A
    JR NZ,ms_ptf_next
    LD A,(IX+SC_ACTIVE)
    OR A
    JR Z,ms_ptf_next
    LD (IX+SC_ACTION),3       ; retrigger START
    XOR A
    LD (IX+SC_START_OFF),A
    LD (IX+SC_START_OFF+1),A
    LD (IX+SC_START_OFF+2),A
    CALL ms_mix_load_ch

ms_ptf_next:
    LD A,(SV_CUR_CH)
    INC A
    LD (SV_CUR_CH),A
    LD HL,SIDE_HDR+SH_NUM_CH
    CP (HL)
    JP C,ms_ptf_loop
    RET

; ---------------------------------------------------------------------------
; Effect math helpers
; ---------------------------------------------------------------------------
ms_porta_up_a:
    LD E,A
    LD D,0
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    OR A
    SBC HL,DE
    JR C,ms_pu_clamp
    LD DE,124
    OR A
    SBC HL,DE
    JR C,ms_pu_clamp
    ADD HL,DE
    JR ms_pu_store
ms_pu_clamp:
    LD HL,124
ms_pu_store:
    LD (IX+SC_PERIOD),L
    LD (IX+SC_PERIOD+1),H
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    RET

ms_porta_dn_a:
    LD E,A
    LD D,0
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    ADD HL,DE
    LD DE,3424
    OR A
    SBC HL,DE
    JR C,ms_pd_ok
    LD HL,3424
    JR ms_pu_store
ms_pd_ok:
    ADD HL,DE
    JR ms_pu_store

ms_do_tone_porta:
    LD E,(IX+SC_TARGET)
    LD D,(IX+SC_TARGET+1)
    LD A,D
    OR E
    RET Z
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    OR A
    SBC HL,DE
    RET Z
    LD A,(IX+SC_PORTA_SPD)
    LD C,A
    LD B,0
    JR C,ms_tp_up_per         ; current < target -> increase period
    ; current > target -> decrease period toward target
    ADD HL,DE
    OR A
    SBC HL,BC
    JR C,ms_tp_snap
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,ms_tp_snap
    JP ms_pu_store
ms_tp_up_per:
    ADD HL,DE
    ADD HL,BC
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,ms_tp_snap
    JP ms_pu_store
ms_tp_snap:
    EX DE,HL
    JP ms_pu_store

ms_do_vibrato:
    ; delta = (sine[pos & 31] * depth) >> 7; negative if pos >= 32
    LD A,(IX+SC_VIB_POS)
    LD D,A
    AND 31
    LD L,A
    LD H,0
    LD BC,ms_sine_tbl
    ADD HL,BC
    LD E,(HL)                 ; sine value (0..255)
    LD A,(IX+SC_VIB_PARAM)
    AND 0x0F                  ; depth (0..15)
    ; E * A -> HL
    LD B,0
    LD C,MS_MATH_XLO
    LD A,E
    OUT (C),A
    LD B,0
    LD C,MS_MATH_MULU
    LD A,(IX+SC_VIB_PARAM)
    AND 0x0F
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    ; >> 7 = (HL << 1) high byte
    ADD HL,HL
    LD E,H
    LD D,0
    LD L,(IX+SC_PERIOD)
    LD H,(IX+SC_PERIOD+1)
    LD A,(IX+SC_VIB_POS)
    BIT 5,A
    JR NZ,ms_vib_sub
    ADD HL,DE
    JR ms_vib_clamp
ms_vib_sub:
    OR A
    SBC HL,DE
    JR NC,ms_vib_clamp
    LD HL,124
ms_vib_clamp:
    LD DE,124
    OR A
    SBC HL,DE
    JR NC,ms_vib_ok
    LD HL,124
    JR ms_vib_store
ms_vib_ok:
    ADD HL,DE
ms_vib_store:
    LD (IX+SC_OUT_PER),L
    LD (IX+SC_OUT_PER+1),H
    ; Advance vib_pos by speed
    LD A,(IX+SC_VIB_PARAM)
    AND 0xF0
    RRCA
    RRCA
    RRCA
    RRCA
    ADD A,(IX+SC_VIB_POS)
    AND 63
    LD (IX+SC_VIB_POS),A
    RET

ms_vol_slide_a:
    LD B,A
    AND 0xF0
    JR Z,ms_vs_dn
    RRCA
    RRCA
    RRCA
    RRCA
    ADD A,(IX+SC_VOL)
    CP 65
    JR C,ms_vs_st
    LD A,64
ms_vs_st:
    LD (IX+SC_VOL),A
    RET
ms_vs_dn:
    LD A,B
    AND 0x0F
    LD B,A
    LD A,(IX+SC_VOL)
    SUB B
    JR NC,ms_vs_st
    XOR A
    JR ms_vs_st

; ---------------------------------------------------------------------------
; Finalize channels: XM volume envelopes, tremolo, mute, dirty SET flags
; ---------------------------------------------------------------------------
ms_finalize_channels:
    XOR A
    LD (SV_CUR_CH),A
ms_fc_loop:
    LD A,(SV_CUR_CH)
    CALL ms_ch_ix
    LD A,(IX+SC_ACTIVE)
    OR A
    JR NZ,ms_fc_act
    LD (IX+SC_OUT_VOL),0
    JP ms_fc_next
ms_fc_act:
    ; Start from SC_VOL
    LD A,(IX+SC_VOL)
    LD (IX+SC_OUT_VOL),A
    ; Apply tremolo if effect == 7
    LD A,(IX+SC_EFF)
    CP 7
    JP NZ,ms_fc_env
    LD A,(IX+SC_TREM_POS)
    AND 31
    LD L,A
    LD H,0
    LD BC,ms_sine_tbl
    ADD HL,BC
    LD E,(HL)
    LD B,0
    LD C,MS_MATH_XLO
    LD A,E
    OUT (C),A
    LD B,0
    LD C,MS_MATH_MULU
    LD A,(IX+SC_TREM_PARAM)
    AND 0x0F
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    ADD HL,HL
    ADD HL,HL                 ; >> 6 -> H
    LD B,H
    LD A,(IX+SC_TREM_POS)
    BIT 5,A
    JR NZ,ms_fc_tsub
    LD A,(IX+SC_OUT_VOL)
    ADD A,B
    CP 65
    JR C,ms_fc_tst
    LD A,64
    JR ms_fc_tst
ms_fc_tsub:
    LD A,(IX+SC_OUT_VOL)
    SUB B
    JR NC,ms_fc_tst
    XOR A
ms_fc_tst:
    LD (IX+SC_OUT_VOL),A

ms_fc_env:
    ; Apply XM volume envelope if enabled on current instrument
    LD A,(IX+SC_INST)
    OR A
    JP Z,ms_fc_mute
    CALL ms_inst_addr         ; HL = inst desc
    PUSH HL
    LD DE,SI_ENV_FLAGS
    ADD HL,DE
    LD A,(HL)                 ; env_flags
    BIT 0,A
    POP HL
    JP Z,ms_fc_mute
    CALL ms_eval_envelope     ; A = env_vol (0..64), advances SC_ENV_TICK
    ; Scale SC_OUT_VOL = (SC_OUT_VOL * env_vol) >> 6
    LD B,0
    LD C,MS_MATH_XLO
    OUT (C),A
    LD B,0
    LD C,MS_MATH_MULU
    LD A,(IX+SC_OUT_VOL)
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    ADD HL,HL
    ADD HL,HL                 ; / 64 -> H
    LD A,H
    ; Apply fadeout if key_off
    LD B,(IX+SC_KEY_OFF)
    INC B
    DEC B
    JR Z,ms_fc_e_st
    ; Scale by SC_FADE_VOL (0..256) >> 8
    LD B,0
    LD C,MS_MATH_XLO
    OUT (C),A
    LD A,(IX+SC_FADE_VOL)
    LD B,(IX+SC_FADE_VOL+1)
    LD C,MS_MATH_MULU
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD A,H
    ; Decrement SC_FADE_VOL by instrument SI_FADEOUT
    PUSH AF
    LD A,(IX+SC_INST)
    CALL ms_inst_addr
    LD DE,SI_FADEOUT
    ADD HL,DE
    LD E,(HL)
    LD D,0
    LD L,(IX+SC_FADE_VOL)
    LD H,(IX+SC_FADE_VOL+1)
    OR A
    SBC HL,DE
    JR NC,ms_fc_fok
    LD HL,0
ms_fc_fok:
    LD (IX+SC_FADE_VOL),L
    LD (IX+SC_FADE_VOL+1),H
    POP AF
ms_fc_e_st:
    LD (IX+SC_OUT_VOL),A

ms_fc_mute:
    LD A,(IX+SC_MUTED)
    OR A
    JR Z,ms_fc_dirty
    LD (IX+SC_OUT_VOL),0

ms_fc_dirty:
    ; Clamp output period to >= 124
    LD L,(IX+SC_OUT_PER)
    LD H,(IX+SC_OUT_PER+1)
    LD DE,124
    OR A
    SBC HL,DE
    JR NC,ms_fc_perok
    LD (IX+SC_OUT_PER),124
    LD (IX+SC_OUT_PER+1),0
ms_fc_perok:
    ; Update software mixer step if mix_mode
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 2,A
    JR Z,ms_fc_hw
    ; mix_step = 819,200 / out_period (0x000C8000 / out_period)
    LD B,0x80
    LD C,MS_MATH_XLO
    XOR A
    OUT (C),A
    LD B,0x00
    LD C,MS_MATH_XHI
    LD A,0x0C
    OUT (C),A
    LD A,(IX+SC_OUT_PER)
    LD B,(IX+SC_OUT_PER+1)
    LD C,MS_MATH_DIVU
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD (IX+SC_MIX_STEP),L
    LD (IX+SC_MIX_STEP+1),H
    JR ms_fc_next

ms_fc_hw:
    ; Hardware 4-ch mode: if no START/STOP action yet, emit SET if period or vol changed
    LD A,(IX+SC_ACTION)
    OR A
    JR NZ,ms_fc_record
    LD A,(IX+SC_OUT_VOL)
    CP (IX+SC_LAST_VOL)
    JR NZ,ms_fc_set
    LD A,(IX+SC_OUT_PER)
    CP (IX+SC_LAST_PER)
    JR NZ,ms_fc_set
    LD A,(IX+SC_OUT_PER+1)
    CP (IX+SC_LAST_PER+1)
    JR Z,ms_fc_next
ms_fc_set:
    LD (IX+SC_ACTION),2       ; SET
ms_fc_record:
    LD A,(IX+SC_OUT_VOL)
    LD (IX+SC_LAST_VOL),A
    LD A,(IX+SC_OUT_PER)
    LD (IX+SC_LAST_PER),A
    LD A,(IX+SC_OUT_PER+1)
    LD (IX+SC_LAST_PER+1),A

ms_fc_next:
    LD A,(SV_CUR_CH)
    INC A
    LD (SV_CUR_CH),A
    LD HL,SIDE_HDR+SH_NUM_CH
    CP (HL)
    JP C,ms_fc_loop
    RET

; Evaluate XM volume envelope for inst descriptor HL, channel IX -> A (0..64)
ms_eval_envelope:
    PUSH HL
    LD DE,SI_ENV_NPTS
    ADD HL,DE
    LD B,(HL)                 ; num points (1..6)
    POP HL
    LD A,B
    OR A
    JR NZ,ms_ee_has
    LD A,64
    RET
ms_ee_has:
    LD DE,SI_ENV_PTS
    ADD HL,DE                 ; HL = point[0] (u16 tick, u8 val)
    LD E,(IX+SC_ENV_TICK)
    LD D,(IX+SC_ENV_TICK+1)   ; DE = cur_tick
    ; Find segment p[i].tick <= cur_tick < p[i+1].tick
    DEC B
    JR Z,ms_ee_last           ; only 1 point
ms_ee_find:
    ; Peek next point tick at HL+3
    PUSH HL
    INC HL
    INC HL
    INC HL
    LD C,(HL)
    INC HL
    LD A,(HL)
    POP HL
    ; Compare DE vs AC
    PUSH HL
    LD L,C
    LD H,A
    EX DE,HL                  ; HL=cur_tick, DE=next_tick
    OR A
    SBC HL,DE
    EX DE,HL                  ; DE=cur_tick-next_tick (if C, cur < next!)
    POP HL
    JR C,ms_ee_interp
    ; Advance to next point, restore DE=cur_tick
    LD E,(IX+SC_ENV_TICK)
    LD D,(IX+SC_ENV_TICK+1)
    INC HL
    INC HL
    INC HL
    DJNZ ms_ee_find
ms_ee_last:
    INC HL
    INC HL
    LD A,(HL)                 ; final point value
    JP ms_ee_adv
ms_ee_interp:
    ; Linear interpolation between p[i] at HL and p[i+1] at HL+3
    ; cur_tick in SC_ENV_TICK
    LD C,(HL)
    INC HL
    LD B,(HL)                 ; BC = t0
    INC HL
    LD A,(HL)                 ; A = v0
    LD (SV_TMP0),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = t1
    INC HL
    LD A,(HL)                 ; A = v1
    LD (SV_TMP1),A
    ; dt = t1 - t0
    EX DE,HL
    OR A
    SBC HL,BC
    JP Z,ms_ee_use_v0
    LD (SV_TMP2),HL           ; dt
    ; elapsed = cur_tick - t0
    LD L,(IX+SC_ENV_TICK)
    LD H,(IX+SC_ENV_TICK+1)
    OR A
    SBC HL,BC
    LD (SV_TMP3),HL           ; elapsed
    ; v = v0 + (v1 - v0) * elapsed / dt
    LD A,(SV_TMP1)
    LD B,A
    LD A,(SV_TMP0)
    SUB B                     ; v0 - v1
    JR C,ms_ee_up
    ; Falling: v0 - (v0 - v1) * elapsed / dt
    LD E,A
    LD D,0
    LD B,0
    LD C,MS_MATH_XLO
    LD A,E
    OUT (C),A
    LD HL,(SV_TMP3)
    LD B,H
    LD C,MS_MATH_MULU
    LD A,L
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD B,H
    LD C,MS_MATH_XLO
    LD A,L
    OUT (C),A
    LD B,0
    LD C,MS_MATH_XHI
    XOR A
    OUT (C),A
    LD HL,(SV_TMP2)
    LD B,H
    LD C,MS_MATH_DIVU
    LD A,L
    OUT (C),A
    LD A,(MS_MATH_RESLO)
    LD B,A
    LD A,(SV_TMP0)
    SUB B
    JR ms_ee_adv
ms_ee_up:
    NEG                       ; v1 - v0
    LD E,A
    LD B,0
    LD C,MS_MATH_XLO
    LD A,E
    OUT (C),A
    LD HL,(SV_TMP3)
    LD B,H
    LD C,MS_MATH_MULU
    LD A,L
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD B,H
    LD C,MS_MATH_XLO
    LD A,L
    OUT (C),A
    LD B,0
    LD C,MS_MATH_XHI
    XOR A
    OUT (C),A
    LD HL,(SV_TMP2)
    LD B,H
    LD C,MS_MATH_DIVU
    LD A,L
    OUT (C),A
    LD A,(MS_MATH_RESLO)
    LD B,A
    LD A,(SV_TMP0)
    ADD A,B
    JR ms_ee_adv
ms_ee_use_v0:
    LD A,(SV_TMP0)
ms_ee_adv:
    PUSH AF
    ; Advance SC_ENV_TICK unless held at sustain point
    LD A,(IX+SC_INST)
    CALL ms_inst_addr
    PUSH HL
    LD DE,SI_ENV_FLAGS
    ADD HL,DE
    LD B,(HL)
    POP HL
    ; Check sustain (bit 1 of env_flags, while key_off == 0)
    BIT 1,B
    JR Z,ms_ee_inc
    LD A,(IX+SC_KEY_OFF)
    OR A
    JR NZ,ms_ee_inc
    PUSH HL
    LD DE,SI_ENV_SUS
    ADD HL,DE
    LD A,(HL)                 ; sustain point index
    POP HL
    CALL ms_env_pt_tick       ; DE = tick of point A
    LD L,(IX+SC_ENV_TICK)
    LD H,(IX+SC_ENV_TICK+1)
    OR A
    SBC HL,DE
    JP Z,ms_ee_done           ; hold at sustain tick!
ms_ee_inc:
    LD L,(IX+SC_ENV_TICK)
    LD H,(IX+SC_ENV_TICK+1)
    INC HL
    ; Check envelope loop (bit 2 of env_flags in B; HL = inst desc on stack? Wait: reload inst desc)
    BIT 2,B
    JR Z,ms_ee_st_tick
    PUSH HL                   ; save next_tick
    LD A,(IX+SC_INST)
    CALL ms_inst_addr
    PUSH HL
    LD DE,SI_ENV_LP_E
    ADD HL,DE
    LD A,(HL)                 ; loop end point index
    POP HL
    CALL ms_env_pt_tick       ; DE = tick of loop_end
    POP HL                    ; HL = next_tick
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,ms_ee_st_tick
    ; Wrap to loop_start tick
    LD A,(IX+SC_INST)
    CALL ms_inst_addr
    PUSH HL
    LD DE,SI_ENV_LP_S
    ADD HL,DE
    LD A,(HL)
    POP HL
    CALL ms_env_pt_tick       ; DE = tick of loop_start
    EX DE,HL
ms_ee_st_tick:
    LD (IX+SC_ENV_TICK),L
    LD (IX+SC_ENV_TICK+1),H
ms_ee_done:
    POP AF
    RET

; HL = inst desc, A = point index (0..5) -> DE = point tick
ms_env_pt_tick:
    LD C,A
    ADD A,A
    ADD A,C
    LD E,A
    LD D,0
    PUSH HL
    LD BC,SI_ENV_PTS
    ADD HL,BC
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    RET

; ---------------------------------------------------------------------------
; Multi-channel (>4 ch) stereo software mixer (reads Level Store via port 0x57)
; Mixes all active channels into SIDE_MIX_L (0xF000) and SIDE_MIX_R (0xF400).
; ---------------------------------------------------------------------------
ms_mix_load_ch:
    ; Copy instrument page/offset/len/loop into SC_MIX_* for channel IX
    LD A,(IX+SC_INST)
    OR A
    RET Z
    CALL ms_inst_addr         ; HL = inst desc
    LD E,(HL)
    INC HL
    LD D,(HL)                 ; DE = X3 page (896..955)
    INC HL
    PUSH HL
    EX DE,HL
    LD DE,896
    OR A
    SBC HL,DE
    LD (IX+SC_MIX_PAGE),L
    LD (IX+SC_MIX_PAGE+1),H
    POP HL
    LD A,(HL)
    LD (IX+SC_MIX_OFF),A
    INC HL
    LD A,(HL)
    LD (IX+SC_MIX_OFF+1),A
    INC HL
    ; Copy len (4), loop_start (4), loop_len (4) = 12 bytes
    PUSH IX
    POP DE
    LD BC,SC_MIX_LEN
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    LD BC,12
    LDIR
    XOR A
    LD (IX+SC_MIX_POS),A
    LD (IX+SC_MIX_POS+1),A
    LD (IX+SC_MIX_POS+2),A
    LD (IX+SC_MIX_POS+3),A
    LD (IX+SC_MIX_FRAC),A
    LD (IX+SC_MIX_FRAC+1),A
    RET

ms_mix_tick:
    ; Zero SIDE_MIX_L and SIDE_MIX_R (only SV_MIX_COUNT bytes each)
    LD HL,(SV_MIX_COUNT)
    LD A,H
    OR L
    RET Z
    LD (SV_MIX_I),HL
    DEC HL
    LD B,H
    LD C,L
    LD HL,SIDE_MIX_L
    LD DE,SIDE_MIX_L+1
    LD (HL),0
    LDIR
    LD HL,(SV_MIX_I)
    DEC HL
    LD B,H
    LD C,L
    LD HL,SIDE_MIX_R
    LD DE,SIDE_MIX_R+1
    LD (HL),0
    LDIR

    ; Mix each channel one by one into SIDE_MIX_L / SIDE_MIX_R
    XOR A
    LD (SV_CUR_CH),A
ms_mx_ch_loop:
    LD A,(SV_CUR_CH)
    CALL ms_ch_ix
    LD A,(IX+SC_ACTIVE)
    OR A
    JP Z,ms_mx_next_ch
    LD A,(IX+SC_OUT_VOL)
    OR A
    JP Z,ms_mx_next_ch
    ; Compute left/right gains (0..64) from SC_OUT_VOL and SC_PAN (0..255)
    ; pan == 255 -> gain_r = vol, gain_l = 0 (true hard right with zero bleed)
    LD A,(IX+SC_PAN)
    CP 255
    JR NZ,ms_mx_pan_calc
    LD A,(IX+SC_OUT_VOL)
    LD (SV_MIX_GAIN_R),A
    XOR A
    LD (SV_MIX_GAIN_L),A
    JR ms_mx_pan_ok
ms_mx_pan_calc:
    ; gain_r = (vol * pan) >> 8; gain_l = vol - gain_r
    LD A,(IX+SC_OUT_VOL)
    LD B,0
    LD C,MS_MATH_XLO
    OUT (C),A                 ; X = out_vol
    LD B,0
    LD C,MS_MATH_MULU
    LD A,(IX+SC_PAN)
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD A,H                    ; gain_r = (vol * pan) >> 8
    LD (SV_MIX_GAIN_R),A
    LD B,A
    LD A,(IX+SC_OUT_VOL)
    SUB B
    LD (SV_MIX_GAIN_L),A
ms_mx_pan_ok:

    ; Loop sample index 0 .. SV_MIX_COUNT-1
    LD HL,0
    LD (SV_MIX_I),HL
ms_mx_smp_loop:
    ; Check bounds: if loop_len == 0 && pos >= len -> stop channel
    ; Compute physical byte = (mix_page << 14) + mix_off + mix_pos
    ; Page = mix_page + ((mix_off + pos_lo16) >> 14) + (pos_hi << 2)
    LD L,(IX+SC_MIX_POS)
    LD H,(IX+SC_MIX_POS+1)
    LD E,(IX+SC_MIX_POS+2)
    ; Check end of sample/loop
    LD A,(IX+SC_MIX_LPL)
    OR (IX+SC_MIX_LPL+1)
    OR (IX+SC_MIX_LPL+2)
    JR NZ,ms_mx_has_loop
    ; One-shot: check pos >= len (24-bit compare E:HL vs len)
    LD A,E
    CP (IX+SC_MIX_LEN+2)
    JP C,ms_mx_read
    JR NZ,ms_mx_end_ch
    LD C,(IX+SC_MIX_LEN)
    LD B,(IX+SC_MIX_LEN+1)
    OR A
    SBC HL,BC
    JR NC,ms_mx_end_ch
    ADD HL,BC
    JP ms_mx_read
ms_mx_end_ch:
    LD (IX+SC_ACTIVE),0
    JP ms_mx_ch_done

ms_mx_has_loop:
    ; Loop end = loop_start + loop_len (24-bit)
    LD C,(IX+SC_MIX_LPS)
    LD B,(IX+SC_MIX_LPS+1)
    LD A,(IX+SC_MIX_LPL)
    ADD A,C
    LD C,A
    LD A,(IX+SC_MIX_LPL+1)
    ADC A,B
    LD B,A
    LD A,(IX+SC_MIX_LPS+2)
    ADC A,(IX+SC_MIX_LPL+2)   ; A:BC = loop_end
    CP E
    JR C,ms_mx_wrap
    JR NZ,ms_mx_read
    PUSH HL
    OR A
    SBC HL,BC
    POP HL
    JR C,ms_mx_read
ms_mx_wrap:
    ; pos -= loop_len (repeat until pos < loop_end)
    LD C,(IX+SC_MIX_LPL)
    LD B,(IX+SC_MIX_LPL+1)
    OR A
    SBC HL,BC
    LD A,E
    SBC A,(IX+SC_MIX_LPL+2)
    LD E,A
    LD (IX+SC_MIX_POS),L
    LD (IX+SC_MIX_POS+1),H
    LD (IX+SC_MIX_POS+2),E
    JR ms_mx_has_loop

ms_mx_read:
    ; Physical offset in store: (mix_page << 14) + mix_off + E:HL
    LD C,(IX+SC_MIX_OFF)
    LD B,(IX+SC_MIX_OFF+1)
    ADD HL,BC
    JR NC,ms_mx_rnc
    INC E
ms_mx_rnc:
    ; store_page = mix_page + (E << 2) + (H >> 6)
    LD A,H
    RLCA
    RLCA
    AND 3
    LD B,A
    LD A,E
    ADD A,A
    ADD A,A
    ADD A,B
    ADD A,(IX+SC_MIX_PAGE)
    ; Map store page A into slot 2 (0x8000..0xBFFF) via port 0x57
    LD B,0
    LD C,MS_WIN2_PORT
    OUT (C),A
    ; Read signed sample byte at 0x8000 + (HL & 0x3FFF)
    LD A,H
    AND 0x3F
    OR 0x80
    LD H,A
    LD A,(HL)                 ; signed 8-bit sample byte!
    LD E,A
    ; Restore own page in slot 2 immediately (not needed until ch done, but safe & fast)

    ; Scale by gain_l and gain_r (signed * unsigned) / 256 (divide by 4 channels -> /256 avoids clipping)
    ; Sign-extend E to 16-bit for MULS
    LD A,E
    RLCA
    SBC A,A
    LD B,A                    ; B = sign extension of E
    LD C,MS_MATH_XLO
    LD A,E
    OUT (C),A
    ; Left contribution = (sample * gain_l) >> 9 (skip if gain_l == 0)
    LD A,(SV_MIX_GAIN_L)
    OR A
    JR Z,ms_mx_do_r
    LD B,0
    LD C,MS_MATH_MULS
    OUT (C),A
    LD A,(MS_MATH_RESLO+1)    ; high byte of signed 16-bit product = >> 8
    SRA A                     ; >> 9 (scale down for 8-ch headroom)
    LD D,A
    LD HL,(SV_MIX_I)
    LD BC,SIDE_MIX_L
    ADD HL,BC
    LD A,(HL)
    ADD A,D
    ; Saturate signed 8-bit on overflow
    JP PO,ms_mx_lsat
    LD A,0x7F
    BIT 7,D
    JR Z,ms_mx_lsat
    LD A,0x80
ms_mx_lsat:
    LD (HL),A

ms_mx_do_r:
    ; Right contribution = (sample * gain_r) >> 9 (skip if gain_r == 0)
    LD A,(SV_MIX_GAIN_R)
    OR A
    JR Z,ms_mx_adv_ph
    LD B,0
    LD C,MS_MATH_MULS
    OUT (C),A
    LD A,(MS_MATH_RESLO+1)
    SRA A
    LD D,A
    LD HL,(SV_MIX_I)
    LD BC,SIDE_MIX_R
    ADD HL,BC
    LD A,(HL)
    ADD A,D
    JP PO,ms_mx_rsat
    LD A,0x7F
    BIT 7,D
    JR Z,ms_mx_rsat
    LD A,0x80
ms_mx_rsat:
    LD (HL),A

ms_mx_adv_ph:

    ; Advance fractional phase: mix_frac += mix_step (12-bit frac, carry to mix_pos)
    LD L,(IX+SC_MIX_FRAC)
    LD H,(IX+SC_MIX_FRAC+1)
    LD E,(IX+SC_MIX_STEP)
    LD D,(IX+SC_MIX_STEP+1)
    ADD HL,DE
    ; Integer increment = HL >> 12
    LD A,H
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD E,A                    ; int inc (0..15)
    LD A,H
    AND 0x0F
    LD (IX+SC_MIX_FRAC),L
    LD (IX+SC_MIX_FRAC+1),A
    LD A,E
    OR A
    JR Z,ms_mx_nocarry
    LD L,(IX+SC_MIX_POS)
    LD H,(IX+SC_MIX_POS+1)
    LD D,0
    ADD HL,DE
    LD (IX+SC_MIX_POS),L
    LD (IX+SC_MIX_POS+1),H
    JR NC,ms_mx_nocarry
    INC (IX+SC_MIX_POS+2)
ms_mx_nocarry:
    LD HL,(SV_MIX_I)
    INC HL
    LD (SV_MIX_I),HL
    LD DE,(SV_MIX_COUNT)
    OR A
    SBC HL,DE
    JP C,ms_mx_smp_loop

ms_mx_ch_done:
    ; Restore slot 2 to own page (0xFFFF)
    LD BC,0xFF00 + MS_WIN2_PORT
    LD A,0xFF
    OUT (C),A

ms_mx_next_ch:
    LD A,(SV_CUR_CH)
    INC A
    LD (SV_CUR_CH),A
    LD HL,SIDE_HDR+SH_NUM_CH
    CP (HL)
    JP C,ms_mx_ch_loop
    ; Fill 8 guard bytes after SV_MIX_COUNT in L and R with last sample so X3 never runs dry
    LD DE,(SV_MIX_COUNT)
    LD HL,SIDE_MIX_L
    ADD HL,DE
    DEC HL
    LD A,(HL)
    INC HL
    LD B,8
ms_mx_gl:
    LD (HL),A
    INC HL
    DJNZ ms_mx_gl
    LD HL,SIDE_MIX_R
    ADD HL,DE
    DEC HL
    LD A,(HL)
    INC HL
    LD B,8
ms_mx_gr:
    LD (HL),A
    INC HL
    DJNZ ms_mx_gr
    RET

; ---------------------------------------------------------------------------
; Build 48-byte tick reply in SV_TX+9..+56
; ---------------------------------------------------------------------------
ms_bt_force_hw4:
    LD A,48
    LD (SV_TX),A
    XOR A
    LD (SV_TX+9),A
    JP ms_bt_hw4

ms_build_tick_reply:
    LD A,48
    LD (SV_TX),A
    LD A,(SV_PLAYING)
    LD B,A
    LD A,(SV_LOOPED)
    OR A
    JR Z,ms_bt_nl
    SET 1,B
ms_bt_nl:
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 2,A
    JR Z,ms_bt_nm
    SET 2,B
ms_bt_nm:
    LD A,B
    LD (SV_TX+9),A            ; [0] flags
    LD A,(SV_ORDER)
    LD (SV_TX+10),A           ; [1] order
    LD A,(SV_PAT)
    LD (SV_TX+11),A           ; [2] pattern
    LD A,(SV_ROW)
    LD (SV_TX+12),A           ; [3] row
    LD A,(SV_TICK)
    LD (SV_TX+13),A           ; [4] tick
    LD A,(SV_SPEED)
    LD (SV_TX+14),A           ; [5] speed
    LD A,(SV_BPM)
    LD (SV_TX+15),A           ; [6] bpm
    LD HL,(SV_TICK_MLO)
    LD (SV_TX+16),HL          ; [7..8] master_ticks lo
    LD HL,(SV_TICK_MHI)
    LD (SV_TX+18),HL          ; [9..10] master_ticks hi
    ; Pack 4-channel action mask at [11] and 4 * 9 bytes at [12..47]
    ; (In mix mode, [11]=0 and [12..13]=SV_MIX_COUNT)
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 2,A
    JR Z,ms_bt_hw4
    XOR A
    LD (SV_TX+20),A
    LD HL,(SV_MIX_COUNT)
    LD (SV_TX+21),HL
    JP ms_send_reply

ms_bt_hw4:
    ; Build action mask (2 bits per ch: ch0 bits 0-1, ch1 2-3, ch2 4-5, ch3 6-7)
    LD IX,SIDE_CH + 192       ; ch 3 down to ch 0
    XOR A
    LD B,4
ms_bt_mask:
    ADD A,A
    ADD A,A
    OR (IX+SC_ACTION)
    LD DE,-64
    ADD IX,DE
    DJNZ ms_bt_mask
    LD (SV_TX+20),A           ; [11] ch_action_mask
    ; Fill 9 bytes per channel at SV_TX+21 (TX payload +12):
    ; +0 inst, +1..+3 start_off (u24), +4..+5 out_period (u16), +6 out_vol (u8), +7 active, +8 note
    LD IX,SIDE_CH
    LD HL,SV_TX+21
    LD B,4
ms_bt_ch:
    LD A,(IX+SC_INST)
    LD (HL),A
    INC HL
    LD A,(IX+SC_START_OFF)
    LD (HL),A
    INC HL
    LD A,(IX+SC_START_OFF+1)
    LD (HL),A
    INC HL
    LD A,(IX+SC_START_OFF+2)
    LD (HL),A
    INC HL
    LD A,(IX+SC_OUT_PER)
    LD (HL),A
    INC HL
    LD A,(IX+SC_OUT_PER+1)
    LD (HL),A
    INC HL
    LD A,(IX+SC_OUT_VOL)
    LD (HL),A
    INC HL
    LD A,(IX+SC_ACTIVE)
    LD (HL),A
    INC HL
    LD A,(IX+SC_NOTE)
    LD (HL),A
    INC HL
    LD DE,64
    ADD IX,DE
    DJNZ ms_bt_ch
    JP ms_send_reply

; ---------------------------------------------------------------------------
; Address & Period lookup helpers
; ---------------------------------------------------------------------------
ms_clear_actions:
    LD IX,SIDE_CH
    LD B,8
ms_ca_loop:
    LD (IX+SC_ACTION),0
    LD DE,64
    ADD IX,DE
    DJNZ ms_ca_loop
    RET

; A = ch (0..7) -> IX = SIDE_CH + ch * 64
ms_ch_ix:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,SIDE_CH
    ADD HL,DE
    PUSH HL
    POP IX
    RET

; A = inst (0..31) -> HL = SIDE_INSTS + inst * 48
ms_inst_addr:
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
    LD DE,SIDE_INSTS
    ADD HL,DE
    RET

; B = pat, C = row (0..63), A = ch (0..7) -> HL = SIDE_PATS + pat*SV_PAT_SZ + row*SV_PAT_ROW_SZ + ch*5
ms_cell_addr:
    PUSH AF
    PUSH BC
    ; pat * SV_PAT_SZ via hardware MULU
    LD A,B
    LD B,0
    LD C,MS_MATH_XLO
    OUT (C),A
    LD HL,(SV_PAT_SZ)
    LD B,H
    LD C,MS_MATH_MULU
    LD A,L
    OUT (C),A
    LD HL,(MS_MATH_RESLO)
    LD DE,SIDE_PATS
    ADD HL,DE
    POP BC
    PUSH HL
    ; row * SV_PAT_ROW_SZ via hardware MULU
    LD A,C
    LD B,0
    LD C,MS_MATH_XLO
    OUT (C),A
    LD HL,(SV_PAT_ROW_SZ)
    LD B,H
    LD C,MS_MATH_MULU
    LD A,L
    OUT (C),A
    LD DE,(MS_MATH_RESLO)
    POP HL
    ADD HL,DE
    POP AF
    ; + ch * 5
    LD E,A
    LD D,0
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    RET

; Note (A = 1..96, where C-1=13, C-2=25, C-3=37, C-4=49) + channel IX inst finetune/rel_note -> HL = Amiga period
ms_note_to_period:
    DEC A                     ; 0..95
    LD E,A
    ; Get inst rel_note & finetune
    LD C,0                    ; finetune nibble (0..15)
    LD A,(IX+SC_INST)
    OR A
    JR Z,ms_np_noinst
    PUSH DE
    CALL ms_inst_addr
    PUSH HL
    LD DE,SI_REL_NOTE
    ADD HL,DE
    LD B,(HL)                 ; signed rel_note
    POP HL
    LD DE,SI_FINETUNE
    ADD HL,DE
    LD C,(HL)                 ; signed finetune
    POP DE
    LD A,E
    ADD A,B
    JP P,ms_np_rpos
    XOR A
ms_np_rpos:
    CP 96
    JR C,ms_np_rok
    LD A,95
ms_np_rok:
    LD E,A
ms_np_noinst:
    ; Map note E (0..95) into octave (0..7) and semitone (0..11)
    ; Reference octave 4 (C-4 = 48..59) -> ProTracker C-2..B-2 (428..226)
    ; Note: in ProTracker .MOD, C-1 = 856 (index 36), C-2 = 428 (index 48), C-3 = 214 (index 60)
    LD A,E
    LD B,0
ms_np_oct:
    CP 12
    JR C,ms_np_semi
    SUB 12
    INC B
    JR ms_np_oct
ms_np_semi:
    ; A = semitone (0..11), B = octave (0..7)
    ; Lookup base period at octave 1 (C-1..B-1: 1712..907) with finetune!
    ; Convert finetune C to signed -8..+7 (in XM mode, divide by 16)
    LD D,A                    ; D = semitone
    LD A,(SIDE_HDR+SH_FLAGS)
    BIT 0,A
    JR Z,ms_np_ft_mod
    ; XM finetune (-128..+127) >> 4 -> -8..+7
    LD A,C
    SRA A
    SRA A
    SRA A
    SRA A
    LD C,A
ms_np_ft_mod:
    LD A,C
    AND 15                    ; 0..7 = +0..+7, 8..15 = -8..-1 (exact ProTracker finetune index!)
    ; Table offset = ft_index * 24 + semitone * 2
    PUSH DE                   ; save D = semitone
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                 ; HL = ft_index * 8 (<= 120)
    LD E,L
    LD D,0
    ADD HL,HL                 ; HL = ft_index * 16
    ADD HL,DE                 ; HL = ft_index * 24
    POP DE                    ; D = semitone
    LD E,D
    LD D,0
    ADD HL,DE
    ADD HL,DE                 ; HL = ft_index * 24 + semitone * 2
    LD DE,ms_ft_periods
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL                  ; HL = period at octave 2 (C-2 = 1712)
    ; Shift right for octave B:
    ; B=0 -> *4, B=1 -> *2, B=2 -> *1 (1712 = C-0), B=3 -> /2 (856 = C-1),
    ; B=4 -> /4 (428 = C-2), B=5 -> /8 (214 = C-3), B=6 -> /16 (107->124)
    LD A,B
    CP 2
    JR Z,ms_np_clamp
    JR C,ms_np_low
    SUB 2
    LD B,A
ms_np_shr:
    SRL H
    RR L
    DJNZ ms_np_shr
    JR ms_np_clamp
ms_np_low:
    LD A,2
    SUB B
    LD B,A
ms_np_shl:
    ADD HL,HL
    DJNZ ms_np_shl
ms_np_clamp:
    LD DE,124
    OR A
    SBC HL,DE
    JR NC,ms_np_ok
    LD HL,124
    RET
ms_np_ok:
    ADD HL,DE
    RET

; ---------------------------------------------------------------------------
; Tables: ProTracker sine table (32 bytes) & 16-finetune octave-2 period table
; (16 finetunes x 12 semitones = 192 words = 384 bytes; exact ProTracker 2.3D!)
; ---------------------------------------------------------------------------
ms_sine_tbl:
    DB   0, 24, 49, 74, 97,120,141,161
    DB 180,197,212,224,235,244,250,253
    DB 255,253,250,244,235,224,212,197
    DB 180,161,141,120, 97, 74, 49, 24

; Base octave-2 (2 * ProTracker C-1..B-1) period table for finetunes 0..7, -8..-1
ms_ft_periods:
    ; Finetune 0 (C-1=856 -> 1712)
    DW 1712,1616,1524,1440,1356,1280,1208,1140,1076,1016, 960, 906
    ; Finetune +1
    DW 1700,1604,1514,1430,1348,1274,1202,1134,1070,1010, 954, 900
    ; Finetune +2
    DW 1688,1592,1504,1418,1340,1264,1194,1126,1064,1004, 948, 894
    ; Finetune +3
    DW 1676,1582,1492,1408,1330,1256,1184,1118,1056, 996, 940, 888
    ; Finetune +4
    DW 1664,1570,1482,1398,1320,1246,1176,1110,1048, 990, 934, 882
    ; Finetune +5
    DW 1652,1558,1472,1388,1310,1238,1168,1102,1040, 982, 926, 874
    ; Finetune +6
    DW 1640,1548,1460,1378,1302,1228,1160,1094,1032, 974, 920, 868
    ; Finetune +7
    DW 1628,1536,1450,1368,1292,1220,1150,1086,1026, 968, 914, 862
    ; Finetune -8 (index 8)
    DW 1814,1712,1616,1524,1440,1356,1280,1208,1140,1076,1016, 960
    ; Finetune -7 (index 9)
    DW 1800,1700,1604,1514,1430,1350,1272,1202,1134,1070,1010, 954
    ; Finetune -6 (index 10)
    DW 1788,1688,1592,1504,1418,1340,1264,1194,1126,1064,1004, 948
    ; Finetune -5 (index 11)
    DW 1774,1676,1582,1492,1408,1330,1256,1184,1118,1056, 996, 940
    ; Finetune -4 (index 12)
    DW 1762,1664,1570,1482,1398,1320,1246,1176,1110,1048, 990, 934
    ; Finetune -3 (index 13)
    DW 1750,1652,1558,1472,1388,1310,1238,1168,1102,1040, 982, 926
    ; Finetune -2 (index 14)
    DW 1736,1640,1548,1460,1378,1302,1228,1160,1094,1032, 974, 920
    ; Finetune -1 (index 15)
    DW 1724,1628,1536,1450,1368,1292,1220,1150,1086,1026, 968, 914

ms_code_end:
    ASSERT ms_code_end < SIDE_HDR
    DEPHASE
