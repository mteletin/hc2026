; Bounded source-level CURL fetch, not UPDATE.COM. Include curl.url.inc,
; curl.http.inc, curl.redirect.inc, curl.net.inc and its X6 dependencies.
; This component supplies CurlUrlBuffer; do not also define CURL.COM's copy.
; HL = URL (NUL within 128 readable bytes), DE = destination, BC = capacity.
; Destination must not wrap or overlap URL, code, stack or CURL/workspace.
; Writable workspace, sufficient stack and exclusive use of CURL slot 1 are
; required. Not reentrant. Clobbers AF, BC, DE, HL and CURL state.
; A=0 success, 1 URL/HTTP/transport error, 2 overflow. UpdateFetchLength is
; the exact stored byte count even on error; partial data is untrusted. No
; terminator is written. Clean close-delimited EOF cannot prove completeness.
; TLS uses CURL/card host certificate validation; no authenticity verification.
UpdateFetch:
    LD (UpdateFetchPtr),DE
    LD (UpdateFetchRoom),BC
    XOR A
    LD (UpdateFetchLength),A
    LD (UpdateFetchLength+1),A
    LD (UpdateFetchRedirects),A
    LD DE,CurlUrlBuffer
    LD B,128
UpdateFetchCopy:
    LD A,(HL)
    LD (DE),A
    OR A
    JR Z,UpdateFetchParse
    INC HL
    INC DE
    DJNZ UpdateFetchCopy
    JP UpdateFetchError
UpdateFetchParse:
    LD HL,CurlUrlBuffer
    CALL CurlParseUrl
    JP NZ,UpdateFetchError
UpdateFetchConnect:
    CALL CurlNetOpen
    JP NZ,UpdateFetchCloseError
    CALL UpdateFetchRequest
    JP NZ,UpdateFetchCloseError
    CALL CurlHttpHeaders
    JP NZ,UpdateFetchCloseError
    LD A,(CurlHttpStatus)
    CP '2'
    JR Z,UpdateFetchBody
    CALL UpdateFetchIsRedirect
    OR A
    JP Z,UpdateFetchCloseError
    LD A,(UpdateFetchRedirects)
    CP 5
    JP NC,UpdateFetchCloseError
    INC A
    LD (UpdateFetchRedirects),A
    CALL CurlNetClose
    CALL CurlResolveRedirect
    JP NZ,UpdateFetchError
    JR UpdateFetchConnect
UpdateFetchBody:
    CALL CurlHttpBodyInit
UpdateFetchNext:
    CALL CurlHttpRead
    JR C,UpdateFetchEnd
    LD HL,(UpdateFetchRoom)
    LD B,A
    LD A,H
    OR L
    JR Z,UpdateFetchOverflow
    DEC HL
    LD (UpdateFetchRoom),HL
    LD HL,(UpdateFetchPtr)
    LD (HL),B
    INC HL
    LD (UpdateFetchPtr),HL
    LD HL,(UpdateFetchLength)
    INC HL
    LD (UpdateFetchLength),HL
    JR UpdateFetchNext
UpdateFetchEnd:
    OR A
    JR NZ,UpdateFetchCloseError
    CALL CurlNetClose
    XOR A
    RET
UpdateFetchOverflow:
    CALL CurlNetClose
    LD A,2
    OR A
    RET
UpdateFetchCloseError:
    CALL CurlNetClose
UpdateFetchError:
    LD A,1
    OR A
    RET

; Same GET/Host framing and redirect status set as CURL.COM.
UpdateFetchRequest:
    LD HL,UpdateFetchGet
    CALL UpdateFetchSendZero
    RET NZ
    LD HL,CurlPath
    CALL UpdateFetchSendZero
    RET NZ
    LD HL,UpdateFetchHost
    CALL UpdateFetchSendZero
    RET NZ
    LD HL,CurlUrlBuffer
UpdateFetchScheme:
    LD A,(HL)
    INC HL
    CP ':'
    JR NZ,UpdateFetchScheme
    INC HL
    INC HL
    PUSH HL
    LD BC,0
UpdateFetchAuthority:
    LD A,(HL)
    OR A
    JR Z,UpdateFetchAuthorityEnd
    CP '/'
    JR Z,UpdateFetchAuthorityEnd
    CP '?'
    JR Z,UpdateFetchAuthorityEnd
    CP '#'
    JR Z,UpdateFetchAuthorityEnd
    INC HL
    INC BC
    JR UpdateFetchAuthority
UpdateFetchAuthorityEnd:
    POP HL
    CALL CurlNetSend
    RET NZ
    LD HL,UpdateFetchRequestEnd
UpdateFetchSendZero:
    PUSH HL
    LD BC,0
UpdateFetchCount:
    LD A,(HL)
    OR A
    JR Z,UpdateFetchSend
    INC HL
    INC BC
    JR UpdateFetchCount
UpdateFetchSend:
    POP HL
    JP CurlNetSend
UpdateFetchIsRedirect:
    LD A,(CurlHttpStatus)
    CP '3'
    JR NZ,UpdateFetchNotRedirect
    LD A,(CurlHttpStatus+1)
    CP '0'
    JR NZ,UpdateFetchNotRedirect
    LD A,(CurlHttpStatus+2)
    CP '1'
    JR Z,UpdateFetchRedirectYes
    CP '2'
    JR Z,UpdateFetchRedirectYes
    CP '3'
    JR Z,UpdateFetchRedirectYes
    CP '7'
    JR Z,UpdateFetchRedirectYes
    CP '8'
    JR NZ,UpdateFetchNotRedirect
UpdateFetchRedirectYes:
    LD A,1
    RET
UpdateFetchNotRedirect:
    XOR A
    RET
UpdateFetchGet: DB "GET ",0
UpdateFetchHost: DB " HTTP/1.1",13,10,"Host: ",0
UpdateFetchRequestEnd: DB 13,10,"Connection: close",13,10,13,10,0
UpdateFetchPtr: DW 0
UpdateFetchRoom: DW 0
UpdateFetchLength: DW 0
UpdateFetchRedirects: DB 0
CurlUrlBuffer: DS 128
