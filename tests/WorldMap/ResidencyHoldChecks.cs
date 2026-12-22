using System.Diagnostics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// The streamer's hand-over of chunks its workers finish (#11629): away from the player they are held and go together, round the
/// player they never wait, and the pending count stays true while some are held or on a worker.
/// </summary>
internal static class ResidencyHoldChecks
{
    /// <summary>The window's reach about the centre, in chunks: 81 chunks, nine of them round the player, so a hand-over can fill.</summary>
    private const int Reach = 4;

    /// <summary>Processor time a wait may take, its workers' and its updates' together.</summary>
    private static readonly TimeSpan ChunkWork = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Update = TimeSpan.FromMilliseconds(5);

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "craft-residency-hold-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root });
            host.Call(Fill);
            host.Call(LeftBehind);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void Fill(IEngineContext engine)
    {
        TerrainConfiguration config = TerrainConfiguration.Default;
        TerrainRecipe recipe = config.CreateRecipe(EngineTerrainDraws.Shared);
        TerrainChunkAddress center = new Modules.Terrain.VoxelAddress(0, recipe.SurfaceAt(0, 0), 0).Chunk;
        HashSet<TerrainChunkAddress> window = [];
        for (long x = -Reach; x <= Reach; x++)
        for (long z = -Reach; z <= Reach; z++)
        {
            window.Add(new(center.X + x, center.Y, center.Z + z));
        }

        bool Round(TerrainChunkAddress chunk) => Math.Abs(chunk.X - center.X) <= 1 && Math.Abs(chunk.Z - center.Z) <= 1;
        int round = window.Count(Round);

        using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.DualContouring));
        VoxelMaterialRules.Apply(engine, session);
        using TerrainChunkCache cache = new(engine, recipe.Contract, 0xCAFE_0000_0001_1629UL);
        TerrainChunkGenerator generator = new(recipe, cache);
        TerrainResidencyPolicy policy = new(recipe, generator);
        // Only the window's chunks are wanted: no surface band, no storey.
        policy.SetUnderground(new TerrainResidencyPolicy.UndergroundResidency(1, -1, false, window));
        TerrainResidencyStreamer streamer = new(engine, policy, generator, cache, new TerrainOverlayState(config.Seed), config.Seed);
        try
        {
            // Taken before the update that hands over, and read after the next one's, so a pause between never looks like an early one.
            long lastHandOver = Stopwatch.GetTimestamp();
            int nearBefore = 0, farBefore = 0, handOvers = 0, early = 0, miscounted = 0, nearWaited = 0;
            Work.Wait filled = Work.Until(() =>
            {
                if (streamer.ResidentCount >= window.Count) return true;
                long before = Stopwatch.GetTimestamp();
                streamer.Synchronize(session, center);
                long now = Stopwatch.GetTimestamp();
                int near = streamer.Resident.Count(Round), far = streamer.ResidentCount - near;
                if (nearBefore < round && near == nearBefore) nearWaited++;
                if (streamer.PendingAdmissions != window.Count - streamer.ResidentCount) miscounted++;
                if (far > farBefore)
                {
                    handOvers++;
                    // Full, the rest of it round the player, or the first of them held the whole wait.
                    if ((far - farBefore) + (near - nearBefore) < TerrainConstants.ResidencyHeldBatchChunks
                        && Stopwatch.GetElapsedTime(lastHandOver, now).TotalMilliseconds < TerrainConstants.ResidencyHoldMs) early++;
                    lastHandOver = before;
                }

                (nearBefore, farBefore) = (near, far);
                return false;
            }, ChunkWork, Update);

            Check.That(streamer.ResidentCount == window.Count, $"the window fills ({filled}): {streamer.ResidentCount} of {window.Count}, {streamer.Readout()}");
            Check.That(nearWaited == 0, $"the chunks round the player are handed over at once: {nearWaited} updates passed without one");
            Check.That(handOvers > 0 && early == 0, $"chunks away from the player go together: {early} of {handOvers} hand-overs were neither full nor held their time");
            Check.That(miscounted == 0, $"the pending count is the requested chunks not resident: wrong in {miscounted} updates");
            streamer.Synchronize(session, center);
            Check.That(streamer.PendingAdmissions == 0, "nothing is pending once the window has filled");
        }
        finally
        {
            streamer.Stop();
            streamer.Clear();
        }
    }

    /// <summary>
    /// A chunk finished at the request's edge as the player steps away is kept for their return, but no longer asked for
    /// (R11629-1): it neither holds back the evicted chunks' cache writes nor counts towards a hand-over.
    /// </summary>
    private static void LeftBehind(IEngineContext engine)
    {
        TerrainConfiguration config = TerrainConfiguration.Default;
        TerrainRecipe recipe = config.CreateRecipe(EngineTerrainDraws.Shared);
        TerrainChunkAddress center = new Modules.Terrain.VoxelAddress(0, recipe.SurfaceAt(0, 0), 0).Chunk;
        TerrainChunkAddress away = center with { X = center.X + 1 };
        HashSet<TerrainChunkAddress> edge = [];
        for (long z = -Reach; z <= Reach; z++) edge.Add(new(center.X - Reach, center.Y, center.Z + z));

        using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.DualContouring));
        VoxelMaterialRules.Apply(engine, session);
        using TerrainChunkCache cache = new(engine, recipe.Contract, 0xCAFE_0000_0002_1629UL);
        TerrainChunkGenerator generator = new(recipe, cache);
        TerrainResidencyPolicy policy = new(recipe, generator);
        policy.SetRequestedRadius(Reach);
        TerrainResidencyStreamer streamer = new(engine, policy, generator, cache, new TerrainOverlayState(config.Seed), config.Seed);
        bool Until(TerrainChunkAddress at, Func<bool> done) => Work.Until(() =>
        {
            if (done()) return true;
            streamer.Synchronize(session, at);
            return false;
        }, ChunkWork, Update).Done;

        long Reads(string name) => long.Parse(System.Text.RegularExpressions.Regex.Match(streamer.Readout(), $@"\b{name}=(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            // The player's own chunk comes in and is let go, which leaves it a cache write; the edge's chunks are asked of the workers.
            policy.SetUnderground(new TerrainResidencyPolicy.UndergroundResidency(1, -1, false, new HashSet<TerrainChunkAddress> { center }));
            Check.That(Until(center, () => streamer.IsResident(center)), "the player's chunk comes in");
            policy.SetUnderground(new TerrainResidencyPolicy.UndergroundResidency(2, -1, false, edge));
            Check.That(Until(center, () => Reads("ready") == edge.Count) && Reads("pendingWrites") == 1 && !edge.Any(streamer.IsResident),
                $"the edge's chunks are finished and held, the evicted chunk waiting for its write: {streamer.Readout()}");

            long releases = Reads("releases");
            Check.That(Until(away, () => cache.Count == 1), $"the evicted chunk is written once the player has moved on and stands: {streamer.Readout()}");
            // Long enough for a held hand-over to come due: the clock is what is being checked here.
            long waiting = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(waiting).TotalMilliseconds < TerrainConstants.ResidencyHoldMs * 2)
            {
                streamer.Synchronize(session, away);
                Thread.Sleep(Update);
            }

            Check.That(Reads("releases") == releases && streamer.PendingAdmissions == 0, $"chunks no longer asked for release no hand-over: {streamer.Readout()}");

            long asked = Reads("asked");
            Check.That(Until(center, () => edge.All(streamer.IsResident)) && Reads("asked") == asked, $"stepping back takes them as they were, not generated again: {streamer.Readout()}");
        }
        finally
        {
            streamer.Stop();
            streamer.Clear();
        }
    }
}
