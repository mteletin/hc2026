; ===========================================================================
; sysinfo.asm -- SYSINFO.COM, say what this machine is, by reads only
;
; What it is:  a CP/M command with no arguments. It finds out which machine
;              it runs on and prints one report: the machine (an original
;              HC2000, an extended HC2000 and its revision, a COBRA and its
;              CP/M system, or an unknown CP/M machine), the CP/M version, the RAM,
;              the TPA, where the BDOS and the BIOS sit, the drives, the
;              current drive's size, the logged-in drives and, on an extended
;              HC2000, every installed extension (storage, cards, side Z80s).
;              It changes nothing: no port is written, no BIOS routine is
;              called, no disk is selected or read. It reads memory, reads the
;              identity bank through the shared library, and asks the BDOS
;              (functions 12, 24, 25 and 31, and under CP/M 3 function 49's
;              get, which only return what the BDOS holds).
; Builds:      SYSINFO.COM, assembled with Hc2000.Asm; the machine guest tests
;              (tests/Hc2000.App.Tests/SysinfoGuestTests.cs) put it on the boot
;              disk, and the COBRA repository runs the same bytes; the CP/M 3
;              tests (tests/Hc2000.App.Tests/Cpm3SysinfoTests.cs) run it under
;              the nonbanked and banked CP/M 3 systems.
; Runs on:     any CP/M 2.2 machine: the original HC2000, every extended HC2000
;              profile, the COBRA; and CP/M 3 on the extended HC2000, banked
;              or not; loads at ORG 0x0100 (CP/M TPA) and returns to the CCP.
; Interface:   CP/M transient, no arguments. BDOS at 0x0005: 2 = console
;              output, 9 = print string, 12 = version, 24 = login vector,
;              25 = current disk, 31 = disk parameter block. Reads page zero
;              (0x0001 for the BIOS, 0x0006 for the BDOS), the BIOS image for
;              known signatures and, on a machine that is not a COBRA, the
;              identity bank with src-library/shared/machineid/1/machineid.inc,
;              which holds the bank's port numbers.
; Provenance:  house code (hc2000-emu), written for hc2000-machine-id-sysinfo.
; ===========================================================================
;
; How SYSINFO knows the machine, in this order:
;
; 1. A COBRA, by its BIOS. The COBRA decodes I/O on the low address byte
;    only and the low byte 0xFD is its 8272 floppy controller, whose data
;    register changes state when read. So SYSINFO looks at memory first and,
;    on a COBRA, reads no port at all. Two COBRA CP/M systems are known: the
;    80-column one whose sign-on calls it "CoBra 53K BIOS" (BIOS at 0xDF00,
;    from the SYSTEM ROM or from disk) and the 40/64-column one of the SYSGEN
;    and CHRIS disks (BIOS at 0xF600). Each is known by its BIOS jump table,
;    byte for byte.
; 2. An extended HC2000, by its identity record (decision
;    hc2000-machine-identity-bank-v1): sixteen read-only bytes in the bank
;    machineid.inc describes. It counts only when the signature "HC2K" and
;    the checksum both hold, so a port nobody answers (0xFF, 0xFF, ...) is
;    never taken for one. SYSINFO uses bytes 5 (model), 6 (revision), 7-10
;    (capability bits 0-31: 0-15 storage and cards, 16-20 the expansion's
;    features), 11 (HDD drives), 12 (paged RAM, log2 bytes) and 13-14 (M:
;    size in 1024-byte blocks).
; 3. An original HC2000, by its BIOS: the stock BIOS sits at 0xD300 and
;    holds "WARM BOOT ERROR$" at 0xD3AE. The original machine has no
;    identifier; its two floppies and 64K are what the stock BIOS serves.
; 4. Anything else is reported as an unknown CP/M machine, with the facts
;    every CP/M 2.2 BDOS gives.
;
; Under CP/M 3 (BDOS 12 answers 3.x) two more facts are read. The SCB's
; common base (offset 5Dh, BDOS 49 get) is not 0 on a banked system, and the
; CP/M line says BANKED. The BIOS's DRVTBL (jump 22) is the routine
; LD HL,table / RET in DRI's sample BIOS and in ours: SYSINFO reads that
; instruction, not calls it, and the drive table it names, a DPH address per
; drive with 0 for a drive the BIOS does not serve. DRIVES then lists only
; the drives the table has: the HC2000's CP/M 3 serves C:-F: and, where the
; machine has it, M:, and no floppies. A table it cannot read (another
; DRVTBL, or one below the common base, in another bank) leaves every drive
; the machine has, as under CP/M 2.2.
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"

