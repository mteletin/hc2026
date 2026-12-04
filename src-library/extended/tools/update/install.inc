; Streaming install, free-space preflight, .BAK replacement, PKG.DB update,
; and next-start self-swap for UPDATE.COM.
; Verification is enforced host-side at the staging close boundary (no guest
; VERIFY op; if verification fails, the host restores the arm-time disk
; regions so the staged <STEM>.UPD file disappears before open/decode).

UpdateChainAddr EQU 0xB000
UpdateChainFcb  EQU 0xB080
UpdateChainSp   EQU 0xB0A4
UpdateChainLoad EQU 0xB0A6
UpdateChainTail EQU 0xB100

; High-RAM scratch buffers placed after UpdateStack so UPDATE.COM stays
; compact on disk (well under the 0x5F00 COM size cap and below BDOS).
InstWorkBase    EQU UpdateStack
InstNewPkgBuf   EQU InstWorkBase           ; 4096 bytes for rebuilt PKG.DB
InstStageRecBuf EQU InstNewPkgBuf + 4096   ; 128 bytes for .UPD reads/writes
InstOutRecBuf   EQU InstStageRecBuf + 128  ; 128 bytes for .NEW/.HL$ writes
InstLineBuf     EQU InstOutRecBuf + 128    ; 160 bytes for line reader
InstHexBuf      EQU InstLineBuf + 160      ; 32 bytes for hex decode
InstWorkEnd     EQU InstHexBuf + 32

; ---------------------------------------------------------------------------
; UpdateCheckSelfSwap: if UPDATE.NEW exists on the current drive, swap
; UPDATE.COM -> UPDATE.BAK and UPDATE.NEW -> UPDATE.COM, apply UPDATE.PND to
; PKG.DB, and chain-load the new UPDATE.COM with the original command tail.
; Returns A=0 (no swap), A=1 (swap failed), A=2 (swapped with empty tail).
; ---------------------------------------------------------------------------
UpdateCheckSelfSwap:
    LD DE,UpdatePkgScratch
    LD C,26
    CALL 5
    LD HL,InstSelfNewName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR NZ,InstSwapFound
    LD DE,0x0080
    LD C,26
    CALL 5
    XOR A
    RET
InstSwapFound:
    LD DE,InstTempFcb
    LD C,16
    CALL 5
    ; Check TPA headroom for chain loader at 0xB000..0xB180.
    LD A,(0x0007)
    CP 0xB4
    JP C,InstSwapFailed
    ; Preserve original CCP command tail at 0xB100..0xB17F.
    LD HL,0x0080
    LD DE,UpdateChainTail
    LD BC,128
    LDIR
    ; Erase old UPDATE.BAK if present.
    LD HL,InstSelfBakName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    ; Rename UPDATE.COM -> UPDATE.BAK.
    LD HL,InstSelfComName
    LD DE,InstSelfBakName
    CALL InstRenameFcbNames
    OR A
    JP NZ,InstSwapFailed
    ; Rename UPDATE.NEW -> UPDATE.COM.
    LD HL,InstSelfNewName
    LD DE,InstSelfComName
    CALL InstRenameFcbNames
    OR A
    JR Z,InstSwapApplyPnd
    ; Best-effort rollback UPDATE.BAK -> UPDATE.COM.
    LD HL,InstSelfBakName
    LD DE,InstSelfComName
    CALL InstRenameFcbNames
    JP InstSwapFailed
InstSwapApplyPnd:
    ; Apply pending PKG.DB entry from UPDATE.PND if present.
    LD HL,InstSelfPndName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,InstSwapChain
    LD DE,InstLineBuf
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,20
    CALL 5
    PUSH AF
    LD DE,InstTempFcb
    LD C,16
    CALL 5
    POP AF
    OR A
    JR NZ,InstSwapErasePnd
    CALL InstApplyPndRow
InstSwapErasePnd:
    LD HL,InstSelfPndName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
InstSwapChain:
    ; If invoked with an empty command tail, report swap and return.
    LD A,(UpdateChainTail)
    OR A
    JR NZ,InstSwapRunNew
    LD HL,UpdateChainTail
    LD DE,0x0080
    LD BC,128
    LDIR
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstSwappedText
    CALL UpdatePrint
    LD A,2
    OR A
    RET
InstSwapRunNew:
    ; Copy position-independent chain loader to 0xB000.
    LD HL,InstChainStub
    LD DE,UpdateChainAddr
    LD BC,InstChainStubEnd - InstChainStub
    LDIR
    ; Initialize zeroed FCB for UPDATE.COM at UpdateChainFcb (0xB080).
    LD HL,UpdateChainFcb
    LD (HL),0
    LD DE,UpdateChainFcb + 1
    LD BC,35
    LDIR
    LD HL,InstSelfComName
    LD DE,UpdateChainFcb + 1
    LD BC,11
    LDIR
    LD HL,(UpdateSavedSp)
    LD (UpdateChainSp),HL
    JP UpdateChainAddr
InstSwapFailed:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD A,1
    OR A
    RET

; Position-independent chain loader copied to 0xB000.
; Loads UPDATE.COM into 0x0100, restores 0x0080..0x00FF tail, and jumps to 0x0100.
InstChainStub:
    LD DE,UpdateChainFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR Z,InstChainFail
    LD HL,0x0100
    LD (UpdateChainLoad),HL
InstChainRead:
    LD DE,(UpdateChainLoad)
    LD C,26
    CALL 5
    LD DE,UpdateChainFcb
    LD C,20
    CALL 5
    OR A
    JR NZ,InstChainDone
    LD HL,(UpdateChainLoad)
    LD DE,128
    ADD HL,DE
    LD (UpdateChainLoad),HL
    JR InstChainRead
InstChainDone:
    LD DE,UpdateChainFcb
    LD C,16
    CALL 5
    LD HL,UpdateChainTail
    LD DE,0x0080
    LD BC,128
    LDIR
    LD DE,0x0080
    LD C,26
    CALL 5
    LD SP,(UpdateChainSp)
    JP 0x0100
InstChainFail:
    LD HL,UpdateChainTail
    LD DE,0x0080
    LD BC,128
    LDIR
    LD DE,0x0080
    LD C,26
    CALL 5
    LD SP,(UpdateChainSp)
    RET
InstChainStubEnd:

; Parse "UPDATE.COM <version> <64-hex-sha>\r\n" from InstLineBuf and update PKG.DB.
InstApplyPndRow:
    LD HL,InstLineBuf
    ; Verify prefix "UPDATE.COM " (11 bytes).
    LD DE,InstSelfComStr
    LD B,10
InstPndNameLoop:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ InstPndNameLoop
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    ; Copy version token into InstVersion.
    LD DE,InstVersion
    LD B,0
InstPndVerLoop:
    LD A,(HL)
    CP ' '
    JR Z,InstPndVerDone
    CP 33
    RET C
    CP 127
    RET NC
    LD (DE),A
    INC HL
    INC DE
    INC B
    LD A,B
    CP 33
    RET NC
    JR InstPndVerLoop
InstPndVerDone:
    LD A,B
    OR A
    RET Z
    LD (InstVersionLen),A
    XOR A
    LD (DE),A
    INC HL
    ; Copy 64 hex chars into InstComSha.
    LD DE,InstComSha
    LD B,64
InstPndShaLoop:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    DJNZ InstPndShaLoop
    LD A,(HL)
    CP 13
    RET NZ
    ; Copy "UPDATE.COM" into InstName/InstNameLen.
    LD HL,InstSelfComStr
    LD DE,InstName
    LD BC,10
    LDIR
    XOR A
    LD (DE),A
    LD A,10
    LD (InstNameLen),A
    CALL UpdateLoadPkgDb
    OR A
    RET NZ
    JP UpdateUpsertPkgDb

; ---------------------------------------------------------------------------
; UpdateInstallSelected: install the package described by the current
; update_index_field_ptrs / update_index_field_lengths row.
; Returns A=0 success, A=1 error (message already printed).
; ---------------------------------------------------------------------------
UpdateInstallSelected:
    ; Copy name (5..12 bytes) into InstName (NUL-terminated) and InstStem (8 bytes).
    LD A,(update_index_field_lengths)
    LD (InstNameLen),A
    LD HL,(update_index_field_ptrs)
    LD DE,InstName
    LD C,A
    LD B,0
    LDIR
    XOR A
    LD (DE),A
    ; Build 8-char space-padded stem in InstStem.
    LD HL,InstStem
    LD B,8
    LD A,' '
InstFillStem:
    LD (HL),A
    INC HL
    DJNZ InstFillStem
    LD A,(InstNameLen)
    SUB 4
    LD C,A
    LD B,0
    LD HL,InstName
    LD DE,InstStem
    LDIR
    ; Copy version (1..32 bytes) into InstVersion.
    LD A,(update_index_field_lengths+1)
    CP 33
    JP NC,InstBadPkgPrint
    LD (InstVersionLen),A
    LD HL,(update_index_field_ptrs+2)
    LD DE,InstVersion
    LD C,A
    LD B,0
    LDIR
    XOR A
    LD (DE),A
    ; Copy package filename (field 4) into InstPath.
    LD A,(update_index_field_lengths+3)
    CP 16
    JP NC,InstBadPkgPrint
    LD (InstPathLen),A
    LD HL,(update_index_field_ptrs+6)
    LD DE,InstPath
    LD C,A
    LD B,0
    LDIR
    XOR A
    LD (DE),A
    ; Save decimal size field pointer & length.
    LD HL,(update_index_field_ptrs+8)
    LD (InstSizePtr),HL
    LD A,(update_index_field_lengths+4)
    LD (InstSizeLen),A

    ; Step 1: Free-space & read-only preflight BEFORE any disk mutation.
    CALL UpdateCheckDiskSpace
    CP 1
    JP Z,InstDiskFullPrint
    CP 2
    JP Z,InstReadOnlyPrint
    OR A
    JP NZ,InstDiskFullPrint

    ; Step 2: Build package URL relative to UpdateUrl.
    CALL UpdateBuildPkgUrl
    OR A
    JP NZ,InstFetchFailPrint

    ; Step 3: Stream-download package to <STEM>.UPD (host gate arms on BDOS 22
    ; and verifies 3-way SHA-256 at BDOS 16 close, rolling back on failure).
    CALL UpdateDownloadStaged
    OR A
    JP NZ,InstFetchFailPrint

    ; Step 4: Re-open <STEM>.UPD (absent if host gate rejected & rolled back!)
    ; and stream-decode <STEM>.NEW and optional <STEM>.HL$.
    CALL UpdateDecodeStaged
    CP 2
    JP Z,InstVerifyFailPrint
    OR A
    JP NZ,InstBadPkgPrint

    ; Step 5: Commit install (.BAK + rename + PKG.DB, or UPDATE.NEW self-swap).
    CALL UpdateCommitInstall
    OR A
    JP NZ,InstDiskFullPrint
    XOR A
    RET

InstDiskFullPrint:
    LD DE,InstDiskFullText
    CALL UpdatePrint
    LD A,1
    OR A
    RET
InstReadOnlyPrint:
    LD DE,InstReadOnlyText
    CALL UpdatePrint
    LD A,1
    OR A
    RET
InstFetchFailPrint:
    LD DE,UpdateNetworkError
    CALL UpdatePrint
    LD A,1
    OR A
    RET
InstVerifyFailPrint:
    LD DE,InstVerifyFailText
    CALL UpdatePrint
    LD A,1
    OR A
    RET
InstBadPkgPrint:
    LD DE,InstBadPkgText
    CALL UpdatePrint
    LD A,1
    OR A
    RET

; ---------------------------------------------------------------------------
; UpdateCheckDiskSpace: verify drive is writable, has enough free blocks for
; staged .UPD + decoded .COM/.HLP + PKG.DB rewrite, and >= 4 free dir slots.
; Zero disk writes. Returns A=0 OK, A=1 disk full, A=2 read-only.
; ---------------------------------------------------------------------------
UpdateCheckDiskSpace:
    ; Check read-only vector (BDOS 25 + BDOS 29).
    LD C,25
    CALL 5
    LD (InstCurDrive),A
    LD C,29
    CALL 5
    LD A,(InstCurDrive)
    LD B,A
    LD DE,1
    OR A
    JR Z,InstRoReady
InstRoShift:
    SLA E
    RL D
    DJNZ InstRoShift
InstRoReady:
    LD A,L
    AND E
    JR NZ,InstRoError
    LD A,H
    AND D
    JR Z,InstRoOk
InstRoError:
    LD A,2
    OR A
    RET
InstRoOk:
    ; Parse decimal package size into 24-bit (InstSizeLo, InstSizeHi).
    ; Reject sizes >= 8 MiB (0x800000).
    LD HL,0
    LD (InstSizeLo),HL
    XOR A
    LD (InstSizeHi),A
    LD HL,(InstSizePtr)
    LD A,(InstSizeLen)
    LD B,A
InstParseSizeLoop:
    PUSH BC
    PUSH HL
    ; Multiply 24-bit InstSize by 10: x*10 = (x*2) + (x*8).
    CALL InstSizeMul2
    JP C,InstSizeOverflow
    LD HL,(InstSizeLo)
    LD (InstTmpLo),HL
    LD A,(InstSizeHi)
    LD (InstTmpHi),A
    CALL InstSizeMul2
    JP C,InstSizeOverflow
    CALL InstSizeMul2
    JP C,InstSizeOverflow
    ; Add InstTmp (x*2) into InstSize (x*8).
    LD HL,(InstSizeLo)
    LD DE,(InstTmpLo)
    ADD HL,DE
    LD (InstSizeLo),HL
    LD A,(InstSizeHi)
    LD D,A
    LD A,(InstTmpHi)
    ADC A,D
    JP C,InstSizeOverflow
    LD (InstSizeHi),A
    POP HL
    LD A,(HL)
    SUB '0'
    LD E,A
    LD D,0
    PUSH HL
    LD HL,(InstSizeLo)
    ADD HL,DE
    LD (InstSizeLo),HL
    LD A,(InstSizeHi)
    ADC A,0
    JP C,InstSizeOverflow
    LD (InstSizeHi),A
    POP HL
    POP BC
    INC HL
    DJNZ InstParseSizeLoop
    ; Reject >= 8 MiB (InstSizeHi >= 0x80).
    LD A,(InstSizeHi)
    CP 0x80
    JP NC,InstSpaceFail
    ; Compute P_recs = (Size + 127) >> 7 (16-bit in HL).
    LD HL,(InstSizeLo)
    LD DE,127
    ADD HL,DE
    LD A,(InstSizeHi)
    ADC A,0
    ; Shift 24-bit (A:HL) right by 7 = shift left by 1 into A:H!
    ADD HL,HL
    RLA
    LD L,H
    LD H,A
    LD (InstPkgRecs),HL
    ; Query DPB (BDOS 31): BSH=(HL+2), BLM=(HL+3), DSM=(HL+5..6), DRM=(HL+7..8).
    LD C,31
    CALL 5
    INC HL
    INC HL
    LD A,(HL)
    LD (InstBsh),A
    INC HL
    LD A,(HL)
    LD (InstBlm),A
    INC HL
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (InstDsm),DE
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (InstDrm),DE
    ; Compute P_blocks = (P_recs + BLM) >> BSH.
    LD HL,(InstPkgRecs)
    LD A,(InstBlm)
    LD E,A
    LD D,0
    ADD HL,DE
    JP C,InstSpaceFail
    LD A,(InstBsh)
    LD B,A
InstShiftP:
    SRL H
    RR L
    DJNZ InstShiftP
    ; Minimum 1 block for .UPD.
    LD A,H
    OR L
    JR NZ,InstPBlocksOk
    LD HL,1
InstPBlocksOk:
    LD (InstNeededBlocks),HL
    ; Decoded .COM + .HLP <= (P_blocks + 1)/2 + 2.
    INC HL
    SRL H
    RR L
    INC HL
    INC HL
    EX DE,HL
    LD HL,(InstNeededBlocks)
    ADD HL,DE
    JP C,InstSpaceFail
    ; Plus PKG.DB rewrite (32 records = 4 KiB): (32 + BLM) >> BSH, min 1.
    PUSH HL
    LD A,(InstBlm)
    LD L,A
    LD H,0
    LD DE,32
    ADD HL,DE
    LD A,(InstBsh)
    LD B,A
InstShiftDb:
    SRL H
    RR L
    DJNZ InstShiftDb
    LD A,H
    OR L
    JR NZ,InstDbBlocksOk
    LD HL,1
InstDbBlocksOk:
    POP DE
    ADD HL,DE
    JP C,InstSpaceFail
    LD (InstNeededBlocks),HL
    ; Count free blocks in allocation vector (BDOS 27): DSM + 1 bits, MSB first.
    LD C,27
    CALL 5
    LD BC,(InstDsm)
    INC BC
    LD DE,0
InstAlvByte:
    LD A,B
    OR C
    JR Z,InstAlvDone
    PUSH BC
    ; Process up to 8 bits from (HL).
    LD A,B
    OR A
    JR NZ,InstAlvEight
    LD A,C
    CP 8
    JR C,InstAlvPartial
InstAlvEight:
    LD B,8
    JR InstAlvBits
InstAlvPartial:
    LD B,C
InstAlvBits:
    LD C,(HL)
    INC HL
    PUSH BC
InstAlvBitLoop:
    RLC C
    JR C,InstAlvUsed
    INC DE
InstAlvUsed:
    DJNZ InstAlvBitLoop
    POP AF              ; A = bits processed (was B)
    POP BC              ; remaining bit count
    ; Subtract bits processed from BC.
    PUSH HL
    LD H,0
    LD L,A
    PUSH DE
    LD D,B
    LD E,C
    EX DE,HL
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP DE
    POP HL
    JR InstAlvByte
InstAlvDone:
    ; FreeBlocks is in DE. Require DE >= InstNeededBlocks.
    LD HL,(InstNeededBlocks)
    EX DE,HL
    OR A
    SBC HL,DE
    JP C,InstSpaceFail
    ; Count USED directory entries (byte 0 != 0xE5) using BDOS 17/18 with
    ; FCB[0]='?'; free slots = (DRM + 1) - UsedDirs.
    LD DE,UpdatePkgScratch
    LD C,26
    CALL 5
    LD HL,InstTempFcb
    LD (HL),'?'
    LD DE,InstTempFcb + 1
    LD BC,35
    LDIR
    LD HL,0
    LD (InstFreeDirs),HL
    LD DE,InstTempFcb
    LD C,17
    CALL 5
InstDirLoop:
    CP 0xFF
    JR Z,InstDirDone
    ; Offset = A * 32 into UpdatePkgScratch.
    RLCA
    RLCA
    RLCA
    RLCA
    RLCA
    LD E,A
    LD D,0
    LD HL,UpdatePkgScratch
    ADD HL,DE
    LD A,(HL)
    CP 0xE5
    JR Z,InstDirNext
    LD HL,(InstFreeDirs)
    INC HL
    LD (InstFreeDirs),HL
InstDirNext:
    LD DE,InstTempFcb
    LD C,18
    CALL 5
    JR InstDirLoop
InstDirDone:
    LD DE,0x0080
    LD C,26
    CALL 5
    ; FreeDirs = (DRM + 1) - UsedDirs; require >= 4.
    LD HL,(InstDrm)
    INC HL
    LD DE,(InstFreeDirs)
    OR A
    SBC HL,DE
    JP C,InstSpaceFail
    LD DE,4
    OR A
    SBC HL,DE
    JP C,InstSpaceFail
    XOR A
    RET
InstSizeOverflow:
    POP HL
    POP BC
InstSpaceFail:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD A,1
    OR A
    RET

InstSizeMul2:
    LD HL,(InstSizeLo)
    ADD HL,HL
    LD (InstSizeLo),HL
    LD A,(InstSizeHi)
    RLA
    LD (InstSizeHi),A
    RET

; ---------------------------------------------------------------------------
; UpdateBuildPkgUrl: build InstUrl from UpdateUrl directory + InstPath.
; Returns A=0 OK, A=1 error.
; ---------------------------------------------------------------------------
UpdateBuildPkgUrl:
    LD HL,UpdateUrl
    LD DE,InstUrl
    LD BC,0             ; C = length copied
    LD (InstSlashPtr),BC
InstUrlScan:
    LD A,(HL)
    OR A
    JR Z,InstUrlFoundEnd
    CP '?'
    JR Z,InstUrlFoundEnd
    CP '#'
    JR Z,InstUrlFoundEnd
    LD (DE),A
    CP '/'
    JR NZ,InstUrlNotSlash
    LD (InstSlashPtr),DE
InstUrlNotSlash:
    INC HL
    INC DE
    INC C
    LD A,C
    CP 127
    JR NC,InstUrlFail
    JR InstUrlScan
InstUrlFoundEnd:
    LD HL,(InstSlashPtr)
    LD A,H
    OR L
    JR Z,InstUrlFail
    INC HL              ; point right after last '/'
    EX DE,HL
    ; Check remaining capacity: (DE - InstUrl) + InstPathLen < 127.
    PUSH DE
    LD HL,InstUrl
    EX DE,HL
    OR A
    SBC HL,DE           ; HL = prefix length
    LD A,(InstPathLen)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,H
    OR A
    JR NZ,InstUrlPopFail
    LD A,L
    CP 127
    JR NC,InstUrlPopFail
    POP DE
    LD HL,InstPath
    LD A,(InstPathLen)
    LD C,A
    LD B,0
    LDIR
    XOR A
    LD (DE),A
    RET
