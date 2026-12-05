; Resident payload assembled at HddCodeBase (hc2000-hdd-guest-ack-v1 ADR2 /
; ABI3). The installer lands it at HddCodeBase (standalone) or HddCodeBaseM
; (combined workstation, RC19 ruling v2) and relocates the self-references by
; the layout diff (-0x48 / -0x58; the new base is below 0x9000) for the
; second home; the HddRef labels below mark the words it must relocate.
; Not yet qualified with the genuine native successor receiver.
;
; Device protocol (emulator: src/Hc2000.Machine/Floppy/BlockDiskPort*.cs).
; The 16-byte descriptor at HddDescriptor: +0 = 2 (HDD form), +1 op, +2 unit
; (= CP/M drive 2..5, C:..F:), +3 0, +4 LBA (4; 512-byte sectors), +8 DMA
; (2), +10 0 (2), +12 media generation (4). Ops: 1 read, 2 write,
; 3 IDENTIFY (16-byte reply: sector count, generation, flags 0 absent /
; 1 read-only / 3 writable), 4 query the swap request (512-byte block),
; 5 ACK the swap request. Status: 0 done, 0x0D generation changed (other
; media now), 0x0E swap pending / not for this unit / cancelled, 0x01 unknown
; op (a profile without guest ACK), other values are errors.
;
; Jump table at 0x9000. Programs may use memory up to (0x0006)-1 = 0x9005,
; so the first two entries can be overwritten by a program; HddWarm and
; HddWarmResume rewrite them from HddVectors.
HddResidentStart:
    JP HddWarmResume
    JP HddFinalize
    JP HddBdos
    JP HddSwitch
    JP HddWarm
    DEFS HddCodeBase+0x40-$,0
HddCodeStart:
; HddFinalize (0x9003): one-time device handshake, called by HDDINIT before
; any hook exists. Query (op 4) unit 2 into HddQueryBlock: the reply must be
; the idle block (byte 0 = 1, the other 511 bytes 0). Then IDENTIFY units
; 2..5 and set HddReady. Out: A=0 ok, else the device status or 1.
; Leaves HddSelected=0 and the cache invalid. Clobbers A, BC, DE, HL.
HddFinalize:
    ; Require the new opt-in profile before exposing any vectors. Old HDD
    ; profiles return unknown command01; IDENTIFY alone is not this guard.
    CALL HddClearDescriptor
    LD A,4
    LD (HddDescriptor+1),A
    LD A,2
    LD (HddDescriptor+2),A
    LD HL,HddQueryBlock
    LD (HddDescriptor+8),HL
    CALL HddDoorbell
    OR A
    RET NZ
    LD A,(HddQueryBlock)
    CP 1
    JP NZ,HddIoRefused
    LD HL,HddQueryBlock+1
    LD BC,511
HddRequireIdle:
    LD A,(HL)
    OR A
    JP NZ,HddIoRefused
    INC HL
    DEC BC
    LD A,B
    OR C
    JR NZ,HddRequireIdle
    ; IDENTIFY C:..F: in turn (HddIdentifySelected works on HddSelected).
    LD A,2
    LD (HddSelected),A
HddIdentifyAll:
    CALL HddIdentifySelected
    OR A
    RET NZ
    LD A,(HddSelected)
    INC A
    LD (HddSelected),A
    CP 6
    JR NZ,HddIdentifyAll
    XOR A
    LD (HddSelected),A
    LD (HddCacheValid),A
    LD A,1
    LD (HddReady),A
    XOR A
    RET
; HddIdentifySelected: flush and invalidate the cache, IDENTIFY (op 3) unit
; HddSelected into HddCache, then keep the reply's generation (bytes 4..7)
; in HddGenerations and its flags (byte 8: bit 0 present, bit 1 writable)
; in HddDriveState, 4 bytes per unit. Out: A=0 ok, else the device status.
; Clobbers A, BC, DE, HL.
HddIdentifySelected:
    CALL HddFlush
    OR A
    RET NZ
    XOR A
    LD (HddCacheValid),A
    CALL HddClearDescriptor
    LD A,3
    LD (HddDescriptor+1),A
    LD A,(HddSelected)
    LD (HddDescriptor+2),A
    CALL HddDoorbell
    OR A
    RET NZ
    CALL HddCurrentGeneration
    EX DE,HL
    LD HL,HddCache+4
    LD BC,4
    LDIR
    LD A,(HddSelected)
    SUB 2
    ADD A,A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,HddDriveState
    ADD HL,DE
    LD A,(HddCache+8)
    LD (HL),A
    XOR A
    RET
; HddBdos (0x9006): the BDOS entry every program now calls (C = function,
; DE = argument). The file calls that can open, use or close an HDD file
; (15 open, 16 close, 20 read, 21 write, 22 make, 33 / 34 random read /
; write, 40 write with zero fill) pass through the census gate; all others
; jump straight to the original BDOS. Result: the original BDOS result, or
; A=0xFF, HL=0xFFFF when the gate refuses. Untracked functions reach BDOS
; with A changed (CP/M 2.2 BDOS takes no input in A).
HddBdos:
    ; No recursion/IRQ-driven BDOS work. Preserve original caller registers
    ; on forwarding, then preserve original return registers during accounting.
    LD A,(HddDepth)
    OR A
    JP NZ,HddGuestFailure
    ; CCP submit batch FCB at 0xC4AC is strictly floppy (drive A:),
    ; with only a 16-byte CCP stack (0xC49B..0xC4AB). Forward directly
    ; to HddOriginalBdos to prevent stack overflow into CCP code.
    LD A,D
    CP 0xC4
    JR NZ,HddCheckFunction
    LD A,E
    CP 0xAC
    JP Z,HddOriginalBdos
