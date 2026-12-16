using System.Collections.Immutable;
using Microsoft.Xna.Framework;
using AdvancedAIFramework.API;

sealed class Team(int start) : IGroupAgent<Order[],int,Order>, IGroupPolicy<Order[],int,Order>
{
    public Order[] Orders=[new(-1,0),new(-1,0)];
    public bool IsValid=>true;
    public long ResourceVersion=>0;
    public Order[] Observe()=> (Order[])Orders.Clone();
    public void OnAttached(GroupContext c){}
    public void OnDetached(AgentStopReason reason){}
    public bool ValidatePlan(GroupSnapshot<Order[],int> input,GroupPlan<Order> plan)=>
        plan.Actions.All(a=>a.Action.Goal is >=-1 and <6);
    public void OnPlanCommitted(GroupPlan<Order> p){}
    public void OnPlanInvalidated(long id,GroupInvalidation reason){}
    public ValueTask<GroupPlan<Order>> DecideGroupAsync(GroupSnapshot<Order[],int> obs,CancellationToken token)
    {
        var actions=obs.Members.Select(m=>new GroupAction<Order>(m.Key,obs.Global[m.Observation-start])).ToImmutableArray();
        return ValueTask.FromResult(new GroupPlan<Order>(obs.Frame,actions));
    }
}

sealed class Match
{
    public const int Limit=48, Width=64;
    public readonly SimPawn[] Actors;
    public readonly Team[] Teams=[new(0),new(2)];
    public readonly List<IAgentGroupHandle<int,Order>> Groups=[];
    public readonly PassageState Doors;
    public readonly Geometry Geo;
    public readonly int[] Score=[0,0];
    public readonly int[] Hits=[-1,-1,-1,-1];
    public int T,Zone,Switch,Result,End;
    Order[]? Terminal;
    string[]? finalStates;
    public float Reward;
    public int Interrupt=-1;
    public bool Done=>End!=0;
    readonly DeckMap map;
    readonly int phase;
    public readonly bool Rails,Screens;
    readonly bool navigationOnly;
    public Match(DeckMap map,int seed,bool aaf,bool screens,bool rails,int fault,bool navigationOnly=false)
    {
        this.navigationOnly=navigationOnly;
        this.map=map; Rails=rails; Screens=screens;
        Doors=new(map);
        Geo=new(map,Doors,screens,rails);
        var rng=new Random(seed);
        Actors=Enumerable.Range(0,4).Select(i=>new SimPawn(map,Doors,i,
            new((i<2?-1:1)*(i%2==0?1440:1850),622+rng.Next(2)*256))).ToArray();
        Zone=rng.Next(2);Switch=rng.Next(18,31);phase=rng.Next(2);
        for(int i=0;i<map.Gates.Count;i++)Doors.Set(i,rng.Next(4)==0);
        Interrupt=fault;
        if(aaf)
        {
            for(int side=0;side<2;side++)
            {
                var g=AgentRuntime.CreateGroup("navsim",Teams[side],Teams[side],
                    new(){DecisionFrequency=2,InferenceTimeout=TimeSpan.FromSeconds(4)});
                Groups.Add(g);
                foreach(var actor in Actors.Skip(2*side).Take(2))
                    if(!g.TryBind(actor,actor,out _,out var error))throw new Exception(error.ToString());
            }
        }
    }
    int Active(int side)
    {
        int i=side*2+((T+phase)%2);
        return Actors[i].Hp>0?i:i^1;
    }
    public void Prepare(int a,int b)
    {
        Reward=0;
        if(Done)return;
        if(Interrupt>=0 && (T==6||T==22))
        {
            int index=map.GateIndex[Interrupt];
            var box=map.Gates[index].Box;
            if(!Actors.Any(p=>p.Hp>0 && box.Overlaps(p.Body)))
                Doors.Set(index,false,T==6);
        }
        foreach(var p in Actors)p.Before=p.Pos;
        for(int s=0;s<2;s++)
        {
            int i=Active(s);
            int act=s==0?a:b;
            if(act<0 || act>=24)throw new ArgumentOutOfRangeException(nameof(a));
            int goal=act%12/2;
            if(s==1)goal=goal/3*3+2-goal%3;
            Teams[s].Orders[i%2]=new(goal,act%2,act>=12);
        }
    }

    public void Resolve()
    {
        if(Done)return;
        Array.Fill(Hits,-1);
        Span<int> damage=stackalloc int[4];
        damage.Clear();
        for(int i=0;!navigationOnly&&i<4;i++)
        {
            var p=Actors[i];
            if(p.Hp==0||p.Climbing||p.State=="gate")continue;
            int target=2*(1-i/2)+p.Cmd.Focus;
            for(int k=0;k<2;k++,target^=1)
            {
                var q=Actors[target];
                if(q.Hp<=0 || Vector2.DistanceSquared(p.Pos,q.Pos)>960*960)continue;
                if(!Geo.Trace(p.Body,q.Body,false).Clear)continue;
                damage[target]++; Hits[i]=target; break;
            }
        }
        int owners=0;
        for(int i=0;i<4;i++)
        {
            var actor=Actors[i];
            int loss=Math.Min(actor.Hp,damage[i]);
            actor.Hp-=loss;
            Reward+=(i<2?-1:1)*(.025f*loss+(loss>0&&actor.Hp==0?.18f:0));
            if(actor.Hp>0 && !actor.Climbing &&
                Vector2.Distance(actor.Pos,DeckMap.Goals[Zone*3+1])<=125)owners|=1<<(i/2);
        }
        if(owners is 1 or 2){Score[owners-1]++;Reward+=owners==1?.04f:-.04f;}
        bool a=Actors[0].Hp+Actors[1].Hp==0,b=Actors[2].Hp+Actors[3].Hp==0;
        T++;
        if(a||b||T>=Limit)
        {
            Result=a||b?(b?1:0)-(a?1:0):Math.Sign(Score[0]-Score[1]);
            Reward+=Result; End=T;
            Terminal=Actors.Select(p=>p.Cmd).ToArray();
            finalStates=Actors.Select(p=>p.State).ToArray();
            foreach(var g in Groups)g.Dispose();
            if(Groups.Count==0)foreach(var p in Actors)p.OnActionInvalidated();
        }
        if(T==Switch&&!Done)Zone=1-Zone;
    }

    public float[] Observe(int side)
    {
        var x=new float[Width];
        int i=Active(side),enemy=2*(1-side),sign=1-2*side;
        var self=Actors[i];
        Span<int> ids=stackalloc int[]{i,i^1,enemy,enemy+1};
        for(int n=0;n<4;n++)
        {
            int j=ids[n];
            var p=Actors[j];int o=n*7;
            x[o]=p.Pos.X*sign/2000;
            x[o+1]=(p.Pos.Y-750)/128;
            x[o+2]=p.Hp*.1f;
            x[o+3]=(p.Pos.X-p.Before.X)*sign/170;
            x[o+4]=(p.Pos.Y-p.Before.Y)/80;
            x[o+5]=p.Cmd.Low?1:0;
            x[o+6]=p.Climbing?1:0;
            int g=n==0?28:55+(n-1)*3;
            if(p.Cmd.Goal>=0 && p.Hp>0)
            {
                x[g]=(p.Cmd.Goal%3-1)*sign;
                x[g+1]=p.Cmd.Goal/3*2-1;
                x[g+2]=1;
            }
        }
        x[31]=Zone*2-1; x[32]=(Score[side]-Score[1-side])/10f;
        x[33]=(Limit-T)/(float)Limit; x[34]=i%2; x[35]=Math.Max(Switch-T,0)/30f;
        x[36]=self.Cmd.Focus;
        for(int k=0;k<2;k++)
        {
            var p=Actors[enemy+k]; if(p.Hp==0)continue;
            var ray=Geo.Trace(self.Body,p.Body);
            x[37+3*k]=ray.Clear?1:0;
            x[38+3*k]=ray.Fraction;
            x[39+3*k]=Geo.Trace(p.Body,self.Body).Fraction;
        }
        for(int k=0;k<10;k++)
        {
            int n=side==0?k:k<6?5-k:15-k;
            x[43+k]=Doors.Locked(n)?-1:Doors.IsOpen(n)?1:0;
        }
        x[53]=Rails?1:0;x[54]=Screens?1:0;
        return x;
    }

