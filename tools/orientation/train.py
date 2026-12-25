import numpy as np, jax, jax.numpy as jnp, time, sys
x=np.load(sys.argv[1]); print(x.shape)
k=jax.random.split(jax.random.PRNGKey(0),4)
def ini(k,s): return jax.random.normal(k,s)*np.sqrt(2/np.prod(s[:-1]))
P=dict(w1=ini(k[0],(3,3,1,16)),b1=jnp.zeros(16),w2=ini(k[1],(3,3,16,32)),b2=jnp.zeros(32),w3=ini(k[2],(3,3,32,32)),b3=jnp.zeros(32),w4=ini(k[3],(800,4))*.1,b4=jnp.zeros(4))
def net(P,x):
    c=lambda x,w,b: jax.nn.relu(jax.lax.conv_general_dilated(x,w,(1,1),'VALID',dimension_numbers=('NHWC','HWIO','NHWC'))+b)
    x=c(x,P['w1'],P['b1']); x=jax.lax.reduce_window(x,-jnp.inf,jax.lax.max,(1,2,2,1),(1,2,2,1),'VALID')
    x=c(x,P['w2'],P['b2']); x=c(x,P['w3'],P['b3']); return x.reshape(len(x),-1)@P['w4']+P['b4']
def loss(P,x,y): return -jnp.mean(jnp.take_along_axis(jax.nn.log_softmax(net(P,x)),y[:,None],1))
B=512; N=int(sys.argv[3]); rng=np.random.default_rng(0)
@jax.jit
def step(P,M,V,i,x,y):
    x=x.astype(jnp.float32)[...,None]/255; l,g=jax.value_and_grad(loss)(P,x,y); lr=2e-3*0.5*(1+jnp.cos(jnp.pi*i/N))
    M=jax.tree.map(lambda m,g:.9*m+.1*g,M,g); V=jax.tree.map(lambda v,g:.999*v+.001*g*g,V,g)
    P=jax.tree.map(lambda p,m,v:p-lr*(m/(1-.9**(i+1)))/(jnp.sqrt(v/(1-.999**(i+1)))+1e-8),P,M,V); return P,M,V,l
M=jax.tree.map(jnp.zeros_like,P); V=M; t=time.time(); a=0
for i in range(N):
    b=x[rng.integers(0,len(x),B)]; y=rng.integers(0,4,B)
    # y: 時計回りに y×90度 回っている
    b=np.stack([np.rot90(q,-int(j)) for q,j in zip(b,y)])
    P,M,V,l=step(P,M,V,i,b,y); a=.98*a+.02*float(l)
    if i%1000==999: print(i+1,round(a,3),round(time.time()-t),flush=True)
np.savez(sys.argv[2],**{k:np.asarray(v,np.float32) for k,v in P.items()})
np.concatenate([np.asarray(P[k]).ravel() for k in ['w1','b1','w2','b2','w3','b3','w4','b4']]).astype('<f4').tofile('orientation.bin')
