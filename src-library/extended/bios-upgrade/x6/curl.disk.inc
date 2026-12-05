; BDOS output transaction. CurlDiskBegin takes CurlTargetFcb and the flags
; CurlArgOverwrite/CurlArgText. CurlDiskPut takes one byte in A. Finish
; closes the complete temporary file and installs it, moving an existing
; target to a unique backup first; Abort removes the temporary file. Each
; returns A=0 on success or 1 on failure, with CurlDiskError pointing to a
; NUL-terminated explanation. All registers may be clobbered. A failed
; rollback leaves the backup rather than deleting the original.
;
; The BDOS read-only vector is checked before creating a file. Stock CP/M
; may still warm-boot on a physical I/O error rather than return to the
; transient; no software transaction can recover after that warm boot.

CurlDiskBegin:
    XOR A
    LD (CurlDiskActive),A
    LD (CurlDiskHadTarget),A
    CALL CurlDiskRecordReset
    LD HL,CurlTargetFcb
    LD DE,CurlDiskTarget
    LD BC,36
    LDIR
    LD A,(CurlDiskTarget)
    OR A
    JR NZ,CurlDiskDriveSet
    LD C,25
    CALL 5
    INC A
    LD (CurlDiskTarget),A
CurlDiskDriveSet:
    LD A,(CurlDiskTarget)
    LD (CurlDiskDrive),A
    LD DE,CurlDiskTarget
    CALL CurlDiskSearch
    CP 0xFF
    JR Z,CurlDiskTargetAbsent
    LD B,A
    LD A,1
    LD (CurlDiskHadTarget),A
    LD A,(CurlArgOverwrite)
    OR A
    JP Z,CurlDiskExists
    LD A,B
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    ADD A,0x89
    LD L,A
    LD H,0
    BIT 7,(HL)
    JP NZ,CurlDiskFileProtected
CurlDiskTargetAbsent:
    ; Search logs in the destination before the read-only vector is read.
    LD C,29
    CALL 5
    LD A,(CurlDiskDrive)
    DEC A
    LD B,A
    LD DE,1
    LD A,B
    OR A
    JR Z,CurlDiskMaskReady
CurlDiskMaskLoop:
    SLA E
    RL D
    DJNZ CurlDiskMaskLoop
CurlDiskMaskReady:
    LD A,L
    AND E
    JP NZ,CurlDiskProtected
    LD A,H
    AND D
    JP NZ,CurlDiskProtected
    XOR A
    LD (CurlDiskCandidate),A
CurlDiskFindCandidate:
    CALL CurlDiskNames
    LD HL,CurlDiskTarget
    LD DE,CurlDiskTemp
    CALL CurlDiskSameName
    JR Z,CurlDiskNextCandidate
    LD HL,CurlDiskTarget
    LD DE,CurlDiskBackup
    CALL CurlDiskSameName
    JR Z,CurlDiskNextCandidate
    LD DE,CurlDiskTemp
    CALL CurlDiskSearch
    CP 0xFF
    JR NZ,CurlDiskNextCandidate
    LD DE,CurlDiskBackup
    CALL CurlDiskSearch
    CP 0xFF
    JR Z,CurlDiskCreate
CurlDiskNextCandidate:
    LD HL,CurlDiskCandidate
    INC (HL)
    JR NZ,CurlDiskFindCandidate
    LD HL,CurlDiskNoTempText
    JP CurlDiskFail
CurlDiskCreate:
    LD DE,CurlDiskTemp
    LD C,22
    CALL 5
    CP 0xFF
    JR Z,CurlDiskCreateError
    LD A,1
    LD (CurlDiskActive),A
    XOR A
    RET
CurlDiskCreateError:
    LD HL,CurlDiskCreateText
    JP CurlDiskFail
CurlDiskExists:
    LD HL,CurlDiskExistsText
    JP CurlDiskFail
CurlDiskFileProtected:
    LD HL,CurlDiskFileProtectedText
    JP CurlDiskFail
CurlDiskProtected:
    LD HL,CurlDiskProtectedText
    JP CurlDiskFail

; Before opening a network session, resolve the target and check only A/B.
CurlDiskPreflight:
    LD A,(CurlTargetFcb)
    OR A
    JR NZ,CurlDiskPreflightDrive
    LD C,25
    CALL 5
    INC A
CurlDiskPreflightDrive:
    LD (CurlDiskDrive),A
    CP 3
    JR C,CurlDiskPreflightFloppy
    XOR A
    RET
CurlDiskPreflightFloppy:
    CALL CurlDiskFloppyPreflight
    LD A,(CurlDiskFloppyResult)
    OR A
    RET Z
    CP 1
    JP Z,CurlDiskProtected
    CP 2
    JR Z,CurlDiskFloppyBusy
    LD HL,CurlDiskFloppyEchoText
    JP CurlDiskFail
CurlDiskFloppyBusy:
    LD HL,CurlDiskFloppyBusyText
    JP CurlDiskFail

; Sense drive status outside BIOS. Preserve registers and the caller's IFF;
; the result is returned in CurlDiskFloppyResult (0 OK, 1 protected,
; 2 initially busy, 3 bad ST3 echo). A timeout is a fatal controller fault.
CurlDiskFloppyPreflight:
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    LD A,I
    JP PE,CurlDiskIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
CurlDiskIff:
    PUSH AF
    DI
    XOR A
    LD (CurlDiskFloppyResult),A
    IN A,(0x85)
    CP 0x80
    JR Z,CurlDiskFloppySelect
    LD A,2
    LD (CurlDiskFloppyResult),A
    JR CurlDiskFloppyRestore
CurlDiskFloppySelect:
    LD A,(CurlDiskDrive)
    DEC A
    LD E,A                  ; unit, head zero
    ADD A,A
    ADD A,0x1A
    OUT (0x07),A
    LD D,0x80
    CALL CurlDiskFloppyWait
    JR NZ,CurlDiskFloppyTimeout
    LD A,0x04
    OUT (0x87),A
    LD D,0x90
    CALL CurlDiskFloppyWait
    JR NZ,CurlDiskFloppyTimeout
    LD A,E
    OUT (0x87),A
    LD D,0xD0
    CALL CurlDiskFloppyWait
    JR NZ,CurlDiskFloppyTimeout
    IN A,(0x87)             ; exactly one ST3 byte
    LD H,A
    LD D,0x80
    CALL CurlDiskFloppyWait
    JR NZ,CurlDiskFloppyTimeout
    LD A,H
    AND 7                   ; unit and head echo
    CP E
    JR Z,CurlDiskFloppyCheckWP
    LD A,3
    LD (CurlDiskFloppyResult),A
    JR CurlDiskFloppyDeselect
CurlDiskFloppyCheckWP:
    BIT 6,H
    JR Z,CurlDiskFloppyDeselect
    LD A,1
    LD (CurlDiskFloppyResult),A
CurlDiskFloppyDeselect:
    LD A,0x10              ; deselect, leave reset released
    OUT (0x07),A
    JR CurlDiskFloppyRestore
CurlDiskFloppyTimeout:
    LD A,0x10
    OUT (0x07),A
    LD DE,CurlDiskFloppyTimeoutText
    LD C,9
    CALL 5
    DI
CurlDiskFloppyHalt:
    HALT
    JR CurlDiskFloppyHalt
CurlDiskFloppyRestore:
    POP AF                  ; P/V is the saved IFF2
    JP PO,CurlDiskFloppyNoEI
    EI
CurlDiskFloppyNoEI:
    POP HL
    POP DE
    POP BC
    POP AF
    RET

; Bounded exact-phase wait. NZ means the exchange is unresolved.
CurlDiskFloppyWait:
    LD BC,0
CurlDiskFloppyWaitLoop:
    IN A,(0x85)
    CP D
    RET Z
    DEC BC
    LD A,B
    OR C
    JR NZ,CurlDiskFloppyWaitLoop
    OR 1
    RET

CurlDiskPut:
    CALL CurlDiskRecordPut
    OR A
    RET NZ
    LD A,(CurlDiskRecordCount)
    CP 128
    JR Z,CurlDiskWriteRecord
    XOR A
    RET
CurlDiskWriteRecord:
    LD DE,CurlDiskRecord
    LD C,26
    CALL 5
    LD DE,CurlDiskTemp
    LD C,21
    CALL 5
    LD (CurlDiskResult),A
    LD DE,0x0080
    LD C,26
    CALL 5
    LD A,(CurlDiskResult)
    OR A
    JR NZ,CurlDiskWriteError
    CALL CurlDiskRecordReset
    XOR A
    RET
