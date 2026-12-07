; The volatile guest-clock override record, shared by the D300 BIOS TIME entry
; and the 7800 resident BOOT block (design: doc archive-date-restoration-design
; on hc2000-cpm3-proving).
; CP/M 3 TIME(C=0FFH) means the BDOS has written the SCB clock fields, from SET
; DATE AND TIME (104). The host clock port 709D is read-only, so the BIOS keeps
; those five bytes here instead of dropping them: TIME(C=00H) returns them while
; the flag is set, and the host port again once the flag is cleared. The record
; lives in the BIOS data reservation, which the boot volume carries zeroed, so
; every cold boot (the C:-boot loader loads it again) takes the host clock; a
; warm boot keeps a set clock. Nothing persists across a power cycle: RAM only.
TimeOvFlag EQU 0xDAF0
TimeOvDay  EQU TimeOvFlag+1   ; CP/M day count, little-endian, day 1 = 1978-01-01
TimeOvHour EQU TimeOvDay+2    ; BCD
TimeOvMin  EQU TimeOvHour+1   ; BCD
TimeOvSec  EQU TimeOvMin+1    ; BCD
