; ===========================================================================
; cpnet.request-hooks.inc -- recognize and capture the CP/M 2.2 vectors
;
; What it is:  checks that page zero and the BIOS jump table are exactly the
;              known HC2000 CP/M 2.2 layout, and records the original targets
;              so the requester can chain to them. Anything it does not
;              recognize is refused, never chained. It only reads; writing
;              the new vectors is cpnet.request-publish.inc.
;              Recognized: 0000H = JP D303H (BIOS WBOOT entry); 0005H =
;              JP C506H (local BDOS); D303H = JP D3C1H (stock WBOOT) or JP
;              DCB9H (the M: paged-BIOS WBOOT wrapper); CONST, CONIN, CONOUT,
;              LIST and LISTST still jumping to their stock routines.
; Builds:      included by cpnet.requester.asm (NDOS.SPR) and by
;              cpnet.install.asm (NETINST.COM, which calls only
;              CpNetValidateHooks); both built by tools/CpNetSprBuilder
; Runs on:     extended HC2000 on CP/M 2.2 with the stock BIOS jump table at
;              D300H and the BDOS entry at C506H; no ORG of its own (part of
;              the image that includes it)
; Interface:   CpNetValidateHooks, CpNetCaptureHooks, CpNetExpectJump,
;              CpNetHooksInvalid; the captured targets in CpNetOriginal*.
;              BIOS jump table slots used: D303H WBOOT, D306H CONST, D309H
;              CONIN, D30CH CONOUT, D30FH LIST, D32DH LISTST (entry 15).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-hooks.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; ---------------------------------------------------------------------------
; CpNetCaptureHooks -- called once by CpNetInstallHooks.
; Foreground, one-shot validation and capture for the independent requester.
; Caller guarantees native CP/M mapping and a stable BIOS/BDOS throughout
; validation and later publication. Unknown hooks are refused rather than
; chained. No page-zero or BIOS vector is modified here. A=0 captures seven
; actual targets in resident state; A=FF refuses. AF, BC, DE, HL, IX clobbered.
;
; This first implementation recognizes the HC2000 CP/M 2.2 local BDOS and
; original console/list vectors, with either original WBOOT or the M: paged
; BIOS WBOOT wrapper. Other compositions require an explicit integration.
CpNetCaptureHooks:
; A second capture is refused: the saved targets must stay the originals.
    LD A,(CpNetHooksCaptured)
    OR A
    JP NZ,CpNetHooksInvalid
    CALL CpNetValidateHooks
    OR A
    RET NZ
; Save each target: the BDOS address from 0006H, then the address word of each
; BIOS jump (WBOOT D304H, CONST D307H, CONIN D30AH, CONOUT D30DH, LIST D310H,
; LISTST D32EH).
    LD HL,(0x0006)
    LD (CpNetOriginalBdos),HL
    LD HL,(0xD304)
    LD (CpNetOriginalWarm),HL
    LD HL,(0xD307)
    LD (CpNetOriginalConst),HL
    LD HL,(0xD30A)
    LD (CpNetOriginalConin),HL
    LD HL,(0xD30D)
    LD (CpNetOriginalConout),HL
    LD HL,(0xD310)
    LD (CpNetOriginalList),HL
    LD HL,(0xD32E)
    LD (CpNetOriginalListst),HL
    LD A,1
    LD (CpNetHooksCaptured),A
    XOR A
    RET
; ---------------------------------------------------------------------------
; CpNetValidateHooks -- A=0 when page zero and the BIOS vectors are exactly the
; recognized layout, A=FFH otherwise. Reads only. The installer runs it before
; loading anything and again just before its commit; CpNetInstallHooks runs it
; at capture and once more just before publishing.
; Clobbers AF, BC, DE, HL, IX.
CpNetValidateHooks:
; 0000H must be JP D303H, and 0005H JP C506H.
    LD HL,0x0000
    LD DE,0xD303
    CALL CpNetExpectJump
    OR A
    JP NZ,CpNetHooksInvalid
    LD HL,0x0005
    LD DE,0xC506
    CALL CpNetExpectJump
    OR A
    JP NZ,CpNetHooksInvalid
; The WBOOT slot at D303H must be a JP, either to the stock routine at D3C1H...
    LD A,(0xD303)
    CP 0xC3
    JP NZ,CpNetHooksInvalid
    LD HL,(0xD304)
    LD DE,0xD3C1
    OR A
    SBC HL,DE
    JR Z,CpNetWarmRecognized
; ...or to the M: paged-BIOS wrapper at DCB9H, recognized by its first bytes.
    LD HL,(0xD304)
    LD DE,0xDCB9
    OR A
    SBC HL,DE
    JP NZ,CpNetHooksInvalid
    LD HL,0xDCB9
    LD DE,CpNetPagedWarmSignature
    LD B,4
CpNetWarmSignatureLoop:
    LD A,(DE)
    CP (HL)
    JP NZ,CpNetHooksInvalid
    INC DE
    INC HL
    DJNZ CpNetWarmSignatureLoop
; Each console/list slot must still jump to its stock routine (table below).
CpNetWarmRecognized:
    LD IX,CpNetConsoleVectors
    LD B,5
CpNetConsoleGuard:
    PUSH BC
    LD L,(IX+0)
    LD H,(IX+1)
    LD E,(IX+2)
    LD D,(IX+3)
    CALL CpNetExpectJump
    POP BC
    OR A
    JP NZ,CpNetHooksInvalid
    LD DE,4
    ADD IX,DE
    DJNZ CpNetConsoleGuard
    XOR A
    RET
CpNetHooksInvalid:
    LD A,0xFF
    RET
; CpNetExpectJump -- HL = address of a 3-byte slot, DE = expected target.
; A=0 when the slot holds JP DE (C3H, E, D), else A=FFH. Clobbers AF, HL.
CpNetExpectJump:
    LD A,(HL)
    CP 0xC3
    JR NZ,CpNetExpectedInvalid
    INC HL
    LD A,(HL)
    CP E
    JR NZ,CpNetExpectedInvalid
    INC HL
    LD A,(HL)
    CP D
    JR NZ,CpNetExpectedInvalid
    XOR A
    RET
CpNetExpectedInvalid:
    LD A,0xFF
    RET
; First four bytes of the M: paged-BIOS WBOOT wrapper as the real paged BIOS
; produces them: LD HL,D3C1H, then the opcode of LD BC,nn.
CpNetPagedWarmSignature: DB 0x21,0xC1,0xD3,0x01
; Console/list guard table, 4 bytes per entry: the BIOS jump-table slot, then
; the stock target it must jump to (both little-endian words). Order: CONST,
; CONIN, CONOUT, LIST, LISTST.
CpNetConsoleVectors:
    DW 0xD306,0xD469
    DW 0xD309,0xD46C
    DW 0xD30C,0xD472
    DW 0xD30F,0xD475
    DW 0xD32D,0xD478
; Capture state: the flag is set once and never cleared. The words hold the
; original targets; the requester's pass-through paths jump to them.
CpNetHooksCaptured: DB 0
CpNetOriginalBdos: DW 0
CpNetOriginalWarm: DW 0
CpNetOriginalConst: DW 0
CpNetOriginalConin: DW 0
CpNetOriginalConout: DW 0
CpNetOriginalList: DW 0
CpNetOriginalListst: DW 0
