using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// An ancient tower's underway (#11260; wiki: Combat and delving, "Systems join into an underworld"): a buried causeway from
/// the tower's gate out under its mountain to a cave system at the mountain's foot. It leaves the tower's column straight out
/// from the gate's face, runs graded to a point straight out from a port on the system's lowest level, and goes in there.
/// The gate stays the one way through: the underway meets the tower behind its shell.
/// </summary>
/// <param name="Start">Where it leaves the tower's column, at the ground floor's height (its floor).</param>
/// <param name="Exit">The end of its first leg, clear of the column.</param>
/// <param name="Approach">The point straight out from the system's port where it turns in.</param>
/// <param name="Port">The port on the system's box face.</param>
/// <remarks>
/// Where no system can be met, the underway seeks a deep drain instead (#11290; Patch, 2026-12-04): it then meets the drain's
/// streamway at a carved node (<see cref="Drain"/>), its floor the drain's, and <see cref="SystemId"/> names the drain, no box.
/// </remarks>
internal sealed record TowerUnderway(int Tower, string SystemId, int BoxIndex, UndergroundFace Face, float PortU, float PortV,
    Vector3 Start, Vector3 Exit, Vector3 Approach, Vector3 Port, float LengthMetres)
{
    /// <summary>The deep drain it meets instead of a system, or -1.</summary>
    internal int Drain { get; init; } = -1;
}

internal static class TowerUnderways
{
    /// <summary>How far from a tower an underway's system may lie.</summary>
    internal const double ReachMetres = 20_000;

    /// <summary>The underway's section against a tendril's: a causeway about 9 m across and 8 m tall.</summary>
    internal const float Scale = 2.5f;

    /// <summary>Its port on the system's box: the section's half-height.</summary>
    internal const float PortRadius = CavePlacement.TendrilHalfHeight * Scale;

    /// <summary>Its port this far above the box's floor (the section's floor 2 m above the box's).</summary>
    internal const float PortHeight = (CavePlacement.TendrilFloorBelowCentre * Scale) + 2f;

    private const float FirstLegMetres = 32f, ApproachMetres = 20f, IntoBoxMetres = 4f, SegmentPoints = 64;
    private const double MostGrade = 0.1, CoverMetres = 15, GroundStepMetres = 32, PortFaceMargin = 16;

    /// <summary>The systems an underway tries, nearest its exit first: networked systems first, then any.</summary>
    private const int MostCandidates = 60;

    /// <summary>A tower's underway, or null where no system within reach can be met under cover.</summary>
    /// <remarks>
    /// Planned from cheap data (Patch, 2026-12-01, "plan A"): the candidates are the plan's skeleton sites, nearest the exit
    /// first, and the ground the route is checked against is the continent's (the smooth ground and the 1 km map, the lower,
    /// less a margin), so no region tile is built for the route. A candidate whose way is covered there is built, and only
    /// then; at most <see cref="MostBuilds"/> are, so an underway costs a few systems, not the ground of 20 km about a tower.
    /// </remarks>
    internal static TowerUnderway? Plan(TowerInterior tower, UndergroundPlanner planner, WorldMap continent)
    {
        double Ground(double x, double z) => Math.Min(continent.Broad(x, z).Elevation, continent.Sample(x, z).Elevation) - CheapGroundMarginMetres;
        (int nx, int nz) = PlannedCaves.Outward(tower.Gate.Face);
        double column = TowerInteriors.ColumnMetres;
        float floorY = (float)tower.GroundFloorY;
        Vector3 start = new(
            nx > 0 ? (float)(tower.OriginX + column) : nx < 0 ? (float)tower.OriginX : (float)tower.Gate.X,
            floorY,
            nz > 0 ? (float)(tower.OriginZ + column) : nz < 0 ? (float)tower.OriginZ : (float)tower.Gate.Z);
        Vector3 exit = start + new Vector3(nx * FirstLegMetres, 0f, nz * FirstLegMetres);
        (int gx, int gz) = (nx, nz);
        int built = 0;
        foreach (UndergroundSite site in planner.SitesNear(exit.X, exit.Z, ReachMetres)
            .OrderBy(s => ((s.X - exit.X) * (s.X - exit.X)) + ((s.Z - exit.Z) * (s.Z - exit.Z))).ThenBy(s => s.Id, StringComparer.Ordinal).Take(MostCandidates))
        {
            // Cheap first: ahead of the gate, clear of the column, and the ground over the way there high enough at the gate's
            // height. Only a site that passes is built.
            if (((site.X - exit.X) * gx) + ((site.Z - exit.Z) * gz) <= 0) continue;
            Vector3 anchor = new((float)site.X, exit.Y, (float)site.Z);
            if (PassesColumn(tower, exit, anchor) || !Covered(Ground, exit, anchor)) continue;
            if (built++ >= MostBuilds) break;
            if (planner.CutSystemAt(site) is UndergroundSystem system && Meet(tower, system, start, exit, Ground) is TowerUnderway way) return way;
        }

        return planner.Drains is DeepDrainPlan drains ? MeetDrain(tower, drains, start, exit, Ground) : null;
    }