InstUrlPopFail:
    POP DE
InstUrlFail:
    LD A,1
    OR A
    RET

; ---------------------------------------------------------------------------
; UpdateDownloadStaged: create <STEM>.UPD (arming host gate), stream-download
; InstUrl over X6 (following up to 5 redirects), pad last record with 0x00,
; close X6 session, then close <STEM>.UPD (triggering host gate check).
; Returns A=0 OK (check still happens at BDOS 16; caller detects rollback via
; BDOS 15), A=1 transport/disk error (already rolled back).
; ---------------------------------------------------------------------------
UpdateDownloadStaged:
    ; Build <STEM>.UPD FCB in InstStageFcb.
    LD HL,InstStageFcb
    LD DE,InstExtUpd
    CALL InstBuildFcb
    ; If a stale <STEM>.UPD exists, remove it before arming BDOS 22.
    LD DE,UpdatePkgScratch
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,17
    CALL 5
    CP 0xFF
    JR Z,InstDlMake
    LD DE,InstStageFcb
    LD C,19
    CALL 5
InstDlMake:
    LD HL,InstStageFcb
    LD DE,InstExtUpd
    CALL InstBuildFcb
    ; BDOS 22 (Make File) ARMS the host staging gate!
    LD DE,InstStageFcb
    LD C,22
    CALL 5
    CP 0xFF
    JP Z,InstDlFailNoClose
    ; Copy InstUrl into CurlUrlBuffer and parse.
    LD HL,InstUrl
    LD DE,CurlUrlBuffer
    LD B,128
InstDlCopyUrl:
    LD A,(HL)
    LD (DE),A
    OR A
    JR Z,InstDlParsed
    INC HL
    INC DE
    DJNZ InstDlCopyUrl
    JP InstDlAbort
InstDlParsed:
    XOR A
    LD (UpdateFetchRedirects),A
    LD HL,CurlUrlBuffer
    CALL CurlParseUrl
    JP NZ,InstDlAbort
InstDlConnect:
    CALL CurlNetOpen
    JP NZ,InstDlCloseNetAbort
    CALL UpdateFetchRequest
    JP NZ,InstDlCloseNetAbort
    CALL CurlHttpHeaders
    JP NZ,InstDlCloseNetAbort
    LD A,(CurlHttpStatus)
    CP '2'
    JR Z,InstDlBody
    CALL UpdateFetchIsRedirect
    OR A
    JP Z,InstDlCloseNetAbort
    LD A,(UpdateFetchRedirects)
    CP 5
    JP NC,InstDlCloseNetAbort
    INC A
    LD (UpdateFetchRedirects),A
    CALL CurlNetClose
    CALL CurlResolveRedirect
    JP NZ,InstDlAbort
    JR InstDlConnect
InstDlBody:
    CALL CurlHttpBodyInit
    XOR A
    LD (InstRecPos),A
InstDlLoop:
    CALL CurlHttpRead
    JR C,InstDlEof
    LD E,A
    LD A,(InstRecPos)
    LD L,A
    LD H,0
    LD BC,InstStageRecBuf
    ADD HL,BC
    LD (HL),E
    INC A
    LD (InstRecPos),A
    CP 128
    JR NZ,InstDlLoop
    ; Flush full 128-byte record to <STEM>.UPD.
    LD DE,InstStageRecBuf
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,21
    CALL 5
    OR A
    JP NZ,InstDlCloseNetAbort
    XOR A
    LD (InstRecPos),A
    JR InstDlLoop
InstDlEof:
    ; Carry set: A=0 means clean EOF, A!=0 means transport/framing error.
    OR A
    JP NZ,InstDlCloseNetAbort
    ; Framed HTTP can finish before TCP FIN arrives. Drain to clean peer EOF
    ; so the gateway records the drain tick before BDOS 16 close; any extra
    ; byte past the HTTP body boundary aborts the staged download.
    CALL CurlNetReadByte
    JP NC,InstDlCloseNetAbort
    OR A
    JP NZ,InstDlCloseNetAbort
    ; Flush partial final record zero-padded (0x00, required by host verify).
    LD A,(InstRecPos)
    OR A
    JR Z,InstDlFinish
    LD L,A
    LD H,0
    LD BC,InstStageRecBuf
    ADD HL,BC
    LD A,128
    LD B,A
    LD A,(InstRecPos)
    LD C,A
    LD A,B
    SUB C
    LD B,A
    XOR A
InstDlZeroPad:
    LD (HL),A
    INC HL
    DJNZ InstDlZeroPad
    LD DE,InstStageRecBuf
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,21
    CALL 5
    OR A
    JP NZ,InstDlCloseNetAbort
InstDlFinish:
    ; Close X6 session first so gateway receipt completes before BDOS 16 close!
    CALL CurlNetClose
    LD DE,0x0080
    LD C,26
    CALL 5
    ; BDOS 16 (Close File) triggers the host three-way SHA-256 verification gate!
    LD DE,InstStageFcb
    LD C,16
    CALL 5
    XOR A
    RET
InstDlCloseNetAbort:
    CALL CurlNetClose
InstDlAbort:
    LD DE,0x0080
    LD C,26
    CALL 5
    ; Closing with incomplete receipt triggers host rollback of arm-time sectors.
    LD DE,InstStageFcb
    LD C,16
    CALL 5
    ; Reset disk system so CP/M ALV matches the restored physical disk.
    LD C,13
    CALL 5
InstDlFailNoClose:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD A,1
    OR A
    RET

; ---------------------------------------------------------------------------
; UpdateDecodeStaged: open <STEM>.UPD (if absent -> A=2 host verification
; failed!), stream-decode <STEM>.NEW and optional <STEM>.HL$, and erase .UPD.
; Returns A=0 OK, A=1 bad package, A=2 verification failed (file absent).
; ---------------------------------------------------------------------------
UpdateDecodeStaged:
    XOR A
    LD (InstHasHelp),A
    LD (InstNewCreated),A
    LD (InstHlpCreated),A
    LD HL,InstStageFcb
    LD DE,InstExtUpd
    CALL InstBuildFcb
    LD DE,InstStageFcb
    LD C,15
    CALL 5
    CP 0xFF
    JR NZ,InstDecOpened
    ; Host verification gate rejected and rolled back <STEM>.UPD!
    LD C,13
    CALL 5
    LD A,2
    OR A
    RET
InstDecOpened:
    LD A,128
    LD (InstReadPos),A
    XOR A
    LD (InstReadEof),A
    ; Line 1: "HCPKG 1"
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstHdrText
    LD C,7
    CALL InstMatchLineExact
    JP NZ,InstDecFail
    ; Line 2: "NAME <InstName>"
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstNamePrefix
    LD C,5
    LD DE,InstName
    LD A,(InstNameLen)
    CALL InstMatchPrefixToken
    JP NZ,InstDecFail
    ; Line 3: "VERSION <InstVersion>"
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstVerPrefix
    LD C,8
    LD DE,InstVersion
    LD A,(InstVersionLen)
    CALL InstMatchPrefixToken
    JP NZ,InstDecFail
    ; Line 4: "TARGET extended-cpm22"
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstTargetText
    LD C,21
    CALL InstMatchLineExact
    JP NZ,InstDecFail
    ; Block 1: FILE <InstName> <size> <64-hex-sha>
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstLineBuf
    LD A,(InstLineLen)
    LD B,A
    LD DE,InstName
    CALL update_package_file
    OR A
    JP NZ,InstDecFail
    ; Save the 64-byte .COM SHA-256 for PKG.DB.
    LD HL,(update_package_file_sha_pointer)
    LD DE,InstComSha
    LD BC,64
    LDIR
    ; Create <STEM>.NEW and stream-decode binary DATA lines (0x00 padded).
    LD HL,InstOutFcb
    LD DE,InstExtNew
    CALL InstBuildFcb
    LD DE,InstOutFcb
    LD C,19
    CALL 5
    LD HL,InstOutFcb
    LD DE,InstExtNew
    CALL InstBuildFcb
    LD DE,InstOutFcb
    LD C,22
    CALL 5
    CP 0xFF
    JP Z,InstDecFail
    LD A,1
    LD (InstNewCreated),A
    LD HL,(update_package_file_size)
    LD (InstExpectBytes),HL
    XOR A
    LD (InstPadByte),A
    CALL InstDecodeFileBody
    OR A
    JP NZ,InstDecFail
    ; Block 2: FILE HELP.TXT <size> <64-hex-sha>
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstLineBuf
    LD A,(InstLineLen)
    LD B,A
    LD DE,InstHelpFileName
    CALL update_package_file
    OR A
    JP NZ,InstDecFail
    LD HL,(update_package_file_size)
    LD (InstExpectBytes),HL
    LD A,H
    OR L
    JR Z,InstDecEmptyHelp
    ; Create <STEM>.HL$ and stream-decode help text (0x1A padded).
    LD HL,InstOutFcb
    LD DE,InstExtHlpTmp
    CALL InstBuildFcb
    LD DE,InstOutFcb
    LD C,19
    CALL 5
    LD HL,InstOutFcb
    LD DE,InstExtHlpTmp
    CALL InstBuildFcb
    LD DE,InstOutFcb
    LD C,22
    CALL 5
    CP 0xFF
    JP Z,InstDecFail
    LD A,1
    LD (InstHlpCreated),A
    LD A,0x1A
    LD (InstPadByte),A
    CALL InstDecodeFileBody
    OR A
    JP NZ,InstDecFail
    LD A,1
    LD (InstHasHelp),A
    JR InstDecEndLine
InstDecEmptyHelp:
    ; Expect "ENDFILE" immediately for 0-byte HELP.TXT.
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstEndFileText
    LD C,7
    CALL InstMatchLineExact
    JP NZ,InstDecFail
InstDecEndLine:
    ; Expect "END" line.
    CALL InstReadLine
    JP NZ,InstDecFail
    LD HL,InstEndText
    LD C,3
    CALL InstMatchLineExact
    JP NZ,InstDecFail
    ; Close and erase <STEM>.UPD.
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,16
    CALL 5
    LD HL,InstStageFcb
    LD DE,InstExtUpd
    CALL InstBuildFcb
    LD DE,InstStageFcb
    LD C,19
    CALL 5
    XOR A
    RET
InstDecFail:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,16
    CALL 5
    LD HL,InstStageFcb
    LD DE,InstExtUpd
    CALL InstBuildFcb
    LD DE,InstStageFcb
    LD C,19
    CALL 5
    LD A,(InstNewCreated)
    OR A
    JR Z,InstDecCleanHlp
    LD HL,InstTempFcb
    LD DE,InstExtNew
    CALL InstBuildFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
InstDecCleanHlp:
    LD A,(InstHlpCreated)
    OR A
    JR Z,InstDecFailRet
    LD HL,InstTempFcb
    LD DE,InstExtHlpTmp
    CALL InstBuildFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
InstDecFailRet:
    LD A,1
    OR A
    RET

; Decode DATA lines until ENDFILE into already-open InstOutFcb, verifying
; total bytes == InstExpectBytes, then flush with InstPadByte and close.
InstDecodeFileBody:
    XOR A
    LD (InstOutPos),A
    LD HL,0
    LD (InstActualBytes),HL
InstDecBodyLoop:
    CALL InstReadLine
    JP NZ,InstDecBodyFail
    LD A,(InstLineLen)
    CP 7
    JR NZ,InstDecNotEndFile
    LD HL,InstEndFileText
    LD C,7
    CALL InstMatchLineExact
    JR Z,InstDecBodyEnd
InstDecNotEndFile:
    LD A,(InstLineLen)
    CP 7
    JP C,InstDecBodyFail
    ; Check "DATA " prefix.
    LD HL,InstLineBuf
    LD DE,InstDataPrefix
    LD B,5
InstDecDataPre:
    LD A,(DE)
    CP (HL)
    JP NZ,InstDecBodyFail
    INC DE
    INC HL
    DJNZ InstDecDataPre
    LD A,(InstLineLen)
    SUB 5
    LD B,A
    RRCA
    LD (InstChunkLen),A
    LD DE,InstHexBuf
    LD C,32
    CALL update_package_hex
    OR A
    JP NZ,InstDecBodyFail
    ; Write InstChunkLen bytes from InstHexBuf into InstOutRecBuf / BDOS 21.
    LD HL,InstHexBuf
    LD A,(InstChunkLen)
    LD B,A
InstDecEmitLoop:
    PUSH BC
    PUSH HL
    LD A,(HL)
    LD E,A
    LD A,(InstOutPos)
    LD L,A
    LD H,0
    LD BC,InstOutRecBuf
    ADD HL,BC
    LD (HL),E
    INC A
    LD (InstOutPos),A
    LD HL,(InstActualBytes)
    INC HL
    LD (InstActualBytes),HL
    CP 128
    JR NZ,InstDecEmitNext
    LD DE,InstOutRecBuf
    LD C,26
    CALL 5
    LD DE,InstOutFcb
    LD C,21
    CALL 5
    OR A
    JR NZ,InstDecEmitErr
    XOR A
    LD (InstOutPos),A
InstDecEmitNext:
    POP HL
    POP BC
    INC HL
    DJNZ InstDecEmitLoop
    JP InstDecBodyLoop
InstDecEmitErr:
    POP HL
    POP BC
    JP InstDecBodyFail
InstDecBodyEnd:
    ; Verify exact byte count.
    LD HL,(InstActualBytes)
    LD DE,(InstExpectBytes)
    OR A
    SBC HL,DE
    JR NZ,InstDecBodyFail
    ; Flush partial final record with InstPadByte.
    LD A,(InstOutPos)
    OR A
    JR Z,InstDecBodyClose
    LD L,A
    LD H,0
    LD BC,InstOutRecBuf
    ADD HL,BC
    LD A,(InstOutPos)
    LD C,A
    LD A,128
    SUB C
    LD B,A
    LD A,(InstPadByte)
InstDecPadLoop:
    LD (HL),A
    INC HL
    DJNZ InstDecPadLoop
    LD DE,InstOutRecBuf
    LD C,26
    CALL 5
    LD DE,InstOutFcb
    LD C,21
    CALL 5
    OR A
    JR NZ,InstDecBodyFail
InstDecBodyClose:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstOutFcb
    LD C,16
    CALL 5
    CP 0xFF
    JR Z,InstDecBodyFail
    XOR A
    RET
InstDecBodyFail:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstOutFcb
    LD C,16
    CALL 5
    LD A,1
    OR A
    RET

; Read one CRLF-terminated line (<= 128 chars) from InstStageFcb into
; InstLineBuf; stores length in InstLineLen. A=0 OK, A=1 EOF/error.
InstReadLine:
    LD HL,InstLineBuf
    LD B,0
InstRlLoop:
    PUSH HL
    PUSH BC
    CALL InstNextByte
    POP BC
    POP HL
    JR C,InstRlFail
    CP 13
    JR Z,InstRlCr
    CP 10
    JR Z,InstRlFail
    LD (HL),A
    INC HL
    INC B
    LD A,B
    CP 129
    JR NC,InstRlFail
    JR InstRlLoop
InstRlCr:
    PUSH BC
    CALL InstNextByte
    POP BC
    JR C,InstRlFail
    CP 10
    JR NZ,InstRlFail
    LD A,B
    LD (InstLineLen),A
    XOR A
    RET
InstRlFail:
    LD A,1
    OR A
    RET

; Read next byte from InstStageFcb into A; Carry=1 on EOF/error.
InstNextByte:
    LD A,(InstReadPos)
    CP 128
    JR C,InstNbTake
    LD A,(InstReadEof)
    OR A
    JR NZ,InstNbEof
    LD DE,InstStageRecBuf
    LD C,26
    CALL 5
    LD DE,InstStageFcb
    LD C,20
    CALL 5
    OR A
    JR Z,InstNbLoaded
    LD A,1
    LD (InstReadEof),A
InstNbEof:
    SCF
    RET
InstNbLoaded:
    XOR A
    LD (InstReadPos),A
InstNbTake:
    LD L,A
    LD H,0
    LD DE,InstStageRecBuf
    ADD HL,DE
    INC A
    LD (InstReadPos),A
    LD A,(HL)
    OR A
    RET

; ---------------------------------------------------------------------------
; UpdateCommitInstall: replace target keeping old as .BAK and update PKG.DB,
; or stage UPDATE.NEW + UPDATE.PND for self-swap on next start.
; Returns A=0 OK, A=1 error.
; ---------------------------------------------------------------------------
UpdateCommitInstall:
    ; Check if InstName == "UPDATE.COM".
    LD A,(InstNameLen)
    CP 10
    JP NZ,InstCommitNormal
    LD HL,InstName
    LD DE,InstSelfComStr
    LD B,10
InstSelfCmp:
    LD A,(DE)
    CP (HL)
    JP NZ,InstCommitNormal
    INC DE
    INC HL
    DJNZ InstSelfCmp
    ; Self-update: UPDATE.NEW is already written; never overwrite running UPDATE.COM!
    CALL InstInstallHelpIfPresent
    ; Write UPDATE.PND with "UPDATE.COM <InstVersion> <InstComSha>\r\n".
    LD HL,InstSelfPndName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    LD HL,InstSelfPndName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,22
    CALL 5
    CP 0xFF
    JP Z,InstCommitFail
    ; Fill InstOutRecBuf with 0x1A first.
    LD HL,InstOutRecBuf
    LD B,128
    LD A,0x1A
InstPndFill:
    LD (HL),A
    INC HL
    DJNZ InstPndFill
    LD DE,InstOutRecBuf
    LD HL,InstSelfComStr
    LD BC,10
    LDIR
    LD A,' '
    LD (DE),A
    INC DE
    LD HL,InstVersion
    LD A,(InstVersionLen)
    LD C,A
    LD B,0
    LDIR
    LD A,' '
    LD (DE),A
    INC DE
    LD HL,InstComSha
    LD BC,64
    LDIR
    LD A,13
    LD (DE),A
    INC DE
    LD A,10
    LD (DE),A
    LD DE,InstOutRecBuf
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,21
    CALL 5
    PUSH AF
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,16
    CALL 5
    POP AF
    OR A
    JP NZ,InstCommitFail
    LD DE,InstStagedSelfText
    CALL UpdatePrint
    XOR A
    RET

InstCommitNormal:
    ; Check if <STEM>.COM currently exists; if so, replace <STEM>.BAK with it.
    LD DE,UpdatePkgScratch
    LD C,26
    CALL 5
    LD HL,InstTempFcb
    LD DE,InstExtCom
    CALL InstBuildFcb
    LD DE,InstTempFcb
    LD C,17
    CALL 5
    PUSH AF
    LD DE,0x0080
    LD C,26
    CALL 5
    POP AF
    CP 0xFF
    JR Z,InstCommitRenameNew
    ; Erase old <STEM>.BAK if present.
    LD HL,InstTempFcb
    LD DE,InstExtBak
    CALL InstBuildFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    ; Rename <STEM>.COM -> <STEM>.BAK.
    LD DE,InstExtCom
    LD BC,InstExtBak
    CALL InstRenameStemExts
    OR A
    JP NZ,InstCommitFail
InstCommitRenameNew:
    ; Rename <STEM>.NEW -> <STEM>.COM.
    LD DE,InstExtNew
    LD BC,InstExtCom
    CALL InstRenameStemExts
    OR A
    JP NZ,InstCommitFail
    ; Install optional help file (<STEM>.HL$ -> <STEM>.HLP).
    CALL InstInstallHelpIfPresent
    ; Update PKG.DB with (InstName, InstVersion, InstComSha) in ascending order.
    CALL UpdateUpsertPkgDb
    OR A
    JP NZ,InstCommitFail
    ; Print "UPDATED <NAME> <VERSION>\r\n".
    LD DE,InstUpdatedPrefix
    CALL UpdatePrint
    LD HL,InstName
    LD A,(InstNameLen)
    CALL UpdatePrintField
    LD E,' '
    LD C,2
    CALL 5
    LD HL,InstVersion
    LD A,(InstVersionLen)
    CALL UpdatePrintField
    LD DE,UpdateNewline
    CALL UpdatePrint
    XOR A
    RET
InstCommitFail:
    LD A,1
    OR A
    RET

InstInstallHelpIfPresent:
    LD A,(InstHasHelp)
    OR A
    RET Z
    LD HL,InstTempFcb
    LD DE,InstExtHlp
    CALL InstBuildFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    LD DE,InstExtHlpTmp
    LD BC,InstExtHlp
    JP InstRenameStemExts

; ---------------------------------------------------------------------------
; UpdateUpsertPkgDb: rebuild PKG.DB in InstNewPkgBuf inserting or replacing
; (InstName, InstVersion, InstComSha) in strict ordinal ascending name order,
; write to PKG.TMP (0x1A-padded), replace PKG.DB, and reload UpdateLoadPkgDb.
; Returns A=0 OK, A=1 error.
; ---------------------------------------------------------------------------
UpdateUpsertPkgDb:
    ; Start output with "PKGDB 1\r\n" (9 bytes).
    LD HL,pkgdb_header_text
    LD DE,InstNewPkgBuf
    LD BC,9
    LDIR
    LD (InstDbOutPtr),DE
    LD HL,9
    LD (InstDbOutLen),HL
    XOR A
    LD (InstDbInserted),A
    ; Walk existing validated rows in UpdatePkgBuffer starting at (pkgdb_start).
    LD HL,(pkgdb_start)
    LD (InstDbInPtr),HL
    LD BC,(pkgdb_start_count)
    LD (InstDbInRem),BC
