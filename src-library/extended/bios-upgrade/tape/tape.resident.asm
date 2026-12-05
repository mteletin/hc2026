; ===========================================================================
; tape.resident.asm -- tape volume driver, resident at 0x6000
;
; What it is:  The code TAPEINIT leaves at 0x6000. It serves one extra CP/M
;              drive (C:..P:, not M:) from a tape volume image the emulator
;              holds in paged RAM. Each CP/M track is one 16 KiB page; for each
;              128-byte record the page is selected on the latches
;              0x7EFD / 0x7DFD so it shows at 0x8000-0xBFFF, the record is
;              copied through a bounce buffer below the window, and the
;              caller's latches are put back.
; Builds:      part of TAPEINIT.COM: included by tape.init.asm inside PHASE
;              0x6000; not assembled on its own (it needs tape.layout.inc)
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-paged-tape-v2;
;              code and data 0x6000-0x733F, stack below 0x7F00
; Interface:   0x6000 JP TapeWarmResume (BIOS warm-boot exit), 0x6003 JP to
;              the original BDOS (the lowered BDOS vector). BIOS hooks
;              TapeHome, TapeSelect, TapeTrack, TapeSector, TapeRead,
;              TapeWrite, TapeWarm. Reads the descriptor at 0x7400; ports
;              0x7FFD (read only), 0x7EFD and 0x7DFD.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/tape.resident.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Executed outside the permanently enabled 8000-BFFF plain-paged window.
; No firmware call, IRQ or caller stack access while another bank is visible.
; Entry points. The BIOS warm boot ends with JP 0x6000 (patched at 0xD467);
; 0x6003 is what (0x0006) holds, so programs see the TPA end there.
TapeResidentStart:
    JP TapeWarmResume
    JP TapeOriginalBdos
; BIOS hooks. TapeSelected (set by TapeSelect) decides: A: and B: (0, 1) go
; to the original BIOS routine; the tape drive is handled here.
;
; TapeHome (HOME): track 0.
TapeHome:
    LD A,(TapeSelected)
    CP 2
    JP C,0xD52D
    LD B,A
    LD A,(TapeLetter)
    CP B
    JR NZ,TapeHomePrev
    LD HL,0
    LD (TapeTrackValue),HL
    RET
TapeHomePrev:
    LD HL,(TapePrevHome)
    JP (HL)
TapeTrack:
    ; Compare the tape letter in D (not B): this chains the track value (BC) on to
    ; the previous handler, and the M: store's MTrack records BC, so leaving the
    ; drive number in B (e.g. 0x0C for M:) would corrupt the stored track. D is a
    ; free scratch on this chain: MSector/MTrack only read BC, and MRequest clobbers
    ; D itself. Length-neutral with the original (LD D,A / CP D are 1-byte each).
    LD (TapeTrackValue),BC
    LD A,(TapeSelected)
    LD D,A
    CP 2
    JR C,TapeTrackAb
    LD A,(TapeLetter)
    CP D
    RET Z
    LD HL,(TapePrevTrack)
    JP (HL)
TapeTrackAb:
    JP 0xD52F