    /// <summary>
    /// An underway to a deep drain (#11290), for a tower that meets no system: of the drain's carved nodes within reach ahead of
    /// the gate, under cover on the lattice both there and at the next node (not a sump), with the drain's roof and the way
    /// there covered on the continent's ground and its floor within the underway's grade of the gate's, the one under the most
    /// rock. It meets the streamway there, its floor the drain's.
    /// </summary>
    private static TowerUnderway? MeetDrain(TowerInterior tower, DeepDrainPlan drains, Vector3 start, Vector3 exit, Func<double, double, double> ground)
    {
        (int gx, int gz) = PlannedCaves.Outward(tower.Gate.Face);
        float lift = CavePlacement.TendrilFloorBelowCentre * Scale;
        float drainRoof = CavePlacement.TendrilHalfHeight * DeepDrainPassages.Scale;
        TowerUnderway? best = null;
        float most = float.NegativeInfinity;
        foreach (int node in drains.CarvedNear(exit.X - ReachMetres, exit.Z - ReachMetres, exit.X + ReachMetres, exit.Z + ReachMetres).Order())
        {
            if (drains.At(node) is not DeepDrainPlan.CarvedNode at || at.Cover <= most || at.Next < 0 || drains.At(at.Next) is not DeepDrainPlan.CarvedNode below) continue;
            if (at.Cover < drains.Recipe.CoverMetres || below.Cover < drains.Recipe.CoverMetres) continue;
            Vector3 approach = new((float)drains.Grid.X(node), at.Level + lift, (float)drains.Grid.Z(node));
            double run = Math.Sqrt(((approach.X - exit.X) * (approach.X - exit.X)) + ((approach.Z - exit.Z) * (approach.Z - exit.Z)));
            if (run < 1 || run > ReachMetres || Math.Abs(at.Level - exit.Y) / run > MostGrade) continue;
            if (((approach.X - exit.X) * gx) + ((approach.Z - exit.Z) * gz) <= 0 || PassesColumn(tower, exit, approach)) continue;
            Vector3 drainCentre = DeepDrainPassages.Centre(drains, node);
            if (ground(approach.X, approach.Z) < drainCentre.Y + drainRoof + DeepDrainPassages.RoofMetres) continue;
            if (!CoveredWay(ground, exit, approach)) continue;
            float length = Vector3.Distance(start, exit) + (float)run;
            best = new TowerUnderway(tower.Crown.Index, DeepDrainPlan.IdOf(at.Drain), -1, UndergroundFace.PosY, 0f, 0f, start, exit, approach, approach,
                MathF.Round(length, 1)) { Drain = at.Drain };
            most = at.Cover;
        }

        return best;
    }

    /// <summary>The most candidate systems an underway builds before it gives up.</summary>
    private const int MostBuilds = 8;

