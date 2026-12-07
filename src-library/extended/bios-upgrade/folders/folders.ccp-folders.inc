; ===========================================================================
; folders.ccp-folders.inc -- the folder layer of the folder CCP
;
; What it is:  names over the 16 user areas of a drive (hc2000-cpm-user-
;              folders). FolderMap holds 16 names of 16 bytes (zero-
;              terminated, at most 15 characters, "/" first), FolderPath the
;              user numbers searched for a command, 0xFF-terminated. Each
;              drive has its own, from FOLDERS.CFG in its user 0, or the
;              defaults; the header at FolderTop points programs at both
;              (folders.layout.inc).
; Interface:   FolderCurrent (A = current user), FolderNameOf (A -> HL),
;              FolderPrintCurrent, FolderCd, FolderDirPrefix, FolderPathOpen,
;              FolderRestore, FolderPublish, FolderLoadMap, FolderDefaults.
;              BDOS 2 console output, 13-16 and 20 for FOLDERS.CFG, 25
;              current disk, 26 set DMA, 32 get/set user.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; FolderCurrent: A = the current user area (BDOS 32, E = 0xFF). Clobbers BC, DE.
FolderCurrent:
    LD E,0xFF
    LD C,32
    CALL 5
    AND 0x0F
    RET

; FolderSetUser: user area E (0-15). Clobbers A, BC, DE.
FolderSetUser:
    LD C,32
    JP 5

; FolderNameOf: HL = the name of user area A (FolderMap + A * 16). Clobbers A, DE.
FolderNameOf:
    AND 0x0F
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,FolderMap
    ADD HL,DE
    RET

; FolderPrintString: print the zero-terminated string at HL. Clobbers A, BC, DE, HL.
FolderPrintString:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    LD E,A
    LD C,2
    CALL 5
    POP HL
    INC HL
    JR FolderPrintString

; FolderPrintCurrent: print the current folder's name. Clobbers A, BC, DE, HL.
FolderPrintCurrent:
    CALL FolderCurrent
    CALL FolderNameOf
    JR FolderPrintString

; FolderRestore: if a command switched the user area for a lookup, switch it
; back (FolderSaved = 0xFF when nothing is pending). Called at every prompt,
; so every error path ends in the folder it started from. Clobbers A, BC, DE.
FolderRestore:
    LD A,(FolderSaved)
    CP 0xFF
    RET Z
    LD E,A
    LD A,0xFF
    LD (FolderSaved),A
    JR FolderSetUser

; FolderRemember: note the current user area once, before a lookup switches it.
; Clobbers A, BC, DE.
FolderRemember:
    LD A,(FolderSaved)
    CP 0xFF
    RET NZ
    CALL FolderCurrent
    LD (FolderSaved),A
    RET

; FolderUpper: A upper-cased if it is a-z.
FolderUpper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 0x20
    RET

; FolderFind: A = the user area whose name equals the zero-terminated string
; at FolderWork (case-insensitive), or 0xFF. Clobbers BC, DE, HL.
FolderFind:
    LD B,0
FolderFindNext:
    LD A,B
    CALL FolderNameOf
    LD DE,FolderWork
FolderFindCompare:
    LD A,(DE)
    CALL FolderUpper
    LD C,A
    LD A,(HL)
    CALL FolderUpper
    CP C
    JR NZ,FolderFindMiss
    OR A
    JR Z,FolderFindHit
    INC HL
    INC DE
    JR FolderFindCompare
FolderFindMiss:
    INC B
    LD A,B
    CP 16
    JR C,FolderFindNext
    LD A,0xFF
    RET
FolderFindHit:
    LD A,B
    RET

; FolderResolve: build in FolderWork the absolute name the argument at HL
; names, and A = its user area or 0xFF. The argument ends at a blank or 0.
; "/" and "/x" are absolute, ".." is the parent, anything else is relative
; to the current folder. HL is left after the argument. Clobbers BC, DE.
FolderResolve:
    LD DE,FolderWork
    LD A,(HL)
    CP '/'
    JR Z,FolderResolveCopy
    CP '.'
    JR NZ,FolderResolveRelative
    INC HL
    LD A,(HL)
    CP '.'
    JR NZ,FolderResolveBad
    INC HL
    PUSH HL
    CALL FolderCurrent
    CALL FolderNameOf
    LD DE,FolderWork
    CALL FolderCopyName
    ; Cut at the last "/"; when that is the root's own "/", keep it.
    LD HL,FolderWork
    LD DE,FolderWork
FolderParentScan:
    LD A,(HL)
    OR A
    JR Z,FolderParentCut
    CP '/'
    JR NZ,FolderParentNext
    LD D,H
    LD E,L
FolderParentNext:
    INC HL
    JR FolderParentScan
FolderParentCut:
    LD HL,FolderWork
    OR A
    SBC HL,DE
    JR NZ,FolderParentCutHere
    INC DE
FolderParentCutHere:
    XOR A
    LD (DE),A
    POP HL
    JR FolderFind
FolderResolveRelative:
    PUSH HL
    CALL FolderCurrent
    CALL FolderNameOf
    LD DE,FolderWork
    CALL FolderCopyName
    ; Append "/" unless the current folder is the root "/".
    LD A,(FolderWork+1)
    OR A
    JR Z,FolderResolveTail
    LD A,'/'
    LD (DE),A
    INC DE
FolderResolveTail:
    POP HL
FolderResolveCopy:
    LD B,15
FolderResolveCopyLoop:
    LD A,(HL)
    OR A
    JR Z,FolderResolveEnd
    CP ' '
    JR Z,FolderResolveEnd
    LD (DE),A
    INC HL
    INC DE
    DJNZ FolderResolveCopyLoop
FolderResolveBad:
    LD A,0xFF
    RET
FolderResolveEnd:
    XOR A
    LD (DE),A
    PUSH HL
    CALL FolderFind
    POP HL
    RET

; FolderCopyName: copy the zero-terminated name at HL to DE; DE is left on the
; terminator. Clobbers A, HL.
FolderCopyName:
    LD A,(HL)
    LD (DE),A
    OR A
    RET Z
    INC HL
    INC DE
    JR FolderCopyName

; FolderCd: "CD", "CD /x", "CD x", "CD .." and "CD /". HL = the rest of the
; line. With no argument it prints the current folder. A name that is not in
; the map prints "?". Clobbers everything.
FolderCd:
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,FolderCdTo
    CALL FolderPrintCurrent
    JP FolderNewLine
FolderCdTo:
    CALL FolderResolve
    CP 0xFF
    JP Z,CcpError
    LD E,A
    JP FolderSetUser

; FolderNewLine: CR LF. Clobbers A, BC, DE.
FolderNewLine:
    LD E,13
    LD C,2
    CALL 5
    LD E,10
    LD C,2
    JP 5

; FolderDirPrefix: before DIR. "DIR /x" (an argument starting with "/")
; switches to that folder for this listing only (restored at the next
; prompt) and leaves HL at the rest; then the folders directly under the
; listed folder are printed, each with a trailing "/". HL = the rest of the
; line, preserved for the stock listing. Clobbers A, BC, DE.
FolderDirPrefix:
    CALL CcpSkipSpaces
    LD A,(HL)
    CP '/'
    JR NZ,FolderDirChildren
    PUSH HL
    CALL FolderResolve
    POP DE
    CP 0xFF
    JP Z,CcpError
    PUSH HL
    PUSH AF
    CALL FolderRemember
    POP AF
    LD E,A
    CALL FolderSetUser
    POP HL
    CALL CcpSkipSpaces
FolderDirChildren:
IF FolderV2
; Like ls, a pattern or a drive lists only matching files; folders show when
; nothing follows (or only "/folder").
    LD A,(HL)
    OR A
    JR Z,FolderDirChildrenAll
    XOR A
    LD (FolderDirShown),A
    RET
FolderDirChildrenAll:
ENDIF
    PUSH HL
    CALL FolderCurrent
    LD (FolderListed),A
    LD B,0
    LD C,0
FolderDirNext:
    PUSH BC
    LD A,B
    CALL FolderChildPart
    JR NC,FolderDirSkip
    ; A placeholder name (u6 to u15, as the defaults give user areas without
    ; one) shows only when its user area holds a file.
    LD A,(HL)
    CP 'u'
    JR NZ,FolderDirShow
    INC HL
    LD A,(HL)
    DEC HL
    SUB '0'
    CP 10
    JR NC,FolderDirShow
    POP BC
    PUSH BC
    PUSH HL
    CALL FolderHasFiles
    POP HL
    JR Z,FolderDirSkip