ORG 0x0100

; BDOS and its function names come from bdos.inc, CHAR_CR and CHAR_LF from
; console.inc. The identity bank's ports and routines come from the shared
; library; its routines are expanded once, near the end (MACHINEID_CODE).
    INCLUDE "machineid/1/machineid.inc"

; Machine kinds, kept in Kind.
KUnknown EQU 0
KOrig    EQU 1
KExt     EQU 2
KCobra80 EQU 3
KCobra40 EQU 4

; BDOS 49, get or set a System Control Block field (CP/M 3): DE = the address
; of {offset, 0 = get, value word}; a get returns the word in HL.
S_SCB     EQU 49
ScbCommon EQU 0x5D           ; the common base: 0 on a nonbanked system
Drvtbl    EQU 22*3           ; the BIOS's DRVTBL jump, from the BIOS base

; Entry from the CCP. SYSINFO keeps the CCP's stack pointer and runs on its
; own stack; at the end it puts the CCP's SP back and returns, so the CCP
; prompts again without a warm boot.
    LD (CcpSp),SP
    LD SP,Stack
    LD DE,Title
    CALL Print
    CALL Identify
    CALL Cpm3Facts
    CALL MachineLine
    CALL CpmLine
    CALL RamLine
    CALL TpaLine
    CALL DriveLines
    LD A,(Kind)
    CP KExt
    CALL Z,ExtLines
    LD SP,(CcpSp)
    RET

; ---------------------------------------------------------------------------
; Identify: set Kind (and, for an extended HC2000, IdBuf) from what memory and
; the identifier show. BiosBase = (0x0001) - 3: the warm-boot jump at 0x0000
; points at the BIOS's second jump table entry.
Identify:
    LD HL,(1)
    DEC HL
    DEC HL
    DEC HL
    LD (BiosBase),HL
; COBRA 53K: the jump table at 0xDF00 and "CoBra 53K BIOS" in its sign-on text
; at 0xEAB9. The ROM copy of the text is plain ASCII; the disk copy has bit 7
; set on every character, so the text is compared with bit 7 cleared and bit
; 7 of its first byte says where CP/M came from.
    LD HL,0xDF00
    LD DE,Cobra80Jt
    LD B,51
    CALL Same
    JR NZ,NotCobra80
    LD HL,0xEAB9
    LD DE,Cobra80Txt
    LD B,14
    CALL Same7
    JR NZ,NotCobra80
    LD A,KCobra80
    LD (Kind),A
    RET
NotCobra80:
; COBRA 40/64 columns: the jump table at 0xF600 (the SYSGEN 40 and 64 column
; systems and the CHRIS system share it).
    LD HL,0xF600
    LD DE,Cobra40Jt
    LD B,51
    CALL Same
    JR NZ,NotCobra40
    LD A,KCobra40
    LD (Kind),A
    RET
NotCobra40:
; Not a COBRA: reading the bank is safe. A valid record makes it an extended
; HC2000 whatever BIOS is loaded.
    MACHINEID_PROBE
    JR Z,NoId
    MACHINEID_READ IdBuf
    JR Z,NoId
    LD A,KExt
    LD (Kind),A
    RET
NoId:
; The stock HC2000 BIOS: base 0xD300 and its warm-boot error text.
    LD HL,(BiosBase)
    LD DE,0xD300
    OR A
    SBC HL,DE
    RET NZ
    LD HL,0xD3AE
    LD DE,HcTxt
    LD B,16
    CALL Same
    RET NZ
    LD A,KOrig
    LD (Kind),A
    RET

; ---------------------------------------------------------------------------
; Cpm3Facts: under CP/M 3, the common base (CommonBase) and the drives the
; BIOS's drive table has (DrvMask, bit n = drive n). DrvMask stays 0xFFFF,
; every drive, under CP/M 2.2 or when the table cannot be read.
Cpm3Facts:
    LD C,S_BDOSVER
    CALL BDOS
    LD A,L
    CP 0x30
    RET C
    LD DE,ScbPb
    LD C,S_SCB
    CALL BDOS
    LD (CommonBase),HL
; DRVTBL: JP routine at BiosBase + 66, the routine LD HL,table / RET.
    LD HL,(BiosBase)
    LD DE,Drvtbl
    ADD HL,DE
    LD A,(HL)
    CP 0xC3
    RET NZ
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD A,(DE)
    CP 0x21
    RET NZ
    INC DE
    INC DE
    INC DE
    LD A,(DE)
    CP 0xC9
    RET NZ
    DEC DE
    LD A,(DE)
    LD H,A
    DEC DE
    LD A,(DE)
    LD L,A
