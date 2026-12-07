{READA: the machine, the document file and the layout of READ (hc2000-doc-reader).}
type str16=string[16];
     str80=string[80];
     strl=string[255];

const maxl:integer=2400;   {display lines a document may lay out to}
      linepage:integer=16899; {paged RAM page ($4203) of the display lines' other four bytes: each
                               line's offset, column, flags and code mark at (n-1)*4. In paged RAM, as
                               FM5's panels are, so that READ fits under CP/M 3.9's TPA top}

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
    sll                    :integer;  {its length, kept: Turbo Pascal 3 pushes the whole line to take its length}
    slr,slo,snr,sno        :integer;
    seof                   :boolean;
    {a display line's start, and the state emit works on}
    sr,so,scl,sk,sfl       :integer;
    incode                 :boolean;
    tl                     :strl;     {a display line the layout makes and drops}
    meas                   :boolean;  {the layout only measures: emit builds no text}
    tcw                    :array[1..48,1..8]of byte;  {each table's column widths}
    ntab                   :integer;
    {the display lines of the document: each one's record and kind here, the rest in linepage}
    lrec                   :array[1..2400]of integer;
    lkind                  :array[1..2400]of byte;
    lcache                 :array[0..15]of byte;  {four lines' details from linepage, from lcfirst on}
    lcfirst                :integer;              {0: none}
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
{A:, B:, the hard disks from C: on the machines whose identity names them.
 Under CP/M 3 (BDOS 12 from 30h on) BDOS errors come back to READ instead of
 ending it, and a hard disk the BIOS does not have (no disk in its slot) is
 left out}
var h,s,v:integer;id:array[0..15]of integer;
begin
v:=bdos(12);if v>=$30 then bdos(45,255);
npd:=0;adddrv(0);adddrv(1);
s:=0;for h:=0 to 15 do begin id[h]:=idb(h);if h<15 then s:=s+id[h];end;
if (id[0]=72)and(id[1]=67)and(id[2]=50)and(id[3]=75)and(id[15]=s mod 256) then
  if (id[7] and 1)<>0 then for h:=1 to id[11] do
    if v<$30 then adddrv(1+h)
    else begin bdos(14,1+h);if bdos(25)=1+h then adddrv(1+h);end;
if v>=$30 then bdos(14,hd);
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
  sl[0]:=chr(n);sll:=n;
  snr:=r;sno:=o;
end;
end;

function starts(t:str16):boolean;
{the loaded line starts with t: compared in place, as copy(sl,...) would push the whole line (Turbo Pascal 3
 evaluates every operand of a condition, so each copy in a test costs a line's copy every time)}
var h:integer;ok:boolean;
begin
ok:=sll>=ord(t[0]);h:=1;
while ok and (h<=ord(t[0])) do begin ok:=sl[h]=t[h];h:=h+1;end;
starts:=ok;
end;

function kindof:integer;
{what the loaded line starts: 0 blank, 1 text, 2 list item, 3 numbered item,
 4-6 headings, 7 code fence, 8 table row, 9 note, 10 rule}
var h,r:integer;
begin
h:=1;while (h<=sll)and(sl[h]=' ') do h:=h+1;
r:=1;
if h>sll then r:=0
else if starts('```') then r:=7
else if starts('# ') then r:=4
else if starts('## ') then r:=5
else if starts('### ') then r:=6
else if sl[1]='|' then r:=8
else if starts('- ') then r:=2
else if starts('* ') then r:=2
else if starts('> ') then r:=9
else if sl='>' then r:=9
else if starts('---') then begin
  r:=10;for h:=1 to sll do if sl[h]<>'-' then r:=1;end
else if sl[1] in ['0'..'9'] then begin
  h:=1;while (h<sll)and(sl[h] in ['0'..'9']) do h:=h+1;
  if h<sll then if (sl[h]='.')and(sl[h+1]=' ') then r:=3;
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
for h:=1 to sll do begin
  if not (sl[h] in ['|','-',':',' ']) then b:=false;
  if sl[h]='-' then d:=true;
end;
issep:=b and d;
end;

function ncells:integer;
{the cells of the loaded table row: '| a | b |' has two}
var h,n:integer;
begin
n:=0;for h:=1 to sll do if sl[h]='|' then n:=n+1;
if sl[sll]='|' then n:=n-1;
if n>8 then n:=8;
ncells:=n;
end;

function cell(i:integer):strl;
{cell i of the loaded table row, without its spaces and backquotes}
var h,n,a,b:integer;t:strl;
begin
n:=0;a:=0;b:=sll+1;
for h:=1 to sll do if sl[h]='|' then begin
  n:=n+1;
  if n=i then a:=h;
  if (n=i+1)and(b>sll) then b:=h;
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

procedure app(var s:strl;ch:char);
{ch onto the end of s, in place (s keeps at most 255)}
begin if ord(s[0])<255 then begin s[0]:=succ(s[0]);s[ord(s[0])]:=ch;end;end;

procedure apps(var s,t:strl);
{t onto the end of s, in place: no copy of s, as s:=s+t makes}
var n:integer;
begin
n:=ord(t[0]);if ord(s[0])+n>255 then n:=255-ord(s[0]);
if n>0 then begin move(t[1],s[ord(s[0])+1],n);s[0]:=chr(ord(s[0])+n);end;
end;

procedure emit(var ln:strl);
{the display line that starts at sr,so,scl (kind sk, flags sfl: 1 bold, 2 code,
 4 link, the indent times 16) as text with style codes, and the state of the
 next one. Codes: 1/2 bold on/off, 3/4 code on/off, 5 link on, 6 link end
 followed by its target and 7. While the layout measures (meas) it only
 finds where the next display line starts, and builds no text.}
var w,ind,st,vis,h,j,wv,ws,mk:integer;
    wd:strl;
    fin,ok,full,lk:boolean;
begin
ln:='';
if sk=0 then begin
  loadline(sr,so);sr:=snr;so:=sno;skipblank;settle;
end else if sk=8 then begin
  {a table row: its cells padded to the table's column widths; the header in the bold colour}
  loadline(sr,so);
  if not meas then begin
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
  end;
  sr:=snr;so:=sno;settle;
end else if sk in [7,10] then begin
  loadline(sr,so);
  if not meas then begin
    if sk=10 then begin for h:=1 to tw do app(ln,'-');end
    else if sll>tw then ln:=copy(sl,1,tw-1)+'>'
    else ln:=sl;
  end;
  sr:=snr;so:=sno;settle;
end else begin
  ind:=sfl div 16;st:=sfl mod 16;
  {a continuation line's indent: the item's marker when this is its first line}
  loadline(sr,so);mk:=ind;
  if (ind=0)and(sk in [2,3]) then mk:=marker;
  if not meas then begin
    for h:=1 to ind do app(ln,' ');
    if (st and 1)<>0 then app(ln,chr(1));
    if (st and 2)<>0 then app(ln,chr(3));
    if (st and 4)<>0 then app(ln,chr(5));
  end;
  vis:=ind;w:=tw;
  fin:=false;full:=false;
  repeat
    loadline(sr,so);
    while (scl<=sll)and(sl[scl]=' ') do scl:=scl+1;
    if scl>sll then begin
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
      while (scl<=sll)and(sl[scl]<>' ') do begin
        if (sl[scl]='\')and(scl<sll) then begin
          if not meas then app(wd,sl[scl+1]);wv:=wv+1;scl:=scl+2;end
        else if (sl[scl]='*')and(scl<sll)and(sl[scl+1]='*') then begin
          st:=st xor 1;if not meas then if (st and 1)<>0 then app(wd,chr(1)) else app(wd,chr(2));scl:=scl+2;end
        else if sl[scl]='`' then begin
          st:=st xor 2;if not meas then if (st and 2)<>0 then app(wd,chr(3)) else app(wd,chr(4));scl:=scl+1;end
        else begin
          {a link starts at a '[' with a '](' after it: the search only there}
          lk:=false;
          if (sl[scl]='[')and((st and 4)=0) then lk:=pos('](',copy(sl,scl,255))>0;
          if lk then begin
            st:=st or 4;if not meas then app(wd,chr(5));scl:=scl+1;end
          else if (sl[scl]=']')and(scl<sll)and(sl[scl+1]='(')and((st and 4)<>0) then begin
            st:=st and 3;if not meas then app(wd,chr(6));scl:=scl+2;
            while (scl<=sll)and(sl[scl]<>')') do begin if not meas then app(wd,sl[scl]);scl:=scl+1;end;
            if not meas then app(wd,chr(7));scl:=scl+1;end
          else begin if not meas then app(wd,sl[scl]);wv:=wv+1;scl:=scl+1;end;
        end;
      end;
      if (vis>ind)and(vis+1+wv>w) then begin
        {the line is full: the next one starts at this wd, with the style the wd starts in}
        scl:=ws;st:=sfl mod 16;   {the style before the wd}
        full:=true;fin:=true;
      end else begin
        if vis>ind then begin if not meas then app(ln,' ');vis:=vis+1;end;
        if wv>w-vis then begin
          {a wd longer than the line: cut}
          if not meas then begin
            j:=0;h:=1;
            while (h<=ord(wd[0]))and(j<w-vis) do begin
              if wd[h]>=' ' then j:=j+1;app(ln,wd[h]);h:=h+1;end;
          end;
          vis:=w;
        end else begin if not meas then apps(ln,wd);vis:=vis+wv;end;
        sfl:=st+16*ind;
      end;
    end;
  until fin;
  if full then sfl:=st+16*mk;
end;
end;

procedure putl(n:integer);
{display line n's offset, column, flags and code mark (so, scl, sfl, incode) into linepage}
begin
lcfirst:=0;
mem[$5c]:=so;mem[$5d]:=scl;mem[$5e]:=sfl;mem[$5f]:=ord(incode);
pbytes(linepage,(n-1)*4,4,true);
end;

procedure getl(n:integer);
{display line n's offset, column, flags and code mark from linepage, read four
 lines at a time: a page is drawn line after line}
var k:integer;
begin
if (lcfirst=0)or(n<lcfirst)or(n>lcfirst+3) then begin
  pbytes(linepage,(n-1)*4,16,false);
  for k:=0 to 15 do lcache[k]:=mem[$5c+k];
  lcfirst:=n;end;
k:=(n-lcfirst)*4;
so:=lcache[k];scl:=lcache[k+1];sfl:=lcache[k+2];incode:=lcache[k+3]<>0;
end;

function goff(n:integer):integer;
{display line n's offset in its record}
begin pbytes(linepage,(n-1)*4,1,false);goff:=mem[$5c];end;

procedure layout;
{the display lines of the open document, and its title (its first heading)}
begin
sr:=0;so:=0;incode:=false;slr:=-1;brec:=-1;meas:=true;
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
  lrec[nl]:=sr;lkind[nl]:=sk;putl(nl);
  if (dtitle='')and(sk=4) then begin
    loadline(sr,so);dtitle:=copy(sl,3,80);end;
  emit(tl);
end;
meas:=false;
end;

procedure lineat(n:integer;var ln:strl);
{display line n of the document}
begin
sr:=lrec[n];sk:=lkind[n];getl(n);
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
