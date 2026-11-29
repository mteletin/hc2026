; ===========================================================================
; cpnet.ccp.asm -- CCP.SPR, the command processor used under CP/NET
;
; What it is:  the console command processor that runs once CP/NET is
;              installed (the stock CCP's place at 0xBD00 now holds the
;              SNIOS). It prints "d>", reads a line, and handles "d:" (select
;              drive), the built-ins USER, DIR and TYPE, and otherwise loads
;              and starts name.COM. It does everything through the BDOS at
;              0x0005, which is now the CP/NET requester, so network drives
;              work like local ones. Not complete: no ERA, REN, SAVE or
;              SUBMIT.
; Builds:      CCP.SPR (CCP-CANDIDATE.SPR, and on HC2000-CPNET.DSK), by
;              tools/CpNetSprBuilder: the three includes are pasted in, the
;              source is assembled at origin 0 and at 0x100, and the bytes
;              that differ make the page-relocation bitmap.
; Runs on:     extended HC2000 on CP/M 2.2 with CP/NET installed; NETINST
;              places it in the pages right below the requester, and the
;              requester reloads it from A:CCP.SPR (user 0) at every warm
;              boot and enters it at CcpBase. Assembled at origin 0.
; Interface:   entered by a jump to CcpBase, never returns. BDOS: 2 console
;              output, 9 print string, 10 read console buffer, 14 select
;              disk, 25 current disk, 32 set user, and the file calls of its
;              includes. Own 192-byte stack inside the image.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.ccp.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Independently authored CCP candidate. Not yet a complete command processor.
ORG 0x0000
; The 16-byte header NETINST checks (cpnet.pairvalidate.inc): JP to the
; entry, "HCCP", ABI version 1, eight zero bytes.
CcpBase:
    JP CcpStart
    DB "HCCP",1
    DEFS 8,0
; CcpStart: a fresh stack inside the CCP image, then the command loop.
CcpStart:
    LD SP,CcpStackTop
; CcpPrompt: print "d>" (BDOS 25 = current disk 0-15, BDOS 2 = console
; output) and read a line (BDOS 10, up to 126 characters). Terminate it
; with a 0 and skip leading blanks; an empty line prompts again.
CcpPrompt:
    LD C,25
    CALL 5
    ADD A,'A'
    LD E,A
    LD C,2
    CALL 5
    LD E,'>'
    LD C,2
    CALL 5
    LD DE,CcpInput
    LD C,10
    CALL 5
    LD A,(CcpInput+1)
    LD E,A
    LD D,0
    LD HL,CcpInput+2
    ADD HL,DE
    LD (HL),0
    LD HL,CcpInput+2
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR Z,CcpPrompt
; "d:" alone (A-P, a colon, then only blanks) selects that drive with BDOS
; 14; a 0xFF result prints "?".
    PUSH HL
    CALL CcpUpper
    CP 'A'
    JR C,CcpNotDrive
    CP 'Q'
    JR NC,CcpNotDrive
    SUB 'A'
    LD D,A
    INC HL
    LD A,(HL)
    CP ':'
    JR NZ,CcpNotDrive
    INC HL
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,CcpNotDrive
    POP HL
    LD E,D
    LD C,14
    CALL 5
    CP 0xFF
    JP Z,CcpError
    JR CcpPrompt
; CcpNotDrive: parse the command word into CcpCommandFcb. With a drive
; prefix it can only be a program; without one, USER, DIR and TYPE are
; built in and anything else is a program (CcpLaunch). HL = the rest of
; the line, kept on the stack while the names are compared.
CcpNotDrive:
    POP HL
    LD DE,CcpCommandFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    LD A,(CcpCommandFcb)
    OR A
    JP NZ,CcpLaunch
    PUSH HL
    LD HL,CcpCommandFcb+1
    LD DE,CcpUserName
    CALL CcpMatchName
    JR Z,CcpUserCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpDirName
    CALL CcpMatchName
    JR Z,CcpDirCommand
    LD HL,CcpCommandFcb+1
    LD DE,CcpTypeName
    CALL CcpMatchName
    JR Z,CcpTypeCommand
    POP HL
    JP CcpLaunch
; CcpMatchName: compare the 11-byte name at HL with DE. Z (A = 0) when
; equal, NZ when not. Clobbers A, B, DE, HL.
CcpMatchName:
    LD B,11
CcpMatchNameLoop:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC HL
    INC DE
    DJNZ CcpMatchNameLoop
    XOR A
    RET
; CcpUserCommand: "USER n" with n = 0-15 in decimal, trailing blanks
; allowed. D = value so far, B = digits seen. Then BDOS 32 (set user code).
CcpUserCommand:
    POP HL
    CALL CcpSkipSpaces
    LD B,0
    LD D,0
CcpUserDigits:
    LD A,(HL)
    OR A
    JR Z,CcpUserDone
    CP ' '
    JR Z,CcpUserTrailing
    CP '0'
    JR C,CcpError
    CP '9'+1
    JR NC,CcpError
    SUB '0'
    LD E,A
; value = value * 10 + digit; a value of 2 or more cannot take another
; digit, and the result must stay below 16.
    LD A,D
    CP 2
    JR NC,CcpError
    ADD A,A
    LD C,A
    ADD A,A
    ADD A,A
    ADD A,C
    ADD A,E
    CP 16
    JR NC,CcpError
    LD D,A
    INC B
    INC HL
    JR CcpUserDigits
CcpUserTrailing:
    CALL CcpSkipSpaces
    LD A,(HL)
    OR A
    JR NZ,CcpError
CcpUserDone:
    LD A,B
    OR A
    JR Z,CcpError
    LD E,D
    LD C,32
    CALL 5
    JP CcpPrompt
CcpDirCommand:
    POP HL
    JP CcpDirectory
CcpTypeCommand:
    POP HL
    JP CcpTypeFile
; CcpError: print "?" and CR LF, back to the prompt. Every refusal ends
; here.
CcpError:
    LD E,'?'
    LD C,2
    CALL 5
    LD E,13
    LD C,2
    CALL 5
    LD E,10
    LD C,2
    CALL 5
    JP CcpPrompt
; CcpSkipSpaces: advance HL over spaces and tabs; A = first other character.
CcpSkipSpaces:
    LD A,(HL)
    CP ' '
    JR Z,CcpSkipOne
    CP 9
    RET NZ
CcpSkipOne:
    INC HL
    JR CcpSkipSpaces
; The built-in names in FCB form: 8-byte name and 3-byte type, blank padded.
CcpUserName: DB "USER       "
CcpDirName: DB "DIR        "
CcpTypeName: DB "TYPE       "
; CcpCommandFcb: the parsed command word. CcpInput: the BDOS 10 buffer:
; maximum 126, count, then the text and room for the 0 terminator.
CcpCommandFcb: DEFS 36,0
CcpInput: DB 126,0
    DEFS 127,0
; Name parsing, program loading, and the DIR and TYPE built-ins.
INCLUDE "cpnet.ccp-fcb.inc"
INCLUDE "cpnet.ccp-com.inc"
INCLUDE "cpnet.ccp-read.inc"
; Private stack; the image ends here (the builder pads it to a whole page).
CcpStack: DEFS 192,0
CcpStackTop:
