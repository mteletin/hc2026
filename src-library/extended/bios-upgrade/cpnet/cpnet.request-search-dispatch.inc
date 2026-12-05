; ===========================================================================
; cpnet.request-search-dispatch.inc -- BDOS 17/18 routing, local or remote
;
; What it is:  BDOS 17 (search for first) resolves the FCB's drive: a local
;              drive goes to the local BDOS, a mapped drive to its server.
;              BDOS 18 (search for next) must continue on the same side, so
;              the choice is kept in CpNetSearchState:
;                0 = the local BDOS owns the search;
;                1 = a remote search on CpNetSearchServer is active;
;                2 = no search (none left, an error, a warm boot, BDOS 13, or
;                    BDOS 37 with a nonempty mask).
;              In state 2, BDOS 18 answers FFH (no more entries) at once.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetSearchFirstDispatch (DE = FCB), CpNetSearchNextDispatch.
;              The entry goes to the DMA buffer (CpNetCurrentDma). Out: A = L
;              = directory code 0..3 or FFH, H = 0; a refusal gives A = L =
;              FFH and H = 04H bad drive or buffer, 0CH not logged in, or the
;              server's extended code. BC, DE, IY preserved. CpNetSearchState
;              is also set to 2 by BDOS 13 and 37 (cpnet.request-fallback.inc,
;              cpnet.request-session.inc) and by CpNetWarmBoot.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-search-dispatch.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground SEARCH FIRST/NEXT dispatch. A local search remains owned by the
; local BDOS; a remote search remains bound to its original server until it
; is exhausted or replaced. Include search, file-span and session helpers.
; ---------------------------------------------------------------------------
; CpNetSearchFirstDispatch -- BDOS 17. Any earlier search ends here.
CpNetSearchFirstDispatch:
    LD A,2
    LD (CpNetSearchState),A
    LD (CpNetFileFcb),DE
    PUSH BC
    PUSH DE
    PUSH IY
    CALL SniosBase+0x06
; Resolve the FCB drive byte (0 = default) against the requester's current
; drive, as for the file functions.
    LD DE,(CpNetFileFcb)
    LD A,(DE)
    LD E,A
    LD A,(CpNetCurrentDisk)
    LD D,A
    LD A,E
    LD E,D
    CALL CpNetResolveDisk
    OR A
    JP Z,CpNetSearchLocal
    CP 1
    JP NZ,CpNetSearchBadDrive
    LD A,B
    LD (CpNetSearchBuildDesc+1),A
    LD A,C
    LD (CpNetSearchServer),A
; The server must be logged in, and the FCB and the 128-byte DMA buffer must
; end at or below the resident base (the reply is copied into DMA).
    CALL CpNetSearchSessionCheck
    JP NZ,CpNetSearchNotLoggedIn
    LD HL,(CpNetFileFcb)
    LD BC,36
    CALL CpNetFileCheckSpan
    JP NZ,CpNetSearchBadDrive
    CALL CpNetSearchDmaCheck
    JP NZ,CpNetSearchBadDrive
; Descriptors: build (user, server disk) and reply (requester, server,
; function 17; the DMA address is filled in just before the reply is applied).
    LD A,(CpNetCurrentUser)
    LD (CpNetSearchBuildDesc),A
    CALL CpNetRequesterId
    LD (CpNetSearchReplyDesc),A
    LD A,(CpNetSearchServer)
    LD (CpNetSearchReplyDesc+1),A
    LD B,A
    LD A,17
    LD (CpNetSearchReplyDesc+2),A
    LD DE,(CpNetFileFcb)
    LD HL,CpNetSessionFrame
    LD IY,CpNetSearchBuildDesc
    LD A,(CpNetSessionRequester)
    CALL CpNetBuildSearchFirst
    OR A
    JP NZ,CpNetSearchBadDrive
    JR CpNetSearchExchange

; ---------------------------------------------------------------------------
; CpNetSearchNextDispatch -- BDOS 18: continue the search CpNetSearchState
; names: local BDOS (0), the same server (1), or none (FFH at once).
CpNetSearchNextDispatch:
    LD A,(CpNetSearchState)
    OR A
    JP Z,CpNetLocalBdos
    CP 1
    JR Z,CpNetSearchNextRemote
    LD A,0xFF
    LD L,A
    LD H,0
    RET
; Remote: the server must still be logged in and DMA still valid.
CpNetSearchNextRemote:
    PUSH BC
    PUSH DE
    PUSH IY
    CALL CpNetSearchSessionCheck
    JP NZ,CpNetSearchNotLoggedIn
    CALL CpNetSearchDmaCheck
    JP NZ,CpNetSearchBadDrive
    CALL CpNetRequesterId
    LD (CpNetSearchReplyDesc),A
    LD A,(CpNetSearchServer)
    LD (CpNetSearchReplyDesc+1),A
    LD B,A
    LD A,18
    LD (CpNetSearchReplyDesc+2),A
    LD A,(CpNetCurrentUser)
    LD C,A
    LD A,(CpNetSessionRequester)
    LD HL,CpNetSessionFrame
    CALL CpNetBuildSearchNext
    OR A
    JP NZ,CpNetSearchBadDrive
; Common tail: exchange, then apply the reply (malformed: stop via BD0FH).
CpNetSearchExchange:
    CALL CpNetSessionExchange
    LD HL,(CpNetCurrentDma)
    LD (CpNetSearchReplyDesc+3),HL
    LD HL,CpNetSessionFrame
    LD IY,CpNetSearchReplyDesc
    CALL CpNetApplySearchReply
    CP 0xFF
    JP Z,SniosBase+0x0F
    OR A
    JR NZ,CpNetSearchExtended
; A match keeps the remote search active (state 1); no match ends it.
    LD A,B
    CP 0xFF
    JR Z,CpNetSearchExhausted
    LD A,1
    LD (CpNetSearchState),A
    LD A,B
    LD L,A
    LD H,0
    JR CpNetSearchReturn
CpNetSearchExhausted:
    LD A,2
    LD (CpNetSearchState),A
    LD A,0xFF
    LD L,A
    LD H,0
    JR CpNetSearchReturn
; Errors end the search (state 2): H = extended code, A = L = FFH.
CpNetSearchExtended:
    LD H,C
    JR CpNetSearchError
CpNetSearchNotLoggedIn:
    LD H,0x0C
    JR CpNetSearchError
CpNetSearchBadDrive:
    LD H,4
CpNetSearchError:
    LD A,2
    LD (CpNetSearchState),A
    LD L,0xFF
    LD A,0xFF
CpNetSearchReturn:
    POP IY
    POP DE
    POP BC
    RET
; Local drive: the local BDOS owns this search (state 0).
CpNetSearchLocal:
    XOR A
    LD (CpNetSearchState),A
    POP IY
    POP DE
    POP BC
    JP CpNetLocalBdos
; CpNetSearchSessionCheck -- Z (A=0) when CpNetSearchServer is logged in,
; else NZ with A=FFH.
CpNetSearchSessionCheck:
    LD A,(CpNetSearchServer)
    CALL CpNetSessionLookup
    LD A,(HL)
    AND B
    JR Z,CpNetSearchSessionMissing
    XOR A
    RET
CpNetSearchSessionMissing:
    LD A,0xFF
    OR A
    RET
; CpNetSearchDmaCheck -- Z when the 128-byte DMA buffer ends at or below the
; resident base (CpNetFileCheckSpan).
CpNetSearchDmaCheck:
    LD HL,(CpNetCurrentDma)
    LD BC,128
    JP CpNetFileCheckSpan
; Search state (0/1/2 as in the header), the server a remote search is bound
; to, and the descriptors for CpNetBuildSearchFirst (user, server disk) and
; CpNetApplySearchReply (requester, server, function, DMA address).
CpNetSearchState: DB 0
CpNetSearchServer: DB 0
CpNetSearchBuildDesc: DB 0,0
CpNetSearchReplyDesc: DB 0,0,0
    DW 0
