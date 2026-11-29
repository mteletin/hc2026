; ===========================================================================
; cpnet.ccp-read.inc -- the DIR and TYPE built-in commands
;
; What it is:  the CCP's two read-only built-ins. DIR lists the matching
;              directory entries of the current user, one "NAME     TYP" per
;              line, hiding files with the SYS attribute, or prints NO FILE.
;              TYPE prints a text file up to its ^Z. Both work only through
;              BDOS calls, the paths a transient program uses, so on a
;              mapped drive they go over the network.
; Builds:      included by cpnet.ccp.asm (CCP.SPR, built by
;              tools/CpNetSprBuilder).
; Runs on:     extended HC2000 on CP/M 2.2 with CP/NET installed, inside the
;              CCP; an include with no ORG of its own.
; Interface:   CcpDirectory, CcpTypeFile: HL = text after the command word;
;              both end by jumping to CcpPrompt or CcpError. BDOS: 2 console
;              output, 9 print string, 15 open, 16 close, 17 search first,
;              18 search next, 20 read sequential, 26 set DMA address. Uses
;              CcpArgumentFcb (cpnet.ccp-com.inc) and the buffer at 0x0080.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.ccp-read.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Read-only builtins use the same BDOS paths as transient programs.
; CcpDirectory: no argument lists every file of the current drive; a bare
; "d:" every file of drive d; otherwise the argument is one name pattern
; (wildcards allowed) with nothing after it.
CcpDirectory:
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR Z,CcpDirAll
    PUSH HL
    CALL CcpUpper
    CP 'A'
    JR C,CcpDirPattern
    CP 'Q'
    JR NC,CcpDirPattern
    SUB 'A'-1
    LD D,A
    INC HL
    LD A,(HL)
    CP ':'
    JR NZ,CcpDirPattern
    INC HL
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,CcpDirPattern
    POP HL
    PUSH DE
    CALL CcpDirDefault
    POP DE
    LD A,D
    LD (CcpArgumentFcb),A
    JR CcpDirSearch
CcpDirPattern:
    POP HL
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JP NZ,CcpError
    JR CcpDirSearch
CcpDirAll:
    CALL CcpDirDefault
; BDOS 26 puts the DMA at 0x0080, where search results land; BDOS 17
; (search first) returns 0-3, which 32-byte entry of that record matched,
; or 0xFF for none. Any other value is treated as an error.
CcpDirSearch:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,CcpArgumentFcb
    LD C,17
    CALL 5
    LD (CcpDirResult),A
    XOR A
    LD (CcpDirFound),A
CcpDirNext:
    LD A,(CcpDirResult)
    CP 0xFF
    JR Z,CcpDirEnd
    CP 4
    JP NC,CcpError
; HL = 0x0080 + 32 * code + 10: entry byte 10 is the type's second
; character, whose bit 7 is the SYS attribute; system files are skipped.
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,0x0080
    ADD HL,DE
    LD DE,10
    ADD HL,DE
    BIT 7,(HL)
    JR NZ,CcpDirContinue
; Print the name (8) and type (3) from entry byte 1, attribute bits
; masked off, then CR LF.
    LD DE,9
    OR A
    SBC HL,DE
IF FolderV2
    CALL LsAddFile
ELSE
    LD B,8
    CALL CcpPrintField
    LD A,' '
    CALL CcpPrintA
    LD B,3
    CALL CcpPrintField
    CALL CcpNewline
ENDIF
    LD A,1
    LD (CcpDirFound),A
; BDOS 18 (search next), same FCB.
CcpDirContinue:
    LD DE,CcpArgumentFcb
    LD C,18
    CALL 5
    LD (CcpDirResult),A
    JR CcpDirNext
; Nothing printed, no file and no folder: NO FILE (BDOS 9).
CcpDirEnd:
IF FolderV2
    CALL LsFlush
ENDIF
    LD A,(CcpDirFound)
    LD HL,FolderDirShown
    OR (HL)
    JP NZ,CcpPrompt
    LD DE,CcpNoFile
    LD C,9
    CALL 5
    JP CcpPrompt
; CcpDirDefault: CcpArgumentFcb = current drive, name and type all '?'.
CcpDirDefault:
    LD HL,CcpArgumentFcb
    LD (HL),0
    LD D,H
    LD E,L
    INC DE
    LD BC,35
    LDIR
    LD HL,CcpArgumentFcb+1
    LD B,11
CcpDirWildcards:
    LD (HL),'?'
    INC HL
    DJNZ CcpDirWildcards
    RET
; CcpPrintField: print B characters from HL with bit 7 cleared; HL
; advances.
CcpPrintField:
    LD A,(HL)
    AND 0x7F
    INC HL
    CALL CcpPrintA
    DJNZ CcpPrintField
    RET

; CcpTypeFile: "TYPE name", one name, no wildcards. Open it (BDOS 15) and
; print it record by record (BDOS 20 into 0x0080) up to the first ^Z
; (0x1A) or the end of the file. Once open, the file is closed on every
; path; a read or close error prints "?".
CcpTypeFile:
    CALL CcpSkipSpaces
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JP NZ,CcpError
    LD HL,CcpArgumentFcb+1
    LD B,11
CcpTypeNameCheck:
    LD A,(HL)
    CP '?'
    JP Z,CcpError
    INC HL
    DJNZ CcpTypeNameCheck
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,CcpArgumentFcb
    LD C,15
    CALL 5
    CP 0xFF
    JP Z,CcpError
CcpTypeRead:
    LD DE,CcpArgumentFcb
    LD C,20
    CALL 5
    OR A
    JR Z,CcpTypeRecord
    CP 1
    JR Z,CcpTypeClose
    LD A,1
    LD (CcpTypeError),A
    JR CcpTypeCloseFile
CcpTypeRecord:
    LD HL,0x0080
    LD B,128
CcpTypeByte:
    LD A,(HL)
    CP 0x1A
    JR Z,CcpTypeClose
    INC HL
    CALL CcpPrintA
    DJNZ CcpTypeByte
    JR CcpTypeRead
CcpTypeClose:
    XOR A
    LD (CcpTypeError),A
CcpTypeCloseFile:
    LD DE,CcpArgumentFcb
    LD C,16
    CALL 5
    CP 0xFF
    JP Z,CcpError
    LD A,(CcpTypeError)
    OR A
    JP NZ,CcpError
IF FolderV2
; Into a capture (folders.pipe.inc) the file goes as it is, without the
; screen's closing line.
    LD E,PipeModeQuery
    CALL PipeCall
    CP PipeCapture
    CALL NZ,CcpNewline
ELSE
    CALL CcpNewline
ENDIF
    JP CcpPrompt
; CcpPrintA: print A with BDOS 2, keeping BC and HL. CcpNewline: CR LF.
CcpPrintA:
    PUSH BC
    PUSH HL
    LD E,A
    LD C,2
    CALL 5
    POP HL
    POP BC
    RET
CcpNewline:
    LD A,13
    CALL CcpPrintA
    LD A,10
    JP CcpPrintA
; State: the last search result, whether DIR printed anything, and TYPE's
; read error flag.
CcpDirResult: DB 0
CcpDirFound: DB 0
CcpTypeError: DB 0
CcpNoFile: DB "NO FILE",13,10,'$'
