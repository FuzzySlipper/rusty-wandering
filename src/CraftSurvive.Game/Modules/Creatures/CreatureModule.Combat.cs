using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>Result of resolving one melee weapon active-frame arc against awake creatures.</summary>
internal readonly record struct MeleeArcResult(int Hits, int Kills, int Missed, string Summary)
{
    internal static MeleeArcResult Empty { get; } = new(0, 0, 0, "no targets in arc");
}

internal sealed partial class CreatureModule
{
    private sealed class PassiveSpacePolicy(Vector2? wanderMin, Vector2? wanderMax, bool passive)
    {
        internal bool Passive { get; set; } = passive;
        internal Vector2? WanderMin { get; set; } = wanderMin;
        internal Vector2? WanderMax { get; set; } = wanderMax;
    }

    private sealed class WanderState
    {
        internal Vector2? Goal { get; set; }
        internal double PauseSeconds { get; set; }
    }

    private readonly Dictionary<CreatureSpace, PassiveSpacePolicy> spacePolicies = [];
    private readonly Dictionary<int, WanderState> wanderStates = [];
    private readonly Random wanderRandom = new(10174);

    /// <summary>When true, <see cref="CombatModule"/> handles player attack inputs instead of instant <see cref="PlayerAttack"/>.</summary>
    internal bool ExternalCombatHandlesAttacks { get; set; }

    /// <summary>Configures whether creatures in <paramref name="space"/> ignore the player (passive wandering) or use full hostile AI.</summary>
    internal void SetSpacePassive(CreatureSpace space, bool passive, Vector2? wanderMin = null, Vector2? wanderMax = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (spacePolicies.TryGetValue(space, out PassiveSpacePolicy? existing))
        {
            existing.Passive = passive;
            if (wanderMin is not null) existing.WanderMin = wanderMin;
            if (wanderMax is not null) existing.WanderMax = wanderMax;
        }
        else
        {
            spacePolicies[space] = new PassiveSpacePolicy(wanderMin, wanderMax, passive);
        }

        // Immediately clear aggro/waypoints when switching mode so the transition feels crisp.
        foreach (Creature creature in roster.All.Where(c => c.Space == space))
        {
            creature.Waypoint = null;
            creature.Path = null;
            if (passive)
            {
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
                if (hunters.TryGetValue(creature.Id, out Hunter? h))
                {
                    h.Blow = null;
                    h.BiteSeconds = 0;
                    h.ThreatSeconds = 0;
                }
            }
            else
            {
                wanderStates.Remove(creature.Id);
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
            }
        }
    }

    /// <summary>Whether creatures in <paramref name="space"/> currently ignore the player.</summary>
    internal bool IsSpacePassive(ICreatureGround? space) =>
        space is CreatureSpace cs && spacePolicies.TryGetValue(cs, out PassiveSpacePolicy? policy) && policy.Passive;

    /// <summary>Number of living creatures currently in <paramref name="space"/>.</summary>
    internal int CountInSpace(CreatureSpace space) =>
        roster.All.Count(c => c.Space == space);

    /// <summary>Removes all living creatures currently in <paramref name="space"/> (for combat arena respawn/clear buttons).</summary>
    internal int ClearSpace(CreatureSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        int[] ids = [.. roster.All.Where(c => c.Space == space).Select(c => c.Id)];
        foreach (int id in ids)
        {
            DrinkerGone(id, killed: false);
            ForgetCrawler(id);
            ForgetHunter(id);
            director.Remove(id);
            wanderStates.Remove(id);
        }

        int removed = roster.Release(ids);
        presentation.Sync(roster);
        return removed;
    }

    /// <summary>Resolves one active swing frame of <paramref name="weapon"/> along <paramref name="aimForward"/> against awake creatures in the player's space.</summary>
    internal MeleeArcResult ResolvePlayerMeleeArc(
        WeaponDefinition weapon,
        Vector3 eyeWorld,
        Vector3 aimForward,
        HashSet<int> alreadyHit,
        Func<Vector3, Vector3, bool>? wallBlocked)
    {
        if (player.Vitals.IsDown)
            return new MeleeArcResult(0, 0, 0, "the player is down");

        CreatureSpace? here = PlayerSpace;
        if (here is null)
            return MeleeArcResult.Empty;

        Vector3 aimDir = aimForward.LengthSquared() > 1e-6f ? Vector3.Normalize(aimForward) : -Vector3.UnitZ;
        Vector3 playerFeet = player.WorldFeetPosition;
        AttackProfile attackProfile = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);

