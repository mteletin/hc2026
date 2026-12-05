; ===========================================================================
; cpm29.inc -- CP/M 2.9's calls, run from the BDOS's page (hc2000-cpm-29)
;
; What it is:  the part of CP/M 2.9 that needs no common memory: the job that
;              runs a typed line's commands one after another (pipelines,
;              ; and &&, redirection on each command), the status a program
;              leaves for &&, run-and-come-back, and the version query. It
;              lives in BDOS.SYS's page, which stays in paged RAM across warm
;              boots, so a line goes on after each command's warm boot.
; Builds:      part of BDOS.SYS (bdos.sys.asm), after the calls run from the
;              page (115); reached through the stub's StubPageCall.
; Interface:   BdosPageCall: C = 115-119, DE = the call's parameter; returns
;              HL (A = L, B = H to the program).
;              113 and 114 the shell's note: 128 bytes from DE, and back to DE.
;              116 the version: HL = 29h + Cpm29Features * 256.
;              117 E = the status of the program that runs (0 succeeded).
;              118 run and come back: DE = a command line then the line that
;                starts the caller again, each ended with 0, then
;                optionally FEh and the command's time limit in seconds
;                (1-255): past it the command is stopped, its status FEh,
;                or FDh when it was waiting for the keyboard (the folder
;                resident's WatchHandler); HL = 0 queued, 0xFF too long.
;              119 the shell's job: DE = its line buffer (BDOS 10's: size,
;                count, text). A count of 0xFF takes the next command, 0xFE
;                drops the line; any other count starts the line held there.
;                A command is handed back in the same buffer: its count and
;                text, a 0, the < file's name and a 0, the > file's name and
;                a 0. L = 0xFF when there is none, else the drive and user
;                to go to first (when H bit 7); H = how the command runs:
;                bit 0 its output captured, bit 1 its input fed, bit 2 into
;                the > file, bit 3 added at the file's end (>>), bit 4 fed
;                from the < file, bit 5 the run it is captured into, bit 6
;                the run it is fed from, bit 7 go to the drive and user in L
;                first.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
Cpm29Features   EQU 0x1F          ; pipelines, combined redirection, command lists, run and come back, BIOS capture
JobTextMax      EQU 320
ComeBackOut     EQU 0x01          ; in the job: go back to the folder that asked first
ComeBackStatus  EQU 0x02          ; in the job: the status of the command before, in decimal

BdosPageCall:
    LD A,C
    CP VersionFunction
    JR NC,Cpm29Call
    CP VideoFunction
    JR Z,BdosPageVideo
; 113 and 114: the shell's note, 128 bytes kept here across warm boots.
    CP NoteInFunction
    JR NZ,BdosNoteOut
    EX DE,HL
    LD DE,StubText
    LD BC,128
    CALL StubMove
    LD HL,StubText
    LD DE,BdosNote
    LD BC,128
    LDIR
    LD HL,0
    RET
BdosNoteOut:
    PUSH DE
    LD HL,BdosNote
    LD DE,StubText
    LD BC,128
    LDIR
    POP DE
    LD HL,StubText
    LD BC,128
    CALL StubMove
    LD HL,0
    RET
BdosPageVideo:
    CALL BdosVideo
    LD L,A
    LD H,0
    RET
Cpm29Call:
    JR NZ,Cpm29NotVersion
    LD HL,SystemVersion+Cpm29Features*256
    RET
Cpm29NotVersion:
    CP StatusFunction
    JR NZ,Cpm29NotStatus
    LD A,E
    LD (JobStatus),A
    LD HL,0
    RET
Cpm29NotStatus:
    CP ComeBackFunction
    JP Z,JobComeBack
    CP ProcFunction
    JP Z,ProcHook
    CP LoadFunction
    JP Z,X4Load
; 119: the shell's line buffer in, through StubText (the window may hide it): 129 bytes, as the shell keeps it.
; A command that ran under a time limit has ended by now: not watching.
    PUSH DE
    CALL JobWatchOff
    POP DE
    LD (JobBuffer),DE
    EX DE,HL
    LD DE,StubText
    LD BC,129
    CALL StubMove
    LD A,(StubText+1)
    CP 0xFF
    JR Z,JobNext
    CP 0xFE
    JR Z,JobDrop
; A line starts the job: its text, ended with 0, held here.
    LD C,A
    LD B,0
    LD HL,StubText+2
    LD DE,JobText
    LD A,C
    OR A
    JR Z,JobStartEmpty
    LDIR
