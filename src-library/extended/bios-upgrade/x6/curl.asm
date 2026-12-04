; CURL.COM: HTTP/HTTPS downloads through the X6 network card and CP/M BDOS.
; TLS and certificate validation remain on the card's host side. The stock
; CCP uppercases command tails; /I obtains a case-preserving URL from BDOS.
ORG 0x0100
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"

    LD (CurlCcpSp),SP
    LD SP,CurlStack
    CALL CurlMain
    LD (CurlExitCode),A
    LD SP,(CurlCcpSp)
    LD A,(CurlExitCode)
    RET

CurlMain:
    LD A,(0x0080)
    CP 128
    JP NC,CurlUsageError
    OR A
    JP Z,CurlUsageError
    LD C,A
    LD B,0
    LD HL,0x0081
    LD DE,CurlCommand
    LDIR
    XOR A
    LD (DE),A
    LD HL,CurlCommand
    CALL CurlParseArguments
    JP NZ,CurlUsageError
    LD A,(CurlArgInteractive)
    OR A
    JR Z,CurlDirectUrl
    LD DE,CurlPrompt
    CALL CurlPrint
    LD DE,CurlInput
    LD C,10
    CALL 5
    LD A,(CurlInput+1)
    OR A
    JP Z,CurlUsageError
    LD C,A
    LD B,0
    LD HL,CurlInput+2
    LD DE,CurlUrlBuffer
    LDIR
    XOR A
    LD (DE),A
    CALL CurlNewline
    JR CurlUrlReady
CurlDirectUrl:
    LD HL,(CurlArgUrl)
    LD DE,CurlUrlBuffer
    LD B,128
CurlCopyUrl:
    LD A,(HL)
    LD (DE),A
    OR A
    JR Z,CurlUrlReady
    INC HL
    INC DE
    DJNZ CurlCopyUrl
    JP CurlUsageError
CurlUrlReady:
    LD HL,CurlUrlBuffer
    CALL CurlParseUrl
    JP NZ,CurlUsageError
    CALL CurlMakeTarget
    JP NZ,CurlUsageError
    CALL CurlDiskPreflight
    JP NZ,CurlMainDiskError
    XOR A
    LD (CurlRedirectCount),A
    LD (CurlByteCount),A
    LD (CurlByteCount+1),A
    LD (CurlByteCount+2),A
    LD (CurlByteCount+3),A
CurlConnect:
    CALL CurlNetOpen
    JP NZ,CurlNetworkError
    CALL CurlSendRequest
    JP NZ,CurlNetworkCloseError
    CALL CurlHttpHeaders
    JP NZ,CurlProtocolCloseError
    LD A,(CurlHttpStatus)
    CP '2'
    JR Z,CurlStartBody
    CALL CurlIsRedirect
    OR A
    JP Z,CurlHttpStatusError
    LD A,(CurlRedirectCount)
    CP 5
    JP NC,CurlTooManyRedirects
    INC A
    LD (CurlRedirectCount),A
    CALL CurlNetClose
    CALL CurlResolveRedirect
    JP NZ,CurlProtocolError
    JR CurlConnect
CurlStartBody:
    LD HL,CurlHttpLeft
    LD DE,CurlTotal
    LD BC,4
    LDIR
    CALL CurlDiskBegin
    JP NZ,CurlMainDiskCloseError
    CALL CurlHttpBodyInit
    CALL CurlProgress
CurlBodyLoop:
    CALL CurlHttpRead
    JR C,CurlBodyEnd
    CALL CurlDiskPut
    JP NZ,CurlDiskAbortError
    CALL CurlIncrementCount
    ; One progress update per 4096 bytes; final line always reports a count.
    LD A,(CurlByteCount)
    OR A
    JR NZ,CurlBodyLoop
    LD A,(CurlByteCount+1)
    AND 15
    JR NZ,CurlBodyLoop
    CALL CurlProgress
    JR CurlBodyLoop
CurlBodyEnd:
    OR A
    JP NZ,CurlBodyError
    LD A,(CurlArgStage)
    OR A
    JR Z,CurlFinishBody
    ; Framed HTTP can end before the socket does. Stage only after clean EOF;
    ; any byte past the HTTP boundary makes the staged response invalid.
    CALL CurlNetReadByte
    JP NC,CurlBodyError
    OR A
    JP NZ,CurlBodyError
CurlFinishBody:
    CALL CurlDiskFinish
    JP NZ,CurlDiskAbortError
    CALL CurlNetClose
    LD DE,CurlDoneText
    CALL CurlPrint
    LD HL,CurlByteCount
    CALL CurlPrintU32
    LD DE,CurlBytesText
    CALL CurlPrint
    XOR A
    RET
CurlBodyError:
    CALL CurlDiskAbort
    JP NZ,CurlMainDiskCloseError
    CALL CurlNetClose
    LD A,(CurlNetError)
    OR A
    JP NZ,CurlNetworkError
    JP CurlProtocolError
CurlDiskAbortError:
    CALL CurlDiskAbort
CurlMainDiskCloseError:
    CALL CurlNetClose
CurlMainDiskError:
    LD DE,CurlErrorPrefix
    CALL CurlPrint
    LD HL,(CurlDiskError)
    CALL CurlPrintZero
    CALL CurlNewline
    LD A,1
    RET
CurlHttpStatusError:
    CALL CurlNetClose
    LD DE,CurlErrorPrefix
    CALL CurlPrint
    LD HL,CurlHttpStatusLine
    CALL CurlPrintZero
    CALL CurlNewline
    LD A,1
    RET
CurlTooManyRedirects:
    CALL CurlNetClose
    LD DE,CurlRedirectErrorText
    JP CurlSayError
CurlNetworkCloseError:
    CALL CurlNetClose
CurlNetworkError:
    LD DE,CurlErrorPrefix
    CALL CurlPrint
    LD HL,CurlNetError
    CALL CurlPrintZero
    CALL CurlNewline
    LD A,1
    RET
CurlProtocolCloseError:
    CALL CurlNetClose
CurlProtocolError:
    LD DE,CurlProtocolText
    JP CurlSayError
CurlUsageError:
    LD DE,CurlUsage
CurlSayError:
    CALL CurlPrint
    LD A,1
    RET

; Send the GET and Host header in bounded X6 frames. Host uses the original
; URL authority so a non-default port is included exactly when supplied.
CurlSendRequest:
    LD HL,CurlGetText
    CALL CurlSendZero
    RET NZ
    LD HL,CurlPath
    CALL CurlSendZero
    RET NZ
    LD HL,CurlHostText
    CALL CurlSendZero
    RET NZ
    LD HL,CurlUrlBuffer
CurlFindAuthority:
    LD A,(HL)
    INC HL
    CP ':'
    JR NZ,CurlFindAuthority
    INC HL
    INC HL
    LD (CurlAuthorityPtr),HL
    LD BC,0
CurlAuthorityLength:
    LD A,(HL)
    OR A
    JR Z,CurlAuthoritySend
    CP '/'
    JR Z,CurlAuthoritySend
    CP '?'
    JR Z,CurlAuthoritySend
    CP '#'
    JR Z,CurlAuthoritySend
    INC HL
    INC BC
    JR CurlAuthorityLength
CurlAuthoritySend:
    LD HL,(CurlAuthorityPtr)
    CALL CurlNetSend
    RET NZ
    LD HL,CurlRequestEnd
    JP CurlSendZero
CurlSendZero:
    PUSH HL
    LD BC,0
CurlSendCount:
    LD A,(HL)
    OR A
    JR Z,CurlSendReady
    INC HL
    INC BC
    JR CurlSendCount
CurlSendReady:
    POP HL
    JP CurlNetSend

; A=1 only for 301, 302, 303, 307 and 308.
CurlIsRedirect:
    LD A,(CurlHttpStatus)
    CP '3'
    JR NZ,CurlNotRedirect
    LD A,(CurlHttpStatus+1)
    CP '0'
    JR NZ,CurlNotRedirect
    LD A,(CurlHttpStatus+2)
    CP '1'
    JR Z,CurlRedirectYes
    CP '2'
    JR Z,CurlRedirectYes
    CP '3'
    JR Z,CurlRedirectYes
    CP '7'
    JR Z,CurlRedirectYes
    CP '8'
    JR NZ,CurlNotRedirect
CurlRedirectYes:
    LD A,1
    RET
CurlNotRedirect:
    XOR A
    RET

CurlIncrementCount:
    LD HL,CurlByteCount
    LD B,4
CurlIncrementByte:
    INC (HL)
    RET NZ
    INC HL
    DJNZ CurlIncrementByte
    RET
CurlProgress:
    LD DE,CurlProgressText
    CALL CurlPrint
    LD HL,CurlByteCount
    CALL CurlPrintU32
    LD A,(CurlHttpMode)
    CP 1
    JR NZ,CurlProgressEnd
    ; Header length is saved before reading because CurlHttpLeft counts down.
    LD DE,CurlOfText
    CALL CurlPrint
    LD HL,CurlTotal
    CALL CurlPrintU32
