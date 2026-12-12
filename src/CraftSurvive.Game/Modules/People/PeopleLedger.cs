namespace CraftSurvive.Game.Modules.People;

/// <summary>Canonical origin of a tracked human person in <see cref="PeopleLedger"/> (#11638).</summary>
internal sealed record PersonOrigin(
    PersonOriginKind Kind,
    string? SettlementKey = null,
    string? SlotKey = null,
    string? NotableId = null,
    ulong? CreationSeed = null,
    string? RoleId = null,
    string? CultureShading = null)
{
    internal static PersonOrigin TownSlot(string settlementKey, string slotKey) =>
        new(PersonOriginKind.TownSlot, SettlementKey: settlementKey, SlotKey: slotKey);

    internal static PersonOrigin Notable(string notableId) =>
        new(PersonOriginKind.Notable, NotableId: notableId);

    internal static PersonOrigin Minted(ulong creationSeed, string roleId, string cultureShading) =>
        new(PersonOriginKind.Minted, CreationSeed: creationSeed, RoleId: roleId, CultureShading: cultureShading);

    /// <summary>Deterministic <see cref="PersonId"/> implied by a <see cref="PersonOriginKind.TownSlot"/> or <see cref="PersonOriginKind.Notable"/> origin.</summary>
    internal PersonId? ExpectedDeterministicId() => Kind switch
    {
        PersonOriginKind.TownSlot when SettlementKey is not null && SlotKey is not null => TownPopulation.TownSlotId(SettlementKey, SlotKey),
        PersonOriginKind.Notable when NotableId is not null => TownPopulation.NotablePersonId(NotableId),
        _ => null,
    };

    internal void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new InvalidOperationException($"People ledger origin names unknown kind '{Kind}'.");

        switch (Kind)
        {
            case PersonOriginKind.TownSlot:
                RequireNonBlank(SettlementKey, "TownSlot settlementKey");
                RequireNonBlank(SlotKey, "TownSlot slotKey");
                if (NotableId is not null || CreationSeed is not null || RoleId is not null || CultureShading is not null)
                    throw new InvalidOperationException("TownSlot origin must not carry notable or minted fields.");
                break;

            case PersonOriginKind.Notable:
                RequireNonBlank(NotableId, "Notable notableId");
                if (SettlementKey is not null || SlotKey is not null || CreationSeed is not null || RoleId is not null || CultureShading is not null)
                    throw new InvalidOperationException("Notable origin must not carry town-slot or minted fields.");
                break;

            case PersonOriginKind.Minted:
                if (CreationSeed is null or 0UL)
                    throw new InvalidOperationException("Minted origin requires a non-zero creationSeed.");
                RequireNonBlank(RoleId, "Minted roleId");
                RequireNonBlank(CultureShading, "Minted cultureShading");
                if (SettlementKey is not null || SlotKey is not null || NotableId is not null)
                    throw new InvalidOperationException("Minted origin must not carry town-slot or notable fields.");
                break;
        }
    }

    private static void RequireNonBlank(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"People ledger {field} must be non-empty.");
    }
}

/// <summary>Non-healthy vital status stored in <see cref="PersonVitalDiff"/> (healthy/alive is represented by null).</summary>
internal enum PersonVitalKind : byte
{
    Injured = 1,
    Dead = 2,
    Removed = 3,
}

/// <summary>Sparse vital status override (null on <see cref="PersonLedgerEntry"/> means healthy/alive).</summary>
internal sealed record PersonVitalDiff(
    PersonVitalKind Kind,
    long Day,
    double? X = null,
    double? Y = null,
    double? Z = null)
{
    internal static PersonVitalDiff Injured(long day) => new(PersonVitalKind.Injured, day);

    internal static PersonVitalDiff Dead(long day, (double X, double Y, double Z)? at = null) =>
        at is var (x, y, z)
            ? new(PersonVitalKind.Dead, day, x, y, z)
            : new(PersonVitalKind.Dead, day);

    internal static PersonVitalDiff Removed(long day) => new(PersonVitalKind.Removed, day);

    internal void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new InvalidOperationException($"People ledger vital diff names unknown kind '{Kind}'.");
        if (Day < 0)
            throw new InvalidOperationException("People ledger vital diff day cannot be negative.");
        bool hasAnyCoord = X is not null || Y is not null || Z is not null;
        if (hasAnyCoord)
        {
            if (Kind != PersonVitalKind.Dead)
                throw new InvalidOperationException("Only Dead vital diffs may carry a world position.");
            if (X is not double x || Y is not double y || Z is not double z
                || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                throw new InvalidOperationException("Dead vital diff position must have three finite coordinates.");
        }
    }
}

/// <summary>Non-home location state stored in <see cref="PersonLocationDiff"/> (at home on schedule is represented by null).</summary>
internal enum PersonLocationKind : byte
{
    Relocated = 1,
    Travelling = 2,
    OffStage = 3,
}

/// <summary>Sparse location override (null on <see cref="PersonLedgerEntry"/> means at home settlement on schedule).</summary>
internal sealed record PersonLocationDiff(
    PersonLocationKind Kind,
    string? SettlementKey = null,
    string? TargetSlotKey = null,
    string? RouteId = null)
{
    internal static PersonLocationDiff Relocated(string settlementKey, string? targetSlotKey = null) =>
        new(PersonLocationKind.Relocated, SettlementKey: settlementKey, TargetSlotKey: string.IsNullOrWhiteSpace(targetSlotKey) ? null : targetSlotKey.Trim());

    internal static PersonLocationDiff Travelling(string routeId) =>
        new(PersonLocationKind.Travelling, RouteId: routeId);

    internal static PersonLocationDiff OffStage { get; } = new(PersonLocationKind.OffStage);

    internal void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new InvalidOperationException($"People ledger location diff names unknown kind '{Kind}'.");
        switch (Kind)
        {
            case PersonLocationKind.Relocated:
                if (string.IsNullOrWhiteSpace(SettlementKey))
                    throw new InvalidOperationException("Relocated location diff requires a settlementKey.");
                if (TargetSlotKey is not null && string.IsNullOrWhiteSpace(TargetSlotKey))
                    throw new InvalidOperationException("Relocated targetSlotKey cannot be blank.");
                if (RouteId is not null)
                    throw new InvalidOperationException("Relocated location diff must not carry a routeId.");
                break;

            case PersonLocationKind.Travelling:
                if (string.IsNullOrWhiteSpace(RouteId))
                    throw new InvalidOperationException("Travelling location diff requires a routeId.");
                if (SettlementKey is not null || TargetSlotKey is not null)
                    throw new InvalidOperationException("Travelling location diff must not carry settlement fields.");
                break;

            case PersonLocationKind.OffStage:
                if (SettlementKey is not null || TargetSlotKey is not null || RouteId is not null)
                    throw new InvalidOperationException("OffStage location diff must not carry settlement or route fields.");
                break;
        }
    }
}

/// <summary>Sparse identity override (null fields keep the deterministic seed-derived name and role).</summary>
internal sealed record PersonIdentityDiff(
    string? GivenName = null,
    string? Surname = null,
    string? RoleId = null)
{
    internal bool IsEmpty => GivenName is null && Surname is null && RoleId is null;

    internal PersonIdentityDiff? Normalize()
    {
        string? given = string.IsNullOrWhiteSpace(GivenName) ? null : GivenName.Trim();
        string? surname = string.IsNullOrWhiteSpace(Surname) ? null : Surname.Trim();
        string? role = string.IsNullOrWhiteSpace(RoleId) ? null : RoleId.Trim();
        return given is null && surname is null && role is null ? null : new(given, surname, role);
    }

    internal void Validate()
    {
        if (IsEmpty)
            throw new InvalidOperationException("Empty PersonIdentityDiff must be collapsed to null.");
        if (GivenName is not null && string.IsNullOrWhiteSpace(GivenName))
            throw new InvalidOperationException("PersonIdentityDiff givenName cannot be blank.");
        if (Surname is not null && string.IsNullOrWhiteSpace(Surname))
            throw new InvalidOperationException("PersonIdentityDiff surname cannot be blank.");
        if (RoleId is not null && string.IsNullOrWhiteSpace(RoleId))
            throw new InvalidOperationException("PersonIdentityDiff roleId cannot be blank.");
    }
}

/// <summary>
/// Reserved extensible sparse memory slot (#11638) for future interaction/dialogue state (<c>Met</c>, standing delta,
/// rumour/referral tags) without changing the ledger schema later. Collapses to null when empty.
/// </summary>
internal sealed record PersonMemoryDiff(
    bool Met = false,
    int StandingDelta = 0,
    string[]? Tags = null)
{
    internal const int MinimumStandingDelta = -1000, MaximumStandingDelta = 1000;

    /// <summary>Maximum number of distinct memory tags carried by one person entry (shared with <see cref="PeopleLedgerCodec"/>).</summary>
    internal const int MaximumTags = 64;

    internal bool IsEmpty => !Met && StandingDelta == 0 && (Tags is null || Tags.Length == 0);

    internal PersonMemoryDiff? Normalize()
    {
        string[]? cleanTags = Tags is { Length: > 0 }
            ? [.. Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
            : null;
        if (cleanTags is { Length: 0 }) cleanTags = null;
        return !Met && StandingDelta == 0 && cleanTags is null ? null : new(Met, StandingDelta, cleanTags);
    }

    internal void Validate()
    {
        if (IsEmpty)
            throw new InvalidOperationException("Empty PersonMemoryDiff must be collapsed to null.");
        if (StandingDelta is < MinimumStandingDelta or > MaximumStandingDelta)
            throw new InvalidOperationException($"PersonMemoryDiff standingDelta {StandingDelta} is out of range.");
        if (Tags is not null)
        {
            if (Tags.Length > MaximumTags)
                throw new InvalidOperationException($"PersonMemoryDiff supports at most {MaximumTags} tags, not {Tags.Length}.");
            for (int i = 0; i < Tags.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(Tags[i]))
                    throw new InvalidOperationException("PersonMemoryDiff tags cannot contain blank strings.");
                if (i > 0 && StringComparer.Ordinal.Compare(Tags[i - 1], Tags[i]) >= 0)
                    throw new InvalidOperationException("PersonMemoryDiff tags must be distinct and sorted in ordinal order.");
            }
        }
    }

    public bool Equals(PersonMemoryDiff? other) =>
        other is not null
        && Met == other.Met
        && StandingDelta == other.StandingDelta
        && (Tags ?? []).SequenceEqual(other.Tags ?? [], StringComparer.Ordinal);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Met);
        hash.Add(StandingDelta);
        if (Tags is not null)
            foreach (string tag in Tags) hash.Add(tag, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>
/// One sparse world-scoped human resident record in <see cref="PeopleLedger"/> (#11638).
/// <see cref="PersonOriginKind.TownSlot"/> and <see cref="PersonOriginKind.Notable"/> entries self-prune to zero save bytes
/// whenever all sparse deltas return to null.
/// </summary>
internal sealed record PersonLedgerEntry(
    PersonId Id,
    PersonOrigin Origin,
    PersonVitalDiff? Vitals = null,
    PersonLocationDiff? Location = null,
    PersonIdentityDiff? Identity = null,
    PersonMemoryDiff? Memory = null)
{
    /// <summary>True when a deterministic town-slot or notable entry has no divergence left to persist.</summary>
    internal bool IsEmptyBaseline =>
        Origin.Kind is PersonOriginKind.TownSlot or PersonOriginKind.Notable
        && Vitals is null
        && Location is null
        && Identity is null
        && Memory is null;

    internal PersonLedgerEntry Normalize()
    {
        PersonLocationDiff? location = Location;
        if (location is { Kind: PersonLocationKind.Relocated } relocated
            && Origin.Kind == PersonOriginKind.TownSlot
            && string.Equals(relocated.SettlementKey, Origin.SettlementKey, StringComparison.Ordinal)
            && (relocated.TargetSlotKey is null || string.Equals(relocated.TargetSlotKey, Origin.SlotKey, StringComparison.Ordinal)))
        {
            location = null;
        }

        return this with
        {
            Location = location,
            Identity = Identity?.Normalize(),
            Memory = Memory?.Normalize(),
        };
    }

    internal void Validate()
    {
        if (Id.Value == 0UL)
            throw new InvalidOperationException("People ledger entry requires a non-zero PersonId.");
        ArgumentNullException.ThrowIfNull(Origin);
        Origin.Validate();
        if (Origin.ExpectedDeterministicId() is PersonId expected && expected != Id)
            throw new InvalidOperationException($"People ledger entry id {Id.ShortHex} does not match deterministic origin id {expected.ShortHex}.");
        Vitals?.Validate();
        Location?.Validate();
        Identity?.Validate();
        Memory?.Validate();
        if (IsEmptyBaseline)
            throw new InvalidOperationException($"People ledger entry {Id.ShortHex} has no deltas and must be pruned before saving.");
    }
}

/// <summary>
/// Single world-scoped sparse persistence ledger for human NPCs (#11638), ported from the clean <c>Origin + SparseDelta</c>
/// self-pruning shape of <c>rusty-dagger</c>'s <c>DaggerfallActorLedger</c>.
/// Untouched healthy residents on schedule take zero entries and zero save bytes; stale entries whose deterministic target
/// no longer resolves after a rename, generator bump, or block swap are pruned cleanly on load.
/// </summary>
internal sealed class PeopleLedger
{
    private readonly Dictionary<PersonId, PersonLedgerEntry> entries = [];

    internal int Count => entries.Count;

    internal IReadOnlyList<PersonLedgerEntry> All => [.. entries.Values.OrderBy(e => e.Id)];

    internal bool TryGet(PersonId id, out PersonLedgerEntry? entry) => entries.TryGetValue(id, out entry);

    /// <summary>
    /// Inserts or updates an entry after normalizing empty sub-diffs. Deterministic baseline entries with no remaining
    /// deltas are removed immediately (self-pruning to zero save bytes). Returns true when an entry remains stored.
    /// </summary>
    internal bool Upsert(PersonLedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PersonLedgerEntry normalized = entry.Normalize();
        if (normalized.IsEmptyBaseline)
        {
            entries.Remove(normalized.Id);
            return false;
        }

        normalized.Validate();
        entries[normalized.Id] = normalized;
        return true;
    }

    internal bool Remove(PersonId id) => entries.Remove(id);

    internal void Clear() => entries.Clear();

    /// <summary>Removes any deterministic baseline entry whose deltas have returned to empty.</summary>
    internal int Prune()
    {
        PersonId[] empty = [.. entries.Values.Where(e => e.IsEmptyBaseline).Select(e => e.Id)];
        foreach (PersonId id in empty) entries.Remove(id);
        return empty.Length;
    }

    /// <summary>
    /// Prunes entries whose deterministic target no longer resolves in the current world (e.g., after a settlement rename,
    /// generator bump, or <c>#11407</c> block swap). Disposable dev saves are pruned, never migrated.
    /// </summary>
    internal int PruneUnresolvable(Func<PersonOrigin, PersonId, bool> resolves)
    {
        ArgumentNullException.ThrowIfNull(resolves);
        PersonId[] stale = [.. entries.Values
            .Where(e => e.Origin.Kind is PersonOriginKind.TownSlot or PersonOriginKind.Notable && !resolves(e.Origin, e.Id))
            .Select(e => e.Id)];
        foreach (PersonId id in stale) entries.Remove(id);
        return stale.Length;
    }

    /// <summary>
    /// Prunes stale <see cref="PersonOriginKind.TownSlot"/> entries belonging to <paramref name="settlementKey"/> whose
    /// <see cref="PersonId"/> is no longer present in the town's resolved resident set.
    /// </summary>
    internal int PruneStaleTownSlots(string settlementKey, IReadOnlySet<PersonId> resolvedResidentIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settlementKey);
        ArgumentNullException.ThrowIfNull(resolvedResidentIds);
        PersonId[] stale = [.. entries.Values
            .Where(e => e.Origin.Kind == PersonOriginKind.TownSlot
                && string.Equals(e.Origin.SettlementKey, settlementKey, StringComparison.Ordinal)
                && !resolvedResidentIds.Contains(e.Id))
            .Select(e => e.Id)];
        foreach (PersonId id in stale) entries.Remove(id);
        return stale.Length;
    }

    internal void Restore(IEnumerable<PersonLedgerEntry> restored)
    {
        ArgumentNullException.ThrowIfNull(restored);
        entries.Clear();
        foreach (PersonLedgerEntry entry in restored) Upsert(entry);
    }

    internal PersonLedgerEntry[] Capture()
    {
        Prune();
        return [.. entries.Values.OrderBy(e => e.Id)];
    }

    /// <summary>
    /// Single-body admission rule: suppresses a home <see cref="PersonOriginKind.TownSlot"/> when the person is dead,
    /// removed, travelling, off-stage, or relocated to another settlement/slot, guaranteeing no person is ever duplicated.
    /// </summary>
    internal bool IsHomeSlotSuppressed(PersonId id, string homeSettlementKey)
    {
        if (!entries.TryGetValue(id, out PersonLedgerEntry? entry)) return false;
        if (entry.Vitals?.Kind is PersonVitalKind.Dead or PersonVitalKind.Removed) return true;
        if (entry.Location is not { } location) return false;
        return location.Kind switch
        {
            PersonLocationKind.Relocated => !string.Equals(location.SettlementKey, homeSettlementKey, StringComparison.Ordinal)
                || (location.TargetSlotKey is { Length: > 0 } target && !string.Equals(target, entry.Origin.SlotKey, StringComparison.Ordinal)),
            PersonLocationKind.Travelling => true,
            PersonLocationKind.OffStage => true,
            _ => false,
        };
    }

    /// <summary>All living entries explicitly relocated into <paramref name="settlementKey"/>, ordered by <see cref="PersonId"/>.</summary>
    internal IReadOnlyList<PersonLedgerEntry> EntriesAtSettlement(string settlementKey) =>
        [.. entries.Values
            .Where(e => e.Vitals?.Kind is not (PersonVitalKind.Dead or PersonVitalKind.Removed)
                && e.Location is { Kind: PersonLocationKind.Relocated } loc
                && string.Equals(loc.SettlementKey, settlementKey, StringComparison.Ordinal))
            .OrderBy(e => e.Id)];

    /// <summary>All living entries currently travelling (optionally filtered to one <paramref name="routeId"/>).</summary>
    internal IReadOnlyList<PersonLedgerEntry> EntriesTravelling(string? routeId = null) =>
        [.. entries.Values
            .Where(e => e.Vitals?.Kind is not (PersonVitalKind.Dead or PersonVitalKind.Removed)
                && e.Location is { Kind: PersonLocationKind.Travelling } loc
                && (routeId is null || string.Equals(loc.RouteId, routeId, StringComparison.Ordinal)))
            .OrderBy(e => e.Id)];

    internal bool MarkInjured(PersonId id, PersonOrigin origin, long day) =>
        Mutate(id, origin, existing => existing with { Vitals = PersonVitalDiff.Injured(day) });

    internal bool MarkDead(PersonId id, PersonOrigin origin, long day, (double X, double Y, double Z)? at = null) =>
        Mutate(id, origin, existing => existing with { Vitals = PersonVitalDiff.Dead(day, at) });

    internal bool MarkRemoved(PersonId id, PersonOrigin origin, long day) =>
        Mutate(id, origin, existing => existing with { Vitals = PersonVitalDiff.Removed(day), Location = null });

    internal bool ClearVitals(PersonId id) =>
        entries.TryGetValue(id, out PersonLedgerEntry? existing) && Upsert(existing with { Vitals = null });

    internal bool Relocate(PersonId id, PersonOrigin origin, string settlementKey, string? targetSlotKey = null) =>
        Mutate(id, origin, existing => existing with { Location = PersonLocationDiff.Relocated(settlementKey, targetSlotKey) });

    internal bool SetTravelling(PersonId id, PersonOrigin origin, string routeId) =>
        Mutate(id, origin, existing => existing with { Location = PersonLocationDiff.Travelling(routeId) });

    internal bool SetOffStage(PersonId id, PersonOrigin origin) =>
        Mutate(id, origin, existing => existing with { Location = PersonLocationDiff.OffStage });

    internal bool ReturnHome(PersonId id) =>
        entries.TryGetValue(id, out PersonLedgerEntry? existing) && Upsert(existing with { Location = null });

    internal bool SetIdentityOverride(PersonId id, PersonOrigin origin, string? givenName = null, string? surname = null, string? roleId = null) =>
        Mutate(id, origin, existing => existing with { Identity = new PersonIdentityDiff(givenName, surname, roleId).Normalize() });

    internal bool RecordMemory(
        PersonId id,
        PersonOrigin origin,
        bool? met = null,
        int? standingDelta = null,
        string? addTag = null,
        string? removeTag = null) =>
        Mutate(id, origin, existing =>
        {
            PersonMemoryDiff prior = existing.Memory ?? new PersonMemoryDiff();
            List<string> tags = [.. (prior.Tags ?? [])];
            if (!string.IsNullOrWhiteSpace(removeTag)) tags.RemoveAll(t => string.Equals(t, removeTag.Trim(), StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(addTag)) tags.Add(addTag.Trim());
            PersonMemoryDiff? next = new PersonMemoryDiff(
                met ?? prior.Met,
                standingDelta ?? prior.StandingDelta,
                tags.Count > 0 ? [.. tags] : null).Normalize();
            return existing with { Memory = next };
        });

    private bool Mutate(PersonId id, PersonOrigin origin, Func<PersonLedgerEntry, PersonLedgerEntry> transform)
    {
        ArgumentNullException.ThrowIfNull(origin);
        PersonLedgerEntry current = entries.TryGetValue(id, out PersonLedgerEntry? existing)
            ? existing
            : new PersonLedgerEntry(id, origin);
        return Upsert(transform(current));
    }
}
