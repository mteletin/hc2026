; ===========================================================================
; hcasm.ins.inc -- HCASM's instructions
;
; What it is:  an instruction line matched against the generated table
;              (hcasm.optab.inc). A mnemonic's entries are tried in the
;              table's order and the first that fits is the instruction, as
;              on the host, so both pick the same encoding.
; How an operand fits a form (spaces outside 'c' do not count):
;              a fixed form (a register, a condition, (HL)...) by its text;
;              (IX+d) and (IY+d) by "(IX" ... ")" with nothing, +x or -x
;              between; (n) and (nn) by parentheses around anything that is
;              not a register or an index; n, nn and e by anything that is
;              not a register and not wholly in parentheses; a selector
;              (the 3 of BIT 3,A) by an expression of that value.
; Interface:   Instruction: the line's operation is in WordBuf/WordLen and
;              its operands at ArgPtr.
; ===========================================================================

OpdRegister EQU 1         ; the operand is a register or a condition name
OpdParen    EQU 2         ; it is wholly in parentheses
OpdIx       EQU 4         ; it fits (IX+d)
OpdIy       EQU 8         ; it fits (IY+d)
OpdParenVal EQU 16        ; it fits (n) and (nn)
OpdBare     EQU 32        ; it fits n, nn and e
OpdBareIx   EQU 64        ; it fits IX+d
OpdBareIy   EQU 128       ; it fits IY+d

Instruction:
    CALL SplitEz80Suffix
    LD HL,OpMnemonics
    CALL FindWord
    JR Z,.known
    LD HL,MsgUnknownIns
    JP Error
.known:
    LD (EntryPtr),HL
    CALL ArgsBegin
    XOR A
    LD (OpdCount),A
.read:
    LD A,(OpdCount)
    CP 3
    JR Z,.fourth
    CALL OpdBuffer
    CALL NextOperand
    JR C,.match
    LD A,(OpdCount)
    CALL Classify
    LD HL,OpdCount
    INC (HL)
    JR .read
.fourth:
    LD A,(ArgComma)       ; no instruction has more than three operands
    OR A
    JP NZ,.invalid
    LD HL,(ArgPtr)
    CALL SkipSpace
    LD A,(HL)
    OR A
    JP NZ,.invalid
.match:
    LD HL,(EntryPtr)
    LD A,(HL)
    CP 0xFF
    JP Z,.invalid
    LD (EntryHead),A
    AND 3
    LD B,A
    LD A,(OpdCount)
    CP B
    JR NZ,.nextentry
    INC HL
    LD C,0
.operand:
    LD A,C
    CP B
    JR Z,.matched
    LD A,(HL)
    PUSH HL
    PUSH BC
    CALL MatchForm
    POP BC
    POP HL
    JR NZ,.nextentry
    INC HL
    INC C
    JR .operand
.nextentry:
    LD HL,(EntryPtr)      ; over the head, the forms, the encoding and the slots
    LD A,(HL)
    LD C,A
    AND 3
    LD B,A
    LD A,C
    RRCA
    RRCA
    AND 7
    ADD A,B
    LD B,A
    LD A,C
    RLCA
    RLCA
    RLCA
    AND 3
    ADD A,B
    INC A
    LD E,A
    LD D,0
    ADD HL,DE
    LD (EntryPtr),HL
    JR .match
.invalid:
    LD HL,MsgInvalidOps
    JP Error

.matched:
    LD A,(EntryHead)      ; HL is at the encoding
    RRCA
    RRCA
    AND 7
    LD C,A
    LD B,0
    LD DE,InsBytes
    LD A,(HasSuffix)
    OR A
    JR Z,.nosuf
    LD A,(SuffixPrefix)
    LD (DE),A
    INC DE
    LD A,C
    INC A
    JR .setlen
.nosuf:
    LD A,C
.setlen:
    LD (InsLen),A
    LDIR
    LD (SlotPtr),HL
    LD A,(EntryHead)
    RLCA
    RLCA
    RLCA
    AND 3
    LD (SlotsLeft),A
