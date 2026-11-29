; ===========================================================================
; netecho.asm -- NETECHO.COM, send a line to a TCP server and show the answer
;
; What it is:  a small test client for the X6 network card. NETECHO HOST
;              PORT TEXT opens a TCP session to HOST:PORT through the X6
;              driver (session slot 1), sends TEXT, reads until what came
;              back contains TEXT (an echo server returns it), prints what
;              it received and closes the session. It proves the whole path:
;              CP/M, the main Z80, the root mailbox, the driver on unit 18,
;              the card, the host's network runtime and the owner's outbound
;              gateway.
; Builds:      NETECHO.COM, assembled by Hc2000.Asm (the X6 guest tests put
;              it on the boot disk).
; Runs on:     extended HC2000 with the full X5 and the X6 card, after
;              NETX6; loads at ORG 0x0100 and returns to the CCP.
; Interface:   CP/M transient. Command tail (0x0080): HOST PORT TEXT,
;              separated by spaces; the CCP has made it upper case. HOST is
;              a name or an address (sent in pieces of up to 59 characters),
;              PORT 1..65535, TEXT the rest of the line, 1..60 characters.
;              X6 ops used (src/Hc2000.App/Network/X6NetRuntime.cs): PARAM
;              0x10 (field 0 clear, 1 host, 2 port, 3 kind 0 = TCP), OPEN
;              0x11, STATUS 0x12, SEND 0x13, RECV 0x14, CLOSE 0x16, all
;              through x6_call (x6.client.inc, which first checks the
;              machine: on anything but an extended HC2000 with the X5 no
;              root port is touched). BDOS 2 and 9.
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal.
; ===========================================================================
ORG 0x0100

Bdos EQU 5
Cr   EQU 13
Lf   EQU 10
Tail EQU 0x0080
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"

; The session slot, the most bytes one RECV asks for, and the poll bounds:
; each poll is one x6_call plus Pause (about 40,000 T-states), so 2000
; polls are about half a minute of machine time.
Slot      EQU 1
RecvMax   EQU 56
ConnPolls EQU 2000
RecvPolls EQU 2000
HostPiece EQU 59
TextMax   EQU 60
RxMax     EQU 255

; Entry from the CCP: own stack, and back to the CCP with its stack.
    LD (CcpSp),SP
    LD SP,Stack
    CALL Main
    LD SP,(CcpSp)
    RET

; ---------------------------------------------------------------------------
; Main: parse the tail, then PARAM, OPEN, STATUS until open, SEND, RECV
; until the text is back, CLOSE.
Main:
    CALL Parse
    LD DE,Usage
    JP NZ,Say
    LD DE,Connecting
    CALL Print
    LD HL,(HostPtr)
    LD A,(HostLen)
    LD B,A
    CALL PrintN
    LD DE,PortText
    CALL Print
    LD HL,(Port)
    CALL DecHL
    CALL Crlf

; PARAM field 0 clears the slot; field 1 appends the host, a piece at a
; time; field 2 is the port (u16, low byte first); field 3 the kind, 0 TCP.
    LD A,0
    LD (Request+4),A
    LD A,X6_PARAM
    LD B,1
    CALL Ask
    RET NZ
    LD HL,(HostPtr)
    LD (Piece),HL
    LD A,(HostLen)
    LD (Left),A
HostLoop:
    LD A,(Left)
    OR A
    JR Z,HostDone
    CP HostPiece+1
    JR C,HostLast
    LD A,HostPiece
HostLast:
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
    JR HostLoop
HostDone:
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

; OPEN starts connecting; the gateway's refusal comes back here.
    LD A,X6_OPEN
    LD B,0
    CALL Ask
    RET NZ

; STATUS until the session is open (state 2). Connecting (1) waits; closed
; by the peer (3), failed (4) or closed (5) prints the runtime's reason,
; the text after the state and the bytes-waiting count.
    LD HL,ConnPolls
    LD (Polls),HL
StatusLoop:
    LD A,X6_STATUS
    LD B,0
    CALL Ask
    JP NZ,Close
    LD A,(x6_reply+4)
    CP 2
    JR Z,Opened
    CP 1
    JR NZ,NotOpened
    CALL Pause
    CALL CountDown
    JR NZ,StatusLoop
    LD DE,ConnTimeout
    JP CloseSay
NotOpened:
    LD DE,FailedText
    CALL Print
    LD HL,x6_reply+7
    LD A,(x6_reply+3)
    SUB 3
    JR C,NoReason
    JR Z,NoReason
    LD B,A
    CALL PrintN
NoReason:
    CALL Crlf
    JP Close
Opened:
    LD DE,OpenText
    CALL Print

; SEND the text; the reply's payload is the count the runtime took.
    LD HL,(TextPtr)
    LD A,(TextLen)
    LD C,A
    LD B,0
    LD DE,Request+4
    LDIR
    LD A,(TextLen)
    LD B,A
    LD A,X6_SEND
    CALL Ask
    JP NZ,Close
    LD DE,SentText
    CALL Print
    LD A,(x6_reply+4)
    LD L,A
    LD H,0
    CALL DecHL
    LD DE,BytesText
    CALL Print

