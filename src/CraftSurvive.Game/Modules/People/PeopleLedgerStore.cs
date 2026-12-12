using System.Globalization;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Owns the expedition's persisted <see cref="PeopleLedger"/> under <see cref="SaveManifest.PeopleLedger"/> (#11638).
/// Untouched worlds write zero bytes (the save slot stays absent until the first real resident divergence is committed);
/// entries that self-prune back to empty or are pruned as unresolvable save cleanly so stale diffs never resurrect.
/// </summary>
internal sealed class PeopleLedgerStore
{
    private readonly ProductSaveSlot<IReadOnlyList<PersonLedgerEntry>> slot;
    private readonly PeopleLedger ledger = new();
    private bool storedOnDisk;

    internal PeopleLedgerStore(IEngineContext engine, ProductStore store, SaveIdentity identity) =>
        slot = new ProductSaveSlot<IReadOnlyList<PersonLedgerEntry>>(engine, store, SaveManifest.PeopleLedger, new PeopleLedgerCodec(identity));

    internal PeopleLedger Ledger => ledger;

    /// <summary>
    /// Restores any saved sparse human resident diffs before towns are populated. When <paramref name="resolves"/> is supplied,
    /// deterministic entries whose target no longer resolves in the current world (stale slots, renamed settlements, retired
    /// notables) are pruned immediately on load while preserving valid and <see cref="PersonOriginKind.Minted"/> entries, and
    /// any removal is persisted so pruned entries never resurrect on a later load.
    /// </summary>
    internal int Start(Func<PersonOrigin, PersonId, bool>? resolves = null)
    {
        SaveRestoreDecision<IReadOnlyList<PersonLedgerEntry>> decision = slot.Restore();
        if (decision is { Outcome: SaveRestoreOutcome.Restored, State: IReadOnlyList<PersonLedgerEntry> saved })
        {
            ledger.Restore(saved);
            storedOnDisk = true;
            return resolves is not null ? Reconcile(resolves) : 0;
        }

        ledger.Clear();
        storedOnDisk = false;
        return 0;
    }

    /// <summary>
    /// Prunes any <see cref="PersonOriginKind.TownSlot"/> or <see cref="PersonOriginKind.Notable"/> entries whose deterministic
    /// target no longer resolves in the current world, preserving <see cref="PersonOriginKind.Minted"/> entries and persisting
    /// removal immediately when any stale entry is dropped.
    /// </summary>
    internal int Reconcile(Func<PersonOrigin, PersonId, bool> resolves)
    {
        ArgumentNullException.ThrowIfNull(resolves);
        int pruned = ledger.PruneUnresolvable(resolves);
        if (pruned > 0) Save();
        return pruned;
    }

    /// <summary>
    /// Builds a lazy current-world target resolver for <see cref="Start"/> / <see cref="Reconcile"/> (#11638).
    /// Only settlements referenced by saved <see cref="PersonOriginKind.TownSlot"/> entries are resolved on demand
    /// (zero cost for untouched worlds or untouched towns); <see cref="PersonOriginKind.Notable"/> entries resolve
    /// against <paramref name="resolveNotableIds"/>; <see cref="PersonOriginKind.Minted"/> entries are always preserved.
    /// </summary>
    internal static Func<PersonOrigin, PersonId, bool> CreateTargetResolver(
        Func<string, bool> hasSettlement,
        Func<string, IReadOnlySet<PersonId>?> resolveTownResidentIds,
        Func<IReadOnlySet<PersonId>> resolveNotableIds)
    {
        ArgumentNullException.ThrowIfNull(hasSettlement);
        ArgumentNullException.ThrowIfNull(resolveTownResidentIds);
        ArgumentNullException.ThrowIfNull(resolveNotableIds);

        Dictionary<string, IReadOnlySet<PersonId>?> townCache = new(StringComparer.Ordinal);
        IReadOnlySet<PersonId>? notableCache = null;

        return (origin, id) => origin.Kind switch
        {
            PersonOriginKind.TownSlot when origin.SettlementKey is string key => ResolveTownSlot(key, id),
            PersonOriginKind.Notable when origin.NotableId is string notableId =>
                TownPopulation.NotablePersonId(notableId) == id
                && (notableCache ??= resolveNotableIds()).Contains(id),
            _ => true,
        };

        bool ResolveTownSlot(string settlementKey, PersonId id)
        {
            if (!hasSettlement(settlementKey)) return false;
            if (!townCache.TryGetValue(settlementKey, out IReadOnlySet<PersonId>? ids))
            {
                ids = resolveTownResidentIds(settlementKey);
                townCache[settlementKey] = ids;
            }

            return ids is not null && ids.Contains(id);
        }
    }

    /// <summary>
    /// Saves the current sparse ledger when non-empty or when clearing a previously persisted blob.
    /// Untouched worlds with 0 entries perform zero writes (0 bytes on disk).
    /// </summary>
    internal bool Save()
    {
        PersonLedgerEntry[] snapshot = ledger.Capture();
        if (snapshot.Length == 0 && !storedOnDisk)
            return true;

        IReadOnlyList<PersonLedgerEntry> state = snapshot;
        bool ok = slot.Save(in state);
        if (ok) storedOnDisk = true;
        return ok;
    }

    /// <summary>
    /// Lazily prunes any <see cref="PersonOriginKind.TownSlot"/> entries for <paramref name="roster"/> whose
    /// <see cref="PersonId"/> no longer resolves (e.g., after a settlement rename or <c>#11407</c> block swap),
    /// persisting only if stale entries were removed.
    /// </summary>
    internal int ReconcileTown(TownRoster roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        HashSet<PersonId> resolved = [.. roster.People.Select(p => p.Id)];
        int pruned = ledger.PruneStaleTownSlots(roster.SettlementKey, resolved);
        if (pruned > 0) Save();
        return pruned;
    }

    /// <summary>Applies a mutation to the sparse ledger and persists immediately if anything changed on disk.</summary>
    internal bool ApplyAndSave(Action<PeopleLedger> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        PersonLedgerEntry[] before = ledger.Capture();
        mutate(ledger);
        PersonLedgerEntry[] after = ledger.Capture();
        if (before.SequenceEqual(after)) return true;
        return Save();
    }

    internal (bool Present, int Bytes) Probe() => slot.Probe();

    internal string Readout => string.Create(CultureInfo.InvariantCulture,
        $"entries={ledger.Count} restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}");
}
