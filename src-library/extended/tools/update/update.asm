; UPDATE.COM: check, list and update the extended CP/M 2.2 tool packages.
; Usage:
;   UPDATE CHECK [URL]   - list packages absent or newer than PKG.DB
;   UPDATE LIST [URL]    - list all packages with installed versions
;   UPDATE <tool> [URL]  - download, verify and install/upgrade one tool
;   UPDATE ALL [URL]     - install/upgrade all absent or newer tools
; Without a URL the default GitHub INDEX.PKG is fetched. Hashes are verified
; host-side at the staging close boundary (no guest VERIFY op); on failure
; the host restores the arm-time disk regions and the installed tool stays
; untouched. UPDATE.COM stages self-updates to UPDATE.NEW and swaps on the
; next start.
ORG 0x0100
    INCLUDE "../../../shared/targets/hc2000-v2/targets.inc"
    INCLUDE "../../../shared/machineid/1/machineid.inc"
    INCLUDE "../../../shared/clock/1/clock.inc"

    LD (UpdateSavedSp),SP
    LD SP,UpdateStack
    CALL UpdateMain
    LD SP,(UpdateSavedSp)
    RET
UpdateMain:
    ; Complete any pending UPDATE.COM self-swap staged on a previous run.
    CALL UpdateCheckSelfSwap
    CP 2
    RET Z
    OR A
    JP NZ,UpdateSwapFailed
    ; Command tail: length in (0x0080), text at 0x0081, at most 127 bytes.
    LD A,(0x0080)
    CP 128
    JP NC,UpdateBadCommand
    OR A
    JP Z,UpdateBadCommand
    LD C,A
    LD B,0
    LD HL,0x0081
    LD DE,UpdateCommand
    LDIR
    XOR A
    LD (DE),A
    LD HL,UpdateCommand
    CALL UpdateParseCommand
    JP NZ,UpdateBadCommand
    ; Fetch the index into the bounded buffer.
    LD HL,UpdateUrl
    LD DE,UpdateBuffer
    LD BC,4096
    CALL UpdateFetch
    CP 2
    JP Z,UpdateTooLarge
    OR A
    JP NZ,UpdateFetchFailed
    ; Validate the whole index before trusting it.
    LD HL,(UpdateFetchLength)
    LD DE,13
    OR A
    SBC HL,DE
    JP C,UpdateBadIndex
    LD HL,UpdateBuffer
    LD BC,13
    CALL update_index_header
    OR A
    JP NZ,UpdateBadIndex
    LD HL,UpdateBuffer
    LD BC,(UpdateFetchLength)
    CALL update_rows_open
    OR A
    JP NZ,UpdateBadIndex
    ; Installed state: PKG.DB on the default drive.
    CALL UpdateLoadPkgDb
    OR A
    JP NZ,UpdateBadPkgDb
    LD A,(UpdateMode)
    CP 2
    JP Z,UpdateRunAll
    CP 3
    JP Z,UpdateRunSingle
    ; Modes 0 (LIST) and 1 (CHECK).
    LD A,0
    LD (UpdateRowCount),A
    LD (UpdateSawNewer),A
UpdateListNext:
    CALL update_rows_next
    OR A
    JP NZ,UpdateFinish
    LD A,1
    LD (UpdateRowCount),A
    LD HL,(update_index_field_ptrs)
    LD A,(update_index_field_lengths)
    CALL pkgdb_lookup
    LD (UpdateFound),A
    OR A
    JR NZ,UpdateRowNewer
    LD HL,(update_index_field_ptrs+2)
    LD A,(update_index_field_lengths+1)
    LD B,A
    LD DE,(pkgdb_version_ptr)
    LD A,(pkgdb_version_len)
    LD C,A
    CALL version_compare
    OR A
    JR NZ,UpdateRowNotNewer
UpdateRowNewer:
    LD A,(UpdateMode)
    OR A
    JR Z,UpdateRowPrintList
    LD A,1
    LD (UpdateSawNewer),A
    LD DE,UpdateNewLinePrefix
    CALL UpdatePrint
    LD HL,(update_index_field_ptrs)
    LD A,(update_index_field_lengths)
    CALL UpdatePrintField
    LD E,32
    LD C,2
    CALL 5
    CALL UpdatePrintInstalledOrNone
    LD DE,UpdateArrowText
    CALL UpdatePrint
    LD HL,(update_index_field_ptrs+2)
    LD A,(update_index_field_lengths+1)
    CALL UpdatePrintField
    LD DE,UpdateNewline
    CALL UpdatePrint
    JP UpdateListNext
