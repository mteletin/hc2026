; ===========================================================================
; bdos.core.inc -- the CP/M 2.2 BDOS of the HC2000, relocatable
;
; What it is:  the BDOS the HC2000's CP/M runs (C506-D2FF), as symbolic
;              source that assembles at any base (hc2000-v2-system): at
;              BdosBase = 0xC506 it is byte for byte the supplied BDOS
;              (src-library/machine/bdos, logical 0x0A06-0x17FF of
;              CPM22-HC.DSK), and at any other base only the high bytes of
;              its own addresses change. System v2 builds BDOS.SYS from it,
;              to run from a paged page.
; Builds:      included by a wrapper that sets BdosBase and ORG; the BIOS
;              entries it calls (L_D306 ... L_D333) and L_0000 are the BIOS's
;              own unless BdosPaged is set; then they are the common gate's
;              BdosGateXXXX entries, BdosStackTop and BdosDirToUser, which the
;              wrapper defines (bdos.stub.inc).
; Provenance:  hc disasm of the supplied bytes with bdos.ctl (entries from the
;              function table and the error vectors, the message text, the
;              two variable blocks), then every absolute address inside the
;              BDOS written as BdosBase+offset. BdosRelocationTests proves both
;              builds.
; ===========================================================================
IF BdosPaged
; The paged BDOS (BDOS.SYS) runs from a page in the 0x8000 window, which hides the caller's 0x8000-0xBFFF:
; it reaches the BIOS, and the warm boot, through the common gate (bdos.stub.inc), which closes the window
; around each call.
L_0000 EQU BdosGate0000
L_D315 EQU BdosGateD315
L_D306 EQU BdosGateD306
L_D30C EQU BdosGateD30C
L_D333 EQU BdosGateD333
L_D309 EQU BdosGateD309
L_D30F EQU BdosGateD30F
L_D31B EQU BdosGateD31B
L_D324 EQU BdosFastD324
L_D318 EQU BdosFastD318
L_D327 EQU BdosGateD327
L_D32A EQU BdosGateD32A
L_D31E EQU BdosFastD31E
L_D330 EQU BdosFastD330
L_D321 EQU BdosFastD321
ELSE
L_0000 EQU 0x0000
L_D315 EQU 0xD315
L_D306 EQU 0xD306
L_D30C EQU 0xD30C
L_D333 EQU 0xD333
L_D309 EQU 0xD309
L_D30F EQU 0xD30F
L_D31B EQU 0xD31B
L_D324 EQU 0xD324
L_D318 EQU 0xD318
L_D327 EQU 0xD327
L_D32A EQU 0xD32A
L_D31E EQU 0xD31E
L_D330 EQU 0xD330
L_D321 EQU 0xD321
ENDIF
BDOS:
    JP L_C511
    DW BdosBase+0x0093,BdosBase+0x009F,BdosBase+0x00A5,BdosBase+0x00AB ; words
L_C511:
    EX DE,HL
    LD (BdosBase+0x033D),HL
    EX DE,HL
    LD A,E
    LD (BdosBase+0x0DD0),A
    LD HL,0x0000
    LD (BdosBase+0x033F),HL
    ADD HL,SP
    LD (BdosBase+0x0309),HL
IF BdosPaged
; Its stack is in common memory: an interrupt taken while the window is open pushes there.
    LD SP,BdosStackTop
ELSE
    LD SP,BdosBase+0x033B
ENDIF
    XOR A
    LD (BdosBase+0x0DDA),A
    LD (BdosBase+0x0DD8),A
    LD HL,BdosBase+0x0D6E
    PUSH HL
    LD A,C
    CP 0x29
    RET NC
    LD C,E
    LD HL,BdosBase+0x0041
    LD E,A
    LD D,0x00
    ADD HL,DE
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(BdosBase+0x033D)
    EX DE,HL
    JP (HL)
FUNCTAB:
    DW 0xD303,BdosBase+0x02C2,BdosBase+0x018A,BdosBase+0x02C8 ; words
    DW 0xD312,0xD30F,BdosBase+0x02CE,BdosBase+0x02E7 ; words
    DW BdosBase+0x02ED,BdosBase+0x02F2,BdosBase+0x01DB,BdosBase+0x02F8 ; words
    DW BdosBase+0x0C78,BdosBase+0x0C7D,BdosBase+0x0C3F,BdosBase+0x0C96 ; words
    DW BdosBase+0x0C9F,BdosBase+0x0CA5,BdosBase+0x0CC2,BdosBase+0x0CD1 ; words
    DW BdosBase+0x0CDA,BdosBase+0x0CE0,BdosBase+0x0CE6,BdosBase+0x0CEF ; words
    DW BdosBase+0x0CF8,BdosBase+0x0CFE,BdosBase+0x0D04,BdosBase+0x0D0B ; words
    DW BdosBase+0x0526,BdosBase+0x0D11,BdosBase+0x0D17,BdosBase+0x0D20 ; words
    DW BdosBase+0x0D27,BdosBase+0x0D3B,BdosBase+0x0D41,BdosBase+0x0D47 ; words
    DW BdosBase+0x0C08,BdosBase+0x0D4D,BdosBase+0x02FE,BdosBase+0x02FE ; words
    DW BdosBase+0x0D95 ; words
    LD HL,BdosBase+0x00C4
    CALL L_C5E5
    CP 0x03
    JP Z,L_0000
    RET
    LD HL,BdosBase+0x00CF
    JP L_C5B4
    LD HL,BdosBase+0x00DB
    JP L_C5B4
    LD HL,BdosBase+0x00D6
L_C5B4:
    CALL L_C5E5
    JP L_0000
    DM "Bdos Err" ; text
    DM " On  : $" ; text
    DM "Bad Sect" ; text
    DM "or$Selec" ; text
    DM "t$File R" ; text
    DM "/" ; text
    DB 0x4F ; data
    DB 0x24 ; unreached
L_C5E5:
    PUSH HL
    CALL L_C6C9
    LD A,(BdosBase+0x033C)
    ADD A,0x41
    LD (BdosBase+0x00C0),A
    LD BC,BdosBase+0x00B4
    CALL L_C6D3
    POP BC
    CALL L_C6D3
L_C5FB:
    LD HL,BdosBase+0x0308
    LD A,(HL)
    LD (HL),0x00
    OR A
    RET NZ
    JP L_D309
L_C606:
    CALL L_C5FB
    CALL L_C614
    RET C
    PUSH AF
    LD C,A
    CALL L_C690
    POP AF
    RET
