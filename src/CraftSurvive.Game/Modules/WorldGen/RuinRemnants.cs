using System.Numerics;
using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>A group of place kit pieces that is not a landmark site (#11248): its id, where it stands, and its pieces.</summary>
internal sealed record PlaceGroup(string Id, double X, double Z, IReadOnlyList<PlacedPart> Parts);

/// <summary>
/// A buried city's exposed remnants (#11248, review R11248-1): the city the ruin canyons cut open, shown in their walls and
/// on their floors with the place kit. Along each ruin canyon, every <see cref="Spacing"/> or so on one side or the other:
/// a stretch of curved wall standing on the old ground's masonry band with the fill behind it, as a building cut open, and a
/// rib leaning out of the fill over the canyon; below it on the floor, fallen masonry (cairns of rubble, sometimes a fallen
/// stele). The pit is ringed by them. A pure function of the drainage's ruin canyons, so every caller gets the same pieces.
/// </summary>
internal static class RuinRemnants
{
    /// <summary>A remnant group stands about this far along a ruin canyon from the last, give or take <see cref="SpacingJitter"/>.</summary>
    internal const double Spacing = 70, SpacingJitter = 25;
    /// <summary>This share of the spots along a canyon hold no remnant, so they come irregularly.</summary>
    internal const double Gaps = 0.3;
    /// <summary>A wall piece stands this far into the fill past the masonry band's foot; a rib's foot this far.</summary>
    internal const double WallSetBack = 1.5, RibSetBack = 6;
    /// <summary>A rib leans out this far over the canyon and rises this high (metres).</summary>
    internal const double RibReach = 6, RibRise = 12;
    /// <summary>
    /// The wall piece's scale across, and its height scale drawn between these: twice a landmark ruin's, so a building cut
    /// open reads at a canyon wall's scale (6 to 9 m), in the Ancients' overscaled proportions.
    /// </summary>
    internal const float WallScale = 2;
    internal const double WallScaleLow = 1.8, WallScaleHigh = 2.8;
    /// <summary>Rubble lies this far in from the floor's edge (on a river's canyon, outside its banks), one to this many cairns.</summary>
    internal const double RubbleInset = 3, RubbleSpread = 4;
    internal const int MostRubble = 3;
    internal const double RubbleScaleLow = 1.2, RubbleScaleHigh = 2.4;
    /// <summary>This share of groups also has a fallen stele lying on the floor, along the canyon.</summary>
    internal const double FallenShare = 0.35;
    internal const float FallenScale = 1f;
    /// <summary>The pit is ringed by this many groups.</summary>
    internal const int PitGroups = 8;
    /// <summary>A canyon shorter than this is a pit (two points a couple of metres apart).</summary>
    private const double PitLength = 10;
    /// <summary>A remnant stands only where its canyon's band is the one the ground shows there, within this much.</summary>
    private const double BandMatch = 3;
    private const double IndexCell = 256;
    private const ulong RemnantSalt = 0x7E3A_51C9_02B8_DD47UL, RemnantDrawSalt = 0x1F6B_C02E_3A94_7D5BUL;
    /// <summary>A group draws at most this many numbers; a pit's spots are numbered from <see cref="PitSpotBase"/>.</summary>
    private const int DrawsPerGroup = 64, PitSpotBase = 1_000_000;

    private static readonly ConditionalWeakTable<MapDrainage, Remnants> Built = [];

    /// <summary>The remnant groups standing in a square about a point (its half side <paramref name="reach"/>).</summary>
    internal static IEnumerable<PlaceGroup> Near(MapDrainage drainage, ulong seed, double x, double z, double reach)
    {
        Remnants remnants = Built.GetValue(drainage, d => new Remnants(Build(d, seed)));
        for (long cz = Cell(z - reach); cz <= Cell(z + reach); cz++)
        for (long cx = Cell(x - reach); cx <= Cell(x + reach); cx++)
            if (remnants.Index.TryGetValue((cx, cz), out List<PlaceGroup>? groups))
                foreach (PlaceGroup group in groups)
                    if (Math.Abs(group.X - x) <= reach && Math.Abs(group.Z - z) <= reach) yield return group;
    }

    /// <summary>Every remnant group of a drainage's ruin canyons.</summary>
    internal static IReadOnlyList<PlaceGroup> All(MapDrainage drainage, ulong seed) => Built.GetValue(drainage, d => new Remnants(Build(d, seed))).Groups;

    private sealed class Remnants
    {
        internal Remnants(IReadOnlyList<PlaceGroup> groups)
        {
            Groups = groups;
            foreach (PlaceGroup group in groups)
            {
                (long, long) key = (Cell(group.X), Cell(group.Z));
                if (!Index.TryGetValue(key, out List<PlaceGroup>? list)) Index[key] = list = [];
                list.Add(group);
            }
        }

        internal IReadOnlyList<PlaceGroup> Groups { get; }
        internal Dictionary<(long, long), List<PlaceGroup>> Index { get; } = [];
    }

    private static IReadOnlyList<PlaceGroup> Build(MapDrainage drainage, ulong seed)
    {
        seed ^= RemnantSalt;
        List<PlaceGroup> groups = [];
        IReadOnlyList<PlacedCanyon> ruins = drainage.PlacedRuinCanyons;
        for (int c = 0; c < ruins.Count; c++)
        {
            CanyonPoint[] points = ruins[c].Canyon.Points;
            bool wet = ruins[c].Canyon.Reach >= 0;
            if (ruins[c].LengthMetres < PitLength)
            {
                CanyonPoint pit = points[0];
                for (int g = 0; g < PitGroups; g++)
                {
                    double angle = (g + (MapNoise.Unit(seed, c, g) * 0.5)) * Math.Tau / PitGroups;
                    Vector2 outward = new((float)Math.Cos(angle), (float)Math.Sin(angle));
                    if (Group(drainage, seed, c, PitSpotBase + g, pit, outward, Vector2.Normalize(new Vector2(-outward.Y, outward.X)), wet: false) is PlaceGroup group)
                        groups.Add(group);
                }

                continue;
            }

            // Walk the centreline, a spot every Spacing or so.
            double next = Spacing * MapNoise.Unit(seed, c, -1), along = 0;
            int spot = 0;
            for (int s = 0; s + 1 < points.Length; s++)
            {
                CanyonPoint a = points[s], b = points[s + 1];
                double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
                if (length <= 0) continue;
                while (next <= along + length)
                {
                    double t = (next - along) / length;
                    int k = spot++;
                    next += Spacing + ((MapNoise.Unit(seed, c, (k * 4) + 1) - 0.5) * 2 * SpacingJitter);
                    if (MapNoise.Unit(seed, c, (k * 4) + 2) < Gaps) continue;
                    CanyonPoint here = new(a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t), a.Floor + ((b.Floor - a.Floor) * t),
                        a.Depth + ((b.Depth - a.Depth) * t), a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t), t < 0.5 ? a.Rock : b.Rock,
                        a.Cover + ((b.Cover - a.Cover) * t));
                    Vector2 tangent = new((float)((b.X - a.X) / length), (float)((b.Z - a.Z) / length));
                    float side = MapNoise.Unit(seed, c, (k * 4) + 3) < 0.5 ? 1 : -1;
                    Vector2 outward = new(-tangent.Y * side, tangent.X * side);
                    if (Group(drainage, seed, c, k, here, outward, tangent, wet) is PlaceGroup group) groups.Add(group);
                }

                along += length;
            }
        }

        return groups;
    }

    /// <summary>
    /// One remnant group at a point of a ruin canyon, on the side <paramref name="outward"/> points to: its wall and rib at the
    /// masonry band and its rubble on the floor below, or none where the band is not exposed or another canyon's cut is the
    /// one the ground shows there.
    /// </summary>
    private static PlaceGroup? Group(MapDrainage drainage, ulong seed, int canyonIndex, int spot, CanyonPoint at, Vector2 outward, Vector2 tangent, bool wet)
    {
        CanyonInfluence canyon = new(0, at.Floor, at.Depth, at.FloorHalfWidth, at.Rock, at.Cover);
        if (at.Cover <= CanyonProfile.MasonryMetres || at.Depth < RuinCanyonRule.LeastDepth) return null;
        CanyonProfile.RuinWall wall = CanyonProfile.Ruin(canyon);
        double band = CanyonProfile.BandFoot(canyon);
        double bx = at.X + (outward.X * band), bz = at.Z + (outward.Y * band);
        // The band must be this canyon's, standing at its own height: no other cut lower there.
        if (drainage.Canyons.At(bx, bz) is not CanyonInfluence shown || shown.Cover <= 0
            || Math.Abs((shown.Floor + CanyonProfile.Rise(shown, shown.Distance)) - (at.Floor + wall.Rock)) > BandMatch)
            return null;

        string id = FormattableString.Invariant($"remnant:{canyonIndex}:{spot}");
        double Draw(int n) => MapNoise.Unit(seed ^ RemnantDrawSalt, canyonIndex, ((long)spot * DrawsPerGroup) + n);
        List<PlacedPart> parts = [];
        // The cut-open wall: its concave side facing the canyon, standing on the band with the fill behind it.
        double wallAt = band + WallSetBack;
        float rise = (float)(WallScaleLow + ((WallScaleHigh - WallScaleLow) * Draw(0)));
        parts.Add(new(PlaceLayouts.RuinWall, at.X + (outward.X * wallAt), at.Z + (outward.Y * wallAt), false, 0,
            PlaceLayouts.Facing(new Vector3(-outward.X, 0, -outward.Y)), new Vector3(WallScale, rise, WallScale)));
        // A rib leaning out of the fill over the canyon.
        Vector3 foot = new((float)(at.X + (outward.X * (band + RibSetBack))), 0, (float)(at.Z + (outward.Y * (band + RibSetBack))));
        Vector3 run = new(-outward.X * (float)RibReach, (float)RibRise, -outward.Y * (float)RibReach);
        float tilt = (float)Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(run), Vector3.UnitY), -1, 1));
        Quaternion lean = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, new Vector3(-outward.X, 0, -outward.Y))), tilt);
        parts.Add(new(PlaceLayouts.RuinRib, foot.X, foot.Z, false, 0, lean * PlaceLayouts.Facing(new Vector3(-outward.X, 0, -outward.Y)),
            new Vector3((float)(run.Length() / PlaceLayouts.RuinRibLength))));
        // Fallen masonry on the floor below: off a river's banks, or anywhere on a dry fissure's fill.
        double floorAt = Math.Max(0, at.FloorHalfWidth - RubbleInset - (wet ? 0 : at.FloorHalfWidth * 0.3 * Draw(1)));
        int rubble = 1 + (int)(Draw(2) * MostRubble);
        for (int r = 0; r < rubble; r++)
        {
            double spread = (Draw(10 + r) - 0.5) * 2 * RubbleSpread, inset = Draw(20 + r) * RubbleInset;
            double rx = at.X + (outward.X * (floorAt - inset)) + (tangent.X * spread), rz = at.Z + (outward.Y * (floorAt - inset)) + (tangent.Y * spread);
            float scale = (float)(RubbleScaleLow + ((RubbleScaleHigh - RubbleScaleLow) * Draw(30 + r)));
            parts.Add(new(PlaceLayouts.Cairn, rx, rz, false, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(Draw(40 + r) * Math.Tau)), new Vector3(scale)));
        }

        if (Draw(3) < FallenShare)
        {
            // A stele lying along the floor: stood up its +Y, laid down about its own across-canyon axis.
            Quaternion along = PlaceLayouts.Facing(new Vector3(tangent.X, 0, tangent.Y));
            Quaternion down = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(-outward.X, 0, -outward.Y)), MathF.PI / 2);
            parts.Add(new(PlaceLayouts.BrokenStele, at.X + (outward.X * (floorAt - RubbleInset)), at.Z + (outward.Y * (floorAt - RubbleInset)), false, 0,
                down * along, new Vector3(FallenScale)));
        }

        return new(id, at.X + (outward.X * band), at.Z + (outward.Y * band), parts);
    }

    private static long Cell(double v) => (long)Math.Floor(v / IndexCell);
}
