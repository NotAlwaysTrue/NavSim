"""Local, single-session bridge for the interactive sandbox."""
from train import BASE, DLL, Net, np, softmax, draw, PRIV
from pathlib import Path
from http.server import HTTPServer, BaseHTTPRequestHandler
import argparse, subprocess, json, secrets, webbrowser


class Session:
    def __init__(self, args):
        self.host = subprocess.Popen(['dotnet', str(DLL), str(Path(args.game).resolve()),
            str(Path(args.map).resolve()), 'live'], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            text=True, encoding='utf8')
        self.models = [Net.load(args.out/(k+'.npz')) for k in ('mask','kd_full')]
        self.obs = None

    def step(self, req):
        reset = bool(req.get('reset'))
        if reset:
            self.rng = np.random.default_rng(880300 + 999)
            self.obs = None
        goals = req.get('goals', [-1]*4)
        gate = int(req.get('gate', -1))
        status = int(req.get('status', 0))
        if len(goals)!=4 or any(type(g)!=int or not -1<=g<12 for g in goals) or not -1<=gate<10 or not -1<=status<=1:
            raise ValueError('Invalid command')
        actions = [0,0]
        if self.obs is not None:
            for k, model in enumerate(self.models):
                x = np.array(self.obs[k], dtype='f')[None,:]
                x[:, -PRIV:] = 0
                actions[k] = int(draw(softmax(model.predict(x)[0]),self.rng.random(1))[0])
        cmd = dict(reset=reset,seed=880300,rails=bool(req.get('rails')),
                   screens=bool(req.get('screens',True)),navigationOnly=bool(req.get('nav')),
                   a=actions[0],b=actions[1],
                   goals=goals,gate=gate,gateState=status)
        self.host.stdin.write(json.dumps(cmd)+'\n')
        self.host.stdin.flush()
        reply = json.loads(self.host.stdout.readline())
        self.obs = reply.pop('obs')
        return reply

    def close(self):
        self.host.stdin.close()
        self.host.wait(timeout=10)


def main():
    p=argparse.ArgumentParser()
    p.add_argument('--game',default='D:/SteamLibrary/steamapps/common/Barotrauma')
    p.add_argument('--map',default=str(Path.home()/'Downloads/AAF-PFO-NavLab (2).zip'))
    p.add_argument('--out',type=Path,default=BASE/'results')
    p.add_argument('--port',type=int,default=0)
    p.add_argument('--open',action='store_true')
    args=p.parse_args()
    key='/'+secrets.token_urlsafe(24)
    page=(BASE/'viewer.html').read_text(encoding='utf8').replace('/*PAYLOAD*/null','{"live":true}').encode()

    class Handler(BaseHTTPRequestHandler):
        def reply(self, content, mime):
            self.send_response(200)
            self.send_header('Content-Type',mime+'; charset=utf-8')
            self.send_header('Content-Length',str(len(content)))
            self.send_header('Cache-Control','no-store')
            self.send_header('X-Frame-Options','DENY')
            self.end_headers()
            self.wfile.write(content)

        def do_GET(self):
            if self.path!=key: return self.send_error(404)
            self.reply(page,'text/html')

        def do_POST(self):
            if self.path!=key or self.headers.get('Content-Type')!='application/json':
                return self.send_error(403)
            try:
                n=int(self.headers.get('Content-Length',0))
                if not 0<n<=512: raise ValueError()
                data=self.rfile.read(n)
                reply=session.step(json.loads(data))
            except (ValueError,TypeError,KeyError):
                return self.send_error(400)
            self.reply(json.dumps(reply).encode(),'application/json')

        def log_message(self,*args):
            pass

    with HTTPServer(('127.0.0.1',args.port),Handler) as server:
        session=Session(args)
        try:
            url='http://127.0.0.1:'+str(server.server_port)+key
            print(url,flush=True)
            if args.open: webbrowser.open(url)
            server.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            session.close()


if __name__=='__main__':
    main()
