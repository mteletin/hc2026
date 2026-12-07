; ===========================================================================
; cpnet.ccp-com.inc -- load and start a .COM program
;
; What it is:  CcpLaunch, the CCP's program loader: it opens name.COM on the
;              named or current drive (local or network alike: it only uses
;              the BDOS), reads it record by record to 0x0100 up to the CCP's
;              own base, refuses a file that would not fit or is empty,
;              publishes the command tail and the two default FCBs the way
;              CP/M programs expect, and jumps to 0x0100.
; Builds:      included by cpnet.ccp.asm (CCP.SPR, built by
;              tools/CpNetSprBuilder).
; Runs on:     extended HC2000 on CP/M 2.2 with CP/NET installed, inside the
;              CCP; an include with no ORG of its own.
; Interface:   CcpLaunch: HL = the rest of the line after the command word,
;              CcpCommandFcb = the parsed word. Never returns: it starts the
;              program or goes to CcpError. BDOS: 15 open file, 26 set DMA
;              address, 20 read sequential, 16 close file. Writes page zero:
;              0x005C FCB 1 (36 bytes), 0x006C FCB 2 (16 bytes), 0x0080 tail
;              length, 0x0081 tail text and a CR.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.ccp-com.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Load a command into 0100..CcpBase, preserving the resident CCP until entry.
; The CCP is then available as transient workspace and a return warm-boots.
CcpLaunch:
    LD (CcpCommandTail),HL
; No wildcard may be in the name. The type must be blank (then COM is
; filled in) or exactly COM.
    LD HL,CcpCommandFcb+1
    LD B,8
CcpLaunchName:
    LD A,(HL)
    CP '?'
    JP Z,CcpError
    INC HL
    DJNZ CcpLaunchName
    LD A,(HL)
    CP ' '
    JR NZ,CcpLaunchType
    INC HL
    LD A,(HL)
    CP ' '
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    CP ' '
    JP NZ,CcpError
    LD HL,CcpCommandFcb+9
    LD (HL),'C'
    INC HL
    LD (HL),'O'
    INC HL
    LD (HL),'M'
    JR CcpLaunchOpen
CcpLaunchType:
    CP 'C'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    CP 'O'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    CP 'M'
    JP NZ,CcpError
; BDOS 15 (open file); a missing file prints "?".
CcpLaunchOpen:
    LD DE,CcpCommandFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,CcpLaunchPath
; Opened here. If the BDOS user-0 fallback opened it from / (folders.bdos.inc
; marks the FCB f8'), the search path still goes first, so its order holds;
; / answers only when no path folder has the command.
    LD A,(CcpCommandFcb+8)
    RLCA
    JR NC,CcpLaunchFound
    LD A,(CcpCommandFcb)
    OR A
    JR NZ,CcpLaunchFound
    LD DE,CcpCommandFcb
    LD C,16
    CALL 5
    CALL FolderPathOpen
    CP 0xFF
    JR NZ,CcpLaunchFound
    CALL FolderRestore
    CALL FolderReopen
    LD DE,CcpCommandFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR NZ,CcpLaunchFound
    JP CcpNotFound
; Not in the current folder: with no drive named, try the search path
; (folders.ccp-folders.inc); the user area stays on the folder it was found in
; until the program starts.
CcpLaunchPath:
    LD A,(CcpCommandFcb)
    OR A
    JP NZ,CcpNotFound
    CALL FolderPathOpen
    CP 0xFF
    JP Z,CcpNotFound
CcpLaunchFound:
IF FolderCpm3
; CP/M 3.9 (hc2000-cpm39): DRI's loader loads it, as CP/M 3's CCP has it do
; (BDOS 59, Cpm3Launch in cpm39.ccp.inc), with the arguments published and
; the person's folder back first.
    LD DE,0x0080
    LD C,26
    CALL 5
    CALL CcpPrepareArguments
    CALL FolderRestore
    LD DE,CcpCommandFcb
    JP Cpm3Launch
ELSE
; Load from 0x0100. CcpLoadRecords notes that at least one record arrived.
    LD HL,0x0100
    LD (CcpLoadPointer),HL
    XOR A
    LD (CcpLoadRecords),A
; CcpLoadNext: while the next 128 bytes still end at or below CcpBase,
; read the record straight there (BDOS 26, then BDOS 20).
CcpLoadNext:
    LD HL,(CcpLoadPointer)
    LD DE,128
    ADD HL,DE
    JR C,CcpLoadOverflow
    LD DE,CcpBase
    OR A
    SBC HL,DE
    JR C,CcpLoadRecord
    JR Z,CcpLoadRecord
; CcpLoadOverflow: the program area is full. Read one more record into
; 0x0080 as a probe: end of file means the program fitted exactly;
; anything else (more data, or an error) means refuse.
CcpLoadOverflow:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,CcpCommandFcb
    LD C,20
    CALL 5
    CP 1
    JR Z,CcpLoadEnd
    JR CcpLoadFail
; BDOS 20 result: A = 0 record read, 1 = end of file, other = error.
CcpLoadRecord:
    LD DE,(CcpLoadPointer)
    LD C,26
    CALL 5
    LD DE,CcpCommandFcb
    LD C,20
    CALL 5
    OR A
    JR Z,CcpLoadAdvance
    CP 1
    JR Z,CcpLoadEnd
    JR CcpLoadFail
CcpLoadAdvance:
    LD A,1
    LD (CcpLoadRecords),A
    LD HL,(CcpLoadPointer)
    LD DE,128
    ADD HL,DE
    LD (CcpLoadPointer),HL
    JR CcpLoadNext
; CcpLoadEnd: refuse an empty file; close it (BDOS 16; if the close fails,
; it is not closed again), restore the default DMA 0x0080, publish the
; arguments.
CcpLoadEnd:
    LD A,(CcpLoadRecords)
    OR A
    JR Z,CcpLoadFail
    LD DE,CcpCommandFcb
    LD C,16
    CALL 5
    CP 0xFF
    JR Z,CcpLoadResetError
    LD DE,0x0080
    LD C,26
    CALL 5
    CALL CcpPrepareArguments
    CALL FolderRunHere
; Start the program with SP = the address in 0x0006 (the BDOS entry, here
; the requester's base right above the CCP) and 0x0000 pushed, so a final
; RET warm-boots. The stack grows down into the CCP's own pages, which the
; program may overwrite: the warm boot reloads the CCP.
    LD HL,(6)
    LD SP,HL
    LD HL,0
    PUSH HL
    JP 0x0100
; CcpLoadFail: close the file, restore the default DMA, report "?".
CcpLoadFail:
    LD DE,CcpCommandFcb
    LD C,16
    CALL 5
CcpLoadResetError:
    LD DE,0x0080
    LD C,26
    CALL 5
    JP CcpError
ENDIF

; CcpNotFound: no folder searched has the command. Print its name and "?",
; as the stock CCP does ("NAME?"). On the full workstation a NAME.SZ in this
; folder is a side process first: the line runs as PROC RUN and the rest
; (hc2000-side-processes, PROC.COM).
CcpNotFound:
IF FolderV2
    CALL AliasFcbClear            ; a fresh FCB, in the one ALIASES was read with
    LD HL,CcpCommandFcb+1         ; NAME.SZ, its name's bits as typed
    LD DE,AliasFcb+1
    LD B,8
CcpSzName:
    LD A,(HL)
    AND 0x7F
    LD (DE),A
    INC HL
    INC DE
    DJNZ CcpSzName
    EX DE,HL
    LD (HL),'S'                   ; the type
    INC HL
    LD (HL),'Z'
    INC HL
    LD (HL),' '
IF FolderCpm3
; CP/M 3.9: no BDOS filter opens in a given user (FCB byte 13): the person's
; folder is selected again first.
    CALL FolderRestore
ELSE
    LD A,(0x0004)                 ; in the person's folder: 0x40 + its user (page zero's high half)
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    OR 0x40
    LD (AliasFcb+13),A
ENDIF
    LD DE,AliasFcb
    LD C,15
    CALL 5
    INC A
    JR Z,CcpNotFoundSay           ; (open to read: no close needed)
    CALL AliasRunLine
    LD SP,CcpStackTop
    JP CcpJobRun
CcpNotFoundSay:
ENDIF
    LD HL,CcpCommandFcb+1
    LD B,8
CcpNotFoundName:
    LD A,(HL)
    CP ' '
    JP Z,CcpError
    PUSH BC
    PUSH HL
    LD E,A
    LD C,2
    CALL 5
    POP HL
    POP BC
    INC HL
    DJNZ CcpNotFoundName
    JP CcpError

; Publish the standard command tail and first two default FCBs after the
; loader's overflow probe, which is allowed to use the default DMA buffer.
; Tail: the text after the command word (with its leading blank), upper
; cased, at 0x0081; its length at 0x0080; then a CR after the last
; character (not counted; on CP/M 3.9 a 0, as CP/M 3's CCP ends it).
CcpPrepareArguments:
    LD HL,(CcpCommandTail)
    LD DE,0x0081
    LD B,0
CcpTailCopy:
    LD A,(HL)
    OR A
    JR Z,CcpTailEnd
    CALL CcpUpper
    LD (DE),A
    INC DE
    INC HL
    INC B
    JR CcpTailCopy
CcpTailEnd:
IF FolderCpm3
; CP/M 3's CCP ends the tail with a 0, which CP/M 3's own programs (DEVICE,
; DIR, SUBMIT, ...) parse up to.
    XOR A
ELSE
    LD A,13
ENDIF
    LD (DE),A
    LD A,B
    LD (0x0080),A
; FCB 1 at 0x005C (36 bytes): the first word of the tail, copied even when
; it is not a valid name. FCB 2 at 0x006C (16 bytes): the next word.
    LD HL,(CcpCommandTail)
    CALL CcpSkipSpaces
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
; Note: the JR NZ below tests the flags CcpParseFcb returned, not A. Its
; refusal for an empty name (a bare "d:") comes back with Z set, so the
; following word still goes into FCB 2; a refusal with NZ parses the empty
; string instead, leaving FCB 2 blank.
    PUSH AF
    PUSH HL
    LD HL,CcpArgumentFcb
    LD DE,0x005C
    LD BC,36
    LDIR
    POP HL
    POP AF
    JR NZ,CcpSecondEmpty
    CALL CcpSkipSpaces
    JR CcpSecondParse
CcpSecondEmpty:
    LD HL,CcpEmpty
CcpSecondParse:
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    LD HL,CcpArgumentFcb
    LD DE,0x006C
    LD BC,16
    LDIR
    RET
; Loader state; CcpArgumentFcb is also the DIR and TYPE FCB.
CcpCommandTail: DW 0
CcpLoadPointer: DW 0
CcpLoadRecords: DB 0
CcpEmpty: DB 0
CcpArgumentFcb: DEFS 36,0
