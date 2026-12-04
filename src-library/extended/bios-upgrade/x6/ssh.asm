; ===========================================================================
; ssh.asm -- SSH.COM, an SSH terminal for CP/M through the X6 network card
;
; What it is:  the CP/M half of hc2000-ssh-terminal. It keeps named
;              connection profiles in SSH.CFG, opens an SSH session through
;              the X6 card (the emulator does the network and all the
;              cryptography; CP/M only ever sees the plain terminal stream;
;              SSH starts the card's driver itself when it does not answer),
;              and draws the remote xterm/VT100 output on one of two
;              screens: the HC console (64 x 24, its own codes) or the X2
;              VGA in its current mode (40 x 30, 80 x 30 or 160 x 64, the X2
;              card's drawing commands), or, when CON: is on the X2 card,
;              the card's own text console at the mode's size: text sent a
;              byte at a time to its data port, which the card draws and
;              scrolls itself, as CP/M's own console there. An idle session (nothing typed,
;              sent or received) halts until the next interrupt between
;              looks, and a wait for the busy card pauses and then halts
;              instead of polling its port, so neither costs the host
;              anything at 140 MHz or more.
; Builds:      SSH.COM, assembled by Hc2000.Asm (the SSH terminal guest tests
;              put it on the boot disk).
; Runs on:     extended HC2000 with the full X5 and the X6 card, after
;              the driver started (by NETX6, or by SSH itself as NETX6 does,
;              x6.start.inc); the VGA screen also needs the X2 card. Loads at ORG
;              0x0100 and returns to the CCP. On any other machine the
;              profile menu works and a connection is refused without
;              touching a port (x6.client.inc checks first).
; Interface:   CP/M transient.
;                SSH              the emulator's default connection when it
;                                 has one (DEFAULT; the password asked only
;                                 for a password login), else the menu.
;                SSH /M           the profile menu: list, choose, add, edit,
;                                 delete; the default first as row 0 (0 or
;                                 Enter connects it); a session started here
;                                 comes back to the menu.
;                SSH NAME         connect with the saved profile NAME.
;                SSH USER@HOST[:PORT]  connect with a password; the CCP has
;                                 made the tail upper case, so the user and
;                                 the host are taken in lower case.
;                SSH /V ...       the X2 VGA in its mode, drawn by SSH; SSH /H
;                                 ... the HC console, 64 x 24. Otherwise,
;                                 while CON: is on the X2 card, every
;                                 connection takes the card's own text
;                                 console at the mode's size (40 x 30,
;                                 80 x 30, 160 x 64); else the default
;                                 takes the drawn VGA when the machine
;                                 has one, and a profile its own screen.
;                SSH /S LIST ...  share drives with the remote host for this
;                                 connection (any of the forms above).
;                SSH ?            this help.
;              SSH.CFG, on the current drive, is plain text, one profile a
;              line: NAME HOST PORT USER LOGIN COLS ROWS, separated by
;              spaces, LOGIN being PASSWORD or KEY:<name> (a private key
;              the emulator holds under that name), COLS ROWS 64 24 for the
;              HC console or 80 30 for the X2 VGA (the menu's SCREEN, HC or
;              VGA), then optionally SHARE: the drives the connection shares,
;              B:RW,A:RO (an old line without it shares nothing). Passwords
;              are never written down: SSH asks for one,
;              without echo, each time. The menu rewrites the file from its
;              lines.
;              Sharing (hc2000-remote-drive-mount, decision
;              hc2000-drive-sharing-sftp-v1): the list is A: and/or B:, RW or
;              RO, user areas after a second colon (B:RW:0.1; 0 when none),
;              checked here with the host's rules and reasons before anything
;              opens (M: is RAM, this machine has no C:). It goes as PARAM 9
;              before OPEN; once open SSH asks SHARE for a few seconds and
;              says, on the main screen and as the session's first line,
;              either "SSH: SHARING <list>. ON THE REMOTE: sshfs -o
;              directport=<port> localhost:/ ~/hc2000" or why the share is
;              unavailable; the session goes on either way. While the remote
;              has a read-write drive mounted it is off this machine: CP/M
;              sees it not ready; after the remote unmounts it, ^C, and CP/M
;              reads the directory the remote changed. A read-only drive
;              stays here and is shared as it was when the mount opened.
;              The screen is chosen at connect: the VGA when /V or the
;              profile asks for it, the identity record lists the X2 card
;              and the console font is in RAM at 0xE5AC; otherwise the HC
;              console (saying so when the VGA was asked for). The keyboard
;              is the main machine's either way.
;              Keys in a session: CS5/CS6/CS7/CS8 (^S ^X ^E ^D) are the
;              arrows; ^] (SS+I) then a key: 1..9, 0 F1..F10, H Home,
;              E End, P PgUp, N PgDn, I Insert, X Delete, Q disconnect;
;              ^] or an arrow key after it is sent as it is. Enter sends
;              CR, CS0 DEL.
;              The screen, both back ends: xterm subset. CR LF BS HT BEL SO
;              SI; ESC 7 8 D E M N O c ( ) =; CSI A B C D E F G H J K L M P
;              S T X @ a b d e f m n r s u c Z I `, ? 1 7 25 47 1047 1048
;              1049 h/l; SGR 0 1 7 22 27 30-39 40-49 90-97 100-107 and 38/48
;              with 5;n or 2;r;g;b (past the 16 by hue, Colour256); DEC
;              line drawing and the Unicode box drawing block on the
;              console's semigraphic glyphs; the block elements U+2580-259F
;              in their own shapes on the VGA, as the nearest glyph on the
;              HC console; other UTF-8 as '?' (two for wide characters). The
;              alternate screen (47, 1047, 1049) keeps the main one aside and
;              brings it back. Answers DSR 5/6 and DA. Underline and blink
;              are not shown. Unknown sequences are swallowed, never
;              printed.
;              HC console: 64 x 24, the eight HC colours (bright ones as
;              their plain, bold not shown; ink that would vanish on its
;              paper is white, or black on white), inverse as ESC j, the
;              console's own blinking cursor, a black border during the
;              session. The bottom right cell is never drawn:
;              the console scrolls when it is written.
;              X2 VGA: the whole screen of the card's mode, read at connect
;              and at idle (BDOS 115 E=FF, else the card's 0xB2 receipt):
;              MODE 0 320 x 240 as 40 x 30 cells of 8 x 8, MODE 1 640 x 480
;              as 80 x 30 of 8 x 16, MODE 2 1280 x 1024 as 160 x 64 of 8 x 16
;              (the console's 4 x 8 font scaled by DrawGlyph; FillRectangle,
;              CopyRectangle, ScrollUp, Clear, Present). 16 foreground
;              colours (bold is the bright one) on 8 backgrounds (100-107 as
;              their plain): in MODES 0 and 1 the session's own palette
;              entries 16-31 (so X2INST's 0 and 1 stay); MODE 2 has 16
;              entries, the HC palette, so the nearest HC colour (dark grey,
;              which the HC palette lacks, as its light grey). A drawn block
;              cursor; every cell drawn. The HC console is not touched while
;              the session runs; the VGA keeps the last screen after it.
;              X6 ops (src/Hc2000.App/Network/X6NetRuntime.cs) on session
;              slot 1: HELLO 0x00 and DEFAULT 0x01 (slot 0); USE DEFAULT 0x17
;              (stages the default's host, port, user and key in slot 1);
;              SHARE 0x18 (stage, port, the list or the reason);
;              PARAM 0x10 fields 0 clear, 1 host, 2
;              port, 3 kind 1 (SSH), 4 user, 5 password, 6 key name, 7 cols,
;              8 rows (the screen's: 64 x 24, 40 x 30, 80 x 30 or 160 x 64),
;              9 shares; OPEN 0x11; STATUS 0x12; SEND
;              0x13; RECV 0x14; CLOSE 0x16. The console is driven through
;              the BIOS CONST, CONIN and CONOUT entries directly (BDOS would
;              eat ^S and is slow); BDOS for the menu's text and for SSH.CFG
;              (functions 2, 9, 10, 15, 16, 19, 20, 21, 22, 26).
; Provenance:  house code (hc2000-emu), written for hc2000-ssh-terminal.
; ===========================================================================
ORG 0x0100

Bdos   EQU 5
Iobyte EQU 0x0003
Cr     EQU 13
Lf     EQU 10
Esc    EQU 27
CtrlZ  EQU 26
Tail   EQU 0x0080
DefDma EQU 0x0080
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"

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
ShareMs      EQU 5000       ; by the clock (clock.inc), the same at every speed
SendRoom  EQU 52         ; keys are read while SendBuf has room for one sequence
SendMax   EQU 60
ConnMs    EQU 30000      ; the connection's wait, by the clock
PrefixKey EQU 0x1D       ; ^]
; SSH.CFG's room: 3.5K, so that with the clock library (408 bytes) the HC's
; 80 x 64 screen model still fits below 32K (hc2000-clock-based-timing).
CfgMax    EQU 3584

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
; Main: memory, the BIOS entries, the configuration, then what the tail asks.
Main:
    LD HL,(6)
    CALL InitModel
    JR NC,MainMemoryReady
    LD DE,NoMemory
    JP Print
MainMemoryReady:
    CALL BiosInit
    CALL SaveCpmColours
    CALL LoadCfg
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
; Copy the tail to Line, zero-ended, and look at its first word.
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
    LD HL,Line
    CALL SkipSp
; Options first: /V the X2 VGA, /H the HC console, /M the profile menu.
    XOR A
    LD (ForceVga),A
    LD (ForceHc),A
    LD (ForceMenu),A
    LD (DefaultMode),A
    LD (DriverQuiet),A
    LD (DefPresent),A
    LD (ForceShare),A
MainOption:
    LD A,(HL)
    CP '/'
    JR NZ,MainNoOption
    INC HL
    LD A,(HL)
    INC HL
    LD DE,ForceVga
    CP 'V'
    JR Z,MainOptionSet
    LD DE,ForceHc
    CP 'H'
    JR Z,MainOptionSet
    LD DE,ForceMenu
    CP 'M'
    JR Z,MainOptionSet
    CP 'S'
    JR Z,MainOptionShare
    LD DE,Usage
    JP Print
; /S <list>: these drives are shared for this connection.
MainOptionShare:
    CALL SkipSp
    LD DE,ForceShare
    LD B,63
    CALL CopyWord
    LD DE,Usage
    JP NZ,Print
    CALL SkipWord
    CALL SkipSp
    JR MainOption
MainOptionSet:
    LD A,1
    LD (DE),A
    CALL SkipSp
    JR MainOption
MainNoOption:
    LD A,(HL)
    OR A
    JP Z,MainBare
    CP '?'
    JP Z,ShowHelp
; A tail with '@' is USER@HOST[:PORT]; otherwise a profile name.
    PUSH HL
MainAt:
    LD A,(HL)
    OR A
    JR Z,MainName
    CP '@'
    JR Z,MainAdHoc
    INC HL
    JR MainAt
MainAdHoc:
    POP HL
    CALL ParseAdHoc
    LD DE,Usage
    JP NZ,Print
    JP Connect
MainName:
    POP HL
    CALL FindByName
    JP Z,Connect
    LD DE,NoProfile
    CALL Print
    LD HL,NameBuf
    CALL PrintZ
    LD DE,NoProfileEnd
    JP Print
; SSH alone: the host's default connection when it has one, else the menu;
; SSH /M the menu always (with the default as its row 0).
MainBare:
    CALL ProbeDefault
    LD A,(ForceMenu)
    OR A
    JP NZ,Menu
    LD A,(DefPresent)
    OR A
    JP Z,Menu
    JP ConnectDefault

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

; ---------------------------------------------------------------------------
; The menu: the profiles, then one command a line.
Menu:
    LD DE,MenuHead
    CALL Print
    LD A,(DefPresent)
    OR A
    JR Z,MenuList
    LD DE,DefaultRow
    CALL Print
    LD HL,DefText
    CALL PrintZ
    CALL Crlf
MenuList:
    CALL ListProfiles
    LD DE,MenuKeys
    CALL Print
    LD A,(DefPresent)
    OR A
    LD DE,MenuDefaultKeys
    CALL NZ,Print
    LD DE,MenuPrompt
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    JR Z,MenuEmpty
; A single letter, alone or before a number, is a command.
    INC HL
    LD C,(HL)
    DEC HL
    LD B,A
    LD A,C
    OR A
    JR Z,MenuLetter
    CP ' '
    JR NZ,MenuOther
MenuLetter:
    LD A,B
    OR 0x20
    CP 'q'
    RET Z
    CP 'n'
    JP Z,MenuNew
    CP 'e'
    JP Z,MenuEdit
    CP 'd'
    JP Z,MenuDelete
MenuOther:
; A number connects that profile; anything else is a name.
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,MenuByName
    CALL ParseNum
    JR NZ,MenuBad
    LD A,H
    OR L
    JR Z,MenuZero
    CALL ProfileN
    JR NZ,MenuBad
    CALL Connect
    JP Menu
; Enter on an empty line, or 0: the default, when there is one.
MenuEmpty:
    LD A,(DefPresent)
    OR A
    JP Z,Menu
    JR MenuDefault
MenuZero:
    LD A,(DefPresent)
    OR A
    JR Z,MenuBad
MenuDefault:
    CALL ConnectDefault
    JP Menu
MenuByName:
    CALL FindByName
    JR NZ,MenuBad
    CALL Connect
    JP Menu
MenuBad:
    LD DE,NoSuch
    CALL Print
    JP Menu

; N: a new profile, appended.
MenuNew:
    CALL BlankProfile
    CALL AskProfile
    JP NZ,Menu
    LD HL,PName
    CALL NameTaken
    JR Z,MenuTaken
    CALL FormatProfile
    LD HL,(CfgLen)
    LD DE,CfgBuf
    ADD HL,DE
    CALL InsertLine
    JP C,MenuFull
    CALL SaveCfg
    JP Menu
MenuTaken:
    LD DE,Taken
    CALL Print
    JP Menu
MenuFull:
    LD DE,CfgFull
    CALL Print
    JP Menu

; E n: edit profile n in place (its name may change, not to another's).
MenuEdit:
    CALL MenuNumber
    JP NZ,MenuBad
    LD (EditLine),HL
    CALL ParseLine
    JP NZ,MenuBad
    LD HL,PName
    LD DE,OldName
    LD BC,16
    LDIR
    CALL AskProfile
    JP NZ,Menu
    LD HL,PName
    LD DE,OldName
    CALL SameName
    JR Z,MenuEditKeep
    LD HL,PName
    CALL NameTaken
    JR Z,MenuTaken
MenuEditKeep:
    CALL FormatProfile
    LD HL,(EditLine)
    CALL DeleteLine
    LD HL,(EditLine)
    CALL InsertLine
    JP C,MenuFull
    CALL SaveCfg
    JP Menu

; D n: delete line n.
MenuDelete:
    CALL MenuNumber
    JP NZ,MenuBad
    CALL DeleteLine
    CALL SaveCfg
    JP Menu

; MenuNumber: the number after the command letter. Out: Z and HL = the start
; of that line in CfgBuf; NZ when there is none.
MenuNumber:
    LD HL,InText
    CALL SkipSp
    INC HL
    CALL SkipSp
    CALL ParseNum
    RET NZ
    JP LineN

; ---------------------------------------------------------------------------
; ListProfiles: every line of SSH.CFG that is not blank, numbered from 1:
; "  n NAME  USER@HOST:PORT  PASSWORD|KEY name", or "?" for a line that does
; not read as a profile. Clobbers everything.
ListProfiles:
    LD HL,CfgBuf
    LD A,1
    LD (ListNo),A
    XOR A
    LD (ListAny),A
ListNext:
    CALL NextContent
    JP NZ,ListEnd
    LD (ListPtr),HL
    LD A,1
    LD (ListAny),A
    LD DE,Indent
    CALL Print
    LD A,(ListNo)
    LD L,A
    LD H,0
    CALL DecHL
    LD A,' '
    CALL PutC
    LD HL,(ListPtr)
    CALL ParseLine
    JR NZ,ListBadLine
    LD HL,PName
    CALL PrintZ
    LD A,' '
    CALL PutC
    LD A,' '
    CALL PutC
    CALL PrintTarget
    LD A,(PAuth)
    OR A
    LD DE,ByPassword
    JR Z,ListAuth
    LD DE,ByKey
    CALL Print
    LD HL,PKey
    CALL PrintZ
    JR ListScreen
ListAuth:
    CALL Print
ListScreen:
    LD A,(PCols)
    CP VgaCols
    JR C,ListShare
    LD DE,ByVga
    CALL Print
ListShare:
    LD A,(PShare)
    OR A
    JR Z,ListLineEnd
    LD DE,ByShare
    CALL Print
    LD HL,PShare
    CALL PrintZ
    JR ListLineEnd
ListBadLine:
    LD DE,Unreadable
    CALL Print
ListLineEnd:
    CALL Crlf
    LD HL,ListNo
    INC (HL)
    LD HL,(ListPtr)
    CALL SkipLine
    JP ListNext
ListEnd:
    LD A,(ListAny)
    OR A
    RET NZ
    LD DE,NoneYet
    JP Print

; PrintTarget: USER@HOST:PORT of the profile. Clobbers everything.
PrintTarget:
    LD HL,PUser
    CALL PrintZ
    LD A,'@'
    CALL PutC
    LD HL,PHost
    CALL PrintZ
    LD A,':'
    CALL PutC
    LD HL,(PPort)
    JP DecHL

; ---------------------------------------------------------------------------
; AskProfile: each field, offering what the profile holds; Enter keeps it.
; Out: Z when every field is set; NZ when the person gave up (an empty
; required field twice is taken as giving up). Clobbers everything.
AskProfile:
    LD DE,AskName
    LD HL,PName
    LD B,15
    CALL AskText
    RET NZ
    LD DE,AskHost
    LD HL,PHost
    LD B,63
    CALL AskText
    RET NZ
AskPortAgain:
    LD DE,AskPort
    CALL Print
    LD HL,(PPort)
    CALL DecHL
    LD DE,AskClose
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    JR Z,AskPortKept
    CALL ParseNum
    JP NZ,AskPortBad
    LD A,H
    OR L
    JP Z,AskPortBad
    LD (PPort),HL
AskPortKept:
    LD DE,AskUser
    LD HL,PUser
    LD B,31
    CALL AskText
    RET NZ
AskLoginAgain:
    LD DE,AskLogin
    CALL Print
    LD A,(PAuth)
    OR A
    LD DE,WordPassword
    JR Z,AskLoginShow
    LD DE,WordKey
    CALL Print
    LD HL,PKey
    CALL PrintZ
    JR AskLoginShown
AskLoginShow:
    CALL Print
AskLoginShown:
    LD DE,AskClose
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    JR Z,AskScreenAgain
    CALL ParseAuth
    JR Z,AskScreenAgain
    LD DE,BadLogin
    CALL Print
    JR AskLoginAgain
; The screen: HC (64 x 24) or VGA (80 x 30), kept as the profile's columns
; and rows.
AskScreenAgain:
    LD DE,AskScreen
    CALL Print
    LD A,(PCols)
    CP VgaCols
    LD DE,WordHc
    JR C,AskScreenShow
    LD DE,WordVga
AskScreenShow:
    CALL Print
    LD DE,AskClose
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    JR Z,AskShareAgain
    PUSH HL
    LD DE,WordHcZ
    CALL WordIs
    POP HL
    LD BC,HcRows*256+HcCols
    JR Z,AskScreenSet
    LD DE,WordVgaZ
    CALL WordIs
    LD BC,VgaRows*256+VgaCols
    JR Z,AskScreenSet
    LD DE,BadScreen
    CALL Print
    JR AskScreenAgain
AskScreenSet:
    LD (PCols),BC
; The drives it shares with the remote host: a list such as B:RW,A:RO, or
; NONE; Enter keeps what it has.
AskShareAgain:
    LD DE,AskShare
    CALL Print
    LD A,(PShare)
    OR A
    JR NZ,AskShareShow
    LD DE,WordNone
    CALL Print
    JR AskShareShown
AskShareShow:
    LD HL,PShare
    CALL PrintZ
AskShareShown:
    LD DE,AskClose
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    LD DE,WordNoneZ
    CALL WordIs
    POP HL
    JR NZ,AskShareGiven
    XOR A
    LD (PShare),A
    RET
AskShareGiven:
    LD DE,AskWord
    LD B,63
    CALL CopyWord
    JR NZ,AskShareOneWord
    CALL SkipWord
    CALL SkipSp
    LD A,(HL)
    OR A
    JR NZ,AskShareOneWord
    LD HL,AskWord
    CALL ShareCheck
    JR NZ,AskShareAgain
    LD HL,AskWord
    LD DE,PShare
    CALL CopyUpper
    XOR A
    RET
AskShareOneWord:
    LD DE,OneWord
    CALL Print
    JR AskShareAgain

; CopyUpper: the zero-ended text at HL to DE, in upper case, with its zero.
CopyUpper:
    LD A,(HL)
    CALL Upper
    LD (DE),A
    INC HL
    INC DE
    OR A
    JR NZ,CopyUpper
    RET

; Upper: A in upper case when it is a letter.
Upper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    AND 0xDF
    RET

; WordIs: HL = text, DE = a zero-ended lower-case word. Out: Z when the text
; is that word (case aside), followed by a space, a control or the end.
WordIs:
    CALL PrefixOf
    RET NZ
    LD A,(HL)
    CP ' '+1
    JR NC,WordIsNot
    XOR A
    RET
WordIsNot:
    OR 1
    RET
AskPortBad:
    LD DE,BadPort
    CALL Print
    JP AskPortAgain

; AskText: DE = the prompt, HL = the field (zero-ended), B = its most
; characters. Shows "PROMPT [value]: ", reads a line; empty keeps the value,
; but an empty field must be given. A value is one word. Out: Z set; NZ
; after a second empty answer for an empty field. Clobbers everything.
AskText:
    LD (AskField),HL
    LD (AskPrompt),DE
    LD A,B
    LD (AskMax),A
    XOR A
    LD (AskTries),A
AskTextAgain:
    LD DE,(AskPrompt)
    CALL Print
    LD HL,(AskField)
    CALL PrintZ
    LD DE,AskClose
    CALL Print
    CALL ReadLine
    CALL Crlf
    LD HL,InText
    CALL SkipSp
    LD A,(HL)
    OR A
    JR NZ,AskTextGiven
    LD HL,(AskField)
    LD A,(HL)
    OR A
    JR Z,AskTextMissing
    XOR A
    RET
AskTextMissing:
    LD HL,AskTries
    LD A,(HL)
    INC (HL)
    OR A
    JR Z,AskTextNeeded
    OR 1
    RET
AskTextNeeded:
    LD DE,Needed
    CALL Print
    JR AskTextAgain
AskTextGiven:
    LD DE,AskWord
    LD A,(AskMax)
    LD B,A
    CALL CopyWord
    JR NZ,AskTextBad
; Nothing may follow the word.
    CALL SkipWord
    CALL SkipSp
    LD A,(HL)
    OR A
    JR NZ,AskTextBad
    LD HL,AskWord
    LD DE,(AskField)
    CALL CopyZ
    XOR A
    LD (DE),A
    RET
AskTextBad:
    LD DE,OneWord
    CALL Print
    JR AskTextAgain

; ---------------------------------------------------------------------------
; Connect: the profile in P*, through the card. Prints every refusal; the
; session itself is Terminal. Clobbers everything.
Connect:
    LD DE,Connecting
    CALL Print
    CALL PrintTarget
    CALL Crlf
; The drives shared: /S's list, else the profile's; refused here with its
; reason before anything is opened.
    LD HL,PShare
    CALL PickShares
    RET NZ
; HELLO first: is the driver there (started now if it is not), and is the
; owner's gateway open? Neither asks for a password in vain.
    CALL EnsureDriver
    RET NZ
    LD A,(x6_reply+7)
    OR A
    LD DE,GatewayOff
    JP Z,Print
    CALL ChooseScreen
    LD A,(PAuth)
    OR A
    JR NZ,ConnectNoPass
    LD DE,AskPassword
    CALL Print
    CALL ReadSecret
    CALL Crlf
ConnectNoPass:
; PARAM 0 clears the slot, then the fields, text in pieces of up to 59.
    XOR A
    LD (Request+4),A
    LD A,X6_PARAM
    LD B,1
    CALL Ask
    JP NZ,ConnectWipe
    LD HL,PHost
    LD C,1
    CALL ParamText
    JP NZ,ConnectWipe
    LD A,2
    LD (Request+4),A
    LD HL,(PPort)
    LD (Request+5),HL
    LD A,X6_PARAM
    LD B,3
    CALL Ask
    JP NZ,ConnectWipe
    LD HL,0x0103
    LD (Request+4),HL
    LD A,X6_PARAM
    LD B,2
    CALL Ask
    JP NZ,ConnectWipe
    LD HL,PUser
    LD C,4
    CALL ParamText
    JP NZ,ConnectWipe
    LD A,(PAuth)
    OR A
    JR NZ,ConnectKey
    LD HL,Secret
    LD C,5
    CALL ParamText
    JP NZ,ConnectWipe
    JR ConnectSize
ConnectKey:
    LD HL,PKey
    LD C,6
    CALL ParamText
    JP NZ,ConnectWipe
ConnectSize:
    CALL WipeSecret
    CALL SendSize
    RET NZ
    CALL SendShares
    RET NZ
ConnectGo:
    LD A,X6_OPEN
    LD B,0
    CALL Ask
    RET NZ
; STATUS until open (2). Connecting (1) waits, and a key gives up; closed by
; the peer (3), failed (4) or closed (5) prints the runtime's reason.
    LD DE,Deadline
    LD HL,ConnMs
    CALL clock_set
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
    LD DE,Deadline
    CALL clock_pause
    JR NC,ConnectWait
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
    CALL ShareStatus
    JP Terminal
ConnectWipe:
    JP WipeSecret

; PickShares: HL = the profile's share list (or an empty one): /S's list
; when it named one, else that, into Shares, checked (ShareCheck). Out: Z
; when it reads; NZ with the reason printed. Clobbers everything.
PickShares:
    LD A,(ForceShare)
    OR A
    JR Z,PickSharesCopy
    LD HL,ForceShare
PickSharesCopy:
    LD DE,Shares
    CALL CopyUpper
    LD HL,Shares
    JP ShareCheck

; SendShares: PARAM 9 with Shares, when it names any. Out: Z when taken.
SendShares:
    LD HL,Shares
    LD C,9
    JP ParamText

; ShareCheck: HL = a share list, B:RW,A:RO with user areas after a second
; colon (B:RW:0.1), as the host reads it (X6DriveShares): only A: and B:, RW
; or RO, user areas 0-15, no drive twice; an empty list shares nothing. Out:
; Z when it reads; NZ with "SSH: <the reason>." printed. Clobbers everything.
ShareCheck:
    XOR A
    LD (ShareSeen),A
ShareEntry:
    LD A,(HL)
    OR A
    RET Z
    CP ','
    JR Z,ShareSkip
    CP ' '
    JR NZ,ShareDrive
ShareSkip:
    INC HL
    JR ShareEntry
ShareDrive:
    LD (ShareRaw),HL
    CALL Upper
    LD D,A
    INC HL
    LD A,(HL)
    CP ':'
    JP NZ,ShareBadForm
    LD A,D
    CP 'M'
    JP Z,ShareRam
    LD E,1
    CP 'A'
    JR Z,ShareMode
    LD E,2
    CP 'B'
    JP NZ,ShareNotFloppy
ShareMode:
    INC HL
    LD A,(HL)
    CALL Upper
    CP 'R'
    JP NZ,ShareBadMode
    INC HL
    LD A,(HL)
    CALL Upper
    CP 'W'
    JR Z,ShareModeOk
    CP 'O'
    JP NZ,ShareBadMode
ShareModeOk:
    INC HL
    LD A,(HL)
    CP ':'
    JR Z,ShareUsers
    CALL ShareEnd
    JP NZ,ShareBadMode
    JR ShareOnce
; User areas: numbers 0-15, separated by dots, at least one.
ShareUsers:
    INC HL
    LD A,(HL)
    SUB '0'
    CP 10
    JP NC,ShareBadUsers
ShareUser:
    LD C,0
ShareUserDigit:
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,ShareUserEnd
    LD B,A
    LD A,C
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,A
    ADD A,B
    LD C,A
    CP 16
    JP NC,ShareBadUsers
    INC HL
    JR ShareUserDigit
ShareUserEnd:
    LD A,(HL)
    CP '.'
    JR NZ,ShareUsersEnd
    INC HL
    LD A,(HL)
    SUB '0'
    CP 10
    JR C,ShareUser
    LD A,(HL)
    CP '.'
    JR Z,ShareUserEnd
    CALL ShareEnd
    JR Z,ShareOnce
    JP ShareBadUsers
ShareUsersEnd:
    CP ':'
    JP Z,ShareBadForm
    CALL ShareEnd
    JP NZ,ShareBadUsers
; Each drive once.
ShareOnce:
    LD A,(ShareSeen)
    AND E
    JR NZ,ShareTwice
    LD A,(ShareSeen)
    OR E
    LD (ShareSeen),A
    JP ShareEntry
; ShareEnd: Z when A ends an entry (the end, a comma, a space).
ShareEnd:
    OR A
    RET Z
    CP ','
    RET Z
    CP ' '
    RET
ShareTwice:
    PUSH DE
    LD DE,Prefix
    CALL Print
    POP DE
    LD A,D
    CALL ShareLetter
    LD DE,ShareTwiceText
    JR ShareSay
ShareRam:
    LD DE,ShareRamText
    JR ShareSay
ShareNotFloppy:
    PUSH DE
    LD DE,Prefix
    CALL Print
    POP DE
    LD A,D
    CALL ShareLetter
    LD DE,ShareFloppyText
    JR ShareSay
ShareBadForm:
    LD DE,ShareFormText
    JR ShareRawSay
ShareBadMode:
    LD DE,ShareModeText
    JR ShareRawSay
ShareBadUsers:
    LD DE,ShareUsersText
; "SSH: <the entry>: <why>."
ShareRawSay:
    PUSH DE
    LD DE,Prefix
    CALL Print
    LD HL,(ShareRaw)
ShareRawByte:
    LD A,(HL)
    CALL ShareEnd
    JR Z,ShareRawDone
    CALL PutC
    INC HL
    JR ShareRawByte
ShareRawDone:
    POP DE
ShareSay:
    CALL Print
    OR 1
    RET
; ShareLetter: "X:" for the drive letter in A.
ShareLetter:
    CALL PutC
    LD A,':'
    JP PutC

; ShareStatus: with drives shared, SHARE until the host says how the share
; stands (a few seconds at most), then one line: ready, the sshfs command
; for the remote; unavailable, its reason. The line goes to the main screen
; now and opens the session's screen (ShareLine). Clobbers everything.
ShareStatus:
    XOR A
    LD (ShareLine),A
    LD A,(Shares)
    OR A
    RET Z
    LD DE,Deadline
    LD HL,ShareMs
    CALL clock_set
ShareStatusPoll:
    LD A,X6Share
    LD B,0
    CALL X6Do
    RET NZ
    LD A,(x6_reply+4)
    CP 2
    JR Z,ShareReady
    CP 3
    JR Z,ShareReady
    CP 4
    JR Z,ShareUnavailable
    CP 1
    RET NZ
    LD DE,Deadline
    CALL clock_pause
    JR NC,ShareStatusPoll
    LD HL,ShareAskedText
    LD DE,ShareLine
    CALL CopyZ
    JR ShareShow
; "SSH: SHARING <list>. ON THE REMOTE: sshfs -o directport=<port> localhost:/ ~/hc2000"
ShareReady:
    LD HL,ShareSharing
    LD DE,ShareLine
    CALL CopyZ
    CALL ShareReplyText
    LD HL,ShareRemote
    CALL CopyZ
    LD HL,(x6_reply+5)
    CALL DecTo
    LD HL,ShareMount
    CALL CopyZ
    JR ShareShow
; "SSH: <the reason>"
ShareUnavailable:
    LD HL,Prefix
    LD DE,ShareLine
    CALL CopyText
    CALL ShareReplyText
ShareShow:
    XOR A
    LD (DE),A
    LD HL,ShareLine
    CALL PrintZ
    JP Crlf

; ShareReplyText: the SHARE reply's text (after stage and port) to DE; DE
; after it. Clobbers A, BC, HL.
ShareReplyText:
    LD A,(x6_reply+3)
    SUB 3
    RET C
    RET Z
    LD C,A
    LD B,0
    LD HL,x6_reply+7
    LDIR
    RET

; CopyText: the '$'-ended text at HL to DE, without the '$'; DE after it.
CopyText:
    LD A,(HL)
    CP '$'
    RET Z
    LD (DE),A
    INC HL
    INC DE
    JR CopyText

; SendSize: PARAM 7 and 8, the chosen screen's columns and rows. Out: Z when
; both were taken. Clobbers everything.
SendSize:
    LD A,7
    LD (Request+4),A
; The columns: a byte, or a word past 255 (the card's 320).
    LD HL,(ScrCols)
    LD (Request+5),HL
    LD A,H
    OR A
    LD B,2
    JR Z,SendSizeCols
    INC B
SendSizeCols:
    LD A,X6_PARAM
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
    LD HL,(ScrCols)
    LD (Request+4),HL
    LD A,(ScrRows)
    LD B,2
    INC H
    DEC H
    JR Z,SendResizeRows
    LD (Request+6),A
    LD A,X6_RESIZE
    LD B,3
    JP Ask
SendResizeRows:
    LD (Request+5),A
    LD A,X6_RESIZE
    JP Ask

; ConnectDefault: the host's default connection. USE DEFAULT stages its
; host, port, user and key in slot 1 on the host; SSH adds the screen's size
; and, for a password login, the password typed now, and opens it.
; Clobbers everything.
ConnectDefault:
    LD DE,DefaultIs
    CALL Print
    LD HL,DefText
    CALL PrintZ
    CALL Crlf
; The default shares only what /S names.
    LD HL,NoShares
    CALL PickShares
    RET NZ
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
; The VGA when the machine has the X2 (SSH /H: the HC console).
    LD A,1
    LD (DefaultMode),A
    CALL ChooseScreen
    XOR A
    LD (DefaultMode),A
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
    CALL SendShares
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
; A root step refused: "SSH: THE X5 REFUSED <STEP>, CODE <nn>."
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

; PrintReason: "SSH: " and the STATUS reply's reason text, then the line end.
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
; refusal has been printed ("SSH: <OP> REFUSED: <WHY>.") and NZ. Clobbers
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
; The share line, when there is one, is the session's first line.
    LD HL,ShareLine
TermBanner:
    LD A,(HL)
    OR A
    JR Z,TermBannerDone
    PUSH HL
    CALL Feed
    POP HL
    INC HL
    JR TermBanner
TermBannerDone:
    LD A,(ShareLine)
    OR A
    JR Z,TermLoop
    LD A,Cr
    CALL Feed
    LD A,Lf
    CALL Feed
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
    JR Z,TermWait
    LD HL,(x6_reply+5)
    LD A,H
    OR L
    JP NZ,TermLoop
    CALL TermRestore
    CALL PrintReason
    JP CloseSlot
; TermWait: an open session with nothing typed, nothing to send and nothing
; received sleeps until the next interrupt (the frame's, 50 times a second)
; before it looks again. Each look talks to the cards through their ports,
; and an emulator at 140 MHz or more runs those accesses one at a time: a
; loop that only polls would take the host's whole time and leave keys
; seconds late, where a halted CPU costs nothing. With interrupts off (LD
; A,I copies IFF2 to P/V) it looks again at once, as before.
TermWait:
    LD A,(SendLen)
    OR A
    JP NZ,TermLoop
    LD A,I
    JP PO,TermLoop
    HALT
    JP TermLoop

; TermModePoll: a host can change the X2 mode while SSH owns the console.
; Re-read the mode (BDOS 115, or the card's 0xB2 receipt where the BDOS has
; no such function) only on idle, then clear the active-only model and
; report a changed geometry to the SSH peer. Clobbers everything.
TermModePoll:
    LD A,(VgaMode)
    LD B,A
    LD A,(CardCon)
    OR B
    RET Z
    LD A,(LastMode)
    LD (PreviousMode),A
    CALL ReadVgaMode
    LD A,(LastMode)
    LD B,A
    LD A,(PreviousMode)
    CP B
    RET Z
    CALL HomeTerm
; The card's console starts a new mode black on white with its cursor home:
; the session's colours are set again and nothing is taken as already sent.
    LD A,(CardCon)
    OR A
    JR Z,TermModeClear
    XOR A
    LD (HcAttrOk),A
    LD (HcRow),A
    LD (HcCol),A
    LD (InAlt),A
    LD A,0x07
    CALL CardSetAttr
    LD A,(Direct)
    OR A
    CALL NZ,DirectStart
TermModeClear:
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
; HomeTerm: the cursor home, the whole screen the region, no wrap pending.
; Out: A = 0. Clobbers nothing else.
HomeTerm:
    LD A,(LastRow)
    LD (Bot),A
    XOR A
    LD (VgaCursorShown),A
    LD (Row),A
    LD (Col),A
    LD (Col+1),A
    LD (Top),A
    LD (WrapNext),A
    RET
TermReset:
    CALL HomeTerm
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
    LD (SavCol+1),A
    LD (Bold),A
    LD (VgaCursorOff),A
    LD (VgaBatches),A
    LD (InAlt),A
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
    LD A,(CardCon)
    OR A
    JR Z,TermResetHcBorder
; The card's console: plain white on black (no bright, which ESC I and ESC P
; cannot clear), CP/M's own attribute kept for the way out.
    CALL CardReadAttr
    LD (CardSaved),A
    LD A,0x07
    CALL CardSetAttr
    LD A,(Direct)
    OR A
    CALL NZ,DirectStart
    JR TermResetScreen
TermResetHcBorder:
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
    LD A,(CardCon)
    OR A
    JR NZ,TermRestoreCard
    CALL BorderCpm
    LD A,(CpmState)
    CALL EmitAttr
TermRestoreEnd:
    CALL CursorShow
    LD A,(LastRow)
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,Cr
    CALL Out
    LD A,Lf
    JP Out
; On the card: normal glyphs, not inverse (EmitAttr with no colour change),
; then CP/M's attribute exactly as it was (bright included).
TermRestoreCard:
    LD A,(Direct)
    OR A
    CALL NZ,DirectEnd
    LD A,(HcAttr)
    AND 0x3F
    CALL EmitAttr
    LD A,(CardSaved)
    CALL CardSetAttr
    JR TermRestoreEnd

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

; SendDecW: HL in decimal (DecWrite's digits). Clobbers everything.
SendDecW:
    LD DE,DecText
    CALL DecWrite
    LD HL,DecText
SendDecWNext:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    CALL SendAdd
    POP HL
    INC HL
    JR SendDecWNext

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
    LD (Col+1),A
    LD (WrapNext),A
    RET
ControlBs:
    XOR A
    LD (WrapNext),A
    LD HL,(Col)
    LD A,H
    OR L
    RET Z
    DEC HL
    LD (Col),HL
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
    LD (Col+1),A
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
    LD A,(NParam)
    ADD A,A
    LD L,A
    LD H,0
    PUSH DE
    LD DE,ParamsW-2
    ADD HL,DE
    POP DE
    LD (HL),E
    INC HL
    LD (HL),D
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
; P0DefW / P1DefW: the first / second parameter whole, in HL, 1 for 0 or
; absent. Clobbers A.
P0DefW:
    LD HL,0
    LD A,(NParam)
    OR A
    JR Z,PDefWOne
    LD HL,(ParamsW)
    JR PDefWOne
P1DefW:
    LD HL,0
    LD A,(NParam)
    CP 2
    JR C,PDefWOne
    LD HL,(ParamsW+2)
PDefWOne:
    LD A,H
    OR L
    RET NZ
    INC HL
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
    LD E,A
    LD D,0
    LD HL,(Col)
    ADD HL,DE
; ColClampSet: HL at most the last column, then ColSetHL.
ColClampSet:
    CALL ClampColHL
    JR ColSetHL
; ColSet: A = the column; ColSetHL: HL = the column. Both end a pending wrap.
ColSet:
    LD L,A
    LD H,0
ColSetHL:
    LD (Col),HL
    XOR A
    LD (WrapNext),A
    RET
CsiCub:
    CALL P0Def
    LD E,A
    LD D,0
    LD HL,(Col)
    OR A
    SBC HL,DE
    JR NC,ColSetHL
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
    CALL P0DefW
    DEC HL
    JR ColClampSet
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
    CALL P1DefW
    DEC HL
    JR ColClampSet

; ClampColHL: HL at most the screen's last column. Keeps everything else.
ClampColHL:
    PUSH DE
    PUSH HL
    LD DE,(LastCol)
    EX DE,HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,ClampColHLDone
    LD HL,(LastCol)
ClampColHLDone:
    POP DE
    RET

; ClampRow: A at most the screen's last row. Keeps everything else.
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
    LD HL,(Col)
    LD A,L
    OR 7
    LD L,A
    INC HL
    JP ColClampSet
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
    LD HL,(Col)
    LD A,H
    OR L
    JP Z,ColSetHL
    DEC HL
    LD A,L
    AND 0xF8
    LD L,A
    LD (Col),HL
    DJNZ CsiCbtLoop
    XOR A
    LD (WrapNext),A
    RET

; ED: 0 below, 1 above, 2 and 3 all.
CsiEd:
    XOR A
    LD (WrapNext),A
    CALL Param0
    CALL IfDirect
    DW DirectEd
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
    CALL IfDirect
    DW DirectEl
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
    CALL IfDirect
    DW DirectEch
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
    CALL IfDirect
    DW DirectIch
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
    CALL IfDirect
    DW DirectDch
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
    CALL IfDirect
    DW DirectIl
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
    CALL IfDirect
    DW DirectDl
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
    LD (Col+1),A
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
    CALL IfDirect
    DW DirectSu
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
    CALL IfDirect
    DW DirectSd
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
    LD HL,(Col)
    INC HL
    CALL SendDecW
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
    LD A,(Direct)
    OR A
    JP Z,ClearAll
; Direct: the card keeps the main screen (ESC V) and shows a clear one, its
; cursor home.
    LD A,'V'
    CALL EscOut
    JP DirectHomed
AltLeave:
    LD A,(InAlt)
    OR A
    RET Z
    XOR A
    LD (InAlt),A
    LD A,(Direct)
    OR A
    RET Z
; Direct: the main screen back as it was (ESC v): its cursor and colours are
; the card's own again, so both are set anew before the next character.
    LD A,'v'
    CALL EscOut
    XOR A
    LD (HcAttrOk),A
    DEC A
    LD (CardRow),A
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
    LD A,'u'
    JP EscOut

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
    LD A,'t'
    JP EscOut

; SaveCursor / RestoreCursor: position, attribute and character sets.
SaveCursor:
    LD A,(Row)
    LD (SavRow),A
    LD HL,(Col)
    LD (SavCol),HL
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
    LD HL,(SavCol)
    LD (Col),HL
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
    CALL IfDirect
    DW PutGlyphDirect
    LD (LastGlyph),A
    PUSH AF
    LD A,(WrapNext)
    OR A
    JR Z,PutGlyphAt
    XOR A
    LD (WrapNext),A
    LD (Col),A
    LD (Col+1),A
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

; ScreenWidthPixels: HL = the active terminal width in pixels (4 or 8 a
; column). Clobbers A.
ScreenWidthPixels:
    LD A,(ScrCols)
    JP ColPixels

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
    LD A,(LastRow)
    CP D
    JR NZ,DrawCellGo
    LD A,(LastCol)
    CP E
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
    LD A,(ScrCols)
    LD B,A
    LD A,(HcCol)
    INC A
    CP B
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
    LD A,'A'
    CALL EscOut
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
    CALL IfDirect
    DW DirectHere
    CALL RowCol
    JP MoveHc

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
    LD A,'I'
    CALL EscOut
    LD A,C
    AND 0x07
    ADD A,'0'
    CALL Out
EmitPaper:
    LD A,B
    AND 0x38
    JR Z,EmitInverse
    LD A,'P'
    CALL EscOut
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
    LD A,'k'
    BIT 6,C
    JR Z,EmitInverseOut
    LD A,'j'
EmitInverseOut:
    CALL EscOut
EmitSemi:
    BIT 7,B
    RET Z
    LD A,'q'
    BIT 7,C
    JR Z,EmitSemiOut
    LD A,'p'
EmitSemiOut:
    JP EscOut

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
    CALL IfDirect
    DW DirectScrollUp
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
    LD A,(LastRow)
    LD B,A
    LD A,(SBot)
    CP B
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
    CALL IfDirect
    DW DirectScrollDown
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
    LD A,(LastRow)
    LD B,A
    LD A,(SBot)
    CP B
    RET NC
    INC A
    LD D,A
    LD E,0
    CALL MoveHc
    LD A,0x13
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    LD A,(LastRow)
    LD D,A
    JP RepaintRow

; ClearAll: every cell blank; the HC console cleared (0x1A, cursor home) or
; the VGA cleared to the background. Clobbers everything.
ClearAll:
    LD A,(Direct)
    OR A
    JR NZ,DeviceClear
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
    LD (CardRow),A
    LD (CardCol),A
    LD (CardCol+1),A
    RET

; RepaintAll: the screen cleared to the session's background, then every
; cell that is not a blank in those colours drawn again. Clobbers everything.
RepaintAll:
    LD A,(Direct)
    OR A
    RET NZ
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
    CALL RowPixels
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
; Direct (hc2000-x2-console-terminal): the session on the card's console with
; no screen model, the card doing the terminal work through hc-term's VGA
; codes (the hc-term codes, X2.HCD): ESC W r r c c places its cursor, ESC T t t b b
; sets its scroll region, ESC L / M / S / D n n move lines, ESC N / K / X n n
; characters, ESC V / v the alternate screen, ESC H keeps the cursor at the
; right edge so SSH does the wrapping, as a terminal does. Counts and rows are
; two digits each, 20h + 0..63.

; IfDirect: CALL IfDirect, then a handler's address: in Direct the handler
; runs in the caller's place (as if jumped to); otherwise the caller goes on
; after the address. Keeps every register and the flags.
IfDirect:
    EX (SP),HL
    PUSH AF
    LD A,(Direct)
    OR A
    JR Z,IfDirectNot
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    DEC HL
    DEC HL
IfDirectNot:
    INC HL
    INC HL
    POP AF
    EX (SP),HL
    RET

; DirectStart: the session takes the card's console: the cursor held at the
; edge, the card's region and cursor not known yet. Clobbers A.
DirectStart:
    LD A,'H'
    CALL EscOut
    LD A,0xFF
    LD (CardTop),A
    LD (CardRow),A
    RET

; DirectEnd: the console back as a CP/M console: the main screen, the whole
; screen as the region, its own wrap; the HC-console path places the cursor
; afterwards. Clobbers A, HL.
DirectEnd:
    LD A,'v'
    CALL EscOut
    LD A,'T'
    CALL EscOut
    LD HL,0
    CALL OutDigits
    LD HL,0
    CALL OutDigits
    LD A,'h'
    CALL EscOut
    LD A,0xFF
    LD (HcRow),A
    RET

; OutDigits: HL (0-4095) as two digits, 20h + HL / 64 and 20h + HL mod 64.
; Keeps BC, DE. Clobbers A, HL.
OutDigits:
    LD A,L
    AND 0x3F
    PUSH AF
    ADD HL,HL
    ADD HL,HL
    LD A,H
    ADD A,0x20
    CALL Out
    POP AF
    ADD A,0x20
    JP Out

; DirectHere: the card's cursor to the session's (Row, Col). DirectAt: to row
; D, column HL. Nothing is sent when it is there already. Keeps BC, DE.
DirectHere:
    LD A,(Row)
    LD D,A
    LD HL,(Col)
DirectAt:
    LD A,(CardRow)
    CP D
    JR NZ,DirectAtGo
    PUSH DE
    LD DE,(CardCol)
    OR A
    SBC HL,DE
    ADD HL,DE
    POP DE
    RET Z
DirectAtGo:
    LD A,D
    LD (CardRow),A
    LD (CardCol),HL
    LD A,'W'
    CALL EscOut
    PUSH HL
    LD L,D
    LD H,0
    CALL OutDigits
    POP HL
    JP OutDigits

; DirectHomed: ESC T, ESC V and CAN leave the card's cursor home.
DirectHomed:
    XOR A
    LD (CardRow),A
    LD (CardCol),A
    LD (CardCol+1),A
    RET

; DirectRegion: B = top, C = bottom: the card's scroll region, unless it is
; that already (ESC T homes the card's cursor). Keeps BC, DE.
DirectRegion:
    LD A,(CardTop)
    CP B
    JR NZ,DirectRegionSet
    LD A,(CardBot)
    CP C
    RET Z
DirectRegionSet:
    LD A,B
    LD (CardTop),A
    LD A,C
    LD (CardBot),A
    LD A,'T'
    CALL EscOut
    LD L,B
    LD H,0
    CALL OutDigits
    LD L,C
    LD H,0
    CALL OutDigits
    JR DirectHomed

; DirectCode: E = the letter, A = n (1..): ESC letter n n, in the erase
; colours (blanks come in the current colours). Clobbers everything.
DirectCode:
    PUSH AF
    PUSH DE
    CALL EmitErase
    POP DE
    LD A,E
    CALL EscOut
    POP AF
    LD L,A
    LD H,0
    JP OutDigits

; DirectScrollUp / DirectScrollDown: B = top, C = bottom: the region one line
; up (LF at its bottom) or down (reverse index at its top).
DirectScrollUp:
    CALL DirectRegion
    LD A,1
    LD E,'S'
    JR DirectCode
DirectScrollDown:
    CALL DirectRegion
    LD A,1
    LD E,'D'
    JR DirectCode

; SU / SD: the session's region n lines up / down.
DirectSu:
    LD E,'S'
    JR DirectRegionCode
DirectSd:
    LD E,'D'
DirectRegionCode:
    PUSH AF
    LD A,(Top)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL DirectRegion
    POP AF
    JR DirectCode

; IL / DL: n lines in / out at the cursor's row, inside the session's
; region; the cursor to the line's start.
DirectIl:
    LD E,'L'
    JR DirectLines
DirectDl:
    LD E,'M'
DirectLines:
    PUSH AF
    PUSH DE
    CALL InRegion
    POP DE
    JR C,DirectLinesOut
    LD A,(Top)
    LD B,A
    LD A,(Bot)
    LD C,A
    CALL DirectRegion
    PUSH DE
    CALL CsiLineHome
    CALL DirectHere
    POP DE
    POP AF
    JR DirectCode
DirectLinesOut:
    POP AF
    RET

; ICH / DCH / ECH: n characters in / out / blanked at the cursor.
DirectIch:
    LD E,'N'
    JR DirectChars
DirectDch:
    LD E,'K'
    JR DirectChars
DirectEch:
    LD E,'X'
DirectChars:
    PUSH AF
    PUSH DE
    XOR A
    LD (WrapNext),A
    CALL DirectHere
    POP DE
    POP AF
    JR DirectCode

; ED: 0 below (ESC Y from the cursor), 1 above (the rows above with ESC B,
; then the line up to the cursor), 2 and 3 all.
DirectEd:
    OR A
    JR Z,DirectEdBelow
    DEC A
    JP NZ,ClearAll
    LD A,(Row)
    OR A
    JR Z,DirectElLeft
    LD B,A
    LD D,0
DirectEdRow:
    PUSH BC
    PUSH DE
    LD HL,0
    CALL DirectAt
    CALL EmitErase
    LD A,'B'
    CALL EscOut
    POP DE
    POP BC
    INC D
    DJNZ DirectEdRow
    JR DirectElLeft
DirectEdBelow:
    CALL DirectHere
    CALL EmitErase
    LD A,'Y'
    JP EscOut

; EL: 0 right (ESC B), 1 left (ESC X col + 1 from the line's start), 2 the
; line.
DirectEl:
    OR A
    JR Z,DirectElRight
    DEC A
    JR Z,DirectElLeft
    LD A,(Row)
    LD D,A
    LD HL,0
    CALL DirectAt
    JR DirectElB
DirectElRight:
    CALL DirectHere
DirectElB:
    CALL EmitErase
    LD A,'B'
    JP EscOut
DirectElLeft:
    LD A,(Row)
    LD D,A
    LD HL,0
    CALL DirectAt
    CALL EmitErase
    LD A,'X'
    CALL EscOut
    LD HL,(Col)
    INC HL
    JP OutDigits

; PutGlyphDirect: A = a glyph (as the model would hold it): drawn at the
; cursor on the card, the cursor on; at the right edge a wrap is pending, as
; on a terminal, and the card's cursor stays there (ESC H).
PutGlyphDirect:
    LD (LastGlyph),A
    PUSH AF
    LD A,(WrapNext)
    OR A
    JR Z,PutGlyphDirectAt
    XOR A
    LD (WrapNext),A
    LD (Col),A
    LD (Col+1),A
    CALL LineFeed
PutGlyphDirectAt:
    CALL DirectHere
    POP AF
    CP 0xB0
    JR C,PutGlyphDirectGlyph
    SUB 0xB0
    LD HL,HcBlocks
    ADD A,L
    LD L,A
    JR NC,PutGlyphDirectBlock
    INC H
PutGlyphDirectBlock:
    LD A,(HL)
PutGlyphDirectGlyph:
    PUSH AF
    LD A,(Bold)
    OR A
    LD A,(CurAttr)
    JR Z,PutGlyphDirectAttr
    OR 0x08
PutGlyphDirectAttr:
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
    LD HL,(Col)
    LD DE,(LastCol)
    OR A
    SBC HL,DE
    JR NC,PutGlyphDirectEdge
    ADD HL,DE
    INC HL
    LD (Col),HL
    LD (CardCol),HL
    RET
PutGlyphDirectEdge:
    LD A,(AutoWrap)
    LD (WrapNext),A
    RET

; ---------------------------------------------------------------------------
; The X2 VGA back end.
;
; ChooseScreen: after HELLO (so x6_record holds the machine's identity
; record): the VGA when it was asked for (SSH /V, the default connection,
; or a profile of 80 columns) or when CON: is already on the card, the
; machine has the X2 card (capability bit 7) and the console font is in RAM
; at VgaFont; otherwise the HC console (SSH /H always, and the card showing
; the ULA's own picture unless SSH /V). Sets VgaMode,
; ScrCols, ScrRows, LastCol, LastRow. Clobbers everything.
ChooseScreen:
    XOR A
    LD (VgaMode),A
    LD (CardCon),A
    LD A,(ForceHc)
    OR A
    JR NZ,ChooseHc
    LD A,(DefaultMode)
    LD (VgaQuiet),A
    LD A,(ForceVga)
    OR A
    JR NZ,ChooseVga
; CON: on the card (IOBYTE bits 0-1 = 3, as MODE and X2INST set them): the
; card is the screen in front of the person, so the session takes it whole
; through the card's own text console, as CP/M's console does there: the
; card draws and scrolls the text itself, with no wait and no Present, where
; the VGA back end draws every cell as a glyph and scrolls the whole bitmap
; (about 74 ms a line in MODE 2). SSH /V keeps the drawn VGA; quietly the HC
; console where the machine has no X2.
    LD A,(Iobyte)
    AND 3
    CP 3
    JR Z,ChooseCard
; The card showing the ULA's own picture (MODE ULA, its mode 4): the HC
; screen is the one in front of the person, so the session stays on the HC
; console and leaves the card's picture alone; only SSH /V takes the VGA.
    LD A,(x6_record+7)
    RLA
    CALL C,Receipt
    JR NZ,ChooseNotUla
    CP 4
    JR Z,ChooseHc
    CP 5
    JR Z,ChooseHc
ChooseNotUla:
    LD A,(DefaultMode)
    OR A
    JR NZ,ChooseVga
ChooseProfile:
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
; ChooseCard: the card's text console at the mode's size (ReadVgaMode sets
; it), when the machine has the X2; VgaMode stays 0, so the HC console's
; code path draws, its bytes going to the card's data port (Out).
ChooseCard:
    LD A,(x6_record+7)
    BIT 7,A
    JR Z,ChooseHc
    LD A,1
    LD (CardCon),A
    JP ReadVgaMode
ChooseNoVga:
; The default connection and a console on the card take the VGA when it is
; there, and say nothing when it is not.
    LD A,(VgaQuiet)
    OR A
    JR NZ,ChooseHc
    LD DE,NoVga
    CALL Print
ChooseHc:
    LD A,HcCols
    LD B,HcRows
    JP ModeClamp
; Receipt: the card's 0xB2 receipt from the X2 selector port: Z and A = the
; card's mode (0-2, or 4 while it shows the ULA's own picture) when the card
; answers it, NZ otherwise. Clobbers A, BC.
Receipt:
    LD BC,X2Selector
    LD A,0xB2
    OUT (C),A
    IN A,(C)
    CP 0xB2
    RET NZ
    IN A,(C)
    CP 1
    RET NZ
    IN A,(C)
    CP A
    RET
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
    CALL Receipt
    JR NZ,ReadVgaModeUnknown
    CP 3
    JR NC,ReadVgaModeUnknown
    LD (LastMode),A
    JR ModeGeometry
ReadVgaModeUnknown:
    LD A,0xFF
    LD (LastMode),A
ModeGeometry:
; On the card's own console (CardCon) the session is the console's size, as
; FONT makes it (hc2000-x2-font): its columns and rows from the 0xB3 receipt.
; Within the screen model (160 x 64 at most) SSH keeps the model, as before;
; past it (FONT 2's 320 x 128, MODE 2's 160 x 128) the session is the whole
; console with no model, the card doing the terminal work (Direct,
; hc2000-x2-console-terminal).
    LD A,(CardCon)
    OR A
    JR Z,ModeByMode
    LD BC,X2Selector
    LD A,0xB3
    OUT (C),A
    LD D,4
ModeCardSkip:
    IN A,(C)
    DEC D
    JR NZ,ModeCardSkip
    IN E,(C)
    IN D,(C)
    IN L,(C)
    IN H,(C)
    LD A,H
    OR D
    JR NZ,ModeDirect
    LD A,(ModelStride)
    CP E
    JR C,ModeDirect
    LD A,(ModelRows)
    CP L
    JR C,ModeDirect
    LD A,E
    LD B,L
    JR ModeClamp
ModeDirect:
    LD A,1
    LD (Direct),A
    LD (ScrCols),DE
    DEC DE
    LD (LastCol),DE
    LD A,L
    LD (ScrRows),A
    DEC A
    LD (LastRow),A
    RET
ModeByMode:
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
    CALL VgaCellsFor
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
    LD L,A
    LD H,0
    LD (ScrCols),HL
    DEC HL
    LD (LastCol),HL
    XOR A
    LD (Direct),A
    LD A,B
    LD (ScrRows),A
    DEC A
    LD (LastRow),A
    RET

; VgaCellsFor: the cell size and colours of LastMode's screen (keeps A and B,
; the columns and rows): the legacy 320 x 240 terminal draws 4 x 8 cells, MODE
; 0 (320 x 240, 40 x 30) 8 x 8, MODES 1 (640 x 480, 80 x 30) and 2 (1280 x 1024,
; 160 x 64) 8 x 16, so the session fills the screen (hc2000-ssh-terminal-resize).
; The cells are the console's 4 x 8 glyphs drawn twice as wide
; and, in MODES 1 and 2, twice as high (the card's scaled DrawGlyph). MODE 2
; has sixteen colours, the HC palette in entries 0-15: the ANSI colours map
; onto them; the other modes keep SSH's own colours in entries 16-31.
VgaCellsFor:
    PUSH AF
    PUSH BC
    LD A,(LastMode)
    LD BC,0x0000                  ; B = wide cells, C = tall cells
    CP 0xFF
    JR Z,VgaCellsSet
    LD B,1
    OR A
    JR Z,VgaCellsSet
    LD C,1
VgaCellsSet:
    LD A,B
    LD (VgaWide),A
    INC A
    LD (VgaGlyphSx),A
    LD A,C
    LD (VgaTall),A
    INC A
    LD (VgaGlyphSy),A
    ADD A,B                       ; sy + wide = 1 only at scale 1 x 1: the plain 10-byte glyph
    CP 1
    LD A,10
    JR Z,VgaCellsLen
    LD A,12
VgaCellsLen:
    LD (VgaGlyphFrame+2),A
    ADD A,8
    LD (VgaGlyphLen),A
    CALL RowPixels1
    LD (VgaScrollRows),HL
    LD (VgaScrollStep),HL
    LD A,(LastMode)
    CP 2
    LD HL,VgaPalOwn
    JR NZ,VgaCellsPal
    LD HL,VgaPalHc
VgaCellsPal:
    LD DE,VgaPal
    LD BC,16
    LDIR
    POP BC
    POP AF
    RET

; RowPixels: HL = A text rows in pixels (8 or 16 a row). RowPixels1: one row.
; ColPixels: HL = A columns in pixels (4 or 8 a column). Keep BC, DE.
RowPixels1:
    LD A,1
RowPixels:
    CALL Times8
    LD A,(VgaTall)
    OR A
    RET Z
    ADD HL,HL
    RET
ColPixels:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD A,(VgaWide)
    OR A
    RET Z
    ADD HL,HL
    RET

; VgaColour: A = an ANSI colour 0-15, out A = its palette entry. Keeps BC, DE, HL.
VgaColour:
    PUSH HL
    PUSH DE
    AND 0x0F
    LD E,A
    LD D,0
    LD HL,VgaPal
    ADD HL,DE
    LD A,(HL)
    POP DE
    POP HL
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
    CALL VgaColour
    LD B,A
    LD A,C
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x07
    CALL VgaColour
    BIT 7,C
    JR Z,VgaCellPlain
    LD C,B
    LD B,A
    LD A,C
VgaCellPlain:
    LD (VgaGlyphPaper),A
    LD A,B
    LD (VgaGlyphInk),A
; The cell's corner: x = column * the cell width, y = row * its height.
    LD A,E
    CALL ColPixels
    LD (VgaGlyphX),HL
    LD A,D
    CALL RowPixels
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
    LD A,(VgaGlyphLen)
    LD D,A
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
    CALL RowPixels
    LD (VgaScrollY),HL
    LD A,(STop)
    LD B,A
    LD A,(SBot)
    SUB B
    INC A
    CALL RowPixels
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
    CALL RowPixels
    LD (VgaCopyH),HL
    LD A,(STop)
    CALL RowPixels
    LD (VgaCopySY),HL
    LD DE,(VgaScrollRows)
    ADD HL,DE
    LD (VgaCopyY),HL
    CALL ScreenWidthPixels
    LD (VgaCopyW),HL
    LD HL,VgaCopyFrame
    LD D,20
    CALL VgaSend
VgaScrollDownFill:
    LD A,(STop)
    CALL RowPixels
    LD (VgaY),HL
    LD HL,0
    LD (VgaX),HL
    CALL ScreenWidthPixels
    LD (VgaW),HL
    LD HL,(VgaScrollRows)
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
    LD A,E
    CALL ColPixels
    LD (VgaX),HL
    LD A,D
    CALL RowPixels
    LD (VgaY),HL
    LD A,(ScrCols)
    SUB E
    CALL ColPixels
    LD (VgaW),HL
    LD HL,(VgaScrollRows)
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
    CALL RowPixels
    LD (VgaH),HL
    LD A,B
    CALL RowPixels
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
    JP VgaColour

; VgaSend: one X2 frame, HL = its bytes, D = its length. Waits until the
; engine is idle and no frame is open, opens one, writes the bytes and
; submits it, as the X2 resident does (x2.resident.asm). IN/OUT (C) put BC
; on the address bus: B selects the command or data port, C is their low
; byte 0x9D. Clobbers A, BC, D, HL.
VgaSend:
    LD A,1
    LD (VgaDirty),A
    XOR A
    LD (VgaLooks),A
    LD BC,X2Command
VgaSendWait:
    IN A,(C)
    AND 0x03
    JR Z,VgaSendOpen
    CALL VgaPause
    JR VgaSendWait
VgaSendOpen:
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
; VgaPause: the engine is still busy with the last frame. A glyph keeps it
; busy for some microseconds, a line's erase for about a millisecond, a
; scroll of the whole MODE 2 screen for nearly four frames and a Present
; until the frame ends. Looking again at once would hammer the port, and an
; emulator at 140 MHz or more runs each port access one instruction at a
; time: a scroll's wait cost the host seconds. So pause without touching a
; port, twice as long at each look (64 DJNZ rounds, then 128, up to 8192 at
; the eighth look: 1.5 ms in all at 140 MHz, 60 ms at 3.5), and from the
; ninth look sleep until the next interrupt (LD A,I: P/V is IFF2; with
; interrupts off, the longest pause instead). Keeps BC, DE, HL.
VgaPause:
    LD A,(VgaLooks)
    INC A
    LD (VgaLooks),A
    CP 9
    JR C,VgaPauseShort
    LD A,I
    JP PO,VgaPauseShort
    HALT
    RET
VgaPauseShort:
    PUSH BC
    PUSH HL
    LD A,(VgaLooks)
    CP 9
    JR C,VgaPauseCount
    LD A,8
VgaPauseCount:
    LD H,1
VgaPauseDouble:
    DEC A
    JR Z,VgaPauseRun
    SLA H
    JR VgaPauseDouble
VgaPauseRun:
    LD B,64
VgaPauseLoop:
    DJNZ VgaPauseLoop
    DEC H
    JR NZ,VgaPauseRun
    POP HL
    POP BC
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

; Out: A to the console through the BIOS CONOUT, or, on the card's console
; (CardCon), straight to the card: a byte on its data port with no frame
; open is console text, as CP/M's own CONOUT there sends it. Keeps BC, DE,
; HL.
Out:
    PUSH BC
    LD C,A
    LD A,(CardCon)
    OR A
    JR NZ,OutCard
    PUSH DE
    PUSH HL
    CALL BiosConout
    POP HL
    POP DE
    POP BC
    RET
OutCard:
    LD A,C
    LD BC,X2Data
    OUT (C),A
    POP BC
    RET

; CardSetAttr: A = the card console's attribute byte (ink 0-2, paper 3-5,
; bright 6), set with its own frame (opcode 33). Clobbers A, BC, D, HL.
CardSetAttr:
    LD (CardAttrByte),A
    LD HL,CardAttrFrame
    LD D,9
    JP VgaSend
; CardReadAttr: A = the card console's attribute now (the 9th byte of its
; receipt, 0xB3 on the selector port); 0x07 when the card does not answer.
; Clobbers A, BC, D.
CardReadAttr:
    LD BC,X2Selector
    LD A,0xB3
    OUT (C),A
    IN A,(C)
    CP 0xB3
    LD A,0x07
    RET NZ
    LD D,8
CardReadAttrNext:
    IN A,(C)
    DEC D
    JR NZ,CardReadAttrNext
    RET

; ---------------------------------------------------------------------------
; SSH.CFG. The file is read whole into CfgBuf (zero-ended text, CfgLen
; bytes); the menu changes lines there and writes the whole file back.
;
; ShowHelp (SSH ?): SSH.HLP, the help text that ships beside SSH.COM, typed
; from the current folder, else from C:/bin (user 1 of C:, where the
; workstation keeps SSH.COM); without it, the usage line and where the full
; guide is (SSH.HCD, READ SSH). Clobbers everything.
ShowHelp:
    XOR A
    CALL HelpLoad
    JR NZ,ShowHelpType
; C: only where the identity record says the machine has HDD drives (byte
; 11): on a floppy machine selecting C: is a fatal BDOS error.
    CALL MachineIdProbe
    JR Z,ShowHelpNone
    LD HL,x6_record
    CALL MachineIdRead
    JR Z,ShowHelpNone
    LD A,(x6_record+11)
    OR A
    JR Z,ShowHelpNone
    LD E,0xFF
    LD C,32
    CALL Bdos
    LD (HelpUser),A
    LD E,1
    LD C,32
    CALL Bdos
    LD A,3
    CALL HelpLoad
    PUSH AF
    LD A,(HelpUser)
    LD E,A
    LD C,32
    CALL Bdos
    POP AF
    JR NZ,ShowHelpType
ShowHelpNone:
    LD DE,Usage
    CALL Print
    LD DE,FullGuide
    JP Print
ShowHelpType:
    LD HL,CfgBuf
ShowHelpNext:
    LD A,(HL)
    OR A
    RET Z
    PUSH HL
    LD E,A
    LD C,2
    CALL Bdos
    POP HL
    INC HL
    JR ShowHelpNext
; HelpLoad: A = the drive (0 the current one, 3 C:): SSH.HLP read into CfgBuf
; the way LoadCfg reads SSH.CFG, the FCB's name put back after. NZ when the
; file had text. Clobbers everything.
HelpLoad:
    LD (CfgFcbInit),A
    LD HL,CfgFcbInit+9
    LD (HL),'H'
    INC HL
    LD (HL),'L'
    INC HL
    LD (HL),'P'
    CALL LoadCfg
    LD HL,CfgFcbInit+9
    LD (HL),'C'
    INC HL
    LD (HL),'F'
    INC HL
    LD (HL),'G'
    XOR A
    LD (CfgFcbInit),A
    LD HL,(CfgLen)
    LD A,H
    OR L
    RET

; LoadCfg: read SSH.CFG from the current drive, if there is one.
; Clobbers everything.
LoadCfg:
    XOR A
    LD (CfgBuf),A
    LD H,A
    LD L,A
    LD (CfgLen),HL
    CALL CfgFcbReset
    LD DE,CfgFcb
    LD C,15
    CALL Bdos
    INC A
    RET Z
    LD HL,CfgBuf
LoadCfgRecord:
    LD (CfgDma),HL
    LD DE,CfgBuf+CfgMax-128
    OR A
    SBC HL,DE
    JR NC,LoadCfgFull
    LD DE,(CfgDma)
    LD C,26
    CALL Bdos
    LD DE,CfgFcb
    LD C,20
    CALL Bdos
    OR A
    JR NZ,LoadCfgEnd
    LD HL,(CfgDma)
    LD DE,128
    ADD HL,DE
    JR LoadCfgRecord
LoadCfgFull:
    LD DE,CfgTooLong
    CALL Print
LoadCfgEnd:
    LD DE,DefDma
    LD C,26
    CALL Bdos
; The text ends at the first ^Z or zero, or where the records end.
    LD HL,CfgBuf
    LD DE,(CfgDma)
LoadCfgScan:
    LD A,(HL)
    CP CtrlZ
    JR Z,LoadCfgStop
    OR A
    JR Z,LoadCfgStop
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,LoadCfgStop
    INC HL
    JR LoadCfgScan
LoadCfgStop:
    LD (HL),0
    LD DE,CfgBuf
    OR A
    SBC HL,DE
    LD (CfgLen),HL
    RET

; SaveCfg: SSH.CFG written anew from CfgBuf, ended with ^Z. Clobbers
; everything.
SaveCfg:
    CALL CfgFcbReset
    LD DE,CfgFcb
    LD C,19
    CALL Bdos
    CALL CfgFcbReset
    LD DE,CfgFcb
    LD C,22
    CALL Bdos
    INC A
    JR Z,SaveCfgFailed
; ^Z after the text, then zeros: the last record is whole.
    LD HL,(CfgLen)
    LD DE,CfgBuf
    ADD HL,DE
    LD (HL),CtrlZ
    INC HL
    LD B,128
SaveCfgPad:
    LD (HL),0
    INC HL
    DJNZ SaveCfgPad
    LD HL,CfgBuf
SaveCfgRecord:
    LD (CfgDma),HL
    LD DE,(CfgDma)
    LD C,26
    CALL Bdos
    LD DE,CfgFcb
    LD C,21
    CALL Bdos
    OR A
    JR NZ,SaveCfgFailedClose
    LD HL,(CfgDma)
    LD DE,128
    ADD HL,DE
; Records until the one holding the ^Z is written.
    PUSH HL
    LD DE,(CfgLen)
    LD HL,CfgBuf
    ADD HL,DE
    EX DE,HL
    POP HL
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR C,SaveCfgRecord
    JR Z,SaveCfgRecord
    LD DE,CfgFcb
    LD C,16
    CALL Bdos
    LD DE,DefDma
    LD C,26
    CALL Bdos
    LD HL,(CfgLen)
    LD DE,CfgBuf
    ADD HL,DE
    LD (HL),0
    LD DE,Saved
    JP Print
SaveCfgFailedClose:
    LD DE,CfgFcb
    LD C,16
    CALL Bdos
SaveCfgFailed:
    LD DE,DefDma
    LD C,26
    CALL Bdos
    LD HL,(CfgLen)
    LD DE,CfgBuf
    ADD HL,DE
    LD (HL),0
    LD DE,NotSaved
    JP Print

; CfgFcbReset: the FCB for SSH.CFG on the current drive, fresh.
CfgFcbReset:
    LD HL,CfgFcbInit
    LD DE,CfgFcb
    LD BC,12
    LDIR
    XOR A
    LD B,24
CfgFcbZero:
    LD (DE),A
    INC DE
    DJNZ CfgFcbZero
    RET

; NextContent: HL in CfgBuf: past blank lines to the next line with text.
; Out: Z and HL = its start; NZ at the end.
NextContent:
    LD A,(HL)
    OR A
    JR Z,NextContentEnd
    CP ' '+1
    JR NC,NextContentLine
    INC HL
    JR NextContent
NextContentLine:
    XOR A
    RET
NextContentEnd:
    OR 1
    RET

; SkipLine: HL past the current line and its line end.
SkipLine:
    LD A,(HL)
    OR A
    RET Z
    INC HL
    CP Lf
    RET Z
    JR SkipLine

; LineN: HL = n (1..). Out: Z and HL = the start of the n-th line with text;
; NZ when there are fewer. Clobbers A, BC, DE.
LineN:
    LD A,H
    OR A
    JR NZ,LineNNone
    LD A,L
    OR A
    JR Z,LineNNone
    LD B,A
    LD HL,CfgBuf
LineNNext:
    CALL NextContent
    RET NZ
    DEC B
    RET Z
    CALL SkipLine
    JR LineNNext
LineNNone:
    OR 1
    RET

; ProfileN: HL = n. Out: Z with the n-th line read into the profile.
ProfileN:
    CALL LineN
    RET NZ
    JP ParseLine

; FindByName: HL = a name (one word). Out: Z with that profile read; NZ
; when no line has it. The name is kept in NameBuf. Clobbers everything.
FindByName:
    LD DE,NameBuf
    LD B,15
    CALL CopyWord
    JR NZ,FindByNameNone
    LD HL,CfgBuf
FindByNameNext:
    CALL NextContent
    RET NZ
    PUSH HL
    CALL ParseLine
    JR NZ,FindByNameSkip
    LD HL,PName
    LD DE,NameBuf
    CALL SameName
    JR NZ,FindByNameSkip
    POP HL
    XOR A
    RET
FindByNameSkip:
    POP HL
    CALL SkipLine
    JR FindByNameNext
FindByNameNone:
    OR 1
    RET

; NameTaken: HL = a name. Out: Z when a profile already has it (the
; profile fields are left as they were). Clobbers everything.
NameTaken:
    LD DE,ProfileSave
    LD BC,ProfileSize
    PUSH HL
    LD HL,PName
    LDIR
    POP HL
    CALL FindByName
    PUSH AF
    LD HL,ProfileSave
    LD DE,PName
    LD BC,ProfileSize
    LDIR
    POP AF
    RET

; SameName: HL, DE = two zero-ended names. Out: Z when they are equal,
; letters' case aside. Clobbers A, BC, DE, HL.
SameName:
    LD A,(DE)
    CALL Lower
    LD C,A
    LD A,(HL)
    CALL Lower
    CP C
    RET NZ
    OR A
    RET Z
    INC HL
    INC DE
    JR SameName

; Lower: A in lower case when it is a letter.
Lower:
    CP 'A'
    RET C
    CP 'Z'+1
    RET NC
    OR 0x20
    RET

; DeleteLine: HL = a line's start in CfgBuf: the line and its end gone.
; Clobbers everything.
DeleteLine:
    PUSH HL
    CALL SkipLine
    LD (DeleteFrom),HL
    POP DE
    PUSH DE
    OR A
    SBC HL,DE
    LD (DeleteBy),HL
; Move from the next line, with the closing zero, down to the line's start.
    LD HL,(CfgLen)
    LD BC,CfgBuf+1
    ADD HL,BC
    LD BC,(DeleteFrom)
    OR A
    SBC HL,BC
    LD B,H
    LD C,L
    LD HL,(DeleteFrom)
    POP DE
    LDIR
    LD HL,(CfgLen)
    LD DE,(DeleteBy)
    OR A
    SBC HL,DE
    LD (CfgLen),HL
    RET

; InsertLine: HL = a place in CfgBuf (a line's start or the end): LineOut
; (a whole line with its CR LF, LineOutLen bytes) put there. A text that
; does not end with a line end gets one first. Out: C when there is no
; room. Clobbers everything.
InsertLine:
    LD (InsertAt),HL
    LD DE,CfgBuf
    OR A
    SBC HL,DE
    JR Z,InsertLineRoom
    LD HL,(InsertAt)
    LD A,(HL)
    OR A
    JR NZ,InsertLineRoom
    DEC HL
    LD A,(HL)
    CP Lf
    JR Z,InsertLineRoom
; Append CR LF to the text first.
    INC HL
    LD (HL),Cr
    INC HL
    LD (HL),Lf
    INC HL
    LD (HL),0
    LD (InsertAt),HL
    LD HL,(CfgLen)
    INC HL
    INC HL
    LD (CfgLen),HL
InsertLineRoom:
    LD HL,(CfgLen)
    LD A,(LineOutLen)
    LD E,A
    LD D,0
    ADD HL,DE
    LD DE,CfgMax-130
    OR A
    SBC HL,DE
    CCF
    RET C
; Move the tail (from InsertAt, with its zero) up by LineOutLen, from its end.
    LD HL,(CfgLen)
    LD DE,CfgBuf
    ADD HL,DE
    PUSH HL
    LD DE,(InsertAt)
    OR A
    SBC HL,DE
    INC HL
    LD B,H
    LD C,L
    POP HL
    LD A,(LineOutLen)
    LD E,A
    LD D,0
    PUSH HL
    ADD HL,DE
    EX DE,HL
    POP HL
    LDDR
    LD HL,LineOut
    LD DE,(InsertAt)
    LD A,(LineOutLen)
    LD C,A
    LD B,0
    LDIR
    LD HL,(CfgLen)
    LD A,(LineOutLen)
    LD E,A
    LD D,0
    ADD HL,DE
    LD (CfgLen),HL
    OR A
    RET

; ---------------------------------------------------------------------------
; The profile: PName PHost PPort PUser PAuth PKey PCols PRows.
;
; BlankProfile: an empty profile with the defaults (port 22, password,
; 64 x 24).
BlankProfile:
    LD HL,PName
    LD DE,PName+1
    LD BC,ProfileSize-1
    LD (HL),0
    LDIR
    LD HL,22
    LD (PPort),HL
    LD HL,HcRows*256+HcCols
    LD (PCols),HL
    RET

; ParseLine: HL = a line of SSH.CFG. Out: Z with the profile read; NZ
; when the line is not one. Clobbers everything.
ParseLine:
    PUSH HL
    CALL BlankProfile
    POP HL
    CALL SkipSp
    LD DE,PName
    LD B,15
    CALL CopyWord
    RET NZ
    CALL SkipWordSp
    LD DE,PHost
    LD B,63
    CALL CopyWord
    RET NZ
    CALL SkipWordSp
    CALL ParseNum
    RET NZ
    LD A,H
    OR L
    JR Z,ParseLineBad
    LD (PPort),HL
    LD HL,(NumEnd)
    CALL SkipSp
    LD DE,PUser
    LD B,31
    CALL CopyWord
    RET NZ
    CALL SkipWordSp
    CALL ParseAuth
    RET NZ
    CALL SkipWordSp
; Columns and rows are optional.
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,ParseLineShare
    CALL ParseNum
    RET NZ
    LD A,H
    OR A
    JR NZ,ParseLineBad
    LD A,L
    LD (PCols),A
    LD HL,(NumEnd)
    CALL SkipSp
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,ParseLineShare
    CALL ParseNum
    RET NZ
    LD A,H
    OR A
    JR NZ,ParseLineBad
    LD A,L
    LD (PRows),A
    LD HL,(NumEnd)
    CALL SkipSp
; The drives it shares, optional, last on the line.
ParseLineShare:
    LD A,(HL)
    CP ' '+1
    JR C,ParseLineDone
    LD DE,PShare
    LD B,63
    CALL CopyWord
    RET NZ
ParseLineDone:
    XOR A
    RET
ParseLineBad:
    OR 1
    RET

; ParseAuth: HL at a login word: PASSWORD or KEY:<name>, any case. Out: Z
; with PAuth / PKey set; NZ when it is neither. Keeps HL.
ParseAuth:
    PUSH HL
    LD DE,WordPasswordZ
    CALL PrefixOf
    JR NZ,ParseAuthKey
    LD A,(HL)
    CP ' '+1
    JR NC,ParseAuthBad
    XOR A
    LD (PAuth),A
    LD (PKey),A
    POP HL
    RET
ParseAuthKey:
    POP HL
    PUSH HL
    LD DE,WordKeyZ
    CALL PrefixOf
    JR NZ,ParseAuthBad
    LD DE,PKey
    LD B,31
    CALL CopyWord
    JR NZ,ParseAuthBad
    LD A,1
    LD (PAuth),A
    POP HL
    XOR A
    RET
ParseAuthBad:
    POP HL
    OR 1
    RET

; PrefixOf: HL = text, DE = a zero-ended lower-case word. Out: Z and HL past
; it when the text starts with it (case aside); NZ otherwise.
PrefixOf:
    LD A,(DE)
    OR A
    RET Z
    LD C,A
    LD A,(HL)
    CALL Lower
    CP C
    RET NZ
    INC HL
    INC DE
    JR PrefixOf

; ParseAdHoc: HL = USER@HOST[:PORT] (upper case from the CCP): the profile,
; in lower case, password login. Out: Z when it reads.
ParseAdHoc:
    PUSH HL
    CALL BlankProfile
    POP HL
    LD DE,PUser
    LD B,31
    LD C,'@'
    CALL CopyUntil
    RET NZ
    INC HL
    LD DE,PHost
    LD B,63
    LD C,':'
    CALL CopyUntil
    RET NZ
    LD A,(HL)
    CP ':'
    JR NZ,ParseAdHocEnd
    INC HL
    CALL ParseNum
    RET NZ
    LD A,H
    OR L
    JR Z,ParseLineBad
    LD (PPort),HL
    LD HL,(NumEnd)
ParseAdHocEnd:
    CALL SkipSp
    LD A,(HL)
    OR A
    RET

; CopyUntil: HL = text, DE = field, B = most, C = the stop character: the
; text up to C or the word's end, in lower case, zero-ended. Out: Z when 1..B
; characters were copied; HL at the stop. Clobbers A, B, DE.
CopyUntil:
    PUSH DE
CopyUntilByte:
    LD A,(HL)
    CP C
    JR Z,CopyUntilEnd
    CP ' '+1
    JR C,CopyUntilEnd
    LD A,B
    OR A
    JR Z,CopyUntilBad
    LD A,(HL)
    CALL Lower
    LD (DE),A
    INC HL
    INC DE
    DEC B
    JR CopyUntilByte
CopyUntilEnd:
    XOR A
    LD (DE),A
    POP DE
    LD A,(DE)
    OR A
    JR Z,CopyUntilNone
    XOR A
    RET
CopyUntilBad:
    POP DE
CopyUntilNone:
    OR 1
    RET

; CopyWord: HL = text, DE = field, B = most characters: one word (up to a
; space, a control or the end), zero-ended. Out: Z when 1..B characters;
; NZ for none or too many (the field then holds what fit). Keeps HL.
CopyWord:
    PUSH HL
    LD C,0
CopyWordByte:
    LD A,(HL)
    CP ' '+1
    JR C,CopyWordEnd
    LD A,C
    CP B
    JR NC,CopyWordLong
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    INC C
    JR CopyWordByte
CopyWordLong:
    XOR A
    LD (DE),A
    POP HL
    OR 1
    RET
CopyWordEnd:
    XOR A
    LD (DE),A
    POP HL
    LD A,C
    OR A
    JR Z,CopyWordNone
    XOR A
    RET
CopyWordNone:
    OR 1
    RET

; SkipSp: HL past spaces and tabs. Clobbers A.
SkipSp:
    LD A,(HL)
    CP ' '
    JR Z,SkipSpNext
    CP 9
    RET NZ
SkipSpNext:
    INC HL
    JR SkipSp

; SkipWord: HL past one word. SkipWordSp: past a word and the spaces after.
SkipWord:
    LD A,(HL)
    CP ' '+1
    RET C
    INC HL
    JR SkipWord
SkipWordSp:
    CALL SkipWord
    JR SkipSp

; ParseNum: HL at decimal digits. Out: Z, HL = the value (0..65535) and
; NumEnd = where the digits stopped (a space, a control or the end must
; follow); NZ for no digits, an overflow or a stray character.
ParseNum:
    LD DE,0
    LD A,(HL)
    SUB '0'
    CP 10
    JP NC,ParseLineBad
ParseNumDigit:
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,ParseNumEnd
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    JR C,ParseNumOver
    ADD HL,HL
    JR C,ParseNumOver
    ADD HL,DE
    JR C,ParseNumOver
    ADD HL,HL
    JR C,ParseNumOver
    LD E,A
    LD D,0
    ADD HL,DE
    JR C,ParseNumOver
    EX DE,HL
    POP HL
    INC HL
    JR ParseNumDigit
ParseNumOver:
    POP HL
    JP ParseLineBad
ParseNumEnd:
; Only a space, a control or the end may follow.
    LD A,(HL)
    CP ' '+1
    JP NC,ParseLineBad
    LD (NumEnd),HL
    EX DE,HL
    XOR A
    RET

; FormatProfile: LineOut = the profile as a line of SSH.CFG, with CR LF;
; LineOutLen its length. Clobbers everything.
FormatProfile:
    LD DE,LineOut
    LD HL,PName
    CALL CopyZ
    CALL PutSpace
    LD HL,PHost
    CALL CopyZ
    CALL PutSpace
    LD HL,(PPort)
    CALL DecTo
    CALL PutSpace
    LD HL,PUser
    CALL CopyZ
    CALL PutSpace
    LD A,(PAuth)
    OR A
    LD HL,WordPasswordZ
    JR Z,FormatAuth
    LD HL,WordKeyZ
    CALL CopyZ
    LD HL,PKey
FormatAuth:
    CALL CopyZ
    CALL PutSpace
    LD A,(PCols)
    LD L,A
    LD H,0
    CALL DecTo
    CALL PutSpace
    LD A,(PRows)
    LD L,A
    LD H,0
    CALL DecTo
    LD A,(PShare)
    OR A
    JR Z,FormatEnd
    CALL PutSpace
    LD HL,PShare
    CALL CopyZ
FormatEnd:
    LD A,Cr
    LD (DE),A
    INC DE
    LD A,Lf
    LD (DE),A
    INC DE
    EX DE,HL
    LD DE,LineOut
    OR A
    SBC HL,DE
    LD A,L
    LD (LineOutLen),A
    RET

; CopyZ: the zero-ended text at HL to DE (without the zero); DE after it.
CopyZ:
    LD A,(HL)
    OR A
    RET Z
    LD (DE),A
    INC HL
    INC DE
    JR CopyZ

; PutSpace: a space at DE; DE after it.
PutSpace:
    LD A,' '
    LD (DE),A
    INC DE
    RET

; DecTo: HL in decimal at DE, leading zeros left out; DE after it.
; Clobbers A, BC, HL.
DecTo:
    CALL DecWrite
    LD DE,(DecOut)
    RET

; DecHL: HL in decimal on the console. Clobbers everything.
DecHL:
    LD DE,DecText
    CALL DecWrite
    LD HL,DecText
    JP PrintZ

; DecWrite: HL in decimal at DE, zero-ended; DecOut = where the zero is.
; Each digit counts how often its power of ten (Pow10) can be taken from
; HL; C says a digit has been written, so later zeros are written too and
; the units digit always is. Clobbers A, BC, DE, HL.
DecWrite:
    LD (DecOut),DE
    LD DE,Pow10
    LD C,0
DecWriteDigit:
    PUSH DE
    EX DE,HL
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    EX DE,HL
    LD B,'0'-1
DecWriteTake:
    INC B
    OR A
    SBC HL,DE
    JR NC,DecWriteTake
    ADD HL,DE
    LD A,E
    CP 1
    JR Z,DecWriteShow
    LD A,B
    CP '0'
    JR NZ,DecWriteShow
    LD A,C
    OR A
    JR Z,DecWriteSkip
DecWriteShow:
    LD C,1
    PUSH HL
    LD HL,(DecOut)
    LD (HL),B
    INC HL
    LD (HL),0
    LD (DecOut),HL
    POP HL
DecWriteSkip:
    LD A,E
    POP DE
    INC DE
    INC DE
    CP 1
    JR NZ,DecWriteDigit
    RET

; ---------------------------------------------------------------------------
; Console text for the menu, through BDOS.
;
; ReadLine: one line typed (BDOS 10) into InText, zero-ended. Clobbers
; everything.
ReadLine:
    LD A,InMax
    LD (InBuf),A
    LD DE,InBuf
    LD C,10
    CALL Bdos
    LD A,(InBuf+1)
    LD E,A
    LD D,0
    LD HL,InText
    ADD HL,DE
    LD (HL),0
    RET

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


; ---------------------------------------------------------------------------
; Words.
Usage:        DB "USAGE: SSH [/V /H /M /S LIST], SSH [/V /H /S LIST] NAME OR USER@HOST[:PORT], SSH ?",Cr,Lf,'$'
FullGuide:    DB "FULL GUIDE: READ SSH",Cr,Lf,'$'
NoMemory:     DB "SSH: NOT ENOUGH MEMORY.",Cr,Lf,'$'
NoProfile:    DB "SSH: NO PROFILE NAMED $"
NoProfileEnd: DB " IN SSH.CFG; RUN SSH ALONE TO ADD ONE.",Cr,Lf,'$'
MenuHead:     DB "SSH: PROFILES IN SSH.CFG",Cr,Lf,'$'
NoneYet:      DB "  (NONE YET)",Cr,Lf,'$'
MenuKeys:     DB "NUMBER OR NAME CONNECTS; N NEW, E N EDIT, D N DELETE, Q QUIT",Cr,Lf,'$'
MenuPrompt:   DB "SSH> $"
Indent:       DB "  $"
ByPassword:   DB "  PASSWORD$"
ByKey:        DB "  KEY $"
Unreadable:   DB "? (NOT A PROFILE LINE)$"
NoSuch:       DB "SSH: NO SUCH PROFILE.",Cr,Lf,'$'
Taken:        DB "SSH: A PROFILE HAS THAT NAME ALREADY.",Cr,Lf,'$'
CfgFull:      DB "SSH: SSH.CFG IS FULL (4 KB).",Cr,Lf,'$'
CfgTooLong:   DB "SSH: SSH.CFG IS OVER 4 KB; ONLY ITS START IS READ.",Cr,Lf,'$'
Saved:        DB "SSH: SAVED TO SSH.CFG.",Cr,Lf,'$'
NotSaved:     DB "SSH: SSH.CFG NOT WRITTEN (DISK OR DIRECTORY FULL?).",Cr,Lf,'$'
AskName:      DB "NAME [$"
AskHost:      DB "HOST [$"
AskPort:      DB "PORT [$"
AskUser:      DB "USER [$"
AskLogin:     DB "LOGIN, PASSWORD OR KEY:NAME [$"
AskClose:     DB "]: $"
Needed:       DB "SSH: THIS ONE IS NEEDED (ENTER AGAIN GIVES UP).",Cr,Lf,'$'
OneWord:      DB "SSH: ONE WORD, AND NOT TOO LONG.",Cr,Lf,'$'
BadPort:      DB "SSH: A PORT IS 1 TO 65535.",Cr,Lf,'$'
AskShare:     DB "SHARE DRIVES (E.G. B:RW,A:RO) [$"
WordNone:     DB "none$"
WordNoneZ:    DB "none",0
ByShare:      DB "  SHARE $"
NoShares:     DB 0
ShareSharing: DB "SSH: SHARING ",0
ShareRemote:  DB ". ON THE REMOTE: sshfs -o directport=",0
ShareMount:   DB " localhost:/ ~/hc2000",0
ShareAskedText: DB "SSH: SHARE ASKED; NO ANSWER FROM THE SERVER YET.",0
ShareFormText:  DB ": WRITE DRIVE:RW OR DRIVE:RO.",Cr,Lf,'$'
ShareRamText:   DB "SSH: M: IS THE MACHINE'S OWN RAM; IT CANNOT BE SHARED.",Cr,Lf,'$'
ShareFloppyText: DB " ONLY THE FLOPPIES A: AND B: CAN BE SHARED.",Cr,Lf,'$'
ShareModeText:  DB ": THE MODE IS RW OR RO.",Cr,Lf,'$'
ShareUsersText: DB ": USER AREAS ARE 0-15, SEPARATED BY DOTS.",Cr,Lf,'$'
ShareTwiceText: DB " NAMED TWICE.",Cr,Lf,'$'
AskScreen:    DB "SCREEN, HC OR VGA [$"
WordHc:       DB "hc$"
WordVga:      DB "vga$"
WordHcZ:      DB "hc",0
WordVgaZ:     DB "vga",0
ByVga:        DB "  VGA$"
BadScreen:    DB "SSH: HC (64 X 24) OR VGA (80 X 30, THE X2 CARD).",Cr,Lf,'$'
NoVga:        DB "SSH: NO X2 CARD; THE 64 X 24 HC SCREEN IS USED.",Cr,Lf,'$'
BadLogin:     DB "SSH: PASSWORD, OR KEY: AND THE KEY'S NAME.",Cr,Lf,'$'
WordPassword: DB "password$"
WordKey:      DB "key:$"
WordPasswordZ: DB "password",0
WordKeyZ:     DB "key:",0
Connecting:   DB "SSH: CONNECTING TO $"
AskPassword:  DB "PASSWORD: $"
StillConnecting: DB "SSH: STILL CONNECTING, GIVING UP.",Cr,Lf,'$'
GaveUp:       DB "SSH: GAVE UP.",Cr,Lf,'$'
Disconnected: DB "SSH: DISCONNECTED.",Cr,Lf,'$'
DriverLost:   DB "SSH: THE X6 DRIVER STOPPED ANSWERING.",Cr,Lf,'$'
GatewayOff:   DB "SSH: THE GATEWAY IS OFF; NOTHING WAS OPENED.",Cr,Lf,'$'
NoDriver:     DB "SSH: THE X6 DRIVER DOES NOT ANSWER.",Cr,Lf,'$'
DriverStarted: DB "SSH: X6 DRIVER STARTED ON UNIT 18.",Cr,Lf,'$'
HelloRefused: DB "SSH: THE X6 CARD REFUSED HELLO.",Cr,Lf,'$'
StepRefused:  DB "SSH: THE X5 REFUSED $"
CodeText:     DB ", CODE $"
DefaultIs:    DB "SSH: DEFAULT $"
DefaultRow:   DB "  0 DEFAULT $"
MenuDefaultKeys: DB "0 OR ENTER CONNECTS THE DEFAULT",Cr,Lf,'$'
; StartTexts: x6_start's refusals 2-7.
StartTexts:
    DW StartNotHc,StartNotExtended,StartNoX5,StartNoUnit,StartNoCard,StartCardOwned
StartNotHc:       DB "SSH: NOT AN HC2000 WITH ITS SUPPLIED BIOS.",Cr,Lf,'$'
StartNotExtended: DB "SSH: NOT AN EXTENDED HC2000.",Cr,Lf,'$'
StartNoX5:        DB "SSH: NO X5 ON THIS MACHINE.",Cr,Lf,'$'
StartNoUnit:      DB "SSH: NO DRIVER UNIT 18 (THE X5 NEEDS 2 DRIVER UNITS).",Cr,Lf,'$'
StartNoCard:      DB "SSH: NO X6 NETWORK CARD ON THIS MACHINE.",Cr,Lf,'$'
StartCardOwned:   DB "SSH: ANOTHER DRIVER UNIT HOLDS THE X6 CARD.",Cr,Lf,'$'
Prefix:       DB "SSH: $"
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

; The FCB's start: the current drive, SSH.CFG.
CfgFcbInit:
    DB 0,"SSH     CFG"

; The identity bank's routines (machineid.inc), the clock (clock.inc), then
; the X6 client (x6.client.inc), which uses them to check the machine before
; any root port.
    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "x6.client.inc"
    INCLUDE "x6.start.inc"

; Working storage.
CcpSp:      DW 0
HelpUser:   DB 0
Deadline:   DS 4,0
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
; The column is a word (hc2000-x2-console-terminal): FONT 2 in MODE 2 has 320.
Col:        DW 0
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
SavCol:     DW 0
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
; The parameters whole (Params keeps them as bytes, 255 past it): the cursor
; codes' columns past 255 on the card's biggest console.
ParamsW:    DS 32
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
VgaQuiet:   DB 0
CardCon:    DB 0
CardSaved:  DB 0x07
; The card's attribute frame (version 1, opcode 33, length 1, reserved, a
; tag, the byte).
CardAttrFrame: DB 1,33,1,0,"SSHA"
CardAttrByte: DB 0
VgaLooks:   DB 0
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
ScrCols:    DW HcCols
ScrRows:    DB HcRows
LastCol:    DW HcCols-1
LastRow:    DB HcRows-1
; Direct (hc2000-x2-console-terminal): the session is on the card's console
; and bigger than the screen model, so there is no model: the card does the
; terminal work (its scroll region, lines and characters in and out, the
; alternate screen; hc-term's VGA codes) and SSH tells it what to do. The
; card's cursor and scroll region as SSH last set them (0xFF: not known).
Direct:     DB 0
CardRow:    DB 0xFF
CardCol:    DW 0
CardTop:    DB 0xFF
CardBot:    DB 0xFF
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
; The scaled DrawGlyph's two more payload bytes (sent only when either is not 1).
VgaGlyphSx: DB 1
VgaGlyphSy: DB 1
VgaGlyphLen: DB 18
; The cells of the mode (VgaCellsFor): wide 8 pixels (else 4), tall 16 (else
; 8), a text row's height in pixels, and the palette entry of each ANSI colour.
VgaWide:    DB 0
VgaTall:    DB 0
VgaScrollRows: DW 8
VgaPal:     DS 16
VgaPalOwn:  DB 16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
; ANSI black, red, green, yellow, blue, magenta, cyan, white (then bright) as
; the HC palette has them: black, blue, red, magenta, green, cyan, yellow, white.
; ANSI bright black (dark grey) is the HC's light grey (7): the HC's bright
; black (8) is black, and text in it would vanish on the black screen.
VgaPalHc:   DB 0,2,4,6,1,3,5,7,7,10,12,14,9,11,13,15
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
VgaScrollStep: DW 8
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
