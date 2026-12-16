"""Integration checks for full AAF tick control and recorded geometry."""
from live import Session, BASE, Path, argparse
from train import json

def verify(frames, scene):
    for n,f in enumerate(frames):
        assert f['t']==n/8
        for ray in f['rays']:
            assert abs(ray['grid'].count('1')/45 - ray['visible'])<1e-6
            assert ray['open']==(ray['stop']==0)
            if ray['hit']: assert n%8==0 and ray['open']
        for p in f['actors']:
            if not p['hp']:continue
            a=p['body']
            for gate,s in zip(scene['gates'],f['gates']):
                if s==1:continue
                assert min(a['right'],gate['right'])<=max(a['left'],gate['left']) or (
                    min(a['top'],gate['top'])<=max(a['bottom'],gate['bottom'])),(f['t'],p,gate)
            if 622<p['y']<878: assert p['ladder'] and abs(p['x']) in (544,1888)


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--game',default='D:/SteamLibrary/steamapps/common/Barotrauma')
    parser.add_argument('--map',default=str(Path.home()/'Downloads/AAF-PFO-NavLab (2).zip'))
    parser.add_argument('--out',type=Path,default=BASE/'results')
    args=parser.parse_args()
    replay=json.loads((args.out/'replays.json').read_text())
    for g in replay:verify(g['frames'],g['map'])
    print('PASS replay ticks, gates, ladder positions and grid',sum(len(g['frames']) for g in replay))
    sim=Session(args)
    try:
        d=sim.step(dict(reset=True,nav=True))
        scene=d['map']
        states=[d['state']]
        for n in range(384):
            d=sim.step(dict(goals=[5,-1,-1,-1],gate=2 if n==40 else -1,status=-1))
            states.append(d['state'])
        verify(states,scene)
        a=[s['actors'][0] for s in states]
        assert states[41]['gates'][2]==-1 and a[41]['queries']>a[40]['queries']
        assert {465,466}<={p['ladder'] for p in a}
        assert a[-1]['goal']==5 and a[-1]['state']=='arrived' and a[-1]['hp']==10
        assert d['plans']==96
        print('PASS live redirection, lock 414, ladders 465+466, reached goal, 96 plans')
        d=sim.step(dict(reset=True))
        for n in range(384):
            d=sim.step(dict(goals=[0,0,0,0],gate=7 if n==16 else -1,status=-1))
            if d['state']['end']:break
        assert d['plans']==2*d['state']['end']>0
        print('PASS live reset and terminal cleanup')
        sim.step(dict(reset=True,nav=True))
        for n in range(384):
            gate=n if n<10 else n-128 if 128<=n<138 else -1
            d=sim.step(dict(goals=[5,5,3,3],gate=gate,status=-1 if n<10 else 1))
            if n==15:assert all(p['state']=='blocked' for p in d['state']['actors'])
        assert all(p['state']=='arrived' for p in d['state']['actors'])
        print('PASS isolate all four actors, reopen passages, recover all four routes')
    finally:
        sim.close()

if __name__=='__main__':main()
