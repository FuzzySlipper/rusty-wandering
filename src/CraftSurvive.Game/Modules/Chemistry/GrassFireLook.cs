using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>
/// Renders <c>engine.Fire</c> in Wandering's overworld (#12405):
/// <list type="bullet">
/// <item>flames, sparks, coals, smoke plumes, steam and flickering firelight via the Engine's GPU-driven
/// <see cref="FirePresentation"/> (in open-world mode, staying affordable across wide fronts);</item>
/// <item>projected decals on burning ground (glowing embers), cooling char (released once <see cref="BurnScars"/>
/// writes <see cref="BlockId.BurntGround"/>), and charred timber walls (<see cref="FireEvent.Charred"/>).</item>
/// </list>
/// Everything stands in <see cref="WorldFrame"/>'s local frame and snaps cleanly across origin rebases (#12604).
/// </summary>
internal sealed class GrassFireLook : IDisposable
{
    // The decal atlas (textures/decals/atlas.png): 256 x 256; fire's 32 x 32 tiles from y 128.
    private const float AtlasTexels = 256f, Tile = 32f;
    private const int BurningTiles = 4, CharTiles = 4, CoolingTiles = 8;
    private const float BurningRow = 128f, CharColumn = 128f, CoolingRow = 160f;

    /// <summary>Projected decal box (metres): wider than a 1 m voxel so ragged rims overlap across dual-contouring slopes.</summary>
    private const float DecalLeast = 1.6f, DecalMost = 2f, DecalDepth = 2.2f, DecalJitter = 0.25f;

    /// <summary>Decal pool split: burning cells first, then cooling/cold char and charred timber.</summary>
    private const int MostBurningDecals = 768;
    private const int MostBurntDecals = ProductIds.ChemistryFireDecals - MostBurningDecals;

    /// <summary>A burnt ground cell shows cooling coals for this long before turning cold or yielding to the scar block.</summary>
    private const double CoolingSeconds = 25;
    private const double CoolingRefreshSeconds = 1;

    private static readonly Vector3 BurningGlow = new(1.4f, 0.65f, 0.18f), CoolingGlow = new(0.85f, 0.36f, 0.08f);
    private const float BurningGlowLeast = 0.6f;
    private const float ToneReach = 0.3f;

    // FirePresentation tuning for Wandering's 1 m open-world voxels.
    private const int FireLamps = 8;
    private const int FireShadowedLamps = 2;
    private const float FireLampReach = 12f;
    private const float FireHeight = 1.15f;
    private const int PresentationSeed = 1;

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly Action<bool> fogVolumes;
    private readonly Func<VoxelAddress, bool> scarred;

    private readonly Dictionary<VoxelAddress, int> burningDecals = [];
    private readonly Stack<int> freeBurning = new(Enumerable.Range(0, MostBurningDecals).Reverse());
    private readonly (VoxelAddress Cell, double At, bool Cold, bool TimberChar)?[] burnt = new (VoxelAddress, double, bool, bool)?[MostBurntDecals];
    private readonly Dictionary<VoxelAddress, int> groundBurntSlots = [];
    private readonly Dictionary<VoxelAddress, int> timberCharSlots = [];
    private readonly Queue<(int Slot, double At)> cooling = [];
    private readonly Stack<int> freeBurnt = new(Enumerable.Range(0, MostBurntDecals).Reverse());

    private Fire? boundFire;
    private SpatialSession? boundSession;
    private FirePresentation? presentation;
    private (long X, long Y, long Z) placedOrigin;
    private double seconds, sinceCooled;
    private int rebaseCount;
    private bool hidden;

