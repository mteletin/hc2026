; HCPKG 1 header check ONLY: this is not a package parser and must not be
; used to decide whether a package is safe to install. The writer emits this
; exact ASCII header, including CRLF. No fields or payload are inspected.
; HL = readable buffer, BC = available bytes. The caller guarantees that the
; buffer does not wrap the address space. Returns A=0/Z if the header is
; present, A=1/NZ otherwise. Clobbers AF, BC, DE, HL; no writes to the input.
update_package_header:
    ld a,b
    or a
    jr nz,update_package_header_compare
    ld a,c
    cp 9
    jr c,update_package_header_bad
update_package_header_compare:
    ld de,update_package_header_text
    ld b,9
update_package_header_loop:
    ld a,(de)
    cp (hl)
    jr nz,update_package_header_bad
    inc de
    inc hl
    djnz update_package_header_loop
    xor a
    ret
update_package_header_bad:
    ld a,1
    or a
    ret
update_package_header_text:
    db "HCPKG 1",13,10

; Envelope only, NOT package validation. HL/BC are the bounded input range;
; update_package_line's non-wrapping, disjoint memory requirements apply.
; Lines are limited to 128 characters. A=0/Z success, A=1/NZ failure.
; On success the name/version/target words point into input and their _len
; bytes give lengths; cursor and remaining describe the unexamined file block.
; Published values are unchanged on failure. Clobbers all registers; static
; workspace makes this routine non-reentrant.
update_package_metadata:
    call update_package_line
    or a
    jp nz,upm_bad
    ld a,b
    cp 7
    jp nz,upm_bad
    push hl
    ld hl,upm_header
    ld c,7
    call upm_prefix
    pop hl
    jp nz,upm_bad
    ld bc,(update_package_line_remaining)
    call update_package_line
    or a
    jp nz,upm_bad
    ld a,b
    cp 10
    jp c,upm_bad
    cp 18
    jp nc,upm_bad
    push hl
    ld hl,upm_name_text
    ld c,5
    call upm_prefix
    pop hl
    jp nz,upm_bad
    ld (upm_name),de
    ld a,b
    ld (upm_name_len),a
    sub 4
    ld c,a
upm_name_loop:
    ld a,(de)
    call upm_name_char
    jp nz,upm_bad
    inc de
    dec c
    jr nz,upm_name_loop
    push hl
    ld hl,upm_ext
    ld c,4
    call upm_prefix
    pop hl
    jp nz,upm_bad
    ld bc,(update_package_line_remaining)
    call update_package_line
    or a
    jp nz,upm_bad
    push hl
    ld hl,upm_version_text
    ld c,8
    call upm_token
    pop hl
    jp nz,upm_bad
    ld (upm_version),de
    ld a,b
    ld (upm_version_len),a
    ld bc,(update_package_line_remaining)
    call update_package_line
    or a
    jp nz,upm_bad
    push hl
    ld hl,upm_target_text
    ld c,7
    call upm_token
    pop hl
    jp nz,upm_bad
    ld (update_package_metadata_target),de
    ld a,b
    ld (update_package_metadata_target_len),a
    ld (update_package_metadata_cursor),hl
    ld hl,(update_package_line_remaining)
    ld (update_package_metadata_remaining),hl
    ld hl,(upm_name)
    ld (update_package_metadata_name),hl
    ld a,(upm_name_len)
    ld (update_package_metadata_name_len),a
    ld hl,(upm_version)
    ld (update_package_metadata_version),hl
    ld a,(upm_version_len)
    ld (update_package_metadata_version_len),a
    xor a
    ret
upm_bad:
    ld a,1
    or a
    ret
; Compare C prefix bytes, advancing DE and subtracting from B.
upm_prefix:
    ld a,(de)
    cp (hl)
    ret nz
    inc hl
    inc de
    dec b
    dec c
    jr nz,upm_prefix
    xor a
    ret
upm_token:
    ld a,b
    cp c
    jr c,upm_token_bad_direct
    jr z,upm_token_bad_direct
    call upm_prefix
    ret nz
    push de
    ld c,b
upm_token_loop:
    ld a,(de)
    cp 33
    jr c,upm_token_bad
    cp 127
    jr nc,upm_token_bad
    inc de
    dec c
    jr nz,upm_token_loop
    pop de
    xor a
    ret
upm_token_bad:
    pop de
upm_token_bad_direct:
    ld a,1
    or a
    ret
upm_name_char:
    cp 'A'
    jr c,upm_digit
    cp 'Z'+1
    jr c,upm_char_ok
upm_digit:
    cp '0'
    jr c,upm_punct
    cp '9'+1
    jr c,upm_char_ok
upm_punct:
    push hl
    push bc
    ld hl,upm_allowed
    ld b,15
upm_find:
    cp (hl)
    jr z,upm_found
    inc hl
    djnz upm_find
    pop bc
    pop hl
    ld a,1
    or a
    ret
upm_found:
    pop bc
    pop hl
upm_char_ok:
    xor a
    ret
upm_header: db "HCPKG 1"
upm_name_text: db "NAME "
upm_version_text: db "VERSION "
upm_target_text: db "TARGET "
upm_ext: db ".COM"
upm_allowed: db "_#$@!%&'(){}^~-"
update_package_metadata_name: dw 0
update_package_metadata_name_len: db 0
update_package_metadata_version: dw 0
update_package_metadata_version_len: db 0
update_package_metadata_target: dw 0
update_package_metadata_target_len: db 0
update_package_metadata_cursor: dw 0
update_package_metadata_remaining: dw 0
upm_name: dw 0
upm_name_len: db 0
upm_version: dw 0
upm_version_len: db 0
