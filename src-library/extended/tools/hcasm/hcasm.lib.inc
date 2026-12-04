; ===========================================================================
; hcasm.lib.inc -- HCASM in the source library
;
; What it is:  on the workstation's disks the source library keeps its
;              files under 8.3 names, in folders (CP/M user areas, named in
;              FOLDERS.CFG). NAMES.TXT, at the top of the library, says for
;              each file its folder, its 8.3 name and its path in the
;              repository. With that map an INCLUDE "bdos/1/bdos.inc" is
;              found as the host finds it: beside the file that names it,
;              then in shared/targets/<target>, then in shared.
;              Without NAMES.TXT on the source's drive nothing here is
;              used: an INCLUDE is then a file beside the source.
; Interface:   LibInit (once, the source is named in SrcFcb); LibResolve
;              (HL = the path an INCLUDE names -> FoundUser, FoundName and
;              FoundPath, or carry); SetUser; DefineTargets.
; ===========================================================================

PathMax     EQU 96
CandMax     EQU 192
MapLineMax  EQU 159
; With paged RAM the map's copy is kept in the store, HcasmMapPage on (beside
; the symbols' and the output's pages, v2.layout.inc), not in the heap: the
; library's map grows with the library, and in the heap it took the room the
; macros need (a 15 KB NAMES.TXT left less than a kilobyte of a 16 KB heap).
; Without paged RAM it stays in the heap, as before.

SetUser:
    LD E,A
    LD C,32
    JP BDOS

; MapFcbSet: MapFcb names the 11 characters at HL on the source's drive.
MapFcbSet:
    LD A,(SrcFcb)
    LD (MapFcb),A
    LD DE,MapFcb+1
    LD BC,11
    LDIR
    EX DE,HL
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    RET

; CopyZ: the zero-terminated text at HL to DE; DE is left at its end.
CopyZ:
    LD A,(HL)
    LD (DE),A
    OR A
    RET Z
    INC HL
    INC DE
    JR CopyZ

; StrEq: Z when the texts at HL and DE are the same.
StrEq:
    LD A,(DE)
    CP (HL)
    RET NZ
    OR A
    RET Z
    INC HL
    INC DE
    JR StrEq

; FcbToText: the 8+3 name at HL as NAME.TYP at DE.
FcbToText:
    LD B,8
    CALL .part
    LD A,'.'
    LD (DE),A
    INC DE
    LD B,3
    CALL .part
    XOR A
    LD (DE),A
    RET
.part:
    LD A,(HL)
    INC HL
    AND 0x7F
    CP ' '
    JR Z,.skip
    LD (DE),A
    INC DE
.skip:
    DJNZ .part
    RET

; LibInit: looks for the library's map on the source's drive, in every
; folder at once: one pass over the drive's directory (a search whose drive
; byte is '?' gives every entry, of every user area, used or free), the map
; found by its name and its folder read from its entry (an open in each of
; 16 folders read the directory 16 times, most of a small assembly's time);
; reads the folders' names; finds the source's own path in the map.
LibInit:
    XOR A
    LD (LibMode),A
    LD (MainPath),A
    LD (MapUser),A
    LD C,25
    CALL BDOS
    LD (LibDisk),A
    LD A,(SrcFcb)         ; '?' searches the current drive: the source's
    OR A
    JR Z,.here
    DEC A
    LD E,A
    LD C,14
    CALL BDOS
.here:
    LD DE,MapBuf
    LD C,26
    CALL BDOS
    LD HL,MapName
    CALL MapFcbSet
    LD A,'?'
    LD (MapFcb),A
    LD DE,MapFcb
    LD C,17
.look:
    CALL BDOS
    CP 0xFF
    JR Z,.none
    RRCA
    RRCA
    RRCA
    LD L,A
    LD H,0
    LD DE,MapBuf
    ADD HL,DE
    LD A,(HL)             ; the entry's user area; E5h: a free entry
    CP 16
    JR NC,.next
    PUSH AF
    INC HL
    LD DE,MapName
    LD B,11
.name:
    LD A,(HL)
    AND 0x7F              ; the attribute bits are not the name
    EX DE,HL
    CP (HL)
    EX DE,HL
    JR NZ,.other
    INC HL
    INC DE
    DJNZ .name
    POP AF
    JR .user
.other:
    POP AF
.next:
    LD DE,MapFcb
    LD C,18
    JR .look
.user:
    LD (MapUser),A
    CALL .disk
    JR .found
.none:
    CALL .disk
    JR .leave
.disk:
    LD A,(LibDisk)
    LD E,A
    LD C,14
    JP BDOS
.found:
    XOR A                 ; the folders' names: FOLDERS.CFG in the top folder
    CALL SetUser
    LD HL,CfgName
    CALL MapFcbSet
    LD DE,MapFcb
    LD C,15
    CALL BDOS
    INC A
    JR Z,.leave
    LD DE,MapBuf
    CALL .read
    JR NZ,.leave
    LD DE,FolderNames
    CALL .read
    JR NZ,.leave
    LD DE,FolderNames+128
    CALL .read
    JR NZ,.leave
    LD A,1
    LD (LibMode),A
    LD A,(StartUser)      ; the source: its folder's name and its own
    AND 15
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,FolderNames
    ADD HL,DE
    LD DE,Cand0
    CALL CopyZ
    LD HL,SrcFcb+1
    LD DE,Cand0+CandMax
    CALL FcbToText
    LD A,1
    LD (MapMode),A
    CALL MapFind
    JR C,.leave
    LD HL,FoundPath
    LD DE,MainPath
    CALL CopyZ
.leave:
    LD A,(StartUser)
    JP SetUser
.read:
    LD C,26
    CALL BDOS
    LD DE,MapFcb
    LD C,20
    CALL BDOS
    OR A
    RET

; LibResolve: the file an INCLUDE of the path at HL means, by the map.
LibResolve:
    LD (IncText),HL
    LD B,0                ; a path that long cannot be in the map
.length:
    LD A,(HL)
    OR A
    JR Z,.measured
    INC HL
    INC B
    LD A,B
    CP PathMax
    JR C,.length
    SCF
    RET
.measured:
    XOR A
    LD (Cand0),A
    LD A,(CurPath)        ; beside the file being read
    OR A
    JR Z,.target
    LD HL,CurPath
    LD DE,Cand0
    CALL CopyZ
.back:
    LD HL,Cand0
    OR A
    SBC HL,DE
    JR Z,.append
    DEC DE
    LD A,(DE)
    CP '/'
    JR NZ,.back
    INC DE
.append:
    LD HL,(IncText)
    CALL CopyZ
.target:
    LD HL,TargetsDir      ; the target's own folder
    LD DE,Cand0+CandMax
    CALL CopyZ
    LD HL,(TargetName)
    CALL CopyZ
    LD A,'/'
    LD (DE),A
    INC DE
    LD HL,(IncText)
    CALL CopyZ
    LD HL,SharedDir       ; the shared libraries
    LD DE,Cand0+CandMax+CandMax
    CALL CopyZ
    LD HL,(IncText)
    CALL CopyZ
    LD HL,Cand0           ; x/../ in a path names the folder above
    CALL NormPath
    LD HL,Cand0+CandMax
    CALL NormPath
    LD HL,Cand0+CandMax+CandMax
    CALL NormPath
    XOR A
    LD (MapMode),A
    CALL MapFind
    RET C
    LD HL,FolderNames     ; the folder's number
    LD BC,0x1000
.folder:
    PUSH HL
    PUSH BC
    LD DE,FoundFolder
    CALL StrEq
    POP BC
    POP HL
    JR Z,.numbered
    LD DE,16
    ADD HL,DE
    INC C
    DJNZ .folder
    SCF
    RET
.numbered:
    LD A,C
    LD (FoundUser),A
    OR A
    RET

; NormPath: the path at HL without its "folder/../" parts.
NormPath:
    LD (NormBase),HL
.again:
    LD HL,(NormBase)
.scan:
    LD A,(HL)
    OR A
    RET Z
    INC HL
    CP '/'
    JR NZ,.scan
    LD A,(HL)             ; after a slash: "../" ?
    CP '.'
    JR NZ,.scan
    INC HL
    LD A,(HL)
    DEC HL
    CP '.'
    JR NZ,.scan
    INC HL
    INC HL
    LD A,(HL)
    DEC HL
    DEC HL
    CP '/'
    JR NZ,.scan
    LD D,H                ; DE = the "../"
    LD E,L
    DEC HL                ; the slash before it; back to the start of the folder before that
.prev:
    PUSH HL
    PUSH DE
    LD DE,(NormBase)
    OR A
    SBC HL,DE
    POP DE
    POP HL
    JR Z,.start
    DEC HL
    LD A,(HL)
    CP '/'
    JR NZ,.prev
    INC HL
.start:
    INC DE
    INC DE
    INC DE
    EX DE,HL
    CALL CopyZ
    JR .again

; MapFind: one reading of NAMES.TXT. MapMode 0: the line whose path is the
; first of the three candidates that any line has. MapMode 1: the line whose
; folder is the first candidate and whose name is the second. Carry when no
; line fits; else FoundFolder, FoundName and FoundPath.
MapFind:
    LD A,3
    LD (FoundRank),A
    LD A,(MapCached)
    OR A
    JP NZ,.haveCache
    LD C,32
    LD E,0xFF
    CALL BDOS
    LD (MapPrevUser),A
    LD A,(MapUser)
    CALL SetUser
    LD HL,MapName
    CALL MapFcbSet
    LD DE,MapFcb
    LD C,15
    CALL BDOS
    INC A
    JP Z,.cacheFail
    LD HL,HeapStart
    LD (MapCachePtr),HL
    LD HL,0
    LD (MapCacheLen),HL
    LD A,(HasPagedRam)
    LD (MapPaged),A
.cacheRead:
    LD A,(MapPaged)
    OR A
    JR Z,.heapRoom
    LD HL,(MapCacheLen)   ; in the store: up to its four pages
    LD DE,128
    ADD HL,DE
    JP C,.cacheFull
    JR .room
.heapRoom:
    LD HL,(MapCachePtr)
    LD BC,(MapCacheLen)
    ADD HL,BC
    LD DE,128
    ADD HL,DE
    LD DE,(MemTop)
    OR A
    SBC HL,DE
    JR NC,.cacheFull
.room:
    LD DE,MapBuf
    LD C,26
    CALL BDOS
    LD DE,MapFcb
    LD C,20
    CALL BDOS
    OR A
    JR NZ,.cacheEnd
    LD A,(MapPaged)
    OR A
    JR Z,.heapCopy
    CALL MapCacheOpen     ; a record never crosses a page: 128 divides 16 KiB
    LD HL,(MapCacheLen)
    CALL MapCacheAt
    EX DE,HL
    LD HL,MapBuf
    LD BC,128
    LDIR
    CALL PageLeave
    JR .copied
.heapCopy:
    LD HL,MapBuf
    LD DE,(MapCachePtr)
    LD BC,(MapCacheLen)
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    LD BC,128
    LDIR
.copied:
    LD HL,(MapCacheLen)
    LD BC,128
    ADD HL,BC
    LD (MapCacheLen),HL
    JR .cacheRead
.cacheEnd:
    LD DE,MapFcb
    LD C,16
    CALL BDOS
    LD A,1
    LD (MapCached),A
    LD A,(MapPrevUser)
    CALL SetUser
    JR .haveCache
.cacheFail:
    LD A,(MapPrevUser)
    CALL SetUser
    JP .done
; A map cut short would lose the files named at its end without a word.
.cacheFull:
    LD A,(MapPrevUser)
    CALL SetUser
    LD HL,MsgMapBig
    JP Error
.haveCache:
    LD HL,0
    LD (MapCachePos),HL
.line:
    CALL MapLine
    JP C,.done
    LD HL,MapText
    CALL SkipSpace
    LD (TokA),HL
    CALL .word
    CALL SkipSpace
    LD (TokB),HL
    CALL .word
    CALL SkipSpace
    LD (TokC),HL
    CALL .word
    LD HL,(TokC)
    LD A,(HL)
    OR A
    JR Z,.line
    LD A,(MapMode)
    OR A
    JR Z,.bypath
    LD HL,(TokA)
    LD DE,Cand0
    CALL StrEq
    JR NZ,.line
    LD HL,(TokB)
    LD DE,Cand0+CandMax
    CALL StrEq
    JR NZ,.line
    XOR A
    JR .take
.bypath:
    LD C,0                ; only a better candidate than the one found counts
    LD DE,Cand0
.candidate:
    LD A,(FoundRank)
    CP C
    JR Z,.line
    LD A,(DE)
    OR A
    JR Z,.nextcandidate
    PUSH DE
    PUSH BC
    LD HL,(TokC)
    CALL StrEq
    POP BC
    POP DE
    LD A,C
    JR Z,.take
.nextcandidate:
    LD HL,CandMax
    ADD HL,DE
    EX DE,HL
    INC C
    JR .candidate
.take:
    LD (FoundRank),A
    LD HL,(TokA)
    LD DE,FoundFolder
    LD B,15
    CALL .limited
    LD HL,(TokB)
    LD DE,FoundName
    LD B,12
    CALL .limited
    LD HL,(TokC)
    LD DE,FoundPath
    LD B,PathMax-1
    CALL .limited
    LD A,(FoundRank)
    OR A
    JP NZ,.line
.done:
    LD A,(FoundRank)
    CP 3
    CCF
    RET
.word:
    LD A,(HL)             ; to the end of a word, which is cut there
    OR A
    RET Z
    CALL IsSpace
    JR Z,.cut
    INC HL
    JR .word
.cut:
    LD (HL),0
    INC HL
    RET
.limited:
    LD A,(HL)             ; at most B characters, then the end
    LD (DE),A
    OR A
    RET Z
    INC HL
    INC DE
    DJNZ .limited
    XOR A
    LD (DE),A
    RET

; MapLine: the map's next line in MapText; carry at its end. A copy in the
; store is read through the window, open for the line (interrupts off).
MapLine:
    LD A,(MapPaged)
    OR A
    JR Z,MapLineRead
    CALL MapCacheOpen
    CALL MapLineRead
    PUSH AF
    CALL PageLeave
    POP AF
    RET
MapLineRead:
    LD HL,MapText
    LD B,0
.next:
    PUSH HL
    PUSH BC
    CALL MapChar
    POP BC
    POP HL
    JR C,.eof
    CP 0x0A
    JR Z,.done
    CP 0x0D
    JR Z,.next
    LD C,A
    LD A,B
    CP MapLineMax
    JR NC,.next
    LD (HL),C
    INC HL
    INC B
    JR .next
.eof:
    LD A,B
    OR A
    JR NZ,.done
    SCF
    RET
.done:
    LD (HL),0
    OR A
    RET
MapChar:
    LD HL,(MapCachePos)
    LD DE,(MapCacheLen)
    OR A
    SBC HL,DE
    JR NC,.eof
    LD A,(MapPaged)
    OR A
    JR Z,.heap
    LD HL,(MapCachePos)
    CALL MapCacheAt
    LD A,(HL)
    JR .got
.heap:
    LD HL,(MapCachePtr)
    LD DE,(MapCachePos)
    ADD HL,DE
    LD A,(HL)
.got:
    CP 0x1A
    JR Z,.eof
    LD DE,(MapCachePos)
    INC DE
    LD (MapCachePos),DE
    OR A
    RET
.eof:
    SCF
    RET

; MapCacheOpen: the window open on the map's store (PageEnter keeps the
; latch, PageLeave puts it back). MapCacheAt: HL = a place in the map's copy
; -> HL = its address in the window, its page selected. Clobber A and BC.
MapCacheOpen:
    CALL PageEnter
    LD BC,0x7DFD
    LD A,HcasmMapPage/256
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A
    RET
MapCacheAt:
    LD A,H
    RLCA
    RLCA
    AND 3
    ADD A,HcasmMapPage&0xFF
    LD BC,0x7EFD
    OUT (C),A
    LD A,H
    AND 0x3F
    OR 0x80
    LD H,A
    RET

; DefineTargets: at the start of a pass, the names a program tests to know
; what it is built for: TARGET and TARGET_HC2000_V1 or _V2.
DefineTargets:
    LD A,(TargetOn)
    OR A
    RET Z
    LD HL,NameTarget
    LD (LabelPtr),HL
    LD A,6
    LD (LabelLen),A
    LD A,(TargetId)
    LD L,A
    LD H,0
    LD DE,0
    LD A,1
    CALL Define
    LD HL,(TargetDefine)
    LD (LabelPtr),HL
    LD A,16
    LD (LabelLen),A
    LD HL,1
    LD DE,0
    LD A,1
    JP Define

MapName:    DB "NAMES   TXT"
CfgName:    DB "FOLDERS CFG"
TargetsDir: DB "src-library/shared/targets/",0
SharedDir:  DB "src-library/shared/",0
NameV1:     DB "hc2000-v1",0
NameV2:     DB "hc2000-v2",0
NameTarget: DB "TARGET"
DefineV1:   DB "TARGET_HC2000_V1"
DefineV2:   DB "TARGET_HC2000_V2"

