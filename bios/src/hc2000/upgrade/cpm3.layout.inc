; ===========================================================================
; cpm3.layout.inc -- where the nonbanked CP/M 3 system's parts sit
;
; What it is:  the addresses the BIOS, the BOOT block, the system block and
;              the cold start agree on, for the two systems built from these
;              sources: CP/M 3.1 (CPM39 = 0, the cpm3 target's default) and
;              CP/M 3.9 (hc2000-cpm39; CPM39 = 1, passed by the system
;              builder). 3.9 links DRI's BDOS four pages lower, so 1 KiB above
;              it (CF00-D2FF) is common memory for 3.9's stub, and M: and the
;              tape volume drive share C:-F:'s buffers and BCBs, so the system
;              block is a page smaller; its TPA ends at A3FF, dBASE II's floor.
; Builds:      no bytes of its own (EQUs only); included by cpm3.bios.asm,
;              cpm3.buf.asm, cpm3.boot.asm and cpm3.cold.asm. The system
;              builder (Cpm3SystemBuilder, Cpm3Layout) checks it.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
IF CPM39
BdosLoad    EQU 0xAE00       ; DRI's BDOS3 image, 0x20E7 bytes, to CEE6
BufBase     EQU 0xA600       ; the system block, up to BdosLoad
TapeArea    EQU 0xA400       ; the workstation's tape volume drive, 512 bytes
SharedMBuffers EQU 1         ; M: and the tape drive use C:-F:'s buffers and BCBs
ELSE
BdosLoad    EQU 0xB200       ; to D2E6, just below the BIOS
BufBase     EQU 0xA900
TapeArea    EQU 0xA700
SharedMBuffers EQU 0
ENDIF
BdosEntry   EQU BdosLoad+6   ; the BDOS's dispatcher (Cpm3BdosRelocator.BdosEntry)
ScbAt       EQU BdosLoad+0x1E9C  ; the SCB in the BDOS image (Cpm3SystemImage.ScbBase)
; CP/M 3.9's common stub has the room above the BIOS's end (cpm3.bios.asm
; asserts it) up to the BOOT block, as well as the room between the BDOS's end
; and the BIOS (cpm39.layout.inc, cpm39.sys.asm).
Cpm39StubBase EQU 0xD7C8
; Where page zero's BDOS entry jumps: DRI's BDOS, or on 3.9 the stub's entry
; first (cpm39.sys.asm, at the BDOS's end), whose next jump is the stub's warm
; boot step, which the BOOT block calls.
IF CPM39
SystemEntry EQU BdosLoad+0x20E8
StubWarmAt  EQU SystemEntry+3
ELSE
SystemEntry EQU BdosEntry
ENDIF
