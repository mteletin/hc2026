; Derive an HLP FCB from an HCPKG NAME token, independently of UPDATE.
; HL = readable non-wrapping token, B = total length, DE = writable 12-byte
; FCB. Input and output must be disjoint and not overlap the stack. Returns
; A=0/Z on success, A=1/NZ on failure (destination untouched). Clobbers
; AF, BC, DE, HL; uses stack, no static workspace. Does not install files.
update_package_help:
    ld a,b
    cp 5
    jr c,uph_bad
    cp 13
    jr nc,uph_bad
    sub 4
    ld b,a
    push bc
    push hl
    push de
uph_stem:
    ld a,(hl)
    call uph_char
    jr nz,uph_invalid
    inc hl
    djnz uph_stem
    ld a,(hl)
    cp '.'
    jr nz,uph_invalid
    inc hl
    ld a,(hl)
    cp 'C'
    jr nz,uph_invalid
    inc hl
    ld a,(hl)
    cp 'O'
    jr nz,uph_invalid
    inc hl
    ld a,(hl)
    cp 'M'
    jr nz,uph_invalid
    pop de
    pop hl
    pop bc
    xor a
    ld (de),a
    inc de
    ld c,b
uph_copy:
    ld a,(hl)
    ld (de),a
    inc hl
    inc de
    djnz uph_copy
    ld a,8
    sub c
    jr z,uph_ext
    ld b,a
    ld a,' '
uph_pad:
    ld (de),a
    inc de
    djnz uph_pad
uph_ext:
    ld a,'H'
    ld (de),a
    inc de
    ld a,'L'
    ld (de),a
    inc de
    ld a,'P'
    ld (de),a
    xor a
    ret
uph_invalid:
    pop de
    pop hl
    pop bc
uph_bad:
    ld a,1
    or a
    ret
; Z for writer alphabet only; preserves BC, DE, HL.
uph_char:
    cp '0'
    jr c,uph_punct
    cp ':'
    jr c,uph_yes
    cp 'A'
    jr c,uph_punct
    cp '['
    jr c,uph_yes
uph_punct:
    push hl
    push bc
    ld hl,uph_chars
    ld b,15
uph_char_loop:
    cp (hl)
    jr z,uph_char_done
    inc hl
    djnz uph_char_loop
    or 1
uph_char_done:
    pop bc
    pop hl
    ret
uph_yes:
    xor a
    ret
uph_chars:
    db "_#$@!%&'(){}^~-"
