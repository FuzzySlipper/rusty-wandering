using System.Diagnostics;
using CraftSurvive.Game.Tests;

// Deterministic baseline recordings of Wandering's controls, combat input, paused Player Menu,
// Command Radial handoff, hotbar selection/bindings, and pack item use (#12725, Step 0 of #12724).
// Explicitly excludes the prototype dig/place/brush/line/build-mode controls that Step 2 removes.
// With names given, only matching runs play; RECORD_RUNS=<folder> writes every transcript out.
Lazy<Stage> stage = new(() => new Stage());
(string Name, Action Play)[] runs =
[
    ("input-movement-edges", InputRuns.MovementAndEdges),
    ("input-clear-and-handoff", () => InputRuns.ClearAndHandoff(stage.Value)),
    ("input-climb-grace", () => InputRuns.ClimbGrace(stage.Value)),
    ("combat-strike-and-stance", () => CombatRuns.StrikeAndStance(stage.Value)),
    ("combat-firearm-ads", () => CombatRuns.FirearmAds(stage.Value)),
    ("menu-paused-claims", () => MenuAndRadialRuns.PausedMenuClaims(stage.Value)),
    ("menu-radial-and-payloads", () => MenuAndRadialRuns.RadialAndPayloads(stage.Value)),
    ("hotbar-selection-and-bindings", () => HotbarAndPackRuns.SelectionAndBindings(stage.Value)),
    ("pack-spend-and-use", () => HotbarAndPackRuns.SpendOrderAndPackUse(stage.Value)),
];

foreach ((string name, Action play) in runs.Where(run => args.Length == 0 || args.Any(asked => run.Name.StartsWith(asked, StringComparison.Ordinal))))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

if (stage.IsValueCreated) stage.Value.Dispose();
return Check.Finish("Actions");
