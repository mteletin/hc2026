; ===========================================================================
; ram.paged.v2.asm -- M: RAM disk firmware v2 in paged RAM (8 MiB)
;
; What it is:  The 8 MiB version of ram.paged.asm: drive M: as a RAM disk in
;              paged RAM, one 16 KiB page per CP/M track, mapped at
;              0x8000-0xBFFF through the M-transfer gate (port 0x7CFD) for one
;              128-byte record at a time via a bounce buffer. v2 uses 8 KiB
;              blocks and pages 0..511, so it also drives the page-high latch
;              0x7DFD and restores it. A: and B: run the original BIOS code.
; Builds:      ram.paged.v2.bin and CPM22-HC-ram-paged-v2-upgrade.DSK, by
;              tools/UpgradeBiosBuilder m-paged-v2 (a 3 KiB BIOS 0xD300-0xDEFF,
;              booted as 17 sectors)
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-paged-m-v2
;              (paged RAM policy hc2000-ram-paged-m-transfer-16k65536-v2);
;              vector operands 0xD301-0xD32C, DPH/DPB at 0xDB15, code at 0xDCB4
; Interface:   BIOS BOOT, WBOOT, HOME, SELDSK, SETTRK, SETSEC, READ, WRITE.
;              M: is drive 12. Ports: 0x7CFD gate (reads 0x40 = present, base
;              view, unlocked; 0x41 = page mapped; write 1 maps, 0 unmaps),
;              0x7EFD page number low byte, 0x7DFD high byte (0 or 1).
;              Owns 0xDB15-0xDEFF; private stack 0xDEA0-0xDEFF.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/ram.paged.v2.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Sole source-stage M firmware v2, hc2000-v2-paged-m-v2 / base-view v3 (PO ruling 634840, 8 KiB fallback).
; NOT runtime qualified. Builder MUST reject code beyond DE7F (no spill).
; Retain original D300-DB14 except these standard vector operands.
; SETDMA D324 remains original D539: GLOBAL D875, not per drive.
; Diff from ram.paged.asm (v1): DPB geometry (BSH 6, BLM 63, CKS 0, AL0 0x80), exact own
; directory DMA, and page-high group 0 or 1 (M: v2 pages 0-511). Track selects both latches;
; the caller's latches are restored. Layout stays code DCB4-DE7F, scratch DE80-DE9F,
; stack DEA0-DEFF, SP=DF00; ALV stays 128 bytes DB34-DBB3.
; Vector operands: only the 2-byte targets inside the BIOS jump table change
; (BOOT 0xD300, WBOOT 0xD303, HOME 0xD318, SELDSK 0xD31B, SETTRK 0xD31E,
; SETSEC 0xD321, READ 0xD327, WRITE 0xD32A). The builder checks that each
; still held its original target.
ORG 0xD301
    DW MCold
ORG 0xD304
    DW MWarm
ORG 0xD319
    DW MHome
ORG 0xD31C
    DW MSelect
ORG 0xD31F
    DW MTrack
ORG 0xD322
    DW MSector
ORG 0xD328
    DW MRead
ORG 0xD32B
    DW MWrite

; Scratch variables, 0xDE80-0xDE9F:
;   Selected   1 = M: is the current BIOS drive, 0 = a floppy
;   Operation  0 read, 1 write
;   Track, Sector  last SETTRK / SETSEC values for M: (2 bytes each)
;   Dma        the request's DMA, read once from 0xD875
;   SavedSP    caller's SP during the private section
;   Bank       caller's page latches: +0 from 0x7EFD, +1 from 0x7DFD
;   Iff        1 = the caller had interrupts enabled
;   Gate       cleared on each request, not read
;   Pending    1 while a request runs (a nested request is refused)
;   Status     result; 1 until the copy succeeded and the base view is back
;   Control    defined, not used in v2
;   Window     record address in 0x8000-0xBFFF (briefly the last DMA byte)
Selected EQU 0xDE80
Operation EQU 0xDE81
Track EQU 0xDE82
Sector EQU 0xDE84
Dma EQU 0xDE86
SavedSP EQU 0xDE88
Bank EQU 0xDE8A
Iff EQU 0xDE8C
Gate EQU 0xDE8D
Pending EQU 0xDE8E
Status EQU 0xDE8F
Control EQU 0xDE90
Window EQU 0xDE91
; Bounce: 128 bytes at 0xDBB4-0xDC33, above the 0x8000-0xBFFF window, so
; the DMA side of a copy always happens with the base view mapped.
Bounce EQU 0xDBB4

