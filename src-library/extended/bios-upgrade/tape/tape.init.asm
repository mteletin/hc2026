; ===========================================================================
; tape.init.asm -- TAPEINIT.COM, installs the tape volume driver
;
; What it is:  Installer for one extra CP/M drive backed by a mounted tape
;              volume image held in paged RAM. The app binds the COM to one
;              mount by writing the volume's first page, size, drive and write
;              protection into the 6-byte header after "TPV1". The installer
;              refuses unless that header matches the live descriptor at
;              0x7400, checks every byte it will patch, copies the resident to
;              0x6000, sizes the DPB, patches BDOS, the CCP and the BIOS, and
;              warm boots. Afterwards the TPA ends at 0x6000.
; Builds:      TAPEINIT.COM (unbound template, header zero), by
;              tools/UpgradeBiosBuilder tape-guest and
;              src/HostShared/CpmUtilitiesImages.cs; the app fills the header
;              (src/Hc2000.Machine/Tape/TapeGuestInstaller.cs)
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-paged-tape-v2
;              (plain paged RAM, the volume's pages bound to the CP/M window);
;              loads at ORG 0x0100, run from A: or B:
; Interface:   no arguments. Installed: does not return, ends with JP 0 (warm
;              boot). Refused: returns A=1 to the CCP with nothing changed.
;              Reads port 0x7FFD. Once installed the resident owns
;              0x6000-0x733F and its stack below 0x7F00.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/tape.init.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; A/B-loaded COM, explicit opt-in plain-paged tape profile only.
; Header is supplied from the owner-mounted session, never a second image.
INCLUDE "tape.layout.inc"
INCLUDE "../dispatch.sites.inc"
ORG 0x0100
    ; COM header: a JP over the data, the magic "TPV1" at 0x0103 and the
    ; 6-byte binding at 0x0107, which the app fills in.
    JP TapeInstall
    DB "TPV1"
; TapeInstallMetadata: first page (2), size in 4 KiB blocks (2), CP/M drive
; number (1), write-protected (1); the layout of descriptor +2..+7.
TapeInstallMetadata:
    DW 0,0
    DB 0,0
; TapeInstall: entry after the header, on the CCP's stack. Refuses (A=1,
; nothing changed) unless the binding matches the live descriptor, the
; values are in range and every byte to be patched is the supplied original.
TapeInstall:
    ; Compare against the owner binding; the COM never writes this descriptor.
    LD A,(TapeDescriptor)
    CP 1
    LD A,0x01
    JP NZ,TapeInstallRefused
    LD HL,TapeInstallMetadata
    LD DE,TapeDescriptor+2
    LD B,6
TapeCheckBinding:
    LD A,(DE)
    CP (HL)
    LD A,0x02
    JP NZ,TapeInstallRefused
    INC HL
    INC DE
    DJNZ TapeCheckBinding
    ; A zero/unbound header must fail before changing memory or vectors.
    ; First page must be 0x100 or more (lower pages are never given to a
    ; volume).
    LD HL,(TapeInstallMetadata)
    LD A,H
    OR A
    LD A,0x03
    JP Z,TapeInstallRefused
    ; 4 <= blocks <= 2048: a 16 KiB to 8 MiB volume.
    LD HL,(TapeInstallMetadata+2)
    LD DE,4
    OR A
    SBC HL,DE
    LD A,0x04
    JP C,TapeInstallRefused
    LD DE,2045
    OR A
    SBC HL,DE
    LD A,0x05
    JP NC,TapeInstallRefused
    ; Last bank must fit the existing 16-bit latch.
    ; Last page = first page + (blocks-1)/4, without a carry.
    LD HL,(TapeInstallMetadata+2)
    DEC HL
    SRL H
    RR L
    SRL H
    RR L
    LD DE,(TapeInstallMetadata)
    ADD HL,DE
    LD A,0x06
    JP C,TapeInstallRefused
    ; Drive 2..15 (C:..P:) but not 12 (M:, the RAM disk); write-protect flag
    ; 0 or 1.
    LD A,(TapeInstallMetadata+4)
    CP 2
    LD A,0x07
    JP C,TapeInstallRefused
    CP 16
    LD A,0x08
    JP NC,TapeInstallRefused
    CP 12
    LD A,0x09
    JP Z,TapeInstallRefused
    LD A,(TapeInstallMetadata+5)
    CP 2
    LD A,0x0A
    JP NC,TapeInstallRefused
    ; Paging must be present (0xFF means no device) and not locked (bit 5).
    LD BC,0x7FFD
    IN A,(C)
    CP 0xFF
    LD A,0x0B
    JP Z,TapeInstallRefused
    AND 0x20
    LD A,0x0C
    JP NZ,TapeInstallRefused
    ; BDOS-area sites: stock only (the M-v2 paged BIOS never patches them).
    LD A,(0x0006)
    CP 0x06
    LD A,0x0D
    JP NZ,TapeInstallRefused
    LD A,(0x0007)
    CP 0xC5
    LD A,0x0E
    JP NZ,TapeInstallRefused
    LD A,(0xC3F5)
    CP 0x00
    LD A,0x0F
    JP NZ,TapeInstallRefused
    LD A,(0xC3F6)
    CP 0xBD
    LD A,0x10
    JP NZ,TapeInstallRefused
    LD A,(0xD467)
    CP 0x00
    LD A,0x11
    JP NZ,TapeInstallRefused
    LD A,(0xD468)
    CP 0xBD
    LD A,0x12
    JP NZ,TapeInstallRefused
    ; M-v2-qualified dispatch sites: accept the stock target or the M-v2
    ; target (dispatch.sites.inc pins both; builder VECTOR records agree).
    LD HL,(0xD304)
    LD DE,StockBiosWarm
    OR A
    SBC HL,DE
    JR Z,TapeSiteA
    LD HL,(0xD304)  ; reload for candidate compare
    LD DE,MWarmEqu
    OR A
    SBC HL,DE
    LD A,0x13
    JP NZ,TapeInstallRefused
