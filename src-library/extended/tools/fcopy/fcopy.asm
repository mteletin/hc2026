; ===========================================================================
; fcopy.asm -- FCOPY.COM, copy a file into another folder, keeping the old one
;
; What it is:  the copy the drivers' INSTALL.SUB needs: PIP's [Gn] reads the
;              source in one user area while its target is open in another,
;              which the HDD resident refuses ("CANNOT CLOSE DESTINATION
;              FILE"). FCOPY reads the whole source in its own folder and
;              closes it, then writes the target in the target's folder; an
;              old target becomes NAME.BAK there first (an older .BAK goes).
; Builds:      FCOPY.COM, by hc asm (extended tools); the workstation carries
;              it in C:/bin.
; Runs on:     CP/M 2.2, any drive and user area (a folder is a user area).
; Use:         FCOPY [d][u]:NAME.TYP [d][u]:NAME.TYP, the source first. d is
;              a drive letter, u a user area 0-15 (a folder's number: D3 is
;              D:/lib/bios, C1 C:/bin, C5 C:/sbin); either may be left out
;              for the current one. No wildcards.
; Interface:   CP/M transient: the command tail at 0x0080. BDOS 9 print
;              string, 15 open, 16 close, 19 delete, 20 read, 21 write,
;              22 make, 23 rename, 25 current drive, 26 DMA, 30 attributes,
;              32 user.
; Provenance:  house code (hc2000-emu), written for hc2000-card-drivers-live.
; ===========================================================================
ORG 0x0100

Bdos  EQU 5
Tail  EQU 0x0080
Cr    EQU 13
Lf    EQU 10

    LD SP,Stack
    LD E,0xFF
    LD C,32
    CALL Bdos
    LD (HomeUser),A
; Records go up to 256 bytes below the BDOS (its address is at 0x0006).
    LD HL,(Bdos+1)
    DEC H
    LD (Top),HL
; The tail ends with a 0 so the parser can stop there.
    LD A,(Tail)
    LD E,A
    LD D,0
    LD HL,Tail+1
    ADD HL,DE
    LD (HL),0
    LD HL,Tail+1
    LD DE,SrcUser
    CALL ParseDu
    JP NZ,Usage
    LD DE,DstUser
    CALL ParseDu
    JP NZ,Usage
    CALL SkipSpaces
    OR A
    JP NZ,Usage

; Read the whole source, in its folder, into Buffer.
    LD A,(SrcUser)
    CALL SetUser
    LD DE,Src
    LD C,15
    CALL Bdos
    INC A
    LD DE,NoSource
    JP Z,Fail
    LD HL,Buffer
    LD (At),HL
    LD HL,0
    LD (Records),HL
ReadLoop:
    LD HL,(At)
    LD DE,(Top)
    OR A
    SBC HL,DE
    LD DE,TooBig
    JP NC,FailClose
    LD DE,(At)
    LD C,26
    CALL Bdos
    LD DE,Src
    LD C,20
    CALL Bdos
    OR A
    JR NZ,ReadDone
    LD HL,(At)
    LD DE,128
    ADD HL,DE
    LD (At),HL
    LD HL,(Records)
    INC HL
    LD (Records),HL
    JR ReadLoop
ReadDone:
    LD DE,Src
    LD C,16
    CALL Bdos

; In the target's folder: the old .BAK goes, the old target becomes the
; .BAK (its attributes cleared first, so a read-only one can be renamed),
; then the target is made and written.
    LD A,(DstUser)
    CALL SetUser
    LD HL,Dst
    LD DE,Bak
    LD BC,12
    LDIR
    LD HL,BakType
    LD DE,Bak+9
    LD BC,3
    LDIR
    LD DE,Bak
    LD C,19
    CALL Bdos
    LD DE,Dst
    LD C,30
    CALL Bdos
    LD HL,Dst
    LD DE,Ren
    LD BC,16
    LDIR
    LD HL,Bak
    LD DE,Ren+16
    LD BC,16
    LDIR
    LD DE,Ren
    LD C,23
    CALL Bdos
; A fresh FCB for MAKE: extent, record count and the record to write zero.
    LD HL,Dst+12
    LD B,24
    XOR A
ZeroDst:
    LD (HL),A
    INC HL
    DJNZ ZeroDst
    LD DE,Dst
    LD C,22
    CALL Bdos
    INC A
    LD DE,NoTarget
    JP Z,Fail
    LD HL,Buffer
    LD (At),HL
    LD HL,(Records)
    LD (Left),HL
WriteLoop:
    LD HL,(Left)
    LD A,H
    OR L
    JR Z,WriteDone
    DEC HL
    LD (Left),HL
    LD DE,(At)
    LD C,26
    CALL Bdos
    LD DE,Dst
    LD C,21
    CALL Bdos
    OR A
    LD DE,NoTarget
    JP NZ,Fail
    LD HL,(At)
    LD DE,128
    ADD HL,DE
    LD (At),HL
    JR WriteLoop
WriteDone:
    LD DE,Dst
    LD C,16
    CALL Bdos
    INC A
    LD DE,NoTarget
    JP Z,Fail
    LD DE,Copied
    JR Done

FailClose:
    PUSH DE
    LD DE,Src
    LD C,16
    CALL Bdos
    POP DE
    JR Fail
Usage:
    LD DE,UseText
Fail:
Done:
    LD C,9
    CALL Bdos
    LD A,(HomeUser)
    CALL SetUser
    JP 0

; SetUser: A = the user area. Clobbers everything.
SetUser:
    LD E,A
    LD C,32
    JP Bdos

; SkipSpaces: HL at the first non-blank; A = that character.
SkipSpaces:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR SkipSpaces

; ParseDu: one word at HL, "[d][u]:NAME.TYP" or "NAME.TYP", into the user
; byte at DE and the FCB right after it (drive, name, type, the rest zero).
; Out: Z and HL past the word; NZ for a word that is not a file name.
ParseDu:
    PUSH DE
    INC DE
    LD B,35
    XOR A
ParseClear:
    LD (DE),A
    INC DE
    DJNZ ParseClear
    POP DE
    LD A,(HomeUser)
    LD (DE),A
    CALL SkipSpaces
    OR A
    JR Z,ParseBad
; Is there a prefix? Look for ':' before the end of the word.
    PUSH HL
ParseLook:
    LD A,(HL)
    CP ':'
    JR Z,ParsePrefix
    CP ' '+1
    JR C,ParseNoPrefix
    INC HL
    JR ParseLook
ParseNoPrefix:
    POP HL
    JR ParseName
ParsePrefix:
    POP HL
    LD A,(HL)
    CP 'A'
    JR C,ParseUser
    CP 'P'+1
    JR NC,ParseBad
    SUB 'A'-1
    INC DE
    LD (DE),A
    DEC DE
    INC HL
ParseUser:
    LD A,(HL)
    CP ':'
    JR Z,ParseColon
    LD C,0
ParseDigit:
    LD A,(HL)
    SUB '0'
    JR C,ParseBad
    CP 10
    JR NC,ParseBad
    LD B,A
    LD A,C
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,A
    ADD A,B
    LD C,A
    INC HL
    LD A,(HL)
    CP ':'
    JR NZ,ParseDigit
    LD A,C
    CP 16
    JR NC,ParseBad
    LD (DE),A
ParseColon:
    INC HL
ParseName:
    INC DE
    INC DE
    LD B,8
    CALL ParseField
    JR NZ,ParseBad
    LD A,(HL)
    CP '.'
    JR NZ,ParseNoType
    INC HL
ParseNoType:
    LD B,3
    CALL ParseField
    JR NZ,ParseBad
    LD A,(HL)
    CP ' '+1
    JR NC,ParseBad
    XOR A
    RET
ParseBad:
    OR 1
    RET

; ParseField: up to B characters of a name at HL into DE, blanks after them;
; stops at '.', a blank or the end. NZ for a wildcard or too long a part.
ParseField:
    LD A,(HL)
    CP '.'
    JR Z,ParsePad
    CP ' '+1
    JR C,ParsePad
    CP '?'
    RET Z
    CP '*'
    JR Z,ParseWild
    LD (DE),A
    INC DE
    INC HL
    DJNZ ParseField
    LD A,(HL)
    CP '.'
    JR Z,ParseFieldOk
    CP ' '+1
    JR C,ParseFieldOk
    OR 1
    RET
ParsePad:
    LD A,' '
    LD (DE),A
    INC DE
    DJNZ ParsePad
ParseFieldOk:
    XOR A
    RET
ParseWild:
    OR 1
    RET

UseText:  DB "FCOPY: USE FCOPY [D][U]:NAME.TYP [D][U]:NAME.TYP, THE SOURCE FIRST.",Cr,Lf,'$'
NoSource: DB "FCOPY: NO SUCH SOURCE FILE.",Cr,Lf,'$'
TooBig:   DB "FCOPY: THE FILE DOES NOT FIT IN MEMORY.",Cr,Lf,'$'
NoTarget: DB "FCOPY: THE TARGET COULD NOT BE WRITTEN.",Cr,Lf,'$'
Copied:   DB "FCOPY: COPIED.",Cr,Lf,'$'
BakType:  DB "BAK"

HomeUser: DB 0
Records:  DW 0
Left:     DW 0
At:       DW 0
; The highest address a record may start at (set from the BDOS's).
Top:      DW 0
SrcUser:  DB 0
Src:      DS 36,0
DstUser:  DB 0
Dst:      DS 36,0
Bak:      DS 36,0
Ren:      DS 36,0
          DS 128
Stack:
Buffer:
