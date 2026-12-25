using System.Diagnostics;
using CraftSurvive.Game.Tests;

// The whole game without a window, played by the buttons of its map (#12752), plus origin-move particle checks (#12604). With names given, only those runs are played.
(string Name, Action Play)[] runs = [.. Encounters.All, ("origin particles", OriginParticles.Run)];
foreach ((string name, Action play) in runs.Where(run => args.Length == 0 || args.Contains(run.Name)))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

return Check.Finish("Journeys");