FolderDirShow:
    ; HL = the part after the parent's "/": print it and a "/" (v2: into the
    ; ls listing, folders.ls.inc).
IF FolderV2
    CALL LsAddFolder
ELSE
    CALL FolderPrintString
    LD E,'/'
    LD C,2
    CALL 5
    LD E,' '
    LD C,2
    CALL 5
    LD E,' '
    LD C,2
    CALL 5
ENDIF
    POP BC
    LD C,1
    PUSH BC
FolderDirSkip:
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,FolderDirNext
    LD A,C
    LD (FolderDirShown),A
IF FolderV2 == 0
    OR A
    CALL NZ,FolderNewLine
ENDIF
    POP HL
    RET

; FolderHasFiles: NZ when user area B of the current drive holds a file (BDOS
; 17 over ????????.??? in that user area); then back in the listed folder.
; Clobbers everything.
FolderHasFiles:
    LD E,B
    CALL FolderSetUser
    LD HL,CcpArgumentFcb
    LD (HL),0
    INC HL
    LD B,12
FolderHasFilesMask:
    LD (HL),'?'
    INC HL
    DJNZ FolderHasFilesMask
    LD DE,CcpArgumentFcb
    LD C,17
    CALL 5
    INC A
    PUSH AF
    LD A,(FolderListed)
    LD E,A
    CALL FolderSetUser
    POP AF
    RET

; FolderChildPart: carry set and HL = the last part of folder A's name when
; folder A sits directly under the listed folder (FolderListed); carry clear
; otherwise. A folder is never its own child, and an unnamed slot is no one's.
; Clobbers A, DE.
FolderChildPart:
    LD D,A
    LD A,(FolderListed)
    CP D
    JR Z,FolderNotChild
    LD A,D
    CALL FolderNameOf
    LD A,(HL)
    OR A
    JR Z,FolderNotChild
    PUSH HL
    LD A,(FolderListed)
    CALL FolderNameOf
    EX DE,HL
    POP HL
    ; DE = parent name, HL = candidate. The root "/" is a prefix of every name.
    INC DE
    LD A,(DE)
    OR A
    JR Z,FolderChildRoot
    DEC DE
FolderChildPrefix:
    LD A,(DE)
    OR A
    JR Z,FolderChildSlash
    CALL FolderUpper
    LD C,A
    LD A,(HL)
    CALL FolderUpper
    CP C
    JR NZ,FolderNotChild
    INC HL
    INC DE
    JR FolderChildPrefix
FolderChildSlash:
    LD A,(HL)
    CP '/'
    JR NZ,FolderNotChild
FolderChildRoot:
    INC HL
    LD A,(HL)
    OR A
    JR Z,FolderNotChild
    ; Direct child only: no further "/" in the rest.
    PUSH HL
FolderChildScan:
    LD A,(HL)
    OR A
    JR Z,FolderChildYes
    CP '/'
    JR Z,FolderChildDeeper
    INC HL
    JR FolderChildScan
FolderChildDeeper:
    POP HL
FolderNotChild:
    OR A
    RET
FolderChildYes:
    POP HL
    SCF
    RET

; FolderPathOpen: the command FCB did not open in the current folder. Try
; each folder on FolderPath (skipping the current one) with BDOS 15; on a
; hit A <> 0xFF and the user area stays switched there for loading (the
; launch switches back before starting the program). On a miss A = 0xFF and
; the user area is restored at the next prompt. A file the BDOS user-0
; fallback opened from / (f8' set) is not that folder's: it is closed and the
; path goes on, so / answers in its own place on the path. Clobbers everything.
FolderPathOpen:
    CALL FolderRemember
    LD HL,FolderPath
FolderPathNext:
    LD A,(HL)
    CP 0xFF
    JR Z,FolderSystemOpen
    INC HL
    PUSH HL
    LD B,A
    LD A,(FolderSaved)
    CP B
    JR Z,FolderPathSkip
    LD E,B
    CALL FolderSetUser
    CALL FolderReopen
    LD DE,CcpCommandFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,FolderPathSkip
    LD A,(CcpCommandFcb+8)
    RLCA
    JR NC,FolderPathHit
    LD DE,CcpCommandFcb
    LD C,16
    CALL 5
FolderPathSkip:
    POP HL
    JR FolderPathNext
FolderPathHit:
    POP HL
    RET

; FolderSystemOpen: the command is in no folder of this drive's path. C: is
; the system's drive: its path (FOLDERS.CFG in C:'s user 0, or the default
; path) is tried too, so what is in C:/bin and C:/sbin runs from any drive.
; On a hit the command FCB names C: and A <> 0xFF, as FolderPathOpen leaves
; it; on a miss the FCB names no drive again and A = 0xFF. On C: itself there
; is nothing more to try. Clobbers everything.
FolderSystemOpen:
    LD C,25
    CALL 5
    CP 2
    LD A,0xFF
    RET Z
    LD A,3
    CALL FolderCfgOpen
    LD HL,FolderDefaultPath
    INC A
    JR Z,FolderSystemHave
    CALL FolderLoadRecord
    CALL Z,FolderCfgIsOne
    JR Z,FolderSystemHave
    LD HL,FolderDefaultPath
FolderSystemHave:
    LD DE,FolderLoadPath
    LD BC,FolderPathLen
    LDIR
    LD A,3
    LD (CcpCommandFcb),A
    LD HL,FolderLoadPath
FolderSystemNext:
    LD A,(HL)
    INC A
    JR Z,FolderSystemMiss
    DEC A
    INC HL
    PUSH HL
    LD E,A
    CALL FolderSetUser
    CALL FolderReopen
    LD DE,CcpCommandFcb
    LD C,15
    CALL 5
    POP HL
    INC A
    JR Z,FolderSystemNext
    LD A,(CcpCommandFcb+8)
    RLCA
    SBC A,A               ; 0 for a file of that folder, 0xFF for one / lent
    RET Z
    PUSH HL
    LD DE,CcpCommandFcb
    LD C,16
    CALL 5
    POP HL
    JR FolderSystemNext
FolderSystemMiss:
    LD (CcpCommandFcb),A
    DEC A
    RET

; FolderCfgOpen: open FOLDERS.CFG in user 0 of drive A (0 = the current
; one, 3 = C:) with CcpArgumentFcb, records to 0x0080. A = 0xFF when it is
; not there. Clobbers everything.
FolderCfgOpen:
    PUSH AF
    LD E,0
    CALL FolderSetUser
    LD HL,FolderCfgName
    LD DE,CcpArgumentFcb
    LD BC,12
    LDIR
    LD H,D
    LD L,E
    LD B,24
FolderCfgClear:
    LD (HL),0
    INC HL
    DJNZ FolderCfgClear
    POP AF
    LD (CcpArgumentFcb),A
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,CcpArgumentFcb
    LD C,15
    JP 5

; FolderCfgIsOne: Z when the record at 0x0080 begins a FOLDERS.CFG of this
; version; HL is then at its path. Clobbers A, B, DE.
FolderCfgIsOne:
    LD HL,0x0080
    LD DE,FolderCfgMagic
    LD B,8
FolderCfgMagicNext:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC HL
    INC DE
    DJNZ FolderCfgMagicNext
    RET

; FolderReopen: make the command FCB ready to open from scratch: extent, S1,
; S2, record count and current record cleared. Clobbers A.
FolderReopen:
    XOR A
    LD (CcpCommandFcb+12),A
    LD (CcpCommandFcb+13),A
    LD (CcpCommandFcb+14),A
    LD (CcpCommandFcb+15),A
    LD (CcpCommandFcb+32),A
    RET

; FolderPublish: page zero's 0x0004 = user * 16 + drive, as the stock CCP keeps
; it. The warm-boot step (FolderWarm) carries it across a C: warm boot.
; Clobbers A, BC, DE.
FolderPublish:
    CALL FolderCurrent
    RLCA
    RLCA
    RLCA
    RLCA
    PUSH AF
    LD C,25
    CALL 5
    POP BC
    OR B
    LD (4),A
IF FolderCpm3
; CP/M 3.9: the SCB's CCP drive and user as well, which the shell takes back
; at the warm boot after a program (cpm39.ccp.inc), as CP/M 3's CCP does.
    LD E,A
    AND 0x0F
    LD (FolderScbDrive+2),A
    LD A,E
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD (FolderScbDrive+3),A
    LD DE,FolderScbDrive
    LD C,49
    CALL 5
; And the CCP's flags that it is at its prompt (cpm39.ccp.inc), which GET's,
; PUT's and SUBMIT's RSXs read.
    CALL Cpm3CcpActive
    LD A,(4)
ENDIF
    RET
IF FolderCpm3
FolderScbDrive: DB 0x13,0xFE,0,0  ; BDOS 49: the word ccpdrv, ccpusr
ENDIF

; FolderLoadMap: the map and path of the current drive. FOLDERS.CFG in user 0
; of that drive replaces the defaults; a drive without one, or with a file
; that is not a FOLDERS.CFG of this version, keeps the defaults. Read once per
; drive until the next boot or warm boot (FolderLoaded = the drive read, 0xFF
; = none). Clobbers everything.
FolderLoadMap:
    LD C,25
    CALL 5
    LD HL,FolderLoaded
    CP (HL)
    RET Z
    LD (HL),A
    CALL FolderDefaults
    CALL FolderCurrent
    LD (FolderLoadUser),A
    XOR A
    CALL FolderCfgOpen
    CP 0xFF
    JR Z,FolderLoadDone
; Record 0: "FOLDCFG", the version, then the path.
    CALL FolderLoadRecord
    JR NZ,FolderLoadBad
    CALL FolderCfgIsOne
    JR NZ,FolderLoadBad
    LD DE,FolderLoadPath
    LD BC,FolderPathLen
    LDIR
; Records 1 and 2: the map.
    CALL FolderLoadRecord
    JR NZ,FolderLoadBad
    LD HL,0x0080
    LD DE,FolderMap
    LD BC,128
    LDIR
    CALL FolderLoadRecord
    JR NZ,FolderLoadBad
    LD HL,0x0080
    LD DE,FolderMap+128
    LD BC,128
    LDIR
    LD HL,FolderLoadPath
    LD DE,FolderPath
    LD BC,FolderPathLen
    LDIR
    JR FolderLoadClose
FolderLoadBad:
    CALL FolderDefaults
FolderLoadClose:
    LD DE,CcpArgumentFcb
    LD C,16
    CALL 5
FolderLoadDone:
    LD A,(FolderLoadUser)
    LD E,A
    JP FolderSetUser

; FolderLoadRecord: the next record of FOLDERS.CFG into 0x0080 (BDOS 20).
; Z when it was read. Clobbers everything.
FolderLoadRecord:
    LD DE,CcpArgumentFcb
    LD C,20
    CALL 5
    OR A
    RET

; FolderDefaults: the default map and path: /, /bin, /etc, /src, /opt and
; /sbin, then /u6 to /u15; the path /bin, /sbin, /opt, /. Clobbers all.
FolderDefaults:
    LD HL,FolderMap
    LD DE,FolderMap+1
    LD BC,FolderMapLen-1
    LD (HL),0
    LDIR
    LD HL,FolderDefaultNames
    LD DE,FolderMap
    LD C,6
FolderDefaultsName:
    PUSH DE
FolderDefaultsChar:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JR NZ,FolderDefaultsChar
    POP DE
    LD A,E
    ADD A,16
    LD E,A
    JR NC,FolderDefaultsNext
    INC D
FolderDefaultsNext:
    DEC C
    JR NZ,FolderDefaultsName
    LD B,6
FolderDefaultsUnnamed:
    LD A,B
    CALL FolderNameOf
    LD (HL),'/'
    INC HL
    LD (HL),'u'
    INC HL
    LD A,B
    CP 10
    JR C,FolderDefaultsDigit
    LD (HL),'1'
    INC HL
    SUB 10
FolderDefaultsDigit:
    ADD A,'0'
    LD (HL),A
    INC B
    LD A,B
    CP 16
    JR C,FolderDefaultsUnnamed
    LD HL,FolderDefaultPath
    LD DE,FolderPath
    LD BC,FolderPathLen
    LDIR
    RET

