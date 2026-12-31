using System.Numerics;
using CraftSurvive.Game.Modules.Wildlife;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// What a run can see of the creatures. It is the one place in this lane that knows how the module keeps them, so a change
/// of that changes this file and no run.
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>One creature as it is seen: in the order it came, where it stands, where its body is, what it does, what its body shows, which of its home it is, and which other it is after.</summary>
    internal readonly record struct SeenCreature(int Number, string Kind, Vector3 At, float Lift, Vector3 Chest, string Does, string Shows, int Health, string Look, string Name, int? Foe);

    internal IReadOnlyList<SeenCreature> Seen() => [.. about.Select(creature =>
    {
        Hunter hunter = creature.Hunter;
        WildlifeMember member = hunter.Member;
        string look = string.Join(' ', new[]
        {
            member.WornLook, member.Lost.Count > 0 ? $"without {string.Join('+', member.Lost)}" : null,
            hunter.Kind.Hunt!.Brood is not null && creature.Reserve!.Used > 0 ? "pods split" : null,
        }.Where(part => part is not null));
        return new SeenCreature(creature.Id, hunter.Kind.Id, new Vector3(creature.Position.X, StandingAt(creature), creature.Position.Y), member.Lift, ChestOf(creature).Chest,
            creature.Behavior.State.ToString(), member.NamedClip ?? member.Clip.ToString(), creature.HealthLeft, look, member.Name, creature.Foe?.Id);
    })];

    /// <summary>How many vessels are spent, of all brood vessels about.</summary>
    internal int SeenSpent() => about.Sum(creature => creature.Fixture?.Spent ?? 0);

    /// <summary>One of them loses health to the player.</summary>
    internal void Hurt(SeenCreature one, int points) => actors.Harm.Hurt(about.Single(creature => creature.Id == one.Number).Who, new Blow(points, "test", actors.Player));

    /// <summary>One of them is somewhere else at once, on ground as high as where it stood.</summary>
    internal void Shift(SeenCreature one, Vector2 to)
    {
        Creature creature = about.Single(creature => creature.Id == one.Number);
        (creature.Position, creature.Body, creature.Path) = (to, null, null);
        creature.Hunter.Member.Position = to;
    }

    /// <summary>One of them is placed onto the live ground surface at <paramref name="to"/> (re-sampling standing height, #13266 R13266-2).</summary>
    internal void ShiftOnGround(SeenCreature one, Vector2 to)
    {
        Creature creature = about.Single(creature => creature.Id == one.Number);
        (creature.Position, creature.Feet, creature.Body, creature.Path) = (to, null, null, null);
        creature.Hunter.Member.Position = to;
    }

    /// <summary>Starts a live bite windup on a creature so tests can verify whether a strike cancels or preserves it (#13266 R13266-2).</summary>
    internal void PrimeBiteWindup(int creatureId)
    {
        Creature creature = about.Single(one => one.Id == creatureId);
        HunterRules.Bite(creature.Hunter, creature.Kind.Attack, ClipSeconds(creature.Hunter, WildlifeClipRole.Bite));
    }

    /// <summary>A wall runner's drops: whether it is falling onto someone now, how high it is, how many it began and how many hit.</summary>
    internal (bool Falling, float Height, long Begun, long Hit) SeenDrop(SeenCreature one)
    {
        Creature creature = about.Single(creature => creature.Id == one.Number);
        return creature.Crawler is Crawler crawler ? (crawler.Dropping, SpaceOf(creature).ToWorld(crawler.Local).Y, crawler.Drops, crawler.DropsLanded) : default;
    }

    /// <summary>What stands or hangs about that isn't a creature: seals and how far grown, shut bowers, clouds of spores.</summary>
    internal IReadOnlyList<(string What, string Now)> SeenAround() =>
    [
        ("seals", string.Join(", ", seals.Select(seal => seal.Whole ? "whole" : $"grown {Math.Floor(seal.Grown * 10) / 10:F1}"))),
        ("walls", about.Count(Shut).ToString()),
        ("clouds", clouds.Count.ToString()),
    ];

    /// <summary>Live mind, waypoint, melee-turn, and attack diagnostics for a creature in tests (#13246).</summary>
    internal readonly record struct SeenMindState(
        ActorId Who,
        CreatureAct ChosenAct,
        Vector2 Position,
        Vector2? Waypoint,
        bool MeleeWaiting,
        RustyWorlds.Walking.MeleeTurn? MeleeTurn,
        double BiteSeconds,
        bool HasPendingBlow,
        double HaltDistance,
        double ReachDistance,
        int Side,
        WildlifePack? Pack,
        uint DiceState,
        uint InitialDiceSeed,
        bool HasNonDefaultState);

    internal SeenMindState SeenMind(int creatureId)
    {
        Creature creature = about.Single(one => one.Id == creatureId);
        RustyWorlds.Walking.MeleeTurn? turn = stepMeleeTurns.TryGetValue(creatureId, out RustyWorlds.Walking.MeleeTurn recorded) ? recorded : null;
        return new SeenMindState(
            Who: creature.Who,
            ChosenAct: creature.ChosenAct,
            Position: creature.Position,
            Waypoint: creature.Waypoint,
            MeleeWaiting: meleeWaiting.Contains(creatureId),
            MeleeTurn: turn,
            BiteSeconds: creature.Hunter.BiteSeconds,
            HasPendingBlow: creature.Hunter.Blow is not null,
            HaltDistance: creature.Kind.HaltDistanceMetres,
            ReachDistance: creature.Kind.ReachMetres,
            Side: creature.Hunter.Side,
            Pack: creature.Hunter.Kind.Hunt?.Pack,
            DiceState: creature.Mind?.Dice.State ?? 0u,
            InitialDiceSeed: creature.Mind?.InitialDiceSeed ?? 0u,
            HasNonDefaultState: creature.Mind?.HasNonDefaultState ?? false);
    }

    internal CreatureMind? LiveMindOf(int creatureId) => about.Single(one => one.Id == creatureId).Mind;

    /// <summary>Live <see cref="Courage"/> and <see cref="CreatureFeelings"/> diagnostics for a creature in tests (#13266).</summary>
    internal readonly record struct SeenCourageState(
        bool HasCourage,
        Heart Heart,
        bool FightsOn,
        int Broke,
        float? Sum,
        double ForSeconds,
        double SafeSeconds,
        int SeenFell,
        int SeenRan,
        int SeenLeader,
        int ComingCount,
        Vector2? FleeFrom,
        float FearTowardPlayer,
        string? LastWorthSummary);

    internal SeenCourageState SeenCourage(int creatureId)
    {
        Creature creature = about.Single(one => one.Id == creatureId);
        CreatureMind? mind = creature.Mind;
        Courage? courage = mind?.Courage;
        double now = actors.Started ? actors.Roster.Now : 0d;
        float fear = mind is { HasCourage: true }
            ? feelings.FearToward(ActorNameForInspector(creature.Who), CreatureFeelings.PlayerThreat, now)
            : 0f;
        return new SeenCourageState(
            HasCourage: mind?.HasCourage ?? false,
            Heart: mind?.Heart ?? Heart.Steady,
            FightsOn: mind?.FightsOn ?? false,
            Broke: courage?.Broke ?? 0,
            Sum: courage?.Sum.Number,
            ForSeconds: courage?.For ?? 0d,
            SafeSeconds: courage?.Safe ?? 0d,
            SeenFell: courage?.Of(Loss.Fell) ?? 0,
            SeenRan: courage?.Of(Loss.Ran) ?? 0,
            SeenLeader: courage?.Of(Loss.Leader) ?? 0,
            ComingCount: courage?.State.Coming.Count ?? 0,
            FleeFrom: mind?.FleeFrom,
            FearTowardPlayer: fear,
            LastWorthSummary: courage?.Sum.ToString());
    }

    internal Vector2? ExpectedRingWaypoint(int creatureId, Vector2 quarryGround) =>
        RingTarget(about.Single(one => one.Id == creatureId), quarryGround);

    /// <summary>Puts a creature's attack on cooldown so tests can exercise cooldown-weighted tactics deterministically (#13246).</summary>
    internal void PutAttackOnCooldown(int creatureId)
    {
        Creature creature = about.Single(one => one.Id == creatureId);
        creature.Behavior = creature.Behavior.AfterAttack(step);
    }

    /// <summary>Clears a creature's attack cooldown so tests can verify strike suppression under Wait turns (#13246).</summary>
    internal void ClearAttackCooldown(int creatureId)
    {
        Creature creature = about.Single(one => one.Id == creatureId);
        creature.Behavior = creature.Behavior with { LastAttackTick = long.MinValue / 2 };
    }

    /// <summary>Asks for the wall runners' ways about the player, and says whether they are there; there are none to wait for without a wall runner.</summary>
    internal bool WallWaysReady(CreatureSpace here)
    {
        TendSurfaceGrids(player.WorldFeetPosition, here);
        return !about.Exists(Crawls) || SurfaceGridReady(here);
    }
}
