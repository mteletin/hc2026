; ===========================================================================
; cpnet.request-select.inc -- drive selection and per-drive information
;
; What it is:  the BDOS functions that name a drive rather than a file:
;              14 select disk, 28 write-protect disk, 27 get allocation
;              vector address, 31 get disk parameter block address, 24 return
;              login vector and 29 get R/O vector. For a drive mapped to a
;              server each one asks that server; the two vectors merge the
;              local BDOS's bits for unmapped drives with the servers' bits
;              for mapped ones.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetSelectDisk, CpNetWriteProtectDisk, CpNetGetDiskParameters,
;              CpNetGetDriveVector (BDOS registers, see each);
;              CpNetDriveVectorMask. Message layout: cpnet.request-frame.inc.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-select.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; ---------------------------------------------------------------------------
; CpNetSelectDisk -- BDOS 14, E = drive (0 = A:). Out: A=0 (HL=0 for a mapped
; drive, the local BDOS's result for a local one); A=FFH, L=FFH, H = the
; error otherwise (0CH when the server is not logged in). BC, DE preserved.
; BDOS 14 for the independently authored requester. The SNIOS table contains
; the logical mapping; CpNetResolveDisk, session exchange and session reply
; helpers must be included. The caller is the foreground BDOS dispatcher.
; An unmapped local selection falls through to the captured local BDOS.
; A mapped selection becomes current only after a successful server reply.
CpNetSelectDisk:
; A drive number above P: is refused at once (A=FFH, HL=00FFH).
    LD A,E
    CP 16
    JR NC,CpNetSelectBadDrive
    LD (CpNetSelectedDisk),A
    PUSH BC
    PUSH DE
; Resolve logical drive E+1 (an explicit drive) through the SNIOS table.
    CALL SniosBase+0x06
    LD A,(CpNetSelectedDisk)
    INC A
    CALL CpNetResolveDisk
    OR A
    JR Z,CpNetSelectLocal
    CP 1
    JR NZ,CpNetSelectInvalid
    LD A,B
    LD (CpNetSelectedServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetSelectInvalid
; SELECT DISK message: FMT 0, DID server, SID requester, FNC 14, SIZ 0,
; payload = the server disk.
    CALL CpNetRequesterId
    LD HL,CpNetSessionFrame
    XOR A
    LD (HL),A
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD (HL),14
    INC HL
    LD (HL),0
    INC HL
    LD A,(CpNetSelectedServerDisk)
    LD (HL),A
    CALL CpNetSessionExchange
    LD D,14
    CALL CpNetSessionReply
    OR A
    JR NZ,CpNetSelectReturn
; Only a successful reply makes the drive current (and updates 0004H); on an
; error the previous drive stays current.
    LD A,(CpNetSelectedDisk)
    LD (CpNetCurrentDisk),A
    CALL CpNetSyncPackedDriveUser
    XOR A
    LD HL,0
CpNetSelectReturn:
    POP DE
    POP BC
    RET
; Local drive: make it current here, then let the local BDOS select it too.
CpNetSelectLocal:
    LD A,(CpNetSelectedDisk)
    LD (CpNetCurrentDisk),A
    CALL CpNetSyncPackedDriveUser
    POP DE
    POP BC
    JP CpNetLocalBdos
; Mapped to a server that is not logged in: H=0CH.
CpNetSelectInvalid:
    POP DE
    POP BC
    JP CpNetSessionNotLoggedIn
CpNetSelectBadDrive:
    LD HL,0x00FF
    LD A,0xFF
    RET
; BDOS 14 scratch: the requested logical drive and its server disk.
CpNetSelectedDisk: DB 0
CpNetSelectedServerDisk: DB 0

; BDOS 28 has no error return. Do not write-protect a native disk when the
; current logical drive maps to a server; forward the mapped server drive.
; CpNetWriteProtectDisk -- BDOS 28 for the requester's current drive. Local:
; the local BDOS does it. Mapped and logged in: one WRITE PROTECT DISK
; message, reply checked, return code ignored. Out for a mapped drive, even
; one not logged in: A=0, HL=0. BC, DE preserved.
CpNetWriteProtectDisk:
    PUSH BC
    PUSH DE
    PUSH HL
    CALL SniosBase+0x06
    LD A,(CpNetCurrentDisk)
    INC A
    CALL CpNetResolveDisk
    OR A
    JR Z,CpNetProtectLocal
    CP 1
    JR NZ,CpNetProtectReturn
    LD A,B
    LD (CpNetDiskParametersServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetProtectReturn
    CALL CpNetRequesterId
; Message: FMT 0, DID server, SID requester, FNC 28, SIZ 0, payload = the
; server disk.
    LD HL,CpNetSessionFrame
    LD (HL),0
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD (HL),28
    INC HL
    LD (HL),0
    INC HL
    LD A,(CpNetDiskParametersServerDisk)
    LD (HL),A
    CALL CpNetSessionExchange
    LD D,28
    CALL CpNetSessionReply
CpNetProtectReturn:
    POP HL
    POP DE
    POP BC
    XOR A
    LD HL,0
    RET
CpNetProtectLocal:
    POP HL
    POP DE
    POP BC
    JP CpNetLocalBdos

; BDOS 27 and 31 return the current disk's allocation vector or DPB. A
; remote result resides in the shared response buffer until the next exchange.
; The local path preserves the caller's registers for the native BDOS.
; Out for a mapped drive: HL = address of the data inside CpNetSessionFrame
; (its payload, at +5), A = L: a 256-byte allocation vector for 27, a 16-byte
; DPB for 31 (SIZ 0FH; the CP/M 2.2 DPB uses 15 of them). Not logged in, or
; an extended error from the server: A=FFH, HL=FFFFH. BC, DE preserved.
CpNetGetDiskParameters:
    LD A,C
    LD (CpNetDiskInfoFunction),A
    PUSH BC
    PUSH DE
    PUSH HL
    CALL SniosBase+0x06
    LD A,(CpNetCurrentDisk)
    INC A
    CALL CpNetResolveDisk
    OR A
    JP Z,CpNetDiskParametersLocal
    CP 1
    JP NZ,CpNetDiskParametersInvalid
    LD A,B
    LD (CpNetDiskParametersServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JP Z,CpNetDiskParametersInvalid
    CALL CpNetRequesterId
; Request: FMT 0, DID server, SID requester, FNC 27 or 31, SIZ 0, payload =
; the server disk.
    LD HL,CpNetSessionFrame
    LD (HL),0
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD A,(CpNetDiskInfoFunction)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD A,(CpNetDiskParametersServerDisk)
    LD (HL),A
    CALL CpNetSessionExchange
; The reply carries data, so it is checked here rather than by
; CpNetSessionReply: FMT 1, DID = us, SID = the server, then either FNC = the
; function or an extended error (FNC 0, SIZ 1, FFH). Anything else stops the
; machine via BD0FH.
    LD HL,CpNetSessionFrame
    LD A,(HL)
    CP 1
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetSessionRequester)
    CP (HL)
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetSessionServer)
    CP (HL)
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetDiskInfoFunction)
    CP (HL)
    JR Z,CpNetDiskParametersNormal
    LD A,(HL)
    OR A
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(HL)
    CP 1
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(HL)
    CP 0xFF
    JP NZ,SniosBase+0x0F
CpNetDiskParametersInvalid:
    POP HL
    POP DE
    POP BC
    LD HL,0xFFFF
    LD A,0xFF
    RET
; Normal reply: SIZ must be exact, FFH (256 bytes) for 27 or 0FH (16 bytes)
; for 31.
CpNetDiskParametersNormal:
    INC HL
    LD A,(HL)
    LD B,A
    LD A,(CpNetDiskInfoFunction)
    CP 27
    LD A,15
    JR NZ,CpNetDiskInfoCheckSize
    LD A,0xFF
CpNetDiskInfoCheckSize:
    CP B
    JP NZ,SniosBase+0x0F
    POP HL
    POP DE
    POP BC
    LD HL,CpNetSessionFrame+5
    LD A,L
    RET
CpNetDiskParametersLocal:
    POP HL
    POP DE
    POP BC
    JP CpNetLocalBdos
; Scratch: the server disk (also used by BDOS 28) and the function, 27 or 31.
CpNetDiskParametersServerDisk: DB 0
CpNetDiskInfoFunction: DB 0

; BDOS 24/29 return logical-drive vectors. Keep the native bits only for
; unmapped drives, and translate the server's vector for each logged-in map.
; Out: HL = vector, A = L, B = H (the CP/M 2.2 BDOS convention). Each mapped,
; logged-in drive costs one request: FNC 24 or 29, SIZ 0, payload 0. The reply
; is the server's 2-byte vector; its server-disk bit becomes the logical
; drive's bit. A server's extended error leaves that drive's bit clear.
CpNetGetDriveVector:
    LD A,C
    LD (CpNetDriveVectorFunction),A
; Start from the local BDOS's vector.
    CALL CpNetCallLocalBdos
    LD (CpNetDriveVectorResult),HL
    XOR A
    LD (CpNetDriveVectorIndex),A
CpNetDriveVectorLoop:
    CALL SniosBase+0x06
    LD A,(CpNetDriveVectorIndex)
    INC A
    CALL CpNetResolveDisk
    CP 1
    JP NZ,CpNetDriveVectorNext
    LD A,B
    LD (CpNetDriveVectorServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
; A mapped drive's local bit means nothing here: clear it first.
    LD A,(CpNetDriveVectorIndex)
    CALL CpNetDriveVectorMask
    LD HL,(CpNetDriveVectorResult)
    LD A,E
    CPL
    AND L
    LD L,A
    LD A,D
    CPL
    AND H
    LD H,A
    LD (CpNetDriveVectorResult),HL
    LD A,(CpNetSessionServer)
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JP Z,CpNetDriveVectorNext
    CALL CpNetRequesterId
    LD HL,CpNetSessionFrame
    LD (HL),0
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD A,(CpNetDriveVectorFunction)
    LD (HL),A
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    CALL CpNetSessionExchange
; Check the reply as for BDOS 27/31; an extended error just skips the drive.
    LD HL,CpNetSessionFrame
    LD A,(HL)
    CP 1
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetSessionRequester)
    CP (HL)
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetSessionServer)
    CP (HL)
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(CpNetDriveVectorFunction)
    CP (HL)
    JR Z,CpNetDriveVectorNormal
    LD A,(HL)
    OR A
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(HL)
    CP 1
    JP NZ,SniosBase+0x0F
    INC HL
    LD A,(HL)
    CP 0xFF
    JP NZ,SniosBase+0x0F
    JR CpNetDriveVectorNext
; Normal reply: SIZ 1 (2 bytes), then the server's vector, low byte first.
CpNetDriveVectorNormal:
    INC HL
    LD A,(HL)
    CP 1
    JP NZ,SniosBase+0x0F
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
; If the server reports its disk, set the logical drive's bit.
    LD A,(CpNetDriveVectorServerDisk)
    CALL CpNetDriveVectorMask
    LD A,C
    AND E
    LD C,A
    LD A,B
    AND D
    OR C
    JR Z,CpNetDriveVectorNext
    LD A,(CpNetDriveVectorIndex)
    CALL CpNetDriveVectorMask
    LD HL,(CpNetDriveVectorResult)
    LD A,E
    OR L
    LD L,A
    LD A,D
    OR H
    LD H,A
    LD (CpNetDriveVectorResult),HL
CpNetDriveVectorNext:
    LD A,(CpNetDriveVectorIndex)
    INC A
    LD (CpNetDriveVectorIndex),A
    CP 16
    JP NZ,CpNetDriveVectorLoop
    LD HL,(CpNetDriveVectorResult)
    LD A,L
    LD B,H
    RET
; CpNetDriveVectorMask -- A = drive 0..15 -> DE = 1 << A (word table in
; cpnet.request-session.inc). Clobbers AF, HL.
CpNetDriveVectorMask:
    ADD A,A
    LD E,A
    LD D,0
    LD HL,CpNetFreeDriveMasks
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    RET
; BDOS 24/29 scratch: function, loop index, server disk, the vector so far.
CpNetDriveVectorFunction: DB 0
CpNetDriveVectorIndex: DB 0
CpNetDriveVectorServerDisk: DB 0
CpNetDriveVectorResult: DW 0
