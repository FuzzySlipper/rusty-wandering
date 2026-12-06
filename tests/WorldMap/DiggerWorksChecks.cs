using System.Numerics;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The diggers' water works (#11398): the flume from a dam to the canyon's rim runs clear of the ground all the way, so a hill
/// between them is gone round where it can be, and turns the dam down where it cannot (review R11398-2).
/// </summary>
internal static class DiggerWorksChecks
{
    /// <summary>The run: the dam's intake and the rim, 60 m apart, the intake 8 m higher; the ground under both 100 m; the ridge's height and length.</summary>
    private static readonly Vector3 Intake = new(0, 110, 0), Rim = new(60, 102, 0);
    private const double Ground = 100, HillHeight = 15, HillLength = 60;

    /// <summary>A round hill between the ends, which a flume can go about: its centre, height and radius.</summary>
    private const double KnollX = 30, KnollHeight = 15, KnollRadius = 12;

    /// <summary>A routed flume is read this often along each span for its clearance.</summary>
    private const float ReadEvery = 0.5f;

    internal static void Rules()
    {
        List<FlumeSpan> flat = [];
        Check.That(DiggerWaterWorksPlanner.Plateau(Intake, Rim, (_, _) => Ground, flat), "a flume over flat ground between clear ends is refused");
        Clear(flat, (_, _) => Ground, "over flat ground");

        // A ridge right across the way between the clear ends, rising 15 m at the middle: the trough would pass through it.
        List<FlumeSpan> ridge = [];
        bool accepted = DiggerWaterWorksPlanner.Plateau(Intake, Rim, (x, _) => Ground + (HillHeight * Math.Pow(Math.Sin(Math.PI * x / HillLength), 2)), ridge);
        Check.That(!accepted, $"a flume through a ridge between its dam and the rim is accepted ({ridge.Count} spans)");

        // A knoll on the straight line: the flume goes round it, clear of the ground all the way.
        Func<double, double, double> knoll = (x, z) => Ground + (KnollHeight * Math.Exp(-(((x - KnollX) * (x - KnollX)) + (z * z)) / (KnollRadius * KnollRadius)));
        List<FlumeSpan> round = [];
        Check.That(DiggerWaterWorksPlanner.Plateau(Intake, Rim, knoll, round), "a flume finds no way round a knoll between its dam and the rim");
        Clear(round, knoll, "round a knoll");
        Check.That(round.Count > 0 && Vector3.Distance(round[0].From, Intake) < 0.01f && Vector3.Distance(round[^1].To, Rim) < 0.01f,
            "a routed flume does not run from the intake to the rim");
    }

    /// <summary>Two cities near the player, one laid out and one still laying out, and the works the latter will bring.</summary>
    private const int LaidCity = 1, LayingCity = 2;
    private const string LaidWorks = "excavation:laid", LateWorks = "excavation:late";

    /// <summary>The player stands here throughout, under a gathering step of this size.</summary>
    private const double StandX = 100, StandZ = -50, Step = 64;

    /// <summary>
    /// The works gathered standing still (review R11398-3): one city near is still laying out when the gathering's pass reaches
    /// it and completes before the gathering is recorded; the next update, the player not having moved, still gathers its works.
    /// </summary>
    internal static void Gathering()
    {
        Dictionary<int, IReadOnlyList<string>> laid = new() { [LaidCity] = [LaidWorks] };
        List<int> started = [];
        WorksGathering gathering = new(Step);
        bool LaidNear(double x, double z) => laid.ContainsKey(LayingCity);

        Check.That(gathering.Due(StandX, StandZ, LaidNear), "the works are not gathered on first standing anywhere");
        List<string> first = PlannedUnderground.LaidSoFar([LaidCity, LayingCity], c => laid.GetValueOrDefault(c), started.Add, out bool complete);
        Check.That(!complete && first.SequenceEqual([LaidWorks]) && started.SequenceEqual([LayingCity]),
            $"a pass meeting a city still laying out reads complete={complete}, found [{string.Join(", ", first)}], started [{string.Join(", ", started)}]");

        // The city's plan completes in the background between the pass and the gathering being recorded.
        laid[LayingCity] = [LateWorks];
        gathering.Gathered(StandX, StandZ, complete);

        Check.That(gathering.Due(StandX, StandZ, LaidNear), "a city completing during a gathering leaves its works unshown until the player moves");
        List<string> second = PlannedUnderground.LaidSoFar([LaidCity, LayingCity], c => laid.GetValueOrDefault(c), started.Add, out complete);
        Check.That(complete && second.SequenceEqual([LaidWorks, LateWorks]), $"the stationary gathering again found [{string.Join(", ", second)}], complete={complete}");
        gathering.Gathered(StandX, StandZ, complete);
        Check.That(!gathering.Due(StandX, StandZ, LaidNear), "the works are gathered again every update with every city near laid out");
        Check.That(gathering.Due(StandX + Step, StandZ, LaidNear), "the works are not gathered again on moving a step on");
    }

    private static void Clear(List<FlumeSpan> flume, Func<double, double, double> ground, string where)
    {
        double least = double.PositiveInfinity;
        foreach (FlumeSpan span in flume)
        {
            int reads = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(span.From, span.To) / ReadEvery));
            for (int i = 0; i <= reads; i++)
            {
                Vector3 at = Vector3.Lerp(span.From, span.To, i / (float)reads);
                least = Math.Min(least, at.Y - ground(at.X, at.Z));
            }
        }

        Check.That(least >= DiggerWaterWorksPlanner.PlateauClear - 0.05, $"a flume {where} runs {least:F2} m over the ground at its lowest");
    }
}