TapeSiteA:
    LD HL,(0xD319)
    LD DE,StockBiosHome
    OR A
    SBC HL,DE
    JR Z,TapeSiteB
    LD HL,(0xD319)  ; reload for candidate compare
    LD DE,MHomeEqu
    OR A
    SBC HL,DE
    LD A,0x14
    JP NZ,TapeInstallRefused
TapeSiteB:
    LD HL,(0xD31C)
    LD DE,StockBiosSelect
    OR A
    SBC HL,DE
    JR Z,TapeSiteC
    LD HL,(0xD31C)  ; reload for candidate compare
    LD DE,MSelectEqu
    OR A
    SBC HL,DE
    LD A,0x15
    JP NZ,TapeInstallRefused
TapeSiteC:
    LD HL,(0xD31F)
    LD DE,StockBiosTrack
    OR A
    SBC HL,DE
    JR Z,TapeSiteD
    LD HL,(0xD31F)  ; reload for candidate compare
    LD DE,MTrackEqu
    OR A
    SBC HL,DE
    LD A,0x16
    JP NZ,TapeInstallRefused
TapeSiteD:
    LD HL,(0xD322)
    LD DE,StockBiosSector
    OR A
    SBC HL,DE
    JR Z,TapeSiteE
    LD HL,(0xD322)  ; reload for candidate compare
    LD DE,MSectorEqu
    OR A
    SBC HL,DE
    LD A,0x17
    JP NZ,TapeInstallRefused
TapeSiteE:
    LD HL,(0xD328)
    LD DE,StockBiosRead
    OR A
    SBC HL,DE
    JR Z,TapeSiteF
    LD HL,(0xD328)  ; reload for candidate compare
    LD DE,MReadEqu
    OR A
    SBC HL,DE
    LD A,0x18
    JP NZ,TapeInstallRefused
TapeSiteF:
    LD HL,(0xD32B)
    LD DE,StockBiosWrite
    OR A
    SBC HL,DE
    JR Z,TapeSiteG
    LD HL,(0xD32B)  ; reload for candidate compare
    LD DE,MWriteEqu
    OR A
    SBC HL,DE
    LD A,0x19
    JP NZ,TapeInstallRefused
TapeSiteG:
    LD HL,TapeOpcodeSites
    LD B,8
TapeGuardOpcode:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(DE)
    CP 0xC3
    LD A,0x1A
    JP NZ,TapeInstallRefused
    DJNZ TapeGuardOpcode
    LD A,(0xC3F4)
    CP 0x11
    LD A,0x1B
    JP NZ,TapeInstallRefused
    LD A,(0xD465)
    CP 0xFB
    LD A,0x1C
    JP NZ,TapeInstallRefused
    LD A,(0xD466)
    CP 0xC3
    LD A,0x1D
    JP NZ,TapeInstallRefused
    ; Save IFF2 (P/V) and keep interrupts off while copying and patching.
    LD A,I
    JP PE,TapeInitIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
