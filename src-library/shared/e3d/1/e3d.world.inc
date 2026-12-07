; ===========================================================================
; e3d.world.inc -- the HC2000 3D engine's open-world mode, version 1
;
; What it is:  open-terrain block world rendering on the full workstation's
;              16 compute units, 4 MiB level store, X2 span engine (DrawSpans),
;              and the World Card (0x599D/0x5B9D, identity bit 27).
;              Each frame, e3dw_frame commits the player's pose/velocity to
;              the World Card at the frame boundary (swapping newly DMA-staged
;              chunks into Level Store Page 0 with zero loading screens),
;              broadcasts the camera to all 16 render units via MAIL SEND SET,
;              submits their 16 span programs in one X2 DrawSpans command,
;              calls the game's optional E3DW_HUD callback, and Presents.
;              Chunks not yet arrived render cleanly as atmospheric fog.
; RAM:         the caller defines E3DW_RAM (256-byte aligned, e.g. 0xC000)
;              before INCLUDE "e3d/e3d.world.inc"; E3DW_RAM..E3DW_RAM+0x6FF
;              belongs to the world engine (including its IM 2 table).
; Provenance:  house code (hc2000-emu), hc2000-open-world.
; ===========================================================================
LIB_E3DW_VERSION EQU 1

; World Card expansion-row ports (identity bit 27: CAP_WORLD_CARD).
WLD_CTL          EQU 0x599D   ; control / status (R/W)
WLD_DATA         EQU 0x5B9D   ; data FIFO (R/W)

; World Card status bits (read from WLD_CTL).
WLD_ST_CONN      EQU 0x01
WLD_ST_HOST      EQU 0x02
WLD_ST_STREAM    EQU 0x04
WLD_ST_SYNCED    EQU 0x08
WLD_ST_EDIT      EQU 0x10
WLD_ST_CHANGED   EQU 0x20
WLD_ST_REPLY     EQU 0x40
WLD_ST_PRESENT   EQU 0x80

; World Card commands (written to WLD_CTL).
WLD_CMD_HOST     EQU 0x01
WLD_CMD_JOIN     EQU 0x02
WLD_CMD_LEAVE    EQU 0x03
WLD_CMD_INFO     EQU 0x04
WLD_CMD_SET_POSE EQU 0x05
WLD_CMD_DIG      EQU 0x06
WLD_CMD_BUILD    EQU 0x07
WLD_CMD_GET_BLK  EQU 0x08
WLD_CMD_RAYCAST  EQU 0x09
WLD_CMD_ASSETS   EQU 0x0A
WLD_CMD_DIR_LIST EQU 0x0B
WLD_CMD_DIR_ENT  EQU 0x0C
WLD_CMD_GET_ADDR EQU 0x0D
WLD_CMD_PLAYERS  EQU 0x0E

; Block material IDs.
BLK_AIR          EQU 0
BLK_GRASS        EQU 1
BLK_DIRT         EQU 2
BLK_STONE        EQU 3
BLK_SAND         EQU 4
BLK_WATER        EQU 5
BLK_SNOW         EQU 6
BLK_WOOD         EQU 7
BLK_LEAVES       EQU 8
BLK_BRICK        EQU 9
BLK_COBBLE       EQU 10
BLK_ORE          EQU 11
BLK_BEDROCK      EQU 12
BLK_TORCH        EQU 13
BLK_PLANKS       EQU 14
BLK_GLASS        EQU 15

; Public engine variables (at E3DW_RAM, 256-byte aligned).
    ASSERT (E3DW_RAM & 0xFF) == 0
E3DW_RAM_END     EQU E3DW_RAM+0x700

E3DW_IMTABLE     EQU E3DW_RAM+0x000  ; 257-byte IM 2 vector table
E3DW_IMJUMP      EQU ((E3DW_RAM >> 8) + 5) * 257 ; JP e3dw_int (at E3DW_RAM+0x505..0x5F5)

; Camera & world state (game reads/writes between e3dw_frame calls).
E3DW_CAMX8       EQU E3DW_RAM+0x110  ; s16 eye X in 1/8 blocks
E3DW_CAMY8       EQU E3DW_RAM+0x112  ; s16 eye Y in 1/8 blocks
E3DW_CAMZ8       EQU E3DW_RAM+0x114  ; s16 eye Z in 1/8 blocks
E3DW_VX          EQU E3DW_RAM+0x116  ; s8 velocity X (for fetch-ahead)
E3DW_VZ          EQU E3DW_RAM+0x117  ; s8 velocity Z (for fetch-ahead)
E3DW_YAW         EQU E3DW_RAM+0x118  ; u8 yaw (0 = +Z, 64 = +X)
E3DW_PITCH       EQU E3DW_RAM+0x119  ; s8 pitch (-36..+36, positive = up)
E3DW_FLAGS       EQU E3DW_RAM+0x11A  ; u8 bit 0 = highlight targeted block
E3DW_TGT_X       EQU E3DW_RAM+0x11B  ; s16 targeted block X
E3DW_TGT_Y       EQU E3DW_RAM+0x11D  ; s16 targeted block Y
E3DW_TGT_Z       EQU E3DW_RAM+0x11F  ; s16 targeted block Z
E3DW_HUD         EQU E3DW_RAM+0x121  ; u16 optional HUD callback (0 = none)
E3DW_FRAMES      EQU E3DW_RAM+0x123  ; u16 frames rendered
E3DW_RESIDENT    EQU E3DW_RAM+0x125  ; u8 resident chunks in 9x9 ring
E3DW_SWAPPED     EQU E3DW_RAM+0x126  ; u8 chunks swapped at last frame boundary
E3DW_PLAYERS     EQU E3DW_RAM+0x127  ; u8 connected player count
E3DW_WSTATUS     EQU E3DW_RAM+0x128  ; u8 world card status at last SET_POSE
E3DW_STATE       EQU E3DW_RAM+0x129  ; 0 idle, 1 active
E3DW_FAILOP      EQU E3DW_RAM+0x12A
E3DW_FAILCODE    EQU E3DW_RAM+0x12B

E3DW_CODE MACRO
    INCLUDE "e3d.world.asm"
    INCLUDE "e3d.wjob.asm"
    ENDM
