; ===========================================================================
; hdd.swap.asm -- HDSWAP.COM, the guest's go-ahead for a hard-disk swap
;
; What it is:  A tiny CP/M command the user runs from A: when the app asks
;              for a drive change ("close files and run HDSWAP"). It checks
;              that the HDD resident is installed and calls its switch entry,
;              which verifies no files are open, flushes, resets the drives and
;              acknowledges the host's request. The host never runs it for the
;              guest.
; Builds:      HDSWAP.COM, by tools/UpgradeBiosBuilder hdd-guest
; Runs on:     extended HC2000 on CP/M 2.2, profile hc2000-v2-hdd-guest-v1,
;              after HDDINIT; loads at ORG 0x0100
; Interface:   no arguments. Returns to the CCP with the resident's result:
;              A=0, HL=0 when the swap committed, otherwise A nonzero and
;              HL=0xFFFF (A=1 here when no resident is installed). Calls the
;              resident entry 0x9009 (HddSwitch); touches no port itself.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/hdd.swap.asm by
;              hc2000-asmlib-extensions; the move and these comments are proven
;              not to change a single assembled byte.
; ===========================================================================
; Cooperative guest command, never host-injected. Resident owns validation.
ORG 0x0100
HddSwap:
    ; Installed means the BDOS vector at 0x0006 points at the resident's
    ; HddBdos (0x9006); any other value means no HDD resident.
    LD HL,(0x0006)
    LD DE,0x9006
    OR A
    SBC HL,DE
    JR NZ,HddSwapRefused
    ; 0x9009: resident jump-table entry HddSwitch. Its A and HL are returned
    ; to the CCP unchanged.
    CALL 0x9009
    RET
; No resident: refuse without calling anything.
HddSwapRefused:
    LD A,1
    LD HL,0xFFFF
    RET
