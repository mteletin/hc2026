; ===========================================================================
; cpnet.request-fallback.inc -- BDOS dispatcher and local pass-through
;
; What it is:  the requester's BDOS entry. It decodes the function number in
;              C and sends each disk or file function to the routine that
;              decides between local and remote; everything else goes
;              untouched to the local BDOS captured at install. It also keeps
;              the requester's own copy of the current drive, user and DMA
;              address, because a remote drive is never selected in the local
;              BDOS. The BIOS console/list wrappers live here too.
;              Status: remote drives are read-only and console/list are not
;              redirected; warm boot itself is in cpnet.requester.asm.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetBdosEntry: C = BDOS function, DE = parameter. Results as
;              in CP/M 2.2 (A = L = result, HL for addresses). A remote call
;              that fails returns A = L = FFH and H = an extended error code:
;              02H read-only disk, 04H bad drive or buffer, 0CH not logged in
;              to that server, or the server's own code.
;              Also CpNetInitSession, CpNetLocalBdos, CpNetCallLocalBdos,
;              CpNetSyncPackedDriveUser, the console/list wrappers, and the
;              state CpNetCurrentDisk/User/Dma. Writes 0004H.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-fallback.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Requester dispatcher and local fallback primitives. Include the hook,
; session, frame, file and disk-routing helpers and define CpNetWarmBoot.
; This is not yet a complete requester: other disk functions, remote
; console/list routing and warm boot remain to be implemented.
;
; ---------------------------------------------------------------------------
; CpNetInitSession -- called once by CpNetInstallHooks, before publication.
; Initialize from the saved local BDOS after hook capture and before vector
; publication. Reset native DMA to 0080 as part of the cold install. A=FF
; refuses an invalid native drive/user; A=0 succeeds. AF, BC, DE, HL clobbered.
CpNetInitSession:
; BDOS 25 (return current disk) and BDOS 32 with E=FFH (get user code), from
; the local BDOS: the requester starts from the native drive and user.
    LD C,25
    CALL CpNetCallLocalBdos
    CP 16
    JP NC,CpNetSessionInvalid
    PUSH AF
    LD C,32
    LD E,0xFF
    CALL CpNetCallLocalBdos
    CP 16
    JR NC,CpNetSessionBadUser
    LD (CpNetCurrentUser),A
    POP AF
    LD (CpNetCurrentDisk),A
; BDOS 26 (set DMA address) to 0080H, the default buffer, both in the
; requester's copy and in the local BDOS.
    LD DE,0x0080
    LD (CpNetCurrentDma),DE
    LD C,26
    CALL CpNetCallLocalBdos
    CALL CpNetSyncPackedDriveUser
    XOR A
    RET
CpNetSessionBadUser:
    POP AF
CpNetSessionInvalid:
    LD A,0xFF
    RET
; CpNetCallLocalBdos -- CALL this to run C in the local BDOS and get its
; results back. HL carries the jump target, so it is lost on the way in
; (no BDOS function takes a parameter in HL).
CpNetCallLocalBdos:
    LD HL,(CpNetOriginalBdos)
    JP (HL)
; ---------------------------------------------------------------------------
; CpNetBdosEntry -- the new BDOS entry: 0005H jumps to CpNetPublishedBdos,
; which jumps here. C = function, DE = parameter. A is overwritten with C;
; each routine returns its own results. It runs on the caller's stack (it
; does not switch stacks), and the first match below wins.
CpNetBdosEntry:
; 0 system reset: the requester's warm boot.
    LD A,C
    OR A
    JP Z,CpNetWarmBoot
; 13 reset disk system, 14 select disk.
    CP 13
    JP Z,CpNetResetDiskSystem
    CP 14
    JP Z,CpNetSelectDisk
; 15 open file, 16 close file.
    CP 15
    JP Z,CpNetFileDispatch
    CP 16
    JP Z,CpNetFileDispatch
; 17 search for first, 18 search for next.
    CP 17
    JP Z,CpNetSearchFirstDispatch
    CP 18
    JP Z,CpNetSearchNextDispatch
; 19 delete file, 20 read sequential, 21 write sequential, 22 make file,
; 23 rename file.
    CP 19
    JP Z,CpNetFileDispatch
    CP 20
    JP Z,CpNetFileDispatch
    CP 21
    JP Z,CpNetFileDispatch
    CP 22
    JP Z,CpNetFileDispatch
    CP 23
    JP Z,CpNetFileDispatch
; 24 return login vector, 25 return current disk, 26 set DMA address,
; 27 get allocation vector address, 28 write-protect disk, 29 get R/O
; vector, 32 get/set user code.
    CP 24
    JP Z,CpNetGetDriveVector
    CP 25
    JP Z,CpNetGetCurrentDisk
    CP 26
    JP Z,CpNetTrackDma
    CP 27
    JP Z,CpNetGetDiskParameters
    CP 28
    JP Z,CpNetWriteProtectDisk
    CP 29
    JP Z,CpNetGetDriveVector
    CP 32
    JP Z,CpNetTrackUser
; 30 set file attributes, 31 get disk parameter block address, 33 read
; random, 34 write random, 35 compute file size, 36 set random record.
    CP 30
    JP Z,CpNetFileDispatch
    CP 31
    JP Z,CpNetGetDiskParameters
    CP 33
    JP Z,CpNetFileDispatch
    CP 34
    JP Z,CpNetFileDispatch
    CP 35
    JP Z,CpNetFileDispatch
    CP 36
    JP Z,CpNetFileDispatch
; 37 reset drive, 39 free drive (an MP/M and CP/NET function), 40 write
; random with zero fill.
    CP 37
    JP Z,CpNetResetDrive
    CP 39
    JP Z,CpNetFreeDrive
    CP 40
    JP Z,CpNetFileDispatch
; CP/NET functions: 64 login, 65 logoff, 68 get network status, 69 get
; configuration table address (SNIOS +6 returns HL straight to the caller).
; 66/67 (send/receive message) and the rest are not handled here.
    CP 64
    JP Z,CpNetLogin
    CP 65
    JP Z,CpNetLogoff
    CP 68
    JR Z,CpNetGetNetworkStatus
    CP 69
    JP Z,SniosBase+0x06
; CpNetLocalBdos -- every other function: jump to the captured local BDOS
; with all registers as the caller left them (HL comes back off the stack),
; so the local BDOS returns straight to the original caller.
CpNetLocalBdos:
    PUSH HL
    LD HL,(CpNetOriginalBdos)
    EX (SP),HL
    RET
; CpNetResetDiskSystem -- BDOS 13. Runs the local reset, then mirrors it in
; the requester's state: drive A: current, DMA 0080H, no search in progress.
; Returns the local BDOS's AF and HL. Logins and mappings are kept.
CpNetResetDiskSystem:
    CALL CpNetLocalBdos
    PUSH AF
    PUSH HL
    XOR A
    LD (CpNetCurrentDisk),A
    LD HL,0x0080
    LD (CpNetCurrentDma),HL
    LD A,2
    LD (CpNetSearchState),A
    CALL CpNetSyncPackedDriveUser
    POP HL
    POP AF
    RET
; CpNetTrackDma -- BDOS 26: remember DE as the DMA address (remote reads and
; searches deliver there), then let the local BDOS set it too.
CpNetTrackDma:
    LD (CpNetCurrentDma),DE
    JR CpNetLocalBdos
; CpNetTrackUser -- BDOS 32. E=FFH only asks, so it goes straight to the local
; BDOS. Any other E becomes the requester's user code (sent with remote calls)
; and goes into 0004H; then the local BDOS sets it too. BC is saved around the
; sync because C must still hold 32 for the local call.
CpNetTrackUser:
    LD A,E
    CP 0xFF
    JR Z,CpNetLocalBdos
    LD (CpNetCurrentUser),A
    PUSH BC
    CALL CpNetSyncPackedDriveUser
    POP BC
    JR CpNetLocalBdos
; CpNetGetCurrentDisk -- BDOS 25, answered from the requester's own state,
; since a selected remote drive is never selected in the local BDOS.
; Returns A = L = drive (0 = A:), H = 0.
CpNetGetCurrentDisk:
    LD A,(CpNetCurrentDisk)
    LD L,A
    LD H,0
    RET
; CpNetSyncPackedDriveUser -- write the CP/M drive/user byte at 0004H: user
; code in the high nibble, current drive in the low nibble. Clobbers AF, B.
CpNetSyncPackedDriveUser:
    LD A,(CpNetCurrentUser)
    RLCA
    RLCA
    RLCA
    RLCA
    AND 0xF0
    LD B,A
    LD A,(CpNetCurrentDisk)
    AND 0x0F
    OR B
    LD (0x0004),A
    RET
; CpNetGetNetworkStatus -- CP/NET BDOS 68: the network status byte from
; SNIOS +3 (which clears its send/receive error bits once read).
; Returns A = L = status, H = 0.
CpNetGetNetworkStatus:
    CALL SniosBase+0x03
    LD L,A
    LD H,0
    RET
; The requester's copy of the session state: current logical drive (0..15),
; user code and DMA address. Remote calls take their drive, user and buffer
; from here, not from the local BDOS.
CpNetCurrentDisk: DB 0
CpNetCurrentUser: DB 0
CpNetCurrentDma: DW 0x0080
; BIOS console and list wrappers, published into the BIOS jump table (CONST,
; CONIN, CONOUT, LIST, LISTST). Each jumps straight to the captured original
; routine with every register intact; they are where console/list
; redirection would go, which is not implemented.
CpNetConsoleStatus:
    PUSH HL
    LD HL,(CpNetOriginalConst)
    EX (SP),HL
    RET
CpNetConsoleIn:
    PUSH HL
    LD HL,(CpNetOriginalConin)
    EX (SP),HL
    RET
CpNetConsoleOut:
    PUSH HL
    LD HL,(CpNetOriginalConout)
    EX (SP),HL
    RET
CpNetList:
    PUSH HL
    LD HL,(CpNetOriginalList)
    EX (SP),HL
    RET
CpNetListStatus:
    PUSH HL
    LD HL,(CpNetOriginalListst)
    EX (SP),HL
    RET
