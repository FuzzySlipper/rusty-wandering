using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Assisted, for the water and ice looks (#11276, #11277): where the dressed caves' lakes and pools are, frozen or live, and
/// a way to stand at one to look at it, so a look is judged up close rather than found on a walk.
/// </summary>
internal sealed partial class DungeonModule
{
    /// <summary>Where a pool is looked at from: this far back from its edge (a live one's shore), and this high above its surface to land.</summary>
    private const float PoolStandBack = 1.5f, PoolStandAbove = 0.6f;

    /// <summary>Heights over a pool's surface (metres) that must be open for a body to stand on or over it there.</summary>
    private static readonly float[] HeadroomSteps = [0.3f, 0.9f, 1.5f, 2.1f];

    /// <summary>
    /// list (the default): the dressed caves' lakes and pools; stand:&lt;cave&gt;:&lt;zone&gt;[:&lt;share&gt;] stands the player at one,
    /// at its edge or that share of the way in from it toward its middle (on the ice, or in the water), for where the edge has no room.
    /// </summary>
    internal string CaveWater(string spec)
    {
        DressedCave[] caves = [.. dressings.Values.Where(d => d.Cave.Ready is not null).OrderBy(d => d.Cave.Key, StringComparer.Ordinal)];
        string[] words = spec.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0] == "list")
        {
            StringBuilder text = new($"caves={caves.Length}");
            for (int c = 0; c < caves.Length; c++)
            {
                UnderCave cave = caves[c].Cave;
                DungeonLayout layout = cave.Ready!.Layout;
                string system = cave.Cave.Planned is PlannedBox planned ? $"{planned.System.Id} box {planned.Box.Index} {planned.System.Style}" : "landmark";
                text.Append(CultureInfo.InvariantCulture, $" | c{c} {system}{(layout.Frozen ? " frozen" : "")}");
                for (int z = 0; z < layout.WaterZones.Count; z++)
                {
                    WaterZone zone = layout.WaterZones[z];
                    if (zone.Kind is not (WaterZoneKind.Lake or WaterZoneKind.Pool) || zone.SurfaceColumns.Count == 0)
                    {
                        continue;
                    }

                    Vector2 centre = Centre(zone);
                    Vector3 world = cave.Cave.ToWorld(new Vector3(centre.X, zone.Surface, centre.Y));
                    text.Append(CultureInfo.InvariantCulture,
                        $" z{z} {zone.Kind}{(zone.Frozen ? " ice" : zone.Luminous ? " luminous" : "")} columns={zone.SurfaceColumns.Count} at {world.X:F1},{world.Y:F1},{world.Z:F1}");
                }
            }

            return text.ToString();
        }

        if (words[0] == "stand" && words.Length is 3 or 4
            && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < caves.Length
            && int.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int zoneIndex))
        {
            UnderCave cave = caves[index].Cave;
            IReadOnlyList<WaterZone> zones = cave.Ready!.Layout.WaterZones;
            if (zoneIndex < 0 || zoneIndex >= zones.Count || zones[zoneIndex].SurfaceColumns.Count == 0)
            {
                return $"c{index} has no zone {zoneIndex} with a surface";
            }

            WaterZone zone = zones[zoneIndex];
            Vector2 centre = Centre(zone);
            // The column farthest from its centre that a body stands in (a lake's edge often runs under the rock): on it for
            // ice, a little beyond it for live water (its shore); or that share of the way in from it.
            Func<Vector3, float>? shape = cave.Ready.Layout.Shape;
            bool Room(Vector2 c) => shape is null || HeadroomSteps.All(up => shape(new Vector3(c.X, zone.Surface + up, c.Y)) > 0f);
            Vector2[] roomy = [.. zone.SurfaceColumns.Where(Room)];
            if (roomy.Length == 0)
            {
                return $"c{index} z{zoneIndex}: no column of it has room to stand over it";
            }

            Vector2 edge = roomy.MaxBy(c => Vector2.DistanceSquared(c, centre));
            Vector2 outward = edge - centre;
            outward = outward.LengthSquared() > 0f ? Vector2.Normalize(outward) : Vector2.UnitX;
            float inward = words.Length == 4 && float.TryParse(words[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float share) ? Math.Clamp(share, 0f, 1f) : 0f;
            Vector2 stand = inward > 0f ? Vector2.Lerp(edge, centre, inward) : zone.Frozen || !Room(edge + (outward * PoolStandBack)) ? edge : edge + (outward * PoolStandBack);
            Vector3 feet = cave.Cave.ToWorld(new Vector3(stand.X, zone.Surface + PoolStandAbove, stand.Y));
            Vector3 across = cave.Cave.ToWorld(new Vector3(centre.X, zone.Surface, centre.Y)) - feet;
            float heading = (float)(Math.Atan2(across.X, -across.Z) * 180d / Math.PI);
            return Resume(string.Create(CultureInfo.InvariantCulture, $"at:{feet.X:F2},{feet.Y:F2},{feet.Z:F2},{heading:F0}"));
        }

        if (words[0] == "formation" && words.Length is 3 or 4
            && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int formationCave) && formationCave >= 0 && formationCave < caves.Length
            && int.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rank))
        {
            OvergrowthKind? kind = words.Length == 4 && Enum.TryParse(words[3], true, out OvergrowthKind named) ? named : null;
            return StandAtFormation(caves[formationCave].Cave, rank, kind);
        }

        if (words[0] == "stream" && words.Length == 3
            && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int streamCave) && streamCave >= 0 && streamCave < caves.Length
            && int.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int streamRank))
        {
            return StandOnStream(caves[streamCave].Cave, streamRank);
        }

        return "craft.cave.water list | stand:<cave>:<zone>[:<share inward>] | formation:<cave>:<rank>[:<kind>] | stream:<cave>:<rank> (numbers from the list)";
    }

    /// <summary>How far from a formation the player stands to look at it, and the bearings tried for room there.</summary>
    private const float FormationStandBack = 3f;
    private const int FormationBearings = 12;

    /// <summary>Stands the player a few metres from the cave's standing formation of that rank by size (0 the largest), facing it.</summary>
    private string StandAtFormation(UnderCave cave, int rank, OvergrowthKind? kind = null)
    {
        DungeonLayout layout = cave.Ready!.Layout;
        OvergrowthPlacement[] standing = [.. layout.Overgrowth
            .Where(p => kind is OvergrowthKind only ? p.Kind == only
                : p.Kind is OvergrowthKind.Stalagmite or OvergrowthKind.StalagmiteTall or OvergrowthKind.Column or OvergrowthKind.Flowstone)
            .OrderByDescending(p => p.Scale)];
        if (rank < 0 || rank >= standing.Length)
        {
            return $"the cave has {standing.Length} standing formations";
        }

        OvergrowthPlacement piece = standing[rank];
        Func<Vector3, float>? shape = layout.Shape;
        // Out from the face it grows on first (a wall's flowstone is seen from in front of it), then every bearing round it.
        Vector2 facing = new(piece.Out.X, piece.Out.Z);
        float outward = facing.LengthSquared() > 0.01f ? MathF.Atan2(facing.Y, facing.X) : 0f;
        for (int b = 0; b < FormationBearings; b++)
        {
            float angle = outward + (b * MathF.Tau / FormationBearings);
            Vector3 at = piece.At + new Vector3(MathF.Cos(angle) * FormationStandBack, 0f, MathF.Sin(angle) * FormationStandBack);
            if (shape is null || CaveDripFalls.FloorBelow(shape, at + (Vector3.UnitY * HeadroomSteps[^1])) is not float floorY)
            {
                continue;
            }

            Vector3 floor = at with { Y = floorY };
            if (!HeadroomSteps.All(up => shape(floor + (Vector3.UnitY * up)) > 0f))
            {
                continue;
            }

            Vector3 feet = cave.Cave.ToWorld(floor + (Vector3.UnitY * PoolStandAbove));
            Vector3 toward = cave.Cave.ToWorld(piece.At) - feet;
            float heading = (float)(Math.Atan2(toward.X, -toward.Z) * 180d / Math.PI);
            Vector3 pieceAt = cave.Cave.ToWorld(piece.At);
            return string.Create(CultureInfo.InvariantCulture, $"{piece.Kind} scale {piece.Scale:F2} at {pieceAt.X:F2},{pieceAt.Y:F2},{pieceAt.Z:F2}: ") + Resume(string.Create(CultureInfo.InvariantCulture, $"at:{feet.X:F2},{feet.Y:F2},{feet.Z:F2},{heading:F0}"));
        }

        return $"{piece.Kind}: no room to stand {FormationStandBack} m from it";
    }

    /// <summary>read: each dressed cave's live water and the drips so far; drips:on|off, trickles:on|off: the study switches.</summary>
    internal string LiveWater(string spec)
    {
        string[] words = spec.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // streamlook:<view>,<ripples>,<streaks>,<from> tunes the floor water's look live (a study's; blank keeps a value).
        if (words.Length == 2 && words[0] == "streamlook")
        {
            float?[] v = [.. words[1].Split(',').Select(t => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : (float?)null)];
            return CaveStreams.Tune(v.ElementAtOrDefault(0), v.ElementAtOrDefault(1), v.ElementAtOrDefault(2), v.ElementAtOrDefault(3));
        }

        if (words.Length == 2 && words[1] is "on" or "off")
        {
            bool on = words[1] == "on";
            if (words[0] == "drips")
            {
                DripsShown = on;
            }
            else if (words[0] == "trickles")
            {
                DungeonOvergrowth.TricklesShown = on;
            }
            else if (words[0] == "streams")
            {
                CaveStreams.Shown = on;
            }
            else if (words[0] == "drains")
            {
                Water.DrainStreamways.Shown = on;
            }
            else
            {
                return "craft.cave.livewater read | drips:on|off | trickles:on|off | streams:on|off | drains:on|off";
            }
        }

        StringBuilder text = new($"drips={(DripsShown ? "on" : "off")} trickles={(DungeonOvergrowth.TricklesShown ? "on" : "off")} streams={(CaveStreams.Shown ? "on" : "off")} drains={(Water.DrainStreamways.Shown ? "on" : "off")} {drips?.Readout ?? "drips: none yet"}");
        foreach (DressedCave dressed in dressings.Values.Where(d => d.Cave.Ready is not null).OrderBy(d => d.Cave.Key, StringComparer.Ordinal))
        {
            string system = dressed.Cave.Cave.Planned is PlannedBox planned ? $"{planned.System.Id} box {planned.Box.Index} {planned.System.Style}" : "landmark";
            text.Append(CultureInfo.InvariantCulture, $" | {system} {CaveDrips.Of(dressed.Cave.Ready!.Layout, dressed.Cave.Cave)} dripSites={dressed.Drips.Length} streamFloors={dressed.Cave.Ready!.Layout.StreamFloors.Count} slot={dressed.Dressing.Slot} meshes={dressed.Dressing.MeshCount}");
        }

        return text.ToString();
    }

    /// <summary>Stands the player on the running floor of that rank by its flow (0 the strongest), facing the way it runs.</summary>
    private string StandOnStream(UnderCave cave, int rank)
    {
        StreamFloor[] floors = [.. cave.Ready!.Layout.StreamFloors.OrderByDescending(f => f.Flow)];
        if (rank < 0 || rank >= floors.Length)
        {
            return $"the cave has {floors.Length} running floors";
        }

        StreamFloor floor = floors[rank];
        float middle = StreamFloor.Step * (StreamFloor.Samples - 1) * 0.5f;
        float h = floor.Heights[(StreamFloor.Samples * StreamFloor.Samples) / 2];
        Vector3 feet = cave.Cave.ToWorld(new Vector3(floor.Corner.X + middle, (float.IsNaN(h) ? floor.Corner.Y : h) + PoolStandAbove, floor.Corner.Z + middle));
        Vector3 ahead = cave.Cave.ToWorld(new Vector3(floor.Corner.X + middle + floor.Way.X, floor.Corner.Y, floor.Corner.Z + middle + floor.Way.Y)) - cave.Cave.ToWorld(new Vector3(floor.Corner.X + middle, floor.Corner.Y, floor.Corner.Z + middle));
        float heading = (float)(Math.Atan2(ahead.X, -ahead.Z) * 180d / Math.PI);
        return string.Create(CultureInfo.InvariantCulture, $"flow {floor.Flow:F2}: ") + Resume(string.Create(CultureInfo.InvariantCulture, $"at:{feet.X:F2},{feet.Y:F2},{feet.Z:F2},{heading:F0}"));
    }

    private static Vector2 Centre(WaterZone zone) => zone.SurfaceColumns.Aggregate(Vector2.Zero, (sum, c) => sum + c) / zone.SurfaceColumns.Count;
}
