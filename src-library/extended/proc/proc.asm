; ===========================================================================
; proc.asm -- PROC.COM: side processes from the command line
;              (hc2000-side-processes)
;
; What it is:  the shell's side of side processes: PROC RUN NAME starts
;              NAME.SZ on a free side Z80 and says its pid; PROC PS lists
;              them; PROC KILL n stops one and frees its unit; PROC OUT n
;              shows its output so far; PROC FG n shows it as it comes and
;              waits for the process to end (a key leaves it running); PROC
;              SEND n TEXT gives it a message; PROC SZ NAME makes NAME.SZ of a
;              CP/M program, NAME.COM (a Turbo Pascal one from TPC, say): it
;              runs on a side Z80 with CP/M around it (szcpm.inc), its console
;              the process's output and messages. The shell runs NAME & as
;              PROC RUN NAME, and PS, KILL, OUT and FG are its aliases.
; Builds:      PROC.COM (hc build, target hc2000-v2), C:/bin.
; Runs on:     the extended HC2000's full workstation (CP/M 2.9, the X5
;              controller); without them it says so.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    ORG 0x0100
    JP Main

    INCLUDE "proclib.inc"

Bdos        EQU 5
Fcb1        EQU 0x5C
Fcb2        EQU 0x6C
Tail        EQU 0x80

Main:
    LD SP,Stack
    LD HL,Fcb1+1
    LD DE,WordRun
    CALL Same4
    JP Z,DoRun
    LD DE,WordPs
    CALL Same4
    JP Z,DoPs
    LD DE,WordKill
    CALL Same4
    JP Z,DoKill
    LD DE,WordOut
    CALL Same4
    JP Z,DoOut
    LD DE,WordFg
    CALL Same4
    JP Z,DoFg
    LD DE,WordSend
    CALL Same4
    JP Z,DoSend
    LD DE,WordSz
    CALL Same4
    JP Z,DoSz
    LD DE,UsageText
    JP SayEnd

; Same4: Z when the 4 characters at HL are those at DE.
Same4:
    PUSH HL
    LD B,4
Same4Next:
    LD A,(DE)
    CP (HL)
    JR NZ,Same4Done
    INC DE
    INC HL
    DJNZ Same4Next
Same4Done:
    POP HL
    RET

; --- RUN NAME: NAME.SZ from the second argument.
DoRun:
    LD HL,Fcb2
    LD DE,RunFcb
    LD BC,16
    LDIR
    LD A,(RunFcb+1)
    CP ' '
    LD DE,UsageText
    JP Z,SayEnd
    LD HL,ExtSz
    LD DE,RunFcb+9
    LD BC,3
    LDIR
    XOR A
    LD (RunFcb+12),A
    LD (RunFcb+32),A
    LD DE,RunFcb
    LD HL,RunFcb+1
    CALL ProcSpawn
    JR C,RunFailed
    LD (RunUnit),DE
    PUSH AF
    LD A,'['
    CALL Putc
    POP AF
    CALL PutDec
    LD DE,RunText1
    CALL Say
    LD HL,RunFcb+1
    LD B,8
    CALL PutName
    LD DE,RunText2
    CALL Say
    LD A,(RunUnit)
    CALL PutDec
    JP NewLineEnd
RunFailed:
    LD HL,WhyTable
    DEC A
    ADD A,A
    LD E,A
    LD D,0
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    JP SayEnd

; --- PS: every process, by unit.
DoPs:
    CALL ProcClock
    LD DE,PsHead
    CALL Say
    LD A,1
PsNext:
    LD (PsUnit),A
    CALL ProcState
    JR C,PsSkip
    LD A,(ProcInfo+1)
    CALL PutDec3
    LD A,' '
    CALL Putc
    LD HL,ProcInfo+2
    LD B,8
    CALL PutChars
    LD A,' '
    CALL Putc
    LD A,(PsUnit)
    CALL PutDec3
    LD A,' '
    CALL Putc
    LD A,(ProcInfo)
    CP 3
    LD DE,StateKilled
    JR Z,PsState
    CP 2
    JR Z,PsEnded
    LD A,(ProcInfo+14)
    AND 1
    LD DE,StateWaiting
    JR NZ,PsState
    LD DE,StateRunning
