; ===========================================================================
; folders.shell.inc -- the body of the folder shell (SHELL.SYS)
;
; What it is:  the folder CCP and, from FolderTop, the part that stays: the
;              header, the BDOS filter and the warm-boot step
;              (hc2000-cpm-user-folders). folders.resident.asm builds it for
;              the C:-boot machine, ../workstation/ws.shell.asm for the full
;              workstation; each sets the place (FolderLoad, FolderTop,
;              FolderLimit) and includes folders.layout.inc first.
; Builds:      no bytes of its own outside those programs.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG FolderLoad
; The CCP part. Programs load up to CcpBase.
CcpBase:
IF FolderV2
INCLUDE "folders.ls.inc"
INCLUDE "folders.alias.inc"
INCLUDE "folders.pipe.inc"
INCLUDE "../v2/vga.inc"
INCLUDE "folders.mode.inc"
ENDIF
; CcpEnter: from the boot hook, with C = user * 16 + drive as page zero's
; 0x0004 holds them. Reset the disks (BDOS 13), then the folder and drive
; the person was in. The map of the drive is read at the first prompt.
CcpEnter:
    LD SP,CcpStackTop
    PUSH BC
    CALL FolderDefaults
    LD A,0xFF
    LD (FolderLoaded),A
    LD (FolderSaved),A
    LD C,13
    CALL 5
IF FolderV2
; The person's own aliases, from C:'s /etc (folders.alias.inc).
    CALL AliasLoad
ENDIF
    POP BC
    PUSH BC
    LD A,C
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD E,A
    LD C,32
    CALL 5
    POP BC
    LD A,C
    AND 0x0F
    LD E,A
    LD C,14
    CALL 5
; A SUBMIT batch the warm boot kept (FolderWarm), else one SUBMIT may have
; just left here: the first prompt looks for it (FolderBatchLine).
    CALL FolderPublish
IF FolderCpm3
; CP/M 3.9: nothing stays across the warm boot, so the batch a program may
; have just left is looked for here (TPE's run, FMMAIN's), as after a program
; on 2.9.
    LD A,(4)
    LD (FolderSubAt),A
ELSE
    LD HL,(FolderBatchStash)
    LD A,L
    CPL
    CP H
    LD A,L
    JR NZ,CcpEnterHere
    CP 0xFF
    JR NZ,CcpEnterBatch
CcpEnterHere:
    LD A,(4)
CcpEnterBatch:
    LD (FolderSubAt),A
    LD HL,0
    LD (FolderBatchStash),HL
ENDIF
; A fresh line for the first prompt, as the stock CCP gives after a program;
; not into a capture (folders.pipe.inc), whose command started on one.
IF FolderV2
    LD E,PipeModeQuery
    CALL PipeCall
    RRCA                      ; bit 0: capturing (CP/M 2.9's mode 3 too)
    CALL NC,FolderNewLine
ELSE
    CALL FolderNewLine
ENDIF
CcpStart:
; CcpPrompt: put back a folder a lookup switched to, keep page zero's 0x0004
; and the drive's map current, print "d:/folder>" (BDOS 25 = current disk
; 0-15, BDOS 2 = console output) and read a line (BDOS 10, up to 126
; characters). Terminate it with a 0 and skip leading blanks; an empty line
; prompts again.
CcpPrompt:
    LD SP,CcpStackTop
    CALL FolderRestore
    CALL FolderPublish
    CALL FolderLoadMap
IF FolderV2
; What the last command left in a pipe: written to its file, or fed to the
; pipe's second command, which then runs from CcpLineRead.
    CALL PipeAfter
ENDIF
    LD C,25
    CALL 5
    ADD A,'A'
    LD E,A
    LD C,2
    CALL 5
    LD E,':'
    LD C,2
    CALL 5
    CALL FolderPrintCurrent
    LD E,'>'
    LD C,2
    CALL 5
; A line of a SUBMIT batch, or one typed (BDOS 10).
    CALL FolderBatchLine
    JR Z,CcpLineRead
    LD DE,CcpInput
    LD C,10
    CALL 5
CcpLineRead:
; The BDOS echoed only the carriage return: start the output on a new line.
    CALL FolderNewLine
    LD A,(CcpInput+1)
    LD E,A
    LD D,0
    LD HL,CcpInput+2
    ADD HL,DE
    LD (HL),0
    LD HL,CcpInput+2
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR Z,CcpPrompt
IF FolderV2
; CP/M 2.9: the line is the job (folders.pipe.inc): its commands come back one
; by one, each set up with its own redirection, and run from here.
    JP PipeLine
CcpJobRun:
; An alias's command is rewritten before it runs (folders.alias.inc).
    CALL AliasExpand
; It leaves A changed: the drive test below reads the line's first character in A.
    LD A,(HL)
ENDIF
; "d:" alone (A-P, a colon, then only blanks) selects that drive with BDOS
; 14; a 0xFF result prints "?".
    PUSH HL
    CALL CcpUpper
    CP 'A'
    JR C,CcpNotDrive
    CP 'Q'
    JR NC,CcpNotDrive
    SUB 'A'
    LD D,A
    INC HL
    LD A,(HL)
    CP ':'
    JR NZ,CcpNotDrive
    INC HL
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,CcpNotDrive
    POP HL
    LD E,D
    LD C,14
    CALL 5
    CP 0xFF
    JP Z,CcpError
IF FolderV2
    JP CcpPrompt
ELSE
    JR CcpPrompt
ENDIF
; CcpNotDrive: parse the command word into CcpCommandFcb. With a drive
; prefix it can only be a program; without one, USER, DIR and TYPE are
; built in and anything else is a program (CcpLaunch). HL = the rest of
; the line, kept on the stack while the names are compared.
CcpNotDrive:
    POP HL
    LD DE,CcpCommandFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    LD A,(CcpCommandFcb)
    OR A
    JP NZ,CcpLaunch
    PUSH HL
    LD HL,CcpCommandFcb+1
    LD DE,CcpUserName
    CALL CcpMatchName
    JP Z,CcpUserCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpDirName
    CALL CcpMatchName
IF FolderCpm3
    JP Z,CcpDirCpm3
ELSE
    JP Z,CcpDirCommand
ENDIF
    LD HL,CcpCommandFcb+1
    LD DE,CcpTypeName
    CALL CcpMatchName
    JP Z,CcpTypeCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpCdName
    CALL CcpMatchName
    JP Z,CcpCdCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpEraName
    CALL CcpMatchName
    JP Z,CcpEraBuiltin
    LD HL,CcpCommandFcb+1
    LD DE,CcpRenName
    CALL CcpMatchName
    JP Z,CcpRenBuiltin
    LD HL,CcpCommandFcb+1
    LD DE,CcpSaveName
    CALL CcpMatchName
    JP Z,CcpSaveBuiltin
IF FolderV2
; Shell v2's own built-ins (folders.alias.inc).
    LD HL,CcpCommandFcb+1
    LD DE,CcpPwdName
    CALL CcpMatchName
    JP Z,CcpPwdCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpClearName
    CALL CcpMatchName
    JP Z,CcpClearCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpModeName
    CALL CcpMatchName
    JP Z,CcpModeCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpFontName
    CALL CcpMatchName
    JP Z,CcpFontCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpVerName
    CALL CcpMatchName
    JP Z,CcpVerCommand
ENDIF
    POP HL
    JP CcpLaunch
; CcpMatchName: compare the 11-byte name at HL with DE. Z (A = 0) when
; equal, NZ when not. Clobbers A, B, DE, HL.
CcpMatchName:
    LD B,11
CcpMatchNameLoop:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC HL
    INC DE
    DJNZ CcpMatchNameLoop
    XOR A
    RET
; CcpUserCommand: "USER n" with n = 0-15 in decimal, trailing blanks
; allowed. D = value so far, B = digits seen. Then BDOS 32 (set user code).
CcpUserCommand:
    POP HL
    CALL CcpSkipSpaces
    LD B,0
    LD D,0
CcpUserDigits:
    LD A,(HL)
    OR A
    JR Z,CcpUserDone
    CP ' '
    JR Z,CcpUserTrailing
    CP '0'
    JR C,CcpError
    CP '9'+1
    JR NC,CcpError
    SUB '0'
    LD E,A
; value = value * 10 + digit; a value of 2 or more cannot take another
; digit, and the result must stay below 16.
    LD A,D
    CP 2
    JR NC,CcpError
    ADD A,A
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,E
    CP 16
    JR NC,CcpError
    LD D,A
    INC B
    INC HL
    JR CcpUserDigits
CcpUserTrailing:
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,CcpError
CcpUserDone:
    LD A,B
    OR A
    JR Z,CcpError
    LD E,D
    LD C,32
    CALL 5
    JP CcpPrompt
CcpDirCommand:
    POP HL
IF FolderV2
    PUSH HL
    CALL LsReset
    POP HL
