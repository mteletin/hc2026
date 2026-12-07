; ===========================================================================
; folders.bdos.inc -- the folder filter in front of the BDOS
;
; What it is:  how files find their folder on the extended CP/M 2.2 machine
;              (hc2000-cpm-user-folders). A folder is a user area; this
;              filter lets an FCB carry one, in byte 13 (S1, which CP/M 2.2
;              leaves to the program: make clears it, close does not copy it
;              to the directory):
;              - 0x40 + user: the FCB names that folder, as a path does. Open,
;                make, search (and the search-next after it), delete, rename
;                and set attributes run in it. The shell writes it for a
;                "/src/name" argument; programs use folders/1/folders.inc.
;              - 0x80 + user: the file is open in that folder. Open and make
;                write it; close, read, write, random access and file size
;                then run there, whatever folder the program is in by then
;                (the HDD resident refuses a call on an open file from
;                another user area).
;              - 0: the current folder, as CP/M 2.2 has it.
;              And CP/M 3's rule for user 0: a file that does not open in its
;              folder, when that is not /, opens from / if it has the system
;              attribute (t2'). It is read-only: f8' marks it, and a write
;              ends as CP/M 2.2's write to a read-only file does: "Bdos Err
;              On d: File R/O", a key, a warm boot.
; Builds:      part of the folder resident (SHELL.SYS); no ORG of its own.
; Runs on:     extended HC2000 on CP/M 2.2. 0x0005 jumps to FolderBdos; the
;              boot hook writes the previous BDOS address (the old 0x0006)
;              into FolderBdosNext+1.
; Interface:   FolderBdos: the BDOS entry (C = function, DE = parameter;
;              returns A, HL and B as the BDOS does). A call without a folder
;              mark goes straight on with C and DE as the caller left them; it
;              clobbers only A, F and HL, which the BDOS does not read (B
;              too for a workstation read inside its extent). The folder
;              paths run on their own 48-byte stack; 32 on the workstation,
;              whose deepest path holds 8 and an interrupt 8 more
;              (FullWorkstationGuestTests.FolderStack). BDOS 1, 9, 15, 16, 25,
;              32 and the caller's own call.
; Provenance:  house code (hc2000-emu). The user-0 rule is CP/M 3's
;              (Programmer's Guide: BDOS function 15, and the interface
;              attributes f7'/f8' that refuse writes).
; ===========================================================================

; FolderBdos: open (15) and make (22) give the file its folder. Search-next
; (18) follows the folder of the search before it. The FCB calls (16-40) with
; a folder mark leave the straight path.
FolderBdos:
    LD A,C
    CP 15
    JP Z,FolderBdosOpen
    CP 22
    JP Z,FolderBdosMake
    CP 18
    JP Z,FolderBdosSearchNext
    SUB 16
    CP 40-16+1
    JR NC,FolderBdosNext
    LD HL,13
    ADD HL,DE
    LD A,(HL)
    AND 0xC0
    JR NZ,FolderBdosMarked
    LD A,C
    CP 17
    JR NZ,FolderBdosNext
; A search in the current folder: the next search-next is here too.
    LD A,0xFF
    LD (FolderBdosSearch),A
FolderBdosNext:
    JP 0x0000

; FolderBdosMarked: HL = FCB+13, A = its mark bits. On an open file (0x80):
; close, read, random read and file size run in its folder, and so do the
; writes unless it came from / (f8'). On a named folder (0x40): search,
; delete, rename and set attributes run there. A call that names a file
; afresh on an open file's FCB is in the current folder: the mark goes. Any
; other call (DE not an FCB) goes on untouched.
FolderBdosMarked:
    BIT 6,A
    LD A,C
    JR NZ,FolderBdosNamed
    CP 16
    JR Z,FolderBdosInFolder
    CP 20
IF FolderBootInit
    JR Z,FolderBdosReadSeq
ELSE
    JR Z,FolderBdosInFolder
ENDIF
    CP 33
    JR Z,FolderBdosInFolder
    CP 35
    JR Z,FolderBdosInFolder
    CP 21
    JR Z,FolderBdosWrite
    CP 34
    JR Z,FolderBdosWrite
    CP 40
    JR Z,FolderBdosWrite
    CALL FolderBdosAfresh
    JR NZ,FolderBdosNext
    LD (HL),0
    LD HL,8
    ADD HL,DE
    RES 7,(HL)
    JR FolderBdos
FolderBdosNamed:
    CALL FolderBdosAfresh
    JR NZ,FolderBdosNext
    CP 17
    JR NZ,FolderBdosInFolder
    LD A,(HL)
    AND 0x0F
    LD (FolderBdosSearch),A
    JR FolderBdosInFolder
IF FolderBootInit
; Workstation BDOS 20 inside the current extent (CR < RC) never reads the
; directory, never inspects the user number, and never overwrites FCB+8/13:
; skip the user-switch round trip straight into the paged BDOS stub.
FolderBdosReadSeq:
    PUSH HL
    INC HL
    INC HL
    LD B,(HL)
    LD HL,32
    ADD HL,DE
    LD A,(HL)
    CP B
    POP HL
    JR C,FolderBdosNext
    JR FolderBdosInFolder
ENDIF
FolderBdosWrite:
    PUSH HL
    LD HL,8
    ADD HL,DE
    BIT 7,(HL)
    POP HL
    JR NZ,FolderBdosReadOnly

; FolderBdosInFolder: the caller's call, in the folder the mark at HL names;
; then the marks again (moving to another extent copies the directory entry
; over the FCB) and the caller's folder back.
FolderBdosInFolder:
    LD A,(HL)
    LD (FolderBdosMark),A
    LD HL,8
    ADD HL,DE
    LD A,(HL)
    AND 0x80
    LD (FolderBdosRo),A
    LD (FolderBdosFcb),DE
FolderBdosCall:
    LD (FolderBdosSp),SP
    LD SP,FolderBdosStackTop
    PUSH BC
    CALL FolderBdosSwitch
    POP BC
    LD DE,(FolderBdosFcb)
    CALL FolderBdosNext
    JP FolderBdosBack

; FolderBdosSearchNext: in the folder of the search before it.
FolderBdosSearchNext:
    LD A,(FolderBdosSearch)
    CP 0xFF
IF FolderBootInit
    JP Z,FolderBdosNext
ELSE
    JR Z,FolderBdosNext
ENDIF
    OR 0x40
    LD (FolderBdosMark),A
    XOR A
    LD (FolderBdosRo),A
    LD HL,FolderBdosScratch
    LD (FolderBdosFcb),HL
    JR FolderBdosCall

; FolderBdosAfresh: Z when function A names a file afresh (search, delete,
; rename, set attributes).
FolderBdosAfresh:
    CP 17
    RET Z
    CP 19
    RET Z
    CP 23
    RET Z
    CP 30
    RET

; FolderBdosReadOnly: a write to a file opened from /. CP/M 2.2 answers a
; write to a read-only file this way: the message, any key, a warm boot.
; The drive is the FCB's, or the current one.
FolderBdosReadOnly:
    LD SP,FolderBdosStackTop
    LD A,(DE)
    AND 0x1F
    JR NZ,FolderBdosDrive
    LD C,25
    CALL FolderBdosNext
    INC A
FolderBdosDrive:
    ADD A,'A'-1
    LD (FolderBdosRoDrive),A
    LD DE,FolderBdosRoText
    LD C,9
    CALL FolderBdosNext
    LD C,1
    CALL FolderBdosNext
    JP 0x0000

; FolderBdosMake: the new file belongs to the folder its FCB names, or to the
; current one. A stale f8' must not reach the directory.
FolderBdosMake:
    LD HL,8
    ADD HL,DE
    RES 7,(HL)
    CALL FolderBdosStart
    LD DE,(FolderBdosFcb)
    LD C,22
    CALL FolderBdosNext
    CP 0xFF
    JP NZ,FolderBdosBack
    JR FolderBdosNone

; FolderBdosOpen: open in the folder the FCB names, or the current one; there
; or not at all if that is /, else from / under CP/M 3's rule.
FolderBdosOpen:
    LD HL,8
    ADD HL,DE
    RES 7,(HL)
    CALL FolderBdosStart
    LD DE,(FolderBdosFcb)
    LD C,15
    CALL FolderBdosNext
    CP 0xFF
    JR NZ,FolderBdosBack
    LD A,(FolderBdosMark)
    AND 0x0F
    LD A,0xFF
    JR Z,FolderBdosNone
; Keep the caller's FCB, so a refused fallback leaves it as it was.
    LD HL,(FolderBdosFcb)
    LD DE,FolderBdosCopy
    LD BC,33
    LDIR
    LD A,0x80
    LD (FolderBdosMark),A
    LD E,0
    LD C,32
    CALL FolderBdosNext
    LD DE,(FolderBdosFcb)
    LD C,15
    CALL FolderBdosNext
    CP 0xFF
    JR Z,FolderBdosNone
; Found in /. The open copied the directory entry, attributes included:
; t2' (FCB+10) must be set.
    LD HL,(FolderBdosFcb)
    LD BC,10
    ADD HL,BC
    BIT 7,(HL)
    JR Z,FolderBdosPrivate
    PUSH AF
    LD A,0x80
    LD (FolderBdosRo),A
    POP AF
    JR FolderBdosReturnA
; FolderBdosPrivate: in / but not a system file. Close it again (the HDD
; resident counts open files) and give the caller back its FCB.
FolderBdosPrivate:
    LD DE,(FolderBdosFcb)
    LD C,16
    CALL FolderBdosNext
    LD HL,FolderBdosCopy
    LD DE,(FolderBdosFcb)
    LD BC,33
    LDIR
    LD A,0xFF
; FolderBdosNone: no file: the FCB keeps what it named (its mark, if any).
FolderBdosNone:
    PUSH AF
    LD HL,(FolderBdosFcb)
    LD BC,13
    ADD HL,BC
    LD A,(HL)
    LD (FolderBdosMark),A
    POP AF
; FolderBdosReturnA: return A as the BDOS does (HL = A, B = H = 0).
FolderBdosReturnA:
    LD L,A
    LD H,0
    LD B,H
; FolderBdosBack: the FCB gets its marks (FolderBdosMark at FCB+13, f8' when
; FolderBdosRo); the caller's folder comes back; A, HL and B kept.
FolderBdosBack:
    PUSH HL
    PUSH AF
    PUSH BC
    LD HL,(FolderBdosFcb)
    LD DE,8
    ADD HL,DE
    LD A,(FolderBdosRo)
    OR (HL)
    LD (HL),A
    LD DE,5
    ADD HL,DE
    LD A,(FolderBdosMark)
    LD (HL),A
    LD A,(FolderBdosUser)
    LD E,A
    LD C,32
    CALL FolderBdosNext
    POP BC
    POP AF
    POP HL
FolderBdosLeave:
    LD SP,(FolderBdosSp)
    RET

; FolderBdosStart: for open and make (DE = FCB): own stack; the folder is
; the one the FCB names (0x40 + user), else the current one; switch to it.
; FolderBdosMark = 0x80 + that user, the mark an open file gets. Returns on
; the new stack; FolderBdosBack ends the call.
FolderBdosStart:
    POP HL
    LD (FolderBdosFcb),DE
    LD (FolderBdosSp),SP
    LD SP,FolderBdosStackTop
    PUSH HL
    XOR A
    LD (FolderBdosRo),A
    LD HL,13
    ADD HL,DE
    LD A,(HL)
    AND 0xC0
    CP 0x40
    LD A,(HL)
    JR Z,FolderBdosStartNamed
    LD E,0xFF
    LD C,32
    CALL FolderBdosNext
FolderBdosStartNamed:
    AND 0x0F
    OR 0x80
    LD (FolderBdosMark),A
; FolderBdosSwitch: keep the caller's user in FolderBdosUser, then set the
; user FolderBdosMark names. Clobbers A, BC, DE, HL.
FolderBdosSwitch:
    LD E,0xFF
    LD C,32
    CALL FolderBdosNext
    AND 0x0F
    LD (FolderBdosUser),A
    LD A,(FolderBdosMark)
    AND 0x0F
    LD E,A
    LD C,32
    JP FolderBdosNext

FolderBdosRoText: DB 13,10,"Bdos Err On "
FolderBdosRoDrive: DB "A: File R/O$"

FolderBdosFcb: DW 0
FolderBdosSp: DW 0
FolderBdosUser: DB 0
FolderBdosMark: DB 0
FolderBdosRo: DB 0
FolderBdosSearch: DB 0xFF
; FolderBdosScratch: the FCB the marks of a search-next go to (it has none).
FolderBdosScratch: DEFS 14,0
FolderBdosCopy: DEFS 33,0
IF FolderBootInit
FolderBdosStack: DEFS 32,0
ELSE
FolderBdosStack: DEFS 48,0
ENDIF
FolderBdosStackTop:
