"""Minimal NumPy PPO and on-policy teacher distillation, all updates from scratch."""
import os
for key in ('MKL_NUM_THREADS','OPENBLAS_NUM_THREADS','OMP_NUM_THREADS'):
    os.environ[key]='1'
from pathlib import Path
import numpy as np
T, ACTIONS, OBS, PRIV=48,24,64,9

OUT=Path('results')
def softmax(z):
    exp=np.exp(z-z.max(-1,keepdims=True))
    return exp/exp.sum(-1,keepdims=True)

class Net:
    def __init__(self,seed):
        rng=np.random.default_rng(seed)
        self.p=[]
        for a,b,scale in [(OBS,48,1.2),(48,48,1.2),(48,ACTIONS+1,.1)]:
            self.p.extend([(rng.normal(size=(a,b))*scale/np.sqrt(a)).astype('f'),np.zeros(b,'f')])
        self.m=[np.zeros_like(v) for v in self.p]
        self.v=[np.zeros_like(v) for v in self.p]
        self.it=0

    def predict(self,x):
        w,b,u,c,v,d=self.p
        h=np.tanh(x@w+b)
        f=np.tanh(h@u+c)
        z=f@v+d
        return z[:,:-1],z[:,-1],(x,h,f)

    def back(self,cache,dz):
        x,h,f=cache
        df=(dz@self.p[4].T)*(1-f*f)
        dh=(df@self.p[2].T)*(1-h*h)
        return [x.T@dh,dh.sum(0),h.T@df,df.sum(0),f.T@dz,dz.sum(0)]

    def adam(self,g,lr):
        self.it+=1
        norm=np.sqrt(sum(float((v*v).sum()) for v in g))
        for w,m,v,d in zip(self.p,self.m,self.v,g):
            d*=min(1,.6/(norm+1e-8))
            m*=.9
            m+=.1*d
            v*=.999
            v+=.001*d*d
            w-=lr*(m/(1-.9**self.it))/(np.sqrt(v/(1-.999**self.it))+1e-6)

    def save(self,path):
        np.savez(path,*self.p)

    @classmethod
    def load(cls,path):
        n=cls(0)
        with np.load(path) as f:
            n.p=[f['arr_'+str(i)] for i in range(6)]
        return n

def lossgrad(z,v,action,old,adv,ret,entropy,teacher=None,kd=0.):
    p=softmax(z)
    ix=np.arange(len(v)),action
    ratio=p[ix]/old
    clipped=((adv>0)&(ratio>1.2))|((adv<0)&(ratio<.8))
    pg=np.where(clipped,0.,adv*ratio)
    dz=p*pg[:,None]
    dz[ix]-=pg
    logp=np.log(p+1e-12)
    dz+=entropy*p*(logp-(p*logp).sum(1,keepdims=True))
    if teacher is not None:
        dz+=kd*1.5*(softmax(z/1.5)-teacher)
    return np.column_stack((dz,.5*(v-ret)))/len(v)