        // Gather eligible targets within weapon reach & directional arc, sorted nearest first.
        List<(Creature Creature, double Distance, Vector3 Chest)> candidates = [];
        foreach (Creature creature in roster.All)
        {
            if (!creature.Awake || creature.Space != here || alreadyHit.Contains(creature.Id))
                continue;

            float floorY = StandingAt(creature);
            float bodyHeight = hunters.TryGetValue(creature.Id, out Hunter? h) ? MathF.Max(1.0f, (float)h.Kind.Body.HeightMetres) : 1.6f;
            float bodyRadius = hunters.TryGetValue(creature.Id, out Hunter? h2) ? MathF.Max(0.35f, (float)h2.Kind.Body.WidthMetres * 0.55f) : 0.45f;
            Vector3 chest = new(creature.Position.X, floorY + (bodyHeight * 0.52f), creature.Position.Y);

            // Vertical floor band guard: don't hit creatures on a different cave storey.
            if (MathF.Abs(floorY - playerFeet.Y) > 2.4f)
                continue;

            Vector3 toChest = chest - eyeWorld;
            float dist = toChest.Length();
            if (dist > weapon.ReachMetres + bodyRadius)
                continue;

            float minDot = dist < 1.25f ? 0.42f : weapon.MinAimDot;
            Vector3 dir = dist > 1e-4f ? toChest / dist : aimDir;
            if (Vector3.Dot(aimDir, dir) < minDot)
                continue;

            if (wallBlocked is not null && dist > 0.4f && wallBlocked(eyeWorld, chest))
                continue;

            candidates.Add((creature, dist, chest));
        }

