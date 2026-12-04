; ===========================================================================
; netrate.asm -- NETRATE.COM, move a counted run of bytes through the X6 card
;
; What it is:  the X6 card's throughput tool. NETRATE HOST PORT R COUNT
;              opens a TCP session and receives COUNT bytes the far end
;              sends, 56 bytes per RECV, as fast as the path allows;
;              NETRATE HOST PORT S COUNT sends COUNT bytes, 60 per SEND, and
;              then waits for the far end's answer (one byte or more), so
;              the session is not closed while sent bytes are still on
;              their way. It prints the count moved and closes the session.
;              It keeps no clock: the bytes per second are measured from
;              outside, on the machine's own master ticks, at the labels
;              RateCall (each data request starts), RateFirst (the first
;              bytes moved), RateEmpty (a RECV that came back empty) and
;              RateDone (the count is reached).
; Builds:      NETRATE.COM, assembled by Hc2000.Asm (the X6 throughput guest
;              test, tests/Hc2000.App.Tests/X6ThroughputGuestTests.cs, puts
;              it on the boot disk and reads the labels' addresses from the
;              assembly).
; Runs on:     extended HC2000 with the full X5 and the X6 card, after
;              NETX6; loads at ORG 0x0100 and returns to the CCP.
; Interface:   CP/M transient. Command tail (0x0080): HOST PORT R|S COUNT,
;              separated by spaces (the CCP has made it upper case); PORT
;              and COUNT are 1..65535. X6 ops (through x6_call,
;              x6.client.inc): PARAM 0x10, OPEN 0x11, STATUS 0x12, SEND
;              0x13, RECV 0x14, CLOSE 0x16. BDOS 2 and 9.
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal.
; ===========================================================================
ORG 0x0100

Bdos EQU 5
Cr   EQU 13
Lf   EQU 10
Tail EQU 0x0080
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"

; The session slot, the bytes per RECV and per SEND, and how long to wait by
; the clock (clock.inc, the same at every speed): for the connection, the
; first byte and the far end's answer, each empty look waiting for the next
; interrupt; and, once bytes flow, for the next ones, asking again at once
; and looking at the clock every 32nd time.
Slot      EQU 1
RecvMax   EQU 56
SendMax   EQU 60
WaitMs    EQU 15000
FlowMs    EQU 10000
HostPiece EQU 59

; Entry from the CCP: own stack, and back to the CCP with its stack.
    LD (CcpSp),SP
    LD SP,Stack
    CALL Main
    LD SP,(CcpSp)
    RET

; ---------------------------------------------------------------------------
; Main: parse, connect, move the bytes one way, report, close.
Main:
    CALL Parse
    LD DE,Usage
    JP NZ,Print
    CALL Connect
    RET NZ
    LD A,(Mode)
    CP 'S'
    JR Z,MainSend
    CALL Receive
    JR NZ,Close
    LD DE,ReceivedText
    JR MainReport
MainSend:
    CALL Send
    JR NZ,Close
    CALL Answer
    LD DE,SentText
MainReport:
    CALL Print
    LD HL,(Done)
    CALL DecHL
    LD DE,BytesText
    CALL Print
; Close: CLOSE frees the slot.
Close:
    LD A,X6_CLOSE
    LD B,0
    CALL Ask
    RET NZ
    LD DE,ClosedText
    JP Print

; ---------------------------------------------------------------------------
; Connect: PARAM (clear, the host in pieces, the port, kind 0 = TCP), OPEN,
; then STATUS until open. Out: Z open; NZ with the reason printed (and the
; slot closed when it was opened).
Connect:
    XOR A
    LD (Request+4),A
    LD A,X6_PARAM
    LD B,1
    CALL Ask
    RET NZ
    LD HL,(HostPtr)
    LD (Piece),HL
    LD A,(HostLen)
    LD (Left),A
ConnectHost:
    LD A,(Left)
    OR A
    JR Z,ConnectPort
    CP HostPiece+1
    JR C,ConnectPiece
    LD A,HostPiece
ConnectPiece:
    LD C,A
    LD B,0
    PUSH BC
    LD HL,(Piece)
    LD DE,Request+5
    LDIR
    LD (Piece),HL
    POP BC
    LD A,(Left)
    SUB C
    LD (Left),A
    LD A,1
    LD (Request+4),A
    LD B,C
    INC B
    LD A,X6_PARAM
    CALL Ask
    RET NZ
    JR ConnectHost
ConnectPort:
    LD A,2
    LD (Request+4),A
    LD HL,(Port)
    LD (Request+5),HL
    LD A,X6_PARAM
    LD B,3
    CALL Ask
    RET NZ
    LD HL,0x0003
    LD (Request+4),HL
    LD A,X6_PARAM
    LD B,2
    CALL Ask
    RET NZ
    LD A,X6_OPEN
    LD B,0
    CALL Ask
    RET NZ
    LD DE,Deadline
    LD HL,WaitMs
    CALL clock_set
ConnectStatus:
    LD A,X6_STATUS
    LD B,0
    CALL Ask
    JR NZ,ConnectFailed
    LD A,(x6_reply+4)
    CP 2
    RET Z
    CP 1
    JR NZ,ConnectFailed
    LD DE,Deadline
    CALL clock_pause
    JR NC,ConnectStatus
ConnectFailed:
    LD DE,NotOpen
    CALL Print
    CALL Close
    OR 1
    RET

; ---------------------------------------------------------------------------
; Receive: RECV 56 at a time until Done reaches Count. Out: Z done; NZ with
; the reason printed.
Receive:
    LD DE,Deadline
    LD HL,WaitMs
    CALL clock_set
ReceiveNext:
    LD A,RecvMax
    LD (Request+4),A
    LD A,X6_RECV
    LD B,1
    CALL Move
    CALL NZ,Refusal
    RET NZ
    LD A,(x6_reply+3)
    OR A
    JR Z,ReceiveEmpty
    CALL First
    LD A,(x6_reply+3)
    CALL Add
    JR C,ReceiveNext
    JP RateDone
; RateEmpty: nothing waiting. Before the first byte that is the far end
; still on its way, so pause; once bytes flow, ask again at once.
ReceiveEmpty:
RateEmpty:
    LD DE,Deadline
    LD A,(Moved)
    OR A
    JR NZ,ReceiveFlow
    CALL clock_pause
    JR NC,ReceiveNext
    JR ReceiveStalled
ReceiveFlow:
    CALL FlowLook
    JR NC,ReceiveNext
ReceiveStalled:
    LD DE,Stalled
    CALL Print
    OR 1
    RET

