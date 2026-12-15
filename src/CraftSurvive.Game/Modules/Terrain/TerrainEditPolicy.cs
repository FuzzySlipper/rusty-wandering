using System.Globalization;
using CraftSurvive.Game.Modules.Content;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// Named modification strengths (#11289): an edit changes a cell only when its strength meets or exceeds
/// the cell's hardness. No finite tool or blast strength overcomes <see cref="MaterialHardness.Unbreakable"/>.
/// </summary>
internal static class TerrainEditStrength
{
    /// <summary>Shovel / loose-earth tool: breaks soils, sand, gravel, snow (hardness 1).</summary>
    internal const float SoftTool = 1.5f;

    /// <summary>Axe / hatchet: breaks earth and timber/rubble (hardness up to 2).</summary>
    internal const float TimberTool = 2.5f;

    /// <summary>Default player dig / brush pick: breaks earth, timber, and ordinary stone (hardness up to 3).</summary>
    internal const float DefaultDig = 3.5f;

    /// <summary>Explosive charge: finite strength that still never nicks Ancient masonry or bedrock.</summary>
    internal const float Blast = 4.5f;

    /// <summary>Internal system maintenance (chemistry scars, study cleanup, build undo); never used for player digging.</summary>
    internal const float System = float.PositiveInfinity;
}

/// <summary>
/// Resolved hardness of one world cell (#11289): its threshold, human-readable material label, and whether
/// it belongs to Ancient masonry (tower walls, ruin kit stone, sealed gate shells).
/// </summary>
internal readonly record struct CellHardness(float Hardness, string Label, bool IsAncientMasonry = false)
{
    internal static CellHardness None { get; } = new(MaterialHardness.None, "air", false);

    internal static CellHardness FromBlock(BlockDefinition block) =>
        new(block.Hardness, block.Name.Replace('-', ' '), false);

    internal static CellHardness AncientMasonry(string label = "Ancient masonry") =>
        new(MaterialHardness.Unbreakable, label, IsAncientMasonry: true);

    internal bool Resists(float editStrength) =>
        Hardness > MaterialHardness.None
        && !float.IsPositiveInfinity(editStrength)
        && (float.IsPositiveInfinity(Hardness) || editStrength < Hardness);

    internal string RefusalMessage(float editStrength)
    {
        if (IsAncientMasonry)
            return $"{Label} does not yield to your tool.";
        if (float.IsPositiveInfinity(Hardness))
            return $"{Label} cannot be broken.";
        return string.Create(CultureInfo.InvariantCulture,
            $"Too hard: {Label} (hardness {Hardness:0.#}) resists tool strength {editStrength:0.#}.");
    }
}

internal enum TerrainEditKind
{
    Clear,
    Set,
}

internal sealed record TerrainEditRequest(VoxelAddress Center, TerrainEditKind Kind, ushort Material, int Radius,
    IReadOnlyList<VoxelAddress>? Cells = null, float Strength = TerrainEditStrength.DefaultDig)
{
    internal static TerrainEditRequest Clear(VoxelAddress center, int radius, float strength = TerrainEditStrength.DefaultDig) =>
        new(center, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial, radius, null, strength);

    internal static TerrainEditRequest Set(VoxelAddress center, ushort material, int radius, float strength = TerrainEditStrength.DefaultDig) =>
        new(center, TerrainEditKind.Set, material, radius, null, strength);

    /// <summary>
    /// An edit whose cells the caller has already decided on - the volume of a charge, the shape
    /// of a stamp, or the sphere a proof wants to undo exactly.
    ///
    /// A crosshair and a radius cannot express any of those: the brush is aimed, and re-aiming at
    /// a volume you have just filled picks a different centre, which is how an "undo" leaves a
    /// rim. Here the cells are the request.
    /// </summary>
    internal static TerrainEditRequest FromCells(IReadOnlyList<VoxelAddress> cells, TerrainEditKind kind,
        ushort material, float strength = TerrainEditStrength.DefaultDig) =>
        new(cells.Count == 0 ? default : cells[0], kind, material, 0, cells, strength);
}

internal readonly record struct TerrainVoxelEdit(VoxelAddress Address, ushort Material);

internal static class TerrainBrushPolicy
{
    /// <summary>
    /// The most cells one transaction may carry. A blast is bounded on purpose: the budget the
    /// manipulation slice publishes is a promise about how long an update can be held, and an
    /// unbounded transaction is how that promise is broken.
    /// </summary>
    internal const int MaximumTransactionCells = 4096;

    internal static TerrainVoxelEdit[] Expand(TerrainEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Cells is IReadOnlyList<VoxelAddress> decided)
        {
            if (decided.Count == 0)
            {
                throw new ArgumentException("A decided edit needs at least one cell.", nameof(request));
            }

            if (decided.Count > MaximumTransactionCells)
            {
                throw new ArgumentOutOfRangeException(nameof(request),
                    $"A decided edit may carry at most {MaximumTransactionCells} cells, not {decided.Count}.");
            }

            if (request.Kind == TerrainEditKind.Set
                && (request.Material == TerrainConstants.EmptyMaterial || request.Material > TerrainConstants.MaximumMaterial))
            {
                throw new ArgumentOutOfRangeException(nameof(request),
                    $"Placed terrain material must be within 1..={TerrainConstants.MaximumMaterial}.");
            }

            // A cell named twice is one edit: the Engine transaction, the overlay's capacity and its
            // record all count cells, so they must agree on what a cell is.
            List<TerrainVoxelEdit> decidedEdits = new(decided.Count);
            HashSet<VoxelAddress> seen = new(decided.Count);
            foreach (VoxelAddress address in decided)
            {
                if (seen.Add(address))
                {
                    decidedEdits.Add(new TerrainVoxelEdit(address,
                        request.Kind == TerrainEditKind.Clear ? TerrainConstants.EmptyMaterial : request.Material));
                }
            }

            return decidedEdits.ToArray();
        }

        if (request.Radius < 0 || request.Radius > TerrainConstants.MaximumBrushRadius)
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                $"Terrain brush radius must be within 0..={TerrainConstants.MaximumBrushRadius}.");
        }

        if (request.Kind == TerrainEditKind.Set
            && (request.Material == TerrainConstants.EmptyMaterial || request.Material > TerrainConstants.MaximumMaterial))
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                $"Placed terrain material must be within 1..={TerrainConstants.MaximumMaterial}.");
        }

        long radius = request.Radius;
        long radiusSquared = radius * radius;
        List<TerrainVoxelEdit> edits = [];
        for (long x = -radius; x <= radius; x++)
        {
            for (long y = -radius; y <= radius; y++)
            {
                for (long z = -radius; z <= radius; z++)
                {
                    if ((x * x) + (y * y) + (z * z) > radiusSquared)
                    {
                        continue;
                    }

                    VoxelAddress address = new(request.Center.X + x, request.Center.Y + y, request.Center.Z + z);
                    edits.Add(new TerrainVoxelEdit(address,
                        request.Kind == TerrainEditKind.Clear ? TerrainConstants.EmptyMaterial : request.Material));
                }
            }
        }

        return edits.ToArray();
    }
}

/// <summary>
/// Admits an all-or-nothing product edit batch before the later Engine adapter
/// validates and commits the matching spatial operation.
/// </summary>
internal static class TerrainEditAdmission
{
    /// <param name="dependents">
    /// Cells the requested edits take with them, such as the rest of a felled tree's trunk core
    /// (TreeFelling). They join the batch before any check, so the whole set is admitted, applied
    /// and recorded together or not at all; a cell the request names itself keeps the request's state.
    /// </param>
    /// <param name="unyielding">
    /// The first cell of the batch (dependents included) that no edit may change, or null: an ancient tower's gate shell, which
    /// opens only from inside a tower with an underway (TowerGates, #11260).
    /// </param>
    /// <param name="cellHardness">
    /// Hardness of each touched cell (#11289). Any cell whose hardness exceeds <see cref="TerrainEditRequest.Strength"/>
    /// refuses the edit before it reaches the Engine (Ancient masonry returns <see cref="TerrainEditRejectionReason.Unyielding"/>;
    /// other materials above strength return <see cref="TerrainEditRejectionReason.TooHard"/>).
    /// </param>
    internal static TerrainEditAdmissionResult Admit(TerrainEditRequest request,
        Func<VoxelAddress, bool>? playerOverlaps = null, TerrainOverlayState? overlay = null,
        Func<IReadOnlyList<TerrainVoxelEdit>, IReadOnlyList<TerrainVoxelEdit>>? dependents = null,
        Func<IReadOnlyList<TerrainVoxelEdit>, VoxelAddress?>? unyielding = null,
        Func<VoxelAddress, CellHardness>? cellHardness = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        TerrainVoxelEdit[] edits = TerrainBrushPolicy.Expand(request);
        if (dependents is not null)
        {
            HashSet<VoxelAddress> named = [.. edits.Select(edit => edit.Address)];
            edits = [.. edits, .. dependents(edits).Where(edit => named.Add(edit.Address))];
        }

        foreach (TerrainVoxelEdit edit in edits)
        {
            if (!edit.Address.IsWithinWorldBounds)
            {
                return new TerrainEditRejected(TerrainEditRejectionReason.WorldBounds, edit.Address);
            }
        }

        if (unyielding?.Invoke(edits) is VoxelAddress held)
        {
            return new TerrainEditRejected(TerrainEditRejectionReason.Unyielding, held, "Prime masonry does not yield from this side.");
        }

        if (cellHardness is not null)
        {
            foreach (TerrainVoxelEdit edit in edits)
            {
                CellHardness cell = cellHardness(edit.Address);
                if (cell.Resists(request.Strength))
                {
                    TerrainEditRejectionReason reason = cell.IsAncientMasonry
                        ? TerrainEditRejectionReason.Unyielding
                        : TerrainEditRejectionReason.TooHard;
                    return new TerrainEditRejected(reason, edit.Address, cell.RefusalMessage(request.Strength));
                }
            }
        }

        if (request.Kind == TerrainEditKind.Set && playerOverlaps is not null)
        {
            foreach (TerrainVoxelEdit edit in edits)
            {
                if (playerOverlaps(edit.Address))
                {
                    return new TerrainEditRejected(TerrainEditRejectionReason.PlayerOverlap, edit.Address);
                }
            }
        }

        // Checked last and before any Engine call: an edit the overlay cannot record must not
        // reach the scene, or the world and its save would disagree.
        if (overlay is not null && !overlay.Admits(edits))
        {
            return new TerrainEditRejected(TerrainEditRejectionReason.OverlayFull, request.Center);
        }

        return new TerrainEditAccepted(edits);
    }
}

internal abstract record TerrainEditAdmissionResult;

internal sealed record TerrainEditAccepted(IReadOnlyList<TerrainVoxelEdit> Edits) : TerrainEditAdmissionResult;

internal sealed record TerrainEditRejected(TerrainEditRejectionReason Reason, VoxelAddress Address, string? Detail = null)
    : TerrainEditAdmissionResult;

internal enum TerrainEditRejectionReason
{
    WorldBounds,
    PlayerOverlap,

    /// <summary>The overlay already holds its maximum of player edits.</summary>
    OverlayFull,

    /// <summary>Ancient masonry: tower walls, ruin kit stone, or a sealed gate shell (#11260, #11289).</summary>
    Unyielding,

    /// <summary>A material whose hardness exceeds the modification action's strength (#11289).</summary>
    TooHard,
}
