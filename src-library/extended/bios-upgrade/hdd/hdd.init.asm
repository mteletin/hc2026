; ===========================================================================
; hdd.init.asm -- HDDINIT.COM, installs the HDD resident under CP/M 2.2
;
; What it is:  The installer for hard-disk drives C:..F:. It checks every
;              byte it will patch (and the opcodes around them) against the
;              supplied CPM22-HC system, copies the resident to 0x9000, sets up
;              its data area, DPHs and DPB, asks the device to confirm the
;              opt-in guest-ACK profile, and only then points BDOS, two CCP
;              operands, the BIOS warm-boot exit and seven BIOS vectors at the
;              resident. Afterwards the TPA ends at 0x9000.
; Builds:      HDDINIT.COM, by tools/UpgradeBiosBuilder hdd-guest (the app's
;              HDD floppy carries the same program as HDINST.COM)
; Runs on:     extended HC2000 on CP/M 2.2 (supplied BIOS at 0xD300, BDOS entry
;              0xC506, CCP at 0xBD00), profile hc2000-v2-hdd-guest-v1; loads at
;              ORG 0x0100; the resident runs at 0x9000 (PHASE)
; Interface:   no arguments. Returns to the CCP with A=0, HL=0 when installed,
;              or A=1, HL=0xFFFF when refused (no vector or CCP/BIOS byte
;              changed). Talks to the block port (0x81/0x83/0x89) only through
;              HddFinalize. Owns 0x9000-0xBCFF once installed.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/hdd.init.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Normal A/B-loaded COM installer; never patches media or ROM.
; WIP source artifact: HDD operations remain fail-closed until the resident
; census/deblock/switch implementation is qualified with the native receiver.
INCLUDE "hdd.layout.inc"
INCLUDE "../dispatch.sites.inc"
INCLUDE "../tape/tape.layout.inc"   ; TapePrevSelect: the tape's saved previous select word
ORG 0x0100
; HddInstall: entry at 0x0100, on the CCP's stack. Precondition: CP/M 2.2 at
; its supplied addresses and no resident yet ((0x0006) still 0xC506; after a
; successful install it is 0x9006, so a second run refuses). Interrupts are
; disabled only while copying and patching; the caller's IFF is restored on
; every exit that disabled them.
HddInstall:
    ; Guard every word/opcode before copying/zeroing or exposing any hook.
    ; BDOS entry: the stock target, or the tape resident stub when TAPEINIT
    ; ran first (tape-guest before hdd-guest is the combined order).
    LD HL,(0x0006)
    LD DE,HddOriginalBdos
    OR A
    SBC HL,DE
    JR Z,HddBdosOk
    LD HL,(0x0006)  ; reload for candidate compare
    LD DE,TapeBdosStub
    OR A
    SBC HL,DE
    LD A,0x01
    JP NZ,HddInstallRefused
HddBdosOk:
    ; BDOS-area sites: stock only (the M-v2 paged BIOS never patches them),
    ; except 0xC3F5/0xD467, which TAPEINIT re-points to the tape resident
    ; warmresume stub (0x6000) when it ran first - the combined order.
    LD A,(0xC407)
    CP 0x66
    LD A,0x02
    JP NZ,HddInstallRefused
    LD A,(0xC408)
    CP 0xC1
    LD A,0x03
    JP NZ,HddInstallRefused
    LD HL,(0xC3F5)
    LD DE,0xBD00
    OR A
    SBC HL,DE
    JR Z,HddC3F5Ok
    LD HL,(0xC3F5)  ; reload for candidate compare
    LD DE,0x6000
    OR A
    SBC HL,DE
    LD A,0x04
    JP NZ,HddInstallRefused
HddC3F5Ok:
    LD HL,(0xD467)
    LD DE,0xBD00
    OR A
    SBC HL,DE
    JR Z,HddD467Ok
    LD HL,(0xD467)  ; reload for candidate compare
    LD DE,0x6000
    OR A
    SBC HL,DE
    LD A,0x05
    JP NZ,HddInstallRefused
HddD467Ok:
    ; M-v2-qualified dispatch sites: accept the stock target, the M-v2
    ; target, or the tape resident target (dispatch.sites.inc pins all
    ; three; the builder VECTOR records agree). Fail closed on anything else.
    LD HL,(0xD304)
    LD DE,StockBiosWarm
    OR A
    SBC HL,DE
    JR Z,HddSiteA
    LD HL,(0xD304)  ; reload for candidate compare
    LD DE,MWarmEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteA
    LD HL,(0xD304)  ; reload for candidate compare
    LD DE,TapeWarmEqu
    OR A
    SBC HL,DE
    LD A,0x06
    JP NZ,HddInstallRefused
HddSiteA:
    LD HL,(0xD319)
    LD DE,StockBiosHome
    OR A
    SBC HL,DE
    JR Z,HddSiteB
    LD HL,(0xD319)  ; reload for candidate compare
    LD DE,MHomeEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteB
    LD HL,(0xD319)  ; reload for candidate compare
    LD DE,TapeHomeEqu
    OR A
    SBC HL,DE
    LD A,0x07
    JP NZ,HddInstallRefused
HddSiteB:
    LD HL,(0xD31C)
    LD DE,StockBiosSelect
    OR A
    SBC HL,DE
    JR Z,HddSiteC
    LD HL,(0xD31C)  ; reload for candidate compare
    LD DE,MSelectEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteC
    LD HL,(0xD31C)  ; reload for candidate compare
    LD DE,TapeSelectEqu
    OR A
    SBC HL,DE
    LD A,0x08
    JP NZ,HddInstallRefused
HddSiteC:
    LD HL,(0xD31F)
    LD DE,StockBiosTrack
    OR A
    SBC HL,DE
    JR Z,HddSiteD
    LD HL,(0xD31F)  ; reload for candidate compare
    LD DE,MTrackEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteD
    LD HL,(0xD31F)  ; reload for candidate compare
    LD DE,TapeTrackEqu
    OR A
    SBC HL,DE
    LD A,0x09
    JP NZ,HddInstallRefused
HddSiteD:
    LD HL,(0xD322)
    LD DE,StockBiosSector
    OR A
    SBC HL,DE
    JR Z,HddSiteE
    LD HL,(0xD322)  ; reload for candidate compare
    LD DE,MSectorEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteE
    LD HL,(0xD322)  ; reload for candidate compare
    LD DE,TapeSectorEqu
    OR A
    SBC HL,DE
    LD A,0x0A
    JP NZ,HddInstallRefused
HddSiteE:
    LD HL,(0xD328)
    LD DE,StockBiosRead
    OR A
    SBC HL,DE
    JR Z,HddSiteF
    LD HL,(0xD328)  ; reload for candidate compare
    LD DE,MReadEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteF
    LD HL,(0xD328)  ; reload for candidate compare
    LD DE,TapeReadEqu
    OR A
    SBC HL,DE
    LD A,0x0B
    JP NZ,HddInstallRefused
HddSiteF:
    LD HL,(0xD32B)
    LD DE,StockBiosWrite
    OR A
    SBC HL,DE
    JR Z,HddSiteG
    LD HL,(0xD32B)  ; reload for candidate compare
    LD DE,MWriteEqu
    OR A
    SBC HL,DE
    JR Z,HddSiteG
    LD HL,(0xD32B)  ; reload for candidate compare
    LD DE,TapeWriteEqu
    OR A
    SBC HL,DE
    LD A,0x0C
    JP NZ,HddInstallRefused
HddSiteG:
    LD A,(0x0005)
    CP 0xC3
    LD A,0x0D
    JP NZ,HddInstallRefused
    LD A,(0xC3F4)
    CP 0x11
    LD A,0x0E
    JP NZ,HddInstallRefused
    LD A,(0xC406)
    CP 0xCD
    LD A,0x0F
    JP NZ,HddInstallRefused
    LD A,(0xD466)
    CP 0xC3
    LD A,0x10
    JP NZ,HddInstallRefused
    LD A,(0xD465)
    CP 0xFB
    LD A,0x11
    JP NZ,HddInstallRefused
    ; The eight BIOS jump-table slots listed in HddOpcodeSites must be JPs.
    LD HL,HddOpcodeSites
    LD B,8
HddOpcodeGuard:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,(DE)
    CP 0xC3
    LD A,0x12
    JP NZ,HddInstallRefused
    DJNZ HddOpcodeGuard
    ; TAPEINIT publishes its BDOS stub at 0006. The standalone TPA may contain
    ; arbitrary bytes at 6000, including the tape entry's JP opcodes. If the
    ; vector names the tape stub, reject a damaged entry before any writes.
    LD HL,(0x0006)
    LD DE,TapeBdosStub
    OR A
    SBC HL,DE
    JR NZ,HddLaneStandalone
    LD A,(0x6000)
    CP 0xC3
    JP NZ,HddInstallRefused
    LD A,(0x6003)
    CP 0xC3
    JP NZ,HddInstallRefused
    LD HL,(0x6004)
    LD DE,TapeOriginalBdos
    OR A
    SBC HL,DE
    JP NZ,HddInstallRefused
HddLaneCombined:
    LD A,1
    LD (0x5009),A  ; lane flag: 1 = combined home 0x4800
    LD (0x742A),A  ; stable lane save (outside both zero ranges; the copy phase
                   ; restores 0x5009 from here after the data-home zeroing)
    JR HddLaneDone
HddLaneStandalone:
    XOR A
    LD (0x5009),A
    LD (0x742A),A  ; stable lane save
HddLaneDone:
    ; RC18's M: DPB AL0 reservation is gone (RC19 ruling v2): the resident
    ; home no longer sits in the paged store, so nothing is reserved in the
    ; store and the pinned M: v2 DPB (AL0 0x80, OFF 0) is kept as-is.
    LD A,I
    JP PE,HddInitIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
HddInitIff:
    PUSH AF
    DI
    ; Zero only assigned data; code partitions never overlap these ranges.
    ; The zeroing runs before the code copy. Standalone: ALV/CSV and data at
    ; the window-adjacent home (0xA000-0xB4FF). Workstation (RC19 ruling v2):
    ; ALV/CSV and data at 0x4000-0x5CFF - guest 0xA000-0xA7FF is the CP/M
    ; system area on that lane, never the resident's scratch.
    LD A,(0x5009)
    OR A
    JR Z,HddZeroRangeS
    LD HL,0x4000
    LD DE,0x4001
    LD BC,0x1CFF
    JR HddZeroFill
HddZeroRangeS:
    LD HL,0xA000
    LD DE,0xA001
    LD BC,0x14FF
