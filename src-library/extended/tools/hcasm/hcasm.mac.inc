; ===========================================================================
; hcasm.mac.inc -- HCASM's macros
;
; What it is:  NAME MACRO a,b ... ENDM (or MACRO NAME a,b) and its use as an
;              operation: NAME x,y. A macro's body is not kept in memory:
;              the macro remembers the file it is in and where its body
;              begins, and each use reads the body again from there, with
;              every parameter name in it replaced by the use's text for it
;              (whole names only; not inside strings, 'c' or comments), as
;              the host does. So a body of any length costs a few bytes.
; Layout:      a macro in the symbol heap: the next macro (2), the name's
;              length (1), the name in upper case, the file (12: drive and
;              name), the record its body begins in (2), the place in that
;              record (1), the line number of its MACRO line (2), the number
;              of parameters (1), then each parameter: its length, its name
;              in upper case.
; Interface:   MacroFind (WordBuf/WordLen -> Z and HL = the macro),
;              DoMacroDef (a MACRO line), MacroExpand (HL = the macro, the
;              line's operands are its arguments), SubstLine (a body line
;              just read, in LineBuf).
; ===========================================================================

MacroFind:
    LD HL,(MacroList)
.next:
    LD A,H
    OR L
    JR NZ,.entry
    OR 1
    RET
.entry:
    PUSH HL
    INC HL
    INC HL
    LD A,(WordLen)
    CP (HL)
    JR NZ,.differ
    LD B,A
    INC HL
    LD DE,WordBuf
.cmp:
    LD A,(DE)
    CP (HL)
    JR NZ,.differ
    INC HL
    INC DE
    DJNZ .cmp
    POP HL
    XOR A
    RET
.differ:
    POP HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    JR .next

; DoMacroDef: a MACRO line. The lines to its ENDM are passed over whether or
; not the text around it is active; the macro is made only when it is.
DoMacroDef:
    LD A,1
    LD (MacSkip),A
    LD A,(Active)
    OR A
    RET Z
    LD A,(LabelLen)
    OR A
    JR Z,.inline
    LD B,A
    LD HL,(LabelPtr)
    JR .named
.inline:
    LD HL,(ArgPtr)        ; MACRO NAME parameters
    PUSH HL
    LD B,0
.token:
    LD A,(HL)
    OR A
    JR Z,.tokenend
    CALL IsSpace
    JR Z,.tokensep
    CP ','
    JR Z,.tokensep
    INC HL
    INC B
    JR .token
.tokensep:
    INC HL
.tokenend:
    LD (ArgPtr),HL
    POP HL
    LD A,B
    OR A
    JR NZ,.named
    LD HL,MsgMacroName
    JP Error
.named:
    LD A,B
    CP 32
    JR C,.fits
    LD HL,MsgNameLong
    JP Error
.fits:
    LD (WordLen),A
    LD DE,WordBuf
.copy:
    LD A,(HL)
    CALL Upper
    LD (DE),A
    INC HL
    INC DE
    DJNZ .copy
    CALL MacroFind
    JR NZ,.new
    LD A,(Pass)           ; known from the first pass
    OR A
    RET NZ
    LD HL,MsgMacroDup
    JP Error
.new:
    LD HL,(HeapPtr)       ; room for the largest entry there can be
    LD DE,420
    ADD HL,DE
    JP C,.full
    LD DE,(MemTop)
    OR A
    SBC HL,DE
    JP NC,.full
    LD HL,(HeapPtr)
    LD DE,(MacroList)
    LD (MacroList),HL
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD A,(WordLen)
    LD (HL),A
    INC HL
    LD C,A
    LD B,0
    EX DE,HL
    LD HL,WordBuf
    LDIR
    LD HL,CurFcb          ; the file being read
    LD BC,12
    LDIR
    LD HL,CurRecord       ; where its next line begins, and its folder
    LD BC,6
    LDIR
    LD (MacCountAt),DE
    XOR A
    LD (DE),A
    INC DE
    LD (HeapPtr),DE
    CALL ArgsBegin
.param:
    LD DE,Operand1
    CALL NextOperand
    JR C,.path
    LD B,A
    LD HL,(HeapPtr)
    LD (HL),A
    INC HL
    LD DE,Operand1
