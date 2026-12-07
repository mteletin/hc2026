{READ: the document reader of the extended HC2000 (hc2000-doc-reader). It
 shows a document (.HCD: headings, paragraphs, lists, notes, code, tables
 and links, the format in D:/docs/READ.HCD) page by page, laid out for the
 console it runs on: the X2 VGA console at the size its MODE and FONT make,
 up to 320 x 128 (the text at most 222 wide), or the ROM console's 64 x 24. READ alone opens D:/docs/INDEX.HCD; READ NAME,
 READ FOLDER/NAME or READ D:FILE.HCD opens that document. Built as READ.COM
 in C:/bin. Parts: PAGED.PAS (software/paged, shared with FM5), READA.PAS and
 this main program (the house Turbo Pascal).}
{$C-}
{$I PAGED.PAS}
{$I READA.PAS}

const maxk=24;   {links a page may show}
      maxb=8;    {documents Esc goes back through}

var nk,selk                :integer;
    krow,kcol,klen         :array[1..24]of integer;
    ktgt                   :array[1..24]of str16;
    nb                     :integer;
    bname                  :array[1..8]of str16;
    bfold,bdrv,btop        :array[1..8]of integer;
    quit                   :boolean;
    arg                    :str80;
    msg                    :str80;

{---------------------------------------------------------------------------
 The page.}
procedure base(k:integer);
{the colours a kind of line is drawn in}
begin
paper(1);ink(7);
if k=4 then ink(6);
if k=5 then ink(5);
if k=6 then ink(4);
if k=9 then ink(6);
if k=10 then ink(5);
if k=7 then begin paper(0);ink(4);end;
end;

