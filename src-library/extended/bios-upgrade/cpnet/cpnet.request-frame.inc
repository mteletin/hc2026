; ===========================================================================
; cpnet.request-frame.inc -- build and check CP/NET session and FCB messages
;
; What it is:  pure buffer routines (no I/O, no state of their own) that build
;              the format-0 requests for LOGIN, LOGOFF and the FCB file
;              functions, and validate the format-1 replies before anything
;              is copied back to the caller. CP/NET 1.2 message layout:
;                +0 FMT  0 = request, 1 = reply
;                +1 DID  destination node ID
;                +2 SID  source node ID
;                +3 FNC  BDOS function number
;                +4 SIZ  payload length minus 1
;                +5      payload, SIZ+1 bytes
;              The extended-error reply this requester accepts is FNC 0,
;              SIZ 1, payload FFH then the error code; that is the form the
;              house server (src/Hc2000.App/Network/CpNetLogicalServer.cs)
;              sends.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2, inside the requester; no ORG of
;              its own (part of the relocatable NDOS image)
; Interface:   CpNetBuildLogin, CpNetBuildLogoff, CpNetCheckSessionReply,
;              CpNetBuildFcbRequest, CpNetApplyFcbReply (registers on each).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-frame.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independent CP/NET format-0 session request builders, from the CP/NET 1.2
; published message layouts. The caller supplies disjoint writable output and
; readable input, and must retain the output through SNIOS SEND.

; ---------------------------------------------------------------------------
; CpNetBuildLogin -- LOGIN (function 40H = 64): FMT 0, DID server, SID
; requester, FNC 40H, SIZ 7, then the 8-byte password. 13 bytes.
; A=requester ID, DE=server ID followed by eight password bytes,
; HL=13-byte output. Returns HL just after the frame; AF, BC, DE clobbered.
CpNetBuildLogin:
    LD C,A
    XOR A
    LD (HL),A
    INC HL
    LD A,(DE)
    INC DE
    LD (HL),A
    INC HL
    LD A,C
    LD (HL),A
    INC HL
    LD (HL),0x40
    INC HL
    LD (HL),7
    INC HL
    LD B,8
CpNetLoginPassword:
    LD A,(DE)
    INC DE
    LD (HL),A
    INC HL
    DJNZ CpNetLoginPassword
    RET

; ---------------------------------------------------------------------------
; CpNetBuildLogoff -- LOGOFF (function 41H = 65): FMT 0, DID server, SID
; requester, FNC 41H, SIZ 0, one zero byte. 6 bytes.
; A=requester ID, E=server ID, HL=6-byte output. Returns HL just after
; the frame; AF, BC clobbered. The LOGOFF payload is one ignored byte.
CpNetBuildLogoff:
    LD C,A
    XOR A
    LD (HL),A
    INC HL
    LD (HL),E
    INC HL
    LD A,C
    LD (HL),A
    INC HL
    LD (HL),0x41
    INC HL
    XOR A
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    RET

; ---------------------------------------------------------------------------
; CpNetCheckSessionReply -- for replies whose payload is just a return code.
; Normal:   FMT 1, DID = requester, SID = server, FNC = D, SIZ 0, code.
; Extended: FMT 1, DID = requester, SID = server, FNC 0, SIZ 1, FFH, code.
; HL=received frame in a readable buffer of at least seven bytes,
; B=requester ID, C=server ID, D=expected session function. Returns A=0
; and HL pointing to the normal return code, A=1 and HL pointing to the
; extended error code, or A=0xFF for a mismatched/malformed response.
; AF and HL are clobbered. A caller must fail-stop on malformed input.
CpNetCheckSessionReply:
    LD A,(HL)
    CP 1
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,(HL)
    CP B
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,(HL)
    CP C
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,(HL)
    CP D
    JR Z,CpNetReplyNormal
    OR A
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,(HL)
    CP 1
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,(HL)
    CP 0xFF
    JR NZ,CpNetReplyInvalid
    INC HL
    LD A,1
    RET
