; ===========================================================================
; ws.init.inc -- the full workstation's paged drives, set up at every boot
;
; What it is:  the boot hook's first step on the full workstation
;              (hc2000-full-workstation-default). A C: warm boot reloads the
;              switch's common memory from BOOTIMG.000, while paged RAM keeps
;              its pages; so at every boot WsBootSetup gives the switch the
;              hard disks' IDENTIFY flags back from the state page's set-up
;              record (their generations stay on the cache page). At power-on
;              there is no record:
;              it clears the drives' homes, writes each drive's DPB (C:-F: the
;              8 MiB hard-disk layout, M: the M: v2 layout), empties M:'s
;              directory, IDENTIFYs C:-F: and writes the record.
; Builds:      part of ws.boot.asm's boot payload, region R1 from 0x0100.
; Runs on:     hc2000-v2-full-workstation-v1, with the switch at 0xDB15.
; Interface:   WsBootSetup, called by the hook on its own stack; it runs
;              through WsCallRun (interrupts off, the switch's stack).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
WsBootSetup:
    LD HL,WsSetupRun
    JP WsCallRun

WsSetupRun:
; The paged code (ws.paged.inc) into its pages, at every boot.
    LD HL,WsCachePage
    CALL WsCallMap
    RET C
    LD HL,WsCacheImage
    LD DE,WsCacheCode
    LD BC,WsCacheImageEnd-WsCacheImage
    LDIR
    LD HL,WsStatePage
    CALL WsCallMap
    RET C
    LD HL,WsStateImage
    LD DE,WsStateCode
    LD BC,WsStateImageEnd-WsStateImage
    LDIR
    LD HL,WsSetupMagic
    LD DE,WsSetupId
    LD B,5
WsSetupCheck:
    LD A,(DE)
    CP (HL)
    JR NZ,WsSetupFresh
    INC HL
    INC DE
    DJNZ WsSetupCheck
    LD HL,WsSetupFlags
    LD DE,WsFlags
    LD BC,4
    LDIR
    XOR A
    LD (WsStatus),A
    RET

; Power-on: the homes cleared, then the DPBs (hard disks in slots 0-3, M: in
; slot 4, each home 0x200 bytes on).
WsSetupFresh:
    LD HL,WsWindow
    LD DE,WsWindow+1
    LD BC,WsSetup+WsSetupLength-WsWindow-1
    LD (HL),0
    LDIR
    LD DE,WsWindow+WsHomeDpb
    LD B,4
WsSetupHdd:
    PUSH BC
    PUSH DE
    LD HL,WsDpbHdd
    LD BC,16
    LDIR
    POP DE
    INC D
    INC D
    POP BC
    DJNZ WsSetupHdd
    LD HL,WsDpbM
    LD BC,16
    LDIR
; M:'s directory (page 0, the first 8 KiB block) as an empty one, 0xE5.
    LD HL,0
    CALL WsCallMap
    RET C
    LD HL,WsWindow
    LD DE,WsWindow+1
    LD BC,0x1FFF
    LD (HL),0xE5
    LDIR
; IDENTIFY C:-F: into the cache page: generation at +4, flags at +8. A unit
; the port does not answer stays absent (flags 0).
    LD A,2
WsSetupUnit:
    LD (WsSelected),A
    LD HL,WsCachePage
    CALL WsCallMap
    RET C
    LD A,WsHddIdentify
    CALL WsCacheDoor
    OR A
    JR NZ,WsSetupNext
    LD A,(WsSelected)
    SUB 2
    LD C,A
    ADD A,A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,WsCacheGens
    ADD HL,DE
    EX DE,HL
    LD HL,WsWindow+4
    LD A,C
    LD BC,4
    LDIR
    LD E,A
    LD D,0
    LD HL,WsFlags
    ADD HL,DE
    LD A,(WsWindow+8)
    LD (HL),A
WsSetupNext:
    LD A,(WsSelected)
    INC A
    CP 6
    JR C,WsSetupUnit
    LD A,0xFF
    LD (WsCacheUnit),A
; The record, for the warm boots to come.
    LD HL,WsStatePage
    CALL WsCallMap
    RET C
    LD HL,WsFlags
    LD DE,WsSetupFlags
    LD BC,4
    LDIR
    LD HL,WsSetupId
    LD DE,WsSetupMagic
    LD BC,5
    LDIR
    XOR A
    LD (WsStatus),A
    RET

WsSetupId: DB "WSST",WsVersion
; The 8 MiB hard disk: SPT 64, BSH 5 / BLM 31 (4 KiB blocks), EXM 1, DSM 2047,
; DRM 1023, AL0 0xFF, CKS 0 (fixed media), OFF 0.
WsDpbHdd: DB 0x40,0,5,0x1F,1,0xFF,7,0xFF,3,0xFF,0,0,0,0,0,0
; M: v2: SPT 128 (one page per track), BSH 6 / BLM 63, EXM 1, DSM 1023,
; DRM 255, AL0 0x80, CKS 0, OFF 0.
WsDpbM: DB 0x80,0,6,0x3F,1,0xFF,3,0xFF,0,0x80,0,0,0,0,0,0
