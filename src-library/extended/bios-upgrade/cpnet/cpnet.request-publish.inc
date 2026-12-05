; ===========================================================================
; cpnet.request-publish.inc -- install the requester into page zero and BIOS
;
; What it is:  the one-shot install step run by CpNetColdInit. It captures
;              the original vectors, initializes the requester session and
;              the SNIOS, checks that nothing moved meanwhile, and only then
;              points the BIOS WBOOT and console/list vectors and the BDOS
;              address at 0006H at the requester (0006H last). Programs read
;              0006H as the top of their memory, so from then on the TPA ends
;              at the requester's base; the CCP below it may be overwritten
;              and is reloaded at every warm boot.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the SNIOS already relocated
;              to BD00H; no ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetInstallHooks: A=0 published; nonzero refused with nothing
;              published. Writes the address words at 0006H (BDOS), D304H
;              (WBOOT), D307H, D30AH, D30DH, D310H, D32EH (CONST, CONIN,
;              CONOUT, LIST, LISTST). Clobbers AF, BC, DE, HL, IX.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-publish.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independent requester hook publication. Include cpnet.request-hooks.inc
; and define CpNetInitSession, CpNetBdosEntry, CpNetWarmBoot, CpNetConsoleStatus, CpNetConsoleIn,
; CpNetConsoleOut, CpNetList and CpNetListStatus in the resident image.
; The caller establishes native CP/M mapping and prevents interrupts, NMIs
; and any external mutation of the validated vectors until return. Called
; only after the requester and SNIOS images are relocated and validated.
; A=0 publishes exactly once; on nonzero result this helper publishes no
; vectors. The captured state cannot be reused on refusal.
; SNIOS init can fail-stop and is never retried on a poisoned installation.
; AF, BC, DE, HL, IX clobbered.
CpNetInstallHooks:
; Capture refuses unknown vectors and a second install.
    CALL CpNetCaptureHooks
    OR A
    RET NZ
; Session state from the local BDOS (drive, user, DMA), then SNIOS init at
; BD00H.
    CALL CpNetInitSession
    OR A
    RET NZ
    CALL SniosBase+0x00
    OR A
    RET NZ
; Check the vectors again after init, and that WBOOT still points where it
; did at capture.
    CALL CpNetValidateHooks
    OR A
    RET NZ
    LD HL,(0xD304)
    LD DE,(CpNetOriginalWarm)
    OR A
    SBC HL,DE
    JP NZ,CpNetHooksInvalid
; Publish: WBOOT goes to CpNetPublishedWarm (image +6), the console/list
; vectors to the pass-through wrappers in cpnet.request-fallback.inc.
    LD HL,CpNetPublishedWarm
    LD (0xD304),HL
    LD HL,CpNetConsoleStatus
    LD (0xD307),HL
    LD HL,CpNetConsoleIn
    LD (0xD30A),HL
    LD HL,CpNetConsoleOut
    LD (0xD30D),HL
    LD HL,CpNetList
    LD (0xD310),HL
    LD HL,CpNetListStatus
    LD (0xD32E),HL
; Last, the BDOS address used by the JP at 0005H: CpNetPublishedBdos (+0).
    LD HL,CpNetPublishedBdos
    LD (0x0006),HL
    XOR A
    RET