CpNetReplyNormal:
    INC HL
    LD A,(HL)
    OR A
    JR NZ,CpNetReplyInvalid
    INC HL
    XOR A
    RET
CpNetReplyInvalid:
    LD A,0xFF
    RET

; ---------------------------------------------------------------------------
; CpNetBuildFcbRequest -- FCB request: FMT 0, DID server, SID requester, FNC,
; SIZ, then the payload: user code, the FCB with its drive byte replaced by
; server disk + 1 (36 bytes), and for OPEN 8 password bytes (from the
; descriptor's pointer; the file dispatcher passes its DMA address) or for
; CLOSE 8 zero bytes. SIZ 24H (37 bytes), or 2CH (45 bytes) for OPEN/CLOSE.
; Functions accepted: 0FH open, 10H close, 14H read sequential, 21H read
; random, 23H compute file size, 24H set random record.
; A=requester ID, B=server ID, C=function, DE=36-byte local FCB,
; HL=disjoint writable output, IY=descriptor: user, server disk (0..15),
; password pointer (LE; eight readable bytes for OPEN). OPEN/CLOSE need
; 50 output bytes, other supported functions 42. FCB drive is rewritten
; only in the copy. A=0 returns HL after the frame; A=FF refuses before
; writing on an invalid function, user or disk. AF, BC, DE, HL clobbered.
CpNetBuildFcbRequest:
    PUSH AF
    LD A,(IY+0)
    CP 16
    JP NC,CpNetFcbBadInput
    LD A,(IY+1)
    CP 16
    JP NC,CpNetFcbBadInput
; Only the six functions this requester sends to a server are accepted.
    LD A,C
    CP 0x0F
    JR Z,CpNetFcbInputReady
    CP 0x10
    JR Z,CpNetFcbInputReady
    CP 0x14
    JR Z,CpNetFcbInputReady
    CP 0x21
    JR Z,CpNetFcbInputReady
    CP 0x23
    JR Z,CpNetFcbInputReady
    CP 0x24
    JP NZ,CpNetFcbBadInput
CpNetFcbInputReady:
    POP AF
    PUSH AF
; Header: FMT 0, DID = B, SID = the requester ID saved in AF, FNC = C.
    XOR A
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    POP AF
    LD (HL),A
    INC HL
    LD (HL),C
    INC HL
; SIZ: 2CH for OPEN and CLOSE, whose payload has 8 more bytes; else 24H.
    LD A,C
    PUSH AF
    CP 0x0F
    JR Z,CpNetFcbLong
    CP 0x10
    JR Z,CpNetFcbLong
    LD (HL),0x24
    JR CpNetFcbPayload
CpNetFcbLong:
    LD (HL),0x2C
CpNetFcbPayload:
; Payload: user, server disk + 1 in place of the FCB drive byte, then FCB
; bytes 1..35 unchanged. The caller's FCB itself is not modified.
    INC HL
    LD A,(IY+0)
    LD (HL),A
    INC HL
    LD A,(IY+1)
    INC A
    LD (HL),A
    INC HL
    INC DE
    EX DE,HL
    LD BC,35
    LDIR
    EX DE,HL
; Tail: OPEN appends the password, CLOSE 8 zero bytes, the others nothing.
    POP AF
    CP 0x0F
    JR Z,CpNetFcbPassword
    CP 0x10
    JR Z,CpNetFcbUnused
    XOR A
    RET
CpNetFcbPassword:
    PUSH HL
    LD L,(IY+2)
    LD H,(IY+3)
    POP DE
    LD BC,8
    LDIR
    EX DE,HL
    XOR A
    RET
CpNetFcbUnused:
    XOR A
    LD B,8
CpNetFcbZeroLoop:
    LD (HL),A
    INC HL
    DJNZ CpNetFcbZeroLoop
    RET
CpNetFcbBadInput:
    POP AF
    LD A,0xFF
    RET

; ---------------------------------------------------------------------------
; CpNetApplyFcbReply -- reply layout: FMT 1, DID = requester, SID = server,
; FNC = function, SIZ, then the return code and the 36-byte FCB; reads add
; 128 data bytes. SIZ must be 24H (37 bytes), or A4H (165 bytes) for READ
; SEQUENTIAL and READ RANDOM. The descriptor in IY:
;   +0 requester, +1 server, +2 function, +3 FCB address, +5 DMA address.
; HL=received frame in a disjoint buffer of at least 170 readable bytes;
; IY=descriptor: requester ID, server ID, expected function, local FCB
; address (LE), DMA address (LE). Caller supplies writable FCB/DMA destinations
; disjoint from the descriptor and response; the destinations may overlap.
; Caller keeps the descriptor and received frame stable. Valid
; response copies the server FCB except drive, preserving the local drive;
; read data reaches DMA only on return code zero. A=0 returns B=BDOS code,
; A=1 returns C=extended error without destination writes, and A=FF refuses
; a malformed or mismatched reply without writes. AF, BC, DE, HL clobbered.
CpNetApplyFcbReply:
    LD A,(IY+2)
    CP 0x0F
    JR Z,CpNetApplyFunctionReady
    CP 0x10
    JR Z,CpNetApplyFunctionReady
    CP 0x14
    JR Z,CpNetApplyFunctionReady
    CP 0x21
    JR Z,CpNetApplyFunctionReady
    CP 0x23
    JR Z,CpNetApplyFunctionReady
    CP 0x24
    JP NZ,CpNetApplyInvalid
CpNetApplyFunctionReady:
; FMT 1, DID = our ID, SID = the server; FNC 0 means an extended error.
    LD A,(HL)
    CP 1
    JP NZ,CpNetApplyInvalid
    INC HL
    LD A,(IY+0)
    CP (HL)
    JP NZ,CpNetApplyInvalid
    INC HL
    LD A,(IY+1)
    CP (HL)
    JP NZ,CpNetApplyInvalid
    INC HL
    LD A,(HL)
    OR A
    JR Z,CpNetApplyExtended
    CP (IY+2)
    JP NZ,CpNetApplyInvalid
; The payload size must match the function exactly.
    LD A,(IY+2)
    CP 0x0F
    JR Z,CpNetApplyShort
    CP 0x10
    JR Z,CpNetApplyShort
    CP 0x23
    JR Z,CpNetApplyShort
    CP 0x24
    JR Z,CpNetApplyShort
    CP 0x14
    JR Z,CpNetApplyRead
    CP 0x21
    JP NZ,CpNetApplyInvalid
CpNetApplyRead:
    INC HL
    LD A,(HL)
    CP 0xA4
    JP NZ,CpNetApplyInvalid
    JR CpNetApplyCopy
CpNetApplyShort:
    INC HL
    LD A,(HL)
    CP 0x24
    JP NZ,CpNetApplyInvalid
; Keep the return code, skip the server's drive byte, and copy FCB bytes
; 1..35 over the caller's FCB, whose own drive byte stays.
CpNetApplyCopy:
    INC HL
    LD A,(HL)
    PUSH AF
    INC HL
    INC HL
    LD E,(IY+3)
    LD D,(IY+4)
    INC DE
    LD BC,35
    LDIR
    POP AF
; Data goes to DMA only for a read whose return code is zero.
    PUSH AF
    OR A
    JR NZ,CpNetApplyDone
    LD A,(IY+2)
    CP 0x14
    JR Z,CpNetApplyDma
    CP 0x21
    JR NZ,CpNetApplyDone
CpNetApplyDma:
    LD E,(IY+5)
    LD D,(IY+6)
    LD BC,128
    LDIR
CpNetApplyDone:
    POP AF
    LD B,A
    XOR A
    RET
; Extended error: SIZ 1, payload FFH, then the code, returned in C.
CpNetApplyExtended:
    INC HL
    LD A,(HL)
    CP 1
    JR NZ,CpNetApplyInvalid
    INC HL
    LD A,(HL)
    CP 0xFF
    JR NZ,CpNetApplyInvalid
    INC HL
    LD C,(HL)
    LD A,1
    RET
CpNetApplyInvalid:
    LD A,0xFF
    RET
