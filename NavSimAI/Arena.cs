using System.Collections.Immutable;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NavSimAI;

internal readonly record struct Pawn(Vector2 Position, Vector2 Delta, float Health, bool Low, bool Climbing);

// Positions are in the same display-unit coordinate system as the two simulated decks.
internal readonly record struct Bounds(float Left, float Bottom, float Right, float Top)
{
    public Vector2 Center => new((Left + Right) / 2, (Bottom + Top) / 2);

    public bool Intersects(Vector2 a, Vector2 b)
    {
        float enter = 0, exit = 1;
        static bool Axis(float origin, float d, float lo, float hi, ref float enter, ref float exit)
        {
            if (MathF.Abs(d) < .00001f) return origin >= lo && origin <= hi;
            float x = (lo - origin) / d, y = (hi - origin) / d;
            enter = Math.Max(enter, Math.Min(x, y));
            exit = Math.Min(exit, Math.Max(x, y));
            return enter <= exit;
        }
        return Axis(a.X, b.X - a.X, Left, Right, ref enter, ref exit)
            && Axis(a.Y, b.Y - a.Y, Bottom, Top, ref enter, ref exit);
    }
}

// Owned and read on the simulation thread. No entity reference enters the policy snapshot.
internal sealed class Arena
{
    private static readonly Bounds[] Decks =
    [
        new(-2112,720,-1952,768), new(-1824,720,-608,768), new(-480,720,480,768),
        new(608,720,1824,768), new(1952,720,2112,768)
    ];
    private static readonly Bounds[] Gates =
    [
        new(-1676,768,-1652,976), new(-748,768,-724,976), new(-364,768,-340,976),
        new(340,768,364,976), new(724,768,748,976), new(1652,768,1676,976),
        new(-1952,719,-1824,768), new(-608,719,-480,768), new(480,719,608,768), new(1824,719,1952,768)
    ];

    public readonly AICharacter[] Actors;
    private readonly Item[] items;
    private readonly Door[] doors;
    private readonly Submarine vessel;
    private readonly int[] gates = new int[10];
    private readonly Pawn[] pawns = new Pawn[4];
    private readonly int[] scores = new int[2];
    private readonly double start;
    private int lastTick = -1;
    public Vector2 Origin => items[0].WorldPosition - Gates[0].Center;

    public Arena(AICharacter[] actors, double now)
    {
        Actors = actors;
        start = now;
        vessel = actors[0].Submarine ?? throw new ArgumentException("Bots must be on NavLab.");
        var candidates = Item.ItemList.Where(i => i.Submarine == vessel && !i.Removed &&
            i.ParentInventory == null && i.GetComponent<Door>() != null).ToArray();
        // Entity IDs are remapped when a submarine is instantiated. Match the full pattern.
        foreach (var first in candidates)
        {
            var origin = first.WorldPosition - Gates[0].Center;
            var match = Gates.Select(g => candidates.FirstOrDefault(i =>
                Vector2.DistanceSquared(i.WorldPosition, origin + g.Center) <= 16)).ToArray();
            if (match.Any(i => i == null) || match.Distinct().Count() != Gates.Length) continue;
            items = match.Select(i => i!).ToArray();
            doors = items.Select(i => i.GetComponent<Door>()!).ToArray();
            if (!Valid) throw new ArgumentException("All four bots must be in the two NavLab decks.");
            return;
        }
        throw new ArgumentException("NavLab door and hatch layout not found.");
    }

    public static bool Eligible(AICharacter actor) =>
        !actor.Removed && actor.IsHuman && !actor.IsDead && !actor.IsPlayer &&
        !actor.IsRemotelyControlled && Character.Controlled != actor &&
        actor.AIController is HumanAIController { Enabled: true };

    public bool Valid
    {
        get
        {
            if (items.Any(i => i.Removed || i.Submarine != vessel)) return false;
            var origin = Origin;
            for (int i = 1; i < items.Length; ++i)
                if (Vector2.DistanceSquared(items[i].WorldPosition, origin + Gates[i].Center) > 16) return false;
            foreach (var actor in Actors)
            {
                if (!Eligible(actor) || actor.Submarine != vessel) return false;
                var p = actor.WorldPosition - origin;
                if (!float.IsFinite(p.LengthSquared()) || Math.Abs(p.X) > 2112 || p.Y < 512 || p.Y > 1024)
                    return false;
            }
            return true;
        }
    }

    public static Vector2 Goal(int id) => new((id % 3 - 1) * 544, 622 + (id / 3) * 256);

