; PKG.DB v1 whole-file validation and bounded lookup. Standalone module; it
; uses no other include. Static workspace, not reentrant. The caller
; guarantees [HL,HL+BC) is readable without address wrap and immutable until
; the final pkgdb_lookup returns. No authenticity verification is done.
; open: HL=buffer, BC=exact byte count. The entire file is validated before
; the result: the 9-byte header "PKGDB 1\r\n" followed by zero or more CRLF
; rows "NAME VERSION SHA256" separated by single spaces. NAME is 5..12 bytes:
; a 1..8 byte stem of A-Z 0-9 _ - plus the exact suffix ".COM". VERSION is
; 1..32 bytes, all characters 33..126. SHA256 is exactly 64 characters 0-9
; A-F. Names are strictly ascending in ordinal (byte) order and distinct. A
; header-only 9-byte file is the valid empty database. A=0/Z on success;
; A=1/NZ on any violation (short or bad buffer, bad header, truncation, no
; final CRLF, bad field, duplicate or reversed name), which disables lookup.
; Clobbers AF, BC, DE, HL.
; lookup: HL=name pointer, A=name length. Legal only after open succeeds.
; Found: A=0/Z and (pkgdb_version_ptr) DW plus (pkgdb_version_len) DB hold the
; row's version. Absent: A=1/NZ. Clobbers AF, BC, DE, HL.
pkgdb_open:
    ld a,0
    ld (pkgdb_enabled),a
    ld (pkgdb_previous_len),a
    ld (pkgdb_name_len),a
    ld (pkgdb_version_len),a
    ld (pkgdb_sha_len),a
    ld a,b
    or a
    jp nz,pkgdb_open_header_ready
    ld a,c
    cp 9
    jp c,pkgdb_open_fail
pkgdb_open_header_ready:
    push hl
    push bc
    ld bc,9
    call pkgdb_header
    or a
    jp nz,pkgdb_open_header_fail
    pop bc
    pop hl
    ld de,9
    add hl,de
    ld a,c
    sub 9
    ld c,a
    ld a,b
    sbc a,0
    ld b,a
    ld (pkgdb_start),hl
    ld (pkgdb_start_count),bc
    ld (pkgdb_cursor),hl
    ld (pkgdb_count),bc
pkgdb_open_validate:
    ld bc,(pkgdb_count)
    ld a,b
    or c
    jp z,pkgdb_open_done
    ld hl,(pkgdb_cursor)
    call pkgdb_scan_row
    jp nz,pkgdb_open_fail
    jp pkgdb_open_validate
pkgdb_open_done:
    xor a
    ld (pkgdb_previous_len),a
    ld hl,(pkgdb_start)
    ld (pkgdb_cursor),hl
    ld bc,(pkgdb_start_count)
    ld (pkgdb_count),bc
    ld a,1
    ld (pkgdb_enabled),a
    xor a
    ret
pkgdb_open_header_fail:
    pop bc
    pop hl
pkgdb_open_fail:
    ld a,0
    ld (pkgdb_enabled),a
    ld a,1
    or a
    ret
pkgdb_lookup:
    ld (pkgdb_query_len),a
    ld (pkgdb_query),hl
    ld a,(pkgdb_enabled)
    or a
    jp z,pkgdb_lookup_notfound
    xor a
    ld (pkgdb_previous_len),a
    ld hl,(pkgdb_start)
    ld (pkgdb_cursor),hl
    ld bc,(pkgdb_start_count)
    ld (pkgdb_count),bc
pkgdb_lookup_next:
    ld bc,(pkgdb_count)
    ld a,b
    or c
    jp z,pkgdb_lookup_notfound
    ld hl,(pkgdb_cursor)
    ld hl,(pkgdb_cursor)
    call pkgdb_scan_row
    jp nz,pkgdb_lookup_invalidate
    ld a,(pkgdb_query_len)
    ld b,a
    ld a,(pkgdb_name_len)
    cp b
    jp nz,pkgdb_lookup_next
    ld hl,(pkgdb_name_ptr)
    ld de,(pkgdb_query)
pkgdb_lookup_compare:
    ld a,b
    or a
    ret z
    ld a,(de)
    cp (hl)
    jp nz,pkgdb_lookup_next
    inc hl
    inc de
    dec b
    jp pkgdb_lookup_compare
pkgdb_lookup_invalidate:
    xor a
    ld (pkgdb_enabled),a
pkgdb_lookup_notfound:
    ld a,1
    or a
    ret
; Scan one CRLF-terminated row from the static cursor. Validates every field
; and the name ordering; on success the cursor/count statics point at the next
; row and the name/version/SHA statics describe the row just consumed.
pkgdb_scan_row:
    push hl
    ld e,0
pkgdb_scan_row_loop:
    ld a,b
    or c
    jp z,pkgdb_scan_bad
    ld a,e
    cp 255
    jp z,pkgdb_scan_bad
    ld a,(hl)
    inc hl
    dec bc
    inc e
    cp 10
    jp nz,pkgdb_scan_row_loop
    ld (pkgdb_cursor),hl
    ld (pkgdb_count),bc
    pop hl
    ld b,e
    ld c,0
    call pkgdb_parse_row
    jp nz,pkgdb_field_bad
    call pkgdb_validate_name
    jp nz,pkgdb_field_bad
    call pkgdb_validate_version
    jp nz,pkgdb_field_bad
    call pkgdb_validate_sha
    jp nz,pkgdb_field_bad
    jp pkgdb_check_order
pkgdb_scan_bad:
    pop hl
    ld a,1
    or a
    ret
; Lex exactly three space-separated tokens; the line is [HL,HL+BC) and the
; caller guarantees it is readable. Name/version/SHA ptr+len statics are set
; on success and cleared on failure. Clobbers AF, BC, DE, HL.
pkgdb_parse_row:
    push hl
    push bc
    call pkgdb_clear_row
    pop bc
    pop hl
    ld a,b
    cp 9
    jp c,pkgdb_parse_bad
    ld de,pkgdb_name_ptr
    ld (pkgdb_next_ptr),de
    ld de,pkgdb_name_len
    ld (pkgdb_next_len),de
    ld a,3
    ld (pkgdb_tokens_left),a
pkgdb_parse_token:
    ld a,b
    or a
    jp z,pkgdb_parse_bad
    ld de,(pkgdb_next_ptr)
    ld a,l
    ld (de),a
    inc de
    ld a,h
    ld (de),a
    inc de
    inc de
    ld (pkgdb_next_ptr),de
    ld c,0
pkgdb_parse_char:
    ld a,b
    or a
    jp z,pkgdb_parse_bad
    ld a,(hl)
    cp 32
    jp z,pkgdb_parse_end_token
    cp 13
    jp z,pkgdb_parse_end_token
    cp 33
    jp c,pkgdb_parse_bad
    cp 127
    jp nc,pkgdb_parse_bad
    inc hl
    dec b
    inc c
    jp pkgdb_parse_char
pkgdb_parse_end_token:
    ld a,c
    or a
    jp z,pkgdb_parse_bad
    ld de,(pkgdb_next_len)
    ld (de),a
    inc de
    inc de
    inc de
    ld (pkgdb_next_len),de
    ld a,(pkgdb_tokens_left)
    dec a
    ld (pkgdb_tokens_left),a
    jp z,pkgdb_parse_last
    ld a,(hl)
    cp 32
    jp nz,pkgdb_parse_bad
    inc hl
    dec b
    jp pkgdb_parse_token
pkgdb_parse_last:
    ld a,b
    cp 2
    jp nz,pkgdb_parse_bad
    ld a,(hl)
    cp 13
    jp nz,pkgdb_parse_bad
    inc hl
    ld a,(hl)
    cp 10
    jp nz,pkgdb_parse_bad
    xor a
    ret
pkgdb_parse_bad:
    call pkgdb_clear_row
    ld a,1
    or a
    ret
pkgdb_clear_row:
    ld hl,pkgdb_name_ptr
    ld (pkgdb_name_ptr),hl
    ld (pkgdb_version_ptr),hl
    ld (pkgdb_sha_ptr),hl
    ld hl,pkgdb_name_len
    xor a
    ld (pkgdb_name_len),a
    ld (pkgdb_version_len),a
    ld (pkgdb_sha_len),a
    ret
; NAME: 5..12 bytes; 1..8 byte stem of A-Z 0-9 _ - plus the exact ".COM".
pkgdb_validate_name:
    ld a,(pkgdb_name_len)
    cp 5
    jp c,pkgdb_field_bad
    cp 13
    jp nc,pkgdb_field_bad
    ld b,a
    ld hl,(pkgdb_name_ptr)
pkgdb_validate_stem:
    ld a,b
    cp 4
    jp z,pkgdb_validate_suffix
    ld a,(hl)
    inc hl
    cp '0'
    jp c,pkgdb_validate_punct
    cp ':'
    jp c,pkgdb_validate_stem_next
    cp 'A'
    jp c,pkgdb_validate_punct
    cp '['
    jp c,pkgdb_validate_stem_next
pkgdb_validate_punct:
    cp '_'
    jp z,pkgdb_validate_stem_next
    cp '-'
    jp nz,pkgdb_field_bad
pkgdb_validate_stem_next:
    dec b
    jp pkgdb_validate_stem
pkgdb_validate_suffix:
    ld bc,pkgdb_name_suffix
    call pkgdb_compare_suffix
    jp nz,pkgdb_field_bad
    xor a
    ret
pkgdb_field_bad:
    ld a,1
    or a
    ret
; VERSION: 1..32 bytes; the lex pass already restricted characters to 33..126.
pkgdb_validate_version:
    ld a,(pkgdb_version_len)
    or a
    jp z,pkgdb_field_bad
    cp 33
    jp nc,pkgdb_field_bad
    xor a
    ret
; SHA256: exactly 64 characters 0-9 A-F.
pkgdb_validate_sha:
    ld a,(pkgdb_sha_len)
    cp 64
    jp nz,pkgdb_field_bad
    ld hl,(pkgdb_sha_ptr)
    ld b,64
pkgdb_validate_sha_loop:
    ld a,(hl)
    inc hl
    cp '0'
    jp c,pkgdb_field_bad
    cp ':'
    jp c,pkgdb_validate_sha_next
    cp 'A'
    jp c,pkgdb_field_bad
    cp 'G'
    jp nc,pkgdb_field_bad
pkgdb_validate_sha_next:
    djnz pkgdb_validate_sha_loop
    xor a
    ret
; HL points to input; BC points to a zero-terminated suffix.
pkgdb_compare_suffix:
    ld a,(bc)
    or a
    ret z
    cp (hl)
    ret nz
    inc bc
    inc hl
    jp pkgdb_compare_suffix
; Strictly ascending ordinal order over full COM names; rejects duplicates.
pkgdb_check_order:
    ld a,(pkgdb_previous_len)
    or a
    jp z,pkgdb_check_order_save
    ld b,a
    ld a,(pkgdb_name_len)
    ld c,a
    ld hl,(pkgdb_previous)
    ld de,(pkgdb_name_ptr)
pkgdb_check_order_loop:
    ld a,b
    or a
    jp z,pkgdb_order_previous_end
    ld a,c
    or a
    jp z,pkgdb_check_order_bad
    ld a,(de)
    cp (hl)
    jp c,pkgdb_check_order_bad
    jp nz,pkgdb_check_order_save
    inc hl
    inc de
    dec b
    dec c
    jp pkgdb_check_order_loop
pkgdb_order_previous_end:
    ld a,c
    or a
    jp nz,pkgdb_check_order_save
pkgdb_check_order_bad:
    ld a,1
    or a
    ret
pkgdb_check_order_save:
    ld hl,(pkgdb_name_ptr)
    ld (pkgdb_previous),hl
    ld a,(pkgdb_name_len)
    ld (pkgdb_previous_len),a
    xor a
    ret
pkgdb_header:
    ld a,b
    or a
    jp nz,pkgdb_header_bad
    ld a,c
    cp 9
    jp nz,pkgdb_header_bad
    ld de,pkgdb_header_text
    ld b,9
pkgdb_header_loop:
    ld a,(de)
    cp (hl)
    jp nz,pkgdb_header_bad
    inc de
    inc hl
    djnz pkgdb_header_loop
    xor a
    ret
pkgdb_header_bad:
    ld a,1
    or a
    ret
pkgdb_header_text:
    db "PKGDB 1",13,10
pkgdb_name_suffix:
    db ".COM",0
pkgdb_name_ptr: dw 0
pkgdb_name_len: db 0
pkgdb_version_ptr: dw 0
pkgdb_version_len: db 0
pkgdb_sha_ptr: dw 0
pkgdb_sha_len: db 0
pkgdb_previous: dw 0
pkgdb_previous_len: db 0
pkgdb_enabled: db 0
pkgdb_start: dw 0
pkgdb_start_count: dw 0
pkgdb_cursor: dw 0
pkgdb_count: dw 0
pkgdb_next_ptr: dw 0
pkgdb_next_len: dw 0
pkgdb_tokens_left: db 0

pkgdb_query: dw 0
pkgdb_query_len: db 0
