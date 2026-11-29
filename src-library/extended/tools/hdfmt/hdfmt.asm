; ===========================================================================
; hdfmt.asm -- HDFMT.COM, erase the directory of one hard-disk volume (C: to F:)
;
; What it is:  a CP/M command, "HDFMT d" with d = C, D, E or F. It formats the
;              volume the way CP/M expects an empty disk: every directory
;              record is filled with 0xE5 (the CP/M "unused entry" byte), so
;              the drive reads back as empty. File data outside the directory
;              is not touched. It refuses drives outside C-F, an empty command
;              line, and a drive the HDD resident does not report as ready.
; Builds:      HDFMT.COM, assembled by src/HostShared/CpmUtilitiesImages.cs
;              (Hc2000.Asm) onto the CP/M utilities disks HC2000-UTIL.DSK and
;              HC2000-UTIL-8M.DSK.
; Runs on:     extended HC2000 on CP/M 2.2 with the HDD card, after HDINST has
;              installed the HDD resident (which serves C: to F:); loads at
;              ORG 0x0100 (CP/M TPA).
; Interface:   CP/M transient: command tail at 0x0080 (length) / 0x0081
;              (text). Calls the BIOS jump table directly (SELDSK, SETTRK,
;              SETSEC, SETDMA, WRITE) and the BDOS at 0x0005 (2 = console
;              output, 9 = print string, 13 = reset disk system, 14 = select
;              disk). Owns its stack (SP = 0x7EF0, saving the CCP's SP) and a 128-byte sector
;              buffer at 0x0400-0x047F.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/hdfmt.asm by hc2000-asmlib-extensions;
;              the move and these comments are proven not to change a single
;              assembled byte.
; ===========================================================================
;
; HDFMT.COM: initialise one HDD volume, C: to F: only.
; Requires the installed HDD resident; an unavailable drive is refused.
; The format path follows the BIOS DPH to its published logical DPB.
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"
    INCLUDE "disk/1/disk.inc"

ORG 0x0100

; BDOS and the function names come from bdos.inc (CALL BDOS, function in C).
; BIOS_SELDSK .. BIOS_WRITE (disk.inc) are entries of the CP/M 2.2 BIOS jump
; table, which starts at BIOS_BASE (0xD300) on the HC2000. HDINST rewrites
; the SELDSK, SETTRK, SETSEC and WRITE entries (SETDMA stays the original) so
; that, for C: to F:, they lead into the HDD resident.
; DmaBuf: the one 128-byte record written to every directory sector. The
; program must end below it (see the ASSERT at the end).
DmaBuf EQU 0x0400

; Entry from the CCP. The program saves the CCP's stack pointer and runs on
; its own stack below 0x7F00; every exit restores it before the final RET, so
; the tool returns to the CP/M prompt on the drive and user it started from
; (before this fix, the final RET unwound the tool's own CALL return
; addresses, or the word left at 0x7EF0 - 0x0000 on a fresh machine - instead
; of returning to the CCP).
; (0x0080) = length of the command tail; zero means no drive was named.
    LD (OldSp),SP
    LD SP,0x7EF0
    LD A,(0x0080)
    OR A
    JP Z,Need
; Skip the leading spaces of the tail; the first other character is the
; drive letter (the CCP has already folded it to upper case).
    LD HL,0x0081
    LD B,A
Skip:
    LD A,(HL)
    CP 32
    JR NZ,Got
    INC HL
    DJNZ Skip
    JP Need
; Accept only 'C' (67) to 'F' (70); A = drive number 2..5 after SUB 'A'.
Got:
    LD (Arg),A
    CP 67
    JR C,Refuse
    CP 71
    JR NC,Refuse
    SUB 65
    LD (Drv),A
; BIOS SELDSK, C = drive: HL = the drive's DPH, or HL = 0 when the drive
; cannot be selected (no HDD resident, or the resident reports the volume
; not ready).
    LD C,A
    CALL BIOS_SELDSK
    LD A,H
    OR L
    JP Z,NotReady
    JR FormatLoop

; Refuse: print "HDFMT: <letter> OUT OF RANGE (valid: C D E F)".
Refuse:
    LD DE,Why
    CALL Print
    LD A,(Arg)
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    LD DE,WhyTail
    CALL Print
    LD SP,(OldSp)
    RET
; NotReady: print "HDFMT: <letter> NOT READY (HDD RESIDENT NOT READY)".
NotReady:
    LD DE,Nr
    CALL Print
    LD A,(Arg)
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    LD DE,NrTail
    CALL Print
    LD SP,(OldSp)
    RET

; FormatLoop, entered with HL = the DPH returned by SELDSK. First read the
; three values it needs from the drive's DPB (CP/M 2.2 disk parameter block):
;   SPT  (+0)  128-byte records per track
;   DRM  (+7)  directory entries minus one
;   OFF  (+13) reserved tracks before the directory
FormatLoop:
    ; SELDSK returns a DPH; its word at +10 points to the DPB.
    LD DE,10
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    ; Logical large-drive DPB: SPT at +0/+1, DRM (entries - 1) at +7/+8.
    ; After reading SPT, HL is at base+1, so add 6 to land on DRM low.
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (Spt),DE
    LD DE,6
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
; DirN = (DRM + 1) / 4: four 32-byte directory entries fit in one 128-byte
; record, so this is the number of records the directory occupies.
    INC DE
    SRL D
    RR E
    SRL D
    RR E
    LD (DirN),DE
    ; OFF at +13/+14: preserve reserved tracks, if any.
    LD DE,5
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (Offs),DE
; Fill the 128-byte buffer with 0xE5, the byte of an unused directory entry.
    LD HL,DmaBuf
    LD DE,DmaBuf+1
    LD BC,127
    LD (HL),0xE5
    LDIR
; Sect loop: for record Cur = 0 .. DirN-1, write the 0xE5 record at
;   track  = OFF + Cur / SPT
;   sector = Cur mod SPT (0-based, no sector translation)
; WRITE is called with C = 1, the CP/M 2.2 write type for a directory
; record (write at once, do not defer). A nonzero A from WRITE is a failure.
    LD HL,0
Sect:
    LD (Cur),HL
    LD BC,(Spt)
    CALL Div
    LD HL,(Offs)
    ADD HL,BC
    LD B,H
    LD C,L
    CALL BIOS_SETTRK
    LD BC,(Rem)
    CALL BIOS_SETSEC
    LD BC,DmaBuf
    CALL BIOS_SETDMA
    LD C,1
    CALL BIOS_WRITE
    OR A
    JR NZ,WriteFailed
; Cur + 1 < DirN ? (SBC sets carry when HL < DE; ADD HL,DE restores HL to
; Cur + 1 so it can be stored as the next Cur.)
    LD HL,(Cur)
    INC HL
    LD DE,(DirN)
    OR A
    SBC HL,DE
    ADD HL,DE
    JR C,Sect

; Done: BDOS 13 (reset disk system) drops what the BDOS remembered about the
; old directory; BDOS 14 (select disk) on the formatted drive logs it in
; again from the fresh directory; then BDOS 14 back to A: (drive 0).
    LD C,DRV_ALLRESET
    CALL BDOS
    LD A,(Drv)
    LD E,A
    LD C,DRV_SET
    CALL BDOS
    LD C,DRV_SET
    LD E,0
    CALL BDOS
    LD DE,Done
    CALL Print
    LD SP,(OldSp)
    RET

; WRITE returned nonzero (for example a write-protected volume): report it
; and stop. Nothing after the failed record is written.
WriteFailed:
    LD DE,WriteError
    CALL Print
    LD SP,(OldSp)
    RET

; Empty command tail: print the usage "HDFMT: NEED DRIVE C-F".
Need:
    LD DE,NeedMsg
    CALL Print
    LD SP,(OldSp)
    RET

; Div: 16-bit division by repeated subtraction.
;   In:   (Cur) = dividend, BC = divisor (SPT, never zero).
;   Out:  BC = quotient (tracks past the OFF reserved tracks), (Rem) =
;         remainder (the sector). Clobbers A, DE, HL, flags.
; (Cur) / BC (sector count, never zero): BC = track, (Rem) = sector.
Div:
    LD HL,(Cur)
    LD DE,0
DivStep:
    OR A
    SBC HL,BC
    JR C,DivBack
    INC DE
    LD A,H
    OR L
    JR NZ,DivStep
    JR DivOut
DivBack:
    ADD HL,BC
DivOut:
    LD (Rem),HL
    LD B,D
    LD C,E
    RET

; Print: BDOS 9 (print string), DE = text ending in '$'. Clobbers A, BC, DE, HL.
    CONSOLE_PRINT_CODE Print

; Variables: the drive letter as typed, the drive number, the DPB values
; read above, and the loop counter and remainder.
Arg:
    DB 0
Drv:
    DB 0
Spt:
    DW 0
Offs:
    DW 0
DirN:
    DW 0
Cur:
    DW 0
Rem:
    DW 0
; The CCP's stack pointer, saved on entry and restored before every exit.
OldSp:
    DW 0
; Messages for BDOS 9, each ending in '$' (36). The numbers are ASCII codes:
; Done = "HDFMT: FORMATTED", NeedMsg = "HDFMT: NEED DRIVE C-F",
; Why/Nr = "HDFMT: " before the letter, WhyTail = " OUT OF RANGE (valid:
; C D E F)", NrTail = " NOT READY (HDD RESIDENT NOT READY)".
Done:
    DB 72,68,70,77,84,58,32,70,79,82,77,65,84,84,69,68,13,10,36
NeedMsg:
    DB 72,68,70,77,84,58,32,78,69,69,68,32,68,82,73,86,69,32,67,45,70,13,10,36
Why:
    DB 72,68,70,77,84,58,32,36
WhyTail:
    DB 32,79,85,84,32,79,70,32,82,65,78,71,69,32,40,118,97,108,105,100,58,32,67,32,68,32,69,32,70,41,13,10,36
Nr:
    DB 72,68,70,77,84,58,32,36
NrTail:
    DB 32,78,79,84,32,82,69,65,68,89,32,40,72,68,68,32,82,69,83,73,68,69,78,84,32,78,79,84,32,82,69,65,68,89,41,13,10,36
WriteError:
    DB "HDFMT: WRITE FAILED",13,10,36

; The code and data must end below the sector buffer at 0x0400.
    ASSERT $ <= DmaBuf
