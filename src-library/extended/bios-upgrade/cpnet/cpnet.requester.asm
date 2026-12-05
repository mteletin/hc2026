; ===========================================================================
; cpnet.requester.asm -- CP/NET requester (NDOS) for the extended HC2000
;
; What it is:  the resident network requester that sits between CP/M 2.2
;              programs and the local BDOS. It takes over the BDOS entry
;              (0005H) and the BIOS warm-boot vector. Disk and file calls for
;              drives that the SNIOS configuration table maps to a server go
;              out as CP/NET 1.2 messages; everything else reaches the
;              captured local BDOS unchanged. Remote drives are read-only in
;              this version. A warm boot reloads the CCP from A:CCP.SPR.
; Builds:      NDOS.SPR on HC2000-CPNET.DSK (also NDOS-CANDIDATE.SPR), by
;              tools/CpNetSprBuilder: it pastes the parts listed at the end
;              of this file in place of their include lines, assembles the
;              result at origin 0 and 0100H, and makes the SPR (image plus
;              relocation bitmap) from the two.
; Runs on:     extended HC2000 on CP/M 2.2, boot profile hc2000-v2-cpnet-v1
;              (paged expansion plus the X0-bound CP/NET card). Relocatable:
;              NETINST (cpnet.install.asm) places it in the pages just below
;              the SNIOS, so that it ends exactly at BD00H, with the CCP
;              directly below it.
; Interface:   image header (16 bytes, checked by the installer):
;                +0 JP CpNetBdosEntry   the new BDOS; published at 0006H
;                +3 JP CpNetColdInit    the installer's one-way handoff,
;                                       IX = 18-byte prepared-record table
;                +6 JP CpNetWarmBoot    published in the BIOS WBOOT vector
;                +9 "HCNR",1,0,0        ABI tag, version 1
;              SNIOS jump table it calls (BD00H): +0 init, +3 status, +6
;              configuration table address, +9 send message, +0CH receive
;              message, +0FH network error (stops the machine for good),
;              +12H warm-boot check. Owns its 512-byte stack, its session
;              state and one 261-byte message buffer.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.requester.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independent requester image, ABI HCNR/01. This is a static-only candidate;
; installed networking, failure recovery and CCP compatibility need proof.
ORG 0x0000
; The SNIOS's jump table (cpnet.snios.asm), where NETINST puts it, just above
; this image; the requester parts call its entries as SniosBase+n.
SniosBase EQU 0xBD00
; The 16-byte image header. Only the three JP targets are relocated; the
; installer (cpnet.pairvalidate.inc) checks the JPs, the tag and the bitmap.
; CpNetResidentBase is also the lowest resident byte: buffers that a server
; reply is written into must end at or below it (CpNetFileCheckSpan).
CpNetResidentBase:
CpNetPublishedBdos: JP CpNetBdosEntry
    JP CpNetColdInit
CpNetPublishedWarm: JP CpNetWarmBoot
    DB "HCNR",1,0,0

; ---------------------------------------------------------------------------
; CpNetColdInit -- entered once, by JP from the installer's commit step
; (SprCommitIndependentPair), after it relocated SNIOS, this image and the CCP.
; In:  IX = prepared-record table: three 6-byte records, SNIOS, NDOS, CCP,
;      each = file address, file size, destination (little-endian words).
; Out: never returns. Success ends in CpNetWarmBoot, which loads and enters
;      the CCP; any refusal halts with interrupts off (CpNetColdStop).
; SP moves to the resident stack first: the installer's stack is in the TPA,
; which the CCP reload is about to reuse.
; IX points to the validated 18-byte prepared-record table. Once the loader
; transfers here, failure cannot return to the displaced transient program.
; The caller guarantees stable native mapping and no NMI during publication.
CpNetColdInit:
    DI
    LD SP,CpNetRuntimeStackTop
    CALL CpNetValidateColdRecords
    OR A
    JP NZ,CpNetColdStop
; Validate the vectors, initialize the session and the SNIOS, then publish
; the new BDOS, WBOOT and console/list vectors (cpnet.request-publish.inc).
    CALL CpNetInstallHooks
    OR A
    JP NZ,CpNetColdStop
    JP CpNetWarmBoot

; ---------------------------------------------------------------------------
; CpNetValidateColdRecords -- check the layout the installer used against the
; fixed memory plan before anything relies on it:
;   SNIOS: destination BD00H, image exactly 0800H bytes;
;   NDOS:  destination is this image's own base, whole pages, ends at BD00H;
;   CCP:   page-aligned destination, whole pages, ends at this image's base.
; An SPR file starts with a 256-byte header whose bytes 1..2 are the image
; length; the records point at the files, so the lengths are read there.
; Saves the CCP destination and length (CpNetCcpAddress/Length) for warm boot.
; In:  IX = prepared-record table. Out: A=0 valid, A=FFH invalid.
; Clobbers AF, BC, DE, HL; IX unchanged.
; Confirm that the prepared allocations still meet the independent ABI.
; The installer has already preflighted the file spans, SPRs and signatures.
; IX and every source file must remain stable throughout this call.
CpNetValidateColdRecords:
; SNIOS record, destination word (+4): must be BD00H.
    LD L,(IX+4)
    LD H,(IX+5)
    LD DE,SniosBase
    OR A
    SBC HL,DE
    JP NZ,CpNetColdInvalid
; SNIOS file (+0) -> SPR header length at file+1: low byte 0, high byte 8.
    LD L,(IX+0)
    LD H,(IX+1)
    INC HL
    LD A,(HL)
    OR A
    JP NZ,CpNetColdInvalid
    INC HL
    LD A,(HL)
    CP 8
    JP NZ,CpNetColdInvalid
; NDOS record, destination word (+10): must be this image's own base.
    LD L,(IX+10)
    LD H,(IX+11)
    LD DE,CpNetResidentBase
    OR A
    SBC HL,DE
    JP NZ,CpNetColdInvalid
; NDOS file (+6) -> image length: whole pages (low byte 0), not zero, and
; base + length must be exactly BD00H, where the SNIOS starts.
    LD L,(IX+6)
    LD H,(IX+7)
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD A,C
    OR A
    JP NZ,CpNetColdInvalid
    LD A,B
    OR A
    JP Z,CpNetColdInvalid
    LD HL,CpNetResidentBase
    ADD HL,BC
    JP C,CpNetColdInvalid
    LD DE,SniosBase
    OR A
    SBC HL,DE
    JP NZ,CpNetColdInvalid
; CCP record, destination word (+16): page-aligned and not page 0.
    LD L,(IX+16)
    LD H,(IX+17)
    LD A,L
    OR A
    JP NZ,CpNetColdInvalid
    LD A,H
    OR A
    JP Z,CpNetColdInvalid
    LD (CpNetCcpAddress),HL
; CCP file (+12) -> image length: whole pages, not zero, and the CCP must end
; exactly where this image begins.
    LD L,(IX+12)
    LD H,(IX+13)
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD A,C
    OR A
    JP NZ,CpNetColdInvalid
    LD A,B
    OR A
    JP Z,CpNetColdInvalid
    LD (CpNetCcpLength),BC
    LD HL,(CpNetCcpAddress)
    ADD HL,BC
    JP C,CpNetColdInvalid
    LD DE,CpNetResidentBase
    OR A
    SBC HL,DE
    JP NZ,CpNetColdInvalid
    XOR A
    RET
CpNetColdInvalid:
    LD A,0xFF
    RET
; Where the CCP lives and its image length, from the cold records; every warm
; boot reloads the CCP to exactly this place and size.
CpNetCcpAddress: DW 0
CpNetCcpLength: DW 0

; ---------------------------------------------------------------------------
; CpNetWarmBoot -- BDOS function 0 (system reset), the BIOS WBOOT vector
; (D304H points at CpNetPublishedWarm) and the end of CpNetColdInit all come
; here. It replaces the BIOS warm boot: the local BDOS and the BIOS stay
; resident, and only the CCP, which programs may overwrite, is reloaded.
; Never returns: enters the CCP, or prints a message and halts.
; WBOOT abandons the caller stack. The SNIOS checks its terminal fault state
; before any file operation; a healthy reload preserves logical drive/user.
CpNetWarmBoot:
    DI
    LD SP,CpNetRuntimeStackTop
; SNIOS +12H: stops the machine if the network transport has failed.
    CALL SniosBase+0x12
; No directory search survives a warm boot (2 = no search active). It is set
; again after the reload, so the CCP always starts with none.
    LD A,2
    LD (CpNetSearchState),A
    EI
    CALL CpNetReloadCcp
    OR A
    JP NZ,CpNetReloadStop
    LD A,2
    LD (CpNetSearchState),A
; Enter the reloaded CCP at its first byte, the JP to its entry point.
    LD HL,(CpNetCcpAddress)
    JP (HL)
; Reload failed: the old CCP may have been overwritten by the last program,
; so there is nothing safe to enter. Print the zero-terminated message one
; character at a time through the captured BIOS CONOUT (C = character), then
; stop.
CpNetReloadStop:
    LD HL,CpNetReloadMessage
CpNetReloadMessageLoop:
    LD A,(HL)
    OR A
    JR Z,CpNetColdStop
    INC HL
    PUSH HL
    LD C,A
    CALL CpNetConsoleOut
    POP HL
    JR CpNetReloadMessageLoop
CpNetReloadMessage: DB 13,10,"CCP RELOAD FAILED - COLD RESTART REQUIRED",13,10,0
; CpNetColdStop -- terminal stop: interrupts off, HALT forever. Reached when
; the cold install is refused and after a failed CCP reload; only a cold
; restart and a fresh install recover.
CpNetColdStop:
    DI
    HALT
    JR CpNetColdStop

; The requester's parts, in the order the builder pastes them; each part's
; header says what it needs from the others. cpnet.sprload.inc (the SPR
; relocator) and cpnet.sprread.inc (the sequential file reader) are shared
; with the installer and are used here only by the CCP reload.
INCLUDE "cpnet.request-hooks.inc"
INCLUDE "cpnet.request-publish.inc"
INCLUDE "cpnet.request-fallback.inc"
INCLUDE "cpnet.request-session.inc"
INCLUDE "cpnet.request-frame.inc"
INCLUDE "cpnet.request-select.inc"
INCLUDE "cpnet.request-route.inc"
INCLUDE "cpnet.request-file.inc"
INCLUDE "cpnet.request-search.inc"
INCLUDE "cpnet.request-search-dispatch.inc"
INCLUDE "cpnet.sprload.inc"
INCLUDE "cpnet.sprread.inc"
INCLUDE "cpnet.request-ccp.inc"
; Resident stack for cold init, warm boot and the CCP reload. BDOS calls do
; not use it: they run on the caller's stack.
CpNetRuntimeStack: DEFS 512,0
CpNetRuntimeStackTop:
