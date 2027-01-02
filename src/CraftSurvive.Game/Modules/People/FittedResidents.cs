using System.Numerics;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Footwork;
using RustyWorlds.Presentation;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Town fittings on live residents. Keep selection through trips indoors, modulate automatically
/// from continuous <see cref="EnvironmentChannels"/> with hysteresis, preserve manual debug overrides,
/// drive <see cref="MotionBank"/> + <see cref="MotionSequence"/> + <see cref="PlantedLegs"/> + <see cref="Footsteps"/> +
/// <see cref="HeldProp"/> + <see cref="HumanoidRagdoll"/>, and release retired instances after the next snapshot.
/// These IDs are independent of the standard crowd pool.</summary>
internal sealed class FittedResidents(
    FittedWardrobe wardrobe,
    Func<Vector3, Vector3> toLocal,
    IEngineContext? engine = null,
    PersonHeldProps? heldProps = null,
    Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
    Action<PersonId, Footfall>? onFootfall = null,
    CivilianRagdollWorld? ragdolls = null,
    PeopleCatalog? peopleCatalog = null) : IDisposable
{
    private sealed class Wearer(PersonId personId, ulong index)
    {
        internal PersonId PersonId { get; } = personId;
        internal ulong Index { get; } = index;
        internal ulong HeldPropObjectId { get; } = ProductIds.FittedHeldPropBase + index;
        internal FittedPlacement Model { get; } = new(ProductIds.FittedResidentBase + FittedFigure.Slots * index);
        internal PersonLod Lod { get; set; } = PersonLod.Near;
        internal bool Seen { get; set; }
        internal float Yaw { get; set; }
    }

    private sealed record AutoFit(
        PersonRecord Person,
        FittedLook Base,
        FittedLook Applied,
        ClothingWeatherTier Tier);

    private readonly PeoplePresence.AppearanceIdPool slots = new(0, ProductIds.PeopleAppearanceLimit);
    private readonly Dictionary<PersonId, Wearer> visible = [];
    private readonly List<Wearer> leaving = [];
    private readonly Dictionary<PersonId, AutoFit> autoFits = [];
    private readonly Dictionary<PersonId, DrawnPerson> drawnAdults = [];
    private readonly HashSet<PersonId> manualOverrides = [];
    private readonly HashSet<PersonId> onTrail = [];

    internal Dictionary<PersonId, FittedLook> Assigned { get; } = [];
    internal DrawnPerson? DrawnFor(PersonId id) => drawnAdults.TryGetValue(id, out DrawnPerson? drawn) ? drawn : null;
    internal PersonLodTuning LodTuning { get; set; } = WanderingResidents.DefaultLodTuning;
    internal int Count => visible.Count;
    internal int NearCount => visible.Values.Count(w => w.Lod == PersonLod.Near);
    internal int FarCount => visible.Values.Count(w => w.Lod == PersonLod.Far);
    internal int PlantedCount => visible.Values.Count(w => w.Model.Figure?.Footwork is { IsPlanted: true });
    internal int LayeredCount => visible.Values.Count(w => w.Model.Motion.ActiveLayer is not null);
    internal int LookAtCount => visible.Values.Count(w => w.Model.Motion.LookAtActive);
    internal int TotalFootfalls => visible.Values.Sum(w => w.Model.Figure?.Footwork?.TotalFootfalls ?? 0);

    internal PersonLod? LodFor(PersonId id) =>
        visible.TryGetValue(id, out Wearer? wearer) ? wearer.Lod : null;

    internal PersonRenderStats ReadStats()
    {
        int active = visible.Count;
        int near = 0;
        int far = 0;
        int parts = 0;
        HashSet<string> distinctMeshes = new(StringComparer.Ordinal);
        HashSet<string> distinctAppearances = new(StringComparer.Ordinal);

        foreach (Wearer wearer in visible.Values)
        {
            if (wearer.Lod == PersonLod.Near) near++;
            else far++;

            if (wearer.Model.Figure is FittedFigure fig)
            {
                parts += fig.PartCount;
                foreach (PieceSpec piece in fig.AssemblyPlan.Pieces)
                {
                    distinctMeshes.Add(piece.MeshPath);
                    distinctAppearances.Add(piece.AppearanceKey);
                }
            }
        }

        return new PersonRenderStats(
            ActiveWearers: active,
            NearWearers: near,
            FarWearers: far,
            DrawnParts: parts,
            DistinctMeshesLoaded: distinctMeshes.Count,
            DistinctTexturesLoaded: wardrobe.DistinctPaintsLoaded,
            DistinctMaterialsCreated: wardrobe.DistinctPaintsLoaded,
            DistinctAppearancesCreated: distinctAppearances.Count,
            LoadedAssetBytes: 0L,
            FirstPublishedMs: 0d,
            AllPublishedMs: 0d,
            FirstPublishedStep: 0UL,
            AllPublishedStep: 0UL,
            PendingWearers: 0);
    }

    private TownRoster? current;
    private bool disabled;
    private float pendingDeltaSeconds;

    /// <summary>Disables fitted wardrobe presentation until re-seeded or entering another town (<c>craft.people.fit off</c>).</summary>
    internal void Disable()
    {
        disabled = true;
        manualOverrides.Clear();
        Assigned.Clear();
        drawnAdults.Clear();
    }

    /// <summary>Applies a manual debug wardrobe override that live weather updates will never overwrite.</summary>
    internal void SetManual(PersonId id, FittedLook look)
    {
        disabled = false;
        manualOverrides.Add(id);
        Assigned[id] = look;
    }

    /// <summary>Clears any manual override on one resident and restores their weather-modulated town casting.</summary>
    internal FittedLook? ResetResident(
        PersonRecord person,
        TownRoster roster,
        FittedFrame[] frames,
        EnvironmentChannels weather = default)
    {
        EnsurePlannerConfigured(frames);
        Dictionary<PersonId, FittedLook> townBase;
        if (peopleCatalog is not null && wardrobe.PlanCatalog is WardrobeCatalog planCatalog)
        {
            townBase = WanderingResidents.CastSettlement(frames, roster, peopleCatalog, planCatalog, out Dictionary<PersonId, DrawnPerson> generated);
            if (generated.TryGetValue(person.Id, out DrawnPerson? drawn))
                drawnAdults[person.Id] = drawn;
        }
        else
        {
            townBase = FittedFrame.ForTown(frames, roster.People, roster.Kind);
        }

        if (!townBase.TryGetValue(person.Id, out FittedLook? baseLook))
            return null;

        disabled = false;
        manualOverrides.Remove(person.Id);
        ClothingWeatherTier tier = PeopleWeatherClothing.Resolve(weather, ClothingWeatherTier.Fair);
        FittedLook applied = PeopleWeatherClothing.ModulateFitted(frames, person, baseLook, tier);
        Assigned[person.Id] = applied;
        autoFits[person.Id] = new AutoFit(person, baseLook, applied, tier);
        return applied;
    }

    /// <summary>Returns the currently active weather clothing tier for one automatically managed resident.</summary>
    internal ClothingWeatherTier WeatherTierFor(PersonId id) =>
        autoFits.TryGetValue(id, out AutoFit? fit) ? fit.Tier : ClothingWeatherTier.Fair;

    internal void Cast(
        TownRoster? roster,
        Lazy<FittedFrame[]> frames,
        bool reset = false,
        IReadOnlyList<ActiveTownPersonSnapshot>? travellers = null,
        EnvironmentChannels weather = default,
        Func<Vector3, EnvironmentChannels>? travellerWeather = null)
    {
        Dictionary<PersonId, ClothingWeatherTier>? previousTiers = null;
        if (reset || !ReferenceEquals(roster, current))
        {
            bool sameTown = !reset
                && roster is not null
                && current is not null
                && string.Equals(roster.SettlementKey, current.SettlementKey, StringComparison.Ordinal);

            // Preserve hysteresis tiers across trail-to-town handovers, roster changes while travellers remain on the trail, and same-town visitor updates (#11712, R11712-1).
            if (!reset && autoFits.Count > 0)
                previousTiers = autoFits.ToDictionary(kv => kv.Key, kv => kv.Value.Tier);
            Dictionary<PersonId, FittedLook>? preservedManual = null;
            if (sameTown && !disabled)
            {
                foreach (PersonId id in manualOverrides)
                {
                    if (Assigned.TryGetValue(id, out FittedLook? custom))
                        (preservedManual ??= [])[id] = custom;
                }
            }

            if (reset || !sameTown)
            {
                disabled = false;
                manualOverrides.Clear();
            }

            current = roster;
            Assigned.Clear();
            autoFits.Clear();
            drawnAdults.Clear();
            onTrail.Clear();

            if (roster != null && !disabled)
            {
                FittedFrame[] loaded = frames.Value;
                EnsurePlannerConfigured(loaded);
                Dictionary<PersonId, FittedLook> townBase;
                if (peopleCatalog is not null && wardrobe.PlanCatalog is WardrobeCatalog planCatalog)
                {
                    townBase = WanderingResidents.CastSettlement(loaded, roster, peopleCatalog, planCatalog, out Dictionary<PersonId, DrawnPerson> generated);
                    foreach ((PersonId id, DrawnPerson drawn) in generated)
                        drawnAdults[id] = drawn;
                }
                else
                {
                    townBase = FittedFrame.ForTown(loaded, roster.People, roster.Kind);
                }
                foreach (PersonRecord person in roster.People)
                {
                    if (!townBase.TryGetValue(person.Id, out FittedLook? baseLook))
                        continue;

                    ClothingWeatherTier prevTier = previousTiers is not null && previousTiers.TryGetValue(person.Id, out ClothingWeatherTier prior)
                        ? prior
                        : ClothingWeatherTier.Fair;
                    ClothingWeatherTier tier = PeopleWeatherClothing.Resolve(weather, prevTier);
                    FittedLook applied = PeopleWeatherClothing.ModulateFitted(loaded, person, baseLook, tier);
                    autoFits[person.Id] = new AutoFit(person, baseLook, applied, tier);

                    if (preservedManual is not null && preservedManual.TryGetValue(person.Id, out FittedLook? manualLook))
                        Assigned[person.Id] = manualLook;
                    else
                        Assigned[person.Id] = applied;
                }

                if (preservedManual is not null)
                    manualOverrides.IntersectWith(Assigned.Keys);
                else if (sameTown)
                    manualOverrides.Clear();
            }
        }
        else if (!disabled && autoFits.Count > 0)
        {
            FittedFrame[]? loaded = null;
            List<(PersonId Id, AutoFit Updated)>? updates = null;
            foreach ((PersonId id, AutoFit auto) in autoFits)
            {
                if (onTrail.Contains(id) || manualOverrides.Contains(id))
                    continue;
                // Respect direct Assigned.Clear() (`craft.people.fit off`) or direct manual writes in Assigned.
                if (!Assigned.TryGetValue(id, out FittedLook? currentLook) || currentLook != auto.Applied)
                    continue;

                ClothingWeatherTier nextTier = PeopleWeatherClothing.Resolve(weather, auto.Tier);
                if (nextTier == auto.Tier)
                    continue;

                loaded ??= frames.Value;
                FittedLook nextLook = PeopleWeatherClothing.ModulateFitted(loaded, auto.Person, auto.Base, nextTier);
                Assigned[id] = nextLook;
                (updates ??= []).Add((id, auto with { Applied = nextLook, Tier = nextTier }));
            }

            if (updates is not null)
            {
                foreach ((PersonId id, AutoFit updated) in updates)
                    autoFits[id] = updated;
            }
        }

        // A road has no active town roster. Keep the same ID, gear, and appearance instance when
        // a visitor changes hands at a town gate, modulating from weather at their live world position.
        if (onTrail.Count > 0)
            onTrail.RemoveWhere(id =>
            {
                if (travellers != null && travellers.Any(t => t.Person.Id == id)) return false;
                Assigned.Remove(id);
                autoFits.Remove(id);
                manualOverrides.Remove(id);
                return true;
            });

        if (travellers == null || disabled) return;

        FittedFrame[]? trailFrames = null;
        foreach (ActiveTownPersonSnapshot snap in travellers)
        {
            PersonRecord person = snap.Person;
            EnvironmentChannels spotWeather = travellerWeather is not null ? travellerWeather(snap.WorldPos) : weather;

            if (onTrail.Contains(person.Id))
            {
                if (manualOverrides.Contains(person.Id)
                    || !autoFits.TryGetValue(person.Id, out AutoFit? auto)
                    || !Assigned.TryGetValue(person.Id, out FittedLook? currentLook)
                    || currentLook != auto.Applied)
                {
                    continue;
                }

                ClothingWeatherTier nextTier = PeopleWeatherClothing.Resolve(spotWeather, auto.Tier);
                if (nextTier == auto.Tier)
                    continue;

                trailFrames ??= frames.Value;
                FittedLook nextLook = PeopleWeatherClothing.ModulateFitted(trailFrames, person, auto.Base, nextTier);
                Assigned[person.Id] = nextLook;
                autoFits[person.Id] = auto with { Applied = nextLook, Tier = nextTier };
                continue;
            }

            if (Assigned.ContainsKey(person.Id))
                continue;

            trailFrames ??= frames.Value;
            EnsurePlannerConfigured(trailFrames);
            if (FittedFrame.ForResident(trailFrames, person) is not FittedLook baseLook)
                continue;

            ClothingWeatherTier prevTier = previousTiers is not null && previousTiers.TryGetValue(person.Id, out ClothingWeatherTier prior)
                ? prior
                : ClothingWeatherTier.Fair;
            ClothingWeatherTier tier = PeopleWeatherClothing.Resolve(spotWeather, prevTier);
            FittedLook applied = PeopleWeatherClothing.ModulateFitted(trailFrames, person, baseLook, tier);
            Assigned[person.Id] = applied;
            autoFits[person.Id] = new AutoFit(person, baseLook, applied, tier);
            onTrail.Add(person.Id);
        }
    }

    // A wardrobe preview only. No household, daily schedule or save changes.
    // Marks previewed children as manual overrides so live weather updates never revert the preview.
    internal int PreviewWinter(FittedFrame[] frames, PersonId? subject = null)
    {
        var fits = frames.SelectMany(frame => frame.Children).ToDictionary(child => child.Face.Id);
        int count = 0;
        foreach (var (id, look) in Assigned.ToArray())
        {
            if (subject.HasValue && id != subject.Value) continue;
            if (!fits.TryGetValue(look.Face.Id, out var fit)) continue;
            FittedLook source = autoFits.TryGetValue(id, out AutoFit? auto) ? auto.Base : look;
            Assigned[id] = fit.BundleUp(source);
            manualOverrides.Add(id);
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

    internal FittedFigure? FigureFor(PersonId id) =>
        visible.TryGetValue(id, out Wearer? wearer) ? wearer.Model.Figure : null;

    internal void NotifyHit(PersonId id, Vector3 impactDirection, bool wentDown)
    {
        if (visible.TryGetValue(id, out Wearer? wearer))
            wearer.Model.Figure?.NotifyHit(impactDirection, wentDown);
    }

    internal void MoveOrigin(Vector3 delta)
    {
        foreach (Wearer wearer in visible.Values)
            wearer.Model.MoveOrigin(delta);
    }

    internal void Begin()
    {
        foreach (var wearer in visible.Values) wearer.Seen = false;
    }

    internal bool TryPlace(
        ActiveTownPersonSnapshot snap,
        Vector3? playerLocalPos = null,
        CivilianMotionTestOverride? motionOverride = null)
    {
        if (!Assigned.TryGetValue(snap.Person.Id, out var look) || snap.State == TownPersonState.IndoorsOffStage) return false;

        Vector3 localPos = toLocal(snap.WorldPos);
        bool hasExisting = visible.TryGetValue(snap.Person.Id, out var wearer);
        PersonLod? chosenLod = PersonLod.Near;
        if (playerLocalPos is Vector3 playerPos)
        {
            float distSq = Vector3.DistanceSquared(localPos, playerPos);
            chosenLod = WanderingResidents.ChooseLod(hasExisting ? wearer!.Lod : null, distSq, LodTuning);
            if (chosenLod is null)
            {
                // Downed or ragdolled residents remain visible at Far LOD instead of popping away, matching PeoplePresence.
                if (snap.State is TownPersonState.Down or TownPersonState.Rising
                    || motionOverride?.State == CivilianMotionState.Ragdoll)
                {
                    chosenLod = PersonLod.Far;
                }
                else
                {
                    // Culled beyond CullMetres: do not mark Seen (so End() retires any active wearer) and return true
                    // so PeoplePresence does not spawn a fallback parahuman body for a culled fitted resident (#13442).
                    return true;
                }
            }
        }

        if (!hasExisting)
        {
            if (!slots.TryRent(out ulong index)) return false;
            wearer = new Wearer(snap.Person.Id, index);
            visible.Add(snap.Person.Id, wearer);
        }

        PersonLod targetLod = chosenLod!.Value;
        wearer!.Seen = true;
        wearer.Lod = targetLod;
        wearer.Yaw = snap.YawRadians;
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, snap.YawRadians);
        Action<Footfall>? footfallCallback = onFootfall is not null
            ? footfall => onFootfall(wearer.PersonId, footfall)
            : null;
        wearer.Model.Set(
            wardrobe,
            look,
            new(localPos, rotation, new Vector3(look.Body.Scale)),
            portrait: false,
            moving: snap.State == TownPersonState.Walking,
            fallPhase: snap.State is TownPersonState.Down or TownPersonState.Rising ? snap.Fallen : null,
            hit: snap.Flinch,
            yawRadians: snap.YawRadians,
            deltaSeconds: pendingDeltaSeconds,
            snap: snap,
            playerPos: playerLocalPos,
            surfaceAt: surfaceAt,
            onFootfall: footfallCallback,
            motionOverride: motionOverride,
            ragdollWorld: ragdolls,
            lod: targetLod);
        return true;
    }

    internal void End()
    {
        pendingDeltaSeconds = 0f;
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

    /// <summary>
    /// Hangs each newly visible or joint-changed fitted resident's held tool/weapon/lantern onto its <c>ue5-core-82</c>
    /// hand joint (<c>hand_r</c> / <c>hand_l</c>) via <see cref="HeldProp.BuildAttachment"/> and <see cref="PropAttachment"/> (#13421, #13441).
    /// </summary>
    internal void BeforeAppearanceSnapshot(bool drawn)
    {
        if (!drawn)
        {
            foreach (Wearer wearer in visible.Values)
                wearer.Model.PropHung = false;
            return;
        }

        if (engine is null || heldProps is null)
            return;

        foreach (Wearer wearer in visible.Values)
        {
            if (wearer.Model.Figure is not FittedFigure fig)
                continue;
            if (fig.HeldProp is not PersonHeldPropBinding prop || fig.HeldPropController is not HeldProp propCtrl)
                continue;
            if (propCtrl.IsDropped)
            {
                wearer.Model.PropHung = false;
                continue;
            }

            bool jointChanged = propCtrl.ConsumeJointChanged();
            if (wearer.Model.PropHung && !jointChanged)
                continue;
            if (heldProps.TryGetAppearance(prop.ContentPath) is not Appearance propLook)
                continue;

            AppearanceFact bodyFact = new(fig.PrimaryObjectId, false, 0, fig.GroundedPlacement, fig.PrimaryAppearance, true, RenderLayer.Scene, ShadowCasting.Cast);
            PropAttachment attachment = propCtrl.BuildAttachment(wearer.HeldPropObjectId, fig.PrimaryObjectId, propLook);
            engine.Graphics.PublishChanges(new(
                new[] { bodyFact, attachment.Fact },
                ReadOnlyMemory<ulong>.Empty,
                new[] { attachment.JointAttachment }));
            wearer.Model.PropHung = true;
        }
    }

    internal void AddFacts(List<AppearanceFact> facts)
    {
        foreach (var wearer in visible.Values)
        {
            facts.AddRange(wearer.Model.Facts());
            if (heldProps is null
                || wearer.Model.Figure is not { HeldProp: PersonHeldPropBinding prop, HeldPropController: HeldProp propCtrl } fig
                || heldProps.TryGetAppearance(prop.ContentPath) is not Appearance propLook)
            {
                continue;
            }

            if (propCtrl.IsDropped)
            {
                facts.Add(fig.BuildDroppedPropFact(wearer.HeldPropObjectId, propLook));
            }
            else if (wearer.Model.PropHung)
            {
                facts.Add(propCtrl.BuildAttachment(wearer.HeldPropObjectId, fig.PrimaryObjectId, propLook).Fact);
            }
        }
    }

    internal void AfterSnapshot(double dt)
    {
        pendingDeltaSeconds = dt > 0d ? (float)Math.Clamp(dt, 0d, 0.25d) : 0f;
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
                ? FormattableString.Invariant($"visible=True lod={w.Lod} yaw={w.Yaw:F2} clip={w.Model.Motion.DescribeClip()}") : "visible=False") +
            $" eyes={p.Value.EyeColour} body={p.Value.Body.Key} heightCm={p.Value.Body.HeightCm}"));

    private void EnsurePlannerConfigured(FittedFrame[] loaded)
    {
        if (peopleCatalog is null || wardrobe.PlanCatalog is not null || loaded.Length == 0)
            return;
        wardrobe.ConfigurePlanner(
            WanderingResidents.BuildCatalog(loaded, peopleCatalog),
            WanderingResidents.BuildAssetLayout(loaded, peopleCatalog));
    }

    public void Dispose()
    {
        ClearVisible();
        AfterSnapshot(0);
        Assigned.Clear();
        autoFits.Clear();
        drawnAdults.Clear();
        manualOverrides.Clear();
        onTrail.Clear();
    }
}
