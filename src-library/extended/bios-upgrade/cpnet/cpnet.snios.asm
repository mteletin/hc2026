; ===========================================================================
; cpnet.snios.asm -- SNIOS.SPR, the CP/NET network I/O driver for the X0 card
;
; What it is:  the SNIOS (slave network I/O system) of CP/NET 1.2: the
;              hardware layer the requester (NDOS) calls through a standard
;              seven-entry jump table. SNDMSG stages the message into the
;              CP/NET card's DMA page through the thunk (cpnet.thunk.asm)
;              and has the X0 DMA move it into the card, which runs the
;              exchange with the server; RCVMSG polls for the reply and
;              drains it byte by byte. A transport fault is terminal: the
;              SNIOS marks itself poisoned, writes "CP/NET FAULT COLD
;              RESTART" on the top screen line and halts.
; Builds:      SNIOS.SPR (8 pages, 0x800 bytes: driver 0xBD00-0xBFFF plus the
;              five-page staging island 0xC000-0xC4FF), by
;              tools/CpNetSprBuilder. It pastes cpnet.thunk.asm over the
;              include line and assembles with the island at 0x0300, 0x0400
;              and 0xC000 to build and check the page-relocation bitmap.
; Runs on:     extended HC2000 on CP/M 2.2 with the X0 platform, the CP/NET
;              card (version 2) and the M-transfer paged RAM; installed by
;              NETINST at 0xBD00 (over the stock CCP, right below the local
;              BDOS at 0xC500).
; Interface:   jump table at 0xBD00, see Snios below. SNDMSG and RCVMSG take
;              BC = message (FMT, DID, SID, FNC, SIZ, then SIZ+1 bytes), keep
;              BC, DE, HL, IX, IY and return A = 0; they never return a
;              failure. Card ports (16-bit, IN/OUT (C)): 0x719D data, 0x729D
;              command, 0x739D status, 0x749D version. Owns the 173-byte
;              configuration table, its state and a 32-byte stack.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.snios.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Uninstalled CP/NET SNIOS candidate for the C500 local BDOS layout.
; SEND uses shared X0 DMA and the dispatcher; RECEIVE drains the bounded reply.
; This source is not an installed SPR or a complete warm-boot lifecycle.
; A transport fault is terminal for this resident installation. Only a cold
; restart and fresh installation may recreate the requester and mappings.
; The staging island comes first (0xC000-0xC4FF). Its NativeIsland symbol
; is the one address the builder varies; everything here follows from it.
INCLUDE "cpnet.thunk.asm"

; The driver proper: the three pages just below the island, 0xBD00-0xBFFF.
ORG NativeIsland-0x300
; The CP/NET 1.2 SNIOS jump table; the requester calls these fixed entries:
;   +0x00 NTWKIN  network initialization   NetworkInit
;   +0x03 NTWKST  network status           NetworkStatus
;   +0x06 CNFTBL  configuration table      ConfigAddress
;   +0x09 SNDMSG  send message             SendMessage
;   +0x0C RCVMSG  receive message          ReceiveMessage
;   +0x0F NTWKER  network error            NetworkError
;   +0x12 NTWKBT  network warm boot        NetworkWarmBoot
Snios:
    JP NetworkInit
    JP NetworkStatus
    JP ConfigAddress
    JP SendMessage
    JP ReceiveMessage
    JP NetworkError
    JP NetworkWarmBoot

; NetworkInit (NTWKIN): fault if poisoned, else clear the network status
; byte and return A = 0. It does not touch the card.
NetworkInit:
    CALL NetworkWarmBoot
    LD (ConfigTable),A
    RET
; NetworkWarmBoot (NTWKBT), called by the requester at every warm boot:
; A = 0 while healthy; a poisoned SNIOS goes straight to the fault stop, so
; nothing runs on after a transport fault.
NetworkWarmBoot:
    LD A,(Poisoned)
    OR A
    JR NZ,NetworkFault
    RET
; NetworkStatus (NTWKST): A = network status byte (bit 0 send error, bit 1
; receive error); both error bits are cleared once read. B is clobbered.
NetworkStatus:
    LD A,(ConfigTable)
    LD B,A
    AND 0xFC
    LD (ConfigTable),A
    LD A,B
    RET
; ConfigAddress (CNFTBL): HL = the configuration table. The requester also
; answers BDOS 69 by jumping here.
ConfigAddress:
    LD HL,ConfigTable
    RET
; NetworkError (NTWKER) and every transport failure end here. A fault is
; terminal by design: mark the SNIOS poisoned (any later entry faults again
; at once), interrupts off, show one warning line, HALT for good. Only a
; cold restart and a fresh NETINST recover.
NetworkError:
NetworkFault:
    DI
    LD A,1
    LD (Poisoned),A
; Own stack below 0xC000: with the CP/M map off (next), CPU 0xC000-0xDFFF
; shows the screen instead of the island, so code and stack must stay in
; 0xBD00-0xBFFF until the map is back.
    LD SP,DriverStackTop
; OUT to port 0xC5 (the data and upper address byte do not matter) leaves
; the CP/M memory map: CPU 0xC000 then shows physical RAM 0xC000, the
; CP/M screen.
    LD A,0xEE
    OUT (0xC5),A
; Draw the message as one 64-column text line in the top character row:
; 32 screen bytes per scanline, each holding two 4-pixel-wide characters
; (the left one in the high nibble). Column pair E, scanline s is at
; 0xC000 + s*0x100 + E. After the text ends, spaces pad the line.
    LD HL,FaultMessage
    LD DE,0xC000
    LD B,32
FaultPair:
    PUSH BC
    PUSH DE
    CALL FaultNext
    PUSH HL
    CALL FaultGlyph
    LD (FaultLeftGlyph),HL
    POP HL
    CALL FaultNext
    PUSH HL
    CALL FaultGlyph
    LD (FaultRightGlyph),HL
    POP HL
    POP DE
    PUSH HL
    PUSH DE
; Eight scanlines: merge one glyph row of each character into one byte; D
; steps to the next scanline (+0x100).
    LD B,8
FaultScanline:
    LD HL,(FaultLeftGlyph)
    LD A,(HL)
    AND 0x0F
    RLCA
    RLCA
    RLCA
    RLCA
    LD C,A
    INC HL
    LD (FaultLeftGlyph),HL
    LD HL,(FaultRightGlyph)
    LD A,(HL)
    AND 0x0F
    OR C
    LD (DE),A
    INC HL
    LD (FaultRightGlyph),HL
    INC D
    DJNZ FaultScanline
    POP DE
    INC E
    POP HL
    POP BC
    DJNZ FaultPair
; The row's 32 attribute bytes (0xD800-0xD81F) = 0x47, bright white ink on
; black paper, so the line is readable whatever the screen held.
    LD HL,0xD800
    LD (HL),0x47
    LD DE,0xD801
    LD BC,31
    LDIR
; OUT to port 0xC7 turns the CP/M memory map back on; then HALT forever
; with interrupts off.
    LD A,0xEE
    OUT (0xC7),A
NetworkFaultLoop:
    HALT
    JR NetworkFaultLoop
; FaultNext: A = next message character, HL advanced. At the 0 terminator
; it returns ' ' and stays there, which pads the line.
FaultNext:
    LD A,(HL)
    INC HL
    OR A
    RET NZ
    DEC HL
    LD A,0x20
    RET
; FaultGlyph: A = character (from ' ') -> HL = its 8-byte glyph in the font
; at 0xE5AB (the CP/M ROM's 64-column font: one byte per scanline, pixels
; in the low nibble). Clobbers DE.
FaultGlyph:
    SUB 0x20
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,0xE5AB
    ADD HL,DE
    RET
; SNIOS receives the frame pointer in BC. Save before using the caller stack;
; the private driver stack is not the thunk's private stack and is never mapped.
; SendMessage (SNDMSG): BC = message, at most 261 bytes. Stage it into the
; card's DMA page through the thunk, program one X0 DMA transfer (RAM to
; card), wait for it, then commit it so the card starts the exchange with
; the server. Out: A = 0. Any failure sets status bit 0 and faults.
SendMessage:
    LD (DriverSavedSP),SP
    LD SP,DriverStackTop
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    LD A,(Poisoned)
    OR A
    JP NZ,SendFail
; Frame length = SIZ (byte 4) + 6: five header bytes plus SIZ+1 message
; bytes. It is the DMA count (Descriptor+8) and the thunk's BC.
    LD HL,5
    ADD HL,BC
    JP C,SendFail
    DEC HL
    LD E,(HL)
    LD D,0
    LD HL,6
    ADD HL,DE
    LD (Descriptor+8),HL
; HL = message, BC = length: the thunk at 0xC000 copies it into the card's
; staging page (bank 864) and leaves 0 in Result when it did.
    LD D,B
    LD E,C
    EX DE,HL
    LD BC,(Descriptor+8)
    CALL CpNetStage
    LD A,(Result)
    OR A
    JR NZ,SendFail
; The card's registers are 16-bit ports with low byte 0x9D; B selects the
; register: 0x71 data, 0x72 command, 0x73 status, 0x74 version. Version
; must be 2 (the X0-bound card). Status bits 4-6 (frame staged, reply
; waiting, exchange pending) must be clear: the card is idle.
    LD BC,0x749D
    IN A,(C)
    CP 2
    JR NZ,SendFail
    LD B,0x73
    IN A,(C)
    AND 0x70
    JR NZ,SendFail
; Command 0x04 clears any latched card error; command 0x10 opens the DMA
; descriptor window; then the 16 descriptor bytes go to the data port.
    LD B,0x72
    LD A,4
    OUT (C),A
    LD A,0x10
    OUT (C),A
    LD HL,Descriptor
    LD B,0x71
    LD D,16
SendDescriptor:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,SendDescriptor
; Start X0 DMA (command 0x11) and wait in HALT for DmaComplete (0x60) via the
; island helper (falling back to bounded polling when row interrupts are off).
    CALL SniosDmaWait
    JR C,SendFail
; SendDmaReady: command 0x02 commits the frame; the card submits the
; exchange to the X0 service dispatcher. Fail if that latched an error.
SendDmaReady:
    LD BC,0x729D
    LD A,2
    OUT (C),A
    LD B,0x73
    IN A,(C)
    BIT 7,A
    JR NZ,SendFail
    XOR A
    JR SendReturn
; SendFail: set status bit 0 (send error), then the terminal fault.
SendFail:
    LD A,(ConfigTable)
    OR 1
    LD (ConfigTable),A
    JP NetworkFault
; SendReturn (also used by ReceiveMessage): restore the caller's registers
; and stack, return A = 0.
SendReturn:
    LD (DriverResult),A
    POP IY
    POP IX
    POP HL
    POP DE
    POP BC
    LD SP,(DriverSavedSP)
    LD A,(DriverResult)
    RET

; ReceiveMessage (RCVMSG): BC = buffer for the reply to the exchange that
; SendMessage started. Drain the reply from the card into the island's
; bounce buffer (0xC300), check that it fits below the SNIOS, copy it to
; BC. Out: A = 0. Any failure sets status bit 1 and faults.
ReceiveMessage:
    LD (DriverSavedSP),SP
    LD SP,DriverStackTop
    PUSH BC
    PUSH DE
    PUSH HL
    PUSH IX
    PUSH IY
    LD A,(Poisoned)
    OR A
    JP NZ,ReceiveFail
    LD (ReceiveAddress),BC
; Wait for status bit 5 (reply ready); bit 7 (error) fails at once. The
; server answers in machine time (hc2000-clock-based-timing): 65536 quick
; looks first, which a quick answer never outlasts, then one look a frame
; interrupt (HALT) for up to ReceiveFrames, 30 s at every speed. With
; interrupts off there is no clock, and the quick looks are the whole wait.
; Run out, command 0x03 cancels the exchange.
ReceiveFrames EQU 1500
    LD BC,0x739D
    LD HL,ReceiveFrames
    LD DE,0
ReceiveWait:
    IN A,(C)
    BIT 7,A
    JR NZ,ReceiveFail
    BIT 5,A
    JR NZ,ReceiveReady
    DEC DE
    LD A,D
    OR E
    JR NZ,ReceiveWait
    LD A,I
    JP PO,ReceiveTimeout
    HALT
    INC E                   ; one look after each interrupt
    DEC HL
    LD A,H
    OR L
    JR NZ,ReceiveWait
ReceiveTimeout:
    LD B,0x72
    LD A,3
    OUT (C),A
    JR ReceiveFail
; ReceiveReady: read the 5-byte header from the data port, then SIZ+1
; message bytes (SIZ = header byte 4). At most 261 bytes, so 0xC300-0xC404:
; the bounce buffer ends just below the thunk's Result byte.
ReceiveReady:
    LD B,0x71
    LD HL,Bounce
    LD D,5
ReceiveHeader:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,ReceiveHeader
    LD A,(Bounce+4)
    LD E,A
    LD D,0
    INC DE
ReceivePayload:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,ReceivePayload
; ReceiveLength = bytes drained. The copy target BC .. BC+length-1 must
; not wrap and must end below the SNIOS page (0xBD00).
    LD DE,Bounce
    OR A
    SBC HL,DE
    LD (ReceiveLength),HL
    LD B,H
    LD C,L
    DEC BC
    LD HL,(ReceiveAddress)
    ADD HL,BC
    JR C,ReceiveFail
    LD A,H
    CP HIGH(Snios)
    JR NC,ReceiveFail
ReceiveCopy:
    LD HL,Bounce
    LD DE,(ReceiveAddress)
    LD BC,(ReceiveLength)
    LDIR
    XOR A
    JP SendReturn
; ReceiveFail: set status bit 1 (receive error), then the terminal fault.
ReceiveFail:
    LD A,(ConfigTable)
    OR 2
    LD (ConfigTable),A
    JP NetworkFault

; Driver state. Poisoned = 1 after a fault; Init, WarmBoot, Send and
; Receive check it first.
DriverSavedSP: DW 0
DriverResult: DB 0
Poisoned: DB 0
ReceiveAddress: DW 0
ReceiveLength: DW 0
FaultLeftGlyph: DW 0
FaultRightGlyph: DW 0
FaultMessage:
    DB "CP/NET FAULT COLD RESTART",0
; The 16-byte X0 DMA descriptor: version 1, direction 1 (RAM to card), two
; zero bytes, page 0x0360 (864, the card's staging page), offset 0, a
; 32-bit count (low word set by SendMessage) and tag 0.
Descriptor: DB 1,1,0,0,0x60,3,0,0,0,0,0,0,0,0,0,0
; The configuration table (CNFTBL; BDOS 69), 173 bytes as in CP/NET 1.2:
; byte 0 network status, byte 1 this requester's id (1), then from byte 2
; two bytes per drive A-P (first: bit 7 = remote, low nibble = the server's
; drive; second: server id), then the console and list entries and the
; list buffer. NETMAP writes the drive entries.
ConfigTable:
    DB 0,1
    DEFS 171,0
; Private 48-byte driver stack, below 0xC000 (see NetworkFault). Send and
; Receive switch to it on entry and back on return.
DriverStack:
    DEFS 48,0
DriverStackTop:
    ASSERT $ <= NativeIsland

; One byte at the island's last address (0xC4FF) makes the assembled image
; cover all eight pages, so the SPR reserves the whole island.
ORG NativeIsland+0x4FF
    DB 0
