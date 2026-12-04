; ===========================================================================
; theme.asm -- THEME.COM: the console's colours, chosen by name
;
; What it is:  THEME lists the themes and names the one in use; THEME NAME
;              gives the X2 card's console that theme's sixteen colours at
;              once (BDOS call 115, E = 0xFC), which every mode set and CLS
;              keep, and writes it to C:/etc/THEME.CFG, which BOOTSCR.SYS
;              gives the console at every cold boot. hc2000-shell-themes.
; Builds:      THEME.COM at 0100h: hc asm theme.asm --target hc2000-v2.
; Runs on:     the full workstation (CP/M 2.9, the X2 card).
; Themes:      the console writes bright green on black, and programs ask
;              for the card's sixteen colours by number; a theme gives all
;              sixteen new values, so every program follows it. DARK is the
;              workstation's own; GRAY, GREEN and AMBER are one hue in
;              shades, each colour as bright as it was; LIGHT is dark on a
;              light paper; CLASSIC black on white, as the HC2000's own
;              screen; BLUE white on blue.
; THEME.CFG:   one record: the theme's name (8 bytes, blank-padded), its 48
;              colour bytes (red, green, blue for colours 0-15), then 1Ah.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "targets.inc"

Bdos        EQU 5
Cr          EQU 13
Lf          EQU 10
EtcUser     EQU 2             ; C:/etc in the default folder map
CDrive      EQU 3             ; an FCB's drive byte for C:
ThemeSize   EQU 56            ; a theme: its name (8), its colours (48)

    ORG 0x0100
Start:
    LD (CallerSp),SP
    LD SP,StackTop
; The command's tail, ended where its count says.
    LD HL,0x0080
    LD E,(HL)
    LD D,0
    INC HL
    ADD HL,DE
    LD (HL),D
    LD HL,0x0081
    CALL SkipBlanks
    OR A
    JR Z,List
    CALL Lookup
    JR NZ,Unknown
    CALL Apply
    CALL Save
    LD DE,NowText
    CALL Print
    LD HL,(Chosen)
    CALL PrintName
    LD DE,EndText
    CALL Print
Leave:
    LD SP,(CallerSp)
    RET
Unknown:
    LD DE,UnknownText
    CALL Print
    JR Leave

; List: every theme, and the one in use (the card's colours, call 115 with
; E = 0xFB, the same as a theme's).
List:
    LD DE,ListText
    CALL Print
    LD HL,Themes
ListNext:
    LD A,(HL)
    OR A
    JR Z,ListInUse
    PUSH HL
    LD E,' '
    CALL OutE
    POP HL
    PUSH HL
    CALL PrintName
    POP HL
    LD DE,ThemeSize
    ADD HL,DE
    JR ListNext
ListInUse:
    LD DE,InUseText
    CALL Print
    LD DE,Current
    LD C,26
    CALL Bdos
    LD E,0xFB
    LD C,115
    CALL Bdos
    LD HL,Themes
ListMatch:
    LD A,(HL)
    OR A
    JR Z,ListOwn
    PUSH HL
    LD DE,8
    ADD HL,DE
    LD DE,Current
    LD B,48
ListSame:
    LD A,(DE)
    CP (HL)
    JR NZ,ListDiffer
    INC HL
    INC DE
    DJNZ ListSame
    POP HL
    CALL PrintName
    LD DE,EndText
    CALL Print
    JR Leave
ListDiffer:
    POP HL
    LD DE,ThemeSize
    ADD HL,DE
    JR ListMatch
ListOwn:
    LD DE,OwnText
    CALL Print
    JR Leave

; Lookup: the theme whose name is the word at HL (letters in either case);
; Z and (Chosen) at it when there is one.
Lookup:
    LD (Arg),HL
    LD HL,Themes
LookupNext:
    LD A,(HL)
    OR A
    JR Z,LookupNone
    LD (Chosen),HL
    LD DE,(Arg)
    LD B,8
LookupChar:
    LD A,(HL)
    CP ' '
    JR Z,LookupEnd
    LD A,(DE)
    CP 'a'
    JR C,LookupUpper
    SUB 0x20
LookupUpper:
    CP (HL)
    JR NZ,LookupMiss
    INC HL
    INC DE
    DJNZ LookupChar
LookupEnd:
    LD A,(DE)                     ; the word must end there
    CP ' '
    RET Z
    OR A
    RET
LookupMiss:
    LD HL,(Chosen)
    LD DE,ThemeSize
    ADD HL,DE
    JR LookupNext
LookupNone:
    OR 1
    RET

; Apply: the chosen theme's colours on the console now (call 115, E = 0xFC,
; the 48 bytes at the DMA).
Apply:
    LD HL,(Chosen)
    LD DE,8
    ADD HL,DE
    EX DE,HL
    LD C,26
    CALL Bdos
    LD E,0xFC
    LD C,115
    JP Bdos

