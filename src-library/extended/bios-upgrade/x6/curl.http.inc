; HTTP response framing. CurlHttpHeaders reads the status and headers using
; CurlNetReadByte, retaining CurlHttpStatus, CurlHttpLocation, CurlHttpMode
; (0 close-delimited, 1 Content-Length, 2 chunked), and CurlHttpLeft (u32).
; It returns A=0 on success, A=1 for malformed/truncated input. Lines are
; bounded; responses that exceed the bound are rejected, never truncated.
CurlHttpHeaders:
    XOR A
    LD (CurlHttpMode),A
    LD (CurlHttpHasLength),A
    LD (CurlHttpLocation),A
    LD HL,CurlHttpLeft
    LD (HL),A
    LD DE,CurlHttpLeft+1
    LD BC,3
    LDIR
    CALL CurlHttpLine
    RET NZ
    LD HL,CurlHttpLineBuffer
    LD DE,CurlHttpStatusLine
    LD BC,256
    LDIR
    LD HL,CurlHttpLineBuffer
    LD DE,CurlHttpVersion
    CALL CurlHttpPrefix
    JP NZ,CurlHttpBad
    LD A,(HL)
    CP '0'
    JR Z,CurlHttpVersionOk
    CP '1'
    JP NZ,CurlHttpBad
CurlHttpVersionOk:
    INC HL
    LD A,(HL)
    CP ' '
    JP NZ,CurlHttpBad
    INC HL
    LD DE,CurlHttpStatus
    LD B,3
CurlHttpStatusLoop:
    LD A,(HL)
    CP '0'
    JP C,CurlHttpBad
    CP '9'+1
    JP NC,CurlHttpBad
    LD (DE),A
    INC DE
    INC HL
    DJNZ CurlHttpStatusLoop
    LD A,(HL)
    OR A
    JR Z,CurlHttpStatusDone
    CP ' '
    JP NZ,CurlHttpBad
CurlHttpStatusDone:
    XOR A
    LD (DE),A
CurlHttpHeaderLoop:
    CALL CurlHttpLine
    RET NZ
    LD A,(CurlHttpLineBuffer)
    OR A
    JR Z,CurlHttpHeadersDone
    LD HL,CurlHttpLineBuffer
    LD DE,CurlHttpLengthName
    CALL CurlHttpPrefix
    JR NZ,CurlHttpTryTransfer
    LD A,(CurlHttpHasLength)
    OR A
    JP NZ,CurlHttpBad
    INC A
    LD (CurlHttpHasLength),A
    CALL CurlHttpSkipSpace
    CALL CurlHttpDecimal
    RET NZ
    JR CurlHttpHeaderLoop
CurlHttpTryTransfer:
    LD HL,CurlHttpLineBuffer
    LD DE,CurlHttpTransferName
    CALL CurlHttpPrefix
    JR NZ,CurlHttpTryLocation
    LD A,(CurlHttpMode)
    OR A
    JP NZ,CurlHttpBad
    CALL CurlHttpSkipSpace
    LD DE,CurlHttpChunked
    CALL CurlHttpPrefix
    JP NZ,CurlHttpBad
    CALL CurlHttpSkipSpace
    LD A,(HL)
    OR A
    JP NZ,CurlHttpBad
    LD A,2
    LD (CurlHttpMode),A
    JR CurlHttpHeaderLoop
CurlHttpTryLocation:
    LD HL,CurlHttpLineBuffer
    LD DE,CurlHttpLocationName
    CALL CurlHttpPrefix
    JR NZ,CurlHttpHeaderLoop
    CALL CurlHttpSkipSpace
    LD DE,CurlHttpLocation
    LD B,0
CurlHttpLocationLoop:
    LD A,(HL)
    OR A
    JR Z,CurlHttpLocationEnd
    LD (DE),A
    INC HL
    INC DE
    INC B
    LD A,B
    CP 127
    JP NC,CurlHttpBad
    JR CurlHttpLocationLoop
CurlHttpLocationEnd:
    XOR A
    LD (DE),A
    JR CurlHttpHeaderLoop
CurlHttpHeadersDone:
    LD A,(CurlHttpMode)
    OR A
    JR NZ,CurlHttpHeadersOk
    LD A,(CurlHttpHasLength)
    OR A
    JR Z,CurlHttpHeadersOk
    LD A,1
    LD (CurlHttpMode),A
CurlHttpHeadersOk:
    XOR A
    RET
CurlHttpBad:
    LD A,1
    OR A
    RET

; Read one CRLF-terminated line, not including CRLF. Carry or EOF is an
; error here; a response line may not exceed 254 bytes.
CurlHttpLine:
    LD HL,CurlHttpLineBuffer
    LD (CurlHttpLinePtr),HL
    XOR A
    LD (CurlHttpLineLength),A
CurlHttpLineLoop:
    CALL CurlNetReadByte
    JP C,CurlHttpBad
    CP 13
    JR Z,CurlHttpLineCr
    CP 10
    JP Z,CurlHttpBad
    OR A
    JP Z,CurlHttpBad
    LD HL,(CurlHttpLinePtr)
    LD (HL),A
    INC HL
    LD (CurlHttpLinePtr),HL
    LD A,(CurlHttpLineLength)
    INC A
    LD (CurlHttpLineLength),A
    CP 255
    JP Z,CurlHttpBad
    JR CurlHttpLineLoop
CurlHttpLineCr:
    CALL CurlNetReadByte
    JP C,CurlHttpBad
    CP 10
    JP NZ,CurlHttpBad
    LD HL,(CurlHttpLinePtr)
    LD (HL),0
    XOR A
    RET

; Prefix matching folds ASCII letters only. HL advances on success.
CurlHttpPrefix:
    LD A,(DE)
    OR A
    RET Z
    LD C,A
    LD A,(HL)
    CP 'A'
    JR C,CurlHttpPrefixCompare
    CP 'Z'+1
    JR NC,CurlHttpPrefixCompare
    ADD A,32
CurlHttpPrefixCompare:
    CP C
    RET NZ
    INC HL
    INC DE
    JR CurlHttpPrefix
CurlHttpSkipSpace:
    LD A,(HL)
    CP ' '
    JR Z,CurlHttpSkipOne
    CP 9
    RET NZ
CurlHttpSkipOne:
    INC HL
    JR CurlHttpSkipSpace

; Parse a decimal u32, rejecting overflow, empty values and trailing garbage.
CurlHttpDecimal:
    LD DE,CurlHttpLeft
    XOR A
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    INC DE
    LD (DE),A
    LD (CurlHttpDigits),A
CurlHttpDecimalLoop:
    LD A,(HL)
    CP '0'
    JR C,CurlHttpDecimalEnd
    CP '9'+1
    JR NC,CurlHttpDecimalEnd
    SUB '0'
    LD (CurlHttpDigit),A
    LD A,1
    LD (CurlHttpDigits),A
    PUSH HL
    LD HL,CurlHttpLeft
    LD DE,CurlHttpScratch
    LD BC,4
    LDIR
    ; x10 = x2 + x8; each shift/add checks overflow.
    LD HL,CurlHttpLeft
    CALL CurlHttpShift
    JR C,CurlHttpDecimalOverflow
    LD HL,CurlHttpScratch
    CALL CurlHttpShift
    JR C,CurlHttpDecimalOverflow
    LD HL,CurlHttpScratch
    CALL CurlHttpShift
    JR C,CurlHttpDecimalOverflow
    LD HL,CurlHttpScratch
    CALL CurlHttpShift
    JR C,CurlHttpDecimalOverflow
    LD HL,CurlHttpLeft
    LD DE,CurlHttpScratch
    LD B,4
    OR A
CurlHttpDecimalAdd:
    LD A,(DE)
    ADC A,(HL)
    LD (HL),A
    INC HL
    INC DE
    DJNZ CurlHttpDecimalAdd
    JR C,CurlHttpDecimalOverflow
    LD HL,CurlHttpLeft
    LD A,(CurlHttpDigit)
    ADD A,(HL)
    LD (HL),A
    INC HL
    LD B,3
CurlHttpDigitCarry:
    LD A,(HL)
    ADC A,0
    LD (HL),A
    INC HL
    DJNZ CurlHttpDigitCarry
    JR C,CurlHttpDecimalOverflow
    POP HL
    INC HL
    JR CurlHttpDecimalLoop
CurlHttpDecimalOverflow:
    POP HL
    JP CurlHttpBad
CurlHttpDecimalEnd:
    LD A,(CurlHttpDigits)
    OR A
    JP Z,CurlHttpBad
    CALL CurlHttpSkipSpace
    LD A,(HL)
    OR A
    JP NZ,CurlHttpBad
    XOR A
    RET
CurlHttpShift:
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    RET

; Body reader: carry clear = byte, carry set A=0 = end, A=1 = error.
CurlHttpBodyInit:
    XOR A
    LD (CurlHttpChunkState),A
    RET
CurlHttpRead:
    LD A,(CurlHttpMode)
    OR A
    JP Z,CurlNetReadByte
    CP 2
    JR Z,CurlHttpReadChunked
    CALL CurlHttpAnyLeft
    JR Z,CurlHttpBodyEnd
    CALL CurlNetReadByte
    JR C,CurlHttpBodyError
    JR CurlHttpBodyByte
