    ASSERT LIB_GAMELINK_VERSION == 1
; ===========================================================================
; gamelink.inc -- the HC2000 game link device, version 1: lockstep multiplayer
;
; What it is:  the expansion row's game link interface for 1 to 4 players in
;              deterministic lockstep without any guest networking code
;              (D:/docs/dev/GAMELINK.HCD, D:/docs/game/GAMEKIT.HCD). The
;              emulator keeps an always-on in-process game-link server, so
;              calling gl_join puts the game online by default: playing alone
;              is a session of one, and another emulator can join by address.
; Builds:      nothing on its own. A program INCLUDEs this file before its
;              code (only EQUs and macros here) and expands GAMELINK_CODE
;              once where the library's routines may sit.
;              Build: hc asm game.asm -o GAME.COM --target hc2000-v2.
; Runs on:     any extended HC2000 with the expansion row (CAP_GAME_LINK,
;              bit 25 of the identity record). gl_probe tells whether the
;              device is present.
; Interface:   all routines clobber A, BC, DE, HL unless noted.
;
;   gl_probe      CF = 1 when no game link device is present on 0x559D.
;   gl_status     returns the status byte from 0x559D in A (GL_ST_*).
;   gl_mode       A = GL_MODE_FULL (0, whole-machine lockstep) or
;                 GL_MODE_INPUT (1, input-only lockstep for 3D games where
;                 each player renders their own camera).
;   gl_join       HL = 8-byte info buffer (or 0 to discard). Opens/attaches
;                 to the session (online by default) and reads the 8-byte
;                 info reply (GL_INFO_*).
;   gl_leave      disables the link interrupt and leaves the session.
;   gl_info       HL = 8-byte info buffer. Reads the 8-byte info reply and
;                 clears GL_ST_CHANGED.
;   gl_int_on     enables the expansion row LinkReady interrupt (class 0xE0).
;   gl_int_off    disables the LinkReady interrupt.
;   gl_put_input  HL = local input bytes, A = length (1..8). Stages and
;                 commits this player's input for the current lockstep frame.
;   gl_wait_frame sleeps in HALT until GL_ST_FRAME_READY is set. Returns
;                 CF = 0 when a bundle is ready, CF = 1 if GL_ST_JOINED
;                 cleared (disconnected). Requires interrupts enabled (EI).
;   gl_get_frame  HL = 40-byte bundle buffer. Latches and reads the ordered
;                 frame bundle (GL_FR_*) and clears GL_ST_FRAME_READY.
;   gl_step       HL = input bytes, A = input length (1..8), DE = 40-byte
;                 bundle buffer. Calls gl_put_input, gl_wait_frame, and
;                 gl_get_frame. CF = 1 if disconnected.
;   gl_send_msg   HL = payload, A = length (1..60). Sends a lobby message.
;   gl_recv_msg   HL = buffer (at least 62 bytes). Reads [sender, len,
;                 payload...]. Returns A = len, CF = 1 when empty (0xFF).
;   gl_get_addr   HL = buffer (at least 62 bytes). Reads the host listen
;                 address as a zero-terminated ASCII string. Returns A = len.
;   gl_join_addr  HL = ASCII address ("host:port"), A = length (0..60; 0
;                 hosts locally). Requests the emulator to join that session.
;
; Provenance:  house code (hc2000-emu).
; ===========================================================================
LIB_GAMELINK_VERSION EQU 1

; Native ports (exact 16-bit decode, main Z80 only).
GL_PORT_CTRL     EQU 0x559D   ; R: status (GL_ST_*), W: command (GL_CMD_*)
GL_PORT_DATA     EQU 0x579D   ; R: RX byte, W: TX byte

; Limits and record sizes.
GL_MAX_PLAYERS   EQU 4
GL_INPUT_BYTES   EQU 8
GL_INFO_BYTES    EQU 8
GL_BUNDLE_BYTES  EQU 40
GL_MAX_MSG       EQU 60

; Commands written to GL_PORT_CTRL.
GL_CMD_JOIN      EQU 1
GL_CMD_LEAVE     EQU 2
GL_CMD_INFO      EQU 3
GL_CMD_PUT_INPUT EQU 4
GL_CMD_GET_FRAME EQU 5
GL_CMD_INT_ON    EQU 6
GL_CMD_INT_OFF   EQU 7
GL_CMD_SEND_MSG  EQU 8
GL_CMD_RECV_MSG  EQU 9
GL_CMD_GET_ADDR  EQU 10
GL_CMD_JOIN_ADDR EQU 11
GL_CMD_MODE      EQU 12

; Status bits read from GL_PORT_CTRL.
GL_ST_FRAME_READY EQU 0x01    ; ordered frame bundle ready for GET_FRAME
GL_ST_JOINED     EQU 0x02     ; attached to a session
GL_ST_MSG_READY  EQU 0x04     ; lobby message queued for RECV_MSG
GL_ST_AUTHORITY  EQU 0x08     ; this machine is session authority
GL_ST_WAITING    EQU 0x10     ; PUT_INPUT committed, awaiting bundle
GL_ST_CHANGED    EQU 0x20     ; roster or authority changed since last INFO
GL_ST_INT_ON     EQU 0x40     ; LinkReady row interrupt enabled
GL_ST_PRESENT    EQU 0x80     ; always 1 when the device is present

; Lockstep modes for gl_mode (GL_CMD_MODE).
GL_MODE_FULL     EQU 0        ; full-machine checksum lockstep (default)
GL_MODE_INPUT    EQU 1        ; input-only lockstep (per-player 3D camera)

; 8-byte INFO / JOIN reply offsets.
GL_INFO_STATUS   EQU 0        ; status byte
GL_INFO_ME       EQU 1        ; local player slot (0..3)
GL_INFO_COUNT    EQU 2        ; active player count (1..4)
GL_INFO_MASK     EQU 3        ; active player bitmask (bits 0..3)
GL_INFO_FRAME    EQU 4        ; u32 little-endian current frame number

; 40-byte GET_FRAME bundle offsets.
GL_FR_FRAME      EQU 0        ; u32 little-endian frame number
GL_FR_COUNT      EQU 4        ; active player count (1..4)
GL_FR_MASK       EQU 5        ; active player bitmask (bits 0..3)
GL_FR_FLAGS      EQU 6        ; authority slot / flags
GL_FR_RESERVED   EQU 7        ; 0
GL_FR_P0         EQU 8        ; slot 0 input (8 bytes)
GL_FR_P1         EQU 16       ; slot 1 input (8 bytes)
GL_FR_P2         EQU 24       ; slot 2 input (8 bytes)
GL_FR_P3         EQU 32       ; slot 3 input (8 bytes)

; GAMELINK_CODE: the game link routines, expanded once in a program.
GAMELINK_CODE MACRO

; gl_probe: CF = 0 if game link present, CF = 1 if absent.
gl_probe:
    LD BC,GL_PORT_CTRL
    IN A,(C)
    CP 0xFF
    JR Z,gl_probe_no
    AND GL_ST_PRESENT
    JR Z,gl_probe_no
    OR A                      ; CF = 0
    RET
gl_probe_no:
    SCF
    RET

; gl_status: A = status byte from GL_PORT_CTRL.
gl_status:
    LD BC,GL_PORT_CTRL
    IN A,(C)
    RET

; gl_mode: A = GL_MODE_FULL (0) or GL_MODE_INPUT (1).
gl_mode:
    LD D,A
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_MODE
    OUT (C),A
    LD BC,GL_PORT_DATA
    OUT (C),D
    RET

; gl_join: HL = 8-byte info buffer (0 to discard).
gl_join:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_JOIN
    OUT (C),A
    JR gl_read_info

; gl_info: HL = 8-byte info buffer (0 to discard).
gl_info:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_INFO
    OUT (C),A
gl_read_info:
    LD BC,GL_PORT_DATA
    LD D,GL_INFO_BYTES
    LD A,H
    OR L
    JR Z,gl_discard_loop
gl_read_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,gl_read_loop
    RET
gl_discard_loop:
    IN A,(C)
    DEC D
    JR NZ,gl_discard_loop
    RET

; gl_leave: turn link interrupt off and leave the session.
gl_leave:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_INT_OFF
    OUT (C),A
    LD A,GL_CMD_LEAVE
    OUT (C),A
    RET

; gl_int_on / gl_int_off: enable or disable LinkReady row interrupt.
gl_int_on:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_INT_ON
    OUT (C),A
    RET

gl_int_off:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_INT_OFF
    OUT (C),A
    RET

; gl_put_input: HL = input bytes, A = length (1..8).
gl_put_input:
    LD D,A
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_PUT_INPUT
    OUT (C),A
    LD BC,GL_PORT_DATA
    OUT (C),D
gl_put_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,gl_put_loop
    RET

; gl_wait_frame: wait in HALT for GL_ST_FRAME_READY; CF = 1 if disconnected.
gl_wait_frame:
    LD BC,GL_PORT_CTRL
gl_wf_loop:
    IN A,(C)
    BIT 0,A                   ; GL_ST_FRAME_READY
    JR NZ,gl_wf_ok
    BIT 1,A                   ; GL_ST_JOINED
    JR Z,gl_wf_disc
    HALT
    JR gl_wf_loop
gl_wf_ok:
    OR A                      ; CF = 0
    RET
gl_wf_disc:
    SCF
    RET

; gl_get_frame: HL = 40-byte bundle buffer.
gl_get_frame:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_GET_FRAME
    OUT (C),A
    LD BC,GL_PORT_DATA
    LD D,GL_BUNDLE_BYTES
    JR gl_read_loop

; gl_step: HL = input bytes, A = length (1..8), DE = 40-byte bundle buffer.
; CF = 1 if disconnected while waiting.
gl_step:
    PUSH DE
    CALL gl_put_input
    CALL gl_wait_frame
    POP HL
    RET C
    CALL gl_get_frame
    OR A                      ; CF = 0
    RET

; gl_send_msg: HL = payload, A = length (1..60).
gl_send_msg:
    OR A
    RET Z
    LD D,A
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_SEND_MSG
    OUT (C),A
    LD BC,GL_PORT_DATA
    OUT (C),D
gl_sm_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,gl_sm_loop
    RET

; gl_recv_msg: HL = buffer (62+ bytes). Writes [sender, len, payload...].
; Returns A = len; CF = 1 when queue was empty (sender = 0xFF).
gl_recv_msg:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_RECV_MSG
    OUT (C),A
    LD BC,GL_PORT_DATA
    IN A,(C)                  ; sender (0..3 or 0xFF)
    LD (HL),A
    INC HL
    LD E,A
    IN A,(C)                  ; length (0..60)
    LD (HL),A
    INC HL
    LD D,A
    LD A,E
    CP 0xFF
    JR Z,gl_rm_empty
    LD E,D                    ; keep len for return
    LD A,D
    OR A
    JR Z,gl_rm_done
gl_rm_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,gl_rm_loop
gl_rm_done:
    LD A,E
    OR A                      ; CF = 0
    RET
gl_rm_empty:
    XOR A
    SCF
    RET

; gl_get_addr: HL = buffer (62+ bytes). Writes zero-terminated host address.
; Returns A = length.
gl_get_addr:
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_GET_ADDR
    OUT (C),A
    LD BC,GL_PORT_DATA
    IN A,(C)                  ; length (0..60)
    LD E,A
    OR A
    JR Z,gl_ga_term
    LD D,A
gl_ga_loop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,gl_ga_loop
gl_ga_term:
    XOR A
    LD (HL),A
    LD A,E
    RET

; gl_join_addr: HL = ASCII "host:port", A = length (0..60; 0 hosts locally).
gl_join_addr:
    LD D,A
    LD BC,GL_PORT_CTRL
    LD A,GL_CMD_JOIN_ADDR
    OUT (C),A
    LD BC,GL_PORT_DATA
    OUT (C),D
    LD A,D
    OR A
    RET Z
gl_ja_loop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,gl_ja_loop
    RET

    ENDM