ENDIF
    CALL FolderDirPrefix
    JP CcpDirectory
; ERA, REN and SAVE (folders.ccp-builtins.inc): each returns to the prompt.
CcpEraBuiltin:
    POP HL
    CALL CcpEraCommand
    JP CcpPrompt
CcpRenBuiltin:
    POP HL
    CALL CcpRenCommand
    JP CcpPrompt
CcpSaveBuiltin:
    POP HL
    CALL CcpSaveCommand
    JP CcpPrompt
; CcpCdCommand: CD changes folder (the folder layer, folders.ccp-folders.inc).
CcpCdCommand:
    POP HL
    CALL FolderCd
    JP CcpPrompt
CcpTypeCommand:
    POP HL
    JP CcpTypeFile
; CcpError: print "?" and CR LF, back to the prompt. Every refusal ends
; here.
CcpError:
IF FolderV2
; CP/M 2.9: a command that ends here failed, for && (call 117).
    LD E,1
    LD C,StatusFunction
    CALL 5
ENDIF
    LD E,'?'
    LD C,2
    CALL 5
    LD E,13
    LD C,2
    CALL 5
    LD E,10
    LD C,2
    CALL 5
    JP CcpPrompt
IF FolderCpm3
; CcpDirCpm3 (CP/M 3.9): DIR with an option in brackets (DIR [FULL], DIR M:
; [SIZE]) is CP/M 3's own DIR, which C: keeps as LST.COM (a system file in
; user 0, so the BDOS finds it from every folder); the whole line goes to it.
; Plain DIR is the shell's listing. The rest of the line is on the stack.
CcpDirCpm3:
    POP HL
    PUSH HL
CcpDirScan:
    LD A,(HL)
    OR A
    JP Z,CcpDirCommand
    CP '['
    JR Z,CcpDirDri
    INC HL
    JR CcpDirScan
CcpDirDri:
    LD HL,CcpDriDir
    LD DE,CcpCommandFcb
    LD BC,12
    LDIR
    POP HL
    JP CcpLaunch
CcpDriDir: DB 3,"LST     COM"
ENDIF
; CcpSkipSpaces: advance HL over spaces and tabs; A = first other character.
CcpSkipSpaces:
    LD A,(HL)
    CP ' '
    JR Z,CcpSkipOne
    CP 9
    RET NZ
CcpSkipOne:
    INC HL
    JR CcpSkipSpaces
; The built-in names in FCB form: 8-byte name and 3-byte type, blank padded.
CcpUserName: DB "USER       "
CcpDirName: DB "DIR        "
CcpTypeName: DB "TYPE       "
CcpCdName: DB "CD         "
CcpEraName: DB "ERA        "
CcpRenName: DB "REN        "
CcpSaveName: DB "SAVE       "
; CcpCommandFcb: the parsed command word. CcpInput: the BDOS 10 buffer:
; maximum 126, count, then the text and room for the 0 terminator.
CcpCommandFcb: DEFS 36,0
CcpInput: DB 126,0
    DEFS 127,0
; Name parsing, program loading, and the DIR and TYPE built-ins.
INCLUDE "folders.ccp-fcb.inc"
INCLUDE "folders.ccp-com.inc"
INCLUDE "folders.ccp-read.inc"
INCLUDE "folders.ccp-folders.inc"
INCLUDE "folders.ccp-builtins.inc"
; The folder map and search path in use (FolderLoadMap fills them for the
; current drive): 16 names of 16 bytes, zero-terminated, "/" first; the path
; is user numbers, 0xFF-terminated. FolderDefaults writes the defaults for a
; drive without FOLDERS.CFG from the six names below; user areas 6 to 15 get
; /u6 to /u15.
IF FolderCpm3
; CP/M 3.9: outside the TPA, in its common stub (cpm39.layout.inc), where the
; FOLD header at (0x0006) names them while a program runs.
FolderMap EQU FolderMapAt
FolderPath EQU FolderPathAt
ELSE
FolderMap: DEFS FolderMapLen,0
FolderPath: DEFS FolderPathLen,0
ENDIF
FolderDefaultNames: DB "/",0,"/bin",0,"/etc",0,"/src",0,"/opt",0,"/sbin",0
FolderDefaultPath:
    DB 1,5,4,0,0xFF,0xFF,0xFF,0xFF
