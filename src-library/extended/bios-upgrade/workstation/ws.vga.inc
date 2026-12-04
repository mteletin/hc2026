; ===========================================================================
; ws.vga.inc -- system v2: the console on the X2 VGA (hc2000-v2-system)
;
; What it is:  the boot hook's step that puts the full workstation's console
;              on the X2 VGA card, in place of the ULA screen. Every boot reloads
;              page zero from BOOTIMG.000, so at every boot, when the card
;              answers, CON: becomes UC1:, which the switch's CONOUT sends to
;              the card (ws.switch.asm). The card keeps its console across a
;              warm boot; one just reset, or switched to a mode by a program
;              (its console then white on black at 320x240), gets 640x480
;              with an 80 x 30 console in bright green on black, cleared.
;              MODE (../folders/folders.mode.inc) keeps the person's mode in
;              green, so it stays. The card powers on showing the ULA (its
;              mode 4, hc2000-x2-ula-mode): with its console still fresh it is
;              the power-on card and gets 640x480 as above; after MODE ULA (the
;              console used) the person's choice stays and CON: stays on the
;              HC screen. Without the card nothing changes and the console
;              stays on the HC screen.
; Builds:      part of ws.boot.asm's boot payload (region R1).
; Interface:   WsVgaBoot, on the hook's stack. Clobbers everything.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
WsVgaBoot:
    CALL VgaFind
    RET NZ
    CP VgaUlaMode
    JR Z,WsVgaUla
    CP VgaPolishedMode
    JR Z,WsVgaUla
    OR A
    JR NZ,WsVgaKept
WsVgaFresh:
    LD A,(VgaAttr)
    CP VgaFreshAttr
    JR NZ,WsVgaKept
    LD A,1
    CALL VgaConsole
WsVgaKept:
    JP VgaToConsole
WsVgaUla:
    LD A,(VgaAttr)
    CP VgaFreshAttr
    RET NZ
    LD A,1
    CALL VgaConsole
    JP VgaToConsole
