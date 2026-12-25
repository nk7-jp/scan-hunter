import sys,random,numpy as np
from multiprocessing import Pool
from pages import *
K=['yoko']*5+['wide']+['tate']*4+['en']*4+['table']*3+['slide']
def one(a):
    seed,test=a; r=random.Random(seed); return crops(page(K[seed%len(K)],r,test),160)
if __name__=='__main__':
    with Pool(4) as p: x=np.concatenate(p.map(one,[(i,False) for i in range(1300)],8))
    np.save('train.npy',(x*255).astype('uint8')); print(x.shape)