CurlHttpReadChunked:
    LD A,(CurlHttpChunkState)
    CP 2
    JR Z,CurlHttpBodyEnd
    CALL CurlHttpAnyLeft
    JR NZ,CurlHttpChunkData
    LD A,(CurlHttpChunkState)
    OR A
    JR Z,CurlHttpChunkSize
    CALL CurlNetReadByte
    JR C,CurlHttpBodyError
    CP 13
    JR NZ,CurlHttpBodyError
    CALL CurlNetReadByte
    JR C,CurlHttpBodyError
    CP 10
    JR NZ,CurlHttpBodyError
CurlHttpChunkSize:
    CALL CurlHttpLine
    JR NZ,CurlHttpBodyError
    LD HL,CurlHttpLineBuffer
    CALL CurlHttpHex
    JR NZ,CurlHttpBodyError
    CALL CurlHttpAnyLeft
    JR Z,CurlHttpTrailers
    LD A,1
    LD (CurlHttpChunkState),A
CurlHttpChunkData:
    CALL CurlNetReadByte
    JR C,CurlHttpBodyError
CurlHttpBodyByte:
    LD (CurlHttpBodyValue),A
    LD HL,CurlHttpLeft
    LD B,4
CurlHttpSubtract:
    LD A,(HL)
    DEC (HL)
    OR A
    JR NZ,CurlHttpSubtracted
    INC HL
    DJNZ CurlHttpSubtract
CurlHttpSubtracted:
    LD A,(CurlHttpBodyValue)
    OR A
    RET
CurlHttpTrailers:
    CALL CurlHttpLine
    JR NZ,CurlHttpBodyError
    LD A,(CurlHttpLineBuffer)
    OR A
    JR NZ,CurlHttpTrailers
    LD A,2
    LD (CurlHttpChunkState),A
CurlHttpBodyEnd:
    XOR A
    SCF
    RET
CurlHttpBodyError:
    LD A,1
    SCF
    RET
CurlHttpAnyLeft:
    LD A,(CurlHttpLeft)
    LD HL,CurlHttpLeft+1
    OR (HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    RET

; Unsigned 32-bit hexadecimal chunk size, optionally followed by extensions.
CurlHttpHex:
    XOR A
    LD (CurlHttpDigits),A
    LD (CurlHttpLeft),A
    LD (CurlHttpLeft+1),A
    LD (CurlHttpLeft+2),A
    LD (CurlHttpLeft+3),A
CurlHttpHexLoop:
    LD A,(HL)
    OR A
    JR Z,CurlHttpHexEnd
    CP ';'
    JR Z,CurlHttpHexEnd
    CP '0'
    JP C,CurlHttpBad
    CP '9'+1
    JR C,CurlHttpHexNumber
    CP 'A'
    JP C,CurlHttpBad
    CP 'F'+1
    JR C,CurlHttpHexUpper
    CP 'a'
    JP C,CurlHttpBad
    CP 'f'+1
    JP NC,CurlHttpBad
    SUB 'a'-10
    JR CurlHttpHexDigit
CurlHttpHexUpper:
    SUB 'A'-10
    JR CurlHttpHexDigit
CurlHttpHexNumber:
    SUB '0'
CurlHttpHexDigit:
    LD (CurlHttpDigit),A
    LD A,1
    LD (CurlHttpDigits),A
    PUSH HL
    LD B,4
CurlHttpHexShift:
    LD HL,CurlHttpLeft
    CALL CurlHttpShift
    JR C,CurlHttpHexOverflow
    DJNZ CurlHttpHexShift
    LD HL,CurlHttpLeft
    LD A,(CurlHttpDigit)
    OR (HL)
    LD (HL),A
    POP HL
    INC HL
    JR CurlHttpHexLoop
CurlHttpHexOverflow:
    POP HL
    JP CurlHttpBad
CurlHttpHexEnd:
    LD A,(CurlHttpDigits)
    OR A
    JP Z,CurlHttpBad
    XOR A
    RET

CurlHttpVersion: DB "http/1.",0
CurlHttpLengthName: DB "content-length:",0
CurlHttpTransferName: DB "transfer-encoding:",0
CurlHttpLocationName: DB "location:",0
CurlHttpChunked: DB "chunked",0
CurlHttpStatus: DS 4
CurlHttpStatusLine: DS 256
CurlHttpMode: DB 0
CurlHttpHasLength: DB 0
CurlHttpLeft: DS 4
CurlHttpScratch: DS 4
CurlHttpDigits: DB 0
CurlHttpDigit: DB 0
CurlHttpChunkState: DB 0
CurlHttpBodyValue: DB 0
CurlHttpLinePtr: DW 0
CurlHttpLineLength: DB 0
CurlHttpLineBuffer: DS 256
CurlHttpLocation: DS 128
