; ===========================================================================
; folders.ls.inc -- DIR as ls: compact, sorted, coloured (shell v2)
;
; What it is:  the v2 shell's listing, compact and in colour. DIR gathers the
;              folders and files it would print into a table, sorts it
;              (folders first, then by name), and prints it down columns as
;              wide as the longest name allows, like ls. Folders end in "/"
;              and show in one colour, programs (.COM, .SUB) in another, the
;              rest in the console's own; colours are hc-term (hc2000 doc
;              hc-term: ESC I n is the text colour on this console) and the
;              console's colour is put back afterwards.
; Builds:      included by folders.shell.inc when FolderV2 is set (the full
;              workstation's SHELL.SYS); the C:-boot shell keeps one name per
;              line.
; Interface:   LsReset before a listing; LsAddFolder (HL = the folder's name
;              after its parent's "/", zero-ended) and LsAddFile (HL = a
;              directory entry + 1) for each item; LsFlush prints and puts
;              the colour back. The table lives at 0x0100 in the TPA, which
;              is free while a built-in runs.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
IF FolderCpm3
LsTable  EQU Cpm3LsTable   ; CP/M 3.9: the shell is at 0x0100; its includer puts the table above it
ELSE
LsTable  EQU 0x0100
ENDIF
LsLimit  EQU 704           ; 16-byte records up to 0x2D00, below FolderBatchStash
LsScreen EQU 64            ; the HC console's columns (the X2 VGA's: its receipt)

; LsReadAttr: the console's attribute into LsAttr and its columns into
; LsScreenWidth: the X2 VGA's, from its receipt, when CON: is on the card
; (../v2/vga.inc); else the HC console's, DB0C of the video bank. The bank
; switch hides 0xC000-0xDFFF, so that runs below 0xC000 with interrupts off
; and touches no stack while switched.
LsReadAttr:
    CALL VgaIsConsole
    JR NZ,LsReadHc
    CALL VgaFind
    JR NZ,LsReadHc
    LD A,(VgaAttr)
    LD (LsAttr),A
    LD A,(VgaColumns)
    LD (LsScreenWidth),A
    RET
LsReadHc:
    LD A,LsScreen
    LD (LsScreenWidth),A
    DI
    LD A,0xEE
    OUT (FolderVideoBank),A
    LD A,(FolderConsoleAttrAt)
    LD (LsAttr),A
    LD A,0xEE
    OUT (FolderRamBank),A
    EI
    RET
LsReadAttrEnd:

; LsReset: an empty listing.
LsReset:
    LD HL,0
    LD (LsCount),HL
    XOR A
    LD (LsMaxLen),A
    RET

; LsNew: DE = a zeroed record at the end of the table, also in LsCurrent;
; carry when the table is full (the item is then left out).
LsNew:
    LD HL,(LsCount)
    LD DE,LsLimit
    OR A
    SBC HL,DE
    CCF
    RET C
    LD HL,(LsCount)
    CALL LsAddr
    LD (LsCurrent),HL
    PUSH HL
    LD B,16
LsNewZero:
    LD (HL),0
    INC HL
    DJNZ LsNewZero
    POP DE
    OR A
    RET

; LsAddFolder: a folder record (kind 0): its name, at most 13 characters,
; then "/".
LsAddFolder:
    PUSH HL
    CALL LsNew
    POP HL
    RET C
    INC DE
    LD B,0
LsAddFolderCopy:
    LD A,(HL)
    OR A
    JR Z,LsAddFolderSlash
    LD A,B
    CP 13
    JR NC,LsAddFolderSlash
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    INC B
    JR LsAddFolderCopy
LsAddFolderSlash:
    LD A,'/'
    LD (DE),A
    INC B
    JR LsFinish

; LsAddFile: a file record: kind 1 for a program (.COM or .SUB), 2 for the
; rest; NAME.EXT without the padding, no dot when the type is blank.
LsAddFile:
    PUSH HL
    CALL LsNew
    POP HL
    RET C
    PUSH HL
    PUSH DE
    LD DE,8
    ADD HL,DE
    LD DE,LsComType
    CALL LsSame3
    JR Z,LsAddProgram
    LD DE,LsSubType
    CALL LsSame3
LsAddProgram:
    POP DE
    POP HL
    LD A,1
    JR Z,LsAddKind
    INC A
LsAddKind:
    LD (DE),A
    INC DE
    LD B,0
    LD C,8
