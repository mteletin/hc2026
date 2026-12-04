; Whole-package structural validation ONLY -- NOT AUTHENTICATION or install.
; Caller must compare NAME/VERSION/TARGET against the signed index, authenticate
; the file, and implement installation separately. SHA pointers are unverified.
; HL=input, BC=size; readable non-wrapping range disjoint from code, scratch,
; outputs and stack. No writes to input or files. Static workspace: not reentrant.
; A=0 success, A=1 failure; clobbers all registers. Validator outputs are
; unchanged on failure. Body ranges include DATA and ENDFILE lines, end exclusive.
; Requires package.inc, package.line.inc, package.file.inc, package.body.inc,
; and package.hex.inc. Pointers refer to the original input.
update_package_validate:
    call update_package_metadata
    or a
    jp nz,upv_bad
    ld hl,(update_package_metadata_name)
    ld (upv_name),hl
    ld a,(update_package_metadata_name_len)
    ld (upv_name_len),a
    ld c,a
    ld b,0
    ld de,upv_name_buffer
    ldir
    xor a
    ld (de),a
    ld hl,(update_package_metadata_version)
    ld (upv_version),hl
    ld a,(update_package_metadata_version_len)
    ld (upv_version_len),a
    ld hl,(update_package_metadata_target)
    ld (upv_target),hl
    ld a,(update_package_metadata_target_len)
    ld (upv_target_len),a
    ld hl,(update_package_metadata_cursor)
    ld bc,(update_package_metadata_remaining)
    ld de,upv_name_buffer
    call upv_file
    or a
    jp nz,upv_bad
    ld hl,(update_package_file_size)
    ld (upv_main_size),hl
    ld hl,(update_package_file_sha_pointer)
    ld (upv_main_sha),hl
    ld hl,(upv_body_start)
    ld (upv_main_start),hl
    ld hl,(update_package_body_cursor)
    ld (upv_main_end),hl
    ld bc,(update_package_body_remaining)
    ld de,upv_help_name
    call upv_file
    or a
    jp nz,upv_bad
    ld hl,(update_package_file_size)
    ld (upv_help_size),hl
    ld hl,(update_package_file_sha_pointer)
    ld (upv_help_sha),hl
    ld hl,(upv_body_start)
    ld (upv_help_start),hl
    ld hl,(update_package_body_cursor)
    ld (upv_help_end),hl
    ld bc,(update_package_body_remaining)
    call update_package_line
    or a
    jp nz,upv_bad
    ld a,b
    cp 3
    jp nz,upv_bad
    ld a,(de)
    cp 'E'
    jp nz,upv_bad
    inc de
    ld a,(de)
    cp 'N'
    jp nz,upv_bad
    inc de
    ld a,(de)
    cp 'D'
    jp nz,upv_bad
    ld hl,(update_package_line_remaining)
    ld a,h
    or l
    jp nz,upv_bad
    ld hl,upv_fields
    ld de,update_package_validate_name
    ld bc,upv_fields_end-upv_fields
    ldir
    xor a
    ret
upv_bad:
    ld a,1
    or a
    ret
; Parse FILE line and body; DE expected NUL name.
upv_file:
    push de
    call update_package_line
    or a
    jr nz,upv_file_bad
    ld (upv_cursor),hl
    ld (upv_body_start),hl
    ex de,hl
    pop de
    call update_package_file
    or a
    ret nz
    ; line reader cursor must be saved separately before file parser clobbers it.
    ld hl,(upv_cursor)
    ld bc,(update_package_line_remaining)
    ld de,(update_package_file_size)
    jp update_package_body
upv_file_bad:
    pop de
    ld a,1
    ret
upv_help_name: db "HELP.TXT",0
upv_name_buffer: ds 13
upv_cursor: dw 0
upv_body_start: dw 0
upv_fields:
upv_name: dw 0
upv_name_len: db 0
upv_version: dw 0
upv_version_len: db 0
upv_target: dw 0
upv_target_len: db 0
upv_main_size: dw 0
upv_main_sha: dw 0
upv_main_start: dw 0
upv_main_end: dw 0
upv_help_size: dw 0
upv_help_sha: dw 0
upv_help_start: dw 0
upv_help_end: dw 0
upv_fields_end:
update_package_validate_name: dw 0
update_package_validate_name_len: db 0
update_package_validate_version: dw 0
update_package_validate_version_len: db 0
update_package_validate_target: dw 0
update_package_validate_target_len: db 0
update_package_validate_main_size: dw 0
update_package_validate_main_sha: dw 0
update_package_validate_main_start: dw 0
update_package_validate_main_end: dw 0
update_package_validate_help_size: dw 0
update_package_validate_help_sha: dw 0
update_package_validate_help_start: dw 0
update_package_validate_help_end: dw 0
