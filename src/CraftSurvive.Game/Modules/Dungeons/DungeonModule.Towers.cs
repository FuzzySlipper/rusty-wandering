using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// The buried ancient towers in the walking session (#11254; design: wiki Combat and delving, "Buried ancient towers are a
/// vertical underground"). Each tower is a column of tiers under its mountain's summit, every tier a cave box built from the
/// ruin kit (<see cref="TowerTiers"/>). A tower's tiers are asked for, admitted, dressed and released as a planned system's
/// boxes are, but by how far the player is from each tier up and down as well as across: the player's own tier and its
/// neighbours, so a stair or a shaft is always climbed into a tier already there.
/// </summary>
internal sealed partial class DungeonModule
{
    /// <summary>A tier is asked for once the player is this near its box, in all three axes: their own tier and the next up and down.</summary>
    private const double TowerAskMetres = 96d;

    /// <summary>A tier further than this from the player, in all three axes, is let go: its box is the mountain again.</summary>
    private const double TowerReleaseMetres = 192d;

    /// <summary>The towers whose columns lie within reach of the player have their nearest tiers asked for, nearest first.</summary>
    private void AskForTowerTiers()
    {
        Vector3 feet = player.WorldFeetPosition;
        foreach (PlannedUnderground.PlacedTower tower in Underground.Towers)
        {
            if (Distance(tower.Tiers[0], feet) > PrefetchMetres) continue;
            foreach (CavePlacement tier in tower.Tiers.Where(t => !underCaves.ContainsKey(t.Key) && DistanceIn(t, feet) <= TowerAskMetres)
                .OrderBy(t => DistanceIn(t, feet)))
            {
                Ask(tier);
            }
        }
    }

    /// <summary>
    /// The ruin canyon structures (#11286, #11287) near the player have their boxes asked for by how far the player is from each
    /// in all three axes, as a tower's tiers are: the box the player is in and those beside it.
    /// </summary>
    private void AskForStructureBoxes()
    {
        Vector3 feet = player.WorldFeetPosition;
        foreach (PlannedUnderground.PlacedStructure structure in Underground.StructuresNearIfLaid(feet.X, feet.Z, PrefetchMetres))
        {
            foreach (CavePlacement box in structure.Boxes.Where(b => !underCaves.ContainsKey(b.Key) && DistanceIn(b, feet) <= TowerAskMetres)
                .OrderBy(b => DistanceIn(b, feet)))
            {
                Ask(box);
            }
        }
    }

    /// <summary>Asks for one structure box in the background: built from its plan, never stored (it is rebuilt each session).</summary>
    private UnderCave AskStructure(CavePlacement cave, StructureBox box)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"structure-{box.Structure.Site.Seed:x}-{box.Box.Index}");
        var content = terrain.Content;
        PlannedUnderground underground = Underground;
        Generator.Request(key, () =>
        {
            UndergroundCave ready = box.Structure.Megastructure is not null
                ? MegastructureBoxes.Prepare(box.Structure, box.Box.Index, cave, underground.Ground)
                : ExcavationBoxes.Prepare(box.Structure, box.Box.Index, cave, underground.Ground);
            CaveDressing.Preload(content, ready.Layout);
            return ready;
        });
        UnderCave asked = new() { Cave = cave, Key = key, Seed = box.Structure.Site.Seed, FromStore = false, Afresh = true };
        underCaves[cave.Key] = asked;
        lastCave = string.Create(CultureInfo.InvariantCulture, $"asked for {box.Structure.Id} box {box.Box.Index}");
        return asked;
    }

    /// <summary>Asks for one tower tier in the background: built from its plan, prepared as a cave is, never stored (it is rebuilt each session).</summary>
    private UnderCave AskTower(CavePlacement cave, TowerBox box)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"tower-{box.Tower.Seed:x}-{box.Tier.Index}");
        var content = terrain.Content;
        PlannedUnderground underground = Underground;
        Generator.Request(key, () =>
        {
            // The ground floor's gate leads out where the tower has an underway (#11260): waited for here, in the background.
            bool leadsOut = box.Tier.Index == 0 && underground.Towers.FirstOrDefault(t => t.Tower.Crown.Index == box.Tower.Crown.Index) is { } placed
                && underground.Underway(placed).Way is not null;
            UndergroundCave ready = TowerTiers.Prepare(box.Tower, box.Tier.Index, cave, leadsOut);
            CaveDressing.Preload(content, ready.Layout);
            return ready;
        });
        UnderCave asked = new() { Cave = cave, Key = key, Seed = box.Tower.Seed, FromStore = false, Afresh = true };
        underCaves[cave.Key] = asked;
        lastCave = string.Create(CultureInfo.InvariantCulture, $"asked for {CaveName(cave)}");
        return asked;
    }

    /// <summary>
    /// Whether a box is far enough from the player to let go: a tower's tier by all three axes (but never the one a resume is
    /// waiting to stand the player in), a cave's across the ground.
    /// </summary>
    private bool FarToRelease(CavePlacement cave, Vector3 feet)
    {
        if (!cave.IsBuilt) return Distance(cave, feet) > CaveReleaseMetres;
        if (resume is ResumeTarget waiting && !waiting.Placed
            && cave.InBox((long)MathF.Floor(waiting.Feet.X), (long)MathF.Floor(waiting.Feet.Y), (long)MathF.Floor(waiting.Feet.Z), out _, out _, out _))
        {
            return false;
        }

        return DistanceIn(cave, feet) > TowerReleaseMetres;
    }

    /// <summary>
    /// Assisted, for the towers (#11254): "status" reports each tower near and its tiers asked, ready, admitted and dressed;
    /// "goto:T" stands the player on the crown's highest storey of tower T, "goto:T:K" on the lowest walked storey of its tier K
    /// (through the resume's hold: the tier asked for, admitted and dressed first); "ground:T" on its ground floor; "free" lets go
    /// of the hold (by the summit it can wait on a chunk of sky the residency never keeps).
    /// </summary>
    internal string Tower(string command)
    {
        string[] words = command.Split([' ', ':', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyList<PlannedUnderground.PlacedTower> towers = Underground.Towers;
        if (words.Length == 0 || words[0] == "status")
        {
            return TowerReadout();
        }

        // By the summit the hold can wait on a chunk of open sky that is never kept: once the tier is dressed, let the player go.
        if (words[0] == "free")
        {
            string held = resume is null ? "nothing held" : ResumeReadout();
            resume = null;
            return $"freed ({held})";
        }

        if ((words[0] == "goto" || words[0] == "ground" || words[0] == "gate") && words.Length >= 2
            && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            if (index < 0 || index >= towers.Count)
            {
                return $"the world has towers 0..{towers.Count - 1}";
            }

            TowerInterior tower = towers[index].Tower;
            if (words[0] == "gate")
            {
                (int ox, int oz) = PlannedCaves.Outward(tower.Gate.Face);
                Vector3 outside = new(
                    (float)(tower.Gate.X + (ox * 2.2)),
                    (float)(tower.Gate.Y + 0.1),
                    (float)(tower.Gate.Z + (oz * 2.2)));
                float heading = (float)(Math.Atan2(-ox, oz) * 180d / Math.PI);
                steer = 0;
                resume = new ResumeTarget(outside, heading, $"{tower.Id}:gate-outside");
                AskAt(outside);
                HoldResume();
                return ResumeReadout();
            }

            int tier = words[0] == "ground" ? 0 : words.Length >= 3 && int.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) ? k : tower.Tiers.Count - 1;
            if (tier < 0 || tier >= tower.Tiers.Count)
            {
                return $"{tower.Id} has tiers 0..{tower.Tiers.Count - 1}";
            }

            Vector3 feet = TowerSpot(tower, tier);
            steer = 0;
            resume = new ResumeTarget(feet, 0f, $"{tower.Id}:{tier}");
            AskAt(feet);
            HoldResume();
            return ResumeReadout();
        }

        return "craft.tower status | goto:<tower>[:<tier>] | ground:<tower> | gate:<tower> | free";
    }

    /// <summary>The ruin canyons' structures (#11286, #11287): status, all, goto:N, hall:N, free (<see cref="DungeonDebugModule.CanyonStructure"/>).</summary>
    internal string CanyonStructureCommand(string command)
    {
        string[] words = command.Split([' ', ':', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Vector3 feet = player.WorldFeetPosition;
        if (words.Length == 0 || words[0] == "status" || words[0] == "all")
        {
            IEnumerable<PlannedUnderground.PlacedStructure> listed = words.Length > 0 && words[0] == "all"
                ? Underground.Structures : Underground.StructuresNearIfLaid(feet.X, feet.Z, PrefetchMetres * 4);
            System.Text.StringBuilder text = new("structures:");
            foreach (PlannedUnderground.PlacedStructure placed in listed)
            {
                CanyonStructure s = placed.Structure;
                double across = placed.Boxes.Min(b => Distance(b, feet));
                text.Append(CultureInfo.InvariantCulture,
                    $" {s.Id} city {s.Site.City} at {s.Site.OriginX},{s.Site.FootY},{s.Site.OriginZ} in {s.Site.InX},{s.Site.InZ} rise {s.Site.Rise} m {across:F0}m across");
                if (s.Excavation is ExcavationPlan e) text.Append(CultureInfo.InvariantCulture, $" (hall {e.HallHeight} m, {e.Buildings.Count} buildings)");
                // The diggers' water works above it (#11398): where its dam's gate stands (for craft.player.teleport), or why it has none.
                if (s.Water is DiggerWaterWorks w)
                {
                    text.Append(CultureInfo.InvariantCulture,
                        $" water: dam {w.Crest - w.Gate.Y:F0} m by {w.DamLength:F0} m at {w.Gate.X:F0},{w.Crest:F0},{w.Gate.Z:F0}, flume {w.FlumeMetres:F0} m in {w.Flume.Count} spans");
                }
                else if (s.Excavation is not null)
                {
                    text.Append(CultureInfo.InvariantCulture, $" no water: {s.NoWater}");
                }

                if (s.Megastructure is MegastructurePlan m) text.Append(CultureInfo.InvariantCulture, $" ({m.Kind}, {m.CellsIn}x{m.CellsAcross} cells, {m.Storeys} storeys, torn at {m.TornSillY} m)");
                if (across > PrefetchMetres) continue;
                int asked = placed.Boxes.Count(b => underCaves.ContainsKey(b.Key));
                int ready = placed.Boxes.Count(b => underCaves.TryGetValue(b.Key, out UnderCave? c) && c.Ready is not null);
                int admitted = placed.Boxes.Count(terrain.Caves.IsAdmitted);
                int dressed = placed.Boxes.Count(b => dressings.ContainsKey(b.Key));
                text.Append(CultureInfo.InvariantCulture, $" [boxes={placed.Boxes.Count} asked={asked} ready={ready} admitted={admitted} dressed={dressed}]");
            }

            return text.ToString();
        }

        if (words[0] == "free")
        {
            string held = resume is null ? "nothing held" : ResumeReadout();
            resume = null;
            return $"freed ({held})";
        }

        if ((words[0] == "goto" || words[0] == "hall") && words.Length >= 2
            && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            // Its index names its city: only that city's structures are laid out (on the update, once).
            BuriedCity? city = Underground.Cities.FirstOrDefault(c => c.Id == index / CanyonStructure.PerCityStride);
            PlannedUnderground.PlacedStructure? found = city is null ? null : Underground.StructuresOf(city).FirstOrDefault(p => p.Structure.Index == index);
            if (found is null) return $"no structure {index}: craft.canyon.structure all lists them";
            CanyonStructureSite site = found.Structure.Site;
            Vector3 spot;
            float heading;
            if (words[0] == "hall" && found.Structure.Boxes.FirstOrDefault(b => b.Role == StructureBoxRole.Hall) is StructureBoxPlan hall)
            {
                spot = site.ToWorld(hall.OffsetIn + 4, site.OldGroundY, 0.5);
            }
            else if (words[0] == "hall" && found.Structure.Megastructure is MegastructurePlan mega)
            {
                // Inside the torn storey, a few metres in from the face.
                spot = site.ToWorld(mega.TornFaceIn + StructureInsideTorn, mega.TornSillY, 0.5);
            }
            else
            {
                spot = found.Structure.ApproachStand;
            }

            // Facing into the wall: the frame's +x, as a resume's heading.
            heading = found.Structure.InwardHeading;
            steer = 0;
            resume = new ResumeTarget(spot, heading, found.Structure.Id);
            AskAt(spot);
            HoldResume();
            return ResumeReadout();
        }

        return "craft.canyon.structure status | all | goto:<id> | hall:<id> | free";
    }

    /// <summary>Where hall stands the player in a megastructure: this far in from its torn face.</summary>
    private const double StructureInsideTorn = 10;

    /// <summary>Where to stand in a tier: the ring room by the even flight's foot, on the tier's lowest walked storey (the crown's highest).</summary>
    private static Vector3 TowerSpot(TowerInterior tower, int index)
    {
        TowerTier tier = tower.Tiers[index];
        int storey = tier.Role == TowerTierRole.Ground ? tower.GroundStorey
            : tier.Role == TowerTierRole.Crown ? Math.Clamp(tier.FloorsStanding, 1, TowerInteriors.StoreysPerTier) - 1 : 0;
        if (tier.State == TowerTierState.Collapsed) storey = TowerInteriors.StoreysPerTier - 1;
        (double u, double v) = TowerLayout.Middle(TowerLayout.Ring[1]);
        return new Vector3((float)(tower.OriginX + u), (float)(tier.OriginY + TowerTiers.Walked(storey)), (float)(tower.OriginZ + v));
    }

    /// <summary>The towers near the player: their tiers asked for, ready, admitted and dressed, and what building each cost.</summary>
    internal string TowerReadout()
    {
        Vector3 feet = player.WorldFeetPosition;
        System.Text.StringBuilder text = new("towers:");
        foreach (PlannedUnderground.PlacedTower placed in Underground.Towers)
        {
            TowerInterior tower = placed.Tower;
            double across = Distance(placed.Tiers[0], feet);
            text.Append(CultureInfo.InvariantCulture, $" {tower.Id} at {tower.CentreX:F0},{tower.CentreZ:F0} {across:F0}m across");
            if (across > PrefetchMetres) continue;
            int asked = placed.Tiers.Count(t => underCaves.ContainsKey(t.Key));
            int ready = placed.Tiers.Count(t => underCaves.TryGetValue(t.Key, out UnderCave? c) && c.Ready is not null);
            int admitted = placed.Tiers.Count(terrain.Caves.IsAdmitted);
            int dressed = placed.Tiers.Count(t => dressings.ContainsKey(t.Key));
            CavePlacement nearest = placed.Tiers.OrderBy(t => DistanceIn(t, feet)).First();
            text.Append(CultureInfo.InvariantCulture,
                $" (in tier {nearest.Tower!.Tier.Index} {nearest.Tower.Tier.Role} {nearest.Tower.Tier.State}; tiers={placed.Tiers.Count} asked={asked} ready={ready} admitted={admitted} dressed={dressed}");
            foreach (CavePlacement t in placed.Tiers)
            {
                if (underCaves.TryGetValue(t.Key, out UnderCave? c) && Generator.Timing(c.Key) is (double g, double q))
                {
                    text.Append(CultureInfo.InvariantCulture, $" t{t.Tower!.Tier.Index}:{g:F0}+{q:F0}ms");
                }
            }

            // The cache (#11254): the plan's sealed Ancient container and its rarity, and whether the ground floor's tier holds it.
            TowerCache cache = tower.Cache;
            bool placedCache = underCaves.TryGetValue(placed.Tiers[0].Key, out UnderCave? ground) && ground.Ready is UndergroundCave groundReady
                && groundReady.Layout.Kit.Any(k => k.Piece == KitPiece.TowerCache);
            text.Append(CultureInfo.InvariantCulture,
                $" cache=sealed rarity={cache.Rarity} at {cache.X:F1},{cache.Y:F1},{cache.Z:F1} {(placedCache ? "placed" : "not built")} gate={tower.Gate.X:F1},{tower.Gate.Y:F1},{tower.Gate.Z:F1} face={tower.Gate.Face})");
        }

        return text.ToString();
    }
}
