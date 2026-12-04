; ===========================================================================
; szrtlib.inc -- the unit runtime's calls (hc2000-side-processes)
;
; What it is:  the output buffer, its delivery to the process's page, the
;              mailbox messages and the end, for szrt.inc (a process of its
;              own) and szcpm.inc (a CP/M program on a side Z80). The
;              includer sets SzBuf, SzBufEnd, SzHeadAt, SzMsg, SzLocal and
;              SzLocalData; the OUTPUT descriptor is always at SzDesc, BFF0h,
;              where the controller reads it.
; Interface:   see szrt.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
SzExit:
    LD (SzDesc+5),A
    LD A,1
    LD (SzDesc+4),A               ; the last delivery: the page says ended
    CALL SzDeliver
SzEnded:
    HALT
    JR SzEnded

SzPutc:
    PUSH HL
    LD HL,(SzHeadAt)
    LD (HL),A
    INC HL
    LD (SzHeadAt),HL
    CP 10
    JR Z,SzPutcFlush
    LD A,H
    CP SzBufEnd/256
    JR C,SzPutcDone
    LD A,L
    CP SzBufEnd&0xFF
    JR C,SzPutcDone
SzPutcFlush:
    CALL SzFlush
SzPutcDone:
    POP HL
    RET

SzPuts:
    LD A,(HL)
    INC HL
    OR A
    RET Z
    CALL SzPutc
    JR SzPuts

SzWrite:
    LD A,B
    OR C
    RET Z
    LD A,(HL)
    INC HL
    CALL SzPutc
    DEC BC
    JR SzWrite

SzFlush:
    PUSH BC
    PUSH DE
    PUSH HL
    XOR A
    LD (SzDesc+4),A
    CALL SzDeliver
    POP HL
    POP DE
    POP BC
    RET

; SzDeliver: the buffer (SzBuf up to SzHeadAt) to the page, with the flags and
; exit code already in the descriptor. The unit is parked until it is in the
; page (at once when there is room). Clobbers AF, BC, HL.
SzDeliver:
    LD HL,SzBuf
    LD (SzDesc),HL
    LD HL,(SzHeadAt)
    LD BC,SzBuf
    OR A
    SBC HL,BC
    LD (SzDesc+2),HL
    LD A,H
    OR L
    JR NZ,SzDeliverOut
    LD A,(SzDesc+4)
    OR A
    RET Z                         ; nothing, and not the end
SzDeliverOut:
    LD BC,SzLocal
    LD A,8                        ; OUTPUT
    OUT (C),A
    LD HL,SzBuf
    LD (SzHeadAt),HL
    RET

SzRecv:
    CALL SzFlush
SzRecvWait:
    CALL SzPoll
    RET NZ
    LD BC,SzLocal
    LD A,6                        ; WAIT: parked until a message comes
    OUT (C),A
    JR SzRecvWait

SzPoll:
    LD BC,SzLocal
    IN A,(C)
    AND 1                         ; a message in the inbox?
    RET Z
    LD A,4                        ; RX_REWIND
    OUT (C),A
    LD HL,SzMsg
    LD E,73
    LD BC,SzLocalData
SzPollRead:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,SzPollRead
    LD BC,SzLocal
    LD A,5                        ; RX_CLEAR
    OUT (C),A
    LD HL,SzMsg+9
    LD A,(SzMsg)
    LD B,A
    OR 1                          ; NZ: a message (perhaps empty)
    RET
