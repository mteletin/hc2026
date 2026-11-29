; ===========================================================================
; cpnet.sprread.inc -- read one whole CP/M file into a bounded RAM buffer
;
; What it is:  SprReadFile, the sequential reader that brings an SPR file
;              (page-relocatable module) into memory before it is checked and
;              relocated. It opens the file, reads 128-byte records into the
;              caller's buffer until end of file, and refuses a file that is
;              larger than the buffer: when the buffer is full it reads one
;              more record into scratch RAM, only to see whether the file ends.
; Builds:      included by cpnet.install.asm (NETINST.COM reads SNIOS.SPR,
;              NDOS.SPR and CCP.SPR) and by cpnet.requester.asm (NDOS.SPR
;              re-reads CCP.SPR at every warm boot); both are built by
;              tools/CpNetSprBuilder.
; Runs on:     extended HC2000 on CP/M 2.2 with the CP/NET disk; an include
;              with no ORG of its own (it is assembled into the image that
;              includes it).
; Interface:   SprReadFile: DE = FCB (drive, name, type set, the rest zero),
;              HL = buffer, BC = capacity (nonzero multiple of 128).
;              Out: A = 0 and HL = bytes read (whole records), or A = 0xFF.
;              Clobbers AF, BC, DE, HL. BDOS: 15 open file, 26 set DMA
;              address, 20 read sequential, 16 close file. Owns ReadFcb ..
;              ReadOverflow (10 bytes of state plus a 128-byte scratch).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.sprread.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground-only CP/M 2.2 sequential SPR file reader, not an installer.
; DE=FCB, HL=writable buffer, BC=capacity in bytes (a nonzero 128-byte multiple).
; Caller reserves disjoint writable memory for FCB, buffer, this code and stack.
; On success A=0, HL=record-rounded bytes read. On failure A=FF; the buffer
; may contain a prefix. Once opened, CP/M DMA is reset to 0080H before return;
; validation/open refusal leaves the original DMA unchanged.
; ReadOverflowPointer defaults to private scratch; callers may select a
; different writable 128-byte scratch region disjoint from the file and FCB.
SprReadFile:
; Keep the arguments, then refuse before opening anything: the capacity
; must be nonzero and a whole number of 128-byte records, and buffer +
; capacity must not wrap past 0xFFFF.
    LD (ReadFcb),DE
    LD (ReadPointer),HL
    LD (ReadCapacity),BC
    LD HL,0
    LD (ReadLength),HL
    LD A,B
    OR C
    JP Z,ReadInvalid
    LD A,C
    AND 0x7F
    JP NZ,ReadInvalid
    LD HL,(ReadPointer)
    ADD HL,BC
    JP C,ReadInvalid
; BDOS 15 (open file): A = 0xFF when the file is not there. Refusals up to
; here leave the DMA address untouched; after a successful open every path
; closes the file and resets the DMA to 0x0080.
    LD DE,(ReadFcb)
    LD C,15
    CALL 5
    CP 0xFF
    JP Z,ReadInvalid
; ReadRecord: aim the DMA at the next free 128 bytes of the buffer. Once the
; capacity is used up, aim it at the overflow scratch instead: that extra
; record only tells whether the file has ended (it fits) or not (too big).
ReadRecord:
    LD HL,(ReadCapacity)
    LD A,H
    OR L
    JR NZ,ReadWithinCapacity
    LD DE,(ReadOverflowPointer)
    JR ReadSetDma
ReadWithinCapacity:
    LD DE,(ReadPointer)
; ReadSetDma: BDOS 26 (set DMA address) to DE, then BDOS 20 (read
; sequential): A = 0 one record read, A = 1 end of file, other = error.
ReadSetDma:
    LD C,26
    CALL 5
    LD DE,(ReadFcb)
    LD C,20
    CALL 5
    OR A
    JR Z,ReadData
    CP 1
    JR Z,ReadComplete
    JR ReadFailure
; ReadData: a record arrived. If the capacity was already 0, it went to the
; overflow scratch, so the file is larger than the buffer: fail. Otherwise
; capacity -= 128, pointer += 128, length += 128, and read the next one.
ReadData:
    LD HL,(ReadCapacity)
    LD A,H
    OR L
    JR Z,ReadFailure
    LD DE,128
    OR A
    SBC HL,DE
    LD (ReadCapacity),HL
    LD HL,(ReadPointer)
    ADD HL,DE
    LD (ReadPointer),HL
    LD HL,(ReadLength)
    ADD HL,DE
    LD (ReadLength),HL
    JR ReadRecord
; ReadComplete (end of file) and ReadFailure keep the result for the close.
ReadComplete:
    XOR A
    LD (ReadResult),A
    JR ReadClose
ReadFailure:
    LD A,0xFF
    LD (ReadResult),A
; ReadClose: BDOS 16 (close file); a close error (0xFF) turns the result
; into a failure. Then BDOS 26 restores the default DMA buffer at 0x0080
; and the routine returns A = result, HL = bytes read so far.
ReadClose:
    LD DE,(ReadFcb)
    LD C,16
    CALL 5
    CP 0xFF
    JR NZ,ReadRestoreDma
    LD (ReadResult),A
ReadRestoreDma:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD HL,(ReadLength)
    LD A,(ReadResult)
    RET
; ReadInvalid: refused before the file was open (bad arguments, or BDOS 15
; did not find it). Nothing to close; the DMA address is left as it was.
ReadInvalid:
    LD A,0xFF
    RET
; Private state, so the routine is not reentrant. ReadOverflowPointer picks
; the 128-byte scratch that takes the overflow probe record: by default the
; ReadOverflow block below; the resident requester points it at 0x0080
; when it reloads CCP.SPR (cpnet.request-ccp.inc).
ReadFcb:       DW 0
ReadPointer:   DW 0
ReadCapacity:  DW 0
ReadLength:    DW 0
ReadResult:    DB 0
ReadOverflowPointer: DW ReadOverflow
ReadOverflow:  DEFS 128,0
