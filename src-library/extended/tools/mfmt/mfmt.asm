; ===========================================================================
; mfmt.asm -- MFMT.COM, format the M: RAM drive and prove it with a test file
;
; What it is:  a CP/M command with no arguments. It clears the directory of
;              M:, the RAM drive kept in the paged RAM of the extended HC2000,
;              then writes a 3-record file TEST.TST through the BDOS, reads it
;              back and compares every byte. It prints "M: FORMATTED" and then
;              "M: FILE VERIFY OK" or "M: FILE VERIFY FAIL" ("M: ABSENT" when
;              the BIOS has no M: drive). TEST.TST stays on M: afterwards.
; Builds:      MFMT.COM, assembled by src/HostShared/CpmUtilitiesImages.cs
;              (Hc2000.Asm) onto the CP/M utilities disks HC2000-UTIL.DSK and
;              HC2000-UTIL-8M.DSK.
; Runs on:     extended HC2000 with paged RAM, on CP/M 2.2 booted from the
;              paged-RAM upgrade disk (CPM22-HC-ram-paged-upgrade.DSK), whose
;              BIOS provides drive M:; loads at ORG 0x0100 (CP/M TPA).
; Interface:   CP/M transient, no arguments. Calls the BIOS jump table
;              directly (SELDSK, SETTRK, SETSEC, SETDMA, WRITE) and the BDOS at
;              0x0005 (9 = print string, 13 = reset disk system, 14 = select
;              disk, 15 = open, 16 = close, 20 = read sequential, 21 = write
;              sequential, 22 = make file, 26 = set DMA address). Uses the
;              default FCB at 0x005C, its own stack (SP = 0x3FF0, below the combined
;              workstation's 0x4000 TPA ceiling, saving the CCP's SP) and a
;              128-byte buffer at 0x0400-0x047F.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/mfmt.asm by hc2000-asmlib-extensions;
;              the move and these comments are proven not to change a single
;              assembled byte.
; ===========================================================================
;
; MFMT.COM: initialise the M: RAM drive and prove it with one known file.
; Assembled by Hc2000.Asm. Calls the stable BIOS JP table, never page zero.
; SELDSK D31B, SETTRK D31E, SETSEC D321, SETDMA D324, WRITE D32A stay C3.
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"
    INCLUDE "disk/1/disk.inc"

ORG 0x0100

; BDOS, CPM_FCB and the function names come from bdos.inc; BIOS_SELDSK ..
; BIOS_WRITE, the entries of the CP/M 2.2 BIOS jump table at BIOS_BASE
; (0xD300), from disk.inc.
; MDrive: drive number of M: (A = 0, so M = 12).
; DirSecs: 128-byte records in the M: directory. The M: DPB has DRM = 255,
; i.e. 256 entries of 32 bytes = 64 records, from track 0 sector 0 (OFF = 0).
; DmaBuf: the one 128-byte buffer for both the raw fill and the file test.
; CPM_FCB: the CP/M default FCB in page zero, reused here for TEST.TST.
MDrive   EQU DRIVE_M
DirSecs  EQU 64
DmaBuf   EQU 0x0400

; Entry from the CCP. The program saves the CCP's stack pointer and runs on
; its own stack below 0x7F00; every exit restores it before the final RET, so
; the tool returns to the CP/M prompt on the drive and user it started from
; (before this fix, the final RET unwound the tool's own CALL return
; addresses, or the word left at 0x7EF0 - 0x0000 on a fresh machine - instead
; of returning to the CCP).
; BIOS SELDSK, C = 12: HL = the M: DPH, or HL = 0 when this BIOS has no M:.
    LD (OldSp),SP
; The working stack stays below the combined workstation's 0x4000 TPA ceiling
; (its tape lane maps 0x4000-0x5FFF), which also suits the plain machine.
    LD SP,0x3FF0
    LD C,MDrive
    CALL BIOS_SELDSK
    LD A,H
    OR L
    JP Z,Absent

; Raw format: fill the buffer with 0xE5 (the byte of an unused directory
; entry) and write it to track 0, sectors 0..DirSecs-1, through the BIOS.
; C = 1 is the CP/M 2.2 write type for a directory record (no deferral).
; B is 0 here (LDIR left BC = 0), so BC = sector number for SETSEC.
; The WRITE result is not checked; the file test below is the proof.
    LD HL,DmaBuf
    LD DE,DmaBuf+1
    LD BC,127
    LD (HL),0xE5
    LDIR
    LD C,0
Fill:
    PUSH BC
    LD BC,0
    CALL BIOS_SETTRK
    POP BC
    PUSH BC
    CALL BIOS_SETSEC
    LD BC,DmaBuf
    CALL BIOS_SETDMA
    LD C,1
    CALL BIOS_WRITE
    POP BC
    OR A
    JP NZ,FormatFail
    INC C
    LD A,C
    CP DirSecs
    JR C,Fill

; BDOS 13 (reset disk system) forgets the old M: directory and allocation;
; BDOS 14 (select disk) logs M: in again from the fresh directory.
    LD C,DRV_ALLRESET
    CALL BDOS
    LD C,DRV_SET
    LD E,MDrive
    CALL BDOS
    ; BDOS 13 put the DMA back at 0080. The pattern and the compare
    ; both use DmaBuf, so the file calls must too.
    LD C,F_DMAOFF
    LD DE,DmaBuf
    CALL BDOS

; Build the FCB for M:TEST.TST: clear bytes 0..32 (drive, name, type, EX,
; S1, S2, RC, the allocation map and CR), then set the drive byte to 13
; (FCB drive codes are 1-based: 1 = A, 13 = M) and copy the 11-byte name.
    LD HL,CPM_FCB
    LD B,33
ZeroFcb:
    LD (HL),0
    INC HL
    DJNZ ZeroFcb
    LD A,MDrive+1
    LD (CPM_FCB),A
    LD HL,Name
    LD DE,CPM_FCB+1
    LD BC,11
    LDIR

; BDOS 22 (make file): A = 0xFF when the directory is full; INC A turns
; that into zero. CR (FCB+32), the next record to write, starts at 0.
    LD DE,CPM_FCB
    LD C,F_MAKE
    CALL BDOS
    INC A
    JP Z,VerifyFail
    XOR A
    LD (CPM_FCB+32),A
; Test pattern: byte j of the record = j XOR 0x53 (j = 0..127). The same
; record is written three times.
    LD HL,DmaBuf
    LD B,0
Pat:
    LD A,B
    XOR 0x53
    LD (HL),A
    INC HL
    INC B
    LD A,B
    CP 128
    JR C,Pat
; Three BDOS 21 (write sequential) calls; A = 0 means the record was written.
; The counter lives on the stack across the BDOS call (BDOS clobbers A).
    LD A,3
WriteRec:
    PUSH AF
    LD DE,CPM_FCB
    LD C,F_WRITE
    CALL BDOS
    OR A
    JR NZ,WriteBad
    POP AF
    DEC A
    JR NZ,WriteRec
; BDOS 16 (close file) writes the directory entry for the file.
    LD DE,CPM_FCB
    LD C,F_CLOSE
    CALL BDOS

; Re-open for reading: clear EX (FCB+12), S2 (FCB+14) and CR (FCB+32) so
; BDOS 15 (open file) starts at the first extent and the first record.
; A = 0xFF from open means the file was not found.
    XOR A
    LD (CPM_FCB+12),A
    LD (CPM_FCB+14),A
    LD (CPM_FCB+32),A
    LD DE,CPM_FCB
    LD C,F_OPEN
    CALL BDOS
    INC A
    JR Z,VerifyFail
    ; Drop the pattern so a read that never reaches DmaBuf cannot pass.
    LD HL,DmaBuf
    LD B,0
Wipe:
    LD (HL),0
    INC HL
    INC B
    LD A,B
    CP 128
    JR C,Wipe
; Read the three records back with BDOS 20 (read sequential; A = 0 is a
; record read) and compare each byte with j XOR 0x53.
    LD A,3
ReadRec:
    PUSH AF
    LD DE,CPM_FCB
    LD C,F_READ
    CALL BDOS
    OR A
    JR NZ,ReadBad
    LD HL,DmaBuf
    LD B,0
Cmp:
    LD A,B
    XOR 0x53
    CP (HL)
    JR NZ,ReadBad
    INC HL
    INC B
    LD A,B
    CP 128
    JR C,Cmp
    POP AF
    DEC A
    JR NZ,ReadRec

; Success: report, then BDOS 14 back to A: (drive 0) and return.
    LD DE,Done
    CALL Print
    LD DE,Ok
    CALL Print
    LD C,DRV_SET
    LD E,0
    CALL BDOS
    LD SP,(OldSp)
    RET

; Failure paths: drop the loop counter pushed by WriteRec/ReadRec, report
; the failure, select A: again and return.
WriteBad:
    POP AF
    JR VerifyFail
ReadBad:
    POP AF
VerifyFail:
    LD DE,Done
    CALL Print
    LD DE,Bad
    CALL Print
    LD C,DRV_SET
    LD E,0
    CALL BDOS
    LD SP,(OldSp)
    RET

FormatFail:
    LD DE,FormatError
    CALL Print
    LD SP,(OldSp)
    RET
Absent:
    LD DE,NoM
    CALL Print
    LD SP,(OldSp)
    RET

; Print: BDOS 9 (print string), DE = text ending in '$'. Clobbers A, BC, DE, HL.
    CONSOLE_PRINT_CODE Print

; The CCP's stack pointer, saved on entry and restored before every exit.
OldSp:
    DW 0
; Name: the 8+3 FCB name of the test file, space padded. Then the messages
; for BDOS 9, each ending in '$'.
Name:
    DB "TEST    TST"
Done:
    DB "M: FORMATTED",13,10,"$"
Ok:
    DB "M: FILE VERIFY OK",13,10,"$"
Bad:
    DB "M: FILE VERIFY FAIL",13,10,"$"
NoM:
    DB "M: ABSENT",13,10,"$"
FormatError:
    DB "M: FORMAT FAIL",13,10,"$"

    ASSERT $ < 0x3F80
