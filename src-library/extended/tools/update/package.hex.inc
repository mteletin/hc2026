; Decode a contiguous HCPKG DATA hex field.
; HL=source, B=character count, DE=destination, C=capacity (0..32).
; A=0 on success, A=1 on failure. Clobbers AF, BC, DE, HL, flags.
; Source and destination must not overlap; both ranges must be in addressable
; memory (the routine rejects ranges crossing the end of the address space).
; The entire field is checked before any destination byte is written.
update_package_hex:
    ld a,c
    cp 33
    jr nc,update_package_hex_fail
    ld a,b
    or a
    jr z,update_package_hex_fail
    cp 65
    jr nc,update_package_hex_fail
    bit 0,b
    jr nz,update_package_hex_fail
    rrca
    cp c
    jr c,update_package_hex_size_ok
    jr z,update_package_hex_size_ok
    jr update_package_hex_fail
update_package_hex_size_ok:
    ; Check source end without losing the arguments.
    push hl
    push bc
    ld c,b
    ld b,0
    add hl,bc
    pop bc
    pop hl
    jr c,update_package_hex_fail
    ; Check destination end, using the decoded length.
    push hl
    push bc
    push de
    ex de,hl
    ld c,a
    ld b,0
    add hl,bc
    pop de
    pop bc
    pop hl
    jr c,update_package_hex_fail
    push hl
    push bc
update_package_hex_validate:
    ld a,(hl)
    call update_package_hex_digit
    jr c,update_package_hex_invalid
    inc hl
    djnz update_package_hex_validate
    pop bc
    pop hl
update_package_hex_decode:
    ld a,(hl)
    call update_package_hex_digit
    rlca
    rlca
    rlca
    rlca
    ld c,a
    inc hl
    ld a,(hl)
    call update_package_hex_digit
    or c
    ld (de),a
    inc de
    inc hl
    dec b
    djnz update_package_hex_decode
    xor a
    ret
update_package_hex_invalid:
    pop bc
    pop hl
update_package_hex_fail:
    ld a,1
    ret
; Convert ASCII digit in A to nibble; carry indicates invalid.
update_package_hex_digit:
    cp '0'
    jr c,update_package_hex_bad_digit
    cp '9'+1
    jr c,update_package_hex_decimal
    cp 'A'
    jr c,update_package_hex_bad_digit
    cp 'F'+1
    jr nc,update_package_hex_bad_digit
    sub 'A'-10
    or a
    ret
update_package_hex_decimal:
    sub '0'
    or a
    ret
update_package_hex_bad_digit:
    scf
    ret