LibMode:    DB 0          ; 1 when the source's drive has the library's map
StartUser:  DB 0          ; the folder HCASM was started in: the output's
TargetOn:   DB 0
TargetId:   DB 2
TargetName: DW NameV2
TargetDefine: DW DefineV2
MapUser:    DB 0
LibDisk:    DB 0          ; the current drive, put back after the map's search
MapPrevUser: DB 0
MapMode:    DB 0
MapPos:     DB 128
MsgMapBig:  DB "The library's NAMES.TXT does not fit in memory.",0
MapCached:  DB 0
MapPaged:   DB 0          ; 1: the map's copy is in the store (HcasmMapPage), not the heap
MapCachePtr: DW 0
MapCacheLen: DW 0
MapCachePos: DW 0
FoundRank:  DB 3
FoundUser:  DB 0
FoundFolder: DS 16,0
FoundName:  DS 13,0
FoundPath:  DS PathMax,0
MainPath:   DS PathMax,0
IncText:    DW 0
NormBase:   DW 0
TokA:       DW 0
TokB:       DW 0
TokC:       DW 0
MapFcb:     DS 36,0
MapBuf:     DS 128,0
MapText:    DS MapLineMax+1,0
FolderNames: DS 256,0
Cand0:      DS CandMax*3,0