L_C614:
    CP 0x0D
    RET Z
    CP 0x0A
    RET Z
    CP 0x09
    RET Z
    CP 0x08
    RET Z
    CP 0x20
    RET
L_C623:
    LD A,(BdosBase+0x0308)
    OR A
    JP NZ,L_C645
    CALL L_D306
    AND 0x01
    RET Z
    CALL L_D309
    CP 0x13
    JP NZ,L_C642
    CALL L_D309
    CP 0x03
    JP Z,L_0000
    XOR A
    RET
L_C642:
    LD (BdosBase+0x0308),A
L_C645:
    LD A,0x01
    RET
L_C648:
    LD A,(BdosBase+0x0304)
    OR A
    JP NZ,L_C662
    PUSH BC
    CALL L_C623
    POP BC
    PUSH BC
    CALL L_D30C
    POP BC
    PUSH BC
    LD A,(BdosBase+0x0307)
    OR A
    CALL NZ,L_D30F
    POP BC
L_C662:
    LD A,C
    LD HL,BdosBase+0x0306
    CP 0x7F
    RET Z
    INC (HL)
    CP 0x20
    RET NC
    DEC (HL)
    LD A,(HL)
    OR A
    RET Z
    LD A,C
    CP 0x08
    JP NZ,L_C679
    DEC (HL)
    RET
L_C679:
    CP 0x0A
    RET NZ
    LD (HL),0x00
    RET
L_C67F:
    LD A,C
    CALL L_C614
    JP NC,L_C690
    PUSH AF
    LD C,0x5E
    CALL L_C648
    POP AF
    OR 0x40
    LD C,A
L_C690:
    LD A,C
    CP 0x09
    JP NZ,L_C648
L_C696:
    LD C,0x20
    CALL L_C648
    LD A,(BdosBase+0x0306)
    AND 0x07
    JP NZ,L_C696
    RET
L_C6A4:
    CALL L_C6AC
    LD C,0x20
    CALL L_D30C
L_C6AC:
    LD C,0x08
    JP L_D30C
L_C6B1:
    LD C,0x23
    CALL L_C648
    CALL L_C6C9
L_C6B9:
    LD A,(BdosBase+0x0306)
    LD HL,BdosBase+0x0305
    CP (HL)
    RET NC
    LD C,0x20
    CALL L_C648
    JP L_C6B9
L_C6C9:
    LD C,0x0D
    CALL L_C648
    LD C,0x0A
    JP L_C648
L_C6D3:
    LD A,(BC)
    CP 0x24
    RET Z
    INC BC
    PUSH BC
    LD C,A
    CALL L_C690
    POP BC
    JP L_C6D3
L_C6E1:
    LD A,(BdosBase+0x0306)
    LD (BdosBase+0x0305),A
    LD HL,(BdosBase+0x033D)
    LD C,(HL)
    INC HL
    PUSH HL
    LD B,0x00
L_C6EF:
    PUSH BC
    PUSH HL
L_C6F1:
    CALL L_C5FB
    AND 0x7F
    POP HL
    POP BC
    CP 0x0D
    JP Z,L_C7C1
    CP 0x0A
    JP Z,L_C7C1
    CP 0x08
    JP NZ,L_C716
BdosBackspace:
    LD A,B
    OR A
    JP Z,L_C6EF
    DEC B
    LD A,(BdosBase+0x0306)
    LD (BdosBase+0x0304),A
    JP L_C770
L_C716:
    CP 0x7F
    JP NZ,L_C726
IF BdosPaged
; The C: machines' line editor: DELETE (7F) erases like Ctrl+H, as the boot images patch the supplied BDOS.
; Every paged change keeps the supplied length, so the BdosBase+offset addresses (the function table, the
; variables) stay where they point.
    JP BdosBackspace
    DEFS 2,0
ELSE
    LD A,B
    OR A
    JP Z,L_C6EF
ENDIF
    LD A,(HL)
    DEC B
    DEC HL
    JP L_C7A9
L_C726:
    CP 0x05
    JP NZ,L_C737
    PUSH BC
    PUSH HL
    CALL L_C6C9
    XOR A
    LD (BdosBase+0x0305),A
    JP L_C6F1
L_C737:
    CP 0x10
    JP NZ,L_C748
    PUSH HL
    LD HL,BdosBase+0x0307
    LD A,0x01
    SUB (HL)
    LD (HL),A
    POP HL
    JP L_C6EF
L_C748:
    CP 0x18
    JP NZ,L_C75F
    POP HL
L_C74E:
    LD A,(BdosBase+0x0305)
    LD HL,BdosBase+0x0306
    CP (HL)
    JP NC,L_C6E1
    DEC (HL)
    CALL L_C6A4
    JP L_C74E
L_C75F:
    CP 0x15
    JP NZ,L_C76B
    CALL L_C6B1
    POP HL
    JP L_C6E1
L_C76B:
    CP 0x12
    JP NZ,L_C7A6
L_C770:
    PUSH BC
    CALL L_C6B1
    POP BC
    POP HL
    PUSH HL
    PUSH BC
L_C778:
    LD A,B
    OR A
    JP Z,L_C78A
    INC HL
    LD C,(HL)
    DEC B
    PUSH BC
    PUSH HL
    CALL L_C67F
    POP HL
    POP BC
    JP L_C778
L_C78A:
    PUSH HL
    LD A,(BdosBase+0x0304)
    OR A
    JP Z,L_C6F1
    LD HL,BdosBase+0x0306
    SUB (HL)
    LD (BdosBase+0x0304),A
L_C799:
    CALL L_C6A4
    LD HL,BdosBase+0x0304
    DEC (HL)
    JP NZ,L_C799
    JP L_C6F1
L_C7A6:
    INC HL
    LD (HL),A
    INC B
L_C7A9:
    PUSH BC
    PUSH HL
    LD C,A
    CALL L_C67F
    POP HL
    POP BC
    LD A,(HL)
    CP 0x03
    LD A,B
    JP NZ,L_C7BD
    CP 0x01
    JP Z,L_0000
L_C7BD:
    CP C
    JP C,L_C6EF
L_C7C1:
    POP HL
    LD (HL),B
    LD C,0x0D
    JP L_C648
    CALL L_C606
    JP L_C801
    CALL L_D315
    JP L_C801
    LD A,C
    INC A
    JP Z,L_C7E0
    INC A
    JP Z,L_D306
    JP L_D30C