; On a banked system a table below the common base is in another bank.
    LD DE,(CommonBase)
    LD A,D
    OR E
    JR Z,CfTable
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    RET C
CfTable:
; Bit n of DrvMask from entry n, read from the top down (P:'s high byte at
; table + 31), so P: is shifted in first and ends in bit 15.
    LD DE,31
    ADD HL,DE
    LD DE,0
    LD B,16
CfEntry:
    LD A,(HL)
    DEC HL
    OR (HL)
    DEC HL
    ADD A,0xFF
    RL E
    RL D
    DJNZ CfEntry
    LD (DrvMask),DE
    RET

; HasDrive: NZ when DrvMask has drive A (0 = A:). Clobbers A, HL.
HasDrive:
    LD HL,(DrvMask)
    INC A
HdShift:
    DEC A
    JR Z,HdBit
    SRL H
    RR L
    JR HdShift
HdBit:
    LD A,L
    AND 1
    RET

; Sep: ", " before a drive group when one was printed already (Items).
Sep:
    LD A,(Items)
    OR A
    RET Z
    LD DE,MComma
    JP Print

; ---------------------------------------------------------------------------
; MachineLine: "MACHINE" and, for a COBRA, "SYSTEM".
MachineLine:
    LD DE,LMachine
    CALL Print
    LD A,(Kind)
    LD DE,MUnknown
    CP KUnknown
    JR Z,MlOne
    LD DE,MOrig
    CP KOrig
    JR Z,MlOne
    CP KExt
    JR Z,MlExt
; COBRA: the CP/M configuration, then its CP/M system.
    LD DE,MCobra
    CALL Print
    LD DE,LSystem
    CALL Print
    LD A,(Kind)
    CP KCobra80
    LD DE,MCobra40
    JR NZ,MlOne
    LD DE,MCobra80
    CALL Print
    LD A,(0xEAB9)
    AND 0x80
    LD DE,MFromRom
    JR Z,MlOne
    LD DE,MFromDisk
MlOne:
    CALL Print
    RET
; Extended HC2000: the record's model (1 HC2000) and revision code.
MlExt:
    LD A,(IdBuf+5)
    CP 1
    JR NZ,MlOther
    LD DE,MExt
    CALL Print
    JR MlRevision
MlOther:
    LD DE,MModel
    CALL Print
    LD A,(IdBuf+5)
    CALL DecA
MlRevision:
    LD DE,MRevision
    CALL Print
    LD A,(IdBuf+6)
    CALL DecA
    CALL Crlf
    RET

; ---------------------------------------------------------------------------
; CpmLine: BDOS 12 returns the version in HL: L = 0x22 for CP/M 2.2 (major
; in the high nibble, minor in the low one); H bit 0 = MP/M, bit 1 = CP/NET.
CpmLine:
    LD DE,LCpm
    CALL Print
    LD C,S_BDOSVER
    CALL BDOS
    PUSH HL
; CP/M 2.9 (hc2000-cpm-29) still answers 2.2 to BDOS 12, which programs test,
; and says its own name to call 116; a CP/M 2.2 BDOS answers 0 to a call it
; does not have. CP/M 3.9 (hc2000-cpm39) answers 3.1 and 39h the same way;
; CP/M 3.1's BDOS answers 0FFh to 116.
    LD A,H
    OR A
    JR NZ,CpmNumber
    LD A,L
    LD DE,MCpm29
    LD B,0x29
    CP 0x22
    JR Z,CpmOwnName
    LD DE,MCpm39
    LD B,0x39
    CP 0x31
    JR NZ,CpmNumber
CpmOwnName:
    PUSH DE
    PUSH BC
    LD C,116
    CALL BDOS
    POP BC
    POP DE
    CP B
    JR NZ,CpmNumber
    CALL Print
    POP HL
    JR CpmFlags
CpmNumber:
    POP HL
    PUSH HL
    LD A,L
    RRCA
    RRCA
    RRCA
    RRCA
    CALL Nibble
    LD A,'.'
    CALL PutC
    POP HL
    PUSH HL
    LD A,L
    CALL Nibble
    POP HL
CpmFlags:
    LD A,(CommonBase)
    LD E,A
    LD A,(CommonBase+1)
    OR E
    LD DE,MBanked
    CALL NZ,Print
    BIT 0,H
    LD DE,MMpm
    CALL NZ,Print
    BIT 1,H
    LD DE,MCpNet
    CALL NZ,Print
    CALL Crlf
    RET

