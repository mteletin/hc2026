; ===========================================================================
; hdd.layout.inc -- memory map shared by the HDD installer and resident
;
; What it is:  The fixed addresses of the HDD resident's code partitions,
;              CP/M disk tables, sector cache, control variables, open-file
;              census, private stacks and wire blocks, in one place so that
;              HDDINIT and the resident agree on them. All are logical CPU
;              addresses in common RAM between the lowered TPA top (0x9000)
;              and the CCP (0xBD00).
; Builds:      no bytes of its own (EQUs only); included by hdd.init.asm, whose
;              PHASE 0x9000 block also includes hdd.resident.asm
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-hdd-guest-v1
;              (block port with HDD units C:..F: and guest ACK);
;              position-independent include
; Interface:   symbols only. HddOriginalBdos is the supplied BDOS entry.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/hdd.layout.inc by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; hc2000-hdd-guest-ack-v1 ADR2 / ABI3. Logical CPU/common-RAM addresses.
; Code home: lane-conditional (one COM image, assembled at HddCodeBase).
; Standalone hdd machine: HddCodeBase 0x9000 (window half 0x9000-0x9FFF;
; the window is the hdd store there, never CP/M TPA - proven home). Its
; resident map is the ADR section 3 reservation: code 0x9000-0x9FFF,
; C-F ALV/CSV 0xA000-0xA7FF, data 0xA800-0xB4FF (HddDataHome),
; switch 0xB500-0xB7FF (HddSwitch), guard 0xB800-0xBCFF.
; Combined workstation (RC19 ruling v2, doc architecture-rc19-tpa-window-644592):
; the whole map is one contiguous 8-KiB block 0x4000-0x5FFF, below the tape
; resident (0x6000-0x7F00) and outside the transaction-scoped CP/M window
; 0x8000-0xBFFF: ALV/CSV 0x4000-0x47FF (HddAlvBaseM), code 0x4800-0x4FFF
; (HddCodeBaseM), data 0x5000-0x5CFF (HddDataHomeM), switch 0x5D00-0x5FFF
; (HddSwitchM). The advertised TPA top is HddTpaTopM 0x3FFF; the CCP
; load-ceiling word (0xC3F5) is patched to the map BOTTOM (0x4000 =
; HddTpaCeilingM, top+1) by HddPatchTable, so CP/M allocates below the whole
; map. The ADR map's ALV/CSV (guest 0xA000-0xA7FF) sat in the window (M:
; store) on the old workstation layout; it moves to main RAM here, which is
; why the map is 8 KiB and the TPA top 0x3FFF. On the standalone lane the map
; bottom and the code home coincide (0x9000); on the workstation they do not
; (0x4000 vs 0x4800) - the ceiling and the code home relocate with different
; deltas.
; The image is assembled at the standalone home; on the workstation lane the
; installer relocates every self-reference by the layout diff - the new base
; is below 0x9000, so the deltas are subtractions: -0x48 for code-internal
; and switch->body references (0x90-0x97 -> 0x48-0x4F), -0x58 for
; body->data/switch and switch->data references (0xA8-0xB5 -> 0x50-0x5D).
HddCodeBase EQU 0x9000
HddCodeBaseM EQU 0x4800
; TPA ceiling word value (top+1) = map bottom: CCP/BDOS allocate below it.
; Standalone: 0x9000 (= code home = map bottom). Workstation: 0x4000
; (= HddAlvBaseM) - NOT the code home 0x4800, which sits 0x800 above the
; ALV/CSV. HddWarm/HddWarmResume restore the word after a WBOOT; the
; installer patches it at 0xC3F5. HddTpaCeiling labels the assembled value
; so the full-layout diff picks the reference up for the workstation patch.
HddTpaCeiling EQU 0x9000
HddTpaCeilingM EQU 0x4000
HddOriginalBdos EQU 0xC506
HddAlvBase EQU 0xA000
HddAlvBaseM EQU 0x4000
HddDataHome EQU 0xA800
HddDataHomeM EQU 0x5000
; HddSwitch is a label in hdd.resident.asm (the assembled switch start), so it
; is NOT re-declared as an EQU here (an immutable EQU + a position label with
; the same name is a hard conflict in this assembler). The workstation switch
; home is HddSwitchM, a plain EQU used only by the installer's lane branches.
; HddSwitchStart is the ASSEMBLED switch start (0xB500, the standalone home)
; that the resident's DEFS pads up to before the HddSwitch: label. The
; staleness test re-derives the workstation reloc by replacing this EQU with
; 0x5D00 so the switch moves with the code and data in the diff; on the
; production image it stays 0xB500 and the installer relocates it.
HddSwitchStart EQU 0xB500
HddSwitchM EQU 0x5D00
HddTpaTop EQU 0x8FFF
HddTpaTopM EQU 0x3FFF
HddDescriptor EQU HddDataHome+0xD0
HddGenerations EQU HddDataHome+0xE0
HddDriveState EQU HddDataHome+0xF0
HddCache EQU HddDataHome+0x100
HddControl EQU HddDataHome+0x300
HddSelected EQU HddControl
HddTrackValue EQU HddControl+1
HddSectorValue EQU HddControl+3
HddUnsafe EQU HddControl+5
HddDepth EQU HddControl+6
HddCacheValid EQU HddControl+7
HddCacheDirty EQU HddControl+8
HddCacheDrive EQU HddControl+9
HddCacheLba EQU HddControl+10
HddCacheGeneration EQU HddControl+14
HddSavedSP EQU HddControl+18
HddSavedIff EQU HddControl+20
HddFunction EQU HddControl+21
HddFcb EQU HddControl+22
HddFreeRecord EQU HddControl+24
HddMatchRecord EQU HddControl+26
HddCandidate EQU HddControl+48
HddIoOp EQU HddControl+28
HddIoLba EQU HddControl+30
HddLogicalDma EQU HddControl+32
HddSlice EQU HddControl+34
HddReady EQU HddControl+68
HddChallenge EQU HddControl+80
HddSwitchPrimary EQU HddControl+70
HddPriorSelected EQU HddControl+71
HddResetMask EQU HddControl+72
HddSwitchResult EQU HddControl+74
HddTrackedSavedSP EQU HddControl+76
HddEofSavedSP EQU HddControl+78
; Combined resident chain: the handler word each dispatch site pointed to
; before this resident patched it, saved by the installer (dispatch.sites.inc).
; HddControl+164-179 (0xABA4-0xABB3) is free: the Eof scratch ends at +163
; (36 bytes from +128).
HddPrevBdos EQU HddControl+164
HddPrevWarm EQU HddControl+166
HddPrevHome EQU HddControl+168
HddPrevSelect EQU HddControl+170
HddPrevTrack EQU HddControl+172
HddPrevSector EQU HddControl+174
HddPrevRead EQU HddControl+176
HddPrevWrite EQU HddControl+178
HddCensus EQU HddDataHome+0x400
HddStack EQU HddDataHome+0x900
HddEofStackTop EQU HddDataHome+0xA00
HddTrackedStackTop EQU HddDataHome+0xA80
HddStackTop EQU HddDataHome+0xB00
HddQueryBlock EQU HddDataHome+0xB00
HddDirectory EQU HddDataHome+0x50
HddDpb EQU HddDataHome+0x40
HddDph EQU HddDataHome
; Workstation data homes for the installer's lane branches (the resident code
; references the standalone EQUs and is relocated instead).
HddDirectoryM EQU HddDataHomeM+0x50
HddDpbM EQU HddDataHomeM+0x40
HddDphM EQU HddDataHomeM
HddCodeLimit EQU 0xA000
HddSwitchLimit EQU 0xB800
HddSwitchLimitM EQU HddSwitchM+0x300
