using System.IO.Compression;
using System.Xml.Linq;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using PathFindingOverhaul;

record struct Box(float Left,float Bottom,float Right,float Top, int Id=0)
{
    public Vector2 Center=>new((Left+Right)/2,(Bottom+Top)/2);
    public float Width=>Right-Left;
    public float Height=>Top-Bottom;
    public bool Overlaps(Box b)=>Left<b.Right&&Right>b.Left&&Bottom<b.Top&&Top>b.Bottom;
    public bool Intersects(Vector2 a,Vector2 b)
    {
        float enter=0,exit=1;
        static bool Slab(float start,float delta,float min,float max,ref float t0,ref float t1)
        {
            if(Math.Abs(delta)<.00001f)return start>=min && start<=max;
            float lo=(min-start)/delta,hi=(max-start)/delta;
            if(lo>hi)(lo,hi)=(hi,lo);
            t0=Math.Max(lo,t0); t1=Math.Min(hi,t1);
            return t0<=t1;
        }
        return Slab(a.X,b.X-a.X,Left,Right,ref enter,ref exit)
            && Slab(a.Y,b.Y-a.Y,Bottom,Top,ref enter,ref exit);
    }
}
record Gate(ushort Item,Box Box,QGate Definition);
sealed class DeckMap
{
    public readonly List<Box> Decks=[], Rails=[], Screens=[];
    public readonly List<Gate> Gates=[];
    public readonly Dictionary<int,int> GateIndex=[];
    public readonly QMap Mesh;
    public readonly Dictionary<ushort,QTarget> Ladders=[];
    public object Describe()=>new {decks=Decks,rails=Rails,screens=Screens,
        gates=Gates.Select(g=>g.Box),goals=Goals};
    public static readonly Vector2[] Goals=[new(-544,622),new(0,622),new(544,622),new(-544,878),new(0,878),new(544,878)];
    public static readonly NavQueryProfile Profile=new(NavQueryType.Humanoid){
        Width=40,Height=148,CanWalk=true,CanClimb=true,CanInteract=true,CanOpenDoors=true,
        InteractionRange=145,Species="human"};
    public DeckMap(string path)
    {
        using var zip=ZipFile.OpenRead(path);
        using var file=zip.GetEntry("AAF-PFO-NavLab/AAF-PFO-NavLab.sub")!.Open();
        using var stream=new GZipStream(file,CompressionMode.Decompress);
        var entities=XDocument.Load(stream).Root!.Elements().Where(x=>x.Attribute("ID")!=null)
            .ToDictionary(x=>(ushort)(int)x.Attribute("ID")!);
        Box Rect(ushort id)
        {
            var r=entities[id].Attribute("rect")!.Value.Split(',').Select(int.Parse).ToArray();
            return new(r[0],r[1]-r[3],r[0]+r[2],r[1],id);
        }
        Vector2 Point(ushort id)=>new((int)entities[id].Attribute("x")!,(int)entities[id].Attribute("y")!);
        foreach(ushort id in new ushort[]{330,331,332,333,334})Decks.Add(Rect(id));
        // Added opaque foreground scenery. The walking lane passes behind it.
        foreach(float x in new[]{-800,800})Screens.Add(new(x-18,512,x+18,625));
        foreach(float x in new[]{-215,215})Screens.Add(new(x-16,768,x+16,862));
        var faces=new List<QFace>();
        int Strip(Vector2 a,Vector2 b,ushort room,ushort? ladder=null)
        {
            var n=faces.Count;
            var delta=b-a;
            var c=a+new Vector2(-Math.Sign(delta.Y),Math.Sign(delta.X));
            faces.Add(new(n+1,0,null,room,ladder.HasValue?NavTag.Climb:NavTag.Walk,a,b,c,ladder:ladder));
            return n;
        }
        void Join(int i,int j,Vector2 point,ushort? gate=null)
        {
            faces[i].Links=[..faces[i].Links,new QLink(j,new(point,point),point,gate)];
            faces[j].Links=[..faces[j].Links,new QLink(i,new(point,point),point,gate)];
        }
        ushort AddGate(ushort wp,bool door)
        {
            var id=(ushort)(int)entities[wp].Attribute("gap")!;
            var item=entities.Single(e=>e.Value.Name=="Item" && (string?)e.Value.Attribute("linked")==id.ToString()).Key;
            var r=Rect(id);
            var target=new QTarget(item,NavOperation.Manual,r.Center,150,true,HalfSize:new(r.Width/2,r.Height/2));
            GateIndex[item]=Gates.Count;
            Gates.Add(new(item,Rect(item),new(id,r.Center,door,door?r.Height:r.Width,true,false,target,[target])));
            return id;
        }
        // One strip per section between crossings. Projection stays continuous on the strip.
        ushort[] upper=[544,409,412,555,415,418,561,421,424,567], lower=[545,556,562,568];
        var floor=new Dictionary<int,int>();
        foreach(var row in new[]{lower,upper})
        {
            var deck=Point(row[0]).Y;
            var xs=new[]{-2020}.Concat(row.Select(i=>(int)Point(i).X)).Append(2020).ToArray();
            int prev=-1;
            for(int i=1;i<xs.Length;i++)
            {
                var a=new Vector2(xs[i-1],deck);
                float mid=(a.X+xs[i])/2;
                var room=entities.Single(e=>e.Value.Name=="Hull" && Rect(e.Key) is var r
                    && mid>r.Left && mid<r.Right && deck>r.Bottom && deck<r.Top).Key;
                int k=Strip(a,new(xs[i],deck),room);
                if(i>1)
                {
                    ushort id=row[i-2];
                    Join(prev,k,a,entities[id].Attribute("gap")!=null?AddGate(id,true):null);
                    floor[id]=k;
                }
                prev=k;
            }
        }
        foreach(ushort wp in new ushort[]{543,554,560,566})
        {
            var e=entities[wp];
            var ladder=(ushort)(int)e.Attribute("ladders")!;
            var r=Rect(ladder);
            Rails.Add(r);
            Ladders[ladder]=new(ladder,NavOperation.Ladder,r.Center,150,true,HalfSize:new(r.Width/2,r.Height/2));
            int Half(string attr)
            {
                var end=(ushort)(int)e.Attribute(attr)!;
                var from=floor[end];
                var k=Strip(Point(end),Point(wp),faces[from].Hull!.Value,ladder);
                Join(from,k,Point(end));
                return k;
            }
            Join(Half("linkedto0"),Half("linkedto1"),Point(wp),AddGate(wp,false));
        }
        Mesh=new([new QPart(null)],faces.ToArray());
        Mesh.Index();
    }

