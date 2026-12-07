    ASSERT LIB_MACHINEID_VERSION == 1
; ===========================================================================
; machineid.inc -- read the machine identity record, version 1
;
; What it is:  the one place a program finds the HC2000 identity bank: the
;              port numbers and two routines, so no program writes a port
;              number of its own (decision hc2000-machine-identity-bank-v1,
;              doc contract). A later move of the bank changes this file
;              only.
; Builds:      nothing on its own; a program INCLUDEs it after targets.inc,
;              uses the macros where it needs them and expands
;              MACHINEID_CODE once, where its routines may sit.
; Runs on:     any Z80 machine: the bank answers on an extended HC2000. The
;              faithful HC2000 answers 0xFF on every byte, and a COBRA reads
;              its 8255 port B there, so neither passes the checks. A caller
;              that may run on a COBRA recognises it by memory first and
;              then does not read the bank at all (the contract's probe
;              order).
; Interface:   MACHINEID_PROBE: Z when the signature "HC2K" is absent.
;              MACHINEID_READ addr: copies the 16 bytes to addr; Z when the
;              checksum does not match. Both clobber A, BC, DE, HL.
; Provenance:  house code (hc2000-emu), written for hc2000-machine-id-sysinfo.
; ===========================================================================
;
; Record v1, byte n at port ID_PORT0 + n * ID_STRIDE (0x609D..0x6F9D):
;   0-3    "HC2K"
;   4      layout version (1)
;   5      model id: 1 HC2000, 2 COBRA
;   6      revision code: 1 HC2000 extended v1
;   7-10   capability bits 0-31, low byte first:
;            0 hdd, 1 paged RAM, 2 M: drive, 3 tape control, 4 CP/NET,
;            5 X0, 6 X1, 7 X2, 8 X3, 9 X4, 10 X5, 11 side Z80s,
;            12 the sixteen fixed compute units, 13 RAM banks, 14 blockport,
;            15 X6 network (hc2000-x6-net-device-v1), 16 the X2's
;            frame-shown source, 17 the controller's MAIL SEND SET
;            (hc2000-3d-engine), 18 the render units' math port, 19 their
;            level store (hc2000-3d-engine), 20 the mouse on the
;            expansion row (hc2000-mouse), 21 the X2's span engine
;            (hc2000-3d-engine), 22 the controller's STORE GATHER
;            (hc2000-3d-engine), 23 the units' cycle counters
;            (hc2000-3d-engine), 24 the X2's pointer
;            (hc2000-mouse-cursor-driver), 25 the game link on the expansion
;            row (hc2000-game-link), 26 the X2's polished ULA mode
;            (hc2000-display-polish), 27 the world card on the expansion
;            row (hc2000-open-world);
;            28-31 reserved (a reader ignores bits it does not know)
;   11     HDD drive count, C: up
;   12     paged RAM beyond the 64K map as log2 bytes; 0 = none
;   13-14  M: drive size in 1024-byte blocks, low byte first
;   15     the low byte of the sum of bytes 0-14
; The assembler has no four-character constants, so the signature is the
; bytes at MachineIdSig rather than an EQU.
LIB_MACHINEID_VERSION EQU 1
ID_PORT0  EQU 0x609D
ID_STRIDE EQU 0x0100
ID_BYTES  EQU 16
    ASSERT ID_PORT0 == ID_PORT_FIRST && ID_STRIDE == ID_PORT_STRIDE   ; the bank where targets.inc has it

MACHINEID_PROBE MACRO
    CALL MachineIdProbe
ENDM

MACHINEID_READ MACRO addr
    LD HL,addr
    CALL MachineIdRead
ENDM

; The routines and the signature; a program expands this once.
MACHINEID_CODE MACRO
; MachineIdProbe: compare bytes 0-3 with "HC2K". IN A,(C) puts BC on the
; address bus, so B steps through the bank one byte at a time.
MachineIdProbe:
    LD BC,ID_PORT0
    LD HL,MachineIdSig
    LD D,4
MachineIdProbeNext:
    IN A,(C)
    CP (HL)
    JR NZ,MachineIdAbsent
    INC HL
    INC B
    DEC D
    JR NZ,MachineIdProbeNext
    OR 1
    RET
MachineIdAbsent:
    XOR A
    RET
; MachineIdRead: copy the 16 bytes to HL and add up bytes 0-14 in E; byte 15
; must equal that sum's low byte.
MachineIdRead:
    LD BC,ID_PORT0
    LD D,ID_BYTES-1
    LD E,0
MachineIdReadNext:
    IN A,(C)
    LD (HL),A
    ADD A,E
    LD E,A
    INC HL
    INC B
    DEC D
    JR NZ,MachineIdReadNext
    IN A,(C)
    LD (HL),A
    CP E
    JR NZ,MachineIdAbsent
    OR 1
    RET
MachineIdSig:
    DB "HC2K"
ENDM
