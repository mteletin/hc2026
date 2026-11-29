; ===========================================================================
; af-agent.asm -- AF-AGENT.COM, the hc2000 agent client for CP/M, through
;                 the X6 network card
;
; What it is:  the CP/M half of the /hc2000 companion's guest line
;              (hc2000-af-agent-guest-preset). It opens the emulator's
;              default connection through the X6 card (the emulator does
;              the network and all the cryptography; CP/M only ever sees the
;              plain terminal stream; AF-AGENT starts the card's driver
;              itself when it does not answer) and draws the remote
;              xterm/VT100 output on the screen its argument chose: the HC
;              console (64 x 24, its own codes) or the X2 VGA (as the
;              card's mode says, 80 x 30 in mode 1; without the X2 the HC
;              console is used).
;              A cut of ssh.asm (hc2000-ssh-terminal): the profile menu,
;              the saved profiles (SSH.CFG), the ad-hoc connections and the
;              drive sharing are out; what remains is the transport, the
;              screens and the session.
; Builds:      AF-AGENT.COM, assembled by Hc2000.Asm in the utilities build
;              (CpmUtilitiesImages); on the guest's built C: from
;              disks/guest-catalog.json.
; Runs on:     extended HC2000 with the full X5 and the X6 card, after
;              the driver started (by NETX6, or by AF-AGENT itself as
;              NETX6 does, x6.start.inc); the VGA screen also needs the
;              X2 card. Loads at ORG 0x0100 and returns to the CCP. On any
;              other machine a connection is refused without touching a
;              port (x6.client.inc checks first); without the host's
;              default connection it prints a refusal and returns.
; Interface:   CP/M transient.
;                AF-AGENT 0     the agent on the HC console, 64 x 24.
;                AF-AGENT 1     the agent on the X2 VGA (80 x 30 in mode
;                               1); without the X2 the HC console, said.
;                AF-AGENT ?     this help.
;              The connection is the emulator's default (DEFAULT / USE
;              DEFAULT), so no host-side install and no saved credential:
;              the password is asked, without echo, only for a password
;              login. Geometry as the mode: the screen's size is PARAM 7/8,
;              and a host X2 mode change is re-read at idle and reported
;              (RESIZE).
;              Keys: CS5-CS8 are the arrows. ^] (SS+I) then 1-9 0 F1-F10,
;              H HOME, E END, P PGUP, N PGDN, I INS, X DEL, Q disconnect;
;              ^] or an arrow key after ^] is sent as it is.
;              The screen: an xterm subset - cursor, erase, scroll region,
;              insert and delete, inverse, line drawing; other unicode as
;              ?. The HC console 64 x 24, 8 colours; the X2 VGA, 16 colours
;              on 8 backgrounds, bold as bright.
;              The session's model holds what the remote drew; on the HC
;              console the cursor comes back on a new line below the
;              session's last screen. The HC console is not touched while
;              the session runs on the VGA; the VGA keeps the last screen
;              after it.
;              X6 ops (src/Hc2000.App/Network/X6NetRuntime.cs) on session
;              slot 1: HELLO 0x00 and DEFAULT 0x01 (slot 0); USE DEFAULT 0x17
;              (stages the default's host, port, user and key in slot 1);
;              PARAM 0x10 fields 0 clear, 1 host, 2
;              port, 3 kind 1 (SSH), 4 user, 5 password, 6 key name, 7 cols,
;              8 rows (64 x 24 or 80 x 30); OPEN 0x11; STATUS 0x12; SEND
;              0x13; RECV 0x14; CLOSE 0x16. The console is driven through
;              the BIOS CONST, CONIN and CONOUT entries directly (BDOS would
;              eat ^S and is slow); BDOS for the text (functions 2 and 9).
; Provenance:  house code (hc2000-emu), a cut of ssh.asm, written for
;              hc2000-af-agent-guest-preset.
; ===========================================================================
ORG 0x0100

Bdos   EQU 5
Cr     EQU 13
Lf     EQU 10
Esc    EQU 27
CtrlZ  EQU 26
Tail   EQU 0x0080
DefDma EQU 0x0080
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"

; The session slot, the screen, the colours. The session's own default
; colours are white on black, as most remote programs expect; CP/M's are
; restored on the way out, as SaveCpmColours found them.
Slot      EQU 1
; The model is allocated for the profile at startup: 160x64 on the
; workstation, 80x64 on the HC. The visible screen may be smaller.
HcModelStride EQU 80
FullModelStride EQU 160
MaxModelRows EQU 64
HcModelCells EQU HcModelStride*MaxModelRows
FullModelCells EQU FullModelStride*MaxModelRows
ModelGuard EQU 256
HcRows    EQU 24
HcCols    EQU 64
VgaRows   EQU 30
VgaCols   EQU 80
VgaModeFunction EQU 115
; A cell's attribute: the ANSI foreground 0-15 in bits 0-3, the ANSI
; background 0-7 in bits 4-6, inverse in bit 7. SessAttr is white on black.
; CpmAttr is CP/M's own console state, in the HC console's encoding (ink in
; bits 0-2, paper 3-5, inverse 6, semigraphic glyphs 7): black ink on white,
; unless SaveCpmColours read other colours from the HC BIOS.
SessAttr  EQU 0x07
CpmAttr   EQU 0x38
; The HC BIOS keeps the console's attribute (ink 0-2, paper 3-5, bright 6) at
; DB0C of the video bank, which port C5 maps at C000-DFFF and C7 maps back, as
; the ROM's console entry does; and the border, times 8, at 000B.
HcBiosAttr   EQU 0xDB0C
HcBiosBorder EQU 0x000B
HcVideoBank  EQU 0xC5
HcRamBank    EQU 0xC7
; The X2 VGA (x2.layout.inc): its command and data ports, the console font
; in RAM it draws with, and the palette entries the terminal sets for the
; sixteen ANSI colours (16-31, so X2INST's ink and paper at 0 and 1 stay).
X2Command EQU 0x759D
X2Data    EQU 0x769D
X2Selector EQU 0x779D
VgaFont   EQU 0xE5AC
VgaColours EQU 16
RecvMax   EQU 56
X6Busy    EQU 2          ; the card's "busy" result: try again
; The host's default connection (the owner's, set in the App): DEFAULT asks
; whether there is one, USE DEFAULT stages it into slot 1.
X6Default    EQU 0x01
X6UseDefault EQU 0x17
; SHARE: how the session's drive share stands (hc2000-remote-drive-mount):
; stage 0 none, 1 asked, 2 ready (the port), 3 mounted, 4 unavailable.
X6Share      EQU 0x18
SharePolls   EQU 400        ; about five seconds of machine time
SendRoom  EQU 52         ; keys are read while SendBuf has room for one sequence
SendMax   EQU 60
ConnPolls EQU 6000
PrefixKey EQU 0x1D       ; ^]
CfgMax    EQU 4096

; The console's semigraphic glyphs (ESC p font, the CP/M console notes
; and the ROM font at 0xE8AB), with bit 7 set to mark them in the screen model.
GV  EQU 0xA0             ; vertical
GLT EQU 0xA1             ; tee to the left
GTR EQU 0xA2             ; top right corner
GBL EQU 0xA3             ; bottom left corner
GBT EQU 0xA4             ; tee up
GTT EQU 0xA5             ; tee down
GRT EQU 0xA6             ; tee to the right
GH  EQU 0xA7             ; horizontal
GX  EQU 0xA8             ; cross
GBR EQU 0xA9             ; bottom right corner
GTL EQU 0xAA             ; top left corner
GBK EQU 0xAB             ; full block

; Parser states.
StGround  EQU 0
StEsc     EQU 1
StCsi     EQU 2
StOsc     EQU 3
StCharset EQU 4
StSkip    EQU 5
StOscEsc  EQU 6

; Entry from the CCP: own stack, and back to the CCP with its stack.
    LD (CcpSp),SP
    LD SP,Stack
    CALL Main
    LD SP,(CcpSp)
    RET

; ---------------------------------------------------------------------------
; Main: memory, the BIOS entries, then what the tail asks.
Main:
    LD HL,(6)
    CALL InitModel
    JR NC,MainMemoryReady
    LD DE,NoMemory
    JP Print
MainMemoryReady:
    CALL BiosInit
    CALL SaveCpmColours
    JP MainTail

; InitModel: HL = the CP/M TPA top from page zero. Pick the full 160x64
; model when it fits; otherwise the HC profile's 80x64 model. The buffers
; stay below the reported TPA top with ModelGuard bytes left unused.
; Out: NC when a model fits, C when not. Clobbers everything.
InitModel:
    LD DE,ScrGlyphs
    OR A
    SBC HL,DE
    JR C,InitModelNoMemory
    LD DE,ModelGuard
    OR A
    SBC HL,DE
    JR C,InitModelNoMemory
    SRL H
    RR L
    PUSH HL
    LD DE,FullModelCells
    OR A
    SBC HL,DE
    POP HL
    JR NC,InitModelFull
    PUSH HL
    LD DE,HcModelCells
    OR A
    SBC HL,DE
    POP HL
    JR C,InitModelNoMemory
    LD HL,HcModelCells
    LD (ModelCells),HL
    LD HL,HcModelStride
    LD (ModelStride),HL
    LD A,MaxModelRows
    LD (ModelRows),A
    OR A
    RET
InitModelFull:
    LD HL,FullModelCells
    LD (ModelCells),HL
    LD HL,FullModelStride
    LD (ModelStride),HL
    LD A,MaxModelRows
    LD (ModelRows),A
    OR A
    RET
InitModelNoMemory:
    SCF
    RET
MainTail:
; Copy the tail to Line, zero-ended, and look at its first character:
; AF-AGENT 0 the HC console 64x24, AF-AGENT 1 the X2 VGA, AF-AGENT ? the
; help; anything else the usage.
    LD A,(Tail)
    LD C,A
    LD B,0
    LD HL,Tail+1
    LD DE,Line
    OR A
    JR Z,MainCopied
    LDIR
MainCopied:
    XOR A
    LD (DE),A
    XOR A
    LD (ForceVga),A
    LD (ForceHc),A
    LD (DefaultMode),A
    LD HL,Line
MainTailSkipSp:
    LD A,(HL)
    CP ' '
    JR NZ,MainTailArg
    INC HL
    JR MainTailSkipSp
MainTailArg:
    LD A,(HL)
    INC HL
    CP '0'
    JR NZ,MainTailOne
    LD A,(HL)
    OR A
    JR NZ,MainTailUsage
    LD A,1
    LD (ForceHc),A
    JP MainTailDefault
MainTailOne:
    CP '1'
    JR NZ,MainTailHelp
    LD A,(HL)
    OR A
    JR Z,MainTailVga
    LD DE,Usage
    JP Print
MainTailVga:
    LD A,1
    LD (ForceVga),A
    JP MainTailDefault
MainTailHelp:
    CP '?'
    JR NZ,MainTailUsage
    LD A,(HL)
    OR A
    JR Z,MainTailShowHelp
    LD DE,Usage
    JP Print
MainTailShowHelp:
    LD DE,Help
    JP Print
MainTailUsage:
    LD DE,Usage
    JP Print
; The host's default connection, on the screen the argument chose; without
; one, a refusal, and no menu.
MainTailDefault:
    CALL ProbeDefault
    LD A,(DefPresent)
    OR A
    JP NZ,ConnectDefault
    LD DE,NoDefault
    JP Print

; ProbeDefault: whether the host has a default connection (DEFAULT), the
; driver started first if it must be; quiet on a machine without the X6
; network, which then simply has none. Sets DefPresent, DefLogin, DefText.
; Clobbers everything.
ProbeDefault:
    XOR A
    LD (DefPresent),A
    INC A
    LD (DriverQuiet),A
    CALL EnsureDriver
    PUSH AF
    XOR A
    LD (DriverQuiet),A
    POP AF
    RET NZ
    LD A,X6Default
    LD B,0
    LD C,0
    CALL X6DoOn
    RET NZ
    LD A,(x6_reply+3)
    CP 2
    RET C
    LD A,(x6_reply+4)
    OR A
    RET Z
    LD (DefPresent),A
    LD A,(x6_reply+5)
    LD (DefLogin),A
; The text after the two bytes: user@host:port.
    LD A,(x6_reply+3)
    SUB 2
    LD C,A
    LD B,0
    LD HL,x6_reply+6
    LD DE,DefText
    JR Z,ProbeDefaultEnd
    LDIR
ProbeDefaultEnd:
    XOR A
    LD (DE),A
    RET

; SendSize: PARAM 7 and 8, the chosen screen's columns and rows. Out: Z when
; both were taken. Clobbers everything.
SendSize:
    LD A,7
    LD (Request+4),A
    LD A,(ScrCols)
    LD (Request+5),A
    LD A,X6_PARAM
    LD B,2
    CALL Ask
    RET NZ
    LD A,8
    LD (Request+4),A
    LD A,(ScrRows)
    LD (Request+5),A
    LD A,X6_PARAM
    LD B,2
    JP Ask

; SendResize: report the active geometry to the connected SSH peer.
; Clobbers everything.
SendResize:
    LD A,(ScrCols)
    LD (Request+4),A
    LD A,(ScrRows)
    LD (Request+5),A
    LD A,X6_RESIZE
    LD B,2
    JP Ask

; ConnectDefault: the host's default connection. USE DEFAULT stages its
; host, port, user and key in slot 1 on the host; AF-AGENT adds the screen's size
; and, for a password login, the password typed now, and opens it.
; Clobbers everything.
ConnectDefault:
    LD DE,DefaultIs
    CALL Print
    LD HL,DefText
    CALL PrintZ
    CALL Crlf
    CALL EnsureDriver
    RET NZ
    LD A,(x6_reply+7)
    OR A
    LD DE,GatewayOff
    JP Z,Print
    LD A,X6UseDefault
    LD B,0
    CALL Ask
    RET NZ
; The screen the argument chose (ForceHc or ForceVga); where the X2 is not
; there, the HC console, as ChooseScreen says.
    CALL ChooseScreen
    LD A,(DefLogin)
    OR A
    JR NZ,ConnectDefaultSize
    LD DE,AskPassword
    CALL Print
    CALL ReadSecret
    CALL Crlf
ConnectDefaultSize:
    CALL SendSize
    JP NZ,WipeSecret
    LD A,(DefLogin)
    OR A
    JP NZ,ConnectGo
    LD HL,Secret
    LD C,5
    CALL ParamText
    PUSH AF
    CALL WipeSecret
    POP AF
    RET NZ
    JP ConnectGo

ConnectGo:
    LD A,X6_OPEN
    LD B,0
    CALL Ask
    RET NZ
; STATUS until open (2). Connecting (1) waits, and a key gives up; closed by
; the peer (3), failed (4) or closed (5) prints the runtime's reason.
    LD HL,ConnPolls
    LD (Polls),HL
ConnectWait:
    CALL BiosConst
    OR A
    JR NZ,ConnectAbort
    LD A,X6_STATUS
    LD B,0
    CALL Ask
    JP NZ,CloseSlot
    LD A,(x6_reply+4)
    CP 2
    JR Z,ConnectOpen
    CP 1
    JR NZ,ConnectFailed
    CALL Pause
    LD HL,(Polls)
    DEC HL
    LD (Polls),HL
    LD A,H
    OR L
    JR NZ,ConnectWait
    LD DE,StillConnecting
    CALL Print
    JP CloseSlot
ConnectAbort:
    CALL BiosConin
    LD DE,GaveUp
    CALL Print
    JP CloseSlot