; TapeSector (SETSEC, BC = record, 0..127 on the tape drive): the same,
; original 0xD534.
TapeSector:
    ; As TapeTrack: compare the letter in D so the sector value (BC) reaches the
    ; previous handler (the M: store's MSector) intact.
    LD (TapeSectorValue),BC
    LD A,(TapeSelected)
    LD D,A
    CP 2
    JR C,TapeSectorAb
    LD A,(TapeLetter)
    CP D
    RET Z
    LD HL,(TapePrevSector)
    JP (HL)
TapeSectorAb:
    JP 0xD534
; TapeSelect (SELDSK, C = drive): A: and B: go to the original 0xD492. The
; tape drive returns HL = TapeDph while the descriptor is valid and C is its
; drive number; anything else returns HL=0.
TapeSelect:
    LD A,C
    CP 2
    JR NC,TapeSelectVolume
    LD (TapeSelected),A
    LD HL,(TapePrevSelect)
    JP (HL)
TapeSelectVolume:
    LD A,(TapeDescriptor)
    CP 1
    JR NZ,TapeSelectPass
    LD A,(TapeLetter)
    CP C
    JR NZ,TapeSelectPass
    LD (TapeSelected),A
    LD HL,TapeDph
    RET
TapeSelectPass:
    LD A,C
    LD (TapeSelected),A
    LD HL,(TapePrevSelect)
    JP (HL)
TapeRead:
    LD A,(TapeSelected)
    CP 2
    JP C,0xD542
    LD B,A
    LD A,(TapeLetter)
    CP B
    JR NZ,TapeReadPrev
    XOR A
    JR TapeIo
TapeReadPrev:
    LD HL,(TapePrevRead)
    JP (HL)
TapeWrite:
    LD A,(TapeSelected)
    CP 2
    JP C,0xD53E
    LD B,A
    LD A,(TapeLetter)
    CP B
    JR Z,TapeWriteLetter
    LD HL,(TapePrevWrite)
    JP (HL)
TapeWriteLetter:
    LD A,1
; A = 0 read / 1 write.
TapeIo:
    LD (TapeOperation),A
    PUSH BC
    PUSH DE
    PUSH HL
    LD A,I
    JP PE,TapeIoIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
TapeIoIff:
    PUSH AF
    DI
    LD (TapeSavedSp),SP
    LD SP,TapeStackTop
    CALL TapeTransfer
    LD (TapeResult),A
    LD SP,(TapeSavedSp)
    POP AF
    JP PO,TapeNoEi
    EI
TapeNoEi:
    POP HL
    POP DE
    POP BC
    LD A,(TapeResult)
    RET
; TapeTransfer: one 128-byte record between the BIOS DMA (0xD875) and the
; volume: page TapeFirstPage + track, at 0x8000 + record*128 while mapped.
; Every check runs before a latch or a destination byte changes.
; Out: A=0 ok, A=1 refused or failed. Clobbers A, BC, DE, HL.
TapeTransfer:
    ; Validate everything before changing a latch or destination byte.
    LD A,(TapeDescriptor)
    CP 1
    JP NZ,TapeRefused
    ; Paging must be present (0xFF means no device) and not locked (bit 5).
    LD BC,0x7FFD
    IN A,(C)
    CP 0xFF
    JP Z,TapeRefused
    AND 0x20
    JP NZ,TapeRefused
    ; Save the caller's 0x7FFD value (this code never writes 0x7FFD) and its
    ; two page latches.
    IN A,(C)
    LD (TapeSavedControl),A
    LD BC,0x7EFD
    IN A,(C)
    LD (TapeSavedBank),A
    LD B,0x7D
    IN A,(C)
    LD (TapeSavedBank+1),A
    ; Record < 128 (SPT 128: one 16 KiB page per track).
    LD HL,(TapeSectorValue)
    LD A,H
    OR A
    JP NZ,TapeRefused
    LD A,L
    CP 128
    JP NC,TapeRefused
    ; Block index = track*4 + sector/32, compare against image/4096.
    LD A,L
    SRL A
    SRL A
    SRL A
    SRL A
    SRL A
    LD E,A
    LD D,0
    ; Track < 512, and its block (4 per track) must be inside the volume.
    LD HL,(TapeTrackValue)
    LD A,H
    CP 2
    JP NC,TapeRefused
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,(TapeBlocks)
    OR A
    SBC HL,DE
    JP NC,TapeRefused
    LD HL,(0xD875)
    LD (TapeDma),HL
    ; User DMA may be TPA or a window address (via the bounce). The only
    ; resident-owned DMA accepted is its exact 128-byte directory buffer.
    ; Accepted: 0x0000-0x5F80, exactly TapeDirectory, or 0x8000-0xBF80, so
    ; all 128 bytes lie below the resident, in the directory, or in the window.
    LD DE,0x5F81
    OR A
    SBC HL,DE
    JR C,TapeDmaValid
    LD HL,(TapeDma)
    LD DE,TapeDirectory
    OR A
    SBC HL,DE
    JR Z,TapeDmaValid
    LD HL,(TapeDma)
    LD DE,0x8000
    OR A
    SBC HL,DE
    JR C,TapeRefused
    LD DE,0x3F81
    OR A
    SBC HL,DE
    JR NC,TapeRefused
; Write: refuse a write-protected volume, then copy the DMA to the bounce
; buffer before any page is mapped.
TapeDmaValid:
    LD A,(TapeOperation)
    OR A
    JR Z,TapeMap
    LD A,(TapeProtected)
    OR A
    JR NZ,TapeRefused
    LD HL,(TapeDma)
    LD DE,TapeBounce
    LD BC,128
    LDIR
; TapeMap: page TapeFirstPage + track goes on 0x7EFD (low) and 0x7DFD (high);
; the record is at 0x8000 + record*128.
TapeMap:
    ; Preserve control, including ROM/display selection; change only bank.
    LD HL,(TapeFirstPage)
    LD DE,(TapeTrackValue)
    ADD HL,DE
    JR C,TapeRefused
    LD BC,0x7EFD
    OUT (C),L
    LD BC,0x7DFD
    OUT (C),H
    LD A,(TapeSectorValue)
    LD L,0
    SRL A
    RR L
    ADD A,0x80
    LD H,A
    ; Read: window -> bounce, put the caller's latches back, bounce -> DMA.
    LD A,(TapeOperation)
    OR A
    JR NZ,TapeStore
    LD DE,TapeBounce
    LD BC,128
    LDIR
    CALL TapeRestoreBank
    LD HL,TapeBounce
    LD DE,(TapeDma)
    LD BC,128
    LDIR
    XOR A
    RET
; TapeStore: bounce -> window one byte at a time, reading each back; a byte
; that does not stick refuses the write. The latches are restored either way.
TapeStore:
    EX DE,HL
    LD HL,TapeBounce
    LD B,128
TapeStoreByte:
    LD A,(HL)
    LD (DE),A
    LD A,(DE)
    CP (HL)
    JR NZ,TapeStoreRefused
    INC HL
    INC DE
    DJNZ TapeStoreByte
    CALL TapeRestoreBank
    XOR A
    RET
TapeStoreRefused:
    CALL TapeRestoreBank
; Refusal result: A=1.
TapeRefused:
    LD A,1
    RET
; TapeRestoreBank: put the caller's page latches back. Clobbers A, BC.
TapeRestoreBank:
    LD BC,0x7EFD
    LD A,(TapeSavedBank)
    OUT (C),A
    LD BC,0x7DFD
    LD A,(TapeSavedBank+1)
    OUT (C),A
    RET
; TapeWarm (BIOS WBOOT vector): straight on to the original warm boot.
TapeWarm:
    ; Retained warmboot reloads only BD00+ and jumps through patched D467.
    ; Combined chain: the stock target on a stock BIOS, the M-v2 warm hook on
    ; the workstation paged BIOS (dispatch.sites.inc pins both).
    LD HL,(TapePrevWarm)
    JP (HL)
TapeWarmResume:
    LD HL,(0xC3F5)
    LD DE,0xBD00
    OR A
    SBC HL,DE
    JR NZ,TapeWarmRefused
    LD HL,0x6000
    LD (0xC3F5),HL
    LD HL,0x6003
    LD (0x0006),HL
    JP 0xBD00
TapeWarmRefused:
    DI
    HALT
    JR TapeWarmRefused
; Code must end below 0x7000, where the variables start.
TapeCodeEnd:
ASSERT TapeCodeEnd < 0x7000
; Combined-chain pins: dispatch.sites.inc (hdd installer preflight) names these
; addresses; fail closed if the payload layout moves.
ASSERT TapeHome == 0x6006
ASSERT TapeTrack == 0x6020
ASSERT TapeSector == 0x6038
ASSERT TapeSelect == 0x6050
ASSERT TapeRead == 0x6078
ASSERT TapeWrite == 0x608E
ASSERT TapeWarm == 0x61DA
ASSERT TapeResidentStart + 3 == 0x6003
DEFS 0x7000-$,0
; Binding fields live only in the owner-written common-RAM descriptor.
; Resident variables at 0x7000: selected drive, operation (0 read, 1 write),
; track, record, saved SP, DMA, saved 0x7FFD value (not read back), saved
; page latches (2), result.
TapeSelected: DB 0
TapeOperation: DB 0
TapeTrackValue: DW 0
TapeSectorValue: DW 0
TapeSavedSp: DW 0
TapeDma: DW 0
TapeSavedControl: DB 0
TapeSavedBank: DW 0
TapeResult: DB 0
DEFS 0x7040-$,0
; TapeDph: XLT 0, three BDOS scratch words, DIRBUF TapeDirectory, DPB
; TapeDpb, CSV TapeCsv (64 bytes), ALV TapeAlv.
TapeDph:
    DW 0,0,0,0,TapeDirectory,TapeDpb,TapeCsv,TapeAlv
; TapeDpb: SPT 128 (one 16 KiB page per track), BSH 5 / BLM 31 (4 KiB
; blocks), EXM (+4) and DSM (+5) set by TAPEINIT, DRM 255, AL0 0xC0
; (2 directory blocks), CKS 64 (directory checksummed), OFF 0.
TapeDpb:
    ; SPT128, 4-KiB blocks, DSM/EXM set from the mounted image by init.
    DW 128
    DB 5,31,1
    DW 0,255
    DB 0xC0,0
    DW 64,0
; Zeros through the directory, bounce, ALV and CSV areas (to 0x733F), so the
; install copy clears them.
DEFS 0x7340-$,0
TapeResidentEnd:
ASSERT TapeResidentEnd < 0x7400