L_C7E0:
    CALL L_D306
    OR A
    JP Z,L_D291
    CALL L_D309
    JP L_C801
    LD A,(0x0003)
    JP L_C801
    LD HL,0x0003
    LD (HL),C
    RET
    EX DE,HL
    LD C,L
    LD B,H
    JP L_C6D3
    CALL L_C623
L_C801:
    LD (BdosBase+0x033F),A
    RET
L_C805:
    LD A,0x01
    JP L_C801
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00 ; data
L_C847:
    LD HL,BdosBase+0x0005
L_C84A:
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    JP (HL)
L_C84F:
    INC C
L_C850:
    DEC C
    RET Z
    LD A,(DE)
    LD (HL),A
    INC DE
    INC HL
    JP L_C850
L_C859:
    LD A,(BdosBase+0x033C)
    LD C,A
    CALL L_D31B
    LD A,H
    OR L
    RET Z
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD (BdosBase+0x0DAD),HL
    INC HL
    INC HL
    LD (BdosBase+0x0DAF),HL
    INC HL
    INC HL
    LD (BdosBase+0x0DB1),HL
    INC HL
    INC HL
    EX DE,HL
    LD (BdosBase+0x0DCA),HL
    LD HL,BdosBase+0x0DB3
    LD C,0x08
    CALL L_C84F
    LD HL,(BdosBase+0x0DB5)
    EX DE,HL
    LD HL,BdosBase+0x0DBB
    LD C,0x0F
    CALL L_C84F
    LD HL,(BdosBase+0x0DC0)
    LD A,H
    LD HL,BdosBase+0x0DD7
    LD (HL),0xFF
    OR A
    JP Z,L_C89D
    LD (HL),0x00
L_C89D:
    LD A,0xFF
    OR A
    RET
L_C8A1:
    CALL L_D318
    XOR A
    LD HL,(BdosBase+0x0DAF)
    LD (HL),A
    INC HL
    LD (HL),A
    LD HL,(BdosBase+0x0DB1)
    LD (HL),A
    INC HL
    LD (HL),A
    RET
L_C8B2:
    CALL L_D327
    JP L_C8BB
L_C8B8:
    CALL L_D32A
L_C8BB:
    OR A
    RET Z
    LD HL,BdosBase+0x0003
    JP L_C84A
L_C8C3:
    LD HL,(BdosBase+0x0DE4)
    LD C,0x02
    CALL L_C9EA
    LD (BdosBase+0x0DDF),HL
    LD (BdosBase+0x0DE6),HL
L_C8D1:
    LD HL,BdosBase+0x0DDF
    LD C,(HL)
    INC HL
    LD B,(HL)
    LD HL,(BdosBase+0x0DB1)
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,(BdosBase+0x0DAF)
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
L_C8E4:
    LD A,C
    SUB E
    LD A,B
    SBC A,D
    JP NC,L_C8FA
    PUSH HL
    LD HL,(BdosBase+0x0DBB)
    LD A,E
    SUB L
    LD E,A
    LD A,D
    SBC A,H
    LD D,A
    POP HL
    DEC HL
    JP L_C8E4
L_C8FA:
    PUSH HL
    LD HL,(BdosBase+0x0DBB)
    ADD HL,DE
    JP C,L_C90F
    LD A,C
    SUB L
    LD A,B
    SBC A,H
    JP C,L_C90F
    EX DE,HL
    POP HL
    INC HL
    JP L_C8FA
L_C90F:
    POP HL
    PUSH BC
    PUSH DE
    PUSH HL
    EX DE,HL
    LD HL,(BdosBase+0x0DC8)
    ADD HL,DE
    LD B,H
    LD C,L
    CALL L_D31E
    POP DE
    LD HL,(BdosBase+0x0DAF)
    LD (HL),E
    INC HL
    LD (HL),D
    POP DE
    LD HL,(BdosBase+0x0DB1)
    LD (HL),E
    INC HL
    LD (HL),D
    POP BC
    LD A,C
    SUB E
    LD C,A
    LD A,B
    SBC A,D
    LD B,A
    LD HL,(BdosBase+0x0DCA)
    EX DE,HL
    CALL L_D330
    LD C,L
    LD B,H
    JP L_D321
L_C93E:
    LD HL,BdosBase+0x0DBD
    LD C,(HL)
    LD A,(BdosBase+0x0DDD)
L_C945:
    OR A
    RRA
    DEC C
    JP NZ,L_C945
    LD B,A
    LD A,0x08
    SUB (HL)
    LD C,A
    LD A,(BdosBase+0x0DDC)
L_C953:
    DEC C
    JP Z,L_C95C
    OR A
    RLA
    JP L_C953
L_C95C:
    ADD A,B
    RET
L_C95E:
    LD HL,(BdosBase+0x033D)
    LD DE,0x0010
    ADD HL,DE
    ADD HL,BC
    LD A,(BdosBase+0x0DD7)
    OR A
    JP Z,L_C971
    LD L,(HL)
    LD H,0x00
    RET
L_C971:
    ADD HL,BC
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    RET
L_C977:
    CALL L_C93E
    LD C,A
    LD B,0x00
    CALL L_C95E
    LD (BdosBase+0x0DDF),HL
    RET
L_C984:
    LD HL,(BdosBase+0x0DDF)
    LD A,L
    OR H
    RET
L_C98A:
    LD A,(BdosBase+0x0DBD)
    LD HL,(BdosBase+0x0DDF)
L_C990:
    ADD HL,HL
    DEC A
    JP NZ,L_C990
    LD (BdosBase+0x0DE1),HL
    LD A,(BdosBase+0x0DBE)
    LD C,A
    LD A,(BdosBase+0x0DDD)
    AND C
    OR L
    LD L,A
    LD (BdosBase+0x0DDF),HL
    RET
L_C9A6:
    LD HL,(BdosBase+0x033D)
    LD DE,0x000C
    ADD HL,DE
    RET
L_C9AE:
    LD HL,(BdosBase+0x033D)
    LD DE,0x000F
    ADD HL,DE
    EX DE,HL
    LD HL,0x0011
    ADD HL,DE
    RET
L_C9BB:
    CALL L_C9AE
    LD A,(HL)
    LD (BdosBase+0x0DDD),A
    EX DE,HL
    LD A,(HL)
    LD (BdosBase+0x0DDB),A
    CALL L_C9A6
    LD A,(BdosBase+0x0DBF)
    AND (HL)
    LD (BdosBase+0x0DDC),A
    RET
L_C9D2:
    CALL L_C9AE
    LD A,(BdosBase+0x0DCF)
    CP 0x02
    JP NZ,L_C9DE
    XOR A
L_C9DE:
    LD C,A
    LD A,(BdosBase+0x0DDD)
    ADD A,C
    LD (HL),A
    EX DE,HL
    LD A,(BdosBase+0x0DDB)
    LD (HL),A
    RET
L_C9EA:
    INC C
L_C9EB:
    DEC C
    RET Z
    LD A,H
    OR A
    RRA
    LD H,A
    LD A,L
    RRA
    LD L,A
    JP L_C9EB
L_C9F7:
    LD C,0x80
    LD HL,(BdosBase+0x0DB3)
    XOR A
L_C9FD:
    ADD A,(HL)
    INC HL
    DEC C
    JP NZ,L_C9FD
    RET
L_CA04:
    INC C
L_CA05:
    DEC C
    RET Z
    ADD HL,HL
    JP L_CA05
L_CA0B:
    PUSH BC
    LD A,(BdosBase+0x033C)
    LD C,A
    LD HL,0x0001
    CALL L_CA04
    POP BC
    LD A,C
    OR L
    LD L,A
    LD A,B
    OR H
    LD H,A
    RET
L_CA1E:
    LD HL,(BdosBase+0x0DA7)
    LD A,(BdosBase+0x033C)
    LD C,A
    CALL L_C9EA
    LD A,L
    AND 0x01
    RET
L_CA2C:
    LD HL,BdosBase+0x0DA7
    LD C,(HL)
    INC HL
    LD B,(HL)
    CALL L_CA0B
    LD (BdosBase+0x0DA7),HL
    LD HL,(BdosBase+0x0DC2)
    INC HL
    EX DE,HL
    LD HL,(BdosBase+0x0DAD)
    LD (HL),E
    INC HL
    LD (HL),D
    RET
L_CA44:
    CALL L_CA5E
L_CA47:
    LD DE,0x0009
    ADD HL,DE
    LD A,(HL)
    RLA
    RET NC
    LD HL,BdosBase+0x0009
    JP L_C84A
L_CA54:
    CALL L_CA1E
    RET Z
    LD HL,BdosBase+0x0007
    JP L_C84A
L_CA5E:
    LD HL,(BdosBase+0x0DB3)
    LD A,(BdosBase+0x0DE3)
L_CA64:
    ADD A,L
    LD L,A
    RET NC
    INC H
    RET
L_CA69:
    LD HL,(BdosBase+0x033D)
    LD DE,0x000E
    ADD HL,DE
    LD A,(HL)
    RET
L_CA72:
    CALL L_CA69
    LD (HL),0x00
    RET
L_CA78:
    CALL L_CA69
    OR 0x80
    LD (HL),A
    RET
L_CA7F:
    LD HL,(BdosBase+0x0DE4)
    EX DE,HL
    LD HL,(BdosBase+0x0DAD)
    LD A,E
    SUB (HL)
    INC HL
    LD A,D
    SBC A,(HL)
    RET
L_CA8C:
    CALL L_CA7F
    RET C
    INC DE
    LD (HL),D
    DEC HL
    LD (HL),E
    RET
L_CA95:
    LD A,E
    SUB L
    LD L,A
    LD A,D
    SBC A,H
    LD H,A
    RET
L_CA9C:
    LD C,0xFF
L_CA9E:
    LD HL,(BdosBase+0x0DE6)
    EX DE,HL
    LD HL,(BdosBase+0x0DC6)
    CALL L_CA95
    RET NC
    PUSH BC
    CALL L_C9F7
    LD HL,(BdosBase+0x0DB7)
    EX DE,HL
    LD HL,(BdosBase+0x0DE6)
    ADD HL,DE
    POP BC
    INC C
    JP Z,L_CAC4
    CP (HL)
    RET Z
    CALL L_CA7F
    RET NC
    CALL L_CA2C
    RET
L_CAC4:
    LD (HL),A
    RET
L_CAC6:
    CALL L_CA9C
    CALL L_CAE0
    LD C,0x01
    CALL L_C8B8
    JP L_CADA
L_CAD4:
    CALL L_CAE0
    CALL L_C8B2
L_CADA:
    LD HL,BdosBase+0x0DAB
    JP L_CAE3
L_CAE0:
    LD HL,BdosBase+0x0DB3
L_CAE3:
    LD C,(HL)
    INC HL
    LD B,(HL)
    JP L_D324
L_CAE9:
IF BdosPaged
; The directory record goes to the caller's DMA, which the window may hide: the common helper copies it with
; the window closed (DE = the directory buffer, HL = the DMA).
    LD HL,(BdosBase+0x0DB3)
    EX DE,HL
    LD HL,(BdosBase+0x0DAB)
    JP BdosDirToUser
    DEFS 2,0
ELSE
    LD HL,(BdosBase+0x0DB3)
    EX DE,HL
    LD HL,(BdosBase+0x0DAB)
    LD C,0x80
    JP L_C84F
ENDIF
L_CAF5:
    LD HL,BdosBase+0x0DE4
    LD A,(HL)
    INC HL
    CP (HL)
    RET NZ
    INC A
    RET
L_CAFE:
    LD HL,0xFFFF
    LD (BdosBase+0x0DE4),HL
    RET
L_CB05:
    LD HL,(BdosBase+0x0DC2)
    EX DE,HL
    LD HL,(BdosBase+0x0DE4)
    INC HL
    LD (BdosBase+0x0DE4),HL
    CALL L_CA95
    JP NC,L_CB19
    JP L_CAFE
L_CB19:
    LD A,(BdosBase+0x0DE4)
    AND 0x03
    LD B,0x05
L_CB20:
    ADD A,A
    DEC B
    JP NZ,L_CB20
    LD (BdosBase+0x0DE3),A
    OR A
    RET NZ
    PUSH BC
    CALL L_C8C3
    CALL L_CAD4
    POP BC
    JP L_CA9E
L_CB35:
    LD A,C
    AND 0x07
    INC A
    LD E,A
    LD D,A
    LD A,C
    RRCA
    RRCA
    RRCA
    AND 0x1F
    LD C,A
    LD A,B
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    OR C
    LD C,A
    LD A,B
    RRCA
    RRCA
    RRCA
    AND 0x1F
    LD B,A
    LD HL,(BdosBase+0x0DB9)
    ADD HL,BC
    LD A,(HL)
L_CB56:
    RLCA
    DEC E
    JP NZ,L_CB56
    RET
L_CB5C:
    PUSH DE
    CALL L_CB35
    AND 0xFE
    POP BC
    OR C
L_CB64:
    RRCA
    DEC D
    JP NZ,L_CB64
    LD (HL),A
    RET
L_CB6B:
    CALL L_CA5E
    LD DE,0x0010
    ADD HL,DE
    PUSH BC
    LD C,0x11
L_CB75:
    POP DE
    DEC C
    RET Z
    PUSH DE
    LD A,(BdosBase+0x0DD7)
    OR A
    JP Z,L_CB88
    PUSH BC
    PUSH HL
    LD C,(HL)
    LD B,0x00
    JP L_CB8E
L_CB88:
    DEC C
    PUSH BC
    LD C,(HL)
    INC HL
    LD B,(HL)
    PUSH HL
L_CB8E:
    LD A,C
    OR B
    JP Z,L_CB9D
    LD HL,(BdosBase+0x0DC0)
    LD A,L
    SUB C
    LD A,H
    SBC A,B
    CALL NC,L_CB5C
L_CB9D:
    POP HL
    INC HL
    POP BC
    JP L_CB75
L_CBA3:
IF BdosPaged
    CALL BdosClearReel
ELSE
    LD HL,(BdosBase+0x0DC0)
ENDIF
    LD C,0x03
    CALL L_C9EA
    INC HL
    LD B,H
    LD C,L
    LD HL,(BdosBase+0x0DB9)
L_CBB1:
    LD (HL),0x00
    INC HL
    DEC BC
    LD A,B
    OR C
    JP NZ,L_CBB1
    LD HL,(BdosBase+0x0DC4)
    EX DE,HL
    LD HL,(BdosBase+0x0DB9)
    LD (HL),E
    INC HL
    LD (HL),D
    CALL L_C8A1
    LD HL,(BdosBase+0x0DAD)
    LD (HL),0x03
    INC HL
    LD (HL),0x00
    CALL L_CAFE
L_CBD2:
    LD C,0xFF
    CALL L_CB05
    CALL L_CAF5
    RET Z
    CALL L_CA5E
    LD A,0xE5
    CP (HL)
    JP Z,L_CBD2
    LD A,(BdosBase+0x033B)
    CP (HL)
    JP NZ,L_CBF6
    INC HL
    LD A,(HL)
    SUB 0x24
    JP NZ,L_CBF6
    DEC A
    LD (BdosBase+0x033F),A
L_CBF6:
    LD C,0x01
    CALL L_CB6B
    CALL L_CA8C
    JP L_CBD2
L_CC01:
    LD A,(BdosBase+0x0DCE)
    JP L_C801
L_CC07:
    PUSH BC
    PUSH AF
    LD A,(BdosBase+0x0DBF)
    CPL
    LD B,A
    LD A,C
    AND B
    LD C,A
    POP AF
    AND B
    SUB C
    AND 0x1F
    POP BC
    RET
L_CC18:
    LD A,0xFF
    LD (BdosBase+0x0DCE),A
    LD HL,BdosBase+0x0DD2
    LD (HL),C
    LD HL,(BdosBase+0x033D)
    LD (BdosBase+0x0DD3),HL
    CALL L_CAFE
    CALL L_C8A1
L_CC2D:
    LD C,0x00
    CALL L_CB05
    CALL L_CAF5
    JP Z,L_CC94
    LD HL,(BdosBase+0x0DD3)
    EX DE,HL
    LD A,(DE)
    CP 0xE5
    JP Z,L_CC4A
    PUSH DE
    CALL L_CA7F
    POP DE
    JP NC,L_CC94
L_CC4A:
    CALL L_CA5E
    LD A,(BdosBase+0x0DD2)
    LD C,A
    LD B,0x00
L_CC53:
    LD A,C
    OR A
    JP Z,L_CC83
    LD A,(DE)
    CP 0x3F
    JP Z,L_CC7C
    LD A,B
    CP 0x0D
    JP Z,L_CC7C
    CP 0x0C
    LD A,(DE)
    JP Z,L_CC73
    SUB (HL)
    AND 0x7F
    JP NZ,L_CC2D
    JP L_CC7C
L_CC73:
    PUSH BC
    LD C,(HL)
    CALL L_CC07
    POP BC
    JP NZ,L_CC2D
L_CC7C:
    INC DE
    INC HL
    INC B
    DEC C
    JP L_CC53
L_CC83:
    LD A,(BdosBase+0x0DE4)
    AND 0x03
    LD (BdosBase+0x033F),A
    LD HL,BdosBase+0x0DCE
    LD A,(HL)
    RLA
    RET NC
    XOR A
    LD (HL),A
    RET
L_CC94:
    CALL L_CAFE
    LD A,0xFF
    JP L_C801
L_CC9C:
    CALL L_CA54
    LD C,0x0C
    CALL L_CC18
L_CCA4:
    CALL L_CAF5
    RET Z
    CALL L_CA44
    CALL L_CA5E
    LD (HL),0xE5
    LD C,0x00
    CALL L_CB6B
    CALL L_CAC6
    CALL L_CC2D
    JP L_CCA4
L_CCBE:
    LD D,B
    LD E,C
L_CCC0:
    LD A,C
    OR B
    JP Z,L_CCD1
    DEC BC
    PUSH DE
    PUSH BC
    CALL L_CB35
    RRA
    JP NC,L_CCEC
    POP BC
    POP DE
L_CCD1:
    LD HL,(BdosBase+0x0DC0)
    LD A,E
    SUB L
    LD A,D
    SBC A,H
    JP NC,L_CCF4
    INC DE
    PUSH BC
    PUSH DE
    LD B,D
    LD C,E
    CALL L_CB35
    RRA
    JP NC,L_CCEC
    POP DE
    POP BC
    JP L_CCC0
L_CCEC:
    RLA
    INC A
    CALL L_CB64
    POP HL
    POP DE
    RET
L_CCF4:
    LD A,C
    OR B
    JP NZ,L_CCC0
    LD HL,0x0000
    RET
L_CCFD:
    LD C,0x00
    LD E,0x20
L_CD01:
    PUSH DE
    LD B,0x00
    LD HL,(BdosBase+0x033D)
    ADD HL,BC
    EX DE,HL
    CALL L_CA5E
    POP BC
    CALL L_C84F
L_CD10:
    CALL L_C8C3
    JP L_CAC6
L_CD16:
    CALL L_CA54
    LD C,0x0C
    CALL L_CC18
    LD HL,(BdosBase+0x033D)
    LD A,(HL)
    LD DE,0x0010
    ADD HL,DE
    LD (HL),A
L_CD27:
    CALL L_CAF5
    RET Z
    CALL L_CA44
    LD C,0x10
    LD E,0x0C
    CALL L_CD01
    CALL L_CC2D
    JP L_CD27
L_CD3B:
    LD C,0x0C
    CALL L_CC18
L_CD40:
    CALL L_CAF5
    RET Z
    LD C,0x00
    LD E,0x0C
    CALL L_CD01
    CALL L_CC2D
    JP L_CD40
L_CD51:
    LD C,0x0F
    CALL L_CC18
    CALL L_CAF5
    RET Z
L_CD5A:
IF BdosPaged
    CALL BdosNoteReel
ELSE
    CALL L_C9A6
ENDIF
    LD A,(HL)
    PUSH AF
    PUSH HL
    CALL L_CA5E
    EX DE,HL
    LD HL,(BdosBase+0x033D)
    LD C,0x20
    PUSH DE
    CALL L_C84F
    CALL L_CA78
    POP DE
    LD HL,0x000C
    ADD HL,DE
    LD C,(HL)
    LD HL,0x000F
    ADD HL,DE
    LD B,(HL)
    POP HL
    POP AF
    LD (HL),A
    LD A,C
    CP (HL)
    LD A,B
    JP Z,L_CD8B
    LD A,0x00
    JP C,L_CD8B
    LD A,0x80
L_CD8B:
    LD HL,(BdosBase+0x033D)
    LD DE,0x000F
    ADD HL,DE
    LD (HL),A
    RET
L_CD94:
    LD A,(HL)
    INC HL
    OR (HL)
    DEC HL
    RET NZ
    LD A,(DE)
    LD (HL),A
    INC DE
    INC HL
    LD A,(DE)
    LD (HL),A
    DEC DE
    DEC HL
    RET
L_CDA2:
    XOR A
    LD (BdosBase+0x033F),A
    LD (BdosBase+0x0DE4),A
    LD (BdosBase+0x0DE5),A
    CALL L_CA1E
    RET NZ
    CALL L_CA69
    AND 0x80
    RET NZ
    LD C,0x0F
    CALL L_CC18
    CALL L_CAF5
    RET Z
    LD BC,0x0010
    CALL L_CA5E
    ADD HL,BC
    EX DE,HL
    LD HL,(BdosBase+0x033D)
    ADD HL,BC
    LD C,0x10
L_CDCD:
    LD A,(BdosBase+0x0DD7)
    OR A
    JP Z,L_CDE8
    LD A,(HL)
    OR A
    LD A,(DE)
    JP NZ,L_CDDB
    LD (HL),A
L_CDDB:
    OR A
    JP NZ,L_CDE1
    LD A,(HL)
    LD (DE),A
L_CDE1:
    CP (HL)
    JP NZ,L_CE1F
    JP L_CDFD
L_CDE8:
    CALL L_CD94
    EX DE,HL
    CALL L_CD94
    EX DE,HL
    LD A,(DE)
    CP (HL)
    JP NZ,L_CE1F
    INC DE
    INC HL
    LD A,(DE)
    CP (HL)
    JP NZ,L_CE1F
    DEC C
L_CDFD:
    INC DE
    INC HL
    DEC C
    JP NZ,L_CDCD
    LD BC,0xFFEC
    ADD HL,BC
    EX DE,HL
    ADD HL,BC
    LD A,(DE)
    CP (HL)
    JP C,L_CE17
    LD (HL),A
    LD BC,0x0003
    ADD HL,BC
    EX DE,HL
    ADD HL,BC
    LD A,(HL)
    LD (DE),A
L_CE17:
    LD A,0xFF
    LD (BdosBase+0x0DCC),A
    JP L_CD10
L_CE1F:
    LD HL,BdosBase+0x033F
    DEC (HL)
    RET
L_CE24:
    CALL L_CA54
    LD HL,(BdosBase+0x033D)
    PUSH HL
    LD HL,BdosBase+0x0DA6
    LD (BdosBase+0x033D),HL
    LD C,0x01
    CALL L_CC18
    CALL L_CAF5
    POP HL
    LD (BdosBase+0x033D),HL
    RET Z
    EX DE,HL
    LD HL,0x000F
    ADD HL,DE
    LD C,0x11
    XOR A
L_CE46:
    LD (HL),A
    INC HL
    DEC C
    JP NZ,L_CE46
    LD HL,0x000D
    ADD HL,DE
    LD (HL),A
    CALL L_CA8C
    CALL L_CCFD
    JP L_CA78
L_CE5A:
    XOR A
    LD (BdosBase+0x0DCC),A
    CALL L_CDA2
    CALL L_CAF5
    RET Z
    LD HL,(BdosBase+0x033D)
    LD BC,0x000C
    ADD HL,BC
    LD A,(HL)
    INC A
    AND 0x1F
    LD (HL),A
    JP Z,L_CE83
    LD B,A
    LD A,(BdosBase+0x0DBF)
    AND B
    LD HL,BdosBase+0x0DCC
    AND (HL)
    JP Z,L_CE8E
    JP L_CEAC
L_CE83:
    LD BC,0x0002
    ADD HL,BC
    INC (HL)
    LD A,(HL)
    AND 0x0F
    JP Z,L_CEB6
L_CE8E:
    LD C,0x0F
IF BdosPaged
    CALL BdosSearchReel
ELSE
    CALL L_CC18
ENDIF
    CALL L_CAF5
    JP NZ,L_CEAC
    LD A,(BdosBase+0x0DCD)
    INC A
    JP Z,L_CEB6
    CALL L_CE24
    CALL L_CAF5
    JP Z,L_CEB6
    JP L_CEAF
L_CEAC:
    CALL L_CD5A
L_CEAF:
    CALL L_C9BB
    XOR A
    JP L_C801
L_CEB6:
    CALL L_C805
    JP L_CA78
L_CEBC:
    LD A,0x01
    LD (BdosBase+0x0DCF),A
L_CEC1:
    LD A,0xFF
    LD (BdosBase+0x0DCD),A
    CALL L_C9BB
    LD A,(BdosBase+0x0DDD)
    LD HL,BdosBase+0x0DDB
    CP (HL)
    JP C,L_CEE6
    CP 0x80
    JP NZ,L_CEFB
    CALL L_CE5A
    XOR A
    LD (BdosBase+0x0DDD),A
    LD A,(BdosBase+0x033F)
    OR A
    JP NZ,L_CEFB
L_CEE6:
    CALL L_C977
    CALL L_C984
    JP Z,L_CEFB
    CALL L_C98A
    CALL L_C8D1
    CALL L_C8B2
    JP L_C9D2
L_CEFB:
    JP L_C805
L_CEFE:
    LD A,0x01
    LD (BdosBase+0x0DCF),A
L_CF03:
    LD A,0x00
    LD (BdosBase+0x0DCD),A
    CALL L_CA54
    LD HL,(BdosBase+0x033D)
    CALL L_CA47
    CALL L_C9BB
    LD A,(BdosBase+0x0DDD)
    CP 0x80
    JP NC,L_C805
    CALL L_C977
    CALL L_C984
    LD C,0x00
    JP NZ,L_CF6E
    CALL L_C93E
    LD (BdosBase+0x0DD1),A
    LD BC,0x0000
    OR A
    JP Z,L_CF3B
    LD C,A
    DEC BC
    CALL L_C95E
    LD B,H
    LD C,L
L_CF3B:
    CALL L_CCBE
    LD A,L
    OR H
    JP NZ,L_CF48
    LD A,0x02
    JP L_C801
L_CF48:
    LD (BdosBase+0x0DDF),HL
    EX DE,HL
    LD HL,(BdosBase+0x033D)
    LD BC,0x0010
    ADD HL,BC
    LD A,(BdosBase+0x0DD7)
    OR A
    LD A,(BdosBase+0x0DD1)
    JP Z,L_CF64
    CALL L_CA64
    LD (HL),E
    JP L_CF6C
L_CF64:
    LD C,A
    LD B,0x00
    ADD HL,BC
    ADD HL,BC
    LD (HL),E
    INC HL
    LD (HL),D
L_CF6C:
    LD C,0x02
L_CF6E:
    LD A,(BdosBase+0x033F)
    OR A
    RET NZ
    PUSH BC
    CALL L_C98A
    LD A,(BdosBase+0x0DCF)
    DEC A
    DEC A
    JP NZ,L_CFBB
    POP BC
    PUSH BC
    LD A,C
    DEC A
    DEC A
    JP NZ,L_CFBB
    PUSH HL
    LD HL,(BdosBase+0x0DB3)
    LD D,A
L_CF8C:
    LD (HL),A
    INC HL
    INC D
    JP P,L_CF8C
    CALL L_CAE0
    LD HL,(BdosBase+0x0DE1)
    LD C,0x02
L_CF9A:
    LD (BdosBase+0x0DDF),HL
    PUSH BC
    CALL L_C8D1
    POP BC
    CALL L_C8B8
    LD HL,(BdosBase+0x0DDF)
    LD C,0x00
    LD A,(BdosBase+0x0DBE)
    LD B,A
    AND L
    CP B
    INC HL
    JP NZ,L_CF9A
    POP HL
    LD (BdosBase+0x0DDF),HL
    CALL L_CADA
L_CFBB:
    CALL L_C8D1
    POP BC
    PUSH BC
    CALL L_C8B8
    POP BC
    LD A,(BdosBase+0x0DDD)
    LD HL,BdosBase+0x0DDB
    CP (HL)
    JP C,L_CFD2
    LD (HL),A
    INC (HL)
    LD C,0x02
L_CFD2:
    NOP
    NOP
    LD HL,0xBD00
    PUSH AF
    CALL L_CA69
    AND 0x7F
    LD (HL),A
    POP AF
    CP 0x7F
    JP NZ,L_D000
    LD A,(BdosBase+0x0DCF)
    CP 0x01
    JP NZ,L_D000
    CALL L_C9D2
    CALL L_CE5A
    LD HL,BdosBase+0x033F
    LD A,(HL)
    OR A
    JP NZ,L_CFFE
    DEC A
    LD (BdosBase+0x0DDD),A
L_CFFE:
    LD (HL),0x00
L_D000:
    JP L_C9D2
L_D003:
    XOR A
    LD (BdosBase+0x0DCF),A
L_D007:
    PUSH BC
    LD HL,(BdosBase+0x033D)
    EX DE,HL
    LD HL,0x0021
    ADD HL,DE
    LD A,(HL)
    AND 0x7F
    PUSH AF
    LD A,(HL)
    RLA
    INC HL
    LD A,(HL)
    RLA
    AND 0x1F
    LD C,A
    LD A,(HL)
    RRA
    RRA
    RRA
    RRA
    AND 0x0F
    LD B,A
    POP AF
    INC HL
    LD L,(HL)
    INC L
    DEC L
    LD L,0x06
    JP NZ,L_D08B
    LD HL,0x0020
    ADD HL,DE
    LD (HL),A
    LD HL,0x000C
    ADD HL,DE
    LD A,C
    SUB (HL)
    JP NZ,L_D047
    LD HL,0x000E
    ADD HL,DE
    LD A,B
    SUB (HL)
    AND 0x7F
    JP Z,L_D07F
L_D047:
    PUSH BC
    PUSH DE
    CALL L_CDA2
    POP DE
    POP BC
    LD L,0x03
    LD A,(BdosBase+0x033F)
    INC A
    JP Z,L_D084
    LD HL,0x000C
    ADD HL,DE
    LD (HL),C
    LD HL,0x000E
    ADD HL,DE
    LD (HL),B
    CALL L_CD51
    LD A,(BdosBase+0x033F)
    INC A
    JP NZ,L_D07F
    POP BC
    PUSH BC
    LD L,0x04
    INC C
    JP Z,L_D084
    CALL L_CE24
    LD L,0x05
    LD A,(BdosBase+0x033F)
    INC A
    JP Z,L_D084
L_D07F:
    POP BC
    XOR A
    JP L_C801
L_D084:
    PUSH HL
    CALL L_CA69
    LD (HL),0xC0
    POP HL
L_D08B:
    POP BC
    LD A,L
    LD (BdosBase+0x033F),A
    JP L_CA78
L_D093:
    LD C,0xFF
    CALL L_D003
    CALL Z,L_CEC1
    RET
L_D09C:
    LD C,0x00
    CALL L_D003
    CALL Z,L_CF03
    RET
L_D0A5:
    EX DE,HL
    ADD HL,DE
    LD C,(HL)
    LD B,0x00
    LD HL,0x000C
    ADD HL,DE
    LD A,(HL)
    RRCA
    AND 0x80
    ADD A,C
    LD C,A
    LD A,0x00
    ADC A,B
    LD B,A
    LD A,(HL)
    RRCA
    AND 0x0F
    ADD A,B
    LD B,A
    LD HL,0x000E
    ADD HL,DE
    LD A,(HL)
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    PUSH AF
    ADD A,B
    LD B,A
    PUSH AF
    POP HL
    LD A,L
    POP HL
    OR L
    AND 0x01
    RET
