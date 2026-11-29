; ===========================================================================
; cpnet.prepare.inc -- read the three CP/NET SPR files and plan their places
;
; What it is:  SprPrepareThree, step one of NETINST: as user 0 it reads
;              A:SNIOS.SPR, A:NDOS.SPR and A:CCP.SPR into fixed buffers,
;              works out where each will live (SNIOS at 0xBD00, NDOS right
;              below it, CCP right below NDOS) and runs the layout preflight.
;              It only reads files and fills its own records; no resident
;              memory or vector is touched.
; Builds:      included by cpnet.install.asm (NETINST.COM, built by
;              tools/CpNetSprBuilder); needs cpnet.sprread.inc,
;              cpnet.sprload.inc and cpnet.sprlayout.inc.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk in A:; an
;              include with no ORG of its own. The caller's code, stack and
;              state must be below 0x6000: the file buffers are fixed,
;              SNIOS 0x6000-0x69FF, NDOS 0x6A00-0x8BFF, CCP 0x8C00-0x9FFF.
; Interface:   SprPrepareThree: no input. Out: A = 0 ready (SprPreparedRecords
;              filled), A = 0xFF refused. Clobbers AF, BC, DE, HL, IX.
;              BDOS: 32 get/set user code, plus the reader's 15/16/20/26.
;              Owns SprPreparedRecords (the 18-byte record table the commit
;              and the requester's cold start read), three FCBs and
;              SprPrepareSavedUser.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.prepare.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Detached preparation for a foreground CP/M 2.2 loader. Include the SPR reader,
; relocator and layout preflight. Code, stack, FCBs and state must lie below
; 6000H, with writable buffers 6000H..9FFFH and the native mapping active.
; Reads user 0 A:SNIOS.SPR, A:NDOS.SPR and A:CCP.SPR, then restores the
; actual BDOS user on every returning path without modifying address 0004H.
; A=0 means their record-rounded buffers and contiguous destinations passed
; preflight; A=FF means refusal. It never changes a resident destination or
; vectors. It closes each opened FCB and restores DMA to 0080H. The caller must
; establish that the actual warm-boot CCP source remains usable and choose the
; selected requester's explicit, nonreturning initialization handoff.
SprPrepareThree:
; BDOS 32 with E = 0xFF reads the current user code; keep it, switch to user
; 0 (where the CP/NET files live), read the files, then put the user back
; whatever the result (A and flags are kept across the restore).
    LD E,0xFF
    LD C,32
    CALL 5
    LD (SprPrepareSavedUser),A
    LD E,0
    LD C,32
    CALL 5
    CALL SprPrepareFiles
    PUSH AF
    LD A,(SprPrepareSavedUser)
    LD E,A
    LD C,32
    CALL 5
    POP AF
    RET
; Copy the three FCB templates (3 x 36 bytes) into the working FCBs, so
; every run starts from clean FCBs (open and read change them).
SprPrepareFiles:
    LD HL,SprPrepareTemplates
    LD DE,SprPrepareFcbSnios
    LD BC,108
    LDIR
; SNIOS.SPR -> 0x6000, at most 0x0A00 bytes: 256 header + 0x800 image +
; 0x100 bitmap is exactly that.
    LD DE,SprPrepareFcbSnios
    LD HL,0x6000
    LD BC,0x0A00
    CALL SprReadFile
    OR A
    RET NZ
    LD (SprPrepareSniosSize),HL
; NDOS.SPR -> 0x6A00, at most 0x2200 bytes.
    LD DE,SprPrepareFcbNdos
    LD HL,0x6A00
    LD BC,0x2200
    CALL SprReadFile
    OR A
    RET NZ
    LD (SprPrepareNdosSize),HL
; CCP.SPR -> 0x8C00, at most 0x1400 bytes (ends at 0x9FFF).
    LD DE,SprPrepareFcbCcp
    LD HL,0x8C00
    LD BC,0x1400
    CALL SprReadFile
    OR A
    RET NZ
    LD (SprPrepareCcpSize),HL
; NDOS destination = 0xBD00 - NDOS image length (header bytes 1-2 of the
; file at 0x6A00) rounded up to whole pages.
    LD HL,(0x6A01)
    CALL SprPrepareRounded
    OR A
    RET NZ
    LD B,H
    LD C,L
    LD HL,0xBD00
    OR A
    SBC HL,BC
    JP C,SprPrepareInvalid
    LD (SprPrepareNdosDestination),HL
; CCP destination = NDOS destination - CCP image length (header at 0x8C00)
; rounded up to whole pages.
    PUSH HL
    LD HL,(0x8C01)
    CALL SprPrepareRounded
    OR A
    JR NZ,SprPreparePopInvalid
    LD B,H
    LD C,L
    POP HL
    OR A
    SBC HL,BC
    JP C,SprPrepareInvalid
    LD (SprPrepareCcpDestination),HL
; Hand the finished records to the layout preflight with floor 0x6000; its
; A is the result of SprPrepareThree.
    LD IX,SprPreparedRecords
    LD HL,0x6000
    JP SprPreflightThree

SprPreparePopInvalid:
    POP HL
SprPrepareInvalid:
    LD A,0xFF
    RET
; SprPrepareRounded: HL = image length, refused when 0 or above 0x3000;
; out A = 0 and HL rounded up to a multiple of 0x100, or A = 0xFF.
SprPrepareRounded:
    LD A,H
    OR L
    JP Z,SprPrepareInvalid
    PUSH HL
    LD DE,0x3000
    OR A
    SBC HL,DE
    POP HL
    JP C,SprPrepareRoundLength
    JP NZ,SprPrepareInvalid
SprPrepareRoundLength:
    LD A,L
    OR A
    RET Z
    INC H
    LD L,0
    XOR A
    RET

; The record table in the layout preflight's format: three 6-byte records
; (file address, bytes read, destination) for SNIOS, NDOS and CCP. The
; requester's cold start (cpnet.requester.asm) reads it through IX.
SprPreparedRecords:
    DW 0x6000
SprPrepareSniosSize: DW 0
    DW 0xBD00,0x6A00
SprPrepareNdosSize: DW 0
SprPrepareNdosDestination: DW 0
    DW 0x8C00
SprPrepareCcpSize: DW 0
SprPrepareCcpDestination: DW 0
; FCB templates: drive 1 = A:, name and type padded with spaces, then 24
; zero bytes (EX, S1, S2, RC, the allocation map, CR, random record).
SprPrepareTemplates:
    DB 1,"SNIOS   SPR"
    DEFS 24,0
    DB 1,"NDOS    SPR"
    DEFS 24,0
    DB 1,"CCP     SPR"
    DEFS 24,0
SprPrepareFcbSnios: DEFS 36,0
SprPrepareFcbNdos:  DEFS 36,0
SprPrepareFcbCcp:   DEFS 36,0
SprPrepareSavedUser: DB 0
