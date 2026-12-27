using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Headless <see cref="EngineTestHost"/> contract checks for Wandering's pixel-step footprints on
/// <c>engine.GroundMarks</c> (#12498): creation anchored to the walking <see cref="SpatialSession"/>,
/// <c>SetSurfaces(..., SnowGroundId, texelsPerMetre: 32, ...)</c>, snow and wet-mud stamping + sampling,
/// snowfall fill-in, <see cref="WorldFrame"/> world-origin rebase stability, hide/show on map/cave transitions,
/// and restart clear.
/// </summary>
internal static class GroundMarksChecks
{
    private const ulong Seed = 0x12498UL;
    private const double WindAngle = 0.3, WorldMetres = 100_000, Peak = 400;
    private const double StartHours = (1.3 * Seasons.YearDays * 24) + (0.5 * Seasons.YearDays * 24);
    private const float WalkStepMetres = 0.25f;
    private const int WalkSteps = 12;

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "craft-ground-marks-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions
            {
                PersistenceRoot = root,
                Content = Expedition.LoadContent(),
            });

            host.Call(engine =>
            {
                using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
                    TerrainConstants.VoxelSize,
                    TerrainConstants.VoxelChunkSize,
                    VoxelSurfaceMode.DualContouring));
                WorldFrame frame = new();
                frame.Observe(engine.WorldOrigin.Read(new WorldOriginReadRequest(session)));

                WeatherField polar = new(Seed, WindAngle, WorldMetres, Peak,
                    (_, _) => new MapSample(Elevation: 50, Temperature: 0.08, Moisture: 0.5, Rock: 0, Detail: 0));
                SnowCover cover = new(polar);
                double nowHours = StartHours;
                cover.Lay(0, 0, nowHours, 0.22);

                float wetness = 0f;
                bool freezing = true;
                BlockId groundBlock = BlockId.Grass;
                Vector3 feet = new(2f, 10f, 2f);
                bool grounded = true;
                bool open = true;
                List<(int Id, Vector3 Feet)> beasts = [];

                using SnowTracks tracks = new(
                    engine,
                    frame,
                    () => session,
                    () => null,
                    _ => groundBlock,
                    cover,
                    () => nowHours,
                    () => wetness,
                    () => freezing,
                    () => (feet, grounded, open),
                    () => beasts);

                tracks.Start();
                Check.That(tracks.Shown, "ground marks show immediately when starting in the open world");
                ProductStep step = new(1L, 1u, 1d / 60d);

                // 1. Walk through snow and verify crisp Snow marks are pressed and readable via Sample.
                tracks.Update(step);
                List<Vector3> snowSteps = [];
                for (int i = 0; i < WalkSteps; i++)
                {
                    feet += new Vector3(0f, 0f, -WalkStepMetres);
                    snowSteps.Add(feet);
                    tracks.Update(step);
                }

                GroundMarksReadout snowReadout = tracks.ReadMarks();
                Check.That(tracks.Stamped >= 3 && snowReadout.Tiles > 0,
                    $"walking {WalkSteps * WalkStepMetres:F1} m in snow presses marks ({tracks.Readout()})");

                // Find a pressed sample along the left/right foot offsets of the walked snow trail.
                Vector3 snowMarkWorld = default;
                GroundMark snowSample = default;
                foreach (Vector3 point in snowSteps)
                {
                    foreach (float lateral in new[] { -0.14f, 0.14f })
                    {
                        Vector3 probe = point + new Vector3(lateral, 0f, 0f);
                        GroundMark read = tracks.SampleAt(probe);
                        if (read.Pressed > 0.04f)
                        {
                            snowMarkWorld = probe;
                            snowSample = read;
                            break;
                        }
                    }

                    if (snowSample.Pressed > 0.04f) break;
                }

                Check.That(snowSample.Ground == GroundTrackPolicy.SnowGroundId && snowSample.Pressed >= 0.05f,
                    $"sampled snow print reports Snow ground and multi-texel depth (ground={snowSample.Ground}, pressed={snowSample.Pressed:F3} m)");

                // 2. WorldOrigin rebase across > 1,024 m: existing snow mark must stay pinned to its world coordinates.
                WorldOriginRebaser rebaser = new(engine, frame);
                PlayerWorldPosition targetPos = PlayerWorldPosition.FromWorld(1280d, 10d, -512d);
                rebaser.Rebase(session, targetPos, frame.ToLocal(targetPos.ToWorldVector()));
                Check.That(frame.Origin.X == 1280 && frame.Origin.Z == -512,
                    $"world origin rebased to ({frame.Origin.X}, {frame.Origin.Y}, {frame.Origin.Z})");

                GroundMark afterRebase = tracks.SampleAt(snowMarkWorld);
                Check.That(afterRebase.Ground == GroundTrackPolicy.SnowGroundId
                    && MathF.Abs(afterRebase.Pressed - snowSample.Pressed) < 1e-3f,
                    $"existing mark survives world-origin rebase at exact world spot (before={snowSample.Pressed:F4} m, after={afterRebase.Pressed:F4} m)");

                // 3. Snowfall fill-in: snowstorm fills snow prints back toward level.
                polar.Summon(WeatherKinds.Snowstorm, feet.X, feet.Z, nowHours);
                nowHours += 4.0;
                tracks.Update(step);
                polar.ClearSummoned();
                GroundMark afterStorm = tracks.SampleAt(snowMarkWorld);
                Check.That(afterStorm.Pressed < snowSample.Pressed,
                    $"snowfall fills pressed snow prints ({snowSample.Pressed:F4} m -> {afterStorm.Pressed:F4} m)");

                // 4. Melt snow and switch to wet unfrozen mud: walk on Grass/Dirt -> Mud marks; Stone -> none.
                cover.Lay(feet.X, feet.Z, nowHours, -SnowCover.MostDepth);
                cover.Lay(targetPos.ToWorldVector().X, targetPos.ToWorldVector().Z, nowHours, -SnowCover.MostDepth);
                freezing = false;
                wetness = 0.85f;
                groundBlock = BlockId.Grass;
                feet = new Vector3(1285f, 10f, -510f);
                tracks.Update(step); // jump resets trail cleanly

                long beforeMud = tracks.Stamped;
                List<Vector3> mudSteps = [];
                for (int i = 0; i < WalkSteps; i++)
                {
                    feet += new Vector3(WalkStepMetres, 0f, 0f);
                    mudSteps.Add(feet);
                    tracks.Update(step);
                }

                Check.That(tracks.Stamped > beforeMud, $"walking on wet unfrozen grass stamps mud prints ({tracks.Readout()})");
                GroundMark mudSample = default;
                foreach (Vector3 point in mudSteps)
                {
                    foreach (float lateral in new[] { -0.14f, 0.14f })
                    {
                        GroundMark read = tracks.SampleAt(point + new Vector3(0f, 0f, lateral));
                        if (read.Ground == GroundTrackPolicy.MudGroundId && read.Pressed > 0.04f)
                        {
                            mudSample = read;
                            break;
                        }
                    }

                    if (mudSample.Pressed > 0.04f) break;
                }

                Check.That(mudSample.Ground == GroundTrackPolicy.MudGroundId && mudSample.Pressed >= 0.05f,
                    $"post-rebase wet mud print samples cleanly at world position (ground={mudSample.Ground}, pressed={mudSample.Pressed:F3} m)");

                // Hard stone under rain leaves zero marks.
                groundBlock = BlockId.Stone;
                long beforeStone = tracks.Stamped;
                for (int i = 0; i < WalkSteps; i++)
                {
                    feet += new Vector3(WalkStepMetres, 0f, 0f);
                    tracks.Update(step);
                }

                Check.Equal(beforeStone, tracks.Stamped, "walking on wet bare stone stamps no mud marks");

                // 5. Map overlay and separate-space/cave transitions hide & restore marks cleanly.
                tracks.SetVisible(false);
                Check.That(!tracks.Shown, "opening the map hides ground marks immediately");
                tracks.SetVisible(true);
                Check.That(tracks.Shown, "closing the map restores ground marks in the open world");
                open = false;
                tracks.Update(step);
                Check.That(!tracks.Shown, "entering a separate space or underground hides ground marks");
                open = true;
                tracks.Update(step);
                Check.That(tracks.Shown, "returning to the open world shows ground marks again");

                // 6. Restart clears all marks.
                tracks.Restart();
                Check.Equal(0u, tracks.ReadMarks().Tiles, "Restart clears all held ground mark tiles");
                Check.Equal(0L, tracks.Stamped, "Restart resets stamped counters");
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
