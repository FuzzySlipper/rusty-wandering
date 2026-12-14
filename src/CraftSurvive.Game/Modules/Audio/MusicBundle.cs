using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Audio;

internal interface IMusicTrackSource : IDisposable
{
    bool Available { get; }
    string Status { get; }
    IReadOnlyList<string> Files { get; }
    bool CanPlay(string file);
    AudioClip? OpenClip(IAudioService audio, string file);
}

/// <summary>
/// Opens encoded music tracks from the optional <c>music.rpak</c> container installed beside the product.
/// Missing containers or missing entries never throw into gameplay; they report once and stay silent.
/// </summary>
internal sealed class MusicBundle : IMusicTrackSource
{
    internal const string ContainerName = "music.rpak";

    private readonly ProductContentBundle container;
    private readonly IReadOnlyDictionary<string, string> pathByFile;

    private MusicBundle(ProductContentBundle container, IReadOnlyDictionary<string, string> pathByFile)
    {
        this.container = container;
        this.pathByFile = pathByFile;
    }

    public bool Available => true;
    public string Status => $"opened ({pathByFile.Count} tracks)";
    public IReadOnlyList<string> Files => Tracks;

    internal IReadOnlyList<string> Tracks => [.. pathByFile.Keys.Order(StringComparer.Ordinal)];

    public bool CanPlay(string file) => pathByFile.ContainsKey(NormalizeKey(file));

    public AudioClip? OpenClip(IAudioService audio, string file)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (!pathByFile.TryGetValue(NormalizeKey(file), out string? entryPath))
            return null;

        using ContentReference reference = container.OpenReference(entryPath);
        return audio.OpenClipFromContent(new AudioClipFromContentRequest(reference));
    }

    internal static MusicBundle? TryOpen(ProductContent content, IDiagnosticsService? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            ProductContentBundle container = content.OpenContainer(ContainerName);
            return Read(container);
        }
        catch (EngineCallException error)
        {
            bool absent = false;
            foreach (EngineDiagnostic diagnostic in error.Diagnostics.Span)
            {
                if (string.Equals(diagnostic.Code, "PRODUCT_SOURCE_IO", StringComparison.Ordinal))
                {
                    absent = true;
                    break;
                }
            }

            diagnostics?.Publish(new DiagnosticsPublishRequest(
                absent ? DiagnosticsSeverity.Info : DiagnosticsSeverity.Warning,
                DiagnosticsDisposition.Accepted,
                "craftsurvive.music",
                absent ? "container.absent" : "container.unreadable",
                absent
                    ? $"{ContainerName} is not present beside the product; music stays silent until packed or synced."
                    : $"{ContainerName} could not be opened: {error.Message}",
                string.Empty));
            return null;
        }
    }

    internal static MusicBundle Read(ProductContentBundle container)
    {
        ArgumentNullException.ThrowIfNull(container);
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (ContentReferenceInfo entry in container.Entries.Span)
        {
            string normalized = NormalizeKey(entry.Path);
            string ext = Path.GetExtension(normalized);
            if (!MusicCatalog.SupportedExtensions.Contains(ext, StringComparer.Ordinal))
                continue;

            if (!map.TryAdd(normalized, entry.Path))
                throw new InvalidOperationException($"{container.Id} carries duplicate track path '{normalized}'.");
        }

        return new MusicBundle(container, map);
    }

    public void Dispose() => container.Dispose();

    private static string NormalizeKey(string path) =>
        path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
}
