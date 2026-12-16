using Microsoft.Xna.Framework;
using AdvancedAIFramework.API;
using PathFindingOverhaul;

record struct Order(int Goal,int Focus,bool Low=false);
record struct Sight(float Fraction,bool Clear,Vector2 From,Vector2 To,int Stop);
sealed class Geometry(DeckMap map,PassageState doors,bool screens,bool solidRails)
{
    // Display units, with the waypoint 110 above the walking surface.
    public static Box Body(Vector2 center,bool crouch,bool climbing)
    {
        float floor=center.Y-110;
        float h=climbing?146:crouch?100:170;
        return new(center.X-20,floor,center.X+20,floor+h);
    }
    public static Vector2 At(Box b,float u,float v)=>new(b.Left+u*b.Width,b.Bottom+v*b.Height);
    public int Block(Vector2 a,Vector2 b)
    {
        for(int i=0;i<map.Decks.Count;i++)
            if(map.Decks[i].Intersects(a,b))return map.Decks[i].Id;
        for(int i=0;i<map.Gates.Count;i++)
            if(!doors.IsOpen(i)&&map.Gates[i].Box.Intersects(a,b))return map.Gates[i].Item;
        if(screens)
            for(int i=0;i<map.Screens.Count;i++)
                if(map.Screens[i].Intersects(a,b))return -i-1;
        if(solidRails)
            for(int i=0;i<map.Rails.Count;i++)
                if(map.Rails[i].Intersects(a,b))return map.Rails[i].Id;
        return 0;
    }
    // Use a fixed reference point for contact; the visible fraction is not a probability.
    public Sight Trace(Box source,Box target,bool sample=true,char[]? grid=null)
    {
        Vector2 from=At(source,.5f,.76f),to=At(target,.5f,.68f);
        int stop=Block(from,to);
        int visible=0;
        if(sample)
            for(int j=0;j<9;j++)
                for(int i=0;i<5;i++)
                {
                    bool clear=Block(from,At(target,(i+.5f)/5,(j+.5f)/9))==0;
                    if(clear)visible++;
                    if(grid!=null)grid[5*j+i]=clear?'1':'0';
                }
        return new(sample?visible/45f:-1,stop==0,from,to,stop);
    }
}

sealed class SimPawn(DeckMap map, PassageState doors, int slot, Vector2 start)
    : IAgent<int,Order>, ISimulationAgent
{
    public Vector2 Pos=start, Before=start;
    public int Hp=10;
    public Order Cmd=new(-1,0);
    public int Steps,Replans,DoorsUsed,LaddersUsed;
    public bool Climbing=>Pos.Y>622.001f && Pos.Y<877.999f;
    public Box Body=>Geometry.Body(Pos,Cmd.Low,Climbing);
    public string State="idle";
    public int Ladder;
    int node,revision=-1;
    IReadOnlyList<NavPathNode> path=[];
    public Vector2[] RemainingPath()=>Hp<=0||State=="blocked"?[]:
        path.Skip(node).Select(n=>n.Position).ToArray();
    public bool IsValid=>true;
    public int Observe()=>slot;
    public void OnAttached(AgentContext context){}
    public void OnDetached(AgentStopReason reason)=>OnActionInvalidated();
    public void OnActionInvalidated(){ Cmd=new(-1,0,Cmd.Low); path=[]; State=Hp==0?"out":"idle"; }
    public void ApplyAction(Order order)
    {
        if(order.Goal!=Cmd.Goal)revision=-1;
        Cmd=order;
    }
    public void OnSimulationStep(float dt)
    {
        Steps++;
        if(Hp<=0){State="out";return;}
        if(Cmd.Goal<0){State="idle";return;}
        var target=DeckMap.Goals[Cmd.Goal];
        if(revision!=doors.Revision)
        {
            revision=doors.Revision;
            var result=doors.Route(Pos,target);
            Replans++;
            // PFO projects onto triangles one display unit wide. Keep deck nodes
            // on the centerline even when the projection lies near a portal edge.
            path=result.Path.Select(n=>n with { Position=Centerline(n.Position) }).ToArray();
            node=0;
            if(!result.Success)
            {
                if(result.Status!=NavQueryStatus.Unreachable)throw new Exception($"Projection {Pos} -> {target} {result.Status}");
                State="blocked";
                return;
            }
        }
        if(path.Count==0)return;
        while(node<path.Count)
        {
            var n=path[node];
            var d=n.Position-Pos;
            float dist=d.Length();
            if(dist>.01f)
            {
                bool vertical=Math.Abs(d.Y)>.02f;
                if(vertical && (Ladder==0 || Math.Abs(d.X)>1.1f))throw new Exception($"Outside ladder {Pos} -> {n.Position}");
                State=vertical?"climb":Cmd.Low?"crouch":"walk";
                if(!vertical&&!Climbing)Ladder=0;
                float speed=vertical?160:Cmd.Low?210:340;
                var step=Pos+d*Math.Min(1,speed*dt/dist);
                // An order can outlive an open passage. Never cross a newly closed gate.
                var nextBody=Geometry.Body(step,Cmd.Low,step.Y>622.001f && step.Y<877.999f);
                for(int i=0;i<map.Gates.Count;i++)
                {
                    var gate=map.Gates[i];
                    if(gate.Definition.Horizontal==vertical || !gate.Box.Overlaps(nextBody) || doors.IsOpen(i))continue;
                    if(!doors.Locked(i))
                    {
                        if(doors.Opening[i]<=0)DoorsUsed++;
                        doors.Request(i);
                    }
                    State="gate";return;
                }
                Pos=step;
                return;
            }
            if(n.Interaction is {} op)
            {
                if(op.Method==NavOperation.Ladder)
                {
                    if(!map.Ladders.ContainsKey(op.ObjectId))throw new Exception("Invalid ladder");
                    if(Ladder!=op.ObjectId)LaddersUsed++;
                    Ladder=op.ObjectId;
                }
                else
                {
                    int i=map.GateIndex[op.PassageId];
                    if(!doors.IsOpen(i))
                    {
                        if(doors.Opening[i]<=0)DoorsUsed++;
                        doors.Request(i);
                        State="gate";
                        return;
                    }
                }
            }
            node++;
        }
        Ladder=0;
        if(Vector2.Distance(Pos,target)>1)throw new Exception("Unexpected endpoint");
        State="arrived";
    }
    static Vector2 Centerline(Vector2 p)
    {
        if(Math.Abs(p.Y-878)<=1.01f)p.Y=878;
        else if(Math.Abs(p.Y-622)<=1.01f)p.Y=622;
        else
        {
            float x=Math.Abs(p.X)<1200?544:1888;
            if(Math.Abs(Math.Abs(p.X)-x)<=1.01f)p.X=Math.Sign(p.X)*x;
        }
        return p;
    }
}
