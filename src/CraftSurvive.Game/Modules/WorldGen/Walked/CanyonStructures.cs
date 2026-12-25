using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The two kinds of structure embedded in ruin canyons (Patch, 2026-12-01, board den-01M8PCPYTWBTGPV177H22VAQXH, post
/// den-01M8R3QFTG7RF1GXBG61V75J8F; wiki Combat and delving, "Monumental canyon entrances"). Append only.
/// </summary>
internal enum CanyonStructureKind : byte
{
    /// <summary>Dug after the Ancients (#11286): a made entrance, a dug passage and a great excavated hall with Ancient buildings standing in it.</summary>
    Excavation,

    /// <summary>A large Ancient building the canyon tore through (#11287), walked as artificial caves of halls and rooms.</summary>
    Megastructure,
}

/// <summary>What one of a structure's boxes holds.</summary>
internal enum StructureBoxRole : byte
{
    /// <summary>An excavation's way in: the made portal in the canyon's wall and the dug passage up to the old ground.</summary>
    Approach,

    /// <summary>An excavation's great hall at the old ground, its Ancient buildings standing in it.</summary>
    Hall,

    /// <summary>A part of a megastructure's building.</summary>
    Building,

    /// <summary>
    /// An excavation's spoil (#11327): the fan of burial fill its diggers washed out of the portal, over the canyon's floor
    /// before the approach.
    /// </summary>
    Spoil,
}

/// <summary>
/// A ruin canyon gate point (#11249) that holds a structure: its gate and city, the canyon's floor and the buried city's old ground
/// there, and the frame the structure is laid out in. The frame's +x (<see cref="InX"/>, <see cref="InZ"/>, a cardinal) runs
/// from the canyon into the wall the structure is set in; its origin (<see cref="OriginX"/>, <see cref="OriginZ"/>) is the wall's
/// foot on the gate's line, where the canyon's floor meets the wall.
/// </summary>
/// <param name="FootY">The ground at the wall's foot (the origin), whole metres.</param>
/// <param name="OldGroundY">The buried city's old ground at the gate: the canyon's rim less its burial cover, whole metres.</param>
/// <param name="CentreShare">How far from its city's centre the gate stands, as a share of the city's radius.</param>
internal sealed record CanyonStructureSite(CanyonStructureKind Kind, int Gate, int Canyon, int City, double GateX, double GateZ, int OriginX, int OriginZ,
    int InX, int InZ, int FootY, int OldGroundY, double CentreShare, ulong Seed)
{
    /// <summary>The frame's +z: a quarter turn from its +x, as a cave placement's is.</summary>
    internal (int X, int Z) Across => (-InZ, InX);

    /// <summary>How far the old ground stands above the wall's foot.</summary>
    internal int Rise => OldGroundY - FootY;

    /// <summary>A point of the frame (metres in, up from 0, across) in world metres.</summary>
    internal Vector3 ToWorld(double inward, double y, double across) => new(
        (float)(OriginX + (InX * inward) + (Across.X * across)), (float)y, (float)(OriginZ + (InZ * inward) + (Across.Z * across)));
}

/// <summary>One of a structure's boxes: where it stands in the structure's frame (its corner's offset in and across, its floor).</summary>
internal sealed record StructureBoxPlan(int Index, StructureBoxRole Role, int OffsetIn, int OffsetAcross, int BaseY);

/// <summary>
/// A ruin canyon's structure (#11286, #11287): its site, the boxes it is built in, its kind's plan, and its key among the world's
/// structures (<see cref="Index"/>: its city's id times <see cref="PerCityStride"/> plus its place among the city's, stable while
/// the city's gates are). An excavation may have the diggers' water works above it (#11398), or why it has none.
/// </summary>
internal sealed record CanyonStructure(int Index, CanyonStructureSite Site, IReadOnlyList<StructureBoxPlan> Boxes, ExcavationPlan? Excavation = null,
    MegastructurePlan? Megastructure = null, DiggerWaterWorks? Water = null, string? NoWater = null)
{
    /// <summary>A city's structures' indices start at its id times this.</summary>
    internal const int PerCityStride = 16;

    internal string Id => $"{(Site.Kind == CanyonStructureKind.Excavation ? "excavation" : "megastructure")}:{Index}";

    /// <summary>A box's corner, in world metres: the box's own (0, 0, 0), its +x the frame's +x.</summary>
    internal Vector3 Corner(StructureBoxPlan box) => Site.ToWorld(box.OffsetIn, box.BaseY, box.OffsetAcross);

    /// <summary>The canyon's floor this far out before the way in: where a walk in starts (#11385).</summary>
    internal const double ApproachStandMetres = 14;

    /// <summary>A walk in has reached the first box's inside this far past the excavation's portal, or the megastructure's torn face.</summary>
    internal const double InsideMetres = 6;

    /// <summary>
    /// The way in's line across the frame: up the middle of the spoil ramp beside the portal's steps for an excavation, the
    /// middle of the torn opening's cell for a megastructure (its lattice need not be centred on the gate).
    /// </summary>
    internal double WayAcross => Megastructure is MegastructurePlan mega
        ? mega.AcrossStart + (mega.Entry.J * Megastructures.Cell) + (Megastructures.Cell / 2) + 0.5
        : ((Excavations.RampAcrossFrom + Excavations.RampAcrossTo) / 2) + 0.5;

    /// <summary>Where a walk in starts: on the canyon's floor before the way in, on its line (feet, a metre over the foot).</summary>
    internal Vector3 ApproachStand => Site.ToWorld(-ApproachStandMetres, Site.FootY + 1, WayAcross);

    /// <summary>
    /// Where a walk in from the canyon's floor has reached the first box's inside (#11385): the excavation's passage past its
    /// portal, at the wall's foot; the megastructure's torn storey past its face, on its sill.
    /// </summary>
    internal Vector3 Inside => Megastructure is MegastructurePlan mega
        ? Site.ToWorld(mega.TornFaceIn + InsideMetres, mega.TornSillY, WayAcross)
        : Site.ToWorld(InsideMetres, Site.FootY, WayAcross);

    /// <summary>The heading a walk in faces: the frame's +x, in degrees (0 looking along -z, as a resume's).</summary>
    internal float InwardHeading => (float)(Math.Atan2(Site.InX, -Site.InZ) * 180d / Math.PI);
}

/// <summary>
/// Which ruin canyons hold which structure, and where (#11286, #11287). Pure and Engine-free: it reads the canyons' gate points,
/// the buried cities, which gates a cave already takes (#11249) and a caller's ground. A city's structures are chosen from its own
/// gates alone, so they are the same whatever is asked first.
/// <list type="bullet">
/// <item>A gate a cave takes keeps its cave. The rest inside the city (within its radius, with burial cover over the old ground)
/// are merged to the deepest within <see cref="SpacingMetres"/> of each other.</item>
/// <item>The city's middle (<see cref="MegastructureShare"/> of its radius) holds up to its budget of
/// megastructures, deepest first where its torn storeys can be reached: the big civic buildings stood there.</item>
/// <item>Its arms hold up to its budget of excavations, the old ground lowest on the wall first: the diggers had
/// the least to climb.</item>
/// </list>
/// </summary>
internal static class CanyonStructures
{
    /// <summary>
    /// How many of each kind a city holds: its own draw between these (P1 with a variable budget; Patch, 2026-12-02, board
    /// den-01M8TAX5V9E0EWK14H9MJ618KK: "P1 placement is good with a variable budget within a reasonable range").
    /// </summary>
    internal const int LeastPerCity = 1, MostPerCity = 3;

    /// <summary>The budget draw's salt.</summary>
    private const ulong BudgetSalt = 0xB0D6_E7C1_7700_0000UL;

    /// <summary>A city's budget of a kind: its own draw from <see cref="LeastPerCity"/> to <see cref="MostPerCity"/>.</summary>
    internal static int Budget(int city, CanyonStructureKind kind, ulong worldSeed) =>
        LeastPerCity + (int)(CavePlacement.Mix(worldSeed ^ BudgetSalt ^ ((ulong)(uint)city << 8) ^ (ulong)kind) % (ulong)(MostPerCity - LeastPerCity + 1));

    /// <summary>
    /// A megastructure stands within this share of its city's radius: the core and the ring about it. The core's own gates are
    /// cut too deep for its torn storeys to be reached (its old ground a median 75 m up the wall), so the ring holds most.
    /// </summary>
    internal const double MegastructureShare = 0.5;

    /// <summary>Structures, and the gates they are chosen from, stand at least this far apart.</summary>
    internal const double SpacingMetres = 600;

    /// <summary>A gate needs this much burial fill over the old ground: a structure stands in it.</summary>
    internal const double LeastCoverMetres = 30;

    /// <summary>A gate past this share of its city's radius is the city's gorge, not the city.</summary>
    internal const double MostCentreShare = 1.0;

    /// <summary>The wall's foot is where the ground first rises this far above the canyon's floor, looking along the frame's +x.</summary>
    internal const double FootRiseMetres = 3;

    /// <summary>How far from the gate's centreline the wall's foot is looked for.</summary>
    internal const double FootSearchMetres = 160;

    /// <summary>A structure's site seed salt, per kind.</summary>
    private const ulong SeedSalt = 0x5EED_CA9A_0000_0000UL;

    /// <summary>
    /// A city's structure sites. <paramref name="gateCave"/> names the cave system a gate opens onto (#11249), or null;
    /// <paramref name="fits"/> says whether a site's structure can be laid out there (its boxes buried, clear of other caves).
    /// </summary>
    internal static IReadOnlyList<CanyonStructureSite> SitesOf(BuriedCity city, IReadOnlyList<CanyonGate> gates, IReadOnlyList<BuriedCity> cities,
        MapCanyons canyons, Func<int, string?> gateCave, Func<double, double, double> ground, Func<CanyonStructureSite, bool> fits, ulong worldSeed,
        Action<string>? log = null)
    {
        // The city's gates: those whose nearest city it is, inside its radius, with fill over the old ground, open onto no cave.
        List<(int Gate, CanyonGate Point, double Cover, double Share)> own = [];
        for (int g = 0; g < gates.Count; g++)
        {
            CanyonGate gate = gates[g];
            if (gate.Source != CanyonSource.Ruin || NearestCity(cities, gate.X, gate.Z) != city.Id) continue;
            double share = Math.Sqrt(Square(gate.X - city.X) + Square(gate.Z - city.Z)) / city.Radius;
            double cover = CoverAt(canyons.Canyons[gate.Canyon], gate.X, gate.Z);
            if (share > MostCentreShare || cover < LeastCoverMetres) continue;
            if (gateCave(g) is not null) continue;
            own.Add((g, gate, cover, share));
        }

        // Merged to the deepest within the spacing.
        List<(int Gate, CanyonGate Point, double Cover, double Share)> merged = [];
        foreach (var candidate in own.OrderByDescending(c => c.Point.Depth).ThenBy(c => c.Gate))
        {
            if (merged.All(m => Square(m.Point.X - candidate.Point.X) + Square(m.Point.Z - candidate.Point.Z) > SpacingMetres * SpacingMetres)) merged.Add(candidate);
        }

        List<CanyonStructureSite> sites = [];
        void Take(CanyonStructureKind kind, int most, IEnumerable<(int Gate, CanyonGate Point, double Cover, double Share)> ranked)
        {
            int taken = 0;
            foreach (var candidate in ranked)
            {
                if (taken >= most) break;
                if (sites.Any(s => s.Gate == candidate.Gate)) continue;
                if (Site(kind, city, candidate.Gate, candidate.Point, candidate.Cover, candidate.Share, ground, worldSeed) is not CanyonStructureSite site)
                {
                    log?.Invoke(FormattableString.Invariant($"{kind} gate {candidate.Gate}: no wall found"));
                    continue;
                }

                if (!fits(site))
                {
                    log?.Invoke(FormattableString.Invariant($"{kind} gate {candidate.Gate}: does not fit (rise {site.Rise} m, share {site.CentreShare:F2})"));
                    continue;
                }
                sites.Add(site);
                taken++;
            }
        }

        Take(CanyonStructureKind.Megastructure, Budget(city.Id, CanyonStructureKind.Megastructure, worldSeed), merged.Where(c => c.Share <= MegastructureShare));
        Take(CanyonStructureKind.Excavation, Budget(city.Id, CanyonStructureKind.Excavation, worldSeed), merged.Where(c => c.Share > RuinCanyonRule.CoreShare)
            .OrderBy(c => c.Point.Depth - c.Cover).ThenBy(c => c.Gate));
        return sites;
    }

    /// <summary>
    /// A gate's site for a kind of structure: the side of the canyon whose wall's foot is nearest the gate's centreline (looking
    /// along the two cardinals nearest the canyon's normal there), its frame facing into that wall. Null where neither side has a wall.
    /// </summary>
    internal static CanyonStructureSite? Site(CanyonStructureKind kind, BuriedCity city, int gateIndex, CanyonGate gate, double cover, double share,
        Func<double, double, double> ground, ulong worldSeed)
    {
        int oldGround = (int)Math.Round(gate.Floor + gate.Depth - cover);
        double floor = ground(gate.X, gate.Z);
        (int X, int Z)? bestIn = null;
        double bestFoot = double.PositiveInfinity;
        foreach ((int ix, int iz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            for (double t = 1; t <= FootSearchMetres; t += 1)
            {
                if (ground(gate.X + (ix * t), gate.Z + (iz * t)) < floor + FootRiseMetres) continue;
                // A wall: the ground goes on rising to the old ground within a short way, not a lip of talus.
                double behind = ground(gate.X + (ix * (t + WallBehindMetres)), gate.Z + (iz * (t + WallBehindMetres)));
                if (behind >= oldGround && t < bestFoot)
                {
                    bestFoot = t;
                    bestIn = (ix, iz);
                }

                break;
            }
        }

        if (bestIn is not (int inX, int inZ)) return null;
        double footX = gate.X + (inX * (bestFoot - 1)), footZ = gate.Z + (inZ * (bestFoot - 1));
        int originX = (int)Math.Floor(footX), originZ = (int)Math.Floor(footZ);
        int footY = (int)Math.Round(ground(originX + 0.5, originZ + 0.5));
        ulong seed = CavePlacement.Mix(worldSeed ^ SeedSalt ^ ((ulong)kind << 56) ^ ((ulong)(uint)city.Id << 32) ^ (uint)gateIndex);
        return new CanyonStructureSite(kind, gateIndex, gate.Canyon, city.Id, gate.X, gate.Z, originX, originZ, inX, inZ, footY, oldGround, share, seed);
    }

    /// <summary>A wall rises to the old ground within this far of its foot (a ruin canyon's walls are steep).</summary>
    internal const double WallBehindMetres = 48;

    /// <summary>The id of the city nearest a point.</summary>
    internal static int NearestCity(IReadOnlyList<BuriedCity> cities, double x, double z)
    {
        int best = -1;
        double nearest = double.PositiveInfinity;
        foreach (BuriedCity c in cities)
        {
            double d = Square(c.X - x) + Square(c.Z - z);
            if (d < nearest)
            {
                nearest = d;
                best = c.Id;
            }
        }

        return best;
    }

    /// <summary>The burial cover at a canyon's centreline point nearest a point.</summary>
    internal static double CoverAt(Canyon canyon, double x, double z) =>
        canyon.Points.Length == 0 ? 0 : canyon.Points.MinBy(p => Square(p.X - x) + Square(p.Z - z)).Cover;

    private static double Square(double v) => v * v;
}

/// <summary>
/// The passages that open a structure on its canyon's wall whether its boxes are admitted or not (#11286, #11287), carved by the
/// overworld's generator as a cave mouth's tendril is: what the wall shows from afar, inside the opening the box builds when near.
/// </summary>
internal static class CanyonStructureTendrils
{
    /// <summary>An excavation's portal tendril: from this far out in the canyon's air to this far into the passage.</summary>
    internal const double PortalOutside = 8, PortalInside = 10;

    /// <summary>Its section against a cave mouth's tendril's: inside the passage's five metres with room for its wandering wall.</summary>
    internal const float PortalScale = 1.1f;

    /// <summary>The tendril's path step (<see cref="CaveTendril"/>'s).</summary>
    private const double Step = 2;

    /// <summary>A megastructure's torn opening: its section against a cave mouth's (about twelve metres wide and ten tall).</summary>
    internal const float TornScale = 3f;

    /// <summary>The torn opening's tendril runs from this far out of the face to this far into the building.</summary>
    internal const double TornOutside = 8, TornInside = 6;

    /// <summary>
    /// A box's tendrils: an excavation's approach box carries its portal's; a megastructure's box holding the torn opening's
    /// middle carries that; every other box none.
    /// </summary>
    internal static IReadOnlyList<CaveTendril> Of(CanyonStructure structure, StructureBoxPlan box)
    {
        CanyonStructureSite site = structure.Site;
        if (structure.Megastructure is MegastructurePlan plan)
        {
            if (box.OffsetIn != plan.FrontIn || box.OffsetAcross > 0 || box.OffsetAcross + CavePlacement.SizeZ <= 0) return [];
            float tornY = plan.TornSillY + (CavePlacement.TendrilFloorBelowCentre * TornScale);
            List<Vector3> torn = [];
            for (double t = plan.TornFaceIn - TornOutside; t <= plan.TornFaceIn + TornInside + 1e-9; t += Step)
            {
                torn.Add(site.ToWorld(t, tornY, 0.5));
            }

            return [new CaveTendril([.. torn], site.InX, site.InZ, CavePlacement.Mix(site.Seed ^ 0x7042_11UL), TornScale)];
        }

        if (box.Role != StructureBoxRole.Approach) return [];
        float centreY = site.FootY + (CavePlacement.TendrilFloorBelowCentre * PortalScale);
        List<Vector3> path = [];
        for (double t = -PortalOutside; t <= PortalInside + 1e-9; t += Step)
        {
            path.Add(site.ToWorld(t, centreY, 0.5));
        }

        return [new CaveTendril([.. path], site.InX, site.InZ, CavePlacement.Mix(site.Seed ^ 0x9047_A1UL), PortalScale)];
    }
}
