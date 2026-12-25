using System.Security.Cryptography;
using System.Text;

namespace GoldenSeed;

/// <summary>
/// Shared directory/file cache helpers for layer-scoped warm reuse (#12640). Each cached directory
/// is populated into a sibling <c>.partial</c> folder and atomically moved into place with a
/// <c>.complete</c> marker so interrupted runs never leave half-written cache entries.
/// </summary>
internal static class LayerCache
{
    internal const string CompleteMarker = ".complete";

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    internal static bool IsComplete(string directory, IEnumerable<string> requiredRelativeFiles)
    {
        if (!Directory.Exists(directory) || !File.Exists(Path.Combine(directory, CompleteMarker))) return false;
        foreach (string rel in requiredRelativeFiles)
            if (!File.Exists(Path.Combine(directory, rel))) return false;
        return true;
    }

    internal static void CopyFiles(string sourceRoot, string targetRoot, IEnumerable<string> relativeFiles)
    {
        foreach (string rel in relativeFiles)
        {
            string target = Path.Combine(targetRoot, rel);
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(Path.Combine(sourceRoot, rel), target, overwrite: true);
        }
    }

    internal static void CommitFiles(string sourceRoot, string cacheDirectory, IEnumerable<string> relativeFiles)
    {
        string partial = cacheDirectory + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);
        Directory.CreateDirectory(partial);
        CopyFiles(sourceRoot, partial, relativeFiles);
        File.WriteAllText(Path.Combine(partial, CompleteMarker), "ok\n");
        string? parent = Path.GetDirectoryName(cacheDirectory);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        Directory.Move(partial, cacheDirectory);
    }

    internal static void CopyDirectory(string sourceDirectory, string targetDirectory, bool excludeMarker = true)
    {
        string partial = targetDirectory + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);
        Directory.CreateDirectory(partial);
        foreach (string dir in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(partial, Path.GetRelativePath(sourceDirectory, dir)));
        foreach (string file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDirectory, file);
            if (excludeMarker && rel == CompleteMarker) continue;
            File.Copy(file, Path.Combine(partial, rel), overwrite: true);
        }

        string? parent = Path.GetDirectoryName(targetDirectory);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, true);
        Directory.Move(partial, targetDirectory);
    }

    internal static void SaveDirectory(string sourceDirectory, string cacheDirectory)
    {
        string partial = cacheDirectory + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);
        Directory.CreateDirectory(partial);
        foreach (string dir in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(partial, Path.GetRelativePath(sourceDirectory, dir)));
        foreach (string file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(partial, Path.GetRelativePath(sourceDirectory, file)), overwrite: true);
        File.WriteAllText(Path.Combine(partial, CompleteMarker), "ok\n");
        string? parent = Path.GetDirectoryName(cacheDirectory);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        Directory.Move(partial, cacheDirectory);
    }
}
