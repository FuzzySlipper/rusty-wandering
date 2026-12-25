using System.Collections.ObjectModel;
using System.Text.Json;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Global townsfolk animation defaults read from <c>content/game/people/animations.json</c> (#11720).</summary>
internal sealed record PeopleAnimationDefaults(
    float FadeSeconds,
    float AnimateDistanceMetres,
    double IdleVariationMinSeconds,
    double IdleVariationMaxSeconds,
    float HurryStrideThreshold);

/// <summary>One weighted clip choice inside a semantic animation state pool (#11720).</summary>
internal sealed record PeopleAnimationChoice(string ClipId, double Weight);

/// <summary>One declarative activity/locomotion state pool read from <c>animations.json</c> (#11720).</summary>
internal sealed record PeopleAnimationStateSpec(
    string Id,
    float FadeSeconds,
    float MinRate,
    float MaxRate,
    PeopleAnimationChoice[] Choices);

/// <summary>Blending mode for one <c>AnimationClipLayer</c> definition in <c>animations.json</c> (#11720).</summary>
internal enum PeopleAnimationLayerMode
{
    Override,
    Additive,
}

/// <summary>One named masked override or additive delta clip layer read from <c>animations.json</c> (#11720).</summary>
internal sealed record PeopleAnimationLayerSpec(
    string Id,
    PeopleAnimationLayerMode Mode,
    string ClipId,
    float Weight,
    float ReferenceTime,
    IReadOnlyDictionary<string, float> JointWeights);

/// <summary>Distance-gated head/neck look-at pose control settings read from <c>animations.json</c> (#11720).</summary>
internal sealed record PeoplePoseControlsSpec(
    float LookAtMaxDistanceMetres,
    float LookAtFadeStartMetres,
    float LookAtMaxYawDegrees,
    float LookAtMaxPitchDegrees,
    float LookAtNeckWeight,
    float LookAtHeadWeight,
    float LookAtEyeHeightMetres);

/// <summary>
/// Declarative 3-tier townsfolk animation catalog read from <c>content/game/people/animations.json</c> (#11720):
/// base full-body activity/locomotion clip pools, masked/additive <c>AnimationClipLayer</c> definitions, and
/// distance-gated <c>SetPose</c> look-at controls.
/// </summary>
internal sealed record PeopleAnimationsConfig(
    string ClipPackPath,
    PeopleAnimationDefaults Defaults,
    string[] Clips,
    IReadOnlyDictionary<string, PeopleAnimationStateSpec> States,
    IReadOnlyDictionary<string, PeopleAnimationLayerSpec> Layers,
    PeoplePoseControlsSpec PoseControls)
{
    /// <summary>Compact built-in fallback used only by synthetic unit tests that do not supply <c>animations.json</c>.</summary>
    internal static readonly PeopleAnimationsConfig Default = CreateDefault();

    internal static PeopleAnimationsConfig Read(string json, string sourceLabel = "people/animations.json")
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{sourceLabel}: root must be a JSON object.");

        string clipPack = ReadRequiredString(root, "clipPack", sourceLabel);

        // Defaults
        JsonElement defEl = RequireObject(root, "defaults", sourceLabel);
        float fade = ReadFloat(defEl, "fadeSeconds", $"{sourceLabel}.defaults", 0f, 5f);
        float animDist = ReadFloat(defEl, "animateDistanceMetres", $"{sourceLabel}.defaults", 1f, 500f);
        double varMin = ReadFloat(defEl, "idleVariationMinSeconds", $"{sourceLabel}.defaults", 1f, 300f);
        double varMax = ReadFloat(defEl, "idleVariationMaxSeconds", $"{sourceLabel}.defaults", (float)varMin, 600f);
        float hurryStride = ReadFloat(defEl, "hurryStrideThreshold", $"{sourceLabel}.defaults", 0.2f, 10f);
        PeopleAnimationDefaults defaults = new(fade, animDist, varMin, varMax, hurryStride);

        // Declared clips in the shared skeleton-only clip pack
        if (!root.TryGetProperty("clips", out JsonElement clipsEl) || clipsEl.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{sourceLabel}: missing 'clips' array.");
        List<string> clips = [];
        HashSet<string> clipSet = new(StringComparer.Ordinal);
        foreach (JsonElement item in clipsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"{sourceLabel}.clips: every clip ID must be a string.");
            string id = item.GetString()!.Trim();
            if (id.Length == 0 || id != id.ToLowerInvariant())
                throw new InvalidDataException($"{sourceLabel}.clips: clip ID '{id}' must be non-empty lowercase.");
            if (!clipSet.Add(id))
                throw new InvalidDataException($"{sourceLabel}.clips: duplicate clip ID '{id}'.");
            clips.Add(id);
        }

        if (clips.Count == 0)
            throw new InvalidDataException($"{sourceLabel}.clips: must declare at least one clip.");

        // States
        JsonElement statesEl = RequireObject(root, "states", sourceLabel);
        Dictionary<string, PeopleAnimationStateSpec> states = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in statesEl.EnumerateObject())
        {
            string sid = prop.Name.Trim();
            string sCtx = $"{sourceLabel}.states.{sid}";
            JsonElement obj = prop.Value;
            if (obj.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{sCtx}: must be a JSON object.");

            float sFade = obj.TryGetProperty("fadeSeconds", out _)
                ? ReadFloat(obj, "fadeSeconds", sCtx, 0f, 5f)
                : defaults.FadeSeconds;
            float minRate = ReadFloat(obj, "minRate", sCtx, 0.1f, 4f);
            float maxRate = ReadFloat(obj, "maxRate", sCtx, minRate, 4f);

            if (!obj.TryGetProperty("choices", out JsonElement chArr) || chArr.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{sCtx}: missing 'choices' array.");
            List<PeopleAnimationChoice> choices = [];
            foreach (JsonElement cItem in chArr.EnumerateArray())
            {
                string cid = ReadRequiredString(cItem, "clip", $"{sCtx}.choices");
                if (!clipSet.Contains(cid))
                    throw new InvalidDataException($"{sCtx}.choices: references undeclared clip '{cid}'.");
                double weight = cItem.TryGetProperty("weight", out JsonElement wEl) && wEl.ValueKind == JsonValueKind.Number
                    ? wEl.GetDouble()
                    : 1.0;
                if (!double.IsFinite(weight) || weight <= 0)
                    throw new InvalidDataException($"{sCtx}.choices.{cid}: weight must be > 0.");
                choices.Add(new PeopleAnimationChoice(cid, weight));
            }

            if (choices.Count == 0)
                throw new InvalidDataException($"{sCtx}.choices: must declare at least one clip choice.");
            states[sid] = new PeopleAnimationStateSpec(sid, sFade, minRate, maxRate, [.. choices]);
        }

        foreach (string required in new[] { "locomotion.walk", "locomotion.stroll", "idle.default" })
        {
            if (!states.ContainsKey(required))
                throw new InvalidDataException($"{sourceLabel}.states: missing required state '{required}'.");
        }

        // Layers (optional masked override / additive delta overlays)
        Dictionary<string, PeopleAnimationLayerSpec> layers = new(StringComparer.Ordinal);
        if (root.TryGetProperty("layers", out JsonElement layersEl) && layersEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in layersEl.EnumerateObject())
            {
                string lid = prop.Name.Trim();
                string lCtx = $"{sourceLabel}.layers.{lid}";
                JsonElement obj = prop.Value;
                if (obj.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"{lCtx}: must be a JSON object.");

                string modeRaw = ReadRequiredString(obj, "mode", lCtx);
                PeopleAnimationLayerMode mode = modeRaw switch
                {
                    "override" => PeopleAnimationLayerMode.Override,
                    "additive" => PeopleAnimationLayerMode.Additive,
                    _ => throw new InvalidDataException($"{lCtx}.mode: expected 'override' or 'additive', got '{modeRaw}'."),
                };
                string cid = ReadRequiredString(obj, "clip", lCtx);
                if (!clipSet.Contains(cid))
                    throw new InvalidDataException($"{lCtx}.clip: references undeclared clip '{cid}'.");
                float weight = ReadFloat(obj, "weight", lCtx, 0f, 1f);
                float refTime = obj.TryGetProperty("referenceTime", out _)
                    ? ReadFloat(obj, "referenceTime", lCtx, 0f, 60f)
                    : 0f;

                Dictionary<string, float> jointWeights = new(StringComparer.Ordinal);
                if (obj.TryGetProperty("jointWeights", out JsonElement jwEl) && jwEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty jp in jwEl.EnumerateObject())
                    {
                        if (jp.Value.ValueKind != JsonValueKind.Number)
                            throw new InvalidDataException($"{lCtx}.jointWeights.{jp.Name}: must be a number in [0, 1].");
                        float jw = jp.Value.GetSingle();
                        if (!float.IsFinite(jw) || jw < 0f || jw > 1f)
                            throw new InvalidDataException($"{lCtx}.jointWeights.{jp.Name}: must be in [0, 1].");
                        jointWeights[jp.Name] = jw;
                    }
                }

                layers[lid] = new PeopleAnimationLayerSpec(
                    lid, mode, cid, weight, refTime, new ReadOnlyDictionary<string, float>(jointWeights));
            }
        }

        // Pose controls (distance-gated look-at)
        JsonElement poseEl = RequireObject(root, "poseControls", sourceLabel);
        float maxDist = ReadFloat(poseEl, "lookAtMaxDistanceMetres", $"{sourceLabel}.poseControls", 0f, 100f);
        float fadeStart = ReadFloat(poseEl, "lookAtFadeStartMetres", $"{sourceLabel}.poseControls", 0f, maxDist);
        float maxYaw = ReadFloat(poseEl, "lookAtMaxYawDegrees", $"{sourceLabel}.poseControls", 0f, 80f);
        float maxPitch = ReadFloat(poseEl, "lookAtMaxPitchDegrees", $"{sourceLabel}.poseControls", 0f, 45f);
        float neckW = ReadFloat(poseEl, "lookAtNeckWeight", $"{sourceLabel}.poseControls", 0f, 1f);
        float headW = ReadFloat(poseEl, "lookAtHeadWeight", $"{sourceLabel}.poseControls", 0f, 1f);
        float eyeH = ReadFloat(poseEl, "lookAtEyeHeightMetres", $"{sourceLabel}.poseControls", 0.5f, 2.5f);
        PeoplePoseControlsSpec pose = new(maxDist, fadeStart, maxYaw, maxPitch, neckW, headW, eyeH);

        return new PeopleAnimationsConfig(
            clipPack,
            defaults,
            [.. clips],
            new ReadOnlyDictionary<string, PeopleAnimationStateSpec>(states),
            new ReadOnlyDictionary<string, PeopleAnimationLayerSpec>(layers),
            pose);
    }

    private static PeopleAnimationsConfig CreateDefault()
    {
        Dictionary<string, PeopleAnimationStateSpec> states = new(StringComparer.Ordinal)
        {
            ["locomotion.walk"] = new("locomotion.walk", 0.18f, 0.65f, 1.30f, [new("walk", 1.0)]),
            ["locomotion.stroll"] = new("locomotion.stroll", 0.22f, 0.65f, 1.15f, [new("stroll", 1.0)]),
            ["idle.default"] = new("idle.default", 0.24f, 0.90f, 1.10f, [new("idle", 1.0), new("relaxed_idle", 1.0)]),
            ["idle.work"] = new("idle.work", 0.24f, 0.90f, 1.10f, [new("work", 1.5), new("relaxed_idle", 1.0), new("idle", 0.8)]),
        };
        return new PeopleAnimationsConfig(
            "people/parahuman/townsfolk.clips.glb",
            new PeopleAnimationDefaults(0.22f, 75f, 9.0, 18.0, 1.35f),
            ["idle", "relaxed_idle", "work", "walk", "stroll", "fall"],
            new ReadOnlyDictionary<string, PeopleAnimationStateSpec>(states),
            new ReadOnlyDictionary<string, PeopleAnimationLayerSpec>(new Dictionary<string, PeopleAnimationLayerSpec>(StringComparer.Ordinal)),
            new PeoplePoseControlsSpec(14f, 10f, 38f, 18f, 0.35f, 0.65f, 1.58f));
    }

    private static JsonElement RequireObject(JsonElement parent, string prop, string ctx)
    {
        if (!parent.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{ctx}: missing object property '{prop}'.");
        return el;
    }

    private static string ReadRequiredString(JsonElement parent, string prop, string ctx)
    {
        if (!parent.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{ctx}: missing string property '{prop}'.");
        string s = el.GetString()!.Trim();
        if (s.Length == 0) throw new InvalidDataException($"{ctx}.{prop}: cannot be empty.");
        return s;
    }

    private static float ReadFloat(JsonElement parent, string prop, string ctx, float min, float max)
    {
        if (!parent.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            throw new InvalidDataException($"{ctx}: missing numeric property '{prop}'.");
        float v = el.GetSingle();
        if (!float.IsFinite(v) || v < min || v > max)
            throw new InvalidDataException($"{ctx}.{prop}: expected value in [{min}, {max}], got {v}.");
        return v;
    }
}
