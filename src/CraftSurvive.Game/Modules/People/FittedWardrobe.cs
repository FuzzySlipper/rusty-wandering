using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Footwork;
using RustyWorlds.Motion;
using RustyWorlds.Presentation;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

/// <summary>A fitted frame is the unit of compatibility. The colour card belongs to the cut,
/// so one named palette can dye wool and tartan differently while keeping brass and skin intact.</summary>
internal sealed record FittedFace(string Id, float Eyes, string Town, string Portrait,
    string Age, string[] Hair, string[] Beards, Color Skin, string? WrapHair, string? TownPool)
{
    internal bool Fits(PersonAgeBand band) => band switch
    {
        PersonAgeBand.Child => ChildBand.All.Any(b => b.Id == Age),
        PersonAgeBand.YoungAdult or PersonAgeBand.Adult => Age is "young" or "adult",
        PersonAgeBand.MiddleAged => Age is "adult" or "elder",
        PersonAgeBand.Elder => Age == "elder",
        _ => false,
    };
}
internal sealed record FittedDye(string Id, Color Outer, Color Shirt, Color Legs);
internal sealed record FittedKit(string Id, string? Hat, string? Glasses, string? Neck, string? Carry,
    float BeardDrape = 0, string? HairFit = null)
{
    internal static readonly FittedKit Bare = new("bare", null, null, null, null);
}

// A stiff band presses the hair. A gathered bonnet fits around the hairstyle.
internal enum HatFit { Standard, Blocked, Bonnet }

// A fabric can borrow another cut's mesh and specify a matching painted atlas.
internal sealed record FittedCut(string Id, string Mesh, string[] Profiles, FittedDye[] Dyes,
    string? Ensemble, string? Fabric, FittedKit[] Kits, string? HairFit = null);
internal sealed record FittedLook(string Frame, FittedFace Face, FittedCut Cut, FittedDye Dye, FittedKit? Kit,
    string Hair, string Beard, HatFit Headwear, FittedBody Body, string? EyeColour = null)
{
    private string Identity => Hair == Face.Hair[0] && Beard == Face.Beards[0]
        ? Face.Id : $"{Face.Id}+{Hair}+{Beard}";
    internal string Key => $"{Identity}/{Cut.Id}/{Dye.Id}" + (Kit is null ? "" : "/" + Kit.Id);
    internal string HairMesh
    {
        get
        {
            string wrap = Face.WrapHair == Hair && Kit?.Neck != null ? "-wrap" : "";
            string hat = Headwear == HatFit.Blocked ? "-hat" : "";
            return $"groom/{Face.Id}-{Hair}{wrap}{hat}.glb";
        }
    }
    internal string? BeardMesh => Beard is "none" or "shadow" ? null : $"groom/{Face.Id}-{Beard}.glb";
    internal string? HairFit => Kit?.HairFit ?? Cut.HairFit;
    internal bool ExposedScalp { get; init; }
    /// <summary>Generated <see cref="DrawnPerson"/> from <see cref="PlacePeopleGenerator"/> backing live settlement adults (#13442).</summary>
    internal DrawnPerson? Drawn { get; init; }
    internal string? FacePaint(bool portrait)
    {
        // The usual skin carries painted hair underneath the locks.
        string? paint = ExposedScalp ? "scalp" : Beard == "shadow" ? "shadow" : null;
        return paint == null ? null : $"groom/{Face.Id}-{paint}-{(portrait ? "portrait" : "town")}.png";
    }
    internal string? EyePaint => EyeColour is null ? null : $"eyes/{EyeColour[1..]}.png";

    internal IEnumerable<string> Accessories()
    {
        if (Kit == null) yield break;
        if (Kit.Hat != null)
        {
            string crown = Headwear == HatFit.Bonnet ? "-" + Hair : "";
            yield return $"gear/{Face.Id}-{Kit.Hat}{crown}.glb";
        }
        if (Kit.Glasses != null) yield return $"gear/{Face.Id}-{Kit.Glasses}.glb";
        if (Kit.Neck != null) yield return $"gear/{Face.Id}-{Kit.Neck}.glb";
        if (Kit.Carry != null) yield return $"gear/{Kit.Carry}.glb";
    }
}

internal sealed record SignatureFit(string Notable, FittedFace Face, string Cut, string Dye, string? Kit,
    string? Glasses, string Build, int HeightCm);

internal sealed record FittedFrame(string Id, PersonGender Gender, string[] BlockedHats, string[] Bonnets,
    FittedFace[] Faces, FittedCut[] Outfits, IReadOnlyDictionary<string, double> TownWeights, FittedBodies Bodies,
    IReadOnlyDictionary<PersonId, SignatureFit> Signatures)
{
    internal ChildFit[] Children { get; init; } = [];
    private string[] ScalpCuts { get; init; } = [];

    internal static FittedFrame[] Read(string json, string builds)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        using JsonDocument bodies = JsonDocument.Parse(builds);
        static string Text(JsonElement e, string field) => e.GetProperty(field).GetString()!;
        static string[] Names(JsonElement e, string field) =>
            [.. e.GetProperty(field).EnumerateArray().Select(name => name.GetString()!)];
        static string? Optional(JsonElement e, string field) =>
            e.TryGetProperty(field, out var value) ? value.GetString() : null;
        static FittedKit[] Kits(JsonElement cut) => cut.TryGetProperty("kits", out var kits)
            ? [.. kits.EnumerateArray().Select(k => new FittedKit(Text(k, "id"), Optional(k, "hat"),
                Optional(k, "glasses"), Optional(k, "neck"), Optional(k, "carry"),
                k.TryGetProperty("beardDrape", out var amount) ? amount.GetSingle() : 0, Optional(k, "hairFit")))] : [];
        static Color Tint(JsonElement e, string area)
        {
            JsonElement rgb = e.GetProperty(area);
            return new Color(rgb[0].GetSingle(), rgb[1].GetSingle(), rgb[2].GetSingle(), 1);
        }

        Dictionary<string, double> weights = [];
        Dictionary<string, string> poolByFace = [];
        foreach (var pool in doc.RootElement.GetProperty("townFacePools").EnumerateArray())
        {
            string id = Text(pool, "id");
            weights[id] = pool.GetProperty("weight").GetDouble();
            foreach (string face in Names(pool, "faces")) poolByFace[face] = id;
        }
        ChildFit Child(JsonElement child)
        {
            var winter = child.GetProperty("winter");
            return ChildFit.Read(Text(child, "id"), Text(child, "source"), Text(child, "band"),
                child.GetProperty("eyes").GetSingle(), Names(child, "hair"), Names(child, "cuts"),
                Text(winter, "style"), Text(winter, "swatch"), Text(winter, "hat"), Text(winter, "scarf"));
        }
        FittedFace Head(JsonElement face)
        {
            string id = Text(face, "id");
            return new(id, face.GetProperty("eyes").GetSingle(), Optional(face, "town") ?? $"{id}-town.glb",
                Optional(face, "portrait") ?? $"{id}-portrait.glb", Text(face, "age"), Names(face, "hair"),
                Names(face, "beards"), Tint(face, "skin"), Optional(face, "wrapHair"), poolByFace.GetValueOrDefault(id));
        }
        return [.. doc.RootElement.GetProperty("frames").EnumerateArray().Select(frame =>
            new FittedFrame(Text(frame, "id"),
                PeopleCatalog.ParseGender(Text(frame, "gender"), FittedWardrobe.Catalog),
                frame.TryGetProperty("issuedHats", out _)
                    ? [.. Names(frame, "blockedHats"), .. Names(frame, "issuedHats")]
                    : Names(frame, "blockedHats"), Names(frame, "bonnets"),
                [.. frame.GetProperty("faces").EnumerateArray().Select(Head)],
                [.. frame.GetProperty("outfits").EnumerateArray().Select(cut =>
                    new FittedCut(Text(cut, "id"), Text(cut, "mesh"),
                        Names(cut, "profiles"),
                        [.. cut.GetProperty("dyes").EnumerateObject().Select(dye =>
                            new FittedDye(dye.Name, Tint(dye.Value, "outer"), Tint(dye.Value, "shirt"), Tint(dye.Value, "legs")))],
                        Optional(cut, "ensemble"), Optional(cut, "fabric"), Kits(cut), Optional(cut, "hairFit")))], weights,
                new FittedBodies(bodies.RootElement, Text(frame, "id")),
                frame.GetProperty("notables").EnumerateArray().ToDictionary(
                    n => TownPopulation.NotablePersonId(Text(n, "notable")),
                    n => new SignatureFit(Text(n, "notable"), Head(n), Text(n, "cut"), Text(n, "dye"),
                        Optional(n, "kit"), Optional(n, "glasses"), Text(n, "build"), n.GetProperty("heightCm").GetInt32())))
            {
                Children = [.. frame.GetProperty("children").EnumerateArray().Select(Child)],
                ScalpCuts = frame.TryGetProperty("scalpCuts", out _) ? Names(frame, "scalpCuts") : []
            })];
    }

    // A traveller's stable world ID survives every town/trail handover. Their
    // signature head never enters the matching pool for ordinary households.
    internal FittedLook? Signature(PersonId id)
    {
        if (!Signatures.TryGetValue(id, out var s)) return null;
        var body = Bodies.Preview(s.Build, s.HeightCm) ?? Bodies.Pick(id.Value, SettlementKind.Town);
        var pinned = this with { Faces = [s.Face] };
        if (pinned.Resolve(id.Value, s.Face.Id, s.Cut, s.Dye, s.Kit) is not FittedLook look) return null;
        var kit = s.Glasses == null ? look.Kit : new FittedKit("reading", null, s.Glasses, null, null);
        return look with { Body = body, Kit = kit };
    }

    internal static FittedLook? ForResident(IEnumerable<FittedFrame> frames, PersonRecord person)
        => Choose(frames, person) is { } look ? look with { EyeColour = person.Look.EyeColour } : null;

    // A town is cast together. Keep the regional draw, outfit and eye colour,
    // but use as many distinct eligible heads as the roster permits.
    // When PlacePeopleGenerator results are supplied for live settlement adults, shared ancestry
    // (regional face pool), age-weighted hair/beard grooming, and eyewear traits govern the cast (#13442).
    internal static Dictionary<PersonId, FittedLook> ForTown(
        FittedFrame[] frames,
        IEnumerable<PersonRecord> roster,
        SettlementKind kind = SettlementKind.Town,
        IReadOnlyDictionary<PersonId, DrawnPerson>? generatedAdults = null,
        WardrobeCatalog? catalog = null)
    {
        var people = roster.ToArray();
        var residents = people.Where(p => p.AgeBand != PersonAgeBand.Child).Select(p => (Person: p, Look: ForResident(frames, p)))
            .Where(item => item.Look != null).ToArray();
        var result = residents.ToDictionary(item => item.Person.Id, item => item.Look!);

        string? ResolveTargetPool(PersonRecord person, FittedLook look)
        {
            if (generatedAdults is not null && generatedAdults.TryGetValue(person.Id, out DrawnPerson? drawn))
            {
                var frame = frames.Single(f => f.Id == look.Frame);
                if (frame.Faces.Any(f => string.Equals(f.TownPool, drawn.Ancestry, StringComparison.Ordinal) && f.Fits(person.AgeBand)))
                    return drawn.Ancestry;
            }
            return look.Face.TownPool;
        }

        foreach (var group in residents.Where(item => item.Person.Origin == PersonOriginKind.TownSlot)
                     .GroupBy(item => (item.Look!.Frame, Pool: ResolveTargetPool(item.Person, item.Look!))))
        {
            var frame = frames.Single(f => f.Id == group.Key.Frame);
            var choices = group.ToDictionary(item => item.Person, item =>
            {
                string? preferredFaceId = generatedAdults is not null && generatedAdults.TryGetValue(item.Person.Id, out DrawnPerson? drawn)
                    ? drawn.Face
                    : null;
                return frame.Faces
                    .Where(f => f.TownPool == group.Key.Pool && f.Fits(item.Person.AgeBand))
                    .OrderByDescending(f => preferredFaceId is not null
                        ? string.Equals(f.Id, preferredFaceId, StringComparison.Ordinal)
                        : f == item.Look!.Face)
                    .ThenBy(f => KeyedDraw.Hash(item.Person.RecipeSeed, frame.Id, "town-face", f.Id)).ToArray();
            });
            void Assign(PersonRecord person, FittedFace face)
            {
                var look = result[person.Id];
                var body = frame.Bodies.Pick(person.RecipeSeed, kind);
                var single = frame with { Faces = [face] };
                var changed = look.Face == face ? look :
                    single.Resolve(person.RecipeSeed, "seed", look.Cut.Id, look.Dye.Id, look.Kit?.Id) ?? look;

                if (generatedAdults is not null && generatedAdults.TryGetValue(person.Id, out DrawnPerson? drawn))
                {
                    string hair = face.Hair.Contains(drawn.Hair, StringComparer.Ordinal) ? drawn.Hair : changed.Hair;
                    string beard = frame.Gender == PersonGender.Female
                        ? "none"
                        : (face.Beards.Contains(drawn.Beard, StringComparer.Ordinal) ? drawn.Beard : changed.Beard);
                    FittedKit? kit = ApplyEyewearTrait(changed.Kit, drawn.Trait(WanderingResidents.TraitEyewear));
                    DrawnPerson synced = WanderingResidents.SynchronizeDrawnLook(
                        drawn, face.Id, hair, beard, changed.Cut.Id, changed.Dye.Id, kit?.Hat, body, catalog, face.TownPool);
                    result[person.Id] = changed with
                    {
                        Hair = hair,
                        Beard = beard,
                        Kit = kit,
                        EyeColour = look.EyeColour,
                        Body = body,
                        ExposedScalp = frame.ScalpCuts.Contains(hair),
                        Drawn = synced,
                    };
                    return;
                }

                result[person.Id] = changed with { EyeColour = look.EyeColour, Body = body };
            }
            AssignDistinct(choices, Assign);
        }
        ChildFit.Cast(frames, people.Where(p => p.AgeBand == PersonAgeBand.Child), result);
        return result;
    }

    internal static FittedKit? ApplyEyewearTrait(FittedKit? kit, string? eyewear)
    {
        if (eyewear is not null)
        {
            if (kit is null)
                return new FittedKit(eyewear, null, eyewear, null, null);
            return string.Equals(kit.Glasses, eyewear, StringComparison.Ordinal)
                ? kit
                : kit with { Id = $"{kit.Id}+{eyewear}", Glasses = eyewear };
        }

        if (kit?.Glasses is null)
            return kit;
        return kit with { Glasses = null };
    }

    // Adults compete within a regional pool. Children compete across ages
    // by source identity, even when the two meshes have different names.
    internal static void AssignDistinct<T>(Dictionary<PersonRecord, T[]> choices, Action<PersonRecord, T> assign)
        where T : notnull
    {
        var owner = new Dictionary<T, PersonRecord>();
        var overflow = new List<PersonRecord>();

        // Try unused heads first. If only a flexible wearer stands in
        // the way of a unique fit, move that wearer to another choice.
        bool Match(PersonRecord person, HashSet<T> tried)
        {
            foreach (var face in choices[person].OrderBy(owner.ContainsKey))
            {
                if (!tried.Add(face)) continue;
                if (owner.TryGetValue(face, out var other) && !Match(other, tried)) continue;
                owner[face] = person;
                return true;
            }
            return false;
        }
        foreach (var person in choices.Keys.OrderBy(p => choices[p].Length).ThenBy(p => p.Id.Value))
            if (!Match(person, [])) overflow.Add(person);

        foreach (var (face, person) in owner) assign(person, face);
        var uses = owner.Keys.ToDictionary(f => f, _ => 1);
        foreach (var person in overflow)
        {
            var face = choices[person].MinBy(f => uses[f])!;
            uses[face]++;
            assign(person, face);
        }
    }

    private static FittedLook? Choose(IEnumerable<FittedFrame> frames, PersonRecord person)
    {
        if (person.AgeBand == PersonAgeBand.Child) return ChildFit.Choose(frames, person);
        if (person.Origin == PersonOriginKind.Notable)
            return frames.FirstOrDefault(f => f.Gender == person.Gender)?.Signature(person.Id);
        // A trade-specific cut follows the resident's original choice. A shared
        // profile alone must never put the smith's apron on another tradesperson.
        FittedLook? fallback = null;
        foreach (var frame in frames)
        {
            if (frame.Gender != person.Gender) continue;
            var actors = frame with { Faces = [.. frame.Faces.Where(face => face.Fits(person.AgeBand))] };
            if (actors.Faces.Length == 0) continue;
            var suitable = frame.Outfits.Where(c => c.Profiles.Contains(person.Look.ProfileId));
            if (person.Look.EnsembleId is string id)
            {
                FittedCut[] fabrics = [.. suitable.Where(c => c.Ensemble == id)];
                if (fabrics.Length > 0)
                    return (actors with { Outfits = fabrics }).Resolve(person.RecipeSeed, "seed", "seed", "seed", "seed");
            }
            fallback ??= (actors with { Outfits = [.. suitable.Where(c => c.Ensemble is null)] })
                .Resolve(person.RecipeSeed, "seed", "seed", "seed");
        }
        return fallback;
    }

    // Pick a pool after eligibility filtering, then an identity within it.
    // Adding a head must not increase its pool's share. Unlisted custom
    // heads are available by name only, including in the preview commands.
    private FittedFace[] TownFaces(ulong seed)
    {
        List<(string Key, double Weight)> available = [];
        foreach (string pool in TownWeights.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            double weight = TownWeights[pool];
            if (weight > 0 && Faces.Any(face => face.TownPool == pool))
                available.Add((pool, weight));
        }
        if (available.Count == 0) return [];
        string chosen = KeyedDraw.PickWeighted(seed, Id, "face-pool", available);
        return [.. Faces.Where(face => face.TownPool == chosen)];
    }

    /// <summary>Independent keyed draws via <see cref="KeyedDraw.Pick"/> keep someone's face stable when the outfit selection changes (#13442).</summary>
    internal FittedLook? Resolve(ulong seed, string faceId, string cutId, string dyeId, string? kitId = null)
    {
        T? Pick<T>(T[] choices, string id, string purpose, Func<T, string> name) where T : class
        {
            if (id != "seed") return choices.FirstOrDefault(c => name(c) == id);
            if (choices.Length == 0) return null;
            if (choices.Length == 1) return choices[0];
            string[] keys = new string[choices.Length];
            for (int i = 0; i < choices.Length; i++) keys[i] = name(choices[i]);
            string winner = KeyedDraw.Pick(seed, Id, purpose, keys);
            return choices.FirstOrDefault(c => string.Equals(name(c), winner, StringComparison.Ordinal));
        }

        // A short name selects the authored pair. Seeded residents can wear
        // any of the cuts and whiskers fitted to that particular head.
        string[] parts = faceId.Split('+');
        if (parts.Length is not (1 or 3)) return null;
        var face = Pick(parts[0] == "seed" ? TownFaces(seed) : Faces, parts[0], "identity", f => f.Id);
        // Unassigned service kits are available by recipe. They must not
        // change the civilian pool or its seeded order.
        var cut = Pick(cutId == "seed" ? [.. Outfits.Where(c => c.Profiles.Length > 0)] : Outfits,
            cutId, "ensemble", c => c.Id);
        var dye = cut is null ? null : Pick(cut.Dyes, dyeId, "colorway", d => d.Id);
        if (face is null || cut is null || dye is null) return null;
        // A wardrobe preview can change just the hat on an existing kit.
        // Ordinary residents keep the hat authored for their occupation.
        string[]? accessory = kitId?.Split('+', 2);
        string? kitName = accessory?[0];
        var kit = kitName switch
        {
            null => cut.Kits.FirstOrDefault(),
            "bare" => FittedKit.Bare,
            _ => Pick(cut.Kits, kitName, "accessories", k => k.Id),
        };
        if (kit is null && kitName is not (null or "seed")) return null;
        if (accessory is [_, string hat])
        {
            if (kit is null || !(BlockedHats.Contains(hat) || Bonnets.Contains(hat))) return null;
            if (kit.Hat != hat) kit = kit with { Id = $"{kit.Id}+{hat}", Hat = hat };
        }
        string? Style(string[] choices, int index, string purpose) =>
            parts.Length == 1 && faceId != "seed" ? choices.FirstOrDefault() :
                Pick(choices, parts.Length == 1 ? "seed" : parts[index], purpose, name => name);
        string? hair = Style(face.Hair, 1, "hair"), beard = Style(face.Beards, 2, "beard");
        if (hair is null || beard is null) return null;
        var fit = HatFitFor(kit?.Hat);
        return new FittedLook(Id, face, cut, dye, kit, hair, beard, fit, Bodies.Pick(seed, SettlementKind.Town))
        {
            ExposedScalp = ScalpCuts.Contains(hair)
        };
    }

    internal HatFit HatFitFor(string? hat) => hat switch
    {
        string name when Bonnets.Contains(name) => HatFit.Bonnet,
        string name when BlockedHats.Contains(name) => HatFit.Blocked,
        _ => HatFit.Standard,
    };
}

/// <summary>Cached per-frame <see cref="PlantedLegs"/>, <see cref="HipsInClip"/>, <see cref="ClipStep"/> chains, <see cref="HumanoidRagdollRig"/>, twists, shoulder anchors, and safe upper-body masks shared across residents (#13421, #13441).</summary>
internal sealed class FittedFrameMotionProfile
{
    internal FittedFrameMotionProfile(
        AnimationJointInfo[] joints,
        PlantedLegs legs,
        Stride walkStride,
        Stride? runStride,
        HipsInClip standHips,
        HipsInClip walkHips,
        JointTwist[] twists,
        AnimationJointWeight[] armsOnlyWeights,
        AnimationJointWeight[] leftArmWeights,
        AnimationJointWeight[] rightArmWeights,
        Vector3? leftShoulderModel,
        Vector3? rightShoulderModel,
        ClipStep[] standChain,
        ClipStep[] flinchChain,
        ClipStep[] staggerFallChain,
        ClipStep[] fallHoldChain,
        HumanoidRagdollRig? baseRagdollRig)
    {
        Joints = joints;
        Legs = legs;
        WalkStride = walkStride;
        RunStride = runStride;
        StandHips = standHips;
        WalkHips = walkHips;
        Twists = twists;
        ArmsOnlyWeights = armsOnlyWeights;
        LeftArmWeights = leftArmWeights;
        RightArmWeights = rightArmWeights;
        LeftShoulderModel = leftShoulderModel;
        RightShoulderModel = rightShoulderModel;
        StandChain = standChain;
        FlinchChain = flinchChain;
        StaggerFallChain = staggerFallChain;
        FallHoldChain = fallHoldChain;
        BaseRagdollRig = baseRagdollRig;
    }

    internal AnimationJointInfo[] Joints { get; }
    internal PlantedLegs Legs { get; }
    internal Stride WalkStride { get; }
    internal Stride? RunStride { get; }
    internal HipsInClip StandHips { get; }
    internal HipsInClip WalkHips { get; }
    internal JointTwist[] Twists { get; }
    internal AnimationJointWeight[] ArmsOnlyWeights { get; }
    internal AnimationJointWeight[] LeftArmWeights { get; }
    internal AnimationJointWeight[] RightArmWeights { get; }
    internal Vector3? LeftShoulderModel { get; }
    internal Vector3? RightShoulderModel { get; }
    internal ClipStep[] StandChain { get; }
    internal ClipStep[] FlinchChain { get; }
    internal ClipStep[] StaggerFallChain { get; }
    internal ClipStep[] FallHoldChain { get; }
    internal HumanoidRagdollRig? BaseRagdollRig { get; }

