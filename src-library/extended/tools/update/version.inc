; Standalone UPDATE version comparison. Static workspace, not reentrant.
; version_compare: HL=new pointer, B=byte length, DE=installed pointer,
; C=byte length. Each core has exactly three decimal components of 1..8
; digits separated by dots. After the third component any non-digit starts
; an ignored suffix. Leading zeroes are allowed. Both cores must be valid.
; A=0/Z iff new core is strictly newer; A=1/NZ otherwise.
; Clobbers AF, BC, DE, HL. Input ranges must be readable without wrapping.
version_compare:
    push de
    push bc
    ld de,version_new
    call version_parse
    pop bc
    pop hl
    or a
    jp nz,version_not_newer
    ld b,c
    ld de,version_installed
    call version_parse
    or a
    jp nz,version_not_newer
    ld hl,version_new
    ld de,version_installed
    ld b,24
version_compare_loop:
    ld a,(de)
    cp (hl)
    jp c,version_newer
    jp nz,version_not_newer
    inc hl
    inc de
    djnz version_compare_loop
version_not_newer:
    ld a,1
    or a
    ret
version_newer:
    xor a
    ret

; HL=input, B=remaining, DE=24-byte output. Right-align each component
; in eight ASCII digit positions, so bytewise comparison is numeric.
version_parse:
    ld a,3
    ld (version_parts),a
version_part:
    push de
    ld c,0
version_digit_loop:
    ld a,b
    or a
    jp z,version_digits_done
    ld a,(hl)
    cp '0'
    jp c,version_digits_done
    cp '9'+1
    jp nc,version_digits_done
    ld a,c
    cp 8
    jp z,version_parse_fail_pop
    ld a,(hl)
    ld (de),a
    inc de
    inc hl
    dec b
    inc c
    jp version_digit_loop
version_digits_done:
    ld a,c
    or a
    jp z,version_parse_fail_pop
    ; Shift digits right within the eight-byte slot, from the end.
    pop de
    push hl
    push bc
    push de
    ld h,d
    ld l,e
    ld b,0
    add hl,bc
    dec hl
    ex de,hl
    ld hl,7
    add hl,de
    ; DE currently points at last digit; target = start + 7.
    ; Correct target by subtracting digit count minus one.
    ld a,c
    dec a
version_adjust_target:
    or a
    jp z,version_shift
    dec hl
    dec a
    jp version_adjust_target
version_shift:
    ld a,(de)
    ld (hl),a
    dec de
    dec hl
    dec c
    jp nz,version_shift
    ; Fill remaining leading positions with zeroes.
    pop de
    push de
    ld a,l
    sub e
    inc a
    ld c,a
    jp z,version_padding_done
version_padding:
    ld (hl),'0'
    dec hl
    dec c
    jp nz,version_padding
version_padding_done:
    pop de
    ld hl,8
    add hl,de
    ex de,hl
    pop bc
    pop hl
    ld a,(version_parts)
    dec a
    ld (version_parts),a
    jp z,version_parse_ok
    ld a,b
    or a
    jp z,version_parse_fail
    ld a,(hl)
    cp '.'
    jp nz,version_parse_fail
    inc hl
    dec b
    jp version_part
version_parse_fail_pop:
    pop de
version_parse_fail:
    ld a,1
    or a
    ret
version_parse_ok:
    xor a
    ret
version_parts: db 0
version_new: ds 24
version_installed: ds 24
