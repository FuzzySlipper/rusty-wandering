using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Survival;

/// <summary>
/// Wandering's oxygen gauge, drowning effects, and <see cref="AirRules"/> definitions for shared
/// <see cref="Airway"/> (#13244). Uses a dedicated <c>"air"</c> track independent of exertion stamina
/// (<see cref="Player.PlayerStamina"/>) and combat guard breath (<c>WanderingFighting.GuardBreath</c>).
/// </summary>
internal static class PlayerAirway
{
    /// <summary>Dedicated oxygen track identifier (never named "breath" to stay independent of exertion).</summary>
    internal static readonly TrackId AirTrack = TrackId.Parse("air");

    /// <summary>Depletion mark reached at zero air and cleared once air recovers past 1% of capacity.</summary>
    internal static readonly GaugeMark AirDepleted = new("air-depleted", 0d, 0.01d);

    /// <summary>Oxygen gauge registered on the player's <see cref="Condition"/>.</summary>
    internal static readonly GaugeKind AirGauge = new("air", AirTrack) { Marks = [AirDepleted] };

    /// <summary>Shared effect family identity across Normal and Harsh gradual drowning cadences.</summary>
    internal const string DrowningSame = "drowning";

    /// <summary>Normal-difficulty gradual drowning effect name (1 HP every 1.5 s).</summary>
    internal const string NormalDrowningName = "drowning";

    /// <summary>Harsh-difficulty gradual drowning effect name (1 HP every 1.0 s).</summary>
    internal const string HarshDrowningName = "drowning-harsh";

    /// <summary>Gradual drowning effect at Normal difficulty, flowing through <see cref="Harm"/>.</summary>
    internal static readonly EffectKind NormalDrowningEffect = new(NormalDrowningName)
    {
        Same = DrowningSame,
        Every = SurvivalRules.NormalSecondsPerPointDrowned,
        Takes = static (_, _) => 1d,
        AtOnce = true,
        WhenDown = Then.Ends,
        WhenDead = Then.Ends,
    };

    /// <summary>Gradual drowning effect at Harsh difficulty, flowing through <see cref="Harm"/>.</summary>
    internal static readonly EffectKind HarshDrowningEffect = new(HarshDrowningName)
    {
        Same = DrowningSame,
        Every = SurvivalRules.HarshSecondsPerPointDrowned,
        Takes = static (_, _) => 1d,
        AtOnce = true,
        WhenDown = Then.Ends,
        WhenDead = Then.Ends,
    };

    /// <summary>Resolves a saved drowning <see cref="EffectKind"/> by name for <see cref="Condition.Give"/>.</summary>
    internal static EffectKind ResolveEffectKind(string name) => name switch
    {
        NormalDrowningName => NormalDrowningEffect,
        HarshDrowningName => HarshDrowningEffect,
        _ => throw new KeyNotFoundException($"Unknown airway effect kind '{name}'."),
    };

    /// <summary>Whether <paramref name="name"/> is a known persisted drowning effect kind.</summary>
    internal static bool IsKnownEffectName(string name) => name is NormalDrowningName or HarshDrowningName;

    /// <summary>Whether <paramref name="same"/> is a known persisted drowning effect family.</summary>
    internal static bool IsKnownEffectSame(string same) => same == DrowningSame;

    /// <summary>Whether a <see cref="Blow.Cause"/> came from drowning (gradual or immediate).</summary>
    internal static bool IsDrowningCause(string cause) =>
        string.Equals(cause, NormalDrowningName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(cause, HarshDrowningName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps world <see cref="Difficulty"/> to the active <see cref="AirConsequence"/>.</summary>
    internal static AirConsequence ConsequenceFor(Difficulty difficulty) => difficulty switch
    {
        Difficulty.Gentle => AirConsequence.None,
        Difficulty.Harsh => AirConsequence.Gradual(HarshDrowningEffect),
        _ => AirConsequence.Gradual(NormalDrowningEffect),
    };

    /// <summary>Builds <see cref="AirRules"/> wired to Wandering's difficulty tuning and optional dynamic hooks.</summary>
    internal static AirRules CreateRules(
        Func<Difficulty> difficulty,
        Func<ActorId, Actor, bool>? needsAir = null,
        Func<ActorId, Actor, AirConsequence>? consequenceOf = null,
        Func<ActorId, bool, string?>? mayAdvanceUnseen = null)
    {
        ArgumentNullException.ThrowIfNull(difficulty);
        return new AirRules
        {
            Air = AirGauge,
            Depleted = AirDepleted,
            DrainRate = 1d,
            RecoverRate = SurvivalRules.BreathRegainedPerSecond,
            InstantRefill = false,
            NeedsAir = needsAir,
            DrainRateOf = (_, _) => SurvivalRules.Tuning(difficulty()).BreathLostPerSecond,
            Consequence = AirConsequence.Gradual(NormalDrowningEffect),
            ConsequenceOf = consequenceOf ?? ((_, _) => ConsequenceFor(difficulty())),
            MayAdvanceUnseen = mayAdvanceUnseen,
        };
    }

    /// <summary>Canonicalizes an <see cref="AirwayState"/> into strictly ascending actor order for deterministic saving.</summary>
    internal static AirwayState Canonicalize(AirwayState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ActorId[] submerged = state.Submerged.Count == 0
            ? []
            : [.. state.Submerged.Distinct().OrderBy(static id => id.Value)];
        DrowningOf[]? active = state.ActiveDrowning is null || state.ActiveDrowning.Count == 0
            ? null
            : [.. state.ActiveDrowning.OrderBy(static entry => entry.Who.Value)];
        return new AirwayState(submerged, active);
    }
}
