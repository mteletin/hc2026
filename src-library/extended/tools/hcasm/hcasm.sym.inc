; ===========================================================================
; hcasm.sym.inc -- HCASM's symbol table
;
; What it is:  names and their values. A name is kept in upper case (names
;              are the same whatever their case, as on the host). A name
;              that begins with a dot is local: it belongs to the last name
;              defined without one, and is kept as that name followed by it.
;              Values are 32 bits wide, as the host's are.
; Layout:      a hash table of 128 chains; the entries grow up from the end
;              of the program. An entry: the next entry (2), the value (4),
;              the pass that defined it last, plus one (1), the name's
;              length (1), the name.
; Interface:   SymInit; Define (the label of the line gets DEHL; A = 1 when
;              the name may be given a new value, as with =); Lookup (the
;              name at HL of length B -> DEHL).
; ===========================================================================

SymBuckets  EQU 128
SymNameMax  EQU 80

SymInit:
    LD HL,SymHash
    LD BC,SymBuckets*2
.clear:
    LD (HL),0
    INC HL
    DEC BC
    LD A,B
    OR C
    JR NZ,.clear
    LD A,(IsSideUnit)
    OR A
    JR NZ,.sideHeap
    LD HL,HeapStart
    LD A,(MapCached)
    OR A
    JR Z,.haveHeap
    LD A,(MapPaged)       ; a map kept in the store takes nothing of the heap
    OR A
    JR NZ,.haveHeap
    LD DE,(MapCacheLen)
    ADD HL,DE
    JR .haveHeap
.sideHeap:
    LD HL,0xC000
.haveHeap:
    LD (HeapPtr),HL
    LD HL,2
    LD (PagedHeapPtr),HL
    LD HL,0
    LD (MacroList),HL
    CALL CheckPagedRam
    RET

; SymCanon: the name at HL of length B, as it is kept, in SymName/SymLen.
SymCanon:
    LD DE,SymName
    LD C,0
    LD A,(HL)
    CP '.'
    JR NZ,.copy
    LD A,(ScopeLen)       ; a local name: the scope first
    OR A
    JR NZ,.scoped
    LD HL,MsgNoScope
    JP Error
.scoped:
    PUSH HL
    PUSH BC
    LD C,A
    LD B,0
    LD HL,ScopeBuf
    LDIR
    POP BC
    POP HL
    LD A,(ScopeLen)
    LD C,A
.copy:
    LD A,C
    CP SymNameMax
    JR NC,.long
    LD A,(HL)
    CALL Upper
    LD (DE),A
    INC HL
    INC DE
    INC C
    DJNZ .copy
    LD A,C
    LD (SymLen),A
    RET
.long:
    LD HL,MsgNameLong
    JP Error

; SymFind: the entry of SymName/SymLen in HL, or carry. BucketPtr is left at
; the name's chain head either way.
SymFind:
    LD A,(HasPagedRam)
    OR A
    JP NZ,PagedSymFind
    LD HL,SymName
    LD A,(SymLen)
    LD B,A
    XOR A
.hash:
    RLCA
    XOR (HL)
    INC HL
    DJNZ .hash
    AND SymBuckets-1
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,SymHash
    ADD HL,DE
    LD (BucketPtr),HL
    LD E,(HL)
    INC HL
    LD D,(HL)
.chain:
    LD A,D
    OR E
    JR NZ,.entry
    SCF
    RET
.entry:
    PUSH DE               ; the entry
    LD HL,7
    ADD HL,DE
    LD A,(SymLen)
    CP (HL)
    JR NZ,.next
    LD B,A
    INC HL
    LD DE,SymName
.cmp:
    LD A,(DE)
    CP (HL)
    JR NZ,.next
    INC HL
    INC DE
    DJNZ .cmp
    POP HL                ; found
    OR A
    RET
.next:
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    JR .chain

; Define: the line's label (LabelPtr/LabelLen) gets the value DEHL. A = 1
; when a second value in the same pass is allowed (NAME = value).
Define:
    LD (DefFlag),A
    LD (DefValue),HL
    LD (DefValue+2),DE
    LD HL,(LabelPtr)
    LD A,(LabelLen)
    LD B,A
    PUSH HL
    CALL SymCanon
    POP HL
    LD A,(HL)             ; a name without a dot is the scope of the locals after it
    CP '.'
    JR Z,.scopekept
    LD HL,SymName
    LD DE,ScopeBuf
    LD A,(SymLen)
    LD (ScopeLen),A
    LD C,A
    LD B,0
    LDIR
.scopekept:
    LD A,(HasPagedRam)
    OR A
    JP NZ,PagedDefine
    CALL SymFind
    JR C,.new
    PUSH HL               ; the name is known: twice in one pass is an error
    LD DE,6
    ADD HL,DE
    LD A,(Pass)
    INC A
    CP (HL)
    JR NZ,.set
    LD A,(DefFlag)
    OR A
    JR NZ,.set
    LD HL,MsgDuplicate
    JP Error