    /// <summary>How far under the continent's ground the walked ground may stand where the route is checked.</summary>
    private const double CheapGroundMarginMetres = 40;

    private static bool Covered(Func<double, double, double> ground, Vector3 a, Vector3 b)
    {
        double run = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
        int n = Math.Max(1, (int)Math.Ceiling(run / (GroundStepMetres * 4)));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            if (ground(a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t)) < a.Y + (CavePlacement.TendrilHalfHeight * Scale * 2) + CoverMetres) return false;
        }

        return true;
    }

    private static TowerUnderway? Meet(TowerInterior tower, UndergroundSystem system, Vector3 start, Vector3 exit, Func<double, double, double> ground)
    {
        int low = system.Boxes.Min(b => b.GridY);
        UndergroundBox box = system.Boxes.Where(b => b.GridY == low)
            .OrderBy(b => Math.Abs(b.OriginX + (b.ChunksX * 8.0) - exit.X) + Math.Abs(b.OriginZ + (b.ChunksZ * 8.0) - exit.Z)).ThenBy(b => b.Index).First();
        float sx = box.ChunksX * 16f, sz = box.ChunksZ * 16f;
        double cx = box.OriginX + (sx * 0.5), cz = box.OriginZ + (sz * 0.5);
        bool alongX = Math.Abs(exit.X - cx) >= Math.Abs(exit.Z - cz);
        UndergroundFace face;
        float u;
        Vector3 port;
        float portY = (float)box.OriginY + PortHeight;
        if (alongX)
        {
            bool plus = exit.X > cx;
            u = (float)Math.Clamp(exit.Z - box.OriginZ, PortFaceMargin, sz - PortFaceMargin);
            face = plus ? UndergroundFace.PosX : UndergroundFace.NegX;
            port = new Vector3((float)(plus ? box.OriginX + sx : box.OriginX), portY, (float)box.OriginZ + u);
        }
        else
        {
            bool plus = exit.Z > cz;
            u = (float)Math.Clamp(exit.X - box.OriginX, PortFaceMargin, sx - PortFaceMargin);
            face = plus ? UndergroundFace.PosZ : UndergroundFace.NegZ;
            port = new Vector3((float)box.OriginX + u, portY, (float)(plus ? box.OriginZ + sz : box.OriginZ));
        }

        (int fx, int fz) = PlannedCaves.Outward(face);
        Vector3 approach = port + new Vector3(fx * ApproachMetres, 0f, fz * ApproachMetres);
        double run = Math.Sqrt(((approach.X - exit.X) * (approach.X - exit.X)) + ((approach.Z - exit.Z) * (approach.Z - exit.Z)));
        if (run < 1 || Math.Abs(approach.Y - exit.Y) / run > MostGrade) return null;
        // Out ahead of the gate, never back past or through the tower's own column.
        (int gx, int gz) = PlannedCaves.Outward(tower.Gate.Face);
        if (((approach.X - exit.X) * gx) + ((approach.Z - exit.Z) * gz) <= 0) return null;
        if (PassesColumn(tower, exit, approach) || !CoveredWay(ground, exit, approach)) return null;
        float length = Vector3.Distance(start, exit) + (float)run + Vector3.Distance(approach, port);
        return new TowerUnderway(tower.Crown.Index, system.Id, box.Index, face, MathF.Round(u, 1), PortHeight, start, exit, approach, port, MathF.Round(length, 1));
    }

    /// <summary>Whether the long leg from the exit to the approach point keeps its cover under the ground, read every <see cref="GroundStepMetres"/>.</summary>
    private static bool CoveredWay(Func<double, double, double> ground, Vector3 exit, Vector3 approach)
    {
        double run = Math.Sqrt(((approach.X - exit.X) * (approach.X - exit.X)) + ((approach.Z - exit.Z) * (approach.Z - exit.Z)));
        int n = Math.Max(1, (int)Math.Ceiling(run / GroundStepMetres));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            double y = exit.Y + ((approach.Y - exit.Y) * t) + (CavePlacement.TendrilHalfHeight * Scale * 2);
            if (ground(exit.X + ((approach.X - exit.X) * t), exit.Z + ((approach.Z - exit.Z) * t)) < y + CoverMetres) return false;
        }

        return true;
    }

    /// <summary>Whether a leg comes within the column's reach (its half-width and a margin) of the column's middle.</summary>
    private static bool PassesColumn(TowerInterior tower, Vector3 a, Vector3 b)
    {
        Vector2 c = new((float)tower.CentreX, (float)tower.CentreZ), p = new(a.X, a.Z), q = new(b.X, b.Z);
        Vector2 d = q - p;
        float t = d.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(c - p, d) / d.LengthSquared(), 0f, 1f) : 0f;
        return Vector2.Distance(p + (d * t), c) < (TowerInteriors.ColumnMetres * 0.5) + ColumnMarginMetres;
    }

    private const float ColumnMarginMetres = 24f;

    /// <summary>
    /// The underway's passage on the tower's side, as tendrils a few dozen steps each (so a chunk reads only the pieces near
    /// it): the first leg out of the column, then the long leg to the approach point, each run along its main axis.
    /// </summary>
    internal static IReadOnlyList<CaveTendril> Tendrils(TowerUnderway way, ulong salt)
    {
        List<CaveTendril> tendrils = [];
        float lift = CavePlacement.TendrilFloorBelowCentre * Scale;
        Vector3 up = new(0f, lift, 0f);
        // The first leg's floor is the ground floor's; the long leg climbs or falls to the approach point at the port's middle.
        Leg(way.Start + up, way.Exit + up, tendrils, salt);
        Leg(way.Exit + up, way.Approach, tendrils, salt ^ 0x5EC7UL);
        return tendrils;
    }

    /// <summary>The system's end of an underway: from just inside its port's face out to the approach point.</summary>
    internal static UndergroundTrunkEnd End(TowerUnderway way)
    {
        (int fx, int fz) = PlannedCaves.Outward(way.Face);
        // Level at the port's middle, from just inside the face out to the approach point the long leg ends at.
        Vector3 inside = way.Port - new Vector3(fx * IntoBoxMetres, 0f, fz * IntoBoxMetres);
        int steps = Math.Max(1, (int)MathF.Ceiling((ApproachMetres + IntoBoxMetres) / UndergroundTrunkEnd.TrunkStepMetres));
        Vector3[] path = [.. Enumerable.Range(0, steps + 1).Select(i => Vector3.Lerp(inside, way.Approach, (float)i / steps))];
        return new UndergroundTrunkEnd($"uw:tower:{way.Tower}", $"tower:{way.Tower}", way.BoxIndex, way.Face, way.PortU, way.PortV, path, way.LengthMetres)
        {
            Radius = PortRadius,
            Scale = Scale,
        };
    }

    private static void Leg(Vector3 from, Vector3 to, List<CaveTendril> tendrils, ulong salt)
    {
        Vector3 d = to - from;
        bool alongX = MathF.Abs(d.X) >= MathF.Abs(d.Z);
        float main = alongX ? d.X : d.Z;
        int fx = alongX ? Math.Sign(main) : 0, fz = alongX ? 0 : Math.Sign(main);
        if (fx == 0 && fz == 0) return;
        int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(main) / UndergroundTrunkEnd.TrunkStepMetres));
        for (int first = 0, piece = 0; first < steps; first += (int)SegmentPoints, piece++)
        {
            int last = Math.Min(steps, first + (int)SegmentPoints);
            Vector3[] path = [.. Enumerable.Range(first, last - first + 1).Select(i => Vector3.Lerp(from, to, (float)i / steps))];
            tendrils.Add(new CaveTendril(path, fx, fz, CavePlacement.Mix(salt ^ (ulong)piece), Scale));
        }
    }
}
