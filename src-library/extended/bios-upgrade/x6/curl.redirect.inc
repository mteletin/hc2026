; Resolve Location against CurlUrlBuffer. The two input buffers must contain
; NUL within 128 bytes. The result is assembled in private storage so failure
; leaves CurlUrlBuffer untouched. Depends on curl.url.inc (CurlParseUrl and
; CurlMatchPrefix). Literal path dot segments are removed before commit.
CurlResolveRedirect:
    ; Validate every Location byte, including any discarded fragment.
    LD HL,CurlHttpLocation
    LD B,128
    LD A,(HL)
    OR A
    JP Z,CurlRedirectBad
CurlRedirectCheck:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectChecked
    CP '!'
    JP C,CurlRedirectBad
    CP 127
    JP NC,CurlRedirectBad
    INC HL
    DJNZ CurlRedirectCheck
    JP CurlRedirectBad
CurlRedirectChecked:
    LD HL,CurlUrlBuffer
    CALL CurlParseUrl
    OR A
    JP NZ,CurlRedirectBad
    ; Locate the end of the scheme and the authority in the validated base.
    LD HL,CurlUrlBuffer
CurlRedirectSchemeScan:
    LD A,(HL)
    INC HL
    CP ':'
    JP NZ,CurlRedirectSchemeScan
    LD (CurlRedirectSchemeEnd),HL
    INC HL
    INC HL
CurlRedirectAuthorityScan:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectAuthorityEnd
    CP '/'
    JP Z,CurlRedirectAuthorityEnd
    CP '?'
    JP Z,CurlRedirectAuthorityEnd
    CP '#'
    JP Z,CurlRedirectAuthorityEnd
    INC HL
    JP CurlRedirectAuthorityScan
CurlRedirectAuthorityEnd:
    LD (CurlRedirectAuthority),HL
    LD DE,CurlRedirectBuffer
    LD HL,CurlHttpLocation
    LD BC,CurlRedirectHttp
    ; Use the URL parser's case-insensitive prefix matcher.
    PUSH DE
    LD DE,CurlRedirectHttp
    CALL CurlMatchPrefix
    POP DE
    JP Z,CurlRedirectAbsolute
    LD HL,CurlHttpLocation
    PUSH DE
    LD DE,CurlRedirectHttps
    CALL CurlMatchPrefix
    POP DE
    JP Z,CurlRedirectAbsolute
    LD HL,CurlHttpLocation
    LD A,(HL)
    CP '/'
    JP NZ,CurlRedirectNotSlash
    INC HL
    LD A,(HL)
    CP '/'
    JP NZ,CurlRedirectRoot
    ; //authority: retain only the base scheme and colon.
    LD HL,(CurlRedirectSchemeEnd)
    JP CurlRedirectPrefix
CurlRedirectRoot:
    LD HL,(CurlRedirectAuthority)
    JP CurlRedirectPrefix
CurlRedirectNotSlash:
    CP '?'
    JP Z,CurlRedirectKeepPath
    CP '#'
    JP Z,CurlRedirectKeepQuery
    ; A colon in the first path segment denotes an unsupported scheme.
    LD HL,CurlHttpLocation
CurlRedirectColonScan:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectDirectory
    CP '/'
    JP Z,CurlRedirectDirectory
    CP '?'
    JP Z,CurlRedirectDirectory
    CP '#'
    JP Z,CurlRedirectDirectory
    CP ':'
    JP Z,CurlRedirectBad
    INC HL
    JP CurlRedirectColonScan
CurlRedirectDirectory:
    LD HL,(CurlRedirectAuthority)
    LD (CurlRedirectEnd),HL
    LD A,(HL)
    CP '/'
    JP NZ,CurlRedirectNeedSlash
CurlRedirectDirScan:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectDirDone
    CP '?'
    JP Z,CurlRedirectDirDone
    CP '#'
    JP Z,CurlRedirectDirDone
    INC HL
    CP '/'
    JP NZ,CurlRedirectDirScan
    LD (CurlRedirectEnd),HL
    JP CurlRedirectDirScan
CurlRedirectDirDone:
    LD HL,(CurlRedirectEnd)
    JP CurlRedirectPrefix
CurlRedirectNeedSlash:
    LD HL,(CurlRedirectAuthority)
    CALL CurlRedirectCopyPrefix
    JP NZ,CurlRedirectBad
    LD A,'/'
    CALL CurlRedirectPut
    JP NZ,CurlRedirectBad
    JP CurlRedirectLocation
CurlRedirectKeepPath:
    LD HL,(CurlRedirectAuthority)
CurlRedirectPathScan:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectPrefix
    CP '?'
    JP Z,CurlRedirectPrefix
    CP '#'
    JP Z,CurlRedirectPrefix
    INC HL
    JP CurlRedirectPathScan
CurlRedirectKeepQuery:
    LD HL,(CurlRedirectAuthority)
CurlRedirectQueryScan:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectPrefix
    CP '#'
    JP Z,CurlRedirectPrefix
    INC HL
    JP CurlRedirectQueryScan
CurlRedirectPrefix:
    CALL CurlRedirectCopyPrefix
    JP NZ,CurlRedirectBad
CurlRedirectLocation:
CurlRedirectAbsolute:
    LD HL,CurlHttpLocation
CurlRedirectLocationLoop:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectFinish
    CP '#'
    JP Z,CurlRedirectFinish
    CALL CurlRedirectPut
    JP NZ,CurlRedirectBad
    INC HL
    JP CurlRedirectLocationLoop
CurlRedirectFinish:
    XOR A
    LD (DE),A
    LD HL,CurlRedirectBuffer
    CALL CurlParseUrl
    OR A
    JP NZ,CurlRedirectBad
    CALL CurlRedirectNormalize
    LD HL,CurlRedirectBuffer
    LD DE,CurlUrlBuffer
CurlRedirectCommit:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JP NZ,CurlRedirectCommit
    ; Keep the request fields in sync with the normalized URL.
    LD HL,CurlUrlBuffer
    JP CurlParseUrl
CurlRedirectBad:
    LD A,1
    OR A
    RET

; Normalize the validated staging URL in place. HL reads and DE writes, so
; the output never overtakes the input. Only the path is examined; the query
; is copied verbatim, and percent-encoded bytes are never decoded.
CurlRedirectNormalize:
    LD HL,CurlRedirectBuffer
CurlRedirectNormScheme:
    LD A,(HL)
    INC HL
    CP ':'
    JP NZ,CurlRedirectNormScheme
    INC HL
    INC HL
CurlRedirectNormAuthority:
    LD A,(HL)
    OR A
    RET Z
    CP '?'
    RET Z
    CP '/'
    JP Z,CurlRedirectNormStart
    INC HL
    JP CurlRedirectNormAuthority
CurlRedirectNormStart:
    LD (CurlRedirectPathStart),HL
    EX DE,HL
    ; Both pointers initially point at the first path slash.
    PUSH DE
    POP HL
CurlRedirectNormLoop:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectNormSuffix
    CP '?'
    JP Z,CurlRedirectNormSuffix
    ; At a segment boundary, recognize only literal /./ and /../ (also
    ; terminal /., /..). Leave the following slash for the next iteration.
    INC HL
    LD A,(HL)
    CP '.'
    JP NZ,CurlRedirectNormOrdinary
    INC HL
    LD A,(HL)
    CP '/'
    JP Z,CurlRedirectNormLoop
    OR A
    JP Z,CurlRedirectNormDotEnd
    CP '?'
    JP Z,CurlRedirectNormDotEnd
    CP '.'
    JP NZ,CurlRedirectNormTwoBack
    INC HL
    LD A,(HL)
    CP '/'
    JP Z,CurlRedirectNormParent
    OR A
    JP Z,CurlRedirectNormParentEnd
    CP '?'
    JP Z,CurlRedirectNormParentEnd
    DEC HL
CurlRedirectNormTwoBack:
    DEC HL
CurlRedirectNormOrdinary:
    DEC HL
    ; Copy one slash and its segment, including empty segments.
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
CurlRedirectNormCopySegment:
    LD A,(HL)
    OR A
    JP Z,CurlRedirectNormSuffix
    CP '?'
    JP Z,CurlRedirectNormSuffix
    CP '/'
    JP Z,CurlRedirectNormLoop
    LD (DE),A
    INC HL
    INC DE
    JP CurlRedirectNormCopySegment
CurlRedirectNormParentEnd:
    CALL CurlRedirectNormPop
CurlRedirectNormDotEnd:
    LD A,'/'
    LD (DE),A
    INC DE
    JP CurlRedirectNormSuffix
CurlRedirectNormParent:
    CALL CurlRedirectNormPop
    JP CurlRedirectNormLoop
; Remove the last output segment, including its preceding slash, but never
; cross the path start. Preserve the input pointer.
CurlRedirectNormPop:
    PUSH HL
CurlRedirectNormPopLoop:
    LD HL,(CurlRedirectPathStart)
    OR A
    SBC HL,DE
    JP Z,CurlRedirectNormPopDone
    DEC DE
    LD A,(DE)
    CP '/'
    JP NZ,CurlRedirectNormPopLoop
CurlRedirectNormPopDone:
    POP HL
    RET
CurlRedirectNormSuffix:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JP NZ,CurlRedirectNormSuffix
    RET

; Copy the base up to (but not including) HL to DE.
CurlRedirectCopyPrefix:
    LD (CurlRedirectEnd),HL
    LD HL,CurlUrlBuffer
CurlRedirectCopyLoop:
    PUSH DE
    LD DE,(CurlRedirectEnd)
    OR A
    SBC HL,DE
    ADD HL,DE
    POP DE
    JP Z,CurlRedirectCopyDone
    LD A,(HL)
    CALL CurlRedirectPut
    RET NZ
    INC HL
    JP CurlRedirectCopyLoop
CurlRedirectCopyDone:
    XOR A
    RET

; DE points into the 128-byte staging buffer; reserve one byte for NUL.
CurlRedirectPut:
    PUSH HL
    PUSH AF
    LD HL,CurlRedirectBuffer+127
    OR A
    SBC HL,DE
    JP Z,CurlRedirectPutFull
    POP AF
    LD (DE),A
    INC DE
    POP HL
    XOR A
    RET
CurlRedirectPutFull:
    POP AF
    POP HL
    LD A,1
    OR A
    RET
CurlRedirectHttp: DB "http://",0
CurlRedirectHttps: DB "https://",0
CurlRedirectSchemeEnd: DW 0
CurlRedirectAuthority: DW 0
CurlRedirectEnd: DW 0
CurlRedirectPathStart: DW 0
CurlRedirectBuffer: DS 128