HddCheckFunction:
    LD A,C
    CP 15
    JR Z,HddTrackedCall
    CP 16
    JR Z,HddTrackedCall
    CP 20
    JR Z,HddTrackedCall
    CP 21
    JR Z,HddTrackedCall
    CP 22
    JR Z,HddTrackedCall
    CP 33
    JR Z,HddTrackedCall
    CP 34
    JR Z,HddTrackedCall
    CP 40
    JR Z,HddTrackedCall
    ; Combined chain: the stock BDOS entry on a stock BIOS, the tape resident
    ; BDOS stub when TAPEINIT ran first (dispatch.sites.inc pins 0x6003).
    LD HL,(HddPrevBdos)
    JP (HL)
HddTrackedCall:
    LD (HddTrackedSavedSP),SP
    LD SP,HddTrackedStackTop
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    LD A,1
    LD (HddDepth),A
    LD A,C
    LD (HddFunction),A
    LD (HddFcb),DE
    ; The supplied CCP load FCB is the one explicit high-memory exception.
    LD HL,0xC4CD
    OR A
    SBC HL,DE
    JR Z,HddFcbValid
    ; Otherwise require application/default-FCB RAM, not resident aliases.
    ; Accepted FCB addresses: exactly 0x005C (the default FCB), or
    ; 0x005D..0x8FDC, so all 36 FCB bytes lie below the resident.
    LD HL,0x005C
    OR A
    SBC HL,DE
    JP NC,HddCheckDefaultFcb
HddFcbBound:
    LD HL,0x8FDC  ; installer checks/patches to 0x3FDC in the combined lane
    OR A
    SBC HL,DE
    JP C,HddGateRefused
    JR HddFcbValid
HddCheckDefaultFcb:
    LD HL,0x005C
    OR A
    SBC HL,DE
    JP NZ,HddGateRefused
; Resolve the drive: FCB byte 0 is 0 for the default drive (ask BDOS 25,
; current disk, which is 0-based) or drive number + 1. Drives other than
; C:..F: are not tracked and go to BDOS unchanged.
HddFcbValid:
    ; Resolve the effective drive before checking HDD readiness or poisoned
    ; census. A zero FCB drive means the current CP/M drive.
    LD A,(DE)
    OR A
    JR NZ,HddExplicitDrive
    LD C,25
    CALL HddOriginalBdos
    INC A
HddExplicitDrive:
    DEC A
    CP 2
    JP C,HddGateUntracked
    CP 6
    JP NC,HddGateUntracked
    LD (HddCandidate+1),A
    ; Unknown HDD media is never usable, regardless of census state. When
    ; ready but poisoned, allow same-media work without changing the census.
    LD A,(HddReady)
    OR A
    JP Z,HddGateRefused
    LD A,(HddUnsafe)
    OR A
    JP NZ,HddUnsafeForward
    LD C,32
    LD E,0xFF
    CALL HddOriginalBdos
    LD (HddCandidate+2),A
    LD A,1
    LD (HddCandidate),A
    XOR A
    LD (HddCandidate+3),A
    LD (HddCandidate+17),A
    LD (HddCandidate+18),A
    LD (HddCandidate+19),A
    LD HL,(HddFcb)
    LD (HddCandidate+4),HL
    INC HL
    LD DE,HddCandidate+6
    LD B,11
HddCopyIdentity:
    LD A,(HL)
    AND 0x7F
    LD (DE),A
    INC HL
    INC DE
    DJNZ HddCopyIdentity
    ; Exactly sixteen slots for the resolved affected drive.
    ; IX = HddCensus + (drive-2)*320: H=(drive-2) gives *256, DE gives *64.
    LD A,(HddCandidate+1)
    SUB 2
    LD L,0
    LD H,A
    LD E,A
    LD D,0
    SLA E
    RL D
    SLA E
    RL D
    SLA E
    RL D
    SLA E
    RL D
    SLA E
    RL D
    SLA E
    RL D
    ADD HL,DE
    LD DE,HddCensus
    ADD HL,DE
    PUSH HL
    POP IX
    LD HL,0
    LD (HddFreeRecord),HL
    LD (HddMatchRecord),HL
    LD B,16
; Scan the drive's 16 records: remember the first free one and an exact
; match (same FCB address and all 20 bytes equal). The same FCB address with
; different contents, or another address with the same user and name,
; refuses the call.
HddFindRecord:
    LD A,(IX+0)
    OR A
    JR NZ,HddOccupiedRecord
    LD HL,(HddFreeRecord)
    LD A,H
    OR L
    JR NZ,HddNextRecord
    LD (HddFreeRecord),IX
    JR HddNextRecord
HddOccupiedRecord:
    ; Matching pointer with changed user/identity is never clearance.
    LD HL,(HddFcb)
    LD A,(IX+4)
    CP L
    JR NZ,HddOtherPointer
    LD A,(IX+5)
    CP H
    JR NZ,HddOtherPointer
    PUSH BC
    PUSH IX
    POP HL
    LD DE,HddCandidate
    LD B,20
HddCompareRecord:
    LD A,(DE)
    CP (HL)
    JP NZ,HddCompareRefused
    INC HL
    INC DE
    DJNZ HddCompareRecord
    POP BC
    LD (HddMatchRecord),IX
    JR HddNextRecord
HddCompareRefused:
    POP BC
    JP HddGateRefused
HddOtherPointer:
    ; Conservative alias rule: same drive/user/name at another address
    ; cannot create another handle whose later close could be ambiguous.
    LD A,(HddCandidate+2)
    CP (IX+2)
    JR NZ,HddNextRecord
    PUSH BC
    PUSH IX
    POP HL
    LD DE,6
    ADD HL,DE
    LD DE,HddCandidate+6
    LD B,11
HddCompareName:
    LD A,(DE)
    CP (HL)
    JR NZ,HddNameDifferent
    INC HL
    INC DE
    DJNZ HddCompareName
    POP BC
    JP HddGateRefused
HddNameDifferent:
    POP BC
HddNextRecord:
    LD DE,20
    ADD IX,DE
    DJNZ HddFindRecord
    ; Open / make (15, 22) need no existing match and a free record; every
    ; other tracked call needs the exact match (opened through this gate).
    LD A,(HddFunction)
    CP 15
    JR Z,HddGateOpen
    CP 22
    JR Z,HddGateOpen
    LD HL,(HddMatchRecord)
    LD A,H
    OR L
    JP Z,HddGateRefused
    JR HddGateForward
HddGateOpen:
    LD HL,(HddMatchRecord)
    LD A,H
    OR L
    JP NZ,HddGateRefused
    LD HL,(HddFreeRecord)
    LD A,H
    OR L
    JP Z,HddGateRefused
; Call BDOS with the caller's registers, then record only real successes.
HddGateForward:
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    CALL HddOriginalBdos
    ; BDOS success for OPEN/MAKE/CLOSE is 00..03, failure FF.
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    CP 4
    JR NC,HddGateFinish
    LD A,(HddFunction)
    CP 16
    JR Z,HddAccountClose
    CP 15
    JR Z,HddAccountOpen
    CP 22
    JR NZ,HddGateFinish
; Open / make succeeded: store the candidate in the free record.
HddAccountOpen:
    LD HL,HddCandidate
    LD DE,(HddFreeRecord)
    LD BC,20
    LDIR
    JR HddGateFinish
; Close succeeded: free the matching record.
HddAccountClose:
    LD HL,(HddMatchRecord)
    LD (HL),0
; Return BDOS's result registers on the caller's own stack.
HddGateFinish:
    XOR A
    LD (HddDepth),A
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(HddTrackedSavedSP)
    RET
HddUnsafeForward:
    ; HddDepth stays set through BDOS, exactly as in HddGateForward. Preserve
    ; the BDOS return values while releasing the private tracked stack.
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    CALL HddOriginalBdos
    PUSH AF
    XOR A
    LD (HddDepth),A
    POP AF
    LD SP,(HddTrackedSavedSP)
    RET
HddGateUntracked:
    ; Other owners remain usable when HDD is not ready, but the shared BDOS
    ; chain still needs the active-call guard until their call returns.
    JP HddUnsafeForward
HddGateRefused:
    XOR A
    LD (HddDepth),A
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(HddTrackedSavedSP)
; BDOS-style failure (A=0xFF, HL=0xFFFF); also used for a nested call and
; for HddSwitch's precondition refusals.
HddGuestFailure:
    LD A,0xFF
    LD HL,0xFFFF
    RET
; HddEof: CCP hook at 0xC406. The CCP calls it right after a .COM load read
; end of file, in place of its CALL 0xC166 (the step that returns to the
; original default disk). So FCB 0xC4CD and the default disk still describe
; the loaded file. If it came from C:..F:, close it through HddBdos so its
; census record is freed (the CCP never closes it), then continue into
; 0xC166. If the close fails, report the CCP's "BAD LOAD" (0xC471).
; Runs on the EOF stack (top HddEofStackTop); preserves all registers.
HddEof:
    ; CCP C406 successful EOF, BEFORE C166 rewrites the load FCB.
    LD (HddEofSavedSP),SP
    LD SP,HddEofStackTop
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    LD A,(0xC4CD)
    OR A
    JR NZ,HddEofExplicit
    LD C,25
    CALL HddOriginalBdos
    INC A
HddEofExplicit:
    DEC A
    CP 2
    JR C,HddEofChain
    CP 6
    JR NC,HddEofChain
    ; Save the 36-byte FCB, close, then put the FCB back as the CCP left it.
    LD HL,0xC4CD
    LD DE,HddControl+128
    LD BC,36
    LDIR
    LD C,16
    LD DE,0xC4CD
    CALL HddBdos
    PUSH AF
    LD HL,HddControl+128
    LD DE,0xC4CD
    LD BC,36
    LDIR
    POP AF
    CP 4
    JR NC,HddEofRefused