; RECV until the bytes received so far hold the text. Each reply's data is
; added to Rx (at most RxMax bytes are kept); an empty reply waits a little.
    XOR A
    LD (RxLen),A
    LD HL,RecvPolls
    LD (Polls),HL
RecvLoop:
    LD A,RecvMax
    LD (Request+4),A
    LD A,X6_RECV
    LD B,1
    CALL Ask
    JP NZ,Close
    LD A,(x6_reply+3)
    OR A
    JR Z,RecvEmpty
    CALL Append
    CALL Holds
    JR Z,Received
    JR RecvNext
RecvEmpty:
    CALL Pause
RecvNext:
    CALL CountDown
    JR NZ,RecvLoop
    LD DE,RecvTimeout
    CALL Print
    CALL ShowRx
    JR Close
Received:
    CALL ShowRx

; CLOSE frees the slot.
Close:
    LD A,X6_CLOSE
    LD B,0
    CALL Ask
    RET NZ
    LD DE,ClosedText
    JP Print
CloseSay:
    CALL Print
    JR Close

; ---------------------------------------------------------------------------
; Ask: one X6 request on the slot. A = op, B = payload length (the payload
; already at Request+4). The frame head is [1, op, length, slot]. Out: Z
; when the reply's result is 0 (OK); otherwise the refusal has been printed
; ("NETECHO: <OP> REFUSED: <WHY>.") and NZ. Clobbers everything.
Ask:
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
    JR NZ,AskNoDriver
    LD A,(x6_reply+2)
    OR A
    RET Z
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
AskNoDriver:
    LD DE,NoDriver
    CALL Print
    OR 1
    RET

