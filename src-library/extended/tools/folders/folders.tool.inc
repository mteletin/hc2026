; ===========================================================================
; folders.tool.inc -- the body of FOLDERS.COM, MKDIR.COM and RMDIR.COM
;
; What it is:  the folder layer's tools (hc2000-cpm-user-folders). Each user
;              area 0-15 of a drive carries a folder name; the folder CCP
;              shows them and looks commands up along a search path.
;              FoldersVerb, set by the program that includes this, picks the
;              tool: 0 FOLDERS (folders.asm), 1 MKDIR (mkdir.asm), 2 RMDIR
;              (rmdir.asm). A change is written to FOLDERS.CFG in user 0 of
;              the current drive (system attribute), and the tool ends with a
;              warm boot, so the CCP reads it at the next prompt; it stays
;              across reboots.
; Builds:      no bytes of its own; the including program has ORG 0x0100 and
;              has INCLUDEd bdos/1/bdos.inc and folders.layout.inc.
; Runs on:     extended HC2000 with the folder resident (SHELL.SYS): the map
;              and path in use come through the resident's header, and the
;              tools refuse without one.
; Interface:   CP/M transient: the command tail at 0x0080. BDOS 2 console
;              output, 9 print string, 16 close, 17 search first, 19 delete,
;              21 write sequential, 22 make, 26 set DMA, 30 set attributes,
;              32 user.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    LD SP,Stack
; The folder shell must be there: (0x0006) points at its header, which names
; the map and path in use.
    LD HL,(6)
    LD (Header),HL
    LD DE,FolderHdrMagic
    ADD HL,DE
    LD DE,Magic
    LD B,5
CheckMagic:
    LD A,(DE)
    CP (HL)
    JP NZ,NoResident
    INC HL
    INC DE
    DJNZ CheckMagic
    LD HL,(Header)
    LD DE,FolderHdrMap
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    PUSH HL
    EX DE,HL
    LD DE,Map
    LD BC,FolderMapLen
    LDIR
    POP HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    LD DE,Path
    LD BC,FolderPathLen
    LDIR
    LD E,0xFF
    LD C,32
    CALL BDOS
    AND 0x0F
    LD (User),A
; The tail, 0-terminated.
    LD A,(CPM_TAIL)
    LD L,A
    LD H,0
    LD DE,CPM_TAIL+1
    ADD HL,DE
    LD (HL),0
    LD HL,CPM_TAIL+1
    CALL SkipSpaces
IF FoldersVerb == 1
    JP MakeFolder
ENDIF
IF FoldersVerb == 2
    JP RemoveFolder
ENDIF
    OR A
    JP Z,List
    LD DE,PathWord
    CALL MatchWord
    JR Z,SetPath
; "n /NAME": the user area, then its new name.
    CALL Number
    JP C,Usage
    LD (Slot),A
    CALL SkipSpaces
    CALL TakeName
    JP C,Usage
    CALL LineEnd
    JP NZ,Usage
; No other folder may have the name already.
    LD B,0
Unique:
    LD A,(Slot)
    CP B
    JR Z,UniqueNext
    LD A,B
    CALL NameOf
    LD DE,Name
    CALL SameName
    JP Z,Taken
UniqueNext:
    INC B
    LD A,B
    CP 16
    JR C,Unique
    JP SetSlot

; SetPath: each word a folder of the map, in order, at most 7.
SetPath:
    LD DE,NewPath
    LD B,7
SetPathNext:
    PUSH BC
    PUSH DE
    CALL SkipSpaces
    POP DE
    POP BC
    OR A
    JR Z,SetPathEnd
    LD A,B
    OR A
    JP Z,Usage
    PUSH BC
    PUSH DE
    CALL TakeName
    JP C,Usage
    PUSH HL
    CALL Find
    POP HL
    POP DE
    POP BC
    CP 0xFF
    JP Z,Unknown
    LD (DE),A
    INC DE
    DEC B
    JR SetPathNext
SetPathEnd:
    LD A,0xFF
    LD (DE),A
    LD HL,NewPath
    LD DE,Path
    LD BC,FolderPathLen
    LDIR
    LD A,0xFF
    LD (Path+FolderPathLen-1),A
    JP Save

; MakeFolder: MKDIR name. The name, absolute or under the current folder,
; must be new and its parent must exist; it goes to the lowest user area
; that has no name of its own (its /uN) and holds no file.
MakeFolder:
    CALL TakeFolderArgument
    CALL Find
    CP 0xFF
    JP NZ,Taken
    CALL ParentExists
    CP 0xFF
    JP Z,Unknown
    LD B,1
MakeFolderSlot:
    PUSH BC
    LD A,B
    CALL IsPlaceholder
    JR NZ,MakeFolderNext
    POP BC
    PUSH BC
    CALL HasFiles