InstDbLoop:
    LD BC,(InstDbInRem)
    LD A,B
    OR C
    JP Z,InstDbAfterLoop
    ; Find end of current row (LF).
    LD HL,(InstDbInPtr)
    LD (InstDbRowPtr),HL
    LD E,0
InstDbFindLf:
    LD A,(HL)
    INC HL
    DEC BC
    INC E
    CP 10
    JR NZ,InstDbFindLf
    LD (InstDbInPtr),HL
    LD (InstDbInRem),BC
    LD A,E
    LD (InstDbRowLen),A
    ; Find first space in row to get existing row's name length.
    LD HL,(InstDbRowPtr)
    LD B,0
InstDbFindSp:
    LD A,(HL)
    CP ' '
    JR Z,InstDbGotName
    INC HL
    INC B
    JR InstDbFindSp
InstDbGotName:
    ; Compare existing row name (InstDbRowPtr, len B) vs InstName (len InstNameLen).
    LD HL,(InstDbRowPtr)
    LD DE,InstName
    LD A,(InstNameLen)
    LD C,A
    CALL InstOrdinalCompare
    ; A=0 equal, A=1 existing < target, A=2 existing > target.
    CP 1
    JR Z,InstDbCopyExisting
    OR A
    JR Z,InstDbReplaceRow
    ; existing > target: emit target row first if not yet emitted.
    LD A,(InstDbInserted)
    OR A
    JR NZ,InstDbCopyExisting
    CALL InstDbEmitTarget
    OR A
    JP NZ,InstDbFail
    LD A,1
    LD (InstDbInserted),A
InstDbCopyExisting:
    LD HL,(InstDbRowPtr)
    LD A,(InstDbRowLen)
    LD C,A
    LD B,0
    CALL InstDbAppend
    OR A
    JP NZ,InstDbFail
    JP InstDbLoop
InstDbReplaceRow:
    LD A,(InstDbInserted)
    OR A
    JR NZ,InstDbLoop
    CALL InstDbEmitTarget
    OR A
    JP NZ,InstDbFail
    LD A,1
    LD (InstDbInserted),A
    JP InstDbLoop
InstDbAfterLoop:
    LD A,(InstDbInserted)
    OR A
    JR NZ,InstDbWriteDisk
    CALL InstDbEmitTarget
    OR A
    JP NZ,InstDbFail
InstDbWriteDisk:
    ; Write InstNewPkgBuf (InstDbOutLen bytes) to PKG.TMP, 0x1A-padded.
    LD HL,InstPkgTmpName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    LD HL,InstPkgTmpName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,22
    CALL 5
    CP 0xFF
    JP Z,InstDbFail
    LD HL,InstNewPkgBuf
    LD (InstDbWritePtr),HL
    LD BC,(InstDbOutLen)
    LD (InstDbWriteRem),BC
InstDbWriteRec:
    LD BC,(InstDbWriteRem)
    LD A,B
    OR C
    JR Z,InstDbCloseTmp
    ; Fill InstOutRecBuf with 0x1A.
    LD HL,InstOutRecBuf
    LD D,128
    LD A,0x1A
InstDbPadTmp:
    LD (HL),A
    INC HL
    DEC D
    JR NZ,InstDbPadTmp
    ; Copy min(128, BC) bytes.
    LD A,B
    OR A
    JR NZ,InstDbFullRec
    LD A,C
    CP 128
    JR C,InstDbPartRec
InstDbFullRec:
    LD A,128
InstDbPartRec:
    LD C,A
    LD B,0
    PUSH BC
    LD HL,(InstDbWritePtr)
    LD DE,InstOutRecBuf
    LDIR
    LD (InstDbWritePtr),HL
    POP DE
    LD HL,(InstDbWriteRem)
    OR A
    SBC HL,DE
    LD (InstDbWriteRem),HL
    LD DE,InstOutRecBuf
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,21
    CALL 5
    OR A
    JR NZ,InstDbWriteAbort
    JR InstDbWriteRec
InstDbCloseTmp:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,16
    CALL 5
    CP 0xFF
    JP Z,InstDbFail
    ; Erase old PKG.DB and rename PKG.TMP -> PKG.DB.
    LD HL,UpdatePkgName
    CALL InstInitTempFcb
    LD DE,InstTempFcb
    LD C,19
    CALL 5
    LD HL,InstPkgTmpName
    LD DE,UpdatePkgName
    CALL InstRenameFcbNames
    OR A
    JP NZ,InstDbFail
    ; Reload PKG.DB into UpdatePkgBuffer so subsequent installs see it.
    JP UpdateLoadPkgDb
InstDbWriteAbort:
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,InstTempFcb
    LD C,16
    CALL 5
InstDbFail:
    LD A,1
    OR A
    RET

InstDbEmitTarget:
    LD HL,InstName
    LD A,(InstNameLen)
    LD C,A
    LD B,0
    CALL InstDbAppend
    RET NZ
    LD HL,InstSpaceByte
    LD BC,1
    CALL InstDbAppend
    RET NZ
    LD HL,InstVersion
    LD A,(InstVersionLen)
    LD C,A
    LD B,0
    CALL InstDbAppend
    RET NZ
    LD HL,InstSpaceByte
    LD BC,1
    CALL InstDbAppend
    RET NZ
    LD HL,InstComSha
    LD BC,64
    CALL InstDbAppend
    RET NZ
    LD HL,InstCrlfBytes
    LD BC,2
    JP InstDbAppend

; Append BC bytes at HL into InstNewPkgBuf (max 4096 bytes). A=0 OK, A=1 full.
InstDbAppend:
    PUSH HL
    LD HL,(InstDbOutLen)
    ADD HL,BC
    LD A,H
    CP 16
    JR C,InstDbAppOk
    JR NZ,InstDbAppFull
    LD A,L
    OR A
    JR NZ,InstDbAppFull
InstDbAppOk:
    LD (InstDbOutLen),HL
    POP HL
    LD DE,(InstDbOutPtr)
    LDIR
    LD (InstDbOutPtr),DE
    XOR A
    RET
InstDbAppFull:
    POP HL
    LD A,1
    OR A
    RET

; Ordinal compare string1 (HL, len B) vs string2 (DE, len C).
; Returns A=0 equal, A=1 str1 < str2, A=2 str1 > str2.
InstOrdinalCompare:
    LD A,B
    OR A
    JR Z,InstOrdCheckC
    LD A,C
    OR A
    JR Z,InstOrdGt
    LD A,(DE)
    CP (HL)
    JR Z,InstOrdNext
    JR C,InstOrdGt      ; (DE) < (HL) => str1 > str2
    LD A,1              ; (HL) < (DE) => str1 < str2
    RET
InstOrdNext:
    INC HL
    INC DE
    DEC B
    DEC C
    JR InstOrdinalCompare
InstOrdCheckC:
    LD A,C
    OR A
    RET Z
    LD A,1
    RET
InstOrdGt:
    LD A,2
    RET

; ---------------------------------------------------------------------------
; FCB and line matching helpers
; ---------------------------------------------------------------------------

; Build 36-byte FCB at HL using InstStem (8 bytes) and 3-byte ext at DE.
InstBuildFcb:
    PUSH HL
    PUSH DE
    LD (HL),0
    LD D,H
    LD E,L
    INC DE
    LD BC,35
    LDIR
    POP DE
    POP HL
    INC HL
    PUSH DE
    EX DE,HL
    LD HL,InstStem
    LD BC,8
    LDIR
    POP HL
    LD BC,3
    LDIR
    RET

; Build 36-byte InstTempFcb from 11-byte FCB name at HL.
InstInitTempFcb:
    PUSH HL
    LD HL,InstTempFcb
    LD (HL),0
    LD DE,InstTempFcb + 1
    LD BC,35
    LDIR
    POP HL
    LD DE,InstTempFcb + 1
    LD BC,11
    LDIR
    RET

; Rename <InstStem>.<ext at DE> -> <InstStem>.<ext at BC> via BDOS 23.
InstRenameStemExts:
    PUSH BC
    PUSH DE
    LD HL,InstRenFcb
    LD (HL),0
    LD DE,InstRenFcb + 1
    LD BC,35
    LDIR
    LD HL,InstStem
    LD DE,InstRenFcb + 1
    LD BC,8
    LDIR
    POP HL              ; source ext
    LD DE,InstRenFcb + 9
    LD BC,3
    LDIR
    LD HL,InstStem
    LD DE,InstRenFcb + 17
    LD BC,8
    LDIR
    POP HL              ; dest ext
    LD DE,InstRenFcb + 25
    LD BC,3
    LDIR
    LD DE,InstRenFcb
    LD C,23
    CALL 5
    CP 0xFF
    JR Z,InstRenFail
    XOR A
    RET
InstRenFail:
    LD A,1
    OR A
    RET

; Rename 11-byte FCB name at HL -> 11-byte FCB name at DE via BDOS 23.
InstRenameFcbNames:
    PUSH DE
    PUSH HL
    LD HL,InstRenFcb
    LD (HL),0
    LD DE,InstRenFcb + 1
    LD BC,35
    LDIR
    POP HL
    LD DE,InstRenFcb + 1
    LD BC,11
    LDIR
    POP HL
    LD DE,InstRenFcb + 17
    LD BC,11
    LDIR
    LD DE,InstRenFcb
    LD C,23
    CALL 5
    CP 0xFF
    JR Z,InstRenFail
    XOR A
    RET

; Match InstLineBuf exactly against C bytes at HL. A=0 match, A=1 mismatch.
InstMatchLineExact:
    LD A,(InstLineLen)
    CP C
    JR NZ,InstMatchNo
    LD DE,InstLineBuf
    LD B,C
InstMatchExLoop:
    LD A,(DE)
    CP (HL)
    JR NZ,InstMatchNo
    INC DE
    INC HL
    DJNZ InstMatchExLoop
    XOR A
    RET
InstMatchNo:
    LD A,1
    OR A
    RET

; Match InstLineBuf == prefix (HL, len C) + token (DE, len A).
InstMatchPrefixToken:
    PUSH AF
    ADD A,C
    LD B,A
    LD A,(InstLineLen)
    CP B
    JR NZ,InstMatchPtPopNo
    PUSH DE
    LD DE,InstLineBuf
    LD B,C
InstMatchPtPre:
    LD A,(DE)
    CP (HL)
    JR NZ,InstMatchPtPop2No
    INC DE
    INC HL
    DJNZ InstMatchPtPre
    POP HL              ; token ptr
    POP AF              ; token len
    LD B,A
InstMatchPtTok:
    LD A,(DE)
    CP (HL)
    JR NZ,InstMatchNo
    INC DE
    INC HL
    DJNZ InstMatchPtTok
    XOR A
    RET
InstMatchPtPop2No:
    POP DE
InstMatchPtPopNo:
    POP AF
    LD A,1
    OR A
    RET

; ---------------------------------------------------------------------------
; Static strings and compact workspace (all large buffers are EQU after stack)
; ---------------------------------------------------------------------------
InstHdrText:        DB "HCPKG 1"
InstNamePrefix:     DB "NAME "
InstVerPrefix:      DB "VERSION "
InstTargetText:     DB "TARGET extended-cpm22"
InstDataPrefix:     DB "DATA "
InstEndFileText:    DB "ENDFILE"
InstEndText:        DB "END"
InstHelpFileName:   DB "HELP.TXT",0
InstSelfComStr:     DB "UPDATE.COM"
InstSelfComName:    DB "UPDATE  COM"
InstSelfNewName:    DB "UPDATE  NEW"
InstSelfBakName:    DB "UPDATE  BAK"
InstSelfPndName:    DB "UPDATE  PND"
InstPkgTmpName:     DB "PKG     TMP"
InstExtUpd:         DB "UPD"
InstExtNew:         DB "NEW"
InstExtCom:         DB "COM"
InstExtBak:         DB "BAK"
InstExtHlp:         DB "HLP"
InstExtHlpTmp:      DB "HL$"
InstSpaceByte:      DB ' '
InstCrlfBytes:      DB 13,10
InstUpdatedPrefix:  DB "UPDATED $"
InstStagedSelfText: DB "STAGED UPDATE.COM (SWAP ON NEXT START).",13,10,'$'
InstSwappedText:    DB "UPDATE: SWAPPED UPDATE.COM.",13,10,'$'
InstDiskFullText:   DB "UPDATE: DISK FULL.",13,10,'$'
InstReadOnlyText:   DB "UPDATE: DISK READ ONLY.",13,10,'$'
InstVerifyFailText: DB "UPDATE: VERIFICATION FAILED.",13,10,'$'
InstBadPkgText:     DB "UPDATE: BAD PACKAGE.",13,10,'$'
InstUnknownPkgText: DB "UPDATE: UNKNOWN PACKAGE.",13,10,'$'

InstCurDrive:       DB 0
InstNameLen:        DB 0
InstName:           DS 13
InstStem:           DS 8
InstVersionLen:     DB 0
InstVersion:        DS 33
InstPathLen:        DB 0
InstPath:           DS 16
InstSizePtr:        DW 0
InstSizeLen:        DB 0
InstSizeLo:         DW 0
InstSizeHi:         DB 0
InstTmpLo:          DW 0
InstTmpHi:          DB 0
InstPkgRecs:        DW 0
InstBsh:            DB 0
InstBlm:            DB 0
InstDsm:            DW 0
InstDrm:            DW 0
InstNeededBlocks:   DW 0
InstFreeDirs:       DW 0
InstSlashPtr:       DW 0
InstUrl:            DS 128
InstRecPos:         DB 0
InstReadPos:        DB 0
InstReadEof:        DB 0
InstLineLen:        DB 0
InstOutPos:         DB 0
InstPadByte:        DB 0
InstChunkLen:       DB 0
InstExpectBytes:    DW 0
InstActualBytes:    DW 0
InstHasHelp:        DB 0
InstNewCreated:     DB 0
InstHlpCreated:     DB 0
InstComSha:         DS 64
InstDbOutPtr:       DW 0
InstDbOutLen:       DW 0
InstDbInserted:     DB 0
InstDbInPtr:        DW 0
InstDbInRem:        DW 0
InstDbRowPtr:       DW 0
InstDbRowLen:       DB 0
InstDbWritePtr:     DW 0
InstDbWriteRem:     DW 0
InstStageFcb:       DS 36
InstOutFcb:         DS 36
InstTempFcb:        DS 36
InstRenFcb:         DS 36
