; ===========================================================================
; e3d.units.asm -- the HC2000 3D engine: whether the compute units are free
;
; What it is:  e3d_units_free, which e3d_init asks before it takes the units:
;              a side process (hc2000-side-processes) may hold one.
; Builds:      part of E3D_CODE (e3d.inc), after the units' job images, so it
;              moves nothing a program keeps below 8000h with them.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; e3d_units_free: units 1-16 asked (QUERY); CF = 1, A = E3D_ERR_BUSY,
; E3D_FAILOP 0xB5 and E3D_FAILCODE the unit when a side process holds one
; (hc2000-side-processes: its receipt's byte 3, bit 0). The engine resets every
; unit it takes, which would end that process, and the unit's parks would go
; to the process queue, where the engine never sees them.
e3d_units_free:
    LD A,1
e3d_uf_unit:
    LD (E3D_P_CUR),A
    CALL e3d_epochs_of    ; the unit's epochs zero: a QUERY with them is legal before e3d_init too
    LD B,12
e3d_uf_zero:
    LD (HL),0
    INC HL
    DJNZ e3d_uf_zero
    LD A,1
    LD HL,0
    LD DE,0
    CALL e3d_ctl_send     ; QUERY (all-zero epochs are legal for it)
    OR A
    JR NZ,e3d_uf_next     ; refused: e3d_load's own QUERY says why
    LD A,(E3D_P_RCV+3)
    RRCA
    JR C,e3d_uf_busy
e3d_uf_next:
    LD A,(E3D_P_CUR)
    INC A
    CP 17
    JR C,e3d_uf_unit
    OR A
    RET
e3d_uf_busy:
    LD A,(E3D_P_CUR)
    LD (E3D_FAILCODE),A
    LD A,0xB5
    LD (E3D_FAILOP),A
    LD A,E3D_ERR_BUSY
    SCF
    RET
