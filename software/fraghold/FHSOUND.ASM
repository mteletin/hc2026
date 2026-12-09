; ===========================================================================
; FHSOUND.ASM -- FRAGHOLD's sound on the X3 card: the bank FRAGHOLD.SND
; (our own sounds, synthesized by the house tools) copied into the X3's
; sample pages at the start, and each sound played on a channel as the game
; makes it: your own on channels 0 and 1 (both sides), everyone else's on 2
; (right) or 3 (left) by the side it comes from, quieter with distance.
; Sounds change nothing in the match: a machine without the card is silent.
; Provenance:  house code (hc2000-emu), hc2000-3d-game.
; ===========================================================================

SND_PAGE    EQU 896           ; the X3's sample pages: the bank from here
SND_PISTOL  EQU 0             ; the bank's order (FragholdSounds.Names)
SND_SHOTGUN EQU 1
SND_NAIL    EQU 2
SND_GRENADE EQU 3
SND_ROCKET  EQU 4
SND_LIGHT   EQU 5
SND_BOOM    EQU 6
SND_BOUNCE  EQU 7
SND_JUMP    EQU 8
SND_PAIN    EQU 9
SND_DEATH   EQU 10
SND_ITEM    EQU 11
SND_WEAPON  EQU 12
SND_POWER   EQU 13
SND_RESPAWN EQU 14
SND_FRAG    EQU 15
SND_N       EQU 16

