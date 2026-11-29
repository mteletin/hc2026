; ===========================================================================
; cpnet.request-search.inc -- build and check CP/NET SEARCH FIRST/NEXT
;
; What it is:  pure buffer routines for the BDOS 17 (search for first) and 18
;              (search for next) messages and their replies. Where CP/M puts
;              a whole 128-byte directory record at the DMA address and
;              returns the matching entry's index 0..3, the server returns
;              just that 32-byte entry and its index; only that one slot of
;              the DMA buffer is written. Message layout: see
;              cpnet.request-frame.inc.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2, inside the requester; no ORG of
;              its own (part of the relocatable NDOS image)
; Interface:   CpNetBuildSearchFirst, CpNetBuildSearchNext,
;              CpNetApplySearchReply (registers on each).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-search.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independent CP/NET 1.2 SEARCH request/reply helpers. Output, input,
; descriptor and call stack must be disjoint and readable/writable as used.

; ---------------------------------------------------------------------------
; CpNetBuildSearchFirst -- FMT 0, DID B, SID A, FNC 11H, SIZ 25H (38 bytes):
; server disk, user, then the FCB with its drive byte replaced by server
; disk + 1 (36 bytes). 43 bytes in all.
; A=requester, B=server, DE=36-byte local FCB, HL=43-byte output,
; IY=descriptor (user 0..15, server disk 0..15). A=0, HL=output end;
; A=FF refuses invalid descriptor before writing. AF, BC, DE, HL clobbered.
CpNetBuildSearchFirst:
    PUSH AF
    LD A,(IY+0)
    CP 16
    JP NC,CpNetSearchFirstBad
    LD A,(IY+1)
    CP 16
    JP NC,CpNetSearchFirstBad
    POP AF
    PUSH AF
    XOR A
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    POP AF
    LD (HL),A
    INC HL
    LD (HL),0x11
    INC HL
    LD (HL),0x25
    INC HL
    LD A,(IY+1)
    LD (HL),A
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
    XOR A
    RET
CpNetSearchFirstBad:
    POP AF
    LD A,0xFF
    RET

; ---------------------------------------------------------------------------
; CpNetBuildSearchNext -- FMT 0, DID B, SID A, FNC 12H, SIZ 1, payload 0 and
; the user code. The server continues the search it holds for this requester.
; A=requester, B=server, C=user 0..15, HL=seven-byte output. A=0, HL=end;
; A=FF refuses invalid user before writing. AF, HL clobbered.
CpNetBuildSearchNext:
    PUSH AF
    LD A,C
    CP 16
    JR NC,CpNetSearchNextBad
    POP AF
    PUSH AF
    XOR A
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    POP AF
    LD (HL),A
    INC HL
    LD (HL),0x12
    INC HL
    LD (HL),1
    INC HL
    XOR A
    LD (HL),A
    INC HL
    LD (HL),C
    INC HL
    RET
CpNetSearchNextBad:
    POP AF
    LD A,0xFF
    RET

; ---------------------------------------------------------------------------
; CpNetApplySearchReply -- reply: FMT 1, DID = requester, SID = server, FNC
; 11H or 12H, SIZ 20H (33 bytes): the directory code, then the 32-byte
; directory entry. Code FFH = no (more) matches; 0..3 = the entry's slot.
; HL=received frame in a disjoint buffer of at least 38 bytes; IY points to
; requester, server, expected function (11 or 12), DMA address LE. Caller
; provides a nonwrapping 128-byte DMA disjoint from frame, stack, descriptor
; and code. A=0 returns B=directory code (0..3 or FF); on success the entry
; is copied to its 32-byte slot, on no match DMA is untouched. A=1 returns
; extended error in C; A=FF rejects malformed input. AF, BC, DE, HL clobbered.
CpNetApplySearchReply:
    LD A,(IY+2)
    CP 0x11
    JR Z,CpNetSearchReplyFunctionReady
    CP 0x12
    JP NZ,CpNetSearchReplyInvalid
CpNetSearchReplyFunctionReady:
    LD A,(HL)
    CP 1
    JP NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(IY+0)
    CP (HL)
    JP NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(IY+1)
    CP (HL)
    JP NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(HL)
    OR A
    JR Z,CpNetSearchReplyExtended
    CP (IY+2)
    JP NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(HL)
    CP 0x20
    JP NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(HL)
    CP 0xFF
    JR Z,CpNetSearchReplyNoMatch
    CP 4
    JP NC,CpNetSearchReplyInvalid
; Copy the entry to DMA + code * 32, the slot a CP/M program reads it from.
    PUSH AF
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD C,A
    LD B,0
    LD E,(IY+3)
    LD D,(IY+4)
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    INC HL
    LD BC,32
    LDIR
    POP AF
    LD B,A
    XOR A
    RET
CpNetSearchReplyNoMatch:
    LD B,A
    XOR A
    RET
; Extended error: SIZ 1, payload FFH, then the code, returned in C.
CpNetSearchReplyExtended:
    INC HL
    LD A,(HL)
    CP 1
    JR NZ,CpNetSearchReplyInvalid
    INC HL
    LD A,(HL)
    CP 0xFF
    JR NZ,CpNetSearchReplyInvalid
    INC HL
    LD C,(HL)
    LD A,1
    RET
CpNetSearchReplyInvalid:
    LD A,0xFF
    RET
