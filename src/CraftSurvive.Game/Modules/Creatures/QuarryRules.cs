using System.Numerics;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>Whom a creature chose when it last looked about.</summary>
internal enum QuarryChoice
{
    Nobody,
    Player,
    Foe,
}

/// <summary>Whom a creature goes for when it could go for the player or for one its side fights (#12610), and how near it comes. Engine-free.</summary>
internal static class QuarryRules
{
    /// <summary>However far its kind sees, a creature takes no notice of another further off than this.</summary>
    internal const double NoticeMetres = 20;

    /// <summary>A creature keeps to whom it is after until another is nearer by this much, so it doesn't turn to and fro between two.</summary>
    internal const double KeepMetres = 2;

    /// <summary>The player's middle is this far inside them: a creature stands and bites as far from another's hide as from the player's.</summary>
    private const float HideMetres = 0.3f;

    /// <summary>A bite reaches a body no higher over the biter's own, and no lower under it, than this.</summary>
    internal const float StretchMetres = 0.5f;

    /// <summary>Whether it goes for a foe and not for the player: whoever of them hurt it last, else the nearer one.</summary>
    /// <param name="playerMetres">How far the player is; null when it doesn't know of them.</param>
    /// <param name="after">Whom it is after already: that foe, the player, or nobody, and then a step nearer is enough.</param>
    internal static bool PrefersFoe(double foeMetres, bool foeHurtIt, double? playerMetres, bool playerHurtIt, QuarryChoice after)
    {
        if (playerMetres is not double metres || foeHurtIt) return true;
        double kept = after switch { QuarryChoice.Foe => KeepMetres, QuarryChoice.Player => -KeepMetres, _ => 0 };
        return !playerHurtIt && foeMetres < metres + kept;
    }

    /// <summary>
    /// How far a body reaches from its middle toward one side of it. An animal is longer than it is wide, so what comes at its
    /// flank gets nearer its middle than what comes at its head.
    /// </summary>
    /// <param name="facing">Which way it faces.</param>
    /// <param name="toward">Which way from its middle, of any length.</param>
    internal static float Extent(Vector2 facing, Vector2 toward, float length, float width)
    {
        if (toward.LengthSquared() < 1e-6f) return 0;
        Vector2 way = Vector2.Normalize(toward);
        float along = Vector2.Dot(way, facing) * length / 2, across = ((way.X * facing.Y) - (way.Y * facing.X)) * width / 2;
        return MathF.Max(0, MathF.Sqrt((along * along) + (across * across)) - HideMetres);
    }

    /// <summary>The place in a body that one coming at it goes for: as deep in it as the player's middle is in the player, and no further off than it is.</summary>
    internal static Vector2 NearSide(Vector2 from, Vector2 middle, Vector2 facing, float length, float width)
    {
        Vector2 toward = from - middle;
        float away = toward.Length(), extent = Extent(facing, toward, length, width);
        return extent >= away ? from : middle + (toward * (extent / away));
    }

    /// <summary>Whether two bodies are at one height, near enough to bite: none reaches one on a ledge over it, or on the ceiling.</summary>
    internal static bool Level(float feet, float height, float otherLowest, float otherHeight) =>
        otherLowest <= feet + height + StretchMetres && otherLowest + otherHeight >= feet - StretchMetres;
}
