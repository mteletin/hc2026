; ===========================================================================
; job-band.asm -- side job 0x3D: fill this unit's band of the frame
;
; What it is:  the side half of the 3D engine study's frame benchmark
;              (bench.asm). Each request names a colour and the band's length;
;              the job fills its band at 0x4000 (the unit's second page, the
;              page the main Z80 lends to the X2 card) and parks for the next
;              request. It sends no reply: the main Z80 counts the parks
;              (the row interrupt's unit-mailbox-wait source), not answers.
; Builds:      assembled by tests/Hc2000.App.Tests/ThreeDFrameBenchmarkTests.cs
;              (hc asm job-band.asm); the test places the image in bench's ROM.
;              Not part of any installed program.
; Runs on:     a compute unit (side Z80) of the X5 expansion; ORG 0x0000 comes
;              from side.inc.
; Interface:   job_run, called by side.inc. Request payload: [9] = 0x3D (job
;              id), [10] = the colour (palette index), [11..12] = the band's
;              length in bytes (u16 LE, 1..32768), [13] = 1 to fill the whole
;              band, 0 to write its first byte only (the pipeline's cost alone).
;              A wrong job id jumps to bad (the unit halts). Clobbers AF, BC,
;              DE, HL; returns CF=1 (no reply).
; Provenance:  house code (hc2000-emu), hc2000-3d-engine-study.
; ===========================================================================

    INCLUDE "../side-worker/side.inc"

BAND EQU 0x4000

job_run:
    LD A,(rx_frame+9)
    CP 0x3D
    JP NZ,bad
    LD A,(rx_frame+10)
    LD HL,BAND
    LD (HL),A
    LD A,(rx_frame+13)
    OR A
    JR Z,job_done
    LD BC,(rx_frame+11)
    DEC BC
    LD A,B
    OR C
    JR Z,job_done
    LD DE,BAND+1
    LDIR
job_done:
    SCF
    RET