; Save: C:/etc/THEME.CFG, one record, the theme as it is in the table; the
; user area the program found is set again after.
Save:
    LD E,0xFF
    LD C,32
    CALL Bdos
    LD (WasUser),A
    LD E,EtcUser
    LD C,32
    CALL Bdos
    LD HL,(Chosen)
    LD DE,Record
    LD BC,ThemeSize
    LDIR
    LD DE,CfgFcb
    LD C,19
    CALL Bdos                     ; the old one goes
    CALL CfgClear
    LD DE,CfgFcb
    LD C,22
    CALL Bdos
    INC A
    JR Z,SaveDone
    LD DE,Record
    LD C,26
    CALL Bdos
    LD DE,CfgFcb
    LD C,21
    CALL Bdos
    LD DE,CfgFcb
    LD C,16
    CALL Bdos
SaveDone:
    LD A,(WasUser)
    LD E,A
    LD C,32
    JP Bdos
CfgClear:
    LD HL,CfgFcb+12
    LD B,24
CfgClearByte:
    LD (HL),0
    INC HL
    DJNZ CfgClearByte
    RET

; SkipBlanks: HL past blanks; A = the character there.
SkipBlanks:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR SkipBlanks
; PrintName: the theme's name at HL, its blanks left out.
PrintName:
    LD B,8
PrintNameChar:
    LD A,(HL)
    CP ' '
    RET Z
    LD E,A
    PUSH BC
    PUSH HL
    CALL OutE
    POP HL
    POP BC
    INC HL
    DJNZ PrintNameChar
    RET
; OutE: the character in E (BDOS 2).
OutE:
    LD C,2
    JP Bdos
; Print: the '$'-ended text at DE (BDOS 9).
Print:
    LD C,9
    JP Bdos

ListText:    DB "THEMES:",'$'
InUseText:   DB Cr,Lf,"IN USE: ",'$'
OwnText:     DB "NONE OF THESE",Cr,Lf,'$'
NowText:     DB "THEME: ",'$'
EndText:     DB Cr,Lf,'$'
UnknownText: DB "THEME: USE THEME, OR THEME DARK, GRAY, GREEN, AMBER, LIGHT,",Cr,Lf
             DB "CLASSIC OR BLUE.",Cr,Lf,'$'
CfgFcb:      DB CDrive,"THEME   CFG"
             DS 24,0

