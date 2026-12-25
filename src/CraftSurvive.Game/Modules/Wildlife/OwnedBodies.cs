namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>Engine bodies by the animal that owns them (#10569): one is made for the animal it draws, and is retired when that animal goes.</summary>
internal sealed class OwnedBodies<TBody>
    where TBody : class
{
    private readonly Dictionary<WildlifeMember, TBody> bodies = [];

    internal int Count => bodies.Count;

    internal IEnumerable<TBody> All => bodies.Values;

    /// <summary>The animal's body, if it has one now (#10926).</summary>
    internal TBody? Find(WildlifeMember member) => bodies.GetValueOrDefault(member);

    /// <summary>The animal's body, made now if it has none.</summary>
    internal TBody Take(WildlifeMember member, Func<TBody> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return bodies.TryGetValue(member, out TBody? body) ? body : bodies[member] = create();
    }

    /// <summary>Retires every body whose owner is not among these animals.</summary>
    internal void Keep(IReadOnlySet<WildlifeMember> owners, Action<TBody> retire)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(retire);
        foreach ((WildlifeMember owner, TBody body) in bodies)
        {
            if (owners.Contains(owner)) continue;
            retire(body);
            bodies.Remove(owner);
        }
    }
}

/// <summary>
/// Numbers for bodies' Engine objects (#10569). The Engine keeps a node per object id, of the kind
/// first drawn there, and a body retired this update is still in the last snapshot. So a number goes
/// round the whole range before it comes back, and one in use is skipped.
/// </summary>
internal sealed class CyclingSlots(int count)
{
    private readonly HashSet<int> used = [];
    private int next;

    internal int Take()
    {
        if (used.Count >= count) throw new InvalidOperationException($"more than {count} bodies at once");
        while (!used.Add(next)) next = (next + 1) % count;
        int slot = next;
        next = (next + 1) % count;
        return slot;
    }

    internal void Release(int slot) => used.Remove(slot);
}