LsAddName:
    LD A,(HL)
    AND 0x7F
    CP ' '
    JR Z,LsAddNameEnd
    LD (DE),A
    INC DE
    INC B
    INC HL
    DEC C
    JR NZ,LsAddName
    JR LsAddType
LsAddNameEnd:
    INC HL
    DEC C
    JR NZ,LsAddNameEnd
LsAddType:
    LD A,(HL)
    AND 0x7F
    CP ' '
    JR Z,LsFinish
    LD A,'.'
    LD (DE),A
    INC DE
    INC B
    LD C,3
LsAddTypeNext:
    LD A,(HL)
    AND 0x7F
    CP ' '
    JR Z,LsFinish
    LD (DE),A
    INC DE
    INC B
    INC HL
    DEC C
    JR NZ,LsAddTypeNext
; LsFinish: B = the text's length into the record's last byte; the longest
; so far and the count follow.
LsFinish:
    LD HL,(LsCurrent)
    LD DE,15
    ADD HL,DE
    LD (HL),B
    LD A,(LsMaxLen)
    CP B
    JR NC,LsFinishCount
    LD A,B
    LD (LsMaxLen),A
LsFinishCount:
    LD HL,(LsCount)
    INC HL
    LD (LsCount),HL
    RET

; LsSame3: Z when the 3 bytes at HL (attribute bits off) equal the 3 at DE.
; Keeps HL and DE.
LsSame3:
    PUSH HL
    PUSH DE
    LD B,3
LsSame3Next:
    LD A,(DE)
    LD C,A
    LD A,(HL)
    AND 0x7F
    CP C
    JR NZ,LsSame3Done
    INC HL
    INC DE
    DJNZ LsSame3Next
LsSame3Done:
    POP DE
    POP HL
    RET

; LsAddr: HL = the address of record HL.
LsAddr:
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,LsTable
    ADD HL,DE
    RET

; LsCompare: the first 15 bytes of the records at HL and DE (kind, then the
; zero-padded text): C when HL's comes first, Z when they are equal.
LsCompare:
    LD B,15
LsCompareNext:
    LD A,(DE)
    LD C,A
    LD A,(HL)
    CP C
    RET NZ
    INC HL
    INC DE
    DJNZ LsCompareNext
    RET

; LsSort: insertion sort of the table, stable, in place.
LsSort:
    LD HL,1
    LD (LsI),HL
LsSortOuter:
    LD HL,(LsI)
    LD DE,(LsCount)
    OR A
    SBC HL,DE
    RET NC
    LD HL,(LsI)
    CALL LsAddr
    LD DE,LsTemp
    LD BC,16
    LDIR
    LD HL,(LsI)
    LD (LsJ),HL
LsSortInner:
    LD HL,(LsJ)
    LD A,H
    OR L
    JR Z,LsSortPlace
    DEC HL
    CALL LsAddr
    PUSH HL
    LD DE,LsTemp
    CALL LsCompare
    POP HL
    JR C,LsSortPlace
    JR Z,LsSortPlace
    PUSH HL
    LD DE,16
    ADD HL,DE
    EX DE,HL
    POP HL
    LD BC,16
    LDIR
    LD HL,(LsJ)
    DEC HL
    LD (LsJ),HL
    JR LsSortInner
LsSortPlace:
    LD HL,(LsJ)
    CALL LsAddr
    EX DE,HL
    LD HL,LsTemp
    LD BC,16
    LDIR
    LD HL,(LsI)
    INC HL
    LD (LsI),HL
    JR LsSortOuter

; LsColours: the console's text and background colours now (ink and paper
; of its attribute: this console draws text in the ink colour on the paper)
; and a folder and a program colour that stand out from that background.
LsColours:
    CALL LsReadAttr
    LD A,(LsAttr)
    AND 7
    LD (LsDefault),A
    LD (LsShown),A
    LD A,(LsAttr)
    RRCA
    RRCA
    RRCA
    AND 7
    LD C,A
    LD DE,0x0705          ; a dark background: folders cyan, programs white
    CP 4
    JR C,LsColoursPick
    LD DE,0x0201          ; a light one: folders blue, programs red
LsColoursPick:
    LD A,E
    CP C
    JR NZ,LsColoursFolder
    LD A,(LsDefault)
LsColoursFolder:
    LD (LsFolderColour),A
    LD A,D
    CP C
    JR NZ,LsColoursProgram
    LD A,(LsDefault)
LsColoursProgram:
    LD (LsProgramColour),A
; Output captured for a file or a pipe stays plain text (folders.pipe.inc).
    LD E,PipeModeQuery
    CALL PipeCall
    CP PipeCapture
    RET NZ
    LD A,(LsDefault)
    LD (LsFolderColour),A
    LD (LsProgramColour),A
    RET

; LsColour: the text colour for kind A, sent only when it changes.
LsColour:
    LD HL,LsFolderColour
    OR A
    JR Z,LsColourHave
    LD HL,LsProgramColour
    DEC A
    JR Z,LsColourHave
    LD HL,LsDefault
LsColourHave:
    LD A,(LsShown)
    CP (HL)
    RET Z
    LD A,(HL)
LsColourSend:
    LD (LsShown),A
    PUSH AF
    LD A,27
    CALL CcpPrintA
    LD A,'I'
    CALL CcpPrintA
    POP AF
    ADD A,'0'
    JP CcpPrintA

; LsFlush: sort, then print down columns; the console's colour back.
LsFlush:
    LD HL,(LsCount)
    LD A,H
    OR L
    RET Z
    CALL LsSort
    CALL LsColours
    LD A,(LsMaxLen)
    ADD A,2
    LD (LsWidth),A
    LD B,A
    LD A,(LsScreenWidth)
    LD C,0
LsFlushColumns:
    SUB B
    JR C,LsFlushColumnsDone
    INC C
    JR LsFlushColumns
LsFlushColumnsDone:
    LD A,C
    OR A
    JR NZ,LsFlushColumnsSet
    INC A
LsFlushColumnsSet:
    LD (LsColumns),A
    LD E,A
    LD D,0
    LD HL,(LsCount)
    ADD HL,DE
    DEC HL
    LD BC,0
LsFlushRowsDivide:
    OR A
    SBC HL,DE
    JR C,LsFlushRowsDone
    INC BC
    JR LsFlushRowsDivide
LsFlushRowsDone:
    LD (LsRows),BC
    LD HL,0
    LD (LsRow),HL
LsFlushRow:
    LD HL,(LsRow)
    LD (LsIndex),HL
    LD A,(LsColumns)
    LD (LsColumnsLeft),A
LsFlushItem:
    LD HL,(LsIndex)
    CALL LsAddr
    PUSH HL
    LD A,(HL)
    CALL LsColour
    POP HL
    PUSH HL
    LD DE,15
    ADD HL,DE
    LD B,(HL)
    POP HL
    INC HL
    PUSH BC
LsFlushText:
    LD A,(HL)
    CALL CcpPrintA
    INC HL
    DJNZ LsFlushText
    POP BC
; The next item in this row is LsRows further on; none past the last column
; or the end of the table, and no padding after the row's last item.
    LD HL,(LsIndex)
    LD DE,(LsRows)
    ADD HL,DE
    LD (LsIndex),HL
    LD A,(LsColumnsLeft)
    DEC A
    LD (LsColumnsLeft),A
    JR Z,LsFlushRowEnd
    LD DE,(LsCount)
    OR A
    SBC HL,DE
    JR NC,LsFlushRowEnd
    LD A,(LsWidth)
    SUB B
    LD B,A
LsFlushPad:
    LD A,' '
    CALL CcpPrintA
    DJNZ LsFlushPad
    JR LsFlushItem
LsFlushRowEnd:
    CALL CcpNewline
    LD HL,(LsRow)
    INC HL
    LD (LsRow),HL
    LD DE,(LsRows)
    OR A
    SBC HL,DE
    JR C,LsFlushRow
    LD A,(LsDefault)
    LD HL,LsShown
    CP (HL)
    RET Z
    JP LsColourSend

LsComType: DB "COM"
LsSubType: DB "SUB"
LsCount: DW 0
LsCurrent: DW 0
LsRows: DW 0
LsRow: DW 0
LsIndex: DW 0
LsI: DW 0
LsJ: DW 0
LsMaxLen: DB 0
LsWidth: DB 0
LsScreenWidth: DB LsScreen
LsColumns: DB 0
LsColumnsLeft: DB 0
LsAttr: DB 0
LsDefault: DB 0
LsShown: DB 0
LsFolderColour: DB 0
LsProgramColour: DB 0
LsTemp: DEFS 16,0
; The bank switch hides 0xC000-0xDFFF: the switching code and the byte it
; writes must lie below it.
ASSERT LsReadAttrEnd <= 0xC000
ASSERT LsAttr < 0xC000
