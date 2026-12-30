using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Persistence;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>
/// Narrow terrain seam used by <see cref="BurnScars"/> so regrowth policy, overlay release and lost-ledger recovery
/// run directly against both the live <c>TerrainWorld</c> and headless <c>TerrainOverlayState</c> checks (#10400).
/// </summary>
internal interface IScarTerrain
{
    IEnumerable<VoxelAddress> EditedTo(ushort material);

    bool IsResident(VoxelAddress cell);

    ushort GeneratedAt(VoxelAddress cell);

    bool TrySetCells(IReadOnlyList<VoxelAddress> cells, ushort material, out string? refusal);
}

/// <summary>
/// A grass fire's scars healing through a sprouting stage (#10296, #10400; owner 2026-10-26: a scar grows back, it is
/// not a permanent state). Fire writes <see cref="BlockId.BurntGround"/> into the terrain; this keeps when each 16x16
/// column last burnt, advances due vertical cell stacks first from <see cref="BlockId.BurntGround"/> to
/// <see cref="BlockId.SproutingGround"/> (keeping the existing overlay entry in place — zero extra entries), and then
/// heals them back to what the generator made there (releasing the overlay entry back to 0). Both surface and subsurface
/// cells in a vertical column transition together so char underneath never bleeds into sprouting or healed turf. The
/// ledger is saved under <see cref="SaveManifest.ChemistryScars"/>; a burnt or sprouting cell without a ledger entry
/// (lost save or evicted column) recovers and finishes healing rather than stalling permanently.
/// </summary>
internal sealed class BurnScars
{
    private readonly IScarTerrain terrain;
    private readonly ScarSetting setting;
    private readonly ushort scar;
    private readonly ushort sprout;
    private readonly ProductSaveSlot<IReadOnlyList<ScarColumn>> slot;
    private readonly Action<IReadOnlyList<VoxelAddress>>? onTransitioned;
    private readonly Dictionary<(int X, int Z), double> burnt = [];
    private double sinceHeal;
    private bool dirty;
    private long sprouted, healed, refused;
    private string lastRefusal = "none";

    internal BurnScars(
        IEngineContext engine,
        ProductStore store,
        SaveIdentity identity,
        IScarTerrain terrain,
        ScarSetting setting,
        Action<IReadOnlyList<VoxelAddress>>? onTransitioned = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(store);
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.setting = setting ?? throw new ArgumentNullException(nameof(setting));
        this.onTransitioned = onTransitioned;
        scar = (ushort)setting.Block;
        sprout = (ushort)setting.SproutBlock;
        slot = new ProductSaveSlot<IReadOnlyList<ScarColumn>>(engine, store, SaveManifest.ChemistryScars, new BurnScarsCodec(identity));
    }

    /// <summary>The initial char block written when grass burns.</summary>
    internal BlockId Block => setting.Block;

    /// <summary>The middle sprouting block written partway through regrowth.</summary>
    internal BlockId SproutBlock => setting.SproutBlock;

    /// <summary>Whether <paramref name="material"/> is either stage of a healing burn scar (burnt or sprouting).</summary>
    internal bool IsScarBlock(ushort material) => material == scar || material == sprout;

    internal int Columns => burnt.Count;

    internal long SproutedCount => sprouted;

    internal long HealedCount => healed;

    /// <summary>Reads the saved ledger; without one, burnt or sprouting scars standing in the terrain recover when first seen.</summary>
    internal void Start()
    {
        burnt.Clear();
        if (slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: IReadOnlyList<ScarColumn> saved })
        {
            foreach (ScarColumn column in saved) burnt[(column.ColumnX, column.ColumnZ)] = column.Hours;
        }

