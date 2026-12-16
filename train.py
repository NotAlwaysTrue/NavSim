"""Offline PPO on the C# simulator. No Barotrauma process or network connection."""
from network import np, Net, OUT, T, OBS, PRIV, ACTIONS, softmax, lossgrad
from pathlib import Path
import os, subprocess, time, json, argparse, struct, hashlib
BASE=Path(__file__).resolve().parent
DLL=BASE/'bin/Windows/Release/net8.0/NavSim.dll'

class Sim:
    def __init__(self, args, backend):
        self.proc=subprocess.Popen(['dotnet',str(DLL),str(Path(args.game).resolve()),
            str(Path(args.map).resolve()),backend],stdin=subprocess.PIPE,stdout=subprocess.PIPE)
    def close(self):
        if self.proc.poll() is None:
            self.send(struct.pack('<i',0))
            self.proc.wait(timeout=10)
    def send(self,data):
        self.proc.stdin.write(data)
        self.proc.stdin.flush()
    def read(self,n):
        data=self.proc.stdout.read(n)
        if len(data)!=n: raise RuntimeError('Simulator exited early. See C# diagnostic above.')
        return data
    def observe(self):
        return np.frombuffer(self.read(self.n*(2*OBS+4)*4),dtype='<f4').reshape(self.n,-1)
    def reset(self,n,seed,screens=True,rails=False,fault=-1,trace=False):
        self.n=n
        self.send(struct.pack('<4i',n,seed,int(screens)+int(rails)*2+int(trace)*4,fault))
        return self.observe()
    def step(self,a,b):
        self.send(np.stack([a,b],1).astype('<i4').tobytes())
        return self.observe()
    def stats(self):
        size,=struct.unpack('<i',self.read(4))
        return json.loads(self.read(size))

def draw(p,u):
    return (p.cumsum(1)<u[:,None]).sum(1).clip(max=ACTIONS-1)

