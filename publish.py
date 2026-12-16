"""Create a local, self-contained HTML replay and a shareable source archive."""
from pathlib import Path
import json, zipfile

base=Path(__file__).resolve().parent
out=base/'results'

def read(name):
    return json.loads((out/(name+'.json')).read_text(encoding='utf8'))

def summarize():
    rows=read('eval')
    totals={key:0 for key in ('games','steps','plans','queries','decisions','ladders','gates')}
    models={}
    for model in ['init','mask','full','drop','kd_full','kd_public']:
        group=[r for r in rows if r['model']==model]
        assert len(group)==8 and all(r['plans']==2*r['decisions'] for r in group)
        item={k:sum(r[k] for r in group) for k in ('games','wins','draws','losses')}
        item['score']=(item['wins']+.5*item['draws'])/item['games']
        item['cases']=[sum(r['score'] for r in group if r['case']==c)/2 for c in range(4)]
        models[model]=item
        if model not in ('init','drop'):
            for r in read(model):
                for k in totals: totals[k]+=r[k]
        print(model, item)
    summary=dict(config=read('config'),totals=totals,models=models,
        paired={k:sum(r[k] for r in rows) for k in ('games','plans','queries','decisions')})
    print(totals,summary['paired'])
    (out/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf8')
    return summary

def package():
    with zipfile.ZipFile(out/'NavSim.zip','w',compression=zipfile.ZIP_DEFLATED) as z:
        for folder in (base, out, base/'docs', base/'NavSimAI', base/'NavSimAI'/'Model'):
            for f in sorted(folder.iterdir()):
                if f.is_file() and (f.suffix in {'.py','.cs','.csproj','.ps1','.cmd','.html','.md','.json','.npz','.txt','.xml'} or f.name=='.gitignore'):
                    z.write(f,Path('NavSim')/f.relative_to(base))

if __name__=='__main__':
    data=dict(report=summarize(),replays=read('replays'))
    html=(base/'viewer.html').read_text(encoding='utf8')
    (out/'NavSim.html').write_text(html.replace('/*PAYLOAD*/null',json.dumps(data,separators=(',',':'))),encoding='utf8')
    package()
