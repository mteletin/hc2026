; ===========================================================================
; cpnet3.install.asm -- NETINST.COM for CP/M 3: the program NDOS3 rides on
;
; What it is:  the program part of CP/M 3's NETINST.COM. The RSX NDOS3
;              (cpnet3.ndos.asm) is attached to it the way GENCOM attaches
;              one, so by the time this runs DRI's LOADER has put NDOS3 at
;              the top of the RSX chain. NETINST checks that it runs under
;              CP/M 3 on the house BIOS with the CP/NET card, that NDOS3 is
;              there and that no other copy was there before, initialises
;              NDOS3 (BDOS 60) and says where the TPA now ends. When a check
;              fails it marks the new copy for removal, which the next warm
;              start does; NDOS3 is otherwise resident for good.
; Builds:      the program part of NETINST.COM on the CP/M 3 C: image, by
;              tools/CpNetSprBuilder (header page, this program, NDOS3 and its
;              relocation bitmap).
; Runs on:     the extended HC2000 under CP/M 3 (3.0 and 3.9); ORG 0x0100.
; Interface:   CP/M transient, no arguments. BDOS 9 (print), 12 (version), 60
;              (NDOS3's RSX function 0x4E). Ends with a warm start (JP 0).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ORG 0x0100
NetInst3:
    LD SP,NetInst3StackTop
    LD C,12
    CALL 5
    LD A,L
    CP 0x30
    LD DE,NetInst3NotCpm3
    JP C,NetInst3Say
; NDOS3 is the newest module: (0006) points to its start, at page:06.
    LD A,(7)
    LD (NetInst3Page),A
    LD H,A
    CALL NetInst3IsNdos3
    LD DE,NetInst3NotLoaded
    JP NZ,NetInst3Say
; An older NDOS3 further down the chain: this copy goes again.
    LD A,(NetInst3Page)
NetInst3Older:
    LD H,A
    LD L,0x18
    LD A,(HL)               ; the LOADER (flag 0xFF) ends the chain
    INC A
    JR Z,NetInst3Alone
    LD L,0x0B
    LD A,(HL)               ; the next module's page
    LD H,A
    PUSH AF
    CALL NetInst3IsNdos3
    POP BC
    LD A,B
    JR NZ,NetInst3Older
    LD DE,NetInst3Already
    JR NetInst3Refuse
NetInst3Alone:
; The house CP/M 3 BIOS, its record mover after the signature.
    LD HL,0xD363
    LD DE,NetInst3Signature
    LD B,14
NetInst3Bios:
    LD A,(DE)
    CP (HL)
    JR NZ,NetInst3NoBios
    INC HL
    INC DE
    DJNZ NetInst3Bios
    LD A,(0xD37A)
    CP 0xC3
    JR NZ,NetInst3NoBios
; The CP/NET card answers version 2.
    LD BC,0x749D
    IN A,(C)
    CP 2
    LD DE,NetInst3NoCard
    JR NZ,NetInst3Refuse
    LD C,60
    LD DE,NetInst3RsxBlock
    CALL 5
    OR A
    LD DE,NetInst3NotLoaded
    JR NZ,NetInst3Refuse
; Done: the TPA now ends just below NDOS3.
    LD A,(NetInst3Page)
    DEC A
    LD HL,NetInst3Top
    CALL NetInst3Hex
    LD DE,NetInst3Done
    JR NetInst3Say
NetInst3NoBios:
    LD DE,NetInst3WrongBios
NetInst3Refuse:
    LD A,(NetInst3Page)
    LD H,A
    LD L,0x0E
    LD (HL),0xFF
NetInst3Say:
    LD C,9
    CALL 5
    JP 0

; NetInst3IsNdos3: Z when the module at page H is named NDOS3. Clobbers AF,
; B, DE, L.
NetInst3IsNdos3:
    LD L,0x10
    LD DE,NetInst3Name
    LD B,8
NetInst3NameLoop:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC HL
    INC DE
    DJNZ NetInst3NameLoop
    RET

; NetInst3Hex: A as two hex digits at HL.
NetInst3Hex:
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    CALL NetInst3Digit
    POP AF
NetInst3Digit:
    AND 0x0F
    ADD A,'0'
    CP '9'+1
    JR C,NetInst3Put
    ADD A,'A'-'9'-1
NetInst3Put:
    LD (HL),A
    INC HL
    RET

NetInst3Page: DB 0
NetInst3Name: DB "NDOS3   "
NetInst3Signature: DB "HC2000 CP/M 3$"
NetInst3RsxBlock: DB 0x4E,0
NetInst3Done:
    DB "CP/NET REQUESTER NDOS3 INSTALLED, TPA 0100-"
NetInst3Top:
    DB "00FF",13,10,'$'
NetInst3NotCpm3: DB "NETINST: THIS IS THE CP/M 3 NETINST",13,10,'$'
NetInst3NotLoaded: DB "NETINST: NDOS3 WAS NOT LOADED",13,10,'$'
NetInst3Already: DB "CP/NET IS ALREADY INSTALLED",13,10,'$'
NetInst3WrongBios: DB "NETINST: NOT THE HC2000 CP/M 3 BIOS",13,10,'$'
NetInst3NoCard: DB "NETINST: NO CP/NET CARD",13,10,'$'
NetInst3Stack: DEFS 64,0
NetInst3StackTop:
