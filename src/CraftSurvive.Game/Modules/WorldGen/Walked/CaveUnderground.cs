using System.Collections.Concurrent;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A planned box under the world (#10889, #11219; every cave since #11220): the box a cave is generated in, where the
/// underground plan put it, and the tendrils the overworld's generator carves from its mouths into it. All of it is a pure
/// function of the plan, so it is the same from every chunk that asks.
/// </summary>
internal sealed class CavePlacement
{
    /// <summary>How many voxels across, up and along the cave's box is (the karst generator's default box, 96 x 64 x 96 m).</summary>
    internal const int BoxChunksX = 6, BoxChunksY = 4, BoxChunksZ = 6;

    internal const int SizeX = BoxChunksX * TerrainConstants.ChunkEdgeLength;
    internal const int SizeY = BoxChunksY * TerrainConstants.ChunkEdgeLength;
    internal const int SizeZ = BoxChunksZ * TerrainConstants.ChunkEdgeLength;

    /// <summary>How high in the cave's box the generator's sinks lie (its grid's top less two and a half cells of two metres).</summary>
    internal const float SinkHeight = SizeY - 5f;

    /// <summary>The tendril's section: wider than tall, its floor a little under the mouth's.</summary>
    internal const float TendrilHalfWidth = 1.9f, TendrilHalfHeight = 1.6f;

    /// <summary>The rock kept over a cave everywhere: its air never comes nearer the overworld's ground than this.</summary>
    internal const int RoofMetres = 6;

    private CavePlacement(PoiSite site, int forwardX, int forwardZ, IReadOnlyList<CaveTendril> tendrils, Vector3 corner, PlannedBox? planned = null,
        TowerBox? tower = null, StructureBox? structure = null)
    {
        Tower = tower;
        Structure = structure;
        Site = site;
        ForwardX = forwardX;
        ForwardZ = forwardZ;
        Tendrils = tendrils;
        Corner = corner;
        Planned = planned;
        // The cave's +x runs along the mouth's facing, its +z a quarter turn from it (a rotation, not a mirror).
        (AcrossX, AcrossZ) = (-forwardZ, forwardX);
        Vector3[] corners = [Corner, ToWorld(new Vector3(SizeX, 0, 0)), ToWorld(new Vector3(0, 0, SizeZ)), ToWorld(new Vector3(SizeX, 0, SizeZ))];
        BoxMinimum = ((long)MathF.Floor(corners.Min(c => c.X)), (long)MathF.Floor(Corner.Y), (long)MathF.Floor(corners.Min(c => c.Z)));
        BoxMaximum = ((long)MathF.Ceiling(corners.Max(c => c.X)) - 1, (long)MathF.Floor(Corner.Y) + SizeY - 1, (long)MathF.Ceiling(corners.Max(c => c.Z)) - 1);
        // A box with no tendril (a planned box inside its system, #11219) has bounds no point lies in.
        TendrilMinimum = tendrils.Count == 0 ? (long.MaxValue / 4, long.MaxValue / 4, long.MaxValue / 4)
            : (tendrils.Min(t => t.Minimum.X), tendrils.Min(t => t.Minimum.Y), tendrils.Min(t => t.Minimum.Z));
        TendrilMaximum = tendrils.Count == 0 ? (long.MinValue / 4, long.MinValue / 4, long.MinValue / 4)
            : (tendrils.Max(t => t.Maximum.X), tendrils.Max(t => t.Maximum.Y), tendrils.Max(t => t.Maximum.Z));
    }

    /// <summary>The tendrils from the surface into this box: one for a landmark cave, one per mouth for a planned box, maybe none.</summary>
    internal IReadOnlyList<CaveTendril> Tendrils { get; }

    /// <summary>The planned system and box this placement holds (#11219), or null for a landmark cave.</summary>
    internal PlannedBox? Planned { get; }

    /// <summary>Whether the box is a planned system's (#11219) rather than a landmark cave mouth's.</summary>
    internal bool IsPlanned => Planned is not null;

    /// <summary>
    /// The buried ancient tower and tier this placement holds (#11254), or null for a cave. A tower's box is not sealed under
    /// the ground (its crown stands open at the summit), and the overworld stands wherever its interior passes through
    /// (<see cref="CaveInterior.PassThrough"/>): outside the tower's own walls.
    /// </summary>
    internal TowerBox? Tower { get; }

    /// <summary>Whether the box is a buried ancient tower's tier (#11254).</summary>
    internal bool IsTower => Tower is not null;

    /// <summary>
    /// The ruin canyon structure and box this placement holds (#11286, #11287), or null. Like a tower's tier, its box is not
    /// sealed under the ground (it opens on a canyon's wall), and the ground stands wherever its interior passes through.
    /// </summary>
    internal StructureBox? Structure { get; }

    /// <summary>Whether the box is a ruin canyon structure's (#11286, #11287).</summary>
    internal bool IsStructure => Structure is not null;

    /// <summary>
    /// Whether the box is built from a plan rather than generated as a cave (a tower's tier or a canyon structure's box): built
    /// each session, unsealed, passing through to the ground outside what it built, and asked for and let go in all three axes.
    /// </summary>
    internal bool IsBuilt => IsTower || IsStructure;

    internal PoiSite Site { get; }

    /// <summary>The mouth's facing into the hill: one of the four cardinals.</summary>
    internal int ForwardX { get; }
    internal int ForwardZ { get; }

    /// <summary>Where the cave's +z runs in the world: a quarter turn from its facing.</summary>
    internal int AcrossX { get; }
    internal int AcrossZ { get; }

    /// <summary>The cave's box's own origin in world metres (a voxel corner): its (0, 0, 0).</summary>
    internal Vector3 Corner { get; }

    /// <summary>The world voxels the box covers, inclusive.</summary>
    internal (long X, long Y, long Z) BoxMinimum { get; }
    internal (long X, long Y, long Z) BoxMaximum { get; }

    /// <summary>The world voxels the tendril can carve, inclusive.</summary>
    internal (long X, long Y, long Z) TendrilMinimum { get; }
    internal (long X, long Y, long Z) TendrilMaximum { get; }

    /// <summary>
    /// Whether a world voxel lies within one of its tendrils' own bounds, widened by a margin across and up and down. A long
    /// passage in pieces (a tower's underway, #11260) runs kilometres on a slant, so its pieces' union bounds hold far more
    /// than the passage: what reads the tendrils' reach reads each piece's.
    /// </summary>
    internal bool InTendrilReach(long x, long y, long z, long across, long upDown)
    {
        foreach (CaveTendril tendril in Tendrils)
        {
            if (x >= tendril.Minimum.X - across && x <= tendril.Maximum.X + across && z >= tendril.Minimum.Z - across && z <= tendril.Maximum.Z + across
                && y >= tendril.Minimum.Y - upDown && y <= tendril.Maximum.Y + upDown)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How far a point lies outside its nearest tendril's own bounds across the ground (0 within), by the larger axis.</summary>
    internal double TendrilOutside(double x, double z)
    {
        static double Outside(double value, long minimum, long maximum) => value < minimum ? minimum - value : value > maximum + 1 ? value - maximum - 1 : 0d;
        double nearest = double.PositiveInfinity;
        foreach (CaveTendril tendril in Tendrils)
        {
            nearest = Math.Min(nearest, Math.Max(Outside(x, tendril.Minimum.X, tendril.Maximum.X), Outside(z, tendril.Minimum.Z, tendril.Maximum.Z)));
        }

        return nearest;
    }

    /// <summary>The (first) tendril's centre line, from outside the mouth to below the way in, in world metres; empty with none.</summary>
    internal IReadOnlyList<Vector3> Path => Tendrils.Count > 0 ? Tendrils[0].Path : [];

    /// <summary>A stable key for the mouth: its site's anchor cell (for a planned box, a key of its system and index).</summary>
    internal (long X, long Z) Key => (Site.CellX, Site.CellZ);

    /// <summary>The cave's quarter turns about +y from its own frame to the world's (0: its +x is the world's +x).</summary>
    internal int QuarterTurns => (ForwardX, ForwardZ) switch
    {
        (1, 0) => 0,
        (0, -1) => 1,
        (-1, 0) => 2,
        _ => 3,
    };

    /// <summary>The cave's turn from its own frame to the world's, as a rotation about +y.</summary>
    internal Quaternion Turn => Quaternion.CreateFromAxisAngle(Vector3.UnitY, QuarterTurns * MathF.PI / 2f);

    /// <summary>A point of the cave's own frame (metres from its box's origin) in world metres.</summary>
    internal Vector3 ToWorld(Vector3 canonical) => new(
        Corner.X + (ForwardX * canonical.X) + (AcrossX * canonical.Z),
        Corner.Y + canonical.Y,
        Corner.Z + (ForwardZ * canonical.X) + (AcrossZ * canonical.Z));

    /// <summary>A world point in the cave's own frame.</summary>
    internal Vector3 ToCanonical(Vector3 world)
    {
        Vector3 relative = world - Corner;
        return new Vector3((relative.X * ForwardX) + (relative.Z * ForwardZ), relative.Y, (relative.X * AcrossX) + (relative.Z * AcrossZ));
    }

    /// <summary>The cave's voxel a world voxel is, when it lies in the box.</summary>
    internal bool InBox(long x, long y, long z, out int i, out int j, out int k)
    {
        i = j = k = 0;
        if (x < BoxMinimum.X || x > BoxMaximum.X || y < BoxMinimum.Y || y > BoxMaximum.Y || z < BoxMinimum.Z || z > BoxMaximum.Z)
        {
            return false;
        }

        Vector3 canonical = ToCanonical(new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
        i = (int)MathF.Floor(canonical.X);
        j = (int)MathF.Floor(canonical.Y);
        k = (int)MathF.Floor(canonical.Z);
        return i >= 0 && i < SizeX && j >= 0 && j < SizeY && k >= 0 && k < SizeZ;
    }

    internal bool BoxTouches(long xMin, long xMax, long zMin, long zMax) =>
        xMax >= BoxMinimum.X && xMin <= BoxMaximum.X && zMax >= BoxMinimum.Z && zMin <= BoxMaximum.Z;

    internal bool TendrilTouches(long xMin, long xMax, long zMin, long zMax) =>
        xMax >= TendrilMinimum.X && xMin <= TendrilMaximum.X && zMax >= TendrilMinimum.Z && zMin <= TendrilMaximum.Z;

    internal bool ChunkTouchesBox(TerrainChunkAddress chunk)
    {
        long edge = TerrainConstants.ChunkEdgeLength;
        long x0 = chunk.X * edge, y0 = chunk.Y * edge, z0 = chunk.Z * edge;
        return x0 + edge - 1 >= BoxMinimum.X && x0 <= BoxMaximum.X
            && y0 + edge - 1 >= BoxMinimum.Y && y0 <= BoxMaximum.Y
            && z0 + edge - 1 >= BoxMinimum.Z && z0 <= BoxMaximum.Z;
    }

    internal bool ChunkTouchesTendril(TerrainChunkAddress chunk)
    {
        long edge = TerrainConstants.ChunkEdgeLength;
        long x0 = chunk.X * edge, y0 = chunk.Y * edge, z0 = chunk.Z * edge;
        return x0 + edge - 1 >= TendrilMinimum.X && x0 <= TendrilMaximum.X
            && y0 + edge - 1 >= TendrilMinimum.Y && y0 <= TendrilMaximum.Y
            && z0 + edge - 1 >= TendrilMinimum.Z && z0 <= TendrilMaximum.Z;
    }

    /// <summary>
    /// How far inside a tendril a world point is, in metres (positive inside, empty; negative in the rock round it); the most
    /// open of the box's tendrils.
    /// </summary>
    internal float TendrilOpen(Vector3 point)
    {
        float open = float.NegativeInfinity;
        foreach (CaveTendril tendril in Tendrils)
        {
            open = MathF.Max(open, tendril.Open(point));
        }

        return open;
    }

    /// <summary>How far outside its cliff mouths' lips a world point is (#11386): negative in a lip's rock, positive infinity with none.</summary>
    internal float LipOpen(Vector3 point)
    {
        float open = float.PositiveInfinity;
        foreach (CaveTendril tendril in Tendrils)
        {
            open = MathF.Min(open, tendril.LipOpen(point));
        }

        return open;
    }

    /// <summary>How far under the tendril's centre line its level floor lies: about 2.8 m of floor across, 2.7 m of headroom.</summary>
    internal const float TendrilFloorBelowCentre = 1.1f;

    /// <summary>A 64-bit finaliser (splitmix's): a well-spread salt from a seed.</summary>
    internal static ulong Mix(ulong value)
    {
        value ^= value >> 33;
        value *= 0xFF51_AFD7_ED55_8CCDUL;
        value ^= value >> 33;
        value *= 0xC4CE_B9FE_1A85_EC53UL;
        return value ^ (value >> 33);
    }

    /// <summary>
    /// A planned system's box as a placement (#11219): axis-aligned (its own frame the world's), its corner the plan's origin,
    /// with a tendril for each of its mouths that has one. The site stands for the box: its anchor cell is the box's key, its
    /// place the box's centre on the ground.
    /// </summary>
    internal static CavePlacement ForPlanned(PlannedBox planned, IReadOnlyList<CaveTendril> tendrils)
    {
        UndergroundBox box = planned.Box;
        PoiSite site = new(planned.KeyX, planned.KeyZ, PoiKind.CaveMouth, (long)Math.Floor(box.OriginX + (SizeX * 0.5)), (long)Math.Floor(box.OriginZ + (SizeZ * 0.5)),
            (long)Math.Floor(box.GroundElevation), 0, 0, 0);
        return new CavePlacement(site, 1, 0, tendrils, new Vector3((float)box.OriginX, (float)box.OriginY, (float)box.OriginZ), planned);
    }

    /// <summary>
    /// A buried ancient tower's tier as a placement (#11254): axis-aligned, its corner the column's corner at the tier's floor,
    /// with no tendril. The site stands for the tier: its key is the tower's and the tier's, its place the column's middle.
    /// </summary>
    /// <param name="tendrils">Passages the placement carries (an underway's, #11260); none for a tier.</param>
    internal static CavePlacement ForTower(TowerInterior tower, TowerTier tier, IReadOnlyList<CaveTendril>? tendrils = null)
    {
        TowerBox box = new(tower, tier);
        PoiSite site = new(box.KeyX, box.KeyZ, PoiKind.CaveMouth, (long)Math.Floor(tower.CentreX), (long)Math.Floor(tower.CentreZ), (long)Math.Floor(tower.SummitY), 0, 0, 0);
        return new CavePlacement(site, 1, 0, tendrils ?? [], new Vector3((float)tower.OriginX, (float)tier.OriginY, (float)tower.OriginZ), tower: box);
    }
    /// <summary>
    /// A placement that only carries passages no box holds (a deep drain's stretch, #11290): its box stands far below the world,
    /// so no point is ever in it and it is never asked for; its key is the caller's, apart from every other placement's.
    /// </summary>
    internal static CavePlacement ForCarrier(long keyX, long keyZ, double x, double z, IReadOnlyList<CaveTendril> tendrils)
    {
        PoiSite site = new(keyX, keyZ, PoiKind.CaveMouth, (long)Math.Floor(x), (long)Math.Floor(z), (long)CarrierY, 0, 0, 0);
        return new CavePlacement(site, 1, 0, tendrils, new Vector3((float)Math.Floor(x), CarrierY, (float)Math.Floor(z)));
    }

    /// <summary>A carrier's box stands this far below the world.</summary>
    private const float CarrierY = -1_000_000f;

    /// <summary>
    /// A ruin canyon structure's box as a placement (#11286, #11287): its +x the structure's frame's (into the canyon's wall), its
    /// corner the box plan's, with the tendrils that open it on the wall where the box is admitted or not.
    /// </summary>
    internal static CavePlacement ForStructure(CanyonStructure structure, StructureBoxPlan box, IReadOnlyList<CaveTendril>? tendrils = null)
    {
        StructureBox key = new(structure, box);
        Vector3 corner = structure.Corner(box);
        Vector3 middle = structure.Site.ToWorld(box.OffsetIn + (SizeX * 0.5), box.BaseY, box.OffsetAcross + (SizeZ * 0.5));
        PoiSite site = new(key.KeyX, key.KeyZ, PoiKind.CaveMouth, (long)Math.Floor(middle.X), (long)Math.Floor(middle.Z), structure.Site.FootY, 0, 0, 0);
        return new CavePlacement(site, structure.Site.InX, structure.Site.InZ, tendrils ?? [], corner, structure: key);
    }
}

/// <summary>A ruin canyon structure's box at runtime (#11286, #11287): the structure, the box, and the key its placement goes by.</summary>
internal sealed record StructureBox(CanyonStructure Structure, StructureBoxPlan Box)
{
    /// <summary>A placement key no landmark cell, planned system or tower reaches.</summary>
    internal long KeyX => StructureKeyBase + Structure.Index;
    internal long KeyZ => Box.Index;

    private const long StructureKeyBase = 4L << 44;
}

/// <summary>A buried ancient tower's tier at runtime (#11254): the tower, the tier, and the key its placement goes by.</summary>
internal sealed record TowerBox(TowerInterior Tower, TowerTier Tier)
{
    /// <summary>A placement key no landmark cell or planned system reaches.</summary>
    internal long KeyX => TowerKeyBase + Tower.Crown.Index;
    internal long KeyZ => Tier.Index;

    private const long TowerKeyBase = 3L << 44;
}

/// <summary>
/// A tendril from the surface down to a cave (#10889; #11219 lifts it out of its placement, so a planned box can hold one per
/// mouth, or none): its centre line, a level-floored section wider than tall, and a wall wandering by a smooth noise.
/// </summary>
internal sealed class CaveTendril
{
    private readonly Vector3[] path;
    private readonly int forwardX, forwardZ;
    private readonly ulong salt;
    private readonly float halfWidth, halfHeight, floorBelow;

    /// <param name="path">The centre line, a <see cref="CavePlacement"/>'s tendril step apart.</param>
    /// <param name="forwardX">The run's horizontal heading (a cardinal), or 0, 0 for a shaft, whose every segment is searched.</param>
    /// <param name="salt">The wall noise's salt.</param>
    /// <param name="scale">How many times a tendril's section it is: a monumental entrance's opening (#11249) is far larger.</param>
    /// <param name="lip">
    /// For a mouth in a cliff (#11386), the mouth's ground point: a lip of rock juts from the wall under its opening, level with
    /// its floor, so a body stands outside it and walks in (the wall falls away under a cliff mouth). Null for none.
    /// </param>
    internal CaveTendril(Vector3[] path, int forwardX, int forwardZ, ulong salt, float scale = 1f, Vector3? lip = null)
    {
        this.path = path;
        this.forwardX = forwardX;
        this.forwardZ = forwardZ;
        this.salt = salt;
        halfWidth = CavePlacement.TendrilHalfWidth * scale;
        halfHeight = CavePlacement.TendrilHalfHeight * scale;
        floorBelow = CavePlacement.TendrilFloorBelowCentre * scale;
        float reachX = halfWidth + 1f, reachY = halfHeight + 1f;
        Minimum = ((long)MathF.Floor(path.Min(p => p.X) - reachX), (long)MathF.Floor(path.Min(p => p.Y) - reachY), (long)MathF.Floor(path.Min(p => p.Z) - reachX));
        Maximum = ((long)MathF.Ceiling(path.Max(p => p.X) + reachX), (long)MathF.Ceiling(path.Max(p => p.Y) + reachY), (long)MathF.Ceiling(path.Max(p => p.Z) + reachX));
        if (lip is Vector3 mouth)
        {
            // Out along the mouth's outward heading (the run's reverse), from a little inside the wall to the lip's front.
            lipMouth = mouth with { Y = path[0].Y - floorBelow };
            hasLip = true;
            Vector3 outward = new(-forwardX, 0f, -forwardZ), across = new(-forwardZ, 0f, forwardX);
            Vector3[] corners = [.. new[] { -LipBehind, LipMetres + LipReach }.SelectMany(o => new[] { -1f, 1f }.Select(a =>
                lipMouth + (outward * o) + (across * a * (LipHalfWidth + LipReach))))];
            float low = lipMouth.Y - LipUnder(-LipBehind) - LipReach, high = lipMouth.Y + LipReach;
            Minimum = (Math.Min(Minimum.X, (long)MathF.Floor(corners.Min(c => c.X))), Math.Min(Minimum.Y, (long)MathF.Floor(low)), Math.Min(Minimum.Z, (long)MathF.Floor(corners.Min(c => c.Z))));
            Maximum = (Math.Max(Maximum.X, (long)MathF.Ceiling(corners.Max(c => c.X))), Math.Max(Maximum.Y, (long)MathF.Ceiling(high)), Math.Max(Maximum.Z, (long)MathF.Ceiling(corners.Max(c => c.Z))));
        }
    }

    private readonly Vector3 lipMouth;
    private readonly bool hasLip;

    /// <summary>
    /// A cliff mouth's lip (#11386): it juts this far out from the mouth, this wide either side of its middle, and reaches
    /// this far back into the wall; its rock is this thick at its front and thickens toward the wall by this much a metre, a
    /// wedge set into the cliff. Its rock's field is worked out this far past it.
    /// </summary>
    internal const float LipMetres = 4f, LipHalfWidth = 2.5f, LipBehind = 2f, LipFront = 1.5f, LipThickening = 1.2f, LipReach = 2f;

    private static float LipUnder(float outward) => LipFront + ((LipMetres - outward) * LipThickening);

    /// <summary>Where a body stands on a cliff mouth's lip, facing in (#11386): its feet, a metre short of its front; null with no lip.</summary>
    internal Vector3? LipStand => hasLip ? lipMouth + (new Vector3(-forwardX, 0f, -forwardZ) * (LipMetres - 1f)) : null;

    /// <summary>
    /// How far outside a cliff mouth's lip a world point is, in metres (positive in the open, negative in its rock); positive
    /// infinity with no lip. A box's distance, as a chunk's densities want it near the surface.
    /// </summary>
    internal float LipOpen(Vector3 point)
    {
        if (!hasLip) return float.PositiveInfinity;
        Vector3 d = point - lipMouth;
        float outward = (d.X * -forwardX) + (d.Z * -forwardZ), across = MathF.Abs((d.X * -forwardZ) + (d.Z * forwardX));
        return MathF.Max(MathF.Max(MathF.Max(d.Y, outward - LipMetres), MathF.Max(-LipBehind - outward, across - LipHalfWidth)),
            -LipUnder(outward) - d.Y);
    }

    internal IReadOnlyList<Vector3> Path => path;

    /// <summary>How far below its centre line the tendril's level floor lies, metres.</summary>
    internal float FloorBelow => floorBelow;

    /// <summary>
    /// How far from its centre line the tendril is open whatever its wall's wander, metres (#11332 R11332-3): above its level
    /// floor, and inside its wall less the wall's roughness. Within it the overworld's chunks hold the tendril's air through the seal.
    /// </summary>
    internal float InnerRadius => MathF.Min(floorBelow, halfHeight - Roughness);

    internal (long X, long Y, long Z) Minimum { get; }
    internal (long X, long Y, long Z) Maximum { get; }

    /// <summary>
    /// How far inside the tendril a world point is, in metres (positive inside, empty; negative in the rock round it): its
    /// section's half-height less its distance from the centre line, the section squashed to a circle.
    /// </summary>
    internal float Open(Vector3 point)
    {
        if (point.X < Minimum.X || point.X > Maximum.X + 1 || point.Y < Minimum.Y || point.Y > Maximum.Y + 1
            || point.Z < Minimum.Z || point.Z > Maximum.Z + 1)
        {
            return float.NegativeInfinity;
        }

        float squash = halfHeight / halfWidth;
        Vector3 scale = new(squash, 1f, squash);
        float nearest = float.PositiveInfinity;
        Vector3 p = point * scale;
        // A run goes straight along its heading a step apart, so only the segments near the point's own distance along it can
        // be nearest (the bend aside is far smaller than a tendril's reach along). A shaft's segments are all searched.
        int first = 0, last = path.Length - 2;
        if (forwardX != 0 || forwardZ != 0)
        {
            float along = ((point.X - path[0].X) * forwardX) + ((point.Z - path[0].Z) * forwardZ);
            first = Math.Clamp((int)MathF.Floor(along / Step) - 2, 0, path.Length - 2);
            last = Math.Clamp((int)MathF.Floor(along / Step) + 2, 0, path.Length - 2);
        }

        float centreY = point.Y;
        for (int s = first; s <= last; s++)
        {
            Vector3 a = path[s] * scale, b = path[s + 1] * scale;
            Vector3 ab = b - a;
            float t = Math.Clamp(Vector3.Dot(p - a, ab) / Math.Max(1e-6f, ab.LengthSquared()), 0f, 1f);
            Vector3 on = a + (ab * t);
            float d = Vector3.DistanceSquared(p, on);
            if (d < nearest)
            {
                nearest = d;
                centreY = on.Y;
            }
        }

        // The wall is rock, not a bore: its distance wanders by a smooth noise a few metres across, worked out only near the
        // wall (deeper in the rock the distance is all a chunk needs, and the noise is most of a tendril chunk's cost). The
        // floor stays smooth, so the slope can be walked up as well as down (R10889-1): a lip in it is climbed only by a jump.
        float open = halfHeight - MathF.Sqrt(nearest);
        if (open < -(Roughness + NoiseMargin))
        {
            return open;
        }

        float floorward = Math.Clamp((centreY - point.Y) / halfHeight, 0f, 1f);
        float walls = open + (Roughness * (1f - floorward) * Noise(point * RoughnessFrequency));
        // A level floor across the section, following the slope: a round section's lower curve is too steep to stand on
        // where the walk climbs the inside of a bend (the controller's steep-slope solver gives up there, R10889-1).
        return MathF.Min(walls, point.Y - (centreY - floorBelow));
    }

    /// <summary>How far apart a run's path points are, in metres (the placement's tendril step).</summary>
    private const float Step = 2f;

    /// <summary>How far the tendril's wall wanders in and out, in metres, and how often (per metre).</summary>
    private const float Roughness = 0.45f, RoughnessFrequency = 0.3f;

    /// <summary>Past this far into the rock beyond the wall's wander, the noise cannot bring the wall nearer than the chunk cares.</summary>
    private const float NoiseMargin = 2f;

    /// <summary>A smooth value noise in -1..1, a pure function of the point and the tendril's salt.</summary>
    private float Noise(Vector3 p)
    {
        int x0 = (int)MathF.Floor(p.X), y0 = (int)MathF.Floor(p.Y), z0 = (int)MathF.Floor(p.Z);
        float fx = p.X - x0, fy = p.Y - y0, fz = p.Z - z0;
        fx = fx * fx * (3f - (2f * fx));
        fy = fy * fy * (3f - (2f * fy));
        fz = fz * fz * (3f - (2f * fz));
        ulong s = salt;
        float Corner(int dx, int dy, int dz) =>
            (CavePlacement.Mix(s ^ ((ulong)(x0 + dx) * 0x27D4_EB2F_1656_67C5UL) ^ ((ulong)(y0 + dy) * 0x1656_67B1_9E37_79F9UL) ^ ((ulong)(z0 + dz) * 0xC2B2_AE3D_27D4_EB4FUL)) & 0xFFFF) / 32767.5f - 1f;
        float Lerp(float a, float b, float t) => a + ((b - a) * t);
        float x00 = Lerp(Corner(0, 0, 0), Corner(1, 0, 0), fx), x10 = Lerp(Corner(0, 1, 0), Corner(1, 1, 0), fx);
        float x01 = Lerp(Corner(0, 0, 1), Corner(1, 0, 1), fx), x11 = Lerp(Corner(0, 1, 1), Corner(1, 1, 1), fx);
        return Lerp(Lerp(x00, x10, fy), Lerp(x01, x11, fy), fz);
    }
}

/// <summary>A planned system's box at runtime (#11219): the system, the box, and the key its placement goes by.</summary>
internal sealed record PlannedBox(UndergroundSystem System, UndergroundBox Box)
{
    /// <summary>A placement key no landmark cell reaches (they lie within a few thousand cells of the origin).</summary>
    internal long KeyX => PlannedKeyBase + (long)(System.Seed & 0xFFFF_FFFFUL);
    internal long KeyZ => Box.Index;

    private const long PlannedKeyBase = 1L << 40;
}

/// <summary>
/// The caves under the overworld (#10889, Patch 2026-11-18: caves share the terrain's systems): every cave mouth's
/// tendril, carved by the generator, and the caves generated so far, read into the overworld's own chunks where their
/// boxes lie. A cave not generated yet is rock; once admitted its chunks are generated again with it. The caves'
/// dimensions are cheated, not fitted: a box lies wherever its tendril's end puts it, and its air is sealed
/// <see cref="CavePlacement.RoofMetres"/> under the overworld's ground wherever the two would meet.
/// </summary>
internal sealed class CaveUnderground
{
    private readonly Func<PlannedUnderground> plan;
    private readonly SharedCache<(long X, long Z), CavePlacement[]> nearChunk = new(NearChunkCacheLimit);
    private const int NearChunkCacheLimit = 16_384;

    // The caves admitted so far, swapped whole so a reader on any thread sees one consistent set.
    private volatile IReadOnlyDictionary<(long X, long Z), CaveInterior> admitted = new Dictionary<(long X, long Z), CaveInterior>();

    /// <param name="plan">The world's underground plan (#11220), asked for only when a cave is first looked for.</param>
    internal CaveUnderground(Func<PlannedUnderground> plan)
    {
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    /// <summary>The underground plan the caves come from.</summary>
    internal PlannedUnderground Plan => plan();

    /// <summary>How many caves are read into the chunks now.</summary>
    internal int AdmittedCount => admitted.Count;

    /// <summary>Bumped whenever a cave is admitted or let go, so what was generated without it is generated again.</summary>
    internal long Revision { get; private set; }

    /// <summary>The box a cave mouth opens into (#11220: the plan mouth the site stands for), or null for any other site.</summary>
    internal CavePlacement? For(PoiSite site) =>
        site.Kind == PoiKind.CaveMouth && Plan.MouthOf(site) is PlannedUnderground.Mouth mouth ? Plan.BoxOf(mouth) : null;

    /// <summary>The ways underground whose tendril or box reaches into a region of columns.</summary>
    internal IReadOnlyList<CavePlacement> Near(long xMin, long xMax, long zMin, long zMax) => Plan.BoxesNear(xMin, xMax, zMin, zMax);

    /// <summary>The ways underground reaching into one chunk column, kept.</summary>
    internal CavePlacement[] NearChunkColumn(long chunkX, long chunkZ)
    {
        if (nearChunk.TryGetValue((chunkX, chunkZ), out CavePlacement[]? known))
        {
            return known;
        }

        long edge = TerrainConstants.ChunkEdgeLength;
        CavePlacement[] found = [.. Near(chunkX * edge, (chunkX * edge) + edge - 1, chunkZ * edge, (chunkZ * edge) + edge - 1)];
        nearChunk.Set((chunkX, chunkZ), found);
        return found;
    }

    /// <summary>
    /// Whether any cave's tendril or box overlaps <paramref name="chunk"/> in 3D (admitted or not): used to
    /// drop stale worker chunks when <see cref="Revision"/> changes due to cave admission or release.
    /// </summary>
    internal bool Touches(TerrainChunkAddress chunk)
    {
        foreach (CavePlacement cave in NearChunkColumn(chunk.X, chunk.Z))
        {
            if (cave.ChunkTouchesBox(chunk) || cave.ChunkTouchesTendril(chunk))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="cave"/> currently alters voxels or densities inside <paramref name="chunk"/> (#11187):
    /// true for chunks overlapped in 3D by its tendril, or by its box once admitted. Un-admitted boxes leave
    /// overworld chunks untouched and safely cacheable.
    /// </summary>
    internal bool AffectsChunk(CavePlacement cave, TerrainChunkAddress chunk) =>
        cave.ChunkTouchesTendril(chunk) || (admitted.ContainsKey(cave.Key) && cave.ChunkTouchesBox(chunk));

    /// <summary>
    /// Whether any tendril or currently-admitted cave box affects <paramref name="chunk"/> (#11187):
    /// chunks outside tendrils and admitted boxes hold pure overworld terrain and may use the disk chunk cache.
    /// </summary>
    internal bool AffectsChunk(TerrainChunkAddress chunk)
    {
        IReadOnlyDictionary<(long X, long Z), CaveInterior> caves = admitted;
        foreach (CavePlacement cave in NearChunkColumn(chunk.X, chunk.Z))
        {
            if (cave.ChunkTouchesTendril(chunk) || (caves.ContainsKey(cave.Key) && cave.ChunkTouchesBox(chunk)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The cave generated for a way underground, if admitted.</summary>
    internal CaveInterior? Interior(CavePlacement cave) => admitted.TryGetValue(cave.Key, out CaveInterior? interior) ? interior : null;

    /// <summary>Reads a generated cave into the chunks from now on.</summary>
    internal void Admit(CavePlacement cave, CaveInterior interior)
    {
        if (interior.SizeX != CavePlacement.SizeX || interior.SizeY != CavePlacement.SizeY || interior.SizeZ != CavePlacement.SizeZ)
        {
            throw new ArgumentException("A cave's interior must fill its placement's box.", nameof(interior));
        }

        Dictionary<(long X, long Z), CaveInterior> next = new(admitted) { [cave.Key] = interior };
        admitted = next;
        Revision++;
    }

    /// <summary>Lets a cave go: its box is rock again.</summary>
    internal void Release(CavePlacement cave)
    {
        if (!admitted.ContainsKey(cave.Key))
        {
            return;
        }

        Dictionary<(long X, long Z), CaveInterior> next = new(admitted);
        next.Remove(cave.Key);
        admitted = next;
        Revision++;
    }

    /// <summary>
    /// What lies underground at a voxel, given what the overworld's generator put there: a tendril's air, a cave's voxel
    /// under its seal, or nothing (null) where neither reaches. The density is a magnitude in voxel units; the material's
    /// solidity gives its sign.
    /// </summary>
    internal (ushort Material, float Magnitude)? At(VoxelAddress voxel, long surface, double height, ushort generated) =>
        At(voxel, surface, height, generated, NearChunkColumn(GridMath.FloorDivide(voxel.X, TerrainConstants.ChunkEdgeLength), GridMath.FloorDivide(voxel.Z, TerrainConstants.ChunkEdgeLength)));

    /// <summary>Underground lookup against a pre-gathered set of chunk-overlapping caves (#11179).</summary>
    internal (ushort Material, float Magnitude)? At(VoxelAddress voxel, long surface, double height, ushort generated, CavePlacement[] near)
    {
        if (near.Length == 0 || generated == (ushort)BlockId.Bedrock)
        {
            return null;
        }

        Vector3 centre = new(voxel.X + 0.5f, voxel.Y + 0.5f, voxel.Z + 0.5f);
        float open = float.NegativeInfinity, lips = float.PositiveInfinity;
        bool reached = false;
        ushort material = generated;
        // The overworld's own open distance (positive in air over the ground), and its rock below.
        float ground = (float)(centre.Y - (height + 1d));
        float distance = generated == TerrainConstants.EmptyMaterial ? Math.Max(ground, 0.5f) : Math.Min(ground, -0.5f);
        IReadOnlyDictionary<(long X, long Z), CaveInterior> caves = admitted;
        foreach (CavePlacement cave in near)
        {
            // A cave's voxel, under the seal that keeps its air off the overworld's ground (a tower's has none, #11254).
            long seal = surface - CavePlacement.RoofMetres;
            if ((voxel.Y < seal || cave.IsBuilt) && caves.TryGetValue(cave.Key, out CaveInterior? interior) && cave.InBox(voxel.X, voxel.Y, voxel.Z, out int i, out int j, out int k)
                && interior.Materials[interior.Index(i, j, k)] != CaveInterior.PassThrough)
            {
                int index = interior.Index(i, j, k);
                ushort inside = interior.Materials[index];
                float magnitude = Math.Max(interior.Densities[index], MinimumMagnitude);
                float sealed_ = cave.IsBuilt ? float.PositiveInfinity : seal - centre.Y;
                if (inside == TerrainConstants.EmptyMaterial && sealed_ < magnitude)
                {
                    // Air near the seal closes into rock there: its open distance never reaches past the seal.
                    if (sealed_ <= 0f)
                    {
                        inside = (ushort)BlockId.CaveLimestone;
                        magnitude = Math.Max(-sealed_, MinimumMagnitude);
                    }
                    else
                    {
                        magnitude = sealed_;
                    }
                }

                material = inside;
                distance = inside == TerrainConstants.EmptyMaterial ? magnitude : -magnitude;
                reached = true;
            }

            float tendril = cave.TendrilOpen(centre);
            if (tendril > -2f)
            {
                open = MathF.Max(open, tendril);
                reached = true;
            }

            float lip = cave.LipOpen(centre);
            if (lip < CaveTendril.LipReach)
            {
                lips = MathF.Min(lips, lip);
                reached = true;
            }
        }

        if (!reached)
        {
            return null;
        }

        // The tendrils' air joins whatever else is open; in their rock the nearer surface wins. A cliff mouth's lip is rock
        // over all of it (#11386).
        float combined = MathF.Min(MathF.Max(distance, open), lips);
        if (combined > 0f)
        {
            return (TerrainConstants.EmptyMaterial, Math.Max(combined, MinimumMagnitude));
        }

        // Rock round a tendril or sealed cave roof is stone so empty voxels inside rock stay solid (#11187: bedrock sits below every cave).
        if (material == TerrainConstants.EmptyMaterial)
        {
            material = TerrainConstants.StoneMaterial;
        }
        // A tendril's carved faces are the cave's own rock where it runs through the ground's soil (#11388): a spring's grotto
        // or a mouth cut into a meadow's slope shows rock inside, as a collapse's wall does, not the meadow's turf and earth.
        else if (open > -TendrilRockMetres && IsSoil(material))
        {
            material = (ushort)BlockId.CaveLimestone;
        }

        return (material, Math.Max(-combined, MinimumMagnitude));
    }

    private const float MinimumMagnitude = 0.001f;

    /// <summary>A tendril's rock this near its air is its carved face (#11388).</summary>
    private const float TendrilRockMetres = 1.5f;

    /// <summary>The ground's soil and turf, which a tendril's carved faces never show (#11388).</summary>
    private static bool IsSoil(ushort material) =>
        (BlockId)material is BlockId.Grass or BlockId.DryGrass or BlockId.Dirt or BlockId.BurntGround or BlockId.SproutingGround or BlockId.Snow;

    private static bool AnyTower(CavePlacement[] near)
    {
        foreach (CavePlacement cave in near)
        {
            if (cave.IsBuilt) return true;
        }

        return false;
    }

    /// <summary>
    /// A cave's own voxel where an admitted box holds it under its seal and no tendril reaches it: answered before the
    /// overworld's generator is asked anything, which a cave's chunk would only throw away. False elsewhere.
    /// </summary>
    internal bool InCave(VoxelAddress voxel, long surface, out ushort material, out float magnitude)
    {
        if (admitted.Count == 0)
        {
            material = TerrainConstants.EmptyMaterial;
            magnitude = 0f;
            return false;
        }

        return InCave(voxel, surface, NearChunkColumn(GridMath.FloorDivide(voxel.X, TerrainConstants.ChunkEdgeLength), GridMath.FloorDivide(voxel.Z, TerrainConstants.ChunkEdgeLength)), out material, out magnitude);
    }

    /// <summary>Admitted-cave lookup against a pre-gathered set of chunk-overlapping caves (#11179).</summary>
    internal bool InCave(VoxelAddress voxel, long surface, CavePlacement[] near, out ushort material, out float magnitude)
    {
        material = TerrainConstants.EmptyMaterial;
        magnitude = 0f;
        IReadOnlyDictionary<(long X, long Z), CaveInterior> caves = admitted;
        if (caves.Count == 0 || near.Length == 0)
        {
            return false;
        }

        long seal = surface - CavePlacement.RoofMetres;
        bool underSeal = voxel.Y < seal;
        if (!underSeal && !AnyTower(near))
        {
            return false;
        }

        CaveInterior? holding = null;
        int index = 0;
        bool tower = false;
        foreach (CavePlacement cave in near)
        {
            if (voxel.X >= cave.TendrilMinimum.X - 2 && voxel.X <= cave.TendrilMaximum.X + 2 && voxel.Y >= cave.TendrilMinimum.Y - 2
                && voxel.Y <= cave.TendrilMaximum.Y + 2 && voxel.Z >= cave.TendrilMinimum.Z - 2 && voxel.Z <= cave.TendrilMaximum.Z + 2)
            {
                return false;
            }

            // A tower's box holds its voxel above the seal too, and leaves the overworld where its interior passes through (#11254).
            if (holding is null && (underSeal || cave.IsBuilt) && caves.TryGetValue(cave.Key, out CaveInterior? interior)
                && cave.InBox(voxel.X, voxel.Y, voxel.Z, out int i, out int j, out int k) && interior.Materials[interior.Index(i, j, k)] != CaveInterior.PassThrough)
            {
                holding = interior;
                index = interior.Index(i, j, k);
                tower = cave.IsBuilt;
            }
        }

        if (holding is null)
        {
            return false;
        }

        material = holding.Materials[index];
        magnitude = Math.Max(holding.Densities[index], MinimumMagnitude);
        float sealed_ = tower ? float.PositiveInfinity : seal - (voxel.Y + 0.5f);
        if (material == TerrainConstants.EmptyMaterial && sealed_ < magnitude)
        {
            if (sealed_ <= 0f)
            {
                material = (ushort)BlockId.CaveLimestone;
                magnitude = Math.Max(-sealed_, MinimumMagnitude);
            }
            else
            {
                magnitude = sealed_;
            }
        }

        return true;
    }

}