procedure show(row,k:integer;var ln:strl);
{display line ln, of kind k, on row row; its links into the page's list}
var h,col,st,start:integer;t:str16;intg,sel:boolean;
begin
gotoxy(1,row);base(k);write(' ');
col:=2;st:=0;intg:=false;start:=0;t:='';sel:=false;
for h:=1 to length(ln) do begin
  c:=ln[h];
  if intg then begin
    if c=chr(7) then begin
      intg:=false;
      if (nk<maxk)and(start>0) then begin
        nk:=nk+1;krow[nk]:=row;kcol[nk]:=start;klen[nk]:=col-start;ktgt[nk]:=t;end;
      start:=0;
    end else if length(t)<16 then t:=t+c;
  end else if c=chr(1) then begin ink(6);st:=st or 1;end
  else if c=chr(2) then begin st:=st and 6;base(k);end
  else if c=chr(3) then begin ink(4);st:=st or 2;end
  else if c=chr(4) then begin st:=st and 5;base(k);end
  else if c=chr(5) then begin
    ink(5);st:=st or 4;start:=col;t:='';
    sel:=(selk>0)and(selk=nk+1);
    if sel then lowvideo;
  end
  else if c=chr(6) then begin
    if sel then highvideo;sel:=false;
    st:=st and 3;base(k);intg:=true;t:='';
  end
  else if col<sw then begin write(c);col:=col+1;end;
end;
if sel then highvideo;
base(k);
if col<sw then spaces(sw-col);
end;

procedure bars;
{the title row and the key row}
var s,p:str80;n,m:integer;
begin
gotoxy(1,1);paper(5);ink(0);
n:=(top-1) div ph+1;m:=(nl-1) div ph+1;if m<1 then m:=1;
str(n,p);s:=' page '+p;str(m,p);s:=s+' of '+p+' ';
p:=dtitle;if p='' then p:=dname;
if length(p)>sw-length(s)-3 then p:=copy(p,1,sw-length(s)-3);
write(' ',p);spaces(sw-1-length(s)-length(p)-1);write(s);
gotoxy(1,sh);paper(0);ink(6);
if msg<>'' then s:=' '+msg
else if sw>=80 then s:=' Space/B page  ^E/^X line  T contents  Tab/Enter link  Esc back  / find  Q quit'
else if sw>=64 then s:=' Spc/B page  T contents  Tab Enter link  Esc back  / find  Q'
else s:=' Spc B T Tab Enter Esc / Q';
if length(s)>sw-1 then s:=copy(s,1,sw-1);
write(s);spaces(sw-1-length(s));
msg:='';
end;

procedure drawpage;
var row,n:integer;
begin
nk:=0;
for row:=2 to sh-1 do begin
  n:=top+row-2;
  if n<=nl then begin lineat(n,tl);show(row,lkind[n],tl);end
  else begin gotoxy(1,row);paper(1);spaces(sw-1);end;
end;
if selk>nk then selk:=0;
bars;
end;

procedure moveto(n:integer);
var last:integer;
begin
last:=nl-ph+1;if last<1 then last:=1;
if n>last then n:=last;if n<1 then n:=1;
top:=n;selk:=0;drawpage;
end;

procedure jumpto(n:integer);
{line n at the top of the page (a heading chosen, a text found), even on the last page}
begin
if n>nl then n:=nl;if n<1 then n:=1;
top:=n;selk:=0;drawpage;
end;

{---------------------------------------------------------------------------
 Opening documents.}
function opendoc(nm:str16;d,u:integer):boolean;
var ok:boolean;
begin
if isopen then begin close(f);isopen:=false;end;
ok:=false;
if (d>=0)and hasdrv(d) then begin
  bdos(14,d);user(u);
  assign(f,nm);
  {$i-}
  reset(f);
  {$i+}
  ok:=ioresult=0;
end;
if ok then begin
  isopen:=true;nrec:=filesize(f);brec:=-1;slr:=-1;
  dfold:=u;ddv:=d;dname:=nm;
  layout;top:=1;selk:=0;
end;
opendoc:=ok;
end;

function upper(s:str80):str80;
var h:integer;
begin for h:=1 to length(s) do s[h]:=upcase(s[h]);upper:=s;end;

function find(t:str80):boolean;
{the document T names: D:FILE.HCD or FILE.HCD as a file of the folder READ
 started in; FOLDER/NAME in /docs/FOLDER; NAME in the current document's
 folder, then /docs, then each folder of /docs}
var h,u:integer;ok:boolean;nm:str16;fd:str80;
begin
t:=upper(t);ok:=false;
if (pos(':',t)>0)or(pos('.',t)>0) then begin
  u:=hu;h:=hd;
  if (length(t)>2)and(t[2]=':') then begin h:=ord(t[1])-65;t:=copy(t,3,80);end;
  ok:=opendoc(copy(t,1,16),h,u);
end else if duser>=0 then begin
  h:=pos('/',t);
  if h>0 then begin
    fd:='/docs/'+copy(t,1,h-1);fd:=copy(fd,1,16);
    u:=-1;for g:=0 to 15 do if upper(fn[g])=upper(fd) then u:=g;
    nm:=copy(t,h+1,8)+'.HCD';
    if u>=0 then ok:=opendoc(nm,ddrv,u);
  end else begin
    nm:=copy(t,1,8)+'.HCD';
    if isopen and (ddv=ddrv) then ok:=opendoc(nm,ddrv,dfold);
    if not ok then ok:=opendoc(nm,ddrv,duser);
    for g:=0 to 15 do
      if (not ok)and(copy(fn[g],1,6)='/docs/') then ok:=opendoc(nm,ddrv,g);
  end;
end;
find:=ok;
end;

procedure follow(t:str16);
{a link: the document it names, with the way back kept}
var n,d,u,p:integer;s:str16;
begin
n:=nb;s:=dname;d:=ddv;u:=dfold;p:=top;
if nb=maxb then begin
  for g:=1 to maxb-1 do begin
    bname[g]:=bname[g+1];bfold[g]:=bfold[g+1];bdrv[g]:=bdrv[g+1];btop[g]:=btop[g+1];end;
  nb:=nb-1;
end;
if find(t) then begin
  nb:=nb+1;bname[nb]:=s;bfold[nb]:=u;bdrv[nb]:=d;btop[nb]:=p;
  drawpage;
end else begin
  if opendoc(s,d,u) then top:=p;
  msg:='No document '+t;drawpage;
end;
end;

procedure back;
var p:integer;
begin
if nb>0 then begin
  p:=btop[nb];
  if opendoc(bname[nb],bdrv[nb],bfold[nb]) then begin top:=p;nb:=nb-1;drawpage;end;
end;
end;

{---------------------------------------------------------------------------
 Contents and find.}
procedure contents;
{the headings, one a row; ^E/^X move, Enter goes to the one chosen, Esc stays}
var hl:array[1..200]of integer;nh,cur,first,row,n,h:integer;done:boolean;s:strl;
begin
nh:=0;
for n:=1 to nl do if (lkind[n] in [4,5,6])and(nh<200) then
  if (n=1)or(lkind[n-1]<>lkind[n])or(lrec[n-1]<>lrec[n])or(goff(n-1)<>goff(n)) then begin nh:=nh+1;hl[nh]:=n;end;
if nh=0 then begin msg:='No headings';bars;end
else begin
  cur:=1;for n:=1 to nh do if hl[n]<=top then cur:=n;
  done:=false;
  repeat
    first:=((cur-1) div ph)*ph+1;
    for row:=2 to sh-1 do begin
      n:=first+row-2;gotoxy(1,row);paper(1);ink(7);
      if n<=nh then begin
        lineat(hl[n],tl);s:=plain(tl);
        h:=2*(lkind[hl[n]]-4);s:=copy('      ',1,h)+s;
        if length(s)>sw-3 then s:=copy(s,1,sw-3);
        base(lkind[hl[n]]);write(' ');
        if n=cur then lowvideo;write(s);if n=cur then highvideo;
        spaces(sw-2-length(s));
      end else spaces(sw-1);
    end;
    msg:='Contents: ^E/^X choose, Enter go, Esc stay';bars;
    read(kbd,c);
    if (c=chr(5))and(cur>1) then cur:=cur-1;
    if (c=chr(24))and(cur<nh) then cur:=cur+1;
    if c=chr(13) then begin done:=true;jumpto(hl[cur]);end;
    if c=chr(27) then begin done:=true;drawpage;end;
  until done;
end;
end;

procedure findtext;
var t:str80;n:integer;found:boolean;
begin
t:='';
repeat
  gotoxy(1,sh);paper(0);ink(6);write(' Find: ',t);spaces(sw-9-length(t));
  read(kbd,c);
  if (c>=' ')and(c<chr(127))and(length(t)<30) then t:=t+c;
  if ((c=chr(8))or(c=chr(127)))and(length(t)>0) then t:=copy(t,1,length(t)-1);
until (c=chr(13))or(c=chr(27));
if (c=chr(13))and(t<>'') then begin
  t:=upper(t);found:=false;n:=top+1;
  while (not found)and(n<=nl) do begin
    lineat(n,tl);if pos(t,upper(plain(tl)))>0 then found:=true else n:=n+1;end;
  if found then jumpto(n)
  else begin msg:='Not found: '+t;bars;end;
end else bars;
end;

{---------------------------------------------------------------------------
 The program.}
begin
hd:=bdos(25);hu:=bdos(32,255);
{the command tail, before any file is opened (and before gate, which reads
 through $80)}
arg:='';for g:=1 to mem[$80] do if mem[$80+g]<>32 then arg:=arg+chr(mem[$80+g]);
if gate<>$40 then begin
  writeln('READ needs the extended HC2000, with its paged RAM.');halt;end;
screen;drives;
isopen:=false;nb:=0;msg:='';duser:=-1;ddrv:=3;
if hasdrv(3) then begin
  readfold(3);
  for g:=0 to 15 do if fn[g]='/docs' then duser:=g;
end;
if arg='' then arg:='INDEX';
if not find(arg) then begin
  bdos(14,hd);user(hu);
  if duser<0 then writeln('READ: no D:/docs folder on this machine; READ D:FILE.HCD reads a file.')
  else writeln('READ: no document ',arg,'.');
end else begin
  hidek;drawpage;
  quit:=false;
  repeat
    read(kbd,c);
    if c=chr(24) then moveto(top+1);
    if c=chr(5) then moveto(top-1);
    if (c=' ')or(c=chr(3)) then moveto(top+ph);
    if c=chr(18) then moveto(top-ph);
    if c=chr(9) then begin
      if nk>0 then begin selk:=selk mod nk+1;drawpage;end;end;
    if (c=chr(13))and(selk>0) then follow(ktgt[selk]);
    if c=chr(27) then back;
    if c='/' then findtext;
    c:=upcase(c);
    if c='B' then moveto(top-ph);
    if c='T' then contents;
    if c='<' then moveto(1);
    if c='>' then moveto(nl);
    if c='Q' then quit:=true;
  until quit;
  if isopen then close(f);
  paper((attr0 div 8) and 7);ink(attr0 and 7);highvideo;clrscr;showk;
  bdos(14,hd);user(hu);
end;
end.
