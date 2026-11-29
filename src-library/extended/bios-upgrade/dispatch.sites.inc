; Dispatch-site previous-handler constants for the combined resident chain.
; Stock: the 0xD300-0xDAFF CP/M 2.2 BIOS baseline (disks/cpm/CPM22-HC.DSK);
; the 0xD3xx dispatch sites are JP target words at the listed addresses.
; M-v2: ram.paged.v2.asm (hc2000-v2-paged-m-v2), code 0xDCB4-0xDE7F; the
; builder pins these targets (tools/UpgradeBiosBuilder VECTOR records) and the
; source asserts them (ASSERTs at the end of ram.paged.v2.asm).
; Tape: tape.resident.asm payload at 0x6000 (ASSERTs at the end of the file);
; 0x6003 is the TapeResidentStart+3 BDOS stub (JP TapeOriginalBdos).
StockBiosWarm EQU 0xD3C1
StockBiosHome EQU 0xD52D
StockBiosSelect EQU 0xD492
StockBiosTrack EQU 0xD52F
StockBiosSector EQU 0xD534
StockBiosRead EQU 0xD542
StockBiosWrite EQU 0xD53E
MWarmEqu EQU 0xDCB9
MHomeEqu EQU 0xDCD5
MSelectEqu EQU 0xDCEC
MTrackEqu EQU 0xDCDE
MSectorEqu EQU 0xDCE5
MReadEqu EQU 0xDD14
MWriteEqu EQU 0xDD09
TapeWarmEqu EQU 0x61DA
TapeHomeEqu EQU 0x6006
TapeTrackEqu EQU 0x6020
TapeSectorEqu EQU 0x6038
TapeSelectEqu EQU 0x6050
TapeReadEqu EQU 0x6078
TapeWriteEqu EQU 0x608E
TapeBdosStub EQU 0x6003
