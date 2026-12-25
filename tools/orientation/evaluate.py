import sys,random,numpy as np
from multiprocessing import Pool
from pages import *
W=dict(np.load(sys.argv[1]))
def net(x):
    def conv(x,w,b):
        v=np.lib.stride_tricks.sliding_window_view(x,(3,3),(1,2)); return np.maximum(0,np.einsum('nrcikl,klio->nrco',v,w,optimize=True)+b)
    x=conv(x[...,None],W['w1'],W['b1']); n=len(x); x=x.reshape(n,9,2,9,2,16).max((2,4)); x=conv(conv(x,W['w2'],W['b2']),W['w3'],W['b3'])
    o=x.reshape(n,-1)@W['w4']+W['b4']; o-=o.max(1,keepdims=True); return o-np.log(np.exp(o).sum(1,keepdims=True))
def one(a):
    kind,seed=a; r=random.Random(9000+seed); g=page(kind,r,True); q=seed%4; g=np.rot90(g,-q).copy(); c=crops(g)
    if len(c)<25: return kind,None,0,len(c),0
    l=net(c); s=np.maximum(l,-5).mean(0); o=np.argsort(-s); return kind,bool(o[0]==q),float(s[o[0]]-s[o[1]]),len(c),float((l.argmax(1)==q).mean())
if __name__=='__main__':
    ks=['yoko','wide','tate','en','table','slide','few','photo','shapes']
    with Pool(4) as p: R=p.map(one,[(k,i) for k in ks for i in range(40)],4)
    for k in ks:
        v=[x for x in R if x[0]==k]; j=[x for x in v if x[1] is not None]
        g=sorted(x[2] for x in j if x[1]); b=sorted(x[2] for x in j if not x[1])
        print(f"{k:7} judged {len(j)}/{len(v)} right {len(g)} wrong {len(b)} | right margin min {g[0] if g else 0:.2f} p10 {g[len(g)//10] if g else 0:.2f} | wrong max {b[-1] if b else 0:.2f} | glyph acc {np.mean([x[4] for x in j]) if j else 0:.2f}")
