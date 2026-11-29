; ===========================================================================
; folders.ccp-builtins.inc -- ERA, REN and SAVE for the folder CCP
;
; What it is:  the stock CP/M 2.2 built-ins the CP/NET CCP left out, so the
;              folder CCP keeps every command the original CCP has
;              (hc2000-cpm-user-folders). Each works in the current folder
;              (user area) and drive, with the stock messages.
; Interface:   CcpEraCommand, CcpRenCommand, CcpSaveCommand: HL = the rest of
;              the line; each returns, or ends in CcpError. BDOS 1 console
;              input, 9 print string, 16 close, 17 search first, 19 delete,
;              21 write sequential, 22 make, 23 rename, 26 set DMA.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; BuiltinMessage: print the '$'-terminated text at DE, then CR LF. Clobbers all.
BuiltinMessage:
    LD C,9
    CALL 5
    JP FolderNewLine

; CcpEraCommand: ERA afn deletes the matching files (BDOS 19). For "*.*" (all
; eleven name characters '?') it asks "ALL (Y/N)?" first, as the stock CCP does.
CcpEraCommand:
    CALL CcpSkipSpaces
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    LD HL,CcpArgumentFcb+1
    LD B,11
CcpEraAllScan:
    LD A,(HL)
    CP '?'
    JR NZ,CcpEraDelete
    INC HL
    DJNZ CcpEraAllScan
    LD DE,CcpEraAllText
    LD C,9
    CALL 5
    LD C,1
    CALL 5
    PUSH AF
    CALL FolderNewLine
    POP AF
    CALL CcpUpper
    CP 'Y'
    RET NZ
CcpEraDelete:
    LD DE,CcpArgumentFcb
    LD C,19
    CALL 5
    INC A
    RET NZ
    LD DE,CcpNoFileText
    JP BuiltinMessage

; CcpRenCommand: REN new=old (BDOS 23). The new name must not exist yet
; ("FILE EXISTS"); a missing old file prints "NO FILE". Both names are on the
; old name's drive.
CcpRenCommand:
    CALL CcpSkipSpaces
    LD DE,CcpRenameFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    LD A,(HL)
    CP '='
    JP NZ,CcpError
    INC HL
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    OR A
    JP NZ,CcpError
    LD A,(CcpArgumentFcb)
    LD (CcpRenameFcb),A
    LD DE,CcpRenameFcb
    LD C,17
    CALL 5
    INC A
    JR Z,CcpRenFree
    LD DE,CcpFileExistsText
    JP BuiltinMessage
CcpRenFree:
    LD HL,CcpRenameFcb+1
    LD DE,CcpArgumentFcb+17
    LD BC,11
    LDIR
    LD DE,CcpArgumentFcb
    LD C,23
    CALL 5
    INC A
    RET NZ
    LD DE,CcpNoFileText
    JP BuiltinMessage

; CcpSaveCommand: SAVE n name writes n 256-byte pages from 0x0100 to a new
; file (any old file of that name is deleted first). "NO SPACE" when the
; directory or the disk is full. The DMA is put back at 0x0080.
CcpSaveCommand:
    CALL CcpSkipSpaces
    LD B,0
    LD C,0
CcpSaveDigits:
    LD A,(HL)
    SUB '0'
    JR C,CcpSaveDigitsEnd
    CP 10
    JR NC,CcpSaveDigitsEnd
    LD D,A
    LD A,B
    ADD A,A
    JP C,CcpError
    LD E,A
    ADD A,A
    JP C,CcpError
    ADD A,A
    JP C,CcpError
    ADD A,E
    JP C,CcpError
    ADD A,D
    JP C,CcpError
    LD B,A
    INC C
    INC HL
    JR CcpSaveDigits
CcpSaveDigitsEnd:
    LD A,C
    OR A
    JP Z,CcpError
    PUSH BC
    CALL CcpSkipSpaces
    LD DE,CcpArgumentFcb
    CALL CcpParseFcb
    POP BC
    OR A
    JP NZ,CcpError
    PUSH BC
    LD DE,CcpArgumentFcb
    LD C,19
    CALL 5
    LD DE,CcpArgumentFcb
    LD C,22
    CALL 5
    POP BC
    INC A
    JR Z,CcpSaveNoSpace
    LD HL,0x0100
CcpSaveLoop:
    LD A,B
    OR A
    JR Z,CcpSaveClose
    CALL CcpSaveRecord
    JR NZ,CcpSaveNoSpace
    CALL CcpSaveRecord
    JR NZ,CcpSaveNoSpace
    DEC B
    JR CcpSaveLoop
CcpSaveClose:
    LD DE,CcpArgumentFcb
    LD C,16
    CALL 5
    INC A
    JR NZ,CcpSaveDone
CcpSaveNoSpace:
    LD DE,CcpNoSpaceText
    CALL BuiltinMessage
CcpSaveDone:
    LD DE,0x0080
    LD C,26
    JP 5

; CcpSaveRecord: write the 128 bytes at HL as the next record (BDOS 26, 21);
; HL advances by 128, B is kept. Z when written.
CcpSaveRecord:
    PUSH BC
    PUSH HL
    EX DE,HL
    LD C,26
    CALL 5
    LD DE,CcpArgumentFcb
    LD C,21
    CALL 5
    POP HL
    LD DE,128
    ADD HL,DE
    POP BC
    OR A
    RET

CcpNoFileText: DB "NO FILE$"
CcpFileExistsText: DB "FILE EXISTS$"
CcpNoSpaceText: DB "NO SPACE$"
CcpEraAllText: DB "ALL (Y/N)?$"
CcpRenameFcb: DEFS 36,0