PsState:
    CALL Say
    JR PsBytes
PsEnded:
    LD DE,StateEnded
    CALL Say
    LD A,(ProcInfo+13)
    CALL PutDec3
PsBytes:
    LD A,' '
    CALL Putc
    LD HL,(ProcInfo+21)
    CALL PutDec16
    LD A,'s'
    CALL Putc
    LD A,' '
    CALL Putc
    LD HL,(ProcInfo+15)
    CALL PutDec16
    CALL NewLine
PsSkip:
    LD A,(PsUnit)
    INC A
    CP 17
    JR C,PsNext
    JP 0

; --- KILL n
DoKill:
    CALL ArgPid
    CALL ProcKill
    JP C,NoSuch
    LD DE,KilledText
    JP SayEnd

; --- OUT n: what has come so far.
DoOut:
    CALL ArgPid
    LD (OutPid),A
    CALL ProcFind
    JP C,NoSuch
OutMore:
    CALL OutPiece
    LD A,B
    OR C
    JR NZ,OutMore
    JP 0

; OutPiece: up to 128 bytes of the process OutPid to the console. BC = how
; many there were.
OutPiece:
    LD A,(OutPid)
    LD HL,Buf
    LD BC,128
    CALL ProcRead
    RET C
    PUSH BC
    LD HL,Buf
OutPieceNext:
    LD A,B
    OR C
    JR Z,OutPieceDone
    LD A,(HL)
    INC HL
    PUSH BC
    PUSH HL
    CP 10
    JR NZ,OutPieceChar
    LD A,13
    CALL Putc
    LD A,10
OutPieceChar:
    CALL Putc
    POP HL
    POP BC
    DEC BC
    JR OutPieceNext
OutPieceDone:
    POP BC
    RET

; --- FG n: its output as it comes, until it ends or a key is pressed.
DoFg:
    CALL ArgPid
    LD (OutPid),A
    CALL ProcFind
    JP C,NoSuch
    LD (FgUnit),A
FgLoop:
    CALL OutPiece
    LD A,B
    OR C
    JR NZ,FgLoop
    LD A,(FgUnit)
    CALL ProcState
    JR C,FgGone
    LD A,(ProcInfo)
    CP 2
    JR NC,FgEnded
    LD C,11
    CALL Bdos
    OR A
    JR NZ,FgKey
    HALT
    JR FgLoop
FgKey:
    LD C,1
    CALL Bdos
    LD DE,FgLeftText
    JP SayEnd
FgEnded:
    CP 3
    LD DE,KilledText
    JP Z,SayEnd
    LD DE,EndedText
    CALL Say
    LD A,(ProcInfo+13)
    CALL PutDec
    JP NewLineEnd
FgGone:
    JP 0

; --- SEND n TEXT: the text after the pid, as one message.
DoSend:
    CALL ArgPid
    LD (OutPid),A
    LD HL,Tail
    LD B,(HL)
    INC HL
    CALL SkipBlanks
    CALL SkipWord                 ; SEND
    CALL SkipBlanks
    CALL SkipWord                 ; the pid
    CALL SkipBlanks
    LD A,B
    OR A
    JR Z,SendNone
    CP 65
    JR C,SendFits
    LD B,64
SendFits:
    LD A,(OutPid)
    CALL ProcSend
    JP C,NoSuch
    JP 0
SendNone:
    LD DE,UsageText
    JP SayEnd
; SkipBlanks / SkipWord: HL, B (the characters left) past the blanks / the
; next word.
SkipBlanks:
    LD A,B
    OR A
    RET Z
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    DEC B
    JR SkipBlanks
SkipWord:
    LD A,B
    OR A
    RET Z
    LD A,(HL)
    CP ' '
    RET Z
    INC HL
    DEC B
    JR SkipWord