; Not an HDD file, or closed: continue with the original CCP routine.
HddEofChain:
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(HddEofSavedSP)
    JP 0xC166
; Close failed: drop our return into the CCP and take its BAD LOAD path.
HddEofRefused:
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    POP AF
    LD SP,(HddEofSavedSP)
    INC SP
    INC SP
    JP 0xC471
; BIOS hooks. HddSelected (set by HddSelect) decides: drives A: and B: (0, 1)
; go to the original BIOS routine; C:..F: are handled here.
;
; HddHome (BIOS HOME, vector 0xD319): flush a dirty sector, then track 0.
; Out: A = flush status (BDOS ignores it).
HddHome:
    LD A,(HddSelected)
    CP 2
    JP C,0xD52D
    CP 6
    JR NC,HddHomePrev
    CALL HddFlush
    OR A
    RET NZ
    LD HL,0
    LD (HddTrackValue),HL
    RET
HddHomePrev:
    LD HL,(HddPrevHome)
    JP (HL)
HddTrack:
    LD (HddTrackValue),BC
    LD A,(HddSelected)
    CP 6
    JR NC,HddTrackPrev
    CP 2
    RET NC
    JP 0xD52F
HddTrackPrev:
    LD HL,(HddPrevTrack)
    JP (HL)
HddSector:
    LD (HddSectorValue),BC
    LD A,(HddSelected)
    CP 6
    JR NC,HddSectorPrev
    CP 2
    RET NC
    JP 0xD534
HddSectorPrev:
    LD HL,(HddPrevSector)
    JP (HL)
HddSelect:
    LD A,C
    CP 2
    JR NC,HddSelectAffected
    LD (HddSelected),A
    LD HL,(HddPrevSelect)
    JP (HL)
HddSelectAffected:
    CP 6
    JR NC,HddSelectPass
    LD A,(HddReady)
    OR A
    JR Z,HddSelectRefused
    ; Ordinary SELECT never IDENTIFYs/adopts an external replacement.
    LD A,C
    LD (HddSelected),A
    SUB 2
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD DE,HddDriveState
    ADD HL,DE
    BIT 0,(HL)
    JR Z,HddSelectRefused
    ; HL = HddDph + (drive-2)*16.
    LD A,C
    SUB 2
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,HddDph
    ADD HL,DE
    RET
HddSelectRefused:
    LD HL,0
    RET
; Not a C-F volume: record the selection and pass it down the chain (the
; tape resident claims its letter, the M-v2 hook claims 12, stock refuses).
HddSelectPass:
    LD A,C
    LD (HddSelected),A
    LD HL,(HddPrevSelect)
    JP (HL)
HddRead:
    LD A,(HddSelected)
    CP 2
    JP C,0xD542
    CP 6
    JR NC,HddReadPrev
    LD A,1
    JR HddIo
HddReadPrev:
    LD HL,(HddPrevRead)
    JP (HL)
HddWrite:
    LD A,(HddSelected)
    CP 2
    JP C,0xD53E
    CP 6
    JR NC,HddWritePrev
    LD A,2
    JR HddIo
HddWritePrev:
    LD HL,(HddPrevWrite)
    JP (HL)
HddIo:
    LD (HddIoOp),A
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    LD A,I
    JP PE,HddIoIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
HddIoIff:
    PUSH AF
    DI
    CALL HddLogicalTransfer
    LD (HddControl+69),A
    POP AF
    JP PO,HddIoNoEi
    EI
HddIoNoEi:
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    LD A,(HddControl+69)
    RET
; HddLogicalTransfer: one 128-byte record between the BIOS DMA and drive
; HddSelected. The DMA is the original BIOS's variable at 0xD875 (SETDMA is
; not hooked). Out: A=0 ok, else nonzero. Clobbers A, BC, DE, HL.
HddLogicalTransfer:
    ; Validate before touching cache, including no OS/resident DMA alias.
    LD A,(HddReady)
    OR A
    JP Z,HddIoRefused
    ; Allowed DMA: the BDOS directory buffer HddDirectory, or 0x0080..0x8F80
    ; so all 128 bytes stay in the TPA below the resident.
    LD HL,(0xD875)
    LD (HddLogicalDma),HL
    LD DE,HddDirectory
    OR A
    SBC HL,DE
    JR Z,HddDmaValid
    LD HL,(HddLogicalDma)
    LD DE,0x0080
    OR A
    SBC HL,DE
    JP C,HddIoRefused
HddDmaBound:
    LD HL,0x8F80   ; upper DMA bound immediate: the workstation lane rewrites
                   ; it to 0x3F80 (map bottom HddTpaCeilingM 0x4000 - 0x80;
                   ; a 128-byte DMA buffer then ends below the map)
    LD DE,(HddLogicalDma)
    OR A
    SBC HL,DE
    JP C,HddIoRefused