def baseline(x,style,t):
    # Public inputs only. Alternate deck preference or stay at the active zone.
    z=(x[:,31]>0).astype(int)
    j=x[:,34].astype(int)
    lane=np.where((style==1)&(j==1),1-z,z)
    lane=np.where((style==3)&((t//7+j)%3==1),1-z,lane)
    col=np.where((style==2)&(j==1),2,1)
    col=np.where((style==4)&(j==1),0,col)
    focus=(x[:,16]>x[:,23]).astype(int)
    return (lane*3+col)*2+focus

def run(sim,net,n,seed,side=0,mode='train',privileged=False,rails=False,screens=True,
        fault=-1,trace=False,other=None):
    rng=np.random.default_rng(seed+999)
    style=rng.integers(0,3,n) if mode=='train' else 3+np.arange(n)%2
    state=sim.reset(n,seed,screens,rails,fault,trace)
    obs=np.zeros((T,n,OBS),'f')
    value=np.zeros((T+1,n),'f')
    valid=np.zeros((T,n),bool)
    a=np.zeros((T,n),int)
    old=np.zeros((T,n),'f')
    reward=np.zeros((T,n),'f')
    h=hashlib.sha256(state.tobytes())
    for t in range(T):
        valid[t]=state[:,-3]==0
        xs=state[:,:2*OBS].reshape(n,2,OBS)
        obs[t]=xs[:,side]
        x=obs[t].copy()
        if not privileged: x[:,-PRIV:]=0
        z,v,_=net.predict(x)
        value[t]=v*valid[t]
        p=softmax(z)
        a[t]=draw(p,rng.random(n))
        old[t]=p[np.arange(n),a[t]]
        if other is not None:
            bx=xs[:,1-side].copy()
            bx[:,-PRIV:]=0
            b=draw(softmax(other.predict(bx)[0]),rng.random(n))
        else:
            b=baseline(xs[:,1-side],style,t)
        state=sim.step(a[t],b) if side==0 else sim.step(b,a[t])
        h.update(state.tobytes())
        reward[t]=state[:,-4]*(1-2*side)
        if np.all(state[:,-3]==1):break
    info=sim.stats()
    assert np.all(state[:,-3]==1)
    end=state[:,-1]
    outcome=state[:,-2]*(1-2*side)
    info.update(seed=seed,side=side,rails=rails,screens=screens,fault=fault,
        games=n,wins=int((outcome>0).sum()),losses=int((outcome<0).sum()),draws=int((outcome==0).sum()),
        score=float((1+outcome.mean())/2),seconds=float(end.mean()/2),decisions=int(valid.sum()),
        returns=float(reward.sum(0).mean()),hash=h.hexdigest())
    adv=np.zeros((T+1,n),'f')
    for t in range(T-1,-1,-1):
        adv[t]=(reward[t]+.99*value[t+1]-value[t]+.99*.95*adv[t+1])*valid[t]
    ret=value[:-1]+adv[:-1]
    gae=adv[:-1][valid]
    batch=(obs[valid],a[valid],old[valid],(gae-gae.mean())/(gae.std()+1e-6),ret[valid])
    return info,batch

def learn(args,sim,name,teacher=None):
    net=Net(args.seed)
    rng=np.random.default_rng(123+args.seed)
    logs=[]
    start=time.perf_counter()
    for i in range(args.updates):
        info,(x,a,old,gae,ret)=run(sim,net,args.batch,(100000*args.seed+i*200)%(2**31-128),
            side=i%2,privileged=name=='full',rails=i%4>=2,screens=i%7!=0,
            fault=[414,417,-1,-1,-1][i%5])
        if teacher is not None:
            teacher_x=x.copy()
            if name=='kd_public': teacher_x[:,-PRIV:]=0
            soft=softmax(teacher.predict(teacher_x)[0]/1.5)
        if name!='full': x[:,-PRIV:]=0
        for _ in range(3):
            for ix in np.array_split(rng.permutation(len(x)),4):
                z,v,c=net.predict(x[ix])
                grad=lossgrad(z,v,a[ix],old[ix],gae[ix],ret[ix],.016,
                    None if teacher is None else soft[ix],.4*(1-.85*i/args.updates))
                net.adam(net.back(c,grad),.002*(1-.8*i/args.updates))
        logs.append(info)
        if (i+1)%10==0 or i+1==args.updates:
            print(name,i+1,'score %.3f'%np.mean([r['score'] for r in logs[-10:]]),
                  '%.2fs'%(time.perf_counter()-start),flush=True)
    net.save(OUT/(name+'.npz'))
    (OUT/(name+'.json')).write_text(json.dumps(logs))
    return net

def evaluate(args,fast,live):
    rows=[]
    for name in ['init','mask','full','drop','kd_full','kd_public']:
        path=OUT/(('full' if name=='drop' else name)+'.npz')
        if name!='init' and not path.exists():continue
        net=Net(args.seed) if name=='init' else Net.load(path)
        for side in [0,1]:
            for case in range(4):
                opts=dict(n=32,seed=880000+case*100,mode='eval',side=side,
                    privileged=name=='full',rails=case==1,screens=case!=2,fault=414 if case==3 else -1)
                r,_=run(live,net,**opts)
                r2,_=run(fast,net,**opts)
                if r['hash']!=r2['hash'] or r['plans']!=2*r['decisions']:
                    raise AssertionError((name,side,case,r['hash'],r2['hash']))
                rows.append(dict(model=name,case=case,**r))
        print(name,'score %.3f'%np.mean([r['score'] for r in rows if r['model']==name]),flush=True)
    (OUT/'eval.json').write_text(json.dumps(rows,indent=1))
    print('Matched batches',len(rows),'AAF plans',sum(r['plans'] for r in rows),
          'PFO paths',sum(r['queries'] for r in rows))
    net=Net.load(OUT/'mask.npz')
    replays=[]
    for i in range(4):
        enemy=Net.load(OUT/'kd_full.npz') if i==3 and (OUT/'kd_full.npz').exists() else None
        info,_=run(live,net,1,880000+i*100,mode='eval',rails=i==1,screens=i!=2,
                   fault=414 if i==3 else -1,trace=True,other=enemy)
        info['opponent']='kd_full' if enemy else 'script'
        replays.append(info)
    (OUT/'replays.json').write_text(json.dumps(replays))

if __name__=='__main__':
    os.chdir(BASE)
    p=argparse.ArgumentParser()
    p.add_argument('--game',default='D:/SteamLibrary/steamapps/common/Barotrauma')
    p.add_argument('--map',default=str(Path.home()/'Downloads/AAF-PFO-NavLab (2).zip'))
    p.add_argument('--backend',choices=['aaf','fast'],default='aaf')
    p.add_argument('--seed',type=int,default=11)
    p.add_argument('--batch',type=int,default=32)
    p.add_argument('--updates',type=int,default=100)
    p.add_argument('--eval-only',action='store_true')
    p.add_argument('--out',type=Path,default=OUT)
    args=p.parse_args()
    if not DLL.exists():p.error('Build with Run.ps1 first.')
    if not 1<=args.batch<=128 or args.updates<1 or args.seed<0:
        p.error('Use batch 1..128, positive updates and a non-negative seed.')
    OUT=args.out
    OUT.mkdir(exist_ok=True,parents=True)
    if args.eval_only:
        args.seed=json.loads((OUT/'config.json').read_text())['seed']
    else:
        (OUT/'config.json').write_text(json.dumps({k:getattr(args,k) for k in ('seed','batch','updates','backend')}))
    fast,live=Sim(args,'fast'),Sim(args,'aaf')
    try:
        if not args.eval_only:
            sim=live if args.backend=='aaf' else fast
            mask=learn(args,sim,'mask')
            full=learn(args,sim,'full')
            learn(args,sim,'kd_full',full)
            learn(args,sim,'kd_public',mask)
        evaluate(args,fast,live)
    finally:
        fast.close()
        live.close()
