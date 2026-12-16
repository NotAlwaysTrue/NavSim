using System.Runtime.Loader;
using System.Text.Json;
using System.Diagnostics;
using AdvancedAIFramework.API;
using Microsoft.Xna.Framework;
using PathFindingOverhaul;

AssemblyLoadContext.Default.Resolving += (context,name)=>{
    string file=Path.Combine(args[0],name.Name+".dll");
    return File.Exists(file)?context.LoadFromAssemblyPath(file):null;
};
App.Run(args);

static class App
{
    public static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,IncludeFields=true};
    public static void Run(string[] args)
    {
        var map=new DeckMap(args[1]);
        if(args[2]=="test"){Tests.Run(map);return;}
        if(args[2]=="live"){Live.Run(map);return;}
        bool aaf=args[2]=="aaf";
        using var input=new BinaryReader(new BufferedStream(Console.OpenStandardInput(),16384));
        using var output=new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(),131072));
        while(true)
        {
            int size=input.ReadInt32();
            if(size==0)return;
            int seed=input.ReadInt32(),flags=input.ReadInt32(),fault=input.ReadInt32();
            if(size<1||size>128)throw new ArgumentOutOfRangeException(nameof(size));
            bool trace=(flags&4)!=0;
            if(aaf)Clock.Start();
            var games=Enumerable.Range(0,size).Select(i=>new Match(map,seed+i,aaf,(flags&1)!=0,(flags&2)!=0,fault)).ToArray();
            var frames=new List<object>();
            for(int t=0;t<=Match.Limit;t++)
            {
                if(trace&& (games[0].End==0 || games[0].End==t))frames.Add(games[0].Frame());
                foreach(var g in games)
                {
                    foreach(float f in g.Observe(0))output.Write(f);
                    foreach(float f in g.Observe(1))output.Write(f);
                    output.Write(g.Reward);
                    output.Write(g.Done?1f:0f);
                    output.Write((float)g.Result);
                    output.Write((float)g.End);
                }
                output.Flush();
                if(t==Match.Limit||games.All(g=>g.Done))break;
                foreach(var g in games)g.Prepare(input.ReadInt32(),input.ReadInt32());
                Clock.Advance(games,aaf,trace?frames:null);
            }
            if(aaf)AgentRuntime.Registry.End(AgentStopReason.RoundEnded);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new {
                queries=games.Sum(g=>g.Doors.Queries),steps=games.Sum(g=>g.Actors.Sum(p=>p.Steps)),
                plans=games.Sum(g=>g.Groups.Sum(h=>h.Metrics.Committed)),
                ladders=games.Sum(g=>g.Actors.Sum(p=>p.LaddersUsed)),
                gates=games.Sum(g=>g.Actors.Sum(p=>p.DoorsUsed)),
                map=trace?map.Describe():null,frames
            },Json);
            output.Write(bytes.Length);output.Write(bytes);output.Flush();
        }
    }
}
static class Tests
{
    static void Check(bool ok,string label)
    {
        if(!ok)throw new Exception("FAILED "+label);
        Console.WriteLine("PASS "+label);
    }
    public static void Run(DeckMap m)
    {
        var d=new PassageState(m);
        var x=new Geometry(m,d,true,false);
        var a=Geometry.Body(new(-1000,622),false,false);
        var b=Geometry.Body(new(-600,622),false,false);
        var low=Geometry.Body(new(-600,622),true,false);
        var cut=x.Trace(a,b);
        var below=x.Trace(Geometry.Body(new(-1000,622),true,false),low);
        Console.WriteLine($"standing {cut.Fraction:F3}, crouch {below.Fraction:F3}");
        Check(cut.Fraction is >0 and <1 && cut.Clear,"partial cover and clear reference");
        Check(below.Fraction==0 && !below.Clear,"low pose hidden");
        Check(new Geometry(m,d,false,false).Trace(a,b).Fraction==1,"cover removed");
        Check(x.Block(new(100,622),new(100,878))==332,"solid deck");
        Check(x.Block(new(544,622),new(544,878))==559,"closed hatch");
        d.Set(m.GateIndex[559],true);
        Check(x.Block(new(544,622),new(544,878))==0,"open hatch");
        Check(new Geometry(m,d,true,true).Block(new(544,622),new(544,878))==466,"rail toggle");
        var cross=d.Route(new(-544,878),new(544,878));
        Check(cross.Success&&cross.Path.Any(n=>n.Interaction?.ObjectId==414),"closed door interaction");
        d.Set(m.GateIndex[414],false,true);
        var bypass=d.Route(new(-544,878),new(544,878));
        Check(bypass.Success && bypass.Path.Any(n=>n.Action==NavAction.Climb) &&
            !bypass.Path.Any(n=>n.Interaction?.ObjectId==414),"locked gate reroutes");
        var ds=new PassageState(m);
        var p=new SimPawn(m,ds,0,new(-544,878));
        p.ApplyAction(new(5,0));
        for(int i=0;i<300 && p.State!="arrived";i++)
        {
            if(i==3)ds.Set(m.GateIndex[414],false,true);
            ds.Advance(Clock.Dt);
            p.OnSimulationStep(Clock.Dt);
        }
        Check(p.State=="arrived" && p.LaddersUsed>=2 && p.Replans>=2,"live lock, bypass, leave ladders, arrive");
        var sw=Stopwatch.StartNew();
        int ticks=0,queries=0;
        for(int seed=1;seed<=16;seed++)
        {
            Clock.Start();
            var rng=new Random(seed);
            var full=new Match(m,seed,true,true,seed%2==0,414);
            var fast=new Match(m,seed,false,true,seed%2==0,414);
            for(int t=0;t<Match.Limit&&!full.Done;t++)
            {
                int i=rng.Next(24),j=rng.Next(24);
                full.Prepare(i,j);fast.Prepare(i,j);
                Clock.Advance([full],true);Clock.Advance([fast],false);
                if(!full.Observe(0).SequenceEqual(fast.Observe(0)) || full.Reward!=fast.Reward ||
                   !full.Hits.SequenceEqual(fast.Hits) || full.Result!=fast.Result ||
                   !full.Observe(1).SequenceEqual(fast.Observe(1)))throw new Exception($"mismatch {seed} {t}");
                ticks++;
            }
            queries+=full.Doors.Queries;
            if(full.Groups.Any(g=>g.Metrics.Committed!=full.T))throw new Exception("plan loss");
            AgentRuntime.Registry.End(AgentStopReason.RoundEnded);
        }
        Check(AgentRuntime.List().Count==0 && AgentRuntime.ListGroups().Count==0,"AAF released");
        Console.WriteLine($"PASS AAF vs direct: {ticks} identical paired steps, {queries} PFO queries, {ticks*.5/sw.Elapsed.TotalSeconds:F1}x real time (paired)");
    }
}
