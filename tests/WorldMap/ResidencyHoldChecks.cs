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

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Update = TimeSpan.FromMilliseconds(5);

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "craft-residency-hold-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root });
            host.Call(Fill);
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
            long started = Stopwatch.GetTimestamp(), lastHandOver = started;
            int nearBefore = 0, farBefore = 0, handOvers = 0, early = 0, miscounted = 0, nearWaited = 0;
            while (streamer.ResidentCount < window.Count && Stopwatch.GetElapsedTime(started) < Patience)
            {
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
                    lastHandOver = now;
                }

                (nearBefore, farBefore) = (near, far);
                Thread.Sleep(Update);
            }

            Check.That(streamer.ResidentCount == window.Count, $"the window fills: {streamer.ResidentCount} of {window.Count}, {streamer.Readout()}");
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
}