    private void Capture(double time)
    {
        int tick = (int)Math.Floor((time - start) * 2 + 1e-5);
        if (lastTick == tick) return; // Both teams use the same sample.
        var origin = Origin;
        for (int i = 0; i < 4; ++i)
        {
            var bot = Actors[i];
            Vector2 pos = bot.WorldPosition - origin;
            // Off ladders, translate the live collider center to NavSim's waypoint height.
            if (!bot.IsClimbing && !bot.AnimController.InWater && bot.AnimController.OnGround)
                pos.Y = pos.Y < 768 ? 622 : 878;
            var delta = lastTick < 0 ? Vector2.Zero : pos - pawns[i].Position;
            float hp = Math.Clamp(bot.Vitality / Math.Max(1f, bot.MaxVitality), 0f, 1f);
            pawns[i] = new(pos, delta, hp, bot.AnimController is HumanoidAnimController { Crouching: true },
                bot.IsClimbing);
        }
        for (int i = 0; i < doors.Length; ++i)
        {
            Door d = doors[i];
            gates[i] = d.IsFullyOpen || d.IsBroken ? 1 :
                d.IsJammed || d.IsStuck || d.Impassable ? -1 : 0;
        }
        if (lastTick < 0 || tick / 48 != lastTick / 48) Array.Clear(scores);
        else
        {
            int owners = 0;
            Vector2 point = Goal((lastTick % 48 < 24 ? 0 : 1) * 3 + 1);
            for (int i = 0; i < 4; ++i)
                if (!pawns[i].Climbing && pawns[i].Health > 0 &&
                    Vector2.DistanceSquared(pawns[i].Position, point) <= 125 * 125)
                    owners |= 1 << (i / 2);
            if (owners is 1 or 2) ++scores[owners - 1];
        }
        lastTick = tick;
    }

    private bool Clear(Vector2 a, Vector2 b)
    {
        foreach (var deck in Decks) if (deck.Intersects(a, b)) return false;
        for (int i = 0; i < Gates.Length; ++i)
            if (gates[i] != 1 && Gates[i].Intersects(a, b)) return false;
        return true;
    }

    private float Visible(Pawn from, Pawn to, out bool open)
    {
        static float Height(Pawn p) => p.Climbing ? 146 : p.Low ? 100 : 170;
        Vector2 eye = from.Position + new Vector2(0, Height(from) * .76f - 110);
        open = Clear(eye, to.Position + new Vector2(0, Height(to) * .68f - 110));
        int count = 0;
        for (int j = 0; j < 9; ++j)
        for (int i = 0; i < 5; ++i)
            if (Clear(eye, to.Position + new Vector2((i - 2) * 8, (j + .5f) * Height(to) / 9 - 110)))
                ++count;
        return count / 45f;
    }

    public ImmutableArray<float> Observe(double time, int side, int slot, int previous)
    {
        Capture(time);
        int active = side * 2 + slot, enemy = 2 * (1 - side), sign = 1 - 2 * side;
        int t = lastTick % 48;
        var x = new float[64];
        ReadOnlySpan<int> order = [active, active ^ 1, enemy, enemy + 1];
        for (int i = 0; i < 4; ++i)
        {
            Pawn p = pawns[order[i]];
            int k = i * 7;
            x[k] = p.Position.X * sign / 2000;
            x[k+1] = (p.Position.Y - 750) / 128;
            x[k+2] = p.Health;
            x[k+3] = p.Delta.X * sign / 170;
            x[k+4] = p.Delta.Y / 80;
            x[k+5] = p.Low ? 1 : 0;
            x[k+6] = p.Climbing ? 1 : 0;
        }
        if (previous >= 0)
        {
            int goal = previous % 12 / 2; // Stored action is already in team coordinates.
            x[28] = goal % 3 - 1;
            x[29] = goal / 3 * 2 - 1;
            x[30] = 1;
            x[36] = previous % 2;
        }
        x[31] = (t < 24 ? -1 : 1);
        x[32] = (scores[side] - scores[1 - side]) / 10f;
        x[33] = (48 - t) / 48f;
        x[34] = slot;
        x[35] = Math.Max(24 - t, 0) / 30f;
        for (int k = 0; k < 2; ++k)
        {
            x[38 + k*3] = Visible(pawns[active], pawns[enemy+k], out bool open);
            x[37 + k*3] = open ? 1 : 0;
            x[39 + k*3] = Visible(pawns[enemy+k], pawns[active], out _);
        }
        for (int i = 0; i < 10; ++i)
            x[43+i] = gates[side == 0 ? i : i < 6 ? 5-i : 15-i];
        // No synthetic screens or opaque ladder rectangles. The private goal channels stay zero.
        return ImmutableArray.CreateRange(x);
    }

    public string Score => $"zone={(lastTick % 48 < 24 ? "lower" : "upper")} A={scores[0]} B={scores[1]}";
}
