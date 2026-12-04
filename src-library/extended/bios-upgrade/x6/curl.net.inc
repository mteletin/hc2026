; X6 transport for curl. Include curl.url.inc, x6.client.inc and
; x6.start.inc separately. Uses slot 1; not reentrant. No console or disk I/O.
; Open: CurlHost, CurlPort, CurlKind -> A=0 success, nonzero failure.
; Send: HL=data, BC=count -> A=0 success, nonzero failure.
; ReadByte: carry clear A=byte; carry set A=0 EOF, A=1 error.
; Close: quiet. All entry points may clobber AF, BC, DE and HL.
; CurlNetError is NUL-terminated and remains valid until the next error/open.

CurlNetOpen:
    XOR A
    LD (CurlNetError),A
    LD (CurlNetLeft),A
    LD A,X6_HELLO
    LD B,0
    CALL CurlNetCall
    JR Z,CurlNetHello
    CP 0xFE
    JP NZ,CurlNetFail
    CALL x6_start
    CP 2
    JP NC,CurlNetDriverFail
    LD A,X6_HELLO
    LD B,0
    CALL CurlNetCall
    JP NZ,CurlNetFail
CurlNetHello:
    LD A,(x6_reply+3)
    CP 4
    JP C,CurlNetDriverFail
    LD A,(x6_reply+7)
    OR A
    JP Z,CurlNetGatewayFail
    XOR A
    LD (CurlNetRequest+4),A
    LD A,X6_PARAM
    LD B,1
    CALL CurlNetCall
    JP NZ,CurlNetFail
    LD HL,CurlHost
CurlNetHostPiece:
    LD DE,CurlNetRequest+5
    LD B,0
CurlNetHostByte:
    LD A,(HL)
    OR A
    JR Z,CurlNetHostSend
    LD (DE),A
    INC HL
    INC DE
    INC B
    LD A,B
    CP 59
    JR C,CurlNetHostByte
CurlNetHostSend:
    LD A,B
    OR A
    JR Z,CurlNetHostDone
    PUSH HL
    LD A,1
    LD (CurlNetRequest+4),A
    INC B
    LD A,X6_PARAM
    CALL CurlNetCall
    POP HL
    JP NZ,CurlNetFail
    JR CurlNetHostPiece
CurlNetHostDone:
    LD A,2
    LD (CurlNetRequest+4),A
    LD HL,(CurlPort)
    LD (CurlNetRequest+5),HL
    LD A,X6_PARAM
    LD B,3
    CALL CurlNetCall
    JP NZ,CurlNetFail
    LD A,3
    LD (CurlNetRequest+4),A
    LD A,(CurlKind)
    LD (CurlNetRequest+5),A
    LD A,X6_PARAM
    LD B,2
    CALL CurlNetCall
    JP NZ,CurlNetFail
    LD A,X6_OPEN
    LD B,0
    CALL CurlNetCall
    JR Z,CurlNetOpenStarted
    CP 4
    JP Z,CurlNetGatewayFail
    JP CurlNetFail
CurlNetOpenStarted:
    CALL CurlNetResetPoll
CurlNetOpenPoll:
    LD A,X6_STATUS
    LD B,0
    CALL CurlNetCall
    JP NZ,CurlNetOpenError
    LD A,(x6_reply+3)
    CP 3
    JP C,CurlNetOpenError
    LD A,(x6_reply+4)
    CP 2
    JR Z,CurlNetOpenOK
    CP 1
    JR NZ,CurlNetOpenReason
    CALL CurlNetCount
    JR NZ,CurlNetOpenPoll
    CALL CurlNetTimeout
    JR CurlNetOpenClose
CurlNetOpenReason:
    CALL CurlNetReason
    JR CurlNetOpenClose
CurlNetOpenError:
    CALL CurlNetSetFailure
CurlNetOpenClose:
    CALL CurlNetClose
    LD A,1
    OR A
    RET
CurlNetOpenOK:
    XOR A
    RET

CurlNetSend:
    LD (CurlNetSendPtr),HL
    LD (CurlNetSendCount),BC
CurlNetSendNext:
    LD BC,(CurlNetSendCount)
    LD A,B
    OR C
    RET Z
    LD A,B
    OR A
    JR NZ,CurlNetSendFull
    LD A,C
    CP 60
    JR C,CurlNetSendSize
CurlNetSendFull:
    LD A,60
CurlNetSendSize:
    LD (CurlNetFrameSize),A
    LD C,A
    LD B,0
    LD HL,(CurlNetSendPtr)
    LD DE,CurlNetRequest+4
    LDIR
    LD (CurlNetSendPtr),HL
    CALL CurlNetResetPoll
CurlNetSendRetry:
    LD A,(CurlNetFrameSize)
    LD B,A
    LD A,X6_SEND
    CALL CurlNetCall
    JR Z,CurlNetSent
    CP 2
    JP NZ,CurlNetSendError
    CALL CurlNetCount
    JR NZ,CurlNetSendRetry
    CALL CurlNetTimeout
    LD A,1
    RET
CurlNetSent:
    LD HL,(CurlNetSendCount)
    LD A,(CurlNetFrameSize)
    LD E,A
    LD D,0
    OR A
    SBC HL,DE
    LD (CurlNetSendCount),HL
    JR CurlNetSendNext
CurlNetSendError:
    CALL CurlNetStatusError
    LD A,1
    RET

