; ===========================================================================
; cpnet.request-file.inc -- BDOS FCB file functions, local or remote
;
; What it is:  the dispatcher for BDOS 15, 16, 19..23, 30, 33..36 and 40. It
;              resolves the FCB's drive; a local drive passes the call to the
;              local BDOS untouched. For a drive mapped to a server it
;              refuses the functions that would change the server's disk
;              (remote drives are read-only here) and sends OPEN, CLOSE, READ
;              SEQUENTIAL, READ RANDOM, COMPUTE FILE SIZE and SET RANDOM
;              RECORD to the server, then copies the returned FCB (and, for
;              reads, the record) back to the caller. Caller buffers must end
;              at or below CpNetResidentBase, so a reply can never be written
;              over the requester or the SNIOS.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetFileDispatch: C = function, DE = FCB. Out: A = L = the
;              BDOS return code, H = 0; a refusal gives A = L = FFH and H =
;              02H read-only, 04H bad drive or buffer, 0CH not logged in, or
;              the server's extended code. BC, DE, IY preserved.
;              CpNetFileCheckSpan; CpNetFileFcb (shared with the search
;              dispatcher).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-file.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground FCB dispatch for the independent requester. Include the frame,
; session, routing and fallback helpers. CpNetResidentBase is the start of
; the resident allocation; remote FCB and DMA ranges must end at or below it.
; SEARCH and the other BDOS disk functions require separate dispatch.
CpNetFileDispatch:
    LD A,C
    LD (CpNetFileFunction),A
    LD (CpNetFileFcb),DE
    PUSH BC
    PUSH DE
    PUSH IY
; HL = configuration table; resolve with A = the FCB drive byte (0 = default)
; and E = the requester's current drive, which the local BDOS may not know.
    CALL SniosBase+0x06
    LD DE,(CpNetFileFcb)
    LD A,(DE)
    LD E,A
    LD A,(CpNetCurrentDisk)
    LD D,A
    LD A,E
    LD E,D
    CALL CpNetResolveDisk
    OR A
    JP Z,CpNetFileLocal
    CP 1
    JP NZ,CpNetFileBadDrive
; Mapped: note the server disk and server for the descriptors below.
    LD A,B
    LD (CpNetFileBuildDesc+1),A
    LD A,C
    LD (CpNetSessionServer),A
    LD (CpNetFileReplyDesc+1),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JP Z,CpNetFileNotLoggedIn
; Calls that would write the server's disk are refused with H=02H (read-only
; disk): 19 delete, 21 write sequential, 22 make, 23 rename, 30 set file
; attributes, 34 write random, 40 write random with zero fill.
    LD A,(CpNetFileFunction)
    CP 19
    JP Z,CpNetFileReadOnly
    CP 21
    JP Z,CpNetFileReadOnly
    CP 22
    JP Z,CpNetFileReadOnly
    CP 23
    JP Z,CpNetFileReadOnly
    CP 30
    JP Z,CpNetFileReadOnly
    CP 34
    JP Z,CpNetFileReadOnly
    CP 40
    JP Z,CpNetFileReadOnly
; The reply rewrites the caller's 36-byte FCB; 20 (read sequential) and 33
; (read random) also fill the 128-byte DMA buffer, and 15 (open) sends 8
; password bytes from it. Each range must end at or below the resident base,
; else H=04H.
    LD HL,(CpNetFileFcb)
    LD BC,36
    CALL CpNetFileCheckSpan
    JP NZ,CpNetFileBadDrive
    LD A,(CpNetFileFunction)
    CP 15
    JR Z,CpNetFilePasswordSpan
    CP 20
    JR Z,CpNetFileDmaSpan
    CP 33
    JR NZ,CpNetFileBuild
CpNetFileDmaSpan:
    LD HL,(CpNetCurrentDma)
    LD BC,128
    CALL CpNetFileCheckSpan
    JP NZ,CpNetFileBadDrive
    JR CpNetFileBuild
CpNetFilePasswordSpan:
    LD HL,(CpNetCurrentDma)
    LD BC,8
    CALL CpNetFileCheckSpan
    JP NZ,CpNetFileBadDrive
CpNetFileBuild:
; Build descriptor: user, server disk, password pointer (= DMA). Reply
; descriptor: requester, server, function, FCB address, DMA address.
    LD A,(CpNetCurrentUser)
    LD (CpNetFileBuildDesc),A
    LD HL,(CpNetCurrentDma)
    LD (CpNetFileBuildDesc+2),HL
    LD (CpNetFileReplyDesc+5),HL
    LD HL,(CpNetFileFcb)
    LD (CpNetFileReplyDesc+3),HL
    LD A,(CpNetFileFunction)
    LD (CpNetFileReplyDesc+2),A
    CALL CpNetRequesterId
    LD (CpNetFileReplyDesc),A
    LD A,(CpNetSessionServer)
    LD B,A
    LD A,(CpNetFileFunction)
    LD C,A
    LD DE,(CpNetFileFcb)
    LD HL,CpNetSessionFrame
    LD IY,CpNetFileBuildDesc
    LD A,(CpNetSessionRequester)
    CALL CpNetBuildFcbRequest
    OR A
    JP NZ,CpNetFileBadDrive
; Exchange; a malformed reply stops the machine via BD0FH. Normal reply:
; A = L = the server's return code, H = 0.
    CALL CpNetSessionExchange
    LD HL,CpNetSessionFrame
    LD IY,CpNetFileReplyDesc
    CALL CpNetApplyFcbReply
    CP 0xFF
    JP Z,SniosBase+0x0F
    OR A
    JR NZ,CpNetFileExtended
    LD A,B
    LD L,A
    LD H,0
    JR CpNetFileReturn
CpNetFileExtended:
    LD H,C
    LD L,0xFF
    LD A,0xFF
    JR CpNetFileReturn
; Refusals: H = extended code, A = L = FFH.
CpNetFileReadOnly:
    LD H,2
    JR CpNetFileError
CpNetFileNotLoggedIn:
    LD H,0x0C
    JR CpNetFileError
CpNetFileBadDrive:
    LD H,4
CpNetFileError:
    LD L,0xFF
    LD A,0xFF
CpNetFileReturn:
    POP IY
    POP DE
    POP BC
    RET
; Local drive: restore the caller's registers and run the local BDOS.
CpNetFileLocal:
    POP IY
    POP DE
    POP BC
    JP CpNetLocalBdos

; HL=start, BC=length. Z means nonwrapping and ending <= resident base.
; Out: A=0 and Z when valid; A=FFH and NZ otherwise. Clobbers DE, HL.
CpNetFileCheckSpan:
    ADD HL,BC
    JR C,CpNetFileSpanInvalid
    LD DE,CpNetResidentBase
    OR A
    SBC HL,DE
    JR C,CpNetFileSpanValid
    JR Z,CpNetFileSpanValid
CpNetFileSpanInvalid:
    LD A,0xFF
    OR A
    RET
CpNetFileSpanValid:
    XOR A
    RET
; State of the current FCB call: function, FCB address, and the descriptors.
; Build (CpNetBuildFcbRequest): user, server disk, password pointer.
; Reply (CpNetApplyFcbReply): requester, server, function, FCB, DMA.
CpNetFileFunction: DB 0
CpNetFileFcb: DW 0
CpNetFileBuildDesc: DB 0,0
    DW 0
CpNetFileReplyDesc: DB 0,0,0
    DW 0,0
