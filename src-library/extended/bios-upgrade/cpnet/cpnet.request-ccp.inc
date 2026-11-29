; ===========================================================================
; cpnet.request-ccp.inc -- reload the CCP at warm boot
;
; What it is:  every warm boot reloads the CCP, which programs may overwrite,
;              from the file A:CCP.SPR in user 0. The file is read through
;              the requester's own BDOS, so it comes from the server when A:
;              is mapped to one. It is read into the TPA at 0100H, checked
;              against the CCP size recorded at cold install and the CCP's
;              header ("HCCP", version 1), and relocated to the CCP address.
;              A refusal leaves the CCP area untouched.
; Builds:      included by cpnet.requester.asm (NDOS.SPR, built by
;              tools/CpNetSprBuilder); uses SprReadFile (cpnet.sprread.inc)
;              and SprValidate/SprCopy (cpnet.sprload.inc)
; Runs on:     extended HC2000 on CP/M 2.2 with the requester installed; no
;              ORG of its own (part of the relocatable NDOS image)
; Interface:   CpNetReloadCcp, CpNetRelocateCcp: A=0 success, nonzero refusal.
;              BDOS calls through 0005H: 32 set user, 26 set DMA, and in
;              SprReadFile 15 open, 20 read sequential, 16 close.
;              Uses the default FCB (005CH), 0080H and the TPA from 0100H.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.request-ccp.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; ---------------------------------------------------------------------------
; CpNetReloadCcp -- called by CpNetWarmBoot.
; Reload A:CCP.SPR as user 0 into transient RAM. The caller is already on a
; resident stack and no transient program may continue after this call.
; Restore the original user and the warm-boot DMA default on every file path.
CpNetReloadCcp:
; Capacity = CCP address - 0100H: the whole TPA below the CCP may hold the
; file. Zero or less is refused.
    LD HL,(CpNetCcpAddress)
    LD DE,0x0100
    OR A
    SBC HL,DE
    JP C,SprInvalid
    JP Z,SprInvalid
    LD (CpNetReloadCapacity),HL
; Save the user code, switch to user 0 and DMA 0080H (BDOS 32, 26), and put
; the FCB for A:CCP.SPR in the default FCB at 005CH.
    LD A,(CpNetCurrentUser)
    LD (CpNetReloadUser),A
    LD C,32
    LD E,0
    CALL 5
    LD DE,0x0080
    LD C,26
    CALL 5
    LD HL,CpNetReloadFcbTemplate
    LD DE,0x005C
    LD BC,36
    LDIR
; The reader fetches one record past the capacity to catch an oversized file,
; into its overflow pointer. Point that at 0080H, which lies below
; CpNetResidentBase as a remote read requires; the reader's own scratch is
; inside the resident image.
    LD HL,0x0080
    LD (ReadOverflowPointer),HL
; Read A:CCP.SPR into 0100H; HL = bytes read, rounded to whole records.
    LD DE,0x005C
    LD HL,0x0100
    LD BC,(CpNetReloadCapacity)
    CALL SprReadFile
    LD (CpNetReloadResult),A
    LD (CpNetReloadLength),HL
; Restore the user code on every path, then relocate if the read succeeded.
    LD A,(CpNetReloadUser)
    LD E,A
    LD C,32
    CALL 5
    LD A,(CpNetReloadResult)
    OR A
    RET NZ
    LD HL,0x0100
    LD BC,(CpNetReloadLength)
    JP CpNetRelocateCcp
; Reload scratch: capacity, bytes read, saved user code, read result.
CpNetReloadCapacity: DW 0
CpNetReloadLength: DW 0
CpNetReloadUser: DB 0
CpNetReloadResult: DB 0
; FCB template for A:CCP.SPR: drive 1 (A:), name and type, then 24 zero bytes
; (36 bytes in all).
CpNetReloadFcbTemplate:
    DB 1,"CCP     SPR"
    DEFS 24,0

; ---------------------------------------------------------------------------
; CpNetRelocateCcp -- second half of the reload.
; Validate and relocate the independently authored CCP from a complete SPR
; in transient RAM. HL=file, BC=available bytes; the resident cold record
; supplies the only permitted destination and image length. Refusal leaves
; the existing CCP allocation untouched.
CpNetRelocateCcp:
    LD DE,(CpNetCcpAddress)
    CALL SprValidate
    OR A
    RET NZ
; The image must be exactly as long as the one installed at cold boot.
    LD HL,(SprLength)
    LD DE,(CpNetCcpLength)
    OR A
    SBC HL,DE
    JP NZ,SprInvalid
; Image header (image = file + 100H): JP entry, "HCCP", version 1, then eight
; zero bytes.
    LD HL,(SprSource)
    LD DE,0x0100
    ADD HL,DE
    PUSH HL
    POP IX
    LD A,(IX+0)
    CP 0xC3
    JP NZ,SprInvalid
    LD A,(IX+3)
    CP 'H'
    JP NZ,SprInvalid
    LD A,(IX+4)
    CP 'C'
    JP NZ,SprInvalid
    LD A,(IX+5)
    CP 'C'
    JP NZ,SprInvalid
    LD A,(IX+6)
    CP 'P'
    JP NZ,SprInvalid
    LD A,(IX+7)
    CP 1
    JP NZ,SprInvalid
    LD A,(IX+8)
    OR (IX+9)
    OR (IX+10)
    OR (IX+11)
    OR (IX+12)
    OR (IX+13)
    OR (IX+14)
    OR (IX+15)
    JP NZ,SprInvalid
; The relocation bitmap follows the image. Of the first 16 bytes only byte 2,
; the high byte of the JP target, may be relocated: bitmap bytes 20H, 00H.
    LD HL,(SprSource)
    LD DE,0x0100
    ADD HL,DE
    LD DE,(SprLength)
    ADD HL,DE
    LD A,(HL)
    CP 0x20
    JP NZ,SprInvalid
    INC HL
    LD A,(HL)
    OR A
    JP NZ,SprInvalid
; The JP target (offset in the image) must lie past the 16-byte header and
; inside the image.
    LD L,(IX+1)
    LD H,(IX+2)
    LD A,H
    OR A
    JR NZ,CpNetCcpTargetUpper
    LD A,L
    CP 0x10
    JP C,SprInvalid
CpNetCcpTargetUpper:
    LD DE,(SprLength)
    OR A
    SBC HL,DE
    JP NC,SprInvalid
; Relocate into CpNetCcpAddress, which SprValidate took as the destination.
    JP SprCopy