UpdateRowNotNewer:
    LD A,(UpdateMode)
    OR A
    JP NZ,UpdateListNext
UpdateRowPrintList:
    LD DE,UpdateListLinePrefix
    CALL UpdatePrint
    LD HL,(update_index_field_ptrs)
    LD A,(update_index_field_lengths)
    CALL UpdatePrintField
    LD E,32
    LD C,2
    CALL 5
    LD HL,(update_index_field_ptrs+2)
    LD A,(update_index_field_lengths+1)
    CALL UpdatePrintField
    LD E,32
    LD C,2
    CALL 5
    CALL UpdatePrintInstalledOrNone
    LD DE,UpdateNewline
    CALL UpdatePrint
    JP UpdateListNext
UpdateFinish:
    LD A,(UpdateMode)
    OR A
    RET Z
    LD A,(UpdateSawNewer)
    OR A
    RET NZ
    LD A,(UpdateRowCount)
    OR A
    RET Z
    LD DE,UpdateUpToDate
    JP UpdatePrint

; Mode 2: UPDATE ALL [URL]
UpdateRunAll:
    XOR A
    LD (UpdateSawNewer),A
UpdateAllNext:
    CALL update_rows_next
    OR A
    JR NZ,UpdateAllDone
    LD HL,(update_index_field_ptrs)
    LD A,(update_index_field_lengths)
    CALL pkgdb_lookup
    OR A
    JR NZ,UpdateAllInstall
    LD HL,(update_index_field_ptrs+2)
    LD A,(update_index_field_lengths+1)
    LD B,A
    LD DE,(pkgdb_version_ptr)
    LD A,(pkgdb_version_len)
    LD C,A
    CALL version_compare
    OR A
    JR NZ,UpdateAllNext
UpdateAllInstall:
    LD A,1
    LD (UpdateSawNewer),A
    CALL UpdateInstallSelected
    OR A
    RET NZ
    JR UpdateAllNext
UpdateAllDone:
    LD A,(UpdateSawNewer)
    OR A
    RET NZ
    LD DE,UpdateUpToDate
    JP UpdatePrint

; Mode 3: UPDATE <tool> [URL]
UpdateRunSingle:
    CALL update_rows_next
    OR A
    JP NZ,UpdateUnknownPackage
    LD A,(update_index_field_lengths)
    LD B,A
    LD A,(UpdateTargetLen)
    CP B
    JR NZ,UpdateRunSingle
    LD HL,(update_index_field_ptrs)
    LD DE,UpdateTargetName
UpdateSingleCmp:
    LD A,(DE)
    CP (HL)
    JR NZ,UpdateRunSingle
    INC HL
    INC DE
    DJNZ UpdateSingleCmp
    ; Found the selected tool row: check if already at same or newer version.
    LD HL,(update_index_field_ptrs)
    LD A,(update_index_field_lengths)
    CALL pkgdb_lookup
    OR A
    JR NZ,UpdateSingleInstall
    LD HL,(update_index_field_ptrs+2)
    LD A,(update_index_field_lengths+1)
    LD B,A
    LD DE,(pkgdb_version_ptr)
    LD A,(pkgdb_version_len)
    LD C,A
    CALL version_compare
    OR A
    JR Z,UpdateSingleInstall
    LD DE,UpdateUpToDate
    JP UpdatePrint
UpdateSingleInstall:
    JP UpdateInstallSelected

; Installed version, or NONE when the name is not in PKG.DB.
UpdatePrintInstalledOrNone:
    LD A,(UpdateFound)
    OR A
    JR Z,UpdatePrintInstalled
    LD DE,UpdateNoneText
    CALL UpdatePrint
    RET
UpdatePrintInstalled:
    LD HL,(pkgdb_version_ptr)
    LD A,(pkgdb_version_len)
    CALL UpdatePrintField
    RET
; Build the PKG.DB FCB, read the whole file with sequential reads, then
; validate it. A missing file means nothing installed, not an error.
UpdateLoadPkgDb:
    ; Clear the complete FCB including extent and sequential record fields.
    LD HL,UpdateFcb
    LD (HL),0
    LD DE,UpdateFcb+1
    LD BC,35
    LDIR
    LD HL,UpdatePkgName
    LD DE,UpdateFcb+1
    LD BC,11
    LDIR
    LD DE,UpdateFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR NZ,UpdatePkgOpened
    ; A missing file is equivalent to a validated header-only database.
    LD HL,pkgdb_header_text
    LD BC,9
    JP pkgdb_open
UpdatePkgOpened:
    XOR A
    LD (UpdatePkgRecords),A
    LD HL,0
    LD (UpdatePkgCount),HL
UpdatePkgReadLoop:
    LD A,(UpdatePkgRecords)
    CP 32
    JR Z,UpdatePkgScratchDma
    LD HL,(UpdatePkgCount)
    LD DE,UpdatePkgBuffer
    ADD HL,DE
    EX DE,HL
    JR UpdatePkgSetDma
UpdatePkgScratchDma:
    LD DE,UpdatePkgScratch
UpdatePkgSetDma:
    LD C,26
    CALL 5
    LD DE,UpdateFcb
    LD C,20
    CALL 5
    CP 1
    JR Z,UpdatePkgReadDone
    OR A
    JR NZ,UpdatePkgReadBad
    LD A,(UpdatePkgRecords)
    CP 32
    JR Z,UpdatePkgReadBad
    INC A
    LD (UpdatePkgRecords),A
    LD HL,(UpdatePkgCount)
    LD DE,128
    ADD HL,DE
    LD (UpdatePkgCount),HL
    JR UpdatePkgReadLoop
UpdatePkgReadDone:
    CALL UpdatePkgClose
    OR A
    RET NZ
    ; CP/M text convention: only trailing 1Ah padding is permitted, after
    ; the final CRLF. Strip it; pkgdb_open enforces that CRLF and rejects
    ; embedded 1Ah, zeros, and all other malformed bytes.
    LD BC,(UpdatePkgCount)
    LD HL,UpdatePkgBuffer
    ADD HL,BC
UpdatePkgTrim:
    LD A,B
    OR C
    JR Z,UpdatePkgValidate
    DEC HL
    LD A,(HL)
    CP 0x1A
    JR NZ,UpdatePkgValidate
    DEC BC
    JR UpdatePkgTrim
UpdatePkgValidate:
    LD HL,UpdatePkgBuffer
    JP pkgdb_open
UpdatePkgReadBad:
    CALL UpdatePkgClose
    LD A,1
    OR A
    RET
UpdatePkgClose:
    LD DE,UpdateFcb
    LD C,16
    CALL 5
    PUSH AF
    LD DE,0x0080
    LD C,26
    CALL 5
    POP AF
    CP 0xFF
    JR Z,UpdatePkgCloseBad
    XOR A
    RET
UpdatePkgCloseBad:
    LD A,1
    OR A
    RET

; Parse the copied, NUL-terminated CCP tail.
; Supports CHECK, LIST, ALL, or <tool>[.COM], plus optional URL.
UpdateParseCommand:
UpdateParseLeading:
    LD A,(HL)
    CP ' '
    JR NZ,UpdateParseStart
    INC HL
    JR UpdateParseLeading
UpdateParseStart:
    OR A
    JP Z,UpdateParseBad
    LD DE,UpdateCheckKeyword
    LD B,5
    CALL UpdateMatchKeywordWord
    JR NZ,UpdateTryList
    LD A,1
    LD (UpdateMode),A
    JP UpdateParseAfterWord
UpdateTryList:
    LD DE,UpdateListKeyword
    LD B,4
    CALL UpdateMatchKeywordWord
    JR NZ,UpdateTryAll
    XOR A
    LD (UpdateMode),A
    JP UpdateParseAfterWord
UpdateTryAll:
    LD DE,UpdateAllKeyword
    LD B,3
    CALL UpdateMatchKeywordWord
    JR NZ,UpdateTryTool
    LD A,2
    LD (UpdateMode),A
    JP UpdateParseAfterWord
UpdateTryTool:
    ; Parse 1..8 valid stem characters, optionally followed by ".COM".
    LD DE,UpdateTargetName
    LD B,0
