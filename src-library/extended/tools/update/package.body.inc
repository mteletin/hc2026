; Validate one FILE body, without writing a file or authenticating it.
; HL=first line, BC=available bytes, DE=declared decoded size (0..65535).
; A=0: body_cursor/body_remaining identify the next line, body_count is
; decoded size. A=1: those three output words are unchanged. Other registers
; and flags are clobbered. Requires package.line.inc and package.hex.inc.
; Input range must be readable and disjoint from code, all private scratch,
; outputs and stack; exclusive end must not wrap (as for the line reader).
; Static scratch and decoder buffer make this routine non-reentrant. Writes
; are limited to its private scratch, the line reader's scratch, and stack.
update_package_body:
    ld (update_package_body_expected),de
    ld (update_package_body_work_cursor),hl
    ld (update_package_body_work_remaining),bc
    ld hl,0
    ld (update_package_body_work_count),hl
update_package_body_loop:
    ld hl,(update_package_body_work_cursor)
    ld bc,(update_package_body_work_remaining)
    call update_package_line
    or a
    jp nz,update_package_body_fail
    ld (update_package_body_work_cursor),hl
    ld hl,(update_package_line_remaining)
    ld (update_package_body_work_remaining),hl
    ex de,hl
    ; HL points at the line, B is its length.
    ld a,b
    cp 7
    jr nz,update_package_body_data
    push hl
    ld de,update_package_body_end_text
    ld c,7
update_package_body_end_compare:
    ld a,(de)
    cp (hl)
    jr nz,update_package_body_not_end
    inc de
    inc hl
    dec c
    jr nz,update_package_body_end_compare
    pop hl
    ld hl,(update_package_body_work_count)
    ld de,(update_package_body_expected)
    or a
    sbc hl,de
    jr nz,update_package_body_fail
    ld hl,(update_package_body_work_cursor)
    ld (update_package_body_cursor),hl
    ld hl,(update_package_body_work_remaining)
    ld (update_package_body_remaining),hl
    ld hl,(update_package_body_work_count)
    ld (update_package_body_count),hl
    xor a
    ret
update_package_body_not_end:
    pop hl
update_package_body_data:
    ld a,b
    cp 7
    jr c,update_package_body_fail
    push bc
    ld de,update_package_body_data_text
    ld c,5
update_package_body_prefix:
    ld a,(de)
    cp (hl)
    jr nz,update_package_body_bad_prefix
    inc de
    inc hl
    dec c
    jr nz,update_package_body_prefix
    pop bc
    ld a,b
    sub 5
    ld b,a
    ; Save length across decoder, which clobbers all argument registers.
    rrca
    ld (update_package_body_length),a
    ld de,update_package_body_buffer
    ld c,32
    call update_package_hex
    or a
    jr nz,update_package_body_fail
    ld a,(update_package_body_length)
    ld e,a
    ld d,0
    ld hl,(update_package_body_work_count)
    add hl,de
    jr c,update_package_body_fail
    ld (update_package_body_work_count),hl
    jp update_package_body_loop
update_package_body_bad_prefix:
    pop bc
update_package_body_fail:
    ld a,1
    ret
update_package_body_end_text: db "ENDFILE"
update_package_body_data_text: db "DATA "
update_package_body_cursor: dw 0
update_package_body_remaining: dw 0
update_package_body_count: dw 0
update_package_body_expected: dw 0
update_package_body_work_cursor: dw 0
update_package_body_work_remaining: dw 0
update_package_body_work_count: dw 0
update_package_body_length: db 0
update_package_body_buffer: ds 32
