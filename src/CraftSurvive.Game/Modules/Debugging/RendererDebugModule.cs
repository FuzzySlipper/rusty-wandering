using Rusty.Engine;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Live-debug adapter over the renderer settings the game chooses (vegetation occlusion, for comparisons, #10033) and the snapshot it publishes.</summary>
public sealed class RendererDebugModule : IDebugCommandModule
{
    private readonly IEngineContext engine;
    private readonly Func<string> snapshotIds;
    private readonly Func<string>? oceanReadout;

    internal RendererDebugModule(IEngineContext engine, Func<string> snapshotIds, Func<string>? oceanReadout = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.snapshotIds = snapshotIds ?? throw new ArgumentNullException(nameof(snapshotIds));
        this.oceanReadout = oceanReadout;
    }

    [DebugCommand("craft.snapshot.ids", Description = "Assisted, for lost objects (#11361): the last published appearance snapshot's facts and distinct object ids by owner, and every id two facts share with the owners that gave it - two facts with one id draw as one object. shared=0 is the check.")]
    public string SnapshotIds() => snapshotIds();

    [DebugCommand("craft.renderer.ambientocclusion", Description = "Assisted (#10094): chooses the renderer's ambient occlusion for the session - disabled, screen or field (distance fields through voxel chunks) - and reads it back.")]
    public string AmbientOcclusion(string mode)
    {
        AmbientOcclusionMode? wanted = mode switch
        {
            "disabled" => AmbientOcclusionMode.Disabled,
            "screen" => AmbientOcclusionMode.ScreenSpace,
            "field" => AmbientOcclusionMode.DistanceField,
            "read" => null,
            _ => throw new ArgumentException($"Expected disabled, screen, field or read, not {mode}.", nameof(mode)),
        };
        if (wanted is AmbientOcclusionMode next) engine.RendererSettings.Set(engine.RendererSettings.Read().Requested with { AmbientOcclusion = next });
        return $"ambientOcclusion={engine.RendererSettings.Read().Requested.AmbientOcclusion}";
    }

    [DebugCommand("craft.renderer.occlusion", Description = "Assisted (#10033): turns the renderer's vegetation occlusion on or off for the session (the game's default is on), for comparisons, and reads it back.")]
    public string Occlusion(string state)
    {
        bool? wanted = state switch { "on" => true, "off" => false, "read" => null, _ => throw new ArgumentException($"Expected on, off or read, not {state}.", nameof(state)) };
        if (wanted is bool on) engine.RendererSettings.Set(engine.RendererSettings.Read().Requested with { OcclusionCulling = on });
        return $"occlusionCulling={engine.RendererSettings.Read().Requested.OcclusionCulling}";
    }

    [DebugCommand("craft.renderer.clouds", Description = "Assisted (#12379): chooses the renderer's volumetric clouds quality for the session - off, low, high or read - and reports requested, effective and refusal.")]
    public string VolumetricClouds(string mode)
    {
        VolumetricCloudsQuality? wanted = mode switch
        {
            "off" => VolumetricCloudsQuality.Off,
            "low" => VolumetricCloudsQuality.Low,
            "high" => VolumetricCloudsQuality.High,
            "read" => null,
            _ => throw new ArgumentException($"Expected off, low, high or read, not {mode}.", nameof(mode)),
        };
        if (wanted is VolumetricCloudsQuality next) engine.RendererSettings.Set(engine.RendererSettings.Read().Requested with { VolumetricClouds = next });
        RendererSettingsReadout read = engine.RendererSettings.Read();
        return $"volumetricClouds requested={read.Requested.VolumetricClouds} effective={read.Effective.VolumetricClouds} refusal={read.VolumetricCloudsRefusal}";
    }

    [DebugCommand("craft.renderer.ocean", Description = "Assisted (#12715): reads the Engine sea's refusal state, GPU/worker keyframe timings, resident bytes, and active coast window.")]
    public string Ocean()
    {
        RendererSettingsReadout read = engine.RendererSettings.Read();
        string live = oceanReadout?.Invoke() ?? "ocean=none";
        return $"oceanRefusal={read.OceanRefusal} {live}";
    }
}
