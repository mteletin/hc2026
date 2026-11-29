; ===========================================================================
; ram.banks.asm -- M: RAM disk over 128 banked 8 KiB pages (port 0x8B)
;
; What it is:  An overlay on the supplied CP/M 2.2 BIOS that adds drive M:
;              as a 1 MiB RAM disk on the virtual bank device: OUT 0x8B,n
;              shows 8 KiB bank n (0..127) at 0xA000-0xBFFF, OUT 0x8B,0xFF
;              puts ordinary RAM back. SELDSK, READ and WRITE are re-routed
;              through small dispatchers; A: and B: keep the original code.
; Builds:      ram.banks.bin and CPM22-HC-ram-banks-upgrade.DSK, by
;              tools/UpgradeBiosBuilder m (each ORG segment is written over the
;              BIOS image 0xD300-0xDAFF extracted from CPM22-HC.DSK)
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-ram-banks-v1
;              (bank device hc2000-ram-banks-8k128-v1); ORG overlays at 0xD492,
;              0xD53E, 0xD542 and from 0xD684 inside the original BIOS
; Interface:   BIOS SELDSK/READ/WRITE for C=12 (M:). Uses the original BIOS
;              variables 0xD871 (current drive), 0xD872 (track), 0xD873
;              (sector), 0xD875 (DMA) and its directory buffer 0xD895.
;              Port 0x8B only.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/ram.banks.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Clearly labelled reconstruction of the CP/M 2.2 disk BIOS for the virtual
; hc2000-v2-ram-banks-v1 profile. This is newly authored, not recovered firmware.
; Input baseline: the supplied CPM22-HC.DSK BIOS image D300-DAFF, extracted by
; the reproducible UpgradeBiosBuilder from sectors 0/3,5,7,9,2,4,6,8 and
; 1/1,3,5,7,9,2,4. Baseline BIOS SHA256:
; ad2bdb9053de9ec5fb971e7b660c3e07ace1fee8382cfa8f1c4f4610e48bcea4
;
; The overlays retain the CP/M BIOS entry-table locations and supplied A:/B:
; paths. Drive M: is CP/M drive number 12, a 1-MiB, 128-bank RAM disk. Each
; 128-record BIOS request maps one CP/M sector to one 128-byte slice of the
; selected 8-KiB bank. A labelled test-only guest INITM.COM initializes M's
; directory through BIOS WRITE; supplied PIP.COM exercises reads/writes. The
; supplied FORMAT.COM rejects M:, and this reconstruction is opt-in/test-only.
;
; Pinned contract: hc2000-ram-banks-abi-v2. Port 8B selects 00..7F and FF
; restores base memory; A000-BFFF is the 8-KiB window. Port 8D is not used.
;
; The original BIOS keeps its D681-D683 status shim (RET NC; SCF; RET). The
; remainder of its diagnostic/error table at D684-D7B6 is the bounded overlay
; area used by this reconstruction; A:/B: normal I/O code and buffers are kept.

; Three 3-byte JPs over the start of the original SELDSK (0xD492), WRITE
; (0xD53E) and READ (0xD542) routines. The jump table at 0xD300 still points
; at these addresses and is not changed.
ORG 0xD492
    JP MSelectDispatch
ORG 0xD53E
    JP MWriteDispatch
ORG 0xD542
    JP MReadDispatch

ORG 0xD684
; MSelectDispatch (SELDSK, C = drive): 12 selects M:. A: and B: continue at
; 0xD499, just after the original's own range check (LD A,C; CP 2;
; LD HL,0; RET NC), which the JP above replaced. Any other drive: HL=0.
MSelectDispatch:
    LD A,C
    CP 0x0C
    JP Z,MDriveSelect
    CP 0x02
    JP NC,MDriveInvalid
    JP 0xD499 ; continue the supplied A:/B: selector after its range check
; Record M: as the BIOS's current drive (0xD871) so READ/WRITE dispatch to
; it, and return its DPH.
MDriveSelect:
    LD A,0x0C
    LD (0xD871),A
    LD HL,MDPH
    RET
MDriveInvalid:
    LD HL,0x0000
    RET

; MWriteDispatch / MReadDispatch: the original WRITE (LD A,1) and READ
; (XOR A; LD C,0) entries both continue into the common floppy transfer at
; 0xD545. These redo the replaced instructions, except that M: goes to
; MWrite / MRead.
MWriteDispatch:
    LD A,(0xD871)
    CP 0x0C
    JP Z,MWrite
    LD A,0x01
    JP 0xD545 ; supplied floppy writer, retaining C's CP/M write type
MReadDispatch:
    LD A,(0xD871)
    CP 0x0C
    JP Z,MRead
    XOR A
    LD C,0x00
    JP 0xD545 ; supplied floppy reader

; MRead / MWrite: track (0xD872) = bank 0..127, sector (0xD873) = record
; 0..63 inside the 8 KiB bank (64 x 128 bytes). Map the bank at 0xA000,
; copy 128 bytes between bank + sector*128 and the DMA (0xD875), then
; OUT 0x8B,0xFF. Out: A=0 ok, A=1 bad track or sector. Clobbers A, BC, DE,
; HL. Interrupts are left as they are, and the DMA is not checked against
; the 0xA000-0xBFFF window.
MRead:
    LD A,(0xD872) ; track == bank index (one 64-sector track per bank)
    CP 0x80
    JR NC,MTransferError
    OUT (0x8B),A
    LD A,(0xD873) ; sector 0..63, each is 128 bytes
    CP 0x40
    JR NC,MReadErrorRestore
    ; HL = 0xA000 + sector*128.
    LD L,A
    LD H,0x00
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,0xA000
    ADD HL,DE
    LD DE,(0xD875) ; CP/M DMA destination
    LD BC,0x0080
    LDIR
    LD A,0xFF
    OUT (0x8B),A
    XOR A
    RET
; Bad sector after the bank was mapped: unmap it first.
MReadErrorRestore:
    LD A,0xFF
    OUT (0x8B),A
    JR MTransferError

MWrite:
    LD A,(0xD872)
    CP 0x80
    JR NC,MTransferError
    OUT (0x8B),A
    LD A,(0xD873)
    CP 0x40
    JR NC,MWriteErrorRestore
    LD L,A
    LD H,0x00
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,0xA000
    ADD HL,DE
    EX DE,HL
    LD HL,(0xD875) ; CP/M DMA source
    LD BC,0x0080
    LDIR
    LD A,0xFF
    OUT (0x8B),A
    XOR A
    RET
MWriteErrorRestore:
    LD A,0xFF
    OUT (0x8B),A
; A=1: the BIOS error result.
MTransferError:
    LD A,0x01
    RET

; The D681-D683 RET NC / SCF / RET status shim is retained byte-for-byte.
; Standard 16-byte CP/M DPH shares the supplied BIOS directory buffer at D895.
; MDPB uses 4-KiB blocks (DSM=255), so all 128 banks remain usable with a 32-byte ALV.
; MDPH: XLT 0, three BDOS scratch words, DIRBUF 0xD895 (shared with the
; floppies), DPB MDPB, CSV 0 (fixed media, no checksums), ALV MAlloc.
MDPH:
    DW 0x0000,0x0000,0x0000,0x0000,0xD895,MDPB,0x0000,MAlloc
; MDPB, 1 MiB: SPT 64 (one 8 KiB bank per track), BSH 5 / BLM 31 (4 KiB
; blocks), EXM 3, DSM 255, DRM 255, AL0 0xC0 (2 directory blocks), CKS 0,
; OFF 0.
MDPB:
    DW 64
    DB 5,31,3
    DW 255,255
    DB 0xC0,0x00
    DW 0,0
; 32-byte allocation vector: 256 blocks, one bit each.
MAlloc:
    DB 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0
    DB 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0
