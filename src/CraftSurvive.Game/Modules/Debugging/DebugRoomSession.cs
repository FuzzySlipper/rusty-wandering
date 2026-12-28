using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Developing;
using EngineVoxelAddress = Rusty.Engine.VoxelAddress;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Active runtime instance of one artificial debug room: its own small finite <see cref="SpatialSession"/>
/// projected with the world's block materials, optional ice sheet meshes + static collision, optional
/// room-local ephemeral editing through <see cref="TerrainEditAdmission"/>, and 3D overlay annotations.
/// </summary>
internal sealed class DebugRoomSession : IDisposable
{
    /// <summary>
    /// Room vertical offset in its own spatial session: disjoint from the overworld, <c>LandscapeSampleSpace</c>
    /// (-3072), and <c>DungeonSpace</c>. Kept a multiple of 16 for clean chunk alignment.
    /// </summary>
    internal const int OriginY = -4096;

    private const float MinimumDensity = 0.001f;
    private const ulong StaticAssetBase = 0xD000_0000UL;
    private const ulong StaticInstanceBase = 0xD100_0000UL;
    private const float ButtonPedestalHeight = 1.05f;
    private const float ButtonReachMetres = 3.4f;
    private const float ButtonPressDurationSeconds = 0.28f;
    private const float ButtonDipMetres = 0.055f;

    private readonly IEngineContext engine;
    private readonly TerrainWorld terrain;
    private readonly DebugRoomSpec spec;
    private readonly DebugRoomBlueprint blueprint;
    private readonly Dictionary<(int X, int Y, int Z), ushort> localEdits = [];
    private readonly List<(MeshResource Mesh, Appearance Look)> customMeshes = [];
    private readonly List<ButtonInstance> buttonInstances = [];
    private readonly List<Appearance> buttonAppearances = [];
    private readonly List<Light> lights = [];
    private readonly MistStirrers? mistStirrers;
    private Appearance? pedestalAppearance;
    private int mistRegionsPlaced;
    private VoxelScenePresentation? projection;
    private bool disposed;

    internal DebugRoomSession(IEngineContext engine, TerrainWorld terrain, DebugRoomSpec spec)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.spec = spec ?? throw new ArgumentNullException(nameof(spec));
        blueprint = spec.BuildBlueprint();