        if (candidates.Count == 0)
            return MeleeArcResult.Empty;

        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        int hits = 0, kills = 0, missed = 0;
        List<string> notes = [];
        int remainingBudget = Math.Max(0, weapon.MaxTargetsPerSwing - alreadyHit.Count);
        foreach ((Creature target, double dist, Vector3 chest) in candidates)
        {
            if (remainingBudget <= 0) break;
            alreadyHit.Add(target.Id);
            remainingBudget--;

            swingSequence++;
            int roll = KeyedDraws.AttackRoll(Seed, string.Create(CultureInfo.InvariantCulture, $"player:swing:{swingSequence}"));
            (CombatantState struck, AttackOutcome outcome) = EncounterResolutionRules.Strike(roll, attackProfile, target.Combat, step);
            if (!outcome.Hit)
            {
                missed++;
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"missed #{target.Id}"));
                continue;
            }

            hits++;
            target.Combat = struck;
            bool passive = IsSpacePassive(target.Space);

            // Only wake resting/searching creatures into Alert when the arena is NOT in passive ignore mode.
            if (!passive && target.Behavior.State is CreatureState.Resting or CreatureState.Searching or CreatureState.Idle && !struck.IsDown)
            {
                target.Behavior = target.Behavior with { State = CreatureState.Alert };
                target.LastSeen = playerFeet;
            }

            if (hunters.TryGetValue(target.Id, out Hunter? struckHunter))
            {
                struckHunter.HurtSeconds = Math.Max(ClipSeconds(struckHunter, WildlifeClipRole.Hurt), 0.28);
                if (!passive && !struck.IsDown)
                {
                    if (struckHunter.Kind.Hunt!.Tends) TenderStruck(target, struckHunter);
                    if (struckHunter.Kind.Hunt.Fixture is not null) FixtureStruck(target, struckHunter);
                    if (struckHunter.Kind.Hunt.Drinks is not null) DrinkerStruck(target, struckHunter);
                    if (struckHunter.Kind.Hunt.Crawls is not null) CrawlerStruck(target, struckHunter);
                }
            }

            // Apply horizontal knockback along the player's swing direction (validated through MoveBody so walls stop it).
            if (!struck.IsDown && weapon.KnockbackMetres > 0.05f && !Rooted(target, out _))
            {
                Vector2 push = new(aimDir.X, aimDir.Z);
                if (push.LengthSquared() > 1e-5f)
                {
                    push = Vector2.Normalize(push) * weapon.KnockbackMetres;
                    target.Position = MoveBody(target, target.Position + push, weapon.KnockbackMetres, 0.12);
                }
            }

            cues.RaiseAt(struck.IsDown ? Cue.Defeat : Cue.Strike, SpaceOf(target).ToLocal(chest));

            if (!struck.IsDown)
            {
                string kindName = hunters.TryGetValue(target.Id, out Hunter? hk) ? hk.Kind.Id : target.Kind.Name;
                notes.Add(string.Create(CultureInfo.InvariantCulture,
                    $"hit {kindName}#{target.Id} for {outcome.Damage}{(outcome.Critical ? "!" : "")} ({struck.Health}/{struck.MaximumHealth})"));
                continue;
            }

            kills++;
            string fallenName = hunters.TryGetValue(target.Id, out Hunter? fk) ? fk.Kind.Id : target.Kind.Name;
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"defeated {fallenName}#{target.Id} for {outcome.Damage}"));

            DrinkerGone(target.Id, killed: true);
            ForgetCrawler(target.Id);
            wanderStates.Remove(target.Id);
            if (hunters.Remove(target.Id, out Hunter? fallen))
            {
                Unhunted(fallen.Record);
                Wildlife!.HunterFell(fallen, StandingAt(target), SpaceOf(target));
            }

            roster.Remove(target.Id);
            director.Remove(target.Id);
            presentation.Sync(roster);
            if (fallen is not null) ForgetFixture(fallen);
            else DropGoneFixtures();
            defeated++;
        }

        string summary = notes.Count > 0 ? string.Join("; ", notes) : "no targets hit";
        lastPlayerAttack = summary;
        return new MeleeArcResult(hits, kills, missed, summary);
    }

    /// <summary>Drives calm wandering targets inside passive combat arenas without alerting or attacking the player.</summary>
    private void TendPassiveWanderers(double elapsedSeconds)
    {
        if (spacePolicies.Count == 0 || elapsedSeconds <= 0d) return;

        foreach (Creature creature in roster.All)
        {
            if (!creature.Awake
                || creature.Space is not CreatureSpace creatureSpace
                || !spacePolicies.TryGetValue(creatureSpace, out PassiveSpacePolicy? policy)
                || !policy.Passive)
                continue;
            if (policy.WanderMin is not Vector2 min || policy.WanderMax is not Vector2 max)
                continue;
            if (Rooted(creature, out _) || Crawls(creature))
                continue;

            if (!wanderStates.TryGetValue(creature.Id, out WanderState? wander))
            {
                wander = new WanderState { PauseSeconds = 0.4 + (wanderRandom.NextDouble() * 1.4) };
                wanderStates[creature.Id] = wander;
            }

            if (wander.PauseSeconds > 0d)
            {
                wander.PauseSeconds -= elapsedSeconds;
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
                continue;
            }

            if (wander.Goal is not Vector2 goal || Vector2.Distance(creature.Position, goal) <= 1.25f)
            {
                if (wander.Goal is not null)
                {
                    // Arrived at wander waypoint — pause briefly before picking the next spot.
                    wander.Goal = null;
                    wander.PauseSeconds = 0.9 + (wanderRandom.NextDouble() * 1.6);
                    creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                    creature.LastSeen = null;
                    continue;
                }

                float gx = float.Lerp(min.X, max.X, (float)wanderRandom.NextDouble());
                float gz = float.Lerp(min.Y, max.Y, (float)wanderRandom.NextDouble());
                wander.Goal = new Vector2(gx, gz);
                goal = wander.Goal.Value;
            }

            // Use Searching + LastSeen so CreatureModule.Route steers it through Engine collision navigation calmly.
            creature.LastSeen = new Vector3(goal.X, StandingAt(creature), goal.Y);
            creature.Behavior = creature.Behavior with { State = CreatureState.Searching, SearchUntilTick = step + 120 };
        }
    }

    private void ReleaseGonePolicies()
    {
        foreach (CreatureSpace space in spacePolicies.Keys.Where(s => s.Gone).ToArray())
            spacePolicies.Remove(space);
    }
}