; ---------------------------------------------------------------------------
; RamLine: the RAM. An extended HC2000 adds its paged RAM (record byte 12,
; log2 bytes) as paged RAM, or as RAM banks when capability bit 13 is set;
; the COBRA's
; 80-column system needs the 80K board (the original 64K board has no
; 80-column circuit): 64K DRAM and 16K video RAM.
RamLine:
    LD DE,LRam
    CALL Print
    LD DE,M64K
    CALL Print
    LD A,(Kind)
    CP KCobra80
    LD DE,MVideo
    JR Z,RlLast
    CP KExt
    JR NZ,RlEnd
; Size in K = 2^(log2 - 10): Num = 1, shifted left that many times. Under
; 1K (or 0, none) there is nothing to add.
    LD A,(IdBuf+12)
    SUB 10
    JR C,RlEnd
    LD B,A
    LD HL,1
    LD (Num),HL
    LD HL,0
    LD (Num+2),HL
    INC B
RlShift:
    DEC B
    JR Z,RlShown
    CALL Shl
    JR RlShift
RlShown:
    LD DE,MPlus
    CALL Print
    CALL DecNum
    LD A,(IdBuf+8)
    BIT 5,A
    LD DE,MPagedK
    JR Z,RlLast
    LD DE,MBanksK
RlLast:
    CALL Print
RlEnd:
    CALL Crlf
    RET

; TpaLine: the TPA runs from 0x0100 to just below the BDOS entry that
; (0x0006) holds. Under CP/NET that entry is the NDOS's, the lowest resident
; part, which is why the line says "BDOS ENTRY" and not where the BDOS sits.
; Then the BIOS base.
TpaLine:
    LD DE,LTpa
    CALL Print
    LD DE,MTpaFrom
    CALL Print
    LD HL,(6)
    DEC HL
    CALL Hex16
; Size in K: (top + 1 - 0x0100) / 1024, rounded down.
    LD DE,MOpen
    CALL Print
    LD HL,(6)
    LD DE,0x0100
    OR A
    SBC HL,DE
    LD A,H
    SRL A
    SRL A
    CALL DecA
    LD DE,MKClose
    CALL Print
    LD DE,LSys
    CALL Print
    LD DE,MBdos
    CALL Print
    LD HL,(6)
    CALL Hex16
    LD DE,MBios
    CALL Print
    LD HL,(BiosBase)
    CALL Hex16
    CALL Crlf
    RET

; ---------------------------------------------------------------------------
; DriveLines: "DRIVES" from what the machine has (not for an unknown one),
; then the current drive from its BDOS disk parameter block and the drives
; the BDOS has logged in.
DriveLines:
    LD A,(Kind)
    OR A
    JP Z,DlCurrent
    LD DE,LDrives
    CALL Print
    LD A,(Kind)
    LD DE,MCobraDrv
    CP KCobra80
    JP Z,DlKnown
    CP KCobra40
    JP Z,DlKnown
    LD DE,MFloppyAB
    CP KOrig
    JR Z,DlKnown
; Extended HC2000: the floppies, then the HDD drives the record counts
; (byte 11, from C:) and the M: drive when capability bit 2 is set, each one
; that DrvMask has (under CP/M 3, the BIOS's drive table).
    XOR A
    LD (Items),A
    CALL HasDrive
    JR Z,DlNoFloppy
    LD A,1
    CALL HasDrive
    JR Z,DlNoFloppy
    LD DE,MFloppyAB
    CALL Print
    LD A,1
    LD (Items),A
DlNoFloppy:
    LD A,(IdBuf+11)
    OR A
    JR Z,DlNoHdd
    LD B,A
    LD C,'C'
    XOR A
    LD (Seen),A
DlHdd:
    LD A,C
    SUB 'A'
    CALL HasDrive
    JR Z,DlHddNext
    LD A,(Seen)
    OR A
    JR NZ,DlHddLetter
    CALL Sep
    LD A,1
    LD (Seen),A
    LD (Items),A
DlHddLetter:
    LD A,C
    CALL PutC
    LD A,':'
    CALL PutC
    LD A,' '
    CALL PutC
DlHddNext:
    INC C
    DJNZ DlHdd
    LD A,(Seen)
    OR A
    JR Z,DlNoHdd
    LD DE,MHdd
    CALL Print
DlNoHdd:
    LD A,(IdBuf+7)
    BIT 2,A
    JR Z,DlEnd
    LD A,'M'-'A'
    CALL HasDrive
    JR Z,DlEnd
    CALL Sep
    LD DE,MMDrv
    CALL Print
    CALL MSize
    JR DlEnd
DlKnown:
    CALL Print
DlEnd:
    CALL Crlf
; CURRENT: BDOS 25 gives the drive (A = 0), BDOS 31 its parameter block:
; SPT (2), BSH, BLM, EXM, DSM (2), DRM (2), ... The size in K is
; (DSM + 1) blocks of 2^BSH records of 128 bytes: (DSM + 1) * 2^BSH / 8.
DlCurrent:
    LD DE,LCurrent
    CALL Print
    LD C,DRV_GET
    CALL BDOS
    ADD A,'A'
    CALL PutC
    LD A,':'
    CALL PutC
    LD A,' '
    CALL PutC
    LD C,DRV_DPB
    CALL BDOS
    LD (Dpb),HL
    LD DE,5
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC DE
    LD (Num),DE
    LD HL,0
; DSM = 0xFFFF gives DSM + 1 = 0x10000: carry it into the high word.
    LD A,D
    OR E
    JR NZ,DlNoCarry
    INC HL
DlNoCarry:
    LD (Num+2),HL
    LD HL,(Dpb)
    INC HL
    INC HL
    LD B,(HL)
DlShl:
    CALL Shl
    DJNZ DlShl
    CALL Shr
    CALL Shr
    CALL Shr
    CALL DecNum
    LD DE,MKDir
    CALL Print
; Directory entries: DRM + 1.
    LD HL,(Dpb)
    LD DE,7
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC DE
    LD (Num),DE
    LD HL,0
    LD A,D
    OR E
    JR NZ,DlDirNum
    INC HL
DlDirNum:
    LD (Num+2),HL
    CALL DecNum
    LD DE,MDirEnt
    CALL Print
; LOGGED: BDOS 24 returns the login vector in HL, bit n = drive n. Items
; puts a space between the drives.
    LD DE,LLogged
    CALL Print
    XOR A
    LD (Items),A
    LD C,DRV_LOGINVEC
    CALL BDOS
    LD B,16
    LD C,'A'
DlBit:
    SRL H
    RR L
    JR NC,DlNext
    LD A,(Items)
    OR A
    LD A,' '
    CALL NZ,PutC
    LD A,1
    LD (Items),A
    LD A,C
    CALL PutC
    LD A,':'
    CALL PutC
DlNext:
    INC C
    DJNZ DlBit
    CALL Crlf
    RET

; MSize: the M: drive's size in K, record bytes 13-14 (1024-byte blocks).
MSize:
    LD HL,(IdBuf+13)
    LD (Num),HL
    LD HL,0
    LD (Num+2),HL
    CALL DecNum
    LD A,'K'
    JP PutC

; A list (STORAGE, CARDS, FEATURES) wraps before this column, so the report
; reads whole on the HC's own 64-column screen.
ListWidth EQU 62

; ---------------------------------------------------------------------------
; ExtLines: an extended HC2000's extensions, from capability bits 0-31
; (record bytes 7-10). STORAGE names the storage bits and CARDS the cards,
; each "NONE" when it has no bit set; FEATURES names bits 16-31 (the X2's
; frame-shown source, MAIL SEND SET, the units' math port and level store,
; the mouse) and is left out when none is set; SIDE Z80 follows bits 11 and
; 12. A bit this SYSINFO does not know is not printed.
ExtLines:
    LD DE,LStorage
    CALL Print
    LD HL,(IdBuf+7)
    LD DE,StorageNames
    CALL BitNames
    CALL NoneEnd
    LD DE,LCards
    CALL Print
    LD HL,(IdBuf+7)
    LD DE,CardNames
    CALL BitNames
    CALL NoneEnd
    LD DE,LClock
    CALL Print
    LD DE,MHost
    CALL Print
    LD HL,(IdBuf+9)
    LD A,H
    OR L
    JR Z,ElNoFeatures
    LD DE,LFeatures
    CALL Print
    LD HL,(IdBuf+9)
    LD DE,FeatureNames
    CALL BitNames
    CALL NoneEnd
ElNoFeatures:
    LD A,(IdBuf+8)
    BIT 3,A
    RET Z
    LD DE,LSide
    CALL Print
    LD A,(IdBuf+8)
    BIT 4,A
    LD DE,MFixed16
    JR NZ,ElSide
    LD DE,MPresent
ElSide:
    CALL Print
    RET

; BitNames: print the names of the set bits of HL, ", " between them.
;   In:   HL = bits 0-15, DE = 16 names (bit 0 first, each ending in '$'; a
;         bit whose name is empty prints nothing).
;   Out:  Items counts the names printed; a list past ListWidth columns goes on
;         on the next line under its first name. Clobbers A, BC, DE, HL.
BitNames:
    XOR A
    LD (Items),A
    LD A,10
    LD (Col),A
    LD B,16
BnBit:
    SRL H
    RR L
    JR NC,BnSkip
    LD A,(DE)
    CP '$'
    JR Z,BnSkip
    PUSH DE
; C = the name's length.
    LD C,0
BnLen:
    LD A,(DE)
    CP '$'
    JR Z,BnLenEnd
    INC C
    INC DE
    JR BnLen
BnLenEnd:
    LD A,(Items)
    OR A
    JR Z,BnFirst
; ", " and the name on this line when they fit in ListWidth columns, else
; "," and the name on the next line under the first name.
    LD A,(Col)
    ADD A,2
    ADD A,C
    CP ListWidth+1
    JR NC,BnWrap
    LD DE,MComma
    CALL Print
    LD A,(Col)
    ADD A,2
    JR BnCol
BnWrap:
    LD DE,MWrap
    CALL Print
    LD A,10
BnCol:
    LD (Col),A
BnFirst:
    LD A,(Items)
    INC A
    LD (Items),A
    LD A,(Col)
    ADD A,C
    LD (Col),A
    POP DE
    PUSH DE
    CALL Print
    POP DE
; Step DE past this name's '$'.
BnSkip:
    LD A,(DE)
    INC DE
    CP '$'
    JR NZ,BnSkip
    DJNZ BnBit
    RET

; NoneEnd: "NONE" if BitNames printed nothing, then the line end.
NoneEnd:
    LD A,(Items)
    OR A
    LD DE,MNone
    CALL Z,Print
    CALL Crlf
    RET

; ---------------------------------------------------------------------------
; Same: compare B bytes at HL with B bytes at DE. Out: Z when all equal.
; Clobbers A, B, DE, HL.
Same:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ Same
    RET

; Same7: as Same, with bit 7 of each memory byte cleared first.
Same7:
    LD A,(HL)
    AND 0x7F
    LD C,A
    LD A,(DE)
    CP C
    RET NZ
    INC DE
    INC HL
    DJNZ Same7
    RET

; Shl, Shr: shift the 32-bit Num one bit left or right. Clobber A, HL.
Shl:
    LD HL,Num
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    RET
Shr:
    LD HL,Num+3
    SRL (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    DEC HL
    RR (HL)
    RET

; DecA: print A (0-255) in decimal. Clobbers A, BC, DE, HL, IX.
DecA:
    LD (Num),A
    XOR A
    LD (Num+1),A
    LD (Num+2),A
    LD (Num+3),A
; DecNum: print the 32-bit Num (low byte first) in decimal, leading zeros
; left out, "0" for zero. Each digit counts how often its power of ten can be
; taken from Num before the subtraction would borrow. Num ends as 0.
; Clobbers A, BC, DE, HL, IX.
DecNum:
    XOR A
    LD (Lead),A
    LD HL,Pow10
    LD B,10
DnDigit:
    PUSH BC
    XOR A
    LD (Dig),A
; Tmp = Num - power, four bytes with the borrow carried; on a borrow the
; power did not fit and Num stays as it was.
DnTry:
    PUSH HL
    LD DE,Num
    LD IX,Tmp
    LD B,4
    OR A
DnByte:
    LD A,(DE)
    SBC A,(HL)
    LD (IX+0),A
    INC DE
    INC HL
    INC IX
    DJNZ DnByte
    POP HL
    JR C,DnPut
    PUSH HL
    LD HL,Tmp
    LD DE,Num
    LD BC,4
    LDIR
    POP HL
    LD A,(Dig)
    INC A
    LD (Dig),A
    JR DnTry
; Print the digit unless it is a leading zero; the units digit (B = 1)
; always prints.
DnPut:
    INC HL
    INC HL
    INC HL
    INC HL
    POP BC
    LD A,(Dig)
    OR A
    JR NZ,DnShow
    LD A,(Lead)
    OR A
    JR NZ,DnShow
    LD A,B
    CP 1
    JR NZ,DnSkip
DnShow:
    LD A,1
    LD (Lead),A
    LD A,(Dig)
    ADD A,'0'
    CALL PutC
DnSkip:
    DJNZ DnDigit
    RET

; Hex16: print HL as four hex digits. Clobbers A.
Hex16:
    LD A,H
    CALL Hex8
    LD A,L
; Hex8: print A as two hex digits. Clobbers A.
Hex8:
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    CALL Nibble
    POP AF
; Nibble: print the low four bits of A as one hex digit. Clobbers A.
Nibble:
    AND 0x0F
    ADD A,'0'
    CP '9'+1
    JR C,PutC
    ADD A,7
; PutC: BDOS 2 (console output) for the character in A; keeps BC, DE, HL.
PutC:
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    POP HL
    POP DE
    POP BC
    RET

; Crlf: end the line. Clobbers A.
Crlf:
    LD A,CHAR_CR
    CALL PutC
    LD A,CHAR_LF
    JR PutC

; Print: BDOS 9 (print string), DE = text ending in '$'; keeps BC, HL.
Print:
    PUSH BC
    PUSH HL
    LD C,C_WRITESTR
    CALL BDOS
    POP HL
    POP BC
    RET

; ---------------------------------------------------------------------------
; Known signatures.
; Cobra80Jt: the 53K COBRA BIOS jump table at 0xDF00, 17 jumps (BOOT, WBOOT,
; CONST, CONIN, CONOUT, LIST, PUNCH, READER, HOME, SELDSK, SETTRK, SETSEC,
; SETDMA, READ, WRITE, LISTST, SECTRAN). Cobra80Txt: its sign-on text at
; 0xEAB9. Cobra40Jt: the 40/64-column COBRA BIOS jump table at 0xF600.
Cobra80Jt:
    DB 0xC3,0x85,0xE1, 0xC3,0x90,0xE1, 0xC3,0x33,0xE0, 0xC3,0x88,0xE0
    DB 0xC3,0x97,0xE0, 0xC3,0x83,0xE9, 0xC3,0x8E,0xE9, 0xC3,0xD0,0xE9
    DB 0xC3,0xEB,0xE0, 0xC3,0xA7,0xE0, 0xC3,0xED,0xE0, 0xC3,0xF2,0xE0
    DB 0xC3,0xF8,0xE0, 0xC3,0x40,0xE1, 0xC3,0x46,0xE1, 0xC3,0x74,0xE9
    DB 0xC3,0xFD,0xE0
Cobra80Txt:
    DB "CoBra 53K BIOS"
Cobra40Jt:
    DB 0xC3,0x2D,0xFE, 0xC3,0x7E,0xF8, 0xC3,0x13,0xF7, 0xC3,0x76,0xF7
    DB 0xC3,0x85,0xF7, 0xC3,0xD1,0xF9, 0xC3,0xDC,0xF9, 0xC3,0x1E,0xFA
    DB 0xC3,0xD9,0xF7, 0xC3,0x95,0xF7, 0xC3,0xDB,0xF7, 0xC3,0xE0,0xF7
    DB 0xC3,0xE6,0xF7, 0xC3,0x2E,0xF8, 0xC3,0x34,0xF8, 0xC3,0xC2,0xF9
    DB 0xC3,0xEB,0xF7
; HcTxt: the stock HC2000 BIOS's warm-boot error text at 0xD3AE.
HcTxt:
    DB "WARM BOOT ERROR$"

; Pow10: 10^9 down to 10^0, four bytes each, low byte first.
Pow10:
    DB 0x00,0xCA,0x9A,0x3B
    DB 0x00,0xE1,0xF5,0x05
    DB 0x80,0x96,0x98,0x00
    DB 0x40,0x42,0x0F,0x00
    DB 0xA0,0x86,0x01,0x00
    DB 0x10,0x27,0x00,0x00
    DB 0xE8,0x03,0x00,0x00
    DB 0x64,0x00,0x00,0x00
    DB 0x0A,0x00,0x00,0x00
    DB 0x01,0x00,0x00,0x00

; StorageNames and CardNames: capability bits 0-15, bit 0 first; each table
; names its own bits and leaves the others empty.
StorageNames:
    DB "HDD$"
    DB "PAGED RAM$"
    DB "M: DRIVE$"
    DB "TAPE CONTROL$"
    DB "$","$","$","$","$","$","$","$","$"
    DB "RAM BANKS$"
    DB "BLOCKPORT$"
    DB "$"
CardNames:
    DB "$","$","$","$"
    DB "CP/NET$"
    DB "X0$"
    DB "X1 OVERLAY$"
    DB "X2 VGA$"
    DB "X3 SOUND$"
    DB "X4 MATH$"
    DB "X5 MMU$"
    DB "$","$","$","$"
    DB "X6 NETWORK$"
; FeatureNames: capability bits 16-31, bit 16 first (hc2000-3d-engine 16-19
; and 21-23, hc2000-mouse 20, hc2000-mouse-cursor-driver 24, hc2000-game-link 25).
FeatureNames:
    DB "X2 FRAME-SHOWN$"
    DB "MAIL SEND SET$"
    DB "UNIT MATH PORT$"
    DB "LEVEL STORE$"
    DB "MOUSE$"
    DB "X2 SPANS$"
    DB "STORE GATHER$"
    DB "CYCLE COUNTER$"
    DB "X2 POINTER$"
    DB "GAME LINK$"
    DB "X2 POLISHED ULA$"
    DB "$","$","$","$","$"

; The identity bank's routines (machineid.inc).
    MACHINEID_CODE

; The report's words. Each line starts with a label ten columns wide.
Title:     DB "SYSINFO 1.0: THIS MACHINE, READ ONLY",CHAR_CR,CHAR_LF,'$'
LMachine:  DB "MACHINE   $"
LSystem:   DB "SYSTEM    $"
LCpm:      DB "CP/M      $"
LRam:      DB "RAM       $"
LTpa:      DB "TPA       $"
LSys:      DB "RESIDENT  $"
LDrives:   DB "DRIVES    $"
LCurrent:  DB "CURRENT   $"
LLogged:   DB "LOGGED    $"
LStorage:  DB "STORAGE   $"
LCards:    DB "CARDS     $"
LClock:    DB "CLOCK     $"
LSide:     DB "SIDE Z80  $"
LFeatures: DB "FEATURES  $"
MUnknown:  DB "UNKNOWN CP/M MACHINE",CHAR_CR,CHAR_LF,'$'
MOrig:     DB "HC2000, ORIGINAL (NO IDENTIFIER)",CHAR_CR,CHAR_LF,'$'
MExt:      DB "HC2000, EXTENDED$"
MModel:    DB "MODEL $"
MRevision: DB ", REVISION $"
MCobra:    DB "COBRA, CP/M CONFIGURATION",CHAR_CR,CHAR_LF,'$'
MCobra80:  DB "53K BIOS, 80 COLUMNS, 80K BOARD, $"
MFromRom:  DB "FROM THE SYSTEM ROM",CHAR_CR,CHAR_LF,'$'
MFromDisk: DB "FROM DISK",CHAR_CR,CHAR_LF,'$'
MCobra40:  DB "40/64 COLUMNS (SYSGEN OR CHRIS)",CHAR_CR,CHAR_LF,'$'
MCpm29:    DB "2.9, COMPATIBLE WITH 2.2$"
MCpm39:    DB "3.9, COMPATIBLE WITH 3.1$"
MMpm:      DB ", MP/M$"
MCpNet:    DB ", CP/NET LOADED$"
MBanked:   DB ", BANKED$"
M64K:      DB "64K$"
MVideo:    DB " + 16K VIDEO$"
MPlus:     DB " + $"
MPagedK:   DB "K PAGED$"
MBanksK:   DB "K IN BANKS$"
MTpaFrom:  DB "0100-$"
MOpen:     DB " ($"
MKClose:   DB "K)",CHAR_CR,CHAR_LF,'$'
MBdos:     DB "BDOS ENTRY $"
MBios:     DB ", BIOS $"
MCobraDrv: DB "A: B: C: D: FLOPPY$"
MFloppyAB: DB "A: B: FLOPPY$"
MHdd:      DB "HDD$"
MMDrv:     DB "M: RAM $"
MKDir:     DB "K, $"
MDirEnt:   DB " DIRECTORY ENTRIES",CHAR_CR,CHAR_LF,'$'
MComma:    DB ", $"
; A list that runs past ListWidth goes on under its first name.
MWrap:     DB ",",CHAR_CR,CHAR_LF,"          $"
MNone:     DB "NONE$"
MHost:     DB "HOST",CHAR_CR,CHAR_LF,'$'
MFixed16:  DB "16 COMPUTE UNITS",CHAR_CR,CHAR_LF,'$'
MPresent:  DB "PRESENT",CHAR_CR,CHAR_LF,'$'

; Working storage.
Kind:     DB 0
BiosBase: DW 0
CcpSp:    DW 0
Dpb:      DW 0
Items:    DB 0
Col:      DB 0
Lead:     DB 0
Dig:      DB 0
Num:      DS 4
Tmp:      DS 4
IdBuf:    DS 16
Seen:     DB 0
CommonBase: DW 0
DrvMask:  DW 0xFFFF
; BDOS 49's parameter block: get the common base.
ScbPb:    DB ScbCommon,0
          DW 0
; The stack: 64 bytes below Stack.
    DS 64
Stack:

    ASSERT $ < 0x2000
