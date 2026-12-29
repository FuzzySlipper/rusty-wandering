using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>From where and which way the player strikes, in the metres of the space they are in.</summary>
/// <param name="Aim">The way they look, one metre long.</param>
internal readonly record struct StrikeReach(Vector3 Eye, Vector3 Aim, Vector3 Feet);

/// <summary>What falls on someone the player strikes: the roll drawn for them, what the weapon does, and the way it was swung.</summary>
internal readonly record struct PlayerBlow(
    int Roll,
    AttackProfile Attack,
    WeaponDefinition Weapon,
    Vector3 Aim,
    Vector3 FromWorld = default,
    bool IsShot = false,
    object? Fighting = null);

/// <summary>What a blow came to: whether it landed, whether it was the end of them, and both in words.</summary>
internal readonly record struct StrikeTaken(bool Landed, bool Ended, string Words);

/// <summary>
/// The part of someone that says how the player's blow finds them where they are now (#12608), or that it can't. Whether the
/// weapon gets to them is not decided here.
/// </summary>
internal sealed record Strikable(Func<StrikeReach, StrikeTarget?> Find);

/// <summary>Things that are nobody and that the player can strike, as whoever keeps them has them now (#12607).</summary>
internal interface IStrikable
{
    /// <summary>Adds those of the player's space. Whether the weapon gets to them is not decided here.</summary>
    void InReach(in StrikeReach reach, List<StrikeTarget> into);
}

/// <summary>Someone or something the player's blow could find.</summary>
/// <param name="What">Who or what it is: a swing finds the same one once.</param>
/// <param name="Point">Where on it the blow would land.</param>
/// <param name="Feet">The height it stands at, or that of its lowest part when it hangs or climbs.</param>
/// <param name="Take">What the blow does to it.</param>
internal sealed record StrikeTarget(object What, Vector3 Point, float Feet, Func<PlayerBlow, StrikeTaken> Take)
{
    /// <summary>How far its body reaches out from that point.</summary>
    internal float Radius { get; init; }

    /// <summary>It has hold of the player, or is all round them: the blow falls on it before anyone, wherever they look.</summary>
    internal bool Holds { get; init; }

    /// <summary>Whether a blow can miss it. A seal or a wall only stands there.</summary>
    internal bool CanMiss { get; init; } = true;

    /// <summary>Whether a blow that falls on anyone else spares it (#12612): someone who happens to stand by, whom nobody means to hit.</summary>
    internal bool Bystander { get; init; }

    /// <summary>The space it fills, when it stops a blow at anyone behind it.</summary>
    internal StrikeBox? Bars { get; init; }
}

/// <summary>A body that stands upright, as a box: where its feet are, the way it faces (0 north, a quarter turn east), and its width, height and length.</summary>
internal readonly record struct StrikeBox(Vector3 Feet, float Yaw, Vector3 Size)
{
    /// <summary>Where a blow lands on it: where the aim meets it, or else the point of it nearest the eye.</summary>
    internal Vector3 Met(Vector3 eye, Vector3 aim) => Crossed(eye, aim, float.PositiveInfinity) ?? Nearest(eye);

    /// <summary>Where a line from a point first meets the box, if it does within so many metres.</summary>
    internal Vector3? Crossed(Vector3 from, Vector3 way, float metres)
    {
        Vector3 start = Inside(from), along = Vector3.Transform(way, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw));
        Vector3 low = Low, high = High;
        float enters = 0, leaves = metres;
        for (int axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(along[axis]) < 1e-6f)
            {
                if (start[axis] < low[axis] || start[axis] > high[axis]) return null;
                continue;
            }

            float one = (low[axis] - start[axis]) / along[axis], other = (high[axis] - start[axis]) / along[axis];
            enters = MathF.Max(enters, MathF.Min(one, other));
            leaves = MathF.Min(leaves, MathF.Max(one, other));
        }

        return enters <= leaves ? from + (way * enters) : null;
    }

    private Vector3 Nearest(Vector3 point) => Feet + Vector3.Transform(Vector3.Clamp(Inside(point), Low, High), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -Yaw));

    /// <summary>A point as the box has it: from its feet, its length along Z.</summary>
    private Vector3 Inside(Vector3 point) => Vector3.Transform(point - Feet, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw));

    private Vector3 Low => new(-Size.X / 2, 0, -Size.Z / 2);

    private Vector3 High => new(Size.X / 2, Size.Y, Size.Z / 2);
}

/// <summary>
/// Whom the player's blow finds (#12607), as Engine-free rules: one choice among the hunting creatures, the grazing animals
/// and whatever else can be struck. Whoever holds the player comes first. The others are those the weapon reaches, in the
/// arc it is swung or aimed through, with no wall between, nearest first by how far the weapon has to go.
/// </summary>
internal static class StrikeRules
{
    /// <summary>A blade swung at someone reaches only those whose feet are this near the player's in height: the floors of a cave or ruin lie closer than a weapon is long (R10876-2).</summary>
    internal const float FloorBandMetres = 2.4f;

    /// <summary>Someone closer than this is struck unless the player looks well away from them.</summary>
    private const float CloseMetres = 1.25f, CloseAimDot = 0.42f;

    /// <summary>No wall fits between the player and someone closer than this.</summary>
    private const float TouchingMetres = 0.4f;

    /// <summary>Those a weapon finds now, in the order its blow falls on them.</summary>
    /// <param name="aimed">False for a blow at whoever is nearest, whichever way the player looks.</param>
    internal static IReadOnlyList<StrikeTarget> Choose(IReadOnlyList<StrikeTarget> about, in StrikeReach reach, WeaponDefinition weapon, Func<Vector3, Vector3, bool>? wallBetween, bool aimed = true)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(weapon);
        // A shot carries to any height it is aimed at, and the ground stops it.
        bool anyHeight = WeaponCatalog.IsFirearm(weapon.Id);
        List<(StrikeTarget Target, float Gap)> found = [];
        foreach (StrikeTarget target in about)
        {
            if (target.Holds)
            {
                found.Add((target, float.NegativeInfinity));
                continue;
            }

            if (!anyHeight && MathF.Abs(target.Feet - reach.Feet.Y) > FloorBandMetres) continue;
            Vector3 to = target.Point - reach.Eye;
            float distance = to.Length();
            if (distance > weapon.ReachMetres + target.Radius) continue;
            Vector3 way = distance > 1e-4f ? to / distance : reach.Aim;
            if (aimed && Vector3.Dot(reach.Aim, way) < (distance < CloseMetres ? CloseAimDot : weapon.MinAimDot)) continue;
            if (distance > TouchingMetres && wallBetween?.Invoke(reach.Eye, target.Point) == true) continue;
            found.Add(Barred(about, target, reach.Eye, way, distance) ?? (target, distance - target.Radius));
        }

        // Nobody twice: a seal found in the place of two behind it takes the one blow.
        return [.. found.OrderBy(one => one.Gap).Select(one => one.Target).DistinctBy(target => target.What, ReferenceEqualityComparer.Instance)];
    }

    /// <summary>What stands between the player and someone and takes the blow in their place, with how far it is; null when nothing does.</summary>
    private static (StrikeTarget Target, float Gap)? Barred(IReadOnlyList<StrikeTarget> about, StrikeTarget behind, Vector3 eye, Vector3 way, float distance)
    {
        (StrikeTarget Target, float Gap)? first = null;
        foreach (StrikeTarget bar in about)
        {
            if (bar.Bars is not StrikeBox box || bar == behind || box.Crossed(eye, way, distance) is not Vector3 at) continue;
            float gap = Vector3.Distance(eye, at);
            if (first is null || gap < first.Value.Gap) first = (bar, gap);
        }

        return first;
    }
}
