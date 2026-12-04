; ===========================================================================
; folders.boot.inc -- the body of the C:-boot hook
;
; What it is:  the hook folders.boot.asm describes (hc2000-cpm-user-folders).
;              folders.boot.asm builds it for the C:-boot machine,
;              ../workstation/ws.boot.asm for the full workstation, which
;              first sets up the paged drives (FolderBootInit = 1,
;              WsBootSetup). Each sets the shell's place and includes
;              folders.layout.inc first.
; Builds:      no bytes of its own outside those programs.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG FolderHook
FolderBoot:
    LD (FolderBootBc),BC
    LD SP,FolderBootStackTop
; Green on black at every boot, like the CPM-VERDE system disk. The ROM keeps
; the console's attribute at DB0C of the video bank: port C5 maps that bank at C000-DFFF and C7 maps the RAM
; back, as the ROM's own console entry does. The console draws a character in the ink colour on the paper
; (its glyph writer stores the font's set bits, which the ULA shows as ink), so bright green on black is ink 4,
; paper 0, bright.
    DI
    LD A,0xEE
    OUT (FolderVideoBank),A
    LD A,FolderConsoleAttr
    LD (FolderConsoleAttrAt),A
    LD A,0xEE
    OUT (FolderRamBank),A
    EI
IF FolderBootInit
; The workstation's paged drives first: the shell comes from C:.
    CALL WsBootSetup
; The captured BDOS holds the tables of the A: it booted from: a disk reset
; selects C: (the BDOS keeps its directory drive) through the switch.
    LD C,13
    CALL 5
; System v2: the console on the X2 VGA when the card answers (ws.vga.inc),
; so what follows shows there; on a cold boot with the boot screen, once it
; has shown on the HC screen (ws.screen.inc).
    CALL WsScreenWanted
    CALL Z,WsVgaBoot
; System v2: the BDOS from its page (ws.bdos.inc). Without it, the supplied
; BDOS stays, and so does the classic CCP: the v2 shell's resident part lies
; where the supplied BDOS is.
    CALL WsBdosInstall
    JP NZ,WsScreenStock
    LD C,13
    CALL 5
    CALL WsScreenRun
ENDIF
    LD E,0
    LD C,32
    CALL 5
    LD DE,FolderBootFcb
    LD C,15
    CALL 5
    CP 0xFF
    JP Z,FolderBootStock
; Exactly the resident's records, then the end of the file.
    LD HL,FolderLoad
    LD B,(FolderLimit-FolderLoad)/128
FolderBootRead:
    PUSH BC
    PUSH HL
    EX DE,HL
    LD C,26
    CALL 5
    LD DE,FolderBootFcb
    LD C,20
    CALL 5
    POP HL
    POP BC
    OR A
    JR NZ,FolderBootBad
    LD DE,128
    ADD HL,DE
    DJNZ FolderBootRead
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,FolderBootFcb
    LD C,20
    CALL 5
    CP 1
    JR NZ,FolderBootBad
    LD HL,FolderTop+FolderHdrMagic
    LD DE,FolderBootMagic
    LD B,5
FolderBootCheck:
    LD A,(DE)
    CP (HL)
    JR NZ,FolderBootBad
    INC HL
    INC DE
    DJNZ FolderBootCheck
    CALL FolderBootClose
; The filter goes in front of the BDOS, the warm-boot step in front of the
; BIOS's WBOOT entry: the word after the jump (0x0001) points at, so (0x0001)
; itself keeps naming the BIOS jump table (the C: boot's page-zero rule).
    LD HL,(FolderTop+FolderHdrNext)
    LD DE,(6)
    LD (HL),E
    INC HL
    LD (HL),D
    LD HL,FolderTop+FolderHdrBdos
    LD (6),HL
    LD DE,(1)
    INC DE
    LD (FolderBootVector),DE
    EX DE,HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(FolderTop+FolderHdrWarmPtr)
    LD (HL),E
    INC HL
    LD (HL),D
    LD HL,FolderTop+FolderHdrWarm
    LD DE,(FolderBootVector)
    EX DE,HL
    LD (HL),E
    INC HL
    LD (HL),D
; The drive and folder the warm boot kept, once; else page zero's 0x0004.
    LD HL,(FolderStash)
    LD A,L
    CPL
    CP H
    LD A,L
    JR Z,FolderBootHere
IF FolderV2
    CALL FolderBootCold
ENDIF
    LD A,(4)
FolderBootHere:
    LD HL,0
    LD (FolderStash),HL
    LD C,A
    JP FolderTop+FolderHdrCcp
FolderBootBad:
    CALL FolderBootClose
FolderBootStock:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD HL,FolderBootOriginal
    LD DE,FolderCcpEntry
    LD BC,3
    LDIR
    LD BC,(FolderBootBc)
    JP FolderCcpEntry

IF FolderV2
; FolderBootCold: a cold boot of CP/M 2.9 (hc2000-cpm-29) says its name, and
; drops what a line or a capture left before a reset: the BDOS's page and the
; pipe's runs outlive it.
FolderBootCold:
    LD DE,FolderBootName
    LD C,9
    CALL 5
    LD E,0
    LD C,PipeFunction
    CALL 5
    LD A,0xFE
    LD (0x0081),A
    LD DE,0x0080
    LD C,JobFunction
    JP 5
FolderBootName: DB "CP/M 2.9 (2.2 COMPATIBLE)",13,10,'$'
ENDIF

; FolderBootClose: close SHELL.SYS (the HDD resident counts open files).
FolderBootClose:
    LD DE,FolderBootFcb
    LD C,16
    JP 5

FolderBootFcb: DB 3,"SHELL   SYS"
    DEFS 24,0
FolderBootMagic: DB "FOLD",FolderAbi
FolderBootOriginal: DB 0,0,0
FolderBootBc: DW 0
; The address of the BIOS WBOOT jump's target word, (0x0001) + 1.
FolderBootVector: DW 0
FolderBootStack: DEFS 32,0
FolderBootStackTop:
ASSERT FolderBootStackTop <= FolderHookLimit
