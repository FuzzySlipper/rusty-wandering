using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// An ancient tower's gate (#11260; Patch: worked from inside only, a one-way way out onto the underway) and Ancient
/// masonry hardness classification (#11289): tower walls, ruin stone, megastructure walls, and gate shells
/// carry <see cref="MaterialHardness.Unbreakable"/> so no dig, brush, or blast nicks them. From inside a tower that
/// has an underway, pressing Use (<c>E</c> / controller <c>X</c>, #11308, #12727) while aiming at the gate shell
/// opens all of it at once, as one edit, recorded in the overlay so it stays open.
/// </summary>
internal sealed class TowerGates(Func<PlannedUnderground> underground, Func<Vector3> playerFeet)
{
    private readonly Dictionary<int, Shell> shells = [];
    private readonly Lock shellsLock = new();

    /// <summary>
    /// Voxel blocks that can represent a tower gate shell in the overworld session (#11289):
    /// excludes loose soil/gravel/rubble so soft fills never inherit gate protection.
    /// </summary>
    private static bool IsGateMasonryBlock(BlockId block) =>
        block is BlockId.Stone or BlockId.CaveLimestone or BlockId.Brick or BlockId.Cobblestone;

    /// <summary>
    /// Resolves Ancient masonry hardness for a world voxel (#11289, R11289-2): gate shells (openable only from
    /// inside an underway tower) and prepared Ancient masonry voxels recorded by <see cref="CaveInterior.AncientMasonry"/>
    /// (buried Prime tower walls, canyon megastructure structural masonry, excavation Ancient brick buildings, and
    /// cave ruin masonry). Returns null for ordinary terrain, loose rubble, digger portals, and breach earth/gravel
    /// so the block registry's base hardness applies.
    /// </summary>
    internal CellHardness? HardnessOverride(VoxelAddress cell, ushort material, CaveUnderground caves)
    {
        BlockId block = (BlockId)material;
        if (block == BlockId.Air) return null;

        // 1. Tower gate shells are always unbreakable Ancient masonry (#11260, #11289, #12727):
        // digging never opens a gate; the player uses KeyE / controller X from inside instead.
        if (IsGateMasonryBlock(block))
        {
            foreach (PlannedUnderground.PlacedTower tower in underground().Towers)
            {
                CavePlacement ground = tower.Tiers[0];
                if (!ground.InBox(cell.X, cell.Y, cell.Z, out _, out _, out _)) continue;
                Shell shell = ShellOf(tower);
                if (!shell.Holds(cell)) continue;
                return CellHardness.AncientMasonry("Ancient tower gate");
            }
        }

        // 2. Admitted cave / tower / canyon structure interiors using exact pre-prepare Ancient masonry identity (R11289-2).
        foreach (CavePlacement cave in caves.Near(cell.X, cell.X, cell.Z, cell.Z))
        {
            if (!cave.InBox(cell.X, cell.Y, cell.Z, out int i, out int j, out int k)) continue;
            if (caves.Interior(cave) is not CaveInterior interior) continue;
            int at = interior.Index(i, j, k);
            if (interior.Materials[at] == CaveInterior.PassThrough || interior.Materials[at] != material || !interior.IsAncientMasonryAt(at)) continue;
            if (cave.IsTower)
                return CellHardness.AncientMasonry("Ancient tower masonry");
            if (cave.Structure?.Structure.Megastructure is not null)
                return CellHardness.AncientMasonry("Ancient megastructure masonry");
            return CellHardness.AncientMasonry("Ancient ruin masonry");
        }

        return null;
    }

    /// <summary>A tower's gate shell in the world: its cells, the box of them, and the plane between the tower and outside.</summary>
    private sealed record Shell(PlannedUnderground.PlacedTower Tower, HashSet<VoxelAddress> Cells, VoxelAddress Minimum, VoxelAddress Maximum)
    {
        internal bool Holds(VoxelAddress cell) =>
            cell.X >= Minimum.X && cell.X <= Maximum.X && cell.Y >= Minimum.Y && cell.Y <= Maximum.Y && cell.Z >= Minimum.Z && cell.Z <= Maximum.Z
            && Cells.Contains(cell);
    }

    /// <summary>Refusal notice shown when trying to open an Ancient tower gate from outside (#11308, #12727).</summary>
    internal const string OutsideGateRefusal = "The Ancient tower gate only opens from inside.";

    /// <summary>Notice shown when the player opens an Ancient tower gate from inside (#11308, #12727).</summary>
    internal const string GateOpenedMessage = "The Ancient tower gate grinds open onto the underway.";

    /// <summary>Returns the voxel-clear edits that open <paramref name="tower"/>'s gate shell once unlocked (#13108).</summary>
    internal IReadOnlyList<TerrainVoxelEdit> GateOpenEdits(PlannedUnderground.PlacedTower tower)
    {
        Shell shell = ShellOf(tower);
        return [.. shell.Cells.Select(c => new TerrainVoxelEdit(c, TerrainConstants.EmptyMaterial))];
    }

    /// <summary>Returns whether any masonry cell of <paramref name="tower"/>'s gate shell is still solid in terrain (#13108 R13108-7).</summary>
    internal bool IsShellClosed(PlannedUnderground.PlacedTower tower, Func<VoxelAddress, ushort> materialAt)
    {
        Shell shell = ShellOf(tower);
        foreach (VoxelAddress cell in shell.Cells)
        {
            if (materialAt(cell) != TerrainConstants.EmptyMaterial)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Attempts to open the tower gate shell containing <paramref name="target"/> via Use (<c>KeyE</c> / controller <c>X</c>).
    /// Returns true if <paramref name="target"/> belongs to a tower gate shell (whether opened or refused);
    /// when <paramref name="edits"/> is non-empty the caller commits them as one overlay edit.
    /// </summary>
    internal bool TryUseGate(VoxelAddress target, out IReadOnlyList<TerrainVoxelEdit> edits, out string message)
    {
        foreach (PlannedUnderground.PlacedTower tower in underground().Towers)
        {
            CavePlacement ground = tower.Tiers[0];
            if (!ground.InBox(target.X, target.Y, target.Z, out _, out _, out _)) continue;
            Shell shell = ShellOf(tower);
            if (!shell.Holds(target)) continue;

            if (Opens(shell))
            {
                edits = [.. shell.Cells.Select(c => new TerrainVoxelEdit(c, TerrainConstants.EmptyMaterial))];
                message = GateOpenedMessage;
                return true;
            }

            edits = [];
            message = OutsideGateRefusal;
            return true;
        }

        edits = [];
        message = string.Empty;
        return false;
    }

    /// <summary>The first shell cell an edit would change — tower gates never yield to digging or brushes (#11308, #12727).</summary>
    internal VoxelAddress? Unyielding(IReadOnlyList<TerrainVoxelEdit> edits)
    {
        foreach (Shell shell in Touched(edits))
        {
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