; Send: SEND up to 60 at a time until Done reaches Count. A "busy" reply
; (the host's send queue is full) is asked again. Out: Z done; NZ with the
; reason printed. The bytes are the pattern in Request+4.
Send:
    LD HL,Request+4
    LD B,SendMax
    LD A,'0'
SendFill:
    LD (HL),A
    INC HL
    INC A
    DJNZ SendFill
    LD DE,Deadline
    LD HL,FlowMs
    CALL clock_set
SendNext:
; Chunk = the smaller of SendMax and Count - Done (which is not zero here).
    LD HL,(Count)
    LD DE,(Done)
    OR A
    SBC HL,DE
    LD A,H
    OR A
    LD A,SendMax
    JR NZ,SendChunk
    LD A,L
    CP SendMax+1
    JR C,SendChunk
    LD A,SendMax
SendChunk:
    LD (Chunk),A
    LD B,A
    LD A,X6_SEND
    CALL Move
    JR Z,SendTaken
    CP 2
    CALL NZ,Refusal
    RET NZ
    CALL FlowLook
    JR NC,SendNext
    LD DE,Stalled
    CALL Print
    OR 1
    RET
SendTaken:
    CALL First
    LD A,(Chunk)
    CALL Add
    JR C,SendNext
; RateDone: the count is reached, Z.
RateDone:
    XOR A
    RET

; Answer: after sending, RECV until the far end sends something back, with
; a wait for the next interrupt between empty polls, so CLOSE does not cut
; off bytes the host has taken but not yet written out. A far end that never
; answers ends the wait after WaitMs.
Answer:
    LD DE,Deadline
    LD HL,WaitMs
    CALL clock_set
AnswerNext:
    LD A,RecvMax
    LD (Request+4),A
    LD A,X6_RECV
    LD B,1
    CALL Ask
    RET NZ
    LD A,(x6_reply+3)
    OR A
    RET NZ
    LD DE,Deadline
    CALL clock_pause
    JR NC,AnswerNext
    RET

; Move: one data request, through Req. RateCall is where every RECV and SEND
; of the measured run starts.
Move:
RateCall:
    JP Req

; First: the first request that moved bytes passes RateFirst, once.
; Clobbers A.
First:
    LD A,(Moved)
    OR A
    RET NZ
RateFirst:
    LD A,1
    LD (Moved),A
    RET

; Add: Done += A. Out: carry while Done is still below Count. Every request
; that moved bytes marks progress, so the wait for the next ones starts again
; (FlowLook). Clobbers A, DE, HL.
Add:
    LD E,A
    LD D,0
    LD HL,(Done)
    ADD HL,DE
    LD (Done),HL
    LD DE,(Count)
    OR A
    SBC HL,DE
    LD A,1
    LD (Progress),A
    RET

; ---------------------------------------------------------------------------
; Req: one X6 request on the slot. A = op, B = payload length (the payload
; already at Request+4); the frame head is [1, op, length, slot]. Out: A =
; the reply's result (0 OK, Z), or 0xFE when the driver does not answer;
; nothing printed. Clobbers everything.
Req:
    LD (AskOp),A
    LD HL,Request
    LD (HL),1
    INC HL
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    LD (HL),Slot
    LD A,B
    ADD A,4
    LD D,A
    LD HL,Request
    CALL x6_call
    OR A
    JR NZ,ReqNoDriver
    LD A,(x6_reply+2)
    OR A
    RET
ReqNoDriver:
    LD A,0xFE
    OR A
    RET

; Ask: Req, with any refusal printed. Out: Z when the result is OK.
Ask:
    CALL Req
    RET Z
; Refusal: print why the request in AskOp failed (A = its result) and
; return NZ: "NETRATE: <OP> REFUSED: <WHY>." or the no-driver line.
Refusal:
    CP 0xFE
    JR NZ,RefusalResult
    LD DE,NoDriver
    CALL Print
    OR 1
    RET
RefusalResult:
    PUSH AF
    LD DE,Prefix
    CALL Print
    LD A,(AskOp)
    LD DE,OpNames
    CALL NameOf
    CALL Print
    LD DE,RefusedText
    CALL Print
    POP AF
    LD DE,ResultNames
    CALL NameOf
    CALL Print
    LD DE,EndText
    CALL Print
    OR 1
    RET

; NameOf: DE = a list of eight '$'-ended names, A = the index (its low 3
; bits). Out: DE = that name. Clobbers A, B.
NameOf:
    AND 0x07
    RET Z
    LD B,A
NameSkip:
    LD A,(DE)
    INC DE
    CP '$'
    JR NZ,NameSkip
    DJNZ NameSkip
    RET

; ---------------------------------------------------------------------------
; Parse: the tail is HOST PORT R|S COUNT. Out: Z when all four are there
; (HostPtr / HostLen, Port, Mode, Count), NZ otherwise. The tail is copied to
; Line and ended with a zero first.
Parse:
    LD A,(Tail)
    LD C,A
    LD B,0
    LD HL,Tail+1
    LD DE,Line
    OR A
    JR Z,ParseCopied
    LDIR
ParseCopied:
    XOR A
    LD (DE),A
    LD HL,Line
    CALL Skip
    LD (HostPtr),HL
    CALL Word
    OR A
    JR Z,ParseBad
    LD (HostLen),A
    CALL Skip
    CALL Number
    JR NZ,ParseBad
    LD (Port),DE
    CALL Skip
    LD A,(HL)
    CP 'R'
    JR Z,ParseMode
    CP 'S'
    JR NZ,ParseBad
ParseMode:
    LD (Mode),A
    INC HL
    LD A,(HL)
    CP ' '
    JR NZ,ParseBad
    CALL Skip
    CALL Number
    JR NZ,ParseBad
    LD (Count),DE
    CALL Skip
    LD A,(HL)
    OR A
    RET Z
ParseBad:
    OR 1
    RET

; Number: a decimal number at HL, 1..65535, ended by a space or the end of
; the line. Out: Z with DE = the number and HL past it; NZ when there is
; none, it is 0, too large, or something else follows. Clobbers A, BC.
Number:
    LD DE,0
    LD C,0
NumberDigit:
    LD A,(HL)
    SUB '0'
    JR C,NumberEnd
    CP 10
    JR NC,NumberEnd
; DE = DE * 10 + digit, refused past 65535.
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    JR C,NumberOverflow
    ADD HL,HL
    JR C,NumberOverflow
    ADD HL,DE
    JR C,NumberOverflow
    ADD HL,HL
    JR C,NumberOverflow
    LD E,A
    LD D,0
    ADD HL,DE
    JR C,NumberOverflow
    EX DE,HL
    POP HL
    INC HL
    LD C,1
    JR NumberDigit
NumberOverflow:
    POP HL
    OR 1
    RET
NumberEnd:
    LD A,C
    OR A
    JR Z,NumberBad
    LD A,D
    OR E
    JR Z,NumberBad
    LD A,(HL)
    OR A
    RET Z
    CP ' '
    RET Z
NumberBad:
    OR 1
    RET

; Skip: step HL past spaces. Clobbers A.
Skip:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR Skip

; Word: step HL past one word (up to a space or the end). Out: A = its
; length. Clobbers B.
Word:
    LD B,0
WordNext:
    LD A,(HL)
    OR A
    JR Z,WordEnd
    CP ' '
    JR Z,WordEnd
    INC HL
    INC B
    JR WordNext
WordEnd:
    LD A,B
    RET

; FlowLook: a look that moved nothing while bytes flow: asked again at once,
; and every 32nd time the clock is looked at: after progress the wait for
; the next bytes starts again, else carry once FlowMs has passed (with the
; frame interrupt as the clock, that look waits for the next interrupt).
; Clobbers A, BC, DE, HL.
FlowLook:
    LD HL,Looks
    INC (HL)
    LD A,(HL)
    AND 31
    RET NZ
    LD DE,Deadline
    LD A,(Progress)
    OR A
    JR Z,FlowLookClock
    XOR A
    LD (Progress),A
    LD HL,FlowMs
    CALL clock_set
    OR A
    RET
FlowLookClock:
    LD A,(clock_kind)
    CP CLOCK_KIND_X3
    JP Z,clock_passed
    JP clock_pause

; DecHL: print HL in decimal, leading zeros left out (as in NETECHO). Each
; digit counts how often its power of ten can be taken from HL; C says a
; digit has printed. Clobbers A, BC, DE, HL.
DecHL:
    LD DE,Pow10
    LD C,0
DecDigit:
    PUSH DE
    EX DE,HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    EX DE,HL
    LD B,'0'-1
DecTake:
    INC B
    OR A
    SBC HL,DE
    JR NC,DecTake
    ADD HL,DE
; Only the last power, 1, has a low byte of 1.
    LD A,E
    CP 1
    JR Z,DecShow
    LD A,B
    CP '0'
    JR NZ,DecShow
    LD A,C
    OR A
    JR Z,DecSkip
DecShow:
    LD C,1
    LD A,B
    CALL PutC
DecSkip:
    LD A,E
    POP DE
    INC DE
    INC DE
    CP 1
    JR NZ,DecDigit
    RET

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
; Words. OpNames is indexed by an op's low 3 bits (PARAM 0x10 .. CLOSE
; 0x16); ResultNames by the X6 result.
Usage:        DB "USAGE: NETRATE HOST PORT R|S COUNT",Cr,Lf,'$'
ReceivedText: DB "NETRATE: RECEIVED $"
SentText:     DB "NETRATE: SENT $"
BytesText:    DB " BYTES.",Cr,Lf,'$'
ClosedText:   DB "NETRATE: CLOSED.",Cr,Lf,'$'
NotOpen:      DB "NETRATE: THE SESSION DID NOT OPEN.",Cr,Lf,'$'
Stalled:      DB "NETRATE: THE BYTES STOPPED COMING.",Cr,Lf,'$'
NoDriver:     DB "NETRATE: THE X6 DRIVER DOES NOT ANSWER; RUN NETX6 FIRST.",Cr,Lf,'$'
Prefix:       DB "NETRATE: $"
RefusedText:  DB " REFUSED: $"
EndText:      DB ".",Cr,Lf,'$'
OpNames:
    DB "PARAM$","OPEN$","STATUS$","SEND$","RECV$","RESIZE$","CLOSE$","?$"
ResultNames:
    DB "OK$","INVALID REQUEST$","BUSY$","NO HOST SIDE$","THE GATEWAY IS OFF$"
    DB "NO SUCH SESSION$","NO FREE SESSION$","NOT SUPPORTED$"
Pow10:
    DW 10000,1000,100,10,1

; The identity bank's routines (machineid.inc), then the X6 client.
    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "x6.client.inc"

; Working storage.
CcpSp:   DW 0
HostPtr: DW 0
HostLen: DB 0
Port:    DW 0
Mode:    DB 0
Count:   DW 0
Done:    DW 0
Chunk:   DB 0
Moved:   DB 0
Piece:   DW 0
Left:    DB 0
Deadline: DS 4,0
Looks:    DB 0
Progress: DB 0
AskOp:   DB 0
Request: DS 64
Line:    DS 130
; The stack: 128 bytes below Stack.
    DS 128
Stack:

    ASSERT $ < 0x2000
