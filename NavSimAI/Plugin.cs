using AdvancedAIFramework.API;
using AdvancedAIFramework.Navigation;
using Barotrauma;
using Barotrauma.Plugins;

namespace NavSimAI;

public sealed class Plugin : IBarotraumaPlugin
{
    private const string Owner = "NavSimAI";
    private static readonly string[] Commands = ["navsim_bots", "navsim_start", "navsim_status", "navsim_stop"];
    private IDebugConsole console = null!;
    private ISimpleHookService hooks = null!;
    private readonly List<(Team Team, IAgentGroupHandle<Snapshot, Intent> Handle)> teams = [];
    private Arena? arena;

    public void Init()
    {
        console = PluginServiceProvider.GetService<IDebugConsole>();
        hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginGameModeUpdateDelegate>(Update);
        hooks.RegisterHook<PluginRoundEndedDelegate>(End);
        foreach (string name in Commands)
        {
            string help = name == "navsim_start" ? "navsim_start <A1> <A2> <B1> <B2>" : name;
            console.RegisterCommand(name, help, CommandFlags.DoNotRelayToServer, args => Command(name, args)
#if SERVER
                , onCommandExecutedByClient: (_, _, _) => { }
#endif
            );
        }
    }

    private void Command(string name, string[] args)
    {
        if (!AgentRuntime.IsRunning)
        {
            console.AddWarning("NavSimAI requires an active single-player or server simulation.");
            return;
        }
        if (name == "navsim_bots")
        {
            foreach (var bot in Character.CharacterList.OfType<AICharacter>().Where(Arena.Eligible))
                console.NewMessage($"#{bot.ID} {bot.Name} world={bot.WorldPosition}");
            return;
        }
        if (name == "navsim_status")
        {
            console.NewMessage($"NavSimAI {arena?.Score ?? "idle"} navigation={NavigationServices.Current?.GetType().Name ?? "none"}");
            foreach (var (team, handle) in teams)
            {
                console.NewMessage($"group={handle.Id} {handle.State} plans={handle.Metrics.Committed}");
                for (int i = 0; i < 2; ++i) console.NewMessage(team.Status(i));
            }
            return;
        }
        if (name == "navsim_stop")
        {
            Release();
            console.NewMessage("NavSimAI released.");
            return;
        }
        if (arena != null) { console.AddWarning("Use navsim_stop before rebinding."); return; }
        if (args.Length != 4) { console.AddWarning("navsim_start <A1> <A2> <B1> <B2>"); return; }
        var actors = new AICharacter[4];
        for (int i = 0; i < actors.Length; ++i)
        {
            if (!ushort.TryParse(args[i], out var id) || Entity.FindEntityByID(id) is not AICharacter bot ||
                !Arena.Eligible(bot) || actors.Take(i).Contains(bot))
            {
                console.AddWarning("Provide four distinct local human bot IDs from navsim_bots.");
                return;
            }
            actors[i] = bot;
        }
        try
        {
            var match = new Arena(actors, AgentRuntime.Metrics.SimulationTime);
            var policy = new TeamPolicy(new Policy());
            for (int side = 0; side < 2; ++side)
            {
                var team = new Team(match, side);
                var group = AgentRuntime.CreateGroup(Owner, team, policy,
                    new GroupOptions { DecisionFrequency = 2, MaxMembers = 2 });
                teams.Add((team, group));
                team.Bind(group);
            }
            arena = match;
            console.NewMessage("NavSimAI started. Use navsim_status or navsim_stop.");
        }
        catch (Exception ex)
        {
            Release();
            console.AddWarning($"NavSimAI start cancelled. {ex.GetBaseException().Message}");
        }
    }

    private void Update(GameMode mode, float dt)
    {
        if (arena == null || mode.Paused) return;
        if (!AgentRuntime.IsRunning || !arena.Valid ||
            teams.Any(t => t.Handle.State == AgentState.Stopped || t.Handle.Members.Count != 2))
        {
            Release();
            console.AddWarning("NavSimAI stopped. Check roster, authority and map bounds.");
        }
    }

    private void Release()
    {
        arena = null;
        foreach (var entry in teams) entry.Handle.Dispose();
        teams.Clear();
    }

    private void End(GameSession session) => Release();
    public void OnContentLoaded() => Release();

    public void Dispose()
    {
        hooks.DeregisterHook<PluginGameModeUpdateDelegate>(Update);
        hooks.DeregisterHook<PluginRoundEndedDelegate>(End);
        foreach (string name in Commands) console.DeregisterCommand(name);
        Release();
    }
}
