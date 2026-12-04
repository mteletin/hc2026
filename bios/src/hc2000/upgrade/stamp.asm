; STAMP.COM prints the CP/M 3 create/access and update stamps as raw bytes.
ORG 0x0100

Bdos EQU 5
Fcb EQU 0x005C

    LD DE,Fcb
    LD C,102
    CALL Bdos
    OR A
    JR NZ,NotFound

    LD DE,CreateLabel
    CALL PrintString
    LD HL,Fcb+24
    CALL PrintStamp
    LD DE,UpdateLabel
    CALL PrintString
    LD HL,Fcb+28
    CALL PrintStamp
    LD DE,Newline
    CALL PrintString
    RET

NotFound:
    LD DE,ErrorMessage
    CALL PrintString
    RET

PrintStamp:
    LD B,4
NextByte:
    LD A,(HL)
    PUSH HL
    PUSH BC
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    CALL PrintNibble
    POP AF
    CALL PrintNibble
    POP BC
    POP HL
    INC HL
    DJNZ NextByte
    RET

PrintNibble:
    AND 0x0F
    ADD A,0x30
    CP 0x3A
    JR C,PrintDigit
    ADD A,7
PrintDigit:
    LD E,A
    LD C,2
    JP Bdos

PrintString:
    LD C,9
    JP Bdos

CreateLabel: DB "CREATE/ACCESS ", '$'
UpdateLabel: DB " UPDATE ", '$'
Newline: DB 13,10,'$'
ErrorMessage: DB "STAMP: FILE NOT FOUND",13,10,'$'
