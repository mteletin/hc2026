; INDEX.PKG v1 header check only. This is NOT a complete index parser.
; HL = address of a contiguous line including CRLF, BC = exact byte count.
; The caller must ensure that the buffer is readable without address wrap.
; Returns A=0 for the exact header, A=1 otherwise. Clobbers AF, BC, DE, HL.
; File reading, row validation and authenticity verification are caller duties.
update_index_header:
    ld a,b
    or a
    jr nz,update_index_header_bad
    ld a,c
    cp 13
    jr nz,update_index_header_bad
    ld de,update_index_header_text
    ld b,13
update_index_header_loop:
    ld a,(de)
    cp (hl)
    jr nz,update_index_header_bad
    inc de
    inc hl
    djnz update_index_header_loop
    xor a
    ret
update_index_header_bad:
    ld a,1
    ret
update_index_header_text:
    db "INDEX.PKG 1",13,10

; Lex one PACKAGE line only; this does not validate field meanings or verify
; any signature. HL = line, BC = exact byte count (including CRLF); the caller
; guarantees a readable buffer without address wrap. Maximum count is 255.
; Returns A=0 on success, A=1 on failure. Clobbers AF, BC, DE, HL.
; update_index_field_ptrs holds six little-endian token start addresses and
; update_index_field_lengths holds their six byte lengths, in row order.
; Lengths are all zero on failure; pointers are only meaningful on success.
; Uses writable static workspace and is not reentrant.
update_index_fields:
    push hl
    push bc
    call update_index_fields_clear
    pop bc
    pop hl
    ld a,b
    or a
    jp nz,update_index_fields_bad
    ld a,c
    cp 9
    jp c,update_index_fields_bad
    ld b,c
    ld de,update_index_fields_keyword
    ld c,7
update_index_fields_keyword_loop:
    ld a,(de)
    cp (hl)
    jp nz,update_index_fields_bad
    inc de
    inc hl
    dec b
    dec c
    jr nz,update_index_fields_keyword_loop
    ld de,update_index_field_ptrs
    ld (update_index_fields_next_ptr),de
    ld de,update_index_field_lengths
    ld (update_index_fields_next_len),de
    ld a,6
    ld (update_index_fields_left),a
update_index_fields_token:
    ld a,b
    or a
    jp z,update_index_fields_bad
    ld a,(hl)
    cp 32
    jp nz,update_index_fields_bad
    inc hl
    dec b
    ld a,b
    or a
    jp z,update_index_fields_bad
    ; Save the start, then count printable non-space bytes.
    ld de,(update_index_fields_next_ptr)
    ld a,l
    ld (de),a
    inc de
    ld a,h
    ld (de),a
    inc de
    ld (update_index_fields_next_ptr),de
    ld c,0
update_index_fields_char:
    ld a,b
    or a
    jp z,update_index_fields_bad
    ld a,(hl)
    cp 32
    jr z,update_index_fields_end_token
    cp 13
    jr z,update_index_fields_end_token
    cp 33
    jp c,update_index_fields_bad
    cp 127
    jp nc,update_index_fields_bad
    inc hl
    dec b
    inc c
    jr update_index_fields_char
update_index_fields_end_token:
    ld a,c
    or a
    jp z,update_index_fields_bad
    ld de,(update_index_fields_next_len)
    ld (de),a
    inc de
    ld (update_index_fields_next_len),de
    ld a,(update_index_fields_left)
    dec a
    ld (update_index_fields_left),a
    jr nz,update_index_fields_token
    ld a,b
    cp 2
    jp nz,update_index_fields_bad
    ld a,(hl)
    cp 13
    jp nz,update_index_fields_bad
    inc hl
    ld a,(hl)
    cp 10
    jp nz,update_index_fields_bad
    xor a
    ret
update_index_fields_bad:
    call update_index_fields_clear
    ld a,1
    ret
update_index_fields_clear:
    ld hl,update_index_field_lengths
    ld b,6
    xor a
update_index_fields_clear_loop:
    ld (hl),a
    inc hl
    djnz update_index_fields_clear_loop
    ret
update_index_fields_keyword:
    db "PACKAGE"
update_index_field_ptrs:
    dw 0,0,0,0,0,0
update_index_field_lengths:
    db 0,0,0,0,0,0
update_index_fields_next_ptr:
    dw 0
update_index_fields_next_len:
    dw 0
update_index_fields_left:
    db 0

; After update_index_fields succeeds, validate only the sixth field as SHA-256.
; Returns A=0/Z on success, A=1/NZ on failure. Clobbers AF, B, HL.
update_index_sha_field:
    ld a,(update_index_field_lengths+5)
    cp 64
    jr nz,update_index_sha_bad
    ld hl,(update_index_field_ptrs+10)
    ld b,64
update_index_sha_loop:
    ld a,(hl)
    inc hl
    cp '0'
    jr c,update_index_sha_bad
    cp ':'
    jr c,update_index_sha_next
    cp 'A'
    jr c,update_index_sha_bad
    cp 'G'
    jr nc,update_index_sha_bad
update_index_sha_next:
    djnz update_index_sha_loop
    xor a
    ret
update_index_sha_bad:
    ld a,1
    or a
    ret

; After update_index_fields succeeds, check the COM name and its writer-style
; package filename (same stem). The intersection of the COM and portable
; package filename alphabets is uppercase letters, digits, underscore, hyphen.
; This is not a complete index or package validation. Clobbers AF, BC, DE, HL.
; Returns A=0/Z on success, A=1/NZ on failure; uses no static workspace.
update_index_name_path:
    ld a,(update_index_field_lengths)
    cp 5
    jr c,update_index_name_path_bad
    cp 13
    jr nc,update_index_name_path_bad
    ld b,a
    add a,2
    ld c,a
    ld a,(update_index_field_lengths+3)
    cp c
    jr nz,update_index_name_path_bad
    ld a,b
    sub 4
    ld b,a
    ld hl,(update_index_field_ptrs)
    ld de,(update_index_field_ptrs+6)
update_index_name_path_stem:
    ld a,(de)
    cp (hl)
    jr nz,update_index_name_path_bad
    cp '0'
    jr c,update_index_name_path_punct
    cp ':'
    jr c,update_index_name_path_next
    cp 'A'
    jr c,update_index_name_path_punct
    cp '['
    jr c,update_index_name_path_next
update_index_name_path_punct:
    cp '_'
    jr z,update_index_name_path_next
    cp '-'
    jr nz,update_index_name_path_bad
update_index_name_path_next:
    inc hl
    inc de
    djnz update_index_name_path_stem
    ; Compare each suffix exactly; lengths above bound all reads.
    ld bc,update_index_name_suffix
    call update_index_name_path_suffix
    jr nz,update_index_name_path_bad
    ex de,hl
    ld bc,update_index_path_suffix
    call update_index_name_path_suffix
    jr nz,update_index_name_path_bad
    xor a
    ret
update_index_name_path_bad:
    ld a,1
    or a
    ret
; HL points to input; BC points to a zero-terminated suffix.
update_index_name_path_suffix:
    ld a,(bc)
    or a
    ret z
    cp (hl)
    ret nz
    inc bc
    inc hl
    jr update_index_name_path_suffix
update_index_name_suffix:
    db ".COM",0
update_index_path_suffix:
    db ".HCPKG",0