CurlNetReadByte:
    LD A,(CurlNetLeft)
    OR A
    JR NZ,CurlNetTake
    CALL CurlNetResetPoll
CurlNetReadPoll:
    LD A,60
    LD (CurlNetRequest+4),A
    LD A,X6_RECV
    LD B,1
    CALL CurlNetCall
    JR NZ,CurlNetReadError
    LD A,(x6_reply+3)
    OR A
    JR Z,CurlNetReadStatus
    LD (CurlNetLeft),A
    LD C,A
    LD B,0
    LD HL,x6_reply+4
    LD DE,CurlNetBuffer
    LDIR
    LD HL,CurlNetBuffer
    LD (CurlNetPtr),HL
CurlNetTake:
    LD HL,(CurlNetPtr)
    LD A,(HL)
    INC HL
    LD (CurlNetPtr),HL
    LD HL,CurlNetLeft
    DEC (HL)
    OR A
    RET
CurlNetReadStatus:
    LD A,X6_STATUS
    LD B,0
    CALL CurlNetCall
    JR NZ,CurlNetReadError
    LD A,(x6_reply+3)
    CP 3
    JR C,CurlNetReadError
    LD HL,(x6_reply+5)
    LD A,H
    OR L
    JR NZ,CurlNetReadAgain
    LD A,(x6_reply+4)
    CP 3
    JR Z,CurlNetEOF
    CP 1
    JR Z,CurlNetReadAgain
    CP 2
    JR NZ,CurlNetReadReason
CurlNetReadAgain:
    CALL CurlNetCount
    JR NZ,CurlNetReadPoll
    CALL CurlNetTimeout
    JR CurlNetReadBad
CurlNetReadReason:
    CALL CurlNetReason
    JR CurlNetReadBad
CurlNetReadError:
    CALL CurlNetSetFailure
CurlNetReadBad:
    LD A,1
    SCF
    RET
CurlNetEOF:
    XOR A
    SCF
    RET

CurlNetClose:
    XOR A
    LD (CurlNetLeft),A
    LD A,X6_CLOSE
    LD B,0
    CALL CurlNetCall
    RET

; Request header: version, operation, payload length, slot.
CurlNetCall:
    LD HL,CurlNetRequest
    LD (HL),1
    INC HL
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    LD (HL),1
    LD A,B
    ADD A,4
    LD D,A
    LD HL,CurlNetRequest
    CALL x6_call
    OR A
    LD A,0xFE
    RET NZ
    LD A,(x6_reply+2)
    OR A
    RET
; CurlNetResetPoll: a wait starts: CurlNetWaitMs by the clock (clock.inc,
; the same at every speed). CurlNetCount: one more look; between two looks
; the next interrupt passes, so the host's socket and TLS work runs. Out: NZ
; while the time lasts.
CurlNetWaitMs EQU 20000
CurlNetResetPoll:
    LD DE,CurlNetDeadline
    LD HL,CurlNetWaitMs
    JP clock_set
CurlNetCount:
    LD DE,CurlNetDeadline
    CALL clock_pause
    SBC A,A
    INC A
    RET
; A failed SEND can have a useful STATUS reason. Do not mistake a failed
; STATUS for a valid reply, nor overwrite the reason with the CLOSE reply.
CurlNetStatusError:
    LD A,X6_STATUS
    LD B,0
    CALL CurlNetCall
    JR NZ,CurlNetSetFailure
    LD A,(x6_reply+3)
    CP 3
    JR C,CurlNetSetFailure
    LD A,(x6_reply+4)
    CP 4
    JR Z,CurlNetReason
    CP 3
    JR Z,CurlNetReason
CurlNetSetFailure:
CurlNetFail:
    LD HL,CurlNetFailureText
    JR CurlNetCopyText
CurlNetDriverFail:
    LD HL,CurlNetDriverText
    JR CurlNetCopyText
CurlNetGatewayFail:
    LD HL,CurlNetGatewayText
    JR CurlNetCopyText
CurlNetTimeout:
    LD HL,CurlNetTimeoutText
CurlNetCopyText:
    LD DE,CurlNetError
CurlNetCopyLoop:
    LD A,(HL)
    INC HL
    LD (DE),A
    INC DE
    OR A
    JR NZ,CurlNetCopyLoop
    LD A,1
    OR A
    RET
CurlNetReason:
    LD A,(x6_reply+3)
    SUB 3
    JR C,CurlNetSetFailure
    JR Z,CurlNetSetFailure
    LD B,A
    LD HL,x6_reply+7
    LD DE,CurlNetError
CurlNetReasonLoop:
    LD A,(HL)
    INC HL
    LD (DE),A
    INC DE
    DJNZ CurlNetReasonLoop
    XOR A
    LD (DE),A
    LD A,1
    OR A
    RET

CurlNetFailureText: DB "X6 request failed",0
CurlNetDriverText: DB "X6 driver unavailable",0
CurlNetGatewayText: DB "X6 gateway disabled",0
CurlNetTimeoutText: DB "X6 timeout",0
CurlNetError: DS 61
CurlNetRequest: DS 64
CurlNetBuffer: DS 60
CurlNetLeft: DB 0
CurlNetPtr: DW 0
CurlNetDeadline: DS 4,0
CurlNetSendPtr: DW 0
CurlNetSendCount: DW 0
CurlNetFrameSize: DB 0
