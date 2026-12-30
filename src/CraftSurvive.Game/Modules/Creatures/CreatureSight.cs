using System.Globalization;
using System.Numerics;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>What a quarry's weapon arm or jaws show to a creature watching it — body posture only, never player input keys (#13246).</summary>
internal enum QuarryArm
{
    Still,
    WindingUp,
    Open,
}

/// <summary>How a quarry is moving relative to a creature watching it (#13246).</summary>
internal enum QuarryFeet
{
    Still,
    Closing,
    Retreating,
    Circling,
}

/// <summary>
/// What a quarry's body shows right now (#13246). Only observable physical state (guard height, swing/bite phase,
/// planar velocity, and facing) enters here; input keys are never read.
/// </summary>
internal readonly record struct QuarryBody(bool Guarding, QuarryArm Arm, QuarryFeet Feet, bool TurnedAway);

/// <summary>
/// Reaction-delayed body observation for one creature, mirroring <c>Crossroads.Ring.Sight</c> (<c>docs/minds.md</c>, #13246).
/// Every body change on the quarry must persist for the creature's reaction delay (<c>ChooserValues.Answers</c>) before it
/// enters <see cref="Seen"/>; a brief feint that ends sooner is never noticed. While the creature lacks a clear line, nothing changes.
/// </summary>
internal sealed class CreatureSight
{
    /// <summary>Tolerance matching <c>RustyWorlds.Actors.Chooser</c>'s <c>Now</c> epsilon so exact-step totals land cleanly.</summary>
    private const double EpsilonSeconds = 1e-6;

    /// <summary>Planar speed above which a quarry counts as moving rather than standing still (m/s).</summary>
    internal const float MovingSpeedMetresPerSecond = 0.8f;

    /// <summary>Dot threshold separating closing/retreating from lateral circling.</summary>
    internal const float RadialDotThreshold = 0.6f;

    private QuarryBody now;
    private double guardingFor, armFor, feetFor, awayFor;

    /// <summary>What the creature has actually noticed of its quarry's body after reaction delay.</summary>
    internal QuarryBody Seen { get; private set; }

    /// <summary>Whether the creature has had at least one clear sight update on its current quarry.</summary>
    internal bool HasSeen { get; private set; }

    /// <summary>
    /// Advances observation by <paramref name="seconds"/> while the creature has a clear line to its quarry.
    /// Returns <see langword="true"/> when <see cref="Seen"/> changed after holding for <paramref name="answersSeconds"/>.
    /// </summary>
    internal bool Looks(in QuarryBody shows, float seconds, float answersSeconds)
    {
        double dt = Math.Max(0d, seconds);
        if (!HasSeen)
        {
            HasSeen = true;
            if (answersSeconds <= 0f)
            {
                now = shows;
                Seen = shows;
                return shows != default;
            }
        }

        guardingFor = shows.Guarding == now.Guarding ? guardingFor + dt : dt;
        armFor = shows.Arm == now.Arm ? armFor + dt : dt;
        feetFor = shows.Feet == now.Feet ? feetFor + dt : dt;
        awayFor = shows.TurnedAway == now.TurnedAway ? awayFor + dt : dt;
        now = shows;

        double due = Math.Max(0d, answersSeconds - EpsilonSeconds);
        QuarryBody next = new(
            guardingFor >= due ? now.Guarding : Seen.Guarding,
            armFor >= due ? now.Arm : Seen.Arm,
            feetFor >= due ? now.Feet : Seen.Feet,
            awayFor >= due ? now.TurnedAway : Seen.TurnedAway);

        if (next == Seen) return false;
        Seen = next;
        return true;
    }

    /// <summary>Clears observed quarry posture when switching targets or returning to calm.</summary>
    internal void Clear()
    {
        HasSeen = false;
        now = default;
        Seen = default;
        guardingFor = armFor = feetFor = awayFor = 0d;
    }

    /// <summary>Classifies a quarry's planar velocity relative to a creature standing at <paramref name="creaturePos"/>.</summary>
    internal static QuarryFeet ClassifyFeet(Vector2 creaturePos, Vector2 quarryPos, Vector2 quarryVelocity)
    {
        float speed = quarryVelocity.Length();
        if (speed < MovingSpeedMetresPerSecond) return QuarryFeet.Still;
        Vector2 toCreature = creaturePos - quarryPos;
        float dist = toCreature.Length();
        if (dist < 1e-4f) return QuarryFeet.Still;
        float along = Vector2.Dot(toCreature / dist, quarryVelocity / speed);
        return along > RadialDotThreshold ? QuarryFeet.Closing
            : along < -RadialDotThreshold ? QuarryFeet.Retreating
            : QuarryFeet.Circling;
    }

    /// <summary>True when the quarry faces away from the creature (planar forward dot product below zero).</summary>
    internal static bool IsTurnedAway(Vector2 creaturePos, Vector2 quarryPos, Vector2 quarryForward)
    {
        Vector2 toCreature = creaturePos - quarryPos;
        if (toCreature.LengthSquared() < 1e-6f || quarryForward.LengthSquared() < 1e-6f) return false;
        return Vector2.Dot(Vector2.Normalize(toCreature), Vector2.Normalize(quarryForward)) < 0f;
    }

    /// <summary>Compact diagnostic summary of what this creature has noticed of its quarry's body.</summary>
    internal string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"guard={(Seen.Guarding ? "up" : "down")} arm={Seen.Arm} feet={Seen.Feet} away={(Seen.TurnedAway ? "yes" : "no")}");
}
