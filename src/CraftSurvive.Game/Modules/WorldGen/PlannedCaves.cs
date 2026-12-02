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

        return new CaveTendril(path, -nx, -nz, salt, scale);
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