L_D0D2:
    LD C,0x0C
    CALL L_CC18
    LD HL,(BdosBase+0x033D)
    LD DE,0x0021
    ADD HL,DE
    PUSH HL
    LD (HL),D
    INC HL
    LD (HL),D
    INC HL
    LD (HL),D
L_D0E4:
    CALL L_CAF5
    JP Z,L_D10C
    CALL L_CA5E
    LD DE,0x000F
    CALL L_D0A5
    POP HL
    PUSH HL
    LD E,A
    LD A,C
    SUB (HL)
    INC HL
    LD A,B
    SBC A,(HL)
    INC HL
    LD A,E
    SBC A,(HL)
    JP C,L_D106
    LD (HL),E
    DEC HL
    LD (HL),B
    DEC HL
    LD (HL),C
L_D106:
    CALL L_CC2D
    JP L_D0E4
L_D10C:
    POP HL
    RET
    LD HL,(BdosBase+0x033D)
    LD DE,0x0020
    CALL L_D0A5
    LD HL,0x0021
    ADD HL,DE
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    LD (HL),A
    RET
L_D121:
    LD HL,(BdosBase+0x0DA9)
    LD A,(BdosBase+0x033C)
    LD C,A
    CALL L_C9EA
    PUSH HL
    EX DE,HL
    CALL L_C859
    POP HL
    CALL Z,L_C847
    LD A,L
    RRA
    RET C
    LD HL,(BdosBase+0x0DA9)
    LD C,L
    LD B,H
    CALL L_CA0B
    LD (BdosBase+0x0DA9),HL
    JP L_CBA3
L_D145:
    LD A,(BdosBase+0x0DD0)
    LD HL,BdosBase+0x033C
    CP (HL)
    RET Z
    LD (HL),A
    JP L_D121
L_D151:
    LD A,0xFF
    LD (BdosBase+0x0DD8),A
    LD HL,(BdosBase+0x033D)
    LD A,(HL)
    AND 0x1F
    DEC A
    LD (BdosBase+0x0DD0),A
    CP 0x1E
    JP NC,L_D175
    LD A,(BdosBase+0x033C)
    LD (BdosBase+0x0DD9),A
    LD A,(HL)
    LD (BdosBase+0x0DDA),A
    AND 0xE0
    LD (HL),A
    CALL L_D145
L_D175:
    LD A,(BdosBase+0x033B)
    LD HL,(BdosBase+0x033D)
    OR (HL)
    LD (HL),A
    RET
    LD A,0x22
    JP L_C801
    LD HL,0x0000
    CALL L_D333
    LD (BdosBase+0x0DA9),HL
    XOR A
IF BdosPaged
; The C: machines keep the directory drive: the store is NOPs, as the boot images' cold-boot drive patch makes it.
    DEFS 3,0
ELSE
    LD (BdosBase+0x033C),A
ENDIF
    LD HL,0x0080
    LD (BdosBase+0x0DAB),HL
    CALL L_CADA
    JP L_D121
    CALL L_CA72
    CALL L_D151
    JP L_CD51
    CALL L_D151
    JP L_CDA2
    LD C,0x00
    EX DE,HL
    LD A,(HL)
    CP 0x3F
    JP Z,L_D1C2
    CALL L_C9A6
    LD A,(HL)
    CP 0x3F
    CALL NZ,L_CA72
    CALL L_D151
    LD C,0x0F
L_D1C2:
    CALL L_CC18
    JP L_CAE9
    LD HL,(BdosBase+0x0DD3)
    LD (BdosBase+0x033D),HL
    CALL L_D151
    CALL L_CC2D
    JP L_CAE9
    CALL L_D151
    CALL L_CC9C
    JP L_CC01
    CALL L_D151
    JP L_CEBC
    CALL L_D151
    JP L_CEFE
    CALL L_CA72
    CALL L_D151
    JP L_CE24
    CALL L_D151
    CALL L_CD16
    JP L_CC01
    LD HL,(BdosBase+0x0DA9)
    JP L_D229
    LD A,(BdosBase+0x033C)
    JP L_C801
    EX DE,HL
    LD (BdosBase+0x0DAB),HL
    JP L_CADA
    LD HL,(BdosBase+0x0DB9)
    JP L_D229
    LD HL,(BdosBase+0x0DA7)
    JP L_D229
    CALL L_D151
    CALL L_CD3B
    JP L_CC01
    LD HL,(BdosBase+0x0DB5)
L_D229:
    LD (BdosBase+0x033F),HL
    RET
    LD A,(BdosBase+0x0DD0)
    CP 0xFF
    JP NZ,L_D23B
    LD A,(BdosBase+0x033B)
    JP L_C801
L_D23B:
    AND 0x1F
    LD (BdosBase+0x033B),A
    RET
    CALL L_D151
    JP L_D093
    CALL L_D151
    JP L_D09C
    CALL L_D151
    JP L_D0D2
    LD HL,(BdosBase+0x033D)
    LD A,L
    CPL
    LD E,A
    LD A,H
    CPL
    LD HL,(BdosBase+0x0DA9)
    AND H
    LD D,A
    LD A,L
    AND E
    LD E,A
    LD HL,(BdosBase+0x0DA7)
    EX DE,HL
    LD (BdosBase+0x0DA9),HL
    LD A,L
    AND E
    LD L,A
    LD A,H
    AND D
    LD H,A
    LD (BdosBase+0x0DA7),HL
    RET
    LD A,(BdosBase+0x0DD8)
    OR A
    JP Z,L_D291
    LD HL,(BdosBase+0x033D)
    LD (HL),0x00
    LD A,(BdosBase+0x0DDA)
    OR A
    JP Z,L_D291
    LD (HL),A
    LD A,(BdosBase+0x0DD9)
    LD (BdosBase+0x0DD0),A
    CALL L_D145
L_D291:
    LD HL,(BdosBase+0x0309)
    LD SP,HL
    LD HL,(BdosBase+0x033F)
    LD A,L
    LD B,H
    RET
    CALL L_D151
    LD A,0x02
    LD (BdosBase+0x0DCF),A
    LD C,0x00
    CALL L_D007
    CALL Z,L_CF03
    RET
    DB 0xE5,0x00,0x00,0x00,0x00,0x80,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00 ; data
    DB 0x00,0x00,0x00,0x00 ; data