.set:
    LD (HL),A
    LD A,(Pass)
    INC A
    LD (HL),A
    POP HL
    JP .value
.new:
    LD HL,(HeapPtr)       ; a new entry at the head of its chain
    LD A,(SymLen)
    ADD A,9
    LD E,A
    LD D,0
    ADD HL,DE
    JP C,.full
    LD DE,(MemTop)
    OR A
    SBC HL,DE
    JP NC,.full
    LD HL,(BucketPtr)
    LD E,(HL)
    INC HL
    LD D,(HL)             ; the chain so far
    LD BC,(HeapPtr)
    LD (HL),B
    DEC HL
    LD (HL),C
    LD H,B
    LD L,C
    PUSH HL
    LD (HL),E
    INC HL
    LD (HL),D
    LD DE,5
    ADD HL,DE             ; +6: the pass
    LD A,(Pass)
    INC A
    LD (HL),A
    INC HL
    LD A,(SymLen)
    LD (HL),A
    INC HL
    EX DE,HL
    LD HL,SymName
    LD C,A
    LD B,0
    LDIR
    LD (HeapPtr),DE
    POP HL
.value:
    INC HL
    INC HL
    LD DE,(DefValue)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(DefValue+2)
    LD (HL),E
    INC HL
    LD (HL),D
    RET
.full:
    LD HL,MsgSymFull
    JP Error

; Lookup: the value of the name at HL, length B, in DEHL. A name not known
; yet is 0 in the first pass (it may be defined further down) and an error
; in the second.
Lookup:
    LD A,(HasPagedRam)
    OR A
    JP NZ,PagedLookup
    CALL SymCanon
    CALL SymFind
    JR C,.unknown
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    RET
.unknown:
    LD A,(Pass)
    OR A
    JR NZ,.error
    LD HL,0
    LD D,H
    LD E,L
    RET
.error:
    LD HL,MsgUndefined
    JP Error

; Paged symbol table implementation
MapSymEntry:
    PUSH BC
    PUSH AF
    CALL PageEnter
    LD A,D
    RLCA
    RLCA
    AND 3
    ADD A,HcasmSymPage&0xFF
    LD BC,0x7EFD
    OUT (C),A
    LD B,0x7D
    LD A,HcasmSymPage/256
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A
    LD A,D
    AND 0x3F
    OR 0x80
    LD H,A
    LD L,E
    POP AF
    POP BC
    RET

UnmapSymEntry:
    PUSH BC
    PUSH AF
    CALL PageLeave
    POP AF
    POP BC
    RET

; PageEnter, PageLeave: around every use of the paged window. The machine's
; own system lives in paged RAM too (on the full workstation the BDOS is
; there), and it expects the page latch as it left it. So the latch is kept
; before a page of ours is mapped and put back when the window is closed,
; and no interrupt runs in between. Clobber A and BC.
PageEnter:
    LD A,(PageIn)                 ; a second page mapped while the window is open: the latch is already kept
    OR A
    RET NZ
    INC A
    LD (PageIn),A
    LD A,I                        ; P/V = interrupts were on
    JP PE,PageEnterIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
PageEnterIff:
    DI
    PUSH AF
    POP BC
    LD A,C
    LD (PageFlags),A
    LD BC,0x7EFD
    IN A,(C)
    LD (PageLatch),A
    LD B,0x7D
    IN A,(C)
    LD (PageLatch+1),A
    RET
PageLeave:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    LD A,(PageIn)                 ; nothing was mapped (a name looked for in an empty chain): nothing to put back
    OR A
    RET Z
    XOR A
    LD (PageIn),A
    LD A,(PageLatch)
    LD BC,0x7EFD
    OUT (C),A
    LD A,(PageLatch+1)
    LD B,0x7D
    OUT (C),A
    LD A,(PageFlags)
    AND 4
    RET Z
    EI
    RET
PageIn:     DB 0
PageFlags:  DB 0
PageLatch:  DW 0

PagedSymFind:
    LD HL,SymName
    LD A,(SymLen)
    LD B,A
    XOR A
.hash:
    RLCA
    XOR (HL)
    INC HL
    DJNZ .hash
    AND SymBuckets-1
    LD L,A
    LD H,0
    ADD HL,HL
    LD DE,SymHash
    ADD HL,DE
    LD (BucketPtr),HL
    LD E,(HL)
    INC HL
    LD D,(HL)
.chain:
    LD A,D
    OR E
    JR NZ,.entry
    CALL UnmapSymEntry
    SCF
    RET
.entry:
    CALL MapSymEntry
    PUSH DE
    LD DE,7
    ADD HL,DE
    LD A,(SymLen)
    CP (HL)
    JR NZ,.next
    LD B,A
    INC HL
    LD DE,SymName
.cmp:
    LD A,(DE)
    CP (HL)
    JR NZ,.next
    INC HL
    INC DE
    DJNZ .cmp
    POP DE
    CALL MapSymEntry
    OR A
    RET
.next:
    POP DE
    CALL MapSymEntry
    LD E,(HL)
    INC HL
    LD D,(HL)
    JR .chain

PagedDefine:
    CALL PagedSymFind
    JR C,.new
    PUSH HL
    LD DE,6
    ADD HL,DE
    LD A,(Pass)
    INC A
    CP (HL)
    JR NZ,.set
    LD A,(DefFlag)
    OR A
    JR NZ,.set
    CALL UnmapSymEntry
    LD HL,MsgDuplicate
    JP Error
.set:
    LD (HL),A
    POP HL
    JP .value
.new:
    LD HL,(PagedHeapPtr)
    LD A,(SymLen)
    ADD A,8
    LD E,A
    LD D,0
    LD A,H
    AND 0x3F
    LD B,A
    LD C,L
    LD H,D
    LD L,E
    ADD HL,BC
    LD A,H
    CP 0x40
    JR C,.noPageBump
    LD HL,(PagedHeapPtr)
    LD BC,0x3FFF
    ADD HL,BC
    LD A,H
    AND 0xC0
    LD H,A
    LD L,0
    LD (PagedHeapPtr),HL
.noPageBump:
    LD HL,(PagedHeapPtr)
    LD A,(SymLen)
    ADD A,8
    LD E,A
    LD D,0
    ADD HL,DE
    JP C,.full
    LD A,H
    CP 0xFF
    JP NC,.full
    LD DE,(PagedHeapPtr)
    LD (PagedHeapPtr),HL
    LD HL,(BucketPtr)
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD (HL),D
    DEC HL
    LD (HL),E
    PUSH DE                       ; the entry's place in the store, for after its name is copied
    CALL MapSymEntry
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    INC HL
    INC HL
    INC HL
    INC HL
    LD A,(Pass)
    INC A
    LD (HL),A
    INC HL
    LD A,(SymLen)
    LD (HL),A
    INC HL
    EX DE,HL
    LD HL,SymName
    LD C,A
    LD B,0
    LDIR
    POP DE                        ; the entry again (DE had moved on with the name): its value follows
    CALL MapSymEntry
.value:
    INC HL
    INC HL
    LD DE,(DefValue)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD DE,(DefValue+2)
    LD (HL),E
    INC HL
    LD (HL),D
    CALL UnmapSymEntry
    RET
.full:
    CALL UnmapSymEntry
    LD HL,MsgSymFull
    JP Error

PagedLookup:
    CALL SymCanon
    CALL PagedSymFind
    JR C,.unknown
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    POP HL
    CALL UnmapSymEntry
    RET
.unknown:
    CALL UnmapSymEntry
    LD A,(Pass)
    OR A
    JR NZ,.error
    LD HL,0
    LD D,H
    LD E,L
    RET
.error:
    LD HL,MsgUndefined
    JP Error

CheckPagedRam:
    LD HL,IdBuf
    LD BC,0x609D
    LD D,16
.read:
    IN A,(C)
    LD (HL),A
    INC HL
    INC B
    DEC D
    JR NZ,.read
    LD HL,IdBuf
    LD A,(HL)
    CP 'H'
    JR NZ,.nopaged
    INC HL
    LD A,(HL)
    CP 'C'
    JR NZ,.nopaged
    INC HL
    LD A,(HL)
    CP '2'
    JR NZ,.nopaged
    INC HL
    LD A,(HL)
    CP 'K'
    JR NZ,.nopaged
    LD HL,IdBuf
    LD B,15
    XOR A
.sum:
    ADD A,(HL)
    INC HL
    DJNZ .sum
    CP (HL)
    JR NZ,.nopaged
    LD A,(IdBuf+7)
    AND 2
    JR Z,.nopaged
    LD BC,0x7CFD
    IN A,(C)
    CP 0x40
    JR NZ,.nopaged
    LD A,1
    LD (HasPagedRam),A
    RET
.nopaged:
    XOR A
    LD (HasPagedRam),A
    RET

MsgNoScope:     DB "Local label requires a preceding global label.",0
MsgNameLong:    DB "The name is too long.",0
MsgDuplicate:   DB "Duplicate label.",0
MsgSymFull:     DB "Out of symbol space.",0
MsgUndefined:   DB "Undefined label.",0

HeapPtr:       DW 0
HasPagedRam:   DB 0
PagedHeapPtr:  DW 2
IdBuf:         DS 16,0
BucketPtr:  DW 0
DefFlag:    DB 0
DefValue:   DS 4,0
ScopeLen:   DB 0
ScopeBuf:   DS SymNameMax,0
SymLen:     DB 0
SymName:    DS SymNameMax+1,0
SymHash:    DS SymBuckets*2,0