ConnectFailed:
    CALL PrintReason
    JP CloseSlot
ConnectOpen:
    CALL PrintReason
    JP Terminal

; EnsureDriver: HELLO through the X6 driver; when nothing answers, start the
; driver as NETX6 does (x6.start.inc) and HELLO again. Out: Z with the HELLO
; reply in x6_reply; NZ when there is no X6 network to reach, the reason
; printed unless DriverQuiet. Clobbers everything.
EnsureDriver:
    CALL HelloDriver
    RET Z
    CP 0xFE
    JR NZ,EnsureHelloRefused
    CALL x6_start
    CP 2
    JR NC,EnsureNoNetwork
    OR A
    JR NZ,EnsureAgain
    LD DE,DriverStarted
    CALL Print
EnsureAgain:
    CALL HelloDriver
    RET Z
    CP 0xFE
    JR NZ,EnsureHelloRefused
    LD DE,NoDriver
    JR EnsureSay
EnsureHelloRefused:
    LD DE,HelloRefused
    JR EnsureSay
EnsureNoNetwork:
    CP 8
    JR Z,EnsureStep
    SUB 2
    ADD A,A
    LD E,A
    LD D,0
    LD HL,StartTexts
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
EnsureSay:
    LD A,(DriverQuiet)
    OR A
    CALL Z,Print
    OR 1
    RET
; A root step refused: "AF-AGENT: THE X5 REFUSED <STEP>, CODE <nn>."
EnsureStep:
    LD A,(DriverQuiet)
    OR A
    JR NZ,EnsureStepQuiet
    LD DE,StepRefused
    CALL Print
    LD DE,(x6s_step)
    CALL Print
    LD DE,CodeText
    CALL Print
    LD A,(x6s_code)
    CALL Hex8
    LD DE,EndText
    CALL Print
EnsureStepQuiet:
    OR 1
    RET

; HelloDriver: HELLO (slot 0). Out: as X6Do.
HelloDriver:
    LD A,X6_HELLO
    LD B,0
    LD C,0
    JP X6DoOn

; Hex8: A as two hex digits on the console. Clobbers A.
Hex8:
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    CALL Hex4
    POP AF
Hex4:
    AND 0x0F
    ADD A,'0'
    CP '9'+1
    JP C,PutC
    ADD A,7
    JP PutC

; PrintReason: "AF-AGENT: " and the STATUS reply's reason text, then the line end.
; Clobbers everything.
PrintReason:
    LD DE,Prefix
    CALL Print
    LD A,(x6_reply+3)
    SUB 3
    JR C,PrintReasonEnd
    JR Z,PrintReasonEnd
    LD B,A
    LD HL,x6_reply+7
PrintReasonByte:
    LD A,(HL)
    CALL PutC
    INC HL
    DJNZ PrintReasonByte
PrintReasonEnd:
    JP Crlf

; CloseSlot: CLOSE; quiet. Clobbers everything.
CloseSlot:
    LD A,X6_CLOSE
    LD B,0
    JP X6Do

; ParamText: PARAM field C with the zero-ended text at HL, in pieces of at
; most 59 bytes (each PARAM of a text field appends). An empty text sends
; nothing. Out: Z when every piece was taken. Clobbers everything.
ParamText:
    LD A,C
    LD (ParamField),A
ParamTextPiece:
    LD A,(HL)
    OR A
    RET Z
    LD DE,Request+5
    LD B,0
ParamTextByte:
    LD A,(HL)
    OR A
    JR Z,ParamTextSend
    LD (DE),A
    INC HL
    INC DE
    INC B
    LD A,B
    CP 59
    JR C,ParamTextByte
ParamTextSend:
    PUSH HL
    LD A,(ParamField)
    LD (Request+4),A
    INC B
    LD A,X6_PARAM
    CALL Ask
    POP HL
    RET NZ
    JR ParamTextPiece

; WipeSecret: the password is gone from memory once the card has it.
; Clobbers A, BC, DE, HL.
WipeSecret:
    LD HL,Secret
    LD DE,Secret+1
    LD BC,SecretMax
    LD (HL),0
    LDIR
    LD HL,Request
    LD DE,Request+1
    LD BC,63
    LD (HL),0
    LDIR
    RET

; ---------------------------------------------------------------------------
; Ask: one X6 request on the slot. A = op, B = payload length (the payload
; already at Request+4). Out: Z when the reply's result is 0; otherwise the
; refusal has been printed ("AF-AGENT: <OP> REFUSED: <WHY>.") and NZ. Clobbers
; everything.
Ask:
    LD (AskOp),A
    CALL X6Do
    RET Z
    CP 0xFE
    JR Z,AskNoDriver
    PUSH AF
    LD DE,Prefix
    CALL Print
    LD A,(AskOp)
    LD DE,OpNames
    CALL NameOf
    CALL Print
    LD DE,RefusedText
    CALL Print
    POP AF
    LD DE,ResultNames
    CALL NameOf
    CALL Print
    LD DE,EndText
    CALL Print
    OR 1
    RET
AskNoDriver:
    LD DE,NoDriver
    CALL Print
    OR 1
    RET

; X6Do: one X6 request, quiet. A = op, B = payload length. Out: A = the
; reply's result (0 OK), or 0xFE when the driver did not answer; Z when 0.
; Clobbers everything.
X6Do:
    LD C,Slot
; X6DoOn: the same on slot C (DEFAULT and HELLO name slot 0).
X6DoOn:
    LD HL,Request
    LD (HL),1
    INC HL
    LD (HL),A
    INC HL
    LD (HL),B
    INC HL
    LD (HL),C
    LD A,B
    ADD A,4
    LD D,A
    LD HL,Request
    CALL x6_call
    OR A
    LD A,0xFE
    RET NZ
    LD A,(x6_reply+2)
    OR A
    RET

; NameOf: DE = a list of eight '$'-ended names, A = the index (its low 3
; bits). Out: DE = that name. Clobbers A, B.
NameOf:
    AND 0x07
    OR A
    RET Z
    LD B,A
NameSkip:
    LD A,(DE)
    INC DE
    CP '$'
    JR NZ,NameSkip
    DJNZ NameSkip
    RET

; ===========================================================================
; The session. The screen model holds what the remote program drew: a glyph
; byte (ASCII, or a semigraphic code with bit 7) and an attribute byte (ink
; bits 0-2, paper 3-5, inverse 6) per cell, Rows x Cols. Row/Col is the
; remote's cursor; HcRow/HcCol where the HC console's cursor is (0xFF:
; unknown, so the next draw addresses it), HcAttr what was last set on it.
Terminal:
    CALL TermReset
TermLoop:
    CALL KeyPoll
    LD A,(Quit)
    OR A
    JP NZ,TermQuit
    LD A,(SendLen)
    OR A
    JR Z,TermRecv
    LD C,A
    LD B,0
    LD HL,SendBuf
    LD DE,Request+4
    LDIR
    LD A,(SendLen)
    LD B,A
    LD A,X6_SEND
    CALL X6Do
    JR Z,TermSent
    CP X6Busy
    JP NZ,TermEnded
    JR TermRecv
TermSent:
    XOR A
    LD (SendLen),A
TermRecv:
    LD A,RecvMax
    LD (Request+4),A
    LD A,X6_RECV
    LD B,1
    CALL X6Do
    JP NZ,TermEnded
    LD A,(x6_reply+3)
    OR A
    JR Z,TermIdle
    LD (FeedLeft),A
    LD HL,x6_reply+4
    LD DE,RxCopy
    LD C,A
    LD B,0
    LDIR
    LD HL,RxCopy
    LD (FeedPtr),HL
    LD A,(VgaMode)
    OR A
    JR Z,TermFeed
    CALL VgaHideCursor
    LD HL,VgaBatches
    INC (HL)
    LD A,(HL)
    CP 8
    JR C,TermFeed
    LD (HL),0
    CALL VgaPresent
TermFeed:
    LD HL,(FeedPtr)
    LD A,(HL)
    INC HL
    LD (FeedPtr),HL
    CALL Feed
    LD HL,FeedLeft
    DEC (HL)
    JR NZ,TermFeed
    JP TermLoop
; Nothing came: show the cursor where the remote has it, and see whether
; the session is still open (a closed one may still hold bytes to read).
TermIdle:
    CALL TermModePoll
    CALL SyncCursor
    LD A,X6_STATUS
    LD B,0
    CALL X6Do
    JP NZ,TermLost
    LD A,(x6_reply+4)
    CP 2
    JP Z,TermLoop
    LD HL,(x6_reply+5)
    LD A,H
    OR L
    JP NZ,TermLoop
    CALL TermRestore
    CALL PrintReason
    JP CloseSlot

; TermModePoll: a host can change the X2 mode while SSH owns the console.
; Re-read the mode (BDOS 115, or the card's 0xB2 receipt where the BDOS has
; no such function) only on idle, then clear the active-only model and
; report a changed geometry to the SSH peer. Clobbers everything.
TermModePoll:
    LD A,(VgaMode)
    OR A
    RET Z
    LD A,(LastMode)
    LD (PreviousMode),A
    CALL ReadVgaMode
    LD A,(LastMode)
    LD B,A
    LD A,(PreviousMode)
    CP B
    RET Z
    XOR A
    LD (VgaCursorShown),A
    LD (Row),A
    LD (Col),A
    LD (Top),A
    LD (WrapNext),A
    LD A,(LastRow)
    LD (Bot),A
    CALL ClearAll
    JP SendResize
TermEnded:
    CP 0xFE
    JR Z,TermLost
    CALL TermRestore
    LD A,X6_STATUS
    LD B,0
    CALL X6Do
    CALL PrintReason
    JP CloseSlot
TermLost:
    CALL TermRestore
    LD DE,DriverLost
    JP Print
TermQuit:
    CALL CloseSlot
    CALL TermRestore
    LD DE,Disconnected
    JP Print

; TermReset: a fresh terminal: defaults, the whole screen cleared in the
; session's colours. Clobbers everything.
TermReset:
    XOR A
    LD (Row),A
    LD (Col),A
    LD (Top),A
    LD (WrapNext),A
    LD (Decckm),A
    LD (G0),A
    LD (G1),A
    LD (Gl),A
    LD (PState),A
    LD (Utf8Need),A
    LD (SendLen),A
    LD (Quit),A
    LD (PrefixPending),A
    LD (HcAttrOk),A
    LD (SavRow),A
    LD (SavCol),A
    LD (Bold),A
    LD (VgaCursorShown),A
    LD (VgaCursorOff),A
    LD (VgaBatches),A
    LD (InAlt),A
    LD A,(LastRow)
    LD (Bot),A
    LD A,1
    LD (AutoWrap),A
    LD A,SessAttr
    LD (CurAttr),A
    LD (SavAttr),A
    LD A,' '
    LD (LastGlyph),A
    LD A,(VgaMode)
    OR A
    JR Z,TermResetHc
    CALL VgaStart
    JR TermResetScreen
TermResetHc:
    CALL BorderSession
TermResetScreen:
    CALL CursorShow
    JP ClearAll

; BorderSession / BorderCpm: the HC screen's border black around the
; session, CP/M's white again after it (ESC Q n).
BorderSession:
    LD A,'0'
    JR BorderSet
BorderCpm:
    LD A,(CpmBorder)
    ADD A,'0'
BorderSet:
    PUSH AF
    LD A,'Q'
    CALL EscOut
    POP AF
    JP Out

; TermRestore: the console as CP/M had it: its colours, normal glyphs, the
; cursor on, and the cursor on a new line below the session's last screen.
; Clobbers everything.
TermRestore:
    LD A,(VgaMode)
    OR A
    JR Z,TermRestoreHc
; On the VGA the last screen stays, without the cursor; the HC console was
; not touched.
    CALL VgaHideCursor
    JP VgaPresent
TermRestoreHc:
    CALL BorderCpm
    LD A,(CpmState)
    CALL EmitAttr
    CALL CursorShow
    LD D,HcRows-1
    LD E,0
    CALL MoveHc
    LD A,Cr
    CALL Out
    LD A,Lf
    JP Out

; ---------------------------------------------------------------------------
; KeyPoll: the keys typed since the last look, into SendBuf, while it has
; room for a whole key sequence. Clobbers everything.
KeyPoll:
    LD A,(SendLen)
    CP SendRoom
    RET NC
    CALL BiosConst
    OR A
    RET Z
    CALL BiosConin
    CALL KeyIn
    LD A,(Quit)
    OR A
    RET NZ
    JR KeyPoll

; KeyIn: one key (A). The arrows and the ^] prefix are turned into what an
; xterm sends; everything else goes as it is. Clobbers everything.
KeyIn:
    LD C,A
    LD A,(PrefixPending)
    OR A
    JR NZ,KeyPrefixed
    LD A,C
    CP PrefixKey
    JR NZ,KeyPlain
    LD A,1
    LD (PrefixPending),A
    RET
KeyPlain:
    LD B,'A'
    CP 0x05
    JR Z,KeyCursor
    LD B,'B'
    CP 0x18
    JR Z,KeyCursor
    LD B,'C'
    CP 0x04
    JR Z,KeyCursor
    LD B,'D'
    CP 0x13
    JR Z,KeyCursor
    JP SendAdd
