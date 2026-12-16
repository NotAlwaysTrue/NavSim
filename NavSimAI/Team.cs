using System.Collections.Immutable;
using AdvancedAIFramework.API;
using AdvancedAIFramework.Navigation;
using Microsoft.Xna.Framework;

namespace NavSimAI;

// All fields crossing the worker boundary are values. Binding IDs define the slot order.
internal readonly record struct FrameData(ImmutableArray<float> Features, int Side, int Active,
    long First, long Second, int Order0, int Order1, Vector2 Origin);

internal sealed class Team(Arena arena, int side) : IGroupAgent<FrameData, Snapshot, Intent>
{
    private GroupContext context = null!;
    private readonly long[] bindings = new long[2];
    private readonly int[] orders = [-1, -1];
    private int active;
    public bool IsValid => arena.Valid;
    public long ResourceVersion => 0;

    public void Bind(IAgentGroupHandle<Snapshot, Intent> group)
    {
        for (int slot = 0; slot < 2; ++slot)
        {
            var bot = arena.Actors[side * 2 + slot];
            var agent = new CharacterAgent(bot);
            if (!group.TryBind(bot, agent, out var member, out var error))
                throw new InvalidOperationException($"Cannot bind bot {bot.ID} ({error}).");
            bindings[slot] = member.Id;
            agents[slot] = agent;
        }
    }

    private readonly CharacterAgent?[] agents = new CharacterAgent?[2];
    public string Status(int slot)
    {
        var progress = agents[slot]?.Progress;
        return $"bot={arena.Actors[side*2+slot].ID} action={orders[slot]} state={progress?.State} " +
            $"arrived={progress?.Arrived} reason={progress?.Reason}";
    }

    public void OnAttached(GroupContext value) => context = value;
    public FrameData Observe() => new(
        arena.Observe(context.SimulationTime, side, active, orders[active]), side, active,
        bindings[0], bindings[1], orders[0], orders[1], arena.Origin);

    public bool ValidatePlan(GroupSnapshot<FrameData, Snapshot> snapshot, GroupPlan<Intent> plan)
        => plan.Actions.Length == 2 && snapshot.Global.Active == active && arena.Valid &&
           Vector2.DistanceSquared(snapshot.Global.Origin, arena.Origin) <= 16 &&
           plan.Actions.All(a => a.Action.Sequence is >= 0 and <= 24);

    public void OnPlanCommitted(GroupPlan<Intent> plan)
    {
        foreach (var item in plan.Actions)
        {
            int slot = item.Key.BindingId == bindings[0] ? 0 : 1;
            // Interaction.None leaves Sequence free for the committed discrete action.
            orders[slot] = (int)item.Action.Sequence - 1;
        }
        active ^= 1;
    }

    public void OnPlanInvalidated(long id, GroupInvalidation reason) => Array.Fill(orders, -1);
    public void OnDetached(AgentStopReason reason) => Array.Fill(orders, -1);
}

internal sealed class TeamPolicy(Policy network) : IGroupPolicy<FrameData, Snapshot, Intent>
{
    public ValueTask<GroupPlan<Intent>> DecideGroupAsync(
        GroupSnapshot<FrameData, Snapshot> snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FrameData g = snapshot.Global;
        int choice = network.Choose(g.Features.AsSpan());
        var actions = ImmutableArray.CreateBuilder<GroupAction<Intent>>(snapshot.Members.Length);
        foreach (var member in snapshot.Members)
        {
            int slot = member.Key.BindingId == g.First ? 0 : member.Key.BindingId == g.Second ? 1 : -1;
            if (slot < 0) throw new InvalidOperationException("Unexpected group member.");
            int order = slot == g.Active ? choice : slot == 0 ? g.Order0 : g.Order1;
            actions.Add(new(member.Key, Decode(g, member.Observation, order)));
        }
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new GroupPlan<Intent>(snapshot.Frame, actions.MoveToImmutable()));
    }

    private static Intent Decode(FrameData g, Snapshot bot, int order)
    {
        if (!bot.Available || order < 0 || bot.Progress.State == NavigationState.Failed)
            return new(bot.Version, Motion.Stop, default);
        int id = order % 12 / 2;
        if (g.Side != 0) id = id / 3 * 3 + 2 - id % 3;
        Vector2 destination = g.Origin + Arena.Goal(id);
        // AAF compares a world-space collider center against a tight arrival tolerance.
        // The training coordinate is a waypoint 110 display units above the floor.
        if (bot.Profile.GroundCenterHeight is > 0 and < 208)
            destination.Y += bot.Profile.GroundCenterHeight - 110;
        bool low = order >= 12 && bot.Profile.CanCrouch;
        // AAF controls posture during navigation. A low hold only starts near the goal.
        if (low && !bot.Climbing && !bot.InWater && Math.Abs(destination.X - bot.Position.X) < 12 &&
            Math.Abs(destination.Y - bot.Position.Y) < 60)
            return new(bot.Version, Motion.Stop, default, Crouch: true, Sequence: order + 1);

        return new Intent(bot.Version, Motion.Navigate, default, Sequence: order + 1)
        {
            Goal = new NavigationGoal(destination, id + 1),
            Station = $"NavSim-{id}",
            AllowReplan = true
        };
    }
}