.pcopy:
    LD A,(DE)
    CALL Upper
    LD (HL),A
    INC HL
    INC DE
    DJNZ .pcopy
    LD (HeapPtr),HL
    LD HL,(MacCountAt)
    INC (HL)
    JR .param
.path:
    LD HL,CurPath         ; and the file's path, for the INCLUDEs in the body
    LD DE,(HeapPtr)
    CALL CopyZ
    INC DE
    LD (HeapPtr),DE
    RET
.full:
    LD HL,MsgSymFull
    JP Error

; MacroExpand: the macro at HL is used: its body is read next, as an
; included file is, from the place the macro remembers.
MacroExpand:
    LD (MacPtr),HL
    LD A,(IncDepth)
    CP IncMax
    JR C,.room
    LD HL,MsgIncDeep
    JP Error
.room:
    CALL ArgSlot          ; the use's arguments, one after another
    LD (ArgDst),HL
    XOR A
    LD (ArgCount),A
    CALL ArgsBegin
.arg:
    LD DE,Operand1
    CALL NextOperand
    JR C,.argsdone
    LD C,A
    LD B,0
    INC BC                ; with its end
    LD HL,Operand1
    LD DE,(ArgDst)
    LDIR
    LD (ArgDst),DE
    LD HL,ArgCount
    INC (HL)
    JR .arg
.argsdone:
    LD HL,(MacPtr)
    INC HL
    INC HL
    LD E,(HL)
    LD D,0
    INC HL
    ADD HL,DE
    LD (MacFile),HL
    LD DE,18
    ADD HL,DE
    LD A,(ArgCount)
    CP (HL)
    JR Z,.counted
    LD HL,MsgMacroArgs
    JP Error
.counted:
    LD A,(IncDepth)       ; the file being read is put aside
    CALL IncSlot
    EX DE,HL
    LD HL,CurFcb
    LD BC,CurSize
    LDIR
    LD HL,IncDepth
    INC (HL)
    LD HL,(MacFile)
    LD DE,CurFcb
    LD BC,12
    LDIR
    PUSH HL               ; the place in the file
    EX DE,HL
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    POP HL
    PUSH HL
    LD DE,5               ; the file's folder
    ADD HL,DE
    LD A,(HL)
    LD (CurUser),A
    CALL SetUser
    LD DE,CurFcb
    LD C,15
    CALL BDOS
    POP HL
    INC A
    JP Z,.lost
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (CurRecord),DE
    LD (CurFcb+33),DE
    XOR A
    LD (CurFcb+35),A
    LD A,(HL)
    INC HL
    LD (BufPos),A
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (LineNo),DE
    INC HL
    INC HL                ; over the folder, to the parameters and the path after them
    LD B,(HL)
    INC HL
    INC B
.over:
    DEC B
    JR Z,.pathed
    LD E,(HL)
    LD D,0
    ADD HL,DE
    INC HL
    JR .over
.pathed:
    LD DE,CurPath
    CALL CopyZ
    LD HL,(MacPtr)
    LD (MacEntry),HL
    LD DE,SrcBuf
    LD C,26
    CALL BDOS
    LD DE,CurFcb          ; to the record, then read it in the ordinary way
    LD C,33
    CALL BDOS
    OR A
    JR NZ,.lost
    LD DE,CurFcb
    LD C,20
    CALL BDOS
    OR A
    RET Z
.lost:
    CALL IncludePop
    LD HL,MsgMacroRead
    JP Error

; ArgSlot: HL = where the arguments of the use at include depth A are kept.
ArgSlot:
    LD H,A
    LD L,0
    LD DE,ArgsArea
    ADD HL,DE
    RET

; SubstLine: the body line in LineBuf with the parameters replaced.
SubstLine:
    LD HL,LineBuf
    LD DE,Operand3
    LD BC,LineMax+2
    LDIR
    LD HL,LineMax
    LD (SubstLeft),HL
    LD HL,Operand3
    LD DE,LineBuf
.next:
    LD A,(HL)
    OR A
    JR Z,.end
    CP '"'
    JR Z,.string
    CP 0x27
    JR Z,.char
    CP ';'
    JR Z,.rest
    CP '_'
    JR Z,.ident
    CALL IsLetter
    JR NC,.ident
.one:
    CALL .put
    INC HL
    JR .next
.end:
    LD (DE),A
    RET
