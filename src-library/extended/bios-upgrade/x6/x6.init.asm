; ===========================================================================
; x6.init.asm -- NETX6.COM, start the X6 network card's driver on unit 18
;
; What it is:  the installer of the X6 network card. On an extended HC2000
;              with the full X5 and the X6 card it loads the driver job
;              (x6.driver.asm) into driver unit 18, maps the unit's memory,
;              hands it the card, starts it, and asks the card HELLO through
;              it: the last line says whether the owner's outbound gateway
;              is on. From then on any CP/M program reaches the network with
;              x6.client.inc. CP/M itself is not changed: no BIOS vector, no
;              memory below the CCP.
; Builds:      NETX6.COM, assembled by Hc2000.Asm (the X6 guest tests put it
;              on the boot disk). The driver image is part of the COM: the
;              driver source assembles for address 0 in its own PHASE block
;              and is INCLUDEd below, behind the 8-byte LOAD header, so the
;              LOAD payload is one run of bytes in the COM.
; Runs on:     extended HC2000, profile hc2000-v2-paged-expansion-x5-v1 with
;              at least 2 driver units and the X6 card, on the supplied
;              CP/M 2.2; loads at ORG 0x0100 and returns to the CCP. It
;              refuses, changing nothing, on any other machine, without the
;              X5, without driver unit 18; it says why when the card is
;              missing; a second run says ALREADY INSTALLED and changes
;              nothing. NETX6 R replaces a running driver with this one
;              (a driver rebuilt on the machine with HCASM, say): the
;              running image is paused and copied out, the unit is reset
;              (it keeps its card and its map), the new image is loaded and
;              started, and HELLO through it must answer; when it does not,
;              the previous image is put back and started again.
; Interface:   CP/M transient; the argument R asks for a reload (above). Reads the stock BIOS signature
;              (memory) and the machine identity record (through
;              src-library/shared/machineid/1/machineid.inc) with
;              x6_machine, and talks to the X5 root and the driver through
;              x6.client.inc. Root steps,
;              in order: unit 18 QUERY, LOAD (op 4), QUERY, MAP_OBSERVE
;              (op 16, for the map epoch), MAP (op 14: four Arena slots,
;              read / write / execute, pages 836..839); unit 17 QUERY,
;              HANDOFF (op 15: card 6 from unit 17 to unit 18); unit 18
;              QUERY, START (op 7). A reload: unit 18 PAUSE (op 6), COPY
;              (op 5) in X6_RDATA_MAX pieces, RESET (op 2), LOAD, START;
;              and to go back RESET, LOAD of the copy, START. BDOS 2 and 9.
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal.
; ===========================================================================
ORG 0x0100

Bdos EQU 5
Cr   EQU 13
Lf   EQU 10
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"

; The X6 card's id, the unit the HANDOFF moves it from (the first driver
; unit: the root's initial owner table is empty, so any driver unit may give
; an unowned card away), and unit 18's four arena pages: the driver pages
; start at page 832, four per driver unit from unit 17.
X6Card      EQU 6
HandoffFrom EQU 17
; The root operations a reload adds to x6.client.inc's.
X6_OP_RESET EQU 2
X6_OP_COPY  EQU 5
X6_OP_PAUSE EQU 6
DriverPage  EQU 832+(X6_DRIVER_UNIT-17)*4

; Entry from the CCP: own stack, and back to the CCP with its stack. The
; command tail (0x80: its length, then the text the CCP upper-cased) asks for
; a reload when its first word starts with R.
    LD (CcpSp),SP
    LD SP,Stack
    LD HL,0x0080
    LD B,(HL)
Entry0:
    INC HL
    LD A,B
    OR A
    JR Z,Entry1
    DEC B
    LD A,(HL)
    CP ' '
    JR Z,Entry0
    CP 'R'
    JR NZ,Entry1
    LD (ReloadAsked),A
Entry1:
    CALL Install
    LD SP,(CcpSp)
    RET