    internal GrassFireLook(IEngineContext engine, WorldFrame frame, Action<bool> fogVolumes, Func<VoxelAddress, bool> scarred)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.fogVolumes = fogVolumes ?? throw new ArgumentNullException(nameof(fogVolumes));
        this.scarred = scarred ?? throw new ArgumentNullException(nameof(scarred));
        placedOrigin = frame.Origin;
        this.frame.Rebased += OnRebased;
    }

    internal int BurningDecals => burningDecals.Count;

    internal int BurntDecals => burnt.Count(entry => entry is not null);

    internal int CharredTimberDecals => timberCharSlots.Count;

    internal int RebaseCount => rebaseCount;

    internal string Readout() =>
        string.Create(CultureInfo.InvariantCulture,
            $"look burning={BurningDecals} burnt={BurntDecals} charredTimber={CharredTimberDecals} cooling={cooling.Count} presentation={(presentation is not null ? "gpu" : "off")} rebases={rebaseCount}");

    /// <summary>Binds GPU <see cref="FirePresentation"/> to the active <c>engine.Fire</c> and walking session.</summary>
    internal void Bind(Fire fire, SpatialSession session)
    {
        if (ReferenceEquals(boundFire, fire) && ReferenceEquals(boundSession, session) && presentation is not null && !hidden)
        {
            return;
        }

        boundFire = fire;
        boundSession = session;
        hidden = false;
        fogVolumes(false);
        RecreatePresentation();
    }

    /// <summary>Applies <c>engine.Fire</c> change events to ground/timber decals and GPU smouldering coals.</summary>
    internal void Observe(ReadOnlyMemory<FireChange> changes, Vector3 near)
    {
        if (hidden || changes.IsEmpty)
        {
            return;
        }

        RebaseIfOriginMoved();
        foreach (FireChange change in changes.Span)
        {
            if (change.Body.Value != 0 || change.Panel.Place != 0)
            {
                continue;
            }

            VoxelAddress cell = new(change.Address.X, change.Address.Y, change.Address.Z);
            switch (change.Event)
            {
                case FireEvent.Caught:
                    AddBurningDecal(cell, near);
                    break;
                case FireEvent.Out:
                    RemoveBurningDecal(cell);
                    break;
                case FireEvent.Charred:
                    if (change.MaterialSlot == WorldFireMatters.CharredTimberSlot)
                    {
                        AddCharredTimberDecal(cell, near);
                    }
                    break;
                case FireEvent.Burnt:
                    RemoveBurningDecal(cell);
                    RemoveCharredTimberDecal(cell);
                    if (change.Solid && change.MaterialSlot == (uint)BlockId.BurntGround)
                    {
                        presentation?.Smoulder(change.Position);
                        AddBurntGroundDecal(cell, near);
                    }
                    break;
                case FireEvent.Bared:
                    RemoveBurningDecal(cell);
                    presentation?.Smoulder(change.Position);
                    AddBurntGroundDecal(cell, near);
                    break;
                case FireEvent.Broke:
                    RemoveBurningDecal(cell);
                    RemoveCharredTimberDecal(cell);
                    break;
            }
        }
    }

    /// <summary>Advances GPU <see cref="FirePresentation"/> and ground coal cooling; called every product update.</summary>
    internal void Tick(double elapsed)
    {
        seconds += elapsed;
        if (hidden)
        {
            return;
        }

        RebaseIfOriginMoved();
        if (elapsed > 0d)
        {
            presentation?.Update((float)elapsed);
        }

        while (cooling.TryPeek(out (int Slot, double At) queued))
        {
            if (burnt[queued.Slot] is not { Cold: false, TimberChar: false } entry || entry.At != queued.At)
            {
                cooling.Dequeue();
                continue;
            }

            if (seconds - entry.At < CoolingSeconds)
            {
                break;
            }

            cooling.Dequeue();
            if (scarred(entry.Cell))
            {
                ReleaseGroundBurntSlot(queued.Slot, entry.Cell);
                continue;
            }

            burnt[queued.Slot] = entry with { Cold = true };
            Place(BurntId(queued.Slot), entry.Cell, CharRegion(entry.Cell), Vector3.Zero);
        }

        sinceCooled += elapsed;
        if (sinceCooled >= CoolingRefreshSeconds)
        {
            sinceCooled = 0;
            Cool();
        }
    }

    /// <summary>
    /// Releases any lingering cooling or cold char ground decals on cells that <see cref="BurnScars"/> has advanced
    /// to sprouting or healed ground (#10400), preventing dark char decals from sitting over sprouting or meadow turf.
    /// </summary>
    internal void ClearBurntGroundDecals(IEnumerable<VoxelAddress> cells)
    {
        foreach (VoxelAddress cell in cells)
        {
            if (groundBurntSlots.TryGetValue(cell, out int slot))
            {
                ReleaseGroundBurntSlot(slot, cell);
            }
        }
    }

    /// <summary>Takes all fire visuals out of the scene (separate space / dungeon / restart).</summary>
    internal void Hide()
    {
        hidden = true;
        presentation?.Dispose();
        presentation = null;
        fogVolumes(false);

        foreach (int slot in burningDecals.Values)
        {
            Remove(BurningId(slot));
            freeBurning.Push(slot);
        }

        burningDecals.Clear();
        groundBurntSlots.Clear();
        timberCharSlots.Clear();
        for (int slot = 0; slot < burnt.Length; slot++)
        {
            if (burnt[slot] is not null)
            {
                Remove(BurntId(slot));
                burnt[slot] = null;
            }
        }

        freeBurnt.Clear();
        foreach (int slot in Enumerable.Range(0, MostBurntDecals).Reverse())
        {
            freeBurnt.Push(slot);
        }

        cooling.Clear();
    }

    public void Dispose()
    {
        frame.Rebased -= OnRebased;
        Hide();
        boundFire = null;
        boundSession = null;
    }

    private void OnRebased(Vector3 _)
    {
        rebaseCount++;
        placedOrigin = frame.Origin;
        if (hidden)
        {
            return;
        }

        ReplaceDecals();
        // Recreate FirePresentation so lamps and particle place lists snap immediately to the new local origin (#12604);
        // living particles already in flight are shifted by CraftSurviveProduct.ShiftParticles.
        if (boundFire is not null && boundSession is not null)
        {
            RecreatePresentation();
        }
    }

    private void RebaseIfOriginMoved()
    {
        if (frame.Origin != placedOrigin)
        {
            OnRebased(Vector3.Zero);
        }
    }

    private void RecreatePresentation()
    {
        presentation?.Dispose();
        presentation = null;
        if (boundFire is null || boundSession is null || hidden)
        {
            return;
        }

        FireLook look = new()
        {
            Open = true,
            FirstId = ProductIds.EngineFirePresentationBase,
            Lamps = FireLamps,
            ShadowedLamps = FireShadowedLamps,
            LampReach = FireLampReach,
            Height = FireHeight,
            Session = boundSession,
            VoxelSize = (float)TerrainConstants.VoxelSize,
        };
        presentation = new FirePresentation(engine, boundFire, look, PresentationSeed);
    }

    private void AddBurningDecal(VoxelAddress cell, Vector3 near)
    {
        if (burningDecals.ContainsKey(cell))
        {
            return;
        }

        int slot;
        if (!freeBurning.TryPop(out slot))
        {
            VoxelAddress farthest = default;
            float most = -1f;
            foreach (VoxelAddress existing in burningDecals.Keys)
            {
                float d = Vector3.DistanceSquared(Centre(existing), near);
                if (d > most)
                {
                    most = d;
                    farthest = existing;
                }
            }

            if (most <= Vector3.DistanceSquared(Centre(cell), near))
            {
                return;
            }

            slot = burningDecals[farthest];
            burningDecals.Remove(farthest);
        }

        burningDecals[cell] = slot;
        Place(BurningId(slot), cell, BurningRegion(cell), Burning(cell));
    }

    private void RemoveBurningDecal(VoxelAddress cell)
    {
        if (burningDecals.Remove(cell, out int slot))
        {
            Remove(BurningId(slot));
            freeBurning.Push(slot);
        }
    }

    private void AddBurntGroundDecal(VoxelAddress cell, Vector3 near)
    {
        if (groundBurntSlots.TryGetValue(cell, out int existing))
        {
            burnt[existing] = (cell, seconds, Cold: false, TimberChar: false);
            cooling.Enqueue((existing, seconds));
            Place(BurntId(existing), cell, CoolingRegion(cell), CoolingGlow);
            return;
        }

        if (!TryTakeBurntSlot(cell, near, out int slot))
        {
            return;
        }

        groundBurntSlots[cell] = slot;
        burnt[slot] = (cell, seconds, Cold: false, TimberChar: false);
        cooling.Enqueue((slot, seconds));
        Place(BurntId(slot), cell, CoolingRegion(cell), CoolingGlow);
    }

    private void ReleaseGroundBurntSlot(int slot, VoxelAddress cell)
    {
        groundBurntSlots.Remove(cell);
        Remove(BurntId(slot));
        burnt[slot] = null;
        freeBurnt.Push(slot);
    }

    private void AddCharredTimberDecal(VoxelAddress cell, Vector3 near)
    {
        if (timberCharSlots.ContainsKey(cell) || !TryTakeBurntSlot(cell, near, out int slot))
        {
            return;
        }

        timberCharSlots[cell] = slot;
        burnt[slot] = (cell, seconds, Cold: true, TimberChar: true);
        Place(BurntId(slot), cell, CharRegion(cell), Vector3.Zero);
    }

    private void RemoveCharredTimberDecal(VoxelAddress cell)
    {
        if (timberCharSlots.Remove(cell, out int slot))
        {
            Remove(BurntId(slot));
            burnt[slot] = null;
            freeBurnt.Push(slot);
        }
    }

    private bool TryTakeBurntSlot(VoxelAddress cell, Vector3 near, out int slot)
    {
        if (freeBurnt.TryPop(out slot))
        {
            return true;
        }

        int farthest = -1;
        float most = -1f;
        for (int index = 0; index < burnt.Length; index++)
        {
            if (burnt[index] is { } entry)
            {
                float distance = Vector3.DistanceSquared(Centre(entry.Cell), near);
                if (distance > most)
                {
                    most = distance;
                    farthest = index;
                }
            }
        }

        if (farthest < 0 || most <= Vector3.DistanceSquared(Centre(cell), near))
        {
            slot = -1;
            return false;
        }

        if (burnt[farthest] is { } evicted)
        {
            if (evicted.TimberChar)
            {
                timberCharSlots.Remove(evicted.Cell);
            }
            else
            {
                groundBurntSlots.Remove(evicted.Cell);
            }
        }

        slot = farthest;
        return true;
    }

    private void ReplaceDecals()
    {
        foreach ((VoxelAddress cell, int slot) in burningDecals)
        {
            Place(BurningId(slot), cell, BurningRegion(cell), Burning(cell));
        }

        for (int slot = 0; slot < burnt.Length; slot++)
        {
            if (burnt[slot] is { } entry)
            {
                Place(BurntId(slot), entry.Cell, entry.Cold ? CharRegion(entry.Cell) : CoolingRegion(entry.Cell),
                    entry.Cold ? Vector3.Zero : Cooling(entry.At));
            }
        }
    }

    private void Cool()
    {
        foreach ((int slot, double at) in cooling)
        {
            if (burnt[slot] is { Cold: false, TimberChar: false } entry && entry.At == at)
            {
                Place(BurntId(slot), entry.Cell, CoolingRegion(entry.Cell), Cooling(entry.At));
            }
        }
    }

    private static Vector3 Burning(VoxelAddress cell) => BurningGlow * (BurningGlowLeast + ((1f - BurningGlowLeast) * Unit(cell, 9)));

    private Vector3 Cooling(double burntAt) => CoolingGlow * (float)Math.Clamp(1d - ((seconds - burntAt) / CoolingSeconds), 0d, 1d);

    private void Place(ulong id, VoxelAddress cell, Vector4 region, Vector3 emission)
    {
        float across = DecalLeast + ((DecalMost - DecalLeast) * Unit(cell, 4));
        double x = cell.X + 0.5 + (DecalJitter * ((2f * Unit(cell, 5)) - 1f));
        double z = cell.Z + 0.5 + (DecalJitter * ((2f * Unit(cell, 6)) - 1f));
        engine.CameraView.SetDecal(new DecalRequest(id, frame.ToLocal(x, cell.Y + 0.5, z),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f * (Hash(cell, 7) % 4)), new Vector3(across, DecalDepth, across), region, Tone(cell),
            Roughness: 0f, NormalStrength: 0f, Emission: emission, AngleFalloff: true, OnVegetation: false, OnAnimatedMeshes: false,
            LifeSeconds: 0f, FadeSeconds: 0f, Atlas: default));
    }

    private void Remove(ulong id) => engine.CameraView.RemoveDecal(new DecalRemoval(id));

    private static ulong BurningId(int slot) => ProductIds.ChemistryFireDecalBase + (ulong)slot;

    private static ulong BurntId(int slot) => ProductIds.ChemistryFireDecalBase + MostBurningDecals + (ulong)slot;

    private static Vector4 BurningRegion(VoxelAddress cell) => Region(Tile * (Hash(cell, 1) % BurningTiles), BurningRow);

    private static Vector4 CharRegion(VoxelAddress cell) => Region(CharColumn + (Tile * (Hash(cell, 2) % CharTiles)), BurningRow);

    private static Vector4 CoolingRegion(VoxelAddress cell) => Region(Tile * (Hash(cell, 3) % CoolingTiles), CoolingRow);

    private static Vector4 Region(float x, float y) => new(x / AtlasTexels, y / AtlasTexels, (x + Tile) / AtlasTexels, (y + Tile) / AtlasTexels);

    private static Vector3 Centre(VoxelAddress cell) => new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);

    private static Color Tone(VoxelAddress cell)
    {
        float tone = 1f - (ToneReach * Unit(cell, 8));
        return new Color(tone, tone, tone, 1f);
    }

    private static float Unit(VoxelAddress cell, uint salt) => (Hash(cell, salt) & 0xFFFF) / 65535f;

    private static uint Hash(VoxelAddress cell, uint salt)
    {
        uint h = ((uint)cell.X * 374761393u) ^ ((uint)cell.Y * 668265263u) ^ ((uint)cell.Z * 2246822519u) ^ (salt * 3266489917u);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }
}