MakeFolderNext:
    POP BC
    JR Z,MakeFolderFound
    INC B
    LD A,B
    CP 16
    JR C,MakeFolderSlot
    LD DE,FullText
    JP Fail
MakeFolderFound:
    LD A,B
    LD (Slot),A
    JP SetSlot

; RemoveFolder: RMDIR name. The folder must hold no file and have no folder
; under it; it becomes /uN again and leaves the path.
RemoveFolder:
    CALL TakeFolderArgument
    CALL Find
    CP 0xFF
    JP Z,Unknown
    OR A
    JP Z,NotEmpty
    LD (Slot),A
    LD B,A
    CALL HasFiles
    JP NZ,NotEmpty
; A folder under it: another name that starts with this name and a "/".
    LD B,0
RemoveFolderUnder:
    LD A,B
    CALL NameOf
    LD DE,Name
RemoveFolderPrefix:
    LD A,(DE)
    OR A
    JR Z,RemoveFolderSlash
    CALL Lower
    LD C,A
    LD A,(HL)
    CALL Lower
    CP C
    JR NZ,RemoveFolderNext
    INC HL
    INC DE
    JR RemoveFolderPrefix
RemoveFolderSlash:
    LD A,(HL)
    CP '/'
    JP Z,NotEmpty
RemoveFolderNext:
    INC B
    LD A,B
    CP 16
    JR C,RemoveFolderUnder
; Its own /uN, and off the path.
    LD A,(Slot)
    CALL Placeholder
    LD HL,NewPath
    LD B,FolderPathLen
RemoveFolderClear:
    LD (HL),0xFF
    INC HL
    DJNZ RemoveFolderClear
    LD HL,Path
    LD DE,NewPath
    LD B,FolderPathLen
RemoveFolderPath:
    LD A,(Slot)
    CP (HL)
    JR Z,RemoveFolderDrop
    LD A,(HL)
    LD (DE),A
    INC DE
RemoveFolderDrop:
    INC HL
    DJNZ RemoveFolderPath
    LD HL,NewPath
    LD DE,Path
    LD BC,FolderPathLen
    LDIR

; SetSlot: Name becomes the name of user area Slot; then save.
SetSlot:
    LD A,(Slot)
    CALL NameOf
    EX DE,HL
    LD HL,Name
    LD BC,16
    LDIR

; Save: FOLDERS.CFG in user 0 of the current drive, written afresh.
Save:
    LD E,0
    LD C,32
    CALL BDOS
    LD HL,Path
    LD DE,Record+8
    LD BC,FolderPathLen
    LDIR
    LD DE,Fcb
    LD C,F_DELETE
    CALL BDOS
    LD DE,Fcb
    LD C,F_MAKE
    CALL BDOS
    CP 0xFF
    JP Z,Full
    LD HL,Record
    CALL WriteRecord
    JR NZ,Full
    LD HL,Map
    CALL WriteRecord
    JR NZ,Full
    LD HL,Map+128
    CALL WriteRecord
    JR NZ,Full
    LD DE,Fcb
    LD C,F_CLOSE
    CALL BDOS
    CP 0xFF
    JR Z,Full
    LD HL,Fcb+10
    SET 7,(HL)
    LD DE,Fcb
    LD C,30
    CALL BDOS
    CALL BackToUser
IF FoldersVerb == 0
    LD DE,Saved
    LD C,C_WRITESTR
    CALL BDOS
    JR List
ELSE
    JP WBOOT
ENDIF
Full:
    CALL BackToUser
    LD DE,NotSaved
    JP Fail

; WriteRecord: the 128 bytes at HL as the next record. Z when written.
WriteRecord:
    EX DE,HL
    LD C,F_DMAOFF
    CALL BDOS
    LD DE,Fcb
    LD C,F_WRITE
    CALL BDOS
    OR A
    RET

BackToUser:
    LD DE,CPM_DMA
    LD C,F_DMAOFF
    CALL BDOS
    LD A,(User)
    LD E,A
    LD C,32
    JP BDOS

; List: "n  /name" for each user area, then the path; then a warm boot, so
; the CCP reads the map again.
List:
    LD B,0
ListNext:
    PUSH BC
    LD A,B
    CP 10
    JR NC,ListTwo
    LD E,' '
    CALL Out
    POP BC
    PUSH BC
    LD A,B
    JR ListDigit
ListTwo:
    LD E,'1'
    CALL Out
    POP BC
    PUSH BC
    LD A,B
    SUB 10
ListDigit:
    ADD A,'0'
    LD E,A
    CALL Out
    LD E,' '
    CALL Out
    LD E,' '
    CALL Out
    POP BC
    PUSH BC
    LD A,B
    CALL NameOf
    CALL PrintName
    CALL NewLine
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,ListNext
    LD DE,PathText
    LD C,C_WRITESTR
    CALL BDOS
    LD HL,Path
    LD B,FolderPathLen
ListPath:
    LD A,(HL)
    CP 0xFF
    JR Z,ListEnd
    PUSH BC
    PUSH HL
    LD E,' '
    CALL Out
    POP HL
    PUSH HL
    LD A,(HL)
    CALL NameOf
    CALL PrintName
    POP HL
    POP BC
    INC HL
    DJNZ ListPath
ListEnd:
    CALL NewLine
    JP WBOOT

NoResident:
    LD DE,NoResidentText
    JR Fail
Taken:
    LD DE,TakenText
    JR Fail
Unknown:
    LD DE,UnknownText
    JR Fail
NotEmpty:
    LD DE,NotEmptyText
    JR Fail
Usage:
    LD DE,UsageText
Fail:
    LD C,C_WRITESTR
    CALL BDOS
    JP WBOOT

; TakeFolderArgument: A = the first character at HL. The one word of the
; tail as an absolute name in Name: "/x" as it is, "x" under the current
; folder. Ends in Usage otherwise.
TakeFolderArgument:
    OR A
    JP Z,Usage
    CP '/'
    JR Z,TakeFolderAbsolute
; Relative: the current folder's name, a "/" unless that is "/", the word.
    PUSH HL
    LD A,(User)
    CALL NameOf
    LD DE,Work
    LD BC,16
    LDIR
    LD HL,Work
TakeFolderEnd:
    LD A,(HL)
    OR A
    JR Z,TakeFolderJoin
    INC HL
    JR TakeFolderEnd
TakeFolderJoin:
    LD A,(Work+1)
    OR A
    JR Z,TakeFolderWord
    LD (HL),'/'
    INC HL
TakeFolderWord:
    POP DE
    LD B,16
TakeFolderCopy:
    LD A,(DE)
    OR A
    JR Z,TakeFolderJoined
    CP ' '
    JR Z,TakeFolderJoined
    LD (HL),A
    INC HL
    INC DE
    DJNZ TakeFolderCopy
    JP Usage
TakeFolderJoined:
    LD (HL),0
    PUSH DE
    LD HL,Work
    CALL TakeName
    POP HL
    JP C,Usage
    JR TakeFolderDone
TakeFolderAbsolute:
    CALL TakeName
    JP C,Usage
TakeFolderDone:
    CALL LineEnd
    JP NZ,Usage
    RET

; ParentExists: A = the user area of the folder above Name ("/" for a name
; with only its leading "/"), or 0xFF.
ParentExists:
    LD HL,Name
    LD DE,Work
    LD BC,16
    LDIR
    LD HL,Work
    LD D,H
    LD E,L
ParentScan:
    LD A,(HL)
    OR A
    JR Z,ParentCut
    CP '/'
    JR NZ,ParentNext
    LD D,H
    LD E,L
ParentNext:
    INC HL
    JR ParentScan
ParentCut:
    LD HL,Work
    OR A
    SBC HL,DE
    JR NZ,ParentHere
    INC DE
ParentHere:
    XOR A
    LD (DE),A
    LD DE,Work
    JP FindAt

; IsPlaceholder: Z when user area A still has its own name /uN.
IsPlaceholder:
    PUSH AF
    LD HL,Work
    CALL PlaceholderAt
    POP AF
    CALL NameOf
    LD DE,Work
    JP SameName

; Placeholder: Name = /uN for user area A.
Placeholder:
    LD HL,Name
; PlaceholderAt: "/uN" for user area A at HL, zero-padded to 16 bytes.
PlaceholderAt:
    PUSH AF
    PUSH HL
    LD B,16
PlaceholderClear:
    LD (HL),0
    INC HL
    DJNZ PlaceholderClear
    POP HL
    POP AF
    LD (HL),'/'
    INC HL
    LD (HL),'u'
    INC HL
    CP 10
    JR C,PlaceholderDigit
    LD (HL),'1'
    INC HL
    SUB 10
PlaceholderDigit:
    ADD A,'0'
    LD (HL),A
    RET

; HasFiles: NZ when user area B of the current drive holds a file (BDOS 17
; over ????????.??? in it); then back in the caller's user area.
HasFiles:
    LD E,B
    LD C,32
    CALL BDOS
    LD HL,Search
    LD (HL),0
    INC HL
    LD B,12
HasFilesMask:
    LD (HL),'?'
    INC HL
    DJNZ HasFilesMask
    LD DE,Search
    LD C,F_SFIRST
    CALL BDOS
    INC A
    PUSH AF
    LD A,(User)
    LD E,A
    LD C,32
    CALL BDOS
    POP AF
    RET

; LineEnd: Z when only blanks are left at HL.
LineEnd:
    CALL SkipSpaces
    OR A
    RET

