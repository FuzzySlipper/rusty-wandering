using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

internal readonly record struct FittedBody(string Key, int HeightCm, float Scale);

/// <summary>Heights are independent of the Studio shape. Scale the complete dressed
/// person from the soles. The same named build fits several cuts and heads.
/// Weighted build and stature draws use <see cref="KeyedDraw.PickWeighted"/> (#13442).</summary>
internal sealed class FittedBodies
{
    private readonly record struct Choice<T>(T Value, int Urban, int Mixed, int Rural);

    private readonly string frameId;
    private readonly float nativeCm;
    private readonly Choice<string>[] builds;
    private readonly Choice<int>[] heights;
    private readonly (string Key, double Weight)[] urbanBuilds;
    private readonly (string Key, double Weight)[] mixedBuilds;
    private readonly (string Key, double Weight)[] ruralBuilds;
    private readonly (string Key, double Weight)[] urbanHeights;
    private readonly (string Key, double Weight)[] mixedHeights;
    private readonly (string Key, double Weight)[] ruralHeights;
    private readonly Dictionary<string, int> heightByKey;

    internal FittedBodies(JsonElement library, string frameId)
    {
        this.frameId = frameId;
        var frame = library.GetProperty("frames").GetProperty(frameId);
        StatureM = frame.GetProperty("statureM").GetSingle();
        nativeCm = StatureM * 100f;
        int centre = frame.GetProperty("centreCm").GetInt32();
        static Choice<T> Read<T>(JsonElement row, T value) => new(value,
            row.GetProperty("urban").GetInt32(), row.GetProperty("mixed").GetInt32(), row.GetProperty("rural").GetInt32());
        builds = [.. frame.GetProperty("builds").EnumerateArray().Select(b => Read(b, b.GetProperty("key").GetString()!))];
        heights = [.. library.GetProperty("heights").EnumerateArray().Select(h => Read(h, centre + h.GetProperty("offsetCm").GetInt32()))];

        urbanBuilds = [.. builds.Select(b => (b.Value, (double)b.Urban))];
        mixedBuilds = [.. builds.Select(b => (b.Value, (double)b.Mixed))];
        ruralBuilds = [.. builds.Select(b => (b.Value, (double)b.Rural))];

        urbanHeights = [.. heights.Select(h => (h.Value.ToString(CultureInfo.InvariantCulture), (double)h.Urban))];
        mixedHeights = [.. heights.Select(h => (h.Value.ToString(CultureInfo.InvariantCulture), (double)h.Mixed))];
        ruralHeights = [.. heights.Select(h => (h.Value.ToString(CultureInfo.InvariantCulture), (double)h.Rural))];
        heightByKey = heights.ToDictionary(h => h.Value.ToString(CultureInfo.InvariantCulture), h => h.Value, StringComparer.Ordinal);

        MinHeightCm = heights.Min(h => h.Value);
        MaxHeightCm = heights.Max(h => h.Value);
        BuildSpecs = [.. builds.Select(b => new FrameBuildSpec(b.Value, b.Value))];
        MixedBodyWeights = new ReadOnlyDictionary<string, int>(
            builds.ToDictionary(b => b.Value, b => Math.Max(1, b.Mixed), StringComparer.Ordinal));
    }

    internal string FrameId => frameId;
    internal float StatureM { get; }
    internal int MinHeightCm { get; }
    internal int MaxHeightCm { get; }
    internal FrameBuildSpec[] BuildSpecs { get; }
    internal IReadOnlyDictionary<string, int> MixedBodyWeights { get; }

    internal FrameSpec ToFrameSpec(bool allowsBeard) =>
        new(StatureM, BuildSpecs, MinHeightCm, MaxHeightCm, AllowsBeard: allowsBeard);

    internal FittedBody Pick(ulong seed, SettlementKind kind)
    {
        (string Key, double Weight)[] buildTable = kind switch
        {
            SettlementKind.Port or SettlementKind.Town => urbanBuilds,
            SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead => ruralBuilds,
            _ => mixedBuilds,
        };
        (string Key, double Weight)[] heightTable = kind switch
        {
            SettlementKind.Port or SettlementKind.Town => urbanHeights,
            SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead => ruralHeights,
            _ => mixedHeights,
        };

        string chosenHeight = KeyedDraw.PickWeighted(seed, frameId, "stature", heightTable);
        string chosenBuild = KeyedDraw.PickWeighted(seed, frameId, "build", buildTable);
        int cm = heightByKey[chosenHeight];
        return new(chosenBuild, cm, cm / nativeCm);
    }

    internal FittedBody? Preview(string key, int cm) =>
        builds.Any(b => b.Value == key) && heights.Any(h => h.Value == cm)
            ? new FittedBody(key, cm, cm / nativeCm) : null;
}
