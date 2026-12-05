(* PROC.INC: side processes from a Pascal main program (hc2000-pascal-process-api).

  A Pascal program on the main Z80 starts NAME.SZ files on the side Z80s, sends
  them messages, reads what they wrote, waits for their end and stops them, as
  an assembly program does with proclib.inc. Include this file first, right
  after the program line, so its code lies low in memory:

    program Boss;
    {$I PROC.INC}

  and call ProcInit once before anything else (false: no use, see below).

    ProcSpawn(name): integer  start NAME.SZ (name without .SZ) on a free side
                              Z80: its process id, or below 0 when it cannot
                              (-1 no X5, -2 no NAME.SZ, -3 no free side Z80,
                              -4 refused)
    ProcSend(pid, text)       a message, 1 to 64 characters: false refused
    ProcRead(pid): ProcText   what it wrote that nobody has read yet (lines
                              end with #10), empty when there is nothing
    ProcState(pid): integer   0 no such process, 1 running, 2 ended, 3 killed
    ProcWaiting(pid)          true while it waits for a message
    ProcExitCode(pid)         its exit code, once it has ended
    ProcWait(pid): integer    waits for its end: its exit code (-1 killed)
    ProcKill(pid)             stops it and frees its side Z80

  The calls go to proclib.inc's code, kept below as ProcCode and set to where
  it lies by ProcInit; it reaches the expansion controller through its own
  16-bit ports, not Port[]. It maps the process pages into 8000h-BFFFh, where
  TPC puts the program's variables and stack, so the calls run on a stack of
  their own and hand names and messages over in buffers of their own, in
  ProcSpace beside the code. ProcInit refuses when the code lies in the
  window: include PROC.INC first, and not in a program compiled with paging
  ($P+). Output is read when the program asks (ProcRead); nothing of Pascal
  runs in an interrupt.

  The part between the generated lines is proclib.inc assembled: the
  emulator's tests make it again from src-library/extended/proc/proclib.inc
  and check this file against it. *)

{ generated: begin }
const
  ProcCodeSize = 1807;
  ProcRelocCount = 174;
  ProcSpaceSize = 548;
  ProcFindAt = 68;
  ProcSpawnAt = 281;
  ProcKillAt = 717;
  ProcReadAt = 876;
  ProcSendAt = 903;
  ProcStateAt = 978;
  ProcClockAt = 970;
  ProcCode: array[0..1806] of byte = (
    $01,$FD,$7E,$ED,$69,$06,$7D,$ED,$61,$06,$7C,$3E,$01,$ED,$79,$C9,
    $01,$FD,$7C,$AF,$ED,$79,$C9,$21,$C0,$03,$CD,$00,$00,$3A,$00,$80,
    $FE,$50,$C8,$21,$00,$80,$11,$01,$80,$36,$00,$01,$3F,$04,$ED,$B0,
    $3E,$50,$32,$00,$80,$C9,$6F,$26,$00,$29,$29,$29,$29,$29,$29,$11,
    $00,$80,$19,$C9,$B7,$37,$C8,$32,$AF,$05,$CD,$17,$00,$3E,$10,$F5,
    $CD,$36,$00,$7E,$B7,$28,$07,$23,$3A,$AF,$05,$BE,$28,$09,$F1,$3D,
    $20,$ED,$CD,$10,$00,$37,$C9,$CD,$10,$00,$F1,$B7,$C9,$E5,$C5,$CD,
    $87,$00,$C1,$E1,$78,$B1,$28,$0C,$7E,$23,$C5,$01,$FD,$78,$ED,$79,
    $C1,$0B,$18,$F0,$C3,$D7,$00,$32,$25,$05,$ED,$43,$28,$05,$21,$00,
    $00,$22,$2A,$05,$2A,$AC,$05,$23,$22,$AC,$05,$22,$2C,$05,$21,$94,
    $05,$11,$34,$05,$01,$18,$00,$FE,$01,$20,$03,$21,$04,$05,$ED,$B0,
    $3E,$01,$32,$24,$05,$3A,$AE,$05,$01,$FD,$7B,$ED,$79,$06,$7A,$AF,
    $ED,$79,$06,$79,$3C,$ED,$79,$21,$24,$05,$1E,$28,$01,$FD,$78,$7E,
    $ED,$79,$23,$1D,$20,$F9,$C9,$01,$FD,$79,$3E,$02,$ED,$79,$01,$FD,
    $77,$ED,$78,$E6,$02,$28,$F7,$21,$4C,$05,$1E,$28,$01,$FD,$78,$ED,
    $78,$77,$23,$1D,$20,$F9,$21,$74,$05,$1E,$20,$ED,$78,$77,$23,$1D,
    $20,$F9,$01,$FD,$79,$3E,$05,$ED,$79,$21,$5C,$05,$11,$94,$05,$01,
    $18,$00,$ED,$B0,$3A,$4D,$05,$B7,$C9,$ED,$53,$B0,$05,$22,$B2,$05,
    $01,$FD,$76,$ED,$78,$FE,$01,$3E,$01,$37,$C0,$11,$BE,$05,$0E,$1A,
    $CD,$05,$00,$ED,$5B,$B0,$05,$0E,$0F,$CD,$05,$00,$3C,$3E,$02,$37,
    $C8,$ED,$5B,$B0,$05,$0E,$23,$CD,$05,$00,$2A,$B0,$05,$11,$21,$00,
    $19,$5E,$23,$56,$EB,$29,$29,$29,$29,$29,$29,$29,$22,$B4,$05,$2A,
    $B0,$05,$11,$20,$00,$19,$36,$00,$CD,$AD,$02,$3E,$02,$37,$C0,$2A,
    $BE,$05,$11,$48,$43,$B7,$ED,$52,$20,$22,$2A,$C0,$05,$11,$53,$5A,
    $B7,$ED,$52,$20,$17,$2A,$C4,$05,$22,$B4,$05,$2A,$CE,$05,$22,$B8,
    $05,$2A,$D0,$05,$22,$BA,$05,$CD,$AD,$02,$18,$06,$21,$00,$00,$22,
    $BA,$05,$3E,$10,$32,$AE,$05,$CD,$17,$00,$3A,$AE,$05,$CD,$36,$00,
    $7E,$F5,$CD,$10,$00,$F1,$FE,$01,$28,$1B,$3E,$01,$21,$00,$00,$01,
    $00,$00,$CD,$6D,$00,$20,$0E,$3A,$4E,$05,$B7,$28,$12,$FE,$03,$28,
    $0E,$FE,$05,$28,$0A,$3A,$AE,$05,$3D,$20,$C9,$3E,$03,$37,$C9,$3E,
    $02,$01,$00,$00,$CD,$6D,$00,$C2,$5E,$02,$21,$00,$00,$ED,$5B,$B4,
    $05,$CD,$62,$02,$C2,$5E,$02,$ED,$5B,$BA,$05,$7A,$B3,$28,$09,$2A,
    $B8,$05,$CD,$62,$02,$C2,$5E,$02,$3A,$AE,$05,$C6,$C0,$6F,$26,$03,
    $22,$B6,$05,$3E,$19,$21,$B6,$05,$01,$02,$00,$CD,$6D,$00,$C2,$5E,
    $02,$3E,$07,$01,$00,$00,$CD,$6D,$00,$C2,$5E,$02,$CD,$17,$00,$21,
    $01,$80,$34,$28,$FD,$7E,$32,$AF,$05,$3A,$AE,$05,$CD,$36,$00,$36,
    $01,$23,$3A,$AF,$05,$77,$23,$EB,$2A,$B2,$05,$01,$0B,$00,$ED,$B0,
    $AF,$12,$CD,$10,$00,$3A,$AE,$05,$5F,$3A,$AF,$05,$B7,$C9,$3E,$04,
    $37,$C9,$22,$1C,$05,$ED,$53,$20,$05,$ED,$53,$BC,$05,$EB,$01,$08,
    $00,$09,$44,$4D,$3E,$04,$CD,$87,$00,$21,$1C,$05,$01,$FD,$78,$1E,
    $08,$7E,$ED,$79,$23,$1D,$20,$F9,$ED,$5B,$BC,$05,$21,$BE,$05,$3E,
    $80,$F5,$7A,$B3,$28,$13,$7E,$23,$01,$FD,$78,$ED,$79,$1B,$F1,$3D,
    $20,$EF,$D5,$CD,$AD,$02,$D1,$18,$E3,$F1,$C3,$D7,$00,$21,$BE,$05,
    $11,$BF,$05,$36,$00,$01,$7F,$00,$ED,$B0,$11,$BE,$05,$0E,$1A,$CD,
    $05,$00,$ED,$5B,$B0,$05,$0E,$14,$CD,$05,$00,$B7,$C9,$CD,$44,$00,
    $D8,$32,$AE,$05,$3E,$01,$01,$00,$00,$CD,$6D,$00,$3E,$02,$01,$00,
    $00,$CD,$6D,$00,$3E,$1A,$01,$00,$00,$CD,$6D,$00,$CD,$17,$00,$3A,
    $AE,$05,$CD,$36,$00,$36,$03,$CD,$10,$00,$3A,$AE,$05,$CD,$0A,$03,
    $3E,$02,$32,$01,$80,$CD,$10,$00,$B7,$C9,$C6,$C0,$6F,$26,$03,$C3,
    $00,$00,$22,$9E,$06,$ED,$43,$A0,$06,$21,$00,$00,$22,$A2,$06,$2A,
    $A0,$06,$7C,$B5,$28,$3A,$2A,$04,$80,$ED,$5B,$02,$80,$B7,$ED,$52,
    $28,$2E,$19,$11,$10,$80,$19,$7E,$2A,$9E,$06,$77,$23,$22,$9E,$06,
    $2A,$A0,$06,$2B,$22,$A0,$06,$2A,$A2,$06,$23,$22,$A2,$06,$2A,$04,
    $80,$23,$11,$F0,$3F,$B7,$ED,$52,$30,$01,$19,$22,$04,$80,$18,$BF,
    $01,$FD,$79,$3E,$0C,$ED,$79,$ED,$4B,$A2,$06,$C9,$E5,$C5,$CD,$44,
    $00,$C1,$E1,$D8,$E5,$C5,$CD,$0A,$03,$C1,$E1,$F3,$CD,$12,$03,$FB,
    $C5,$CD,$10,$00,$C1,$B7,$C9,$E5,$C5,$CD,$44,$00,$C1,$E1,$D8,$32,
    $AE,$05,$78,$32,$3E,$06,$E5,$C5,$21,$47,$06,$11,$48,$06,$36,$00,
    $01,$3F,$00,$ED,$B0,$C1,$E1,$48,$06,$00,$11,$47,$06,$ED,$B0,$3E,
    $01,$32,$3F,$06,$3E,$01,$01,$00,$00,$CD,$6D,$00,$3E,$0B,$21,$3E,
    $06,$01,$49,$00,$CD,$6D,$00,$C8,$37,$C9,$01,$FD,$79,$3E,$0C,$ED,
    $79,$C9,$32,$AE,$05,$CD,$17,$00,$3A,$AE,$05,$CD,$36,$00,$7E,$B7,
    $28,$5C,$11,$87,$06,$01,$0D,$00,$ED,$B0,$CD,$10,$00,$3A,$AE,$05,
    $CD,$0A,$03,$3A,$06,$80,$32,$94,$06,$3A,$07,$80,$32,$95,$06,$2A,
    $02,$80,$ED,$5B,$04,$80,$B7,$ED,$52,$30,$04,$11,$F0,$3F,$19,$22,
    $96,$06,$2A,$08,$80,$22,$98,$06,$2A,$0A,$80,$22,$9A,$06,$2A,$0C,
    $80,$22,$9C,$06,$3A,$87,$06,$FE,$01,$20,$0B,$3A,$01,$80,$B7,$28,
    $05,$3E,$02,$32,$87,$06,$CD,$10,$00,$21,$87,$06,$B7,$C9,$CD,$10,
    $00,$37,$C9,$22,$A4,$06,$ED,$53,$A6,$06,$ED,$43,$A8,$06,$7C,$B5,
    $11,$00,$00,$28,$03,$11,$5D,$04,$0E,$78,$C3,$05,$00,$ED,$73,$AD,
    $06,$31,$0F,$07,$C5,$D5,$01,$FD,$7E,$ED,$58,$06,$7D,$ED,$50,$06,
    $7C,$ED,$78,$E6,$01,$D5,$F5,$AF,$32,$AA,$06,$01,$FD,$79,$3E,$08,
    $ED,$79,$01,$9D,$7F,$ED,$78,$B7,$28,$15,$5F,$3E,$01,$32,$AA,$06,
    $7B,$E6,$E0,$FE,$E0,$20,$EB,$7B,$E6,$1F,$CD,$C6,$04,$18,$E3,$01,
    $FD,$79,$3E,$09,$ED,$79,$F1,$D1,$01,$FD,$7D,$6F,$AF,$ED,$79,$06,
    $7E,$ED,$59,$06,$7D,$ED,$51,$06,$7C,$ED,$69,$D1,$C1,$ED,$7B,$AD,
    $06,$3A,$AA,$06,$B7,$C9,$32,$AB,$06,$CD,$17,$00,$3A,$AB,$06,$CD,
    $36,$00,$23,$7E,$32,$AC,$06,$3A,$AB,$06,$CD,$0A,$03,$2A,$A6,$06,
    $ED,$4B,$A8,$06,$CD,$12,$03,$C5,$CD,$10,$00,$C1,$78,$B1,$C8,$DD,
    $E5,$3A,$AC,$06,$2A,$A6,$06,$CD,$FE,$04,$DD,$E1,$18,$D9,$E5,$2A,
    $A4,$06,$E3,$C9,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,
    $00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00,$00);
  ProcRelocs: array[0..173] of integer = (
    27,72,75,81,89,99,104,112,133,136,140,146,
    149,153,156,159,162,172,179,182,200,232,247,266,
    269,277,283,286,300,309,323,331,349,352,361,368,
    379,390,393,396,399,402,405,408,416,421,424,427,
    430,435,451,456,470,485,488,495,498,501,505,512,
    515,518,521,529,534,540,543,551,554,557,567,570,
    573,579,585,595,598,602,611,615,619,631,634,650,
    653,676,683,686,689,699,708,718,722,730,738,746,
    749,752,755,760,763,766,774,784,787,791,797,800,
    825,830,833,837,840,844,873,879,887,893,898,906,
    912,916,921,924,939,946,954,959,965,979,982,985,
    988,995,1003,1006,1009,1015,1021,1040,1046,1052,1058,1061,
    1076,1079,1082,1087,1092,1096,1100,1110,1119,1122,1145,1166,
    1179,1215,1218,1223,1226,1229,1232,1237,1240,1243,1246,1250,
    1253,1257,1266,1269,1272,1280);
  ProcSpace: array[0..547] of byte = (
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    0,0,0,0);
{ generated: end }

type
  ProcText = string[255];
const
  ProcReady: boolean = false;     { typed: variables start as they were left }
var
  ProcBase: integer;
  ProcJump: array[0..2] of byte;
  ProcRA, ProcRF: byte;
  ProcRHL, ProcRDE, ProcRBC: integer;
  ProcFcb, ProcBuf, ProcStack, ProcSaveSp: integer;

{ ProcCall: the code at ProcBase+at with A, HL, DE and BC from ProcRA,
  ProcRHL, ProcRDE and ProcRBC, on the stack at ProcStack; they come back as
  it left them, its carry in ProcRF. }
procedure ProcCall(at: integer);
var target: integer;
begin
  target := ProcBase + at;
  ProcJump[0] := $C3;
  ProcJump[1] := target and 255;
  ProcJump[2] := (target shr 8) and 255;
  inline($3A/ProcRA/$2A/ProcRHL/$ED/$5B/ProcRDE/$ED/$4B/ProcRBC/
         $ED/$73/ProcSaveSp/$ED/$7B/ProcStack/
         $CD/ProcJump/
         $ED/$7B/ProcSaveSp/
         $32/ProcRA/$22/ProcRHL/$ED/$53/ProcRDE/$ED/$43/ProcRBC/
         $3E/$00/$17/$32/ProcRF);
end;

function ProcInit: boolean;
var i, a, w: integer;
begin
  if not ProcReady then
  begin
    ProcBase := addr(ProcCode);
    ProcFcb := addr(ProcSpace);
    ProcBuf := ProcFcb + 36;
    ProcStack := ProcFcb + ProcSpaceSize;
    if (ProcBase > 0) and (ProcBase + ProcCodeSize > 0)
       and (ProcFcb > 0) and (ProcStack > 0) then
    begin
      for i := 0 to ProcRelocCount - 1 do
      begin
        a := ProcBase + ProcRelocs[i];
        w := mem[a] + mem[a + 1] * 256 + ProcBase;
        mem[a] := w and 255;
        mem[a + 1] := (w shr 8) and 255;
      end;
      ProcReady := true;
    end;
  end;
  ProcInit := ProcReady;
end;

function ProcSpawn(name: ProcText): integer;
var i, n: integer;
begin
  for i := 0 to 35 do mem[ProcFcb + i] := 0;
  for i := 1 to 11 do mem[ProcFcb + i] := 32;
  n := 0;
  for i := 1 to length(name) do
    if (n < 8) and (name[i] <> ' ') then
    begin
      n := n + 1;
      mem[ProcFcb + n] := ord(upcase(name[i]));
    end;
  mem[ProcFcb + 9] := ord('S');
  mem[ProcFcb + 10] := ord('Z');
  ProcRDE := ProcFcb;
  ProcRHL := ProcFcb + 1;
  ProcCall(ProcSpawnAt);
  if ProcRF = 0 then ProcSpawn := ProcRA else ProcSpawn := -ProcRA;
end;

function ProcSend(pid: integer; text: ProcText): boolean;
var i: integer;
begin
  if (length(text) < 1) or (length(text) > 64) then ProcSend := false
  else
  begin
    for i := 1 to length(text) do mem[ProcBuf + i - 1] := ord(text[i]);
    ProcRA := pid;
    ProcRHL := ProcBuf;
    ProcRBC := length(text) * 256;
    ProcCall(ProcSendAt);
    ProcSend := ProcRF = 0;
  end;
end;

function ProcRead(pid: integer): ProcText;
var t: ProcText;
    i: integer;
begin
  t := '';
  ProcRA := pid;
  ProcRHL := ProcBuf;
  ProcRBC := 255;
  ProcCall(ProcReadAt);
  if ProcRF = 0 then
    for i := 0 to ProcRBC - 1 do t := t + chr(mem[ProcBuf + i]);
  ProcRead := t;
end;

{ ProcInfo: the process's line of the table (ProcState's 23 bytes), at
  ProcRHL; false when there is no such process. }
function ProcInfo(pid: integer): boolean;
begin
  ProcRA := pid;
  ProcCall(ProcFindAt);
  if ProcRF <> 0 then ProcInfo := false
  else
  begin
    ProcCall(ProcStateAt);
    ProcInfo := ProcRF = 0;
  end;
end;

function ProcState(pid: integer): integer;
begin
  if ProcInfo(pid) then ProcState := mem[ProcRHL] else ProcState := 0;
end;

function ProcWaiting(pid: integer): boolean;
begin
  if ProcInfo(pid) then ProcWaiting := (mem[ProcRHL + 14] and 1) <> 0
  else ProcWaiting := false;
end;

function ProcExitCode(pid: integer): integer;
begin
  if ProcInfo(pid) then ProcExitCode := mem[ProcRHL + 13] else ProcExitCode := -1;
end;

function ProcWait(pid: integer): integer;
var s: integer;
begin
  repeat s := ProcState(pid) until s <> 1;
  if s = 2 then ProcWait := ProcExitCode(pid) else ProcWait := -1;
end;

function ProcKill(pid: integer): boolean;
begin
  ProcRA := pid;
  ProcCall(ProcKillAt);
  ProcKill := ProcRF = 0;
end;