; SkipSpaces: HL over blanks; A = the next character.
SkipSpaces:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR SkipSpaces

; MatchWord: Z when the word at HL is the '$'-terminated word at DE followed
; by a blank or the end; HL then after it. HL unchanged otherwise.
MatchWord:
    PUSH HL
MatchWordNext:
    LD A,(DE)
    CP '$'
    JR Z,MatchWordEnd
    CP (HL)
    JR NZ,MatchWordNo
    INC HL
    INC DE
    JR MatchWordNext
MatchWordEnd:
    LD A,(HL)
    OR A
    JR Z,MatchWordYes
    CP ' '
    JR Z,MatchWordYes
MatchWordNo:
    POP HL
    OR 1
    RET
MatchWordYes:
    POP AF
    XOR A
    RET

; Number: A = the decimal user area 0-15 at HL; carry when there is none.
Number:
    LD A,(HL)
    SUB '0'
    CP 10
    CCF
    RET C
    LD C,A
    INC HL
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,NumberOne
    INC HL
    LD B,A
    LD A,C
    ADD A,A
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,B
    LD C,A
NumberOne:
    LD A,(HL)
    OR A
    JR Z,NumberEnd
    CP ' '
    SCF
    RET NZ
NumberEnd:
    LD A,C
    CP 16
    CCF
    RET

; TakeName: the word at HL into Name, lower case, zero-padded to 16 bytes. It
; must start with "/" and have at most 15 characters; carry otherwise.
TakeName:
    LD A,(HL)
    CP '/'
    SCF
    RET NZ
    LD DE,Name
    PUSH DE
    PUSH HL
    LD H,D
    LD L,E
    LD (HL),0
    INC DE
    LD BC,15
    LDIR
    POP HL
    POP DE
    LD B,16
TakeNameChar:
    LD A,(HL)
    OR A
    RET Z
    CP ' '
    RET Z
    DEC B
    SCF
    RET Z
    CALL Lower
    LD (DE),A
    INC HL
    INC DE
    JR TakeNameChar

; Find: A = the user area whose name is Name, or 0xFF. FindAt: the name at DE.
Find:
    LD DE,Name
FindAt:
    LD B,0
FindNext:
    PUSH DE
    LD A,B
    CALL NameOf
    CALL SameName
    POP DE
    LD A,B
    RET Z
    INC B
    LD A,B
    CP 16
    JR C,FindNext
    LD A,0xFF
    RET

; SameName: Z when the names at HL and DE are equal, ignoring case.
SameName:
    LD A,(DE)
    CALL Lower
    LD C,A
    LD A,(HL)
    CALL Lower
    CP C
    RET NZ
    OR A
    RET Z
    INC HL
    INC DE
    JR SameName

Lower:
    CP 'A'
    RET C
    CP 'Z'+1
    RET NC
    ADD A,0x20
    RET

; NameOf: HL = the name of user area A in Map.
NameOf:
    AND 0x0F
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    PUSH DE
    LD DE,Map
    ADD HL,DE
    POP DE
    RET

PrintName:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    LD E,A
    CALL Out
    POP HL
    INC HL
    JR PrintName

NewLine:
    LD E,13
    CALL Out
    LD E,10
Out:
    LD C,C_WRITE
    JP BDOS

Magic: DB "FOLD",FolderAbi
PathWord: DB "PATH$"
PathText: DB "PATH$"
Saved: DB "FOLDERS.CFG written",13,10,'$'
NotSaved: DB "FOLDERS.CFG not written: disk full or read-only",13,10,'$'
NoResidentText: DB "Needs the folder shell (SHELL.SYS)",13,10,'$'
TakenText: DB "Another folder has that name",13,10,'$'
UnknownText: DB "No such folder",13,10,'$'
NotEmptyText: DB "Folder not empty",13,10,'$'
FullText: DB "No free user area: a drive holds 16 folders",13,10,'$'
IF FoldersVerb == 1
UsageText: DB "MKDIR /NAME or MKDIR NAME",13,10,'$'
ENDIF
IF FoldersVerb == 2
UsageText: DB "RMDIR /NAME or RMDIR NAME",13,10,'$'
ENDIF
IF FoldersVerb == 0
UsageText: DB "FOLDERS, FOLDERS n /NAME, FOLDERS PATH /A /B ...",13,10,'$'
ENDIF
Fcb: DB 0,"FOLDERS CFG"
    DEFS 24,0
Search: DEFS 36,0
Record: DB "FOLDCFG",FolderCfgVersion
    DEFS 120,0
Header: DW 0
Slot: DB 0
User: DB 0
Name: DEFS 16,0
Work: DEFS 40,0
NewPath: DEFS 8,0
Path: DEFS FolderPathLen,0
Map: DEFS FolderMapLen,0
    DEFS 64,0
Stack:
