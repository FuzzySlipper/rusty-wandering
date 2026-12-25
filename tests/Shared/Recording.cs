using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// A long fixed run, written down line by line as it is seen from outside: who is where and what they do, never how the code
/// keeps it. Its lane holds what the run came to, so a change of the code shows at once whether the game still plays the same.
/// Set RECORD_RUNS to a folder to have each run written there, to be read or laid beside another.
/// </summary>
internal sealed class Recording(string run, uint seed)
{
    private const int HashDigits = 16;

    private readonly StringBuilder text = new();
    private uint state = seed;

    /// <summary>The run's own draws, the same every time, for what the player does in it.</summary>
    internal int Draw(int below)
    {
        state = (state * 1664525) + 1013904223;
        return (int)((state >> 8) % (uint)below);
    }

    /// <summary>One line: the step, who it is about, where they stand if anywhere, and what they do.</summary>
    internal void Line(long step, string who, (double X, double Y, double Z)? at, string what) => Line(step, who, Seen(at, what));

    /// <summary>One line: the step, who it is about, and how they are <see cref="Seen"/>.</summary>
    internal void Line(long step, string who, string seen) => text.Append(step).Append(" | ").Append(who).Append(" | ").Append(seen).Append('\n');

    /// <summary>How someone is seen: where they stand if anywhere, at what pace if the run says it, and what they do.</summary>
    internal static string Seen((double X, double Y, double Z)? at, string what, double? pace = null) =>
        (at is (double x, double y, double z) ? $"{Metres(x)} {Metres(y)} {Metres(z)}{(pace is double metres ? $" @{Metres(metres)}" : "")}" : "-") + " | " + what;

    /// <summary>Metres to the centimetre, without a minus before nothing.</summary>
    internal static string Metres(double metres) => (Math.Round(metres, 2) + 0d).ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>Checks the run against what it always came to.</summary>
    internal void End(string always)
    {
        string whole = text.ToString();
        if (Environment.GetEnvironmentVariable("RECORD_RUNS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"{run}.txt"), whole);
        }

        Check.Equal(always, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(whole)))[..HashDigits], $"run {run} goes as it always did");
    }
}
