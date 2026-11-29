; ===========================================================================
; cpnet.install.asm -- NETINST.COM, install CP/NET on a running CP/M 2.2
;
; What it is:  the CP/NET installer the user runs from the CCP. It loads the
;              three relocatable modules from A: user 0 (SNIOS.SPR, the
;              network I/O driver; NDOS.SPR, the house CP/NET requester;
;              CCP.SPR, the network-aware command processor), checks them and
;              the memory layout, relocates them under the local BDOS at
;              0xC500 (SNIOS at 0xBD00 over the stock CCP, NDOS and CCP below
;              it) and jumps into the NDOS cold start, which publishes the
;              hooks and starts the new CCP. Any refusal before the copy
;              prints "CP/NET INSTALL FAILED" and warm-boots unchanged.
; Builds:      NETINST.COM (written as NETINST-CANDIDATE.COM, and onto
;              HC2000-CPNET.DSK as NETINST.COM), by tools/CpNetSprBuilder.
; Runs on:     extended HC2000 on CP/M 2.2 with the stock local BDOS at
;              0xC500 and BIOS at 0xD300 (boot profile hc2000-v2-cpnet-v1,
;              X0 platform with the CP/NET card); loads at ORG 0x0100 (TPA).
; Interface:   CP/M transient, no arguments. BDOS 9 (print string) on
;              failure, plus the file calls of its includes. Code, data and
;              its 512-byte stack must end below 0x6000 (ASSERT at the end);
;              0x6000-0x9FFF holds the three file buffers.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.install.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independently authored foreground installer candidate for CP/M 2.2.
; A:user0 must contain SNIOS.SPR, NDOS.SPR and CCP.SPR for this installation.
ORG 0x0100
; Entry from the CCP. Steps, each A = 0 to go on, A = 0xFF to refuse:
;   1. the page-zero and BIOS vectors are the stock ones (nothing installed
;      yet, no unknown hooks) - CpNetValidateHooks, cpnet.request-hooks.inc;
;   2. read the three files and preflight their layout (SprPrepareThree);
;   3. identify the NDOS/CCP pair by header (SprValidateIndependentPair);
;   4. with interrupts off, check the vectors again (nothing changed while
;      the files were read), then commit: relocate and jump to NDOS cold
;      init (SprCommitIndependentPair), which does not come back.
NetInstall:
    LD SP,NetInstallStackTop
    CALL CpNetValidateHooks
    OR A
    JR NZ,NetInstallError
    CALL SprPrepareThree
    OR A
    JR NZ,NetInstallError
    CALL SprValidateIndependentPair
    OR A
    JR NZ,NetInstallError
    DI
    CALL CpNetValidateHooks
    OR A
    JR NZ,NetInstallError
    CALL SprCommitIndependentPair
; Any refusal: interrupts back on, print the message (BDOS 9) and warm boot
; through address 0. A refusal never wrote a resident byte.
NetInstallError:
    EI
    LD DE,NetInstallMessage
    LD C,9
    CALL 5
    JP 0
NetInstallMessage: DB "CP/NET INSTALL FAILED",13,10,'$'
; The loader pieces, in dependency order: file reader, SPR relocator,
; layout preflight, file preparation, commit, NDOS/CCP pair check, and the
; requester's hook validation (shared with NDOS.SPR).
INCLUDE "cpnet.sprread.inc"
INCLUDE "cpnet.sprload.inc"
INCLUDE "cpnet.sprlayout.inc"
INCLUDE "cpnet.prepare.inc"
INCLUDE "cpnet.commit.inc"
INCLUDE "cpnet.pairvalidate.inc"
INCLUDE "cpnet.request-hooks.inc"
; Private stack; everything up to here must stay below the first file buffer.
NetInstallStack: DEFS 512,0
NetInstallStackTop:
    ASSERT $ <= 0x6000
