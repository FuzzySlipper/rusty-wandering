using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Things;
using Rusty.Engine.Mechanics;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Channel 2 — reusable headless QA runner for Wandering Years combining Channel 1's strictly player-blind
/// <see cref="AgentSession"/> (over <see cref="WanderingTypedGame"/>) with Channel 2 runner-only ground truth
/// (<see cref="QaTruth"/> via <c>ReadStock</c>, <c>ReadCarrying</c>, <c>ReadActors</c>, <c>ReadWitnesses</c>),
/// continuous <see cref="QaOracles.Standard"/> invariant checks, and deterministic <see cref="QaRepro"/> replay (#13418).
/// </summary>
internal sealed class WanderingQaRunner : IDisposable
{
    private readonly ProductHarness harness;
    private readonly WanderingTypedGame typedGame;
    private readonly QaRunner runner;
    private readonly List<QaStockCause> pendingCauses = [];
    private bool disposed;

    internal WanderingQaRunner(
        ProductHarness harness,
        string seed = "wandering-qa",
        Action<List<Thing>>? extraThings = null,
        AgentSessionOptions? agentOptions = null,
        Func<CraftSurviveProduct, IReadOnlyList<QaActorTruth>>? extraActors = null,
        Func<CraftSurviveProduct, IReadOnlyDictionary<string, string>>? extraTruth = null,
        IEnumerable<IQaOracle>? extraOracles = null)
    {
        this.harness = harness ?? throw new ArgumentNullException(nameof(harness));
        typedGame = harness.Call(p => p.ProbeCreateTypedGame(extraThings));

        List<IQaOracle> oracles = [.. QaOracles.Standard(harness.Product.ProbeHoldings.Histories)];
        if (extraOracles is not null) oracles.AddRange(extraOracles);

        QaRunMetadata metadata = new(
            Game: "WanderingYears",
            Version: "dev",
            Build: "headless",
            Scene: typedGame.Scene,
            Seed: seed);

        runner = harness.Call(_ => new QaRunner(
            typedGame,
            metadata: metadata,
            agentOptions: agentOptions,
            truth: () => CaptureTruthInCall(extraActors, extraTruth),
            oracles: oracles));
    }

    /// <summary>Channel 1 — strictly player-blind <see cref="AgentSession"/>.</summary>
    internal AgentSession Agent => runner.Agent;

    /// <summary>Underlying player-blind <see cref="WanderingTypedGame"/> adapter.</summary>
    internal WanderingTypedGame Game => typedGame;

    /// <summary>Underlying Channel 2 <see cref="QaRunner"/>.</summary>
    internal QaRunner Inner => runner;

    /// <summary>All invariant violations recorded across the run.</summary>
    internal IReadOnlyList<QaViolation> Violations => runner.Violations;

    /// <summary>All recorded repro steps so far.</summary>
    internal IReadOnlyList<QaReproStep> Transcript => runner.Transcript;

    /// <summary>Records an explicit Channel 2 stock delta cause for the next step (e.g. consumed, bought, spawned).</summary>
    internal void RecordStockCause(string item, long delta, string cause) =>
        pendingCauses.Add(new QaStockCause(item, delta, cause));

    /// <summary>
    /// Advances the real <see cref="CraftSurviveProduct"/> by one fixed headless step inside an active Engine call.
    /// Returns <see langword="false"/> when <see cref="CraftSurviveProduct.Update"/> returned early without advancing
    /// <see cref="WanderingTypedGame"/> (e.g. title, paused, map, or town screen holds) so <see cref="Typist"/>
    /// ends stalled commands cleanly instead of looping forever (#13418 R13418-2).
    /// </summary>
    internal bool StepOnceInCall()
    {
        long before = typedGame.StepCount;
        harness.UpdateInCall();
        return typedGame.StepCount > before;
    }

    /// <summary>Zero-time player-blind observation via Channel 1.</summary>
    internal Observation Observe(bool acknowledge = true) => harness.Call(_ => runner.Observe(acknowledge));

    /// <summary>Zero-time non-destructive snapshot without advancing the unread-event cursor.</summary>
    internal Observation Peek() => harness.Call(_ => Agent.Peek());

    /// <summary>Channel 2 runner-only ground truth snapshot (never exposed to Channel 1).</summary>
    internal QaTruth Truth() => harness.Call(_ => runner.Truth()!);

    /// <summary>Executes one command directly through Channel 1 <see cref="AgentSession.Act"/> inside an active Engine call.</summary>
    internal ActionResult Act(string command, string? requestId = null) =>
        harness.Call(_ => Agent.Act(command, StepOnceInCall, requestId));

    /// <summary>Executes one command through Channel 1, validates Channel 2 invariants, and records the step.</summary>
    internal QaStepResult Run(string command, string? requestId = null) =>
        harness.Call(_ => runner.Run(command, StepOnceInCall, requestId));

    /// <summary>Evaluates all attached Channel 2 oracles without executing a command.</summary>
    internal IReadOnlyList<QaViolation> CheckInvariants(string? note = null) =>
        harness.Call(_ => runner.CheckInvariants(note));

    /// <summary>Captures a compact deterministic <see cref="QaRepro"/> transcript.</summary>
    internal QaRepro CaptureRepro(QaRepro? baseline = null) => harness.Call(_ => runner.CaptureRepro(baseline));

    /// <summary>Replays a recorded <see cref="QaRepro"/> against this fresh runner.</summary>
    internal QaReplayResult Replay(QaRepro recorded) => harness.Call(_ => runner.Replay(recorded, StepOnceInCall));

    private QaTruth CaptureTruthInCall(
        Func<CraftSurviveProduct, IReadOnlyList<QaActorTruth>>? extraActors,
        Func<CraftSurviveProduct, IReadOnlyDictionary<string, string>>? extraTruth)
    {
        CraftSurviveProduct product = harness.Product;
        WorldThingsModule things = product.ProbeThings;
        WanderingNoticingModule? noticing = product.ProbeNoticing;

        IReadOnlyList<QaStockEntry> stock = QaTruth.ReadStock(
            things.SnapshotStockContainers(),
            ResolveItemName);

        IReadOnlyList<QaCarryTruth> carried = QaTruth.ReadCarrying(
            things.Carrying.Active,
            things.Things,
            things.WitnessRoster,
            things.WitnessNameOf);

        List<QaActorTruth> actors =
        [
            .. QaTruth.ReadActors(things.WitnessRoster, things.WitnessNameOf),
        ];
        if (extraActors is not null)
            actors.AddRange(extraActors(product));

        IReadOnlyList<QaWitnessTruth> witnesses = noticing is not null
            ? QaTruth.ReadWitnesses(noticing.Knowledge, things.WitnessHolderIds(), noticing.ClockNow)
            : [];

        QaStockCause[] causes = pendingCauses.Count > 0 ? [.. pendingCauses] : [];
        pendingCauses.Clear();

        IReadOnlyDictionary<string, string> extra = extraTruth is not null
            ? extraTruth(product)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        return new QaTruth(typedGame.Played)
        {
            Stock = stock,
            RecordedCauses = causes,
            Actors = actors,
            Witnesses = witnesses,
            Carried = carried,
            Extra = extra,
        };
    }

    private static string ResolveItemName(ItemDefinitionId id) =>
        ItemCatalog.TryOfUnique(id, out CatalogItem unique)
            ? unique.Name.ToLowerInvariant()
            : ItemCatalog.Of(id).Name.ToLowerInvariant();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        runner.Dispose();
        typedGame.Dispose();
    }
}