; The themes: a name, then colours 0-15 as red, green, blue; a 0 ends them.
Themes:
    DB "DARK    "                  ; bright green on black, as the workstation comes
    DB 0x00,0x00,0x00, 0x00,0x00,0xD7, 0xD7,0x00,0x00, 0xD7,0x00,0xD7
    DB 0x00,0xD7,0x00, 0x00,0xD7,0xD7, 0xD7,0xD7,0x00, 0xD7,0xD7,0xD7
    DB 0x00,0x00,0x00, 0x00,0x00,0xFF, 0xFF,0x00,0x00, 0xFF,0x00,0xFF
    DB 0x00,0xFF,0x00, 0x00,0xFF,0xFF, 0xFF,0xFF,0x00, 0xFF,0xFF,0xFF
    DB "GRAY    "                  ; shades of gray on black
    DB 0x00,0x00,0x00, 0x5A,0x5A,0x5A, 0x7F,0x7F,0x7F, 0x92,0x92,0x92
    DB 0xAD,0xAD,0xAD, 0xBE,0xBE,0xBE, 0xD8,0xD8,0xD8, 0xE7,0xE7,0xE7
    DB 0x00,0x00,0x00, 0x5F,0x5F,0x5F, 0x89,0x89,0x89, 0x9F,0x9F,0x9F
    DB 0xBD,0xBD,0xBD, 0xD0,0xD0,0xD0, 0xEE,0xEE,0xEE, 0xFF,0xFF,0xFF
    DB "GREEN   "                  ; a green phosphor screen
    DB 0x00,0x00,0x00, 0x17,0x5A,0x20, 0x20,0x7F,0x2C, 0x25,0x92,0x33
    DB 0x2B,0xAD,0x3D, 0x30,0xBE,0x43, 0x36,0xD8,0x4C, 0x3A,0xE7,0x51
    DB 0x00,0x00,0x00, 0x18,0x5F,0x21, 0x22,0x89,0x30, 0x28,0x9F,0x37
    DB 0x2F,0xBD,0x42, 0x34,0xD0,0x49, 0x3B,0xEE,0x53, 0x40,0xFF,0x59
    DB "AMBER   "                  ; an amber phosphor screen
    DB 0x00,0x00,0x00, 0x5A,0x41,0x0B, 0x7F,0x5B,0x0F, 0x92,0x69,0x12
    DB 0xAD,0x7D,0x15, 0xBE,0x89,0x17, 0xD8,0x9B,0x1A, 0xE7,0xA6,0x1C
    DB 0x00,0x00,0x00, 0x5F,0x44,0x0B, 0x89,0x62,0x10, 0x9F,0x72,0x13
    DB 0xBD,0x88,0x17, 0xD0,0x96,0x19, 0xEE,0xAB,0x1D, 0xFF,0xB8,0x1F
    DB "LIGHT   "                  ; dark text on a light paper
    DB 0xED,0xEA,0xE1, 0xD4,0xD4,0xF8, 0xF0,0x9E,0x9E, 0xE9,0x70,0xE9
    DB 0x07,0xD8,0x07, 0x00,0x9C,0x9C, 0x55,0x55,0x00, 0x36,0x36,0x36
    DB 0xED,0xEA,0xE1, 0xCF,0xCF,0xFF, 0xFF,0x89,0x89, 0xFF,0x48,0xFF
    DB 0x00,0xBB,0x00, 0x00,0x7A,0x7A, 0x33,0x33,0x00, 0x14,0x14,0x14
    DB "CLASSIC "                  ; black on white, as the HC2000 itself
    DB 0xD7,0xD7,0xD7, 0x50,0x78,0xD7, 0xD7,0x00,0x00, 0xD7,0x00,0xD7
    DB 0x00,0x80,0x00, 0x00,0xD7,0xD7, 0xD7,0xD7,0x00, 0x00,0x00,0x00
    DB 0xD7,0xD7,0xD7, 0x60,0x90,0xFF, 0xFF,0x00,0x00, 0xFF,0x00,0xFF
    DB 0x00,0x00,0x00, 0x00,0xFF,0xFF, 0xFF,0xFF,0x00, 0x00,0x00,0x00
    DB "BLUE    "                  ; white on blue
    DB 0x00,0x22,0x88, 0x40,0x70,0xD7, 0xD7,0x00,0x00, 0xD7,0x00,0xD7
    DB 0xC8,0xC8,0xC8, 0x00,0xD7,0xD7, 0xD7,0xD7,0x00, 0xD7,0xD7,0xD7
    DB 0x00,0x22,0x88, 0x55,0x88,0xFF, 0xFF,0x00,0x00, 0xFF,0x00,0xFF
    DB 0xF0,0xF0,0xF0, 0x80,0xFF,0xFF, 0xFF,0xFF,0x00, 0xFF,0xFF,0xFF
    DB 0

CallerSp:    DW 0
Arg:         DW 0
Chosen:      DW 0
WasUser:     DB 0
Record:      DS ThemeSize,0
             DS 128-ThemeSize,0x1A
Current:     DS 128,0
             DS 64,0
StackTop:
