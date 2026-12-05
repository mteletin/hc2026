; ===========================================================================
; cpnet.request-session.inc -- CP/NET login, logoff and drive-mask calls
;
; What it is:  CP/NET BDOS 64 (login) and 65 (logoff), and the drive-mask
;              functions BDOS 37 (reset drive) and 39 (free drive), which
;              split a logical-drive mask between the local BDOS and each
;              mapped server. It also holds the pieces every remote call
;              shares: the logged-in-servers bitmap, the requester ID lookup,
;              the one 261-byte message buffer, the SNIOS send/receive
;              exchange and the check of a session reply.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetLogin, CpNetLogoff, CpNetResetDrive, CpNetFreeDrive
;              (BDOS registers, see each); helpers CpNetRequesterId,
;              CpNetSessionLookup, CpNetSessionExchange, CpNetSessionReply,
;              CpNetSessionSuccess, CpNetSessionNotLoggedIn; data
;              CpNetSessionServer, CpNetSessionRequester, CpNetSessionFrame,
;              CpNetFreeDriveMasks. Calls the SNIOS at BD06H (configuration
;              table), BD09H (send), BD0CH (receive) and BD0FH (network
;              error; never returns).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-session.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground-only independent requester session operations. Include the frame
; builders/reply validator and the fallback dispatcher. The caller supplies a
; live SNIOS at BD00 and retains all state and buffers in its resident image.
; Transport or malformed replies fail-stop through the SNIOS error vector.
; ---------------------------------------------------------------------------
; CpNetLogin -- CP/NET BDOS 64. DE -> the server ID byte followed by the
; 8-byte password. A server already logged in succeeds without any traffic.
; Otherwise it sends LOGIN and marks the server logged in on a zero return
; code. Out: A=0, HL=0 on success; on failure A=FFH, L=FFH and H = the
; extended error, or 0 for a plain refusal such as a wrong password.
CpNetLogin:
    LD (CpNetSessionParameter),DE
    LD A,(DE)
    LD (CpNetSessionServer),A
; Is this server's bit already set in the logged-in bitmap?
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JP NZ,CpNetSessionSuccess
; A = our requester ID; build LOGIN in the shared buffer and exchange it.
    CALL CpNetRequesterId
    LD DE,(CpNetSessionParameter)
    LD HL,CpNetSessionFrame
    CALL CpNetBuildLogin
    CALL CpNetSessionExchange
; The reply must answer function 64 from this server; on error return as is.
    LD D,64
    CALL CpNetSessionReply
    OR A
    RET NZ
; Set the server's bit (look it up again: the exchange clobbered HL and B).
    LD A,(CpNetSessionServer)
    CALL CpNetSessionLookup
    LD A,(HL)
    OR B
    LD (HL),A
    JP CpNetSessionSuccess

; ---------------------------------------------------------------------------
; CpNetLogoff -- CP/NET BDOS 65. E = server ID. Not logged in: A=FFH, L=FFH,
; H=0CH, nothing sent. Otherwise it sends LOGOFF and clears the server's bit
; on success. Results as for CpNetLogin.
CpNetLogoff:
    LD A,E
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetSessionNotLoggedIn
    CALL CpNetRequesterId
    LD A,(CpNetSessionServer)
    LD E,A
    LD A,(CpNetSessionRequester)
    LD HL,CpNetSessionFrame
    CALL CpNetBuildLogoff
    CALL CpNetSessionExchange
    LD D,65
    CALL CpNetSessionReply
    OR A
    RET NZ
; Clear the server's bit (look it up again: the exchange clobbered HL and B).
    LD A,(CpNetSessionServer)
    CALL CpNetSessionLookup
    LD A,B
    CPL
    AND (HL)
    LD (HL),A
; Shared BDOS-style exits. Success: A=0, HL=0. Not logged in to that server:
; A=FFH, L=FFH, H=0CH (the house server also answers 0CH to a requester that
; is not logged in).
CpNetSessionSuccess:
    XOR A
    LD HL,0
    RET
CpNetSessionNotLoggedIn:
    LD H,0x0C
    LD L,0xFF
    LD A,0xFF
    RET

; ---------------------------------------------------------------------------
; CpNetResetDrive -- BDOS 37, DE = logical-drive mask (bit 0 = A:).
; BDOS 37 resets the supplied logical-drive mask. Native BDOS sees only
; unmapped bits; each mapped drive is translated to its server's disk bit.
; Any logged-out mapping or unsuccessful response makes the result FF.
; Out: A = L = 0 if every part succeeded, else FFH; H = 0. A nonempty mask
; also ends any directory search in progress. Each mapped drive costs one
; RESET DRIVE exchange; the local BDOS gets one call with the unmapped bits.
CpNetResetDrive:
    LD (CpNetResetDriveRemaining),DE
    LD HL,0
    LD (CpNetResetDriveLocal),HL
    XOR A
    LD (CpNetResetDriveIndex),A
    LD (CpNetResetDriveFailed),A
    LD A,D
    OR E
    JR Z,CpNetResetDriveLoop
    LD A,2
    LD (CpNetSearchState),A
; Walk the 16 drive bits, A: first; the bit shifted out is in carry.
CpNetResetDriveLoop:
    LD HL,(CpNetResetDriveRemaining)
    SRL H
    RR L
    LD (CpNetResetDriveRemaining),HL
    JP NC,CpNetResetDriveNext
; Resolve logical drive index+1 (an explicit drive) through the SNIOS
; configuration table (BD06H returns its address in HL).
    CALL SniosBase+0x06
    LD A,(CpNetResetDriveIndex)
    INC A
    CALL CpNetResolveDisk
    OR A
    JR Z,CpNetResetDriveNative
    CP 1
    JR NZ,CpNetResetDriveFailure
    LD A,B
    LD (CpNetResetDriveServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetResetDriveFailure
; RESET DRIVE message: FMT 0, DID server, SID requester, FNC 37, SIZ 1,
; payload = the server-side drive mask (1 << server disk), low byte first.
    CALL CpNetRequesterId
    LD A,(CpNetResetDriveServerDisk)
    CALL CpNetDriveVectorMask
    LD HL,CpNetSessionFrame
    LD (HL),0
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD (HL),37
    INC HL
    LD (HL),1
    INC HL
    LD (HL),E
    INC HL
    LD (HL),D
    CALL CpNetSessionExchange
    LD D,37
    CALL CpNetSessionReply
    OR A
    JR NZ,CpNetResetDriveFailure
    JR CpNetResetDriveNext
; Unmapped drive: collect its bit for the single local BDOS 37 call.
CpNetResetDriveNative:
    LD A,(CpNetResetDriveIndex)
    CALL CpNetDriveVectorMask
    LD HL,(CpNetResetDriveLocal)
    LD A,E
    OR L
    LD L,A
    LD A,D
    OR H
    LD H,A
    LD (CpNetResetDriveLocal),HL
    JR CpNetResetDriveNext
CpNetResetDriveFailure:
    LD A,0xFF
    LD (CpNetResetDriveFailed),A
CpNetResetDriveNext:
    LD A,(CpNetResetDriveIndex)
    INC A
    LD (CpNetResetDriveIndex),A
    CP 16
    JP NZ,CpNetResetDriveLoop
; Local part: the local BDOS sees only the unmapped bits, never the bits of
; drives that are mapped to a server.
    LD DE,(CpNetResetDriveLocal)
    LD A,D
    OR E
    JR Z,CpNetResetDriveReturn
    LD C,37
    CALL CpNetCallLocalBdos
    OR A
    JR Z,CpNetResetDriveReturn
    LD A,0xFF
    LD (CpNetResetDriveFailed),A
CpNetResetDriveReturn:
    LD A,(CpNetResetDriveFailed)
    LD L,A
    LD H,0
    RET
; CpNetResetDrive loop state.
CpNetResetDriveRemaining: DW 0
CpNetResetDriveLocal: DW 0
CpNetResetDriveIndex: DB 0
CpNetResetDriveServerDisk: DB 0
CpNetResetDriveFailed: DB 0

; ---------------------------------------------------------------------------
; CpNetFreeDrive -- BDOS 39 (an MP/M and CP/NET function; the CP/M 2.2 BDOS
; has no function 39). DE = logical-drive mask.
; BDOS 39 accepts a logical-drive bit vector. Local and logged-out mappings
; are ignored; each selected logged-in remote mapping gets a server-drive
; bit vector. There is no error return, but uncertain transport still stops.
; Out: always A=0, HL=0. Each selected, logged-in mapped drive gets one FREE
; DRIVE message (FNC 39, SIZ 1, server-side drive mask); the reply's header is
; checked, its return code ignored. The local BDOS is not called.
CpNetFreeDrive:
    LD (CpNetFreeDriveRemaining),DE
    XOR A
    LD (CpNetFreeDriveIndex),A
CpNetFreeDriveLoop:
    LD HL,(CpNetFreeDriveRemaining)
    SRL H
    RR L
    LD (CpNetFreeDriveRemaining),HL
    JP NC,CpNetFreeDriveNext
    CALL SniosBase+0x06
    LD A,(CpNetFreeDriveIndex)
    INC A
    CALL CpNetResolveDisk
    CP 1
    JR NZ,CpNetFreeDriveNext
    LD A,B
    LD (CpNetFreeDriveServerDisk),A
    LD A,C
    LD (CpNetSessionServer),A
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetFreeDriveNext
    CALL CpNetRequesterId
    LD A,(CpNetFreeDriveServerDisk)
; DE = 1 << server disk, from the word table below.
    ADD A,A
    LD E,A
    LD D,0
    LD HL,CpNetFreeDriveMasks
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,CpNetSessionFrame
    LD (HL),0
    INC HL
    LD A,(CpNetSessionServer)
    LD (HL),A
    INC HL
    LD A,(CpNetSessionRequester)
    LD (HL),A
    INC HL
    LD (HL),39
    INC HL
    LD (HL),1
    INC HL
    LD (HL),E
    INC HL
    LD (HL),D
    CALL CpNetSessionExchange
    LD D,39
    CALL CpNetSessionReply
CpNetFreeDriveNext:
    LD A,(CpNetFreeDriveIndex)
    INC A
    LD (CpNetFreeDriveIndex),A
    CP 16
    JP NZ,CpNetFreeDriveLoop
    XOR A
    LD HL,0
    RET
CpNetFreeDriveRemaining: DW 0
CpNetFreeDriveIndex: DB 0
CpNetFreeDriveServerDisk: DB 0
; Word table: 1 << n for n = 0..15, the bit of drive n in a drive vector.
; CpNetDriveVectorMask (cpnet.request-select.inc) uses it too.
CpNetFreeDriveMasks:
    DW 1,2,4,8,16,32,64,128
    DW 256,512,1024,2048,4096,8192,16384,32768

; CpNetRequesterId -- A = this node's requester ID, byte 1 of the SNIOS
; configuration table (via BD06H); also saved in CpNetSessionRequester.
; Clobbers HL.
CpNetRequesterId:
    CALL SniosBase+0x06
    INC HL
    LD A,(HL)
    LD (CpNetSessionRequester),A
    RET

; CpNetSessionLookup -- find a server's bit in CpNetSessionLogins, a 256-bit
; map with one bit per server ID: byte = ID / 8, bit = ID mod 8. Callers test
; (HL) AND B. C = the server ID on return.
; A=server ID -> HL=bitmap byte, B=mask. AF, BC, DE, HL clobbered.
CpNetSessionLookup:
    LD C,A
    AND 7
    LD E,A
    LD D,0
    LD HL,CpNetSessionMasks
    ADD HL,DE
    LD B,(HL)
    LD A,C
    RRCA
    RRCA
    RRCA
    AND 0x1F
    LD E,A
    LD D,0
    LD HL,CpNetSessionLogins
    ADD HL,DE
    RET

; CpNetSessionExchange -- SNIOS send (+9) of CpNetSessionFrame, then SNIOS
; receive (+0CH) of the reply into the same buffer. A nonzero result from
; either jumps to the SNIOS network error entry (BD0FH), which stops the
; machine: an exchange whose outcome is unknown is never retried.
; SEND and RECEIVE use the same resident 261-byte buffer. Erase the sent
; request, including the login password, before accepting the response.
CpNetSessionExchange:
    LD BC,CpNetSessionFrame
    CALL SniosBase+0x09
    OR A
    JP NZ,SniosBase+0x0F
    LD HL,CpNetSessionFrame
    LD DE,CpNetSessionFrame+1
    LD BC,260
    LD (HL),0
    LDIR
    LD BC,CpNetSessionFrame
    CALL SniosBase+0x0C
    OR A
    JP NZ,SniosBase+0x0F
    RET

; CpNetSessionReply -- check the reply in CpNetSessionFrame against
; CpNetSessionRequester, CpNetSessionServer and the expected function in D
; (CpNetCheckSessionReply). A malformed reply stops via BD0FH. A zero return
; code gives A=0 (HL is left pointing into the frame). A nonzero return code
; gives A=FFH, L=FFH, H=0; an extended error A=FFH, L=FFH, H = its code.
; D=expected function. A=0 succeeds; A=FF with H=extended error on error.
CpNetSessionReply:
    LD HL,CpNetSessionFrame
    LD A,(CpNetSessionRequester)
    LD B,A
    LD A,(CpNetSessionServer)
    LD C,A
    CALL CpNetCheckSessionReply
    CP 0xFF
    JP Z,SniosBase+0x0F
    OR A
    JR NZ,CpNetSessionExtended
    LD A,(HL)
    OR A
    RET Z
    LD H,0
    LD L,0xFF
    LD A,0xFF
    RET
CpNetSessionExtended:
    LD H,(HL)
    LD L,0xFF
    LD A,0xFF
    RET

; Session state. CpNetSessionParameter: the BDOS 64 parameter address.
; CpNetSessionServer/Requester: node IDs for the current exchange.
; CpNetSessionMasks: 1 << n for n = 0..7. CpNetSessionLogins: one bit per
; server ID (0..255), set while logged in. CpNetSessionFrame: the one buffer
; for every request and reply: 5-byte header plus up to 256 payload bytes.
CpNetSessionParameter: DW 0
CpNetSessionServer: DB 0
CpNetSessionRequester: DB 0
CpNetSessionMasks: DB 1,2,4,8,16,32,64,128
CpNetSessionLogins: DEFS 32,0
CpNetSessionFrame: DEFS 261,0