; Extension layout above the original BIOS (0xD300-0xDAFF):
;   DB15-DB24 DPH, DB25-DB33 DPB, DB34-DBB3 ALV (128 bytes), DBB4-DC33
;   bounce, DC34-DCB3 directory buffer, DCB4-DE7F code (at most 460 bytes),
;   DE80-DE9F scratch, DEA0-DEFF private stack (SP starts at 0xDF00).
ORG 0xDB15
; MDPH: XLT 0, three BDOS scratch words, DIRBUF 0xDC34, DPB MDPB, CSV 0
; (fixed media), ALV 0xDB34.
MDPH:
    DW 0,0,0,0,0xDC34,MDPB,0,0xDB34
; MDPB, 8 MiB: SPT 128 (one 16 KiB page per track), BSH 6 / BLM 63 (8 KiB
; blocks), EXM 1, DSM 1023, DRM 255, AL0 0x80 (1 directory block), CKS 0,
; OFF 0. Tracks 0..511 are pages 0..511. EXM 1 makes one directory entry
; map 32 KiB (4 of its 8 block pointers), the same as the host's
; CpmFs.MVolumeV2.
MDPB:
    DW 128
    DB 6,63,1
    DW 1023,255
    DB 0x80,0
    DW 0,0
; ALV, bounce, directory, scratch and stack are private zero-initialized
; extension storage, not flattened holes in the retained original BIOS.

ORG 0xDCB4
MCodeStart:
; MCold / MWarm (BOOT / WBOOT vectors): unmap the transfer window (a write of
; 0 to 0x7CFD works even when the page latch is locked), forget the M:
; selection, any pending request, track and sector, then continue in the
; original cold (0xD3A6) or warm (0xD3C1) boot.
MCold:
    LD HL,0xD3A6
    JR MInit
MWarm:
    LD HL,0xD3C1
MInit:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    LD (Selected),A
    LD (Pending),A
    LD (Track),A
    LD (Track+1),A
    LD (Sector),A
    LD (Sector+1),A
    JP (HL)
; MHome / MTrack / MSector: remember the value for M:, then always continue
; in the original routine (0xD52D, 0xD52F, 0xD534), which keeps its own copy.
MHome:
    LD HL,0
    LD (Track),HL
    JP 0xD52D
MTrack:
    LD (Track),BC
    JP 0xD52F
MSector:
    LD (Sector),BC
    JP 0xD534
; MSelect (SELDSK, C = drive): 12 = M: returns MDPH; A: and B: clear the
; M: flag and go to the original 0xD492; any other drive returns HL=0.
MSelect:
    LD A,C
    CP 12
    JR Z,MSelectM
    CP 2
    JR NC,MInvalid
    XOR A
    LD (Selected),A
    JP 0xD492
MSelectM:
    LD A,1
    LD (Selected),A
    LD HL,MDPH
    RET
MInvalid:
    LD HL,0
    RET
; MWrite / MRead (BIOS WRITE / READ): floppies go to the original 0xD53E /
; 0xD542. For M:, E = 1 marks a write and E = 0 a read; then MRequest.
MWrite:
    LD A,(Selected)
    OR A
    JP Z,0xD53E
    LD E,1
    JR MRequest
