; ===========================================================================
; folders.pipe.inc -- pipelines, redirection and command lists (CP/M 2.9)
;
; What it is:  the shell's side of CP/M 2.9 (hc2000-cpm-29), grown from shell
;              v2's one sign a line: pipelines of any length, < > >> on every
;              command, ; and &&. CP/M runs one program at a time, so a line
;              runs a command at a time, as MS-DOS ran its pipes: the line is
;              the job, kept in the BDOS's page (call 119, ../v2/cpm29.inc),
;              which hands the commands back one by one. The stub in front of
;              the BDOS (../v2/bdos.stub.inc, call 112) captures a command's
;              console output into one of two runs of paged RAM, and feeds its
;              input from the other; both survive the warm boot that ends a
;              command. At the next prompt the shell finishes the command (its
;              capture to its file) and takes the next one, before any prompt
;              shows. Captured output carries no hc-term colours (DIR asks,
;              folders.ls.inc).
; Builds:      included by folders.shell.inc when FolderV2 is set.
; Interface:   PipeLine: from CcpLineRead, the line in CcpInput (zero-ended at
;              its count): it becomes the job and its first command runs.
;              PipeAfter: at every prompt, before anything is printed; it
;              runs the job's next command instead of returning, when there
;              is one.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
PipeOff         EQU 0
PipeCapture     EQU 1
PipeFeed        EQU 2
PipeNextByte    EQU 3
PipeAppend      EQU 4
PipeModeQuery   EQU 6
PipeBoth        EQU 7
PipeRolesSet    EQU 8
; The note the pipe keeps for the shell across a warm boot (in the BDOS's page).
PipeNoteKind    EQU PipeNoteBuf       ; 0 none, 1 write the file, 2 append to it
PipeNoteFcb     EQU PipeNoteBuf+1     ; the file (36 bytes)
PipeNoteRun     EQU PipeNoteBuf+40    ; the run the command was captured into

PipeCall:
    LD C,PipeFunction
    JP 5

; PipeLine: the line becomes the job; its first command comes back in CcpInput.
PipeLine:
    LD DE,CcpInput
    LD C,JobFunction
    CALL 5
; PipeSetup: 119's answer in HL: L = 0xFF, no command (the prompt again); else
; H says how it runs (../v2/cpm29.inc) and, with bit 7, L where it runs.
PipeSetup:
    LD A,L
    INC A
    JP Z,CcpPrompt
    LD A,H
    LD (PipeHow),A
    RLCA
    JR NC,PipeSetupHere
; The folder a run-and-come-back started from, before its line back runs.
    LD A,L
    LD (4),A
    PUSH AF
    AND 0x0F
    LD E,A
    LD C,14
    CALL 5
    POP AF
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    LD E,A
    LD C,32
    CALL 5
    CALL FolderLoadMap
PipeSetupHere:
    LD A,(PipeHow)
    RRCA
    RRCA
    RRCA
    RRCA
    RRCA
    AND 3
    LD (PipeRoles),A
; Into a file: its name in the note, for the prompt that ends the command.
    CALL PipeNoteClear
    LD A,(PipeHow)
    BIT 2,A
    JR Z,PipeSetupNoOut
    LD HL,CcpInput+2
    CALL PipeNameAfter
    CALL PipeNameAfter
    LD DE,PipeNoteFcb
    CALL PipeParseName
    JR NZ,PipeSetupError
    LD A,(PipeHow)
    AND 0x08
    LD A,1
    JR Z,PipeSetupKind
    INC A
PipeSetupKind:
    LD (PipeNoteKind),A
    LD A,(PipeRoles)
    AND 1
    LD (PipeNoteRun),A
PipeSetupNoOut:
    CALL PipeNoteStore
; From a file: the file into the feeding run, which captures it first.
    LD A,(PipeHow)
    BIT 4,A
    JR Z,PipeSetupNoIn
    LD HL,CcpInput+2
    CALL PipeNameAfter
    LD DE,PipeFcb
    CALL PipeParseName
    JR NZ,PipeSetupError
    LD A,(PipeRoles)
    AND 2
    LD D,A
    RRCA
    OR D
    LD D,A
    LD E,PipeRolesSet
    CALL PipeCall
    LD E,PipeCapture
    CALL PipeCall
    LD E,PipeOff
    CALL PipeCall
    CALL PipeLoadFile
    JR NZ,PipeSetupError
PipeSetupNoIn:
    LD A,(PipeRoles)
    LD D,A
    LD E,PipeRolesSet
    CALL PipeCall
    LD A,(PipeHow)
    AND 3
    CP 3
    JR NZ,PipeSetupMode
    LD A,PipeBoth
PipeSetupMode:
    LD E,A
    CALL PipeCall
    LD HL,CcpInput+2
    CALL CcpSkipSpaces
    OR A
    JP Z,CcpPrompt
    JP CcpJobRun
PipeSetupError:
    LD E,PipeOff
    CALL PipeCall
    CALL PipeNoteClear
    CALL PipeNoteStore
    JP CcpError

; PipeNameAfter: HL past the next 0.
PipeNameAfter:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,PipeNameAfter
    RET

; PipeParseName: one file name at HL into the FCB at DE, and nothing after
; it. NZ for none, a bad one, a wildcard, or more text.
PipeParseName:
    CALL CcpSkipSpaces
    PUSH DE
    CALL CcpParseFcb
    POP DE
    OR A
    RET NZ
    INC DE
    LD A,(DE)
    CP ' '
    JR Z,PipeParseNameBad
    LD B,11
PipeParseNameNext:
    LD A,(DE)
    CP '?'
    JR Z,PipeParseNameBad
    INC DE
    DJNZ PipeParseNameNext
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    RET
PipeParseNameBad:
    OR 1
    RET

; PipeLoadFile: the file named in PipeFcb into the capturing run, up to its
; ^Z. NZ when it cannot be opened.
PipeLoadFile:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,PipeFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR NZ,PipeLoadRecord
    OR A
    RET
PipeLoadRecord:
    LD DE,PipeFcb
    LD C,20
    CALL 5
    OR A
    JR NZ,PipeLoadDone
    LD HL,0x0080
    LD B,128
PipeLoadByte:
    LD A,(HL)
    CP 0x1A
    JR Z,PipeLoadDone
    PUSH HL
    PUSH BC
    LD D,A
    LD E,PipeAppend
    CALL PipeCall
    POP BC
    POP HL
    INC HL
    DJNZ PipeLoadByte
    JR PipeLoadRecord
PipeLoadDone:
    LD DE,PipeFcb
    LD C,16
    CALL 5
    XOR A
    RET

; PipeAfter: what the last command left: its capture to its file; then the
; line's next command, if a key was not pressed.
PipeAfter:
    LD E,PipeModeQuery
    CALL PipeCall
    OR A
    JR Z,PipeAfterJob
    LD E,PipeOff
    CALL PipeCall
    CALL PipeNoteFetch
    LD A,(PipeNoteKind)
    OR A
    JR Z,PipeAfterJob
; The capture read back from its run (feeding and capturing roles both on it).
    LD A,(PipeNoteRun)
    LD D,A
    RLCA
    OR D
    LD D,A
    LD E,PipeRolesSet
    CALL PipeCall
    LD A,(PipeNoteKind)
    CALL PipeWriteFile
    CALL PipeNoteClear
    CALL PipeNoteStore
PipeAfterJob:
    LD A,0xFF
    LD (CcpInput+1),A
    LD DE,CcpInput
    LD C,JobFunction
    CALL 5
    LD A,L
    INC A
    RET Z
; A key pressed between the commands stops the rest of the line.
    PUSH HL
    LD C,11
    CALL 5
    POP HL
    OR A
    JR Z,PipeAfterRun
    LD C,1
    CALL 5
    LD A,0xFE
    LD (CcpInput+1),A
    LD DE,CcpInput
    LD C,JobFunction
    CALL 5
    RET
PipeAfterRun:
    POP DE
    JP PipeSetup

; PipeWriteFile: A = 1, the capture to the file in the note, ended with ^Z;
; A = 2, after the file's text, at its first ^Z (a new file if there is none).
; A random read leaves the file at the record it read, so the sequential
; writes that follow start by writing that record back, text and capture.
PipeWriteFile:
    PUSH AF
    LD DE,0x0080
    LD C,26
    CALL 5
    CALL PipeWriteFcb
    POP AF
    CP 2
    JR NZ,PipeWriteNew
    LD DE,PipeNoteFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,PipeWriteMake
    LD DE,PipeNoteFcb
    LD C,35
    CALL 5
    LD HL,(PipeNoteFcb+33)
    LD A,H
    OR L
    JR Z,PipeWriteStart
    DEC HL
    LD (PipeNoteFcb+33),HL
    LD DE,PipeNoteFcb
    LD C,33
    CALL 5
    OR A
    JR NZ,PipeWriteStart
    LD HL,0x0080
    LD B,128
PipeWriteFind:
    LD A,(HL)
    CP 0x1A
    JR Z,PipeWriteFrom
    INC HL
    DJNZ PipeWriteFind
; The last record is full: read past it, the capture starts the next one.
    LD DE,PipeNoteFcb
    LD C,20
    CALL 5
    JR PipeWriteStart
PipeWriteNew:
    LD DE,PipeNoteFcb
    LD C,19
    CALL 5
    CALL PipeWriteFcb
PipeWriteMake:
    LD DE,PipeNoteFcb
    LD C,22
    CALL 5
    CP 0xFF
    RET Z
PipeWriteStart:
    LD HL,0x0080
    LD B,128
PipeWriteFrom:
    XOR A
    LD (PipeEnded),A
    JR PipeWriteFill
PipeWriteRecord:
    LD HL,0x0080
    LD B,128
PipeWriteFill:
    LD A,(PipeEnded)
    OR A
    LD A,0x1A
    JR NZ,PipeWritePut
    PUSH HL
    PUSH BC
; A = the byte, B = 1 at the end (HL = both).
    LD E,PipeNextByte
    CALL PipeCall
    LD D,A
    LD A,B
    POP BC
    POP HL
    OR A
    LD A,D
    JR Z,PipeWritePut
    LD A,1
    LD (PipeEnded),A
    LD A,0x1A
PipeWritePut:
    LD (HL),A
    INC HL
    DJNZ PipeWriteFill
    LD DE,PipeNoteFcb
    LD C,21
    CALL 5
    LD A,(PipeEnded)
    OR A
    JR Z,PipeWriteRecord
    LD DE,PipeNoteFcb
    LD C,16
    JP 5

; PipeWriteFcb: the note's FCB from its extent on cleared, as a fresh open
; or make wants it.
PipeWriteFcb:
    LD HL,PipeNoteFcb+12
    LD B,24
PipeWriteFcbNext:
    LD (HL),0
    INC HL
    DJNZ PipeWriteFcbNext
    RET

; The note: cleared, kept in the pipe (call 113), fetched back (call 114).
PipeNoteClear:
    PUSH HL
    LD HL,PipeNoteBuf
    LD B,128
PipeNoteClearNext:
    LD (HL),0
    INC HL
    DJNZ PipeNoteClearNext
    POP HL
    RET
PipeNoteStore:
    PUSH HL
    LD DE,PipeNoteBuf
    LD C,NoteInFunction
    CALL 5
    POP HL
    RET
PipeNoteFetch:
    LD DE,PipeNoteBuf
    LD C,NoteOutFunction
    JP 5

PipeEnded: DB 0
PipeHow: DB 0
PipeRoles: DB 0
PipeFcb: DEFS 36,0
PipeNoteBuf: DEFS 128,0
