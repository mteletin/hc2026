; ===========================================================================
; cpnet.snios.asm -- SNIOS.SPR, the CP/NET network I/O driver for the X0 card
;
; What it is:  the SNIOS (slave network I/O system) of CP/NET 1.2: the
;              hardware layer the requester (NDOS) calls through a standard
;              seven-entry jump table. SNDMSG stages the message into the
;              CP/NET card's DMA page through the thunk (cpnet.thunk.asm)
;              and has the X0 DMA move it into the card, which runs the
;              exchange with the server; RCVMSG polls for the reply and
;              drains it byte by byte. A transport fault is terminal: the
;              SNIOS marks itself poisoned, writes "CP/NET FAULT COLD
;              RESTART" on the top screen line and halts.
; Builds:      SNIOS.SPR (8 pages, 0x800 bytes: driver 0xBD00-0xBFFF plus the
;              five-page staging island 0xC000-0xC4FF), by
;              tools/CpNetSprBuilder. It pastes cpnet.thunk.asm over the
;              include line and assembles with the island at 0x0300, 0x0400
;              and 0xC000 to build and check the page-relocation bitmap.
; Runs on:     extended HC2000 on CP/M 2.2 with the X0 platform, the CP/NET
;              card (version 2) and the M-transfer paged RAM; installed by
;              NETINST at 0xBD00 (over the stock CCP, right below the local
;              BDOS at 0xC500).
; Interface:   jump table at 0xBD00, see Snios below. SNDMSG and RCVMSG take
;              BC = message (FMT, DID, SID, FNC, SIZ, then SIZ+1 bytes), keep
;              BC, DE, HL, IX, IY and return A = 0; they never return a
;              failure. Card ports (16-bit, IN/OUT (C)): 0x719D data, 0x729D
;              command, 0x739D status, 0x749D version. Owns the 173-byte
;              configuration table, its state and a 32-byte stack.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.snios.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Uninstalled CP/NET SNIOS candidate for the C500 local BDOS layout.
; SEND uses shared X0 DMA and the dispatcher; RECEIVE drains the bounded reply.
; This source is not an installed SPR or a complete warm-boot lifecycle.
; A transport fault is terminal for this resident installation. Only a cold
; restart and fresh installation may recreate the requester and mappings.
; The staging island comes first (0xC000-0xC4FF). Its NativeIsland symbol
; is the one address the builder varies; everything here follows from it.
INCLUDE "cpnet.thunk.asm"

; The driver proper: the three pages just below the island, 0xBD00-0xBFFF.
ORG NativeIsland-0x300
INCLUDE "cpnet.snios-driver.inc"
    ASSERT $ <= NativeIsland

; One byte at the island's last address (0xC4FF) makes the assembled image
; cover all eight pages, so the SPR reserves the whole island.
ORG NativeIsland+0x4FF
    DB 0
