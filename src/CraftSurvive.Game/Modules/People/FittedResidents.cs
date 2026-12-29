using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Town fittings on live residents. Keep selection through trips indoors, but release
/// their instances after the next snapshot. These IDs are independent of the standard crowd pool.</summary>
internal sealed class FittedResidents(FittedWardrobe wardrobe, Func<Vector3, Vector3> toLocal) : IDisposable
{
    private sealed class Wearer(ulong index)
    {
        internal ulong Index { get; } = index;
        internal FittedPlacement Model { get; } = new(ProductIds.FittedResidentBase + FittedFigure.Slots * index);
        internal bool Seen { get; set; }
        internal float Yaw { get; set; }
    }

    private readonly PeoplePresence.AppearanceIdPool slots = new(0, ProductIds.PeopleAppearanceLimit);
    private readonly Dictionary<PersonId, Wearer> visible = [];
    private readonly List<Wearer> leaving = [];
    internal Dictionary<PersonId, FittedLook> Assigned { get; } = [];
    internal int Count => visible.Count;
    private TownRoster? current;
    private readonly HashSet<PersonId> onTrail = [];

    internal void Cast(TownRoster? roster, Lazy<FittedFrame[]> frames, bool reset = false,
        IReadOnlyList<ActiveTownPersonSnapshot>? travellers = null)
    {
        if (reset || !ReferenceEquals(roster, current))
        {
            current = roster;
            Assigned.Clear();
            onTrail.Clear();
            if (roster != null)
                foreach (var (id, look) in FittedFrame.ForTown(frames.Value, roster.People, roster.Kind))
                    Assigned[id] = look;
        }
        // A road has no active town roster. Keep the same ID, gear and
        // appearance instance when a visitor changes hands at a town gate.
        if (onTrail.Count > 0)
            onTrail.RemoveWhere(id =>
            {
                if (travellers != null && travellers.Any(t => t.Person.Id == id)) return false;
                Assigned.Remove(id);
                return true;
            });
        if (travellers == null) return;
        foreach (var snap in travellers)
        {
            var person = snap.Person;
            if (Assigned.ContainsKey(person.Id) || FittedFrame.ForResident(frames.Value, person) is not { } look) continue;
            Assigned[person.Id] = look;
            onTrail.Add(person.Id);
        }
    }

    // A wardrobe preview only. No household, daily schedule or save changes.
    internal int PreviewWinter(FittedFrame[] frames, PersonId? subject = null)
    {
        var fits = frames.SelectMany(frame => frame.Children).ToDictionary(child => child.Face.Id);
        int count = 0;
        foreach (var (id, look) in Assigned)
        {
            if (subject.HasValue && id != subject.Value) continue;
            if (!fits.TryGetValue(look.Face.Id, out var fit)) continue;
            Assigned[id] = fit.BundleUp(look);
            count++;
        }
        return count;
    }

    // ResolveServiceKeeper has a role-based fallback. Only use it for actual counters,
    // otherwise an ID or a typo could silently dress the first shopkeeper in town.
    internal static PersonRecord? FindTarget(TownRoster roster, string query,
        IEnumerable<string> services, Func<string, PersonRecord?> keeper)
    {
        string? service = services.FirstOrDefault(s => s.Equals(query, StringComparison.OrdinalIgnoreCase));
        return service is null ? roster.FindByQuery(query) : keeper(service);
    }

    internal bool TryRead(PersonId id, out PersonPresenceDebugState state)
    {
        if (!visible.TryGetValue(id, out var wearer))
        {
            state = default;
            return false;
        }
        state = wearer.Model.Motion;
        return true;
    }

    internal void Begin()
    {
        foreach (var wearer in visible.Values) wearer.Seen = false;
    }

    internal bool TryPlace(ActiveTownPersonSnapshot snap)
    {
        if (!Assigned.TryGetValue(snap.Person.Id, out var look) || snap.State == TownPersonState.IndoorsOffStage) return false;
        if (!visible.TryGetValue(snap.Person.Id, out var wearer))
        {
            if (!slots.TryRent(out ulong index)) return false;
            wearer = new Wearer(index);
            visible.Add(snap.Person.Id, wearer);
        }

        wearer.Seen = true;
        wearer.Yaw = snap.YawRadians;
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, snap.YawRadians);
        wearer.Model.Set(wardrobe, look, new(toLocal(snap.WorldPos), rotation, new Vector3(look.Body.Scale)),
            portrait: false, moving: snap.State == TownPersonState.Walking,
            fallPhase: snap.State is TownPersonState.Down or TownPersonState.Rising ? snap.Fallen : null, hit: snap.Flinch);
        return true;
    }

    internal void End()
    {
        foreach ((PersonId id, Wearer wearer) in visible)
        {
            if (wearer.Seen) continue;
            visible.Remove(id);
            leaving.Add(wearer);
        }
    }

    internal void ClearVisible()
    {
        Begin();
        End();
    }

    internal void AddFacts(List<AppearanceFact> facts)
    {
        foreach (var wearer in visible.Values) facts.AddRange(wearer.Model.Facts());
    }

    internal void AfterSnapshot(double dt)
    {
        foreach (var wearer in leaving)
        {
            wearer.Model.Dispose();
            slots.Release(wearer.Index);
        }
        leaving.Clear();
        foreach (var wearer in visible.Values) wearer.Model.AfterSnapshot(dt, talking: false);
    }

    internal string Readout() => Assigned.Count == 0 ? "fitted wardrobe off" :
        string.Join('\n', Assigned.Select(p =>
            $"person={p.Key.ShortHex} frame={p.Value.Frame} recipe={p.Value.Key} " +
            (visible.TryGetValue(p.Key, out var w) && w.Model.Look == p.Value
                ? FormattableString.Invariant($"visible=True yaw={w.Yaw:F2}") : "visible=False") +
            $" eyes={p.Value.EyeColour} body={p.Value.Body.Key} heightCm={p.Value.Body.HeightCm}"));

    public void Dispose()
    {
        ClearVisible();
        AfterSnapshot(0);
        Assigned.Clear();
    }
}