; An arrow, Home or End: ESC [ x, or ESC O x in application cursor mode.
KeyCursor:
    LD A,Esc
    CALL SendAdd
    LD A,(Decckm)
    OR A
    LD A,'['
    JR Z,KeyCursorIntro
    LD A,'O'
KeyCursorIntro:
    CALL SendAdd
    LD A,B
    JP SendAdd
KeyPrefixed:
    XOR A
    LD (PrefixPending),A
    LD A,C
    SUB '0'
    CP 10
    JR C,KeyFunction
    LD A,C
    OR 0x20
    CP 'q'
    JR Z,KeyQuit
    LD B,'H'
    CP 'h'
    JR Z,KeyCursor
    LD B,'F'
    CP 'e'
    JR Z,KeyCursor
    LD HL,KeyPgUp
    CP 'p'
    JR Z,KeyString
    LD HL,KeyPgDn
    CP 'n'
    JR Z,KeyString
    LD HL,KeyIns
    CP 'i'
    JR Z,KeyString
    LD HL,KeyDel
    CP 'x'
    JR Z,KeyString
    LD A,C
    JP SendAdd
KeyQuit:
    LD A,1
    LD (Quit),A
    RET
; 1..9 are F1..F9, 0 is F10: xterm's sequences (FKeys, one pointer each).
KeyFunction:
    OR A
    JR NZ,KeyFunctionN
    LD A,10
KeyFunctionN:
    DEC A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,FKeys
    ADD HL,DE
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
KeyString:
    JP SendStr

; SendAdd: A to SendBuf when there is room. Keeps BC, DE, HL.
SendAdd:
    PUSH HL
    PUSH AF
    LD A,(SendLen)
    CP SendMax
    JR NC,SendAddFull
    LD HL,SendBuf
    ADD A,L
    LD L,A
    JR NC,SendAddPut
    INC H
SendAddPut:
    POP AF
    LD (HL),A
    LD HL,SendLen
    INC (HL)
    POP HL
    RET
SendAddFull:
    POP AF
    POP HL
    RET

; SendStr: the zero-ended text at HL to SendBuf. Clobbers A, HL.
SendStr:
    LD A,(HL)
    OR A
    RET Z
    CALL SendAdd
    INC HL
    JR SendStr

; SendDec: A (0..255) in decimal to SendBuf. Clobbers A, BC.
SendDec:
    LD B,'0'-1
SendDec100:
    INC B
    SUB 100
    JR NC,SendDec100
    ADD A,100
    LD C,A
    LD A,B
    CP '0'
    JR Z,SendDecTens
    CALL SendAdd
    LD B,'0'-1
    LD A,C
SendDec10Forced:
    INC B
    SUB 10
    JR NC,SendDec10Forced
    ADD A,10
    LD C,A
    LD A,B
    CALL SendAdd
    JR SendDecUnits
SendDecTens:
    LD B,'0'-1
    LD A,C
SendDec10:
    INC B
    SUB 10
    JR NC,SendDec10
    ADD A,10
    LD C,A
    LD A,B
    CP '0'
    CALL NZ,SendAdd
SendDecUnits:
    LD A,C
    ADD A,'0'
    JP SendAdd

; ===========================================================================
; Feed: one byte of the remote's output, through the parser. Clobbers
; everything.
Feed:
    LD C,A
    LD A,(PState)
    OR A
    JP Z,FeedGround
    LD A,C
    CP 0x18
    JR Z,FeedCancel
    CP CtrlZ
    JR Z,FeedCancel
    LD A,(PState)
    CP StEsc
    JP Z,FeedEsc
    CP StCsi
    JP Z,FeedCsi
    CP StOsc
    JP Z,FeedOsc
    CP StCharset
    JP Z,FeedCharset
    CP StOscEsc
    JP Z,FeedOscEsc
; StSkip: one byte swallowed.
FeedCancel:
    XOR A
    LD (PState),A
    RET

; FeedGround: text, controls, UTF-8.
FeedGround:
    LD A,(Utf8Need)
    OR A
    JR Z,GroundNew
    LD A,C
    AND 0xC0
    CP 0x80
    JR NZ,GroundBroken
    LD HL,(Utf8Cp)
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD A,C
    AND 0x3F
    OR L
    LD L,A
    LD (Utf8Cp),HL
    LD HL,Utf8Need
    DEC (HL)
    RET NZ
    JP PrintCp
GroundBroken:
    XOR A
    LD (Utf8Need),A
    PUSH BC
    LD A,'?'
    CALL PutGlyph
    POP BC
GroundNew:
    LD A,C
    CP 0x20
    JP C,Control
    CP 0x7F
    JP C,PrintAscii
    RET Z
    CP 0xC0
    JR C,GroundStray
    LD B,1
    LD D,0x1F
    CP 0xE0
    JR C,GroundLead
    LD B,2
    LD D,0x0F
    CP 0xF0
    JR C,GroundLead
    LD B,3
    LD D,0x07
    CP 0xF8
    JR C,GroundLead
GroundStray:
    LD A,'?'
    JP PutGlyph
GroundLead:
    AND D
    LD L,A
    LD H,0
    LD (Utf8Cp),HL
    LD A,B
    LD (Utf8Need),A
    CP 3
    LD A,0
    JR NZ,GroundLeadBig
    INC A
GroundLeadBig:
    LD (Utf8Big),A
    RET

; Control: a C0 control in A.
Control:
    CP Esc
    JR Z,ControlEsc
    CP Cr
    JR Z,ControlCr
    CP Lf
    JP Z,LineFeed
    CP 0x0B
    JP Z,LineFeed
    CP 0x0C
    JP Z,LineFeed
    CP 0x08
    JR Z,ControlBs
    CP 0x09
    JP Z,TabForward
    CP 0x07
    JP Z,Out
    CP 0x0E
    JR Z,ControlSo
    CP 0x0F
    RET NZ
    XOR A
    LD (Gl),A
    RET
ControlSo:
    LD A,1
    LD (Gl),A
    RET
ControlEsc:
    XOR A
    LD (Utf8Need),A
    LD A,StEsc
    LD (PState),A
    RET
ControlCr:
    XOR A
    LD (Col),A
    LD (WrapNext),A
    RET
ControlBs:
    XOR A
    LD (WrapNext),A
    LD A,(Col)
    OR A
    RET Z
    DEC A
    LD (Col),A
    RET

; FeedEsc: the byte after ESC.
FeedEsc:
    XOR A
    LD (PState),A
    LD A,C
    CP '['
    JR Z,EscCsi
    CP ']'
    JR Z,EscString
    CP 'P'
    JR Z,EscString
    CP 'X'
    JR Z,EscString
    CP '^'
    JR Z,EscString
    CP '_'
    JR Z,EscString
    CP '('
    JR Z,EscG0
    CP ')'
    JR Z,EscG1
    CP '*'
    JR Z,EscSkip
    CP '+'
    JR Z,EscSkip
    CP '#'
    JR Z,EscSkip
    CP 'N'
    JR Z,EscSkip
    CP 'O'
    JR Z,EscSkip
    CP ' '
    JR Z,EscSkip
    CP '%'
    JR Z,EscSkip
    CP '7'
    JP Z,SaveCursor
    CP '8'
    JP Z,RestoreCursor
    CP 'D'
    JP Z,LineFeed
    CP 'E'
    JR Z,EscNel
    CP 'M'
    JP Z,ReverseIndex
    CP 'c'
    JP Z,TermReset
    CP Esc
    RET NZ
    LD A,StEsc
    LD (PState),A
    RET
EscCsi:
    LD A,StCsi
    LD (PState),A
    XOR A
    LD (NParam),A
    LD (CsiPriv),A
    LD (CsiInter),A
    LD (CsiDigit),A
    LD H,A
    LD L,A
    LD (ParamCur),HL
    RET
EscString:
    LD A,StOsc
    LD (PState),A
    RET
EscG0:
    XOR A
    JR EscCharset
EscG1:
    LD A,1
EscCharset:
    LD (CharsetFor),A
    LD A,StCharset
    LD (PState),A
    RET
EscSkip:
    LD A,StSkip
    LD (PState),A
    RET
EscNel:
    XOR A
    LD (Col),A
    JP LineFeed

; FeedCharset: ESC ( x or ESC ) x: '0' is DEC line drawing, anything else
; ASCII.
FeedCharset:
    XOR A
    LD (PState),A
    LD A,C
    SUB '0'
    JR Z,FeedCharsetIs
    LD A,1
FeedCharsetIs:
    XOR 1
    LD B,A
    LD A,(CharsetFor)
    OR A
    LD A,B
    JR NZ,FeedCharsetG1
    LD (G0),A
    RET
FeedCharsetG1:
    LD (G1),A
    RET

; FeedOsc: an OSC, DCS, SOS, PM or APC string, swallowed up to BEL or ST.
FeedOsc:
    LD A,C
    CP 0x07
    JR Z,FeedOscEnd
    CP Esc
    RET NZ
    LD A,StOscEsc
    LD (PState),A
    RET
FeedOscEnd:
    XOR A
    LD (PState),A
    RET
; ESC inside such a string: '\' ends it (ST); anything else starts a new
; escape sequence with that byte.
FeedOscEsc:
    LD A,C
    CP 0x5C
    JR Z,FeedOscEnd
    JP FeedEsc

; FeedCsi: parameters, then the final byte.
FeedCsi:
    LD A,C
    CP Esc
    JR Z,CsiEsc
    SUB '0'
    CP 10
    JR C,CsiDigitIn
    LD A,C
    CP ';'
    JR Z,CsiSeparator
    CP ':'
    JR Z,CsiSeparator
    CP 0x3C
    JR C,CsiNotPriv
    CP 0x40
    JR NC,CsiNotPriv
; '<' '=' '>' '?': a private marker, if it comes first.
    LD A,(NParam)
    LD B,A
    LD A,(CsiDigit)
    OR B
    RET NZ
    LD A,C
    LD (CsiPriv),A
    RET
CsiNotPriv:
    CP 0x20
    RET C
    CP 0x30
    JR NC,CsiFinalMaybe
    LD A,1
    LD (CsiInter),A
    RET
CsiFinalMaybe:
    CP 0x40
    RET C
    XOR A
    LD (PState),A
    LD A,(CsiDigit)
    LD B,A
    LD A,(NParam)
    OR B
    CALL NZ,StoreParam
    LD A,(CsiInter)
    OR A
    RET NZ
    LD A,(CsiPriv)
    OR A
    JP NZ,CsiPrivate
    LD A,C
    LD HL,CsiTable
CsiFind:
    LD B,(HL)
    INC HL
    INC B
    DEC B
    RET Z
    CP B
    JR Z,CsiFound
    INC HL
    INC HL
    JR CsiFind
CsiFound:
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    JP (HL)
CsiEsc:
    LD A,StEsc
    LD (PState),A
    RET
CsiDigitIn:
    LD B,A
    LD A,1
    LD (CsiDigit),A
    LD HL,(ParamCur)
    LD A,H
    OR A
    RET NZ
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    LD E,B
    LD D,0
    ADD HL,DE
    LD (ParamCur),HL
    RET
CsiSeparator:
StoreParam:
    LD A,(NParam)
    CP 16
    JR NC,StoreParamDone
    LD E,A
    LD D,0
    INC A
    LD (NParam),A
    LD HL,Params
    ADD HL,DE
    LD DE,(ParamCur)
    LD A,D
    OR A
    LD A,E
    JR Z,StoreParamPut
; A value past 255 is kept as 255, except the DEC modes 1047, 1048 and
; 1049, which are kept as 247, 248 and 249.
    LD A,D
    CP 0x04
    LD A,255
    JR NZ,StoreParamPut
    LD A,E
    SUB 0x17
    CP 3
    LD A,255
    JR NC,StoreParamPut
    LD A,E
    ADD A,247-0x17
StoreParamPut:
    LD (HL),A
StoreParamDone:
    LD HL,0
    LD (ParamCur),HL
    XOR A
    LD (CsiDigit),A
    RET

; Param0/Param1: the first / second parameter, 0 when absent. P0Def/P1Def:
; the same, 1 for 0. Out: A. Clobbers HL.
Param0:
    LD A,(NParam)
    OR A
    RET Z
    LD A,(Params)
    RET
Param1:
    LD A,(NParam)
    CP 2
    LD A,0
    RET C
    LD A,(Params+1)
    RET
P0Def:
    CALL Param0
    OR A
    RET NZ
    INC A
    RET
P1Def:
    CALL Param1
    OR A
    RET NZ
    INC A
    RET

; The CSI finals: the byte, then the handler.
CsiTable:
    DB 'A'
    DW CsiCuu
    DB 'B'
    DW CsiCud
    DB 'e'
    DW CsiCud
    DB 'C'
    DW CsiCuf
    DB 'a'
    DW CsiCuf
    DB 'D'
    DW CsiCub
    DB 'E'
    DW CsiCnl
    DB 'F'
    DW CsiCpl
    DB 'G'
    DW CsiCha
    DB '`'
    DW CsiCha
    DB 'd'
    DW CsiVpa
    DB 'H'
    DW CsiCup
    DB 'f'
    DW CsiCup
    DB 'J'
    DW CsiEd
    DB 'K'
    DW CsiEl
    DB 'X'
    DW CsiEch
    DB '@'
    DW CsiIch
    DB 'P'
    DW CsiDch
    DB 'L'
    DW CsiIl
    DB 'M'
    DW CsiDl
    DB 'S'
    DW CsiSu
    DB 'T'
    DW CsiSd
    DB 'm'
    DW CsiSgr
    DB 'r'
    DW CsiStbm
    DB 's'
    DW SaveCursor
    DB 'u'
    DW RestoreCursor
    DB 'n'
    DW CsiDsr
    DB 'c'
    DW CsiDa
    DB 'b'
    DW CsiRep
    DB 'I'
    DW CsiCht
    DB 'Z'
    DW CsiCbt
    DB 0

; Cursor movement. Up and down stop at the scroll region's edge when the
; cursor is inside it, at the screen's otherwise.
CsiCuu:
    CALL P0Def
    LD B,A
CursorUp:
    LD A,(Top)
    LD C,A
    LD A,(Row)
    CP C
    JR NC,CursorUpLimit
    LD C,0
CursorUpLimit:
    SUB B
    JR C,CursorUpClamp
    CP C
    JR NC,CursorUpSet
CursorUpClamp:
    LD A,C
CursorUpSet:
    LD (Row),A
    XOR A
    LD (WrapNext),A
    RET
CsiCud:
    CALL P0Def
    LD B,A
CursorDown:
    LD A,(Bot)
    LD C,A
    LD A,(Row)
    CP C
    JR C,CursorDownLimit
    JR Z,CursorDownLimit
    PUSH AF
    LD A,(LastRow)
    LD C,A
    POP AF
CursorDownLimit:
    ADD A,B
    JR C,CursorDownClamp
    CP C
    JR C,CursorUpSet
    JR Z,CursorUpSet
CursorDownClamp:
    LD A,C
    JR CursorUpSet
CsiCuf:
    CALL P0Def
    LD B,A
    LD A,(Col)
    ADD A,B
    JR NC,CsiCufFits
    LD A,255
CsiCufFits:
    CALL ClampCol
ColSet:
    LD (Col),A
    XOR A
    LD (WrapNext),A
    RET
CsiCub:
    CALL P0Def
    LD B,A
    LD A,(Col)
    SUB B
    JR NC,ColSet
    XOR A
    JR ColSet
CsiCnl:
    CALL CsiCud
    XOR A
    JR ColSet
CsiCpl:
    CALL CsiCuu
    XOR A
    JR ColSet
CsiCha:
    CALL P0Def
    DEC A
    CALL ClampCol
    JR ColSet
CsiVpa:
    CALL P0Def
    DEC A
    CALL ClampRow
    JP CursorUpSet
CsiCup:
    CALL P0Def
    DEC A
    CALL ClampRow
    LD (Row),A
    CALL P1Def
    DEC A
    CALL ClampCol
    JR ColSet

; ClampCol / ClampRow: A at most the screen's last column / row. Keeps
; everything else.
ClampCol:
    PUSH HL
    LD HL,LastCol
    CP (HL)
    JR C,ClampDone
    LD A,(HL)
ClampDone:
    POP HL
    RET
ClampRow:
    PUSH HL
    LD HL,LastRow
    CP (HL)
    JR C,ClampDone
    LD A,(HL)
    POP HL
    RET

; Tabs every 8 columns.
TabForward:
    LD A,(Col)
    OR 7
    INC A
    CALL ClampCol
    JP ColSet
CsiCht:
    CALL P0Def
    LD B,A
CsiChtLoop:
    PUSH BC
    CALL TabForward
    POP BC
    DJNZ CsiChtLoop
    RET
CsiCbt:
    CALL P0Def
    LD B,A
CsiCbtLoop:
    LD A,(Col)
    OR A
    JR Z,ColSet
    DEC A
    AND 0xF8
    LD (Col),A
    DJNZ CsiCbtLoop
    XOR A
    LD (WrapNext),A
    RET

; ED: 0 below, 1 above, 2 and 3 all.
CsiEd:
    XOR A
    LD (WrapNext),A
    CALL Param0
    CALL RowCol
    OR A
    JP Z,EraseBelow
    DEC A
    JP Z,EraseAbove
    JP ClearAll
; EL: 0 right, 1 left, 2 the line.
CsiEl:
    XOR A
    LD (WrapNext),A
    CALL Param0
    CALL RowCol
    OR A
    JP Z,EraseRight
    DEC A
    JP Z,EraseLeft
    LD E,0
    JP EraseRight

; ECH: n blanks from the cursor, the cursor stays.
CsiEch:
    XOR A
    LD (WrapNext),A
    CALL P0Def
    CALL RowColClamp
    PUSH DE
    PUSH BC
    CALL CellAddr
    POP BC
    PUSH BC
    LD C,B
    LD B,0
    CALL FillCells
    POP BC
    POP DE
    JP RepaintN

; ICH: n blanks in at the cursor, the rest of the line moves right.
CsiIch:
    XOR A
    LD (WrapNext),A
    CALL P0Def
    CALL RowColClamp
    LD A,B
    LD (ShiftBy),A
; Cells to move: Cols - col - n, from the line's end backwards.
    LD A,(ScrCols)
    SUB E
    SUB B
    JR Z,CsiIchFill
    LD (ShiftCount),A
    PUSH DE
    LD A,(LastCol)
    LD E,A
    CALL CellAddr
    LD D,H
    LD E,L
    LD A,(ShiftBy)
    LD C,A
    LD B,0
    OR A
    SBC HL,BC
    LD A,(ShiftCount)
    LD C,A
    PUSH HL
    PUSH DE
    LDDR
    POP HL
    LD BC,(ModelCells)
    ADD HL,BC
    EX DE,HL
    POP HL
    ADD HL,BC
    LD A,(ShiftCount)
    LD C,A
    LD B,0
    LDDR
    POP DE
CsiIchFill:
    PUSH DE
    CALL CellAddr
    LD A,(ShiftBy)
    LD C,A
    LD B,0
    CALL FillCells
    POP DE
    LD A,(ScrCols)
    SUB E
    LD B,A
    JP RepaintN

; DCH: n cells out at the cursor, the rest of the line moves left.
CsiDch:
    XOR A
    LD (WrapNext),A
    CALL P0Def
    CALL RowColClamp
    LD A,B
    LD (ShiftBy),A
    LD A,(ScrCols)
    SUB E
    SUB B
    JR Z,CsiDchFill
    LD (ShiftCount),A
    PUSH DE
    CALL CellAddr
    LD D,H
    LD E,L
    LD A,(ShiftBy)
    LD C,A
    LD B,0
    ADD HL,BC
    LD A,(ShiftCount)
    LD C,A
    PUSH HL
    PUSH DE
    LDIR
    POP HL
    LD BC,(ModelCells)
    ADD HL,BC
    EX DE,HL
    POP HL
    ADD HL,BC
    LD A,(ShiftCount)
    LD C,A
    LD B,0
    LDIR
    POP DE
CsiDchFill:
; The last n cells of the line are blank.
    PUSH DE
    LD A,(ShiftBy)
    LD B,A
    LD A,(ScrCols)
    SUB B
    LD E,A
    CALL CellAddr
    LD A,(ShiftBy)
    LD C,A
    LD B,0
    CALL FillCells
    POP DE
    LD A,(ScrCols)
    SUB E
    LD B,A
    JP RepaintN

; IL / DL: lines in or out at the cursor's row, inside the scroll region;
; the cursor goes to the line's start.
CsiIl:
    CALL P0Def
    LD B,A
CsiIlLoop:
    PUSH BC
    CALL InRegion
    JR C,CsiIlOut
    LD A,(Row)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL ScrollDown
    POP BC
    DJNZ CsiIlLoop
    JR CsiLineHome
CsiIlOut:
    POP BC
    RET
CsiDl:
    CALL P0Def
    LD B,A
CsiDlLoop:
    PUSH BC
    CALL InRegion
    JR C,CsiIlOut
    LD A,(Row)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL ScrollUp
    POP BC
    DJNZ CsiDlLoop
CsiLineHome:
    XOR A
    LD (Col),A
    LD (WrapNext),A
    RET

; InRegion: NC when the cursor's row is inside the scroll region.
InRegion:
    LD A,(Top)
    LD B,A
    LD A,(Row)
    CP B
    RET C
    LD B,A
    LD A,(Bot)
    CP B
    RET

; SU / SD: the scroll region n lines up / down.
CsiSu:
    CALL P0Def
    LD B,A
CsiSuLoop:
    PUSH BC
    LD A,(Top)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL ScrollUp
    POP BC
    DJNZ CsiSuLoop
    RET
CsiSd:
    LD A,(NParam)
    CP 2
    RET NC
    CALL P0Def
    LD B,A
CsiSdLoop:
    PUSH BC
    LD A,(Top)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL ScrollDown
    POP BC
    DJNZ CsiSdLoop
    RET

; DECSTBM: the scroll region (whole screen when empty); the cursor homes.
CsiStbm:
    CALL P0Def
    DEC A
    LD B,A
    CALL Param1
    OR A
    JR NZ,CsiStbmBot
    LD A,(ScrRows)
CsiStbmBot:
    DEC A
    CALL ClampRow
    CP B
    RET C
    RET Z
    LD (Bot),A
    LD A,B
    LD (Top),A
    XOR A
    LD (Row),A
    JP ColSet

; DSR: 5 status, 6 the cursor position.
CsiDsr:
    CALL Param0
    CP 6
    JR Z,CsiDsrCursor
    CP 5
    RET NZ
    LD HL,ReplyOk
    JP SendStr
CsiDsrCursor:
    LD A,Esc
    CALL SendAdd
    LD A,'['
    CALL SendAdd
    LD A,(Row)
    INC A
    CALL SendDec
    LD A,';'
    CALL SendAdd
    LD A,(Col)
    INC A
    CALL SendDec
    LD A,'R'
    JP SendAdd

; DA: a VT100 with advanced video.
CsiDa:
    CALL Param0
    OR A
    RET NZ
    LD HL,ReplyDa
    JP SendStr

; REP: the last glyph n more times.
CsiRep:
    CALL P0Def
    LD B,A
CsiRepLoop:
    PUSH BC
    LD A,(LastGlyph)
    CALL PutGlyph
    POP BC
    DJNZ CsiRepLoop
    RET

; CsiPrivate: CSI ? n h / l (DEC modes) and CSI > c (secondary DA).
CsiPrivate:
    CP '>'
    JR NZ,CsiPrivateDec
    LD A,C
    CP 'c'
    RET NZ
    LD HL,ReplyDa2
    JP SendStr
CsiPrivateDec:
    CP '?'
    RET NZ
    LD A,C
    LD B,1
    CP 'h'
    JR Z,DecModes
    LD B,0
    CP 'l'
    RET NZ
; Each parameter is a mode; B = 1 set, 0 reset.
DecModes:
    LD A,B
    LD (DecSet),A
    XOR A
    LD (DecIndex),A
DecModeNext:
    LD A,(DecIndex)
    LD HL,NParam
    CP (HL)
    RET NC
    INC A
    LD (DecIndex),A
    DEC A
    LD E,A
    LD D,0
    LD HL,Params
    ADD HL,DE
    LD A,(HL)
    LD HL,DecModeNext
    PUSH HL
    LD C,A
    LD A,(DecSet)
    LD B,A
    LD A,C
    CP 1
    JR Z,DecCursorKeys
    CP 7
    JR Z,DecAutoWrap
    CP 25
    JR Z,DecCursor
    CP 47
    JR Z,DecAlt
    CP 247
    JR Z,DecAlt
    CP 248
    JR Z,DecSaveMode
    CP 249
    RET NZ
; 1049: the cursor saved, then the alternate screen; leaving it brings the
; main screen back and the cursor where it was.
    LD A,B
    OR A
    JR Z,DecAlt1049Leave
    CALL SaveCursor
    JP AltEnter
DecAlt1049Leave:
    CALL RestoreCursor
    JP AltLeave
DecAlt:
    LD A,B
    OR A
    JP NZ,AltEnter
    JP AltLeave
DecSaveMode:
    LD A,B
    OR A
    JP NZ,SaveCursor
    JP RestoreCursor

; The active-only model cannot save an alternate screen. Entering one clears
; the live screen; leaving it keeps the resulting contents in place.
AltEnter:
    LD A,(InAlt)
    OR A
    RET NZ
    INC A
    LD (InAlt),A
    JP ClearAll
AltLeave:
    LD A,(InAlt)
    OR A
    RET Z
    XOR A
    LD (InAlt),A
    RET

DecCursorKeys:
    LD A,B
    LD (Decckm),A
    RET
DecAutoWrap:
    LD A,B
    LD (AutoWrap),A
    XOR A
    LD (WrapNext),A
    RET
DecCursor:
    LD A,B
    OR A
    JP NZ,CursorShow
    LD A,(VgaMode)
    OR A
    JR Z,DecCursorHc
    LD A,1
    LD (VgaCursorOff),A
    JP VgaHideCursor
DecCursorHc:
    LD A,Esc
    CALL Out
    LD A,'u'
    JP Out

; CursorShow: the cursor on: the HC console's blinking one (ESC t), or the
; VGA's drawn one. Clobbers A.
CursorShow:
    LD A,(VgaMode)
    OR A
    JR Z,CursorShowHc
    XOR A
    LD (VgaCursorOff),A
    RET
CursorShowHc:
    LD A,Esc
    CALL Out
    LD A,'t'
    JP Out

; SaveCursor / RestoreCursor: position, attribute and character sets.
SaveCursor:
    LD A,(Row)
    LD (SavRow),A
    LD A,(Col)
    LD (SavCol),A
    LD A,(CurAttr)
    LD (SavAttr),A
    LD A,(G0)
    LD (SavG0),A
    LD A,(G1)
    LD (SavG1),A
    LD A,(Gl)
    LD (SavGl),A
    LD A,(Bold)
    LD (SavBold),A
    RET
RestoreCursor:
    LD A,(SavRow)
    LD (Row),A
    LD A,(SavCol)
    LD (Col),A
    LD A,(SavAttr)
    LD (CurAttr),A
    LD A,(SavG0)
    LD (G0),A
    LD A,(SavG1)
    LD (G1),A
    LD A,(SavGl)
    LD (Gl),A
    LD A,(SavBold)
    LD (Bold),A
    XOR A
    LD (WrapNext),A
    RET

; ---------------------------------------------------------------------------
; SGR: colours, bold (as the bright foreground) and inverse; the rest is
; ignored. The attribute keeps ANSI colours: 16 foregrounds (30-37, 90-97),
; 8 backgrounds (40-47; 100-107 as their plain); 256-colour and true colour
; come down to those. The HC console shows the 8 plain ones.
CsiSgr:
    LD A,(NParam)
    OR A
    JP Z,SgrReset
    XOR A
    LD (SgrIndex),A
SgrNext:
    CALL SgrParam
    RET C
    OR A
    JP Z,SgrResetNext
    CP 1
    JP Z,SgrBold
    CP 22
    JP Z,SgrNormal
    CP 7
    JP Z,SgrInverse
    CP 27
    JP Z,SgrPlain
    CP 30
    JR C,SgrNext
    CP 38
    JR C,SgrInk
    JP Z,SgrInkExt
    CP 39
    JP Z,SgrInkDefault
    CP 40
    JR C,SgrNext
    CP 48
    JR C,SgrPaper
    JP Z,SgrPaperExt
    CP 49
    JP Z,SgrPaperDefault
    CP 90
    JR C,SgrNext
    CP 98
    JR C,SgrInkBright
    CP 100
    JR C,SgrNext
    CP 108
    JR NC,SgrNext
    SUB 100-40
SgrPaper:
    SUB 40
SgrPaperSet:
    AND 0x07
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD B,A
    LD A,(CurAttr)
    AND 0x8F
    OR B
    LD (CurAttr),A
    JP SgrNext
SgrInkBright:
    SUB 90-8
    JR SgrInkSet
SgrInk:
    SUB 30
SgrInkSet:
    AND 0x0F
    LD B,A
    LD A,(CurAttr)
    AND 0xF0
    OR B
    LD (CurAttr),A
    JP SgrNext
SgrInkDefault:
    LD A,SessAttr&0x0F
    JR SgrInkSet
SgrPaperDefault:
    LD A,(SessAttr>>4)&0x07
    JR SgrPaperSet
SgrInverse:
    LD A,(CurAttr)
    OR 0x80
    LD (CurAttr),A
    JP SgrNext
SgrPlain:
    LD A,(CurAttr)
    AND 0x7F
    LD (CurAttr),A
    JP SgrNext
SgrBold:
    LD A,1
    LD (Bold),A
    JP SgrNext
SgrNormal:
    XOR A
    LD (Bold),A
    JP SgrNext
SgrReset:
    LD A,SessAttr
    LD (CurAttr),A
    XOR A
    LD (Bold),A
    RET
SgrResetNext:
    CALL SgrReset
    JP SgrNext
SgrInkExt:
    CALL SgrColour
    JP C,SgrNext
    JR SgrInkSet
SgrPaperExt:
    CALL SgrColour
    JP C,SgrNext
    JR SgrPaperSet

; SgrParam: the next SGR parameter. Out: A, NC; C when none is left.
; Clobbers HL, DE.
SgrParam:
    LD A,(SgrIndex)
    LD HL,NParam
    CP (HL)
    CCF
    RET C
    INC A
    LD (SgrIndex),A
    DEC A
    LD E,A
    LD D,0
    LD HL,Params
    ADD HL,DE
    LD A,(HL)
    OR A
    RET

; SgrColour: the rest of 38/48: 5;n or 2;r;g;b. Out: A = the ANSI colour
; (0-15) and NC; C when it does not read. 0-15 are the ANSI colours; 16-255
; go through Colour256; true colour is taken to its nearest cube entry first
; (each component to the cube's six levels 0, 95, 135, 175, 215, 255).
SgrColour:
    CALL SgrParam
    RET C
    CP 5
    JR Z,SgrColour256
    CP 2
    SCF
    RET NZ
    CALL SgrCubeLevel
    RET C
    LD B,A
    ADD A,A
    ADD A,A
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,C
    LD (SgrCube),A
    CALL SgrCubeLevel
    RET C
    LD B,A
    ADD A,A
    ADD A,B
    ADD A,A
    LD HL,SgrCube
    ADD A,(HL)
    LD (HL),A
    CALL SgrCubeLevel
    RET C
    LD HL,SgrCube
    ADD A,(HL)
    ADD A,16
    JR SgrColourIndex
SgrColour256:
    CALL SgrParam
    RET C
SgrColourIndex:
    CP 16
    JR C,SgrColourDone
    SUB 16
    LD E,A
    LD D,0
    LD HL,Colour256
    ADD HL,DE
    LD A,(HL)
SgrColourDone:
    OR A
    RET

; SgrCubeLevel: the next parameter (a true-colour component) as the cube's
; level 0-5. Out: A and NC; C when none is left. Clobbers B, DE, HL.
SgrCubeLevel:
    CALL SgrParam
    RET C
    LD B,0
    CP 48
    JR C,SgrCubeLevelDone
    INC B
    CP 115
    JR C,SgrCubeLevelDone
    INC B
    CP 155
    JR C,SgrCubeLevelDone
    INC B
    CP 195
    JR C,SgrCubeLevelDone
    INC B
    CP 235
    JR C,SgrCubeLevelDone
    INC B
SgrCubeLevelDone:
    LD A,B
    OR A
    RET

; ---------------------------------------------------------------------------
; Text. PrintAscii: A (0x20..0x7E), through DEC line drawing when the
; active set is it.
PrintAscii:
    LD C,A
    LD A,(Gl)
    OR A
    LD A,(G0)
    JR Z,PrintAsciiSet
    LD A,(G1)
PrintAsciiSet:
    OR A
    LD A,C
    JP Z,PutGlyph
    CP 0x5F
    JP C,PutGlyph
    SUB 0x5F
    LD E,A
    LD D,0
    LD HL,DecGraphics
    ADD HL,DE
    LD A,(HL)
    JP PutGlyph

; PrintCp: a decoded UTF-8 character (Utf8Cp, Utf8Big for four bytes).
PrintCp:
    LD A,(Utf8Big)
    OR A
    JR NZ,PrintWide
    LD HL,(Utf8Cp)
    LD A,H
    OR A
    JR NZ,PrintCpHigh
    LD A,L
    CP 0x20
    JR C,PrintCpOther
    CP 0x7F
    JR C,PrintAscii
    JR PrintCpOther
PrintCpHigh:
    CP 0x25
    JR NZ,PrintCpOther
    LD A,L
    CP 0x80
    JR NC,PrintCpBlock
    LD E,A
    LD D,0
    LD HL,BoxDrawing
    ADD HL,DE
    LD A,(HL)
    JP PutGlyph
; The block elements U+2580..U+259F: glyph codes 0x30-0x4F, drawn in their
; own shapes on the VGA and as the nearest semigraphic glyph on the HC
; console (HcBlocks).
PrintCpBlock:
    CP 0xA0
    JR NC,PrintCpOther
    ADD A,0xB0-0x80
    JP PutGlyph
PrintCpOther:
    LD HL,(Utf8Cp)
    CALL FindChar
    JR NC,PrintUnknown
    OR A
    JR Z,PrintWide
    CP 1
    RET Z
    JP PutGlyph
PrintUnknown:
    LD A,'?'
    JP PutGlyph
PrintWide:
    LD A,'?'
    CALL PutGlyph
    LD A,'?'
    JP PutGlyph

; FindChar: HL = a code point. Looks it up in CharRanges (lo, hi, what).
; Out: C and A = what (0 wide, 1 no width, else the glyph); NC when not
; listed. Clobbers BC, DE, HL.
FindChar:
    EX DE,HL
    LD HL,CharRanges
FindCharNext:
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    LD A,B
    OR C
    RET Z
    PUSH HL
    LD H,D
    LD L,E
    OR A
    SBC HL,BC
    POP HL
    JR C,FindCharSkip2
    LD C,(HL)
    INC HL
    LD B,(HL)
    INC HL
    PUSH HL
    LD H,B
    LD L,C
    OR A
    SBC HL,DE
    POP HL
    JR C,FindCharSkip1
    LD A,(HL)
    SCF
    RET
FindCharSkip2:
    INC HL
    INC HL
FindCharSkip1:
    INC HL
    JR FindCharNext

; ---------------------------------------------------------------------------
; PutGlyph: one glyph (A) at the cursor, with the pending wrap of the last
; column, as an xterm does. Clobbers everything.
PutGlyph:
    LD (LastGlyph),A
    PUSH AF
    LD A,(WrapNext)
    OR A
    JR Z,PutGlyphAt
    XOR A
    LD (WrapNext),A
    LD (Col),A
    CALL LineFeed
PutGlyphAt:
    CALL RowCol
    CALL CellAddr
    POP AF
    LD (HL),A
    LD BC,(ModelCells)
    ADD HL,BC
; Bold shows as the bright foreground.
    LD A,(Bold)
    OR A
    LD A,(CurAttr)
    JR Z,PutGlyphAttr
    OR 0x08
PutGlyphAttr:
    LD (HL),A
    CALL DrawCell
    LD HL,LastCol
    LD A,(Col)
    CP (HL)
    JR NC,PutGlyphEdge
    INC A
    LD (Col),A
    RET
PutGlyphEdge:
    LD A,(AutoWrap)
    LD (WrapNext),A
    RET

; LineFeed: down a row, scrolling the region at its bottom. Clobbers
; everything.
LineFeed:
    XOR A
    LD (WrapNext),A
    LD A,(Bot)
    LD B,A
    LD A,(Row)
    CP B
    JR Z,LineFeedScroll
    LD HL,LastRow
    CP (HL)
    RET NC
    INC A
    LD (Row),A
    RET
LineFeedScroll:
    LD A,(Top)
    LD B,A
    LD A,(Bot)
    LD C,A
    JP ScrollUp

; ReverseIndex: up a row, scrolling the region down at its top.
ReverseIndex:
    XOR A
    LD (WrapNext),A
    LD A,(Top)
    LD B,A
    LD A,(Row)
    CP B
    JR Z,ReverseScroll
    OR A
    RET Z
    DEC A
    LD (Row),A
    RET
ReverseScroll:
    LD A,(Bot)
    LD C,A
    JP ScrollDown

; RowCol: D = Row, E = Col. Keeps A.
RowCol:
    PUSH AF
    LD A,(Row)
    LD D,A
    LD A,(Col)
    LD E,A
    POP AF
    RET

; RowColClamp: RowCol, and B = A (a count, 1..) clamped to the cells left on
; the line.
RowColClamp:
    CALL RowCol
    LD B,A
    LD A,(ScrCols)
    SUB E
    CP B
    RET NC
    LD B,A
    RET

; CellAddr: D = row, E = column. Out: HL = the cell's glyph byte (its
; attribute is ModelCells further). Keeps DE. Clobbers A, BC.
CellAddr:
    LD A,D
    CALL TimesStride
    LD C,E
    LD B,0
    ADD HL,BC
    LD BC,ScrGlyphs
    ADD HL,BC
    RET

; TimesStride: HL = A * ModelStride (a row's offset in the model).
; Keeps DE. Clobbers AF, BC.
TimesStride:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD B,H
    LD C,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,BC
    LD A,(ModelStride)
    CP HcModelStride
    RET Z
    ADD HL,HL
    RET

; Times8: HL = A * 8 (a text row's first pixel row). Keeps BC, DE.
Times8:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    RET

; ScreenWidthPixels: HL = the active terminal width in the guest's 4-pixel
; raster. Clobbers A.
ScreenWidthPixels:
    LD A,(ScrCols)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    RET

; FillCells: HL = a glyph cell, BC = a count (1..): that many cells blank,
; in the erase attribute (the current colours, not inverse). Clobbers
; everything.
FillCells:
    PUSH BC
    PUSH HL
    LD (HL),' '
    DEC BC
    LD A,B
    OR C
    JR Z,FillCellsAttr
    LD D,H
    LD E,L
    INC DE
    LDIR
FillCellsAttr:
    POP HL
    LD BC,(ModelCells)
    ADD HL,BC
    POP BC
    LD A,(CurAttr)
    AND 0x7F
    LD (HL),A
    DEC BC
    LD A,B
    OR C
    RET Z
    LD D,H
    LD E,L
    INC DE
    LDIR
    RET

; ---------------------------------------------------------------------------
; Drawing. Two back ends draw the model, as VgaMode says: the HC console
; (its own codes through the BIOS CONOUT, 64 x 24 cells, its 8 colours), or
; the X2 VGA (its command frames: 80 x 30 cells of the console's 4 x 8 font
; on 320 x 240 pixels, 16 foreground and 8 background colours, a drawn
; block cursor).
;
; DrawCell: D = row, E = column: the model's cell, at its place. On the HC
; console the bottom right cell is never drawn (writing it scrolls the
; console). Keeps DE. Clobbers A, BC, HL.
DrawCell:
    LD A,(VgaMode)
    OR A
    JP NZ,VgaCell
    LD A,D
    CP HcRows-1
    JR NZ,DrawCellGo
    LD A,E
    CP HcCols-1
    RET Z
DrawCellGo:
    CALL MoveHc
    CALL CellAddr
    LD A,(HL)
    CP 0xB0
    JR C,DrawCellGlyph
    PUSH HL
    SUB 0xB0
    LD HL,HcBlocks
    ADD A,L
    LD L,A
    JR NC,DrawCellBlock
    INC H
DrawCellBlock:
    LD A,(HL)
    POP HL
DrawCellGlyph:
    PUSH AF
    LD BC,(ModelCells)
    ADD HL,BC
    LD A,(HL)
    CALL HcAttrOf
    LD B,A
    POP AF
    PUSH AF
    AND 0x80
    OR B
    CALL EmitAttr
    POP AF
    AND 0x7F
    CALL Out
    LD A,(HcCol)
    INC A
    CP HcCols
    JR C,DrawCellCol
    LD A,(HcRow)
    INC A
    LD (HcRow),A
    XOR A
DrawCellCol:
    LD (HcCol),A
    RET

; HcAttrOf: A = a cell's attribute. Out: A = the HC console's (ink bits
; 0-2, paper 3-5, inverse 6), the ANSI colours through AnsiColours (bright
; ones as their plain). Ink that comes out the paper's colour (dark grey on
; black is black on black) is white, or black on white paper, so no text
; disappears. Keeps DE, HL. Clobbers BC.
HcAttrOf:
    PUSH HL
    LD C,A
    AND 0x07
    CALL AnsiHc
    LD B,A
    LD A,C
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x07
    CALL AnsiHc
    CP B
    JR NZ,HcAttrOfInk
    LD B,7
    CP 7
    JR NZ,HcAttrOfInk
    LD B,0
HcAttrOfInk:
    ADD A,A
    ADD A,A
    ADD A,A
    OR B
    BIT 7,C
    JR Z,HcAttrOfDone
    OR 0x40
HcAttrOfDone:
    POP HL
    RET

; AnsiHc: ANSI colour A (0..7) as the HC (Spectrum) colour. Clobbers HL.
AnsiHc:
    LD HL,AnsiColours
    ADD A,L
    LD L,A
    JR NC,AnsiHcGot
    INC H
AnsiHcGot:
    LD A,(HL)
    RET

; RepaintN: D = row, E = column, B = a count: that many cells redrawn.
; Clobbers everything.
RepaintN:
    PUSH BC
    CALL DrawCell
    POP BC
    INC E
    DJNZ RepaintN
    RET

; RepaintRow: D = row: the whole row redrawn. Clobbers everything.
RepaintRow:
    LD E,0
    LD A,(ScrCols)
    LD B,A
    JR RepaintN

; MoveHc: D = row, E = column: ESC A r c, unless the console's cursor is
; there already (nothing on the VGA). Keeps BC, DE, HL.
MoveHc:
    LD A,(VgaMode)
    OR A
    RET NZ
    LD A,(HcRow)
    CP D
    JR NZ,MoveHcGo
    LD A,(HcCol)
    CP E
    RET Z
MoveHcGo:
    LD A,D
    LD (HcRow),A
    LD A,E
    LD (HcCol),A
    LD A,Esc
    CALL Out
    LD A,'A'
    CALL Out
    LD A,D
    ADD A,0x20
    CALL Out
    LD A,E
    ADD A,0x20
    JP Out

; SyncCursor: the cursor shown where the remote has it: the HC console's
; own, or the VGA's drawn one (and what was drawn presented).
SyncCursor:
    LD A,(VgaMode)
    OR A
    JP NZ,VgaShowCursor
    CALL RowCol
    JR MoveHc

; EmitAttr: A = the HC console state wanted (ink bits 0-2, paper 3-5,
; inverse 6, semigraphic glyphs 7): only what changed is sent (ESC I, ESC P,
; ESC j/k, ESC p/q). Keeps DE, HL. Clobbers A, BC.
EmitAttr:
    LD C,A
    LD A,(HcAttrOk)
    OR A
    LD A,(HcAttr)
    JR NZ,EmitAttrDiff
    LD A,C
    CPL
EmitAttrDiff:
    XOR C
    LD B,A
    LD A,C
    LD (HcAttr),A
    LD A,1
    LD (HcAttrOk),A
    LD A,B
    AND 0x07
    JR Z,EmitPaper
    LD A,Esc
    CALL Out
    LD A,'I'
    CALL Out
    LD A,C
    AND 0x07
    ADD A,'0'
    CALL Out
EmitPaper:
    LD A,B
    AND 0x38
    JR Z,EmitInverse
    LD A,Esc
    CALL Out
    LD A,'P'
    CALL Out
    LD A,C
    RRCA
    RRCA
    RRCA
    AND 0x07
    ADD A,'0'
    CALL Out
EmitInverse:
    BIT 6,B
    JR Z,EmitSemi
    LD A,Esc
    CALL Out
    LD A,'k'
    BIT 6,C
    JR Z,EmitInverseOut
    LD A,'j'
EmitInverseOut:
    CALL Out
EmitSemi:
    BIT 7,B
    RET Z
    LD A,Esc
    CALL Out
    LD A,'q'
    BIT 7,C
    JR Z,EmitSemiOut
    LD A,'p'
EmitSemiOut:
    JP Out

; EmitErase: the erase state on the HC console (the current colours, normal
; glyphs, not inverse); nothing on the VGA. Keeps DE, HL.
EmitErase:
    LD A,(VgaMode)
    OR A
    RET NZ
    LD A,(CurAttr)
    AND 0x7F
    CALL HcAttrOf
    JP EmitAttr

; EscOut: ESC and A. Keeps BC, DE, HL.
EscOut:
    PUSH AF
    LD A,Esc
    CALL Out
    POP AF
    JP Out

; ScrollUp: B = top, C = bottom: the rows between move up one, the bottom
; row is blank. On the HC console: delete the top row, and when the region
; ends above the last row, insert a row at its bottom, which brings the rows
; below it back. On the VGA: ScrollUp of the region's pixels. Clobbers
; everything.
ScrollUp:
    LD A,B
    LD (STop),A
    LD A,C
    LD (SBot),A
    SUB B
    JR Z,ScrollUpBlank
    CALL TimesStride
    PUSH HL
    LD A,(STop)
    LD D,A
    LD E,0
    CALL CellAddr
    EX DE,HL
    LD HL,(ModelStride)
    ADD HL,DE
    POP BC
    PUSH BC
    PUSH DE
    PUSH HL
    LDIR
    POP HL
    POP DE
    LD BC,(ModelCells)
    ADD HL,BC
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    POP BC
    LDIR
ScrollUpBlank:
    LD A,(SBot)
    LD D,A
    LD E,0
    CALL CellAddr
    LD BC,(ModelStride)
    CALL FillCells
    LD A,(VgaMode)
    OR A
    JP NZ,VgaScrollUp
    CALL EmitErase
    LD A,0xFF
    LD (HcRow),A
    LD A,(STop)
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,0x13
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    LD A,(SBot)
    CP HcRows-1
    RET NC
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,CtrlZ
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    RET

; ScrollDown: B = top, C = bottom: the rows between move down one, the top
; row is blank. On the HC console: insert a row at the top; when the region
; ends above the last row, delete the row below it, which brings the rows
; below back, and redraw the last row, which the insert pushed off. On the
; VGA: copy the region's pixels down a text row and blank the top one.
; Clobbers everything.
ScrollDown:
    LD A,B
    LD (STop),A
    LD A,C
    LD (SBot),A
    SUB B
    JR Z,ScrollDownBlank
    CALL TimesStride
    PUSH HL
    LD A,(SBot)
    LD D,A
    LD A,(ModelStride)
    DEC A
    LD E,A
    CALL CellAddr
    EX DE,HL
    LD HL,(ModelStride)
    XOR A
    SUB L
    LD L,A
    LD A,0
    SBC A,H
    LD H,A
    ADD HL,DE
    POP BC
    PUSH BC
    PUSH DE
    PUSH HL
    LDDR
    POP HL
    POP DE
    LD BC,(ModelCells)
    ADD HL,BC
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    POP BC
    LDDR
ScrollDownBlank:
    LD A,(STop)
    LD D,A
    LD E,0
    CALL CellAddr
    LD BC,(ModelStride)
    CALL FillCells
    LD A,(VgaMode)
    OR A
    JP NZ,VgaScrollDown
    CALL EmitErase
    LD A,0xFF
    LD (HcRow),A
    LD A,(STop)
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,CtrlZ
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    LD A,(SBot)
    CP HcRows-1
    RET NC
    INC A
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,0x13
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    LD D,HcRows-1
    JP RepaintRow

; ClearAll: every cell blank; the HC console cleared (0x1A, cursor home) or
; the VGA cleared to the background. Clobbers everything.
ClearAll:
    LD HL,ScrGlyphs
    LD BC,(ModelCells)
    CALL FillCells
; DeviceClear: the screen itself cleared, the model as it is.
DeviceClear:
    LD A,(VgaMode)
    OR A
    JP NZ,VgaClearAll
    CALL EmitErase
    LD A,CtrlZ
    CALL Out
    XOR A
    LD (HcRow),A
    LD (HcCol),A
    RET

; RepaintAll: the screen cleared to the session's background, then every
; cell that is not a blank in those colours drawn again. Clobbers everything.
RepaintAll:
    LD A,(CurAttr)
    PUSH AF
    LD A,SessAttr
    LD (CurAttr),A
    CALL DeviceClear
    POP AF
    LD (CurAttr),A
    LD D,0
RepaintAllRow:
    LD E,0
RepaintAllCell:
    PUSH DE
    CALL CellAddr
    LD A,(HL)
    CP ' '
    JR NZ,RepaintAllDraw
    LD BC,(ModelCells)
    ADD HL,BC
    LD A,(HL)
    CP SessAttr
    JR Z,RepaintAllNext
RepaintAllDraw:
    POP DE
    PUSH DE
    CALL DrawCell
RepaintAllNext:
    POP DE
    INC E
    LD A,(ScrCols)
    CP E
    JR NZ,RepaintAllCell
    INC D
    LD A,(ScrRows)
    CP D
    JR NZ,RepaintAllRow
    RET

; EraseRight: D = row, E = column: from there to the line's end (ESC B, or
; a filled rectangle). Clobbers everything.
EraseRight:
    PUSH DE
    CALL CellAddr
    LD A,(ScrCols)
    SUB E
    LD C,A
    LD B,0
    CALL FillCells
    POP DE
    LD A,(VgaMode)
    OR A
    JP NZ,VgaEraseRight
    CALL MoveHc
    CALL EmitErase
    LD A,'B'
    JP EscOut

; EraseLeft: D = row, E = column: from the line's start to there, drawn as
; blanks. Clobbers everything.
EraseLeft:
    PUSH DE
    LD B,E
    INC B
    PUSH BC
    LD E,0
    CALL CellAddr
    POP BC
    PUSH BC
    LD C,B
    LD B,0
    CALL FillCells
    POP BC
    POP DE
    LD E,0
    JP RepaintN

; EraseBelow: D = row, E = column: from there to the screen's end (ESC Y,
; or filled rectangles). Clobbers everything.
EraseBelow:
    PUSH DE
    CALL CellAddr
    EX DE,HL
    LD HL,ScrGlyphs
    LD BC,(ModelCells)
    ADD HL,BC
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    EX DE,HL
    CALL FillCells
    POP DE
    LD A,(VgaMode)
    OR A
    JP NZ,VgaEraseBelow
    CALL MoveHc
    CALL EmitErase
    LD A,'Y'
    JP EscOut

; EraseAbove: D = row, E = column: from the screen's start to there.
; Clobbers everything.
EraseAbove:
    LD A,D
    OR A
    JP Z,EraseLeft
    PUSH DE
    CALL TimesStride
    LD B,H
    LD C,L
    LD HL,ScrGlyphs
    CALL FillCells
    POP DE
    LD A,(VgaMode)
    OR A
    JR NZ,EraseAboveVga
    PUSH DE
    LD B,D
    LD D,0
    LD E,0
EraseAboveRow:
    PUSH BC
    CALL MoveHc
    CALL EmitErase
    LD A,'B'
    CALL EscOut
    POP BC
    INC D
    DJNZ EraseAboveRow
    POP DE
    JP EraseLeft
EraseAboveVga:
    PUSH DE
    LD A,D
    CALL Times8
    LD (VgaH),HL
    LD HL,0
    LD (VgaX),HL
    LD (VgaY),HL
    CALL ScreenWidthPixels
    LD (VgaW),HL
    CALL VgaFillErase
    POP DE
    JP EraseLeft

; ---------------------------------------------------------------------------
; The X2 VGA back end.
;
; ChooseScreen: after HELLO (so x6_record holds the machine's identity
; record): the VGA when it was asked for (SSH /V, or a profile of 80
; columns), the machine has the X2 card (capability bit 7) and the console
; font is in RAM at VgaFont; otherwise the HC console. Sets VgaMode,
; ScrCols, ScrRows, LastCol, LastRow. Clobbers everything.
ChooseScreen:
    XOR A
    LD (VgaMode),A
    LD A,(ForceHc)
    OR A
    JR NZ,ChooseHc
    LD A,(ForceVga)
    LD B,A
    LD A,(DefaultMode)
    OR B
    JR NZ,ChooseVga
    LD A,(PCols)
    CP VgaCols
    JR C,ChooseHc
ChooseVga:
    LD A,(x6_record+7)
    BIT 7,A
    JR Z,ChooseNoVga
    LD HL,VgaFont+(0x41-0x20)*8
    LD DE,FontA
    LD B,8
ChooseFont:
    LD A,(DE)
    CP (HL)
    JR NZ,ChooseNoVga
    INC HL
    INC DE
    DJNZ ChooseFont
    LD A,1
    LD (VgaMode),A
    JP ReadVgaMode
ChooseNoVga:
; The default connection takes the VGA when it is there, and says nothing
; when it is not.
    LD A,(DefaultMode)
    OR A
    JR NZ,ChooseHc
    LD DE,NoVga
    CALL Print
ChooseHc:
    LD A,HcCols
    LD B,HcRows
    JR ModeClamp
; ReadVgaMode: read the card's mode through the BDOS 115 call the extended
; guest's MODE implements (E=0xFF: A = the mode 0-2, A = 0xFF without the
; card). The stock CP/M has no function 115 and clobbers A, so probe it
; first with the invalid E=3: BDOS 115 answers the probe with 0xFF (and
; switches nothing, unlike any E below 3), the stock CP/M does not. Where
; the probe misses, the card's own 0xB2 receipt - the same one the call
; reads - is latched straight from the X2 selector port instead. LastMode
; stays 0xFF when nothing answers; ModeGeometry then keeps the legacy 80x30
; terminal, clamped to the model. Clobbers everything.
ReadVgaMode:
    LD A,0
    LD E,3
    LD C,VgaModeFunction
    CALL Bdos
    CP 0xFF
    JR NZ,ReadVgaModeReceipt
    LD A,0xFF
    LD E,0xFF
    LD C,VgaModeFunction
    CALL Bdos
    CP 3
    JR NC,ReadVgaModeReceipt
    LD (LastMode),A
    JR ModeGeometry
ReadVgaModeReceipt:
    LD BC,X2Selector
    LD A,0xB2
    OUT (C),A
    IN A,(C)
    CP 0xB2
    JR NZ,ReadVgaModeUnknown
    IN A,(C)
    CP 1
    JR NZ,ReadVgaModeUnknown
    IN A,(C)
    CP 3
    JR NC,ReadVgaModeUnknown
    LD (LastMode),A
    JR ModeGeometry
ReadVgaModeUnknown:
    LD A,0xFF
    LD (LastMode),A
ModeGeometry:
    LD A,(LastMode)
    CP 0xFF
    JR Z,ModeLegacy
    OR A
    JR Z,ModeZero
    CP 1
    JR Z,ModeOne
    LD A,160
    LD B,64
    JR ModeClamp
ModeZero:
    LD A,40
    LD B,30
    JR ModeClamp
ModeOne:
    LD A,80
    LD B,30
    JR ModeClamp
ModeLegacy:
    LD A,VgaCols
    LD B,VgaRows
ModeClamp:
    LD C,A
    LD A,(ModelStride)
    CP C
    JR NC,ModeColsReady
    LD C,A
ModeColsReady:
    LD A,(ModelRows)
    CP B
    JR NC,ModeRowsReady
    LD B,A
ModeRowsReady:
    LD A,C
ChooseSet:
    LD (ScrCols),A
    DEC A
    LD (LastCol),A
    LD A,B
    LD (ScrRows),A
    DEC A
    LD (LastRow),A
    RET

; VgaStart: the sixteen ANSI colours into palette entries 16-31.
; Clobbers everything.
VgaStart:
    LD HL,VgaRgb
    LD B,0
VgaStartColour:
    PUSH BC
    LD A,B
    ADD A,VgaColours
    LD (VgaPaletteIndex),A
    LD DE,VgaPaletteRgb
    LD BC,3
    LDIR
    PUSH HL
    LD HL,VgaPaletteFrame
    LD D,12
    CALL VgaSend
    POP HL
    POP BC
    INC B
    LD A,B
    CP 16
    JR C,VgaStartColour
    RET

; VgaCell: D = row, E = column: the model's cell as a DrawGlyph. VgaCellAs:
; the same with A as its attribute (the cursor draws the cell inverted).
; Keeps DE. Clobbers A, BC, HL.
VgaCell:
    CALL CellAddr
    LD A,(HL)
    LD (VgaGlyphByte),A
    LD BC,(ModelCells)
    ADD HL,BC
    LD A,(HL)
VgaCellAs:
; The colours: foreground 16 + bits 0-3, background 16 + bits 4-6,
; exchanged for inverse.
    LD C,A
    AND 0x0F
    ADD A,VgaColours
    LD B,A
    LD A,C
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x07
    ADD A,VgaColours
    BIT 7,C
    JR Z,VgaCellPlain
    LD C,B
    LD B,A
    LD A,C
VgaCellPlain:
    LD (VgaGlyphPaper),A
    LD A,B
    LD (VgaGlyphInk),A
; The cell's corner: x = column * 4, y = row * 8.
    LD L,E
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD (VgaGlyphX),HL
    LD A,D
    CALL Times8
    LD (VgaGlyphY),HL
; The glyph's 8 rows, one per byte in the low four bits (the console font,
; or SemiFont for a semigraphic glyph), packed as DrawGlyph's 32-bit word:
; row r in bits 4r..4r+3.
    LD A,(VgaGlyphByte)
    LD C,A
    AND 0x7F
    SUB 0x20
    CALL Times8
    PUSH DE
    LD DE,VgaFont
    BIT 7,C
    JR Z,VgaCellFont
    LD DE,SemiFont
VgaCellFont:
    ADD HL,DE
    LD DE,VgaGlyphRows
    LD B,4
VgaCellPack:
    LD A,(HL)
    AND 0x0F
    LD C,A
    INC HL
    LD A,(HL)
    INC HL
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    OR C
    LD (DE),A
    INC DE
    DJNZ VgaCellPack
    LD HL,VgaGlyphFrame
    LD D,18
    CALL VgaSend
    POP DE
    RET

; VgaShowCursor: the cursor (unless the remote hid it) as the cell drawn
; inverted, then everything drawn presented. Clobbers everything.
VgaShowCursor:
    LD A,(VgaCursorOff)
    LD B,A
    LD A,(VgaCursorShown)
    OR B
    JR NZ,VgaPresentIfDrawn
    CALL RowCol
    LD A,D
    LD (VgaCursorRow),A
    LD A,E
    LD (VgaCursorCol),A
    CALL CellAddr
    LD A,(HL)
    LD (VgaGlyphByte),A
    LD BC,(ModelCells)
    ADD HL,BC
    LD A,(HL)
    XOR 0x80
    CALL VgaCellAs
    LD A,1
    LD (VgaCursorShown),A
VgaPresentIfDrawn:
    LD A,(VgaDirty)
    OR A
    RET Z
; VgaPresent: what was drawn into the X2's back buffer shown.
VgaPresent:
    LD HL,VgaPresentFrame
    LD D,8
    CALL VgaSend
    XOR A
    LD (VgaDirty),A
    RET

; VgaHideCursor: the cell under the drawn cursor as it is. Clobbers
; everything.
VgaHideCursor:
    LD A,(VgaCursorShown)
    OR A
    RET Z
    XOR A
    LD (VgaCursorShown),A
    LD A,(VgaCursorRow)
    LD D,A
    LD A,(VgaCursorCol)
    LD E,A
    JP VgaCell

; VgaScrollUp: ScrollUp of the region STop..SBot by one text row, filled
; with the background. Clobbers everything.
VgaScrollUp:
    XOR A
    LD (VgaCursorShown),A
    LD A,(STop)
    CALL Times8
    LD (VgaScrollY),HL
    LD A,(STop)
    LD B,A
    LD A,(SBot)
    SUB B
    INC A
    CALL Times8
    LD (VgaScrollH),HL
    CALL ScreenWidthPixels
    LD (VgaScrollW),HL
    CALL VgaErasePaper
    LD (VgaScrollPaper),A
    LD HL,VgaScrollFrame
    LD D,19
    JP VgaSend

; VgaScrollDown: the region STop..SBot-1 copied down one text row, then the
; top row filled with the background. Clobbers everything.
VgaScrollDown:
    XOR A
    LD (VgaCursorShown),A
    LD A,(STop)
    LD B,A
    LD A,(SBot)
    SUB B
    JR Z,VgaScrollDownFill
    CALL Times8
    LD (VgaCopyH),HL
    LD A,(STop)
    CALL Times8
    LD (VgaCopySY),HL
    LD DE,8
    ADD HL,DE
    LD (VgaCopyY),HL
    CALL ScreenWidthPixels
    LD (VgaCopyW),HL
    LD HL,VgaCopyFrame
    LD D,20
    CALL VgaSend
VgaScrollDownFill:
    LD A,(STop)
    CALL Times8
    LD (VgaY),HL
    LD HL,0
    LD (VgaX),HL
    CALL ScreenWidthPixels
    LD (VgaW),HL
    LD HL,8
    LD (VgaH),HL
    JP VgaFillErase

; VgaClearAll: the whole VGA screen in the background.
VgaClearAll:
    XOR A
    LD (VgaCursorShown),A
    CALL VgaErasePaper
    LD (VgaClearColour),A
    LD HL,VgaClearFrame
    LD D,9
    JP VgaSend

; VgaEraseRight: D = row, E = column: the rest of that text row filled.
; Clobbers everything but DE.
VgaEraseRight:
    PUSH DE
    LD L,E
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD (VgaX),HL
    LD A,D
    CALL Times8
    LD (VgaY),HL
    LD A,(ScrCols)
    SUB E
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD (VgaW),HL
    LD HL,8
    LD (VgaH),HL
    CALL VgaFillErase
    POP DE
    RET

; VgaEraseBelow: D = row, E = column: the rest of that row and every row
; below filled. Clobbers everything.
VgaEraseBelow:
    CALL VgaEraseRight
    LD A,D
    INC A
    LD B,A
    LD A,(ScrRows)
    SUB B
    RET Z
    RET C
    CALL Times8
    LD (VgaH),HL
    LD A,B
    CALL Times8
    LD (VgaY),HL
    LD HL,0
    LD (VgaX),HL
    CALL ScreenWidthPixels
    LD (VgaW),HL
; VgaFillErase: FillRectangle VgaX, VgaY, VgaW, VgaH in the background.
VgaFillErase:
    CALL VgaErasePaper
    LD (VgaRectColour),A
    LD HL,VgaRectFrame
    LD D,17
    JP VgaSend

; VgaErasePaper: A = the palette entry of the current background.
VgaErasePaper:
    LD A,(CurAttr)
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x07
    ADD A,VgaColours
    RET

; VgaSend: one X2 frame, HL = its bytes, D = its length. Waits until the
; engine is idle and no frame is open, opens one, writes the bytes and
; submits it, as the X2 resident does (x2.resident.asm). IN/OUT (C) put BC
; on the address bus: B selects the command or data port, C is their low
; byte 0x9D. Clobbers A, BC, D, HL.
VgaSend:
    LD A,1
    LD (VgaDirty),A
    LD BC,X2Command
VgaSendWait:
    IN A,(C)
    AND 0x03
    JR NZ,VgaSendWait
    LD A,1
    OUT (C),A
    LD B,X2Data>>8
VgaSendByte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,VgaSendByte
    LD B,X2Command>>8
    LD A,2
    OUT (C),A
    RET

; ---------------------------------------------------------------------------
; The BIOS entries, found from the warm boot vector at 0x0001 (CONST +3,
; CONIN +6, CONOUT +9 from it).
BiosInit:
    LD HL,(1)
    LD DE,3
    ADD HL,DE
    LD (BiosConst+1),HL
    ADD HL,DE
    LD (BiosConin+1),HL
    ADD HL,DE
    LD (BiosConout+1),HL
    RET

; SaveCpmColours: the console's ink, paper and border as CP/M has them, so the
; way out sends them back (green on black on the C: machines). ESC I and ESC P
; change only those bits, so bright stays as it was. Only the HC BIOS, whose
; warm boot entry (0001) names D303, keeps them where this reads; any other
; system keeps black on white. Clobbers A, HL.
SaveCpmColours:
    LD HL,(1)
    LD A,L
    CP 0x03
    RET NZ
    LD A,H
    CP 0xD3
    RET NZ
    DI
    LD A,0xEE
    OUT (HcVideoBank),A
    LD A,(HcBiosAttr)
    LD L,A
    LD A,0xEE
    OUT (HcRamBank),A
    EI
    LD A,L
    AND 0x3F
    LD (CpmState),A
    LD A,(HcBiosBorder)
    RRCA
    RRCA
    RRCA
    AND 0x07
    LD (CpmBorder),A
    RET
BiosConst:
    JP 0
BiosConin:
    JP 0
BiosConout:
    JP 0

; Out: A to the console through the BIOS CONOUT. Keeps BC, DE, HL.
Out:
    PUSH BC
    PUSH DE
    PUSH HL
    LD C,A
    CALL BiosConout
    POP HL
    POP DE
    POP BC
    RET

; ---------------------------------------------------------------------------
; Console text, through BDOS.
;

; ReadSecret: a password typed without echo, through the BIOS (CR ends it,
; BS or DEL takes the last character back), zero-ended in Secret.
; Clobbers everything.
ReadSecret:
    LD HL,Secret
    LD B,0
ReadSecretKey:
    PUSH HL
    PUSH BC
    CALL BiosConin
    POP BC
    POP HL
    CP Cr
    JR Z,ReadSecretEnd
    CP 8
    JR Z,ReadSecretBack
    CP 0x7F
    JR Z,ReadSecretBack
    CP ' '
    JR C,ReadSecretKey
    LD C,A
    LD A,B
    CP SecretMax
    JR NC,ReadSecretKey
    LD (HL),C
    INC HL
    INC B
    JR ReadSecretKey
ReadSecretBack:
    LD A,B
    OR A
    JR Z,ReadSecretKey
    DEC HL
    DEC B
    JR ReadSecretKey
ReadSecretEnd:
    LD (HL),0
    RET

; PrintZ: the zero-ended text at HL. Clobbers A, HL.
PrintZ:
    LD A,(HL)
    OR A
    RET Z
    CALL PutC
    INC HL
    JR PrintZ

; Crlf: end the line. Clobbers A.
Crlf:
    LD A,Cr
    CALL PutC
    LD A,Lf
; PutC: BDOS 2 for the character in A; keeps BC, DE, HL.
PutC:
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,2
    CALL Bdos
    POP HL
    POP DE
    POP BC
    RET

; Print: BDOS 9, DE = text ending in '$'; keeps BC, HL.
Print:
    PUSH BC
    PUSH HL
    LD C,9
    CALL Bdos
    POP HL
    POP BC
    RET

; Pause: about 40,000 T-states of nothing, so a poll gives the host time.
; Clobbers A, BC.
Pause:
    LD BC,1500
PauseLoop:
    DEC BC
    LD A,B
    OR C
    JR NZ,PauseLoop
    RET

; ---------------------------------------------------------------------------
; Words.
Help:
    DB "AF-AGENT: THE HC2000 AGENT CLIENT THROUGH THE X6 NETWORK CARD (IT",Cr,Lf
    DB "STARTS THE DRIVER). IT OPENS THE EMULATOR'S DEFAULT CONNECTION, AND",Cr,Lf
    DB "THE PASSWORD IS ASKED ONLY FOR A PASSWORD LOGIN.",Cr,Lf
    DB "  AF-AGENT 0        THE AGENT ON THE HC CONSOLE, 64 X 24",Cr,Lf
    DB "  AF-AGENT 1        THE AGENT ON THE X2 VGA (80 X 30 IN MODE 1);",Cr,Lf
    DB "                    WITHOUT THE X2 THE 64 X 24 HC CONSOLE IS USED.",Cr,Lf
    DB "  AF-AGENT ?        THIS HELP",Cr,Lf
    DB "KEYS: CS5-CS8 ARE THE ARROWS. ^] (SS+I) THEN: 1-9 0 F1-F10, H HOME,",Cr,Lf
    DB "  E END, P PGUP, N PGDN, I INS, X DEL, Q DISCONNECT; ^] OR AN ARROW",Cr,Lf
    DB "  KEY AFTER ^] IS SENT AS IT IS.",Cr,Lf
    DB "SCREEN: XTERM SUBSET: CURSOR, ERASE, SCROLL REGION, INSERT AND DELETE,",Cr,Lf
    DB "  INVERSE, LINE DRAWING; OTHER UNICODE AS ?. HC CONSOLE 64X24, 8",Cr,Lf
    DB "  COLOURS; X2 VGA, 16 COLOURS ON 8 BACKGROUNDS, BOLD AS BRIGHT.",Cr,Lf,'$'
Usage:        DB "USAGE: AF-AGENT 0 OR 1, AF-AGENT ?",Cr,Lf,'$'
NoMemory:     DB "AF-AGENT: NOT ENOUGH MEMORY.",Cr,Lf,'$'
NoDefault:    DB "AF-AGENT: NO DEFAULT CONNECTION ON THE HOST.",Cr,Lf,'$'
NoVga:        DB "AF-AGENT: NO X2 VGA ON THIS MACHINE; THE 64 X 24 HC SCREEN IS USED.",Cr,Lf,'$'
Connecting:   DB "AF-AGENT: CONNECTING TO $"
AskPassword:  DB "PASSWORD: $"
StillConnecting: DB "AF-AGENT: STILL CONNECTING, GIVING UP.",Cr,Lf,'$'
GaveUp:       DB "AF-AGENT: GAVE UP.",Cr,Lf,'$'
Disconnected: DB "AF-AGENT: DISCONNECTED.",Cr,Lf,'$'
DriverLost:   DB "AF-AGENT: THE X6 DRIVER STOPPED ANSWERING.",Cr,Lf,'$'
GatewayOff:   DB "AF-AGENT: THE GATEWAY IS OFF FOR THIS MACHINE; NOTHING WAS OPENED.",Cr,Lf,'$'
NoDriver:     DB "AF-AGENT: THE X6 DRIVER DOES NOT ANSWER.",Cr,Lf,'$'
DriverStarted: DB "AF-AGENT: X6 DRIVER STARTED ON UNIT 18.",Cr,Lf,'$'
HelloRefused: DB "AF-AGENT: THE X6 CARD REFUSED HELLO.",Cr,Lf,'$'
StepRefused:  DB "AF-AGENT: THE X5 REFUSED $"
CodeText:     DB ", CODE $"
DefaultIs:    DB "AF-AGENT: DEFAULT $"
; StartTexts: x6_start's refusals 2-7.
StartTexts:
    DW StartNotHc,StartNotExtended,StartNoX5,StartNoUnit,StartNoCard,StartCardOwned
StartNotHc:       DB "AF-AGENT: NOT AN HC2000 WITH ITS SUPPLIED BIOS.",Cr,Lf,'$'
StartNotExtended: DB "AF-AGENT: NOT AN EXTENDED HC2000.",Cr,Lf,'$'
StartNoX5:        DB "AF-AGENT: NO X5 ON THIS MACHINE.",Cr,Lf,'$'
StartNoUnit:      DB "AF-AGENT: NO DRIVER UNIT 18 (THE X5 NEEDS 2 DRIVER UNITS).",Cr,Lf,'$'
StartNoCard:      DB "AF-AGENT: NO X6 NETWORK CARD ON THIS MACHINE.",Cr,Lf,'$'
StartCardOwned:   DB "AF-AGENT: THE X6 CARD BELONGS TO ANOTHER DRIVER UNIT.",Cr,Lf,'$'
Prefix:       DB "AF-AGENT: $"
RefusedText:  DB " REFUSED: $"
EndText:      DB ".",Cr,Lf,'$'
OpNames:
    DB "PARAM$","OPEN$","STATUS$","SEND$","RECV$","RESIZE$","CLOSE$","USE DEFAULT$"
ResultNames:
    DB "OK$","INVALID REQUEST$","BUSY$","NO HOST SIDE$","THE GATEWAY IS OFF$"
    DB "NO SUCH SESSION$","NO FREE SESSION$","NOT SUPPORTED$"

; Replies to the remote's questions, and the keys.
ReplyOk:   DB Esc,"[0n",0
ReplyDa:   DB Esc,"[?1;2c",0
ReplyDa2:  DB Esc,"[>0;10;0c",0
KeyPgUp:   DB Esc,"[5~",0
KeyPgDn:   DB Esc,"[6~",0
KeyIns:    DB Esc,"[2~",0
KeyDel:    DB Esc,"[3~",0
KeyF1:     DB Esc,"OP",0
KeyF2:     DB Esc,"OQ",0
KeyF3:     DB Esc,"OR",0
KeyF4:     DB Esc,"OS",0
KeyF5:     DB Esc,"[15~",0
KeyF6:     DB Esc,"[17~",0
KeyF7:     DB Esc,"[18~",0
KeyF8:     DB Esc,"[19~",0
KeyF9:     DB Esc,"[20~",0
KeyF10:    DB Esc,"[21~",0
FKeys:
    DW KeyF1,KeyF2,KeyF3,KeyF4,KeyF5,KeyF6,KeyF7,KeyF8,KeyF9,KeyF10

; AnsiColours: ANSI black, red, green, yellow, blue, magenta, cyan, white
; as HC colours.
AnsiColours:
    DB 0,2,4,6,1,3,5,7

; DecGraphics: DEC special graphics for 0x5F..0x7E.
DecGraphics:
    DB ' ','*',GBK,' ',' ',' ',' ','o'          ; _ ` a b c d e f
    DB '+',' ',' ',GBR,GTR,GTL,GBL,GX           ; g h i j k l m n
    DB GH,GH,GH,GH,'_',GRT,GLT,GBT              ; o p q r s t u v
    DB GTT,GV,'<','>','*','=','L','.'           ; w x y z { | } ~

; BoxDrawing: U+2500..U+257F on the semigraphic glyphs, heavy, double,
; dashed and rounded alike.
BoxDrawing:
    DB GH,GH,GV,GV,GH,GH,GV,GV,GH,GH,GV,GV,GTL,GTL,GTL,GTL          ; 2500
    DB GTR,GTR,GTR,GTR,GBL,GBL,GBL,GBL,GBR,GBR,GBR,GBR,GRT,GRT,GRT,GRT ; 2510
    DB GRT,GRT,GRT,GRT,GLT,GLT,GLT,GLT,GLT,GLT,GLT,GLT,GTT,GTT,GTT,GTT ; 2520
    DB GTT,GTT,GTT,GTT,GBT,GBT,GBT,GBT,GBT,GBT,GBT,GBT,GX,GX,GX,GX     ; 2530
    DB GX,GX,GX,GX,GX,GX,GX,GX,GX,GX,GX,GX,GH,GH,GV,GV                 ; 2540
    DB GH,GV,GTL,GTL,GTL,GTR,GTR,GTR,GBL,GBL,GBL,GBR,GBR,GBR,GRT,GRT   ; 2550
    DB GRT,GLT,GLT,GLT,GTT,GTT,GTT,GBT,GBT,GBT,GX,GX,GX,GTL,GTR,GBR    ; 2560
    DB GBL,'/',0x5C,'X',GH,GV,GH,GV,GH,GV,GH,GV,GH,GV,GH,GV            ; 2570

; CharRanges: other code points: lo, hi, then 0 (wide: two '?'), 1 (no
; width: nothing) or the glyph. First match wins; 0 ends the list.
CharRanges:
    DW 0x00A0,0x00A0
    DB ' '
    DW 0x00B0,0x00B0
    DB 'o'
    DW 0x00B7,0x00B7
    DB '.'
    DW 0x0300,0x036F
    DB 1
    DW 0x1100,0x115F
    DB 0
    DW 0x200B,0x200F
    DB 1
    DW 0x2010,0x2015
    DB '-'
    DW 0x2018,0x201B
    DB 0x27
    DW 0x201C,0x201F
    DB '"'
    DW 0x2022,0x2022
    DB '*'
    DW 0x2026,0x2026
    DB '.'
    DW 0x2060,0x2060
    DB 1
    DW 0x2190,0x2190
    DB '<'
    DW 0x2191,0x2191
    DB '^'
    DW 0x2192,0x2192
    DB '>'
    DW 0x2193,0x2193
    DB 'v'
    DW 0x2217,0x2217
    DB '*'
    DW 0x231A,0x231B
    DB 0
    DW 0x23BF,0x23BF
    DB GBL
    DW 0x23E9,0x23EC
    DB 0
    DW 0x23F0,0x23F0
    DB 0
    DW 0x23F3,0x23F3
    DB 0
    DW 0x23CE,0x23CE
    DB '<'
    DW 0x23F4,0x23F4
    DB '<'
    DW 0x23F5,0x23F5
    DB '>'
    DW 0x23FA,0x23FA
    DB '*'
    DW 0x25A0,0x25A0
    DB GBK
    DW 0x25B2,0x25B2
    DB '^'
    DW 0x25B6,0x25B6
    DB '>'
    DW 0x25BC,0x25BC
    DB 'v'
    DW 0x25C0,0x25C0
    DB '<'
    DW 0x25C6,0x25C6
    DB '*'
    DW 0x25CB,0x25CB
    DB 'o'
    DW 0x25C9,0x25C9
    DB '*'
    DW 0x25CF,0x25CF
    DB '*'
    DW 0x25D0,0x25D3
    DB 'o'
    DW 0x2605,0x2605
    DB '*'
    DW 0x26A1,0x26A1
    DB 0
    DW 0x2705,0x2705
    DB 0
    DW 0x2713,0x2714
    DB 'v'
    DW 0x2717,0x2718
    DB 'x'
    DW 0x2728,0x2728
    DB 0
    DW 0x2722,0x273D
    DB '*'
    DW 0x274C,0x274C
    DB 0
    DW 0x276E,0x276E
    DB '<'
    DW 0x276F,0x276F
    DB '>'
    DW 0x2E80,0xA4CF
    DB 0
    DW 0xAC00,0xD7A3
    DB 0
    DW 0xF900,0xFAFF
    DB 0
    DW 0xFE00,0xFE0F
    DB 1
    DW 0xFE30,0xFE4F
    DB 0
    DW 0xFEFF,0xFEFF
    DB 1
    DW 0xFF00,0xFF60
    DB 0
    DW 0xFFE0,0xFFE6
    DB 0
    DW 0

; Colour256: the 256-colour palette's entries 16-255 (the 6 x 6 x 6 cube, then
; the 24 greys) as ANSI colours 0-15, by hue: greys and pale colours by their
; lightness, the rest by their hue's sector (red, yellow, green, cyan, blue,
; magenta), bright when the strongest component is 200 or more.
Colour256:
    DB 0,4,4,4,12,12,2,6,6,6,12,12,2,6,6,6   ; 16-31
    DB 14,14,2,6,6,6,14,14,10,10,14,14,14,14,10,10   ; 32-47
    DB 14,14,14,14,1,5,5,5,12,12,3,8,8,4,12,12   ; 48-63
    DB 3,8,8,4,12,12,3,2,6,6,14,12,10,10,10,14   ; 64-79
    DB 14,14,10,10,10,14,14,14,1,5,5,5,13,13,3,8   ; 80-95
    DB 8,5,12,12,3,8,8,7,12,12,3,2,7,7,12,12   ; 96-111
    DB 11,10,10,14,14,14,11,10,10,10,14,14,1,5,5,5   ; 112-127
    DB 13,13,3,1,1,5,13,13,3,3,7,7,13,12,3,3   ; 128-143
    DB 7,7,7,12,11,11,10,7,7,12,11,10,10,10,14,14   ; 144-159
    DB 9,9,13,13,13,13,9,9,9,13,13,13,11,9,9,9   ; 160-175
    DB 13,13,11,11,11,7,7,13,11,11,11,7,7,15,11,11   ; 176-191
    DB 11,10,15,15,9,9,13,13,13,13,9,9,9,9,13,13   ; 192-207
    DB 11,9,9,9,13,13,11,11,9,9,9,13,11,11,11,11   ; 208-223
    DB 15,15,11,11,11,11,15,15,0,0,0,0,8,8,8,8   ; 224-239
    DB 8,8,8,8,8,8,8,8,7,7,7,7,7,7,15,15   ; 240-255

; SemiFont: the console's twelve semigraphic glyphs (the ROM font at 0xE8AB,
; ESC p), for the VGA: rows top to bottom in the low four bits.
SemiFont:
    DB 0x06,0x06,0x06,0x06,0x06,0x06,0x06,0x06   ; vertical
    DB 0x06,0x06,0x06,0x0E,0x0E,0x06,0x06,0x06   ; tee to the left
    DB 0x00,0x00,0x00,0x0E,0x0E,0x06,0x06,0x06   ; top right corner
    DB 0x06,0x06,0x06,0x07,0x07,0x00,0x00,0x00   ; bottom left corner
    DB 0x06,0x06,0x06,0x0F,0x0F,0x00,0x00,0x00   ; tee up
    DB 0x00,0x00,0x00,0x0F,0x0F,0x06,0x06,0x06   ; tee down
    DB 0x06,0x06,0x06,0x07,0x07,0x06,0x06,0x06   ; tee to the right
    DB 0x00,0x00,0x00,0x0F,0x0F,0x00,0x00,0x00   ; horizontal
    DB 0x06,0x06,0x06,0x0F,0x0F,0x06,0x06,0x06   ; cross
    DB 0x06,0x06,0x06,0x0E,0x0E,0x00,0x00,0x00   ; bottom right corner
    DB 0x00,0x00,0x00,0x07,0x07,0x06,0x06,0x06   ; top left corner
    DB 0x0F,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F   ; full block
; Codes 0x2C-0x2F: none.
    DS 32,0
; Codes 0x30-0x4F: the block elements U+2580..U+259F, for the VGA.
    DB 0x0F,0x0F,0x0F,0x0F,0x00,0x00,0x00,0x00   ; upper half
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x0F   ; lower eighths: 1/8
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x0F,0x0F   ; 1/4
    DB 0x00,0x00,0x00,0x00,0x00,0x0F,0x0F,0x0F   ; 3/8
    DB 0x00,0x00,0x00,0x00,0x0F,0x0F,0x0F,0x0F   ; 1/2
    DB 0x00,0x00,0x00,0x0F,0x0F,0x0F,0x0F,0x0F   ; 5/8
    DB 0x00,0x00,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F   ; 3/4
    DB 0x00,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F   ; 7/8
    DB 0x0F,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F,0x0F   ; full block
    DB 0x0E,0x0E,0x0E,0x0E,0x0E,0x0E,0x0E,0x0E   ; left eighths: 7/8
    DB 0x0E,0x0E,0x0E,0x0E,0x0E,0x0E,0x0E,0x0E   ; 3/4
    DB 0x0C,0x0C,0x0C,0x0C,0x0C,0x0C,0x0C,0x0C   ; 5/8
    DB 0x0C,0x0C,0x0C,0x0C,0x0C,0x0C,0x0C,0x0C   ; 1/2
    DB 0x08,0x08,0x08,0x08,0x08,0x08,0x08,0x08   ; 3/8
    DB 0x08,0x08,0x08,0x08,0x08,0x08,0x08,0x08   ; 1/4
    DB 0x08,0x08,0x08,0x08,0x08,0x08,0x08,0x08   ; 1/8
    DB 0x03,0x03,0x03,0x03,0x03,0x03,0x03,0x03   ; right half
    DB 0x08,0x00,0x02,0x00,0x08,0x00,0x02,0x00   ; light shade
    DB 0x0A,0x05,0x0A,0x05,0x0A,0x05,0x0A,0x05   ; medium shade
    DB 0x07,0x0F,0x0D,0x0F,0x07,0x0F,0x0D,0x0F   ; dark shade
    DB 0x0F,0x00,0x00,0x00,0x00,0x00,0x00,0x00   ; upper 1/8
    DB 0x01,0x01,0x01,0x01,0x01,0x01,0x01,0x01   ; right 1/8
    DB 0x00,0x00,0x00,0x00,0x0C,0x0C,0x0C,0x0C   ; quadrants: lower left
    DB 0x00,0x00,0x00,0x00,0x03,0x03,0x03,0x03   ; lower right
    DB 0x0C,0x0C,0x0C,0x0C,0x00,0x00,0x00,0x00   ; upper left
    DB 0x0C,0x0C,0x0C,0x0C,0x0F,0x0F,0x0F,0x0F   ; upper left, lower left and right
    DB 0x0C,0x0C,0x0C,0x0C,0x03,0x03,0x03,0x03   ; upper left, lower right
    DB 0x0F,0x0F,0x0F,0x0F,0x0C,0x0C,0x0C,0x0C   ; upper left and right, lower left
    DB 0x0F,0x0F,0x0F,0x0F,0x03,0x03,0x03,0x03   ; upper left and right, lower right
    DB 0x03,0x03,0x03,0x03,0x00,0x00,0x00,0x00   ; upper right
    DB 0x03,0x03,0x03,0x03,0x0C,0x0C,0x0C,0x0C   ; upper right, lower left
    DB 0x03,0x03,0x03,0x03,0x0F,0x0F,0x0F,0x0F   ; upper right, lower left and right
; HcBlocks: the same block elements on the HC console: the thin bars as the
; vertical line, the low eighths as '_', the rest as the full block.
HcBlocks:
    DB GBK,'_','_','_',GBK,GBK,GBK,GBK,GBK,GBK,GBK,GBK,GBK,GV,GV,GV
    DB GBK,GBK,GBK,GBK,GBK,GV,GBK,GBK,GBK,GBK,GBK,GBK,GBK,GBK,GBK,GBK
; The letter A in the console's font, to know the font is at VgaFont (as
; X2INST checks it).
FontA:
    DB 0x02,0x05,0x05,0x07,0x05,0x05,0x00,0x00
; VgaRgb: the sixteen ANSI colours as xterm draws them.
VgaRgb:
    DB 0x00,0x00,0x00, 0xCD,0x00,0x00, 0x00,0xCD,0x00, 0xCD,0xCD,0x00
    DB 0x00,0x00,0xEE, 0xCD,0x00,0xCD, 0x00,0xCD,0xCD, 0xE5,0xE5,0xE5
    DB 0x7F,0x7F,0x7F, 0xFF,0x00,0x00, 0x00,0xFF,0x00, 0xFF,0xFF,0x00
    DB 0x5C,0x5C,0xFF, 0xFF,0x00,0xFF, 0x00,0xFF,0xFF, 0xFF,0xFF,0xFF

; Pow10: 10000 down to 1.
Pow10:
    DW 10000,1000,100,10,1


; The identity bank's routines (machineid.inc), then the X6 client
; (x6.client.inc), which uses them to check the machine before any root port.
    MACHINEID_CODE
    INCLUDE "x6.client.inc"
    INCLUDE "x6.start.inc"

; Working storage.
CcpSp:      DW 0
Polls:      DW 0
AskOp:      DB 0
ParamField: DB 0
ListNo:     DB 0
ListAny:    DB 0
ListPtr:    DW 0
EditLine:   DW 0
AskField:   DW 0
AskPrompt:  DW 0
AskMax:     DB 0
AskTries:   DB 0
NumEnd:     DW 0
DeleteBy:   DW 0
DeleteFrom: DW 0
InsertAt:   DW 0
CfgLen:     DW 0
CfgDma:     DW 0
DecOut:     DW 0
DecText:    DS 8
LineOutLen: DB 0
CfgFcb:     DS 36
; The profile (BlankProfile, ParseLine, NameTaken copy it as one block).
PName:      DS 16
PHost:      DS 64
PPort:      DW 0
PUser:      DS 32
PAuth:      DB 0
PKey:       DS 32
PCols:      DB 0
PRows:      DB 0
PShare:     DS 64
ProfileSize EQU $-PName
ProfileSave: DS ProfileSize
OldName:    DS 16
NameBuf:    DS 16
AskWord:    DS 64
SecretMax   EQU 63
Secret:     DS SecretMax+1
InMax       EQU 79
InBuf:      DB InMax,0
InText:     DS InMax+1
Line:       DS 130
LineOut:    DS 160
Request:    DS 64
; The terminal.
Row:        DB 0
Col:        DB 0
Top:        DB 0
Bot:        DB 0
WrapNext:   DB 0
AutoWrap:   DB 0
Decckm:     DB 0
CurAttr:    DB 0
HcRow:      DB 0
HcCol:      DB 0
HcAttr:     DB 0
HcAttrOk:   DB 0
CpmState:   DB CpmAttr
CpmBorder:  DB 7
SavRow:     DB 0
SavCol:     DB 0
SavAttr:    DB 0
SavG0:      DB 0
SavG1:      DB 0
SavGl:      DB 0
G0:         DB 0
G1:         DB 0
Gl:         DB 0
CharsetFor: DB 0
LastGlyph:  DB 0
PState:     DB 0
Utf8Need:   DB 0
Utf8Big:    DB 0
Utf8Cp:     DW 0
CsiPriv:    DB 0
CsiInter:   DB 0
CsiDigit:   DB 0
NParam:     DB 0
ParamCur:   DW 0
Params:     DS 16
SgrIndex:   DB 0
SgrCube:    DB 0
DecSet:     DB 0
DecIndex:   DB 0
STop:       DB 0
ShiftBy:    DB 0
ShiftCount: DB 0
SBot:       DB 0
Quit:       DB 0
Bold:       DB 0
InAlt:      DB 0
SavBold:    DB 0
ForceVga:   DB 0
ForceShare: DS 64
Shares:     DS 64
ShareSeen:  DB 0
ShareRaw:   DW 0
ShareLine:  DS 160
ForceHc:    DB 0
ForceMenu:  DB 0
DefaultMode: DB 0
DriverQuiet: DB 0
DefPresent: DB 0
DefLogin:   DB 0
DefText:    DS 60
VgaMode:    DB 0
LastMode:   DB 0
PreviousMode: DB 0
ScrCols:    DB HcCols
ScrRows:    DB HcRows
LastCol:    DB HcCols-1
LastRow:    DB HcRows-1
ModelStride: DW HcModelStride
ModelCells:  DW HcModelCells
ModelRows:   DB MaxModelRows
VgaDirty:   DB 0
VgaBatches: DB 0
VgaCursorShown: DB 0
VgaCursorOff: DB 0
VgaCursorRow: DB 0
VgaCursorCol: DB 0
VgaGlyphByte: DB 0
; X2 version-1 frames (x2.resident.asm): an 8-byte header (version 1,
; opcode, payload length, 0, a zero 32-bit tag), then the payload,
; little-endian. DrawGlyph (6): x, y, ink, paper, the 32-bit row word.
VgaGlyphFrame:
    DB 1,6,10,0, 0,0,0,0
VgaGlyphX:  DW 0
VgaGlyphY:  DW 0
VgaGlyphInk: DB 0
VgaGlyphPaper: DB 0
VgaGlyphRows: DB 0,0,0,0
; FillRectangle (2): x, y, width, height, colour.
VgaRectFrame:
    DB 1,2,9,0, 0,0,0,0
VgaX:       DW 0
VgaY:       DW 0
VgaW:       DW 0
VgaH:       DW 0
VgaRectColour: DB 0
; CopyRectangle (3): x, y, width, height, from x, from y (the whole width).
VgaCopyFrame:
    DB 1,3,12,0, 0,0,0,0
    DW 0
VgaCopyY:   DW 0
VgaCopyW:   DW 0
VgaCopyH:   DW 0
    DW 0
VgaCopySY:  DW 0
; ScrollUp (7): x, y, width, height, rows, the fill colour.
VgaScrollFrame:
    DB 1,7,11,0, 0,0,0,0
    DW 0
VgaScrollY: DW 0
VgaScrollW: DW 0
VgaScrollH: DW 0
    DW 8
VgaScrollPaper: DB 0
; Clear (1), Present (5), SetPalette (4): index, red, green, blue.
VgaClearFrame:
    DB 1,1,1,0, 0,0,0,0
VgaClearColour: DB 0
VgaPresentFrame:
    DB 1,5,0,0, 0,0,0,0
VgaPaletteFrame:
    DB 1,4,4,0, 0,0,0,0
VgaPaletteIndex: DB 0
VgaPaletteRgb: DB 0,0,0
PrefixPending: DB 0
SendLen:    DB 0
SendBuf:    DS 64
FeedLeft:   DB 0
FeedPtr:    DW 0
RxCopy:     DS 64
; The stack: 256 bytes below Stack.
    DS 256
Stack:

; SSH.CFG has a fixed address after the image; its 256-byte gap and the
; model's final guard are reserved. The active glyph/attribute arrays use
; the selected ModelCells count, so the HC can fit 80x64 while the larger
; workstation TPA uses 160x64. The maximum layout remains below 48K.
CfgBuf      EQU $
ScrGlyphs   EQU CfgBuf+CfgMax+256
MemEnd      EQU ScrGlyphs+2*FullModelCells+ModelGuard

    ASSERT CfgBuf < 0x8000
    ASSERT ScrGlyphs < 0x8000
    ASSERT MemEnd < 0xC000