CurlDiskWriteError:
    LD HL,CurlDiskWriteText
    JP CurlDiskFail

CurlDiskFinish:
    LD A,(CurlArgText)
    OR A
    LD A,0
    JR Z,CurlDiskPad
    LD A,0x1A
CurlDiskPad:
    CALL CurlDiskRecordPad
    LD A,(CurlDiskRecordCount)
    OR A
    JR Z,CurlDiskClose
    CALL CurlDiskWriteRecord
    RET NZ
CurlDiskClose:
    LD DE,CurlDiskTemp
    LD C,16
    CALL 5
    CP 0xFF
    JR Z,CurlDiskCloseError
    XOR A
    LD (CurlDiskActive),A
    ; /S stages only: the temporary file stays mounted for the host's verification,
    ; and the install (rename) does not run.
    LD A,(CurlArgStage)
    OR A
    JR NZ,CurlDiskFinishOk
    LD A,(CurlDiskHadTarget)
    OR A
    JR Z,CurlDiskInstall
    LD HL,CurlDiskTarget
    LD DE,CurlDiskBackup
    CALL CurlDiskRename
    CP 0xFF
    JR Z,CurlDiskRenameError
CurlDiskInstall:
    LD HL,CurlDiskTemp
    LD DE,CurlDiskTarget
    CALL CurlDiskRename
    CP 0xFF
    JR NZ,CurlDiskInstalled
    LD A,(CurlDiskHadTarget)
    OR A
    JR Z,CurlDiskRenameError
    LD HL,CurlDiskBackup
    LD DE,CurlDiskTarget
    CALL CurlDiskRename
    CP 0xFF
    JR Z,CurlDiskRollbackError
CurlDiskRenameError:
    LD HL,CurlDiskRenameText
    JP CurlDiskFail
CurlDiskRollbackError:
    LD HL,CurlDiskRollbackText
    JP CurlDiskFail
CurlDiskInstalled:
    LD A,(CurlDiskHadTarget)
    OR A
    JR Z,CurlDiskFinishOk
    LD DE,CurlDiskBackup
    LD C,19
    CALL 5
    CP 0xFF
    JR Z,CurlDiskBackupError
CurlDiskFinishOk:
    XOR A
    RET
CurlDiskBackupError:
    LD HL,CurlDiskBackupText
    JP CurlDiskFail
CurlDiskCloseError:
    LD HL,CurlDiskCloseText
    JP CurlDiskFail

; Abort is safe after a failed Finish too: after a successful rename the
; temporary name is absent, and a rollback failure never deletes the backup.
CurlDiskAbort:
    LD A,(CurlDiskActive)
    OR A
    JR Z,CurlDiskDeleteTemp
    LD DE,CurlDiskTemp
    LD C,16
    CALL 5
    XOR A
    LD (CurlDiskActive),A
CurlDiskDeleteTemp:
    LD HL,CurlDiskTemp+12
    LD DE,CurlDiskTemp+13
    LD (HL),0
    LD BC,23
    LDIR
    LD DE,CurlDiskTemp
    CALL CurlDiskSearch
    CP 0xFF
    JR Z,CurlDiskAbortOk
    LD DE,CurlDiskTemp
    LD C,19
    CALL 5
    CP 0xFF
    JR Z,CurlDiskCleanupError
CurlDiskAbortOk:
    XOR A
    RET
CurlDiskCleanupError:
    LD HL,CurlDiskCleanupText
    JP CurlDiskFail

; Search first uses the standard DMA but leaves the selected disk alone.
CurlDiskSearch:
    PUSH DE
    LD DE,0x0080
    LD C,26
    CALL 5
    POP DE
    LD C,17
    CALL 5
    RET
; Compare the drive and eleven filename bytes. Z means equal.
CurlDiskSameName:
    LD B,12
CurlDiskCompareLoop:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ CurlDiskCompareLoop
    XOR A
    RET
; Rename from HL's identity to DE's identity using a fresh 36-byte FCB.
CurlDiskRename:
    PUSH DE
    LD DE,CurlDiskRenameFcb
    LD BC,12
    LDIR
    POP HL
    LD DE,CurlDiskRenameFcb+16
    LD BC,12
    LDIR
    LD DE,CurlDiskRenameFcb
    LD C,23
    CALL 5
    RET
; Create paired, unique CURL00xx.TMP and CURL00xx.BAK names.
CurlDiskNames:
    LD HL,CurlDiskTemplate
    LD DE,CurlDiskTemp
    LD BC,36
    LDIR
    LD HL,CurlDiskTemplate
    LD DE,CurlDiskBackup
    LD BC,36
    LDIR
    LD A,(CurlDiskDrive)
    LD (CurlDiskTemp),A
    LD (CurlDiskBackup),A
    LD A,(CurlDiskCandidate)
    RRCA
    RRCA
    RRCA
    RRCA
    CALL CurlDiskHexDigit
    LD (CurlDiskTemp+7),A
    LD (CurlDiskBackup+7),A
    LD A,(CurlDiskCandidate)
    CALL CurlDiskHexDigit
    LD (CurlDiskTemp+8),A
    LD (CurlDiskBackup+8),A
    LD HL,CurlDiskBackup+9
    LD (HL),'B'
    INC HL
    LD (HL),'A'
    INC HL
    LD (HL),'K'
    RET
CurlDiskHexDigit:
    AND 15
    ADD A,'0'
    CP '9'+1
    RET C
    ADD A,7
    RET
CurlDiskFail:
    LD (CurlDiskError),HL
    LD A,1
    OR A
    RET

CurlDiskTemplate: DB 0,"CURL0000TMP"
    DS 24
CurlDiskTarget: DS 36
CurlDiskTemp: DS 36
CurlDiskBackup: DS 36
CurlDiskRenameFcb: DS 36
CurlDiskDrive: DB 0
CurlDiskCandidate: DB 0
CurlDiskHadTarget: DB 0
CurlDiskActive: DB 0
CurlDiskResult: DB 0
CurlDiskFloppyResult: DB 0
CurlDiskError: DW 0
CurlDiskExistsText: DB "destination exists; use /O",0
CurlDiskFileProtectedText: DB "destination file is read-only",0
CurlDiskProtectedText: DB "drive is write-protected",0
CurlDiskFloppyBusyText: DB "floppy controller busy; no preflight attempted",0
CurlDiskFloppyEchoText: DB "floppy status unit/head mismatch",0
CurlDiskFloppyTimeoutText: DB 13,10,"CURL: FLOPPY CONTROLLER STATE UNKNOWN; RESTART MACHINE.",13,10,'$'
CurlDiskNoTempText: DB "no temporary filename available",0
CurlDiskCreateText: DB "cannot create temporary file",0
CurlDiskWriteText: DB "disk full or write failed",0
CurlDiskCloseText: DB "cannot close temporary file",0
CurlDiskRenameText: DB "cannot install downloaded file",0
CurlDiskRollbackText: DB "rollback failed; original remains in CURL backup",0
CurlDiskBackupText: DB "download installed but backup removal failed",0
CurlDiskCleanupText: DB "cannot remove CURL temporary file; remove .TMP manually",0

CurlDiskRecordReset:
    XOR A
    LD (CurlDiskRecordCount),A
    RET

CurlDiskRecordPut:
    LD C,A
    LD A,(CurlDiskRecordCount)
    CP 128
    JR NC,CurlDiskRecordFull
    LD E,A
    LD D,0
    LD HL,CurlDiskRecord
    ADD HL,DE
    LD (HL),C
    INC A
    LD (CurlDiskRecordCount),A
    XOR A
    RET
CurlDiskRecordFull:
    LD A,1
    OR A
    RET

CurlDiskRecordPad:
    LD C,A
    LD A,(CurlDiskRecordCount)
    OR A
    RET Z
    CP 128
    RET NC
    LD E,A
    LD D,0
    LD HL,CurlDiskRecord
    ADD HL,DE
CurlDiskRecordPadLoop:
    LD (HL),C
    INC HL
    INC A
    CP 128
    JR C,CurlDiskRecordPadLoop
    LD (CurlDiskRecordCount),A
    RET

CurlDiskRecordCount: DB 0
CurlDiskRecord: DS 128
