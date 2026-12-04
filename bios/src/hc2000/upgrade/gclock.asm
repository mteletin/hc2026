; GCLK.COM is the production cold-boot probe for the volatile guest-clock
; override (doc archive-date-restoration-design on hc2000-cpm3-proving). It
; sets the guest clock to A = 1996-11-23 12:34 (CP/M day 0x1AF6, BCD 12:34)
; with SET DATE AND TIME (104), then creates PROBE.TXT with MAKE (22). If the
; BIOS keeps a set clock through TIME(C=0FFH), the raw SFCB create stamp of
; PROBE.TXT is A, not the host clock the test injects.
ORG 0x0100

Bdos EQU 5
Fcb  EQU 0x005C

    LD DE,Dat
    LD C,104
    CALL Bdos
    ; BDOS 104 reports no error value; the DAT above is always valid, so the
    ; MAKE below runs regardless and the probe asserts the actual stamp bytes.
    ; This machine numbers drives 1-based: A=1, B=2, C=3, ..., M=12 (cpm3.bios.asm
    ; Seldsk), so the FCB drive byte for C: is 3.
    LD A,3
    LD (Fcb),A
    LD HL,Name11
    LD DE,Fcb+1
    LD BC,11
    LDIR
    LD DE,Fcb
    LD C,22
    CALL Bdos
    LD DE,Fcb
    LD C,16
    CALL Bdos
Exit:
    LD C,0
    CALL Bdos
    NOP
    HALT
Name11:
    DB "PROBE   TXT"
Dat:
    DB 0xF6, 0x1A, 0x12, 0x34
