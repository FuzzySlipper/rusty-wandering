using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A planned cave system's boxes as the overworld holds them (#11219): one <see cref="CavePlacement"/> per box, with a tendril
/// for each mouth that has one. A hillside or resurgence mouth's tendril runs from just outside where it comes out, level with
/// its port, into the box past the face (where the box's own port passage meets it); a sinkhole's falls straight down from the
/// ground to the box's way in under its roof. A cliff mouth's (#11249) runs through the cliff the same way, the few metres of
/// rock between the box's face and the air.
/// </summary>
internal static class PlannedCaves
{
    /// <summary>How far past the box's face a side mouth's tendril runs, so it overlaps the box's own port passage.</summary>
    private const float IntoBoxMetres = 4f;

    /// <summary>How far outside where it comes out a side mouth's tendril starts.</summary>
    private const float OutsideMetres = 1f;

    /// <summary>How high over the ground a tendril's centre starts (as a landmark mouth's does).</summary>
    internal const float StartAboveGround = 1.4f;

    /// <summary>How far under the box's roof a sinkhole ends: the karst generator's sinks lie there (<see cref="CavePlacement.SinkHeight"/>).</summary>
    private const float SinkBelowRoof = CavePlacement.SizeY - CavePlacement.SinkHeight;

    /// <summary>How far a tendril bends aside at most, in metres.</summary>
    private const float Wander = 4f;

    private const float Step = 2f;


    /// <summary>A monumental entrance's passage through the wall (#11249): its opening's size against a tendril's.</summary>
    private const float GateTendrilScale = UndergroundPlanner.PlannedGateRadius / CavePlacement.TendrilHalfHeight;

    /// <summary>The system's boxes as placements, in box order.</summary>
    internal static IReadOnlyList<CavePlacement> Placements(UndergroundSystem system)
    {
        List<CavePlacement> placements = new(system.Boxes.Count);
        foreach (UndergroundBox box in system.Boxes)
        {
            if (box.ChunksX != CavePlacement.BoxChunksX || box.ChunksY != CavePlacement.BoxChunksY || box.ChunksZ != CavePlacement.BoxChunksZ)
            {
                throw new InvalidOperationException($"{system.Id}: a planned box must be the walking session's cave box ({CavePlacement.SizeX}x{CavePlacement.SizeY}x{CavePlacement.SizeZ} m).");
            }

            PlannedBox planned = new(system, box);
            ulong salt = CavePlacement.Mix(system.Seed ^ ((ulong)box.Index * 0x9E37_79B9_7F4A_7C15UL));
            List<CaveTendril> tendrils = [];
            foreach (UndergroundMouth mouth in system.Mouths.Where(m => m.BoxIndex == box.Index))
            {
                tendrils.Add(mouth.Face == UndergroundFace.PosY ? Sinkhole(box, mouth, salt)
                    : mouth.Swallet ? SinkPassage(box, mouth, salt ^ (0x5100UL + (ulong)mouth.Sink))
                    : Hillside(box, mouth, salt ^ (ulong)(mouth.Level + 1), mouth.Monumental ? GateTendrilScale : 1f));
            }

            // Each trunk (#11260) carved from its port out to its middle, the other system carving the rest.
            for (int t = 0; t < system.Trunks.Count; t++)
            {
                UndergroundTrunkEnd trunk = system.Trunks[t];
                if (trunk.BoxIndex != box.Index) continue;
                (int nx, int nz) = Outward(trunk.Face);
                tendrils.Add(new CaveTendril([.. trunk.HalfPath], nx, nz, CavePlacement.Mix(salt ^ (0x7700UL + (ulong)t)), trunk.Scale));
            }

            placements.Add(CavePlacement.ForPlanned(planned, tendrils));
        }

        return placements;
    }

    /// <summary>The box index a spring's grotto is carried under (#11352): no system has this many boxes.</summary>
    internal const int SpringCarrierIndex = 4_094;

    /// <summary>A carrier's box stands this far below the world, so no point is ever in it and it is never asked for.</summary>
    private const double CarrierY = -1_000_000;

    /// <summary>
    /// A grotto's section against a tendril's: as large, so a body walks in standing to its back wall, where the water rises
    /// (#11388); a smaller one's roof came down below standing height a few metres in.
    /// </summary>
    private const float GrottoScale = 1f;

    /// <summary>How far outside the spring a grotto's passage starts, and how far under the water its floor lies (a shallow pool).</summary>
    private const float GrottoOutsideMetres = 1.5f, GrottoPoolMetres = 0.3f;

    /// <summary>
    /// The placement that carries a spring's grotto (#11352), or null for a spring with none: a box of the system's own size,
    /// keyed apart from its boxes and standing far below the world, which no one asks for (a spring has no way in), with the
    /// grotto's passage as its one tendril, so the chunks carve it as they carve a mouth's.
    /// </summary>
    internal static CavePlacement? SpringCarrier(UndergroundSystem system)
    {
        if (system.Spring is not UndergroundSpring spring || GrottoTendril(spring, system.Seed) is not CaveTendril tendril) return null;
        UndergroundBox carrier = system.Boxes[0] with { Index = SpringCarrierIndex, OriginX = Math.Floor(spring.Grotto!.FaceX), OriginY = CarrierY, OriginZ = Math.Floor(spring.Grotto.FaceZ) };
        return CavePlacement.ForPlanned(new PlannedBox(system, carrier), [tendril]);
    }

    /// <summary>
    /// A spring's grotto as a passage (#11352), or null for a spring with none: from just outside the spring, where the bank is
    /// low, through the slope to the grotto's end, an open cut that becomes a passage, its section as large as the spring
    /// (#11290). A run on a slant: every segment is searched, as a shaft's are.
    /// </summary>
    internal static CaveTendril? GrottoTendril(UndergroundSpring spring, ulong seed)
    {
        if (spring.Grotto is not UndergroundGrotto grotto) return null;
        float scale = GrottoScale * spring.Scale;
        float centreY = grotto.FloorY - GrottoPoolMetres + (CavePlacement.TendrilFloorBelowCentre * scale);
        Vector3 dir = new((float)grotto.DirX, 0f, (float)grotto.DirZ);
        Vector3 start = new Vector3((float)spring.X, centreY, (float)spring.Z) - (dir * GrottoOutsideMetres * spring.Scale);
        Vector3 end = new Vector3((float)grotto.FaceX, centreY, (float)grotto.FaceZ) + (dir * grotto.Length);
        float run = Vector3.Distance(start, end);
        int steps = Math.Max(1, (int)MathF.Ceiling(run / Step));
        Vector3[] path = new Vector3[steps + 1];
        for (int n = 0; n <= steps; n++) path[n] = Vector3.Lerp(start, end, (float)n / steps);
        return new CaveTendril(path, 0, 0, CavePlacement.Mix(seed ^ 0x5981_6A07UL), scale);
    }

    /// <summary>
    /// A mouth's own passage in its box's placement (#11480), or null where the placement has none: a box's tendrils are its
    /// mouths', in the system's mouth order, then its trunks' (<see cref="Placements"/>). Found by order, not by how near its
    /// first point lies to the mouth, since a monumental entrance's passage starts at its port's height, well under the mouth.
    /// </summary>
    internal static CaveTendril? MouthTendril(UndergroundSystem system, CavePlacement placement, int mouthIndex)
    {
        int box = system.Mouths[mouthIndex].BoxIndex, rank = 0;
        for (int m = 0; m < mouthIndex; m++)
        {
            if (system.Mouths[m].BoxIndex == box) rank++;
        }

        return rank < placement.Tendrils.Count ? placement.Tendrils[rank] : null;
    }

    /// <summary>Where a side mouth's port lies on its box's face, in world metres.</summary>
    internal static Vector3 PortWorld(UndergroundBox box, UndergroundMouth mouth)
    {
        float ox = (float)box.OriginX, oz = (float)box.OriginZ;
        return mouth.Face switch
        {
            UndergroundFace.PosX => new Vector3(ox + CavePlacement.SizeX, mouth.PortWorldY, oz + mouth.PortU),
            UndergroundFace.NegX => new Vector3(ox, mouth.PortWorldY, oz + mouth.PortU),
            UndergroundFace.PosZ => new Vector3(ox + mouth.PortU, mouth.PortWorldY, oz + CavePlacement.SizeZ),
            UndergroundFace.NegZ => new Vector3(ox + mouth.PortU, mouth.PortWorldY, oz),
            _ => new Vector3(ox + mouth.PortU, (float)box.TopY, oz + mouth.PortV),
        };
    }

    /// <summary>The outward heading of a side face.</summary>
    internal static (int X, int Z) Outward(UndergroundFace face) => face switch
    {
        UndergroundFace.PosX => (1, 0),
        UndergroundFace.NegX => (-1, 0),
        UndergroundFace.PosZ => (0, 1),
        _ => (0, -1),
    };

    private static CaveTendril Hillside(UndergroundBox box, UndergroundMouth mouth, ulong salt, float scale)
    {
        (int nx, int nz) = Outward(mouth.Face);
        Vector3 port = PortWorld(box, mouth);
        // From just outside where it comes out, at the ground, to past the face at the port's height: in along -outward.
        // A monumental entrance's passage runs level at its port's height, the opening's size, straight out through the wall.
        Vector3 start = new((float)mouth.WorldX + (nx * OutsideMetres), scale > 1f ? port.Y : (float)mouth.WorldY + StartAboveGround, (float)mouth.WorldZ + (nz * OutsideMetres));
        Vector3 end = port - new Vector3(nx * IntoBoxMetres, 0f, nz * IntoBoxMetres);
        float run = MathF.Abs(((end.X - start.X) * -nx) + ((end.Z - start.Z) * -nz));
        float wander = (((salt & 0xFFFF) / 65535f * 2f) - 1f) * Wander;
        int steps = Math.Max(1, (int)MathF.Ceiling(run / Step));
        Vector3[] path = new Vector3[steps + 1];
        for (int n = 0; n <= steps; n++)
        {
            float t = (float)n / steps;
            float aside = wander * MathF.Sin(MathF.PI * t);
            Vector3 straight = Vector3.Lerp(start, end, t);
            // Aside is across the heading: along z for a run in x, along x for a run in z.
            path[n] = straight + new Vector3(nz * aside, 0f, nx * aside);
        }

        // A mouth in a cliff has a lip of rock under its opening (#11386): the wall falls away under it, and a body stands there.
        Vector3? lip = mouth.Kind == UndergroundMouthKind.Cliff ? new Vector3((float)mouth.WorldX, 0f, (float)mouth.WorldZ) : null;
        return new CaveTendril(path, -nx, -nz, salt, scale, lip);
    }

    /// <summary>
    /// A sink's passage to a side port (R11330-1): straight from the sink, at the ground, to past the face at the port's height.
    /// The sink may stand anywhere about the box, so the run is stepped along whichever horizontal axis it covers more of; one
    /// that falls almost straight down is a shaft.
    /// </summary>
    private static CaveTendril SinkPassage(UndergroundBox box, UndergroundMouth mouth, ulong salt)
    {
        (int nx, int nz) = Outward(mouth.Face);
        Vector3 port = PortWorld(box, mouth);
        Vector3 start = new((float)mouth.WorldX, (float)mouth.WorldY + StartAboveGround, (float)mouth.WorldZ);
        Vector3 end = port - new Vector3(nx * IntoBoxMetres, 0f, nz * IntoBoxMetres);
        float dx = end.X - start.X, dz = end.Z - start.Z;
        bool alongX = MathF.Abs(dx) >= MathF.Abs(dz);
        float run = alongX ? MathF.Abs(dx) : MathF.Abs(dz);
        if (run < Step)
        {
            int down = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(end.Y - start.Y) / Step));
            Vector3[] shaft = new Vector3[down + 1];
            for (int n = 0; n <= down; n++) shaft[n] = Vector3.Lerp(start, end, (float)n / down);
            return new CaveTendril(shaft, 0, 0, salt);
        }

        int steps = Math.Max(1, (int)MathF.Ceiling(run / Step));
        Vector3[] path = new Vector3[steps + 1];
        for (int n = 0; n <= steps; n++) path[n] = Vector3.Lerp(start, end, (float)n / steps);
        return new CaveTendril(path, alongX ? Math.Sign(dx) : 0, alongX ? 0 : Math.Sign(dz), salt);
    }

    private static CaveTendril Sinkhole(UndergroundBox box, UndergroundMouth mouth, ulong salt)
    {
        float x = (float)box.OriginX + mouth.PortU, z = (float)box.OriginZ + mouth.PortV;
        float top = (float)mouth.WorldY + StartAboveGround, bottom = (float)box.TopY - SinkBelowRoof;
        int steps = Math.Max(1, (int)MathF.Ceiling((top - bottom) / Step));
        Vector3[] path = new Vector3[steps + 1];
        for (int n = 0; n <= steps; n++)
        {
            path[n] = new Vector3(x, top + ((bottom - top) * n / steps), z);
        }

        return new CaveTendril(path, 0, 0, salt);
    }
}
