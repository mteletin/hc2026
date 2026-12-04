; Compare validated package identity with the current validated index row.
; Call only after update_package_validate succeeds and update_rows_next returns
; a row. All pointer/length ranges must remain readable, bounded and non-wrapping
; for this call. This checks identity only: it does not authenticate either input.
; Does not modify fields or their contents. A=0 exact match, A=1 mismatch;
; clobbers AF, BC, DE, HL. Uses stack; no static workspace.
update_package_match:
    ld a,(update_package_validate_name_len)
    ld hl,update_index_field_lengths
    cp (hl)
    jr nz,pm_bad
    ld b,a
    ld hl,(update_package_validate_name)
    ld de,(update_index_field_ptrs)
    call pm_compare
    jr nz,pm_bad
    ld a,(update_package_validate_version_len)
    ld hl,update_index_field_lengths+1
    cp (hl)
    jr nz,pm_bad
    ld b,a
    ld hl,(update_package_validate_version)
    ld de,(update_index_field_ptrs+2)
    call pm_compare
    jr nz,pm_bad
    ld a,(update_package_validate_target_len)
    ld hl,update_index_field_lengths+2
    cp (hl)
    jr nz,pm_bad
    ld b,a
    ld hl,(update_package_validate_target)
    ld de,(update_index_field_ptrs+4)
    call pm_compare
    jr nz,pm_bad
    xor a
    ret
pm_bad:
    ld a,1
    or a
    ret
; B bytes at HL and DE, including the zero-length case; Z iff equal. Private
; labels carry the pm_ prefix so this file never collides with package.inc's
; upm_ labels when both are assembled into one program.
pm_compare:
    ld a,b
    or a
    ret z
pm_loop:
    ld a,(de)
    cp (hl)
    ret nz
    inc de
    inc hl
    djnz pm_loop
    xor a
    ret