JobStartEmpty:
    XOR A
    LD (DE),A
    LD (JobPiped),A
    LD (JobLastStatus),A
    LD HL,JobText
    LD (JobAt),HL
    JR JobTake
JobDrop:
    XOR A
    LD (BdosNote),A
    LD (JobText),A
    LD (JobPiped),A
    LD HL,JobText
    LD (JobAt),HL
JobNone:
    LD HL,0x00FF
    RET
; The next command, by the joiner after the one before: after && that failed,
; the commands up to the next ; are skipped.
JobNext:
    LD A,(JobStatus)
    LD (JobLastStatus),A
    LD HL,(JobAt)
    LD A,(HL)
    OR A
    JR Z,JobNone
    LD A,(JobJoin)
    CP '&'
    JR NZ,JobTake
    LD A,(JobStatus)
    OR A
    JR Z,JobTake
JobSkip:
    CALL JobSegmentEnd
    LD (JobAt),HL
    OR A
    JR Z,JobNone
    CP ';'
    JR NZ,JobSkip
    XOR A
    LD (JobPiped),A
    LD HL,(JobAt)
    LD A,(HL)
    OR A
    JR Z,JobNone

; JobTake: the command at JobAt into StubText, its redirections and joiner
; taken off, then out to the shell's buffer. The command a 118 queued with a
; time limit runs watched (JobWatchOn).
JobTake:
    LD A,(JobArm)
    OR A
    CALL NZ,JobWatchOn
    XOR A
    LD (JobArm),A
    LD (JobFlags),A
    LD (JobIn),A
    LD (JobOut),A
    LD (JobStatus),A
    LD HL,(JobAt)
    CALL JobSkipBlanks
    CP ComeBackOut
    JR NZ,JobTakeText
    INC HL
    LD A,0x80
    LD (JobFlags),A
JobTakeText:
    LD DE,StubText+2
    LD C,0                    ; the command's length
JobTakeNext:
    LD A,(HL)
    OR A
    JP Z,JobTakeEnd
    CP '|'
    JP Z,JobTakeJoin
    CP ';'
    JP Z,JobTakeJoin
    CP '&'
    JR NZ,JobTakeNotAnd
    INC HL
    LD A,(HL)
    DEC HL
    CP '&'
    LD A,'&'
    JR NZ,JobTakeChar
    INC HL
    JP JobTakeJoin
JobTakeNotAnd:
    CP '<'
    JR Z,JobTakeIn
    CP '>'
    JR Z,JobTakeOut
    CP ComeBackStatus
    JR Z,JobTakeStatus
JobTakeChar:
    LD (DE),A
    INC DE
    INC C
    INC HL
    LD A,C
    CP 126
    JR C,JobTakeNext
    JP JobTooLong
JobTakeStatus:
    INC HL
    PUSH HL
    LD A,(JobLastStatus)
    LD H,0
    LD B,100
    CALL JobDigit
    LD B,10
    CALL JobDigit
    ADD A,'0'
    LD (DE),A
    INC DE
    INC C
    POP HL
    JP JobTakeNext
JobTakeIn:
    INC HL
    LD A,(JobFlags)
    OR 0x10
    LD (JobFlags),A
    PUSH DE
    LD DE,JobIn
    JR JobTakeName
JobTakeOut:
    INC HL
    LD B,0x04
    LD A,(HL)
    CP '>'
    JR NZ,JobTakeOutOne
    INC HL
    LD B,0x0C
JobTakeOutOne:
    LD A,(JobFlags)
    AND 0xF3
    OR B
    LD (JobFlags),A
    PUSH DE
    LD DE,JobOut
; A name, up to a blank or a sign; one < and one > a command, the last holds.
JobTakeName:
    CALL JobSkipBlanks
    LD B,15
JobTakeNameChar:
    LD A,(HL)
    OR A
    JR Z,JobTakeNameEnd
    CP ' '
    JR Z,JobTakeNameEnd
    CP '|'
    JR Z,JobTakeNameEnd
    CP ';'
    JR Z,JobTakeNameEnd
    CP '&'
    JR Z,JobTakeNameEnd
    CP '<'
    JR Z,JobTakeNameEnd
    CP '>'
    JR Z,JobTakeNameEnd
    LD (DE),A
    INC DE
    INC HL
    DJNZ JobTakeNameChar
    JP JobTooLongPop
JobTakeNameEnd:
    XOR A
    LD (DE),A
    POP DE
    JP JobTakeNext
JobTakeJoin:
    INC HL
JobTakeEnd:
    LD (JobJoin),A
    LD (JobAt),HL
; The command's trailing blanks go, then a 0.
JobTakeTrim:
    LD A,C
    OR A
    JR Z,JobTakeTrimmed
    DEC DE
    LD A,(DE)
    CP ' '
    JR Z,JobTakeTrimBlank
    INC DE
    JR JobTakeTrimmed
JobTakeTrimBlank:
    DEC C
    JR JobTakeTrim
JobTakeTrimmed:
    XOR A
    LD (DE),A
    INC DE
    LD A,C
    LD (StubText+1),A
; The two names after the command's 0.
    LD HL,JobIn
    CALL JobCopyName
    LD HL,JobOut
    CALL JobCopyName
; Its runs: fed from the run the stage before left, or from the first; captured
; into the other one. A pipe's next stage is fed from this one's run.
    LD A,(JobPiped)
    OR A
    JR Z,JobTakeNotPiped
    LD A,(JobFlags)
    OR 0x02
    LD (JobFlags),A
JobTakeNotPiped:
    LD A,(JobFlags)
    AND 0x10
    JR Z,JobTakeNoInFile
    LD A,(JobFlags)
    OR 0x02
    LD (JobFlags),A
JobTakeNoInFile:
    LD A,(JobPiped)
    OR A
    LD A,0
    JR Z,JobTakeFeedRun
    LD A,(JobFeedRun)
JobTakeFeedRun:
    LD B,A                   ; the feeding run
    XOR 1
    LD C,A                   ; the capturing run
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    LD D,A
    LD A,B
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    OR D
    LD D,A
    LD A,(JobFlags)
    OR D
    LD (JobFlags),A
    LD A,(JobJoin)
    CP '|'
    LD A,0
    JR NZ,JobTakePipeSet
    LD A,C
    LD (JobFeedRun),A
    LD A,(JobFlags)
    OR 0x01
    LD (JobFlags),A
    LD A,1
JobTakePipeSet:
    LD (JobPiped),A
    LD A,(JobFlags)
    AND 0x04
    JR Z,JobTakeNoOut
    LD A,(JobFlags)
    OR 0x01
    LD (JobFlags),A
JobTakeNoOut:
; The line ended: the job with it.
    LD A,(JobJoin)
    OR A
    JR NZ,JobTakeOutward
    LD (JobText),A
    LD HL,JobText
    LD (JobAt),HL
JobTakeOutward:
    LD HL,StubText
    LD DE,(JobBuffer)
    LD BC,129
    CALL StubMove
    LD A,(JobFlags)
    LD H,A
    LD A,(JobComeDu)
    LD L,A
    BIT 7,H
    RET NZ
    LD L,0
    RET
JobTooLongPop:
    POP DE
JobTooLong:
; A command or a name too long for the shell: the line is dropped.
    XOR A
    LD (JobText),A
    LD HL,JobText
    LD (JobAt),HL
    LD HL,0x00FF
    RET

; JobDigit: A = the number, B = the place (100 or 10): the digit to DE (C
; counted) unless it is a leading 0 (H = 0 until a digit is out); A = the rest.
JobDigit:
    LD L,'0'-1
JobDigitCount:
    INC L
    SUB B
    JR NC,JobDigitCount
    ADD A,B
    PUSH AF
    LD A,L
    CP '0'
    JR NZ,JobDigitPut
    LD A,H
    OR A
    JR Z,JobDigitDone
    LD A,L
JobDigitPut:
    LD (DE),A
    INC DE
    INC C
    LD H,1
JobDigitDone:
    POP AF
    RET

; JobCopyName: the 0-ended name at HL to DE, its 0 too.
JobCopyName:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JR NZ,JobCopyName
    RET

; JobSkipBlanks: HL past blanks, A = the character there.
JobSkipBlanks:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR JobSkipBlanks

; JobSegmentEnd: HL past the command at HL and its joiner; A = the joiner
; (0 at the end, '|', ';' or '&').
JobSegmentEnd:
    LD A,(HL)
    OR A
    RET Z
    INC HL
    CP '|'
    RET Z
    CP ';'
    RET Z
    CP '&'
    JR NZ,JobSegmentEnd
    LD A,(HL)
    CP '&'
    JR NZ,JobSegmentEnd
    INC HL
    RET

; JobComeBack: 118. The caller's block (the command, the line back) through
; StubText; the job becomes: the command with its output into $OUT.$$$, then,
; in the caller's folder, the line back with where the output is and the
; command's status; then what was left of the line the caller ran in.
JobComeBack:
    EX DE,HL
    LD DE,StubText
    LD BC,256
    CALL StubMove
    LD A,(4)
    LD (JobComeDu),A
    LD DE,JobTemp
    LD HL,StubText
    CALL JobPutText          ; the command
    JR C,JobComeBackLong
    PUSH HL
    LD HL,JobOutText
    CALL JobPutText
    POP HL
    JR C,JobComeBackLong
    LD A,ComeBackOut
    LD (DE),A
    INC DE
    CALL JobPutText          ; the line back
    JR C,JobComeBackLong
; After the line back, FEh and a byte: the command's time limit in seconds.
    LD A,(HL)
    CP 0xFE
    LD A,0
    JR NZ,JobComeBackLimit
    INC HL
    LD A,(HL)
    DEC HL
JobComeBackLimit:
    LD (JobArm),A
    LD HL,JobBackText
    CALL JobPutText
    JR C,JobComeBackLong
    LD HL,(JobAt)
    LD A,(HL)
    OR A
    JR Z,JobComeBackDone
    LD A,';'
    LD (DE),A
    INC DE
    CALL JobPutText
    JR C,JobComeBackLong
JobComeBackDone:
    XOR A
    LD (DE),A
    LD HL,JobTemp
    LD DE,JobText
    LD BC,JobTextMax
    LDIR
    LD HL,JobText
    LD (JobAt),HL
    LD A,';'
    LD (JobJoin),A
    XOR A
    LD (JobPiped),A
    LD HL,0
    RET
JobComeBackLong:
    LD HL,0x00FF
    RET
; 120 (hc2000-side-processes): DE = the running program's process dispatcher,
; called first at every interrupt (StubIntChain), or 0 for none; the process
; queue's interrupt is on while one is set. Returns HL = the process table's
; page. A warm boot forgets the dispatcher with the program (a fresh stub, the
; queue's interrupt off).
ProcHook:
    LD (StubProcHook),DE
    LD BC,0x79FD
    LD A,D
    OR E
    LD A,11
    JR Z,ProcHookOff
    LD A,WatchPage
    LD I,A
    LD A,10
    OUT (C),A
    JR ProcHookDone
ProcHookOff:
    OUT (C),A
    LD A,(JobWatching)
    OR A
    JR NZ,ProcHookDone
    LD A,WatchSystemPage
    LD I,A
ProcHookDone:
    LD HL,ProcTablePage
    RET
; JobWatchOn: A = seconds: the frames to count, and I = WatchPage, so the
; frame interrupt reaches the folder resident's WatchHandler. JobWatchOff:
; not watching, I as the BIOS has it.
JobWatchOn:
    LD L,A
    LD H,0
    ADD HL,HL
    LD D,H
    LD E,L                   ; 2s
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                ; 16s
    PUSH HL
    ADD HL,HL                ; 32s
    POP BC
    ADD HL,BC
    ADD HL,DE                ; 50s: frames
    LD (WatchCountAt),HL
    XOR A
    LD (WatchWaitAt),A
    LD (WatchWhyAt),A
    LD A,WatchPage
    LD I,A
    LD (JobWatching),A
    RET
JobWatchOff:
    LD A,(JobWatching)
    OR A
    RET Z
    LD HL,0
    LD (WatchCountAt),HL
    LD A,WatchSystemPage
    LD I,A
    XOR A
    LD (JobWatching),A
    RET
; JobPutText: the 0-ended text at HL to DE (without its 0), HL past the 0;
; carry when JobTemp would overflow.
JobPutText:
    LD A,(HL)
    INC HL
    OR A
    RET Z
    LD (DE),A
    INC DE
    PUSH HL
    LD HL,JobTemp+JobTextMax-1
    OR A
    SBC HL,DE
    POP HL
    JR NC,JobPutText
    SCF
    RET
JobOutText:  DB " > $OUT.$$$;",0
JobBackText: DB " /O $OUT.$$$ /S ",ComeBackStatus,0

; The job's state, kept in the page across warm boots.
JobBuffer:     DW 0
JobAt:         DW JobText
JobJoin:       DB 0
JobStatus:     DB 0
JobLastStatus: DB 0
JobPiped:      DB 0
JobFeedRun:    DB 0
JobFlags:      DB 0
JobComeDu:     DB 0
JobArm:        DB 0              ; seconds for the next command taken, 0 none
JobWatching:   DB 0              ; a command runs watched (I = WatchPage)
JobIn:         DEFS 16,0
JobOut:        DEFS 16,0
JobText:       DEFS JobTextMax,0
JobTemp:       DEFS JobTextMax,0
BdosNote:      DEFS 128,0
