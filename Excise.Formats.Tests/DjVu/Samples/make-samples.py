# Makes the sample files, in ./out. Run it in an empty directory; needs Pillow, djvulibre-bin and minidjvu.
# The text and pictures are ours. The *.gz files are DjVuLibre's drawing of each sample, to compare with.
import gzip, os, subprocess
from PIL import Image, ImageDraw, ImageFont
def run(*a): subprocess.run(a, check=True, stdout=subprocess.DEVNULL)
SANS='/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf'
font=ImageFont.truetype(SANS,30); W,H=600,400
LINES=[["Excise reads scanned","pages and their text."],["Вторая страница","этой книги."],["The third page has","a link and a rotation."]]
def draw(lines, size=(W,H)):
    im=Image.new('L',size,255); d=ImageDraw.Draw(im); words=[]
    for i,l in enumerate(lines):
        x,y=40,60+i*60; lw=[]
        for w in l.split():
            d.text((x,y),w,font=font,fill=0); b=d.textbbox((x,y),w,font=font)
            lw.append((w,b[0],size[1]-b[3],b[2],size[1]-b[1])); x+=d.textlength(w+' ',font=font)
        words.append(lw)
    return im.point(lambda v:255 if v>=128 else 0).convert('1',dither=0),words
def text(words):
    o='(page 0 0 %d %d'%(W,H)
    for l in words:
        o+='\n (line %d %d %d %d'%(min(w[1] for w in l),min(w[2] for w in l),max(w[3] for w in l),max(w[4] for w in l))
        for w in l: o+='\n  (word %d %d %d %d "%s")'%(int(w[1]),int(w[2]),int(w[3]),int(w[4]),w[0])
        o+=')'
    return o+')\n'
def expect(djvu,name,page=1,fmt='pbm'):
    run('ddjvu','-format='+fmt,'-page=%d'%page,*(['-mode=mask'] if fmt=='pbm' else []),djvu,'t.out')
    open('out/'+name+'.'+fmt+'.gz','wb').write(gzip.compress(open('t.out','rb').read(),9,mtime=0))
os.makedirs('out')
ws=[]
for i,l in enumerate(LINES):
    if i==2: # stored on its side
        im,w=draw(l,(H,W)); im=im.rotate(-90,expand=True)
        w=[[(t,y0,H-x1,y1,H-x0) for t,x0,y0,x1,y1 in line] for line in w]
    else: im,w=draw(l)
    im.save('p%d.pbm'%i); im.save('p%d.tif'%i,dpi=(150,150)); ws.append(w)
run('minidjvu','-d','150','-p','3','-l','p0.tif','p1.tif','p2.tif','book.djvu')
for i in range(3): expect('book.djvu','book-%d'%(i+1),i+1)
script='set-outline\n("bookmarks" ("First page" "#1" ("Third page" "#3")) ("Вторая" "#2") ("Site" "https://example.com/"))\n.\n'
for i in range(3):
    script+='select %d\nset-txt\n%s.\n'%(i+1,text(ws[i]))
script+='''select 3
set-ant
(maparea "#1" "To the first page" (rect 40 280 100 40) (none))
(maparea (url "https://example.com/a?b=(1)" "_blank") "A \\"site\\"" (poly 200 200 300 200 250 260) (none))
.
set-rotation 1
select 2
set-page-title "ii"
save
'''
open('s','w',encoding='utf8').write(script)
run('djvused','-u','book.djvu','-f','s'); os.rename('book.djvu','out/book.djvu')
os.makedirs('out/indirect'); run('djvmcvt','-i','out/book.djvu','out/indirect','index.djvu')
# color: a smooth picture behind, letters in several colors in front
bg=Image.new('RGB',(W,H)); px=bg.load()
for y in range(H):
    for x in range(W): px[x,y]=(255-x//6,200+y//10,150+(x+y)//10)
bg.resize((201,133)).save('bg.ppm'); small=bg.resize((W//3,(H+2)//3)); small.save('small.ppm')
run('c44','-dpi','150','-slice','72+11+10','bg.ppm','out/photo.djvu'); expect('out/photo.djvu','photo',fmt='ppm')
bg.resize((201,133)).convert('L').save('g.pgm'); run('c44','-dpi','150','-slice','72+11','g.pgm','out/gray.djvu'); expect('out/gray.djvu','gray',fmt='ppm')
col=Image.new('RGB',(W,H),(255,255,255)); d=ImageDraw.Draw(col)
for i,(t,c) in enumerate([("Red words",(200,0,0)),("Green words",(0,130,0)),("Blue words",(0,0,220))]): 
    m=Image.new('1',(W,H)); ImageDraw.Draw(m).text((40,60+80*i),t,font=font,fill=1); col.paste(c,(0,0),m)
col.save('col.ppm'); run('cpaldjvu','-dpi','150','-colors','8','col.ppm','out/palette.djvu'); expect('out/palette.djvu','palette',fmt='ppm')
# layers put together: mask + background + foreground picture
run('cjb2','-dpi','150','p0.pbm','m.djvu'); run('djvuextract','m.djvu','Sjbz=m.jb2')
run('c44','-dpi','50','-slice','72+11+10','small.ppm','sm.djvu'); run('djvuextract','sm.djvu','BG44=bg.iw4')
fg=Image.new('RGB',(W//12,(H+11)//12)); px=fg.load()
for y in range(fg.height):
    for x in range(fg.width): px[x,y]=(5*x%256,0,100)
fg.save('fg.ppm'); run('c44','-dpi','25','-slice','100','fg.ppm','fg.djvu') ; run('djvuextract','fg.djvu','BG44=fg.iw4')
run('djvumake','out/layers.djvu','INFO=%d,%d,150'%(W,H),'Sjbz=m.jb2','FG44=fg.iw4','BG44=bg.iw4'); expect('out/layers.djvu','layers',fmt='ppm')
small.save('bg.jpg',quality=85); fg.save('fg.jpg',quality=85)
im=Image.open('p0.pbm'); im.save('m.tif',compression='group4'); t=Image.open('m.tif'); raw=open('m.tif','rb').read(); off=t.tag_v2[273][0]; n=t.tag_v2[279][0]

invert=t.tag_v2[262]==1
head=b'MMR'+bytes([1 if invert else 0])+W.to_bytes(2,'big')+H.to_bytes(2,'big')
open('m.mmr','wb').write(head+raw[off:off+n])
def chunk(i,b): return i+len(b).to_bytes(4,'big')+b+(b'\0' if len(b)%2 else b'')
info=chunk(b'INFO',W.to_bytes(2,'big')+H.to_bytes(2,'big')+bytes([24,0,150,0,22,1]))
body=b'DJVU'+info+chunk(b'Smmr',open('m.mmr','rb').read())+chunk(b'FGjp',open('fg.jpg','rb').read())+chunk(b'BGjp',open('bg.jpg','rb').read())
open('out/fax-and-jpeg.djvu','wb').write(b'AT&T'+chunk(b'FORM',body))
# 143 stripes that touch, each with the next of three colors, over two thirds of the page
st=Image.new('RGB',(W,H)); px=st.load()
for y in range(H):
    for x in range(W): px[x,y]=[(200,0,0),(0,130,0),(0,0,220)][(x+y)//2%3]
st.save('st.ppm'); run('cpaldjvu','-dpi','150','-colors','8','st.ppm','st.djvu'); run('djvuextract','st.djvu','Sjbz=st.jb2')
open('i','wb').write(b''.join((i%3).to_bytes(2,'big') for i in range(143))); run('bzz','-e','i','i.bzz')
open('st.fgbz','wb').write(b'\x80\0\3'+bytes([0,0,200, 0,130,0, 220,0,0])+(143).to_bytes(3,'big')+open('i.bzz','rb').read())
run('djvumake','out/stripes.djvu','INFO=600,400,150','Sjbz=st.jb2','FGbz=st.fgbz'); expect('out/stripes.djvu','stripes',fmt='ppm')
# text in several compressed blocks
open('n.txt','w').write('\n'.join(str(i%100) for i in range(12000))); run('bzz','-e10','n.txt','out/numbers.bzz')