HddZeroFill:
    LD (HL),0
    LDIR
    ; The zero range is the lane's data home, which includes the lane flag 0x5009:
    ; restore it from the stable save (0x742A, outside both zero ranges) so the
    ; code/switch/reloc copies below read the lane the preflight actually chose.
    LD A,(0x742A)
    LD (0x5009),A
    LD A,(0x5009)
    OR A
    JR Z,HddStackMarkS
    LD HL,HddDataHomeM+0x900  ; HddStack at the workstation home
    JR HddStackMarkSet
HddStackMarkS:
    LD HL,HddStack
HddStackMarkSet:
    LD A,0xA5
    LD (HL),A
    ; Nonzero stack/slack guards make accidental writes observable
    ; (standalone only: 0xB800-0xBFFF is the map tail there; on the
    ; workstation lane 0x6000 is the tape resident and below is TPA).
    LD A,(0x5009)
    OR A
    JR NZ,HddGuardDone
    LD HL,0xB800
    LD DE,0xB801
    LD BC,0x04FF
    LD (HL),0xA5
    LDIR
HddGuardDone:
    LD A,(0x5009)
    OR A
    JR Z,HddDphCopyS
    LD HL,HddDphBytesM
    LD DE,HddDphM
    JR HddDphCopySet
HddDphCopyS:
    LD HL,HddDphBytes
    LD DE,HddDph
HddDphCopySet:
    LD BC,0x50
    LDIR
    ; Split copy: the code page lands at the lane home (HddCodeBase, or
    ; HddCodeBaseM on the combined workstation), the switch code in its window
    ; home (store reserved region, same on both lanes). The zero gap between
    ; them is never copied: on the combined workstation window 0x8000-0x9FFF
    ; is the M:v2 directory and must not be touched by the installer.
    LD HL,HddPayload
    LD A,(0x5009)
    OR A
    JR Z,HddCodeHomeS
    LD DE,HddCodeBaseM
    JR HddCodeHomeSet
HddCodeHomeS:
    LD DE,HddCodeBase
HddCodeHomeSet:
    LD BC,HddCodeEnd-HddCodeBase
    LDIR
    LD HL,HddSwitch-HddCodeBase+HddPayload
    LD A,(0x5009)
    OR A
    JR Z,HddSwitchHomeS
    LD DE,HddSwitchM
    JR HddSwitchHomeSet
HddSwitchHomeS:
    LD DE,HddSwitch
HddSwitchHomeSet:
    LD BC,HddSwitchEnd-HddSwitch
    LDIR
    ; Combined relocation (RC19 rebase): the resident is assembled at the
    ; standalone home (0x9000) and lands at HddCodeBaseM (0x4800) on the
    ; workstation. Every self-reference high byte is relocated by its OWN delta
    ; (code-internal -0x48; body->data/switch -0x58) from the embedded
    ; (offset, oldHigh, newHigh) triples, verifying the expected old high byte
    ; at the destination before writing (fail-closed, refusal 0x1C). The patch
    ; table's resident targets are correct in the lane table (HddPatchTableM);
    ; no per-row bump is needed. HddGuestBiosTests.ResidentRelocationListsAreCurrent
    ; re-derives the triples the same way (resident at 0x9000 vs 0x4800).
    LD A,(0x5009)
    OR A
    JR Z,HddRelocDone
    LD HL,HddRelocTriples
HddRelocBody:
    LD DE,HddRelocTriplesEnd
    LD A,L
    CP E
    JR NZ,HddRelocBodyStep
    LD A,H
    CP D
    JR Z,HddRelocSwitchInit
HddRelocBodyStep:
    LD E,(HL)            ; offset low
    INC HL
    LD D,(HL)            ; offset high
    INC HL
    LD C,(HL)            ; oldHigh
    INC HL
    LD B,(HL)            ; newHigh
    INC HL
    LD A,E
    ADD A,LOW(HddCodeBaseM)
    LD E,A
    LD A,D
    ADC A,HIGH(HddCodeBaseM)
    LD D,A               ; DE = HddCodeBaseM + offset
    LD A,(DE)
    CP C                 ; verify the expected old high byte
    JR NZ,HddRelocRefuseStub
    LD A,B
    LD (DE),A
    JR HddRelocBody
HddRelocSwitchInit:
    LD HL,HddSwitchRelocTriples
HddRelocSwitch:
    LD DE,HddSwitchRelocTriplesEnd
    LD A,L
    CP E
    JR NZ,HddRelocSwitchStep
    LD A,H
    CP D
    JR Z,HddRelocDone
HddRelocSwitchStep:
    LD E,(HL)            ; offset low
    INC HL
    LD D,(HL)            ; offset high
    INC HL
    LD C,(HL)            ; oldHigh
    INC HL
    LD B,(HL)            ; newHigh
    INC HL
    LD A,E
    ADD A,LOW(HddSwitchM)
    LD E,A
    LD A,D
    ADC A,HIGH(HddSwitchM)
    LD D,A               ; DE = HddSwitchM + offset
    LD A,(DE)
    CP C                 ; verify the expected old high byte
    JR NZ,HddRelocRefuseStub
    LD A,B
    LD (DE),A
    JR HddRelocSwitch
HddRelocRefuseStub:
    JP HddRelocRefused  ; long jump (the refusal area is out of JR range)
