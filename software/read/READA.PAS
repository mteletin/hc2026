{READA: the machine, the document file and the layout of READ (hc2000-doc-reader).}
type str16=string[16];
     str80=string[80];
     strl=string[255];

const maxl:integer=2400;   {display lines a document may lay out to}

var sw,sh,ph,tw            :integer;  {console columns and rows, rows of a page, text width}
    oncard                 :boolean;  {the console is the X2 card}
    attr0                  :integer;  {the console's attribute when READ started}
    hd,hu                  :integer;  {the drive and folder READ started in}
    npd                    :integer;
    pdv                    :array[1..16]of integer;
    fn                     :array[0..15]of str16;  {the docs drive's folder names}
    ddrv,duser             :integer;  {the drive and folder of /docs; duser -1 when there is none}
    f                      :file;
    isopen                 :boolean;
    nrec,brec              :integer;  {records of the file, the record in buf}
    buf                    :array[0..127]of byte;
    {the source line loaded: its text, where it starts, where the next starts}
    sl                     :strl;
    slr,slo,snr,sno        :integer;
    seof                   :boolean;
    {a display line's start, and the state emit works on}
    sr,so,scl,sk,sfl       :integer;
    incode                 :boolean;
    tl                     :strl;     {a display line the layout makes and drops}
    tcw                    :array[1..48,1..8]of byte;  {each table's column widths}
    ntab                   :integer;
    {the display lines of the document}
    lrec                   :array[1..2400]of integer;
    loff,lcol,lkind,lfl    :array[1..2400]of byte;
    lcode                  :array[1..2400]of boolean;
    nl,top                 :integer;
    dname                  :str16;   {the document as named}
    dfold,ddv              :integer; {its folder and drive}
    dtitle                 :str80;
    g,i,k                  :integer;
    c                      :char;

{---------------------------------------------------------------------------
 The console: hc-term codes.}
procedure esc2(b:integer);begin write(chr(27),chr(b));end;
procedure ink(x:integer);begin write(chr(27),'I',chr(48+x));end;
procedure paper(x:integer);begin write(chr(27),'P',chr(48+x));end;
procedure hidek;begin esc2(117);end;
procedure showk;begin esc2(116);end;
procedure spaces(n:integer);var h:integer;begin for h:=1 to n do write(' ');end;

procedure screen;
{the console's size: the card's console receipt ($B3 on the selector port
 $779D) when CON: is the card, else the ROM console's 64 x 24 and its
 attribute at DB0C of the video bank (as FM5 reads them)}
begin
oncard:=(mem[3] and 3)=3;
sw:=64;sh:=24;attr0:=$44;
if oncard then begin
  inline($01/$9d/$77/$3e/$b3/$ed/$79/
         $ed/$78/$32/$80/$00/$ed/$78/$32/$81/$00/$ed/$78/$ed/$78/
         $ed/$78/$32/$82/$00/$ed/$78/$32/$83/$00/
         $ed/$78/$32/$84/$00/$ed/$78/$32/$85/$00/
         $ed/$78/$32/$86/$00);
  if mem[$80]=$b3 then begin
    sw:=mem[$82]+256*mem[$83];sh:=mem[$84]+256*mem[$85];attr0:=mem[$86];end;
end else begin
  inline($f3/$3e/$ee/$d3/$c5/$3a/$0c/$db/$32/$80/$00/$3e/$ee/$d3/$c7/$fb);
  attr0:=mem[$80];
end;
if sw>320 then sw:=320;if sh>128 then sh:=128;
if sw<40 then sw:=40;if sh<20 then sh:=20;
{the text at most 222 wide: a display line is a string (255 at most), and
 every column it uses is in reach of ESC A; the bars fill the whole width}
ph:=sh-2;tw:=sw-2;if tw>222 then tw:=222;
end;

{---------------------------------------------------------------------------
 The machine: folders, and the drives it has (from its identity record).}
procedure user(v:integer);
begin bdos(32,v);mem[4]:=(mem[4] mod 16)+v*16;end;

function idb(n:integer):integer;
{byte n of the machine identity record: port $609D + n*256}
begin
mem[$81]:=$60+n;
inline($3a/$81/$00/$47/$0e/$9d/$ed/$78/$32/$80/$00);
idb:=mem[$80];
end;

procedure adddrv(d:integer);
var h:integer;b:boolean;
begin
b:=true;for h:=1 to npd do if pdv[h]=d then b:=false;
if b then begin npd:=npd+1;pdv[npd]:=d;end;
end;

procedure drives;
{A:, B:, the hard disks from C: on the machines whose identity names them}
var h,s:integer;id:array[0..15]of integer;
begin
npd:=0;adddrv(0);adddrv(1);
s:=0;for h:=0 to 15 do begin id[h]:=idb(h);if h<15 then s:=s+id[h];end;
if (id[0]=72)and(id[1]=67)and(id[2]=50)and(id[3]=75)and(id[15]=s mod 256) then
  if (id[7] and 1)<>0 then for h:=1 to id[11] do adddrv(1+h);
adddrv(hd);
end;

function hasdrv(d:integer):boolean;
var h:integer;b:boolean;
begin
b:=false;for h:=1 to npd do if pdv[h]=d then b:=true;hasdrv:=b;end;

procedure readfold(d:integer);
{the folder names of drive d from its FOLDERS.CFG (user 0); '' for none}
var h,j:integer;
begin
for h:=0 to 15 do fn[h]:='';
bdos(14,d);user(0);
assign(f,'FOLDERS.CFG');
{$i-}
reset(f);
{$i+}
if ioresult=0 then begin
  for h:=0 to 127 do buf[h]:=0;
  {$i-}
  blockread(f,buf,1);
  {$i+}
  if (ioresult=0)and(buf[0]=70)and(buf[1]=79)and(buf[2]=76)and(buf[3]=68) then begin
    {$i-}
    seek(f,1);blockread(f,buf,1);
    {$i+}
    if ioresult=0 then for h:=0 to 7 do begin
      j:=0;while (j<16)and(buf[h*16+j]<>0) do begin fn[h]:=fn[h]+chr(buf[h*16+j]);j:=j+1;end;end;
    {$i-}
    seek(f,2);blockread(f,buf,1);
    {$i+}
    if ioresult=0 then for h:=0 to 7 do begin
      j:=0;while (j<16)and(buf[h*16+j]<>0) do begin fn[8+h]:=fn[8+h]+chr(buf[h*16+j]);j:=j+1;end;end;
  end;
  close(f);
end;
brec:=-1;
end;

function findfold(s:str16):integer;
var h,r:integer;
begin
r:=-1;for h:=0 to 15 do if (r<0)and(fn[h]=s) then r:=h;findfold:=r;end;

{---------------------------------------------------------------------------
 The document file, read a record at a time.}
function rdb(var r,o:integer):integer;
{the byte at record r, offset o, and the position after it; 26 at the end}
begin
if r>=nrec then rdb:=26 else begin
  if brec<>r then begin seek(f,r);blockread(f,buf,1);brec:=r;end;
  rdb:=buf[o];o:=o+1;if o=128 then begin o:=0;r:=r+1;end;
end;
end;

procedure loadline(r,o:integer);
{the source line at r,o into sl; snr,sno where the next one starts; seof when there is none}
var b,n:integer;
begin
if (r<>slr)or(o<>slo) then begin
  slr:=r;slo:=o;seof:=false;n:=0;
  b:=rdb(r,o);
  if b=26 then seof:=true
  else begin
    while (b<>10)and(b<>26) do begin
      if b=9 then b:=32;
      if (b<>13)and(n<255) then begin n:=n+1;sl[n]:=chr(b);end;
      b:=rdb(r,o);
    end;
    if b=26 then begin r:=nrec;o:=0;end;
  end;
  sl[0]:=chr(n);
  snr:=r;sno:=o;
end;
end;

function kindof:integer;
{what the loaded line starts: 0 blank, 1 text, 2 list item, 3 numbered item,
 4-6 headings, 7 code fence, 8 table row, 9 note, 10 rule}
var h,r:integer;
begin
h:=1;while (h<=length(sl))and(sl[h]=' ') do h:=h+1;
r:=1;
if h>length(sl) then r:=0
else if copy(sl,1,3)='```' then r:=7
else if copy(sl,1,2)='# ' then r:=4
else if copy(sl,1,3)='## ' then r:=5
else if copy(sl,1,4)='### ' then r:=6
else if sl[1]='|' then r:=8
else if (copy(sl,1,2)='- ')or(copy(sl,1,2)='* ') then r:=2
else if (copy(sl,1,2)='> ')or(sl='>') then r:=9
else if copy(sl,1,3)='---' then begin
  r:=10;for h:=1 to length(sl) do if sl[h]<>'-' then r:=1;end
else if sl[1] in ['0'..'9'] then begin
  h:=1;while (h<length(sl))and(sl[h] in ['0'..'9']) do h:=h+1;
  if (copy(sl,h,2)='. ') then r:=3;
end;
kindof:=r;
end;

function marker:integer;
{the width of the loaded line's item marker ('- ', '12. '): what its continuation lines are indented by}
var h:integer;
begin
marker:=2;
if sk=3 then begin h:=1;while sl[h] in ['0'..'9'] do h:=h+1;marker:=h+1;end;
end;

function issep:boolean;
{the loaded table row is the line under a table's header: bars, dashes, colons}
var h:integer;b,d:boolean;
begin
b:=true;d:=false;
for h:=1 to length(sl) do begin
  if not (sl[h] in ['|','-',':',' ']) then b:=false;
  if sl[h]='-' then d:=true;
end;
issep:=b and d;
end;

function ncells:integer;
{the cells of the loaded table row: '| a | b |' has two}
var h,n:integer;
begin
n:=0;for h:=1 to length(sl) do if sl[h]='|' then n:=n+1;
if sl[length(sl)]='|' then n:=n-1;
if n>8 then n:=8;
ncells:=n;
end;

function cell(i:integer):strl;
{cell i of the loaded table row, without its spaces and backquotes}
var h,n,a,b:integer;t:strl;
begin
n:=0;a:=0;b:=length(sl)+1;
for h:=1 to length(sl) do if sl[h]='|' then begin
  n:=n+1;
  if n=i then a:=h;
  if (n=i+1)and(b>length(sl)) then b:=h;
end;
t:='';
for h:=a+1 to b-1 do if sl[h]<>'`' then t:=t+sl[h];
while (length(t)>0)and(t[1]=' ') do t:=copy(t,2,255);
while (length(t)>0)and(t[length(t)]=' ') do t:=copy(t,1,length(t)-1);
cell:=t;
end;

procedure measure;
{the column widths of the table starting at sr,so, as table ntab}
var r,o,h,n:integer;t:strl;
begin
for h:=1 to 8 do tcw[ntab,h]:=0;
r:=sr;o:=so;loadline(r,o);
while (not seof)and(kindof=8) do begin
  if not issep then begin
    n:=ncells;
    for h:=1 to n do begin
      t:=cell(h);if length(t)>tcw[ntab,h] then tcw[ntab,h]:=length(t);end;
  end;
  r:=snr;o:=sno;loadline(r,o);
end;
end;

procedure settle;
{sr,so start a source line: the display line it begins (its kind, skipping code fences); sk -1 at the end}
var done:boolean;
begin
done:=false;scl:=1;sfl:=0;
repeat
  loadline(sr,so);
  if seof then begin sk:=-1;done:=true;end
  else if incode then begin
    if kindof=7 then begin incode:=false;sr:=snr;so:=sno;end
    else begin sk:=7;done:=true;end;
  end else begin
    sk:=kindof;
    if sk=7 then begin incode:=true;sr:=snr;so:=sno;end
    else if (sk=8) and issep then begin sr:=snr;so:=sno;end
    else begin
      done:=true;
      if sk in [4,5,6] then scl:=sk-1;    {past '# ', '## ', '### '}
      if sk=9 then begin scl:=3;sfl:=32;end;  {a note: past '> ', indented 2}
    end;
  end;
until done;
end;

procedure skipblank;
{past the blank lines from sr,so}
var done:boolean;
begin
done:=false;
repeat
  loadline(sr,so);
  if seof then done:=true
  else if kindof<>0 then done:=true
  else begin sr:=snr;so:=sno;end;
until done;
end;

procedure emit(var ln:strl);
{the display line that starts at sr,so,scl (kind sk, flags sfl: 1 bold, 2 code,
 4 link, the indent times 16) as text with style codes, and the state of the
 next one. Codes: 1/2 bold on/off, 3/4 code on/off, 5 link on, 6 link end
 followed by its target and 7.}
var w,ind,st,vis,h,j,wv,ws,mk:integer;
    wd:strl;
    fin,ok,full:boolean;
begin
ln:='';
if sk=0 then begin
  loadline(sr,so);sr:=snr;so:=sno;skipblank;settle;
end else if sk=8 then begin
  {a table row: its cells padded to the table's column widths; the header in the bold colour}
  loadline(sr,so);
  st:=sfl mod 64;wd:='';ws:=0;
  for h:=1 to ncells do begin
    if h>1 then begin wd:=wd+'  ';ws:=ws+2;end;
    ws:=ws+tcw[st,h];
    wd:=wd+cell(h);
    if h<ncells then while length(wd)<ws do wd:=wd+' ';
  end;
  if length(wd)>tw then wd:=copy(wd,1,tw-1)+'>';
  if sfl>=64 then ln:=chr(1);
  ln:=ln+wd;
  sr:=snr;so:=sno;settle;
end else if sk in [7,10] then begin
  loadline(sr,so);
  if sk=10 then begin for h:=1 to tw do ln:=ln+'-';end
  else if length(sl)>tw then ln:=copy(sl,1,tw-1)+'>'
  else ln:=sl;
  sr:=snr;so:=sno;settle;
end else begin
  ind:=sfl div 16;st:=sfl mod 16;
  {a continuation line's indent: the item's marker when this is its first line}
  loadline(sr,so);mk:=ind;
  if (ind=0)and(sk in [2,3]) then mk:=marker;
  for h:=1 to ind do ln:=ln+' ';
  if (st and 1)<>0 then ln:=ln+chr(1);
  if (st and 2)<>0 then ln:=ln+chr(3);
  if (st and 4)<>0 then ln:=ln+chr(5);
  vis:=ind;w:=tw;
  fin:=false;full:=false;
  repeat
    loadline(sr,so);
    while (scl<=length(sl))and(sl[scl]=' ') do scl:=scl+1;
    if scl>length(sl) then begin
      {the source line is done: the next one goes on with this block, or the block ends}
      sr:=snr;so:=sno;loadline(sr,so);
      ok:=false;
      if not seof then begin
        h:=kindof;
        if (h=1)and(sk in [1,2,3]) then begin ok:=true;scl:=1;end;
        if (h=9)and(sk=9) then begin ok:=true;scl:=3;end;
      end;
      if not ok then begin fin:=true;settle;end;
    end else begin
      {one wd: its text with codes, and its width on the screen}
      wd:='';wv:=0;ws:=scl;
      while (scl<=length(sl))and(sl[scl]<>' ') do begin
        if (sl[scl]='\')and(scl<length(sl)) then begin
          wd:=wd+sl[scl+1];wv:=wv+1;scl:=scl+2;end
        else if copy(sl,scl,2)='**' then begin
          st:=st xor 1;if (st and 1)<>0 then wd:=wd+chr(1) else wd:=wd+chr(2);scl:=scl+2;end
        else if sl[scl]='`' then begin
          st:=st xor 2;if (st and 2)<>0 then wd:=wd+chr(3) else wd:=wd+chr(4);scl:=scl+1;end
        else if (sl[scl]='[')and((st and 4)=0)and(pos('](',copy(sl,scl,255))>0) then begin
          st:=st or 4;wd:=wd+chr(5);scl:=scl+1;end
        else if (copy(sl,scl,2)='](')and((st and 4)<>0) then begin
          st:=st and 3;wd:=wd+chr(6);scl:=scl+2;
          while (scl<=length(sl))and(sl[scl]<>')') do begin wd:=wd+sl[scl];scl:=scl+1;end;
          wd:=wd+chr(7);scl:=scl+1;end
        else begin wd:=wd+sl[scl];wv:=wv+1;scl:=scl+1;end;
      end;
      if (vis>ind)and(vis+1+wv>w) then begin
        {the line is full: the next one starts at this wd, with the style the wd starts in}
        scl:=ws;st:=sfl mod 16;   {the style before the wd}
        full:=true;fin:=true;
      end else begin
        if vis>ind then begin ln:=ln+' ';vis:=vis+1;end;
        if wv>w-vis then begin
          {a wd longer than the line: cut}
          j:=0;h:=1;
          while (h<=length(wd))and(j<w-vis) do begin
            if wd[h]>=' ' then j:=j+1;ln:=ln+wd[h];h:=h+1;end;
          vis:=w;
        end else begin ln:=ln+wd;vis:=vis+wv;end;
        sfl:=st+16*ind;
      end;
    end;
  until fin;
  if full then sfl:=st+16*mk;
end;
end;

procedure layout;
{the display lines of the open document, and its title (its first heading)}
begin
sr:=0;so:=0;incode:=false;slr:=-1;brec:=-1;
skipblank;settle;
nl:=0;dtitle:='';
ntab:=0;
while (sk>=0)and(nl<maxl) do begin
  if sk=8 then begin
    {a table: its widths when it starts; its first row is the header}
    if (nl=0) or (lkind[nl]<>8) then begin
      if ntab<48 then ntab:=ntab+1;
      measure;sfl:=ntab+64;
    end else sfl:=ntab;
  end;
  nl:=nl+1;
  lrec[nl]:=sr;loff[nl]:=so;lcol[nl]:=scl;lkind[nl]:=sk;lfl[nl]:=sfl;lcode[nl]:=incode;
  if (dtitle='')and(sk=4) then begin
    loadline(sr,so);dtitle:=copy(sl,3,80);end;
  emit(tl);
end;
end;

procedure lineat(n:integer;var ln:strl);
{display line n of the document}
begin
sr:=lrec[n];so:=loff[n];scl:=lcol[n];sk:=lkind[n];sfl:=lfl[n];incode:=lcode[n];
emit(ln);
end;

function plain(var ln:strl):strl;
{a display line without its codes and link targets}
var h:integer;t:strl;intg:boolean;
begin
t:='';intg:=false;
for h:=1 to length(ln) do begin
  if ln[h]=chr(6) then intg:=true
  else if ln[h]=chr(7) then intg:=false
  else if (not intg)and(ln[h]>=' ') then t:=t+ln[h];
end;
plain:=t;
end;