.slot:
    LD A,(SlotsLeft)
    OR A
    JP Z,.emit
    DEC A
    LD (SlotsLeft),A
    LD HL,(SlotPtr)
    LD A,(HL)
    INC HL
    LD (SlotPtr),HL
    LD (SlotByte),A
    RRCA
    RRCA
    RRCA
    RRCA
    AND 3
    CALL SlotValue        ; the value of the operand the slot comes from
    LD A,(SlotByte)
    AND 3
    JP Z,.byte
    DEC A
    JP Z,.word
    DEC A
    JP Z,.displacement
    ; Relative jump e: target (DEHL) - (Logical + InsLen)
    LD A,(CpuArch)
    CP 2
    JR NZ,.rel16
    LD A,(AdlMode)
    OR A
    JR Z,.rel16
    PUSH BC
    LD BC,(Logical)
    OR A
    SBC HL,BC
    PUSH HL
    EX DE,HL
    LD BC,(Logical+2)
    SBC HL,BC
    EX DE,HL
    POP HL
    LD A,(InsLen)
    LD C,A
    LD B,0
    OR A
    SBC HL,BC
    JR NC,.relNoBorrow
    DEC DE
.relNoBorrow:
    POP BC
    LD A,(Pass)
    OR A
    JP Z,.low
    LD A,D
    OR E
    OR H
    JR NZ,.relBack32
    BIT 7,L
    JP Z,.low
.far:
    LD HL,MsgRelative
    JP Error
.relBack32:
    LD A,D
    AND E
    AND H
    INC A
    JR NZ,.far
    BIT 7,L
    JR Z,.far
    JP .low
.rel16:
    LD BC,(Logical)       ; relative: from the address after the instruction,
    OR A                  ; in 16 bits, so a jump may go round the end of memory
    SBC HL,BC
    LD A,(InsLen)
    LD C,A
    LD B,0
    OR A
    SBC HL,BC
    LD A,(Pass)
    OR A
    JR Z,.low
    LD A,H
    OR A
    JR NZ,.backwards
    BIT 7,L
    JR Z,.low
    JR .far
.backwards:
    INC A
    JR NZ,.far
    BIT 7,L
    JR Z,.far
    JR .low
.displacement:
    LD A,(Pass)
    OR A
    JR Z,.low
    LD A,D
    OR E
    OR H
    JR NZ,.negative
    BIT 7,L
    JR Z,.low
.wide:
    LD HL,MsgDisplacement
    JP Error
.negative:
    LD A,D
    AND E
    AND H
    INC A
    JR NZ,.wide
    BIT 7,L
    JR Z,.wide
    JR .low
.byte:
    CALL AsByte
    LD L,A
.low:
    LD A,L
    CALL .place
    LD (HL),A
    JP .slot
.word:
    PUSH DE
    PUSH HL
    CALL .place
    POP BC
    LD (HL),C
    INC HL
    LD (HL),B
    POP DE
    LD A,(CpuArch)
    CP 2
    JP NZ,.slot
    LD A,(EffectiveIl)
    OR A
    JP Z,.slot
    INC HL
    LD (HL),E
    LD HL,InsLen
    INC (HL)
    JP .slot
.place:
    PUSH AF               ; HL = where the slot goes in the encoding
    LD A,(SlotByte)
    RRCA
    RRCA
    AND 3
    LD B,A
    LD A,(HasSuffix)
    ADD A,B
    LD E,A
    LD D,0
    LD HL,InsBytes
    ADD HL,DE
    POP AF
    RET
.emit:
    LD HL,InsBytes
    LD A,(InsLen)
    LD B,A
.out:
    LD A,(HL)
    PUSH HL
    PUSH BC
    CALL Emit
    POP BC
    POP HL
    INC HL
    DJNZ .out
    RET

; OpdBuffer: DE = the text buffer of operand A.
OpdBuffer:
    LD DE,Operand1
    OR A
    RET Z
    LD DE,Operand2
    DEC A
    RET Z
    LD DE,Operand3
    RET

; Classify: operand A, just read: its spaces go, and what it can be is
; worked out once, for every entry it will be held against.
Classify:
    LD (OpdIdx),A
    CALL OpdBuffer
    LD (OpdText),DE
    LD H,D
    LD L,E
    LD B,0
.strip:
    LD A,(HL)
    OR A
    JR Z,.stripped
    CALL IsSpace
    JR Z,.skip
    CP 0x27
    JR NZ,.put
    INC HL                ; 'c' stays whole, a space in it too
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
    LD (DE),A
    INC DE
    INC HL
    LD A,(HL)
    LD (DE),A
    INC DE
    INC HL
    INC B
    INC B
.quote:
    LD A,0x27
.put:
    LD (DE),A
    INC DE
    INC B
.skip:
    INC HL
    JR .strip
