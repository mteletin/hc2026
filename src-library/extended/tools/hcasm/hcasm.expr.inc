; ===========================================================================
; hcasm.expr.inc -- HCASM's expressions
;
; What it is:  integer expressions with C's operators and precedence, 32
;              bits wide and signed, exactly as the host assembler has them:
;                || 1   && 2   | 3   ^ 4   & 5   == != 6   < <= > >= 7
;                << >> 8   + - 9   * / % 10   and the unary + - ~ !
;              Operands: numbers (decimal, 0x1F, 1FH, $1F, #1F, 0b101,
;              101B, %101), 'c', $ (the address of the line), names,
;              HIGH(x) and LOW(x), and parentheses.
; Interface:   Eval: the zero-terminated expression at HL -> DEHL (DE the
;              high word). Errors end the assembly.
; ===========================================================================

TkEnd       EQU 0
TkNumber    EQU 1
TkName      EQU 2
TkOperator  EQU 3
TkOpen      EQU 4
TkClose     EQU 5
TkDollar    EQU 6
TkTilde     EQU 7
TkBang      EQU 8

OpOrOr      EQU 1
OpAndAnd    EQU 2
OpOr        EQU 3
OpXor       EQU 4
OpAnd       EQU 5
OpEq        EQU 6
OpNe        EQU 7
OpLt        EQU 8
OpLe        EQU 9
OpGt        EQU 10
OpGe        EQU 11
OpShl       EQU 12
OpShr       EQU 13
OpAdd       EQU 14
OpSub       EQU 15
OpMul       EQU 16
OpDiv       EQU 17
OpMod       EQU 18

Eval:
    LD (ExprPtr),HL
    XOR A
    LD (ExprStarted),A
    CALL NextToken
    LD A,1
    CALL Binary
    LD A,(TokKind)
    OR A
    RET Z
    LD HL,MsgUnexpected
    JP Error

; Binary: an expression whose operators all bind at least as tightly as A.
Binary:
    PUSH AF
    CALL Unary
.loop:
    LD A,(TokKind)
    CP TkOperator
    JR NZ,.done
    POP AF
    PUSH AF
    LD C,A
    LD A,(TokPrec)
    CP C
    JR C,.done
    PUSH DE               ; the left side
    PUSH HL
    LD B,A
    LD A,(TokOp)
    LD C,A
    PUSH BC               ; the operator and its precedence
    CALL NextToken
    POP BC
    PUSH BC
    LD A,B
    INC A
    CALL Binary           ; the right side binds tighter
    LD (ExprR),HL
    LD (ExprR+2),DE
    POP BC
    POP HL
    POP DE
    LD (ExprL),HL
    LD (ExprL+2),DE
    LD A,C
    CALL Operate
    JR .loop
.done:
    POP AF
    RET

Unary:
    LD A,(TokKind)
    CP TkOperator
    JR NZ,.notsign
    LD A,(TokOp)
    CP OpAdd
    JR NZ,.notplus
    CALL NextToken
    JP Unary
.notplus:
    CP OpSub
    JP NZ,.expected
    CALL NextToken
    CALL Unary
    JP Negate
.notsign:
    CP TkTilde
    JR NZ,.nottilde
    CALL NextToken
    CALL Unary
    LD A,H
    CPL
    LD H,A
    LD A,L
    CPL
    LD L,A
    LD A,D
    CPL
    LD D,A
    LD A,E
    CPL
    LD E,A
    RET
.nottilde:
    CP TkBang
    JR NZ,.notbang
    CALL NextToken
    CALL Unary
    LD A,H
    OR L
    OR D
    OR E
    LD HL,0
    LD D,H
    LD E,L
    RET NZ
    INC L
    RET
.notbang:
    CP TkOpen
    JR NZ,.notopen
    CALL NextToken
    LD A,1
    CALL Binary
.close:
    LD A,(TokKind)
    CP TkClose
    JR Z,.keep
    LD HL,MsgCloseParen
    JP Error
.notopen:
    CP TkDollar
    JR NZ,.notdollar
    LD HL,(LineLogical)
    LD DE,(LineLogical+2)
    JR .keep
.notdollar:
    CP TkNumber
    JR NZ,.notnumber
    LD HL,(TokVal)
    LD DE,(TokVal+2)
.keep:
    PUSH DE               ; the value stays while the next token is read
    PUSH HL
    CALL NextToken
    POP HL
    POP DE
    RET
