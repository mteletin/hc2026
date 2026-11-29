; URL parser for CURL. HL points to a zero-terminated URL of at most 127
; bytes. On success A=0, CurlHost and CurlPath are zero-terminated, CurlPort
; is little-endian and CurlKind is 0 (TCP) or 2 (TLS). A=1 means invalid.
; The caller retains the original URL for redirects and filename selection.
CurlParseUrl:
    LD DE,CurlHttp
    CALL CurlMatchPrefix
    JR NZ,CurlTryHttps
    XOR A
    LD (CurlKind),A
    LD DE,80
    JR CurlSchemeDone
CurlTryHttps:
    LD HL,(CurlUrlStart)
    LD DE,CurlHttps
    CALL CurlMatchPrefix
    JP NZ,CurlUrlBad
    LD A,2
    LD (CurlKind),A
    LD DE,443
CurlSchemeDone:
    LD (CurlPort),DE
    LD DE,CurlHost
    LD B,0
CurlHostLoop:
    LD A,(HL)
    OR A
    JR Z,CurlHostEnd
    CP '/'
    JR Z,CurlHostEnd
    CP '?'
    JR Z,CurlHostEnd
    CP '#'
    JR Z,CurlHostEnd
    CP ':'
    JR Z,CurlHostEnd
    CP '!'
    JP C,CurlUrlBad
    CP 127
    JP NC,CurlUrlBad
    CP '@'
    JP Z,CurlUrlBad
    CP '['
    JP Z,CurlUrlBad
    CP ']'
    JP Z,CurlUrlBad
    LD (DE),A
    INC DE
    INC HL
    INC B
    LD A,B
    CP 127
    JP NC,CurlUrlBad
    JR CurlHostLoop
CurlHostEnd:
    LD A,B
    OR A
    JP Z,CurlUrlBad
    XOR A
    LD (DE),A
    LD A,(HL)
    CP ':'
    JR NZ,CurlPathStart
    INC HL
    LD DE,0
    LD B,0
CurlPortLoop:
    LD A,(HL)
    CP '0'
    JR C,CurlPortEnd
    CP '9'+1
    JR NC,CurlPortEnd
    SUB '0'
    LD C,A
    INC B
    LD A,B
    CP 6
    JP NC,CurlUrlBad
    PUSH HL
    EX DE,HL
    ADD HL,HL
    JP C,CurlPortOverflow
    PUSH HL
    ADD HL,HL
    JR C,CurlPortOverflowPop
    ADD HL,HL
    JR C,CurlPortOverflowPop
    POP DE
    ADD HL,DE
    JR C,CurlPortOverflow
    LD E,C
    LD D,0
    ADD HL,DE
    JR C,CurlPortOverflow
    EX DE,HL
    POP HL
    INC HL
    JR CurlPortLoop
CurlPortOverflowPop:
    POP DE
CurlPortOverflow:
    POP HL
    JP CurlUrlBad
CurlPortEnd:
    LD A,B
    OR A
    JP Z,CurlUrlBad
    LD A,D
    OR E
    JP Z,CurlUrlBad
    LD (CurlPort),DE
CurlPathStart:
    LD DE,CurlPath
    LD A,(HL)
    CP '/'
    JR Z,CurlPathCopy
    OR A
    JR Z,CurlDefaultPath
    CP '?'
    JR Z,CurlDefaultPath
    CP '#'
    JR NZ,CurlUrlBad
CurlDefaultPath:
    LD A,'/'
    LD (DE),A
    INC DE
CurlPathCopy:
    LD B,0
CurlPathLoop:
    LD A,(HL)
    OR A
    JR Z,CurlPathEnd
    CP '#'
    JR Z,CurlPathEnd
    CP '!'
    JR C,CurlUrlBad
    CP 127
    JR NC,CurlUrlBad
    LD (DE),A
    INC DE
    INC HL
    INC B
    LD A,B
    CP 127
    JR NC,CurlUrlBad
    JR CurlPathLoop
CurlPathEnd:
    XOR A
    LD (DE),A
    RET
CurlUrlBad:
    LD A,1
    OR A
    RET

; Match an ASCII lowercase prefix case-insensitively; HL advances on success.
CurlMatchPrefix:
    LD (CurlUrlStart),HL
CurlPrefixLoop:
    LD A,(DE)
    OR A
    RET Z
    LD C,A
    LD A,(HL)
    CP 'A'
    JR C,CurlPrefixCompare
    CP 'Z'+1
    JR NC,CurlPrefixCompare
    ADD A,32
CurlPrefixCompare:
    CP C
    RET NZ
    INC HL
    INC DE
    JR CurlPrefixLoop

CurlHttp: DB "http://",0
CurlHttps: DB "https://",0
CurlUrlStart: DW 0
CurlPort: DW 0
CurlKind: DB 0
CurlHost: DS 128
CurlPath: DS 128
