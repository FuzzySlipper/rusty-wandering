using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// What a planned system's box is generated with (#11219), from the plan alone so the walking session and the authoring tools
/// generate the same box: its seed, the setting (the system's climate, the box's depth), and the karst generator's switches -
/// a port on each face a link or a side mouth crosses, the way in under a sinkhole, the water table, and the spring led toward
/// the system's outlet (its resurgence's box, else its lowest), so the water runs the way the plan drains.
/// </summary>
internal static class PlannedCaveSettings
{
    /// <summary>A side mouth's port: as wide as a tendril's section reaches.</summary>
    internal const float MouthPortRadius = 2.4f;

    /// <summary>The label a link's port goes by on a box (KarstCave reports its route under it).</summary>
    internal static string LinkLabel(int link, int from, int to) => $"L{link}:{from}->{to}";

    /// <summary>The label a trunk's port goes by (#11260).</summary>
    internal static string TrunkLabel(int trunk) => $"T{trunk}";

    /// <summary>The label a mouth's port goes by.</summary>
    internal static string MouthLabel(int mouth) => $"M{mouth}";

    /// <summary>The seed and setting box <paramref name="boxIndex"/> of a system is generated with, for what needs no more of it.</summary>
    internal static (ulong Seed, CaveSetting Setting) Identity(UndergroundSystem system, int boxIndex)
    {
        UndergroundBox box = system.Boxes[boxIndex];
        return (box.BoxSeed, new CaveSetting(system.Temperature, system.Moisture, box.DepthBelowSurface));
    }

    /// <summary>
    /// The seed, setting and switches box <paramref name="boxIndex"/> of a system is generated with, on the walked ground
    /// <paramref name="ground"/> as the world stands (<see cref="PlannedUnderground.Surface"/>, the karst on it): the box's overburden comes from it.
    /// </summary>
    internal static (ulong Seed, CaveSetting Setting, KarstCave.Settings Settings) For(UndergroundSystem system, int boxIndex, KarstCave.Settings basis,
        Func<double, double, double> ground)
    {
        (ulong seed, CaveSetting setting, KarstCave.Settings settings) = Switches(system, boxIndex, basis);
        // The ground over it and the beds it lies in (#11332).
        return (seed, setting, settings with { Overburden = Overburden(system, system.Boxes[boxIndex], ground) });
    }

    /// <summary>
    /// <see cref="For"/> without the overburden, which takes some milliseconds of ground sampling: what the walking session asks
    /// for a box with on the update, the overburden added where the box is generated.
    /// </summary>
    internal static (ulong Seed, CaveSetting Setting, KarstCave.Settings Settings) Switches(UndergroundSystem system, int boxIndex, KarstCave.Settings basis)
    {
        UndergroundBox box = system.Boxes[boxIndex];
        Dictionary<int, List<KarstCave.BoundaryPort>> ports = PortsByBox(system);
        Vector2? wayIn = null;
        foreach (UndergroundMouth m in system.Mouths)
        {
            if (m.BoxIndex == boxIndex && m.Face == UndergroundFace.PosY)
            {
                wayIn ??= new Vector2(m.PortU, m.PortV);
            }
        }

        KarstCave.Settings settings = basis with
        {
            ChunksX = box.ChunksX,
            ChunksY = box.ChunksY,
            ChunksZ = box.ChunksZ,
            Underground = true,
            WayIn = wayIn,
            BoundaryPorts = ports[boxIndex],
            WaterTableTarget = box.WaterTableLocalY,
            SpringAt = SpringAt(system, boxIndex, ports),
            // Every route walkable for a body with weight (#10908), a one-box system's with no ports too.
            WalkerCarve = true,
            // The system's style weighs what the cave draws (#11234), and an ice system freezes near the cold.
            Style = system.Style switch
            {
                UndergroundStyle.ActiveRiver => KarstCave.CaveStyle.ActiveRiver,
                UndergroundStyle.Relict => KarstCave.CaveStyle.Relict,
                UndergroundStyle.Hypogene => KarstCave.CaveStyle.Hypogene,
                _ => KarstCave.CaveStyle.Ice,
            },
            Frozen = Frozen(system, boxIndex),
            // A monumental entrance (#11249): the box's ruin is seated at it, the hall behind the opening.
            GateAt = Gate(system, boxIndex, ports),
            // A collapse opens it to the sky (#11331): the plan's shaft, in the box's metres.
            Opening = box.Opening is UndergroundOpening o
                ? new KarstCave.SkyOpening((float)(o.X - box.OriginX), (float)(o.Z - box.OriginZ), o.Radius, (float)(o.FloorY - box.OriginY), o.PhaseA, o.PhaseB)
                : null,
        };
        (ulong seed, CaveSetting setting) = Identity(system, boxIndex);
        return (seed, setting, settings);
    }

    /// <summary>The beds' dip under the world (#11332): level, as the world's strata lie (<see cref="CanyonStrata"/>).</summary>
    internal static readonly Vector2 BedDip = Vector2.Zero;

    /// <summary>How far past its box the overburden's ceiling is read, in metres: room to interpolate at the box's sides.</summary>
    internal const int OverburdenMarginMetres = 4;

    /// <summary>
    /// The ground and rock over and round a box (#11332), pure functions of the plan and the terrain recipe: the ceiling at each
    /// column over the box and a margin - the walked ground's rounded height, as the chunks' columns stand, less the rock
    /// <see cref="CavePlacement.RoofMetres"/> the overworld keeps over every cave - and the partings of the beds it lies in.
    /// The beds are the world's strata (<see cref="CanyonStrata"/>, as a canyon's wall shows them at the same heights), each split
    /// into beds of the limestone's own thickness (every planned cave is in karst country), and lie level as the strata do.
    /// </summary>
    internal static KarstCave.Overburden Overburden(UndergroundSystem system, UndergroundBox box, Func<double, double, double> ground)
    {
        int margin = OverburdenMarginMetres;
        int sideX = (box.ChunksX * 16) + (2 * margin), sideZ = (box.ChunksZ * 16) + (2 * margin);
        float[] ceiling = new float[sideX * sideZ];
        long x0 = (long)Math.Floor(box.OriginX) - margin, z0 = (long)Math.Floor(box.OriginZ) - margin;
        Parallel.For(0, sideZ, z =>
        {
            for (int x = 0; x < sideX; x++)
            {
                double surface = Math.Round(ground(x0 + x, z0 + z), MidpointRounding.AwayFromZero);
                ceiling[(z * sideX) + x] = (float)(surface - CavePlacement.RoofMetres - box.OriginY);
            }
        });

        return new KarstCave.Overburden(margin, sideX, sideZ, ceiling, Partings(box.OriginY, box.ChunksY * 16f), BedDip, Passes(system, box), CavePlacement.RoofMetres);
    }

    /// <summary>
    /// Where the overworld's tendrils hold their air through the seal into a box (#11332 R11332-3): every segment of its placement's
    /// tendrils (its mouths' and trunks', PlannedCaves) that comes within reach of it, in box metres, with each tendril's inner radius.
    /// </summary>
    internal static IReadOnlyList<(Vector3 A, Vector3 B, float Radius)> Passes(UndergroundSystem system, UndergroundBox box)
    {
        CavePlacement placement = PlannedCaves.Placements(system)[box.Index];
        Vector3 origin = new((float)box.OriginX, (float)box.OriginY, (float)box.OriginZ);
        Vector3 size = new(box.ChunksX * 16f, box.ChunksY * 16f, box.ChunksZ * 16f);
        List<(Vector3, Vector3, float)> passes = [];
        foreach (CaveTendril tendril in placement.Tendrils)
        {
            float radius = tendril.InnerRadius;
            for (int i = 0; i + 1 < tendril.Path.Count; i++)
            {
                Vector3 a = tendril.Path[i] - origin, b = tendril.Path[i + 1] - origin;
                Vector3 low = Vector3.Min(a, b) - new Vector3(radius), high = Vector3.Max(a, b) + new Vector3(radius);
                if (high.X < 0 || high.Y < 0 || high.Z < 0 || low.X > size.X || low.Y > size.Y || low.Z > size.Z) continue;
                passes.Add((a, b, radius));
            }
        }

        return passes;
    }

    /// <summary>
    /// The partings over a box's height (box metres, from the bottom up): every boundary of the world's strata, and within each
    /// stratum the splits that make beds of about the limestone's thickness.
    /// </summary>
    internal static float[] Partings(double originY, float height)
    {
        double bedMetres = RockKinds.Of(RockKind.Limestone).BedMetres;
        List<float> partings = [];
        for (int formation = CanyonStrata.FormationAt(originY); formation <= CanyonStrata.FormationAt(originY + height); formation++)
        {
            foreach (CanyonStrata.Bed bed in CanyonStrata.Formation(formation))
            {
                int splits = Math.Max(1, (int)Math.Round(bed.Thickness / bedMetres));
                for (int i = 0; i < splits; i++)
                {
                    double at = bed.Bottom + (bed.Thickness * i / splits) - originY;
                    if (at > 0 && at < height) partings.Add((float)at);
                }
            }
        }

        return [.. partings];
    }

    /// <summary>
    /// Whether a box of an ice system holds frozen water (#11234): a cold trap, as real ice caves are. The cold air sinks in and
    /// stays in its top level and in the boxes its mouths open from; deeper levels away from the mouths are ordinary rock.
    /// </summary>
    internal static bool Frozen(UndergroundSystem system, int boxIndex) =>
        system.Style == UndergroundStyle.Ice
        && (system.Boxes[boxIndex].GridY == system.Boxes.Max(b => b.GridY) || system.Mouths.Any(m => m.BoxIndex == boxIndex));

    /// <summary>Where a box's monumental entrance opens (its port's anchor, metres across the box), or null for none (#11249).</summary>
    private static Vector3? Gate(UndergroundSystem system, int boxIndex, Dictionary<int, List<KarstCave.BoundaryPort>> ports)
    {
        int gate = system.Mouths.ToList().FindIndex(m => m.Monumental && m.BoxIndex == boxIndex);
        if (gate < 0) return null;
        UndergroundBox box = system.Boxes[boxIndex];
        return ports[boxIndex].First(p => p.Label == MouthLabel(gate)).AnchorPoint(box.ChunksX * 16f, box.ChunksY * 16f, box.ChunksZ * 16f);
    }

    /// <summary>Every box's ports: each link's on both its boxes, each side mouth's on its own.</summary>
    internal static Dictionary<int, List<KarstCave.BoundaryPort>> PortsByBox(UndergroundSystem system)
    {
        Dictionary<int, List<KarstCave.BoundaryPort>> ports = system.Boxes.ToDictionary(b => b.Index, _ => new List<KarstCave.BoundaryPort>());
        for (int i = 0; i < system.Links.Count; i++)
        {
            UndergroundLink l = system.Links[i];
            UndergroundBox a = system.Boxes[l.FromBox], b = system.Boxes[l.ToBox];
            (float ua, float va, float ub, float vb) = l.Local(a, b);
            ports[l.FromBox].Add(new KarstCave.BoundaryPort((KarstCave.BoxFace)l.FromFace, ua, va, l.RadiusMetres, l.WaterLevelWorldY - (float)a.OriginY, l.SeamSeed, LinkLabel(i, l.FromBox, l.ToBox)));
            ports[l.ToBox].Add(new KarstCave.BoundaryPort((KarstCave.BoxFace)l.ToFace, ub, vb, l.RadiusMetres, l.WaterLevelWorldY - (float)b.OriginY, l.SeamSeed, LinkLabel(i, l.ToBox, l.FromBox)));
        }

        for (int i = 0; i < system.Trunks.Count; i++)
        {
            UndergroundTrunkEnd t = system.Trunks[i];
            UndergroundBox box = system.Boxes[t.BoxIndex];
            ports[t.BoxIndex].Add(new KarstCave.BoundaryPort((KarstCave.BoxFace)t.Face, t.PortU, t.PortV, t.Radius, box.WaterTableLocalY,
                box.BoxSeed ^ (ulong)(0xC0 + i), TrunkLabel(i)));
        }

        for (int i = 0; i < system.Mouths.Count; i++)
        {
            UndergroundMouth m = system.Mouths[i];
            if (m.Face == UndergroundFace.PosY)
            {
                continue;
            }

            UndergroundBox box = system.Boxes[m.BoxIndex];
            float radius = m.Monumental ? UndergroundPlanner.PlannedGateRadius : MouthPortRadius;
            ports[m.BoxIndex].Add(new KarstCave.BoundaryPort((KarstCave.BoxFace)m.Face, m.PortU, m.PortV, radius, box.WaterTableLocalY, box.BoxSeed ^ (ulong)(0xA0 + i), MouthLabel(i)));
        }

        return ports;
    }

    /// <summary>The system's outlet: its resurgence's box, else its lowest box (the first of the lowest).</summary>
    internal static int Outlet(UndergroundSystem system) =>
        system.Mouths.FirstOrDefault(m => m.Kind == UndergroundMouthKind.Resurgence && m.Face != UndergroundFace.PosY)?.BoxIndex
        ?? system.Boxes.OrderBy(b => b.OriginY).ThenBy(b => b.Index).First().Index;

    /// <summary>Where a box's water leaves it: its resurgence port at the outlet, else its port toward the outlet; null for chance's.</summary>
    private static Vector2? SpringAt(UndergroundSystem system, int boxIndex, Dictionary<int, List<KarstCave.BoundaryPort>> ports)
    {
        int outlet = Outlet(system);
        Dictionary<int, int> hops = new() { [outlet] = 0 };
        Queue<int> frontier = new([outlet]);
        while (frontier.TryDequeue(out int at))
        {
            foreach (UndergroundLink l in system.Links)
            {
                int other = l.FromBox == at ? l.ToBox : l.ToBox == at ? l.FromBox : -1;
                if (other >= 0 && hops.TryAdd(other, hops[at] + 1)) frontier.Enqueue(other);
            }
        }

        UndergroundBox box = system.Boxes[boxIndex];
        float sx = box.ChunksX * 16f, sy = box.ChunksY * 16f, sz = box.ChunksZ * 16f;
        if (boxIndex == outlet)
        {
            int resurgence = system.Mouths.ToList().FindIndex(m => m.Kind == UndergroundMouthKind.Resurgence && m.BoxIndex == boxIndex && m.Face != UndergroundFace.PosY);
            if (resurgence < 0) return null;
            Vector3 a = ports[boxIndex].First(p => p.Label == MouthLabel(resurgence)).AnchorPoint(sx, sy, sz);
            return new Vector2(a.X, a.Z);
        }

        if (!hops.TryGetValue(boxIndex, out int mine))
        {
            return null;
        }

        for (int i = 0; i < system.Links.Count; i++)
        {
            UndergroundLink l = system.Links[i];
            int other = l.FromBox == boxIndex ? l.ToBox : l.ToBox == boxIndex ? l.FromBox : -1;
            if (other >= 0 && hops.GetValueOrDefault(other, int.MaxValue) < mine)
            {
                string label = LinkLabel(i, boxIndex, other);
                Vector3 a = ports[boxIndex].First(p => p.Label == label).AnchorPoint(sx, sy, sz);
                return new Vector2(a.X, a.Z);
            }
        }

        return null;
    }
}