    public QuerySnapshot Snapshot()
    {
        var state=new QuerySnapshot(Mesh,[QPose.Identity]);
        foreach(var gate in Gates)state.Gates[gate.Definition.Id]=gate.Definition;
        foreach(var (id,target) in Ladders)state.Ladders[id]=target;
        return state;
    }
}

sealed class PassageState(DeckMap map)
{
    public readonly QuerySnapshot World=map.Snapshot();
    public readonly float[] Opening=new float[map.Gates.Count];
    public int Revision;
    public bool Locked(int i)=>!World.Gates[map.Gates[i].Definition.Id].Enabled;
    public bool IsOpen(int i)=>World.Gates[map.Gates[i].Definition.Id].Open;
    public void Set(int i,bool open,bool locked=false)
    {
        var g=map.Gates[i].Definition;
        var previous=World.Gates[g.Id];
        World.Gates[g.Id]=g with {Open=open&&!locked,Enabled=!locked};
        Opening[i]=0;
        if(previous.Open!=(open&&!locked)||previous.Enabled==locked)Revision++;
    }
    public void Request(int i)
    {
        if(!Locked(i)&&!IsOpen(i)&&Opening[i]<=0)Opening[i]=.3f;
    }
    public void Advance(float dt)
    {
        for(int i=0;i<Opening.Length;i++)
            if(Opening[i]>0 && (Opening[i]-=dt)<.0001f)Set(i,true);
    }
    readonly QueryKernel kernel=new();
    static readonly NavQueryOptions Options=new();
    public int Queries;
    public NavQueryResult Route(Vector2 from,Vector2 to)
    {
        Queries++;
        return kernel.Run(World,new(NavQueryKind.FindPath,DeckMap.Profile,from,to,Radius:8),Options,
            Stopwatch.GetTimestamp(),default,default,1,Queries);
    }
}