; NameOf: DE = a list of eight '$'-ended names, A = the index (its low 3
; bits: an op's for OpNames, the result 0..7 for ResultNames). Out: DE =
; that name. Clobbers A, B.
NameOf:
    AND 0x07
    OR A
    RET Z
    LD B,A
NameSkip:
    LD A,(DE)
    INC DE
    CP '$'
    JR NZ,NameSkip
    DJNZ NameSkip
    RET

; Append: add the RECV reply's data (x6_reply+4, x6_reply+3 bytes) to Rx,
; keeping at most RxMax bytes. Clobbers everything.
Append:
    LD A,(x6_reply+3)
    LD B,A
    LD HL,x6_reply+4
AppendByte:
    LD A,(RxLen)
    CP RxMax
    RET NC
    LD E,A
    LD D,0
    PUSH HL
    LD HL,Rx
    ADD HL,DE
    EX DE,HL
    POP HL
    LD A,(HL)
    LD (DE),A
    INC HL
    LD A,(RxLen)
    INC A
    LD (RxLen),A
    DJNZ AppendByte
    RET

; Holds: Z when Rx contains the text anywhere. Each start position in Rx
; is compared with the text, byte by byte. Clobbers everything.
Holds:
    LD A,(TextLen)
    LD C,A
    LD A,(RxLen)
    SUB C
    JR C,HoldsNo
    INC A
    LD B,A
    LD HL,Rx
HoldsAt:
    PUSH BC
    PUSH HL
    LD DE,(TextPtr)
    LD B,C
HoldsByte:
    LD A,(DE)
    CP (HL)
    JR NZ,HoldsMiss
    INC DE
    INC HL
    DJNZ HoldsByte
    POP HL
    POP BC
    XOR A
    RET
HoldsMiss:
    POP HL
    POP BC
    INC HL
    DJNZ HoldsAt
HoldsNo:
    OR 1
    RET

; ShowRx: "NETECHO: RECEIVED " and what came, then the line end. A carriage
; return or line feed is shown as it is; any other byte outside the
; printable range as '.'.
ShowRx:
    LD DE,ReceivedText
    CALL Print
    LD A,(RxLen)
    OR A
    JR Z,ShowEnd
    LD B,A
    LD HL,Rx
ShowByte:
    LD A,(HL)
    CP Cr
    JR Z,ShowPut
    CP Lf
    JR Z,ShowPut
    CP ' '
    JR C,ShowDot
    CP 0x7F
    JR C,ShowPut
ShowDot:
    LD A,'.'
ShowPut:
    CALL PutC
    INC HL
    DJNZ ShowByte
ShowEnd:
    JP Crlf

; ---------------------------------------------------------------------------
; Parse: the tail is HOST PORT TEXT. Out: Z when all three are there and
; fit (HostPtr / HostLen, Port, TextPtr / TextLen), NZ otherwise.
; The tail is copied to Line and ended with a zero first.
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
    LD DE,0
ParseDigit:
    LD A,(HL)
    SUB '0'
    JR C,ParsePortEnd
    CP 10
    JR NC,ParsePortEnd
; DE = DE * 10 + digit, refused past 65535.
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    JR C,ParseOverflow
    ADD HL,HL
    JR C,ParseOverflow
    ADD HL,DE
    JR C,ParseOverflow
    ADD HL,HL
    JR C,ParseOverflow
    LD E,A
    LD D,0
    ADD HL,DE
    JR C,ParseOverflow
    EX DE,HL
    POP HL
    INC HL
    LD A,1
    LD (Digits),A
    JR ParseDigit
ParseOverflow:
    POP HL
    JR ParseBad
ParsePortEnd:
    LD A,(Digits)
    OR A
    JR Z,ParseBad
    LD A,D
    OR E
    JR Z,ParseBad
    LD (Port),DE
    LD A,(HL)
    CP ' '
    JR NZ,ParseBad
    CALL Skip
    LD (TextPtr),HL
; The text runs to the end of the line, 1..TextMax characters.
    LD B,0
ParseText:
    LD A,(HL)
    OR A
    JR Z,ParseTextEnd
    INC HL
    INC B
    LD A,B
    CP TextMax+1
    JR NC,ParseBad
    JR ParseText
ParseTextEnd:
    LD A,B
    OR A
    JR Z,ParseBad
    LD (TextLen),A
    XOR A
    RET
ParseBad:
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
; length (0..255). Clobbers B.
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

; CountDown: one poll less. Out: NZ while polls remain. Clobbers A, HL.
CountDown:
    LD HL,(Polls)
    DEC HL
    LD (Polls),HL
    LD A,H
    OR L
    RET

; Pause: about 40,000 T-states of nothing, so a poll gives the host time.
; Clobbers A, BC.
Pause:
    LD BC,1500
PauseLoop:
    DEC BC
    LD A,B
    OR C
    JR NZ,PauseLoop
    RET

; ---------------------------------------------------------------------------
; DecHL: print HL in decimal, leading zeros left out. Each digit counts how
; often its power of ten (Pow10, 10000 down to 1) can be taken from HL; C
; says a digit has printed, so later zeros print too and the units digit
; always does. Clobbers A, BC, DE, HL.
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

; PrintN: B bytes from HL (B > 0). Clobbers A, B, HL.
PrintN:
    LD A,(HL)
    CALL PutC
    INC HL
    DJNZ PrintN
    RET

; Crlf: end the line. Clobbers A.
Crlf:
    LD A,Cr
    CALL PutC
    LD A,Lf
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

; Say: print and end.
Say:
    JP Print

; ---------------------------------------------------------------------------
; Words. OpNames is indexed by an op's low 3 bits (PARAM 0x10 .. CLOSE
; 0x16); ResultNames by the X6 result (X6NetResult).
Usage:        DB "USAGE: NETECHO HOST PORT TEXT",Cr,Lf,'$'
Connecting:   DB "NETECHO: CONNECTING TO $"
PortText:     DB " PORT $"
OpenText:     DB "NETECHO: OPEN.",Cr,Lf,'$'
SentText:     DB "NETECHO: SENT $"
BytesText:    DB " BYTES.",Cr,Lf,'$'
ReceivedText: DB "NETECHO: RECEIVED $"
ClosedText:   DB "NETECHO: CLOSED.",Cr,Lf,'$'
FailedText:   DB "NETECHO: FAILED: $"
ConnTimeout:  DB "NETECHO: STILL CONNECTING, GIVING UP.",Cr,Lf,'$'
RecvTimeout:  DB "NETECHO: THE TEXT DID NOT COME BACK IN TIME.",Cr,Lf,'$'
NoDriver:     DB "NETECHO: THE X6 DRIVER DOES NOT ANSWER; RUN NETX6 FIRST.",Cr,Lf,'$'
Prefix:       DB "NETECHO: $"
RefusedText:  DB " REFUSED: $"
EndText:      DB ".",Cr,Lf,'$'
OpNames:
    DB "PARAM$","OPEN$","STATUS$","SEND$","RECV$","RESIZE$","CLOSE$","?$"
ResultNames:
    DB "OK$","INVALID REQUEST$","BUSY$","NO HOST SIDE$","THE GATEWAY IS OFF$"
    DB "NO SUCH SESSION$","NO FREE SESSION$","NOT SUPPORTED$"

; Pow10: 10000 down to 1.
Pow10:
    DW 10000,1000,100,10,1

; The identity bank's routines (machineid.inc), then the X6 client
; (x6.client.inc), which uses them to check the machine before any root port.
    MACHINEID_CODE
    INCLUDE "x6.client.inc"

; Working storage.
CcpSp:   DW 0
HostPtr: DW 0
HostLen: DB 0
Port:    DW 0
Digits:  DB 0
TextPtr: DW 0
TextLen: DB 0
Piece:   DW 0
Left:    DB 0
Polls:   DW 0
AskOp:   DB 0
RxLen:   DB 0
Request: DS 64
Line:    DS 130
Rx:      DS RxMax
; The stack: 128 bytes below Stack.
    DS 128
Stack:

    ASSERT $ < 0x2000