    internal bool MatchesJointLayout(ReadOnlySpan<AnimationJointInfo> other)
    {
        if (Joints.Length != other.Length) return false;
        for (int i = 0; i < Joints.Length; i++)
        {
            if (!string.Equals(Joints[i].Id, other[i].Id, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}

/// <summary>
/// Shared <see cref="MotionBank"/>-backed multi-part asset cache for fitted civilians (#13421).
/// Underlying part meshes, frame clip packs, <see cref="PlantedLegs"/>, and <see cref="HipsInClip"/> samples are
/// cached across residents while each <see cref="FittedFigure"/> retains its own per-wearer dyed materials and morphs.
/// </summary>
internal sealed class FittedWardrobe(IEngineContext engine) : IDisposable
{
    internal const string Root = "people/fitted/";
    internal const string Catalog = Root + "wardrobe.json";
    internal const string Bodies = Root + "bodies.json";
    internal const string MotionBankPath = Root + "bank.runtime.json";
    private const float ClothRoughness = 0.9f, EyeRoughness = 0.69f, FaceRoughness = 0.88f;
    private const string MotionSource = "Wandering fitted reactions";
    private const string MotionCredit = "UAL1 Standard";

    private readonly Dictionary<string, (RenderResource Texture, Material Material)> paints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FittedFrameMotionProfile> frameProfiles = new(StringComparer.Ordinal);
    private readonly Dictionary<(string FrameId, int ScaleMilli), HumanoidRagdollRig?> ragdollRigs = [];
    private MotionBank? bank;
    private WardrobeCatalog? planCatalog;
    private WardrobeAssetLayout? planLayout;
    private bool disposed;

    internal MotionBankPoseScratch Scratch { get; } = new();
    internal MotionBank? Bank => bank;
    internal bool MotionBankLoaded => bank is not null;
    internal WardrobeCatalog? PlanCatalog => planCatalog;
    internal WardrobeAssetLayout? PlanLayout => planLayout;
    internal int DistinctPaintsLoaded => paints.Count;

    /// <summary>Wires Wandering's <see cref="WardrobeCatalog"/> and <see cref="WardrobeAssetLayout"/> so <see cref="Dress"/> plans adult pieces through <see cref="PieceAssemblyPlanner.Plan"/> (#13442).</summary>
    internal void ConfigurePlanner(WardrobeCatalog catalog, WardrobeAssetLayout layout)
    {
        planCatalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        planLayout = layout ?? throw new ArgumentNullException(nameof(layout));
    }

    /// <summary>Opens (or returns cached) <see cref="MotionBank"/> for <c>content/game/people/fitted/bank.runtime.json</c>.</summary>
    internal MotionBank EnsureMotionBank()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (bank is not null) return bank;
        bank = MotionBank.Open(engine, MotionBankPath, contentPrefix: Root, producer: MotionSource);
        return bank;
    }

    internal FittedFrameMotionProfile? GetOrBuildMotionProfile(MotionBankLoadedBody loaded)
    {
        MotionBankBodyLevel level = loaded.Near;
        if (frameProfiles.TryGetValue(loaded.FrameId, out FittedFrameMotionProfile? cached)
            && cached.MatchesJointLayout(level.Joints.Span))
        {
            return cached;
        }

        if (!loaded.TryPlantedLegsOf(out PlantedLegs legs, out Stride walkStride, "stand", "walk"))
            return null;

        HipsInClip standHips = loaded.HipsIn(legs, "stand");
        HipsInClip walkHips = loaded.HipsIn(legs, "walk");

        Stride? runStride = null;
        if (level.TryGetActivityClip("hurry", out MotionBankLoadedClip hurryClip)
            && level.TryGetActivityClip("walk", out MotionBankLoadedClip walkClip)
            && !string.Equals(hurryClip.Name, walkClip.Name, StringComparison.Ordinal))
        {
            runStride = loaded.RunStrideOf(legs, "hurry");
        }

        JointTwist[] twists = level.Rig.Twists.Count > 0
            ? [.. level.Rig.Twists]
            : CivilianRigTwists.ResolvePresent(level.Joints.Span);

        AnimationJointWeight[] leftArm = BuildSingleArmWeights(level.Joints.Span, "clavicle_l");
        AnimationJointWeight[] rightArm = BuildSingleArmWeights(level.Joints.Span, "clavicle_r");
        AnimationJointWeight[] armsOnly = BuildArmsOnlyWeights(level.Joints.Span);
        (Vector3? leftShoulder, Vector3? rightShoulder) = SampleRestShoulders(level);

        ClipStep standStep = BuildClipStep(level, "stand", "Standing-Idle", fallbackDuration: 2.0f, rate: 1f, crossfadeSeconds: 0.20f, loop: true, holdEnd: false);
        ClipStep flinchStep = BuildClipStep(level, "flinch", "flinch", fallbackDuration: TownPeopleSim.FlinchSeconds, rate: 1f, crossfadeSeconds: 0.05f, loop: false, holdEnd: false);
        ClipStep staggerStep = BuildClipStep(level, "flinch", "flinch", fallbackDuration: TownPeopleSim.FlinchSeconds, rate: 1.15f, crossfadeSeconds: 0.05f, loop: false, holdEnd: false);
        ClipStep fallStep = BuildClipStep(level, "fall", PeoplePresence.ClipFall, fallbackDuration: TownPeopleSim.FallSeconds, rate: 1f, crossfadeSeconds: 0.08f, loop: false, holdEnd: true);

        HumanoidRagdollRig.TryResolve(level.Parts[0].Joints.Span, out HumanoidRagdollRig? baseRagdollRig, scale: 1f);

        FittedFrameMotionProfile profile = new(
            level.Joints.ToArray(),
            legs,
            walkStride,
            runStride,
            standHips,
            walkHips,
            twists,
            armsOnly,
            leftArm,
            rightArm,
            leftShoulder,
            rightShoulder,
            standChain: [standStep],
            flinchChain: [flinchStep],
            staggerFallChain: [staggerStep, fallStep],
            fallHoldChain: [fallStep],
            baseRagdollRig: baseRagdollRig);

        if (!frameProfiles.ContainsKey(loaded.FrameId))
            frameProfiles[loaded.FrameId] = profile;
        return profile;
    }

    internal HumanoidRagdollRig? GetOrResolveRagdollRig(FittedFigure figure)
    {
        float scale = figure.Look.Body.Scale > 0.1f ? figure.Look.Body.Scale : 1f;
        int scaleMilli = (int)MathF.Round(scale * 1000f);
        (string FrameId, int ScaleMilli) key = (figure.LoadedBody.FrameId, scaleMilli);
        if (ragdollRigs.TryGetValue(key, out HumanoidRagdollRig? cached))
            return cached;

        HumanoidRagdollRig.TryResolve(figure.Level.Parts[0].Joints.Span, out HumanoidRagdollRig? resolved, scale: scale);
        ragdollRigs[key] = resolved;
        return resolved;
    }

    private static ClipStep BuildClipStep(
        MotionBankBodyLevel level,
        string activityId,
        string fallbackClipName,
        float fallbackDuration,
        float rate,
        float crossfadeSeconds,
        bool loop,
        bool holdEnd)
    {
        if (level.TryGetActivityClip(activityId, out MotionBankLoadedClip clip)
            || level.TryGetClip(fallbackClipName, out clip))
        {
            if (clip.DurationSeconds > 0.05f)
                return ClipStep.FromClip(in clip, rate: rate, crossfadeSeconds: crossfadeSeconds, loop: loop, holdEnd: holdEnd);
            return new ClipStep(clip.Name, fallbackDuration, Rate: rate, CrossfadeSeconds: crossfadeSeconds, Loop: loop, HoldEnd: holdEnd);
        }

        return new ClipStep(fallbackClipName, fallbackDuration, Rate: rate, CrossfadeSeconds: crossfadeSeconds, Loop: loop, HoldEnd: holdEnd);
    }

    private Material? Paint(string? path, float roughness)
    {
        if (path is null) return null;
        if (paints.TryGetValue(path, out var saved)) return saved.Material;
        var texture = engine.Graphics.OpenResource(new RenderResourceRequest(Root + path, TextureFilter.Linear, TextureWrap.Clamp)).Handle;
        Color white = new(1, 1, 1, 1);
        var material = engine.Graphics.CreateMaterial(new MaterialRequest(white, texture, roughness, white, Vector3.Zero, 0, true));
        paints.Add(path, (texture, material));
        return material;
    }

    internal FittedFigure Dress(
        FittedLook look,
        bool portrait,
        ulong firstId,
        PersonRecord? person = null,
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        CivilianRagdollWorld? ragdollWorld = null,
        PersonLod lod = PersonLod.Near)
    {
        MotionBank activeBank = EnsureMotionBank();
        PersonAssemblyPlan plan = WanderingResidents.PlanFittedLook(look, portrait, lod, planCatalog, planLayout);

        List<MotionBankBodyPart> parts = new(plan.Pieces.Length);
        string[] relativePaths = new string[plan.Pieces.Length];
        int ornamentIndex = 0;
        for (int i = 0; i < plan.Pieces.Length; i++)
        {
            PieceSpec spec = plan.Pieces[i];
            string relPath = spec.MeshPath.StartsWith(Root, StringComparison.Ordinal)
                ? spec.MeshPath[Root.Length..]
                : spec.MeshPath;
            relativePaths[i] = relPath;
            (string partName, string slotName) = spec.Slot switch
            {
                PersonPieceSlot.Head => ("head", "head"),
                PersonPieceSlot.Coat => ("outfit", "outfit"),
                PersonPieceSlot.Hair => ("hair", "hair"),
                PersonPieceSlot.Beard => ("beard", "beard"),
                PersonPieceSlot.Hat => ($"gear_{ornamentIndex++}", "gear"),
                _ => ($"gear_{ornamentIndex++}", "gear"),
            };
            parts.Add(new MotionBankBodyPart(partName, relPath, slotName, BindByJointNames: true, MotionCredit, null));
        }

        string bodyKey = string.Join('|',
            portrait ? "p" : plan.Lod == PersonLod.Far ? "f" : "t",
            look.Frame,
            string.Join(',', relativePaths));

        MotionBankLoadedBody loaded = activeBank.OpenAssembledBody(
            bodyKey,
            look.Frame,
            parts.ToArray(),
            primaryNearPartIndex: 0);

        FittedFrameMotionProfile? profile = GetOrBuildMotionProfile(loaded);

        return new FittedFigure(
            engine,
            this,
            loaded,
            profile,
            look,
            plan,
            portrait,
            Paint(look.Cut.Fabric, ClothRoughness),
            Paint(look.EyePaint, EyeRoughness),
            Paint(look.FacePaint(portrait), FaceRoughness),
            firstId,
            person,
            surfaceAt,
            ragdollWorld);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        frameProfiles.Clear();
        ragdollRigs.Clear();
        bank?.Dispose();
        bank = null;
        foreach (var (texture, material) in paints.Values)
        {
            material.Dispose();
            texture.Dispose();
        }
        paints.Clear();
    }

    private (Vector3? Left, Vector3? Right) SampleRestShoulders(MotionBankBodyLevel level)
    {
        string clipName = level.TryGetActivityClip("stand", out MotionBankLoadedClip standClip)
            ? standClip.Name
            : "Standing-Idle";
        if (!level.Clips.ContainsKey(clipName))
            return (null, null);

        JointPose[] rest = new JointPose[level.Joints.Length];
        ReadOnlySpan<JointPose> sampled = engine.Animation.SampleModelJointPose(
            AnimationModelPoseSampleRequest.OfClip(level.Mesh, clipName, 0f, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), true),
            rest).Span;
        if (sampled.IsEmpty)
            return (null, null);

        Vector3? left = level.Rig.LeftArm is { } la && la.Upper < (uint)sampled.Length
            ? sampled[(int)la.Upper].Model.Translation
            : null;
        Vector3? right = level.Rig.RightArm is { } ra && ra.Upper < (uint)sampled.Length
            ? sampled[(int)ra.Upper].Model.Translation
            : null;
        return (left, right);
    }

    private static AnimationJointWeight[] BuildSingleArmWeights(ReadOnlySpan<AnimationJointInfo> joints, string clavicleName)
    {
        int clavicle = -1;
        for (int i = 0; i < joints.Length; i++)
        {
            if (string.Equals(joints[i].Id, clavicleName, StringComparison.Ordinal))
            {
                clavicle = i;
                break;
            }
        }

        if (clavicle < 0)
            return [];

        List<AnimationJointWeight> list = [];
        for (uint i = 0; i < (uint)joints.Length; i++)
        {
            if (DescendsFrom(joints, i, (uint)clavicle))
                list.Add(new AnimationJointWeight(i, 1f));
        }
        return [.. list];
    }

    private static AnimationJointWeight[] BuildArmsOnlyWeights(ReadOnlySpan<AnimationJointInfo> joints)
    {
        int leftClavicle = -1;
        int rightClavicle = -1;
        for (int i = 0; i < joints.Length; i++)
        {
            if (string.Equals(joints[i].Id, "clavicle_l", StringComparison.Ordinal)) leftClavicle = i;
            else if (string.Equals(joints[i].Id, "clavicle_r", StringComparison.Ordinal)) rightClavicle = i;
        }

        if (leftClavicle < 0 && rightClavicle < 0)
            return [];

        List<AnimationJointWeight> list = [];
        for (uint i = 0; i < (uint)joints.Length; i++)
        {
            if ((leftClavicle >= 0 && DescendsFrom(joints, i, (uint)leftClavicle))
                || (rightClavicle >= 0 && DescendsFrom(joints, i, (uint)rightClavicle)))
            {
                list.Add(new AnimationJointWeight(i, 1f));
            }
        }
        return [.. list];
    }

    private static bool DescendsFrom(ReadOnlySpan<AnimationJointInfo> joints, uint joint, uint ancestor)
    {
        int guard = joints.Length;
        while (joint != ancestor && joint != uint.MaxValue && joint < (uint)joints.Length && guard-- > 0)
            joint = joints[(int)joint].Parent;
        return joint == ancestor;
    }
}

/// <summary>
/// Multi-part <see cref="MotionBank"/>-backed fitted civilian figure (#13421).
/// Preserves per-wearer dyed materials and body/facial morphs while submitting lockstep multi-part
/// <c>SetLayers</c>, grounded <see cref="PlantedLegs"/> + <see cref="Steps"/> + <see cref="Footsteps"/>,
/// distance-gated head/neck look-at, all 16 <see cref="Ue5HumanoidRig"/> <c>Follow</c>/<c>Counter</c> twists
/// (<see cref="RigTwist.Resolve"/>), and rig-agnostic <see cref="MotionBankHandFrame"/> held props.
/// </summary>
internal sealed class FittedFigure : IDisposable
{
    // Head, clothing, hair, optional facial hair and up to four accessories.
    internal const ulong Slots = 8;
    private const string IdleClip = "Standing-Idle";
    private const string WalkClip = "Walk";
    private const string FlinchClip = "flinch";
    private const double BlinkInterval = 3.91;
    private const double BlinkLength = 0.22;
    private const double SyllableRate = 3.6;
    private const float MouthRange = 0.40f;
    private const float MouthRound = 0.23f;
    private const float DefaultClipDuration = 2.0f;
    private const float WorkCycleSeconds = 1.15f;
    private const float GreetCycleSeconds = 1.10f;
    private const float GreetClipRate = 1.35f;
    private const float DefaultUpperLayerWeight = 0.85f;
    private const float LookAtMaxDistanceMetres = 14f;
    private const float LookAtFadeStartMetres = 10f;
    private const float LookAtMaxYawRad = 38f * (MathF.PI / 180f);
    private const float LookAtMaxPitchRad = 18f * (MathF.PI / 180f);
    private const float LookAtEngageFovRad = 75f * (MathF.PI / 180f);
    private const float LookAtNeckWeight = 0.35f;
    private const float LookAtHeadWeight = 0.65f;
    private const float LookAtEyeHeightMetres = 1.58f;
    private const float LookAtSmoothRate = 5.5f;
    private const float LookAtActiveEpsilon = 0.01f;
    private const float PropStanceBlendSeconds = 0.14f;
    private const float DroppedPropClearanceMetres = 0.03f;
    private const float DefaultRagdollHorizontalImpulse = 115f;
    private const float DefaultRagdollLiftImpulse = 18f;
    private const float ActiveDriveStiffness = 22f;
    private const float ActiveDriveDamping = 4.5f;
    private const float ActiveDriveMaxTorque = 18f;
    private const uint Outer = 1, Shirt = 2, Legs = 3, Skin = 4;
    private const uint Face = 0, Eyes = 1;

    private readonly IEngineContext engine;
    private readonly FittedWardrobe wardrobe;
    private readonly MotionBankLoadedBody loadedBody;
    private readonly MotionBankBodyLevel level;
    private readonly FittedFrameMotionProfile? motionProfile;
    private readonly CivilianRagdollWorld? ragdollWorld;
    private readonly ulong id;
    private readonly bool portrait;
    private readonly Appearance[] pieces;
    private readonly float[] unifiedMorphWeights;
    private readonly int blinkLeftIdx;
    private readonly int blinkRightIdx;
    private readonly int mouthOpenIdx;
    private readonly int mouthOhIdx;
    private readonly TwoBoneIk[] ikScratch = new TwoBoneIk[PlantedLegs.Chains + 2];
    private readonly JointOverride[] overrideScratch = new JointOverride[PlantedLegs.Turns + 2];
    private readonly AnimationClipLayer[] layerScratch = new AnimationClipLayer[4];
    private readonly Footfall[] footfallScratch = new Footfall[4];
    private readonly MotionSequence motionSequence = new();
    private readonly HeldProp? heldPropController;
    private readonly CivilianFootworkState? footwork;
    private readonly JointTwist[] resolvedTwists;
    private readonly int[][] slavePartToPrimaryJoint;
    private readonly JointOverride[] ragdollSyncScratch;
    private readonly DynamicsRagdollLinkDrive[] activeDriveScratch;

    private AnimationInstance[]? instances;
    private HumanoidRagdoll? activeRagdoll;
    private CivilianRagdollWorld? activeRagdollWorld;
    private bool ragdollActiveDrive;
    private float ragdollBlend = 1f;
    private MotionFrame lastMotionFrame = MotionFrame.None;
    private HeldPropStance activePropStance = HeldPropStance.Carry;
    private StrikeSample activeStrikeSample = new(StrikePhase.Ready, 0f, 0f);
    private float combatElapsed;
    private uint combatSwingCount;
    private float prevFlinch;
    private TownPersonState prevPersonState = TownPersonState.Anchored;
    private CivilianMotionState? prevOverrideState;
    private bool pendingHitFlinch;
    private bool pendingHitDown;
    private Vector3 lastHitDirection = -Vector3.UnitZ;
    private float lastModelYaw;
    private float lastGroundY;
    private string? activeClip;
    private string? activeLayer;
    private float activeSpeed = 1f;
    private float activeWalkWeight;
    private float activeWalkPhase;
    private double elapsed;
    private float idlePhase;
    private float overrideWalkPhase;
    private float gesturePhase;
    private float workPhase;
    private float greetPhase;
    private float lookAtWeight;
    private float lookAtYawRad;
    private float lookAtPitchRad;
    private bool lookAtApplied;
    private bool wasFallen;
    private OfFeet<Vector3> currentHips;
    private Transform groundedPlacement;
    private float lastLowerMetres;
    private Vector3 droppedPropOriginDelta;
    private bool disposed;

    internal FittedLook Look { get; }
    internal PersonAssemblyPlan AssemblyPlan { get; }
    internal PersonLod Lod => AssemblyPlan.Lod;
    internal int PartCount => pieces.Length;
    internal MotionBankLoadedBody LoadedBody => loadedBody;
    internal MotionBankBodyLevel Level => level;
    internal FittedFrameMotionProfile? MotionProfile => motionProfile;
    internal CivilianFootworkState? Footwork => footwork;
    internal PersonHeldPropBinding? HeldProp { get; }
    internal HeldProp? HeldPropController => heldPropController;
    internal HeldPropStance ActivePropStance => activePropStance;
    internal MotionSequence Sequence => motionSequence;
    internal MotionFrame LastMotionFrame => lastMotionFrame;
    internal HumanoidRagdoll? ActiveRagdoll => activeRagdoll;
    internal StrikeSample ActiveStrikeSample => activeStrikeSample;
    internal uint CombatSwingCount => combatSwingCount;
    internal IReadOnlyList<JointTwist> Twists => resolvedTwists;
    internal ulong PrimaryObjectId => id;
    internal Appearance PrimaryAppearance => pieces[0];
    internal float LastLowerMetres => lastLowerMetres;
    internal Transform GroundedPlacement => groundedPlacement;
    internal float ActiveWalkWeight => activeWalkWeight;
    internal float ActiveWalkPhase => activeWalkPhase;
    internal ReadOnlySpan<AnimationInstance> Instances => instances is not null ? instances : ReadOnlySpan<AnimationInstance>.Empty;

    internal PersonPresenceDebugState Motion => new(
        Ready: true,
        Failed: false,
        Playing: activeClip is not null,
        Clip: activeClip,
        Speed: activeSpeed,
        ActiveLayer: activeLayer,
        LookAtActive: lookAtApplied,
        MotionBankBacked: true,
        PlantedFeet: activeRagdoll is null && (footwork?.IsPlanted ?? false),
        TwistCount: resolvedTwists.Length,
        FootfallCount: footwork?.TotalFootfalls ?? 0,
        LastSurface: footwork?.LastFootfall?.Surface.Name,
        SequenceInterrupted: motionSequence.IsInterrupted,
        RagdollActive: activeRagdoll is not null,
        RagdollResting: activeRagdoll?.IsResting ?? false,
        PropDropped: heldPropController?.IsDropped ?? false,
        PropStance: heldPropController is { IsHeld: true } ? activePropStance.ToString().ToLowerInvariant() : null);

    internal FittedFigure(
        IEngineContext engine,
        FittedWardrobe wardrobe,
        MotionBankLoadedBody loadedBody,
        FittedFrameMotionProfile? motionProfile,
        FittedLook look,
        PersonAssemblyPlan assemblyPlan,
        bool portrait,
        Material? fabric,
        Material? iris,
        Material? facePaint,
        ulong firstId,
        PersonRecord? person = null,
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        CivilianRagdollWorld? ragdollWorld = null)
    {
        this.engine = engine;
        this.wardrobe = wardrobe;
        this.loadedBody = loadedBody;
        level = loadedBody.Near;
        this.motionProfile = motionProfile;
        this.ragdollWorld = ragdollWorld;
        Look = look;
        AssemblyPlan = assemblyPlan;
        this.portrait = portrait;
        id = firstId;

        int partCount = level.Parts.Count;
        pieces = new Appearance[partCount];
        for (int i = 0; i < partCount; i++)
            pieces[i] = engine.Animation.CreateAnimatedMeshAppearance(new(level.Parts[i].Mesh));

        Appearance headLook = pieces[0];
        Appearance clothes = pieces[1];

        if (facePaint != null || iris != null)
        {
            List<MeshMaterialBinding> paint = [];
            if (facePaint != null) paint.Add(new(Face, facePaint));
            if (iris != null) paint.Add(new(Eyes, iris));
            engine.Animation.UpdateAnimatedMeshMaterials(new(headLook, paint.ToArray()));
        }

        // Exposed hands and neck share the face's complexion.
        if (fabric is not null)
        {
            engine.Animation.UpdateAnimatedMeshMaterials(new(clothes, new MeshMaterialBinding[]
            {
                new(Outer, fabric), new(Shirt, fabric), new(Legs, fabric),
            }));
        }

        static MeshMaterialFactors Dye(uint slot, Color tint) =>
            new(slot, false, new Color(1, 1, 1, 1), false, Vector3.Zero, 0, true, tint);
        engine.Animation.UpdateAnimatedMeshMaterialFactors(new(clothes, new[]
        {
            Dye(Outer, look.Dye.Outer), Dye(Shirt, look.Dye.Shirt), Dye(Legs, look.Dye.Legs),
            Dye(Skin, look.Face.Skin),
        }));

        // Unified morph array across head, outfit, hair, beard, and accessories (submitted via MotionBankBodyLevel.SetMorphWeights).
        unifiedMorphWeights = new float[level.MorphTargets.Length];
        if (level.TryGetMorphIndex(look.Body.Key, out int bodyIdx))
            unifiedMorphWeights[bodyIdx] = 1f;
        if (look.HairFit is string hairFit && level.TryGetMorphIndex(hairFit, out int hairFitIdx))
            unifiedMorphWeights[hairFitIdx] = 1f;
        if (level.TryGetMorphIndex("beard_drape", out int beardDrapeIdx))
            unifiedMorphWeights[beardDrapeIdx] = look.Kit?.BeardDrape ?? 0f;

        blinkLeftIdx = level.Rig.Face.BlinkLeft >= 0 ? level.Rig.Face.BlinkLeft
            : level.TryGetMorphIndex("blink_L", out int bl) ? bl : -1;
        blinkRightIdx = level.Rig.Face.BlinkRight >= 0 ? level.Rig.Face.BlinkRight
            : level.TryGetMorphIndex("blink_R", out int br) ? br : -1;
        mouthOpenIdx = level.Rig.Face.MouthOpen >= 0 ? level.Rig.Face.MouthOpen
            : level.TryGetMorphIndex("mouth_open", out int mo) ? mo : -1;
        mouthOhIdx = level.Rig.Face.MouthOh >= 0 ? level.Rig.Face.MouthOh
            : level.TryGetMorphIndex("mouth_oh", out int mh) ? mh : -1;

        resolvedTwists = motionProfile is not null
            ? motionProfile.Twists
            : level.Rig.Twists.Count > 0
                ? [.. level.Rig.Twists]
                : CivilianRigTwists.ResolvePresent(level.Joints.Span);

        if (!portrait && motionProfile is not null)
        {
            float scale = look.Body.Scale > 0.1f ? look.Body.Scale : 1f;
            footwork = new CivilianFootworkState(
                motionProfile.WalkStride.Scaled(scale),
                new StepsTuning(),
                motionProfile.RunStride?.Scaled(scale),
                surfaceAt);
            currentHips = motionProfile.Legs.Hips;
        }

        if (!portrait && person is not null)
        {
            HeldProp = PersonHeldProps.AssignForRig(person, level.Rig);
            if (HeldProp is PersonHeldPropBinding binding)
                heldPropController = new HeldProp(binding.CarryGrip);
        }

        if (motionProfile is { StandChain.Length: > 0 })
            motionSequence.Start(motionProfile.StandChain, loopChain: true);

        // Precompute part-to-primary joint maps once so multi-part ragdoll sync allocates 0 bytes/frame.
        slavePartToPrimaryJoint = new int[partCount][];
        int maxSlaveJoints = 0;
        MotionBankBodyPartLevel primaryPart = level.Parts[0];
        slavePartToPrimaryJoint[0] = [];
        for (int p = 1; p < partCount; p++)
        {
            ReadOnlySpan<AnimationJointInfo> partJoints = level.Parts[p].Joints.Span;
            int[] map = new int[partJoints.Length];
            for (int j = 0; j < partJoints.Length; j++)
                map[j] = primaryPart.TryJoint(partJoints[j].Id, out uint primIdx) ? (int)primIdx : -1;
            slavePartToPrimaryJoint[p] = map;
            if (partJoints.Length > maxSlaveJoints) maxSlaveJoints = partJoints.Length;
        }
        ragdollSyncScratch = maxSlaveJoints > 0 ? new JointOverride[maxSlaveJoints] : [];

        int linkCount = motionProfile?.BaseRagdollRig?.LinkCount ?? 10;
        activeDriveScratch = new DynamicsRagdollLinkDrive[linkCount];
        Array.Fill(activeDriveScratch, new DynamicsRagdollLinkDrive(ActiveDriveStiffness, ActiveDriveDamping, ActiveDriveMaxTorque));
    }

    internal void MoveOrigin(Vector3 delta)
    {
        footwork?.MoveOrigin(delta);
        groundedPlacement = groundedPlacement with { Translation = groundedPlacement.Translation + delta };
        lastGroundY += delta.Y;
        if (heldPropController is { IsDropped: true })
            droppedPropOriginDelta += delta;
    }

    /// <summary>Notifies this fitted figure of a real connecting blow from <c>TownBlows</c> so <see cref="MotionSequence"/> immediately interrupts with <c>Flinch</c> or <c>Stagger -&gt; Fall</c> (#13441).</summary>
    internal void NotifyHit(Vector3 impactDirection, bool wentDown)
    {
        if (disposed) return;
        Vector3 horiz = impactDirection with { Y = 0f };
        if (horiz.LengthSquared() > 1e-6f)
            lastHitDirection = Vector3.Normalize(horiz);

        if (wentDown)
        {
            pendingHitDown = true;
            pendingHitFlinch = false;
            if (motionProfile is { StaggerFallChain.Length: > 0 })
                motionSequence.Interrupt(motionProfile.StaggerFallChain, resumeBase: false);
        }
        else
        {
            pendingHitFlinch = true;
            if (motionProfile is { FlinchChain.Length: > 0 } && !motionSequence.Current.HoldEnd)
                motionSequence.Interrupt(motionProfile.FlinchChain, resumeBase: true);
        }
    }

    /// <summary>
    /// Spawns a live 11-bone <c>ue5-core-82</c> <see cref="HumanoidRagdoll"/> on this fitted figure's primary
    /// <see cref="AnimationInstance"/> (with zero-allocation slave-part sync and grounded held-prop drop) (#13441).
    /// Requires at least one published snapshot so the Engine holds an evaluated pose.
    /// </summary>
    internal bool TrySpawnRagdoll(
        CivilianRagdollWorld world,
        Vector3 impulse,
        RagdollRegion region = RagdollRegion.Chest,
        bool activeDrive = false,
        float blend = 1f,
        HumanoidRagdollTuning? tuning = null)
    {
        if (disposed || portrait || instances is null || instances.Length == 0)
            return false;
        if (activeRagdoll is not null)
            return true;

        ReadOnlySpan<JointPose> liveJoints = engine.Animation.ReadJointPose(instances[0]).Joints.Span;
        if (liveJoints.Length == 0)
            return false;

        HumanoidRagdollRig? rig = wardrobe.GetOrResolveRagdollRig(this);
        if (rig is null)
            return false;

        DropHeldProp(liveJoints, lastGroundY);

        HumanoidRagdoll ragdoll = world.Spawn(instances[0], rig, tuning);
        Vector3 horizontalDir = impulse with { Y = 0f };
        Vector3 torque = horizontalDir.LengthSquared() > 1e-6f
            ? Vector3.Cross(Vector3.UnitY, Vector3.Normalize(horizontalDir)) * 9f + Vector3.UnitY * 6f
            : new Vector3(0f, 6f, -8f);
        ragdoll.ApplyHitImpulse(engine.Dynamics, region, impulse, torque);

        if (activeDrive)
            ragdoll.SetDrive(engine.Dynamics, activeDriveScratch, DynamicsRagdollRoot.Simulated);
        float clampedBlend = Math.Clamp(blend, 0f, 1f);
        if (MathF.Abs(clampedBlend - ragdoll.Blend) > 1e-4f)
            ragdoll.SetBlend(engine.Dynamics, clampedBlend);

        activeRagdoll = ragdoll;
        activeRagdollWorld = world;
        ragdollActiveDrive = activeDrive;
        ragdollBlend = clampedBlend;
        motionSequence.ClearInterrupt();
        return true;
    }

    /// <summary>Releases any active <see cref="HumanoidRagdoll"/> and restores clip-driven animation cleanly (#13441).</summary>
    internal void ReleaseRagdoll()
    {
        if (activeRagdoll is null) return;
        if (activeRagdollWorld is not null)
            activeRagdollWorld.Release(activeRagdoll);
        else
            activeRagdoll.Dispose();
        activeRagdoll = null;
        activeRagdollWorld = null;
        ragdollActiveDrive = false;
        ragdollBlend = 1f;
    }

    /// <summary>Drops any currently held prop cleanly onto <paramref name="groundY"/> from the live hand joint pose (#13441).</summary>
    internal void DropHeldProp(ReadOnlySpan<JointPose> primaryJoints, float groundY)
    {
        if (heldPropController is null || heldPropController.IsDropped || HeldProp is not PersonHeldPropBinding binding)
            return;

        droppedPropOriginDelta = Vector3.Zero;
        if (!primaryJoints.IsEmpty && level.Parts[0].TryJoint(binding.JointName, out uint handJoint) && handJoint < (uint)primaryJoints.Length)
        {
            heldPropController.DropFromJointPose(
                primaryJoints[(int)handJoint].World,
                groundY,
                rollRadians: MathF.PI * 0.5f,
                groundClearance: DroppedPropClearanceMetres);
        }
        else
        {
            heldPropController.Drop(
                groundedPlacement.Translation,
                lastModelYaw,
                groundY,
                rollRadians: MathF.PI * 0.5f,
                groundClearance: DroppedPropClearanceMetres);
        }
    }

    /// <summary>Builds the detached dropped-prop <see cref="AppearanceFact"/> shifted by any post-drop <see cref="MoveOrigin"/> deltas (#13441 R13441-1).</summary>
    internal AppearanceFact BuildDroppedPropFact(ulong objectId, Appearance appearance)
    {
        Transform dropped = heldPropController!.DroppedTransform;
        if (droppedPropOriginDelta != Vector3.Zero)
            dropped = dropped with { Translation = dropped.Translation + droppedPropOriginDelta };
        return RustyWorlds.Presentation.HeldProp.Detached(objectId, appearance, in dropped);
    }

    /// <summary>Re-attaches a dropped prop back onto the bearer's hand joint in Carry stance (#13441).</summary>
    internal void PickupHeldProp()
    {
        if (heldPropController is not { IsDropped: true } || HeldProp is not PersonHeldPropBinding binding)
            return;
        activePropStance = HeldPropStance.Carry;
        droppedPropOriginDelta = Vector3.Zero;
        heldPropController.Pickup(binding.CarryGrip);
    }

    /// <summary>
    /// Advances <see cref="Steps"/> and <see cref="Footsteps"/> for this placement and computes the grounded
    /// placement transform (with <see cref="PlantedLegs.Lower"/> applied) ahead of <see cref="Facts"/>.
    /// </summary>
    internal void UpdateGroundPlacement(
        in Transform rawPlacement,
        float modelYawRadians,
        float deltaSeconds,
        bool fallen,
        float strideSpeed,
        Action<Footfall>? onFootfall = null)
    {
        lastModelYaw = modelYawRadians;
        lastGroundY = rawPlacement.Translation.Y;

        if (activeRagdoll is not null)
            return;

        if (portrait || fallen || footwork is null || motionProfile is null)
        {
            if (fallen) wasFallen = true;
            groundedPlacement = rawPlacement;
            lastLowerMetres = 0f;
            return;
        }

        if (!footwork.Initialized || wasFallen)
        {
            footwork.Appear(rawPlacement.Translation, modelYawRadians);
            wasFallen = false;
        }
        else if (deltaSeconds > 0f)
        {
            FootstepPosture posture = new()
            {
                MoveSpeed = MathF.Max(0f, strideSpeed),
                Encumbrance = HeldProp.HasValue ? 0.15f : 0f,
            };
            int emitted = footwork.Step(rawPlacement.Translation, modelYawRadians, deltaSeconds, posture, footfallScratch);
            if (onFootfall is not null)
            {
                for (int i = 0; i < emitted; i++)
                    onFootfall(footfallScratch[i]);
            }
        }

        OfFeet<Vector3> hips = HipsInClip.Mix(
            motionProfile.StandHips.At(idlePhase),
            motionProfile.WalkHips.At(footwork.Phase),
            footwork.Walks);
        currentHips = hips;

        Transform placed = new(
            footwork.LocalFeet,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, footwork.ModelYaw),
            rawPlacement.Scale);
        float lower = motionProfile.Legs.Lower(footwork.Steps, placed, hips);
        if (!float.IsFinite(lower)) lower = 0f;
        lastLowerMetres = lower;
        groundedPlacement = placed with { Translation = placed.Translation - Vector3.UnitY * lower };
    }

    internal AppearanceFact[] Facts(Transform placement)
    {
        Transform finalPlacement = !portrait && footwork is { Initialized: true } ? groundedPlacement : placement;
        var facts = new AppearanceFact[pieces.Length];
        for (int i = 0; i < facts.Length; i++)
            facts[i] = new(id + (ulong)i, false, 0, finalPlacement, pieces[i], true, RenderLayer.Scene, ShadowCasting.Cast);
        return facts;
    }

    internal void Animate(
        double dt,
        bool walking,
        bool talking,
        float? fallen,
        float flinch,
        in ActiveTownPersonSnapshot? snapshot = null,
        Vector3? playerLocalPos = null,
        CivilianMotionTestOverride? testOverride = null)
    {
        if (disposed) return;

        if (instances is null)
        {
            instances = new AnimationInstance[pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
                instances[i] = engine.Animation.CreateInstance(new(pieces[i], id + (ulong)i));
        }

        double stepDt = Math.Clamp(dt, 0d, 0.25d);
        elapsed += stepDt;

        // Resolve semantic motion state and MotionBank activity id from snapshot + optional animation test override.
        CivilianMotionState state = snapshot is { } snap
            ? CivilianMotionPolicy.ResolveState(snap, HeldProp.HasValue, testOverride)
            : fallen.HasValue ? CivilianMotionState.Fallen
            : flinch > 0f ? CivilianMotionState.Flinching
            : talking ? CivilianMotionState.Conversing
            : walking ? CivilianMotionState.Walking
            : testOverride?.State ?? CivilianMotionState.Idle;

        // 0. Live HumanoidRagdoll lifecycle & zero-alloc multi-part sync (explicit test mode or intended-death hook; villagers never die from random blows) (#13441).
        if (!portrait && state == CivilianMotionState.Ragdoll)
        {
            if (activeRagdoll is null && ragdollWorld is not null)
            {
                Vector3 fallbackDir = new(-MathF.Sin(lastModelYaw), 0f, -MathF.Cos(lastModelYaw));
                Vector3 hitDir = lastHitDirection.LengthSquared() > 1e-6f ? lastHitDirection : fallbackDir;
                Vector3 impulse = testOverride?.RagdollImpulse
                    ?? (hitDir * DefaultRagdollHorizontalImpulse + Vector3.UnitY * DefaultRagdollLiftImpulse);
                TrySpawnRagdoll(
                    ragdollWorld,
                    impulse,
                    RagdollRegion.Chest,
                    activeDrive: testOverride?.ActiveRagdollDrive ?? false,
                    blend: testOverride?.RagdollBlend ?? 1f);
            }

            if (activeRagdoll is not null)
            {
                bool wantDrive = testOverride?.ActiveRagdollDrive ?? ragdollActiveDrive;
                float wantBlend = Math.Clamp(testOverride?.RagdollBlend ?? ragdollBlend, 0f, 1f);
                if (wantDrive != ragdollActiveDrive)
                {
                    if (wantDrive) activeRagdoll.SetDrive(engine.Dynamics, activeDriveScratch, DynamicsRagdollRoot.Simulated);
                    else activeRagdoll.ClearDrive(engine.Dynamics);
                    ragdollActiveDrive = wantDrive;
                }
                if (MathF.Abs(wantBlend - ragdollBlend) > 1e-4f)
                {
                    activeRagdoll.SetBlend(engine.Dynamics, wantBlend);
                    ragdollBlend = wantBlend;
                }

                SyncSlavePartsToRagdoll();
                activeClip = "ragdoll";
                activeLayer = ragdollActiveDrive ? "ragdoll-drive" : "ragdoll";
                activeSpeed = 1f;
                activeWalkWeight = 0f;
                lookAtWeight = 0f;
                lookAtApplied = false;
                prevOverrideState = testOverride?.State;
                return;
            }
        }
        else if (activeRagdoll is not null)
        {
            ReleaseRagdoll();
            PickupHeldProp();
            motionSequence.ClearInterrupt();
            wasFallen = true;
        }

        string resolvedActivityId = snapshot is { } activitySnap
            ? CivilianMotionPolicy.ResolveActivityId(state, activitySnap)
            : CivilianMotionPolicy.ResolveActivityId(state);

        // Advance normalized phases for idle & routine cycles.
        float standDuration = level.TryGetActivityClip("stand", out MotionBankLoadedClip standClip) && standClip.DurationSeconds > 0.05f
            ? standClip.DurationSeconds
            : level.TryGetClip(IdleClip, out standClip) && standClip.DurationSeconds > 0.05f
                ? standClip.DurationSeconds
                : DefaultClipDuration;
        idlePhase = (idlePhase + (float)(stepDt / standDuration)) % 1f;
        workPhase = (workPhase + (float)(stepDt / WorkCycleSeconds)) % 1f;
        greetPhase = (greetPhase + (float)(stepDt / GreetCycleSeconds)) % 1f;

        bool hasStateOverride = testOverride?.State is not null;
        bool forcedWalkOverride = testOverride?.State == CivilianMotionState.Walking;
        bool suppressWalkOverride = hasStateOverride && !forcedWalkOverride;
        bool activeFall = state is CivilianMotionState.Fallen or CivilianMotionState.StaggerFall || fallen.HasValue;

        // 0b. Update MotionSequence priority hit-reaction interrupts (Flinch, Stagger -> Fall HoldEnd) & HeldProp drops (#13441).
        CivilianMotionState? overrideState = testOverride?.State;
        if (overrideState != prevOverrideState)
        {
            if (prevOverrideState is CivilianMotionState.Flinching or CivilianMotionState.StaggerFall or CivilianMotionState.Fallen or CivilianMotionState.Ragdoll)
            {
                motionSequence.ClearInterrupt();
                PickupHeldProp();
            }

            if (motionProfile is not null)
            {
                if (overrideState == CivilianMotionState.Flinching)
                {
                    motionSequence.Interrupt(motionProfile.FlinchChain, resumeBase: true);
                }
                else if (overrideState == CivilianMotionState.StaggerFall)
                {
                    motionSequence.Interrupt(motionProfile.StaggerFallChain, resumeBase: false);
                    DropHeldPropFromCurrentPose();
                }
                else if (overrideState == CivilianMotionState.Fallen)
                {
                    motionSequence.Interrupt(motionProfile.FallHoldChain, resumeBase: false);
                    DropHeldPropFromCurrentPose();
                }
            }

            if (overrideState == CivilianMotionState.CombatStrike)
            {
                combatElapsed = 0f;
                combatSwingCount = 0;
            }
            prevOverrideState = overrideState;
        }

        if (pendingHitDown)
        {
            pendingHitDown = false;
            pendingHitFlinch = false;
            if (motionProfile is not null && (!motionSequence.IsInterrupted || !motionSequence.Current.HoldEnd))
                motionSequence.Interrupt(motionProfile.StaggerFallChain, resumeBase: false);
            DropHeldPropFromCurrentPose();
        }
        else if (pendingHitFlinch)
        {
            pendingHitFlinch = false;
            if (motionProfile is not null && !activeFall && !motionSequence.IsInterrupted)
                motionSequence.Interrupt(motionProfile.FlinchChain, resumeBase: true);
        }

        if (snapshot is { } liveSnap)
        {
            if (liveSnap.State == TownPersonState.Down && prevPersonState != TownPersonState.Down)
            {
                if (motionProfile is not null && liveSnap.Fallen < 0.25f && !motionSequence.IsInterrupted)
                    motionSequence.Interrupt(motionProfile.StaggerFallChain, resumeBase: false);
                DropHeldPropFromCurrentPose();
            }
            else if (liveSnap.State == TownPersonState.Rising)
            {
                if (motionSequence.IsInterrupted)
                    motionSequence.ClearInterrupt();
            }
            else if (prevPersonState is TownPersonState.Down or TownPersonState.Rising
                && liveSnap.State is not (TownPersonState.Down or TownPersonState.Rising))
            {
                if (motionSequence.IsInterrupted)
                    motionSequence.ClearInterrupt();
                PickupHeldProp();
            }

            prevPersonState = liveSnap.State;
        }

        if (flinch > 0f && (prevFlinch <= 0f || flinch > prevFlinch + 0.05f) && !activeFall && motionProfile is not null)
            motionSequence.Interrupt(motionProfile.FlinchChain, resumeBase: true);
        prevFlinch = flinch;

        lastMotionFrame = motionSequence.HasSequence ? motionSequence.Step((float)stepDt) : MotionFrame.None;

        // 0c. Multi-stance HeldProp grip blending (Carry / Work / Ready) with 0 allocations (#13441).
        if (heldPropController is { IsHeld: true } && HeldProp is PersonHeldPropBinding heldBinding)
        {
            HeldPropStance targetStance = PersonHeldProps.StanceForMotionState(state);
            if (targetStance != activePropStance)
            {
                activePropStance = targetStance;
                heldPropController.SwitchGrip(heldBinding.GripForStance(targetStance), PropStanceBlendSeconds);
            }
            heldPropController.Step((float)stepDt);
        }

        // 0d. CombatTiming 3-equal-thirds strike sampling when in CombatStrike test mode (#13441).
        CivilianSwingPattern activeStrikePattern = CivilianSwingPattern.ForehandRight;
        if (state == CivilianMotionState.CombatStrike)
        {
            combatElapsed += (float)stepDt;
            activeStrikeSample = CivilianCombatStrikePolicy.Sample(combatElapsed, combatSwingCount, out activeStrikePattern);
            if (activeStrikeSample.Phase == StrikePhase.Ready)
            {
                combatElapsed %= CivilianCombatStrikePolicy.CycleSeconds;
                combatSwingCount++;
                activeStrikeSample = CivilianCombatStrikePolicy.Sample(combatElapsed, combatSwingCount, out activeStrikePattern);
            }
        }
        else
        {
            activeStrikeSample = new StrikeSample(StrikePhase.Ready, 0f, 0f);
        }

        // 1. Multi-part clip layering via MotionBankBodyLevel.SetLayers + MotionSequence MotionFrame.ToClipLayer.
        int layerCount = 0;
        ReadOnlyMemory<AnimationJointWeight> activeWeights = ReadOnlyMemory<AnimationJointWeight>.Empty;
        string? nextActiveLayer = null;
        string? nextActiveClip = null;
        float nextSpeed = 1f;
        float submittedWalkWeight = 0f;
        float submittedWalkPhase = 0f;
        string? activeArmPoseActivity = null;
        float activeArmPoseWeight = 0f;

        bool sequenceDrivesFullFall = motionSequence.IsInterrupted
            && lastMotionFrame.HasClip
            && (string.Equals(lastMotionFrame.Clip, PeoplePresence.ClipFall, StringComparison.Ordinal)
                || (string.Equals(lastMotionFrame.Clip, FlinchClip, StringComparison.Ordinal)
                    && (state == CivilianMotionState.StaggerFall || snapshot is { State: TownPersonState.Down })));

        if (sequenceDrivesFullFall && TryResolveClip(lastMotionFrame.Clip, lastMotionFrame.Clip, out MotionBankLoadedClip seqReactionClip))
        {
            layerScratch[layerCount++] = lastMotionFrame.ToClipLayer(seqReactionClip.ClipIndex, weight: 1f);
            nextActiveClip = seqReactionClip.Name;
            nextActiveLayer = string.Equals(seqReactionClip.Name, PeoplePresence.ClipFall, StringComparison.Ordinal)
                ? (motionSequence.IsCompleted && lastMotionFrame.HoldEnd ? "fall-hold" : "stagger-fall")
                : "stagger";
            activeFall = true;
        }
        else if (activeFall && TryResolveClip("fall", PeoplePresence.ClipFall, out MotionBankLoadedClip fallClip))
        {
            float clamped = Math.Clamp(fallen ?? 1f, 0f, 1f);
            layerScratch[layerCount++] = new AnimationClipLayer(fallClip.ClipIndex, clamped, Normalized: true, Weight: 1f, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U);
            nextActiveClip = fallClip.Name;
        }
        else
        {
            // Base layer: driven by MotionSequence base chain (Standing-Idle) or explicit test clip if requested.
            MotionBankLoadedClip baseClip = standClip;
            MotionBankLoadedClip seqBaseClip = default;
            bool useSequenceBase = string.IsNullOrWhiteSpace(testOverride?.ActivityOrClip)
                && !motionSequence.IsInterrupted
                && lastMotionFrame.HasClip
                && TryResolveClip(lastMotionFrame.Clip, IdleClip, out seqBaseClip);
            if (useSequenceBase)
            {
                baseClip = seqBaseClip;
            }
            else if (!string.IsNullOrWhiteSpace(testOverride?.ActivityOrClip)
                && TryResolveClip(testOverride.ActivityOrClip, testOverride.ActivityOrClip, out MotionBankLoadedClip forcedBase))
            {
                baseClip = forcedBase;
            }
            else if (!level.Clips.ContainsKey(baseClip.Name) && level.TryGetClip(IdleClip, out MotionBankLoadedClip fallbackIdle))
            {
                baseClip = fallbackIdle;
            }

            if (level.Clips.Count > 0)
            {
                layerScratch[layerCount++] = useSequenceBase
                    ? lastMotionFrame.ToClipLayer(baseClip.ClipIndex, weight: 1f)
                    : new AnimationClipLayer(baseClip.ClipIndex, idlePhase, Normalized: true, Weight: 1f, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U);
                nextActiveClip = baseClip.Name;
            }

            // Locomotion layer: test override drives playback weight & phase independently of live movement until cleared (#13421 R13421-3).
            string locoActivity = resolvedActivityId is "walk" or "stroll" or "hurry" ? resolvedActivityId : "walk";
            bool wantsWalk = !portrait && !suppressWalkOverride && (forcedWalkOverride || walking || state == CivilianMotionState.Walking || (footwork is { Walks: > 0.01f }));
            if (wantsWalk && TryResolveClip(locoActivity, WalkClip, out MotionBankLoadedClip walkClip))
            {
                float walkDuration = walkClip.DurationSeconds > 0.05f ? walkClip.DurationSeconds : DefaultClipDuration;
                float walkPhase;
                float walkWeight;
                if (forcedWalkOverride)
                {
                    overrideWalkPhase = (overrideWalkPhase + (float)(stepDt / walkDuration)) % 1f;
                    walkPhase = overrideWalkPhase;
                    walkWeight = 1f;
                }
                else if (footwork is { Initialized: true })
                {
                    walkPhase = footwork.Phase;
                    walkWeight = Math.Clamp(footwork.Walks, walking ? 0.25f : 0f, 1f);
                }
                else
                {
                    overrideWalkPhase = (overrideWalkPhase + (float)(stepDt / walkDuration)) % 1f;
                    walkPhase = overrideWalkPhase;
                    walkWeight = 1f;
                }

                if (walkWeight > 0.001f)
                {
                    submittedWalkWeight = walkWeight;
                    submittedWalkPhase = walkPhase;
                    layerScratch[layerCount++] = new AnimationClipLayer(walkClip.ClipIndex, walkPhase, Normalized: true, Weight: walkWeight, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U);
                    if (forcedWalkOverride || walking || walkWeight >= 0.25f)
                    {
                        nextActiveClip = walkClip.Name;
                        nextSpeed = !forcedWalkOverride && snapshot is { } s && s.Stride > 0.1f ? Math.Clamp(s.Stride / 1.35f, 0.7f, 1.5f) : 1f;
                    }
                }
            }

            // Upper-body carry / work / shelter / converse / greet / test-layer overlay via MotionBankBodyLevel.SetLayers + arm IK (#13421 R13421-1).
            string? upperActivity = !string.IsNullOrWhiteSpace(testOverride?.LayerId)
                ? testOverride.LayerId
                : hasStateOverride
                    ? CivilianMotionPolicy.ResolveUpperLayerActivity(state)
                    : talking
                        ? "converse"
                        : CivilianMotionPolicy.ResolveUpperLayerActivity(state);

            if (upperActivity is not null)
            {
                bool isBuiltInPoseActivity = upperActivity is "carry" or "work" or "shelter" or "greet";
                float defaultWeight = upperActivity is "carry" or "work" or "shelter" ? 1f : DefaultUpperLayerWeight;
                float layerWeight = Math.Clamp(testOverride is not null ? testOverride.LayerWeight : defaultWeight, 0f, 1f);

                if (layerWeight > 0.001f)
                {
                    if (TryResolveClip(upperActivity, upperActivity, out MotionBankLoadedClip upperClip))
                    {
                        bool needsClipLayer = submittedWalkWeight > 0.001f
                            || !string.Equals(upperClip.Name, baseClip.Name, StringComparison.Ordinal);
                        if (needsClipLayer)
                        {
                            float upperDuration = upperClip.DurationSeconds > 0.05f ? upperClip.DurationSeconds : DefaultClipDuration;
                            float rate = string.Equals(upperActivity, "greet", StringComparison.Ordinal) ? GreetClipRate : 1f;
                            gesturePhase = (gesturePhase + (float)(stepDt * rate / upperDuration)) % 1f;
                            float layerPhase = string.Equals(upperClip.Name, baseClip.Name, StringComparison.Ordinal) ? idlePhase : gesturePhase;
                            ReadOnlyMemory<AnimationJointWeight> mask = SelectMaskForUpperActivity(upperActivity, upperClip.Name);
                            if (!mask.IsEmpty)
                            {
                                activeWeights = mask;
                                layerScratch[layerCount++] = new AnimationClipLayer(
                                    upperClip.ClipIndex,
                                    layerPhase,
                                    Normalized: true,
                                    Weight: layerWeight,
                                    Additive: false,
                                    ReferenceTime: 0f,
                                    JointWeightsStart: 0U,
                                    JointWeightsLen: (uint)mask.Length);
                                nextActiveLayer = upperActivity;
                            }
                        }
                    }

                    if (isBuiltInPoseActivity)
                    {
                        activeArmPoseActivity = upperActivity;
                        activeArmPoseWeight = layerWeight;
                        nextActiveLayer = upperActivity;
                    }
                }
            }

            // Priority hit-reaction Flinch interrupt driven by MotionSequence -> MotionFrame.ToClipLayer (#13441).
            if (motionSequence.IsInterrupted
                && lastMotionFrame.HasClip
                && string.Equals(lastMotionFrame.Clip, FlinchClip, StringComparison.Ordinal)
                && TryResolveClip("flinch", FlinchClip, out MotionBankLoadedClip seqFlinch))
            {
                float flinchWeight = ReactionEnvelopeWeight(lastMotionFrame.NormalizedTime);
                if (flinchWeight > 0.001f)
                {
                    layerScratch[layerCount++] = lastMotionFrame.ToClipLayer(seqFlinch.ClipIndex, weight: flinchWeight);
                    nextActiveLayer = FlinchClip;
                }
            }
            else if (flinch > 0f && TryResolveClip("flinch", FlinchClip, out MotionBankLoadedClip flinchClip))
            {
                float flinchPhase = Math.Clamp(1f - flinch, 0f, 1f);
                float flinchWeight = MathF.Min(1f, flinch * 2f);
                layerScratch[layerCount++] = new AnimationClipLayer(flinchClip.ClipIndex, flinchPhase, Normalized: true, Weight: flinchWeight, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U);
                nextActiveLayer = FlinchClip;
            }
        }

        if (layerCount > 0)
            level.SetLayers(engine.Animation, instances, layerScratch.AsMemory(0, layerCount), activeWeights, wardrobe.Scratch);

        activeClip = nextActiveClip;
        activeLayer = nextActiveLayer;
        activeSpeed = nextSpeed;
        activeWalkWeight = submittedWalkWeight;
        activeWalkPhase = submittedWalkPhase;

        // 2. Grounded PlantedLegs IK + distinct carry/work/shelter/greet/combat arm IK + distance-gated Look-at + all 16 Ue5HumanoidRig twists via MotionBankBodyLevel.SetPose.
        int ikCount = 0;
        int overrideCount = 0;
        bool bypassStationaryLegIk = forcedWalkOverride && (footwork is null || footwork.Walks < 0.05f);
        if (!portrait && !activeFall && !bypassStationaryLegIk && footwork is { Initialized: true } && motionProfile is not null)
        {
            overrideCount = motionProfile.Legs.Pose(
                footwork.Steps,
                groundedPlacement,
                currentHips,
                weight: 1f,
                ikScratch,
                overrideScratch,
                out ikCount);
        }

        if (!portrait && !activeFall && state == CivilianMotionState.CombatStrike && activeStrikeSample.Phase != StrikePhase.Ready)
        {
            ikCount += AppendCombatStrikeArmIk(activeStrikeSample, activeStrikePattern, ikScratch.AsSpan(ikCount));
            activeLayer = activeStrikeSample.Phase switch
            {
                StrikePhase.WindUp => "strike:windup",
                StrikePhase.Active => "strike:active",
                _ => "strike:recovery",
            };
        }
        else if (!portrait && !activeFall && activeArmPoseActivity is not null && activeArmPoseWeight > 0.001f)
        {
            ikCount += AppendRoutineArmIk(
                activeArmPoseActivity,
                activeArmPoseWeight,
                submittedWalkWeight,
                submittedWalkPhase,
                ikScratch.AsSpan(ikCount));
        }

        if (!portrait && !activeFall && playerLocalPos is Vector3 playerPos)
            overrideCount += AppendLookAtOverrides(playerPos, (float)stepDt, overrideScratch.AsSpan(overrideCount));
        else
        {
            lookAtWeight = 0f;
            lookAtApplied = false;
        }

        level.SetPose(
            engine.Animation,
            instances,
            ikCount > 0 ? ikScratch.AsMemory(0, ikCount) : ReadOnlyMemory<TwoBoneIk>.Empty,
            overrideCount > 0 ? overrideScratch.AsMemory(0, overrideCount) : ReadOnlyMemory<JointOverride>.Empty,
            resolvedTwists.Length > 0 ? resolvedTwists : ReadOnlyMemory<JointTwist>.Empty,
            wardrobe.Scratch);

        // 3. Unified morphs (build shape + hair fit + beard drape + blink + speech) via MotionBankBodyLevel.SetMorphWeights.
        double blinkTime = elapsed % BlinkInterval;
        float shut = (float)Math.Max(0, 1 - Math.Abs(2 * blinkTime / BlinkLength - 1));
        bool speaking = talking || state is CivilianMotionState.Conversing or CivilianMotionState.Greeting;
        float speech = speaking ? (float)Math.Max(0, Math.Sin(elapsed * Math.Tau * SyllableRate)) : 0f;
        if ((uint)blinkLeftIdx < (uint)unifiedMorphWeights.Length) unifiedMorphWeights[blinkLeftIdx] = shut;
        if ((uint)blinkRightIdx < (uint)unifiedMorphWeights.Length) unifiedMorphWeights[blinkRightIdx] = shut;
        if ((uint)mouthOpenIdx < (uint)unifiedMorphWeights.Length) unifiedMorphWeights[mouthOpenIdx] = speech * MouthRange;
        if ((uint)mouthOhIdx < (uint)unifiedMorphWeights.Length) unifiedMorphWeights[mouthOhIdx] = speech * MouthRound;

        if (unifiedMorphWeights.Length > 0)
            level.SetMorphWeights(engine.Animation, instances, unifiedMorphWeights, scratch: wardrobe.Scratch);
    }

    private bool TryResolveClip(string activityId, string fallbackClipName, out MotionBankLoadedClip clip)
    {
        if (level.TryGetActivityClip(activityId, out clip)) return true;
        if (level.TryGetClip(activityId, out clip)) return true;
        if (!string.Equals(activityId, fallbackClipName, StringComparison.Ordinal) && level.TryGetClip(fallbackClipName, out clip)) return true;
        clip = default;
        return false;
    }

    private bool ResolvePrimaryHandIsLeft(string activityId)
    {
        if (HeldProp is PersonHeldPropBinding prop)
            return string.Equals(prop.JointName, PersonHeldProps.Ue5LeftHandJoint, StringComparison.Ordinal);

        if (wardrobe.Bank is { } bank
            && bank.Manifest.Activities.TryGetValue(activityId, out MotionBankActivity? meta)
            && meta.HandIntents is { Count: > 0 })
        {
            for (int i = 0; i < meta.HandIntents.Count; i++)
            {
                if (string.Equals(meta.HandIntents[i].Mode, activityId, StringComparison.OrdinalIgnoreCase))
                    return string.Equals(meta.HandIntents[i].Side, "L", StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(meta.HandIntents[0].Side, "L", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private ReadOnlyMemory<AnimationJointWeight> SelectMaskForUpperActivity(string activityId, string clipName)
    {
        if (motionProfile is not null)
        {
            if (string.Equals(activityId, "carry", StringComparison.Ordinal))
            {
                AnimationJointWeight[] carryMask = ResolvePrimaryHandIsLeft(activityId)
                    ? motionProfile.LeftArmWeights
                    : motionProfile.RightArmWeights;
                if (carryMask.Length > 0) return carryMask;
            }
            else if (string.Equals(activityId, "greet", StringComparison.Ordinal))
            {
                if (motionProfile.RightArmWeights.Length > 0) return motionProfile.RightArmWeights;
            }
            else if (string.Equals(activityId, "work", StringComparison.Ordinal)
                || string.Equals(activityId, "shelter", StringComparison.Ordinal))
            {
                if (motionProfile.ArmsOnlyWeights.Length > 0) return motionProfile.ArmsOnlyWeights;
            }
        }

        return SelectSafeUpperMask(clipName);
    }

    private int AppendRoutineArmIk(
        string activityId,
        float weight,
        float walkWeight,
        float walkPhase,
        Span<TwoBoneIk> destination)
    {
        if (motionProfile is null || destination.Length == 0 || weight <= 0.001f)
            return 0;

        int written = 0;
        bool leftPrimary = ResolvePrimaryHandIsLeft(activityId);

        if (string.Equals(activityId, "carry", StringComparison.Ordinal))
        {
            float bob = walkWeight > 0.01f ? 0.025f * walkWeight * MathF.Sin(walkPhase * MathF.Tau * 2f) : 0f;
            if (TryBuildArmIk(
                isLeft: leftPrimary,
                lateralReach: 0.08f,
                upReach: -0.48f + bob,
                forwardReach: 0.56f,
                poleLateral: 0.35f,
                poleUp: -0.55f,
                poleForward: -0.35f,
                weight,
                out TwoBoneIk carryChain))
            {
                destination[written++] = carryChain;
            }
            return written;
        }

        if (string.Equals(activityId, "work", StringComparison.Ordinal))
        {
            float stroke = MathF.Sin(workPhase * MathF.Tau);
            float sweep = MathF.Cos(workPhase * MathF.Tau);
            if (written < destination.Length && TryBuildArmIk(
                isLeft: leftPrimary,
                lateralReach: -0.22f,
                upReach: -0.34f + (0.14f * stroke),
                forwardReach: 0.62f + (0.10f * sweep),
                poleLateral: 0.55f,
                poleUp: -0.45f,
                poleForward: -0.20f,
                weight,
                out TwoBoneIk dominantWork))
            {
                destination[written++] = dominantWork;
            }
            if (written < destination.Length && TryBuildArmIk(
                isLeft: !leftPrimary,
                lateralReach: -0.28f,
                upReach: -0.42f - (0.04f * stroke),
                forwardReach: 0.52f + (0.04f * sweep),
                poleLateral: 0.45f,
                poleUp: -0.50f,
                poleForward: -0.25f,
                weight,
                out TwoBoneIk steadyWork))
            {
                destination[written++] = steadyWork;
            }
            return written;
        }

        if (string.Equals(activityId, "shelter", StringComparison.Ordinal))
        {
            if (written < destination.Length && TryBuildArmIk(
                isLeft: false,
                lateralReach: -0.34f,
                upReach: -0.24f,
                forwardReach: 0.38f,
                poleLateral: 0.35f,
                poleUp: -0.60f,
                poleForward: 0.10f,
                weight,
                out TwoBoneIk rightShelter))
            {
                destination[written++] = rightShelter;
            }
            if (written < destination.Length && TryBuildArmIk(
                isLeft: true,
                lateralReach: -0.34f,
                upReach: -0.30f,
                forwardReach: 0.42f,
                poleLateral: 0.35f,
                poleUp: -0.60f,
                poleForward: 0.10f,
                weight,
                out TwoBoneIk leftShelter))
            {
                destination[written++] = leftShelter;
            }
            return written;
        }

        if (string.Equals(activityId, "greet", StringComparison.Ordinal))
        {
            float sway = 0.10f * MathF.Sin(greetPhase * MathF.Tau);
            if (TryBuildArmIk(
                isLeft: false,
                lateralReach: 0.24f + sway,
                upReach: 0.08f,
                forwardReach: 0.46f,
                poleLateral: 0.45f,
                poleUp: -0.35f,
                poleForward: 0.12f,
                weight,
                out TwoBoneIk greetWave))
            {
                destination[written++] = greetWave;
            }
            return written;
        }

        return 0;
    }

    private bool TryBuildArmIk(
        bool isLeft,
        float lateralReach,
        float upReach,
        float forwardReach,
        float poleLateral,
        float poleUp,
        float poleForward,
        float weight,
        out TwoBoneIk chain)
    {
        MotionBankArm? arm = isLeft ? level.Rig.LeftArm : level.Rig.RightArm;
        Vector3? shoulderOpt = isLeft ? motionProfile?.LeftShoulderModel : motionProfile?.RightShoulderModel;
        if (arm is not { ReachLength: > 0.05f } resolvedArm || shoulderOpt is not Vector3 shoulder)
        {
            chain = default;
            return false;
        }

        // Model space: +X is left, -X is right, +Y is up, +Z is forward.
        float sideSign = isLeft ? 1f : -1f;
        float r = resolvedArm.ReachLength;
        Vector3 target = shoulder + new Vector3(lateralReach * sideSign * r, upReach * r, forwardReach * r);
        Vector3 pole = shoulder + new Vector3(poleLateral * sideSign * r, poleUp * r, poleForward * r);
        chain = new TwoBoneIk(
            resolvedArm.Upper,
            resolvedArm.Lower,
            resolvedArm.Hand,
            PoseSpace.Model,
            target,
            pole,
            Math.Clamp(weight, 0f, 1f));
        return true;
    }

    private ReadOnlyMemory<AnimationJointWeight> SelectSafeUpperMask(string clipName)
    {
        bool allPartsHaveClip = true;
        for (int i = 0; i < level.Parts.Count; i++)
        {
            if (!level.Parts[i].TryGetClip(clipName, out _))
            {
                allPartsHaveClip = false;
                break;
            }
        }

        if (allPartsHaveClip && !level.Rig.UpperBodyWeights.IsEmpty)
            return level.Rig.UpperBodyWeights;
        if (motionProfile is not null && motionProfile.ArmsOnlyWeights.Length > 0)
            return motionProfile.ArmsOnlyWeights;
        return level.Rig.UpperBodyWeights;
    }

    private int AppendLookAtOverrides(Vector3 playerLocalPos, float dt, Span<JointOverride> destination)
    {
        if (level.Rig.Head is not uint headJoint || destination.Length == 0)
        {
            lookAtWeight = 0f;
            lookAtApplied = false;
            return 0;
        }

        Vector3 myPos = groundedPlacement.Translation;
        Vector3 toPlayer = playerLocalPos - myPos;
        float distSq = toPlayer.LengthSquared();
        float maxDistSq = LookAtMaxDistanceMetres * LookAtMaxDistanceMetres;
        float targetWeight = 0f;
        float targetYaw = 0f;
        float targetPitch = 0f;

        if (distSq <= maxDistSq && distSq > 0.04f)
        {
            float yaw = footwork is { Initialized: true } ? footwork.ModelYaw : 0f;
            float dist = MathF.Sqrt(distSq);
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdDot = (toPlayer.X * sinY) + (toPlayer.Z * cosY);
            float leftDot = (toPlayer.X * cosY) - (toPlayer.Z * sinY);
            float relYawRad = MathF.Atan2(leftDot, fwdDot);

            if (MathF.Abs(relYawRad) <= LookAtEngageFovRad)
            {
                float horiz = MathF.Sqrt((toPlayer.X * toPlayer.X) + (toPlayer.Z * toPlayer.Z));
                float dy = (playerLocalPos.Y + LookAtEyeHeightMetres) - (myPos.Y + LookAtEyeHeightMetres);
                targetYaw = Math.Clamp(relYawRad, -LookAtMaxYawRad, LookAtMaxYawRad);
                targetPitch = Math.Clamp(-MathF.Atan2(dy, MathF.Max(horiz, 0.25f)), -LookAtMaxPitchRad, LookAtMaxPitchRad);

                float distFade = dist <= LookAtFadeStartMetres
                    ? 1f
                    : Math.Clamp((LookAtMaxDistanceMetres - dist) / MathF.Max(0.1f, LookAtMaxDistanceMetres - LookAtFadeStartMetres), 0f, 1f);
                float fovFade = 1f - Math.Clamp((MathF.Abs(relYawRad) - LookAtMaxYawRad) / MathF.Max(0.1f, LookAtEngageFovRad - LookAtMaxYawRad), 0f, 1f);
                targetWeight = distFade * fovFade;
            }
        }

        float alpha = dt <= 0f ? 1f : 1f - MathF.Exp(-LookAtSmoothRate * dt);
        lookAtWeight += (targetWeight - lookAtWeight) * alpha;
        lookAtYawRad += (targetYaw - lookAtYawRad) * alpha;
        lookAtPitchRad += (targetPitch - lookAtPitchRad) * alpha;

        if (lookAtWeight <= LookAtActiveEpsilon)
        {
            lookAtApplied = false;
            return 0;
        }

        int written = 0;
        if (level.Rig.Neck01 is uint neckJoint && written < destination.Length)
        {
            Quaternion qNeck = Quaternion.CreateFromAxisAngle(Vector3.UnitY, lookAtYawRad * LookAtNeckWeight)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, lookAtPitchRad * LookAtNeckWeight);
            destination[written++] = JointOverride.AddLocalRotation(neckJoint, qNeck, lookAtWeight);
        }

        if (written < destination.Length)
        {
            Quaternion qHead = Quaternion.CreateFromAxisAngle(Vector3.UnitY, lookAtYawRad * LookAtHeadWeight)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, lookAtPitchRad * LookAtHeadWeight);
            destination[written++] = JointOverride.AddLocalRotation(headJoint, qHead, lookAtWeight);
        }

        lookAtApplied = written > 0;
        return written;
    }

    private void DropHeldPropFromCurrentPose()
    {
        if (heldPropController is null || heldPropController.IsDropped)
            return;
        ReadOnlySpan<JointPose> joints = instances is { Length: > 0 }
            ? engine.Animation.ReadJointPose(instances[0]).Joints.Span
            : ReadOnlySpan<JointPose>.Empty;
        DropHeldProp(joints, lastGroundY);
    }

    private void SyncSlavePartsToRagdoll()
    {
        if (activeRagdoll is null || instances is null || instances.Length <= 1)
            return;
        ReadOnlySpan<JointPose> primaryPoses = engine.Animation.ReadJointPose(instances[0]).Joints.Span;
        if (primaryPoses.IsEmpty)
            return;

        float blend = Math.Clamp(activeRagdoll.Blend, 0f, 1f);
        if (blend <= 0f)
        {
            for (int p = 1; p < instances.Length; p++)
            {
                engine.Animation.SetPose(new AnimationPoseRequest(
                    instances[p],
                    ReadOnlyMemory<TwoBoneIk>.Empty,
                    ReadOnlyMemory<JointOverride>.Empty,
                    ReadOnlyMemory<JointTwist>.Empty));
            }
            return;
        }

        // primaryPoses already reflects activeRagdoll.Blend over the clip on instances[0];
        // copying those evaluated world poses at full weight (1f) prevents double-blending slave parts
        // back toward their own clip when Blend < 1 (e.g. craft.people.anim ragdoll-active at 0.70, #13441 R13441-2).
        for (int p = 1; p < instances.Length; p++)
        {
            int[] map = slavePartToPrimaryJoint[p];
            int count = 0;
            for (int j = 0; j < map.Length; j++)
            {
                int primIdx = map[j];
                if ((uint)primIdx >= (uint)primaryPoses.Length) continue;
                Transform w = primaryPoses[primIdx].World;
                if (!IsFinite(w.Translation) || !IsFinite(w.Rotation)) continue;
                ragdollSyncScratch[count++] = JointOverride.Place(
                    (uint)j,
                    PoseSpace.World,
                    w.Translation,
                    Quaternion.Normalize(w.Rotation),
                    1f);
            }

            engine.Animation.SetPose(new AnimationPoseRequest(
                instances[p],
                ReadOnlyMemory<TwoBoneIk>.Empty,
                count > 0 ? ragdollSyncScratch.AsMemory(0, count) : ReadOnlyMemory<JointOverride>.Empty,
                ReadOnlyMemory<JointTwist>.Empty));
        }
    }

    private int AppendCombatStrikeArmIk(in StrikeSample sample, CivilianSwingPattern pattern, Span<TwoBoneIk> destination)
    {
        if (motionProfile is null || destination.Length == 0)
            return 0;

        float p = Math.Clamp(sample.PhaseProgress, 0f, 1f);
        float eased = p * p * (3f - 2f * p);

        (float latA, float upA, float fwdA, float latB, float upB, float fwdB) = (pattern, sample.Phase) switch
        {
            (CivilianSwingPattern.ForehandRight, StrikePhase.WindUp) => (0.12f, -0.22f, 0.36f, 0.42f, 0.24f, 0.14f),
            (CivilianSwingPattern.ForehandRight, StrikePhase.Active) => (0.42f, 0.24f, 0.14f, -0.34f, -0.18f, 0.78f),
            (CivilianSwingPattern.ForehandRight, _) => (-0.34f, -0.18f, 0.78f, 0.12f, -0.22f, 0.36f),

            (CivilianSwingPattern.BackhandRight, StrikePhase.WindUp) => (0.10f, -0.24f, 0.38f, -0.38f, 0.10f, 0.24f),
            (CivilianSwingPattern.BackhandRight, StrikePhase.Active) => (-0.38f, 0.10f, 0.24f, 0.44f, -0.06f, 0.74f),
            (CivilianSwingPattern.BackhandRight, _) => (0.44f, -0.06f, 0.74f, 0.10f, -0.24f, 0.38f),

            (_, StrikePhase.WindUp) => (0.08f, -0.24f, 0.34f, 0.18f, -0.10f, 0.08f),
            (_, StrikePhase.Active) => (0.18f, -0.10f, 0.08f, 0.04f, -0.04f, 0.88f),
            _ => (0.04f, -0.04f, 0.88f, 0.08f, -0.24f, 0.34f),
        };

        float lat = latA + (latB - latA) * eased;
        float up = upA + (upB - upA) * eased;
        float fwd = fwdA + (fwdB - fwdA) * eased;
        int written = 0;
        if (TryBuildArmIk(
            isLeft: false,
            lateralReach: lat,
            upReach: up,
            forwardReach: fwd,
            poleLateral: 0.48f,
            poleUp: -0.32f,
            poleForward: -0.16f,
            weight: 1f,
            out TwoBoneIk strikeChain))
        {
            destination[written++] = strikeChain;
        }
        return written;
    }

    private static float ReactionEnvelopeWeight(float normalizedTime)
    {
        float t = Math.Clamp(normalizedTime, 0f, 1f);
        float fadeIn = Math.Clamp((t + 0.06f) / 0.16f, 0f, 1f);
        float fadeOut = Math.Clamp((1f - t) / 0.24f, 0f, 1f);
        float m = MathF.Min(fadeIn, fadeOut);
        return m * m * (3f - 2f * m);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ReleaseRagdoll();
        if (instances != null)
        {
            foreach (var instance in instances) instance.Dispose();
            instances = null;
        }
        foreach (var piece in pieces) piece.Dispose();
    }
}

/// <summary>One scene placement. Keep the previous appearances alive until publication has unbound them.</summary>
internal sealed class FittedPlacement(ulong firstId) : IDisposable
{
    private readonly List<FittedFigure> retired = [];
    private FittedFigure? figure;
    private bool published;
    private Transform placement;
    private float modelYaw;
    private bool walking;
    private float? fallen;
    private float flinch;
    private ActiveTownPersonSnapshot? snapshot;
    private Vector3? playerLocalPos;
    private CivilianMotionTestOverride? testOverride;

    internal FittedLook? Look => figure?.Look;
    internal PersonLod Lod => figure?.Lod ?? PersonLod.Near;
    internal FittedFigure? Figure => figure;
    internal PersonPresenceDebugState Motion => figure?.Motion ?? default;
    internal bool PropHung { get; set; }

    internal void Set(
        FittedWardrobe wardrobe,
        FittedLook look,
        Transform transform,
        bool portrait,
        bool moving,
        float? fallPhase = null,
        float hit = 0,
        float yawRadians = 0f,
        float deltaSeconds = 0f,
        in ActiveTownPersonSnapshot? snap = null,
        Vector3? playerPos = null,
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        Action<Footfall>? onFootfall = null,
        CivilianMotionTestOverride? motionOverride = null,
        CivilianRagdollWorld? ragdollWorld = null,
        PersonLod lod = PersonLod.Near)
    {
        PersonLod effectiveLod = portrait ? PersonLod.Near : lod;
        if (Look != look || figure is null || Lod != effectiveLod)
        {
            Clear();
            figure = wardrobe.Dress(look, portrait, firstId, snap?.Person, surfaceAt, ragdollWorld, effectiveLod);
            PropHung = false;
        }
        placement = transform;
        modelYaw = yawRadians;
        walking = moving;
        fallen = fallPhase;
        flinch = hit;
        snapshot = snap;
        playerLocalPos = playerPos;
        testOverride = motionOverride;
        figure?.UpdateGroundPlacement(transform, yawRadians, deltaSeconds, fallPhase.HasValue, snap?.Stride ?? 0f, onFootfall);
    }

    internal void MoveOrigin(Vector3 delta) => figure?.MoveOrigin(delta);

    internal void Clear()
    {
        if (figure is not null) retired.Add(figure);
        figure = null;
        published = false;
        PropHung = false;
    }

    internal AppearanceFact[] Facts()
    {
        published = figure is not null;
        return figure?.Facts(placement) ?? [];
    }

    internal void AfterSnapshot(double dt, bool talking)
    {
        foreach (FittedFigure old in retired) old.Dispose();
        retired.Clear();
        if (published) figure?.Animate(dt, walking, talking, fallen, flinch, snapshot, playerLocalPos, testOverride);
        published = false;
    }

    public void Dispose()
    {
        Clear();
        AfterSnapshot(0, false);
    }
}
