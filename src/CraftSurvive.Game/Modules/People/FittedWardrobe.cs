using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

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
    internal static Dictionary<PersonId, FittedLook> ForTown(FittedFrame[] frames, IEnumerable<PersonRecord> roster,
        SettlementKind kind = SettlementKind.Town)
    {
        var people = roster.ToArray();
        var residents = people.Where(p => p.AgeBand != PersonAgeBand.Child).Select(p => (Person: p, Look: ForResident(frames, p)))
            .Where(item => item.Look != null).ToArray();
        var result = residents.ToDictionary(item => item.Person.Id, item => item.Look!);
        foreach (var group in residents.Where(item => item.Person.Origin == PersonOriginKind.TownSlot)
                     .GroupBy(item => (item.Look!.Frame, item.Look.Face.TownPool)))
        {
            var frame = frames.Single(f => f.Id == group.Key.Frame);
            var choices = group.ToDictionary(item => item.Person, item => frame.Faces
                .Where(f => f.TownPool == group.Key.TownPool && f.Fits(item.Person.AgeBand))
                .OrderByDescending(f => f == item.Look!.Face)
                .ThenBy(f => TownPopulation.Hash($"face|{item.Person.RecipeSeed:x16}|{f.Id}")).ToArray());
            void Assign(PersonRecord person, FittedFace face)
            {
                var look = result[person.Id];
                var body = frame.Bodies.Pick(person.RecipeSeed, kind);
                var single = frame with { Faces = [face] };
                var changed = look.Face == face ? look :
                    single.Resolve(person.RecipeSeed, "seed", look.Cut.Id, look.Dye.Id, look.Kit?.Id) ?? look;
                result[person.Id] = changed with { EyeColour = look.EyeColour, Body = body };
            }
            AssignDistinct(choices, Assign);
        }
        ChildFit.Cast(frames, people.Where(p => p.AgeBand == PersonAgeBand.Child), result);
        return result;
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
        Dictionary<string, double> available = [];
        foreach (var (pool, weight) in TownWeights)
            if (weight > 0 && Faces.Any(face => face.TownPool == pool)) available[pool] = weight;
        if (available.Count == 0) return [];
        string chosen = TownPopulation.WeightedPick(available, TownPopulation.Unit($"recipe|{seed:x16}|face-pool"));
        return [.. Faces.Where(face => face.TownPool == chosen)];
    }

    /// <summary>Independent rolls keep someone's face stable when the outfit selection changes.</summary>
    internal FittedLook? Resolve(ulong seed, string faceId, string cutId, string dyeId, string? kitId = null)
    {
        T? Pick<T>(T[] choices, string id, string purpose, Func<T, string> name) where T : class
        {
            if (id != "seed") return choices.FirstOrDefault(c => name(c) == id);
            if (choices.Length == 0) return null;
            double unit = TownPopulation.Unit($"recipe|{seed:x16}|{purpose}");
            return choices[Math.Min((int)(choices.Length * unit), choices.Length - 1)];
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

/// <summary>Only the fitted pieces are resources. Each wearer owns its playback and material choices.</summary>
internal sealed class FittedWardrobe(IEngineContext engine) : IDisposable
{
    internal const string Root = "people/fitted/";
    internal const string Catalog = Root + "wardrobe.json";
    internal const string Bodies = Root + "bodies.json";
    private const float ClothRoughness = 0.9f, EyeRoughness = 0.69f, FaceRoughness = 0.88f;
    private const string MotionSource = "Wandering fitted reactions";
    private const string MotionCredit = "UAL1 Standard";
    private readonly Dictionary<string, RenderResource> reactions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RenderResource> pieces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RenderResource Texture, Material Material)> paints = new(StringComparer.Ordinal);

    private RenderResource Open(string name, string frame)
    {
        if (!pieces.TryGetValue(name, out RenderResource? mesh))
        {
            using ContentReference file = engine.Content.OpenReference(new(Root + name));
            if (!reactions.TryGetValue(frame, out var pack))
            {
                using ContentReference clips = engine.Content.OpenReference(new(Root + frame + ".clips.glb"));
                reactions[frame] = pack = engine.Animation.OpenAnimationClipPackFromContent(new(clips));
            }
            pieces[name] = mesh = engine.Animation.OpenAnimatedMeshFromContent(new(file));
            engine.Animation.AssociateAnimationClipPackByJointNames(new(mesh, pack, MotionSource, MotionCredit));
        }
        return mesh;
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

    internal FittedFigure Dress(FittedLook look, bool portrait, ulong firstId)
    {
        RenderResource Piece(string name) => Open(name, look.Frame);
        return new(engine, look, Piece(portrait ? look.Face.Portrait : look.Face.Town), Piece(look.Cut.Mesh),
            Paint(look.Cut.Fabric, ClothRoughness), Paint(look.EyePaint, EyeRoughness), Paint(look.FacePaint(portrait), FaceRoughness),
            Piece(look.HairMesh), look.BeardMesh is string file ? Piece(file) : null,
            look.Accessories().Select(Piece), firstId);
    }

    public void Dispose()
    {
        foreach (RenderResource mesh in pieces.Values) mesh.Dispose();
        pieces.Clear();
        foreach (var pack in reactions.Values) pack.Dispose();
        reactions.Clear();
        foreach (var (texture, material) in paints.Values)
        {
            material.Dispose();
            texture.Dispose();
        }
        paints.Clear();
    }
}

/// <summary>The skinned pieces share a bind frame and clips. Start all on the same snapshot,
/// and let the Engine evaluate the motion. Whiskers follow the face's expression channels.</summary>
internal sealed class FittedFigure : IDisposable
{
    // Head, clothing, hair, optional facial hair and up to four accessories.
    internal const ulong Slots = 8;
    private const int BeardIndex = 3;
    private const string Idle = "Standing-Idle";
    private const string Walk = "Walk";
    private const string Flinch = "flinch";
    private const double BlinkInterval = 3.91;
    private const double BlinkLength = 0.22;
    private const double SyllableRate = 3.6;
    private const float MouthRange = 0.40f;
    private const float MouthRound = 0.23f;
    private const uint Outer = 1, Shirt = 2, Legs = 3, Skin = 4;
    private const uint Face = 0, Eyes = 1;
    private readonly IEngineContext engine;
    private readonly ulong id;
    private readonly Appearance[] pieces;
    private readonly List<(int Slot, string[] Targets, float[] Weights)> expressions = [];
    private readonly List<(int Slot, float[] Weights)> shapes = [];
    private AnimationInstance[]? instances;
    private string? playing;
    private double elapsed;

    internal FittedLook Look { get; }
    internal PersonPresenceDebugState Motion => new(true, false, playing is not null, playing, 1f);

    internal FittedFigure(IEngineContext engine, FittedLook look, RenderResource identity, RenderResource outfit,
        Material? fabric, Material? iris, Material? facePaint, RenderResource hair, RenderResource? beard,
        IEnumerable<RenderResource> accessories, ulong firstId)
    {
        this.engine = engine;
        Look = look;
        id = firstId;
        // Beards share the speech channels. Only longer cuts also carry a
        // collar shape, so each animated piece needs its own weight array.
        void BindExpression(int slot, RenderResource mesh)
        {
            string[] targets = [.. engine.Animation.ReadMorphTargets(mesh).ToArray().Select(t => t.Name)];
            expressions.Add((slot, targets, new float[targets.Length]));
        }
        BindExpression(0, identity);
        if (beard != null) BindExpression(BeardIndex, beard);
        Appearance Wear(RenderResource resource) => engine.Animation.CreateAnimatedMeshAppearance(new(resource));
        var clothes = Wear(outfit);
        var gear = accessories.ToArray();
        pieces = beard is null
            ? [Wear(identity), clothes, Wear(hair), .. gear.Select(Wear)]
            : [Wear(identity), clothes, Wear(hair), Wear(beard), .. gear.Select(Wear)];
        void BindShape(int slot, RenderResource mesh, string? layer = null)
        {
            var names = engine.Animation.ReadMorphTargets(mesh).Span;
            if (names.Length == 0) return; // Hats and spectacles stay with the head.
            float[] shape = new float[names.Length];
            for (int i = 0; i < names.Length; i++)
                if (names[i].Name == look.Body.Key || names[i].Name == layer) shape[i] = 1;
            shapes.Add((slot, shape));
        }
        BindShape(1, outfit);
        BindShape(2, hair, look.HairFit);
        for (int i = 0; i < gear.Length; i++) BindShape(pieces.Length - gear.Length + i, gear[i]);
        if (facePaint != null || iris != null)
        {
            List<MeshMaterialBinding> paint = [];
            if (facePaint != null) paint.Add(new(Face, facePaint));
            if (iris != null) paint.Add(new(Eyes, iris));
            engine.Animation.UpdateAnimatedMeshMaterials(new(pieces[0], paint.ToArray()));
        }
        // Exposed hands and neck share the face's complexion.
        if (fabric is not null)
            engine.Animation.UpdateAnimatedMeshMaterials(new(clothes, new MeshMaterialBinding[]
            {
                new(Outer, fabric), new(Shirt, fabric), new(Legs, fabric),
            }));
        static MeshMaterialFactors Dye(uint slot, Color tint) =>
            new(slot, false, new Color(1, 1, 1, 1), false, Vector3.Zero, 0, true, tint);
        engine.Animation.UpdateAnimatedMeshMaterialFactors(new(clothes, new[]
        {
            Dye(Outer, look.Dye.Outer), Dye(Shirt, look.Dye.Shirt), Dye(Legs, look.Dye.Legs),
            Dye(Skin, look.Face.Skin),
        }));
    }

    internal AppearanceFact[] Facts(Transform placement)
    {
        var facts = new AppearanceFact[pieces.Length];
        for (int i = 0; i < facts.Length; i++)
            facts[i] = new(id + (ulong)i, false, 0, placement, pieces[i], true, RenderLayer.Scene, ShadowCasting.Cast);
        return facts;
    }

    private float? sampled;

    internal void Animate(double dt, bool walking, bool talking, float? fallen, float flinch)
    {
        instances ??= [.. pieces.Select((piece, i) => engine.Animation.CreateInstance(new(piece, id + (ulong)i)))];
        string clip = fallen.HasValue ? PeoplePresence.ClipFall : flinch > 0 ? Flinch : walking ? Walk : Idle;
        // Sample every layer at the same simulation phase, including recovery
        // in reverse and re-entry into view while already on the ground.
        float? phase = fallen ?? (flinch > 0 ? 1 - flinch : null);
        if (playing != clip || phase != sampled)
        {
            foreach (var part in instances)
                if (phase is float at)
                    engine.Animation.SetPlayback(new(part, AnimationPlaybackKind.Sample, clip, AnimationLoopMode.Once, 0, 1, false, 0, false, at));
                else
                    engine.Animation.SetPlayback(new(part, AnimationPlaybackKind.Play, clip, AnimationLoopMode.Repeat, 1, 1, true, 0, false, 0));
            foreach (var (slot, shape) in shapes) engine.Animation.SetMorphWeights(new(instances[slot], shape));
            playing = clip;
            sampled = phase;
        }

        elapsed += dt;
        double blinkTime = elapsed % BlinkInterval;
        float shut = (float)Math.Max(0, 1 - Math.Abs(2 * blinkTime / BlinkLength - 1));
        float speech = talking ? (float)Math.Max(0, Math.Sin(elapsed * Math.Tau * SyllableRate)) : 0;
        foreach (var (slot, targets, weights) in expressions)
        {
            for (int i = 0; i < targets.Length; i++)
                weights[i] = targets[i] switch
                {
                    "blink_L" or "blink_R" => shut,
                    "mouth_open" => speech * MouthRange,
                    "mouth_oh" => speech * MouthRound,
                    "beard_drape" => Look.Kit?.BeardDrape ?? 0,
                    _ => 0,
                };
            engine.Animation.SetMorphWeights(new(instances[slot], weights));
        }
    }

    public void Dispose()
    {
        if (instances != null)
            foreach (var instance in instances) instance.Dispose();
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
    private bool walking;
    private float? fallen;
    private float flinch;

    internal FittedLook? Look => figure?.Look;
    internal PersonPresenceDebugState Motion => figure?.Motion ?? default;

    internal void Set(FittedWardrobe wardrobe, FittedLook look, Transform transform, bool portrait, bool moving,
        float? fallPhase = null, float hit = 0)
    {
        if (Look != look)
        {
            Clear();
            figure = wardrobe.Dress(look, portrait, firstId);
        }
        placement = transform;
        walking = moving;
        fallen = fallPhase;
        flinch = hit;
    }

    internal void Clear()
    {
        if (figure is not null) retired.Add(figure);
        figure = null;
        published = false;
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
        if (published) figure?.Animate(dt, walking, talking, fallen, flinch);
        published = false;
    }

    public void Dispose()
    {
        Clear();
        AfterSnapshot(0, false);
    }
}
