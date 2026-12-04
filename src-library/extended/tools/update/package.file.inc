; Validate one printable HCPKG FILE line. HL=line, B=length (1..128),
; DE=NUL-terminated expected name. A=0 success, A=1 failure.
; Success publishes size and pointer into the line; failure leaves both intact.
; Clobbers AF, BC, DE, HL and flags. Not reentrant. The line range must be
; readable and disjoint from code, outputs and stack; exclusive end must not
; wrap. Expected name must have readable bytes through its NUL, or at least
; 13 readable bytes if longer; it must not overlap outputs or stack.
update_package_file:
    ld a,b
    or a
    jp z,update_package_file_fail
    cp 129
    jp nc,update_package_file_fail
    push hl
    push bc
    ld c,b
    ld b,0
    add hl,bc
    pop bc
    pop hl
    jp c,update_package_file_fail
    ; Minimum is FILE + space, one name, space, digit, space, 64 hex.
    ld a,b
    cp 73
    jp c,update_package_file_fail
    ld a,(hl)
    cp 'F'
    jp nz,update_package_file_fail
    inc hl
    ld a,(hl)
    cp 'I'
    jp nz,update_package_file_fail
    inc hl
    ld a,(hl)
    cp 'L'
    jp nz,update_package_file_fail
    inc hl
    ld a,(hl)
    cp 'E'
    jp nz,update_package_file_fail
    inc hl
    ld a,(hl)
    cp ' '
    jp nz,update_package_file_fail
    inc hl
    ld a,b
    sub 5
    ld b,a
    ld c,0
update_package_file_name:
    ld a,(de)
    or a
    jr z,update_package_file_name_end
    inc c
    ld a,c
    cp 13
    jp nc,update_package_file_fail
    ld a,b
    or a
    jp z,update_package_file_fail
    ld a,(de)
    cp 33
    jp c,update_package_file_fail
    cp 127
    jp nc,update_package_file_fail
    cp (hl)
    jp nz,update_package_file_fail
    inc de
    inc hl
    dec b
    jr update_package_file_name
update_package_file_name_end:
    ld a,c
    or a
    jp z,update_package_file_fail
    ld a,b
    cp 67
    jp c,update_package_file_fail
    ld a,(hl)
    cp ' '
    jp nz,update_package_file_fail
    inc hl
    dec b
    ; At most five decimal digits, followed by space and exactly 64 hex.
    ld a,b
    sub 65
    jp z,update_package_file_fail
    cp 6
    jp nc,update_package_file_fail
    ld c,a
    ld de,0
    ld a,(hl)
    cp '0'
    jr nz,update_package_file_digits
    ld a,c
    cp 1
    jp nz,update_package_file_fail
update_package_file_digits:
    ld a,(hl)
    cp '0'
    jp c,update_package_file_fail
    cp '9'+1
    jp nc,update_package_file_fail
    sub '0'
    push hl
    push bc
    push af
    ex de,hl
    add hl,hl
    jr c,update_package_file_overflow
    ld d,h
    ld e,l
    add hl,hl
    jr c,update_package_file_overflow
    add hl,hl
    jr c,update_package_file_overflow
    add hl,de
    jr c,update_package_file_overflow
    pop af
    ld e,a
    ld d,0
    add hl,de
    jr c,update_package_file_overflow_digit
    ex de,hl
    pop bc
    pop hl
    inc hl
    dec c
    jr nz,update_package_file_digits
    ld a,(hl)
    cp ' '
    jp nz,update_package_file_fail
    inc hl
    push hl
    ld b,64
update_package_file_sha:
    ld a,(hl)
    cp '0'
    jr c,update_package_file_sha_bad
    cp '9'+1
    jr c,update_package_file_sha_next
    cp 'A'
    jr c,update_package_file_sha_bad
    cp 'F'+1
    jr nc,update_package_file_sha_bad
update_package_file_sha_next:
    inc hl
    djnz update_package_file_sha
    pop hl
    ld (update_package_file_size),de
    ld (update_package_file_sha_pointer),hl
    xor a
    ret
update_package_file_overflow:
    pop af
update_package_file_overflow_digit:
    pop bc
    pop hl
update_package_file_fail:
    ld a,1
    ret
update_package_file_sha_bad:
    pop hl
    jp update_package_file_fail
update_package_file_size:
    dw 0
update_package_file_sha_pointer:
    dw 0
