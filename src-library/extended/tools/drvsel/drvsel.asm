; ===========================================================================
; drvsel.asm -- DRVSEL.COM, list which drives answer, or select one drive
;
; What it is:  a CP/M command for the extended HC2000's drive set: A and B
;              (floppies), C to F (hard-disk volumes) and M (the paged RAM
;              drive). "DRVSEL" prints one line per drive, "X: READY" or
;              "X: NOT READY". "DRVSEL d" checks drive d with BIOS SELDSK and,
;              if it answers, selects it with BDOS 14 and prints "DRVSEL: d".
;              Any other letter is refused with the list of valid ones.
; Builds:      DRVSEL.COM, assembled by src/HostShared/CpmUtilitiesImages.cs
;              (Hc2000.Asm) onto the CP/M utilities disks HC2000-UTIL.DSK and
;              HC2000-UTIL-8M.DSK.
; Runs on:     extended HC2000 on CP/M 2.2; C to F answer only with the HDD
;              card and the HDD resident (HDINST), M only with the paged-RAM
;              BIOS; loads at ORG 0x0100 (CP/M TPA).
; Interface:   CP/M transient: command tail at 0x0080 (length) / 0x0081
;              (text); reads the current drive from 0x0004. Calls BIOS SELDSK
;              (jump table entry 0xD31B) directly and the BDOS at 0x0005
;              (2 = console output, 9 = print string, 14 = select disk). Owns
;              its stack (SP = 0x7EF0, saving the CCP's SP). Note: the listing's SELDSK probes go
;              straight to the BIOS, so the BDOS is not told about them; the paged-RAM BIOS keeps
;              an "M: is current" flag that the M: probe leaves set, so the listing re-selects the
;              BDOS current drive at the end to resync it (a stale flag would misroute the next
;              A:/B: read into the M: paged path).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/drvsel.asm by hc2000-asmlib-extensions;
;              the move and these comments are proven not to change a single
;              assembled byte.
; ===========================================================================
;
; DRVSEL.COM: show A, B, C, D, E, F and M, or select one of them.
; A letter outside that set is refused with the reason, and the logged
; drive is left unchanged. A listing probes SELDSK, except the floppy that
; is not the logged drive: the stock A/B selector warm-boots on a not-ready
; floppy instead of returning HL=0, so that probe is reported NOT READY.
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"
    INCLUDE "disk/1/disk.inc"

ORG 0x0100

; BDOS and the function names come from bdos.inc. BIOS_SELDSK (disk.inc) is
; the SELDSK entry of the CP/M 2.2 BIOS jump table (BIOS_BASE + 0x1B); C =
; drive number (A = 0), returns HL = the drive's DPH, or HL = 0 when the
; drive cannot be selected.
; RowCh: the first byte of RowTxt, overwritten with each row's drive letter.
RowCh  EQU RowTxt

; Entry from the CCP. The program saves the CCP's stack pointer and runs on
; its own stack below 0x7F00; every exit restores it before the final RET, so
; the tool returns to the CP/M prompt on the drive and user it started from
; (before this fix, the final RET unwound the tool's own CALL return
; addresses, or the word left at 0x7EF0 - 0x0000 on a fresh machine - instead
; of returning to the CCP).
; (0x0080) = length of the command tail; an empty tail means "list".
    LD (OldSp),SP
    LD SP,0x7EF0
    LD A,(0x0080)
    OR A
    JP Z,List
; Skip the leading spaces; the first other character is the drive letter
; (already upper case from the CCP). A tail of only spaces also lists.
    LD HL,0x0081
    LD B,A
Skip:
    LD A,(HL)
    CP 32
    JR NZ,Got
    INC HL
    DJNZ Skip
    JP List
; Map the letter to a drive number: 'A' (65) to 'F' (70) give 0..5, 'M' (77)
; gives 12. Everything else is refused.
Got:
    LD (BadCh),A
    CP 65
    JR C,Refuse
    CP 71
    JR C,Letter
    CP 77
    JR NZ,Refuse
    LD A,12
    JR Probe
Letter:
    SUB 65
; Probe: SELDSK the drive first, so a drive that does not answer is reported
; and the current drive stays as it was. BadCh holds the letter as typed.
Probe:
    LD (Drv),A
    LD C,A
    CALL BIOS_SELDSK
    LD A,H
    OR L
    JR Z,NotReady
; The drive answered: BDOS 14 (select disk) makes it the BDOS's current
; disk; then print "DRVSEL: <letter>".
    LD A,(Drv)
    LD E,A
    LD C,DRV_SET
    CALL BDOS
    LD DE,Sel
    CALL Print
    LD A,(BadCh)
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    LD DE,CrLf
    CALL Print
    LD SP,(OldSp)
    RET
; NotReady: "DRVSEL: <letter>: NOT READY".
NotReady:
    LD DE,Nr
    CALL Print
    LD A,(BadCh)
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    LD DE,NrTail
    CALL Print
    LD SP,(OldSp)
    RET
; Refuse: "DRVSEL: <letter> OUT OF RANGE (valid: A B C D E F M)".
Refuse:
    LD DE,Why
    CALL Print
    LD A,(BadCh)
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    LD DE,WhyTail
    CALL Print
    LD SP,(OldSp)
    RET

; List: one row per entry of Names (letter, drive number), 7 rows.
; Per row: store the letter into RowTxt, decide READY / NOT READY, print.
List:
    LD HL,Names
    LD B,7
Row:
    PUSH BC
    LD A,(HL)
    INC HL
    LD (RowCh),A
    LD C,(HL)
    INC HL
    PUSH HL
; C = drive number. C to M (2 and up) are always probed with SELDSK.
; A floppy (0 or 1) is probed only when it is the current drive (low nibble
; of 0x0004; the high nibble is the user number). The stock floppy selector
; warm-boots on a not-ready drive instead of returning HL = 0, so any other
; floppy is reported NOT READY without a probe (HL = 0 below).
    LD A,C
    CP 2
    JR NC,ListProbe
    LD A,(0x0004)
    AND 0x0F
    CP C
    JR Z,ListProbe
    LD HL,0
    JR ListSkip
ListProbe:
    CALL BIOS_SELDSK
; HL = DPH (or 0). Pick the READY or NOT READY tail, print "X: " then it.
ListSkip:
    LD A,H
    OR L
    LD DE,Ready
    JR NZ,Say
    LD DE,Down
Say:
    PUSH DE
    LD DE,RowTxt
    CALL Print
    POP DE
    CALL Print
    POP HL
    POP BC
    DJNZ Row
; Resync: the probes went straight to the BIOS (the BDOS is not told about
; them), and the M: probe, last in the list, leaves the paged-RAM BIOS's
; "M: is current" flag set while the BDOS current drive is unchanged. Re-
; select the BDOS current drive (low nibble of 0x0004) through the same
; SELDSK entry so the BIOS flag matches the BDOS drive again; without this,
; the next A:/B: read is misrouted into the M: paged path and fails.
    LD A,(0x0004)
    AND 0x0F
    LD C,A
    CALL BIOS_SELDSK
    LD SP,(OldSp)
    RET

; Print: BDOS 9 (print string), DE = text ending in '$'. Clobbers A, BC, DE, HL.
    CONSOLE_PRINT_CODE Print

; Variables: the drive number to select, and the letter as typed.
Drv:
    DB 0
BadCh:
    DB 0
; The CCP's stack pointer, saved on entry and restored before every exit.
OldSp:
    DW 0
; Names: pairs of (ASCII letter, CP/M drive number): A 0, B 1, C 2, D 3,
; E 4, F 5, M 12.
Names:
    DB 65,0,66,1,67,2,68,3,69,4,70,5,77,12
; Messages for BDOS 9, each ending in '$' (36); the numbers are ASCII codes.
; RowTxt = "X: " (X replaced per row), Ready = "READY", Down = "NOT READY",
; Sel/Nr/Why = "DRVSEL: ", NrTail = ": NOT READY",
; WhyTail = " OUT OF RANGE (valid: A B C D E F M)", CrLf = CR LF.
RowTxt:
    DB 88,58,32,36
Ready:
    DB 82,69,65,68,89,13,10,36
Down:
    DB 78,79,84,32,82,69,65,68,89,13,10,36
Sel:
    DB 68,82,86,83,69,76,58,32,36
Nr:
    DB 68,82,86,83,69,76,58,32,36
NrTail:
    DB 58,32,78,79,84,32,82,69,65,68,89,13,10,36
Why:
    DB 68,82,86,83,69,76,58,32,36
WhyTail:
    DB 32,79,85,84,32,79,70,32,82,65,78,71,69,32,40,118,97,108,105,100,58,32,65,32,66,32,67,32,68,32,69,32,70,32,77,41,13,10,36
    CONSOLE_CRLF_TEXT CrLf

    ASSERT $ < 0x8000
