using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// An ancient tower's gate (#11260; Patch: worked from inside only, a one-way way out onto the underway): the shell sealing its
/// doorway on the ground floor is the Ancients' masonry, which no edit changes from outside. From inside a tower that has an
/// underway, digging at the shell opens all of it at once, as one edit (its cells join the dig, as a felled tree's trunk does),
/// recorded in the overlay like any edit, so it stays open. A tower with no underway keeps its gate sealed from both sides.
/// </summary>
internal sealed class TowerGates(Func<PlannedUnderground> underground, Func<Vector3> playerFeet)
{
    private readonly Dictionary<int, Shell> shells = [];
    private readonly Lock shellsLock = new();

    /// <summary>A tower's gate shell in the world: its cells, the box of them, and the plane between the tower and outside.</summary>
    private sealed record Shell(PlannedUnderground.PlacedTower Tower, HashSet<VoxelAddress> Cells, VoxelAddress Minimum, VoxelAddress Maximum)
    {
        internal bool Holds(VoxelAddress cell) =>
            cell.X >= Minimum.X && cell.X <= Maximum.X && cell.Y >= Minimum.Y && cell.Y <= Maximum.Y && cell.Z >= Minimum.Z && cell.Z <= Maximum.Z
            && Cells.Contains(cell);
    }

    /// <summary>The whole shell of every gate an edit digs at from inside a tower with an underway: the gate opens at once.</summary>
    internal IReadOnlyList<TerrainVoxelEdit> Dependents(IReadOnlyList<TerrainVoxelEdit> edits)
    {
        List<TerrainVoxelEdit> opened = [];
        foreach (Shell shell in Touched(edits))
        {
            if (!Opens(shell) || !edits.Any(e => e.Material == TerrainConstants.EmptyMaterial && shell.Holds(e.Address))) continue;
            opened.AddRange(shell.Cells.Select(c => new TerrainVoxelEdit(c, TerrainConstants.EmptyMaterial)));
        }

        return opened;
    }

    /// <summary>The first shell cell an edit would change that may not be changed from where the player stands, or null.</summary>
    internal VoxelAddress? Unyielding(IReadOnlyList<TerrainVoxelEdit> edits)
    {
        foreach (Shell shell in Touched(edits))
        {
            if (Opens(shell)) continue;
            foreach (TerrainVoxelEdit edit in edits)
            {
                if (shell.Holds(edit.Address)) return edit.Address;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the shell gives way to the player now: their tower has an underway (planned already; until then the gate holds)
    /// and they stand inside it, on the ground floor's side of the shell.
    /// </summary>
    private bool Opens(Shell shell)
    {
        return underground().UnderwayIfPlanned(shell.Tower) is (true, TowerUnderway) && Inside(shell.Tower.Tower, playerFeet());
    }

    /// <summary>
    /// Whether a point stands inside a tower on its gate's side: in its ground floor tier's box and short of the shell's near face,
    /// not in the way out behind it.
    /// </summary>
    internal static bool Inside(TowerInterior tower, Vector3 feet)
    {
        TowerTier ground = tower.Tiers[0];
        double ox = Math.Floor(tower.OriginX), oy = Math.Floor(ground.OriginY), oz = Math.Floor(tower.OriginZ);
        bool inColumn = feet.X >= ox && feet.X < ox + CavePlacement.SizeX && feet.Z >= oz && feet.Z < oz + CavePlacement.SizeZ
            && feet.Y >= oy && feet.Y < oy + CavePlacement.SizeY;
        (_, (int X, int Z) outward, int plane) = TowerTiers.GateShell(tower);
        // A cell's outward coordinate is its near face's where the tower faces +; past the cell where it faces -.
        double nearFace = (outward.X * ox) + (outward.Z * oz) + plane + (outward.X + outward.Z < 0 ? -1 : 0);
        return inColumn && (outward.X * feet.X) + (outward.Z * feet.Z) < nearFace;
    }

    /// <summary>The gate shells an edit's cells fall in.</summary>
    private IEnumerable<Shell> Touched(IReadOnlyList<TerrainVoxelEdit> edits)
    {
        foreach (PlannedUnderground.PlacedTower tower in underground().Towers)
        {
            CavePlacement ground = tower.Tiers[0];
            if (!edits.Any(e => ground.InBox(e.Address.X, e.Address.Y, e.Address.Z, out _, out _, out _))) continue;
            Shell shell = ShellOf(tower);
            if (edits.Any(e => shell.Holds(e.Address))) yield return shell;
        }
    }

    private Shell ShellOf(PlannedUnderground.PlacedTower tower)
    {
        lock (shellsLock)
        {
            if (shells.TryGetValue(tower.Tower.Crown.Index, out Shell? known)) return known;
            (IReadOnlyList<(int X, int Y, int Z)> local, _, _) = TowerTiers.GateShell(tower.Tower);
            long ox = (long)Math.Floor(tower.Tower.OriginX), oy = (long)Math.Floor(tower.Tower.Tiers[0].OriginY), oz = (long)Math.Floor(tower.Tower.OriginZ);
            HashSet<VoxelAddress> cells = [.. local.Select(c => new VoxelAddress(ox + c.X, oy + c.Y, oz + c.Z))];
            VoxelAddress min = new(cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z));
            VoxelAddress max = new(cells.Max(c => c.X), cells.Max(c => c.Y), cells.Max(c => c.Z));
            Shell shell = new(tower, cells, min, max);
            shells[tower.Tower.Crown.Index] = shell;
            return shell;
        }
    }
}