CurlProgressEnd:
    LD DE,CurlBytesText
    JP CurlPrint

; Print a little-endian unsigned 32-bit integer using decimal place values.
CurlPrintU32:
    LD DE,CurlNumber
    LD BC,4
    LDIR
    LD HL,CurlPowers
    LD (CurlPowerPtr),HL
    XOR A
    LD (CurlPrinted),A
    LD A,10
    LD (CurlPlaces),A
CurlDecimalPlace:
    XOR A
    LD (CurlDigit),A
CurlDecimalSubtract:
    LD HL,(CurlPowerPtr)
    LD DE,CurlNumber
    LD IX,CurlDifference
    LD B,4
    OR A
CurlDecimalByte:
    LD A,(DE)
    SBC A,(HL)
    LD (IX+0),A
    INC HL
    INC DE
    INC IX
    DJNZ CurlDecimalByte
    JR C,CurlDecimalShow
    LD HL,CurlDifference
    LD DE,CurlNumber
    LD BC,4
    LDIR
    LD HL,CurlDigit
    INC (HL)
    JR CurlDecimalSubtract
CurlDecimalShow:
    LD A,(CurlDigit)
    OR A
    JR NZ,CurlDecimalPrint
    LD A,(CurlPrinted)
    OR A
    JR NZ,CurlDecimalZero
    LD A,(CurlPlaces)
    CP 1
    JR NZ,CurlDecimalNext
CurlDecimalZero:
    XOR A
CurlDecimalPrint:
    ADD A,'0'
    CALL CurlPutChar
    LD A,1
    LD (CurlPrinted),A
CurlDecimalNext:
    LD HL,(CurlPowerPtr)
    LD DE,4
    ADD HL,DE
    LD (CurlPowerPtr),HL
    LD HL,CurlPlaces
    DEC (HL)
    JR NZ,CurlDecimalPlace
    RET
CurlPrintZero:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    CALL CurlPutChar
    POP HL
    INC HL
    JR CurlPrintZero
CurlPutChar:
    LD E,A
    LD C,2
    CALL 5
    RET
CurlPrint:
    LD C,9
    CALL 5
    RET
CurlNewline:
    LD DE,CurlCrLf
    JP CurlPrint

CurlUsage: DB "CURL URL [D:NAME.EXT] [/O] [/T] [/S]",13,10
    DB "CURL /I [D:NAME.EXT] [/O] [/T]",13,10
    DB "STOCK CCP UPPERCASES THE COMMAND TAIL; USE /I FOR MIXED CASE.",13,10,'$'
CurlPrompt: DB "URL: $"
CurlErrorPrefix: DB "CURL: $"
CurlProtocolText: DB "CURL: INVALID OR INCOMPLETE HTTP RESPONSE.",13,10,'$'
CurlRedirectErrorText: DB "CURL: TOO MANY REDIRECTS.",13,10,'$'
CurlProgressText: DB "CURL: RECEIVED $"
CurlDoneText: DB "CURL: DOWNLOADED $"
CurlOfText: DB " OF $"
CurlBytesText: DB " BYTES.",13,10,'$'
CurlCrLf: DB 13,10,'$'
CurlGetText: DB "GET ",0
CurlHostText: DB " HTTP/1.1",13,10,"Host: ",0
CurlRequestEnd: DB 13,10,"Connection: close",13,10,13,10,0
CurlPowers: DW 0xCA00,0x3B9A,0xE100,0x05F5,0x9680,0x0098
    DW 0x4240,0x000F,0x86A0,0x0001,10000,0,1000,0,100,0,10,0,1,0
CurlCcpSp: DW 0
CurlExitCode: DB 0
CurlRedirectCount: DB 0
CurlAuthorityPtr: DW 0
CurlByteCount: DS 4
CurlTotal: DS 4
CurlNumber: DS 4
CurlDifference: DS 4
CurlPowerPtr: DW 0
CurlPlaces: DB 0
CurlDigit: DB 0
CurlPrinted: DB 0
CurlCommand: DS 128
CurlUrlBuffer: DS 128
CurlInput: DB 127,0
    DS 128

    INCLUDE "curl.url.inc"
    INCLUDE "curl.args.inc"
    INCLUDE "curl.http.inc"
    INCLUDE "curl.redirect.inc"
    INCLUDE "curl.disk.inc"
    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "x6.client.inc"
    INCLUDE "x6.start.inc"
    INCLUDE "curl.net.inc"
    DS 512
CurlStack:
    ASSERT $ < 0x8000
