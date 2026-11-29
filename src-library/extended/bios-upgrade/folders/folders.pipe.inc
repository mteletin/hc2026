; ===========================================================================
; folders.pipe.inc -- redirection and pipes (shell v2)
;
; What it is:  the v2 shell's "a > file", "a >> file", "a < file" and "a | b"
;              (system v2). CP/M runs one program at a time, so they work as
;              MS-DOS's did: the stub in
;              front of the BDOS (v2/bdos.stub.inc, call 112) captures a
;              command's console output into paged RAM, or feeds its console
;              input from there, and both survive the warm boot that ends the
;              command. At the next prompt the shell finishes the job: it writes
;              the capture to the file, or feeds it to the second command of a
;              pipe, or switches the pipe off. Captured output carries no hc-term
;              colours (DIR asks, folders.ls.inc).
; Builds:      included by folders.shell.inc when FolderV2 is set.
; Interface:   PipeParse: HL = the line to run (zero-ended, in CcpInput+2);
;              takes a "> name", ">> name", "< name" or "| command" off it
;              and sets the pipe up; returns HL at the line, or jumps to
;              CcpError.
;              PipeAfter: at every prompt, before anything is printed.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
PipeOff         EQU 0
PipeCapture     EQU 1
PipeFeed        EQU 2
PipeNextByte    EQU 3
PipeAppend      EQU 4
PipeModeQuery   EQU 6
; The note the pipe keeps for the shell across a warm boot.
PipeNoteKind    EQU PipeNoteBuf       ; 0 none, 1 write the file, 2 append to it, 3 run the command
PipeNoteFcb     EQU PipeNoteBuf+1     ; the file (36 bytes)
PipeNoteLine    EQU PipeNoteBuf+40    ; the command, zero-ended (up to 87 characters)

PipeCall:
    LD C,PipeFunction
    JP 5

; PipeParse: the first "|", ">" or "<" in the line decides. The second
; command of a pipe, already fed, takes no sign of its own: one pipe buffer.
PipeParse:
    PUSH HL
PipeParseScan:
    LD A,(HL)
    OR A
    JR Z,PipeParseNone
    CP '|'
    JR Z,PipeParseSign
    CP '>'
    JR Z,PipeParseSign
    CP '<'
    JR Z,PipeParseSign
    INC HL
    JR PipeParseScan
PipeParseNone:
    POP HL
    RET
PipeParseSign:
    PUSH HL
    LD E,PipeModeQuery
    CALL PipeCall
    POP HL
    CP PipeFeed
    JP Z,PipeParseError
    LD A,(HL)
    LD (HL),0
    INC HL
    CP '>'
    JR Z,PipeParseOut
    CP '<'
    JR Z,PipeParseIn
; a | b: b waits in the note; a's output is captured.
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JP Z,PipeParseError
    CALL PipeNoteClear
    LD A,3
    LD (PipeNoteKind),A
    LD DE,PipeNoteLine
    LD B,87
PipeParseCopy:
    LD A,(HL)
    LD (DE),A
    OR A
    JR Z,PipeParseCopied
    INC HL
    INC DE
    DJNZ PipeParseCopy
    XOR A
    LD (DE),A
PipeParseCopied:
    CALL PipeStartCapture
    JR PipeParseDone
; a > file, a >> file: the file waits in the note; a's output is captured.
PipeParseOut:
    LD C,1
    LD A,(HL)
    CP '>'
    JR NZ,PipeParseOutName
    INC HL
    INC C
PipeParseOutName:
    PUSH BC
    CALL PipeNoteClear
    LD DE,PipeNoteFcb
    CALL PipeParseName
    POP BC
    JP NZ,PipeParseError
    LD A,C
    LD (PipeNoteKind),A
    CALL PipeStartCapture
    JR PipeParseDone
; a < file: the file into the pipe now, then fed to a.
PipeParseIn:
    LD DE,PipeFcb
    CALL PipeParseName
    JP NZ,PipeParseError
    CALL PipeNoteClear
    CALL PipeNoteStore
    LD E,PipeCapture
    CALL PipeCall
    LD E,PipeOff
    CALL PipeCall
    CALL PipeLoadFile
    JP NZ,PipeParseError
    LD E,PipeFeed
    CALL PipeCall
PipeParseDone:
; Trailing blanks before the sign go too.
    POP HL
    PUSH HL
PipeParseEnd:
    LD A,(HL)
    OR A
    JR Z,PipeParseTrim
    INC HL
    JR PipeParseEnd
PipeParseTrim:
    POP DE
    PUSH DE
    OR A
    SBC HL,DE
    JR Z,PipeParseTrimmed
    ADD HL,DE
    DEC HL
    LD A,(HL)
    CP ' '
    JR NZ,PipeParseTrimmed
    LD (HL),0
    JR PipeParseTrim
PipeParseTrimmed:
    POP HL
    RET
PipeParseError:
    POP HL
    LD E,PipeOff
    CALL PipeCall
    JP CcpError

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

; PipeStartCapture: the note kept, then capture from empty.
PipeStartCapture:
    CALL PipeNoteStore
    LD E,PipeCapture
    JP PipeCall

; PipeLoadFile: the file named in PipeFcb into the pipe, up to its ^Z. NZ when
; it cannot be opened.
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

; PipeAfter: what the last command left in the pipe.
PipeAfter:
    LD E,PipeModeQuery
    CALL PipeCall
    OR A
    RET Z
    PUSH AF
    LD E,PipeOff
    CALL PipeCall
    POP AF
    CP PipeCapture
    RET NZ
    CALL PipeNoteFetch
    LD A,(PipeNoteKind)
    CP 1
    JR Z,PipeWriteFile
    CP 2
    JR Z,PipeWriteFile
    CP 3
    RET NZ
; The second command of a pipe: fed from the capture, as if typed.
    XOR A
    LD (PipeNoteKind),A
    CALL PipeNoteStore
    LD E,PipeFeed
    CALL PipeCall
    LD HL,PipeNoteLine
    LD DE,CcpInput+2
    LD B,0
PipeAfterCopy:
    LD A,(HL)
    LD (DE),A
    OR A
    JR Z,PipeAfterRun
    INC HL
    INC DE
    INC B
    JR PipeAfterCopy
PipeAfterRun:
    LD A,B
    LD (CcpInput+1),A
    POP HL
    JP CcpLineRead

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
    LD C,PipeFunction+1
    CALL 5
    POP HL
    RET
PipeNoteFetch:
    LD DE,PipeNoteBuf
    LD C,PipeFunction+2
    JP 5

PipeEnded: DB 0
PipeFcb: DEFS 36,0
PipeNoteBuf: DEFS 128,0
