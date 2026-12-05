; ===========================================================================
; cpnet3.ndos.asm -- NDOS3, the CP/NET requester for CP/M 3, as an RSX
;
; What it is:  the CP/M 2.2 requester's network parts and the SNIOS driver
;              as one Resident System Extension. Disk and file calls for
;              drives that the configuration table maps to a server go out
;              as CP/NET 1.2 messages; everything else goes on down the RSX
;              chain to the BDOS. Remote drives are read-only, as in 2.2.
; Builds:      the RSX attached to NETINST.COM for CP/M 3, by
;              tools/CpNetSprBuilder: it assembles this file at 0x0100 and
;              0x0200 and makes the page-relocation bitmap from the two, as
;              a PRL. DRI's LOADER (CCP.COM) relocates it just under the
;              page (0006) points into, links it into the chain and moves
;              (0006) and @MXTPA down to it.
; Runs on:     the extended HC2000 under CP/M 3 (3.0 and 3.9) with the CP/NET
;              card: the X0 DMA and the BIOS's record mover (JP MTransfer at
;              0xD37A, its MBuffer word at 0xD37D).
; Interface:   the RSX prefix below (DRI's 27 bytes). Remove flag 0: it stays
;              across warm starts. BDOS function 60 with an RSX parameter
;              block whose function byte is 0x4E ('N') initialises it once
;              and answers A = 0, HL = its base; NETINST, NETLOGIN and
;              NETMAP find it that way. BDOS 64, 65, 68 and 69 as in 2.2.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG 0x0100
; The RSX prefix (CP/M 3 Programmer's Guide 4.4.1). The LOADER fills the
; serial number, the next jump and the previous link.
Ndos3Base:
    DB 0,0,0,0,0,0
    JP Ndos3Entry
Ndos3Next:
    JP 0
Ndos3Prev:
    DW 0
Ndos3Remove:
    DB 0
    DB 0                    ; banked and nonbanked systems alike
Ndos3Name:
    DB "NDOS3   "
    DB 0                    ; not the LOADER
    DB 0,0

; The SNIOS is linked in, after the requester's buffers (ReceiveMessage
; checks that a reply lands below it).
SniosBase EQU Snios
; The shared file part refuses a buffer that ends above CpNetResidentBase;
; under CP/M 3 a caller's buffer may lie above NDOS3 too (the LOADER, the RSX
; below the BDOS, reads programs with an FCB of its own), so that check only
; refuses a span that wraps, and the glue refuses one in NDOS3 itself
; (Ndos3Overlaps).
CpNetResidentBase EQU 0xFFFF

INCLUDE "cpnet3.glue.inc"
INCLUDE "cpnet.request-session.inc"
INCLUDE "cpnet.request-frame.inc"
INCLUDE "cpnet.request-select.inc"
INCLUDE "cpnet.request-route.inc"
INCLUDE "cpnet.request-file.inc"
INCLUDE "cpnet.request-search.inc"
INCLUDE "cpnet.request-search-dispatch.inc"
INCLUDE "cpnet.snios-driver.inc"
INCLUDE "cpnet3.snios.inc"
Ndos3End:
