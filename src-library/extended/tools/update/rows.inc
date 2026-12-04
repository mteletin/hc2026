; Bounded INDEX.PKG iterator. Assemble alongside index.inc. Static workspace,
; not reentrant. Caller guarantees [HL,HL+BC) readable without address wrap
; and immutable until iteration ends. No authenticity verification is done.
; open: HL=buffer, BC=length. A=0/Z only after the entire index validates;
; A=1/NZ on failure, which disables next. Clobbers AF,BC,DE,HL.
; next: A=0/Z for a row, with index.inc field pointers/lengths valid until
; the next call; A=1/NZ at end or when disabled. Clobbers AF,BC,DE,HL.
; Lexing, name/path, target, size, ordering and SHA are checked.
; Version remains a printable token; authenticity is not checked.
update_rows_open:
    xor a
    ld (update_rows_enabled),a
    ld (update_rows_previous_len),a
    ld a,b
    or a
    jr nz,update_rows_header_size_ok
    ld a,c
    cp 13
    jr c,update_rows_fail
update_rows_header_size_ok:
    push hl
    push bc
    ld bc,13
    call update_index_header
    pop bc
    pop hl
    or a
    jr nz,update_rows_fail
    ld de,13
    add hl,de
    ld a,c
    sub 13
    ld c,a
    ld a,b
    sbc a,0
    ld b,a
    ld (update_rows_start),hl
    ld (update_rows_start_count),bc
    ld (update_rows_cursor),hl
    ld (update_rows_count),bc
update_rows_validate:
    ld bc,(update_rows_count)
    ld a,b
    or c
    jr z,update_rows_ready
    call update_rows_scan
    or a
    jr nz,update_rows_fail
    jr update_rows_validate
update_rows_ready:
    xor a
    ld (update_rows_previous_len),a
    ld hl,(update_rows_start)
    ld (update_rows_cursor),hl
    ld bc,(update_rows_start_count)
    ld (update_rows_count),bc
    ld a,1
    ld (update_rows_enabled),a
    xor a
    ret
update_rows_fail:
    xor a
    ld (update_rows_enabled),a
    ld a,1
    or a
    ret
update_rows_next:
    ld a,(update_rows_enabled)
    or a
    jr z,update_rows_fail
    ld bc,(update_rows_count)
    ld a,b
    or c
    jr z,update_rows_fail
    call update_rows_scan
    or a
    jr nz,update_rows_fail
    xor a
    ret
; Find LF within remaining bytes and within lexer's 255-byte limit.
update_rows_scan:
    ld hl,(update_rows_cursor)
    push hl
    ld e,0
update_rows_scan_loop:
    ld a,b
    or c
    jr z,update_rows_scan_bad
    ld a,e
    cp 255
    jr z,update_rows_scan_bad
    ld a,(hl)
    inc hl
    dec bc
    inc e
    cp 10
    jr nz,update_rows_scan_loop
    ld (update_rows_cursor),hl
    ld (update_rows_count),bc
    pop hl
    ld c,e
    ld b,0
    call update_index_fields
    or a
    ret nz
    call update_index_name_path
    or a
    ret nz
    call update_index_sha_field
    or a
    ret nz
    call update_rows_target_size
    or a
    ret nz
    jp update_rows_order
update_rows_scan_bad:
    pop hl
    ld a,1
    or a
    ret
update_rows_enabled: db 0
update_rows_start: dw 0
update_rows_start_count: dw 0
update_rows_cursor: dw 0
update_rows_count: dw 0

; Exact target and canonical nonnegative signed 32-bit decimal size.
update_rows_target_size:
    ld a,(update_index_field_lengths+2)
    cp 14
    jr nz,update_rows_semantic_bad
    ld hl,(update_index_field_ptrs+4)
    ld de,update_rows_target
    ld b,14
update_rows_target_loop:
    ld a,(de)
    cp (hl)
    jr nz,update_rows_semantic_bad
    inc de
    inc hl
    djnz update_rows_target_loop
    ld a,(update_index_field_lengths+4)
    or a
    jr z,update_rows_semantic_bad
    cp 11
    jr nc,update_rows_semantic_bad
    ld b,a
    ld hl,(update_index_field_ptrs+8)
    cp 1
    jr z,update_rows_size_digits
    ld a,(hl)
    cp '0'
    jr z,update_rows_semantic_bad
update_rows_size_digits:
    ld a,(hl)
    cp '0'
    jr c,update_rows_semantic_bad
    cp ':'
    jr nc,update_rows_semantic_bad
    inc hl
    djnz update_rows_size_digits
    ld a,(update_index_field_lengths+4)
    cp 10
    jr nz,update_rows_semantic_good
    ld hl,(update_index_field_ptrs+8)
    ld de,update_rows_max_size
    ld b,10
update_rows_size_max_loop:
    ld a,(de)
    cp (hl)
    jr c,update_rows_semantic_bad
    jr nz,update_rows_semantic_good
    inc hl
    inc de
    djnz update_rows_size_max_loop
update_rows_semantic_good:
    xor a
    ret
update_rows_semantic_bad:
    ld a,1
    or a
    ret
update_rows_target: db "extended-cpm22"
update_rows_max_size: db "2147483647"

; Compare full COM names ordinally, including the suffix. Previous pointers
; refer to the immutable input buffer and lengths bound every read.
update_rows_order:
    ld a,(update_rows_previous_len)
    or a
    jr z,update_rows_order_save
    ld b,a
    ld a,(update_index_field_lengths)
    ld c,a
    ld hl,(update_rows_previous)
    ld de,(update_index_field_ptrs)
update_rows_order_loop:
    ld a,b
    or a
    jr z,update_rows_order_shorter
    ld a,c
    or a
    jr z,update_rows_semantic_bad
    ld a,(de)
    cp (hl)
    jr c,update_rows_semantic_bad
    jr nz,update_rows_order_save
    inc hl
    inc de
    dec b
    dec c
    jr update_rows_order_loop
update_rows_order_shorter:
    ld a,c
    or a
    jr z,update_rows_semantic_bad
update_rows_order_save:
    ld hl,(update_index_field_ptrs)
    ld (update_rows_previous),hl
    ld a,(update_index_field_lengths)
    ld (update_rows_previous_len),a
    xor a
    ret
update_rows_previous: dw 0
update_rows_previous_len: db 0
