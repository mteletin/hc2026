; ===========================================================================
; ws.screen.inc -- the boot hook's boot screen (hc2000-boot-screen)
;
; What it is:  on a cold boot (power-on or a reset: no drive and folder kept
;              by a warm boot, FolderStash), when C:/sbin holds BOOTSCR.SYS,
;              the console stays on the HC screen while the boot screen shows
;              there: the hook leaves out its VGA step (ws.vga.inc) until the
;              screen has run, then takes it. A warm boot, or a C: without
;              BOOTSCR.SYS, boots as before.
; Builds:      part of ws.boot.asm's boot payload (region R1).
; Interface:   WsScreenWanted: after the paged drives' set-up and a disk
;                reset. NZ: a cold boot with BOOTSCR.SYS (kept in
;                WsScreenOn); Z: neither. Clobbers everything.
;              WsScreenRun: after the BDOS is in (ws.bdos.inc) and a disk
;                reset. When wanted: BOOTSCR.SYS loaded at WsScreenAt and
;                called, then the VGA step. Clobbers everything.
;              WsScreenStock: the hook's way to the stock CCP when the BDOS
;                could not come in: the VGA step first when it was left out.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
WsScreenWanted:
    XOR A
    LD (WsScreenOn),A
    LD HL,(FolderStash)
    LD A,L
    CPL
    CP H
    JR Z,WsScreenNo
    CALL WsScreenUserIn
    LD DE,WsScreenFcb
    LD C,17
    CALL 5
    PUSH AF
    CALL WsScreenUserOut
    POP AF
    INC A
    RET Z
    LD (WsScreenOn),A
    RET                         ; NZ: A is 1-4
WsScreenNo:
    XOR A
    RET

WsScreenRun:
    LD A,(WsScreenOn)
    OR A
    RET Z
    CALL WsScreenUserIn
    LD DE,WsScreenFcb
    LD C,15
    CALL 5
    INC A
    JR Z,WsScreenVga
    LD HL,WsScreenAt
WsScreenRead:
    PUSH HL
    EX DE,HL
    LD C,26
    CALL 5
    LD DE,WsScreenFcb
    LD C,20
    CALL 5
    POP HL
    OR A
    JR NZ,WsScreenLoaded
    LD DE,128
    ADD HL,DE
    LD A,H
    CP WsScreenLimit >> 8
    JR C,WsScreenRead
; Larger than its room: not run.
    XOR A
    LD (WsScreenOn),A
WsScreenLoaded:
    LD DE,WsScreenFcb
    LD C,16
    CALL 5
    LD DE,0x0080
    LD C,26
    CALL 5
    CALL WsScreenUserOut
    LD A,(WsScreenOn)
    OR A
    CALL NZ,WsScreenAt
WsScreenVga:
    CALL WsScreenUserOut
    JP WsVgaBoot

WsScreenStock:
    LD A,(WsScreenOn)
    OR A
    CALL NZ,WsVgaBoot
    JP FolderBootStock

WsScreenUserIn:
    LD E,WsScreenUser
    JR WsScreenUserSet
WsScreenUserOut:
    LD E,0
WsScreenUserSet:
    LD C,32
    JP 5

WsScreenFcb: DB 3,"BOOTSCR SYS"
    DEFS 24,0
WsScreenOn: DB 0