; FolderBatchLine: the next line of a SUBMIT batch into CcpInput, echoed;
; Z when there is one. The batch is $$$.SUB where SUBMIT (or a program such
; as FMMAIN) made it: FolderSubAt = user * 16 + drive. Its last record is the
; next line; the record is cut off the file, as the stock CCP does, and an
; empty batch, an error or a key pressed deletes it. NZ, and FolderSubAt =
; 0xFF, without a batch. Clobbers everything.
FolderBatchLine:
IF FolderCpm3
; CP/M 3.9: a command chained by BDOS 47 (cpm39.ccp.inc), once; else a batch.
    CALL Cpm3NextLine
    RET Z
ENDIF
    LD A,(FolderSubAt)
    CP 0xFF
    JR NZ,FolderBatchOpen
    OR A
    RET
FolderBatchOpen:
    PUSH AF
    CALL FolderRemember
    POP AF
    PUSH AF
    AND 0x0F
    INC A
    LD HL,CcpArgumentFcb
    LD (HL),A
    INC HL
    EX DE,HL
    LD HL,FolderBatchName
    LD BC,11
    LDIR
    EX DE,HL
    LD B,24
FolderBatchClear:
    LD (HL),0
    INC HL
    DJNZ FolderBatchClear
    POP AF
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD E,A
    CALL FolderSetUser
    LD DE,CcpArgumentFcb
    LD C,15
    CALL 5
    INC A
    JR Z,FolderBatchEnd
    LD A,(CcpArgumentFcb+15)
    DEC A
    JP M,FolderBatchEnd
IF FolderCpm3
; CP/M 3 refuses to close an FCB changed by hand (its checksum), so the record
; is cut the way its own CCP does it: read at random, then the file truncated
; before it (BDOS 99); a batch of one line is deleted, and its line still runs.
    LD (CcpArgumentFcb+33),A
    LD DE,CcpArgumentFcb
    LD C,33
    CALL 5
    OR A
    JR NZ,FolderBatchEnd
    LD HL,CcpArgumentFcb+33
    DEC (HL)
    LD DE,CcpArgumentFcb
    LD C,99
    JP P,FolderBatchCut
    LD C,19
FolderBatchCut:
    CALL 5
    INC A
    JR Z,FolderBatchEnd
ELSE
    LD (CcpArgumentFcb+32),A
    LD DE,CcpArgumentFcb
    LD C,20
    CALL 5
    OR A
    JR NZ,FolderBatchEnd
    LD HL,CcpArgumentFcb+14
    LD (HL),0
    INC HL
    DEC (HL)
    LD DE,CcpArgumentFcb
    LD C,16
    CALL 5
    INC A
    JR Z,FolderBatchEnd
ENDIF
; A key pressed stops the batch.
    LD C,11
    CALL 5
    OR A
    JR Z,FolderBatchRun
    LD C,1
    CALL 5
FolderBatchEnd:
    LD DE,CcpArgumentFcb
    LD C,19
    CALL 5
    CALL FolderRestore
    LD A,0xFF
    LD (FolderSubAt),A
    OR A
    RET
; The record: its length, then the text. Echo it.
FolderBatchRun:
    CALL FolderRestore
    LD HL,0x0080
    LD DE,CcpInput+1
    LD BC,128
    LDIR
    LD HL,CcpInput+1
    LD A,(HL)
    CP 127
    JR C,FolderBatchLength
    LD (HL),126
FolderBatchLength:
    LD B,(HL)
    INC B
    JR FolderBatchEchoNext
FolderBatchEcho:
    INC HL
    PUSH BC
    PUSH HL
    LD E,(HL)
    LD C,2
    CALL 5
    POP HL
    POP BC
FolderBatchEchoNext:
    DJNZ FolderBatchEcho
    XOR A
    RET

; FolderRunHere: before starting a loaded program, return to the folder the
; command was typed in, so the program runs where the user is. Clobbers A, BC, DE.
FolderRunHere:
    LD C,121                      ; LoadFunction: the program is at 0100h (X4's glue, BDOS.SYS)
    CALL 5
    JP FolderRestore

FolderSaved: DB 0xFF
FolderListed: DB 0
FolderDirShown: DB 0
FolderWork: DEFS 18,0
FolderLoaded: DB 0xFF
FolderLoadUser: DB 0
FolderLoadPath: DEFS FolderPathLen,0
FolderCfgName: DB 0,"FOLDERS CFG"
FolderCfgMagic: DB "FOLDCFG",FolderCfgVersion
FolderBatchName: DB "$$$     SUB"
