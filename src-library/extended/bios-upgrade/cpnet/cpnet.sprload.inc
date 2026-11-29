; ===========================================================================
; cpnet.sprload.inc -- check an SPR file in RAM and relocate it to a page
;
; What it is:  the guest side of the SPR (page-relocatable) format that
;              tools/CpNetSprBuilder writes: a 256-byte header (bytes 1-2 =
;              image length L), the image assembled at origin 0, then a
;              bitmap of ceil(L/8) bytes, one bit per image byte, MSB first.
;              A set bit marks the high byte of an absolute address; adding
;              the destination page to it relocates the image to that page.
;              SprValidate checks a file, SprCopy relocates it, SprRelocate
;              does both, SprRangesDisjoint is the shared overlap test.
; Builds:      included by cpnet.install.asm (NETINST.COM) and by
;              cpnet.requester.asm (NDOS.SPR, which relocates CCP.SPR at every
;              warm boot); both built by tools/CpNetSprBuilder.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk; an include
;              with no ORG of its own.
; Interface:   SprRelocate / SprValidate: HL = SPR file in RAM, BC = bytes of
;              it available, DE = destination (low byte must be 0).
;              Out: A = 0 accepted (relocated), A = 0xFF refused with the
;              destination untouched. Clobbers AF, BC, DE, HL, IX.
;              SprRangesDisjoint: see its own comment. No BDOS or port use.
;              Owns SprSource .. SprRangeSecond (15 bytes of state).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.sprload.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground-only SPR relocation primitive, not a CP/NET installer.
; HL=file in RAM, BC=available file bytes, DE=page-aligned destination.
; Caller reserves writable, disjoint RAM for this routine, its stack, the file
; and destination. A=0 succeeds, A=FF rejects without touching destination.
; SprValidate accepts the same arguments without modifying the destination.
; Supports D=0, 1..3000H image bytes and standard MSB-first bitmap.
; SprRelocate: validate, then copy. Nothing is written unless every check in
; SprValidate passed.
SprRelocate:
    CALL SprValidate
    OR A
    RET NZ
    JP SprCopy
; SprValidate: all checks, no writes outside this file's own state. On
; success A = 0 and SprSource, SprFileLength, SprDestination and SprLength
; (= image length L) are set for SprCopy and for callers that read them.
SprValidate:
    LD (SprSource),HL
    LD (SprFileLength),BC
    LD (SprDestination),DE
; The destination must start on a page boundary: relocation only adds a
; page number to high bytes, so the low byte of every address must stay.
    LD A,E
    OR A
    JP NZ,SprInvalid
; The file must hold at least its 256-byte header, and file start + file
; length must not wrap past 0xFFFF.
    LD HL,0x0100
    OR A
    SBC HL,BC
    JP C,SprLengthReady
    JP NZ,SprInvalid
SprLengthReady:
    LD HL,(SprSource)
    ADD HL,BC
    JP C,SprInvalid
; Header bytes 1-2: the image length L, accepted from 1 to 0x3000.
    LD HL,(SprSource)
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,D
    OR E
    JP Z,SprInvalid
    LD (SprLength),DE
    LD HL,0x3000
    OR A
    SBC HL,DE
    JP C,SprInvalid
; Header bytes 4-5 (the extra data allocation of the header) must be zero:
; this loader allocates exactly the image, nothing more ("D=0" above).
    LD HL,(SprSource)
    LD BC,4
    ADD HL,BC
    LD A,(HL)
    INC HL
    OR (HL)
    JP NZ,SprInvalid
; The file and the destination range [DE, DE+L) must not overlap, so the
; copy can never overwrite bytes it has yet to read.
    LD HL,(SprSource)
    LD BC,(SprFileLength)
    LD DE,(SprDestination)
    LD IX,(SprLength)
    CALL SprRangesDisjoint
    OR A
    JP NZ,SprInvalid
; The file must be long enough for header + image + bitmap:
; 256 + L + (L+7)/8 <= available bytes.
    LD HL,(SprLength)
    LD DE,7
    ADD HL,DE
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD DE,(SprLength)
    ADD HL,DE
    LD DE,0x0100
    ADD HL,DE
    LD DE,(SprFileLength)
    OR A
    SBC HL,DE
    JP C,SprExtentReady
    JP NZ,SprInvalid
SprExtentReady:
    XOR A
    RET
; SprCopy (only after SprValidate): HL walks the image at file+256, DE the
; bitmap right after it, IX the destination. SprPage = destination page.
; SprLength is used as the down counter, so it is 0 afterwards.
SprCopy:
    LD HL,(SprSource)
    LD DE,0x0100
    ADD HL,DE
    PUSH HL
    LD DE,(SprLength)
    ADD HL,DE
    EX DE,HL
    POP HL
    LD IX,(SprDestination)
    LD A,(SprDestination+1)
    LD (SprPage),A
; B is the bitmap mask for the current byte, MSB first (bit 7 = first byte).
    LD B,0x80
; For each image byte: copy it, adding the destination page when its bitmap
; bit is set; after eight bytes move on to the next bitmap byte.
SprNextByte:
    LD A,(DE)
    AND B
    JR Z,SprFixedByte
    LD A,(HL)
    LD C,A
    LD A,(SprPage)
    ADD A,C
    JR SprWriteByte
SprFixedByte:
    LD A,(HL)
SprWriteByte:
    LD (IX+0),A
    INC IX
    INC HL
    SRL B
    JR NZ,SprMaskReady
    LD B,0x80
    INC DE
SprMaskReady:
    PUSH HL
    LD HL,(SprLength)
    DEC HL
    LD (SprLength),HL
    LD A,H
    OR L
    POP HL
    JR NZ,SprNextByte
    XOR A
    RET
; SprInvalid: the common refusal, A = 0xFF. Callers test the result with
; OR A, not the flags left here.
SprInvalid:
    LD A,0xFF
    RET
; HL/BC and DE/IX describe two nonempty half-open ranges. A=0 only when
; neither range wraps and they do not overlap; touching endpoints are valid.
; In:  HL = first start, BC = first length, DE = second start, IX = second
;      length. Out: A = 0 or A = 0xFF. Both lengths must be nonzero and an
;      end that would pass 0xFFFF is refused. Clobbers AF, BC, DE, HL (IX
;      is kept); leaves the starts and the first end in SprRange* below.
SprRangesDisjoint:
    LD (SprRangeFirst),HL
    LD (SprRangeSecond),DE
    LD A,B
    OR C
    JP Z,SprInvalid
    ADD HL,BC
    JP C,SprInvalid
    LD (SprRangeFirstEnd),HL
    EX DE,HL
    PUSH IX
    POP BC
    LD A,B
    OR C
    JP Z,SprInvalid
    ADD HL,BC
    JP C,SprInvalid
; Disjoint when second end <= first start, or else first end <= second start.
    LD DE,(SprRangeFirst)
    OR A
    SBC HL,DE
    JR C,SprRangesClear
    JR Z,SprRangesClear
    LD HL,(SprRangeFirstEnd)
    LD DE,(SprRangeSecond)
    OR A
    SBC HL,DE
    JR C,SprRangesClear
    JR Z,SprRangesClear
    JP SprInvalid
SprRangesClear:
    XOR A
    RET
; Private state (the routines are not reentrant).
SprSource:          DW 0
SprFileLength:      DW 0
SprDestination:     DW 0
SprLength:          DW 0
SprPage:            DB 0
SprRangeFirst:      DW 0
SprRangeFirstEnd:   DW 0
SprRangeSecond:     DW 0