        Session = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize,
            TerrainConstants.VoxelChunkSize,
            spec.SurfaceMode));
        try
        {
            TerrainSurfaces.Apply(engine, Session);
            VoxelMaterialRules.Apply(engine, Session);
            AdmitAllChunks();
            BuildIceMeshesAndCollision();
            BuildButtons();
            PlaceLights();
            PlaceMistRegions();
            if (blueprint.MistRegions.Count > 0)
                mistStirrers = new MistStirrers(engine);
            CreatureSpace = new DebugRoomCreatureSpace(engine, Session, spec.Id, OriginY, blueprint.SizeY, () => !disposed);
            projection = terrain.ProjectSeparateSpace(Session);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal DebugRoomSpec Spec => spec;
    internal DebugRoomBlueprint Blueprint => blueprint;
    internal SpatialSession Session { get; }
    internal DebugRoomCreatureSpace CreatureSpace { get; }
    internal bool AllowEditing => spec.AllowEditing;
    internal Vector3 SpawnFeet => new(blueprint.SpawnFeet.X, OriginY + blueprint.SpawnFeet.Y, blueprint.SpawnFeet.Z);
    internal float SpawnYawRadians => Angles.ToRadians(blueprint.SpawnYawDegrees);
    internal float SpawnPitchRadians => Angles.ToRadians(blueprint.SpawnPitchDegrees);
    internal int EditCount => localEdits.Count;

    /// <summary>Converts room-local coordinates to session-space coordinates.</summary>
    internal Vector3 ToSession(Vector3 roomPoint) => new(roomPoint.X, OriginY + roomPoint.Y, roomPoint.Z);

    /// <summary>Whether a session-space point lies inside any volumetric mist region in this room (#10173).</summary>
    internal bool InMist(Vector3 sessionPoint) =>
        blueprint.MistRegions.Count > 0 && blueprint.InMist(new Vector3(sessionPoint.X, sessionPoint.Y - OriginY, sessionPoint.Z));

    /// <summary>Updates volumetric mist stirrers for the player and awake creatures inside this debug room (#10173).</summary>
    internal void UpdateMistStirrers(double seconds, Vector3 playerFeet, IEnumerable<(int Key, Vector3 At)> creatureBodyPoints)
    {
        if (mistStirrers is null || disposed || seconds <= 0d) return;
        List<(int Key, Vector3 At)> points = [(MistStirrers.PlayerId, playerFeet + Vector3.UnitY)];
        foreach ((int key, Vector3 at) in creatureBodyPoints)
            points.Add((key, at));
        mistStirrers.Step(seconds, points, InMist, ProductIds.DebugRoomMistStirrerBase);
    }

    /// <summary>Advances tactile push-button press animations.</summary>
    internal void StepButtons(float deltaSeconds)
    {
        if (deltaSeconds <= 0f || buttonInstances.Count == 0) return;
        for (int i = 0; i < buttonInstances.Count; i++)
            buttonInstances[i].PressLeft = MathF.Max(0f, buttonInstances[i].PressLeft - deltaSeconds);
    }

    /// <summary>Returns the console button within reach best aligned with the player's view, or null.</summary>
    internal DebugRoomButton? FocusedButton(Vector3 sessionFeet, Vector3 sessionEye, Vector3 forward) =>
        FindFocusedButton(sessionFeet, sessionEye, forward)?.Definition;

    /// <summary>Presses the focused console button within reach (triggering its visual dip); returns its definition if pressed.</summary>
    internal DebugRoomButton? PressFocusedButton(Vector3 sessionFeet, Vector3 sessionEye, Vector3 forward)
    {
        if (FindFocusedButton(sessionFeet, sessionEye, forward) is not { } hit)
            return null;
        hit.PressLeft = ButtonPressDurationSeconds;
        return hit.Definition;
    }

    /// <summary>Presses a console button directly by id (for live debug scripts and tests).</summary>
    internal DebugRoomButton? PressButtonById(string id)
    {
        for (int i = 0; i < buttonInstances.Count; i++)
        {
            if (string.Equals(buttonInstances[i].Definition.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                buttonInstances[i].PressLeft = ButtonPressDurationSeconds;
                return buttonInstances[i].Definition;
            }
        }
        return null;
    }

    /// <summary>Appearance facts contributed by custom meshes (e.g. reflective ice sheets) and interactive console buttons in this room.</summary>
    internal IEnumerable<AppearanceFact> AppearanceFacts
    {
        get
        {
            for (int i = 0; i < customMeshes.Count && i < ProductIds.DebugRoomAppearanceLimit; i++)
            {
                yield return new AppearanceFact(
                    ProductIds.DebugRoomAppearanceBase + (ulong)i,
                    false,
                    0UL,
                    new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                    customMeshes[i].Look,
                    true,
                    RenderLayer.Scene);
            }

            if (pedestalAppearance is Appearance pedestal)
            {
                ulong id = ProductIds.DebugRoomButtonAppearanceBase;
                ulong limit = ProductIds.DebugRoomButtonAppearanceBase + (ulong)ProductIds.DebugRoomButtonAppearanceLimit;
                for (int i = 0; i < buttonInstances.Count && id + 2 <= limit; i++)
                {
                    ButtonInstance btn = buttonInstances[i];
                    Vector3 baseAt = ToSession(btn.Definition.Position);
                    yield return new AppearanceFact(
                        id++,
                        false,
                        0UL,
                        new Transform(baseAt + (Vector3.UnitY * (ButtonPedestalHeight * 0.5f)), Quaternion.Identity, new Vector3(0.56f, ButtonPedestalHeight, 0.56f)),
                        pedestal,
                        true,
                        RenderLayer.Scene);

                    float dip = btn.PressLeft > 0f ? ButtonDipMetres : 0f;
                    yield return new AppearanceFact(
                        id++,
                        false,
                        0UL,
                        new Transform(baseAt + (Vector3.UnitY * (ButtonPedestalHeight + 0.08f - dip)), Quaternion.Identity, new Vector3(0.32f, 0.16f, 0.32f)),
                        btn.CapLook,
                        true,
                        RenderLayer.Scene);
                }
            }
        }
    }

    /// <summary>Reads surface footing at session-space feet coordinates (#11275).</summary>
    internal FootingSample FootingAt(Vector3 sessionFeet)
    {
        Vector3 roomFeet = new(sessionFeet.X, sessionFeet.Y - OriginY, sessionFeet.Z);
        return blueprint.FootingAt(roomFeet, MaterialAtLocal);
    }

    /// <summary>Reads material slot at session-space voxel coordinates.</summary>
    internal ushort MaterialAt(TerrainVoxelAddress cell) =>
        MaterialAtLocal((int)cell.X, (int)(cell.Y - OriginY), (int)cell.Z);

    /// <summary>Reads resolved material hardness at session-space voxel coordinates (#11289).</summary>
    internal CellHardness HardnessAt(TerrainVoxelAddress cell)
    {
        int rx = (int)cell.X, ry = (int)(cell.Y - OriginY), rz = (int)cell.Z;
        return blueprint.HardnessAt(rx, ry, rz, MaterialAtLocal(rx, ry, rz));
    }

    /// <summary>Picks the voxel aimed at inside this debug room within <paramref name="reach"/> metres.</summary>
    internal TerrainPick PickFromView(Vector3 eye, Vector3 forward, double reach = TerrainConstants.EditReach)
    {
        SpatialHit cast = engine.Spatial.CastRay(new SpatialRaycastRequest(
            Session,
            eye,
            forward,
            reach,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        if (!cast.Present || cast.Kind != SpatialHitKind.Voxel)
            return TerrainPick.Missed(TerrainPickOutcome.CastMiss);

        SpatialHit picked = engine.Spatial.PickVoxel(new SpatialPickRequest(Session, eye, forward, reach));
        if (!picked.Present || picked.Kind != SpatialHitKind.Voxel)
            return TerrainPick.Missed(TerrainPickOutcome.PickMiss);

        TerrainVoxelAddress target = new(picked.VoxelX, picked.VoxelY, picked.VoxelZ);
        return new TerrainPick(TerrainPickOutcome.Picked, target, picked.Face, Adjacent(target, picked.Face));
    }

    /// <summary>
    /// Applies a player aimed dig/place inside an editable debug room using the exact same
    /// <see cref="TerrainEditAdmission"/> and hardness rules as the overworld (ephemeral; never saved).
    /// </summary>
    internal TerrainWorldEditResult TryEditFromView(Vector3 eye, Vector3 forward, TerrainEditKind kind,
        ushort material, int radius, float strength, Func<TerrainVoxelAddress, bool> playerOverlaps)
    {
        if (!spec.AllowEditing)
            return TerrainWorldEditResult.CastMiss;

        SpatialHit cast = engine.Spatial.CastRay(new SpatialRaycastRequest(
            Session,
            eye,
            forward,
            TerrainConstants.EditReach,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        if (!cast.Present || cast.Kind != SpatialHitKind.Voxel)
            return TerrainWorldEditResult.CastMiss;

        SpatialHit picked = engine.Spatial.PickVoxel(new SpatialPickRequest(Session, eye, forward, TerrainConstants.EditReach));
        if (!picked.Present || picked.Kind != SpatialHitKind.Voxel)
            return TerrainWorldEditResult.PickMiss;

        TerrainVoxelAddress target = new(picked.VoxelX, picked.VoxelY, picked.VoxelZ);
        TerrainVoxelAddress center = kind == TerrainEditKind.Set ? Adjacent(target, picked.Face) : target;
        TerrainEditRequest request = kind == TerrainEditKind.Set
            ? TerrainEditRequest.Set(center, material, radius, strength)
            : TerrainEditRequest.Clear(center, radius, strength);
        return ApplyEdit(request, target, center, picked.Face, playerOverlaps);
    }

    /// <summary>Applies a cell-list edit inside an editable debug room through <see cref="TerrainEditAdmission"/>.</summary>
    internal TerrainWorldEditResult TryEditCells(IReadOnlyList<TerrainVoxelAddress> cells, TerrainEditKind kind,
        ushort material, float strength = TerrainEditStrength.DefaultDig, Func<TerrainVoxelAddress, bool>? playerOverlaps = null)
    {
        if (!spec.AllowEditing || cells.Count == 0)
            return TerrainWorldEditResult.CastMiss;

        TerrainEditRequest request = TerrainEditRequest.FromCells(cells, kind, material, strength);
        return ApplyEdit(request, request.Center, request.Center, SpatialFace.PosY, playerOverlaps);
    }

    /// <summary>Appends this room's 3D labels and zone boxes to the <c>debug.rooms</c> overlay layer.</summary>
    internal void CollectOverlay(Drawing on)
    {
        OverlayPlace world = new(OverlaySpace.World, 0, 0);
        foreach (DebugRoomMarker marker in blueprint.Markers)
        {
            Vector3 pos = new(marker.Position.X, OriginY + marker.Position.Y, marker.Position.Z);
            on.Add(OverlayItem.Marker(world, pos, 0.18f, marker.Color, onTop: true));
            on.Add(OverlayItem.Label(world, pos + new Vector3(0f, 0.35f, 0f), marker.Label, marker.Color, onTop: true));
        }

        foreach (DebugRoomZoneBox box in blueprint.ZoneBoxes)
        {
            Vector3 min = new(box.Min.X, OriginY + box.Min.Y, box.Min.Z);
            Vector3 max = new(box.Max.X, OriginY + box.Max.Y, box.Max.Z);
            Vector3 centre = (min + max) * 0.5f;
            Vector3 halfExtents = (max - min) * 0.5f;
            on.Add(OverlayItem.WireBox(world, centre, halfExtents, Quaternion.Identity, box.Color, onTop: false));
        }

        foreach (DebugRoomButton button in blueprint.Buttons)
        {
            Vector3 cap = ToSession(button.Position) + new Vector3(0f, ButtonPedestalHeight + 0.38f, 0f);
            on.Add(OverlayItem.Label(world, cap, button.Label, button.CapColor, onTop: true));
        }
    }

    internal string Readout(Vector3 sessionFeet, Vector3 velocity, FootingSample footing, float digStrength, TerrainWorldEditResult? lastEdit)
    {
        Vector3 localFeet = new(sessionFeet.X, sessionFeet.Y - OriginY, sessionFeet.Z);
        float horizontalSpeed = new Vector2(velocity.X, velocity.Z).Length();
        return string.Create(CultureInfo.InvariantCulture,
            $"room={spec.Id} editable={spec.AllowEditing} edits={localEdits.Count} feet={localFeet.X:F2},{localFeet.Y:F2},{localFeet.Z:F2} speed={horizontalSpeed:F2}m/s footing={footing} digStrength={digStrength:0.#} lastEdit=[{TerrainWorldEditResult.Format(lastEdit)}]");
    }

    private TerrainWorldEditResult ApplyEdit(TerrainEditRequest request, TerrainVoxelAddress target,
        TerrainVoxelAddress center, SpatialFace face, Func<TerrainVoxelAddress, bool>? playerOverlaps)
    {
        TerrainEditAdmissionResult admission = TerrainEditAdmission.Admit(
            request,
            playerOverlaps: playerOverlaps,
            overlay: null,
            dependents: null,
            unyielding: null,
            cellHardness: HardnessAt);

        if (admission is TerrainEditRejected rejected)
            return new TerrainWorldEditRejected(center, rejected);

        TerrainEditAccepted accepted = (TerrainEditAccepted)admission;
        VoxelSceneReadout sceneBefore = engine.Voxel.ReadScene(new VoxelSceneReadRequest(Session));
        VoxelReadout targetBefore = engine.Voxel.Read(new VoxelReadRequest(Session, ToEngine(center)));
        SpatialProjectionReadout spatialBefore = engine.Spatial.ReadProjection(new SpatialProjectionReadRequest(Session));

        VoxelEdit[] engineEdits = new VoxelEdit[accepted.Edits.Count];
        for (int i = 0; i < accepted.Edits.Count; i++)
        {
            TerrainVoxelEdit edit = accepted.Edits[i];
            engineEdits[i] = edit.Material == TerrainConstants.EmptyMaterial
                ? new VoxelEdit(VoxelEditKind.Clear, ToEngine(edit.Address), 0)
                : new VoxelEdit(VoxelEditKind.Set, ToEngine(edit.Address), edit.Material);
        }

        VoxelEditReceipt receipt = engine.Voxel.ApplyEdits(new VoxelEditTransaction(Session, engineEdits));
        if (receipt.Status == VoxelEditStatus.NoChanges)
            return new TerrainWorldEditNoChanges(request.Kind, target, face, center, targetBefore, spatialBefore, sceneBefore, receipt);

        foreach (TerrainVoxelEdit edit in accepted.Edits)
        {
            int rx = (int)edit.Address.X, ry = (int)(edit.Address.Y - OriginY), rz = (int)edit.Address.Z;
            localEdits[(rx, ry, rz)] = edit.Material;
        }

        VoxelScenePresentationReadout refreshed = projection is not null
            ? engine.VoxelScenePresentation.RefreshScene(projection)
            : default;
        return new TerrainWorldEditApplied(center, receipt, refreshed);
    }

    private ushort MaterialAtLocal(int x, int y, int z)
    {
        if (localEdits.TryGetValue((x, y, z), out ushort edited))
            return edited;
        return (ushort)blueprint.BlockAt(x, y, z);
    }

    private void AdmitAllChunks()
    {
        const int Edge = TerrainConstants.ChunkEdgeLength;
        int chunksX = blueprint.SizeX / Edge;
        int chunksY = blueprint.SizeY / Edge;
        int chunksZ = blueprint.SizeZ / Edge;
        int baseChunkY = OriginY / Edge;

        List<VoxelResidencyOperation> operations = new(chunksX * chunksY * chunksZ);
        List<uint> materials = new(chunksX * chunksY * chunksZ * TerrainConstants.ChunkVolume);
        bool useDensities = spec.SurfaceMode == VoxelSurfaceMode.DualContouring;
        List<float>? densities = useDensities ? new(chunksX * chunksY * chunksZ * TerrainConstants.ChunkVolume) : null;

        for (int cz = 0; cz < chunksZ; cz++)
        for (int cy = 0; cy < chunksY; cy++)
        for (int cx = 0; cx < chunksX; cx++)
        {
            uint offset = (uint)materials.Count;
            for (int lz = 0; lz < Edge; lz++)
            for (int ly = 0; ly < Edge; ly++)
            for (int lx = 0; lx < Edge; lx++)
            {
                BlockId block = blueprint.BlockAt((cx * Edge) + lx, (cy * Edge) + ly, (cz * Edge) + lz);
                materials.Add((uint)block);
                if (densities is not null)
                    densities.Add(block == BlockId.Air ? MinimumDensity : -MinimumDensity);
            }

            if (densities is not null)
            {
                operations.Add(new VoxelResidencyOperation(
                    VoxelResidencyOperationKind.Admit,
                    new VoxelChunkIdentity(cx, baseChunkY + cy, cz),
                    offset,
                    TerrainConstants.ChunkVolume,
                    offset,
                    TerrainConstants.ChunkVolume));
            }
            else
            {
                operations.Add(new VoxelResidencyOperation(
                    VoxelResidencyOperationKind.Admit,
                    new VoxelChunkIdentity(cx, baseChunkY + cy, cz),
                    offset,
                    TerrainConstants.ChunkVolume));
            }
        }

        if (densities is not null)
        {
            engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(
                ReadOnlyMemory<uint>.Empty, Session, operations.ToArray(), materials.ToArray(), densities.ToArray()));
        }
        else
        {
            engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(
                Session, operations.ToArray(), materials.ToArray()));
        }
    }

    private void BuildIceMeshesAndCollision()
    {
        if (blueprint.IceSheets.Count == 0)
            return;

        List<StaticMeshAsset> assets = [];
        List<Vector3> colVerts = [];
        List<Triangle> colTris = [];
        List<StaticMeshInstance> instances = [];

        Material iceMaterial = terrain.Ice.LakeSheet;
        Color white = new(1f, 1f, 1f, 1f);

        for (int s = 0; s < blueprint.IceSheets.Count; s++)
        {
            DebugRoomIceSheet sheet = blueprint.IceSheets[s];
            float y00 = OriginY + sheet.SurfaceYAt(sheet.MinX, sheet.MinZ);
            float y10 = OriginY + sheet.SurfaceYAt(sheet.MaxX, sheet.MinZ);
            float y11 = OriginY + sheet.SurfaceYAt(sheet.MaxX, sheet.MaxZ);
            float y01 = OriginY + sheet.SurfaceYAt(sheet.MinX, sheet.MaxZ);

            Vector3 p00 = new(sheet.MinX, y00, sheet.MinZ);
            Vector3 p10 = new(sheet.MaxX, y10, sheet.MinZ);
            Vector3 p11 = new(sheet.MaxX, y11, sheet.MaxZ);
            Vector3 p01 = new(sheet.MinX, y01, sheet.MaxZ);
            Vector3 normal = Vector3.Normalize(Vector3.Cross(p01 - p00, p10 - p00));
            if (normal.Y < 0f) normal = -normal;

            Vector3[] positions = [p00, p10, p11, p01];
            Vector3[] normals = [normal, normal, normal, normal];
            Vector2[] uvs = [new(0f, 0f), new(sheet.MaxX - sheet.MinX, 0f), new(sheet.MaxX - sheet.MinX, sheet.MaxZ - sheet.MinZ), new(0f, sheet.MaxZ - sheet.MinZ)];
            Color[] colors = [white, white, white, white];
            uint[] indices = [0, 3, 2, 0, 2, 1];

            MeshResource mesh = engine.Graphics.CreateMeshResource(new MeshResourceCreateRequest(
                positions, normals, uvs, colors, indices,
                new[] { new MeshGroup(0, 0, (uint)indices.Length) },
                new[] { new MeshMaterialBinding(0, iceMaterial) }));
            Appearance look = engine.Graphics.CreateMeshAppearance(mesh);
            customMeshes.Add((mesh, look));

            uint firstVert = (uint)colVerts.Count;
            uint firstTri = (uint)colTris.Count;
            colVerts.AddRange(positions);
            colTris.Add(new Triangle(0, 3, 2));
            colTris.Add(new Triangle(0, 2, 1));
            ulong assetId = StaticAssetBase + (ulong)s;
            assets.Add(new StaticMeshAsset(assetId, firstVert, 4u, firstTri, 2u));
            instances.Add(new StaticMeshInstance(StaticInstanceBase + (ulong)s, assetId, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)));
        }

        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
            Session,
            assets.ToArray(),
            colVerts.ToArray(),
            colTris.ToArray(),
            instances.ToArray()));
    }

    private void PlaceLights()
    {
        int count = Math.Min(blueprint.Lights.Count, ProductIds.DebugRoomLightLimit);
        for (int i = 0; i < count; i++)
        {
            DebugRoomLight light = blueprint.Lights[i];
            ulong id = ProductIds.DebugRoomLightBase + (ulong)i;
            Vector3 pos = new(light.Position.X, OriginY + light.Position.Y, light.Position.Z);
            LightDescriptor descriptor = new(
                LightKind.Point,
                new Vector3(light.Color.R, light.Color.G, light.Color.B),
                light.Intensity,
                true,
                pos,
                -Vector3.UnitY,
                true,
                light.Range,
                1f,
                0f,
                0f,
                LightShadowIntent.Disabled,
                0u,
                0,
                false);
            lights.Add(engine.Graphics.CreateLight(new LightRequest(id, false, 0UL, descriptor)));
        }
    }

    private void PlaceMistRegions()
    {
        int count = Math.Min(blueprint.MistRegions.Count, SumpMistRegions.EngineMostRegions);
        for (int i = 0; i < count; i++)
        {
            DebugRoomMistRegion region = blueprint.MistRegions[i];
            Vector3 centre = ToSession(region.Centre);
            engine.CameraView.SetFogRegion(new FogRegionRequest(
                ProductIds.DebugRoomMistBase + (uint)i,
                centre,
                region.HalfExtents,
                region.YawDegrees,
                region.CellMetres,
                region.Density,
                region.Albedo,
                region.Glow,
                region.EdgeMetres,
                region.NoiseScale,
                region.NoiseStrength,
                region.Current,
                region.SettleSeconds));
        }
        mistRegionsPlaced = count;
    }

    private static EngineVoxelAddress ToEngine(TerrainVoxelAddress address) => new(address.X, address.Y, address.Z);

    private static TerrainVoxelAddress Adjacent(TerrainVoxelAddress target, SpatialFace face) => face switch
    {
        SpatialFace.PosX => target with { X = target.X + 1 },
        SpatialFace.NegX => target with { X = target.X - 1 },
        SpatialFace.PosY => target with { Y = target.Y + 1 },
        SpatialFace.NegY => target with { Y = target.Y - 1 },
        SpatialFace.PosZ => target with { Z = target.Z + 1 },
        SpatialFace.NegZ => target with { Z = target.Z - 1 },
        _ => target,
    };

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CreatureSpace?.Let();
        mistStirrers?.Clear(ProductIds.DebugRoomMistStirrerBase);
        for (int i = 0; i < mistRegionsPlaced; i++)
            engine.CameraView.RemoveFogRegion(new FogRegionRemoval(ProductIds.DebugRoomMistBase + (uint)i));
        mistRegionsPlaced = 0;
        foreach (Light light in lights)
            light.Dispose();
        lights.Clear();
        foreach ((MeshResource mesh, Appearance look) in customMeshes)
        {
            look.Dispose();
            mesh.Dispose();
        }
        customMeshes.Clear();
        buttonInstances.Clear();
        foreach (Appearance look in buttonAppearances)
            look.Dispose();
        buttonAppearances.Clear();
        pedestalAppearance?.Dispose();
        pedestalAppearance = null;
        projection?.Dispose();
        projection = null;
        Session.Dispose();
    }

    private void BuildButtons()
    {
        if (blueprint.Buttons.Count == 0) return;
        pedestalAppearance = engine.Graphics.CreatePrimitive(
            new PrimitiveAppearanceRequest(PrimitiveGeometry.Cube, false, new Color(0.28f, 0.27f, 0.26f, 1f)));
        foreach (DebugRoomButton btn in blueprint.Buttons)
        {
            Appearance cap = engine.Graphics.CreatePrimitive(
                new PrimitiveAppearanceRequest(PrimitiveGeometry.Cube, false, btn.CapColor));
            buttonAppearances.Add(cap);
            buttonInstances.Add(new ButtonInstance(btn, cap));
        }
    }

    private ButtonInstance? FindFocusedButton(Vector3 sessionFeet, Vector3 sessionEye, Vector3 forward)
    {
        if (buttonInstances.Count == 0) return null;
        ButtonInstance? best = null;
        float bestScore = float.MinValue;
        Vector3 flatFwd = new(forward.X, 0f, forward.Z);
        if (flatFwd.LengthSquared() > 1e-4f) flatFwd = Vector3.Normalize(flatFwd);

        for (int i = 0; i < buttonInstances.Count; i++)
        {
            ButtonInstance btn = buttonInstances[i];
            Vector3 baseAt = ToSession(btn.Definition.Position);
            float dist = Vector2.Distance(new Vector2(baseAt.X, baseAt.Z), new Vector2(sessionFeet.X, sessionFeet.Z));
            if (dist > ButtonReachMetres) continue;

            Vector3 cap = baseAt + (Vector3.UnitY * (ButtonPedestalHeight + 0.08f));
            Vector3 toCap = cap - sessionEye;
            float aimDot = toCap.LengthSquared() > 1e-4f ? Vector3.Dot(Vector3.Normalize(toCap), forward) : 1f;
            Vector3 flatTo = new(baseAt.X - sessionFeet.X, 0f, baseAt.Z - sessionFeet.Z);
            float flatDot = flatTo.LengthSquared() > 1e-4f ? Vector3.Dot(Vector3.Normalize(flatTo), flatFwd) : 1f;
            if (MathF.Max(aimDot, flatDot) < 0.25f) continue;

            float score = (aimDot * 2f) - (dist * 0.25f);
            if (score > bestScore)
            {
                bestScore = score;
                best = btn;
            }
        }

        return best;
    }

    private sealed class ButtonInstance(DebugRoomButton definition, Appearance capLook)
    {
        internal DebugRoomButton Definition { get; } = definition;
        internal Appearance CapLook { get; } = capLook;
        internal float PressLeft { get; set; }
    }
}
