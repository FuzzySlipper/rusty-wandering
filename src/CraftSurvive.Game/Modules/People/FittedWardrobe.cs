using System.Numerics;
using System.Text.Json;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>A fitted frame is the unit of compatibility. The colour card belongs to the cut,
/// so one named palette can dye wool and tartan differently while keeping brass and skin intact.</summary>
internal sealed record FittedFace(string Id, float Eyes, string Town, string Portrait);
internal sealed record FittedDye(string Id, Color Outer, Color Shirt, Color Legs);
internal sealed record FittedKit(string Id, string? Hat, string? Glasses, string? Neck, string? Carry)
{
    internal static readonly FittedKit Bare = new("bare", null, null, null, null);

    internal IEnumerable<string> Pieces(string face)
    {
        if (Hat != null) yield return $"gear/{face}-{Hat}.glb";
        if (Glasses != null) yield return $"gear/{face}-{Glasses}.glb";
        if (Neck != null) yield return $"gear/{face}-{Neck}.glb";
        if (Carry != null) yield return $"gear/{Carry}.glb";
    }
}

// A fabric can borrow another cut's mesh and specify a matching painted atlas.
internal sealed record FittedCut(string Id, string Mesh, string[] Profiles, FittedDye[] Dyes,
    string? Ensemble, string? Fabric, FittedKit[] Kits);
internal sealed record FittedLook(string Frame, FittedFace Face, FittedCut Cut, FittedDye Dye, FittedKit? Kit)
{
    internal string Key => $"{Face.Id}/{Cut.Id}/{Dye.Id}" + (Kit is null ? "" : "/" + Kit.Id);
}

internal sealed record FittedFrame(string Id, PersonGender Gender, FittedFace[] Faces, FittedCut[] Outfits)
{
    internal static FittedFrame[] Read(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        static string Text(JsonElement e, string field) => e.GetProperty(field).GetString()!;
        static string? Optional(JsonElement e, string field) =>
            e.TryGetProperty(field, out var value) ? value.GetString() : null;
        static FittedKit[] Kits(JsonElement cut) => cut.TryGetProperty("kits", out var kits)
            ? [.. kits.EnumerateArray().Select(k => new FittedKit(Text(k, "id"), Optional(k, "hat"),
                Optional(k, "glasses"), Optional(k, "neck"), Optional(k, "carry")))] : [];
        static Color Tint(JsonElement e, string area)
        {
            JsonElement rgb = e.GetProperty(area);
            return new Color(rgb[0].GetSingle(), rgb[1].GetSingle(), rgb[2].GetSingle(), 1);
        }

        return [.. doc.RootElement.GetProperty("frames").EnumerateArray().Select(frame =>
            new FittedFrame(Text(frame, "id"),
                PeopleCatalog.ParseGender(Text(frame, "gender"), FittedWardrobe.Catalog),
                [.. frame.GetProperty("faces").EnumerateArray().Select(face =>
                    new FittedFace(Text(face, "id"), face.GetProperty("eyes").GetSingle(), Text(face, "town"), Text(face, "portrait")))],
                [.. frame.GetProperty("outfits").EnumerateArray().Select(cut =>
                    new FittedCut(Text(cut, "id"), Text(cut, "mesh"),
                        [.. cut.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()!)],
                        [.. cut.GetProperty("dyes").EnumerateObject().Select(dye =>
                            new FittedDye(dye.Name, Tint(dye.Value, "outer"), Tint(dye.Value, "shirt"), Tint(dye.Value, "legs")))],
                        Optional(cut, "ensemble"), Optional(cut, "fabric"), Kits(cut)))]))];
    }

    // Keep signature outfits on notables and use only adult frames that fit the resident.
    internal static FittedLook? ForResident(IEnumerable<FittedFrame> frames, PersonRecord person)
    {
        if (person.Origin != PersonOriginKind.TownSlot || person.AgeBand == PersonAgeBand.Child) return null;
        // A trade-specific cut follows the resident's original choice. A shared
        // profile alone must never put the smith's apron on another tradesperson.
        FittedLook? fallback = null;
        foreach (var frame in frames)
        {
            if (frame.Gender != person.Gender) continue;
            var suitable = frame.Outfits.Where(c => c.Profiles.Contains(person.Look.ProfileId));
            if (person.Look.EnsembleId is string id)
            {
                FittedCut[] fabrics = [.. suitable.Where(c => c.Ensemble == id)];
                if (fabrics.Length > 0)
                    return (frame with { Outfits = fabrics }).Resolve(person.RecipeSeed, "seed", "seed", "seed", "seed");
            }
            fallback ??= (frame with { Outfits = [.. suitable.Where(c => c.Ensemble is null)] })
                .Resolve(person.RecipeSeed, "seed", "seed", "seed");
        }
        return fallback;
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

        var face = Pick(Faces, faceId, "identity", f => f.Id);
        var cut = Pick(Outfits, cutId, "ensemble", c => c.Id);
        var dye = cut is null ? null : Pick(cut.Dyes, dyeId, "colorway", d => d.Id);
        if (face is null || cut is null || dye is null) return null;
        var kit = kitId switch
        {
            null => cut.Kits.FirstOrDefault(),
            "bare" => FittedKit.Bare,
            _ => Pick(cut.Kits, kitId, "accessories", k => k.Id),
        };
        if (kit is null && kitId is not (null or "seed")) return null;
        return new FittedLook(Id, face, cut, dye, kit);
    }
}