; ---------------------------------------------------------------------------
; Install: every step prints its own outcome and returns.
;
; 1. An extended HC2000 with the X5 (x6_machine): by memory first, so no
; port is read on a machine that is not an HC2000 with its supplied BIOS (a
; COBRA's ports would misread), then a valid identity record with the X5's
; capability bit.
Install:
    CALL x6_machine
    CP 1
    LD DE,NotHc
    JP Z,Say
    CP 2
    LD DE,NotExtended
    JP Z,Say
    CP 3
    LD DE,NoX5
    JP Z,Say

; 2. Unit 18 must exist (the X5 composed with at least 2 driver units) and
; be reset and stopped. A unit that is running, waiting for mail or paused
; already has a job: the first NETX6 put it there, and nothing is changed.
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    CP X6_ROOT_NOTFOUND
    LD DE,NoDriver
    JP Z,Say
    OR A
    LD DE,StepQuery
    JP NZ,Refused
    LD A,(x6_rhdr+2)
    CP X6_LIFE_RESET
    JR Z,Install3
    LD A,(ReloadAsked)
    OR A
    LD DE,Already
    JP Z,Say
    JP Reload
Install3:

; 3. LOAD the driver image at address 0. Loading bumps the unit's execution
; epoch, so QUERY again before the next step.
    LD A,X6_OP_LOAD
    LD HL,LoadPayload
    LD DE,LoadEnd-LoadPayload
    CALL x6_root
    OR A
    LD DE,StepLoad
    JP NZ,Refused
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,StepQuery
    JP NZ,Refused

; 4. MAP the unit's four slots onto its own pages. The MAP names the unit's
; execution epoch (from the QUERY) and its current map epoch, which
; MAP_OBSERVE reports at payload offset 64.
    LD A,X6_OP_MAP_OBSERVE
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    LD DE,StepMap
    JP NZ,Refused
    LD HL,x6_hdr+24
    LD DE,MapPayload
    LD BC,8
    LDIR
    LD HL,x6_rdata+64
    LD DE,MapPayload+8
    LD BC,8
    LDIR
    LD A,X6_OP_MAP
    LD HL,MapPayload
    LD DE,MapEnd-MapPayload
    CALL x6_root
    OR A
    LD DE,StepMap
    JP NZ,Refused

; 5. HANDOFF the X6 card from unit 17 to unit 18, asked of unit 17. "Not
; found" is a machine without the card.
    LD HL,HandoffFrom
    CALL x6_query
    OR A
    LD DE,StepQuery
    JP NZ,Refused
    LD A,X6_OP_HANDOFF
    LD HL,HandoffPayload
    LD DE,6
    CALL x6_root
    CP X6_ROOT_NOTFOUND
    LD DE,NoCard
    JP Z,Say
    CP X6_ROOT_STATE
    LD DE,CardOwned
    JP Z,Say
    OR A
    LD DE,StepHandoff
    JP NZ,Refused

; 6. START unit 18 at address 0.
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,StepQuery
    JP NZ,Refused
    LD A,X6_OP_START
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
    LD DE,StepStart
    JP NZ,Refused

; 7. HELLO through the driver: the reply's payload is version, slots, the
; largest data payload and the gateway (1 on, 0 off).
    CALL Hello
    LD DE,NoAnswer
    JP NZ,Say
; Answered: what the card made of HELLO, and the gateway.
Answered:
    LD A,(x6_reply+2)
    CP 3
    LD DE,NoHost
    JP Z,Say
    OR A
    LD DE,HelloRefused
    JP NZ,Say
    LD A,(x6_reply+3)
    CP 4
    LD DE,HelloRefused
    JP C,Say
    LD A,(x6_reply+7)
    OR A
    LD DE,ReadyOff
    JP Z,Say
    LD DE,ReadyOn
    JP Say

; Hello: HELLO through the driver on unit 18. Out: Z = it answered (the
; reply is in x6_reply), NZ = no reply came. Clobbers everything.
Hello:
    LD HL,HelloFrame
    LD D,4
    CALL x6_call
    OR A
    RET

; ---------------------------------------------------------------------------
; Reload (NETX6 R while a driver runs on unit 18). The running image is
; paused and copied out (FallbackSize bytes from address 0, in X6_RDATA_MAX
; pieces) so it can go back; the unit is reset, which leaves it its card and
; its map; this NETX6's image is loaded and started and must answer HELLO.
; If it does not, the unit is reset again and the copy goes back.
Reload:
    LD A,X6_OP_PAUSE
    LD DE,StepPause
    CALL UnitOp
    JP NZ,Refused
    LD HL,0
    LD (CopyAt),HL
ReloadCopy:
    LD HL,(CopyAt)
    LD (CopyPayload),HL
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,StepQuery
    JP NZ,Refused
    LD A,X6_OP_COPY
    LD HL,CopyPayload
    LD DE,8
    CALL x6_root
    OR A
    LD DE,StepCopy
    JP NZ,Refused
    LD HL,(CopyAt)
    LD DE,FallbackImage
    ADD HL,DE
    EX DE,HL
    LD HL,x6_rdata
    LD BC,X6_RDATA_MAX
    LDIR
    LD HL,(CopyAt)
    LD DE,X6_RDATA_MAX
    ADD HL,DE
    LD (CopyAt),HL
    LD DE,-FallbackSize
    ADD HL,DE
    JR NC,ReloadCopy
    LD HL,0
    LD (FallbackPayload),HL
    LD (FallbackPayload+2),HL
    LD (FallbackPayload+6),HL
    LD HL,FallbackSize
    LD (FallbackPayload+4),HL
; The new image in place of the old.
    LD HL,LoadPayload
    LD DE,LoadEnd-LoadPayload
    CALL Replace
    JP NZ,Refused
    CALL Hello
    JR NZ,ReloadBack
    LD DE,Reloaded
    CALL Print
    JP Answered
; It did not answer: the copy goes back.
ReloadBack:
    LD HL,FallbackPayload
    LD DE,FallbackSize+8
    CALL Replace
    JP NZ,Refused
    CALL Hello
    LD DE,PutBack
    JP Z,Say
    LD DE,NoneAnswers
    JP Say

; Replace: reset unit 18, LOAD the payload at HL (DE bytes, the LOAD header
; first) and START it. Out: Z done; NZ refused, with A = the root's result
; and DE = the step's name. Clobbers everything.
Replace:
    LD (ReplaceAt),HL
    LD (ReplaceLength),DE
    LD A,X6_OP_RESET
    LD DE,StepReset
    CALL UnitOp
    RET NZ
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    LD DE,StepQuery
    RET NZ
    LD A,X6_OP_LOAD
    LD HL,(ReplaceAt)
    LD DE,(ReplaceLength)
    CALL x6_root
    OR A
    LD DE,StepLoad
    RET NZ
    LD A,X6_OP_START
    LD DE,StepStart
; UnitOp: A = a root operation with no payload, DE = its name: QUERY unit 18,
; then the operation. Out: Z accepted; NZ with A = the result, DE kept.
UnitOp:
    PUSH DE
    PUSH AF
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    POP BC
    OR A
    JR NZ,UnitOpEnd
    LD A,B
    LD HL,0
    LD DE,0
    CALL x6_root
    OR A
UnitOpEnd:
    POP DE
    RET

; Say: print the text at DE (BDOS 9) and end.
Say:
    LD C,9
    JP Bdos

; Refused: "NETX6: THE X5 REFUSED <step>, CODE <n>." with DE = the step's
; name and A = the root's result (0xFE: no reply).
Refused:
    PUSH AF
    PUSH DE
    LD DE,RefusedText
    CALL Print
    POP DE
    CALL Print
    LD DE,CodeText
    CALL Print
    POP AF
    CALL Hex8
    LD DE,EndText
    JR Say

; Hex8: print A as two hex digits. Clobbers A.
Hex8:
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    CALL Nibble
    POP AF
; Nibble: print the low four bits of A as one hex digit. Clobbers A.
Nibble:
    AND 0x0F
    ADD A,'0'
    CP '9'+1
    JR C,PutC
    ADD A,7
; PutC: BDOS 2 for the character in A; keeps BC, DE, HL.
PutC:
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,2
    CALL Bdos
    POP HL
    POP DE
    POP BC
    RET

; Print: BDOS 9, DE = text ending in '$'; keeps BC, HL.
Print:
    PUSH BC
    PUSH HL
    LD C,9
    CALL Bdos
    POP HL
    POP BC
    RET

; ---------------------------------------------------------------------------
; The requests' fixed parts. HelloFrame: X6 HELLO, no payload.
; HandoffPayload: source unit, target unit, card (u16 each). MapPayload: the
; expected execution and map epochs (filled in step 4), then four slot
; records: kind 2 (arena), caps 7 (read, write, execute), the page (u32), 10
; zero bytes.
HelloFrame:
    DB 1,X6_HELLO,0,0
HandoffPayload:
    DW HandoffFrom,X6_DRIVER_UNIT,X6Card
MapPayload:
    DS 16,0
    DB 2,7
    DW DriverPage,0
    DS 10,0
    DB 2,7
    DW DriverPage+1,0
    DS 10,0
    DB 2,7
    DW DriverPage+2,0
    DS 10,0
    DB 2,7
    DW DriverPage+3,0
    DS 10,0
MapEnd:

ReadyOn:     DB "NETX6: X6 NETWORK READY, GATEWAY ON.",Cr,Lf,'$'
ReadyOff:    DB "NETX6: X6 NETWORK READY, GATEWAY OFF.",Cr,Lf,'$'
Already:     DB "NETX6: ALREADY INSTALLED.",Cr,Lf,'$'
NotHc:       DB "NETX6: NOT AN HC2000 WITH ITS SUPPLIED BIOS; NOTHING CHANGED.",Cr,Lf,'$'
NotExtended: DB "NETX6: NOT AN EXTENDED HC2000; NOTHING CHANGED.",Cr,Lf,'$'
NoX5:        DB "NETX6: NO X5 ON THIS MACHINE; NOTHING CHANGED.",Cr,Lf,'$'
NoDriver:    DB "NETX6: NO DRIVER UNIT 18 (THE X5 NEEDS 2 DRIVER UNITS); NOTHING CHANGED.",Cr,Lf,'$'
NoCard:      DB "NETX6: NO X6 NETWORK CARD ON THIS MACHINE; THE DRIVER WAS NOT STARTED.",Cr,Lf,'$'
CardOwned:   DB "NETX6: THE X6 CARD BELONGS TO ANOTHER DRIVER UNIT; THE DRIVER WAS NOT STARTED.",Cr,Lf,'$'
NoAnswer:    DB "NETX6: THE DRIVER DID NOT ANSWER.",Cr,Lf,'$'
Reloaded:    DB "NETX6: THE NEW DRIVER RUNS ON UNIT 18.",Cr,Lf,'$'
PutBack:     DB "NETX6: THE NEW DRIVER DID NOT ANSWER; THE PREVIOUS ONE RUNS AGAIN.",Cr,Lf,'$'
NoneAnswers: DB "NETX6: NEITHER THE NEW DRIVER NOR THE PREVIOUS ONE ANSWERED.",Cr,Lf,'$'
NoHost:      DB "NETX6: THE X6 CARD HAS NO HOST SIDE.",Cr,Lf,'$'
HelloRefused: DB "NETX6: THE X6 CARD REFUSED HELLO.",Cr,Lf,'$'
RefusedText: DB "NETX6: THE X5 REFUSED $"
CodeText:    DB ", CODE $"
EndText:     DB ".",Cr,Lf,'$'
StepQuery:   DB "QUERY$"
StepLoad:    DB "LOAD$"
StepMap:     DB "MAP$"
StepHandoff: DB "HANDOFF$"
StepStart:   DB "START$"
StepPause:   DB "PAUSE$"
StepCopy:    DB "COPY$"
StepReset:   DB "RESET$"
ReloadAsked: DB 0
CopyAt:      DW 0
ReplaceAt:   DW 0
ReplaceLength: DW 0
; COPY's payload: the address (u16), a zero u16, the length (u32).
CopyPayload: DW 0,0,X6_RDATA_MAX,0

; The identity bank's routines (machineid.inc) and the X6 client
; (x6.client.inc), which fills its own copy of the record.
    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "x6.client.inc"

CcpSp:
    DW 0
; The stack: 128 bytes below Stack.
    DS 128
Stack:

; The LOAD payload: offset 0 (u16), a zero u16, the image length (u32),
; then the driver image itself, assembled for address 0.
LoadPayload:
    DW 0,0
    DW DriverEnd-DriverImage,0
DriverImage:
    INCLUDE "x6.driver.asm"
DriverEnd:
LoadEnd:
    ASSERT DriverEnd-DriverImage == x6d_end
    ASSERT $ < 0x2000

; A reload's copy of the running image, as a LOAD payload, in the memory
; past the program (not part of the COM): the header, then FallbackSize
; bytes from the unit's address 0, room for any driver of up to that size.
FallbackSize    EQU 22*X6_RDATA_MAX
FallbackPayload EQU LoadEnd
FallbackImage   EQU FallbackPayload+8
    ASSERT x6d_end <= FallbackSize
    ASSERT FallbackImage+FallbackSize < 0x4000