; Private stack; the CCP part ends here.
CcpStack: DEFS 128,0
CcpStackTop:
CcpEnd:
IF FolderCpm3
; CP/M 3.9 (hc2000-cpm39): the shell is CP/M 3's transient CCP and nothing of
; it stays. Its FOLD header is at the TPA's top (the cold start's tape area),
; the time limit's handler in the common stub; CP/M 3's BDOS finds files in
; user 0 itself, and the BOOT block loads the shell at every warm boot.
; CP/M 3's SUBMIT feeds BDOS 10 itself; a $$$.SUB a program leaves, as on
; CP/M 2.2, is read at the first prompt after it (FolderBatchLine).
FolderSubAt: DB 0xFF
ELSE
ASSERT CcpEnd <= FolderTop
    DEFS FolderTop-CcpEnd,0

; ------------------------------------------------------------------------
; The part that stays: (0x0006) points at FolderTop, so programs never
; reach it.
FolderHeader:
    JP FolderBdos
    JP CcpEnter
    JP FolderWarm
    DB "FOLD",FolderAbi
    DW FolderBdosNext+1
    DW FolderWarmNext+1
    DW FolderMap
    DW FolderPath
    DEFS 10,0
ASSERT FolderHeader == FolderTop
INCLUDE "folders.bdos.inc"

; FolderWarm: page zero's warm-boot jump. A C: warm boot reloads page zero
; from BOOTIMG.000, so keep the drive and user (0x0004) at FolderStash and
; the SUBMIT batch's place at FolderBatchStash, each with its complement,
; for the boot hook and the CCP; then the previous warm boot.
FolderWarm:
    LD A,(4)
    LD (FolderStash),A
    CPL
    LD (FolderStash+1),A
    LD A,(FolderSubAt)
    LD (FolderBatchStash),A
    CPL
    LD (FolderBatchStash+1),A
FolderWarmNext:
    JP 0x0000
; Where the SUBMIT batch is (user * 16 + drive), 0xFF for none.
FolderSubAt: DB 0xFF
IF FolderV2
; WatchHandler: the frame interrupt while a command runs under a time limit
; (CP/M 2.9's 118 arms it, cpm29.inc). It counts the frames down; at the
; limit it stops the command where it is safe to: when the interrupt came in
; the program's own code (below the BDOS), at once; when it came in the
; system (a BDOS or BIOS call), at a later frame in the program, or after two
; seconds still in the system, as waiting for a key nobody gives when that
; BDOS call reads the keyboard, else as busy (the stub's StubWatchClass,
; from the function in progress). Stopping is
; the interrupt's return sent to WatchAbort: the status, then a warm boot,
; which ends the command as JP 0 would. Then the system's own handler, as
; always. The data first, at fixed places the job engine writes.
WatchCount: DW 0
WatchWait:  DB 0
WatchWhy:   DB 0
WatchHandler:
    PUSH AF
    PUSH HL
    LD HL,(WatchCount)
    LD A,H
    OR L
    JR Z,WatchChain
    DEC HL
    LD (WatchCount),HL
    LD A,H
    OR L
    JR NZ,WatchChain
    INC HL
    LD (WatchCount),HL        ; again next frame, unless stopped now
    LD HL,5
    ADD HL,SP                 ; the interrupted PC's high byte
    LD A,(7)                  ; the BDOS's first page: below it, the program
    CP (HL)
    JR Z,WatchSystem
    JR C,WatchSystem
    LD A,WatchTimedOut
WatchStop:
    LD (WatchWhy),A
    LD (HL),WatchAbort/256
    DEC HL
    LD (HL),WatchAbort&0xFF
    XOR A
    LD (WatchCount),A         ; the count was 1: now 0, not watching
    JR WatchChain
WatchSystem:
    LD A,(WatchWait)
    INC A
    LD (WatchWait),A
    CP 100
    JR C,WatchChain
    CALL WatchClassAt         ; waiting for a key, or busy in the system
    JR WatchStop
WatchChain:
    POP HL
    POP AF
    PUSH HL
    LD HL,(WatchSystemPage*256+0xFF)
    EX (SP),HL
    RET
WatchAbort:
    LD SP,0x0100
    LD A,(WatchWhy)
    LD E,A
    LD C,StatusFunction
    CALL 5
    JP 0
ASSERT WatchCount == WatchCountAt
ASSERT WatchWait == WatchWaitAt
ASSERT WatchWhy == WatchWhyAt
ASSERT WatchHandler == WatchHandlerAt
ENDIF
FolderEnd:
ASSERT FolderEnd <= FolderLimit
    DEFS FolderLimit-FolderEnd,0
ENDIF
