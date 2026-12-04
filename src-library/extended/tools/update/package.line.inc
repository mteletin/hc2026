; Bounded HCPKG CRLF line reader. HL=start, BC=available bytes.
; Success: A=0, DE=start, B=printable character count (1..128),
; HL=byte after LF, update_package_line_remaining=unconsumed byte count.
; Failure: A=1; registers/flags otherwise unspecified, remaining unchanged.
; Clobbers AF, BC, DE, HL, flags. Never writes the input. The caller must
; provide readable memory for the declared range, disjoint from this routine,
; its static word and the stack. Not reentrant. A range whose exclusive end
; wraps past FFFF is rejected before any input read (including end=10000).
update_package_line:
    push hl
    add hl,bc
    pop hl
    jr c,update_package_line_fail
    push hl
    ld d,0
update_package_line_loop:
    ld a,b
    or c
    jr z,update_package_line_invalid
    ld a,(hl)
    inc hl
    dec bc
    cp 13
    jr z,update_package_line_cr
    cp 32
    jr c,update_package_line_invalid
    cp 127
    jr nc,update_package_line_invalid
    inc d
    ld a,d
    cp 129
    jr nc,update_package_line_invalid
    jr update_package_line_loop
update_package_line_cr:
    ld a,d
    or a
    jr z,update_package_line_invalid
    ld a,b
    or c
    jr z,update_package_line_invalid
    ld a,(hl)
    cp 10
    jr nz,update_package_line_invalid
    inc hl
    dec bc
    ld (update_package_line_remaining),bc
    ld a,d
    pop de
    ld b,a
    xor a
    ret
update_package_line_invalid:
    pop de
update_package_line_fail:
    ld a,1
    ret
update_package_line_remaining:
    dw 0