MRead:
    LD A,(Selected)
    OR A
    JP Z,0xD542
    LD E,0
; MRequest: move one 128-byte record between the DMA and page Track (0..511),
; record Sector (0..127, at 0x8000 + Sector*128 while the page is mapped).
; The preflight, on the caller's stack, refuses (A=1) unless: no request is
; pending, the gate reads exactly 0x40, the page-high latch and Track's high
; byte are 0 or 1, Sector < 128, and the DMA span is allowed and does not
; touch the caller's return address. Out: A=0 ok, A=1 refused or failed.
; Keeps the caller's IFF; clobbers BC, DE, HL.
MRequest:
    ; IFF2 captured before DI; preflight runs on ORIGINAL caller stack.
    ; PUSH AF is balanced on every refusal/admission, preserving parity.
    LD A,I
    JP PE,MTransferIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
MTransferIff:
    DI
    PUSH AF
    LD A,(Pending)
    OR A
    JP NZ,MReject
    LD BC,0x7CFD
    IN A,(C)
    CP 0x40 ; exact presence, BASE, unlocked, no reserved bits
    JP NZ,MReject
    LD B,0x7D
    IN A,(C)
    CP 2 ; v2 page-high group: 0 or 1 (pages 0-511)
    JP NC,MReject
    LD A,(Track+1)
    CP 2 ; v2 page-high group: 0 or 1 (pages 0-511)
    JP NC,MReject
    LD HL,(Sector)
    LD A,H
    OR A
    JP NZ,MReject
    BIT 7,L
    JP NZ,MReject
    ; Trusted CP/M BIOS BASE entry: original 7E setup makes low RAM writable.
    ; No caller data in OS C500-FFFF or page-zero control 0000-007F.
    ; BDOS also uses our DPH-owned directory DC34-DCB3, admitted exactly.
    LD HL,(0xD875) ; capture GLOBAL DMA exactly once for this request
    LD (Dma),HL
    ; Refuse a DMA in page zero (0x0000-0x007F).
    LD A,H
    OR A
    JR NZ,MDmaLowOK
    BIT 7,L
    JP Z,MReject
MDmaLowOK:
    ; HL = last DMA byte: it must not wrap past 0xFFFF, and must lie below
    ; 0xC500 unless it is 0xDCB3, the end of the directory buffer.
    LD BC,127
    ADD HL,BC
    JP C,MReject
    LD A,H
    CP 0xC5
    JR C,MDmaBoundsOK
    CP 0xDC
    JP NZ,MReject
    LD A,L
    CP 0xB3 ; end address uniquely identifies the private directory DMA DC34
    JP NZ,MReject
MDmaBoundsOK:
    ; Reject overlap with saved IFF and caller return word [SP,SP+4).
    ; HL = last DMA byte; stack must not wrap.
    LD (Window),HL ; temporary end, only after nested-entry refusal
    LD HL,0
    ADD HL,SP
    LD BC,4
    ADD HL,BC
    JP C,MReject
    LD BC,(Dma)
    OR A
    SBC HL,BC ; SP+4-DMA
    JR C,MDmaStackOK
    JR Z,MDmaStackOK
    LD HL,0
    ADD HL,SP
    LD BC,(Window)
    OR A
    SBC HL,BC ; SP-last; positive => no overlap
    JP C,MReject
    JP Z,MReject
; Admitted: record the operation and the caller's IFF (P/V from LD A,I),
; then switch to the private stack.
MDmaStackOK:
    LD A,E
    LD (Operation),A
    POP AF
    LD A,0
    JP PO,MIffSaved
    INC A
MIffSaved:
    LD (Iff),A
    LD (SavedSP),SP
    LD SP,0xDF00
