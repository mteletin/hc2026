; ===========================================================================
; cpnet3.snios.inc -- the SNIOS driver's CP/M 3 staging and DMA wait
;
; What it is:  what cpnet.thunk.asm's island gives the SNIOS driver under
;              CP/M 2.2, without an island: under CP/M 3 the BDOS and the BIOS
;              hold everything above the TPA, and this RSX itself lies under
;              the 0x8000-0xBFFF window. CpNetStage hands the message to the
;              BIOS's record mover (MTransfer, the one the M: and the tape
;              volume drives use), which puts it into the card's staging page
;              (bank 864) a 128-byte record at a time through its own buffer
;              above the window. SniosDmaWait polls the X0 DMA, sleeping in
;              HALT between looks while interrupts are on.
; Builds:      nothing on its own; INCLUDEd by cpnet3.ndos.asm after
;              cpnet.snios-driver.inc.
; Runs on:     CP/M 3 (3.0 and 3.9) on the extended HC2000: the BIOS's
;              interface block after its "HC2000 CP/M 3$" signature at 0xD363
;              (JP MTransfer at 0xD37A, the MBuffer address at 0xD37D).
; Interface:   CpNetStage, Result, SniosDmaWait, Bounce, as the driver needs
;              them (cpnet.snios-driver.inc's header).
; Provenance:  house code (hc2000-emu).
; ===========================================================================

BiosMove     EQU 0xD37A     ; JP MTransfer: DE = page, HL = record, A = 1 write
BiosMBuffer  EQU 0xD37D     ; DW MBuffer, the mover's 128-byte record
StagingPage  EQU 864        ; the CP/NET card's staging page (CpNetX0)

; CpNetStage -- HL = message, BC = its length (1-261). The message into page
; 864 from its offset 0, a record at a time. Out: Result = 0 staged, 1 not.
; Clobbers AF, BC, DE, HL.
CpNetStage:
    LD A,1
    LD (Result),A
    LD A,B
    OR C
    RET Z
    LD (StageSource),HL
    LD (StageLeft),BC
    LD HL,0x8000
    LD (StageRecord),HL
StageNext:
    LD BC,(StageLeft)
    LD A,B
    OR C
    JR Z,StageDone
; This record's bytes: the rest, or 128 of them.
    LD HL,127
    OR A
    SBC HL,BC
    JR NC,StageCount
    LD BC,128
StageCount:
    LD HL,(StageLeft)
    OR A
    SBC HL,BC
    LD (StageLeft),HL
    LD HL,(BiosMBuffer)
    EX DE,HL
    LD HL,(StageSource)
    LDIR
    LD (StageSource),HL
    LD A,1
    LD DE,StagingPage
    LD HL,(StageRecord)
    CALL BiosMove
    OR A
    RET NZ
    LD HL,(StageRecord)
    LD DE,128
    ADD HL,DE
    LD (StageRecord),HL
    JR StageNext
StageDone:
    XOR A
    LD (Result),A
    RET
StageSource: DW 0
StageLeft: DW 0
StageRecord: DW 0
Result: DB 0

; SniosDmaWait -- start the CP/NET X0 DMA (command 0x11 on 0x729D) and wait
; for it: 65536 looks, then, while interrupts are on, one look after each
; interrupt for up to 1500 of them (as ReceiveMessage waits). Cancels the DMA
; (command 0x12) when it does not finish. Out: CF=0 done, CF=1 failed.
SniosDmaFrames EQU 1500
SniosDmaWait:
    LD BC,0x729D
    LD A,0x11
    OUT (C),A
    LD B,0x73
    LD HL,SniosDmaFrames
    LD DE,0
SniosDmaLook:
    IN A,(C)
    BIT 7,A
    JR NZ,SniosDmaFail
    BIT 4,A
    JR NZ,SniosDmaDone
    DEC DE
    LD A,D
    OR E
    JR NZ,SniosDmaLook
    LD A,I
    JP PE,SniosDmaIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
SniosDmaIff:
    JP PO,SniosDmaCancel
    HALT
    INC E                   ; one look after each interrupt
    DEC HL
    LD A,H
    OR L
    JR NZ,SniosDmaLook
SniosDmaCancel:
    LD BC,0x729D
    LD A,0x12
    OUT (C),A
SniosDmaFail:
    SCF
    RET
SniosDmaDone:
    OR A
    RET

; Bounce -- a reply drains into it first (at most 5 + 256 bytes).
Bounce: DEFS 261,0