.notnumber:
    CP TkName
    JR NZ,.expected
    LD HL,(TokPtr)
    LD (NameAt),HL
    LD A,(TokLen)
    LD (NameSize),A
    CALL NextToken
    LD A,(TokKind)        ; HIGH( and LOW( are functions
    CP TkOpen
    JR NZ,.symbol
    LD A,(NameSize)
    LD HL,(NameAt)
    CP 4
    JR NZ,.maybelow
    LD DE,WordHigh
    CALL WordIs
    JR NZ,.symbol
    LD A,1
    JR .function
.maybelow:
    CP 3
    JR NZ,.symbol
    LD DE,WordLow
    CALL WordIs
    JR NZ,.symbol
    XOR A
.function:
    PUSH AF
    CALL NextToken
    LD A,1
    CALL Binary
    POP AF
    OR A
    JR Z,.low
    LD L,H
.low:
    LD H,0
    LD D,H
    LD E,H
    JR .close
.symbol:
    LD HL,(NameAt)
    LD A,(NameSize)
    LD B,A
    JP Lookup
.expected:
    LD HL,MsgExpected
    JP Error

; NextToken: the next token of the expression at ExprPtr.
NextToken:
    LD HL,(ExprPtr)
    CALL SkipSpace
    LD A,(HL)
    OR A
    JR NZ,.some
    LD (TokKind),A
    LD (ExprPtr),HL
    RET
.some:
    CP 0x27
    JR NZ,.notchar
    INC HL                ; 'c'
    LD A,(HL)
    OR A
    JP Z,.badchar
    LD C,A
    INC HL
    LD A,(HL)
    CP 0x27
    JP NZ,.badchar
    INC HL
    LD (ExprPtr),HL
    LD L,C
    LD H,0
    LD (TokVal),HL
    LD L,H
    LD (TokVal+2),HL
    LD A,TkNumber
    JP .value
.notchar:
    CP '$'                ; $1F is a number, $ alone the address
    JR NZ,.notdollar
    INC HL
    LD A,(HL)
    DEC HL
    CALL IsHexDigit
    JR NC,.word
    INC HL
    LD (ExprPtr),HL
    LD A,TkDollar
    JP .value
.notdollar:
    CP '%'                ; %101 where an operand is expected, modulo otherwise
    JR NZ,.notpercent
    LD A,(ExprStarted)
    OR A
    JR NZ,.operator
    INC HL
    LD A,(HL)
    DEC HL
    CP '0'
    JR Z,.word
    CP '1'
    JR Z,.word
    JR .operator
.notpercent:
    CP '#'
    JR Z,.word
    CALL IsIdChar
    JR C,.operator
.word:
    LD (TokPtr),HL        ; a number or a name: letters, digits, _ and .
    LD B,1
    INC HL
.wordmore:
    LD A,(HL)
    CALL IsIdChar
    JR C,.wordend
    INC HL
    INC B
    JR .wordmore
.wordend:
    LD (ExprPtr),HL
    LD A,B
    LD (TokLen),A
    LD HL,(TokPtr)
    LD A,(HL)
    CALL IsDigit
    JR NC,.number
    CP '$'
    JR Z,.number
    CP '#'
    JR Z,.number
    CP '%'
    JR Z,.number
    LD A,TkName
    JR .value
.number:
    CALL ParseNumber
    LD A,TkNumber
.value:
    LD (TokKind),A
    LD A,1
    LD (ExprStarted),A
    RET
.badchar:
    LD HL,MsgCharConst
    JP Error
.operator:
    LD A,(HL)
    LD C,A
    INC HL
    LD B,(HL)             ; the character after it, for the two-character operators
    LD DE,OperatorTable
.find:
    LD A,(DE)
    OR A
    JR Z,.single
    CP C
    JR NZ,.skip
    INC DE
    LD A,(DE)
    DEC DE
    CP B
    JR NZ,.skip
    INC HL
    JR .found
.skip:
    INC DE
    INC DE
    INC DE
    INC DE
    JR .find
.single:
    LD DE,SingleTable
.find1:
    LD A,(DE)
    OR A
    JR Z,.bad
    CP C
    JR Z,.found1
    INC DE
    INC DE
    INC DE
    JR .find1
.found:
    INC DE
.found1:
    INC DE
    LD (ExprPtr),HL
    LD A,(DE)
    LD (TokOp),A
    INC DE
    LD A,(DE)
    LD (TokPrec),A
    OR A                  ; precedence 0: not a binary operator, the kind is in TokOp
    JR NZ,.binary
    LD A,(TokOp)
    LD (TokKind),A
    CP TkClose            ; after ) an operator follows; after ( ~ ! an operand
    LD A,0
    JR NZ,.started
    INC A
.started:
    LD (ExprStarted),A
    RET
.binary:
    LD A,TkOperator
    LD (TokKind),A
    XOR A
    LD (ExprStarted),A
    RET
.bad:
    LD HL,MsgUnexpected
    JP Error

; IsHexDigit: carry when A is not 0-9, A-F or a-f.
IsHexDigit:
    CALL IsDigit
    RET NC
    CALL Upper
    CP 'A'
    RET C
    CP 'F'+1
    CCF
    RET

; ParseNumber: the number at TokPtr/TokLen into TokVal.
ParseNumber:
    LD HL,(TokPtr)
    LD A,(TokLen)
    LD B,A
    LD C,10               ; the radix
    CP 2                  ; a digit and B or F is a temporary label
    JR NZ,.notlabel
    INC HL
    LD A,(HL)
    DEC HL
    CALL Upper
    CP 'B'
    JR Z,.label
    CP 'F'
    JR NZ,.notlabel
.label:
    LD A,(HL)
    CALL IsDigit
    JR C,.notlabel
    LD HL,MsgNoTemp
    JP Error
.notlabel:
    LD A,(HL)
    CP '$'
    JR Z,.hexprefix
    CP '#'
    JR Z,.hexprefix
    CP '%'
    JR Z,.binprefix
    CP '0'
    JR NZ,.suffix
    LD A,B
    CP 3
    JR C,.suffix
    INC HL
    LD A,(HL)
    DEC HL
    CALL Upper
    CP 'X'
    JR Z,.hex2
    CP 'B'
    JR NZ,.suffix
    LD C,2                ; 0b101
    JR .skip2
.hex2:
    LD C,16               ; 0x1F
.skip2:
    INC HL
    INC HL
    DEC B
    DEC B
    JR .digits
.hexprefix:
    LD C,16
    JR .skip1
.binprefix:
    LD C,2
.skip1:
    INC HL
    DEC B
    JR .digits
.suffix:
    PUSH HL               ; 1FH and 101B
    LD E,B
    LD D,0
    ADD HL,DE
    DEC HL
    LD A,(HL)
    POP HL
    CALL Upper
    CP 'H'
    JR NZ,.notH
    LD C,16
    DEC B
    JR .digits
.notH:
    CP 'B'
    JR NZ,.digits
    LD C,2
    DEC B
.digits:
    LD A,B
    OR A
    JR Z,.bad
    XOR A
    LD (TokVal),A
    LD (TokVal+1),A
    LD (TokVal+2),A
    LD (TokVal+3),A
.digit:
    LD A,(HL)
    CALL Upper
    SUB '0'
    JR C,.bad
    CP 10
    JR C,.have
    SUB 7
    CP 10
    JR C,.bad
.have:
    CP C
    JR NC,.bad
    PUSH HL
    PUSH BC
    LD E,A                ; the value so far times the radix, plus the digit
    PUSH DE
    LD HL,(TokVal)
    LD DE,(TokVal+2)
    LD (ExprL),HL
    LD (ExprL+2),DE
    LD L,C
    LD H,0
    LD (ExprR),HL
    LD L,H
    LD (ExprR+2),HL
    CALL Multiply
    POP BC
    LD B,0
    ADD HL,BC
    JR NC,.nocarry
    INC DE
.nocarry:
    LD (TokVal),HL
    LD (TokVal+2),DE
    POP BC
    POP HL
    INC HL
    DJNZ .digit
    RET
.bad:
    LD HL,MsgNumber
    JP Error

; Negate: DEHL = -DEHL.
Negate:
    LD A,L
    CPL
    LD L,A
    LD A,H
    CPL
    LD H,A
    LD A,E
    CPL
    LD E,A
    LD A,D
    CPL
    LD D,A
    INC L
    RET NZ
    INC H
    RET NZ
    INC E
    RET NZ
    INC D
    RET

; Operate: DEHL = ExprL (operator A) ExprR.
Operate:
    LD E,A
    LD D,0
    LD HL,OperateTable-2
    ADD HL,DE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    JP (HL)

OperateTable:
    DW DoOrOr, DoAndAnd, DoOr, DoXor, DoAnd, DoEq, DoNe, DoLt, DoLe, DoGt, DoGe
    DW DoShl, DoShr, DoAdd, DoSub, Multiply, DoDiv, DoMod

LoadL:
    LD HL,(ExprL)
    LD DE,(ExprL+2)
    RET
; IsZeroL / IsZeroR: Z when the operand is zero.
IsZeroL:
    LD HL,(ExprL)
    LD A,H
    OR L
    LD HL,(ExprL+2)
    OR H
    OR L
    RET
IsZeroR:
    LD HL,(ExprR)
    LD A,H
    OR L
    LD HL,(ExprR+2)
    OR H
    OR L
    RET
True:
    LD HL,1
    LD DE,0
    RET
False:
    LD HL,0
    LD D,H
    LD E,L
    RET

DoOrOr:
    CALL IsZeroL
    JR NZ,True
    CALL IsZeroR
    JR NZ,True
    JR False
DoAndAnd:
    CALL IsZeroL
    JR Z,False
    CALL IsZeroR
    JR Z,False
    JR True

; The bitwise operators, a byte at a time.
DoOr:
    LD C,0
    JR Bitwise
DoXor:
    LD C,1
    JR Bitwise
DoAnd:
    LD C,2
Bitwise:
    LD HL,ExprL
    LD DE,ExprR
    LD B,4
.byte:
    LD A,(DE)
    INC C
    DEC C
    JR NZ,.notor
    OR (HL)
    JR .store
.notor:
    DEC C
    JR NZ,.and
    INC C
    XOR (HL)
    JR .store
.and:
    INC C
    AND (HL)
.store:
    LD (HL),A
    INC HL
    INC DE
    DJNZ .byte
    JP LoadL

; Compare: signed ExprL against ExprR. Z when equal, carry when L < R.
Compare:
    LD HL,ExprL+3
    LD DE,ExprR+3
    LD A,(HL)
    XOR 0x80              ; the sign bit flipped makes it an unsigned comparison
    LD B,A
    LD A,(DE)
    XOR 0x80
    LD C,A
    LD A,B
    CP C
    RET NZ
    LD B,3
.byte:
    DEC HL
    DEC DE
    LD A,(DE)
    LD C,A
    LD A,(HL)
    CP C
    RET NZ
    DJNZ .byte
    RET
DoEq:
    CALL Compare
    JR Z,True
    JR False
DoNe:
    CALL Compare
    JR NZ,True
    JR False
DoLt:
    CALL Compare
    JR C,True
    JR False
DoGe:
    CALL Compare
    JP NC,True
    JP False
DoGt:
    CALL Compare
    JP Z,False
    JP NC,True
    JP False
DoLe:
    CALL Compare
    JP Z,True
    JP C,True
    JP False

DoAdd:
    LD HL,(ExprL)
    LD BC,(ExprR)
    ADD HL,BC
    PUSH HL
    LD HL,(ExprL+2)
    LD BC,(ExprR+2)
    ADC HL,BC
    EX DE,HL
    POP HL
    RET
DoSub:
    LD HL,(ExprL)
    LD BC,(ExprR)
    OR A
    SBC HL,BC
    PUSH HL
    LD HL,(ExprL+2)
    LD BC,(ExprR+2)
    SBC HL,BC
    EX DE,HL
    POP HL
    RET

; The shifts: by the low five bits of the right side; >> keeps the sign.
DoShl:
    LD A,(ExprR)
    AND 31
    JP Z,LoadL
    LD B,A
.bit:
    LD HL,ExprL
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    DJNZ .bit
    JP LoadL
DoShr:
    LD A,(ExprR)
    AND 31
    JP Z,LoadL
    LD B,A
.bit:
    LD HL,ExprL+3
    SRA (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    DJNZ .bit
    JP LoadL

; Multiply: DEHL = the low 32 bits of ExprL * ExprR. Both are used up.
Multiply:
    XOR A
    LD (ExprP),A
    LD (ExprP+1),A
    LD (ExprP+2),A
    LD (ExprP+3),A
    LD B,32
.bit:
    LD HL,ExprR+3         ; the next bit of the right side, lowest first
    SRL (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    JR NC,.skip
    PUSH BC
    LD HL,(ExprP)
    LD BC,(ExprL)
    ADD HL,BC
    LD (ExprP),HL
    LD HL,(ExprP+2)
    LD BC,(ExprL+2)
    ADC HL,BC
    LD (ExprP+2),HL
    POP BC
.skip:
    LD HL,ExprL
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    DJNZ .bit
    LD HL,(ExprP)
    LD DE,(ExprP+2)
    RET

; Division, as C has it: the quotient rounds towards zero and the remainder
; has the dividend's sign.
DoDiv:
    CALL Divide
    LD HL,(ExprL)
    LD DE,(ExprL+2)
    LD A,(DivSign)
    AND 1
    RET Z
    JP Negate
DoMod:
    CALL Divide
    LD HL,(ExprP)
    LD DE,(ExprP+2)
    LD A,(DivSign)
    AND 2
    RET Z
    JP Negate
; Divide: |ExprL| / |ExprR| -> quotient in ExprL, remainder in ExprP.
; DivSign bit 0: the quotient is negative; bit 1: the dividend was.
Divide:
    CALL IsZeroR
    JR NZ,.nonzero
    LD HL,MsgDivZero
    JP Error
.nonzero:
    XOR A
    LD (DivSign),A
    LD A,(ExprL+3)
    RLA
    JR NC,.leftpositive
    CALL LoadL
    CALL Negate
    LD (ExprL),HL
    LD (ExprL+2),DE
    LD A,3
    LD (DivSign),A
.leftpositive:
    LD A,(ExprR+3)
    RLA
    JR NC,.rightpositive
    LD HL,(ExprR)
    LD DE,(ExprR+2)
    CALL Negate
    LD (ExprR),HL
    LD (ExprR+2),DE
    LD A,(DivSign)
    XOR 1
    LD (DivSign),A
.rightpositive:
    XOR A
    LD (ExprP),A
    LD (ExprP+1),A
    LD (ExprP+2),A
    LD (ExprP+3),A
    LD B,32
.bit:
    LD HL,ExprL           ; the dividend's top bit into the remainder
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    LD HL,ExprP
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    PUSH BC
    LD HL,(ExprP)         ; the remainder less the divisor, if it fits
    LD BC,(ExprR)
    OR A
    SBC HL,BC
    PUSH HL
    LD HL,(ExprP+2)
    LD BC,(ExprR+2)
    SBC HL,BC
    POP DE
    JR C,.less
    LD (ExprP),DE
    LD (ExprP+2),HL
    LD HL,ExprL
    INC (HL)
.less:
    POP BC
    DJNZ .bit
    RET

; The two-character operators: both characters, the operator, its
; precedence. Then the single characters: the character, the operator (or,
; with precedence 0, the token kind), the precedence.
OperatorTable:
    DB "||",OpOrOr,1
    DB "&&",OpAndAnd,2
    DB "==",OpEq,6
    DB "!=",OpNe,6
    DB "<=",OpLe,7
    DB ">=",OpGe,7
    DB "<<",OpShl,8
    DB ">>",OpShr,8
    DB 0
SingleTable:
    DB "|",OpOr,3
    DB "^",OpXor,4
    DB "&",OpAnd,5
    DB "<",OpLt,7
    DB ">",OpGt,7
    DB "+",OpAdd,9
    DB "-",OpSub,9
    DB "*",OpMul,10
    DB "/",OpDiv,10
    DB "%",OpMod,10
    DB "(",TkOpen,0
    DB ")",TkClose,0
    DB "~",TkTilde,0
    DB "!",TkBang,0
    DB 0

WordHigh:   DB 4,"HIGH"
WordLow:    DB 3,"LOW"

MsgUnexpected:  DB "Unexpected text in the expression.",0
MsgCloseParen:  DB "Expected ')'.",0
MsgExpected:    DB "Expected an expression.",0
MsgCharConst:   DB "Expected a single quoted character.",0
MsgNumber:      DB "Invalid number.",0
MsgDivZero:     DB "Division by zero.",0

ExprPtr:    DW 0
ExprStarted: DB 0
TokKind:    DB 0
TokOp:      DB 0
TokPrec:    DB 0
TokPtr:     DW 0
TokLen:     DB 0
TokVal:     DS 4,0
NameAt:     DW 0
NameSize:   DB 0
ExprL:      DS 4,0
ExprR:      DS 4,0
ExprP:      DS 4,0
DivSign:    DB 0