.stripped:
    LD (DE),A
    LD A,(OpdIdx)
    LD E,A
    LD D,0
    LD HL,OpdEvald
    ADD HL,DE
    LD (HL),0
    LD HL,OpdLen
    ADD HL,DE
    LD (HL),B
    LD A,B
    LD (OpdSize),A
    LD HL,(OpdText)
    CALL FixedFind
    JR C,.notfixed
    CP OpFormMb
    JR NZ,.fixed
    LD A,(CpuArch)
    CP 2
    LD A,OpFormMb
    JR Z,.fixed
.notfixed:
    LD A,0xFF
.fixed:
    LD C,A
    LD A,(OpdIdx)
    LD E,A
    LD D,0
    LD HL,OpdFixed
    ADD HL,DE
    LD (HL),C
    LD B,0                ; what the operand can be
    LD HL,(OpdText)
    LD A,(HL)
    CP '('
    JR Z,.open
    LD A,C
    INC A
    JR Z,.notreg
    LD B,OpdRegister
    JR .checkBareIdx
.notreg:
    LD B,OpdBare
.checkBareIdx:
    LD A,(OpdSize)
    CP 2
    JP C,.classified
    LD HL,(OpdText)
    LD A,(HL)
    CALL Upper
    CP 'I'
    JP NZ,.classified
    INC HL
    LD A,(HL)
    CALL Upper
    LD C,OpdBareIx
    CP 'X'
    JR Z,.bareIdxMatch
    LD C,OpdBareIy
    CP 'Y'
    JP NZ,.classified
.bareIdxMatch:
    LD A,(OpdSize)
    CP 2
    JR NZ,.bareIdxDisp
    LD A,B
    OR C
    LD B,A
    JP .classified
.bareIdxDisp:
    INC HL
    LD A,(HL)
    CP '+'
    JR Z,.bareIdxOnly
    CP '-'
    JP NZ,.classified
.bareIdxOnly:
    LD B,C
    JP .classified
.open:
    LD A,(OpdSize)
    LD E,A
    LD D,0
    ADD HL,DE
    DEC HL
    LD A,(HL)
    CP ')'
    JR NZ,.notreg
    LD B,OpdParen
    LD A,(OpdSize)
    CP 3
    JR C,.classified      ; ()
    LD HL,(OpdText)
    INC HL
    LD A,(HL)
    CALL Upper
    CP 'I'
    JR NZ,.value
    INC HL
    LD A,(HL)
    CALL Upper
    LD C,OpdIx
    CP 'X'
    JR Z,.index
    LD C,OpdIy
    CP 'Y'
    JR NZ,.value
.index:
    INC HL
    LD A,(HL)             ; (IX) alone, or a sign after the register
    CP '+'
    JR Z,.signed
    CP '-'
    JR Z,.signed
    LD A,(OpdSize)
    CP 4
    JR NZ,.value
    LD A,B
    OR C
    LD B,A
    JR .classified        ; (IX) is a register inside: never a value
.signed:
    LD A,B
    OR C
    LD B,A
    JR .classified        ; an index is never (n)
.value:
    PUSH BC
    LD HL,(OpdText)
    INC HL
    LD A,(OpdSize)
    SUB 2
    LD B,A
    PUSH HL
    CALL FixedFind
    POP HL
    POP BC
    JR C,.isvalue
    LD A,(HL)             ; a register inside the parentheses is no value
    CP '('
    JR NZ,.classified
.isvalue:
    LD A,B
    OR OpdParenVal
    LD B,A
.classified:
    LD A,(OpdIdx)
    LD E,A
    LD D,0
    LD HL,OpdFlags
    ADD HL,DE
    LD (HL),B
    RET

; FixedFind: the number of the fixed form whose text is the B characters at
; HL (any case) in A, or carry.
FixedFind:
    LD (FindPtr),HL
    LD A,B
    LD (FindLen),A
    LD DE,OpFixedNames
    LD C,0
.entry:
    LD A,(DE)
    LD B,A
    INC DE
    LD A,(FindLen)
    CP B
    JR NZ,.skip
    LD HL,(FindPtr)
    PUSH DE
.cmp:
    LD A,(DE)
    PUSH BC
    LD C,A
    LD A,(HL)
    CALL Upper
    CP C
    POP BC
    JR NZ,.differ
    INC HL
    INC DE
    DJNZ .cmp
    POP DE
    LD A,C
    OR A
    RET
.differ:
    POP DE
    DEC DE
    LD A,(DE)
    LD B,A
    INC DE
.skip:
    LD L,B
    LD H,0
    ADD HL,DE
    EX DE,HL
    INC C
    LD A,C
    CP OpFixedCount
    JR NZ,.entry
    SCF
    RET

; MatchForm: Z when operand C fits form A.
MatchForm:
    LD B,A
    LD E,C
    LD D,0
    CP OpFixedCount
    JR NC,.notfixed
    LD HL,OpdFixed
    ADD HL,DE
    LD A,(HL)
    CP B
    RET
.notfixed:
    CP OpFirstSelector
    JR NC,.selector
    SUB OpFixedCount
    PUSH DE
    LD E,A
    LD HL,FormMasks
    ADD HL,DE
    LD A,(HL)
    POP DE
    LD HL,OpdFlags
    ADD HL,DE
    AND (HL)
    JR Z,.no
    XOR A
    RET
.no:
    OR 1
    RET
.selector:
    LD HL,OpdFlags
    ADD HL,DE
    LD A,(HL)
    AND OpdRegister
    RET NZ
    LD A,B
    SUB OpFirstSelector
    PUSH DE
    LD E,A
    LD HL,OpSelectorValues
    ADD HL,DE
    LD A,(HL)
    LD (Selector),A
    POP DE
    LD HL,OpdEvald        ; the operand's value is worked out once
    ADD HL,DE
    LD A,(HL)
    OR A
    JR NZ,.have
    LD (HL),1
    LD A,E
    PUSH DE
    CALL OpdBuffer
    EX DE,HL
    CALL Eval
    LD B,D
    LD C,E
    POP DE
    PUSH HL
    LD HL,OpdValue
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),C
    INC HL
    LD (HL),B
    DEC HL
    DEC HL
    DEC HL
    JR .compare
.have:
    LD HL,OpdValue
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
    ADD HL,DE
