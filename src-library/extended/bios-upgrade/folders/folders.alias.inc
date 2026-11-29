; ===========================================================================
; folders.alias.inc -- Linux names for the CP/M commands (shell v2)
;
; What it is:  the v2 shell's aliases: Linux names for every CP/M command.
;              A typed line whose first word is an alias is rewritten before
;              it runs: ls -> DIR, cat -> TYPE, rm -> ERA, cp a b -> PIP b=a,
;              mv a b -> REN b=a. The arguments go where the alias's text says:
;              $1 and $2 the first and second words after the command, $* all
;              of them. pwd prints the drive and folder; clear and cls clear
;              the screen (hc-term SUB). SUBMIT batch lines expand the same
;              way. The person's own aliases, one "name=text" a line ("#"
;              starts a comment, a name has up to 8 letters), are read from
;              ALIASES in C:'s /etc at every boot and come first.
; Builds:      included by folders.shell.inc when FolderV2 is set (the full
;              workstation's SHELL.SYS).
; Interface:   AliasExpand: HL = the line's first non-blank (zero-ended, in
;              CcpInput+2); returns HL at the line to run, rewritten in place
;              when it was an alias. AliasLoad: from CcpEnter, after the disk
;              reset; leaves C: and user 0 selected. Clobbers everything.
;              CcpPwdCommand and CcpClearCommand: the built-ins, entered with
;              the rest of the line on the stack.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
AliasMax EQU 126
AliasFileMax EQU 4             ; records of ALIASES read

AliasExpand:
    LD (AliasLine),HL
    LD DE,AliasWord
    LD B,9
AliasWordNext:
    LD A,(HL)
    OR A
    JR Z,AliasWordEnd
    CP ' '
    JR Z,AliasWordEnd
    CALL CcpUpper
    LD (DE),A
    INC DE
    INC HL
    DJNZ AliasWordNext
    JR AliasNone
AliasWordEnd:
    XOR A
    LD (DE),A
    CALL CcpSkipSpaces
    LD (AliasArgs),HL
    LD HL,AliasUser
    CALL AliasFind
    JR Z,AliasFound
    LD HL,AliasTable
    CALL AliasFind
    JR Z,AliasFound
AliasNone:
    LD HL,(AliasLine)
    RET
; AliasFound: HL = the alias's text; build the new line in AliasOut.
AliasFound:
    LD DE,AliasOut
AliasBuild:
    LD A,(HL)
    OR A
    JR Z,AliasBuilt
    INC HL
    CP '$'
    JR NZ,AliasLiteral
    LD A,(HL)
    INC HL
    PUSH HL
    CP '*'
    JR Z,AliasAll
    SUB '1'
    CALL AliasToken
    JR AliasCopy
AliasAll:
    LD HL,(AliasArgs)
    LD B,AliasMax
AliasCopy:
    LD A,B
    OR A
    JR Z,AliasCopied
AliasCopyNext:
    LD A,(HL)
    OR A
    JR Z,AliasCopied
    CALL AliasPutA
    INC HL
    DJNZ AliasCopyNext
AliasCopied:
    POP HL
    JR AliasBuild
AliasLiteral:
    CALL AliasPutA
    JR AliasBuild
AliasBuilt:
    XOR A
    LD (DE),A
    LD HL,AliasOut
    LD DE,CcpInput+2
    LD BC,AliasMax+1
    LDIR
    LD HL,CcpInput+2
    RET

; AliasFind: Z with HL at the text of AliasWord's alias in the table at HL;
; NZ when the table has none.
AliasFind:
    LD A,(HL)
    OR A
    JR Z,AliasFindNone
    LD DE,AliasWord
    CALL AliasCompare
    RET Z
AliasSkip:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,AliasSkip
    JR AliasFind
AliasFindNone:
    OR 1
    RET

; AliasLoad: C:'s map, then ALIASES from the folder named /etc there, read
; into AliasUser and turned in place into a table like AliasTable: each
; name upper-cased and zero-ended, then its text zero-ended. The table never
; grows longer than the lines it comes from.
AliasLoad:
    XOR A
    LD (AliasUser),A
    LD E,2
    LD C,14
    CALL 5
    CALL FolderLoadMap
    LD HL,AliasEtc
    LD DE,FolderWork
    LD BC,5
    LDIR
    CALL FolderFind
    CP 0xFF
    RET Z
    LD E,A
    LD C,32
    CALL 5
    LD HL,AliasFcb+12
    LD B,24
AliasLoadClear:
    LD (HL),0
    INC HL
    DJNZ AliasLoadClear
    LD DE,AliasFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,AliasLoadDone
    LD HL,AliasUser
    LD B,AliasFileMax
AliasLoadRecord:
    PUSH BC
    PUSH HL
    EX DE,HL
    LD C,26
    CALL 5
    LD DE,AliasFcb
    LD C,20
    CALL 5
    POP HL
    POP BC
    OR A
    JR NZ,AliasLoadRead
    LD DE,128
    ADD HL,DE
    DJNZ AliasLoadRecord
AliasLoadRead:
    LD (HL),0x1A
    LD DE,AliasFcb
    LD C,16
    CALL 5
    LD DE,0x0080
    LD C,26
    CALL 5
    CALL AliasParse
AliasLoadDone:
    LD E,0
    LD C,32
    JP 5

; AliasParse: the lines at AliasUser, up to a ^Z, into the table there.
; HL reads, DE writes, never ahead of HL.
AliasParse:
    LD HL,AliasUser
    LD D,H
    LD E,L
AliasParseLine:
    CALL CcpSkipSpaces
    CP 0x1A
    JR Z,AliasParseEnd
    CP 13
    JR Z,AliasParseNext
    CP 10
    JR Z,AliasParseNext
    CP '#'
    JR Z,AliasParseSkip
; The name, up to 8 letters, then blanks and "=".
    PUSH DE
    LD B,9
AliasParseName:
    LD A,(HL)
    CP '='
    JR Z,AliasParseNamed
    CP ' '
    JR Z,AliasParseNamed
    CP 13
    JR Z,AliasParseBad
    CP 10
    JR Z,AliasParseBad
    CP 0x1A
    JR Z,AliasParseBad
    CALL CcpUpper
    LD (DE),A
    INC DE
    INC HL
    DJNZ AliasParseName
    JR AliasParseBad
; The name's 0 is written once the read is past the "=", which it may sit on.
AliasParseNamed:
    LD A,B
    CP 9
    JR Z,AliasParseBad
    CALL CcpSkipSpaces
    CP '='
    JR NZ,AliasParseBad
    INC HL
    XOR A
    LD (DE),A
    INC DE
    CALL CcpSkipSpaces
; The text, to the end of the line.
AliasParseText:
    LD A,(HL)
    CP 13
    JR Z,AliasParseTextEnd
    CP 10
    JR Z,AliasParseTextEnd
    CP 0x1A
    JR Z,AliasParseTextEnd
    LD (DE),A
    INC DE
    INC HL
    JR AliasParseText
; Likewise the text's 0 and the CR or LF; a ^Z ends the table.
AliasParseTextEnd:
    CP 0x1A
    JR Z,AliasParseTextLast
    INC HL
    XOR A
    LD (DE),A
    INC DE
    POP AF
    JR AliasParseLine
AliasParseTextLast:
    XOR A
    LD (DE),A
    INC DE
    POP AF
    JR AliasParseEnd
; Not an alias line: what was written of it goes, the rest of it is skipped.
AliasParseBad:
    POP DE
AliasParseSkip:
    LD A,(HL)
    CP 0x1A
    JR Z,AliasParseEnd
    CP 10
    JR Z,AliasParseNext
    INC HL
    JR AliasParseSkip
AliasParseNext:
    INC HL
    JR AliasParseLine
AliasParseEnd:
    XOR A
    LD (DE),A
    RET

; AliasPutA: A at DE, and DE on, while the new line has room. Keeps HL, BC.
AliasPutA:
    PUSH AF
    PUSH HL
    LD HL,AliasOut+AliasMax
    OR A
    SBC HL,DE
    POP HL
    JR Z,AliasPutFull
    JR C,AliasPutFull
    POP AF
    LD (DE),A
    INC DE
    RET
AliasPutFull:
    POP AF
    RET

; AliasToken: HL = word A (0 = the first) of the arguments, B = its length,
; 0 when there is no such word. Keeps DE.
AliasToken:
    LD C,A
    LD HL,(AliasArgs)
AliasTokenSkip:
    LD A,C
    OR A
    JR Z,AliasTokenMeasure
AliasTokenSkipWord:
    LD A,(HL)
    OR A
    JR Z,AliasTokenNone
    CP ' '
    JR Z,AliasTokenSkipBlanks
    INC HL
    JR AliasTokenSkipWord
AliasTokenSkipBlanks:
    CALL CcpSkipSpaces
    DEC C
    JR AliasTokenSkip
AliasTokenMeasure:
    PUSH HL
    LD B,0
AliasTokenLength:
    LD A,(HL)
    OR A
    JR Z,AliasTokenDone
    CP ' '
    JR Z,AliasTokenDone
    INC B
    INC HL
    JR AliasTokenLength
AliasTokenDone:
    POP HL
    RET
AliasTokenNone:
    LD B,0
    RET

; AliasCompare: Z when the zero-ended name at HL equals the one at DE; HL
; ends just past the name's zero either way.
AliasCompare:
    LD A,(DE)
    CP (HL)
    JR NZ,AliasCompareSkip
    INC DE
    INC HL
    OR A
    JR NZ,AliasCompare
    RET
AliasCompareSkip:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,AliasCompareSkip
    OR 1
    RET

; CcpPwdCommand: "C:/src" and a new line.
CcpPwdCommand:
    POP HL
    LD C,25
    CALL 5
    ADD A,'A'
    LD E,A
    LD C,2
    CALL 5
    LD E,':'
    LD C,2
    CALL 5
    CALL FolderPrintCurrent
    CALL CcpNewline
    JP CcpPrompt
; CcpClearCommand: hc-term SUB clears the window and homes the cursor.
CcpClearCommand:
    POP HL
    LD E,0x1A
    LD C,2
    CALL 5
    JP CcpPrompt

; The aliases: each name, then its text, both zero-ended; a 0 ends the table.
AliasTable:
    DB "LS",0,"DIR $*",0
    DB "CAT",0,"TYPE $*",0
    DB "RM",0,"ERA $*",0
    DB "CP",0,"PIP $2=$1",0
    DB "MV",0,"REN $2=$1",0
    DB 0
AliasEtc: DB "/etc",0
AliasFcb: DB 0,"ALIASES    "
    DEFS 24,0
; The person's aliases (AliasLoad): the file's records, then the table.
AliasUser: DEFS AliasFileMax*128+2,0
CcpPwdName: DB "PWD        "
CcpClearName: DB "CLEAR      "
CcpClsName: DB "CLS        "
AliasLine: DW 0
AliasArgs: DW 0
AliasWord: DEFS 9,0
AliasOut: DEFS AliasMax+1,0
