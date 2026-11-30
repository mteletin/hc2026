; ===========================================================================
; v2.layout.inc -- where system v2's paged BDOS lives (hc2000-v2-system)
;
; What it is:  the addresses BDOS.SYS (bdos.sys.asm), the full workstation's
;              boot hook and its shell agree on. BDOS.SYS is one 16 KiB page
;              image: "BDOS2" and a version at 0x8000, the BDOS from 0x8006 to
;              0x8DFF, the stub's image from 0x8E00. The stub runs at StubBase
;              in common memory, copied there at every boot; the folder shell's
;              resident part sits right below it, and the TPA ends below that.
; Builds:      no bytes of its own (EQUs only).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
BdosPage        EQU 882           ; beside the workstation's 880 (state) and 881 (cache)
BdosPageBase    EQU 0x8000        ; the window
BdosBase        EQU 0x8006        ; the BDOS, after the 6-byte signature
BdosVersion     EQU 1
StubImageAt     EQU 0x8E00        ; the stub's image in the page
StubBase        EQU 0xCD00        ; where it runs, up to the BIOS
StubLimit       EQU 0xD300
BdosExtrasAt    EQU StubImageAt+StubLimit-StubBase   ; code run from the page after the stub's image (call 115)
BdosExtrasLimit EQU BdosExtrasAt+0x400
BdosSysRecords  EQU (BdosExtrasLimit-BdosPageBase)/128

; The v2 shell's pipe buffer (redirection and pipes): pages PipePageFirst to
; PipePageFirst+3. The first page starts with a header that survives warm
; boots (the stub keeps the mode in common memory too, re-read at every boot),
; then the shell's note, then the data; data byte n lives at offset n+PipeData
; of the four pages taken as one 64 KiB run.
PipePageFirst   EQU 876
PipeMagic       EQU 0x8000        ; "P"
PipeModeAt      EQU 0x8001        ; 0 off, 1 capture console output, 2 feed console input
PipeLengthAt    EQU 0x8002        ; bytes held
PipePositionAt  EQU 0x8004        ; next byte fed
PipeNote        EQU 0x8080        ; 128 bytes the shell keeps across a warm boot
PipeData        EQU 0x0100        ; data's offset in the run
PipeLimit       EQU 0xFE00        ; at most this many bytes
PipeFunction    EQU 112           ; the stub's control call (E = what, D = a byte); 113/114 the note (DE)
VideoFunction   EQU 115           ; the X2 VGA console's mode (E = 0-2 to set, 0xFF to ask)