.compare:
    LD A,(Selector)
    CP (HL)
    RET NZ
    INC HL
    LD A,(HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    RET

; SlotValue: DEHL = the value in operand A, by the form the entry has there.
SlotValue:
    LD C,A
    LD B,0
    LD HL,(EntryPtr)
    INC HL
    ADD HL,BC
    LD A,(HL)
    LD (SlotForm),A
    LD HL,OpdLen
    ADD HL,BC
    LD A,(HL)
    LD (OpdSize),A
    LD A,C
    CALL OpdBuffer
    EX DE,HL
    LD A,(SlotForm)
    CP OpFormN
    JP NC,Eval            ; n, nn, e: the whole operand
    CP OpFormParenN
    JR NC,.insideParen
    CP OpFormBareIxD
    JR NC,.bareIndex
    LD A,(OpdSize)        ; (IX+d): what follows the register; nothing is 0
    CP 4
    JR NZ,.index
    LD HL,0
    LD D,H
    LD E,L
    RET
.bareIndex:
    LD A,(OpdSize)
    CP 2
    JR NZ,.bareDisp
    LD HL,0
    LD D,H
    LD E,L
    RET
.bareDisp:
    INC HL
    INC HL
    JP Eval
.insideParen:
    LD C,1                ; (n), (nn): what is inside the parentheses
    JR .inside
.index:
    LD C,3
.inside:
    PUSH HL
    LD A,(OpdSize)
    LD E,A
    LD D,0
    ADD HL,DE
    DEC HL
    LD (HL),0             ; the closing parenthesis is put back afterwards
    EX (SP),HL
    LD B,0
    ADD HL,BC
    CALL Eval
    EX (SP),HL
    LD (HL),')'
    POP HL
    RET

; The forms with a value, in the table's order: what the operand must be.
FormMasks:
    DB OpdIx,OpdIy,OpdBareIx,OpdBareIy,OpdParenVal,OpdParenVal,OpdBare,OpdBare,OpdBare

; SplitEz80Suffix: when CpuArch == 2 (EZ80) and WordBuf contains '.', splits
; WordBuf at '.' into base mnemonic and sets HasSuffix/SuffixPrefix/EffectiveIl.
SplitEz80Suffix:
    XOR A
    LD (HasSuffix),A
    LD A,(AdlMode)
    LD (EffectiveIl),A
    LD A,(CpuArch)
    CP 2
    RET NZ
    LD HL,WordBuf
    LD A,(WordLen)
    OR A
    RET Z
    LD B,A
    LD C,0
.scanDot:
    LD A,(HL)
    CP '.'
    JR Z,.foundDot
    INC HL
    INC C
    DJNZ .scanDot
    RET
.foundDot:
    LD A,C
    OR A
    RET Z
    DEC B                 ; B = suffix length after '.'
    RET Z
    INC HL                ; HL = suffix start
    PUSH BC               ; C = base len, B = suffix len
    PUSH HL
    LD A,B
    CP 3
    JR Z,.len3
    CP 2
    JR Z,.len2
    CP 1
    JR Z,.len1
    POP HL
    POP BC
    RET
.len3:
    LD DE,SufSis
    CALL .eq3
    JR Z,.isSis
    LD DE,SufLis
    CALL .eq3
    JR Z,.isLis
    LD DE,SufSil
    CALL .eq3
    JR Z,.isSil
    LD DE,SufLil
    CALL .eq3
    JR Z,.isLil
    POP HL
    POP BC
    RET
.len2:
    LD DE,SufIs
    CALL .eq2
    JR Z,.isSis
    LD DE,SufIl
    CALL .eq2
    JR Z,.isSil
    POP HL
    POP BC
    RET
.len1:
    LD A,(HL)
    CP 'S'
    JR Z,.isSis
    CP 'L'
    JR Z,.isL
    POP HL
    POP BC
    RET
.isSis:
    LD A,0x40
    LD D,0
    JR .apply
.isLis:
    LD A,0x49
    LD D,0
    JR .apply
.isSil:
    LD A,0x52
    LD D,1
    JR .apply
.isLil:
    LD A,0x5B
    LD D,1
    JR .apply
.isL:
    ; .L is .LIL (0x5B) for CALL/JP/RST, .LIS (0x49) otherwise
    POP HL
    POP BC
    PUSH BC
    PUSH HL
    LD A,C
    LD (WordLen),A
    LD HL,WordBuf
    LD A,C
    CP 4
    JR NZ,.chkJp
    LD DE,WordCall
    CALL .eqWord
    JR Z,.isLil
    JR .isLis
.chkJp:
    CP 2
    JR NZ,.chkRst
    LD DE,WordJp
    CALL .eqWord
    JR Z,.isLil
    JR .isLis
.chkRst:
    CP 3
    JR NZ,.isLis
    LD DE,WordRst
    CALL .eqWord
    JR Z,.isLil
    JR .isLis
.apply:
    LD (SuffixPrefix),A
    LD A,D
    LD (EffectiveIl),A
    LD A,1
    LD (HasSuffix),A
    POP HL
    POP BC
    LD A,C
    LD (WordLen),A
    LD E,C
    LD D,0
    LD HL,WordBuf
    ADD HL,DE
    LD (HL),0
    RET
.eq3:
    PUSH HL
    LD B,3
    JR .eqN
.eq2:
    PUSH HL
    LD B,2
.eqN:
    LD A,(DE)
    CP (HL)
    JR NZ,.eqNo
    INC HL
    INC DE
    DJNZ .eqN
    POP HL
    XOR A
    RET
.eqNo:
    POP HL
    OR 1
    RET
.eqWord:
    LD B,A
    PUSH HL
.eqWL:
    LD A,(DE)
    CP (HL)
    JR NZ,.eqWNo
    INC HL
    INC DE
    DJNZ .eqWL
    POP HL
    XOR A
    RET
.eqWNo:
    POP HL
    OR 1
    RET

SufSis:     DB "SIS"
SufLis:     DB "LIS"
SufSil:     DB "SIL"
SufLil:     DB "LIL"
SufIs:      DB "IS"
SufIl:      DB "IL"
WordCall:   DB "CALL"
WordJp:     DB "JP"
WordRst:    DB "RST"

MsgUnknownIns:  DB "Unknown instruction.",0
MsgInvalidOps:  DB "Invalid operands.",0
MsgRelative:    DB "Relative jump out of range.",0
MsgDisplacement: DB "Indexed displacement outside -128..127.",0

EntryPtr:   DW 0
EntryHead:  DB 0
InsLen:     DB 0
InsBytes:   DS 6,0
HasSuffix:  DB 0
SuffixPrefix: DB 0
EffectiveIl: DB 0
SlotPtr:    DW 0
SlotsLeft:  DB 0
SlotByte:   DB 0
SlotForm:   DB 0
Selector:   DB 0
FindPtr:    DW 0
FindLen:    DB 0
OpdCount:   DB 0
OpdIdx:     DB 0
OpdSize:    DB 0
OpdText:    DW 0
OpdLen:     DS 3,0
OpdFixed:   DS 3,0
OpdFlags:   DS 3,0
OpdEvald:   DS 3,0
OpdValue:   DS 12,0