HddRelocDone:
    ; Combined resident chain: record the previous handler at each dispatch
    ; site before patching (stock, M-v2, or tape resident, as preflight
    ; admitted). The resident hooks chain to these saved words. After the
    ; data zeroing above, which also clears the HddPrev block.
    ; The block sits at HddDataHome+0x3A4: the lane's data home, NOT always
    ; the standalone window home (RC19: the workstation home is 0x5000; a
    ; save to 0xABA6 would land in the M: window and leave the resident's
    ; relocated HddPrev words zeroed - the warm chain then spins on JP 0).
    LD A,(0x5009)
    OR A
    JR Z,HddPrevBaseS
    LD HL,HddDataHomeM+(HddPrevBdos-HddDataHome)
    JR HddPrevSave
HddPrevBaseS:
    LD HL,HddPrevBdos
HddPrevSave:
    LD A,(0x0006)
    LD (HL),A
    INC HL
    LD A,(0x0007)
    LD (HL),A
    INC HL
    LD A,(0xD304)
    LD (HL),A
    INC HL
    LD A,(0xD305)
    LD (HL),A
    INC HL
    LD A,(0xD319)
    LD (HL),A
    INC HL
    LD A,(0xD31A)
    LD (HL),A
    INC HL
    LD A,(0xD31C)
    LD (HL),A
    INC HL
    LD A,(0xD31D)
    LD (HL),A
    INC HL
    LD A,(0xD31F)
    LD (HL),A
    INC HL
    LD A,(0xD320)
    LD (HL),A
    INC HL
    LD A,(0xD322)
    LD (HL),A
    INC HL
    LD A,(0xD323)
    LD (HL),A
    INC HL
    LD A,(0xD328)
    LD (HL),A
    INC HL
    LD A,(0xD329)
    LD (HL),A
    INC HL
    LD A,(0xD32B)
    LD (HL),A
    INC HL
    LD A,(0xD32C)
    LD (HL),A
    ; DMA bound (workstation): the resident's upper DMA bound is 0x8F80 (the
    ; 128-byte FDC buffer then ends below the standalone home 0x9000). On the
    ; workstation the home is at the map bottom 0x4000, so the bound is 0x3F80
    ; (the buffer ends below the home). The high byte is a constant (not a
    ; self-ref), so the reloc walk leaves it 0x8F; verify and rewrite it to 0x3F
    ; here (fail-closed, refusal 0x1E). The standalone lane keeps 0x8F80.
    LD A,(0x5009)
    OR A
    JR Z,HddDmaBoundOk
    LD HL,HddCodeBaseM+(HddDmaBound-HddCodeBase)+2
    LD A,(HL)
    CP 0x8F
    JR NZ,HddDmaBoundRefuse
    LD A,0x3F
    LD (HL),A
HddDmaBoundOk:
    ; An ordinary 36-byte FCB must end below the lane's resident map. This
    ; literal is a boundary, not a self-reference, and needs its own checked
    ; patch: standalone 8FDC, workstation 3FDC (last byte 3FFF).
    LD A,(0x5009)
    OR A
    JR Z,HddFcbBoundOk
    LD HL,HddCodeBaseM+(HddFcbBound-HddCodeBase)
    LD A,(HL)
    CP 0x21
    JP NZ,HddFcbBoundRefuse
    INC HL
    LD A,(HL)
    CP 0xDC
    JP NZ,HddFcbBoundRefuse
    INC HL
    LD A,(HL)
    CP 0x8F
    JP NZ,HddFcbBoundRefuse
    LD A,0x3F
    LD (HL),A
HddFcbBoundOk:
    ; Slice staging base (workstation): the resident stages each logical sector through
    ; its own cache area, and the slice address is built from an 8-BIT immediate
    ; (ADD A,0xA9 = HddCache>>8 on the standalone home 0xA800, so the slices are
    ; 0xA900/0xAA00). The reloc walk only rewrites 16-bit operand high bytes, so this
    ; immediate is left at 0xA9: on the workstation the slice lands in the paging
    ; window 0xA900, which the M: v2 store claims, so the host preflight refuses the
    ; transfer (or stages it into the wrong store) and every C-F read returns blanks -
    ; that is the empty "DIR C:" listing. Verify the assembled immediate and rewrite
    ; it to HddCacheM>>8 = 0x51 (slices 0x5100/0x5200, inside the map). Fail-closed,
    ; refusal 0x1F. The standalone lane keeps 0xA9.
    LD A,(0x5009)
    OR A
    JR Z,HddSliceBaseOk
    LD HL,HddCodeBaseM+(HddSliceBase-HddCodeBase)+1
    LD A,(HL)
    CP 0xA9
    JR NZ,HddSliceBaseRefuse
    LD A,HIGH(HddDataHomeM+0x100)
    LD (HL),A
HddSliceBaseOk:
    ; The combined resident home is HddCodeBaseM: the CALL operand is an absolute
    ; 0x9040 as assembled, so on that lane it lands in the paging window (store) and
    ; executes cold volume bytes. The offset (0x40) is preserved; only the high byte
    ; moves, 0x90 -> 0x48 (HddCodeBaseM). Verify the assembled high byte before
    ; writing (fail-closed, refusal 0x1D); the standalone lane keeps 0x9040.
    LD A,(0x5009)
    OR A
    JR Z,HddFinCall
    LD HL,HddFinCall+2
    LD A,(HL)
    CP HIGH(HddFinalize)
    JR NZ,HddFinCallRefused
    LD A,HIGH(HddCodeBaseM)
    LD (HL),A