; Private section: interrupts off, private stack.
MPrivateStart:
    ; No PUSH, recursion, ROM/FDC/console or interrupt entry here.
    ; Each CALL below has depth one (2 bytes), helper has no CALL/PUSH.
    LD A,1
    LD (Pending),A
    LD (Status),A
    XOR A
    LD (Gate),A
    ; Save the caller's page latches (0x7EFD low, 0x7DFD high).
    LD BC,0x7EFD
    IN A,(C)
    LD (Bank),A
    LD B,0x7D
    IN A,(C)
    LD (Bank+1),A
    LD A,(Operation)
    OR A
    JR Z,MMap
    ; Write: copy the DMA into the bounce buffer while the base view is
    ; still mapped.
    LD HL,(Dma)
    LD DE,Bounce
    CALL MCopy
; MMap: select page Track: low byte on 0x7EFD, read back (a locked latch
; ignores the write), high byte on 0x7DFD; then switch the gate on (write 1
; to 0x7CFD, read back 0x41). A failed check goes to MRestore with Status
; still 1.
MMap:
    LD HL,(Sector)
    ; sector*128 + 8000, no wrap for admitted sector0..127.
    LD A,L
    RRCA
    LD H,A
    AND 0x80
    LD L,A
    LD A,H
    AND 0x3F
    OR 0x80
    LD H,A
    LD (Window),HL
    LD BC,0x7EFD
    LD A,(Track)
    OUT (C),A
    IN A,(C)
    LD HL,Track
    CP (HL)
    JR NZ,MRestore
    LD B,0x7D
    LD A,(Track+1)
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A
    IN A,(C)
    CP 0x41
    JR NZ,MRestore
    ; Read: page -> bounce. Write: bounce -> page.
    LD A,(Operation)
    OR A
    LD HL,(Window)
    LD DE,Bounce
    JR Z,MPageCopy
    EX DE,HL
MPageCopy:
    CALL MCopy
    XOR A
    LD (Status),A
; MRestore: gate off (must read back 0x40, else Status=1), then restore both
; of the caller's page latches. A read copies bounce -> DMA only after this,
; so the DMA is written with the base view mapped.
MRestore:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    IN A,(C)
    CP 0x40
    JR Z,MBaseRestored
    LD A,1
    LD (Status),A
MBaseRestored:
    LD B,0x7E
    LD A,(Bank)
    OUT (C),A
    LD B,0x7D
    LD A,(Bank+1)
    OUT (C),A
    LD A,(Status)
    OR A
    JR NZ,MExit
    LD A,(Operation)
    OR A
    JR NZ,MExit
    LD HL,Bounce
    LD DE,(Dma)
    CALL MCopy
; Clear Pending and go back to the caller's stack.
MExit:
    XOR A
    LD (Pending),A
    LD SP,(SavedSP)
MPrivateEnd:
    ; A = Status; EI only if the caller had interrupts enabled.
    LD A,(Iff)
    OR A
    LD A,(Status)
    RET Z
    EI
    RET ; EI delay: caller return completes before IRQ acceptance
; MReject: preflight refusal. Drop the saved AF (P/V = caller's IFF2),
; return A=1 and re-enable interrupts only if they were on.
MReject:
    POP AF
    LD A,1
    RET PO
    EI
    RET
; MCopy: copy 128 bytes from HL to DE. Clobbers BC, DE, HL.
MCopy:
    LD BC,128
    LDIR
    RET
; MCodeEnd must not pass 0xDE80; the builder refuses a larger image.
MCodeEnd:
; No ORG-to-scratch here: an oversized candidate remains visibly oversized.
; Builder records actual segments/symbols then fails closed before media output.
; Combined-chain pins: dispatch.sites.inc (hdd/tape installer preflights) names
; these addresses; fail closed if the layout moves.
ASSERT MCold == 0xDCB4
ASSERT MWarm == 0xDCB9
ASSERT MHome == 0xDCD5
ASSERT MSelect == 0xDCEC
ASSERT MTrack == 0xDCDE
ASSERT MSector == 0xDCE5
ASSERT MRead == 0xDD14
ASSERT MWrite == 0xDD09
