using System.Diagnostics;
using CraftSurvive.Game.Tests;

// The whole game without a window, played by the buttons of its map (#12752). With names given, only those runs are played.
foreach ((string name, Action play) in Encounters.All.Where(run => args.Length == 0 || args.Contains(run.Name)))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

return Check.Finish("Journeys");