HddFinCall:
    CALL HddFinalize
    OR A
    JR NZ,HddInstallCopiedRefused
    ; Pass 2: write the resident targets into every patched word.
    CALL HddApplyPatches
    POP AF
    JP PO,HddInstallNoEi
    EI
; Installed: A=0, HL=0.
HddInstallNoEi:
    XOR A
    LD HL,0
    RET
HddRelocRefused:
    LD A,0x1C  ; refusal code: reloc self-reference high byte != embedded oldHigh
    JR HddInstallCopiedRefused
HddFinCallRefused:
    LD A,0x1D  ; refusal code: CALL HddFinalize operand high byte != 0x90
    JR HddInstallCopiedRefused
HddDmaBoundRefuse:
    LD A,0x1E  ; refusal code: DMA bound high byte != 0x8F (resident changed?)
    JR HddInstallCopiedRefused
HddSliceBaseRefuse:
    LD A,0x1F  ; refusal code: slice staging immediate != 0xA9 (resident changed?)
    JR HddInstallCopiedRefused
HddFcbBoundRefuse:
    LD A,0x20  ; refusal code: FCB bound instruction/operand differs
HddInstallCopiedRefused:
    ; Every failure above occurs after LD A,I / PUSH AF / DI. Restore the
    ; saved interrupt state and stack before returning the original refusal.
    LD B,A
    POP AF
    JP PO,HddCopiedRefusedNoEi
    EI
HddCopiedRefusedNoEi:
    LD A,B
    JP HddInstallRefused
HddInstallRefused:
    LD A,1
    LD HL,0xFFFF
    RET
; HddApplyPatches: store each table entry's new word at its operand address.
; In: nothing. Out: nothing. Clobbers A, DE, HL. Called with interrupts off.
HddApplyPatches:
    ; The lane table's resident targets are correct as assembled: HddPatchTable
    ; (standalone, hooks at 0x90xx) or HddPatchTableM (workstation, hooks at
    ; HddCodeBaseM+ and the TPA ceiling at the map bottom HddTpaCeilingM).
    LD A,(0x5009)
    OR A
    JR Z,HddPatchTableSel
    LD HL,HddPatchTableM
    JR HddPatchTableWalk
HddPatchTableSel:
    LD HL,HddPatchTable
HddPatchTableWalk:
HddPatchNext:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    RET Z
    INC HL
    INC HL
    LD A,(HL)
    LD (DE),A
    INC DE
    INC HL
    LD A,(HL)
    LD (DE),A
    INC HL
    JR HddPatchNext
; BIOS jump-table JP opcodes checked by HddOpcodeGuard: WBOOT 0xD303, HOME
; 0xD318, SELDSK 0xD31B, SETTRK 0xD31E, SETSEC 0xD321, READ 0xD327, WRITE
; 0xD32A and BOOT 0xD300.
HddOpcodeSites:
    DW 0xD303,0xD318,0xD31B,0xD31E,0xD321,0xD327,0xD32A,0xD300
