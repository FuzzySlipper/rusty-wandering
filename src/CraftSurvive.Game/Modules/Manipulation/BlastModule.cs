using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Manipulation;

/// <summary>
/// Owns Wandering's black-powder charges, thrown fuses, chain-ignitable kegs, and terrain craters backed by
/// Rusty Worlds' shared <see cref="Blasts"/> (<c>#13111</c>, <c>docs/casting.md</c>):
/// <list type="bullet">
/// <item>Evaluates area damage, 3-ray wall/shut-door cover (<c>WorldBarriers</c>), stagger, and directional
/// knockback through shared <see cref="Blasts"/> + <see cref="HitSteps{TOf}"/> BEFORE carving terrain craters.</item>
/// <item>Enforces Patch's "only intended deaths" rule: stray blasts spare protected townspeople and non-combat
/// wildlife while dealing full combat effects to hostile foes, cave ecology, and exposed players.</item>
/// <item>Preserves <c>#11289</c> Ancient masonry &amp; bedrock hardness via <see cref="BlastCharge.Plan"/>,
/// <c>#9729</c> build-piece remnants, and <c>#12436</c> black-powder smoke/flash cues.</item>
/// </list>
/// </summary>
internal sealed class BlastModule : IProductModule, ILiveBlastSink
{
    /// <summary>A charge's centre voxel, offset to the middle of the cell for where it is seen and heard.</summary>
    private const float CellCentre = 0.5f;

    private const int MaximumRadius = 16;

    /// <summary>Offset away from a solid face so cover rays start outside the surface rather than embedded in a voxel.</summary>
    private const float BlastSurfaceClearanceMetres = 0.16f;

    /// <summary>Extra combat blast reach beyond voxel crater radius (pressure &amp; shrapnel envelope).</summary>
    private const float BlastReachMarginMetres = 1.5f;

    private const float MinimumBlastReachMetres = 2.0f;

    /// <summary>Base concussive blast damage scaling by charge radius (before share falloff and blunt armour mitigation).</summary>
    private const float BaseBlastPower = 22f;
    private const float BlastPowerPerRadius = 14f;
    private const float BaseBlastPushMetres = 1.6f;
    private const float BlastPushPerRadiusMetres = 0.35f;
    private const float DefaultStaggersFromShare = 0.35f;
    private const float KegStaggersFromShare = 0.25f;

    /// <summary>Thrown black-powder charge physics and fuse tuning (named constants).</summary>
    internal const float DefaultFuseSeconds = 2.2f;
    internal const float ChainDelaySeconds = 0.16f;
    internal const float DefaultThrowSpeedMetresPerSecond = 11.5f;
    private const float ThrowLiftMetresPerSecond = 2.6f;
    private const float ThrowRangeMetres = 24f;
    private const float ThrowWindupSeconds = 0.14f;
    private const float ThrowRecoverySeconds = 0.25f;
    private const float ThrowStartHeightShare = 0.85f;
    private const float ChargePhysicalRadiusMetres = 0.14f;
    private const float ChargeBounceRestitution = 0.35f;
    private const float ChargeGravityMetresPerSecondSquared = 9.81f;
    private const int ThrownChargeRadius = 2;
    internal const int PlacedKegDefaultRadius = 2;
    private const float PlacedChargeHalfExtentMetres = 0.35f;
    private const float PlacedChargeHeightMetres = 0.75f;
    private const float PlaceAheadMetres = 2.0f;
    private const float MinimumShareForEffect = 0.01f;

    internal const string ThrownChargeName = "powder-charge";
    internal const string PowderKegName = "powder-keg";
    private const string RadiusChargePrefix = "powder-r";
    private const string DungeonChargePrefix = "dungeon-r";

    private static readonly WeaponDefinition BlastReactionWeapon = new(
        Id: "powder-blast",
        Name: "Black-Powder Blast",
        DamageType: DamageType.Blunt,
        Power: 0,
        AccuracyBonus: 0,
        ReachMetres: 4.5f,
        ArcHalfAngleDegrees: 180f,
        WindupSeconds: 0.1f,
        ActiveSeconds: 0.1f,
        RecoverySeconds: 0.2f,
        KnockbackMetres: 0f,
        MaxTargetsPerSwing: 16,
        HasMesh: false);

    private static readonly (int Dx, int Dy, int Dz)[] SurfaceNeighborOffsets =
    [
        (0, 1, 0),
        (1, 0, 0),
        (-1, 0, 0),
        (0, 0, 1),
        (0, 0, -1),
        (0, -1, 0),
    ];

    internal static readonly Charge ThrownPowderCharge = BuildCharge(
        ThrownChargeName,
        ThrownChargeRadius,
        DefaultFuseSeconds,
        DefaultStaggersFromShare);

    internal static readonly Charge PowderKegCharge = BuildCharge(
        PowderKegName,
        PlacedKegDefaultRadius,
        ChainDelaySeconds,
        KegStaggersFromShare);

    private sealed class PlacedCharge(ulong id, string place, Vector3 worldCentre, int radius, Charge charge)
    {
        internal ulong Id { get; } = id;
        internal string Place { get; } = place;
        internal Vector3 WorldCentre { get; } = worldCentre;
        internal int Radius { get; } = radius;
        internal Charge Charge { get; } = charge;
        internal bool Ignited { get; set; }

        internal Breakable ToBreakable() => new(
            Id,
            new Vector3(WorldCentre.X - PlacedChargeHalfExtentMetres, WorldCentre.Y, WorldCentre.Z - PlacedChargeHalfExtentMetres),
            new Vector3(WorldCentre.X + PlacedChargeHalfExtentMetres, WorldCentre.Y + PlacedChargeHeightMetres, WorldCentre.Z + PlacedChargeHalfExtentMetres));
    }

    private readonly TerrainWorld terrain;
    private readonly WorldFrame frame;
    private readonly BlockEntityIndex entities;
    private readonly Cues cues;
    private readonly List<PlacedCharge> placedCharges = [];
    private readonly List<BurstMet> lastMetSnapshot = [];

    private WanderingFighting? fighting;
    private GameActors? actors;
    private PlayerController? player;
    private IRosterBreakables? breakables;

    private BlastCharge? pending;
    private BlastCharge? activePlannedCharge;
    private bool suppressTerrainAndSmokeForNextBurst;
    private ulong nextPlacedOrdinal;

    private long fired;
    private long cleared;
    private long refused;
    private long swept;
    private long actorsHurt;
    private long actorsSpared;
    private long chainsTriggered;
    private double lastResolveMs;
    private string lastOutcome = "none";

    internal BlastModule(TerrainWorld terrain, WorldFrame frame, BlockEntityIndex entities, Cues cues)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(entities);
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.terrain = terrain;
        this.frame = frame;
        this.entities = entities;
    }

    /// <summary>Binds live shared <see cref="WanderingFighting"/> / <see cref="Blasts"/>, actors, and player (#13111).</summary>
    internal void BindFighting(
        WanderingFighting fighting,
        GameActors actors,
        PlayerController player,
        IRosterBreakables? breakables = null)
    {
        this.fighting = fighting ?? throw new ArgumentNullException(nameof(fighting));
        this.actors = actors ?? throw new ArgumentNullException(nameof(actors));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.breakables = breakables;
        this.fighting.LiveBlastsSink = this;
    }

    /// <summary>True while a fired charge waits for the next update.</summary>
    internal bool Pending => pending is not null;

    internal long Fired => fired;
    internal long ActorsHurt => actorsHurt;
    internal long ActorsSpared => actorsSpared;
    internal long ChainsTriggered => chainsTriggered;
    internal int PlacedCount => placedCharges.Count;
    internal int LitCount => fighting?.LiveBlasts is Blasts b ? b.Lit.Length : 0;
    internal IReadOnlyList<BurstMet> LastMet => lastMetSnapshot;

    /// <summary>True while the player is holding a burning black-powder charge in hand (#13111).</summary>
    internal bool HasLitChargeInHand
    {
        get
        {
            if (fighting?.LiveBlasts is not Blasts liveBlasts || actors is not { Started: true })
                return false;
            ActorId playerId = actors.Player;
            ReadOnlySpan<Lit> lit = liveBlasts.Lit;
            for (int i = 0; i < lit.Length; i++)
            {
                if (lit[i].Holder == playerId)
                    return true;
            }
            return false;
        }
    }

    public void Start()
    {
    }

    /// <summary>A fresh session: pending, placed, and burning charges are cleared.</summary>
    public void Restart()
    {
        pending = null;
        activePlannedCharge = null;
        suppressTerrainAndSmokeForNextBurst = false;
        placedCharges.Clear();
        lastMetSnapshot.Clear();
        if (fighting?.LiveBlasts is Blasts liveBlasts)
            liveBlasts.Restore([], ResolveCharge);
    }

    /// <summary>Clears placed and burning charges belonging to closing separate spaces (dungeons / debug rooms) while keeping overworld fuses intact (#13111).</summary>
    internal void ClearSeparateSpaceCharges()
    {
        placedCharges.RemoveAll(p => !string.Equals(p.Place, GameActors.Land, StringComparison.Ordinal));
        if (fighting?.LiveBlasts is Blasts liveBlasts && liveBlasts.Lit.Length > 0)
        {
            LitState[] kept = [.. liveBlasts.Save().Where(s => string.Equals(s.Place, GameActors.Land, StringComparison.Ordinal))];
            liveBlasts.Restore(kept, ResolveCharge);
        }
    }

    public void Dispose()
    {
        pending = null;
        activePlannedCharge = null;
        placedCharges.Clear();
    }

    /// <summary>Resolves the pending charge, if any. Called once per product update.</summary>
    public void Update(ProductStep time)
    {
        BlastCharge? charge = pending;
        pending = null;
        if (charge is null)
        {
            return;
        }

        if (fighting?.LiveBlasts is Blasts liveBlasts && actors is { Started: true })
        {
            activePlannedCharge = charge;
            try
            {
                (Vector3 burstAt, Vector3 off) = ResolveBurstOrigin(charge.Centre);
                Charge spec = ChargeForRadius(charge.Radius);
                liveBlasts.GoesOff(new Burst(spec, GameActors.Land, burstAt, actors.Player) { Off = off });
            }
            finally
            {
                activePlannedCharge = null;
            }
            return;
        }

        // Unbound standalone fallback (unit harnesses without WanderingFighting/Roster).
        ResolveStandaloneCrater(charge);
    }

    /// <summary>
    /// Fires a shared <see cref="RustyWorlds.Actors.Blasts"/> detonation in a separate space (dungeon or debug room)
    /// BEFORE rock/density carving so intact walls shield actors behind cover (#13111).
    /// </summary>
    internal void DetonateSeparateSpace(string place, Vector3 worldCentre, Vector3 surfaceNormal, float radiusMetres, ActorId? by = null)
    {
        if (fighting?.LiveBlasts is not Blasts liveBlasts || actors is not { Started: true })
            return;
        Vector3 off = surfaceNormal.LengthSquared() > 1e-6f ? Vector3.Normalize(surfaceNormal) : Vector3.UnitY;
        Vector3 origin = worldCentre + (off * BlastSurfaceClearanceMetres);
        Charge spec = ChargeForDungeonRadius(radiusMetres);

        suppressTerrainAndSmokeForNextBurst = true;
        try
        {
            liveBlasts.GoesOff(new Burst(spec, place, origin, by ?? actors.Player) { Off = off });
        }
        finally
        {
            suppressTerrainAndSmokeForNextBurst = false;
        }
    }

    /// <summary>
    /// Places a chain-ignitable black-powder charge at <paramref name="worldFeet"/> in the current space (or
    /// <paramref name="placeOverride"/>), exposed to blasts, melee strikes, and firearm ballistics (#13111).
    /// </summary>
    internal ulong PlaceCharge(Vector3 worldFeet, int radius = PlacedKegDefaultRadius, string? placeOverride = null)
    {
        int clamped = Math.Clamp(radius, 1, MaximumRadius);
        string place = placeOverride ?? CurrentPlace();
        ulong id = ProductIds.BlastChargeBreakableBase + (nextPlacedOrdinal++ % ProductIds.BlastChargeBreakableLimit);
        Charge charge = clamped == PlacedKegDefaultRadius
            ? PowderKegCharge
            : BuildCharge(string.Create(CultureInfo.InvariantCulture, $"{RadiusChargePrefix}{clamped}"), clamped, ChainDelaySeconds, KegStaggersFromShare);
        placedCharges.Add(new PlacedCharge(id, place, worldFeet, clamped, charge));
        return id;
    }

    /// <summary>Lights a black-powder charge in the player's hand via <see cref="Blasts.Lights(ActorId, Charge)"/> (#13111).</summary>
    internal bool LightChargeInHand()
    {
        if (fighting?.LiveBlasts is not Blasts liveBlasts || actors is not { Started: true })
            return false;
        return liveBlasts.Lights(actors.Player, ThrownPowderCharge);
    }

    /// <summary>
    /// Throws a lit (or freshly lit) black-powder charge along <paramref name="aimOverride"/> (or player aim)
    /// through live <see cref="Strikes"/> + <see cref="Blasts"/> (#13111).
    /// </summary>
    internal bool ThrowCharge(Vector3? aimOverride = null, float? speedMetresPerSecond = null)
    {
        if (fighting is null || player is null || player.Vitals.IsDown)
            return false;
        Vector3 aim = aimOverride ?? player.AimForward;
        float speed = speedMetresPerSecond ?? DefaultThrowSpeedMetresPerSecond;
        return fighting.BeginThrow(aim, speed);
    }

    /// <summary>Ignites a placed powder charge (from melee hit, musket shot, or command) on a short fuse (#13111).</summary>
    internal bool IgnitePlacedCharge(ulong breakableId, ActorId? by = null)
    {
        if (fighting?.LiveBlasts is not Blasts liveBlasts || actors is not { Started: true })
            return false;
        PlacedCharge? placed = FindPlaced(breakableId);
        if (placed is null || placed.Ignited)
            return false;
        placed.Ignited = true;
        chainsTriggered++;
        Lit lit = new(placed.Charge, placed.Place, placed.WorldCentre + new Vector3(0f, PlacedChargeHalfExtentMetres, 0f), by ?? actors.Player)
        {
            Fuse = ChainDelaySeconds,
            Thing = placed.ToBreakable(),
        };
        return liveBlasts.Lights(in lit);
    }

    /// <summary>Captures currently burning fuses/thrown charges via <see cref="Blasts.Save"/> (#13111).</summary>
    internal LitState[] SaveLitCharges() => fighting?.LiveBlasts?.Save() ?? [];

    /// <summary>Restores burning fuses/thrown charges via <see cref="Blasts.Restore"/> and returns any dropped unknown charge names (#13111, #13157).</summary>
    internal IReadOnlyList<string> RestoreLitCharges(IEnumerable<LitState> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return fighting?.LiveBlasts?.Restore(saved, ResolveCharge) ?? [];
    }

    /// <summary>
    /// Exposes active placed powder charges in the player's space to <c>#12145</c> swept firearm ballistics so
    /// shooting a powder keg ignites it and triggers chain detonations (#13111).
    /// </summary>
    internal void GatherPlacedChargeTargets(StrikeReach reach, List<StrikeTarget> into)
    {
        if (placedCharges.Count == 0 || actors is not { Started: true }) return;
        string place = CurrentPlace();
        for (int i = 0; i < placedCharges.Count; i++)
        {
            PlacedCharge placed = placedCharges[i];
            if (placed.Ignited || !string.Equals(placed.Place, place, StringComparison.Ordinal))
                continue;
            Vector3 size = new(PlacedChargeHalfExtentMetres * 2f, PlacedChargeHeightMetres, PlacedChargeHalfExtentMetres * 2f);
            StrikeBox box = new(placed.WorldCentre, 0f, size);
            Vector3 met = box.Met(reach.Eye, reach.Aim);
            ulong capturedId = placed.Id;
            into.Add(new StrikeTarget(placed, met, placed.WorldCentre.Y, _ =>
            {
                bool lit = IgnitePlacedCharge(capturedId, actors.Player);
                return new StrikeTaken(lit, false, lit ? "ignited powder charge!" : "powder charge already burning");
            })
            {
                Radius = PlacedChargeHalfExtentMetres,
                CanMiss = false,
                Bars = box,
            });
        }
    }

    /// <summary>
    /// Where a charge is seen and heard: the middle of its centre cell. The cell is global; the cue
    /// is a position, so it is placed in the session's local frame.
    /// </summary>
    internal Vector3 DustCentre(VoxelAddress cell) =>
        frame.ToLocal(cell.X + CellCentre, cell.Y + CellCentre, cell.Z + CellCentre);

    /// <summary>What the last request came to, for the player-facing UI.</summary>
    internal string LastOutcome => lastOutcome;

    /// <summary>A charge was admitted at this world point with this reach: built pieces within it fall (#9729).</summary>
    internal event Action<Vector3, float>? ChargeAdmitted;

    /// <summary>A charge detonated at this local point with this voxel radius: emits volumetric powder/indoor smoke (#12436).</summary>
    internal event Action<Vector3, float>? ChargeDetonated;

    internal string Fire(long x, long y, long z, long radius)
    {
        BlastCharge charge = BlastCharge.Plan(
            new VoxelAddress((int)x, (int)y, (int)z),
            (int)Math.Clamp(radius, 0, MaximumRadius),
            terrain.MaterialAt,
            terrain.HardnessAt);
        if (!charge.Admission.Applies)
        {
            refused++;
            lastOutcome = $"refused: {charge.Admission.Cells} cells is past the {BlastPolicy.MaximumCells}-cell maximum";
            return Readout();
        }

        pending = charge;
        fired++;
        ChargeAdmitted?.Invoke(new Vector3(x + CellCentre, y + CellCentre, z + CellCentre), charge.Radius + CellCentre);
        lastOutcome = $"fired: breaks {charge.Cleared.Count} of {charge.Admission.Cells} cells";
        return Readout();
    }

    /// <summary>Returns a player-facing refusal reason if lighting a charge in hand is currently disallowed, or null.</summary>
    internal string? WouldRefuseLightCharge()
    {
        if (fighting?.LiveBlasts is null || actors is not { Started: true } || player is null)
            return "blasts are not ready";
        if (player.Vitals.IsDown)
            return "cannot light a charge while down";
        if (HasLitChargeInHand)
            return "already holding a lit charge";
        return null;
    }

    /// <summary>Returns a player-facing refusal reason if throwing a charge is currently disallowed, or null.</summary>
    internal string? WouldRefuseThrowCharge()
    {
        if (fighting?.LiveBlasts is null || actors is not { Started: true } || player is null)
            return "blasts are not ready";
        if (player.Vitals.IsDown)
            return "cannot throw a charge while down";
        if (fighting.Busy)
            return "hands are busy";
        return null;
    }

    /// <summary>Returns a player-facing refusal reason if placing a powder keg is currently disallowed, or null.</summary>
    internal string? WouldRefusePlaceKeg()
    {
        if (fighting?.LiveBlasts is null || actors is not { Started: true } || player is null)
            return "blasts are not ready";
        if (player.Vitals.IsDown)
            return "cannot place a powder keg while down";
        return null;
    }

    /// <summary>
    /// Ordinary-play placement of a chain-ignitable powder keg: uses the aimed open terrain face in the overworld
    /// when within edit reach, or <see cref="PlaceAheadMetres"/> ahead of the player's feet in separate spaces / open air (#13111).
    /// </summary>
    internal bool TryPlaceChargeAhead(int radius, out string outcome)
    {
        if (WouldRefusePlaceKeg() is string why)
        {
            outcome = why;
            lastOutcome = $"refused: {why}";
            return false;
        }

        int clamped = Math.Clamp(radius > 0 ? radius : PlacedKegDefaultRadius, 1, MaximumRadius);
        Vector3 at;
        if (!player!.InSeparateSpace && player.Aim() is { Outcome: TerrainPickOutcome.Picked } aim)
        {
            at = new Vector3(aim.Adjacent.X + CellCentre, aim.Adjacent.Y, aim.Adjacent.Z + CellCentre);
        }
        else
        {
            Vector3 flat = new(player.AimForward.X, 0f, player.AimForward.Z);
            Vector3 dir = flat.LengthSquared() > 1e-6f ? Vector3.Normalize(flat) : -Vector3.UnitZ;
            at = player.WorldFeetPosition + (dir * PlaceAheadMetres);
        }

        ulong id = PlaceCharge(at, clamped);
        Vector3 cuePos = player.InSeparateSpace ? at : frame.ToLocal(at.X, at.Y, at.Z);
        cues.RaiseAt(Cue.Place, cuePos);
        outcome = string.Create(CultureInfo.InvariantCulture,
            $"placed powder keg id={id} at {at.X:F1},{at.Y:F1},{at.Z:F1} r={clamped}");
        lastOutcome = outcome;
        return true;
    }

    /// <summary>Ordinary-play hand-lighting of a black-powder charge (#13111).</summary>
    internal bool TryLightChargeInHand(out string outcome)
    {
        if (WouldRefuseLightCharge() is string why)
        {
            outcome = why;
            lastOutcome = $"refused: {why}";
            return false;
        }

        if (!LightChargeInHand())
        {
            outcome = "cannot light charge in hand";
            lastOutcome = $"refused: {outcome}";
            return false;
        }

        outcome = string.Create(CultureInfo.InvariantCulture,
            $"lit powder charge in hand (fuse={DefaultFuseSeconds:F1}s)");
        lastOutcome = outcome;
        return true;
    }

    /// <summary>Ordinary-play throw of a lit (or freshly lit) black-powder charge along player aim (#13111).</summary>
    internal bool TryThrowCharge(float? speedMetresPerSecond, out string outcome)
    {
        if (WouldRefuseThrowCharge() is string why)
        {
            outcome = why;
            lastOutcome = $"refused: {why}";
            return false;
        }

        float speed = speedMetresPerSecond ?? DefaultThrowSpeedMetresPerSecond;
        if (!ThrowCharge(null, speed))
        {
            outcome = "cannot throw charge right now";
            lastOutcome = $"refused: {outcome}";
            return false;
        }

        outcome = string.Create(CultureInfo.InvariantCulture,
            $"threw powder charge (speed={speed:F1}m/s)");
        lastOutcome = outcome;
        return true;
    }

    internal string PlaceFromCommand(long radius = PlacedKegDefaultRadius) =>
        TryPlaceChargeAhead((int)Math.Clamp(radius, 1, MaximumRadius), out string outcome)
            ? $"{outcome}; {Readout()}"
            : $"blast: {outcome}; {Readout()}";

    internal string LightFromCommand() =>
        TryLightChargeInHand(out string outcome)
            ? $"{outcome}; {Readout()}"
            : $"{outcome}; {Readout()}";

    internal string ThrowFromCommand(float speed = DefaultThrowSpeedMetresPerSecond) =>
        TryThrowCharge(speed, out string outcome)
            ? $"{outcome}; {Readout()}"
            : $"{outcome}; {Readout()}";

    internal string Readout() =>
        FormattableString.Invariant(
            $"blast fired={fired} pending={Pending} cleared={cleared} refused={refused} swept={swept} ")
        + FormattableString.Invariant(
            $"hurt={actorsHurt} spared={actorsSpared} chains={chainsTriggered} placed={placedCharges.Count} lit={LitCount} ")
        + FormattableString.Invariant(
            $"lastResolveMs={lastResolveMs:F2} last={lastOutcome} ")
        + (pending is BlastCharge charge ? FormattableString.Invariant($"cueAt={DustCentre(charge.Centre)} ") : string.Empty)
        + $"editTiming[{terrain.LastEditTiming}]";

    // --- ILiveBlastSink (backing WanderingFighting's RustyWorlds.Actors.Blasts, #13111) ---

    public Charge? ResolveCharge(string name)
    {
        if (string.Equals(name, ThrownChargeName, StringComparison.OrdinalIgnoreCase))
            return ThrownPowderCharge;
        if (string.Equals(name, PowderKegName, StringComparison.OrdinalIgnoreCase))
            return PowderKegCharge;
        if (name.StartsWith(RadiusChargePrefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name[RadiusChargePrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
            && r >= 1 && r <= MaximumRadius)
            return ChargeForRadius(r);
        if (name.StartsWith(DungeonChargePrefix, StringComparison.OrdinalIgnoreCase)
            && float.TryParse(name[DungeonChargePrefix.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out float dr)
            && float.IsFinite(dr) && dr >= 0.5f && dr <= MaximumRadius)
            return ChargeForDungeonRadius(dr);
        return null;
    }

    public IReadOnlyList<SavedPlacedCharge> SavePlacedCharges(out ulong nextOrdinal)
    {
        nextOrdinal = nextPlacedOrdinal;
        if (placedCharges.Count == 0) return [];
        List<SavedPlacedCharge> saved = new(placedCharges.Count);
        for (int i = 0; i < placedCharges.Count; i++)
        {
            PlacedCharge p = placedCharges[i];
            saved.Add(new SavedPlacedCharge(p.Id, p.Place, p.WorldCentre, p.Radius, p.Charge.Name, p.Ignited));
        }
        return saved;
    }

    public void RestorePlacedCharges(IReadOnlyList<SavedPlacedCharge> saved, ulong nextOrdinal)
    {
        ArgumentNullException.ThrowIfNull(saved);
        placedCharges.Clear();
        nextPlacedOrdinal = nextOrdinal;
        for (int i = 0; i < saved.Count; i++)
        {
            SavedPlacedCharge entry = saved[i];
            if (ResolveCharge(entry.ChargeName) is not Charge resolved) continue;
            int clamped = Math.Clamp(entry.Radius, 1, MaximumRadius);
            placedCharges.Add(new PlacedCharge(entry.Id, entry.Place, entry.WorldCentre, clamped, resolved)
            {
                Ignited = entry.Ignited,
            });
        }
    }

    public Attack? BuildThrowAttack(float speed, out string? refusal)
    {
        refusal = null;
        return new Attack(WanderingFighting.ThrowChargeDeed, ThrowRangeMetres, ThrowWindupSeconds, ThrowRecoverySeconds)
        {
            Throws = ThrownPowderCharge,
            Speed = MathF.Max(1f, speed),
            Lift = ThrowLiftMetresPerSecond,
            Starts = ThrowStartHeightShare,
        };
    }

    public bool OnThrowReleased(ActorId thrower, Attack attack)
    {
        cues.Raise(Cue.Swing);
        return true;
    }

    public bool ShouldSpare(in Burst blast, ActorId met)
    {
        if (actors is not { Started: true } || player is null) return true;
        if (!actors.Roster.TryGet(met, out Actor? actor)) return true;

        // Player is NOT spared: standing exposed near a blast hurts & pushes them (wall cover shields them).
        if (met == actors.Player)
            return false;

        // Patch's "only intended deaths" rule (#13111): stray blasts spare protected townspeople and non-combat wildlife.
        if (actor.TryGet(out Townsperson? _))
            return true;
        if (actor.TryGet(out RosterCombatTarget? target) && target.IsBystander)
            return true;
        if (actor.TryGet(out WildlifeMember? _) && !actor.TryGet(out Creature? _))
            return true;

        // Shut bowers are handled via Breakables rather than direct body damage.
        if (breakables is not null && breakables.IsShutBowerHolding(met, player.WorldFeetPosition))
            return true;

        // Hostile / cave ecology creatures take full blast combat effects when awake in the active space.
        if (actor.TryGet(out Creature? creature))
            return !creature.Awake || creature.Space != actors.PlayerSpace;

        return true;
    }

    public LiveBlastPlan PlanBlastBlow(in Burst blast, ActorId met, float share)
    {
        if (share < MinimumShareForEffect || actors is not { Started: true } || player is null)
            return new LiveBlastPlan(false, false, 0, share, blast.Of.Name, "out-of-reach", blast.By);
        if (!actors.Roster.TryGet(met, out Actor? actor))
            return new LiveBlastPlan(false, false, 0, share, blast.Of.Name, "absent", blast.By);

        float rawPower = PowerForCharge(blast.Of) * Math.Clamp(share, 0f, 1f);
        int rawDamage = Math.Max(1, (int)MathF.Round(rawPower, MidpointRounding.AwayFromZero));

        if (met == actors.Player)
        {
            if (player.Vitals.IsDown || !player.Vitals.MayBeHurt)
                return new LiveBlastPlan(false, true, 0, share, blast.Of.Name, "protected", blast.By);
            int playerDamage = ArmourRules.Reduce(rawDamage, DamageType.Blunt, new ArmourProfile(player.EquippedArmour));
            return new LiveBlastPlan(true, true, playerDamage, share, blast.Of.Name, string.Empty, blast.By);
        }

        if (!actor.TryGet(out RosterCombatTarget? target) || target.IsBystander)
            return new LiveBlastPlan(false, false, 0, share, blast.Of.Name, "spared", blast.By);

        int damage = ArmourRules.Reduce(rawDamage, DamageType.Blunt, target.Defence.Armour);
        target.BeforeHarm?.Invoke(blast.By ?? ActorId.Nobody);
        return new LiveBlastPlan(true, false, damage, share, blast.Of.Name, string.Empty, blast.By);
    }

    public void OnActorBlasted(ActorId met, in LiveBlastPlan plan, in Impact<BlowAt> impact)
    {
        if (actors is not { Started: true } || player is null) return;
        actorsHurt++;

        if (plan.IsPlayer)
        {
            Vector3 push = WanderingFighting.ComputePlayerKnockbackImpulse(
                impact.Moves,
                WanderingFighting.MaxBlastPlayerKnockbackSpeed);
            if (push.LengthSquared() > 1e-6f)
                player.ApplyCombatKnockback(push);
            cues.Raise(Cue.Strike);
            return;
        }

        if (!actors.Roster.TryGet(met, out Actor? actor) || !actor.TryGet(out RosterCombatTarget? target))
            return;

        int damage = Math.Max(1, (int)Math.Round(impact.Lost));
        Vector3 way = impact.Way.LengthSquared() > 1e-6f ? impact.Way : -Vector3.UnitZ;
        _ = target.AfterHarm(BlastReactionWeapon, way, damage, false, impact.Fells, impact.Does, impact.Moves);
    }

    public void CollectBreakables(string place, Vector3 near, float radius, List<Breakable> into)
    {
        if (placedCharges.Count == 0) return;
        float maxDistSq = (radius + PlacedChargeHalfExtentMetres + 1.0f) * (radius + PlacedChargeHalfExtentMetres + 1.0f);
        for (int i = 0; i < placedCharges.Count; i++)
        {
            PlacedCharge placed = placedCharges[i];
            if (!string.Equals(placed.Place, place, StringComparison.Ordinal))
                continue;
            if (Vector3.DistanceSquared(placed.WorldCentre, near) > maxDistSq)
                continue;
            into.Add(placed.ToBreakable());
        }
    }

    public bool TryStrikeBreakable(ActorId striker, Breakable thing)
    {
        (ulong thingId, _, _) = thing;
        PlacedCharge? placed = FindPlaced(thingId);
        if (placed is null) return false;
        IgnitePlacedCharge(placed.Id, striker);
        return true;
    }

    public SetsOff? OnBreakableReached(in Burst blast, in Breakable thing, float share)
    {
        if (share < MinimumShareForEffect) return null;
        (ulong thingId, _, _) = thing;
        PlacedCharge? placed = FindPlaced(thingId);
        if (placed is null || placed.Ignited) return null;
        placed.Ignited = true;
        chainsTriggered++;
        return new SetsOff(placed.Charge, ChainDelaySeconds);
    }

    public void OnBlastWentOff(in Burst blast, ReadOnlySpan<BurstMet> met)
    {
        // Copy met snapshot for inspection & count spared actors.
        lastMetSnapshot.Clear();
        int hurtThis = 0;
        int sparedThis = 0;
        for (int i = 0; i < met.Length; i++)
        {
            lastMetSnapshot.Add(met[i]);
            if (met[i].Who.HasValue)
            {
                if (met[i].Spared)
                {
                    sparedThis++;
                    actorsSpared++;
                }
                else if (met[i].Lost > 0d)
                {
                    hurtThis++;
                }
            }
        }

        // Remove the exploded keg/charge so subsequent chain blasts never re-ignite it (docs/fighting-in-code.md).
        int? explodedRadius = null;
        if (blast.Thing is Breakable blownThing)
        {
            (ulong blownId, _, _) = blownThing;
            for (int i = placedCharges.Count - 1; i >= 0; i--)
            {
                if (placedCharges[i].Id == blownId)
                {
                    explodedRadius = placedCharges[i].Radius;
                    placedCharges.RemoveAt(i);
                    break;
                }
            }
        }

        if (suppressTerrainAndSmokeForNextBurst)
        {
            lastOutcome = string.Create(CultureInfo.InvariantCulture,
                $"separate-space blast hurt={hurtThis} spared={sparedThis}");
            return;
        }

        int radius = activePlannedCharge?.Radius ?? explodedRadius ?? RadiusForCharge(blast.Of);
        if (!string.Equals(blast.Place, GameActors.Land, StringComparison.Ordinal))
        {
            // Separate space (e.g. debug room): raise cue in session coords; never edit overworld terrain!
            cues.RaiseAt(Cue.Blast, blast.At);
            fired++;
            lastOutcome = string.Create(CultureInfo.InvariantCulture,
                $"blast in {blast.Place}: hurt={hurtThis} spared={sparedThis}");
            return;
        }

        BlastCharge crater = activePlannedCharge ?? BlastCharge.Plan(
            new VoxelAddress((long)Math.Floor(blast.At.X), (long)Math.Floor(blast.At.Y), (long)Math.Floor(blast.At.Z)),
            Math.Clamp(radius, 1, MaximumRadius),
            terrain.MaterialAt,
            terrain.HardnessAt);

        if (activePlannedCharge is null)
        {
            fired++;
            ChargeAdmitted?.Invoke(blast.At, crater.Radius + CellCentre);
        }

        ResolveStandaloneCrater(crater, hurtThis, sparedThis);
    }

    // --- Helpers ---

    private void ResolveStandaloneCrater(BlastCharge charge, int hurtThis = 0, int sparedThis = 0)
    {
        Vector3 localCentre = DustCentre(charge.Centre);
        cues.RaiseAt(Cue.Blast, localCentre, BlastDust.ChargeIdentity(charge.Centre));
        ChargeDetonated?.Invoke(localCentre, charge.Radius);
        long started = Stopwatch.GetTimestamp();

        int entitiesBefore = entities.Count;
        TerrainWorldEditResult result = charge.Cleared.Count == 0
            ? TerrainWorldEditResult.CastMiss
            : terrain.TryEditCells(charge.Cleared, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial, null, TerrainEditStrength.Blast);
        lastResolveMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (charge.Cleared.Count == 0)
        {
            lastOutcome = string.Create(CultureInfo.InvariantCulture,
                $"reached {charge.Admission.Cells} cells and broke none (hurt={hurtThis} spared={sparedThis})");
            return;
        }

        if (result is not (TerrainWorldEditApplied or TerrainWorldEditNoChanges))
        {
            lastOutcome = $"refused by the edit route: {TerrainWorldEditResult.Format(result)}";
            return;
        }

        cleared += charge.Cleared.Count;
        swept += entitiesBefore - entities.Count;
        lastOutcome = string.Create(CultureInfo.InvariantCulture,
            $"cleared {charge.Cleared.Count} of {charge.Admission.Cells} cells (hurt={hurtThis} spared={sparedThis})");
    }

    private (Vector3 Origin, Vector3 Off) ResolveBurstOrigin(VoxelAddress centre)
    {
        Vector3 mid = new(centre.X + CellCentre, centre.Y + CellCentre, centre.Z + CellCentre);
        if (!IsSolidTerrainCell(centre))
            return (mid, Vector3.UnitY);

        // Aimed at a solid voxel (e.g. ground or wall face): place the ray origin just outside the clearest open face
        // so Blasts' 3 cover rays are never born trapped inside the target voxel.
        Vector3 eye = player?.WorldEyePosition ?? (mid + Vector3.UnitY);
        (int Dx, int Dy, int Dz)? best = null;
        float bestDistSq = float.PositiveInfinity;
        for (int i = 0; i < SurfaceNeighborOffsets.Length; i++)
        {
            (int dx, int dy, int dz) = SurfaceNeighborOffsets[i];
            VoxelAddress neighbor = new(centre.X + dx, centre.Y + dy, centre.Z + dz);
            if (IsSolidTerrainCell(neighbor)) continue;
            // Prefer top face directly above solid ground if clear.
            if (dy == 1)
            {
                return (new Vector3(centre.X + CellCentre, centre.Y + 1f + BlastSurfaceClearanceMetres, centre.Z + CellCentre), Vector3.UnitY);
            }
            Vector3 facePoint = mid + (new Vector3(dx, dy, dz) * (CellCentre + BlastSurfaceClearanceMetres));
            float distSq = Vector3.DistanceSquared(facePoint, eye);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = (dx, dy, dz);
            }
        }

        if (best is (int bx, int by, int bz))
        {
            Vector3 normal = new(bx, by, bz);
            return (mid + (normal * (CellCentre + BlastSurfaceClearanceMetres)), normal);
        }

        return (mid + new Vector3(0f, CellCentre + BlastSurfaceClearanceMetres, 0f), Vector3.UnitY);
    }

    private bool IsSolidTerrainCell(VoxelAddress cell) =>
        BlockRegistry.TryGetBySlot(terrain.MaterialAt(cell), out BlockDefinition block) && block.Solid;

    private string CurrentPlace() =>
        actors is not null && actors.PlayerSpace is CreatureSpace space
            ? actors.PlaceOf(space)
            : GameActors.Land;

    private PlacedCharge? FindPlaced(ulong id)
    {
        for (int i = 0; i < placedCharges.Count; i++)
        {
            if (placedCharges[i].Id == id) return placedCharges[i];
        }
        return null;
    }

    internal static Charge ChargeForRadius(int radius)
    {
        int clamped = Math.Clamp(radius, 1, MaximumRadius);
        return BuildCharge(
            string.Create(CultureInfo.InvariantCulture, $"{RadiusChargePrefix}{clamped}"),
            clamped,
            DefaultFuseSeconds,
            DefaultStaggersFromShare);
    }

    private static Charge ChargeForDungeonRadius(float radiusMetres)
    {
        float clamped = Math.Clamp(radiusMetres, 0.5f, MaximumRadius);
        float reach = MathF.Max(MinimumBlastReachMetres, clamped + BlastReachMarginMetres);
        float push = BaseBlastPushMetres + (BlastPushPerRadiusMetres * clamped);
        return new Charge(new Attack(
            string.Create(CultureInfo.InvariantCulture, $"{DungeonChargePrefix}{clamped:0.#}"),
            reach,
            0f,
            0f)
        {
            Push = push,
            Heavy = true,
        })
        {
            StaggersFrom = DefaultStaggersFromShare,
            Fuse = DefaultFuseSeconds,
            Radius = ChargePhysicalRadiusMetres,
            Bounces = ChargeBounceRestitution,
            Falls = ChargeGravityMetresPerSecondSquared,
        };
    }

    private static Charge BuildCharge(string name, int radius, float fuseSeconds, float staggersFrom)
    {
        float reach = MathF.Max(MinimumBlastReachMetres, radius + BlastReachMarginMetres);
        float push = BaseBlastPushMetres + (BlastPushPerRadiusMetres * radius);
        return new Charge(new Attack(name, reach, 0f, 0f)
        {
            Push = push,
            Heavy = true,
        })
        {
            StaggersFrom = staggersFrom,
            Fuse = fuseSeconds,
            Radius = ChargePhysicalRadiusMetres,
            Bounces = ChargeBounceRestitution,
            Falls = ChargeGravityMetresPerSecondSquared,
        };
    }

    private static int RadiusForCharge(Charge charge)
    {
        if (string.Equals(charge.Name, ThrownChargeName, StringComparison.OrdinalIgnoreCase))
            return ThrownChargeRadius;
        if (string.Equals(charge.Name, PowderKegName, StringComparison.OrdinalIgnoreCase))
            return PlacedKegDefaultRadius;
        if (charge.Name.StartsWith(RadiusChargePrefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(charge.Name[RadiusChargePrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r))
            return Math.Clamp(r, 1, MaximumRadius);
        return Math.Clamp((int)MathF.Round(charge.With.Reach - BlastReachMarginMetres), 1, MaximumRadius);
    }

    private static float PowerForCharge(Charge charge)
    {
        float effectiveRadius = MathF.Max(1f, charge.With.Reach - BlastReachMarginMetres);
        return BaseBlastPower + (BlastPowerPerRadius * effectiveRadius);
    }
}
