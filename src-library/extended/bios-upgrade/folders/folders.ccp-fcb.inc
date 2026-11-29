; ===========================================================================
; cpnet.ccp-fcb.inc -- turn one command-line word into a CP/M FCB
;
; What it is:  CcpParseFcb, the CCP's file-name parser: "d:name.typ" into a
;              36-byte CP/M FCB (byte 0 drive code, 1-8 name, 9-11 type,
;              the rest zero), with the ? and * wildcards and lower case
;              folded; plus CcpUpper and CcpParseDelimiter, which the rest of
;              the CCP uses too.
; Builds:      included by cpnet.ccp.asm (CCP.SPR, built by
;              tools/CpNetSprBuilder).
; Runs on:     extended HC2000 on CP/M 2.2 with CP/NET installed, inside the
;              CCP; an include with no ORG of its own.
; Interface:   CcpParseFcb: HL = text, DE = 36-byte FCB. Out: A = 0 and HL
;              at the delimiter after the word, or A = 0xFF (invalid; the
;              FCB may be partly filled). Test A with OR A: on refusal the
;              flags are not set consistently. Clobbers AF, BC, DE, HL, IX.
;              Delimiters: any character up to ' ' (blank, tab, control, the
;              0 terminator), ',', '=' and ';'. No BDOS calls.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.ccp-fcb.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Parse one command-line token into a CP/M FCB. HL points to the token,
; DE to a writable 36-byte FCB. Return A=0 and HL at the delimiter, or A=FF
; on an invalid name. Lowercase is folded; ? and * form CP/M wildcard fields.
; This routine is private to the CCP and is not reentrant.
CcpParseFcb:
    LD (CcpParseCursor),HL
    LD (CcpParseFcbAddress),DE
; Clear the FCB: 36 zero bytes, then 11 blanks for name and type.
    EX DE,HL
    LD (HL),0
    PUSH HL
    LD D,H
    LD E,L
    INC DE
    LD BC,35
    LDIR
    POP HL
    INC HL
    LD B,11
CcpParseSpaces:
    LD (HL),' '
    INC HL
    DJNZ CcpParseSpaces
; Optional drive prefix: a letter A-P followed by ':' sets FCB byte 0 to
; 1-16; without one it stays 0 (the current drive).
    LD HL,(CcpParseCursor)
    LD A,(HL)
    CALL CcpUpper
    CP 'A'
    JR C,CcpParseName
    CP 'Q'
    JR NC,CcpParseName
    LD B,A
    INC HL
    LD A,(HL)
    CP ':'
    JR NZ,CcpParseNoDrive
    LD A,B
    SUB 'A'-1
    LD DE,(CcpParseFcbAddress)
    LD (DE),A
    INC HL
    JR CcpParseName
CcpParseNoDrive:
    DEC HL
; The name field (8 bytes at FCB+1) needs at least one character. A '.'
; then starts the type field (3 bytes at FCB+9), which may be empty; a
; second '.' is invalid.
CcpParseName:
    LD IX,(CcpParseFcbAddress)
    INC IX
    LD B,8
    CALL CcpParseField
    OR A
    RET NZ
    LD A,C
    OR A
    JR Z,CcpParseInvalid
    LD A,(HL)
    CP '.'
    JR NZ,CcpParseDone
    INC HL
    LD IX,(CcpParseFcbAddress)
    LD DE,9
    ADD IX,DE
    LD B,3
    CALL CcpParseField
    OR A
    RET NZ
    LD A,(HL)
    CP '.'
    JR Z,CcpParseInvalid
; Success: A = 0, HL at the delimiter (not consumed).
CcpParseDone:
    XOR A
    RET

; HL=input, IX=field, B=field width; C counts significant characters.
; Leave a delimiter or period unconsumed.
; Out: A = 0, HL at the delimiter or '.', or A = 0xFF. Invalid: control
; characters, DEL and above, and : < > [ ]; '?' is stored as is; more
; characters than the field holds is invalid.
CcpParseField:
    LD C,0
CcpParseNext:
    LD A,(HL)
    CALL CcpParseDelimiter
    JR Z,CcpParseFieldDone
    CP '.'
    JR Z,CcpParseFieldDone
    CP '*'
    JR Z,CcpParseStar
    CALL CcpUpper
    CP '?'
    JR Z,CcpParseStore
    CP '!'
    JR C,CcpParseInvalid
    CP 0x7F
    JR NC,CcpParseInvalid
    CP ':'
    JR Z,CcpParseInvalid
    CP '<'
    JR Z,CcpParseInvalid
    CP '>'
    JR Z,CcpParseInvalid
    CP '['
    JR Z,CcpParseInvalid
    CP ']'
    JR Z,CcpParseInvalid
CcpParseStore:
    LD D,A
    LD A,B
    OR A
    JR Z,CcpParseInvalid
    LD A,D
    LD (IX+0),A
    INC IX
    DEC B
    INC C
    INC HL
    JR CcpParseNext
; CcpParseStar: '*' fills the rest of the field with '?' and skips whatever
; follows up to the next delimiter or '.'.
CcpParseStar:
    LD A,B
    OR A
    JR Z,CcpParseInvalid
    INC C
CcpParseStarFill:
    LD (IX+0),'?'
    INC IX
    DJNZ CcpParseStarFill
    INC HL
CcpParseStarSkip:
    LD A,(HL)
    CALL CcpParseDelimiter
    JR Z,CcpParseFieldDone
    CP '.'
    JR Z,CcpParseFieldDone
    INC HL
    JR CcpParseStarSkip
CcpParseFieldDone:
    XOR A
    RET
; CcpParseInvalid: A = 0xFF. The flags are those of the test that failed
; (often Z), so callers must test A, not the flags.
CcpParseInvalid:
    LD A,0xFF
    RET
; CcpParseDelimiter: Z for a delimiter: any character up to ' ' (A becomes
; 0), or ',', '=', ';' (A kept). NZ otherwise, A kept.
CcpParseDelimiter:
    CP ' '+1
    JR NC,CcpParsePunctuation
    XOR A
    RET
CcpParsePunctuation:
    CP ','
    RET Z
    CP '='
    RET Z
    CP ';'
    RET
; CcpUpper: fold a-z in A to A-Z; anything else unchanged. Flags change.
CcpUpper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 'a'-'A'
    RET
; Parser state (not reentrant).
CcpParseCursor: DW 0
CcpParseFcbAddress: DW 0
