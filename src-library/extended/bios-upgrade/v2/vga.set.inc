; ===========================================================================
; vga.set.inc -- the X2 VGA card's console set up (hc2000-v2-system)
;
; What it is:  the steps that switch the card's mode, which also clears and
;              homes its console, give the console bright green on black, and
;              put CON: on the card, against its contract (hc2000-v2-vga-card,
;              doc contract). vga.inc, included first, finds the card.
; Builds:      no bytes of its own; included by ../workstation/ws.boot.asm
;              (the boot step, ws.vga.inc) and bdos.sys.asm (call 115).
;              The card also shows the ULA's own picture (its mode 4, the ULA
;              mode of hc2000-x2-ula-mode), the HC screen as the ULA draws it.
; Interface:   VgaConsole: A = mode 0-2; switches to it, sets the console's
;              attribute to VgaAttribute and clears it. Clobbers everything.
;              VgaToConsole: CON: = UC1:, the card. Clobbers A.
;              VgaToUla: the card shows the ULA (mode 4) and CON: goes back
;              to the HC screen (CRT:). Clobbers everything.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
VgaSetMode        EQU 16
; Modes in which the card shows the ULA picture (4 direct, 5 polished ULA;
; 3 stays invalid: programs probe call 115 with it).
VgaUlaMode        EQU 4
VgaPolishedMode   EQU 5
VgaSetAttribute   EQU 33
; Bright green on black, as on the HC screen (folders.layout.inc): the card,
; like the HC console, draws a character in the ink colour on the paper.
VgaAttribute      EQU 0x44

VgaConsole:
    LD (VgaModeByte),A
    LD HL,VgaModeFrame
    CALL VgaSend
    LD HL,VgaAttrFrame
    CALL VgaSend
; hc-term SUB: the console cleared in its new colours, the cursor home.
    LD A,0x1A
    LD BC,VgaData
    OUT (C),A
    RET

; VgaSend: the 9-byte command frame at HL, once the card is idle (command
; port bits 0-1: the engine busy, a frame open); returns when it has run.
; VgaSendD: the D-byte frame at HL (the pointer's frames). Both clobber A,
; BC, D, HL.
VgaSend:
    LD D,9
VgaSendD:
    LD BC,VgaCommand
    CALL VgaIdle
    LD A,1
    OUT (C),A
    LD B,VgaData >> 8
VgaSendNext:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,VgaSendNext
    LD B,VgaCommand >> 8
    LD A,2
    OUT (C),A
VgaIdle:
    IN A,(C)
    AND 3
    JR NZ,VgaIdle
    RET

VgaToConsole:
    LD A,(VgaIobyte)
    OR 3
    LD (VgaIobyte),A
    RET

VgaToPolishedUla:
    LD A,VgaPolishedMode
    JR VgaToUlaSet
VgaToUla:
    LD A,VgaUlaMode
VgaToUlaSet:
    LD (VgaModeByte),A
    LD HL,VgaModeFrame
    CALL VgaSend
    LD A,(VgaIobyte)
    AND 0xFC
    OR 1
    LD (VgaIobyte),A
    RET

; Frames: version 1, opcode, payload length 1, reserved, a tag, the byte.
VgaModeFrame: DB 1,VgaSetMode,1,0,"V2MD"
VgaModeByte: DB 0
; The console's font (hc2000-x2-font): opcode 34, the font 0-2.
VgaFontFrame: DB 1,34,1,0,"V2FN"
VgaFontByte: DB 0
VgaAttrFrame: DB 1,VgaSetAttribute,1,0,"V2AT"
    DB VgaAttribute