HddDmaValid:
    ; CP/M address to device sector: 64 records per track, 4 per 512-byte
    ; sector, so LBA = track*16 + record/4. Track < 1024 and record < 64 keep
    ; it inside the drive's 16384 sectors (8 MiB).
    LD HL,(HddTrackValue)
    LD A,H
    CP 4
    JP NC,HddIoRefused
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,(HddSectorValue)
    LD A,D
    OR A
    JP NZ,HddIoRefused
    LD A,E
    CP 64
    JP NC,HddIoRefused
    SRL E
    SRL E
    ADD HL,DE
    LD (HddIoLba),HL
    ; HddSlice = HddCache + (record AND 3)*128: the record's place in the
    ; sector.
    LD A,(HddSectorValue)
    AND 3
    RRCA
    LD L,A
    AND 1
HddSliceBase:
    ADD A,0xA9
    LD H,A
    LD A,L
    AND 0x80
    LD L,A
    LD (HddSlice),HL
    ; The cached identity is drive/LBA/old generation. No refresh on 0D.
    ; A hit needs the same drive, the same LBA and an unchanged generation;
    ; HddGenerations changes only on IDENTIFY (install or a committed swap).
    LD A,(HddCacheValid)
    OR A
    JR Z,HddCacheMiss
    LD A,(HddSelected)
    LD HL,HddCacheDrive
    CP (HL)
    JR NZ,HddCacheMiss
    LD HL,(HddIoLba)
    LD DE,(HddCacheLba)
    OR A
    SBC HL,DE
    JR NZ,HddCacheMiss
    CALL HddCurrentGeneration
    LD DE,HddCacheGeneration
    LD B,4
HddCompareCacheGeneration:
    LD A,(DE)
    CP (HL)
    JR NZ,HddCacheMiss
    INC HL
    INC DE
    DJNZ HddCompareCacheGeneration
    JR HddCacheAvailable
; Miss: write back a dirty sector first, then read the wanted one (op 1).
; Writes read first too, so the sector's other three records are kept.
HddCacheMiss:
    CALL HddFlush
    OR A
    RET NZ
    XOR A
    LD (HddCacheValid),A
    CALL HddCurrentDescriptor
    LD A,1
    LD (HddDescriptor+1),A
    CALL HddDoorbell
    OR A
    RET NZ
    LD A,(HddSelected)
    LD (HddCacheDrive),A
    LD HL,(HddIoLba)
    LD (HddCacheLba),HL
    XOR A
    LD (HddCacheLba+2),A
    LD (HddCacheLba+3),A
    CALL HddCurrentGeneration
    LD DE,HddCacheGeneration
    LD BC,4
    LDIR
    LD A,1
    LD (HddCacheValid),A
; Read: copy the record from the cache to the DMA.
HddCacheAvailable:
    LD A,(HddIoOp)
    CP 2
    JR Z,HddWriteThrough
    LD HL,(HddSlice)
    LD DE,(HddLogicalDma)
    LD BC,128
    LDIR
    XOR A
    RET
; Write: copy the DMA into the cache, mark it dirty and write the sector now.
; If the device refuses, the sector stays dirty and HddFlush retries later.
HddWriteThrough:
    LD HL,(HddLogicalDma)
    LD DE,(HddSlice)
    LD BC,128
    LDIR
    LD A,1
    LD (HddCacheDirty),A
    JP HddFlush
; HddCurrentGeneration: HL = HddGenerations + (HddSelected-2)*4, the
; generation IDENTIFY last saw for the selected drive. Clobbers A, DE.
HddCurrentGeneration:
    LD A,(HddSelected)
    SUB 2
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,HddGenerations
    ADD HL,DE
    RET
; HddCurrentDescriptor: fresh descriptor for unit HddSelected, LBA HddIoLba
; (upper 16 bits 0), its current generation, DMA HddCache. The caller sets
; the op (+1). Clobbers A, BC, DE, HL.
HddCurrentDescriptor:
    CALL HddClearDescriptor
    LD A,(HddSelected)
    LD (HddDescriptor+2),A
    LD HL,(HddIoLba)
    LD (HddDescriptor+4),HL
    CALL HddCurrentGeneration
    LD DE,HddDescriptor+12
    LD BC,4
    LDIR
    RET
; HddClearDescriptor: zero the descriptor, mark it HDD form (+0 = 2) and
; point its DMA at HddCache. Clobbers A, BC, DE, HL.
HddClearDescriptor:
    XOR A
    LD HL,HddDescriptor
    LD DE,HddDescriptor+1
    LD BC,15
    LD (HL),A
    LDIR
    LD A,2
    LD (HddDescriptor),A
    LD HL,HddCache
    LD (HddDescriptor+8),HL
    RET
; HddFlush: if the cache is dirty, write it (op 2) to the drive, LBA and
; generation it was read from. Out: A=0 when clean or written, else the
; device status, and the cache stays dirty. Clobbers A, BC, DE, HL.
HddFlush:
    LD A,(HddCacheDirty)
    OR A
    RET Z
    ; Never retarget a failed write onto the current/new drive generation.
    CALL HddClearDescriptor
    LD A,2
    LD (HddDescriptor+1),A
    LD A,(HddCacheDrive)
    LD (HddDescriptor+2),A
    LD HL,HddCacheLba
    LD DE,HddDescriptor+4
    LD BC,4
    LDIR
    LD HL,HddCacheGeneration
    LD DE,HddDescriptor+12
    LD BC,4
    LDIR
    CALL HddDoorbell
    OR A
    RET NZ
    XOR A
    LD (HddCacheDirty),A
    RET
; HddDoorbell: hand HddDescriptor to the device and run it. OUT (C),A with
; B=0 puts the full 16-bit port (0x0081, 0x0083, 0x0089) on the bus, which
; this profile decodes; OUT (n),A would put A on the high address byte.
; Out: A = status read back from 0x0089 (0 = success). Clobbers BC.
HddDoorbell:
    LD BC,0x0081
    LD A,HddDescriptor & 0xFF
    OUT (C),A
    LD BC,0x0083
    LD A,HddDescriptor >> 8
    OUT (C),A
    LD BC,0x0089
    LD A,1
    OUT (C),A
    IN A,(C)
    RET
; Shared refusal result: A=1.
HddIoRefused:
    LD A,1
    RET
; HddVectors: private copy of the first two jump-table entries.
HddVectors:
    JP HddWarmResume
    JP HddFinalize
; HddWarm (0x900C, BIOS WBOOT vector): restore 0x9000-0x9005, flush the
; cache (if the device refuses, wait for a key with BIOS CONIN 0xD309 and
; try again; dirty data is never dropped), then check the census: an HDD
; file still open when the program ends marks the system unsafe for a swap.
; Continues into the original warm boot 0xD3C1, which reloads the CCP and
; BDOS and leaves through the patched JP at 0xD466 to HddWarmResume.
HddWarm:
    LD HL,HddVectors
    LD DE,HddCodeBase
    LD BC,6
    LDIR
    CALL HddFlush
    OR A
    JR Z,HddWarmFlushed
    ; Genuine console retry, not an auto-discard or nested BDOS call.
    CALL 0xD309
    JR HddWarm
HddWarmFlushed:
    ; Retiring TPA with outstanding handles cannot clear the census.
    LD HL,HddCensus
    LD DE,20
    LD B,64
HddWarmScan:
    LD A,(HL)
    OR A
    JR NZ,HddWarmUnsafe
    ADD HL,DE
    DJNZ HddWarmScan
    ; Combined chain: the stock warm target or the previous resident's warm hook.
    LD HL,(HddPrevWarm)
    JP (HL)
HddWarmUnsafe:
    LD A,1
    LD (HddUnsafe),A
    LD HL,(HddPrevWarm)
    JP (HL)
HddWarmResume:
    ; WBOOT reloads CCP/BDOS; restore only verified operands/opcodes.
    LD A,(0xC3F4)
    CP 0x11
    JR NZ,HddWarmRefused
    LD A,(0xC406)
    CP 0xCD
    JR NZ,HddWarmRefused
    LD HL,(0xC3F5)
    LD DE,0xBD00
    OR A
    SBC HL,DE
    JR NZ,HddWarmRefused
    LD HL,(0xC407)
    LD DE,0xC166
    OR A
    SBC HL,DE
    JR NZ,HddWarmRefused
    ; agy 0.1.221: reinstall the HddVectors warm block at the hdd home and
    ; point the CP/M entry at it. HddCodeBase reassembles to 0x9000 here and
    ; relocates to HddCodeBaseM (0x4800) on the combined workstation lane via
    ; the hdd.init reloc list; HddTpaCeiling (0x9000 = map bottom standalone)
    ; relocates to HddTpaCeilingM (0x4000): on the workstation the ceiling is
    ; the map bottom, not the code home.
    LD HL,HddVectors
    LD DE,HddCodeBase
    LD BC,6
    LDIR
    LD HL,HddTpaCeiling
    LD (0xC3F5),HL
    HddRefEof: LD HL,HddEof
    LD (0xC407),HL
    HddRefBdos: LD HL,HddCodeBase+6
    LD (0x0006),HL
    JP 0xBD00
HddWarmRefused:
    ; Do not enter an unguarded/reloaded CCP or drop retained state.
    DI
    HALT
    JR HddWarmRefused
; HddValidateRequested: the query reply in HddQueryBlock must be a pending
; request for HddSwitchPrimary. Block layout (BlockDiskPort.GuestAck.cs):
;   +0 1, +1 phase (1 requested, 2 held, 3 committed, 4 cancelled), +2 unit,
;   +3 0, +4 reset mask (2; 0x3C = C:..F:, or the one unit's bit), +6 0 (2),
;   +8 request id (8, nonzero), +16 host session nonce (16, nonzero),
;   +32 generations of C:, D:, E:, F: (4 each, 0 for units not in the mask),
;   +48..+511 zero. Out: A=0 valid (HddResetMask set), else A=1.
; Validate only a genuinely Requested wire block, including every reserved
; byte. The first48 bytes are later compared exactly; reserved464 must be0.
HddValidateRequested:
    LD A,(HddQueryBlock)
    CP 1
    JP NZ,HddIoRefused
    LD A,(HddQueryBlock+1)
    CP 1
    JP NZ,HddIoRefused
    LD A,(HddSwitchPrimary)
    LD HL,HddQueryBlock+2
    CP (HL)
    JP NZ,HddIoRefused
    LD A,(HddQueryBlock+3)
    OR A
    JP NZ,HddIoRefused
    LD HL,(HddQueryBlock+6)
    LD A,H
    OR L
    JP NZ,HddIoRefused
    LD HL,(HddQueryBlock+4)
    LD A,H
    OR A
    JP NZ,HddIoRefused
    LD A,L
    CP 0x3C
    JR Z,HddMaskValid
    LD A,(HddSwitchPrimary)
    LD B,A
    LD A,1
HddPrimaryBit:
    ADD A,A
    DJNZ HddPrimaryBit
    CP L
    JP NZ,HddIoRefused
HddMaskValid:
    LD (HddResetMask),HL
    LD HL,HddQueryBlock+8
    LD B,8
    CALL HddAnyNonzero
    OR A
    JP Z,HddIoRefused
    LD HL,HddQueryBlock+16
    LD B,16
    CALL HddAnyNonzero
    OR A
    JP Z,HddIoRefused
    ; Native correlation validates generation truth; reject any nonmask
    ; member even before considering a guest ACK.
    ; C = mask shifted right twice: bit 0 = C:, ..., bit 3 = F:.
    LD HL,HddQueryBlock+32
    LD A,(HddResetMask)
    RRCA
    RRCA
    LD C,A
    LD B,4
HddValidateVector:
    BIT 0,C
    JR NZ,HddVectorMember
    PUSH BC
    LD B,4
    CALL HddAnyNonzero
    POP BC
    OR A
    JP NZ,HddIoRefused
    JR HddVectorNext
HddVectorMember:
    LD DE,4
    ADD HL,DE
HddVectorNext:
    SRL C
    DJNZ HddValidateVector
HddValidateReserved:
    LD HL,HddQueryBlock+48
    LD BC,464
HddReservedLoop:
    LD A,(HL)
    OR A
    JP NZ,HddIoRefused
    INC HL
    DEC BC
    LD A,B
    OR C
    JR NZ,HddReservedLoop
    XOR A
    RET
; HddAnyNonzero: A = OR of the B bytes at HL (0 = all zero); HL ends past
; them. Clobbers B.
HddAnyNonzero:
    XOR A
HddAnyNonzeroLoop:
    OR (HL)
    INC HL
    DJNZ HddAnyNonzeroLoop
    RET
; HddRequireEmptyCensus: refuse (A=1) when any open census record is on a
; drive in HddResetMask, or names a drive outside C:..F:. Out: A=0 ok.
; Clobbers A, BC, DE, HL, IX.
HddRequireEmptyCensus:
    LD IX,HddCensus
    LD C,64
HddEmptyLoop:
    LD A,(IX+0)
    OR A
    JR Z,HddEmptyNext
    LD A,(IX+1)
    CP 2
    JP C,HddIoRefused
    CP 6
    JP NC,HddIoRefused
    LD B,A
    LD A,1
HddCensusBit:
    ADD A,A
    DJNZ HddCensusBit
    LD HL,HddResetMask
    AND (HL)
    JP NZ,HddIoRefused
HddEmptyNext:
    LD DE,20
    ADD IX,DE
    DEC C
    JR NZ,HddEmptyLoop
    XOR A
    RET
; HddQueryPrimary: query (op 4) unit HddSwitchPrimary into HddQueryBlock.
; Out: A = device status (0 = block written; 0x0E = the pending request
; is for another unit). Clobbers A, BC, DE, HL.
HddQueryPrimary:
    CALL HddClearDescriptor
    LD A,4
    LD (HddDescriptor+1),A
    LD A,(HddSwitchPrimary)
    LD (HddDescriptor+2),A
    LD HL,HddQueryBlock
    LD (HddDescriptor+8),HL
    JP HddDoorbell
; HddCompareChallenge: the first 48 bytes of HddQueryBlock must equal the
; saved challenge and the rest must be zero. Out: A=0 equal, else A=1.
HddCompareChallenge:
    LD HL,HddQueryBlock
    LD DE,HddChallenge
    LD B,48
HddChallengeLoop:
    LD A,(DE)
    CP (HL)
    JP NZ,HddIoRefused
    INC HL
    INC DE
    DJNZ HddChallengeLoop
    JP HddValidateReserved
; HddCheckStack: A=0 when the 0xA5 guard at the stack floor (0xB100) is
; intact, else A=1 (a stack went too deep).
HddCheckStack:
    LD A,(HddStack)
    CP 0xA5
    JP NZ,HddIoRefused
    XOR A
    RET
; End of the main code partition. The zeros up to 0xB500 are the data area
; (HDDINIT zeroes it again on install).
HddCodeEnd:
ASSERT HddCodeEnd <= HddCodeLimit
    DEFS HddSwitchStart-$,0
HddSwitch:
    CALL HddCheckStack
    OR A
    JP NZ,HddGuestFailure
    LD A,(HddDepth)
    OR A
    JP NZ,HddGuestFailure
    LD A,(HddUnsafe)
    OR A
    JP NZ,HddGuestFailure
    LD A,(HddReady)
    OR A
    JP Z,HddGuestFailure
    ; Private stack is separate from DMA; save caller SP/IFF exactly.
    PUSH BC
    PUSH DE
    PUSH IX
    PUSH IY
    LD A,I
    JP PE,HddSwitchIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
HddSwitchIff:
    PUSH AF
    DI
    LD (HddSavedSP),SP
    LD SP,HddStackTop
    ; Remember the selection; HddDepth=1 makes HddBdos refuse calls meanwhile
    ; (this code calls the original BDOS directly).
    LD A,(HddSelected)
    LD (HddPriorSelected),A
    LD A,1
    LD (HddDepth),A
    LD A,2
    LD (HddSwitchPrimary),A
; Find the unit with the pending request, starting at C:.
HddFindRequest:
    CALL HddQueryPrimary
    OR A
    JR Z,HddFoundRequest
    CP 0x0E
    JP NZ,HddSwitchFailed
    LD A,(HddSwitchPrimary)
    INC A
    LD (HddSwitchPrimary),A
    CP 6
    JR C,HddFindRequest
    JP HddSwitchFailed
HddFoundRequest:
    CALL HddValidateRequested
    OR A
    JP NZ,HddSwitchFailed
    CALL HddRequireEmptyCensus
    OR A
    JP NZ,HddSwitchFailed
    ; Keep the first 48 bytes as the challenge the device must still show
    ; after the reset.
    LD HL,HddQueryBlock
    LD DE,HddChallenge
    LD BC,48
    LDIR
    CALL HddFlush
    OR A
    JP NZ,HddSwitchFailed
    ; Real, normal guest BDOS37, not injected and not a files-closed bit.
    LD DE,(HddResetMask)
    LD C,37
    CALL HddOriginalBdos
    OR A
    JP NZ,HddSwitchFailed
    ; Interrupts off again after the BDOS call, and the guard rechecked.
    DI
    CALL HddCheckStack
    OR A
    JP NZ,HddSwitchUnknown
    CALL HddQueryPrimary
    OR A
    JP NZ,HddSwitchFailed
    CALL HddCompareChallenge
    OR A
    JP NZ,HddSwitchFailed
    ; No BDOS/file work between this final comparison and actual ACK OUT.
    ; ACK descriptor: same unit, DMA still HddQueryBlock (equal to the
    ; challenge), and the unit's generation as the request stated it
    ; (challenge +32 + 4*(unit-2)).
    LD A,(HddSwitchPrimary)
    SUB 2
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD DE,HddChallenge+32
    ADD HL,DE
    LD DE,HddDescriptor+12
    LD BC,4
    LDIR
    LD A,5
    LD (HddDescriptor+1),A
    CALL HddDoorbell
    ; Native holds BEFORE the next IN in HddDoorbell, through Finish.
    OR A
    JR Z,HddReadTerminal
    CP 0x0E
    JP NZ,HddSwitchUnknown
; Final phase: 3 committed or 4 cancelled. With +1 set back to 1 the block
; must equal the challenge, else the outcome is unknown.
HddReadTerminal:
    CALL HddQueryPrimary
    OR A
    JP NZ,HddSwitchUnknown
    LD A,(HddQueryBlock+1)
    CP 3
    JR Z,HddTerminalPhase
    CP 4
    JP NZ,HddSwitchUnknown
HddTerminalPhase:
    LD (HddSwitchResult),A
    LD A,1
    LD (HddQueryBlock+1),A
    CALL HddCompareChallenge
    OR A
    JP NZ,HddSwitchUnknown
    LD A,(HddSwitchResult)
    CP 4
    JR Z,HddSwitchFailed
    ; Commit alone permits cache invalidation and primary IDENTIFY.
    XOR A
    LD (HddCacheValid),A
    LD A,(HddSwitchPrimary)
    LD (HddSelected),A
    CALL HddIdentifySelected
    OR A
    JR NZ,HddSwitchUnknown
    XOR A
    JR HddSwitchReturn
; Unknown outcome: the device may or may not have swapped. Stop using the
; HDD drives (HddReady=0) and refuse further swaps (HddUnsafe=1).
HddSwitchUnknown:
    XOR A
    LD (HddReady),A
    LD A,1
    LD (HddUnsafe),A
; Known failure or cancel: A=1.
HddSwitchFailed:
    LD A,1
; Common exit: restore the selection, the caller's SP, IFF and registers;
; HL = 0 for A=0, else 0xFFFF.
HddSwitchReturn:
    LD (HddSwitchResult),A
    XOR A
    LD (HddDepth),A
    LD A,(HddPriorSelected)
    LD (HddSelected),A
    LD SP,(HddSavedSP)
    POP AF
    JP PO,HddSwitchNoEi
    EI
HddSwitchNoEi:
    POP IY
    POP IX
    POP DE
    POP BC
    LD A,(HddSwitchResult)
    LD HL,0
    OR A
    RET Z
    DEC HL
    RET
; The switch partition must end below 0xB800, where the 0xA5 fill starts.
HddSwitchEnd:
ASSERT HddSwitchEnd <= HddSwitchLimit
HddResidentEnd:
