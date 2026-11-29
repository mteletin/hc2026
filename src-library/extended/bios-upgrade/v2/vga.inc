; ===========================================================================
; vga.inc -- the X2 VGA card as the console (hc2000-v2-system)
;
; What it is:  the card steps system v2 needs, against the card's contract
;              (hc2000-v2-vga-card, doc contract): find the card and read its
;              mode and its console's attribute and width, and whether CON: is
;              on it. vga.set.inc sets the card's console up. A console byte
;              is one OUT to the data port while no command frame is open
;              (the switch's CONOUT, ws.switch.asm).
; Builds:      no bytes of its own; included by ../workstation/ws.boot.asm
;              (the boot step, ws.vga.inc), bdos.sys.asm (call 115) and the v2
;              shell (DIR, ../folders/folders.ls.inc).
; Interface:   VgaFind: Z when the card answers, with A = its mode and
;              VgaMode, VgaAttr and VgaColumns read from its receipts; NZ
;              without the card. Clobbers BC, D, HL.
;              VgaIsConsole: Z when CON: is the card (IOBYTE bits 0-1 = 3,
;              UC1:). Clobbers A.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
VgaCommand        EQU 0x759D
VgaData           EQU 0x769D
VgaSelector       EQU 0x779D
VgaModeReceipt    EQU 0xB2
VgaConsoleReceipt EQU 0xB3
VgaIobyte         EQU 0x0003
; The console's attribute after a reset or a mode switch (black on white).
VgaFreshAttr      EQU 0x38

VgaFind:
    LD BC,VgaSelector
    LD A,VgaModeReceipt
    OUT (C),A
    IN A,(C)
    CP VgaModeReceipt
    RET NZ
    IN A,(C)
    IN A,(C)
    LD (VgaMode),A
    LD A,VgaConsoleReceipt
    OUT (C),A
    LD HL,VgaReceipt
    LD D,9
VgaFindNext:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,VgaFindNext
    LD A,(VgaMode)
    CP A
    RET

VgaIsConsole:
    LD A,(VgaIobyte)
    CPL
    AND 3
    RET
VgaMode: DB 0
; The console receipt's first nine bytes: tag, version, cursor row and
; column, columns (16 bits), rows (16 bits), attribute.
VgaReceipt: DEFS 9,0
VgaColumns EQU VgaReceipt+4
VgaAttr    EQU VgaReceipt+8