        dirty = false;
    }

    /// <summary>Records that these cells burnt at this hour: each one's column restarts its regrowth.</summary>
    internal void Burnt(IEnumerable<VoxelAddress> cells, double hours)
    {
        foreach (VoxelAddress cell in cells)
        {
            burnt[Column(cell)] = hours;
            dirty = true;
        }

        Forget();
    }

    /// <summary>Every few seconds, advances due scar cells near the player and saves a changed ledger.</summary>
    internal void Update(double elapsed, double hours, Vector3 near)
    {
        sinceHeal += elapsed;
        if (sinceHeal < setting.HealSeconds)
        {
            return;
        }

        sinceHeal = 0;
        Heal(hours, near);
        if (dirty)
        {
            slot.Save(Ledger());
            dirty = false;
        }
    }

    /// <summary>Saves a changed ledger now.</summary>
    internal void Flush()
    {
        if (dirty)
        {
            slot.Save(Ledger());
            dirty = false;
        }
    }

    internal string Readout()
    {
        int burntNow = 0;
        foreach (VoxelAddress _ in terrain.EditedTo(scar)) burntNow++;
        int sproutingNow = 0;
        foreach (VoxelAddress _ in terrain.EditedTo(sprout)) sproutingNow++;
        return string.Create(CultureInfo.InvariantCulture,
            $"scars columns={burnt.Count} burnt={burntNow} sprouting={sproutingNow} sprouted={sprouted} healed={healed} refused={refused} lastRefusal={lastRefusal} restore={slot.RestoreOutcome} saves={slot.Saves}");
    }

    private sealed class VerticalStack
    {
        internal List<VoxelAddress>? Burnt;
        internal List<VoxelAddress>? Sprouting;
    }

    private void Heal(double hours, Vector3 near)
    {
        double regrowHours = setting.RegrowDays * HoursPerDay;
        double reach = setting.HealReach * setting.HealReach;

        Dictionary<(long X, long Z), VerticalStack> stacks = [];
        HashSet<(int X, int Z)> columnsWithSprouts = [];

        foreach (VoxelAddress cell in terrain.EditedTo(scar))
        {
            if (!stacks.TryGetValue((cell.X, cell.Z), out VerticalStack? stack))
            {
                stacks[(cell.X, cell.Z)] = stack = new VerticalStack();
            }

            (stack.Burnt ??= []).Add(cell);
        }

        foreach (VoxelAddress cell in terrain.EditedTo(sprout))
        {
            if (!stacks.TryGetValue((cell.X, cell.Z), out VerticalStack? stack))
            {
                stacks[(cell.X, cell.Z)] = stack = new VerticalStack();
            }

            (stack.Sprouting ??= []).Add(cell);
            columnsWithSprouts.Add(Column(cell));
        }

        List<VoxelAddress> toSprout = [];
        List<VoxelAddress> toHeal = [];
        HashSet<(int X, int Z)> standing = [];
        HashSet<(int X, int Z)> recovered = [];
        int queued = 0;

        foreach (((long x, long z), VerticalStack stack) in stacks)
        {
            (int X, int Z) column = ((int)(x >> ColumnShift), (int)(z >> ColumnShift));
            if (recovered.Contains(column))
            {
                standing.Add(column);
                continue;
            }

            if (!burnt.TryGetValue(column, out double at))
            {
                // Lost ledger or evicted column: recover burnt columns from now and already-sprouting columns from
                // the sprout threshold so sprouting scars finish healing rather than stalling or re-serving char time.
                burnt[column] = columnsWithSprouts.Contains(column)
                    ? hours - (regrowHours * setting.SproutEarliest)
                    : hours;
                dirty = true;
                recovered.Add(column);
                standing.Add(column);
                continue;
            }

            ScarStage stage = ScarHealing.Stage(x, z, at, hours, regrowHours,
                setting.SproutEarliest, setting.SproutLatest, setting.Earliest);
            if (stage == ScarStage.Burnt)
            {
                standing.Add(column);
                continue;
            }

            bool close = Vector2.DistanceSquared(new Vector2(x, z), new Vector2(near.X, near.Z)) <= reach;
            if (stage == ScarStage.Sprouting)
            {
                // Even once burnt cells in this stack sprout, the column stays alive in the ledger until healed.
                standing.Add(column);
                if (stack.Burnt is { Count: > 0 } burntCells
                    && close
                    && AllResident(burntCells)
                    && (queued + burntCells.Count <= setting.CellsPerHeal || queued == 0))
                {
                    toSprout.AddRange(burntCells);
                    queued += burntCells.Count;
                }

                continue;
            }

            // ScarStage.Healed: heal every burnt and sprouting cell in this vertical stack together so subsurface
            // char or sprouting dirt never bleeds into a healed surface.
            int needed = (stack.Burnt?.Count ?? 0) + (stack.Sprouting?.Count ?? 0);
            if (needed > 0
                && close
                && AllResident(stack.Burnt)
                && AllResident(stack.Sprouting)
                && (queued + needed <= setting.CellsPerHeal || queued == 0))
            {
                if (stack.Burnt is not null) toHeal.AddRange(stack.Burnt);
                if (stack.Sprouting is not null) toHeal.AddRange(stack.Sprouting);
                queued += needed;
            }
            else
            {
                standing.Add(column);
            }
        }

        if (toSprout.Count > 0)
        {
            if (terrain.TrySetCells(toSprout, sprout, out string? refusal))
            {
                sprouted += toSprout.Count;
                onTransitioned?.Invoke(toSprout);
            }
            else
            {
                refused += toSprout.Count;
                lastRefusal = refusal ?? "refused";
            }
        }

        foreach (IGrouping<ushort, VoxelAddress> back in toHeal.GroupBy(terrain.GeneratedAt))
        {
            VoxelAddress[] batch = [.. back];
            if (terrain.TrySetCells(batch, back.Key, out string? refusal))
            {
                healed += batch.Length;
                onTransitioned?.Invoke(batch);
            }
            else
            {
                refused += batch.Length;
                lastRefusal = refusal ?? "refused";
                foreach (VoxelAddress cell in batch) standing.Add(Column(cell));
            }
        }

        // A column with neither burnt nor sprouting cells left has healed whole.
        foreach ((int X, int Z) column in burnt.Keys.Where(column => !standing.Contains(column)).ToList())
        {
            burnt.Remove(column);
            dirty = true;
        }
    }

    private bool AllResident(List<VoxelAddress>? cells)
    {
        if (cells is null)
        {
            return true;
        }

        for (int index = 0; index < cells.Count; index++)
        {
            if (!terrain.IsResident(cells[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Past the ledger's bound, the oldest columns are forgotten: their scars recover when next seen.</summary>
    private void Forget()
    {
        if (burnt.Count <= ScarColumn.MostColumns)
        {
            return;
        }

        foreach ((int X, int Z) column in burnt.OrderBy(pair => pair.Value).Take(burnt.Count - ScarColumn.MostColumns).Select(pair => pair.Key).ToList())
        {
            burnt.Remove(column);
        }
    }

    private List<ScarColumn> Ledger() =>
        [.. burnt.Select(pair => new ScarColumn(pair.Key.X, pair.Key.Z, pair.Value)).OrderBy(column => column.ColumnZ).ThenBy(column => column.ColumnX)];

    private static (int X, int Z) Column(VoxelAddress cell) => ((int)(cell.X >> ColumnShift), (int)(cell.Z >> ColumnShift));

    /// <summary>A column is 16 cells across, a chemistry chunk's.</summary>
    private const int ColumnShift = 4;

    private const double HoursPerDay = 24;
}