.rest:
    LD A,(HL)             ; a comment: as it is
    OR A
    JR Z,.end
    CALL .put
    INC HL
    JR .rest
.string:
    CALL .put
    INC HL
.instring:
    LD A,(HL)
    OR A
    JR Z,.end
    CALL .put
    INC HL
    CP '"'
    JR NZ,.instring
    JR .next
.char:
    INC HL                ; 'c' goes over whole
    LD A,(HL)
    DEC HL
    OR A
    JR Z,.quote
    INC HL
    INC HL
    LD A,(HL)
    DEC HL
    DEC HL
    CP 0x27
    JR NZ,.quote
    CALL .put
    INC HL
    LD A,(HL)
    CALL .put
    INC HL
.quote:
    LD A,0x27
    JR .one
.ident:
    LD (IdStart),HL
    LD B,0
.idscan:
    LD A,(HL)
    CALL IsWordChar
    JR C,.idend
    INC HL
    INC B
    JR .idscan
.idend:
    LD (IdEnd),HL
    PUSH DE
    CALL ParamIndex
    JR C,.keep
    CALL ArgValue
    POP DE
.value:
    LD A,(HL)
    OR A
    JR Z,.after
    CALL .put
    INC HL
    JR .value
.after:
    LD HL,(IdEnd)
    JP .next
.keep:
    POP DE
    LD HL,(IdStart)
.keepcopy:
    LD A,(IdEnd)
    CP L
    JR NZ,.keepone
    LD A,(IdEnd+1)
    CP H
    JP Z,.next
.keepone:
    LD A,(HL)
    CALL .put
    INC HL
    JR .keepcopy
.put:
    LD (DE),A
    INC DE
    PUSH AF
    PUSH HL
    LD HL,(SubstLeft)
    DEC HL
    LD (SubstLeft),HL
    LD A,H
    OR L
    JR Z,.long
    POP HL
    POP AF
    RET
.long:
    POP HL
    POP AF
    LD HL,MsgLineLong
    JP Error

; ParamIndex: the number of the parameter whose name is the B characters at
; IdStart (any case), in A; carry when it is none of the macro being read.
ParamIndex:
    LD A,B
    LD (IdLen),A
    LD HL,(MacEntry)
    INC HL
    INC HL
    LD E,(HL)
    LD D,0
    ADD HL,DE
    LD DE,19
    ADD HL,DE
    LD A,(HL)
    INC HL
    OR A
    JR Z,.none
    LD C,A
    XOR A
    LD (IdIndex),A
.name:
    LD A,(IdLen)
    CP (HL)
    JR NZ,.skip
    PUSH HL
    PUSH BC
    LD B,A
    INC HL
    LD DE,(IdStart)
.cmp:
    LD A,(DE)
    CALL Upper
    CP (HL)
    JR NZ,.differ
    INC HL
    INC DE
    DJNZ .cmp
    POP BC
    POP HL
    LD A,(IdIndex)
    OR A
    RET
.differ:
    POP BC
    POP HL
.skip:
    LD E,(HL)
    LD D,0
    ADD HL,DE
    INC HL
    LD A,(IdIndex)
    INC A
    LD (IdIndex),A
    DEC C
    JR NZ,.name
.none:
    SCF
    RET

; ArgValue: HL = the text of argument A of the use being read.
ArgValue:
    LD C,A
    LD A,(IncDepth)
    DEC A
    CALL ArgSlot
    INC C
.skip:
    DEC C
    RET Z
.over:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,.over
    JR .skip

WordEndm:   DB 4,"ENDM"

MsgMacroName:   DB "MACRO requires a name.",0
MsgMacroDup:    DB "Duplicate macro.",0
MsgMacroArgs:   DB "Wrong number of macro arguments.",0
MsgMacroRead:   DB "The macro's file cannot be read again.",0
MsgMacroOpen:   DB "Unclosed MACRO block.",0
MsgEndm:        DB "Unexpected ENDM.",0

MacroList:  DW 0
MacSkip:    DB 0
MacPtr:     DW 0
MacFile:    DW 0
MacCountAt: DW 0
ArgDst:     DW 0
ArgCount:   DB 0
SubstLeft:  DW 0
IdStart:    DW 0
IdEnd:      DW 0
IdLen:      DB 0
IdIndex:    DB 0
