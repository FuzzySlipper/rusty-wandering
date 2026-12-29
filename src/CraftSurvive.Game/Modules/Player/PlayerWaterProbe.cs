using System.Numerics;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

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
/// Decides whether the player is in water and, when they are, composes the swim movement around
/// them. The product owns the volume and the decision; the Engine owns the solver, and measures
/// immersion and a submerged head against the volume's top. In the overworld the water owner says
/// where water stands, at its real surface (#9877); a separate space (a dungeon, a study) still reads
/// water cells, as its own content may hold them.
/// </summary>
internal sealed class PlayerWaterProbe(IEngineContext engine)
{
    private static readonly ushort WaterSlot = (ushort)Content.BlockId.Water;

    /// <summary>The swim volume reaches this far below the bed, so a body standing on it is wholly inside.</summary>
    private const float BelowBed = 2f;

    /// <summary>Feet this close under a frozen surface are on the ice, not in the water below it.</summary>
    private const double IceThickness = 0.3;

    /// <summary>How far under a water's bed the feet are before the body is under the ground there, not in the water.</summary>
    private const double UnderBedMetres = 2d;

    /// <summary>Fraction of eye height above feet used to sample ocean orbital wave velocity for swimmers (#12715).</summary>
    private const double ChestHeightShare = 0.65d;

    internal PlayerWaterCheck LastCheck { get; private set; }

    /// <summary>The water owner's sample at the player's column as last read, or null where water cells were read instead.</summary>
    internal WaterSample? LastSample { get; private set; }

    /// <summary>Blended horizontal current (river flow + ocean orbital velocity) from the last swim check (#12715).</summary>
    internal Vector2 LastCurrent { get; private set; }

    /// <summary>Engine ocean share (0..1) from the last swim check; 0 on inland water, ice, or when <c>engine.Ocean</c> is inactive (#12715).</summary>
    internal float LastOceanShare { get; private set; }

    /// <param name="waters">The overworld's water owner; null in a separate space, which reads water cells.</param>
    /// <param name="waves">Blended Engine ocean lift, horizontal current, and share at a world point (#9902, #12715): a swimmer floats and drifts on them.</param>
    /// <param name="still">A separate space's still water (a cave's lakes and pools, #10094): for a place in the session, the
    /// water's surface and bed there, or null where there is none.</param>
    internal bool TrySwim(SpatialSession session, PlayerWorldPosition world, Vector3 local, CharacterStance stance,
        out CharacterMovementRequest movement, WaterModel? waters = null,
        Func<double, double, double, WaterSample, (double Lift, double CurrentX, double CurrentZ, float OceanShare)>? waves = null,
        Func<Vector3, (float Surface, float Bed)?>? still = null)
    {
        movement = default;
        LastCurrent = Vector2.Zero;
        LastOceanShare = 0f;
        double feetY = world.WorldY - PlayerBody.EyeOffset(stance);
        VoxelAddress feet = new((long)Math.Floor(world.WorldX), (long)Math.Floor(feetY), (long)Math.Floor(world.WorldZ));
        VoxelAddress eyes = new((long)Math.Floor(world.WorldX), (long)Math.Floor(world.WorldY), (long)Math.Floor(world.WorldZ));
        if (still is not null)
        {
            LastSample = null;
            float feetLocal = local.Y - PlayerBody.EyeOffset(stance);
            if (still(new Vector3(local.X, feetLocal, local.Z)) is (float surface, float bed))
            {
                bool feetWet = feetLocal < surface, eyesWet = local.Y < surface;
                LastCheck = new PlayerWaterCheck(feet, false, 0, eyes, feetWet, eyesWet, surface);
                if (LastCheck.InWater)
                {
                    movement = PlayerBody.Swim(new Vector3(local.X, bed - BelowBed, local.Z), new Vector3(local.X, surface, local.Z));
                    return true;
                }
            }
        }

        if (waters is not null)
        {
            WaterSample sample = waters.Sample(world.WorldX, world.WorldZ);
            LastSample = sample;
            // On ice (#9878) the player stands on the ice's collision; only one already under it swims.
            bool onIce = sample.Ice && feetY >= sample.Top - IceThickness;
            // A body well under the water's bed is under the ground there - in a cave under a river or a lake (#10889) - not in it.
            bool underBed = feetY < sample.Top - sample.Depth - UnderBedMetres;
            // Whether the player is in the water at all is judged at the calm rest level (#12715, docs/land.md),
            // so a passing wave trough never jitters wading/swimming transitions.
            bool feetIn = sample.Wet && !onIce && !underBed && feetY < sample.Top;
            bool eyesIn = sample.Wet && !onIce && !underBed && world.WorldY < sample.Top;
            LastCheck = new PlayerWaterCheck(feet, false, 0, eyes, feetIn, eyesIn, sample.Top, sample.Body);
            if (!LastCheck.InWater) return false;

            // The swim volume's top and horizontal carry ride the Engine's ocean waves at chest height (#12715),
            // blended smoothly at river mouths and falling back to rest level on lakes, rivers, ice, or calm sea.
            double chestY = feetY + (PlayerBody.EyeOffset(stance) * ChestHeightShare);
            (double lift, double currentX, double currentZ, float oceanShare) = waves is not null
                ? waves(world.WorldX, chestY, world.WorldZ, sample)
                : (0d, sample.CurrentX, sample.CurrentZ, 0f);
            LastCurrent = new Vector2((float)currentX, (float)currentZ);
            LastOceanShare = oceanShare;
            double surfaceY = sample.Top + lift;
            if (world.WorldY < surfaceY)
            {
                LastCheck = LastCheck with { EyesWater = true, Surface = surfaceY };
            }

            float top = local.Y + (float)(surfaceY - world.WorldY);
            float bottom = top - (float)sample.Depth - BelowBed;
            movement = PlayerBody.Swim(new Vector3(local.X, bottom, local.Z), new Vector3(local.X, top, local.Z));
            return true;
        }

        LastSample = null;
        VoxelReadout feetRead = engine.Voxel.Read(new VoxelReadRequest(session, feet));
        bool feetWater = feetRead.Present && feetRead.MaterialSlot == WaterSlot;
        bool eyesWater = false;
        if (!feetWater)
        {
            VoxelReadout eyesRead = engine.Voxel.Read(new VoxelReadRequest(session, eyes));
            eyesWater = eyesRead.Present && eyesRead.MaterialSlot == WaterSlot;
        }

        LastCheck = new PlayerWaterCheck(feet, feetRead.Present, feetRead.MaterialSlot, eyes, feetWater, eyesWater);
        if (!LastCheck.InWater)
        {
            return false;
        }

        float cellFloor = MathF.Floor(local.Y);
        movement = PlayerBody.Swim(new Vector3(local.X, cellFloor, local.Z), new Vector3(local.X, cellFloor + PlayerConstants.WaterHeight, local.Z));
        return true;
    }
}
