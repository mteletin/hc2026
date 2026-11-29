; ===========================================================================
; cpnet.request-route.inc -- decide local or remote for a logical drive
;
; What it is:  reads one drive entry of the SNIOS configuration table to say
;              whether a logical drive is local, or which server and server
;              disk it is mapped to. Nothing is written. Table layout used
;              (CP/NET 1.2): +0 network status, +1 requester (slave) ID, then
;              16 two-byte entries for A: to P: from +2: byte 0 bit 7 set =
;              mapped to a server, bits 0..3 = server disk; byte 1 = server
;              ID. Further fields follow in the table but are not used here.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2, inside the requester; no ORG of
;              its own (part of the relocatable NDOS image)
; Interface:   CpNetResolveDisk (registers below). Callers get HL from SNIOS
;              +6 (CALL BD06H) just before.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-route.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independently resolve a CP/NET 1.2 requester disk mapping without modifying
; the configuration table or the caller's FCB. HL addresses the complete,
; readable SNIOS configuration table; A is the FCB drive byte (0=default,
; 1..16=A..P); E is the current logical disk (0..15).
; A=0 means local, A=1 means network with B=server disk 0..15 and C=server
; ID; A=0xFF rejects an invalid logical drive. AF, BC and HL are clobbered.
CpNetResolveDisk:
; An FCB drive byte of 0 means the current drive (from E); 1..16 mean A..P.
    OR A
    JR NZ,CpNetExplicitDisk
    LD A,E
    JR CpNetDiskIndex
CpNetExplicitDisk:
    DEC A
CpNetDiskIndex:
; Above P: (including an FCB drive byte of '?') is rejected with A=FFH.
    CP 16
    JR NC,CpNetDiskInvalid
; Entry address = table + 2 + 2 * drive.
    ADD A,A
    ADD A,2
    LD C,A
    LD B,0
    ADD HL,BC
    LD A,(HL)
; Bit 7 clear: a local drive.
    BIT 7,A
    JR Z,CpNetDiskLocal
    AND 0x0F
    LD B,A
    INC HL
    LD C,(HL)
    LD A,1
    RET
CpNetDiskLocal:
    XOR A
    RET
CpNetDiskInvalid:
    LD A,0xFF
    RET
