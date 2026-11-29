; ===========================================================================
; x6.driver.asm -- the X6 network card's driver job, on driver unit 18
;
; What it is:  the program a driver Z80 of the full X5 runs once it owns the
;              X6 network card. The card's two ports belong to the owning
;              driver alone, so CP/M reaches the network only through this
;              job: the main Z80 mails it one X6 request frame, the job
;              writes the frame to the card, reads the card's reply frame and
;              mails that back. One request, one reply, nothing kept between
;              them.
; Builds:      no file of its own: NETX6.COM (x6.init.asm) INCLUDEs it and
;              carries the bytes as its LOAD image. The job is assembled for
;              address 0 by its own PHASE 0 block, which is ORG 0 when the
;              file is assembled alone and lets the installer keep the image
;              inside its COM without moving it.
; Runs on:     a driver Z80 of the full X5 (units 17..24), after the root has
;              loaded it, mapped its four 16K slots and handed it the X6 card
;              (card id 6); entered at 0 by START. Own stack below 0xC000.
; Interface:   the unit's local mailbox: 0x74FD control / status, 0x75FD
;              frame data (status bit 0 = a request waits; commands 1 begin a
;              reply, 2 commit it, 4 rewind the request, 5 release it, 6
;              wait for the next request). A mailbox frame is 73 bytes:
;              payload length, the 8-byte request id, 64 payload bytes.
;              The X6 card: 0x7C9D command / status, 0x7D9D data (see
;              src/Hc2000.Machine/Expansion/ExpansionX6NetCard.cs).
;              Request payload: one X6 request frame,
;              [1, op, length, slot] + length bytes, 4..64 bytes in all.
;              Reply payload: the card's reply frame,
;              [1, op, result, length] + length bytes, with the request's id.
;              A payload outside 4..64 bytes gets [1, op, 1 (invalid), 0];
;              a card that does not answer gets [1, op, 3 (no host), 0].
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal.
; ===========================================================================
;
; The job never waits on the card: every X6 request completes at once, so
; the reply is in the card the moment the frame is submitted. Slow work (a
; connection, a handshake) runs on the host while CP/M polls STATUS.

X6D_MBOX_CTRL EQU 0x74FD
X6D_MBOX_DATA EQU 0x75FD
X6D_CARD_CMD  EQU 0x7C9D
X6D_CARD_DATA EQU 0x7D9D
X6D_FRAME     EQU 73
X6D_PAYLOAD   EQU 64

    PHASE 0

; Entered once, by START: the job's own stack, below the 48K line.
x6d_start:
    LD SP,0xC000

; x6d_receive: no request in the inbox (status bit 0 clear) means nothing to
; do: WAIT (command 6) until one arrives, then look again. A request that
; arrives between the look and the WAIT is not lost: the WAIT then does not
; sleep.
x6d_receive:
    LD BC,X6D_MBOX_CTRL
    IN A,(C)
    AND 1
    JR NZ,x6d_read
    LD A,6
    OUT (C),A
    JR x6d_receive

; x6d_read: rewind the inbox (command 4) and copy the whole 73-byte request
; frame to x6d_rx.
x6d_read:
    LD A,4
    OUT (C),A
    LD HL,x6d_rx
    LD D,X6D_FRAME
    LD BC,X6D_MBOX_DATA
x6d_read_byte:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,x6d_read_byte

; The payload is one X6 request frame of 4..64 bytes; anything else is
; answered "invalid" without touching the card.
    LD A,(x6d_rx)
    CP 4
    JR C,x6d_invalid
    CP X6D_PAYLOAD+1
    JR NC,x6d_invalid

; Open a card frame (command 1), write the request bytes to the data port,
; submit (command 2). The card checks the frame itself and answers a
; malformed one with its own "invalid" reply.
    LD D,A
    LD BC,X6D_CARD_CMD
    LD A,1
    OUT (C),A
    LD HL,x6d_rx+9
    LD BC,X6D_CARD_DATA
x6d_card_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x6d_card_byte
    LD BC,X6D_CARD_CMD
    LD A,2
    OUT (C),A

; The card's status must read 0x1n with bit 3 set: the card is there and
; holds reply bytes. A port this unit may not use reads 0xFF.
    IN A,(C)
    LD E,A
    AND 0xF0
    CP 0x10
    JR NZ,x6d_no_card
    BIT 3,E
    JR Z,x6d_no_card

; Read the reply into the outgoing frame's payload: its 4-byte head, then
; head[3] more bytes. The card never sends more than 60; a longer count is
; answered "invalid" rather than overrun the frame.
    LD HL,x6d_tx+9
    LD BC,X6D_CARD_DATA
    LD D,4
x6d_head_byte:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,x6d_head_byte
    LD A,(x6d_tx+12)
    CP X6D_PAYLOAD-4+1
    JR NC,x6d_invalid
    OR A
    JR Z,x6d_reply_read
    LD D,A
x6d_body_byte:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,x6d_body_byte
x6d_reply_read:
    LD A,(x6d_tx+12)
    ADD A,4
    JR x6d_reply

; x6d_invalid / x6d_no_card: a 4-byte reply frame [1, op, result, 0], the op
; taken from the request (zero when the payload was too short to hold one).
x6d_invalid:
    LD E,1
    JR x6d_short
x6d_no_card:
    LD E,3
x6d_short:
    LD HL,x6d_tx+9
    LD (HL),1
    INC HL
    LD A,(x6d_rx+10)
    LD (HL),A
    INC HL
    LD (HL),E
    INC HL
    LD (HL),0
    LD A,4

; x6d_reply: A = the reply payload's length. Give the reply the request's
; id, release the inbox (command 5), begin an outgoing frame (command 1),
; write the length, the id and the payload, pad with zeros to 73 bytes (the
; mailbox refuses a frame with bytes after its payload), and commit it
; (command 2). Then back to the inbox.
x6d_reply:
    LD (x6d_tx),A
    LD HL,x6d_rx+1
    LD DE,x6d_tx+1
    LD BC,8
    LDIR
    LD BC,X6D_MBOX_CTRL
    LD A,5
    OUT (C),A
    LD A,1
    OUT (C),A
    LD A,(x6d_tx)
    ADD A,9
    LD D,A
    LD HL,x6d_tx
    LD BC,X6D_MBOX_DATA
x6d_write_byte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,x6d_write_byte
    LD A,(x6d_tx)
    NEG
    ADD A,X6D_PAYLOAD
    JR Z,x6d_commit
    LD D,A
    XOR A
x6d_pad_byte:
    OUT (C),A
    DEC D
    JR NZ,x6d_pad_byte
x6d_commit:
    LD BC,X6D_MBOX_CTRL
    LD A,2
    OUT (C),A
    JP x6d_receive

; The image ends here. x6d_rx (the request frame) and x6d_tx (the reply
; frame: length, id, payload) sit just past it in the unit's RAM and are not
; part of the image: every byte of x6d_rx is read before use, and x6d_tx is
; written before it is sent.
x6d_end:
x6d_rx EQU x6d_end
x6d_tx EQU x6d_rx+X6D_FRAME
    ASSERT x6d_tx+X6D_FRAME < 0x8000

    DEPHASE