/// <summary>Only the fitted pieces are resources. Each wearer owns its playback and material choices.</summary>
internal sealed class FittedWardrobe(IEngineContext engine) : IDisposable
{
    internal const string Root = "people/fitted/";
    internal const string Catalog = Root + "wardrobe.json";
    private const float ClothRoughness = 0.9f;
    private readonly Dictionary<string, RenderResource> pieces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RenderResource Texture, Material Material)> fabrics = new(StringComparer.Ordinal);

    private RenderResource Open(string name)
    {
        if (!pieces.TryGetValue(name, out RenderResource? mesh))
        {
            using ContentReference file = engine.Content.OpenReference(new(Root + name));
            pieces[name] = mesh = engine.Animation.OpenAnimatedMeshFromContent(new(file));
        }
        return mesh;
    }

    private Material? Fabric(string? path)
    {
        if (path is null) return null;
        if (fabrics.TryGetValue(path, out var saved)) return saved.Material;
        var texture = engine.Graphics.OpenResource(new RenderResourceRequest(Root + path, TextureFilter.Linear, TextureWrap.Clamp)).Handle;
        Color white = new(1, 1, 1, 1);
        var material = engine.Graphics.CreateMaterial(new MaterialRequest(white, texture, ClothRoughness, white, Vector3.Zero, 0, true));
        fabrics.Add(path, (texture, material));
        return material;
    }

    internal FittedFigure Dress(FittedLook look, bool portrait, ulong firstId) =>
        new(engine, look, Open(portrait ? look.Face.Portrait : look.Face.Town), Open(look.Cut.Mesh),
            Fabric(look.Cut.Fabric), look.Kit?.Pieces(look.Face.Id).Select(Open) ?? [], firstId);

    public void Dispose()
    {
        foreach (RenderResource mesh in pieces.Values) mesh.Dispose();
        pieces.Clear();
        foreach (var (texture, material) in fabrics.Values)
        {
            material.Dispose();
            texture.Dispose();
        }
        fabrics.Clear();
    }
}

/// <summary>The skinned pieces share a bind frame and clips. Start all on the same snapshot,
/// and let the Engine evaluate the motion. Only the face has expression channels.</summary>
internal sealed class FittedFigure : IDisposable
{
    // Head, clothing, hat, spectacles, neckwear and one fitted harness.
    internal const ulong Slots = 6;
    private const string Idle = "Standing-Idle";
    private const string Walk = "Walk";
    private const double BlinkInterval = 3.91;
    private const double BlinkLength = 0.22;
    private const double SyllableRate = 3.6;
    private const float MouthRange = 0.40f;
    private const float MouthRound = 0.23f;
    private const uint Outer = 1, Shirt = 2, Legs = 3;
    private readonly IEngineContext engine;
    private readonly ulong id;
    private readonly Appearance[] pieces;
    private readonly string[] targets;
    private readonly float[] weights;
    private AnimationInstance[]? instances;
    private string? playing;
    private double elapsed;

    internal FittedLook Look { get; }
    internal PersonPresenceDebugState Motion => new(true, false, playing is not null, playing, 1f);

    internal FittedFigure(IEngineContext engine, FittedLook look, RenderResource identity, RenderResource outfit,
        Material? fabric, IEnumerable<RenderResource> accessories, ulong firstId)
    {
        this.engine = engine;
        Look = look;
        id = firstId;
        targets = [.. engine.Animation.ReadMorphTargets(identity).ToArray().Select(t => t.Name)];
        weights = new float[targets.Length];
        Appearance Wear(RenderResource resource) => engine.Animation.CreateAnimatedMeshAppearance(new(resource));
        var clothes = Wear(outfit);
        pieces = [Wear(identity), clothes, .. accessories.Select(Wear)];
        // Slot zero keeps the original hands, exposed skin and hardware. Both
        // the fabric selection and the dye factors belong to this appearance.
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
        }));
    }

    internal AppearanceFact[] Facts(Transform placement)
    {
        var facts = new AppearanceFact[pieces.Length];
        for (int i = 0; i < facts.Length; i++)
            facts[i] = new(id + (ulong)i, false, 0, placement, pieces[i], true, RenderLayer.Scene, ShadowCasting.Cast);
        return facts;
    }

    internal void Animate(double dt, bool walking, bool talking)
    {
        instances ??= [.. pieces.Select((piece, i) => engine.Animation.CreateInstance(new(piece, id + (ulong)i)))];
        string clip = walking ? Walk : Idle;
        if (playing != clip)
        {
            void Start(AnimationInstance part) => engine.Animation.SetPlayback(new(
                part, AnimationPlaybackKind.Play, clip, AnimationLoopMode.Repeat, 1, 1, true, 0, false, 0));
            foreach (var part in instances) Start(part);
            playing = clip;
        }

        elapsed += dt;
        double blinkTime = elapsed % BlinkInterval;
        float shut = (float)Math.Max(0, 1 - Math.Abs(2 * blinkTime / BlinkLength - 1));
        float speech = talking ? (float)Math.Max(0, Math.Sin(elapsed * Math.Tau * SyllableRate)) : 0;
        for (int i = 0; i < targets.Length; i++)
        {
            weights[i] = targets[i] switch
            {
                "blink_L" or "blink_R" => shut,
                "mouth_open" => speech * MouthRange,
                "mouth_oh" => speech * MouthRound,
                _ => 0,
            };
        }

        engine.Animation.SetMorphWeights(new(instances[0], weights));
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

    internal FittedLook? Look => figure?.Look;
    internal PersonPresenceDebugState Motion => figure?.Motion ?? default;

    internal void Set(FittedWardrobe wardrobe, FittedLook look, Transform transform, bool portrait, bool moving)
    {
        if (Look != look)
        {
            Clear();
            figure = wardrobe.Dress(look, portrait, firstId);
        }
        placement = transform;
        walking = moving;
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
        if (published) figure?.Animate(dt, walking, talking);
        published = false;
    }

    public void Dispose()
    {
        Clear();
        AfterSnapshot(0, false);
    }
}