; --- SZ NAME: NAME.COM becomes NAME.SZ: a header record, page zero (JP
; F003h, the CP/M surroundings' start), the program at 0100h, then szcpm
; for F000h. NAME.COM stays.
DoSz:
    LD HL,Fcb2
    LD DE,SzComFcb
    LD BC,16
    LDIR
    LD A,(SzComFcb+1)
    CP ' '
    LD DE,UsageText
    JP Z,SayEnd
    LD HL,ExtCom
    LD DE,SzComFcb+9
    LD BC,3
    LDIR
    XOR A
    LD (SzComFcb+12),A
    LD (SzComFcb+32),A
    LD HL,SzComFcb
    LD DE,SzOutFcb
    LD BC,16
    LDIR
    LD HL,ExtSz
    LD DE,SzOutFcb+9
    LD BC,3
    LDIR
    LD DE,SzComFcb
    LD C,35
    CALL Bdos                     ; the program's records
    LD HL,(SzComFcb+33)
    LD (SzRecords),HL
    LD DE,SzComFcb
    LD C,15
    CALL Bdos
    INC A
    LD DE,NoComText
    JP Z,SayEnd
    XOR A
    LD (SzComFcb+32),A
    LD DE,SzOutFcb
    LD C,19
    CALL Bdos
    LD DE,SzOutFcb
    LD C,22
    CALL Bdos
    INC A
    LD DE,DiskText
    JP Z,SayEnd
    CALL BufClear                 ; the header
    LD HL,SzHeader
    LD DE,Buf
    LD BC,6
    LDIR
    LD HL,(SzRecords)
    LD B,7
SzTimes:
    ADD HL,HL
    DJNZ SzTimes
    LD DE,256
    ADD HL,DE
    LD (Buf+6),HL                 ; page zero and the program, from 0000h
    LD HL,SzComFcb+1
    LD DE,Buf+8
    LD BC,8
    LDIR
    LD HL,0xF000
    LD (Buf+16),HL
    LD HL,SzCpmEnd-SzCpm
    LD (Buf+18),HL
    CALL SzPut
    CALL BufClear                 ; page zero: JP F003h, then zeros
    LD A,0xC3
    LD (Buf),A
    LD HL,0xF003
    LD (Buf+1),HL
    CALL SzPut
    CALL BufClear
    CALL SzPut
SzCopy:
    LD DE,Buf
    LD C,26
    CALL Bdos
    LD DE,SzComFcb
    LD C,20
    CALL Bdos
    OR A
    JR NZ,SzCopied
    CALL SzPut
    JR SzCopy
SzCopied:
    LD HL,SzCpm
SzBlob:
    PUSH HL
    LD DE,Buf
    LD BC,128
    LDIR
    CALL SzPut
    POP HL
    LD DE,128
    ADD HL,DE
    PUSH HL
    LD DE,SzCpmEnd
    OR A
    SBC HL,DE
    POP HL
    JR C,SzBlob
    LD DE,SzOutFcb
    LD C,16
    CALL Bdos
    LD HL,SzOutFcb+1
    LD B,8
    CALL PutName
    LD DE,SzMadeText
    JP SayEnd
; SzPut: Buf to NAME.SZ.
SzPut:
    LD DE,Buf
    LD C,26
    CALL Bdos
    LD DE,SzOutFcb
    LD C,21
    JP Bdos
BufClear:
    LD HL,Buf
    LD DE,Buf+1
    LD (HL),0
    LD BC,127
    LDIR
    RET

; ArgPid: A = the decimal number in the second argument (0 when none).
ArgPid:
    LD HL,Fcb2+1
    LD B,0
ArgPidNext:
    LD A,(HL)
    SUB '0'
    JR C,ArgPidDone
    CP 10
    JR NC,ArgPidDone
    LD C,A
    LD A,B
    ADD A,A
    ADD A,A
    ADD A,B
    ADD A,A
    ADD A,C
    LD B,A
    INC HL
    JR ArgPidNext
ArgPidDone:
    LD A,B
    RET

NoSuch:
    LD DE,NoSuchText
SayEnd:
    CALL Say
    JP 0
NewLineEnd:
    CALL NewLine
    JP 0

; Console: Putc A; Say the $-ended text at DE; NewLine; PutName B chars at HL
; without trailing blanks; PutDec A; PutDec3 A right-aligned in 3; PutDec16 HL.
Putc:
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,2
    CALL Bdos
    POP HL
    POP DE
    POP BC
    RET
Say:
    LD C,9
    JP Bdos
NewLine:
    LD A,13
    CALL Putc
    LD A,10
    JP Putc
PutName:
    LD A,(HL)
    CP ' '
    RET Z
    CALL Putc
    INC HL
    DJNZ PutName
    RET
PutChars:
    LD A,(HL)
    CALL Putc
    INC HL
    DJNZ PutChars
    RET
PutDec:
    LD L,A
    LD H,0
PutDec16:
    LD DE,DecBuf+5
    LD A,'$'
    LD (DE),A
PutDecNext:
    PUSH DE
    LD C,10
    CALL Div16
    POP DE
    DEC DE
    ADD A,'0'
    LD (DE),A
    LD A,H
    OR L
    JR NZ,PutDecNext
    JP Say
PutDec3:
    CP 100
    JR NC,PutDec
    PUSH AF
    LD A,' '
    CALL Putc
    POP AF
    CP 10
    JR NC,PutDec
    PUSH AF
    LD A,' '
    CALL Putc
    POP AF
    JR PutDec
; Div16: HL = HL / C, A = the remainder.
Div16:
    XOR A
    LD B,16
Div16Next:
    ADD HL,HL
    RLA
    CP C
    JR C,Div16Skip
    SUB C
    INC L
Div16Skip:
    DJNZ Div16Next
    RET

WordRun:    DB "RUN "
WordPs:     DB "PS  "
WordKill:   DB "KILL"
WordOut:    DB "OUT "
WordFg:     DB "FG  "
WordSend:   DB "SEND"
WordSz:     DB "SZ  "
ExtCom:     DB "COM"
SzHeader:   DB "HCSZ",1,2           ; format 1, runtime 2: szcpm
NoComText:  DB "no such .COM file",13,10,"$"
DiskText:   DB "the disk refused it",13,10,"$"
SzMadeText: DB ".SZ: a side process",13,10,"$"
ExtSz:      DB "SZ "
UsageText:  DB "PROC RUN NAME | PS | KILL n | OUT n | FG n | SEND n TEXT | SZ NAME",13,10,"$"
RunText1:   DB "] $"
RunText2:   DB " on unit $"
PsHead:     DB "PID NAME     UNIT STATE      TIME WAITING",13,10,"$"
StateRunning: DB "running   $"
StateWaiting: DB "waiting   $"
StateKilled:  DB "killed    $"
StateEnded:   DB "ended $"
KilledText: DB "killed",13,10,"$"
EndedText:  DB "ended, exit code $"
FgLeftText: DB 13,10,"left it running",13,10,"$"
NoSuchText: DB "no such process",13,10,"$"
NoX5Text:   DB "no side Z80s here (the X5 expansion)",13,10,"$"
NoFileText: DB "no such .SZ file",13,10,"$"
NoUnitText: DB "no free side Z80",13,10,"$"
RefusedText: DB "the expansion refused it",13,10,"$"
WhyTable:   DW NoX5Text, NoFileText, NoUnitText, RefusedText
RunFcb:     DS 36,0
SzComFcb:   DS 36,0
SzOutFcb:   DS 36,0
SzRecords:  DW 0
RunUnit:    DW 0
PsUnit:     DB 0
OutPid:     DB 0
FgUnit:     DB 0
DecBuf:     DS 6,0
Buf:        DS 128,0
            DS 256,0
Stack:
; CP/M for a side Z80, as SZ puts it after a program (assembled for F000h).
SzCpm:
    PHASE 0xF000
    INCLUDE "szcpm.inc"
    DEPHASE
SzCpmEnd:
            DS 128,0                ; the last record's rest
