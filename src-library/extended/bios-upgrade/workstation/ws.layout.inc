; ===========================================================================
; ws.layout.inc -- the full workstation's paged-drive layout
;
; What it is:  the addresses and page numbers the paged-drive switch
;              (ws.switch.asm) and its boot set-up (ws.init.inc) share
;              (hc2000-full-workstation-default, design-paged-drivers). The
;              drives C:-F:, M: and the tape keep their state in paged RAM;
;              only the switch lives in common memory, in the BIOS extension
;              area 0xDB15-0xDEFF, above every program.
; Builds:      no bytes of its own (EQUs only).
; Runs on:     hc2000-v2-full-workstation-v1 (CP/M 2.2 from C:, workstation
;              paged-RAM policy).
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; The stock BIOS this extends: the routines A: and B: keep, the global DMA,
; the directory buffer every drive shares, the boot entries.
WsBiosConOut    EQU 0xD472
WsBiosHome      EQU 0xD52D
WsBiosSelect    EQU 0xD492
WsBiosTrack     EQU 0xD52F
WsBiosSector    EQU 0xD534
WsBiosWrite     EQU 0xD53E
WsBiosRead      EQU 0xD542
WsBiosDma       EQU 0xD875
WsDirBuffer     EQU 0xD895
; The extended ROM's C: loader (cboot.layout.inc, CbootStubRom): a warm boot enters it from the switch itself.
; The C: boot's own trampoline at 0x3080 is inside the TPA, where a program of 12 KB or more overwrites it.
WsCbootWarm     EQU 0xF800
WsSwitchBase    EQU 0xDB15
WsSwitchLimit   EQU 0xDF00

; The paging hardware (workstation policy): one 16 KiB window at
; 0x8000-0xBFFF in CP/M mode; page number low on 0x7EFD, high on 0x7DFD; the
; gate 0x7CFD reads 0x40 closed and 0x41 open.
WsWindow        EQU 0x8000
WsGateClosed    EQU 0x40
WsGateOpen      EQU 0x41

; Pages of the switch (the paged-store map leaves 875 and up free on this
; identity): its state page and the hard-disk sector cache.
WsStatePage     EQU 880
WsCachePage     EQU 881

; The state page, mapped at 0x8000: one 512-byte home per paged drive, the
; drive's ALV (256), the BDOS's three DPH scratch words (6, at +0x100) and its
; DPB (16, at +0x110); then the set-up record at +0xC00.
WsHomeAlv       EQU 0x000
WsHomeScratch   EQU 0x100
WsHomeDpb       EQU 0x110
WsSetup         EQU WsWindow+0xC00
WsSetupMagic    EQU WsSetup        ; "WSST" and the version

WsSetupFlags    EQU WsSetup+5      ; IDENTIFY flags per hard disk C:-F:
WsSetupLength   EQU 9
WsVersion       EQU 1

; Paged drives and their homes: C:-F: (BIOS drives 2-5) are slots 0-3, M:
; (12) slot 4, the tape volume (its letter, from the descriptor) slot 5.
WsDriveM        EQU 12
WsSlotM         EQU 4
WsSlotTape      EQU 5

; The tape volume's descriptor, which the emulator writes on the state page
; (TapeVolumeSession.WorkstationDescriptorAddress): +0 valid (1), +2 first
; 16 KiB page (2), +4 size in 4 KiB blocks (2), +6 CP/M drive, +7 1 =
; write-protected, +8 mount epoch (8).
WsTapeDesc      EQU WsSetup+0x40

; The hard disks (block port, guest-ACK policy): descriptor ports and the
; geometry, 64 records per track, 4 per 512-byte sector.
WsPortLow       EQU 0x81
WsPortHigh      EQU 0x83
WsPortBell      EQU 0x89
WsHddRead       EQU 1
WsHddWrite      EQU 2
WsHddIdentify   EQU 3

; The switch's common memory, in this order from WsSwitchBase. The shared
; DPH, DPB and ALV serve whichever paged drive is selected (WsOwner); the
; boot set-up (ws.init.inc) writes WsFlags at every boot.
WsDph           EQU WsSwitchBase      ; 16: XLT, 3 BDOS scratch words, dirbuf, DPB, CSV, ALV
WsDpb           EQU WsDph+16          ; 16
WsAlv           EQU WsDpb+16          ; 256
WsBounce        EQU WsAlv+256         ; 128: every record passes here