    public object Frame(float part=0)
    {
        var rays=new List<object>();
        for(int i=0;i<4;i++)
        for(int j=2*(1-i/2);j<2*(1-i/2)+2;j++)
        {
            bool hit=part==0&&Hits[i]==j;
            if(!hit&&(Actors[i].Hp==0||Actors[j].Hp==0))continue;
            var grid=new char[45];
            var sight=Geo.Trace(Actors[i].Body,Actors[j].Body,true,grid);
            rays.Add(new {i,j,x=sight.From.X,y=sight.From.Y,u=sight.To.X,v=sight.To.Y,
                         open=sight.Clear,visible=sight.Fraction,stop=sight.Stop,hit,grid=new string(grid)});
        }
        return new {t=T+part,zone=Zone,score=(int[])Score.Clone(),result=Result,end=End,
            gates=map.Gates.Select((g,i)=>Doors.Locked(i)?-1:Doors.IsOpen(i)?1:Doors.Opening[i]>0?2:0).ToArray(),
            actors=Actors.Select((p,i)=>new{x=p.Pos.X,y=p.Pos.Y,hp=p.Hp,body=p.Body,
                state=p.Hp==0?"out":finalStates?[i]??p.State,goal=Terminal?[i].Goal??p.Cmd.Goal,
                low=p.Cmd.Low,ladder=p.Ladder,queries=p.Replans,route=p.RemainingPath()}).ToArray(),rays};
    }
}

static class Clock
{
    public const float Dt=.0625f;
    public static void Start()
    {
        var registry=AgentRuntime.Registry;
        registry.End(AgentStopReason.RoundEnded);
        AgentRuntime.Configure(new(){MaxConcurrency=512,QueueCapacity=1024});
        registry.Log=Console.Error.WriteLine;
        registry.Begin();
    }
    public static void Advance(Match[] games,bool aaf,List<object>? trace=null)
    {
        for(int frame=0;frame<8;frame++)
        {
            Tick(games,aaf,frame);
            if(trace!=null && frame<7 && !games[0].Done)trace.Add(games[0].Frame((frame+1)/8f));
        }
    }
    public static void Tick(Match[] games,bool aaf,int frame)
    {
        // AAF captures on the first tick, then publishes on the next tick.
        // The direct path repeats the same one-tick action latency.
        var registry=AgentRuntime.Registry;
        foreach(var g in games)if(!g.Done)g.Doors.Advance(Dt);
        if(aaf)
        {
            registry.Tick(Dt);
            if(frame==0)
            {
                long until=Environment.TickCount64+4000;
                while(registry.Queue.Running>0)
                {
                    if(Environment.TickCount64>until)throw new TimeoutException("AAF scheduler");
                    Thread.Yield();registry.Queue.Prune();
                }
            }
        }
        else foreach(var g in games)
        {
            if(g.Done)continue;
            for(int i=0;i<4;i++)
            {
                var p=g.Actors[i];
                if(frame==1)p.ApplyAction(g.Teams[i/2].Orders[i%2]);
                if(frame>0||g.T>0)p.OnSimulationStep(Dt);
            }
        }
        if(frame!=7)return;
        foreach(var g in games)
        {
            if(!g.Done && aaf)
                foreach(var h in g.Groups)
                    if(h.Metrics.Committed!=g.T+1 || h.Metrics.Failures!=0||h.Metrics.ExpectedMembers!=2)
                        throw new Exception("AAF plan or roster mismatch: "+h.Metrics);
            g.Resolve();
        }
    }
}
