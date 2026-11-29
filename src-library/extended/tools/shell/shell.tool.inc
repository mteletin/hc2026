; ===========================================================================
; shell.tool.inc -- the body of SHELL.COM and CCP.COM
;
; What it is:  the switch between the folder shell and the classic CP/M CCP
;              on a machine booted from C: (hc2000-cpm-user-folders). The C:
;              boot brings in the shell from C:SHELL.SYS (user 0) and boots
;              the classic CCP when that file is not there. ShellVerb, set by
;              the including program, picks the way: 0 SHELL renames
;              SHELL.OFF back to SHELL.SYS, 1 CCP renames SHELL.SYS to
;              SHELL.OFF. The tool ends in a warm boot, which reloads the
;              system from C:, so the choice shows at once and stays across
;              reboots.
; Builds:      no bytes of its own; the including program has ORG 0x0100 and
;              has INCLUDEd bdos/1/bdos.inc.
; Runs on:     extended HC2000 booted from C: (CP/M 2.2, BDOS calls only).
; Interface:   CP/M transient. BDOS 9 print string, 17 search first, 23
;              rename, 32 user.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    LD SP,Stack
    LD E,0xFF
    LD C,32
    CALL BDOS
    LD (User),A
    LD E,0
    LD C,32
    CALL BDOS
; The name it becomes must not be there already.
    LD DE,Rename+16
    LD C,F_SFIRST
    CALL BDOS
    INC A
    LD DE,AlreadyText
    JR NZ,Done
    LD DE,Rename
    LD C,F_RENAME
    CALL BDOS
    INC A
    LD DE,MissingText
    JR Z,Done
    LD DE,SwitchedText
Done:
    PUSH DE
    LD A,(User)
    LD E,A
    LD C,32
    CALL BDOS
    POP DE
    LD C,C_WRITESTR
    CALL BDOS
    JP WBOOT

IF ShellVerb == 0
Rename: DB 3,"SHELL   OFF",0,0,0,0
    DB 3,"SHELL   S",'Y'+0x80,"S",0,0,0,0
    DEFS 4,0
SwitchedText: DB "The folder shell is back from the next prompt",13,10,'$'
AlreadyText: DB "The folder shell is on",13,10,'$'
MissingText: DB "C: has no SHELL.OFF to bring back",13,10,'$'
ELSE
Rename: DB 3,"SHELL   SYS",0,0,0,0
    DB 3,"SHELL   O",'F'+0x80,"F",0,0,0,0
    DEFS 4,0
SwitchedText: DB "The classic CCP from the next prompt; SHELL brings the folder shell back",13,10,'$'
AlreadyText: DB "The classic CCP is on",13,10,'$'
MissingText: DB "C: has no SHELL.SYS",13,10,'$'
ENDIF
User: DB 0
    DEFS 32,0
Stack:
