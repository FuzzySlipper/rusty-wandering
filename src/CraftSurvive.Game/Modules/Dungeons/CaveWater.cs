using System.Numerics;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>What a cave's flooded place is in play (#10094; owner, 2026-10-20: water in caves is mood and variety, rarely traversal).</summary>
internal enum WaterZoneKind
{
    /// <summary>A wide body of still water with one open surface: real water.</summary>
    Lake,

    /// <summary>A small, shallow body of still water: real water.</summary>
    Pool,

    /// <summary>
    /// A flooded passage joining two parts of the cave (its surface broken into two or more mouths): where a cave diver
    /// would dive through, the cave holds a heavy mist instead of water.
    /// </summary>
    MistSump,
}

/// <summary>A drip in a cave (#11277): the tip of a stalactite or straw a drop leaves, how far it falls, and whether onto still water.</summary>
internal readonly record struct DripFall(Vector3 Tip, float Fall, bool OnWater);

/// <summary>
/// Where a cave's drops fall (#11277), found as it is generated (off the update): from the tip of each stalactite and straw
/// to the floor under it, found through the cave's shape, or to a still pool's surface over that floor. CaveDrips lets them
/// fall near the player.
/// </summary>
internal static class CaveDripFalls
{
    /// <summary>KarstCave's stalactite lengths (metres, at scale 1) and a straw's, so a drop leaves a piece's tip.</summary>
    private const float StalactiteLength = 1.2f, StalactiteLongLength = 2.6f, StrawLength = 0.35f;

    /// <summary>A drop falls at least this far; a tip nearer its floor drips onto a stalagmite's top, which this leaves out.</summary>
    private const float LeastFall = 0.4f;

    /// <summary>
    /// Where a cave's drops fall (#11277), found as it is generated (off the update): from the tip of each stalactite and straw
    /// to the floor under it, found through the cave's shape, or to a still pool's surface over that floor.
    /// </summary>
    internal static IReadOnlyList<DripFall> Of(IEnumerable<OvergrowthPlacement> overgrowth, IReadOnlyList<WaterZone> zones, Func<Vector3, float> shape)
    {
        WaterZone[] pools = [.. zones.Where(z => z.Kind is WaterZoneKind.Lake or WaterZoneKind.Pool)];
        List<DripFall> falls = [];
        foreach (OvergrowthPlacement piece in overgrowth)
        {
            float length = piece.Kind switch
            {
                OvergrowthKind.Stalactite => StalactiteLength,
                OvergrowthKind.StalactiteLong => StalactiteLongLength,
                OvergrowthKind.Straws => StrawLength,
                _ => 0f,
            };
            if (length <= 0f || FloorBelow(shape, piece.At - new Vector3(0f, (length * piece.Scale) + (LeastFall * 0.5f), 0f)) is not float floor)
            {
                continue;
            }

            Vector3 tip = piece.At - new Vector3(0f, length * piece.Scale, 0f);
            float lands = floor;
            bool onWater = false;
            foreach (WaterZone pool in pools)
            {
                if (pool.Surface > lands && pool.Surface < tip.Y && pool.BedUnder(tip with { Y = pool.Surface - 0.5f }) is not null)
                {
                    lands = pool.Surface;
                    onWater = true;
                }
            }

            if (tip.Y - lands >= LeastFall)
            {
                falls.Add(new DripFall(tip, tip.Y - lands, onWater));
            }
        }

        return falls;
    }

    /// <summary>How finely, and how far at most, the floor under a point is sought through a cave's shape (metres).</summary>
    private const float FloorStep = 0.25f, FloorSearch = 40f;

    /// <summary>The floor under a point through a cave's shape (open above 0): where it first closes going down, or null within reach.</summary>
    internal static float? FloorBelow(Func<Vector3, float> shape, Vector3 p)
    {
        for (float down = 0f; down <= FloorSearch; down += FloorStep)
        {
            if (shape(p - new Vector3(0f, down, 0f)) <= 0f)
            {
                return p.Y - down + (FloorStep * 0.5f);
            }
        }

        return null;
    }

}

/// <summary>
/// A floor water runs over (#11277): one of the cave's 2 m water cells its last flowing era's stream ran through, on the
/// passage floor there. <see cref="Corner"/> is the cell's low corner at its floor's height, <see cref="Way"/> the way the
/// water runs (across the ground, unit), <see cref="Flow"/> its share of the cave's strongest stream (0..1), and
/// <see cref="Heights"/> the floor's height at <see cref="Samples"/> by <see cref="Samples"/> points <see cref="Step"/> apart
/// over the cell (x fastest; NaN where a wall stands instead), so the water lies on the floor.
/// </summary>
internal sealed record StreamFloor(Vector3 Corner, Vector2 Way, float Flow, float[] Heights)
{
    internal const int Samples = 5;
    internal const float Step = 0.5f;
}

/// <summary>
/// One flooded place of a cave, as the level data every later pass reads (enemy placement and respawning, lighting, sound,
/// route checks), in layout metres: its kind, the height of its water's surface, the 1 m cells it fills, the columns of
/// its open surface (each mouth for a sump), and for a sump a path through it from one mouth to the next.
/// </summary>
/// <param name="Luminous">Still water deep in the dark that glows of the life in it (#10129): its surface lit from within, with a light of its own.</param>
/// <param name="Frozen">Still water an ice system's cold froze (#11234): its surface is ice, drawn as ice and walked on, not swum in.</param>
internal sealed record WaterZone(WaterZoneKind Kind, float Surface, IReadOnlySet<int> Cells, IReadOnlyList<Vector2> SurfaceColumns,
    IReadOnlyList<Vector3> Mouths, IReadOnlyList<Vector3> Path, bool Luminous = false, bool Frozen = false)
{
    /// <summary>The 1 m cell key of a place (layouts span at most 1024 m on a side).</summary>
    internal static int CellKey(Vector3 p) => (int)MathF.Floor(p.X) + ((int)MathF.Floor(p.Y) * CellSpan) + ((int)MathF.Floor(p.Z) * CellSpan * CellSpan);

    private const int CellSpan = 1024;

    /// <summary>The lowest 1 m cell of the zone in each column (its bed there), found once when first asked for.</summary>
    private Dictionary<(int X, int Z), int>? beds;

    /// <summary>The zone's bed (the bottom of its lowest cell) under a place in layout metres, or null where the zone is not.</summary>
    internal float? BedUnder(Vector3 p)
    {
        if (beds is null)
        {
            beds = [];
            foreach (int key in Cells)
            {
                int x = key % CellSpan, y = key / CellSpan % CellSpan, z = key / (CellSpan * CellSpan);
                beds[(x, z)] = beds.TryGetValue((x, z), out int lowest) ? Math.Min(lowest, y) : y;
            }
        }

        return beds.TryGetValue(((int)MathF.Floor(p.X), (int)MathF.Floor(p.Z)), out int bed) ? bed : null;
    }

    /// <summary>Whether a place in layout metres lies in the zone.</summary>
    internal bool Contains(Vector3 p) => p.X >= 0f && p.Y >= 0f && p.Z >= 0f && Cells.Contains(CellKey(p));
}
