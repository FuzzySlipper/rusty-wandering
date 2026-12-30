using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Moving;
using RustyWorlds.Walking;
using VoxelAddress = Rusty.Engine.VoxelAddress;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>The last water decision: where it was read, what was found, and (from the water owner) the surface.</summary>
internal readonly record struct PlayerWaterCheck(
    VoxelAddress Feet,
    bool FeetPresent,
    uint FeetSlot,
    VoxelAddress Eyes,
    bool FeetWater,
    bool EyesWater,
    double Surface = double.NaN,
    WaterBody Body = WaterBody.None)
{
    internal bool InWater => FeetWater || EyesWater;

    public override string ToString() => FormattableString.Invariant(
        $"feet=({Feet.X},{Feet.Y},{Feet.Z});feetPresent={FeetPresent};feetSlot={FeetSlot};eyes=({Eyes.X},{Eyes.Y},{Eyes.Z});feetWater={FeetWater};eyesWater={EyesWater};surface={Surface:F2};body={Body}");
}

/// <summary>
/// Samples water facts at the player's column for shared <see cref="InWater"/> (#13244):
/// cave/separate-space still water, overworld <see cref="WaterModel"/> + <c>engine.Ocean</c> wave lift and orbital carry,
/// or contiguous <see cref="Content.BlockId.Water"/> voxels in separate spaces.
/// Calm surface and bed decide wading vs swimming so passing wave troughs never jitter someone off their feet;
/// live wave surface drives floating and two-sided airway submersion. Zero allocations per step.
/// </summary>
internal sealed class PlayerWaterProbe(IEngineContext engine)
{
    private static readonly ushort WaterSlot = (ushort)Content.BlockId.Water;

    /// <summary>The swim volume reaches this far below the bed, so a body standing on it is wholly inside.</summary>
    private const float BelowBed = 2f;

    /// <summary>Feet this close under a frozen surface are on the ice, not in the water below it.</summary>
    private const double IceThickness = 0.3d;

    /// <summary>How far under a water's bed the feet are before the body is under the ground there, not in the water.</summary>
    private const double UnderBedMetres = 2d;

    /// <summary>Fraction of standing/crouched capsule height above feet used to sample ocean orbital wave velocity (#12715).</summary>
    private const double ChestHeightShare = 0.65d;

    /// <summary>Maximum vertical cells scanned up/down when resolving contiguous voxel water depth in separate spaces.</summary>
    private const int MaxVoxelWaterColumnScan = 16;

    internal PlayerWaterCheck LastCheck { get; private set; }

    /// <summary>The water owner's sample at the player's column as last read, or null where water cells were read instead.</summary>
    internal WaterSample? LastSample { get; private set; }

    /// <summary>Blended horizontal current (river flow + ocean orbital velocity) from the last water sample (#12715).</summary>
    internal Vector2 LastCurrent { get; private set; }

    /// <summary>Engine ocean share (0..1) from the last water sample; 0 on inland water, ice, or when <c>engine.Ocean</c> is inactive (#12715).</summary>
    internal float LastOceanShare { get; private set; }

    /// <summary>
    /// Samples a scene-local <see cref="WaterFact"/> at the player's column without allocating.
    /// </summary>
    internal WaterFact Probe(
        SpatialSession session,
        PlayerWorldPosition worldCentre,
        Vector3 localCentre,
        CharacterStance stance,
        bool wasSwimming = false,
        bool leavesWater = false,
        WaterModel? waters = null,
        Func<double, double, double, WaterSample, (double Lift, double CurrentX, double CurrentZ, float OceanShare)>? waves = null,
        Func<Vector3, (float Surface, float Bed)?>? still = null)
    {
        LastCurrent = Vector2.Zero;
        LastOceanShare = 0f;

        float height = PlayerBody.Height(stance);
        float halfHeight = height * 0.5f;
        double feetWorldY = worldCentre.WorldY - halfHeight;
        double eyeWorldY = worldCentre.WorldY + PlayerBody.EyeOffset(stance);
        float feetLocalY = localCentre.Y - halfHeight;
        float eyeLocalY = localCentre.Y + PlayerBody.EyeOffset(stance);
        double originY = worldCentre.WorldY - localCentre.Y;

        VoxelAddress feetVoxel = new((long)Math.Floor(worldCentre.WorldX), (long)Math.Floor(feetWorldY), (long)Math.Floor(worldCentre.WorldZ));
        VoxelAddress eyesVoxel = new((long)Math.Floor(worldCentre.WorldX), (long)Math.Floor(eyeWorldY), (long)Math.Floor(worldCentre.WorldZ));

        if (still is not null && still(new Vector3(localCentre.X, feetLocalY, localCentre.Z)) is (float stillSurface, float stillBed))
        {
            bool feetWet = feetLocalY < stillSurface;
            bool eyesWet = eyeLocalY < stillSurface;
            if (feetWet || eyesWet)
            {
                LastSample = null;
                LastCheck = new PlayerWaterCheck(feetVoxel, false, 0, eyesVoxel, feetWet, eyesWet, stillSurface + originY);
                return new WaterFact
                {
                    Present = true,
                    Surface = stillSurface,
                    Bed = stillBed,
                    LeavesWater = leavesWater,
                    Extent = PlayerConstants.WaterExtent,
                    BelowBed = BelowBed,
                };
            }
        }

        if (waters is not null)
        {
            WaterSample sample = waters.Sample(worldCentre.WorldX, worldCentre.WorldZ);
            LastSample = sample;
            if (!sample.Wet)
            {
                LastCheck = new PlayerWaterCheck(feetVoxel, false, 0, eyesVoxel, false, false, sample.Top, sample.Body);
                return WaterFact.Dry;
            }

            // On ice (#9878) the player stands on the ice's collision; only one already under it swims.
            bool onIce = sample.Ice && feetWorldY >= sample.Top - IceThickness;
            // A body well under the water's bed is in a cave under a river or lake (#10889), not in the water.
            bool underBed = feetWorldY < sample.Top - sample.Depth - UnderBedMetres;
            // Solid drawn bed is ContinuousHeight + GroundTopFace; clamp to feetWorldY for dug channels.
            double drawnBedWorld = sample.Bed + TerrainConstants.GroundTopFace;
            double effectiveBedWorld = Math.Min(drawnBedWorld, feetWorldY);
            double calmDepth = Math.Max(0d, sample.Top - effectiveBedWorld);

            // Calm rest level decides water entry so passing wave troughs/crests never jitter wading/swimming transitions (#12715).
            bool feetInCalm = !onIce && !underBed && feetWorldY < sample.Top;
            bool eyesInCalm = !onIce && !underBed && eyeWorldY < sample.Top;
            bool mayRideWaves = !onIce && !underBed
                && (feetInCalm || eyesInCalm || (wasSwimming && calmDepth > PlayerSwimming.WadeDepth && feetWorldY < sample.Top + PlayerSwimming.MaxAboveSurface));

            float calmSurfaceLocal = (float)(sample.Top - originY);
            float effectiveBedLocal = (float)(effectiveBedWorld - originY);
            if (!mayRideWaves)
            {
                LastCheck = new PlayerWaterCheck(feetVoxel, false, 0, eyesVoxel, feetInCalm, eyesInCalm, sample.Top, sample.Body);
                return new WaterFact
                {
                    Present = true,
                    Surface = calmSurfaceLocal,
                    Bed = effectiveBedLocal,
                    OnIce = onIce,
                    UnderBed = underBed,
                    LeavesWater = leavesWater,
                    Extent = PlayerConstants.WaterExtent,
                    BelowBed = BelowBed,
                };
            }

            // Ride Engine ocean waves & horizontal orbital carry at chest height (#12715).
            double chestWorldY = feetWorldY + (height * ChestHeightShare);
            (double lift, double currentX, double currentZ, float oceanShare) = waves is not null
                ? waves(worldCentre.WorldX, chestWorldY, worldCentre.WorldZ, sample)
                : (0d, sample.CurrentX, sample.CurrentZ, 0f);
            LastCurrent = new Vector2((float)currentX, (float)currentZ);
            LastOceanShare = oceanShare;
            double liveSurfaceWorld = sample.Top + lift;
            bool feetWet = feetInCalm || (wasSwimming && feetWorldY < liveSurfaceWorld);
            bool eyesWet = eyeWorldY < liveSurfaceWorld;
            LastCheck = new PlayerWaterCheck(feetVoxel, false, 0, eyesVoxel, feetWet, eyesWet, liveSurfaceWorld, sample.Body);

            return new WaterFact
            {
                Present = true,
                Surface = calmSurfaceLocal,
                Bed = effectiveBedLocal,
                WaveSurface = lift != 0d ? (float)(liveSurfaceWorld - originY) : null,
                Current = new Vector3((float)currentX, 0f, (float)currentZ),
                OnIce = false,
                UnderBed = false,
                LeavesWater = leavesWater,
                Extent = PlayerConstants.WaterExtent,
                BelowBed = BelowBed,
            };
        }

        LastSample = null;
        VoxelReadout feetRead = engine.Voxel.Read(new VoxelReadRequest(session, feetVoxel));
        bool feetWater = feetRead.Present && feetRead.MaterialSlot == WaterSlot;
        bool eyesWater = false;
        if (!feetWater)
        {
            VoxelReadout eyesRead = engine.Voxel.Read(new VoxelReadRequest(session, eyesVoxel));
            eyesWater = eyesRead.Present && eyesRead.MaterialSlot == WaterSlot;
        }

        if (!feetWater && !eyesWater)
        {
            LastCheck = new PlayerWaterCheck(feetVoxel, feetRead.Present, feetRead.MaterialSlot, eyesVoxel, false, false);
            return WaterFact.Dry;
        }

        long startY = feetWater ? feetVoxel.Y : eyesVoxel.Y;
        long topY = startY;
        for (int step = 1; step <= MaxVoxelWaterColumnScan; step++)
        {
            VoxelReadout above = engine.Voxel.Read(new VoxelReadRequest(session, new VoxelAddress(feetVoxel.X, startY + step, feetVoxel.Z)));
            if (!above.Present || above.MaterialSlot != WaterSlot) break;
            topY = startY + step;
        }

        long bottomY = startY;
        for (int step = 1; step <= MaxVoxelWaterColumnScan; step++)
        {
            VoxelReadout below = engine.Voxel.Read(new VoxelReadRequest(session, new VoxelAddress(feetVoxel.X, startY - step, feetVoxel.Z)));
            if (!below.Present || below.MaterialSlot != WaterSlot) break;
            bottomY = startY - step;
        }

        double voxelSurfaceWorld = topY + 1L;
        double voxelBedWorld = bottomY;
        LastCheck = new PlayerWaterCheck(
            feetVoxel,
            feetRead.Present,
            feetRead.MaterialSlot,
            eyesVoxel,
            feetWorldY < voxelSurfaceWorld,
            eyeWorldY < voxelSurfaceWorld,
            voxelSurfaceWorld);

        return new WaterFact
        {
            Present = true,
            Surface = (float)(voxelSurfaceWorld - originY),
            Bed = (float)(voxelBedWorld - originY),
            LeavesWater = leavesWater,
            Extent = PlayerConstants.WaterExtent,
            BelowBed = BelowBed,
        };
    }

    /// <summary>
    /// Evaluates a single water check through shared <see cref="InWater"/> (used by focused ocean/water checks).
    /// Returns true when the body is wading or swimming; <paramref name="movement"/> carries the Engine swimming
    /// request when swimming (default when wading or dry).
    /// </summary>
    internal bool TrySwim(
        SpatialSession session,
        PlayerWorldPosition world,
        Vector3 local,
        CharacterStance stance,
        out CharacterMovementRequest movement,
        WaterModel? waters = null,
        Func<double, double, double, WaterSample, (double Lift, double CurrentX, double CurrentZ, float OceanShare)>? waves = null,
        Func<Vector3, (float Surface, float Bed)?>? still = null)
    {
        WaterFact fact = Probe(session, world, local, stance, wasSwimming: false, leavesWater: false, waters, waves, still);
        float height = PlayerBody.Height(stance);
        Vector3 feetLocal = local - (Vector3.UnitY * (height * 0.5f));
        InWater checker = new(PlayerSwimming.Tuning);
        SwimPlan plan = checker.Prepare(fact, feetLocal, new BodySize(PlayerConstants.CapsuleRadius, height), 0f, (float)PlayerConstants.ControllerStepSeconds, default);
        movement = plan.Movement;
        return plan.Swimming || plan.Wading;
    }
}
