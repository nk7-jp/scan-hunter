import numpy as np, random, glob
from PIL import Image, ImageDraw, ImageFont, ImageFilter
from scipy import ndimage
from fontTools.ttLib import TTFont
import os
N='/usr/share/fonts/opentype/noto/'
for p in glob.glob('fonts/x/*/package/files/*japanese-400-normal.woff2')+glob.glob('fonts/x/*/package/files/*latin-400-normal.woff2'):
    o='fonts/'+os.path.basename(p)[:-6]+'.ttf'
    if not os.path.exists(o):
        t=TTFont(p); t.flavor=None; t.save(o)
def pair(n): return (f'fonts/{n}-japanese-400-normal.ttf',f'fonts/{n}-latin-400-normal.ttf')
import functools
JA_TRAIN=[(N+f'Noto{s}CJK-{w}.ttc',)*2 for s in('Sans','Serif') for w in('Regular','Bold') if os.path.exists(N+f'Noto{s}CJK-{w}.ttc')]+[pair(n) for n in ['shippori-mincho','zen-kaku-gothic-new','m-plus-1p','kosugi','sawarabi-mincho','zen-old-mincho','klee-one','zen-maru-gothic']]
JA_TEST=[pair('biz-udgothic'),pair('biz-udmincho')]
D='/usr/share/fonts/'
EN_TRAIN=[(D+x,)*2 for x in ['truetype/dejavu/DejaVuSans.ttf','truetype/dejavu/DejaVuSerif-Bold.ttf','opentype/inter/Inter-Medium.otf','truetype/freefont/FreeSansBoldOblique.ttf','truetype/crosextra/Carlito-Bold.ttf','truetype/liberation/LiberationSans-Regular.ttf','truetype/liberation/LiberationMono-Bold.ttf','truetype/liberation/LiberationSerif-Italic.ttf']]
EN_TEST=[(D+'truetype/liberation/LiberationSerif-Regular.ttf',)*2,(D+'truetype/jetbrains-mono/JetBrainsMono-Regular.ttf',)*2]
@functools.lru_cache(400)
def font(p,s): return ImageFont.truetype(p,s)
KANJI=[bytes([a,b]).decode('shift_jis') for a in range(0x88,0x99) for b in list(range(0x40,0x7f))+list(range(0x80,0xfd)) if (a>0x88 or b>=0x9f) and not(a==0x98 and b>0x72)]
HIRA='のにはをたがでてとしれさあいるもなりかすこられんきまくよそせどけわえみおちつうめやじばだげごろ'
KATA='アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユラリルレロワンーガグデドバブプ'
def ja(r,n):
    o=''
    while len(o)<n:
        k=r.random()
        if k<.42: o+=''.join(r.choice(HIRA[:20] if r.random()<.6 else HIRA) for _ in range(r.randint(1,4)))
        elif k<.55: o+=''.join(r.choice(KATA) for _ in range(r.randint(2,6)))
        elif k<.88: o+=''.join(r.choice(KANJI) for _ in range(r.randint(1,4)))
        elif k<.94: o+=str(r.randrange(10000))
        elif k<.96: o+=''.join(r.choice('ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghiklmnoprstu') for _ in range(3))
        else: o+=r.choice('、。、。・「」（）')
    return o[:n]
def en(r,n):
    L='eeeeeeeeeeeetttttttttaaaaaaaaooooooooiiiiiiinnnnnnnsssssshhhhhhrrrrrrddddllllcccuuummmwwffggyyppbbvkjxqz'
    o=''
    while len(o)<n:
        w=''.join(r.choice(L) for _ in range(r.randint(1,10)))
        k=r.random()
        if k<.1: w=w.capitalize()
        elif k<.13: w=w.upper()
        elif k<.18: w=str(r.randrange(3000))
        o+=w+r.choice([' ']*9+[', ','. '])
    return o[:n]
def put(d,x,y,t,fp,s,c):
    a,b=font(fp[0],s),font(fp[1],s)
    if fp[0]==fp[1]: d.text((x,y),t,font=a,fill=c); return x+a.getlength(t)
    # 日本語と欧文でフォントが分かれている
    base=y+s*.88; i=0
    while i<len(t):
        j=i; asc=t[i]<'\u0100'
        while j<len(t) and (t[j]<'\u0100')==asc: j+=1
        f=b if asc else a; d.text((x,base),t[i:j],font=f,fill=c,anchor='ls'); x+=f.getlength(t[i:j]); i=j
    return x
def page(kind,r,test=False):
    """150dpi、正しい向きのページ"""
    W,H=(1240,1754) if r.random()<.75 else (874,1240)
    if kind in('wide','slide') or (kind!='tate' and r.random()<.15): W,H=H,W
    if kind=='tate' and r.random()<.2: W,H=H,W
    im=Image.new('L',(W,H),255); d=ImageDraw.Draw(im)
    fj=r.choice(JA_TEST if test else JA_TRAIN); fe=r.choice(EN_TEST if test else EN_TRAIN)
    s=r.choice([17,19,20,22,23,25,29,33]) if kind!='slide' else r.choice([36,44,55,65]); c=r.choice([0,20,50,90])
    m=r.randint(70,150)
    if kind in('yoko','wide','en','slide'):
        g=en if kind=='en' else ja; f=fe if kind=='en' else fj
        put(d,W*.3,m,g(r,10),f,int(s*1.6),c)
        y=m+s*4; lp=r.choice([1.35,1.6,1.9]); em=.5 if kind=='en' else 1.0
        while y<H-m:
            if r.random()>.1: put(d,m,y,g(r,int((W-2*m)/s/em*(r.random() if r.random()<.35 else .93))),f,s,c)
            y+=s*lp
    elif kind=='tate':
        x=W-m-s; lp=r.choice([1.5,1.8,2.1])
        while x>m:
            y=m
            if r.random()>.1:
                n=int((H-2*m)/(s*1.03)*(r.random() if r.random()<.3 else 1))
                for ch in ja(r,n):
                    if ch in '「」（）ー0123456789' or ch.isascii(): continue
                    dx=(s*.6,-s*.6) if ch in '、。' else (0,0)
                    d.text((x+dx[0],y+dx[1]),ch,font=font(fj[0],s),fill=c); y+=s*1.03
            x-=s*lp
    elif kind=='table':
        rh=int(s*r.choice([1.6,2.2])); cols=sorted(r.sample(range(m,W-m-100,60),4)); y=m+100
        put(d,W*.35,m,ja(r,6),fj,int(s*1.5),c)
        while y<H-m:
            d.line((cols[0],y,W-m,y),fill=c,width=r.choice([1,2]))
            for i,x in enumerate(cols):
                ww=(cols+[W-m])[i+1]-x; n=max(1,min(int(ww/s)-1,8))
                if r.random()<.85: put(d,x+6,y+rh*.15,ja(r,r.randint(1,n)) if i<2 else f'{r.randrange(200000):,}'[:max(1,int(ww/s*1.6)-1)],fj,s,c)
            y+=rh
        for x in cols+[W-m]: d.line((x,m+100,x,y-rh),fill=c,width=1)
    elif kind=='few':
        y=m
        for _ in range(r.randint(3,6)): put(d,m+r.random()*200,y,ja(r,r.randint(6,16)),fj,s,c); y+=s*r.randint(2,8)
    elif kind=='photo':
        a=np.random.default_rng(r.randrange(1<<30)); b=np.zeros((H,W))
        for k in(8,30,90,250): b+=np.asarray(Image.fromarray((a.random((k,k))*255).astype('uint8')).resize((W,H),Image.BICUBIC),float)*r.random()
        return ((b-b.min())/(b.max()-b.min())*255).astype('uint8')
    elif kind=='shapes':
        for _ in range(r.randint(10,300)):
            x,y=r.random()*W,r.random()*H; q=r.randint(5,60); z=r.random()
            if z<.3: d.ellipse((x,y,x+q,y+r.randint(5,60)),outline=c,width=2)
            elif z<.6: d.line((x,y,x+r.randint(-50,50),y+r.randint(-50,50)),fill=c,width=2)
            else: d.polygon([(x+r.randint(-30,30),y+r.randint(-30,30)) for _ in range(4)],fill=c)
    im=im.rotate(r.uniform(-.7,.7),Image.BICUBIC,fillcolor=255)
    im=im.filter(ImageFilter.GaussianBlur(r.uniform(0,.8)))
    a=np.asarray(im,np.float32)+np.random.default_rng(r.randrange(1<<30)).normal(0,r.uniform(0,6),(H,W))
    if r.random()<.2: a=np.where(a<r.randint(110,190),0,255)
    return np.clip(a,0,255).astype('uint8')

SIDE=20
def boxes(g):
    """文字らしい塊（l,t,r,b）。90度回しても同じになるように作る。"""
    lab,_=ndimage.label(g<160,np.ones((3,3)))
    bs=[(s[1].start,s[0].start,s[1].stop,s[0].stop) for s in ndimage.find_objects(lab)]
    bs=[b for b in bs if 3<=max(b[2]-b[0],b[3]-b[1])<=100]
    big=sorted(max(b[2]-b[0],b[3]-b[1]) for b in bs if max(b[2]-b[0],b[3]-b[1])>=8)
    if len(big)<10: return []
    S=big[int(len(big)*.7)]; lim=S*1.15
    bs.sort(key=lambda b:-(b[2]-b[0])*(b[3]-b[1])); C=int(lim)+1; grid={}
    for i,b in enumerate(bs): grid.setdefault((b[0]//C,b[1]//C),[]).append(i)
    used=[False]*len(bs); out=[]
    for i,b in enumerate(bs):
        if used[i]: continue
        used[i]=True; l,t,r,q=b
        cx,cy=b[0]//C,b[1]//C
        near=sorted((max(0,max(bs[j][0]-r,l-bs[j][2]))+max(0,max(bs[j][1]-q,t-bs[j][3])),j) for x in range(cx-2,cx+3) for y in range(cy-2,cy+3) for j in grid.get((x,y),()) if not used[j])
        for _,j in near:
            e=bs[j]; L,T,R,Q=min(l,e[0]),min(t,e[1]),max(r,e[2]),max(q,e[3])
            if R-L<=lim and Q-T<=lim: l,t,r,q=L,T,R,Q; used[j]=True
        m=max(r-l,q-t)
        if .5*S<=m<=1.5*S and min(r-l,q-t)>=.2*S: out.append((l,t,r,q))
    out.sort(key=lambda b:(b[1],b[0]))
    return out
def crop(g,b):
    """塊を中央に置いた SIDE×SIDE。面積平均で縮める。白=0、黒=1"""
    n=max(b[2]-b[0],b[3]-b[1])*1.12; x0=(b[0]+b[2]-n)/2; y0=(b[1]+b[3]-n)/2
    im=Image.fromarray(g) if not isinstance(g,Image.Image) else g
    a=np.asarray(im.transform((SIDE*3,SIDE*3),Image.AFFINE,(n/SIDE/3,0,x0,0,n/SIDE/3,y0),Image.BILINEAR,fillcolor=255),np.float32)
    a=1-a.reshape(SIDE,3,SIDE,3).mean((1,3))/255
    return a/max(.3,a.max())
def crops(g,maxn=400):
    bs=boxes(g)
    if len(bs)>maxn: bs=[bs[int(i*len(bs)/maxn)] for i in range(maxn)]
    im=Image.fromarray(g)
    return np.stack([crop(im,b) for b in bs]) if bs else np.zeros((0,SIDE,SIDE),np.float32)
