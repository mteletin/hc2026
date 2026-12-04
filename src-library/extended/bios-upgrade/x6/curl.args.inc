; Parse a writable, zero-terminated CP/M command tail at HL. The caller
; supplies at most 127 bytes. Words are split in place. A=0 on success;
; CurlArgUrl and CurlArgTarget are pointers (zero when absent), and the
; option flags contain 0 or 1. /I must precede any positional word.
CurlParseArguments:
    XOR A
    LD (CurlArgInteractive),A
    LD (CurlArgOverwrite),A
    LD (CurlArgText),A
    LD (CurlArgStage),A
    LD (CurlArgUrl),A
    LD (CurlArgUrl+1),A
    LD (CurlArgTarget),A
    LD (CurlArgTarget+1),A
CurlArgNextWord:
    LD A,(HL)
    CP ' '
    JR NZ,CurlArgWord
    INC HL
    JR CurlArgNextWord
CurlArgWord:
    OR A
    JP Z,CurlArgEnd
    LD (CurlArgWordPtr),HL
CurlArgFindEnd:
    LD A,(HL)
    OR A
    JR Z,CurlArgAtEnd
    CP ' '
    JR Z,CurlArgSplit
    INC HL
    JR CurlArgFindEnd
CurlArgSplit:
    LD (HL),0
    INC HL
CurlArgAtEnd:
    LD (CurlArgNextPtr),HL
    LD HL,(CurlArgWordPtr)
    LD A,(HL)
    CP '/'
    JR NZ,CurlArgPositional
    INC HL
    LD A,(HL)
    INC HL
    LD B,A
    LD A,(HL)
    OR A
    JR NZ,CurlArgBad
    LD A,B
    CP 'I'
    JR Z,CurlArgI
    CP 'O'
    JR Z,CurlArgO
    CP 'T'
    JR Z,CurlArgT
    CP 'S'
    JR Z,CurlArgS
    JR CurlArgBad
CurlArgI:
    LD HL,(CurlArgUrl)
    LD A,H
    OR L
    JR NZ,CurlArgBad
    LD A,(CurlArgInteractive)
    OR A
    JR NZ,CurlArgBad
    INC A
    LD (CurlArgInteractive),A
    JR CurlArgContinue
CurlArgO:
    LD HL,CurlArgOverwrite
    JR CurlArgFlag
CurlArgT:
    LD HL,CurlArgText
    JR CurlArgFlag
CurlArgS:
    LD HL,CurlArgStage
CurlArgFlag:
    LD A,(HL)
    OR A
    JR NZ,CurlArgBad
    INC (HL)
    JR CurlArgContinue
CurlArgPositional:
    LD A,(CurlArgInteractive)
    OR A
    JR NZ,CurlArgDestination
    LD HL,(CurlArgUrl)
    LD A,H
    OR L
    JR NZ,CurlArgDestination
    LD HL,(CurlArgWordPtr)
    LD (CurlArgUrl),HL
    JR CurlArgContinue
CurlArgDestination:
    LD HL,(CurlArgTarget)
    LD A,H
    OR L
    JR NZ,CurlArgBad
    LD HL,(CurlArgWordPtr)
    LD (CurlArgTarget),HL
CurlArgContinue:
    LD HL,(CurlArgNextPtr)
    JP CurlArgNextWord
CurlArgEnd:
    LD A,(CurlArgInteractive)
    OR A
    JR NZ,CurlArgSuccess
    LD HL,(CurlArgUrl)
    LD A,H
    OR L
    JR Z,CurlArgBad
CurlArgSuccess:
    XOR A
    RET
CurlArgBad:
    LD A,1
    OR A
    RET

; Fill CurlTargetFcb from CurlArgTarget, or derive the name from CurlPath.
; Explicit names must be valid 8.3; derived names fold to upper case, replace
; invalid characters with '_' and truncate components to 8.3. A=0 success.
CurlMakeTarget:
    LD HL,CurlTargetFcb
    XOR A
    LD (HL),A
    LD DE,CurlTargetFcb+1
    LD BC,35
    LDIR
    LD HL,CurlTargetFcb+1
    LD B,11
CurlTargetSpaces:
    LD (HL),' '
    INC HL
    DJNZ CurlTargetSpaces
    XOR A
    LD (CurlTargetDerived),A
    LD HL,(CurlArgTarget)
    LD A,H
    OR L
    JR Z,CurlTargetDerive
    LD A,(HL)
    INC HL
    LD B,A
    LD A,(HL)
    CP ':'
    JR NZ,CurlTargetNoDrive
    LD A,B
    CALL CurlTargetUpper
    CP 'A'
    JP C,CurlArgBad
    CP 'P'+1
    JP NC,CurlArgBad
    SUB 'A'-1
    LD (CurlTargetFcb),A
    INC HL
    JR CurlTargetStart
CurlTargetNoDrive:
    DEC HL
    JR CurlTargetStart
CurlTargetDerive:
    LD A,1
    LD (CurlTargetDerived),A
    LD HL,CurlPath
    LD DE,CurlPath
CurlTargetSegment:
    LD A,(HL)
    OR A
    JR Z,CurlTargetSegmentEnd
    CP '?'
    JR Z,CurlTargetSegmentEnd
    INC HL
    CP '/'
    JR NZ,CurlTargetSegment
    LD D,H
    LD E,L
    JR CurlTargetSegment
CurlTargetSegmentEnd:
    EX DE,HL
CurlTargetStart:
    LD DE,CurlTargetFcb+1
    XOR A
    LD (CurlTargetPart),A
    LD (CurlTargetCount),A
    LD (CurlTargetNameCount),A
CurlTargetCharacter:
    LD A,(HL)
    OR A
    JP Z,CurlTargetEnd
    LD B,A
    LD A,(CurlTargetDerived)
    OR A
    LD A,B
    JR Z,CurlTargetNotQuery
    CP '?'
    JR Z,CurlTargetEnd
CurlTargetNotQuery:
    CP '.'
    JR NZ,CurlTargetCharacterValue
    LD A,(CurlTargetPart)
    OR A
    JR NZ,CurlTargetExtraDot
    LD A,(CurlTargetNameCount)
    OR A
    JP Z,CurlArgBad
    LD A,1
    LD (CurlTargetPart),A
    XOR A
    LD (CurlTargetCount),A
    LD DE,CurlTargetFcb+9
    INC HL
    JR CurlTargetCharacter
CurlTargetExtraDot:
    LD A,(CurlTargetDerived)
    OR A
    JP Z,CurlArgBad
    LD A,'_'
    JR CurlTargetStore
CurlTargetCharacterValue:
    CALL CurlTargetUpper
    CALL CurlTargetValid
    JR Z,CurlTargetStore
    LD A,(CurlTargetDerived)
    OR A
    JP Z,CurlArgBad
    LD A,'_'
CurlTargetStore:
    LD B,A
    LD A,(CurlTargetPart)
    OR A
    LD C,8
    JR Z,CurlTargetLimit
    LD C,3
CurlTargetLimit:
    LD A,(CurlTargetCount)
    CP C
    JR C,CurlTargetWrite
    LD A,(CurlTargetDerived)
    OR A
    JP Z,CurlArgBad
    INC HL
    JR CurlTargetCharacter
CurlTargetWrite:
    LD A,B
    LD (DE),A
    INC DE
    LD A,(CurlTargetCount)
    INC A
    LD (CurlTargetCount),A
    LD A,(CurlTargetPart)
    OR A
    JR NZ,CurlTargetAdvance
    LD A,1
    LD (CurlTargetNameCount),A
CurlTargetAdvance:
    INC HL
    JR CurlTargetCharacter
CurlTargetEnd:
    LD A,(CurlTargetNameCount)
    OR A
    JP Z,CurlArgBad
    XOR A
    RET
CurlTargetUpper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 32
    RET
; Return Z for an allowed CP/M filename character, preserving A.
CurlTargetValid:
    CP '!'
    JR C,CurlTargetInvalid
    CP 127
    JR NC,CurlTargetInvalid
    PUSH HL
    LD HL,CurlTargetInvalidChars
CurlTargetValidLoop:
    CP (HL)
    JR Z,CurlTargetInvalidPop
    INC HL
    LD C,A
    LD A,(HL)
    OR A
    LD A,C
    JR NZ,CurlTargetValidLoop
    POP HL
    CP A
    RET
CurlTargetInvalidPop:
    POP HL
CurlTargetInvalid:
    OR 1
    RET

CurlTargetInvalidChars: DB "<>.,;:=?*[]/\|",0
CurlArgUrl: DW 0
CurlArgTarget: DW 0
CurlArgWordPtr: DW 0
CurlArgNextPtr: DW 0
CurlArgInteractive: DB 0
CurlArgOverwrite: DB 0
CurlArgText: DB 0
CurlArgStage: DB 0
CurlTargetFcb: DS 36
CurlTargetDerived: DB 0
CurlTargetPart: DB 0
CurlTargetCount: DB 0
CurlTargetNameCount: DB 0