UpdateToolStemLoop:
    LD A,(HL)
    OR A
    JR Z,UpdateToolEndStem
    CP ' '
    JR Z,UpdateToolEndStem
    CP '.'
    JR Z,UpdateToolDot
    ; Uppercase a..z just in case caller bypassed CCP uppercasing.
    CALL UpdateUpperChar
    LD C,A
    CALL UpdateValidStemChar
    JP NZ,UpdateParseBad
    LD A,C
    LD (DE),A
    INC DE
    INC HL
    INC B
    LD A,B
    CP 9
    JP NC,UpdateParseBad
    JR UpdateToolStemLoop
UpdateToolDot:
    LD A,B
    OR A
    JP Z,UpdateParseBad
    INC HL
    LD A,(HL)
    CALL UpdateUpperChar
    CP 'C'
    JP NZ,UpdateParseBad
    INC HL
    LD A,(HL)
    CALL UpdateUpperChar
    CP 'O'
    JP NZ,UpdateParseBad
    INC HL
    LD A,(HL)
    CALL UpdateUpperChar
    CP 'M'
    JP NZ,UpdateParseBad
    INC HL
    LD A,(HL)
    OR A
    JR Z,UpdateToolAppendCom
    CP ' '
    JP NZ,UpdateParseBad
    JR UpdateToolAppendCom
UpdateToolEndStem:
    LD A,B
    OR A
    JP Z,UpdateParseBad
UpdateToolAppendCom:
    LD A,'.'
    LD (DE),A
    INC DE
    LD A,'C'
    LD (DE),A
    INC DE
    LD A,'O'
    LD (DE),A
    INC DE
    LD A,'M'
    LD (DE),A
    INC DE
    XOR A
    LD (DE),A
    LD A,B
    ADD A,4
    LD (UpdateTargetLen),A
    LD A,3
    LD (UpdateMode),A
UpdateParseAfterWord:
    LD A,(HL)
    OR A
    JR Z,UpdateParseDefaultUrl
    CP ' '
    JR NZ,UpdateParseBad
UpdateParseSpaces:
    INC HL
    LD A,(HL)
    CP ' '
    JR Z,UpdateParseSpaces
    OR A
    JR Z,UpdateParseDefaultUrl
    LD DE,UpdateUrl
    LD B,127
UpdateParseUrl:
    LD A,(HL)
    OR A
    JR Z,UpdateParseUrlEnd
    CP ' '
    JR Z,UpdateParseTrailing
    LD (DE),A
    INC DE
    INC HL
    DJNZ UpdateParseUrl
    LD A,(HL)
    OR A
    JR Z,UpdateParseUrlEnd
    CP ' '
    JR NZ,UpdateParseBad
UpdateParseTrailing:
    INC HL
    LD A,(HL)
    CP ' '
    JR Z,UpdateParseTrailing
    OR A
    JR NZ,UpdateParseBad
UpdateParseUrlEnd:
    XOR A
    LD (DE),A
    RET
UpdateParseDefaultUrl:
    LD HL,UpdateDefaultUrl
    LD DE,UpdateUrl
    LD BC,UpdateDefaultUrlEnd-UpdateDefaultUrl
    LDIR
    XOR A
    RET
UpdateParseBad:
    LD A,1
    OR A
    RET

; Match keyword at DE (len B) followed by NUL or space. Restores HL on mismatch.
UpdateMatchKeywordWord:
    PUSH HL
UpdateMatchLoop:
    LD A,(HL)
    CALL UpdateUpperChar
    EX DE,HL
    CP (HL)
    EX DE,HL
    JR NZ,UpdateMatchBad
    INC DE
    INC HL
    DJNZ UpdateMatchLoop
    LD A,(HL)
    OR A
    JR Z,UpdateMatchOk
    CP ' '
    JR NZ,UpdateMatchBad
UpdateMatchOk:
    POP DE
    XOR A
    RET
UpdateMatchBad:
    POP HL
    LD A,1
    OR A
    RET

UpdateUpperChar:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 32
    RET

UpdateValidStemChar:
    CP 'A'
    JR C,UpdateVscDigit
    CP 'Z'+1
    JR C,UpdateVscOk
UpdateVscDigit:
    CP '0'
    JR C,UpdateVscPunct
    CP '9'+1
    JR C,UpdateVscOk
UpdateVscPunct:
    CP '_'
    JR Z,UpdateVscOk
    CP '-'
    JR Z,UpdateVscOk
    LD A,1
    OR A
    RET
UpdateVscOk:
    XOR A
    RET

; Print a bounded field, not a BDOS dollar-terminated string.
UpdatePrintField:
    LD B,A
UpdatePrintFieldLoop:
    LD E,(HL)
    PUSH HL
    PUSH BC
    LD C,2
    CALL 5
    POP BC
    POP HL
    INC HL
    DJNZ UpdatePrintFieldLoop
    RET
UpdateSwapFailed:
    LD DE,UpdateSwapErrorText
    JP UpdatePrint
UpdateUnknownPackage:
    LD DE,InstUnknownPkgText
    JP UpdatePrint
UpdateBadCommand:
    LD DE,UpdateBadCommandText
    JP UpdatePrint
UpdateTooLarge:
    LD DE,UpdateSizeError
    JP UpdatePrint
UpdateFetchFailed:
    LD DE,UpdateNetworkError
    JP UpdatePrint
UpdateBadIndex:
    LD DE,UpdateIndexError
    JP UpdatePrint
UpdateBadPkgDb:
    LD DE,UpdatePkgDbError
UpdatePrint:
    LD C,9
    CALL 5
    RET
UpdateDefaultUrl: DB "https://github.com/mteletin/hc2026/releases/latest/download/INDEX.PKG",0
UpdateDefaultUrlEnd:
UpdateCheckKeyword: DB "CHECK"
UpdateListKeyword: DB "LIST"
UpdateAllKeyword: DB "ALL"
UpdateListLinePrefix: DB "LIST $"
UpdateNewLinePrefix: DB "NEW $"
UpdateArrowText: DB " -> $"
UpdateNoneText: DB "NONE$"
UpdateUpToDate: DB "UP TO DATE.",13,10,'$'
UpdateNewline: DB 13,10,'$'
UpdateBadCommandText: DB "UPDATE: BAD COMMAND.",13,10,'$'
UpdateSizeError: DB "UPDATE: INDEX TOO LARGE.",13,10,'$'
UpdateNetworkError: DB "UPDATE: FETCH FAILED.",13,10,'$'
UpdateIndexError: DB "UPDATE: INVALID INDEX.",13,10,'$'
UpdatePkgDbError: DB "UPDATE: BAD PKG.DB.",13,10,'$'
UpdateSwapErrorText: DB "UPDATE: SWAP FAILED.",13,10,'$'
UpdateSavedSp: DW 0
UpdateIsCheck:
UpdateMode: DB 0
UpdateFound: DB 0
UpdateRowCount: DB 0
UpdateSawNewer: DB 0
UpdatePkgCount: DW 0
UpdatePkgRecords: DB 0
UpdatePkgName: DB "PKG     DB "
UpdateFcb: DS 36
UpdateTargetLen: DB 0
UpdateTargetName: DS 13
UpdateUrl: DS 128
UpdateCommand: DS 128
    INCLUDE "fetch.inc"
    INCLUDE "index.inc"
    INCLUDE "rows.inc"
    INCLUDE "pkgdb.inc"
    INCLUDE "version.inc"
    INCLUDE "package.file.inc"
    INCLUDE "package.hex.inc"
    INCLUDE "install.inc"
    INCLUDE "../../bios-upgrade/x6/curl.url.inc"
    INCLUDE "../../bios-upgrade/x6/curl.http.inc"
    INCLUDE "../../bios-upgrade/x6/curl.redirect.inc"
    MACHINEID_CODE
    CLOCK_CODE
    INCLUDE "../../bios-upgrade/x6/x6.client.inc"
    INCLUDE "../../bios-upgrade/x6/x6.start.inc"
    INCLUDE "../../bios-upgrade/x6/curl.net.inc"
UpdateProgramEnd:
UpdateBuffer     EQU UpdateProgramEnd
UpdatePkgBuffer  EQU UpdateBuffer + 4096
UpdatePkgScratch EQU UpdatePkgBuffer + 4096
UpdateStack      EQU UpdatePkgScratch + 128 + 512
    ASSERT UpdateProgramEnd < 0x5F00
    ASSERT InstWorkEnd < 0xB000