; snd_load: FRAGHOLD.SND from the current drive into the sample pages (FCB
; at 0x005C, the DMA at 0x0080; before the level is loaded, while nothing of
; the program's lives in the window). snd_ok = 1 when it is there and the
; card answers.
snd_load:
    XOR A
    LD (snd_ok),A
    LD BC,0x789D
    IN A,(C)
    CP 0xFF
    RET Z                 ; no card
    LD HL,snd_name
    LD DE,FCB
    LD BC,12
    LDIR
    XOR A
    LD HL,FCB+12
    LD B,24
sl_fcb0:
    LD (HL),A
    INC HL
    DJNZ sl_fcb0
    LD C,15
    LD DE,FCB
    CALL 5
    CP 0xFF
    RET Z                 ; no bank: silent
    LD HL,0
    LD (snd_pos),HL
sl_record:
    LD C,20               ; read sequential
    LD DE,FCB
    CALL 5
    OR A
    JR NZ,sl_done
    ; the first two records: the table, kept here too
    LD HL,(snd_pos)
    LD A,H
    OR A
    JR NZ,sl_page
    LD DE,snd_table
    ADD HL,DE
    EX DE,HL
    LD HL,0x0080
    LD BC,128
    LDIR
sl_page:
    ; into page SND_PAGE + pos >> 14, at 0x8000 + pos & 0x3FFF (the
    ; interrupts off while the window is open: CP/M 3.9's resident system
    ; lies under it)
    DI
    LD HL,(snd_pos)
    LD A,H
    RLCA
    RLCA
    AND 3
    ADD A,SND_PAGE & 255
    LD BC,0x7EFD
    OUT (C),A
    LD A,SND_PAGE >> 8
    LD B,0x7D
    OUT (C),A
    LD A,1
    LD B,0x7C
    OUT (C),A             ; the window open
    LD A,H
    AND 0x3F
    OR 0x80
    LD D,A
    LD E,L
    LD HL,0x0080
    LD BC,128
    LDIR
    XOR A
    LD BC,0x7CFD
    OUT (C),A             ; and closed
    EI
    LD HL,(snd_pos)
    LD DE,128
    ADD HL,DE
    LD (snd_pos),HL
    JR NC,sl_record       ; four pages at most
sl_done:
    LD A,(snd_table)
    CP 'F'
    RET NZ
    LD A,(snd_table+4)
    CP SND_N
    RET C                 ; not the bank this game knows
    LD A,1
    LD (snd_ok),A
    RET
snd_name:   DB 0,"FRAGHOLDSND"
snd_ok:     DB 0
snd_pos:    DW 0

; snd_player: sound A from player IY. snd_point: sound A from (G_EX, G_EZ).
snd_player:
    PUSH AF
    LD L,(IY+PL_X)
    LD H,(IY+PL_X+1)
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    LD B,(IY+PL_NUM)
    POP AF
    JR snd_at
snd_point:
    LD HL,(G_EX)
    LD DE,(G_EZ)
    LD B,0xFF
; snd_at: sound A from (HL, DE), player B's (0: yours, on both sides).
snd_at:
    PUSH AF
    LD A,(snd_ok)
    OR A
    JR Z,sa_off
    LD A,(CFG_VOL)
    OR A
    JR NZ,sa_on
sa_off:
    POP AF
    RET
sa_on:
    POP AF
    PUSH IX
    PUSH IY
    LD (snd_id),A
    LD A,(CFG_ME)
    CP B
    JR NZ,sa_other
    ; yours: channels 0 and 1, full
    LD A,64
    LD (snd_vol),A
    XOR A
    CALL snd_start
    LD A,1
    CALL snd_start
    JP sa_out
sa_other:
    ; from where: less your eye; its side along your right (cos y, -sin y)
    PUSH DE
    PUSH HL
    CALL fh_me_iy
    POP HL
    LD E,(IY+PL_X)
    LD D,(IY+PL_X+1)
    OR A
    SBC HL,DE
    LD (snd_dx),HL
    POP HL
    LD E,(IY+PL_Z)
    LD D,(IY+PL_Z+1)
    OR A
    SBC HL,DE
    LD (snd_dz),HL
    ; the volume: 64 near, less with distance, 8 at least
    LD DE,(snd_dx)
    LD BC,0
    CALL dist3
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L                  ; / 32
    LD A,H
    OR A
    LD A,56
    JR NZ,sa_far
    LD A,L
    CP 57
    JR C,sa_near
    LD A,56
sa_near:
sa_far:
    LD B,A
    LD A,64
    SUB B
    CP 8
    JR NC,sa_vol
    LD A,8
sa_vol:
    LD (snd_vol),A
    ; the side
    LD A,(IY+PL_YAW+1)
    CALL cos_a
    LD BC,(snd_dx)
    CALL mul_q14
    PUSH HL
    LD A,(IY+PL_YAW+1)
    CALL sin_a
    LD BC,(snd_dz)
    CALL mul_q14
    POP DE
    EX DE,HL
    OR A
    SBC HL,DE             ; dx cos y - dz sin y
    LD A,2                ; right
    JP P,sa_side
    LD A,3                ; left
sa_side:
    CALL snd_start
sa_out:
    POP IY
    POP IX
    RET
snd_id:     DB 0
snd_vol:    DB 0
snd_dx:     DW 0
snd_dz:     DW 0

; snd_start: X3 START of sound snd_id on channel A at volume snd_vol, once.
snd_start:
    LD (snd_req+8),A      ; the channel
    LD A,(snd_id)
    ADD A,A
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,snd_table+5
    ADD HL,DE             ; its entry: offset (u32), length (u16), loops, volume
    LD E,(HL)
    INC HL
    LD D,(HL)             ; the offset's low word (the bank is under 64 KB)
    INC HL
    INC HL
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)             ; its length
    INC HL
    INC HL
    LD (snd_req+14),BC
    ; its page and the offset in it
    LD A,D
    RLCA
    RLCA
    AND 3
    ADD A,SND_PAGE & 255
    LD (snd_req+10),A
    LD A,SND_PAGE >> 8
    LD (snd_req+11),A
    LD A,D
    AND 0x3F
    LD (snd_req+13),A
    LD A,E
    LD (snd_req+12),A
    ; the volume: the sound's own, scaled by snd_vol / 64, then by CFG_VOL / 4
    LD E,(HL)
    LD A,(snd_vol)
    LD D,A
    CALL snd_scale
    LD E,A
    LD A,(CFG_VOL)
    CP 4
    JR C,ss_vok
    LD A,4
ss_vok:
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD D,A
    CALL snd_scale
    LD (snd_req+28),A
    ; the request, then its reply (not waited on beyond the card's ready)
    LD BC,0x789D
    LD A,1
    OUT (C),A
    LD HL,snd_req
    LD B,0x79
    LD D,32
ss_out:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,ss_out
    LD B,0x78
    LD A,2
    OUT (C),A
    LD DE,0
ss_wait:
    IN A,(C)
    BIT 3,A
    JR NZ,ss_end
    DEC DE
    LD A,D
    OR E
    JR NZ,ss_wait
ss_end:
    LD A,3
    OUT (C),A
    RET
; snd_scale: A = E x D / 64 (both 0-64).
snd_scale:
    LD HL,0
    LD A,D
    OR A
    JR Z,sc_done
    LD B,A
    LD D,0
sc_add:
    ADD HL,DE
    DJNZ sc_add
sc_done:
    ADD HL,HL
    ADD HL,HL
    LD A,H                ; x 4 / 256 = / 64
    RET
; snd_req: the START request: 1, 1, 24, 0, a tag; channel, 0, page, offset,
; length (u32), the loop's start and length (0: once), the period, volume.
snd_req:
    DB 1,1,24,0, 0,0,0,0
    DB 0,0, 0,0, 0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0
    DW 1608
    DB 0,0,0,0