TapeInitIff:
    PUSH AF
    DI
    ; Combined resident chain: record the previous handler at each dispatch
    ; site before patching (stock on a stock BIOS, the M-v2 hook on the
    ; workstation paged BIOS). The resident hooks chain to these saved words.
    LD A,(0x0006)
    LD (TapePrevBdos),A
    LD A,(0x0007)
    LD (TapePrevBdos+1),A
    LD A,(0xD304)
    LD (TapePrevWarm),A
    LD A,(0xD305)
    LD (TapePrevWarm+1),A
    LD A,(0xD319)
    LD (TapePrevHome),A
    LD A,(0xD31A)
    LD (TapePrevHome+1),A
    LD A,(0xD31C)
    LD (TapePrevSelect),A
    LD A,(0xD31D)
    LD (TapePrevSelect+1),A
    LD A,(0xD31F)
    LD (TapePrevTrack),A
    LD A,(0xD320)
    LD (TapePrevTrack+1),A
    LD A,(0xD322)
    LD (TapePrevSector),A
    LD A,(0xD323)
    LD (TapePrevSector+1),A
    LD A,(0xD328)
    LD (TapePrevRead),A
    LD A,(0xD329)
    LD (TapePrevRead+1),A
    LD A,(0xD32B)
    LD (TapePrevWrite),A
    LD A,(0xD32C)
    LD (TapePrevWrite+1),A
    LD HL,TapePayload
    LD DE,0x6000
    LD BC,TapePayloadEnd-TapePayload
    LDIR
    ; Size the resident's DPB from the descriptor: DSM = blocks - 1; EXM = 3
    ; while DSM < 256 (8-bit block numbers), else 1 (4 KiB blocks).
    LD HL,(TapeBlocks)
    DEC HL
    LD (TapeDpb+5),HL
    LD A,H
    OR A
    LD A,1
    JR NZ,TapeLargeDpb
    LD A,3
TapeLargeDpb:
    LD (TapeDpb+4),A
    ; Write the resident targets into every patched word.
    LD HL,TapePatchTable
TapePatchNext:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    JR Z,TapeInstalled
    INC HL
    INC HL
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    LD A,(HL)
    LD (DE),A
    INC HL
    JR TapePatchNext
; Restore the caller's IFF, then warm boot.
TapeInstalled:
    POP AF
    JP PO,TapeInstallNoEi
    EI
TapeInstallNoEi:
    ; Bind replaced the CCP's BD00-BFFF mapping. Reload the original CCP
    ; through the retained warmboot instead of returning into the old bank.
    JP 0
; Refused: A=1, nothing changed.
TapeInstallRefused:
    LD A,1
    RET
; Sites that must hold JP (0xC3): the BDOS entry 0x0005 and the BIOS
; jump-table slots WBOOT 0xD303, HOME 0xD318, SELDSK 0xD31B, SETTRK 0xD31E,
; SETSEC 0xD321, READ 0xD327 and WRITE 0xD32A.
TapeOpcodeSites:
    DW 0x0005,0xD303,0xD318,0xD31B,0xD31E,0xD321,0xD327,0xD32A
; TapePatchTable, entries {operand address, original, new}:
;   0x0006  BDOS vector -> 0x6003 (a JP to the original BDOS): programs now
;           see the TPA ending there
;   0xC3F5  CCP .COM load limit 0xBD00 -> 0x6000
;   0xD467  BIOS warm-boot JP 0xBD00 -> 0x6000 (TapeWarmResume)
;   0xD304  WBOOT vector -> TapeWarm
;   0xD319..0xD32B  HOME, SELDSK, SETTRK, SETSEC, READ, WRITE -> tape
;           versions, which pass A: and B: on to the original routines
TapePatchTable:
    DW 0x0006,TapeOriginalBdos,0x6003
    DW 0xC3F5,0xBD00,0x6000
    DW 0xD467,0xBD00,0x6000
    DW 0xD304,0xD3C1,TapeWarm
    DW 0xD319,0xD52D,TapeHome
    DW 0xD31C,0xD492,TapeSelect
    DW 0xD31F,0xD52F,TapeTrack
    DW 0xD322,0xD534,TapeSector
    DW 0xD328,0xD542,TapeRead
    DW 0xD32B,0xD53E,TapeWrite
    DW 0
; The resident: assembled for 0x6000 (PHASE), stored here in the COM and
; copied by TapeInstall. The ASSERT keeps the COM image below 0x6000.
TapePayload:
PHASE 0x6000
INCLUDE "tape.resident.asm"
DEPHASE
TapePayloadEnd:
ASSERT TapePayloadEnd < 0x6000
