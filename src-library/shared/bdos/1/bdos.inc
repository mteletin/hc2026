    ASSERT LIB_BDOS_VERSION == 1
; ===========================================================================
; bdos.inc -- the CP/M 2.2 BDOS interface, version 1
;
; What it is:  the one place a program finds the BDOS entry, the page-zero
;              layout, the BDOS function numbers and the FCB layout, so no
;              program writes "CALL 5" or "LD C,9" with numbers of its own
;              (decision hc2000-asm-library-build-v1, contract section 4).
;              The function names are Digital Research's own (C_WRITESTR,
;              F_OPEN, F_DMAOFF ...).
; Builds:      nothing; EQUs only. INCLUDE it once, before the code.
; Runs on:     every target: CP/M 2.2's page zero and function numbers are
;              the same on the original and the extended HC2000.
; Interface:   LD C,<function> / LD DE,<argument> / CALL BDOS; the result is
;              in A (and HL). Function 9 prints from DE up to a '$'.
; Provenance:  house code (hc2000-emu), written for hc2000-asmlib-build-system
;              from the equates the extended tools each kept.
; ===========================================================================
LIB_BDOS_VERSION EQU 1

; Page zero
WBOOT        EQU 0x0000   ; JP to the BIOS warm boot: a program may end with JP WBOOT
BDOS         EQU 0x0005   ; JP to the BDOS: LD C,function then CALL BDOS
CPM_IOBYTE   EQU 0x0003   ; the IOBYTE
CPM_DRIVE    EQU 0x0004   ; the current drive (low nibble) and user (high nibble)
CPM_FCB      EQU 0x005C   ; the default FCB, the first command-line name parsed in
CPM_FCB2     EQU 0x006C   ; the second command-line name, 16 bytes
CPM_TAIL     EQU 0x0080   ; the command tail: its length, then the text from 0x0081
CPM_DMA      EQU 0x0080   ; the default 128-byte DMA buffer (the same page)
CPM_TPA      EQU 0x0100   ; where a .COM is loaded and started

; BDOS function numbers (CP/M 2.2)
P_TERMCPM    EQU 0        ; warm boot
C_READ       EQU 1        ; read a console character into A
C_WRITE      EQU 2        ; write the character in E
A_READ       EQU 3        ; read the auxiliary (reader) device
A_WRITE      EQU 4        ; write E to the auxiliary (punch) device
L_WRITE      EQU 5        ; write E to the list device
C_RAWIO      EQU 6        ; direct console I/O: E = 0xFF reads, else writes E
A_STATIN     EQU 7        ; get the IOBYTE
A_STATOUT    EQU 8        ; set the IOBYTE from E
C_WRITESTR   EQU 9        ; print from DE up to '$'
C_READSTR    EQU 10       ; read a line into the buffer at DE
C_STAT       EQU 11       ; A = 0xFF when a key is waiting
S_BDOSVER    EQU 12       ; HL = the CP/M version (0x0022)
DRV_ALLRESET EQU 13       ; reset the disk system; A: is selected
DRV_SET      EQU 14       ; select the drive in E (A: = 0)
F_OPEN       EQU 15       ; open the file named by the FCB at DE
F_CLOSE      EQU 16       ; close it
F_SFIRST     EQU 17       ; search for the first match of the FCB at DE
F_SNEXT      EQU 18       ; search for the next match
F_DELETE     EQU 19       ; delete the files the FCB at DE matches
F_READ       EQU 20       ; read the next 128-byte record into the DMA buffer
F_WRITE      EQU 21       ; write the next record from the DMA buffer
F_MAKE       EQU 22       ; create the file named by the FCB at DE
F_RENAME     EQU 23       ; rename: new name at FCB+16
DRV_LOGINVEC EQU 24       ; HL = the logged-in drives, bit 0 = A:
DRV_GET      EQU 25       ; A = the current drive
F_DMAOFF     EQU 26       ; set the DMA address to DE
DRV_ALLOCVEC EQU 27       ; HL = the current drive's allocation vector
DRV_SETRO    EQU 28       ; make the current drive read-only
DRV_ROVEC    EQU 29       ; HL = the read-only drives
F_ATTRIB     EQU 30       ; set the file attributes from the FCB at DE
DRV_DPB      EQU 31       ; HL = the current drive's disk parameter block
F_USERNUM    EQU 32       ; E = 0xFF gets the user number into A, else sets it
F_READRAND   EQU 33       ; read the record named by FCB R0-R2
F_WRITERAND  EQU 34       ; write it
F_SIZE       EQU 35       ; R0-R2 = the file's size in records
F_RANDREC    EQU 36       ; R0-R2 = the current sequential position
DRV_RESET    EQU 37       ; reset the drives whose bits are set in DE
F_WRITEZF    EQU 40       ; write random, zero-filling a new block

; The file control block, as offsets from its first byte
FCB_DR       EQU 0        ; drive: 0 = current, 1 = A:
FCB_NAME     EQU 1        ; 8 bytes, upper case, space padded
FCB_TYPE     EQU 9        ; 3 bytes; bit 7 of byte 9 = read-only, of byte 10 = system
FCB_EX       EQU 12       ; current extent
FCB_S1       EQU 13
FCB_S2       EQU 14
FCB_RC       EQU 15       ; records in the extent
FCB_AL       EQU 16       ; 16 bytes of allocation
FCB_CR       EQU 32       ; current record for sequential I/O
FCB_R0       EQU 33       ; random record, R0-R2
FCB_SIZE     EQU 36       ; an FCB for random I/O is 36 bytes
