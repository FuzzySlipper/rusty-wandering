using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// An artificial debug room exposed as a <see cref="CreatureSpace"/> (#10173): its own finite
/// <see cref="SpatialSession"/> where real wildlife/fog foes route, perceive, collide, and fight
/// using the exact same <see cref="CreatureModule"/> rules as caves and dungeons. Marked <see cref="Gone"/>
/// on disposal so leaving or resetting a room cleanly releases all its creatures and navigation grids.
/// </summary>
internal sealed class DebugRoomCreatureSpace : CreatureSpace
{
    private const float AboveTopMetres = 1f;
    private const double SearchBelowMetres = 16d;

    private readonly IEngineContext engine;
    private readonly SpatialSession session;
    private readonly string roomId;
    private readonly double bottom;
    private readonly double top;
    private readonly Func<bool> live;
    private bool gone;

    internal DebugRoomCreatureSpace(
        IEngineContext engine,
        SpatialSession session,
        string roomId,
        int originY,
        int sizeY,
        Func<bool> live)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.roomId = roomId ?? throw new ArgumentNullException(nameof(roomId));
        this.live = live ?? throw new ArgumentNullException(nameof(live));
        bottom = originY;
        top = originY + sizeY;
    }

    internal override string Name => $"debug-room:{roomId}";

    internal override SpatialSession Session => session;

    public override bool Live => !gone && live();

    internal override bool Gone => gone;

    /// <summary>Marks this room space gone so <see cref="CreatureModule"/> releases its creatures.</summary>
    internal void Let() => gone = true;

    internal override Vector3 ToLocal(Vector3 world) => world;

    internal override Vector3 ToWorld(Vector3 local) => local;

    public override bool IsResident(Vector3 world) => !gone;

    internal override float GroundAt(double x, double z)
    {
        double from = top + AboveTopMetres;
        return Cast(x, z, from, from - bottom) ?? (float)bottom;
    }

    public override float? FloorBelow(double x, double z, double feet, double climb) =>
        Cast(x, z, feet + climb, climb + SearchBelowMetres);

    public override bool UnderRock(Vector3 feet) => true;

    internal override object CollisionRevision => session;

    internal override double MaximumHeightDifference => top - bottom;

    private float? Cast(double x, double z, double from, double length)
    {
        if (gone) return null;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            session,
            new Vector3((float)x, (float)from, (float)z),
            -Vector3.UnitY,
            (float)length,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        return hit.Present ? (float)(from - hit.Distance) : null;
    }
}