HddRelocTriples:
    ; Body-relative (offset, oldHigh, newHigh) triples: the resident is
    ; assembled at the standalone home and lands at HddCodeBaseM on the
    ; workstation, so every self-reference high byte is relocated by its
    ; own delta (code-internal -0x48; body->data/switch -0x58). Each row
    ; is DW offset, DW (newHigh<<8 | oldHigh). Derived by diffing the
    ; resident at 0x9000 vs 0x4800; HddGuestBiosTests.
    ; ResidentRelocationListsAreCurrent re-derives this list and fails if
    ; the resident changed without regenerating it.
    DW 0x0002, 0x4D95
    DW 0x0005, 0x4890
    DW 0x0008, 0x4890
    DW 0x000B, 0x5DB5
    DW 0x000E, 0x4D95
    DW 0x0042, 0x4D95
    DW 0x0047, 0x50A8
    DW 0x004C, 0x50A8
    DW 0x004F, 0x5BB3
    DW 0x0052, 0x50A8
    DW 0x0055, 0x4D95
    DW 0x005A, 0x5BB3
    DW 0x005F, 0x4D95
    DW 0x0062, 0x5BB3
    DW 0x006A, 0x4D95
    DW 0x0075, 0x53AB
    DW 0x0078, 0x4890
    DW 0x007D, 0x53AB
    DW 0x0081, 0x53AB
    DW 0x0089, 0x53AB
    DW 0x008C, 0x53AB
    DW 0x0091, 0x53AB
    DW 0x0096, 0x4D95
    DW 0x009C, 0x53AB
    DW 0x009F, 0x4D95
    DW 0x00A4, 0x50A8
    DW 0x00A7, 0x53AB
    DW 0x00AA, 0x50A8
    DW 0x00AD, 0x4D95
    DW 0x00B2, 0x4D95
    DW 0x00B6, 0x51A9
    DW 0x00BE, 0x53AB
    DW 0x00C8, 0x50A8
    DW 0x00CC, 0x51A9
    DW 0x00D2, 0x53AB
    DW 0x00D6, 0x4A92
    DW 0x0105, 0x53AB
    DW 0x010A, 0x53AB
    DW 0x010D, 0x5AB2
    DW 0x011A, 0x53AB
    DW 0x011E, 0x53AB
    DW 0x0122, 0x53AB
    DW 0x0133, 0x4991
    DW 0x013C, 0x4A92
    DW 0x0147, 0x4A92
    DW 0x0157, 0x4A92
    DW 0x015C, 0x4A92
    DW 0x015F, 0x53AB
    DW 0x0162, 0x53AB
    DW 0x0166, 0x4A92
    DW 0x0169, 0x53AB
    DW 0x016D, 0x4A92
    DW 0x0177, 0x53AB
    DW 0x017C, 0x53AB
    DW 0x0180, 0x53AB
    DW 0x0183, 0x53AB
    DW 0x0186, 0x53AB
    DW 0x0189, 0x53AB
    DW 0x018C, 0x53AB
    DW 0x018F, 0x53AB
    DW 0x0193, 0x53AB
    DW 0x01A0, 0x53AB
    DW 0x01C4, 0x54AC
    DW 0x01CE, 0x53AB
    DW 0x01D1, 0x53AB
    DW 0x01DC, 0x53AB
    DW 0x01E4, 0x53AB
    DW 0x01E9, 0x53AB
    DW 0x01FC, 0x53AB
    DW 0x0203, 0x4A92
    DW 0x020C, 0x53AB
    DW 0x0212, 0x4A92
    DW 0x0215, 0x53AB
    DW 0x0225, 0x53AB
    DW 0x0233, 0x4A92
    DW 0x023E, 0x53AB
    DW 0x0249, 0x53AB
    DW 0x024E, 0x4A92
    DW 0x0253, 0x53AB
    DW 0x0258, 0x4A92
    DW 0x025B, 0x53AB
    DW 0x0260, 0x4A92
    DW 0x027A, 0x53AB
    DW 0x0289, 0x53AB
    DW 0x028D, 0x53AB
    DW 0x0297, 0x53AB
    DW 0x029D, 0x53AB
    DW 0x02A9, 0x53AB
    DW 0x02BA, 0x53AB
    DW 0x02BF, 0x53AB
    DW 0x02C3, 0x4A92
    DW 0x02C7, 0x53AB
    DW 0x02D3, 0x53AB
    DW 0x02DD, 0x53AB
    DW 0x02E0, 0x5AB2
    DW 0x0303, 0x53AB
    DW 0x0310, 0x4890
    DW 0x0314, 0x53AB
    DW 0x032D, 0x53AB
    DW 0x033C, 0x53AB
    DW 0x0344, 0x53AB
    DW 0x0350, 0x4D95
    DW 0x0358, 0x53AB
    DW 0x035C, 0x53AB
    DW 0x0361, 0x53AB
    DW 0x0364, 0x53AB
    DW 0x0371, 0x53AB
    DW 0x0376, 0x53AB
    DW 0x0379, 0x53AB
    DW 0x0386, 0x53AB
    DW 0x038F, 0x53AB
    DW 0x0392, 0x53AB
    DW 0x039A, 0x53AB
    DW 0x03A1, 0x53AB
    DW 0x03AB, 0x50A8
    DW 0x03BD, 0x50A8
    DW 0x03C7, 0x53AB
    DW 0x03CA, 0x53AB
    DW 0x03CE, 0x53AB
    DW 0x03DE, 0x53AB
    DW 0x03E2, 0x53AB
    DW 0x03F2, 0x53AB
    DW 0x03F6, 0x53AB
    DW 0x0402, 0x4C94
    DW 0x0409, 0x4C94
    DW 0x040C, 0x53AB
    DW 0x0410, 0x4C94
    DW 0x041B, 0x53AB
    DW 0x041F, 0x53AB
    DW 0x0423, 0x4D95
    DW 0x0429, 0x53AB
    DW 0x042C, 0x50A8
    DW 0x0434, 0x53AB
    DW 0x043D, 0x4D95
    DW 0x0444, 0x53AB
    DW 0x044A, 0x4D95
    DW 0x044D, 0x53AB
    DW 0x0453, 0x4D95
    DW 0x045B, 0x53AB
    DW 0x0460, 0x4D95
    DW 0x0466, 0x4D95
    DW 0x046E, 0x53AB
    DW 0x0471, 0x53AB
    DW 0x0481, 0x53AB
    DW 0x0484, 0x53AB
    DW 0x048A, 0x53AB
    DW 0x048D, 0x53AB
    DW 0x0493, 0x53AB
    DW 0x0497, 0x53AB
    DW 0x049F, 0x4D95
    DW 0x04A2, 0x53AB
    DW 0x04B1, 0x4D95
    DW 0x04B7, 0x53AB
    DW 0x04BA, 0x4D95
    DW 0x04BF, 0x50A8
    DW 0x04C2, 0x4D95
    DW 0x04C7, 0x53AB
    DW 0x04CA, 0x53AB
    DW 0x04CD, 0x53AB
    DW 0x04D0, 0x53AB
    DW 0x04D4, 0x53AB
    DW 0x04D7, 0x53AB
    DW 0x04DA, 0x4D95
    DW 0x04DD, 0x53AB
    DW 0x04E7, 0x53AB
    DW 0x04EA, 0x53AB
    DW 0x04F1, 0x53AB
    DW 0x04F5, 0x53AB
    DW 0x04FF, 0x53AB
    DW 0x0503, 0x53AB
    DW 0x050D, 0x53AB
    DW 0x0510, 0x4D95
    DW 0x0513, 0x53AB
    DW 0x051D, 0x50A8
    DW 0x0522, 0x4D95
    DW 0x0525, 0x53AB
    DW 0x0528, 0x50A8
    DW 0x052B, 0x53AB
    DW 0x052E, 0x50A8
    DW 0x0531, 0x4D95
    DW 0x0534, 0x50A8
    DW 0x053E, 0x50A8
    DW 0x0541, 0x50A8
    DW 0x054C, 0x50A8
    DW 0x054F, 0x51A9
    DW 0x0552, 0x50A8
    DW 0x0556, 0x53AB
    DW 0x055B, 0x4D95
    DW 0x0560, 0x50A8
    DW 0x0563, 0x53AB
    DW 0x0566, 0x50A8
    DW 0x0569, 0x53AB
    DW 0x056C, 0x50A8
    DW 0x0574, 0x53AB
    DW 0x0577, 0x50A8
    DW 0x057F, 0x4D95
    DW 0x0585, 0x53AB
    DW 0x0592, 0x50A8
    DW 0x05A4, 0x4D95
    DW 0x05A7, 0x4890
    DW 0x05AA, 0x4D95
    DW 0x05AD, 0x4890
    DW 0x05B5, 0x4D95
    DW 0x05C0, 0x54AC
    DW 0x05CF, 0x53AB
    DW 0x05D5, 0x53AB
    DW 0x05D8, 0x53AB
    DW 0x0600, 0x4D95
    DW 0x0603, 0x4890
    DW 0x0611, 0x4A92
    DW 0x0617, 0x4890
    DW 0x0624, 0x5BB3
    DW 0x0629, 0x4D95
    DW 0x062C, 0x5BB3
    DW 0x0631, 0x4D95
    DW 0x0634, 0x53AB
    DW 0x0637, 0x5BB3
    DW 0x063B, 0x4D95
    DW 0x063E, 0x5BB3
    DW 0x0642, 0x4D95
    DW 0x0645, 0x5BB3
    DW 0x064A, 0x4D95
    DW 0x064D, 0x5BB3
    DW 0x0652, 0x4D95
    DW 0x065A, 0x53AB
    DW 0x0664, 0x4D95
    DW 0x0667, 0x53AB
    DW 0x066A, 0x5BB3
    DW 0x066F, 0x4E96
    DW 0x0673, 0x4D95
    DW 0x0676, 0x5BB3
    DW 0x067B, 0x4E96
    DW 0x067F, 0x4D95
    DW 0x0682, 0x5BB3
    DW 0x0685, 0x53AB
    DW 0x0694, 0x4E96
    DW 0x0699, 0x4D95
    DW 0x06A6, 0x5BB3
    DW 0x06AE, 0x4D95
    DW 0x06C0, 0x54AC
    DW 0x06D0, 0x4D95
    DW 0x06D5, 0x4D95
    DW 0x06DE, 0x53AB
    DW 0x06E2, 0x4D95
    DW 0x06EF, 0x4D95
    DW 0x06F4, 0x50A8
    DW 0x06F7, 0x53AB
    DW 0x06FA, 0x50A8
    DW 0x06FD, 0x5BB3
    DW 0x0700, 0x50A8
    DW 0x0703, 0x4D95
    DW 0x0706, 0x5BB3
    DW 0x0709, 0x53AB
    DW 0x0710, 0x4D95
    DW 0x0717, 0x4E96
    DW 0x071A, 0x59B1
    DW 0x071F, 0x4D95
HddRelocTriplesEnd:
HddSwitchRelocTriples:
    ; Switch-relative (offset, oldHigh, newHigh) triples: the switch moves
    ; to HddSwitchM on the workstation; its own self-refs (switch->body -0x48,
    ; switch->data -0x58) relocate the same way. Same diff derivation.
    DW 0x0002, 0x4F97
    DW 0x0006, 0x4A92
    DW 0x0009, 0x53AB
    DW 0x000D, 0x4A92
    DW 0x0010, 0x53AB
    DW 0x0014, 0x4A92
    DW 0x0017, 0x53AB
    DW 0x001B, 0x4A92
    DW 0x0026, 0x5DB5
    DW 0x002E, 0x53AB
    DW 0x0031, 0x5BB3
    DW 0x0034, 0x53AB
    DW 0x0037, 0x53AB
    DW 0x003C, 0x53AB
    DW 0x0041, 0x53AB
    DW 0x0044, 0x4E96
    DW 0x004C, 0x5EB6
    DW 0x004F, 0x53AB
    DW 0x0053, 0x53AB
    DW 0x005A, 0x5EB6
    DW 0x005D, 0x4E96
    DW 0x0061, 0x5EB6
    DW 0x0064, 0x4E96
    DW 0x0068, 0x5EB6
    DW 0x006B, 0x5BB3
    DW 0x006E, 0x53AB
    DW 0x0076, 0x4D95
    DW 0x007A, 0x5EB6
    DW 0x007E, 0x53AB
    DW 0x0087, 0x5EB6
    DW 0x008B, 0x4F97
    DW 0x008F, 0x5EB6
    DW 0x0092, 0x4E96
    DW 0x0096, 0x5EB6
    DW 0x0099, 0x4F97
    DW 0x009D, 0x5EB6
    DW 0x00A0, 0x53AB
    DW 0x00AA, 0x53AB
    DW 0x00AE, 0x50A8
    DW 0x00B8, 0x50A8
    DW 0x00BB, 0x4D95
    DW 0x00C3, 0x5EB6
    DW 0x00C6, 0x4E96
    DW 0x00CA, 0x5EB6
    DW 0x00CD, 0x5BB3
    DW 0x00D6, 0x5EB6
    DW 0x00D9, 0x53AB
    DW 0x00DE, 0x5BB3
    DW 0x00E1, 0x4F97
    DW 0x00E5, 0x5EB6
    DW 0x00E8, 0x53AB
    DW 0x00F0, 0x53AB
    DW 0x00F3, 0x53AB
    DW 0x00F6, 0x53AB
    DW 0x00F9, 0x4890
    DW 0x0103, 0x53AB
    DW 0x0108, 0x53AB
    DW 0x010D, 0x53AB
    DW 0x0111, 0x53AB
    DW 0x0114, 0x53AB
    DW 0x0117, 0x53AB
    DW 0x011B, 0x53AB
    DW 0x011F, 0x5EB6
    DW 0x0129, 0x53AB
