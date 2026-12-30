using System.Diagnostics;
using CraftSurvive.Game.Tests;

// Long fixed runs of the game's own creatures, in a hall without a window (#12606). Each run is written down as it is seen
// and compared with what it always came to. With names given, only those runs are played; RECORD_RUNS=<folder> writes them out.
// `-- cost` plays none of them and shows what an update takes.
Lazy<Grounds> hall = new(() => new Grounds()), pasture = new(() => new Grounds(Pasture.Seed, Pasture.WorldMetres));
(string Name, Action Play)[] runs =
[
    .. HerdRuns.All.Select(run => ($"B-{run.Kind}", (Action)(() => HerdRuns.Run(pasture.Value, run.Kind, run.Notices, run.Always)))),
    ("the search for herds", () => HerdRuns.Search(pasture.Value)),
    ("C-losses", () =>
    {
        // Its own world, since it saves.
        using Grounds saved = new(Pasture.Seed, Pasture.WorldMetres, saves: true);
        HerdRuns.Losses(saved);
    }),
    ("K-hunt", () =>
    {
        using Grounds saved = new(Pasture.Seed, Pasture.WorldMetres, saves: true);
        KillRuns.Run(saved);
    }),
    .. SoloRuns.All.Select(run => ($"D-{run.Kind}", (Action)(() => SoloRuns.Run(hall.Value, run.Kind, run.Always)))),
    .. PackRuns.All.Select(run => ($"E-{run.Kind}", (Action)(() => PackRuns.Run(hall.Value, run.Kind, run.Count, run.Always)))),
    ("G-defeat", () =>
    {
        // Its own world, since the player comes back to where they first stood in it.
        using Grounds own = new();
        DefeatRun.Run(own);
    }),
    ("homes", () => HomeRuns.Run(hall.Value)),
    ("used up", () =>
    {
        using Grounds saved = new(saves: true);
        UsedRuns.Run(saved);
    }),
    .. FoeRuns.Fights.Select(run => ($"L-{run.Ruin}-{run.Cave}", (Action)(() => FoeRuns.Fight(hall.Value, run.Ruin, run.Ruined, run.Cave, run.Caved, run.Always)))),
    .. FoeRuns.Rules.Select(run => (run.Name, (Action)(() => FoeRuns.Rule(hall.Value, run.Name)))),
    ("L-paid", () =>
    {
        using Grounds saved = new(saves: true);
        FoeRuns.Paid(saved);
    }),
    .. SightRuns.Rules.Select(run => (run.Name, (Action)(() => SightRuns.Rule(hall.Value, run.Name)))),
    ("S-ambush", () => SightRuns.Ambush(pasture.Value)),
    ("S-wildlife-cover", () => SightRuns.WildlifeCover(pasture.Value)),
    .. TownRuns.All.Select(run => (run.Name, (Action)(() => run.Play(hall.Value)))),
    .. SpecialRuns.All.Select(run => (run.Name, (Action)(() => SpecialRuns.Run(hall.Value, run.Name)))),
    .. MindRuns.All.Select(run => (run.Name, (Action)(() => run.Play(hall.Value)))),
    ("M-wildlife-explain", () => MindRuns.WildlifeExplain(pasture.Value)),
    ("M-herd-save", () =>
    {
        using Grounds saved = new(Pasture.Seed, Pasture.WorldMetres, saves: true);
        MindRuns.HerdDiceSaveReload(saved);
    }),
    ("M-herd-calm-dirty", () =>
    {
        using Grounds saved = new(Pasture.Seed, Pasture.WorldMetres, saves: true);
        MindRuns.HerdCalmClearsSavedMind(saved);
    }),
    ("M-creature-dirty-saves", () =>
    {
        using Grounds saved = new(saves: true);
        MindRuns.CreatureMindDirtySaves(saved);
    }),
    .. CourageRuns.All.Select(run => (run.Name, (Action)(() => run.Play(hall.Value)))),
    ("C-live-save-reload", () =>
    {
        using Grounds saved = new(saves: true);
        CourageRuns.LiveSaveReloadParity(saved);
    }),
];
if (args is ["cost"])
{
    Cost.Show(hall.Value, pasture.Value);
    return 0;
}

foreach ((string name, Action play) in runs.Where(run => args.Length == 0 || args.Any(asked => run.Name.StartsWith(asked, StringComparison.Ordinal))))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

if (hall.IsValueCreated) hall.Value.Dispose();
if (pasture.IsValueCreated) pasture.Value.Dispose();
return Check.Finish("Creatures");
