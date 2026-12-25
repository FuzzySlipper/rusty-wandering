using System.Globalization;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// People as anyone standing there could see them, in a <see cref="Recording"/>: at each step a line for everyone who is new, gone
/// or different since the step before, and one for the clock when its hour turns. A facing stands behind an @.
/// </summary>
internal sealed class PeopleRecord(string run)
{
    private const string Clock = "clock";
    private const string Gone = "gone";
    private const string Between = " | ";
    private const char Facing = '@';
    private readonly Recording recording = new(run, seed: 0);
    private readonly Dictionary<string, string> seen = new(StringComparer.Ordinal);
    private long step;

    internal void Step(WorldTime time, IEnumerable<(string Who, (double X, double Y, double Z)? At, string What)> people)
    {
        HashSet<string> now = new(StringComparer.Ordinal);
        string hour = string.Create(CultureInfo.InvariantCulture, $"day {time.Day} {Math.Floor(time.DayFraction * 24d):00} h");
        foreach ((string who, (double X, double Y, double Z)? at, string what) in people.OrderBy(one => one.Who, StringComparer.Ordinal).Prepend((Clock, null, hour)))
        {
            now.Add(who);
            string looks = at is (double x, double y, double z) ? $"{Recording.Metres(x)} {Recording.Metres(y)} {Recording.Metres(z)}{Between}{what}" : what;
            if (seen.TryGetValue(who, out string? was) && was == looks) continue;
            seen[who] = looks;
            recording.Line(step, who, at, what);
        }

        foreach (string who in seen.Keys.Where(who => !now.Contains(who)).Order(StringComparer.Ordinal).ToArray())
        {
            seen.Remove(who);
            recording.Line(step, who, null, Gone);
        }

        step++;
    }

    internal void End(string always) => recording.End(always);

    /// <summary>State, facing, the doorway they are in, the spot they are at or going to, and what they are about.</summary>
    internal static (string Who, (double X, double Y, double Z)? At, string What) Townsperson(ActiveTownPersonSnapshot person)
    {
        (string state, string door) = person.State switch
        {
            TownPersonState.Suppressed => ("hidden", "-"),
            TownPersonState.IndoorsOffStage => ("indoors", person.DoorAnchor.Id),
            TownPersonState.Anchored => ("there", "-"),
            _ => ("walking", "-"),
        };
        return (Who(person.Person.Id, person.Person.FullName), (person.WorldPos.X, person.WorldPos.Y, person.WorldPos.Z),
            $"{state} {Degrees(person.YawRadians)} {door} {person.TargetAnchor.Id} {person.Activity}");
    }

    /// <summary>The town they are in, or the trail with the place on it and the way they face.</summary>
    internal static (string Who, (double X, double Y, double Z)? At, string What) Explorer(ResolvedNotable explorer, NotableWhereabouts at)
    {
        string who = Who(explorer.Notable.Id, explorer.Notable.FullName);
        return at.TrailAt is TrailPosition on
            ? (who, (on.X, 0d, on.Z), $"{at.TrailLabel} {Degrees(on.YawRadians)}")
            : (who, null, at.SettlementKey ?? "nowhere");
    }

    /// <summary>
    /// Compares two written runs by how everyone was at each step, not by their lines: a place that rounds the other way is then no
    /// difference. Gives how many steps differ, and says who differs, first where, and by how much at most.
    /// </summary>
    internal static (int Steps, string Report) Compare(string oldText, string newText, double metres, double degrees)
    {
        (SortedDictionary<long, List<string[]>> before, SortedDictionary<long, List<string[]>> after) = (Read(oldText), Read(newText));
        Dictionary<string, string[]> was = [], now = [];
        SortedDictionary<string, (int Steps, string First)> differs = new(StringComparer.Ordinal);
        (double Metres, double Degrees) most = default;
        int stepsApart = 0;
        long last = Math.Max(before.Keys.LastOrDefault(), after.Keys.LastOrDefault());
        for (long at = 0; at <= last; at++)
        {
            Apply(before, at, was);
            Apply(after, at, now);
            bool apart = false;
            foreach (string who in was.Keys.Union(now.Keys))
            {
                (string[] old, string[] new_) = (was.GetValueOrDefault(who, ["-", Gone]), now.GetValueOrDefault(who, ["-", Gone]));
                if (Same(old, new_, metres, degrees, ref most)) continue;
                apart = true;
                differs[who] = differs.TryGetValue(who, out (int Steps, string First) known)
                    ? (known.Steps + 1, known.First)
                    : (1, $"step {at} ({string.Join("", now.GetValueOrDefault(Clock, []).Skip(1))}): {string.Join(Between, old)}  ->  {string.Join(Between, new_)}");
            }

            if (apart) stepsApart++;
        }

        IEnumerable<string> report = differs.Select(one => $"{one.Key} differs at {one.Value.Steps} steps, first at {one.Value.First}").Append(string.Create(
            CultureInfo.InvariantCulture,
            $"{differs.Count} differ, at {stepsApart} steps. Where all else is the same, places are at most {most.Metres:F2} m apart and facings {most.Degrees:F0} degrees."));
        return (stepsApart, string.Join('\n', report));
    }

    /// <summary>A person's name, after enough of their id to tell two of the same name apart.</summary>
    private static string Who(PersonId id, string name) => $"{id.ShortHex[..8]} {name}";

    private static string Degrees(double radians) =>
        string.Create(CultureInfo.InvariantCulture, $"{Facing}{(((int)Math.Round(radians * 180d / Math.PI) % 360) + 360) % 360}");

    private static SortedDictionary<long, List<string[]>> Read(string text)
    {
        SortedDictionary<long, List<string[]>> steps = [];
        foreach (string[] line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(Between)))
        {
            long at = long.Parse(line[0], CultureInfo.InvariantCulture);
            (steps.TryGetValue(at, out List<string[]>? of) ? of : steps[at] = []).Add(line[1..]);
        }

        return steps;
    }

    private static void Apply(SortedDictionary<long, List<string[]>> steps, long at, Dictionary<string, string[]> all)
    {
        foreach (string[] line in steps.GetValueOrDefault(at, []))
        {
            if (line[^1] == Gone) all.Remove(line[0]);
            else all[line[0]] = line[1..];
        }
    }

    private static bool Same(string[] old, string[] new_, double metres, double degrees, ref (double Metres, double Degrees) most)
    {
        (string[] oldPlace, string[] newPlace, string[] oldWords, string[] newWords) = (old[0].Split(' '), new_[0].Split(' '), old[1].Split(' '), new_[1].Split(' '));
        if (oldPlace.Length != newPlace.Length || oldWords.Length != newWords.Length) return false;
        (double Metres, double Degrees) apart = default;
        foreach ((string a, string b) in oldPlace.Zip(newPlace).Where(pair => pair.First != pair.Second))
            apart.Metres = Math.Max(apart.Metres, Math.Abs(Number(a) - Number(b)));
        foreach ((string a, string b) in oldWords.Zip(newWords).Where(pair => pair.First != pair.Second))
        {
            if (a[0] != Facing || b[0] != Facing) return false;
            double turn = Math.Abs(Number(a[1..]) - Number(b[1..]));
            apart.Degrees = Math.Max(apart.Degrees, Math.Min(turn, 360d - turn));
        }

        most = (Math.Max(most.Metres, apart.Metres), Math.Max(most.Degrees, apart.Degrees));
        const double Rounding = 1e-6;
        return apart.Metres <= metres + Rounding && apart.Degrees <= degrees + Rounding;
    }

    private static double Number(string digits) => double.Parse(digits, CultureInfo.InvariantCulture);
}
