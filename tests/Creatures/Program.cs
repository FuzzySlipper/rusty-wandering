using System.Diagnostics;
using CraftSurvive.Game.Tests;

// Long fixed runs of the game's own creatures, in a hall without a window (#12606). Each run is written down as it is seen
// and compared with what it always came to. With names given, only those runs are played; RECORD_RUNS=<folder> writes them out.
using Grounds grounds = new();
(string Name, Action Play)[] runs =
[
    .. SoloRuns.All.Select(run => ($"D-{run.Kind}", (Action)(() => SoloRuns.Run(grounds, run.Kind, run.Always)))),
    .. PackRuns.All.Select(run => ($"E-{run.Kind}", (Action)(() => PackRuns.Run(grounds, run.Kind, run.Count, run.Always)))),
    ("G-defeat", () => DefeatRun.Run(grounds)),
    .. SpecialRuns.All.Select(run => (run.Name, (Action)(() => SpecialRuns.Run(grounds, run.Name)))),
];
foreach ((string name, Action play) in runs.Where(run => args.Length == 0 || args.Any(asked => run.Name.StartsWith(asked, StringComparison.Ordinal))))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

return Check.Finish("Creatures");