WsFlags         EQU WsBounce+128      ; 4: IDENTIFY flags of C:-F: (bit 0 present)
WsSelected      EQU WsFlags+4         ; the BIOS drive SELDSK chose
WsOwner         EQU WsSelected+1      ; the drive the shared tables hold, 0xFF none
WsNew           EQU WsOwner+1
WsTrack         EQU WsNew+1           ; 2
WsSector        EQU WsTrack+2         ; 2
WsDma           EQU WsSector+2        ; 2
WsOp            EQU WsDma+2           ; 0 read, 1 write
WsIff           EQU WsOp+1
WsSp            EQU WsIff+1           ; 2
WsBank          EQU WsSp+2            ; 2: the caller's 0x7EFD and 0x7DFD
WsStatus        EQU WsBank+2
WsRoutine       EQU WsStatus+1        ; 2
WsWindowAt      EQU WsRoutine+2       ; 2
WsLba           EQU WsWindowAt+2      ; 2
WsCacheUnit     EQU WsLba+2           ; the cached sector's drive, 0xFF none
WsCacheLba      EQU WsCacheUnit+1     ; 2
WsTapeDrive     EQU WsCacheLba+2      ; the tape's drive this boot, 0xFF none
WsTapeFirst     EQU WsTapeDrive+1     ; 2: its first page
WsTapeBlocks    EQU WsTapeFirst+2     ; 2: its size in 4 KiB blocks
WsTapeRo        EQU WsTapeBlocks+2    ; 1 = write-protected
WsTapeEpoch     EQU WsTapeRo+1        ; 4: the low half of the mount epoch
WsCode          EQU WsTapeEpoch+4     ; the switch's code starts here
; Where the switch's CONOUT is (ws.switch.asm asserts it): CP/M 2.9's boot step
; points the BIOS's CONOUT at the stub's hook and the hook on to here.
WsConOutAt      EQU 0xDED3

; Common entries at the top of the area, for the boot set-up and the paged
; code: run a routine in the paging section, map a page, a drive's home slot,
; move a record between the window and the bounce buffer.
WsCallRun       EQU 0xDEF4            ; HL = routine; A = its WsStatus
WsCallMap       EQU 0xDEF7            ; HL = page; carry when refused
WsCallSlot      EQU 0xDEFA            ; A = drive -> slot; carry when not paged
WsCallMove      EQU 0xDEFD            ; by WsOp, WsWindowAt <-> WsBounce

; The paged code: what does not fit above lives in the pages it works on and
; runs while they are mapped (ws.paged.inc); the boot set-up copies it there.
; The state page's code at +0xE00 swaps the shared tables; the cache page's
; at +0x200 runs the hard disks (after the 512-byte sector at +0).
WsStateCode     EQU WsWindow+0xE00    ; JP WsSwapPaged
WsCacheCode     EQU WsWindow+0x200    ; WsHddPaged
WsCacheDoor     EQU WsCacheCode+3     ; WsDoorPaged
; On the cache page too, used only by its code: the block-port descriptor
; (16) and the media generation of C:-F: (4 bytes each, from IDENTIFY at
; power-on; paged RAM keeps them across warm boots).
WsCacheDesc     EQU WsWindow+0x3000
WsCacheGens     EQU WsWindow+0x3010
WsStateTape     EQU WsStateCode+3     ; WsTapePaged

; The workstation's boot payload in region R1, below the hook: the set-up
; and the paged code's images.
WsBootPayload   EQU 0x0100

; The boot screen (hc2000-boot-screen): on a cold boot the hook loads
; BOOTSCR.SYS from C:/sbin here, above the payload, the hook and the folder
; stashes (FolderStash, 2FFCh-2FFFh) and below the paged drives' window, and
; calls it (ws.screen.inc).
WsScreenAt      EQU 0x3000
WsScreenLimit   EQU WsWindow
WsScreenUser    EQU 5                 ; C:/sbin in the default folder map