HddSwitchRelocTriplesEnd:
HddPatchTable:
    ; operand address, original target, resident target
    DW 0x0006,HddOriginalBdos,HddCodeBase+6
    DW 0xC3F5,0xBD00,HddCodeBase
    DW 0xC407,0xC166,HddEof
    DW 0xD467,0xBD00,HddCodeBase
    DW 0xD304,0xD3C1,HddCodeBase+0x0C
    DW 0xD319,0xD52D,HddHome
    DW 0xD31C,0xD492,HddSelect
    DW 0xD31F,0xD52F,HddTrack
    DW 0xD322,0xD534,HddSector
    DW 0xD328,0xD542,HddRead
    DW 0xD32B,0xD53E,HddWrite
    DW 0
HddPatchTableM:
    ; Workstation lane (RC19 rebase): hooks at HddCodeBaseM+ (the code home 0x4800,
    ; offset-preserving from the assembled 0x90xx), the TPA ceiling at the map
    ; bottom HddTpaCeilingM 0x4000 (NOT the code home 0x4800). Operand addresses
    ; and original targets are lane-independent (the same supplied CP/M).
    DW 0x0006,HddOriginalBdos,HddCodeBaseM+6
    DW 0xC3F5,0xBD00,HddTpaCeilingM
    DW 0xC407,0xC166,HddCodeBaseM+(HddEof-HddCodeBase)
    DW 0xD467,0xBD00,HddCodeBaseM
    DW 0xD304,0xD3C1,HddCodeBaseM+0x0C
    DW 0xD319,0xD52D,HddCodeBaseM+(HddHome-HddCodeBase)
    DW 0xD31C,0xD492,HddCodeBaseM+(HddSelect-HddCodeBase)
    DW 0xD31F,0xD52F,HddCodeBaseM+(HddTrack-HddCodeBase)
    DW 0xD322,0xD534,HddCodeBaseM+(HddSector-HddCodeBase)
    DW 0xD328,0xD542,HddCodeBaseM+(HddRead-HddCodeBase)
    DW 0xD32B,0xD53E,HddCodeBaseM+(HddWrite-HddCodeBase)
    DW 0
HddDphBytes:
    DW 0,0,0,0,HddDirectory,HddDpb,0xA400,0xA000
    DW 0,0,0,0,HddDirectory,HddDpb,0xA500,0xA100
    DW 0,0,0,0,HddDirectory,HddDpb,0xA600,0xA200
    DW 0,0,0,0,HddDirectory,HddDpb,0xA700,0xA300
    ; Shared DPB for 8 MiB drives: SPT 64 (64 records = 8 KiB per track),
    ; BSH 5 / BLM 31 (4 KiB blocks), EXM 1, DSM 2047, DRM 1023, AL0 0xFF /
    ; AL1 0 (8 directory blocks), CKS 256 (removable, checksummed), OFF 0;
    ; the 16th byte pads it.
    DB 0x40,0,5,0x1F,1,0xFF,7,0xFF,3,0xFF,0,0,1,0,0,0
; Workstation DPH copy (RC19 rebase): same shape, but the ALV/CSV addresses
; point at the workstation ALV home HddAlvBaseM 0x4000 (not the window home
; 0xA000) and the directory/dpb words point at the workstation data home
; 0x5000. The 16 DPB bytes are the disk geometry - identical on both lanes.
HddDphBytesM:
    DW 0,0,0,0,HddDirectoryM,HddDpbM,0x4400,0x4000
    DW 0,0,0,0,HddDirectoryM,HddDpbM,0x4500,0x4100
    DW 0,0,0,0,HddDirectoryM,HddDpbM,0x4600,0x4200
    DW 0,0,0,0,HddDirectoryM,HddDpbM,0x4700,0x4300
    DB 0x40,0,5,0x1F,1,0xFF,7,0xFF,3,0xFF,0,0,1,0,0,0
HddPayload:
PHASE HddCodeBase
INCLUDE "hdd.resident.asm"
DEPHASE
HddPayloadEnd:
ASSERT HddPayloadEnd < 0x9000
