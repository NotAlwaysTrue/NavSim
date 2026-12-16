using System.Text.Json;
using AdvancedAIFramework.API;

// One request advances exactly one simulation tick. Real time is paced by the viewer.
static class Live
{
    sealed record Input(bool Reset, int Seed, bool Rails, bool Screens, bool NavigationOnly,
        int A, int B, int[] Goals, int Gate, int GateState);
    public static void Run(DeckMap map)
    {
        Match? match=null;
        int frame=0;
        while(Console.ReadLine() is string line)
        {
            var cmd=JsonSerializer.Deserialize<Input>(line,App.Json)!;
            string error="";
            if(cmd.Reset||match==null)
            {
                Clock.Start();
                match=new Match(map,cmd.Seed,true,cmd.Screens,cmd.Rails,-1,cmd.NavigationOnly);
                frame=0;
            }
            else if(!match.Done)
            {
                if(cmd.Gate>=0)
                {
                    var box=map.Gates[cmd.Gate].Box;
                    if(cmd.GateState!=1 && match.Actors.Any(p=>p.Hp>0&&box.Overlaps(p.Body)))
                        error="通道内有角色，保持原状";
                    else match.Doors.Set(cmd.Gate,cmd.GateState==1,cmd.GateState<0);
                }
                if(frame==0)
                {
                    match.Prepare(cmd.A,cmd.B);
                    for(int i=0;i<4;i++)
                    {
                        int id=cmd.Goals[i];
                        if(id is >=0 and <12)match.Teams[i/2].Orders[i%2]=new(id%6,0,id>=6);
                    }
                }
                Clock.Tick([match],true,frame);
                frame=(frame+1)%8;
            }
            Console.WriteLine(JsonSerializer.Serialize(new {
                map=cmd.Reset?map.Describe():null,
                state=match.Frame(frame/8f),plans=match.Groups.Sum(g=>g.Metrics.Committed),
                queries=match.Doors.Queries,error,
                obs=frame==0&&!match.Done?new[]{match.Observe(0),match.Observe(1)}:null
            },App.Json));
        }
        AgentRuntime.Registry.End(AgentStopReason.RoundEnded);
    }
}
