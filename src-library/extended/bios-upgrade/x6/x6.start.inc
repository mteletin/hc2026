; ===========================================================================
; x6.start.inc -- start the X6 network card's driver from any CP/M program
;
; What it is:  NETX6's start-up as one routine a program calls when the
;              driver does not answer: load the driver job (x6.driver.asm)
;              into X5 driver unit 18, map the unit's memory, hand it the
;              card, start it. The steps and their order are NETX6's
;              (x6.init.asm); what to say about the outcome is the caller's.
; Builds:      nothing on its own; a program INCLUDEs it once, after
;              x6.client.inc (whose routines it uses), where its code may
;              sit. The driver image is part of it.
; Runs on:     extended HC2000 with the full X5; on anything else x6_start
;              refuses without touching a root port (x6_machine first).
; Interface:   x6_start: Out: A = 0 the driver is started now; 1 unit 18
;                already has a job (nothing changed); 2 not an HC2000 with
;                its supplied BIOS; 3 no valid identity record; 4 no X5; 5
;                no driver unit 18 (the X5 has fewer than 2 driver units); 6
;                no X6 card; 7 the card belongs to another driver unit; 8 the
;                root refused a step: x6s_step points at its name ('$'-ended)
;                and x6s_code holds the root's result (0xFE: no reply).
;                Clobbers everything.
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal; the
;              steps are x6.init.asm's.
; ===========================================================================

X6S_CARD     EQU 6
X6S_FROM     EQU 17
X6S_PAGE     EQU 832+(X6_DRIVER_UNIT-17)*4

x6_start:
    CALL x6_machine
    OR A
    JR Z,x6s_unit
    INC A
    RET
; Unit 18 must exist and be reset and stopped; one that has a job keeps it.
x6s_unit:
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    CP X6_ROOT_NOTFOUND
    LD C,5
    JP Z,x6s_out
    OR A
    LD DE,x6s_name_query
    JP NZ,x6s_refused
    LD A,(x6_rhdr+2)
    CP X6_LIFE_RESET
    LD C,1
    JP NZ,x6s_out
; LOAD the image at address 0, then QUERY for the new execution epoch.
    LD A,X6_OP_LOAD
    LD HL,x6s_load
    LD DE,x6s_load_end-x6s_load
    CALL x6_root
    OR A
    LD DE,x6s_name_load
    JP NZ,x6s_refused
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,x6s_name_query
    JP NZ,x6s_refused
; MAP the unit's four slots onto its pages, naming its execution epoch and
; its current map epoch (MAP_OBSERVE, payload offset 64).
    LD A,X6_OP_MAP_OBSERVE
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    LD DE,x6s_name_map
    JP NZ,x6s_refused
    LD HL,x6_hdr+24
    LD DE,x6s_map
    LD BC,8
    LDIR
    LD HL,x6_rdata+64
    LD DE,x6s_map+8
    LD BC,8
    LDIR
    LD A,X6_OP_MAP
    LD HL,x6s_map
    LD DE,x6s_map_end-x6s_map
    CALL x6_root
    OR A
    LD DE,x6s_name_map
    JP NZ,x6s_refused
; HANDOFF the card from unit 17 to unit 18; "not found" is no card.
    LD HL,X6S_FROM
    CALL x6_query
    OR A
    LD DE,x6s_name_query
    JP NZ,x6s_refused
    LD A,X6_OP_HANDOFF
    LD HL,x6s_handoff
    LD DE,6
    CALL x6_root
    CP X6_ROOT_NOTFOUND
    LD C,6
    JP Z,x6s_out
    CP X6_ROOT_STATE
    LD C,7
    JP Z,x6s_out
    OR A
    LD DE,x6s_name_handoff
    JP NZ,x6s_refused
; START unit 18 at address 0.
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,x6s_name_query
    JP NZ,x6s_refused
    LD A,X6_OP_START
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    LD DE,x6s_name_start
    JP NZ,x6s_refused
    LD C,0
x6s_out:
    LD A,C
    RET
x6s_refused:
    LD (x6s_code),A
    LD (x6s_step),DE
    LD A,8
    RET

; The requests' fixed parts: HANDOFF (source unit, target unit, card), MAP
; (the epochs, filled in, then four arena slots, read / write / execute).
x6s_handoff:
    DW X6S_FROM,X6_DRIVER_UNIT,X6S_CARD
x6s_map:
    DS 16,0
    DB 2,7
    DW X6S_PAGE,0
    DS 10,0
    DB 2,7
    DW X6S_PAGE+1,0
    DS 10,0
    DB 2,7
    DW X6S_PAGE+2,0
    DS 10,0
    DB 2,7
    DW X6S_PAGE+3,0
    DS 10,0
x6s_map_end:
x6s_name_query:   DB "QUERY$"
x6s_name_load:    DB "LOAD$"
x6s_name_map:     DB "MAP$"
x6s_name_handoff: DB "HANDOFF$"
x6s_name_start:   DB "START$"
x6s_step:         DW 0
x6s_code:         DB 0

; The LOAD payload: offset 0, a zero word, the image length (u32), then the
; driver image, assembled for address 0.
x6s_load:
    DW 0,0
    DW x6s_image_end-x6s_image,0
x6s_image:
    INCLUDE "x6.driver.asm"
x6s_image_end:
x6s_load_end:
    ASSERT x6s_image_end-x6s_image == x6d_end
