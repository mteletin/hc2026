; ===========================================================================
; agent.asm -- AGENT.COM, the coding agent on the HC2000 (hc2000-machine-agent)
;
; What it is:  the agent's hands and face on the machine. Its brain is the
;              X6 card (the App's X6Agent): the conversation, the model, the
;              tool calls and the screen's text. AGENT shows the
;              conversation, reads the person's requests and runs the tools
;              the card asks for, on the machine's own drives and folders.
; Builds:      AGENT.COM, in C:/bin.
; Runs on:     extended HC2000 with the full X5 and the X6 card, CP/M 2.9 (the
;              folder shell; run-and-come-back for the run and hcasm tools).
;              It starts the card's driver itself when it does not answer.
; Interface:   AGENT            the conversation, where it stopped.
;              AGENT ?          the help.
;              (AGENT /O file /S n: how CP/M 2.9 starts it again after a
;              command it ran for the card.)
;              At the prompt: a request, then Enter; /new forgets the
;              conversation, /ctx says how full the context is, /bye (or an
;              empty line twice) leaves. A key while it works stops the turn.
;              The card's ops: START 20h, SAY 21h, NEXT 22h, GIVE 23h, TAKE
;              24h, STOP 25h, NEW 26h, STATE 27h (D:/docs/dev/X6.HCD).
;              The tools, by the card's letter: L ls, R read, W write, E edit,
;              G grep, F find, U undo (the text before the last write or edit,
;              kept as NAME.UN$), A hcasm and X run (through CP/M 2.9's run
;              and come back: the command's output comes back in a file).
; Paths:       C:/prog/z80/HELLO.ASM, /src/X.PAS (the current drive), or a
;              name alone (the folder AGENT runs in); a folder is the user
;              area that the drive's FOLDERS.CFG names so.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG 0x0100
    JP Start

Bdos       EQU 5
Cr         EQU 13
Lf         EQU 10
Tail       EQU 0x0080
OpStart    EQU 0x20
OpSay      EQU 0x21
OpNext     EQU 0x22
OpGive     EQU 0x23
OpTake     EQU 0x24
OpStop     EQU 0x25
OpNew      EQU 0x26
OpState    EQU 0x27
Piece      EQU 59
JobCall    EQU 118            ; CP/M 2.9: run a command and come back
TailRecords EQU 64            ; the end kept of an output too long to hold (8K)
InMax      EQU 0x2800         ; a tool's input (a whole file for write)
GrepMost   EQU 60

    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"
    INCLUDE "../v2/vga.inc"

Start:
    LD SP,StackTop
    LD HL,(6)
    LD DE,-0x0180
    ADD HL,DE
    LD (TopOfFiles),HL
; The command's tail, zero-ended.
    LD HL,Tail
    LD E,(HL)
    LD D,0
    INC HL
    ADD HL,DE
    LD (HL),D
    LD HL,Tail+1
    CALL Blanks
    CP '?'
    JP Z,Help
    CP '/'
    JR NZ,StartCard
    INC HL
    LD A,(HL)
    CP 'O'
    JR NZ,StartCard
    INC HL
    CALL Blanks
    LD DE,BackName                ; the output file's name, as the shell gave it
StartName:
    LD A,(HL)
    CP ' '+1
    JR C,StartNamed
    LD (DE),A
    INC HL
    INC DE
    JR StartName
StartNamed:
    XOR A
    LD (DE),A
    LD A,1
    LD (Back),A
StartCard:
    CALL EnsureDriver
    JP NZ,Leave
    CALL Console
; START: the console, the flags, where AGENT works.
    LD C,25
    CALL Bdos
    LD (StartDrive),A
    LD E,0xFF
    LD C,32
    CALL Bdos
    LD (StartUser),A
    LD A,(Colours)
    LD B,A
    LD A,(Back)
    ADD A,A
    OR B
    LD (StartFlags),A
    LD A,OpStart
    LD HL,StartFrame
    LD B,6
    CALL Card
    JP NZ,Leave
    LD A,(x6_reply+2)
    CP 8
    LD DE,NoModelText
    JP Z,SayLeave
    CP 4
    LD DE,GatewayOffText
    JP Z,SayLeave
    OR A
    LD DE,RefusedText
    JP NZ,SayLeave
    LD A,(x6_reply+4)
    LD (CardState),A
; The first line: AGENT, the model, the context; not again when it comes back
; from a command.
    LD A,(Back)
    OR A
    JR NZ,StartedBack
    LD DE,TitleText
    CALL Print
    LD HL,x6_reply+6
    LD A,(x6_reply+3)
    SUB 2
    LD B,A
    CALL PrintN
    LD DE,CtxText
    CALL Print
    LD A,(x6_reply+5)
    LD L,A
    LD H,0
    CALL PrintDec
    LD DE,PercentText
    CALL Print
    JP Prompt
StartedBack:
; Back from a command the card asked for: its output is the tool's answer.
    CALL RunBack
    JP Events

; ---------------------------------------------------------------------------
; The prompt: a request, or one of the commands.
Prompt:
    LD DE,PromptText
    CALL Print
    LD A,126
    LD (Line),A
    LD DE,Line
    LD C,10
    CALL Bdos
    CALL NewLine
    LD HL,Line+1
    LD E,(HL)
    LD D,0
    INC HL
    PUSH HL
    ADD HL,DE
    LD (HL),0
    POP HL
    CALL Blanks
    OR A
    JR NZ,PromptSome
    LD HL,Empties
    INC (HL)
    LD A,(HL)
    CP 2
    JP NC,Leave
    JR Prompt
PromptSome:
    XOR A
    LD (Empties),A
    LD DE,WordBye
    CALL Word
    JP Z,Leave
    LD DE,WordNew
    CALL Word
    JR NZ,PromptCtx
    LD A,OpNew
    LD B,0
    CALL Card
    LD DE,ForgotText
    CALL Print
    JR Prompt
PromptCtx:
    LD DE,WordCtx
    CALL Word
    JR NZ,PromptSay
    LD A,OpState
    LD B,0
    CALL Card
    JR NZ,Prompt
    LD HL,(x6_reply+4)
    CALL PrintDec
    LD DE,TokensText
    CALL Print
    LD HL,(x6_reply+6)
    CALL PrintDec
    LD DE,CompactText
    CALL Print
    LD A,(x6_reply+8)
    LD L,A
    LD H,0
    CALL PrintDec
    CALL NewLine
    JP Prompt
; SAY: the request in pieces, the last one flagged.
PromptSay:
    CALL Length                   ; BC = its length
PromptPiece:
    PUSH HL
    PUSH BC
    LD DE,Frame+1
    LD A,B
    OR A
    JR NZ,PromptMore
    LD A,C
    CP Piece+1
    JR NC,PromptMore
    LD B,C
    LD A,1                        ; the last piece
    JR PromptCopy
PromptMore:
    LD B,Piece
    XOR A
PromptCopy:
    LD (Frame),A
    PUSH BC
    LD C,B
    LD B,0
    LDIR
    POP BC
    INC B                         ; the flags byte too
    LD HL,Frame
    LD A,OpSay
    CALL Card
    POP BC
    POP HL
    JP NZ,Prompt
    LD A,(Frame)
    OR A
    JR NZ,Events
    LD DE,Piece
    ADD HL,DE
    PUSH HL
    LD H,B
    LD L,C
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP HL
    JR PromptPiece

; ---------------------------------------------------------------------------
; The events of a request, until it is done: the text as it comes, the tools
; when the card asks; between two waits the next frame interrupt.
Events:
    XOR A
    LD (Stopped),A
EventNext:
    LD A,OpNext
    LD B,0
    CALL Card
    JP NZ,Prompt
    LD A,(x6_reply+3)
    OR A
    JR Z,EventWait
    LD A,(x6_reply+4)
    CP 1
    JR Z,EventText
    CP 2
    JP Z,Tool
    CP 3
    JP Z,Prompt
    CP 4
    JR Z,EventError
EventWait:
; A key stops the request, once (BDOS 11 and 1: a key the console's output
; kept for its ^S test is there too).
    LD A,(Stopped)
    OR A
    JR NZ,EventHalt
    LD C,11
    CALL Bdos
    OR A
    JR Z,EventHalt
    LD C,1
    CALL Bdos
    LD A,1
    LD (Stopped),A
    LD A,OpStop
    LD B,0
    CALL Card
EventHalt:
    LD A,I
    JP PO,EventNext               ; interrupts off: no frame to wait for
    HALT
    JR EventNext
EventText:
    LD HL,x6_reply+5
    LD A,(x6_reply+3)
    DEC A
    LD B,A
    CALL PrintN
    JR EventNext
EventError:
    LD DE,ErrorText
    CALL Print
    LD HL,x6_reply+5
    LD A,(x6_reply+3)
    DEC A
    LD B,A
    CALL PrintN
    CALL NewLine
    JP Prompt

; ---------------------------------------------------------------------------
; A tool: its input from the card (TAKE), the work, its answer (GIVE).
Tool:
    LD A,(x6_reply+5)
    LD (ToolLetter),A
    LD HL,(x6_reply+6)
    LD (ToolArg1),HL
    LD HL,(x6_reply+8)
    LD (ToolArg2),HL
    CALL TakeInput
    CALL AnswerReset
    LD A,(ToolLetter)
    LD HL,ToolTable
ToolFind:
    LD C,(HL)
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    CP C
    JR Z,ToolRun
    INC C
    DEC C
    JR NZ,ToolFind
    LD HL,NoToolText
    CALL AnswerText
    JP ToolFailed
ToolRun:
    EX DE,HL
    JP (HL)
; Each tool ends at ToolDone (its answer given) or ToolFailed.
ToolDone:
    XOR A
    JR ToolGive
ToolFailed:
    LD A,2
ToolGive:
    CALL GiveAnswer
    JP EventNext

ToolTable:
    DB 'L'
    DW ToolLs
    DB 'R'
    DW ToolRead
    DB 'W'
    DW ToolWrite
    DB 'E'
    DW ToolEdit
    DB 'G'
    DW ToolGrep
    DB 'F'
    DW ToolFind2
    DB 'U'
    DW ToolUndo
    DB 'A'
    DW ToolHcasm
    DB 'X'
    DW ToolRun2
    DB 0
    DW 0

; TakeInput: TAKE until the last piece, into InBuf, zero-ended; InEnd.
TakeInput:
    LD HL,InBuf
    LD (InEnd),HL
TakeNext:
    LD A,OpTake
    LD B,0
    CALL Card
    JR NZ,TakeDone
    LD A,(x6_reply+3)
    OR A
    JR Z,TakeDone
    DEC A
    LD C,A
    LD B,0
    LD HL,(InEnd)
    PUSH HL
    ADD HL,BC
    LD DE,InBuf+InMax
    OR A
    SBC HL,DE
    POP DE
    JR NC,TakeSkip                ; past the room: dropped
    LD HL,x6_reply+5
    LD A,C
    OR A
    JR Z,TakeSkip
    LDIR
    LD (InEnd),DE
TakeSkip:
    LD A,(x6_reply+4)
    AND 1
    JR Z,TakeNext
TakeDone:
    LD HL,(InEnd)
    LD (HL),0
    RET

; InPart: A = n; HL = the n-th 0-separated string of the input (0 the first).
InPart:
    LD HL,InBuf
    OR A
    RET Z
    LD B,A
InPartNext:
    PUSH BC
    LD DE,(InEnd)
InPartScan:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,InPartEnd
    LD A,(HL)
    INC HL
    OR A
    JR NZ,InPartScan
    POP BC
    DJNZ InPartNext
    RET
InPartEnd:
    POP BC
    LD HL,(InEnd)                 ; past the end: the empty string there
    RET

; The answer: AnsBuf, built by these and given in pieces.
AnswerReset:
    LD HL,AnsBuf
    LD (AnsEnd),HL
    RET
; AnswerChar: A to the answer (dropped past its room). Keeps everything.
AnswerChar:
    PUSH HL
    PUSH DE
    LD HL,(AnsEnd)
    LD DE,AnsBuf+AnsMax
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,AnswerFull
    LD (HL),A
    INC HL
    LD (AnsEnd),HL
AnswerFull:
    POP DE
    POP HL
    RET
; AnswerText: the zero-ended text at HL. Out: HL past it.
AnswerText:
    LD A,(HL)
    INC HL
    OR A
    RET Z
    CALL AnswerChar
    JR AnswerText
; AnswerDec: HL in decimal.
AnswerDec:
    LD DE,DecBuf
    PUSH DE
    CALL ToDec
    POP HL
    JR AnswerText
AnswerLine:
    LD A,Cr
    CALL AnswerChar
    LD A,Lf
    JR AnswerChar

; GiveAnswer: A = flags (bit 1 failed). GIVE pieces until the last, or until
; the card says it has enough.
GiveAnswer:
    LD (GiveFlags),A
    LD HL,AnsBuf
GiveNext:
    PUSH HL
    LD DE,(AnsEnd)
    EX DE,HL
    OR A
    SBC HL,DE                     ; HL = what is left
    LD A,H
    OR A
    JR NZ,GiveMore
    LD A,L
    CP Piece+1
    JR NC,GiveMore
    LD B,L
    LD A,(GiveFlags)
    OR 1
    JR GiveCopy
GiveMore:
    LD B,Piece
    LD A,(GiveFlags)
GiveCopy:
    LD (Frame),A
    POP HL
    LD DE,Frame+1
    LD C,B
    PUSH BC
    LD B,0
    LD A,C
    OR A
    JR Z,GiveCopied
    LDIR
GiveCopied:
    POP BC
    PUSH HL
    INC B
    LD HL,Frame
    LD A,OpGive
    CALL Card
    POP HL
    RET NZ
    LD A,(Frame)
    AND 1
    RET NZ
    LD A,(x6_reply+4)
    OR A
    JR Z,GiveNext
; Enough: the last piece, empty.
    LD A,(GiveFlags)
    OR 1
    LD (Frame),A
    LD HL,Frame
    LD B,1
    LD A,OpGive
    JP Card

; ---------------------------------------------------------------------------
; The tools.

; ls: the folder's subfolders, then its files with their sizes in K.
ToolLs:
    LD HL,InBuf
    CALL FolderOf                 ; the folder: Drive, Folder
    JP C,ToolFailed
    CALL Subfolders
    LD HL,Fcb+1
    LD B,11
ToolLsAll:
    LD (HL),'?'
    INC HL
    DJNZ ToolLsAll
    XOR A
    LD (LastName),A
    LD C,17
ToolLsNext:
    CALL Search
    INC A
    JR Z,ToolLsEnd
    DEC A
    CALL Entry                    ; HL at the directory entry
    LD A,(HL)
    CP 0xE5
    JR Z,ToolLsOn
    INC HL
    LD DE,LastName
    LD B,11
    PUSH HL
    CALL Same
    POP HL
    JR Z,ToolLsOn                 ; another extent of the same file
    LD DE,LastName
    LD BC,11
    PUSH HL
    LDIR
    POP HL
    CALL AnswerName
    LD DE,11
    ADD HL,DE                     ; EX
    LD A,(HL)
    INC HL
    INC HL
    INC HL
    LD L,(HL)                     ; RC
    AND 31
    LD H,A
    SRL L
    SRL L
    SRL L                         ; K of the last extent
    LD A,H
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,L
    LD L,A
    LD H,0
    INC L
    LD A,' '
    CALL AnswerChar
    CALL AnswerDec
    LD A,'K'
    CALL AnswerChar
    CALL AnswerLine
ToolLsOn:
    LD C,18
    JR ToolLsNext
ToolLsEnd:
    JP ToolDone

; read: lines a-b of N, then each line numbered.
ToolRead:
    LD HL,InBuf
    CALL FileOf
    JP C,ToolFailed
    CALL Load
    JP C,ToolFailed
    LD HL,FileBuf
    CALL CountLines               ; HL = the lines
    LD (Lines),HL
    LD HL,LinesText
    CALL AnswerText
    LD HL,(ToolArg1)
    CALL AnswerDec
    LD A,'-'
    CALL AnswerChar
    LD HL,(ToolArg1)
    LD DE,(ToolArg2)
    ADD HL,DE
    DEC HL
    LD DE,(Lines)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,ToolReadLast
    EX DE,HL
ToolReadLast:
    LD (LastLine),HL
    CALL AnswerDec
    LD HL,OfText
    CALL AnswerText
    LD HL,(Lines)
    CALL AnswerDec
    CALL AnswerLine
    LD HL,FileBuf
    LD DE,1
ToolReadLine:
    LD (LineNo),DE
    PUSH HL
    LD HL,(LastLine)
    OR A
    SBC HL,DE
    POP HL
    JP C,ToolDone
    LD A,(HL)
    CP 0x1A
    JP Z,ToolDone
    PUSH HL
    LD HL,(ToolArg1)
    DEC HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,ToolReadSkip            ; before the first wanted
    PUSH HL
    EX DE,HL
    CALL AnswerDec
    LD A,':'
    CALL AnswerChar
    LD A,' '
    CALL AnswerChar
    POP HL
ToolReadCopy:
    LD A,(HL)
    CP 0x1A
    JR Z,ToolReadEnd
    INC HL
    CP Lf
    JR Z,ToolReadEnd
    CP Cr
    JR Z,ToolReadCopy
    CALL AnswerChar
    JR ToolReadCopy
ToolReadEnd:
    CALL AnswerLine
    JR ToolReadNext
ToolReadSkip:
    CALL LineEnd
ToolReadNext:
    LD DE,(LineNo)
    INC DE
    JR ToolReadLine

; write: path, then the whole text.
ToolWrite:
    LD HL,InBuf
    CALL FileOf
    JP C,ToolFailed
    LD A,1
    CALL InPart
    PUSH HL
    LD DE,(InEnd)
    EX DE,HL
    OR A
    SBC HL,DE
    LD B,H
    LD C,L                        ; its length
    POP HL
    LD DE,FileBuf
    LD A,B
    OR C
    JR Z,ToolWriteEmpty
    LDIR
ToolWriteEmpty:
    LD (FileEnd),DE
    CALL Save
    JP C,ToolFailed
    LD HL,FileBuf
    CALL CountLines
    CALL AnswerDec
    LD HL,WrittenText
    CALL AnswerText
    JP ToolDone

; edit: path, old text, new text: the old text exactly once, replaced.
ToolEdit:
    LD HL,InBuf
    CALL FileOf
    JP C,ToolFailed
    CALL Load
    JP C,ToolFailed
    LD A,1
    CALL InPart
    LD (OldText),HL
    CALL StrLen
    LD (OldLen),BC
    LD A,2
    CALL InPart
    LD (NewText),HL
    CALL StrLen
    LD (NewLen),BC
; Find it, and count.
    LD HL,0
    LD (Found),HL
    LD HL,FileBuf
ToolEditFind:
    PUSH HL
    LD DE,(FileEnd)
    OR A
    SBC HL,DE
    POP HL
    JR NC,ToolEditCounted
    PUSH HL
    LD DE,(OldText)
    LD BC,(OldLen)
    CALL Match
    POP HL
    JR NZ,ToolEditOn
    LD (At),HL
    PUSH HL
    LD HL,(Found)
    INC HL
    LD (Found),HL
    POP HL
ToolEditOn:
    INC HL
    JR ToolEditFind
ToolEditCounted:
    LD HL,(Found)
    LD A,H
    OR A
    JR NZ,ToolEditMany
    LD A,L
    CP 1
    JR Z,ToolEditOne
    JR NC,ToolEditMany
    LD HL,NotFoundText
    CALL AnswerText
    JP ToolFailed
ToolEditMany:
    CALL AnswerDec
    LD HL,TimesText
    CALL AnswerText
    JP ToolFailed
ToolEditOne:
; The line it is on, for the diff.
    LD HL,FileBuf
    LD DE,(At)
    CALL LineOf
    CALL AnswerDec
    LD HL,MinusText
    CALL AnswerText
    LD HL,(OldText)
    CALL AnswerFirstLine
    LD HL,PlusText
    CALL AnswerText
    LD HL,(NewText)
    CALL AnswerFirstLine
; Move the rest by the difference, then put the new text in.
    LD HL,(At)
    LD DE,(OldLen)
    ADD HL,DE                     ; the rest's start
    PUSH HL
    LD DE,(FileEnd)
    EX DE,HL
    OR A
    SBC HL,DE
    LD B,H
    LD C,L                        ; the rest's length
    POP HL
    LD DE,(At)
    PUSH HL
    LD HL,(NewLen)
    ADD HL,DE
    EX DE,HL                      ; DE = where the rest goes
    POP HL
    LD A,B
    OR C
    JR Z,ToolEditMoved
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,ToolEditUp
    LDIR
    JR ToolEditMoved
ToolEditUp:
    ADD HL,BC
    DEC HL
    EX DE,HL
    ADD HL,BC
    DEC HL
    EX DE,HL
    LDDR
    INC DE
ToolEditMoved:
    LD HL,(FileEnd)
    LD DE,(OldLen)
    OR A
    SBC HL,DE
    LD DE,(NewLen)
    ADD HL,DE
    LD (FileEnd),HL
    LD HL,(NewText)
    LD DE,(At)
    LD BC,(NewLen)
    LD A,B
    OR C
    JR Z,ToolEditSave
    LDIR
ToolEditSave:
    CALL Save
    JP C,ToolFailed
    JP ToolDone

; grep: text, where, which files: file(line): the line, at most 60.
ToolGrep:
    LD A,1
    CALL InPart
    CALL FolderOf
    JP C,ToolFailed
    LD A,2
    CALL InPart
    LD A,(HL)
    OR A
    JR NZ,ToolGrepPattern
    LD HL,AllFiles
ToolGrepPattern:
    LD DE,Fcb
    CALL Pattern
    LD HL,0
    LD (Found),HL
    LD HL,InBuf
    CALL StrLen
    LD (OldLen),BC
; The names first (a search cannot run beside a file being read).
    CALL NameList
ToolGrepFile:
    CALL NameNext
    JP C,ToolDone
; A file that does not load, or holds a 0 (a program, an image), is passed
; over without a word.
    LD HL,(AnsEnd)
    LD (GrepAt),HL
    CALL Load
    LD HL,(GrepAt)
    LD (AnsEnd),HL
    JR C,ToolGrepFile
    LD HL,FileBuf
    LD DE,(FileEnd)
ToolGrepText:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,ToolGrepIsText
    LD A,(HL)
    INC HL
    OR A
    JR NZ,ToolGrepText
    JR ToolGrepFile
ToolGrepIsText:
    LD HL,FileBuf
    LD DE,1
ToolGrepLine:
    LD (LineNo),DE
    LD A,(HL)
    CP 0x1A
    JR Z,ToolGrepFile
    PUSH HL
    LD DE,(FileEnd)
    OR A
    SBC HL,DE
    POP HL
    JR NC,ToolGrepFile
    PUSH HL
    CALL LineHas
    POP HL
    JR NZ,ToolGrepOn
    PUSH HL
    LD HL,Fcb+1
    CALL AnswerName
    LD A,'('
    CALL AnswerChar
    LD HL,(LineNo)
    CALL AnswerDec
    LD HL,LineSep
    CALL AnswerText
    POP HL
    PUSH HL
ToolGrepCopy:
    LD A,(HL)
    INC HL
    CP Lf
    JR Z,ToolGrepCopied
    CP 0x1A
    JR Z,ToolGrepCopied
    CP Cr
    JR Z,ToolGrepCopy
    CALL AnswerChar
    JR ToolGrepCopy
ToolGrepCopied:
    CALL AnswerLine
    POP HL
    LD DE,(Found)
    INC DE
    LD (Found),DE
    LD A,E
    CP GrepMost
    JP NC,ToolDone
ToolGrepOn:
    CALL LineEnd
    LD DE,(LineNo)
    INC DE
    JR ToolGrepLine

; find: a name (wildcards), where: each folder of the drive that holds it.
ToolFind2:
    LD A,1
    CALL InPart
    CALL FolderOf                 ; for the drive
    JP C,ToolFailed
    CALL MapLoad
    LD HL,InBuf
    LD DE,Fcb
    CALL Pattern
    LD B,0
ToolFindUser:
    PUSH BC
    LD A,B
    LD (Folder),A
    CALL MapName                  ; HL = the folder's name, or Z for none
    JR Z,ToolFindOn
    LD (FolderName),HL
    LD A,(Folder)
    OR 0x40
    LD (Fcb+13),A
    LD C,17
ToolFindNext:
    CALL Search
    INC A
    JR Z,ToolFindOn
    DEC A
    CALL Entry
    LD A,(HL)
    CP 0xE5
    JR Z,ToolFindMore
    PUSH HL
    LD A,(Drive)
    ADD A,'A'
    CALL AnswerChar
    LD A,':'
    CALL AnswerChar
    LD HL,(FolderName)
    CALL AnswerText
    LD HL,(FolderName)
    INC HL
    LD A,(HL)
    OR A
    LD A,'/'
    CALL NZ,AnswerChar            ; not after / itself
    POP HL
    INC HL
    CALL AnswerName
    CALL AnswerLine
ToolFindMore:
    LD C,18
    JR ToolFindNext
ToolFindOn:
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,ToolFindUser
    JP ToolDone

; undo: NAME.UN$ back to NAME.
ToolUndo:
    LD HL,InBuf
    CALL FileOf
    JP C,ToolFailed
    CALL UndoName                 ; Fcb2 = NAME.UN$ in the same folder
    LD DE,Fcb2
    LD C,15
    CALL Bdos
    INC A
    JR NZ,ToolUndoThere
    LD HL,NoUndoText
    CALL AnswerText
    JP ToolFailed
ToolUndoThere:
    LD DE,Fcb2
    LD C,16
    CALL Bdos
    CALL FcbClear
    LD DE,Fcb
    LD C,19
    CALL Bdos
    CALL RenameBack               ; NAME.UN$ -> NAME
    LD HL,PutBackText
    CALL AnswerText
    JP ToolDone

; hcasm and run: through CP/M 2.9's run and come back. AGENT ends; the shell
; runs the command with its output captured, then AGENT again with
; /O file /S status, and the card's tool waits all the while. The command has
; a time limit (the card's argument, 10 s when none): past it CP/M 2.9 stops
; it, its status FEh (FDh when it was waiting for a key), and the card says
; so to the model.
; HCASM takes the source's name without .ASM, then V1 or V2 for the machine.
ToolHcasm:
    LD HL,HcasmWord
    LD DE,Job
    CALL CopyZ
    DEC DE
    LD HL,InBuf
    CALL CopyZ
    DEC DE                        ; at the 0
    PUSH DE
    LD HL,-4
    ADD HL,DE
    LD DE,DotAsm
    LD B,4
    CALL SameUpper
    POP DE
    JR NZ,ToolHcasmTarget
    DEC DE
    DEC DE
    DEC DE
    DEC DE
ToolHcasmTarget:
    LD A,' '
    LD (DE),A
    INC DE
    LD A,'V'
    LD (DE),A
    INC DE
    LD A,(ToolArg1)           ; the machine, then the time limit
    CP 1
    LD A,'1'
    JR Z,ToolHcasmV
    LD A,'2'
ToolHcasmV:
    LD (DE),A
    INC DE
    XOR A
    LD (DE),A
    INC DE
    LD A,(ToolArg1+1)
    JR ToolJob
ToolRun2:
    LD HL,InBuf
    LD DE,Job
    CALL CopyZ
    LD A,(ToolArg1)
; ToolJob: A = the command's time limit in seconds (CP/M 2.9 stops it there).
ToolJob:
    PUSH AF
    LD HL,AgentWord
    CALL CopyZ
    LD A,0xFE
    LD (DE),A
    INC DE
    POP AF
    OR A
    JR NZ,ToolJobLimit
    LD A,10
ToolJobLimit:
    LD (DE),A
    LD DE,Job
    LD C,JobCall
    CALL Bdos
    OR A
    JR Z,ToolJobQueued
    LD HL,TooLongText
    CALL AnswerText
    JP ToolFailed
ToolJobQueued:
    JP 0

; RunBack: the command's output, from the file the shell named: all of it
; when it is short, else its first and last 40 lines; then its status.
RunBack:
    CALL AnswerReset
    LD HL,BackName
    CALL FileOf
    JR C,RunBackStatus
    CALL OutputSize
    JP C,RunBackTail
    CALL Load
    JR C,RunBackStatus
    CALL FcbClear
    LD DE,Fcb
    LD C,19
    CALL Bdos                     ; the file goes
    LD HL,FileBuf
    CALL CountLines
    LD (Lines),HL
    LD DE,81
    OR A
    SBC HL,DE
    JR NC,RunBackLong
    LD HL,FileBuf
    LD DE,0xFFFF
    CALL AnswerLines
    JR RunBackStatus
RunBackLong:
    LD HL,FileBuf
    LD DE,40
    CALL AnswerLines
    LD HL,MoreText
    CALL AnswerText
    LD HL,(Lines)
    CALL AnswerDec
    LD HL,LinesEnd
    CALL AnswerText
    LD HL,(Lines)
    LD DE,40
    OR A
    SBC HL,DE
    EX DE,HL
    LD HL,FileBuf
    CALL SkipLines
    LD DE,0xFFFF
    CALL AnswerLines
RunBackStatus:
    LD HL,StatusText
    CALL AnswerText
    LD HL,Tail+1
RunBackS:
    LD A,(HL)
    OR A
    JR Z,RunBackGive
    INC HL
    CP '/'
    JR NZ,RunBackS
    LD A,(HL)
    CP 'S'
    JR NZ,RunBackS
    INC HL
    CALL Blanks
RunBackDigits:
    LD A,(HL)
    CP '0'
    JR C,RunBackGive
    CP '9'+1
    JR NC,RunBackGive
    CALL AnswerChar
    INC HL
    JR RunBackDigits
RunBackGive:
    XOR A
    JP GiveAnswer
; RunBackTail: an output too long to hold (a runaway program fills 64K in a
; few seconds): its last TailRecords records only, from the first whole line,
; after a line saying how long it was; its last 40 lines go to the answer.
RunBackTail:
    LD HL,(OutRecords)
    LD DE,TailRecords
    OR A
    SBC HL,DE
    LD (TailFrom),HL
    LD HL,FileBuf
    LD (FileEnd),HL
    CALL FcbClear
    LD DE,Fcb
    LD C,15
    CALL Bdos
    INC A
    JP Z,RunBackStatus
RunBackTailRead:
    LD DE,(FileEnd)
    CALL Dma
    LD HL,(TailFrom)
    LD (Fcb+33),HL
    XOR A
    LD (Fcb+35),A
    LD DE,Fcb
    LD C,33
    CALL Bdos
    OR A
    JR NZ,RunBackTailEnd
    LD HL,(FileEnd)
    LD DE,128
    ADD HL,DE
    LD (FileEnd),HL
    LD HL,(TailFrom)
    INC HL
    LD (TailFrom),HL
    LD DE,(OutRecords)
    OR A
    SBC HL,DE
    JR C,RunBackTailRead
RunBackTailEnd:
    LD DE,0x0080
    CALL Dma
    LD HL,(FileEnd)
    LD (HL),0x1A
    LD HL,FileBuf
RunBackTailZ:
    LD A,(HL)
    CP 0x1A
    JR Z,RunBackTailCut
    INC HL
    JR RunBackTailZ
RunBackTailCut:
    LD (FileEnd),HL
    LD HL,FileBuf
    CALL LineEnd                  ; the first record starts inside a line
    PUSH HL
    EX DE,HL
    LD HL,(FileEnd)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP HL
    LD DE,FileBuf
    LD A,B
    OR C
    JR Z,RunBackTailMoved
    LDIR
RunBackTailMoved:
    LD (FileEnd),DE
    LD A,0x1A
    LD (DE),A
    LD HL,MoreText
    CALL AnswerText
    LD HL,(OutRecords)
    CALL AnswerDec
    LD HL,TailText
    CALL AnswerText
    CALL FcbClear
    LD DE,Fcb
    LD C,19
    CALL Bdos                     ; the file goes
    LD HL,FileBuf
    CALL CountLines
    LD DE,40
    OR A
    SBC HL,DE
    JR NC,RunBackTailSkip
    LD HL,0
RunBackTailSkip:
    EX DE,HL
    LD HL,FileBuf
    CALL SkipLines
    LD DE,0xFFFF
    CALL AnswerLines
    JP RunBackStatus

; OutputSize: OutRecords = the records of the file in Fcb (BDOS 35); Carry
; when Load could not hold them below TopOfFiles.
OutputSize:
    CALL FcbClear
    LD DE,Fcb
    LD C,35
    CALL Bdos
    LD HL,(Fcb+33)
    LD (OutRecords),HL
    LD A,(Fcb+35)
    OR A
    SCF
    RET NZ
    LD HL,(TopOfFiles)
    LD DE,FileBuf
    OR A
    SBC HL,DE                     ; the room (below 32K)
    ADD HL,HL
    LD B,H                        ; ... in records
    LD HL,(OutRecords)
    LD A,H
    OR A
    SCF
    RET NZ
    LD A,L
    CP B
    CCF                           ; Carry: as many records as the room, or more
    RET

; AnswerLines: DE lines from HL to the answer, as they are.
AnswerLines:
    LD A,D
    OR E
    RET Z
    LD A,(HL)
    CP 0x1A
    RET Z
    PUSH HL
    LD BC,(FileEnd)
    OR A
    SBC HL,BC
    POP HL
    RET NC
AnswerLinesCopy:
    LD A,(HL)
    INC HL
    CP 0x1A
    RET Z
    CALL AnswerChar
    CP Lf
    JR NZ,AnswerLinesCopy
    DEC DE
    JR AnswerLines

; ---------------------------------------------------------------------------
; Paths and folders. FolderOf: HL = a path to a folder (C:/prog/z80, /src, C:,
; or empty: here). FileOf: HL = a path to a file. Both set Drive, Folder and
; Fcb (drive byte, the name for FileOf, S1 = 40h + the folder's user area,
; which the folder filter reads). Carry with the reason in the answer.
FolderOf:
    CALL PathStart
    RET C
    LD A,(HL)
    OR A
    JR Z,PathHere
    JP PathFolder
FileOf:
    CALL PathStart
    RET C
; The name is after the last '/'.
    LD (PathAt),HL
    LD D,H
    LD E,L
FileOfScan:
    LD A,(HL)
    OR A
    JR Z,FileOfName
    INC HL
    CP '/'
    JR NZ,FileOfScan
    LD D,H
    LD E,L
    JR FileOfScan
FileOfName:
    PUSH DE
    EX DE,HL
    LD DE,Fcb
    CALL Pattern
    POP DE
    LD HL,(PathAt)
    OR A
    SBC HL,DE
    JR Z,PathHere                 ; a name alone
    DEC DE                        ; the '/' before the name
    XOR A
    LD (DE),A
    LD HL,(PathAt)
    LD A,(HL)
    OR A
    JR NZ,PathFolder
    LD HL,RootName                ; "/NAME": the drive's /
    JR PathFolder
PathHere:
    LD A,(StartUser)
    LD (Folder),A
    JR PathMark
PathFolder:
    PUSH HL
    CALL MapLoad
    POP HL
    JR C,PathNoMap
    CALL MapFind
    JR C,PathNoFolder
PathMark:
    LD A,(Drive)
    INC A
    LD (Fcb),A
    LD A,(Folder)
    OR 0x40
    LD (Fcb+13),A
    OR A
    RET
PathNoMap:
PathNoFolder:
    LD HL,NoFolderText
    CALL AnswerText
    SCF
    RET
; PathStart: an optional "d:" (else the drive AGENT runs on). Out: HL past it.
PathStart:
    CALL Blanks
    LD A,(StartDrive)
    LD (Drive),A
    INC HL
    LD A,(HL)
    DEC HL
    CP ':'
    JR NZ,PathStartOk
    LD A,(HL)
    CALL Upper
    SUB 'A'
    CP 16
    JR NC,PathBad
    LD (Drive),A
    INC HL
    INC HL
PathStartOk:
    OR A
    RET
PathBad:
    LD HL,BadPathText
    CALL AnswerText
    SCF
    RET

; MapLoad: the drive's FOLDERS.CFG map (records 1 and 2) to Map. Carry when
; the drive has none.
MapLoad:
    LD HL,CfgFcb
    LD DE,Fcb2
    LD BC,12
    LDIR
    CALL Fcb2Clear
    LD A,(Drive)
    INC A
    LD (Fcb2),A
    LD A,0x40                     ; user 0, /
    LD (Fcb2+13),A
    LD DE,Fcb2
    LD C,15
    CALL Bdos
    INC A
    SCF
    RET Z
    LD DE,Map
    CALL Dma
    LD DE,Fcb2
    LD C,20
    CALL Bdos                     ; record 0, the header
    LD DE,Map
    CALL Dma
    LD DE,Fcb2
    LD C,20
    CALL Bdos
    LD DE,Map+128
    CALL Dma
    LD DE,Fcb2
    LD C,20
    CALL Bdos
    LD DE,Fcb2
    LD C,16
    CALL Bdos
    LD DE,0x0080
    CALL Dma
    OR A
    RET
; MapFind: HL = a folder's name (/prog/z80): Folder = its area. Carry if none.
MapFind:
    LD B,0
MapFindNext:
    PUSH BC
    PUSH HL
    LD A,B
    CALL MapName
    JR Z,MapFindOn
    EX DE,HL
    POP HL
    PUSH HL
    CALL SameText
    JR Z,MapFound
MapFindOn:
    POP HL
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,MapFindNext
    SCF
    RET
MapFound:
    POP HL
    POP BC
    LD A,B
    LD (Folder),A
    OR A
    RET
; MapName: A = an area; HL = its name in the map. Z when it has none.
MapName:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,Map
    ADD HL,DE
    LD A,(HL)
    OR A
    RET

; Subfolders: the folders right under Folder, to the answer (name/).
Subfolders:
    CALL MapLoad
    RET C
    LD A,(Folder)
    CALL MapName
    RET Z
    LD (FolderName),HL
    CALL StrLen
    LD A,C
    LD (FolderLen),A
    LD B,0
SubfolderNext:
    PUSH BC
    LD A,B
    CALL MapName
    JR Z,SubfolderOn
    LD DE,(FolderName)
    LD A,(FolderLen)
    LD C,A
    CP 1
    JR Z,SubfolderRoot            ; under /: any other
SubfolderCompare:
    LD A,(DE)
    CP (HL)
    JR NZ,SubfolderOn
    INC DE
    INC HL
    DEC C
    JR NZ,SubfolderCompare
    LD A,(HL)
    CP '/'
    JR NZ,SubfolderOn
    JR SubfolderShow
SubfolderRoot:
    INC HL
    LD A,(HL)
    OR A
    JR Z,SubfolderOn              ; / itself
SubfolderShow:
    CALL AnswerText               ; the rest of the name
    LD A,'/'
    CALL AnswerChar
    CALL AnswerLine
SubfolderOn:
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,SubfolderNext
    RET

; ---------------------------------------------------------------------------
; Files. Load: the file of Fcb to FileBuf; FileEnd. Carry, said, when it
; does not open or does not fit.
Load:
    CALL FcbClear
    LD DE,Fcb
    LD C,15
    CALL Bdos
    INC A
    JR NZ,LoadOpen
    LD HL,NoFileText
    CALL AnswerText
    SCF
    RET
LoadOpen:
    LD HL,FileBuf
LoadNext:
    LD (FileEnd),HL
    LD DE,(TopOfFiles)
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,LoadBig
    EX DE,HL
    CALL Dma
    LD DE,Fcb
    LD C,20
    CALL Bdos
    OR A
    LD HL,(FileEnd)
    JR NZ,LoadDone
    LD DE,128
    ADD HL,DE
    JR LoadNext
LoadDone:
    LD (HL),0x1A
    LD DE,0x0080
    CALL Dma
; The end is the first ^Z.
    LD HL,FileBuf
    LD DE,(FileEnd)
LoadEnd:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,LoadClosed
    LD A,(HL)
    CP 0x1A
    JR Z,LoadCut
    INC HL
    JR LoadEnd
LoadCut:
    LD (FileEnd),HL
LoadClosed:
    LD DE,Fcb
    LD C,16
    CALL Bdos
    OR A
    RET
LoadBig:
    LD DE,0x0080
    CALL Dma
    LD DE,Fcb
    LD C,16
    CALL Bdos
    LD HL,TooBigText
    CALL AnswerText
    SCF
    RET

; Save: FileBuf..FileEnd to the file of Fcb, by NAME.$$$; the old file kept
; as NAME.UN$ for undo. Carry, said, when the disk refuses.
Save:
    LD HL,(FileEnd)
    LD (HL),0x1A
    CALL TempName                 ; Fcb2 = NAME.$$$
    LD DE,Fcb2
    LD C,19
    CALL Bdos
    CALL Fcb2Clear
    LD DE,Fcb2
    LD C,22
    CALL Bdos
    INC A
    JP Z,SaveFull
    LD HL,FileBuf
SaveNext:
    PUSH HL
    LD DE,(FileEnd)
    OR A
    SBC HL,DE
    POP HL
    JR NC,SaveClose
    EX DE,HL
    PUSH DE
    CALL Dma
    LD DE,Fcb2
    LD C,21
    CALL Bdos
    POP HL
    OR A
    JR NZ,SaveFull
    LD DE,128
    ADD HL,DE
    JR SaveNext
SaveClose:
    LD DE,0x0080
    CALL Dma
    LD DE,Fcb2
    LD C,16
    CALL Bdos
; The old file to NAME.UN$ (the one before goes), NAME.$$$ to NAME.
    CALL UndoName
    LD DE,Fcb2
    LD C,19
    CALL Bdos
    CALL UndoName
    LD HL,Fcb
    LD DE,RenameFcb
    LD BC,16
    LDIR
    LD HL,Fcb2+1
    LD DE,RenameFcb+17
    LD BC,11
    LDIR
    CALL RenameMark
    LD DE,RenameFcb
    LD C,23
    CALL Bdos
    CALL TempName
    LD HL,Fcb2
    LD DE,RenameFcb
    LD BC,16
    LDIR
    LD HL,Fcb+1
    LD DE,RenameFcb+17
    LD BC,11
    LDIR
    CALL RenameMark
    LD DE,RenameFcb
    LD C,23
    CALL Bdos
    OR A
    RET
SaveFull:
    LD DE,0x0080
    CALL Dma
    LD HL,DiskFullText
    CALL AnswerText
    SCF
    RET

; RenameBack: NAME.UN$ (Fcb2) to NAME (Fcb).
RenameBack:
    CALL UndoName
    LD HL,Fcb2
    LD DE,RenameFcb
    LD BC,16
    LDIR
    LD HL,Fcb+1
    LD DE,RenameFcb+17
    LD BC,11
    LDIR
    CALL RenameMark
    LD DE,RenameFcb
    LD C,23
    JP Bdos
; RenameMark: the rename runs in the folder (S1 = 40h + its area).
RenameMark:
    LD A,(Folder)
    OR 0x40
    LD (RenameFcb+13),A
    XOR A
    LD (RenameFcb+12),A
    RET

; TempName, UndoName: Fcb2 = Fcb's file with the type $$$ or UN$.
TempName:
    LD HL,TempType
    JR OtherName
UndoName:
    LD HL,UndoType
OtherName:
    PUSH HL
    LD HL,Fcb
    LD DE,Fcb2
    LD BC,12
    LDIR
    POP HL
    LD DE,Fcb2+9
    LD BC,3
    LDIR
    JP Fcb2Clear

; NameList: the files of Fcb's pattern in its folder, to Names (11 bytes
; each); NameNext: the next into Fcb, carry when none is left.
NameList:
    LD HL,Names
    LD (NameAt),HL
    LD (NameEnd),HL
    LD C,17
NameListNext:
    CALL Search
    INC A
    RET Z
    DEC A
    CALL Entry
    LD A,(HL)
    CP 0xE5
    JR Z,NameListOn
    INC HL
    LD DE,(NameEnd)
    LD BC,11
    LDIR
    LD (NameEnd),DE
    LD HL,NamesTop
    OR A
    SBC HL,DE
    RET C
NameListOn:
    LD C,18
    JR NameListNext
NameNext:
    LD HL,(NameAt)
    LD DE,(NameEnd)
    OR A
    SBC HL,DE
    SCF
    RET Z
    ADD HL,DE
    LD DE,Fcb+1
    LD BC,11
    LDIR
    LD (NameAt),HL
    OR A
    RET

; Search: C = 17 or 18 with Fcb (the DMA at 80h). A = the entry or FFh.
Search:
    LD DE,0x0080
    PUSH BC
    CALL Dma
    POP BC
    LD DE,Fcb
    JP Bdos
; Entry: A = 0-3; HL = that directory entry in the DMA.
Entry:
    RRCA
    RRCA
    RRCA
    LD L,A
    LD H,0
    LD DE,0x0080
    ADD HL,DE
    RET

; Pattern: HL = a name (wildcards * and ?) to Fcb+1..11 at DE, blanks padded.
Pattern:
    INC DE
    LD B,8
    CALL PatternPart
    LD A,(HL)
    CP '.'
    JR NZ,PatternType
    INC HL
PatternType:
    LD B,3
PatternPart:
    LD A,(HL)
    CP '.'
    JR Z,PatternPad
    CP '*'
    JR Z,PatternStar
    OR A
    JR Z,PatternPad
    CP ' '+1
    JR C,PatternPad
    CALL Upper
    LD (DE),A
    INC HL
    INC DE
    DJNZ PatternPart
PatternSkip:
    LD A,(HL)
    CP '.'
    RET Z
    OR A
    RET Z
    INC HL
    JR PatternSkip
PatternStar:
    INC HL
    LD A,'?'
    JR PatternFill
PatternPad:
    LD A,' '
PatternFill:
    LD (DE),A
    INC DE
    DJNZ PatternFill
    RET

; ---------------------------------------------------------------------------
; Text helpers.
Blanks:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR Blanks
Upper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 0x20
    RET
; Word: Z when HL's text is the 0-ended word at DE (case ignored), alone.
Word:
    PUSH HL
WordNext:
    LD A,(DE)
    OR A
    JR Z,WordEnd
    LD B,A
    LD A,(HL)
    CALL Upper
    CP B
    JR NZ,WordDone
    INC HL
    INC DE
    JR WordNext
WordEnd:
    LD A,(HL)
    CP ' '+1
    CCF
    SBC A,A                       ; 0 (Z) when the word ends there
WordDone:
    POP HL
    RET
; SameText: Z when the 0-ended texts at DE and HL are the same, case ignored.
SameText:
    LD A,(DE)
    CALL Upper
    LD B,A
    LD A,(HL)
    CALL Upper
    CP B
    RET NZ
    OR A
    RET Z
    INC DE
    INC HL
    JR SameText
; SameUpper: Z when B bytes at HL, upper-cased, are the B bytes at DE.
SameUpper:
    LD A,(HL)
    CALL Upper
    EX DE,HL
    CP (HL)
    EX DE,HL
    RET NZ
    INC DE
    INC HL
    DJNZ SameUpper
    RET
; Same: Z when B bytes at DE and HL are the same.
Same:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ Same
    RET
; Match: Z when BC bytes at DE are at HL (case kept).
Match:
    LD A,B
    OR C
    RET Z
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DEC BC
    JR Match
; LineHas: Z when the line at HL holds the text at InBuf (OldLen), case
; ignored.
LineHas:
    LD A,(HL)
    CP Lf
    JR Z,LineHasNo
    CP 0x1A
    JR Z,LineHasNo
    PUSH HL
    LD DE,InBuf
    LD BC,(OldLen)
LineHasCompare:
    LD A,B
    OR C
    JR Z,LineHasYes
    LD A,(DE)
    CALL Upper
    PUSH BC
    LD B,A
    LD A,(HL)
    CALL Upper
    CP B
    POP BC
    JR NZ,LineHasOn
    INC DE
    INC HL
    DEC BC
    JR LineHasCompare
LineHasYes:
    POP HL
    XOR A
    RET
LineHasOn:
    POP HL
    INC HL
    JR LineHas
LineHasNo:
    OR 1
    RET
; LineEnd: HL past the line it is in.
LineEnd:
    LD A,(HL)
    CP 0x1A
    RET Z
    INC HL
    CP Lf
    RET Z
    JR LineEnd
; SkipLines: DE lines past HL.
SkipLines:
    LD A,D
    OR E
    RET Z
    CALL LineEnd
    DEC DE
    JR SkipLines
; CountLines: HL = the lines from HL to FileEnd (a last line without its end
; counts).
CountLines:
    LD BC,0
    LD DE,(FileEnd)
CountNext:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,CountDone
    LD A,(HL)
    INC HL
    CP Lf
    JR NZ,CountNext
    INC BC
    LD A,1
    LD (Ended),A
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,CountExact
    XOR A
    LD (Ended),A
    JR CountNext
CountDone:
    LD A,(Ended)
    OR A
    JR NZ,CountExact
    LD HL,FileBuf
    LD DE,(FileEnd)
    OR A
    SBC HL,DE
    JR Z,CountExact
    INC BC
CountExact:
    XOR A
    LD (Ended),A
    LD H,B
    LD L,C
    RET
; LineOf: HL = the number of the line at DE, counted from HL.
LineOf:
    LD BC,1
LineOfNext:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,LineOfDone
    LD A,(HL)
    INC HL
    CP Lf
    JR NZ,LineOfNext
    INC BC
    JR LineOfNext
LineOfDone:
    LD H,B
    LD L,C
    RET
; AnswerFirstLine: the first line of the 0-ended text at HL.
AnswerFirstLine:
    LD A,(HL)
    OR A
    RET Z
    CP Cr
    RET Z
    CP Lf
    RET Z
    CALL AnswerChar
    INC HL
    JR AnswerFirstLine
; AnswerName: the 11-byte name at HL as NAME.EXT. Keeps HL.
AnswerName:
    PUSH HL
    LD B,8
AnswerNamePart:
    LD A,(HL)
    AND 0x7F
    CP ' '
    CALL NZ,AnswerChar
    INC HL
    DJNZ AnswerNamePart
    LD A,(HL)
    AND 0x7F
    CP ' '
    JR Z,AnswerNameDone
    LD A,'.'
    CALL AnswerChar
    LD B,3
AnswerNameType:
    LD A,(HL)
    AND 0x7F
    CP ' '
    CALL NZ,AnswerChar
    INC HL
    DJNZ AnswerNameType
AnswerNameDone:
    POP HL
    RET
; StrLen: BC = the length of the 0-ended text at HL. Keeps HL.
StrLen:
    PUSH HL
    LD BC,0
StrLenNext:
    LD A,(HL)
    OR A
    JR Z,StrLenDone
    INC HL
    INC BC
    JR StrLenNext
StrLenDone:
    POP HL
    RET
; Length: BC = the length of HL's text (to its 0). Keeps HL.
Length EQU StrLen
; CopyZ: the 0-ended text at HL to DE, its 0 too. Out: DE past the 0.
CopyZ:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    OR A
    JR NZ,CopyZ
    RET
; ToDec: HL in decimal at DE, 0-ended.
ToDec:
    LD B,0
    LD IX,DecPowers
ToDecDigit:
    LD C,(IX+0)
    LD A,(IX+1)
    OR C
    JR Z,ToDecLast
    PUSH DE
    LD D,(IX+1)
    LD E,C
    LD A,'0'-1
ToDecCount:
    INC A
    OR A
    SBC HL,DE
    JR NC,ToDecCount
    ADD HL,DE
    POP DE
    INC IX
    INC IX
    CP '0'
    JR NZ,ToDecPut
    INC B
    DEC B
    JR Z,ToDecDigit
ToDecPut:
    LD B,1
    LD (DE),A
    INC DE
    JR ToDecDigit
ToDecLast:
    LD A,L
    ADD A,'0'
    LD (DE),A
    INC DE
    XOR A
    LD (DE),A
    RET
DecPowers: DW 10000,1000,100,10,0

; ---------------------------------------------------------------------------
; The console.
Print:
    LD C,9
    JP Bdos
; PrintN: B bytes at HL (B may be 0).
PrintN:
    LD A,B
    OR A
    RET Z
PrintNNext:
    PUSH BC
    PUSH HL
    LD E,(HL)
    LD C,2
    CALL Bdos
    POP HL
    POP BC
    INC HL
    DJNZ PrintNNext
    RET
PrintDec:
    LD DE,DecBuf
    PUSH DE
    CALL ToDec
    POP HL
    CALL StrLen
    LD B,C
    JR PrintN
NewLine:
    LD DE,CrLf
    JR Print

; Console: the console's size and kind for START: the X2 card's console when
; CON: is on it (its columns from the card, rows 30, or 64 in MODE 2), else
; the HC console, 64 x 24.
Console:
    LD A,64
    LD (StartColumns),A
    LD A,24
    LD (StartRows),A
    XOR A
    LD (Colours),A
    LD (StartConsole),A
    CALL VgaIsConsole
    RET NZ
    CALL VgaFind
    RET NZ
    LD A,1
    LD (Colours),A
    LD (StartConsole),A
    LD HL,(VgaColumns)
    LD A,H
    OR A
    LD A,255
    JR NZ,ConsoleWide
    LD A,L
ConsoleWide:
    LD (StartColumns),A
    LD A,(VgaMode)
    CP 2
    LD A,64
    JR Z,ConsoleRows
    LD A,30
ConsoleRows:
    LD (StartRows),A
    RET

; ---------------------------------------------------------------------------
; The card. Card: A = op, HL = the payload, B = its length (0-60). Out: Z when
; the card answered, its reply in x6_reply; NZ, said, when it did not.
Card:
    PUSH HL
    LD HL,Request
    LD (HL),1
    INC HL
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    LD (HL),0
    INC HL
    EX DE,HL
    POP HL
    LD A,B
    OR A
    JR Z,CardSend
    LD C,B
    LD B,0
    PUSH BC
    LDIR
    POP BC
    LD B,C
CardSend:
    LD A,B
    ADD A,4
    LD D,A
    LD HL,Request
    CALL x6_call
    OR A
    RET Z
    LD DE,NoCardText
    CALL Print
    OR 1
    RET

; EnsureDriver: HELLO; when nothing answers, the driver started as NETX6
; does (x6.start.inc), and HELLO again. Z when the card answers.
EnsureDriver:
    CALL Hello
    RET Z
    CALL x6_start
    CP 2
    JR NC,EnsureNone
    CALL Hello
    RET Z
EnsureNone:
    LD DE,NoDriverText
    CALL Print
    OR 1
    RET
Hello:
    LD A,0
    LD B,0
    CALL CardQuiet
    RET NZ
    LD A,(x6_reply+2)
    OR A
    RET
CardQuiet:
    LD HL,Request
    LD (HL),1
    INC HL
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    LD D,4
    LD HL,Request
    CALL x6_call
    OR A
    RET

Dma:
    LD C,26
    JP Bdos
FcbClear:
    LD A,(Folder)
    OR 0x40
    LD (Fcb+13),A
    LD HL,Fcb+12
    LD (HL),0
    LD HL,Fcb+14
    LD B,22
FcbClearNext:
    LD (HL),0
    INC HL
    DJNZ FcbClearNext
    RET
Fcb2Clear:
    LD A,(Folder)
    OR 0x40
    LD (Fcb2+13),A
    LD HL,Fcb2+12
    LD (HL),0
    LD HL,Fcb2+14
    LD B,22
Fcb2ClearNext:
    LD (HL),0
    INC HL
    DJNZ Fcb2ClearNext
    RET

Help:
    LD DE,HelpText
SayLeave:
    CALL Print
Leave:
    LD C,0
    JP Bdos

; ---------------------------------------------------------------------------
TitleText:     DB "AGENT  $"
CtxText:       DB "  ctx $"
PercentText:   DB "%",Cr,Lf,'$'
PromptText:    DB "> $"
CrLf:          DB Cr,Lf,'$'
ForgotText:    DB "(a new conversation)",Cr,Lf,'$'
TokensText:    DB " tokens of $"
CompactText:   DB ", compacted $"
ErrorText:     DB "AGENT: $"
NoModelText:   DB "AGENT: no model is set; the App's settings name one (Machine agent).",Cr,Lf,'$'
GatewayOffText: DB "AGENT: the network gateway is off; switch it on in the App.",Cr,Lf,'$'
RefusedText:   DB "AGENT: the card refused.",Cr,Lf,'$'
NoCardText:    DB "AGENT: the X6 card does not answer.",Cr,Lf,'$'
NoDriverText:  DB "AGENT: the X6 driver does not answer (NETX6 starts it).",Cr,Lf,'$'
HelpText:      DB "AGENT: a coding agent on this machine. AGENT starts it; type a",Cr,Lf
               DB "request and Enter. /new forgets, /ctx shows the context, /bye leaves.",Cr,Lf
               DB "A key while it works stops the turn. D:/docs/cpm/AGENT.HCD tells more.",Cr,Lf,'$'
NoToolText:    DB "no such tool",0
LinesText:     DB "lines ",0
OfText:        DB " of ",0
WrittenText:   DB " lines written",0
NotFoundText:  DB "the old text is not in the file",0
TimesText:     DB " places hold the old text; give more of it",0
MinusText:     DB ": -",0
PlusText:      DB " +",0
LineSep:       DB "): ",0
NoUndoText:    DB "nothing to undo",0
PutBackText:   DB "put back",0
TooLongText:   DB "the command is too long",0
MoreText:      DB "... (",0
LinesEnd:      DB " lines in all)",Cr,Lf,0
TailText:      DB " records of output: only its end is kept)",Cr,Lf,0
StatusText:    DB "status ",0
NoFolderText:  DB "no such folder",0
BadPathText:   DB "not a path",0
NoFileText:    DB "no such file",0
TooBigText:    DB "the file is too large to hold",0
DiskFullText:  DB "the disk refused the write",0
AllFiles:      DB "*.*",0
RootName:      DB "/",0
HcasmWord:     DB "HCASM ",0
DotAsm:        DB ".ASM"
AgentWord:     DB "AGENT",0
TempType:      DB "$$$"
UndoType:      DB "UN$"
WordBye:       DB "/BYE",0
WordNew:       DB "/NEW",0
WordCtx:       DB "/CTX",0
CfgFcb:        DB 0,"FOLDERS CFG"

    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "x6.client.inc"
    INCLUDE "x6.start.inc"

; Working storage.
Back:         DB 0
TopOfFiles:   DW 0
Empties:      DB 0
Stopped:      DB 0
CardState:    DB 0
Colours:      DB 0
Ended:        DB 0
StartFrame:
StartColumns: DB 64
StartRows:    DB 24
StartFlags:   DB 0
StartDrive:   DB 0
StartUser:    DB 0
StartConsole: DB 0
Drive:        DB 0
Folder:       DB 0
FolderLen:    DB 0
ToolLetter:   DB 0
GiveFlags:    DB 0
ToolArg1:     DW 1
ToolArg2:     DW 200
FolderName:   DW 0
PathAt:       DW 0
InEnd:        DW 0
AnsEnd:       DW 0
FileEnd:      DW 0
Lines:        DW 0
OutRecords:   DW 0
TailFrom:     DW 0
LastLine:     DW 0
LineNo:       DW 0
OldText:      DW 0
OldLen:       DW 0
NewText:      DW 0
NewLen:       DW 0
Found:        DW 0
At:           DW 0
NameAt:       DW 0
NameEnd:      DW 0
GrepAt:       DW 0
DecBuf:       DS 8,0
LastName:     DS 11,0
BackName:     DS 16,0
Request:      DS 64,0
Frame:        DS 61,0
Line:         DS 130,0
Fcb:          DS 36,0
Fcb2:         DS 36,0
RenameFcb:    DS 36,0
Map:          DS 256,0
Job:          DS 260,0
              DS 256,0
StackTop:
; Past the program's bytes: the answer, the names of a grep, a tool's input,
; and a file, up to below the BDOS (TopOfFiles, from 0006h at the start).
AnsMax        EQU 8192
AnsBuf        EQU $
Names         EQU AnsBuf+AnsMax+2
NamesTop      EQU Names+0x0800
InBuf         EQU NamesTop
FileBuf       EQU InBuf+InMax+2
    ASSERT FileBuf + 0x2000 < 0xA000
