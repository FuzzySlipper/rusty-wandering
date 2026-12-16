using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>An explicit surface-footing zone inside a debug room (ice sheet or wet rock pad, #11275).</summary>
internal readonly record struct DebugRoomFootingZone(
    Vector3 Min,
    Vector3 Max,
    FootingKind Kind,
    string Source)
{
    internal bool Contains(Vector3 roomFeet) =>
        roomFeet.X >= Min.X && roomFeet.X <= Max.X
        && roomFeet.Y >= Min.Y && roomFeet.Y <= Max.Y
        && roomFeet.Z >= Min.Z && roomFeet.Z <= Max.Z;
}

/// <summary>
/// A walkable reflective ice sheet (flat or gently sloped) inside a debug room (#11275).
/// The same sheet drives the visual ice mesh, static collision triangles, and ice footing sensor.
/// </summary>
internal readonly record struct DebugRoomIceSheet(
    float MinX,
    float MinZ,
    float MaxX,
    float MaxZ,
    float StartSurfaceY,
    float EndSurfaceY,
    bool SlopesAlongZ = true,
    string Label = "Ice")
{
    internal float SurfaceYAt(float x, float z)
    {
        if (MathF.Abs(EndSurfaceY - StartSurfaceY) < 1e-4f)
            return StartSurfaceY;
        float t = SlopesAlongZ
            ? Math.Clamp((z - MinZ) / MathF.Max(1e-4f, MaxZ - MinZ), 0f, 1f)
            : Math.Clamp((x - MinX) / MathF.Max(1e-4f, MaxX - MinX), 0f, 1f);
        return StartSurfaceY + ((EndSurfaceY - StartSurfaceY) * t);
    }

    internal bool Covers(Vector3 roomFeet)
    {
        if (roomFeet.X < MinX - 0.15f || roomFeet.X > MaxX + 0.15f
            || roomFeet.Z < MinZ - 0.15f || roomFeet.Z > MaxZ + 0.15f)
            return false;
        float surfaceY = SurfaceYAt(roomFeet.X, roomFeet.Z);
        return roomFeet.Y >= surfaceY - (float)PlayerConstants.IceFootingToleranceBelow
            && roomFeet.Y <= surfaceY + (float)PlayerConstants.IceFootingToleranceAbove;
    }
}

/// <summary>A floating 3D debug marker published by the <c>debug.rooms</c> overlay layer.</summary>
internal readonly record struct DebugRoomMarker(Vector3 Position, string Label, Color Color);

/// <summary>A wireframe zone box published by the <c>debug.rooms</c> overlay layer.</summary>
internal readonly record struct DebugRoomZoneBox(Vector3 Min, Vector3 Max, string Label, Color Color);

/// <summary>A retained point light placed inside a debug room.</summary>
internal readonly record struct DebugRoomLight(Vector3 Position, Color Color, float Intensity, float Range);

/// <summary>A stirrable volumetric mist region inside a debug room (#10173).</summary>
internal readonly record struct DebugRoomMistRegion(
    Vector3 Centre,
    Vector3 HalfExtents,
    float YawDegrees,
    float Density,
    Vector3 Albedo,
    Vector3 Glow,
    Vector3 Current,
    float CellMetres = 1.0f,
    float EdgeMetres = 1.4f,
    float NoiseScale = 1.2f,
    float NoiseStrength = 1.0f,
    float SettleSeconds = 6.0f)
{
    /// <summary>Whether a room-local point lies inside this mist region's oriented bounds.</summary>
    internal bool Contains(Vector3 roomPoint)
    {
        Vector3 delta = roomPoint - Centre;
        if (MathF.Abs(YawDegrees) > 1e-3f)
        {
            float rad = -YawDegrees * (MathF.PI / 180f);
            float c = MathF.Cos(rad), s = MathF.Sin(rad);
            delta = new Vector3((delta.X * c) - (delta.Z * s), delta.Y, (delta.X * s) + (delta.Z * c));
        }
        return MathF.Abs(delta.X) <= HalfExtents.X
            && MathF.Abs(delta.Y) <= HalfExtents.Y
            && MathF.Abs(delta.Z) <= HalfExtents.Z;
    }
}

/// <summary>A creature spawned automatically when a debug room is entered or reset (#10173).</summary>
internal readonly record struct DebugRoomCreatureSpawn(
    string KindId,
    Vector3 Feet,
    int Count = 1,
    string StartState = "default");

/// <summary>An interactive E-to-press console pedestal button placed inside a debug room (e.g. combat-lab).</summary>
internal readonly record struct DebugRoomButton(
    string Id,
    string Action,
    Vector3 Position,
    Color CapColor,
    string Prompt,
    string Label);

/// <summary>Wandering bounds and default passive/ignore-player flag for arena target creatures inside a debug room.</summary>
internal readonly record struct DebugRoomWanderArea(
    Vector2 Min,
    Vector2 Max,
    bool PassiveByDefault = true);

/// <summary>
/// Pure, Engine-free blueprint of one artificial debug room: its voxel grid, Ancient masonry annotations,
/// ice sheets, footing zones, lights, overlay markers, and spawn pose. Directly inspectable in managed tests.
/// </summary>
internal sealed class DebugRoomBlueprint
{
    internal DebugRoomBlueprint(
        int sizeX,
        int sizeY,
        int sizeZ,
        BlockId[] cells,
        Dictionary<(int X, int Y, int Z), string> ancientMasonry,
        IReadOnlyList<DebugRoomIceSheet> iceSheets,
        IReadOnlyList<DebugRoomFootingZone> footingZones,
        IReadOnlyList<DebugRoomMarker> markers,
        IReadOnlyList<DebugRoomZoneBox> zoneBoxes,
        IReadOnlyList<DebugRoomLight> lights,
        IReadOnlyList<DebugRoomMistRegion> mistRegions,
        IReadOnlyList<DebugRoomCreatureSpawn> creatureSpawns,
        IReadOnlyList<DebugRoomButton> buttons,
        DebugRoomWanderArea? wanderArea,
        Vector3 spawnFeet,
        float spawnYawDegrees,
        float spawnPitchDegrees)
    {
        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
        Cells = cells;
        AncientMasonry = ancientMasonry;
        IceSheets = iceSheets;
        FootingZones = footingZones;
        Markers = markers;
        ZoneBoxes = zoneBoxes;
        Lights = lights;
        MistRegions = mistRegions;
        CreatureSpawns = creatureSpawns;
        Buttons = buttons;
        WanderArea = wanderArea;
        SpawnFeet = spawnFeet;
        SpawnYawDegrees = spawnYawDegrees;
        SpawnPitchDegrees = spawnPitchDegrees;
    }

    internal int SizeX { get; }
    internal int SizeY { get; }
    internal int SizeZ { get; }
    internal BlockId[] Cells { get; }
    internal IReadOnlyDictionary<(int X, int Y, int Z), string> AncientMasonry { get; }
    internal IReadOnlyList<DebugRoomIceSheet> IceSheets { get; }
    internal IReadOnlyList<DebugRoomFootingZone> FootingZones { get; }
    internal IReadOnlyList<DebugRoomMarker> Markers { get; }
    internal IReadOnlyList<DebugRoomZoneBox> ZoneBoxes { get; }
    internal IReadOnlyList<DebugRoomLight> Lights { get; }
    internal IReadOnlyList<DebugRoomMistRegion> MistRegions { get; }
    internal IReadOnlyList<DebugRoomCreatureSpawn> CreatureSpawns { get; }
    internal IReadOnlyList<DebugRoomButton> Buttons { get; }
    internal DebugRoomWanderArea? WanderArea { get; }
    internal Vector3 SpawnFeet { get; }
    internal float SpawnYawDegrees { get; }
    internal float SpawnPitchDegrees { get; }

    /// <summary>Whether a room-local point lies inside any volumetric mist region declared by this blueprint (#10173).</summary>
    internal bool InMist(Vector3 roomPoint)
    {
        for (int i = 0; i < MistRegions.Count; i++)
        {
            if (MistRegions[i].Contains(roomPoint))
                return true;
        }
        return false;
    }

    internal bool InBounds(int x, int y, int z) =>
        x >= 0 && y >= 0 && z >= 0 && x < SizeX && y < SizeY && z < SizeZ;

    internal int Index(int x, int y, int z) => (((z * SizeY) + y) * SizeX) + x;

    internal BlockId BlockAt(int x, int y, int z) =>
        InBounds(x, y, z) ? Cells[Index(x, y, z)] : BlockId.Air;

    /// <summary>Resolves footing at room-local feet coordinates (ice sheets &gt; explicit zones &gt; underfoot block).</summary>
    internal FootingSample FootingAt(Vector3 roomFeet, Func<int, int, int, ushort>? overrideMaterialAt = null)
    {
        foreach (DebugRoomIceSheet sheet in IceSheets)
        {
            if (sheet.Covers(roomFeet))
                return FootingSample.Ice("debug-ice");
        }

        FootingSample best = FootingSample.Normal;
        foreach (DebugRoomFootingZone zone in FootingZones)
        {
            if (zone.Contains(roomFeet))
                best = FootingSample.Stronger(best, new FootingSample(zone.Kind, zone.Source));
        }

        int bx = (int)MathF.Floor(roomFeet.X);
        int by = (int)MathF.Floor(roomFeet.Y - 0.15f);
        int bz = (int)MathF.Floor(roomFeet.Z);
        BlockId underfoot = overrideMaterialAt is not null
            ? (BlockId)overrideMaterialAt(bx, by, bz)
            : BlockAt(bx, by, bz);
        best = FootingSample.Stronger(best, PlayerFooting.FromBlock(underfoot));
        return best;
    }

    /// <summary>Resolves material hardness at room-local cell coordinates (#11289).</summary>
    internal CellHardness HardnessAt(int x, int y, int z, ushort currentSlot)
    {
        if (currentSlot == (ushort)BlockId.Air)
            return CellHardness.None;
        if (AncientMasonry.TryGetValue((x, y, z), out string? ancientLabel))
            return CellHardness.AncientMasonry(ancientLabel);
        return BlockRegistry.TryGetBySlot(currentSlot, out BlockDefinition block)
            ? CellHardness.FromBlock(block)
            : CellHardness.None;
    }
}

/// <summary>
/// Declarative descriptor of one artificial debug room. Adding a new testing room requires only a new
/// <see cref="DebugRoomSpec"/> in <see cref="DebugRoomCatalog"/>; the Title Screen, Pause Menu,
/// <c>debug.start.launch</c>, and <c>craft.debugroom.*</c> pick it up automatically.
/// </summary>
internal sealed record DebugRoomSpec(
    string Id,
    string Label,
    string Description,
    VoxelSurfaceMode SurfaceMode,
    bool AllowEditing,
    Func<DebugRoomBlueprint> BuildBlueprint,
    double DefaultHour = 11.0,
    string DefaultWeather = "clear");

/// <summary>
/// Fluent builder for small, deterministic artificial testing rooms. Coordinates are 1 m room-local voxels
/// within <c>[0, SizeX) x [0, SizeY) x [0, SizeZ)</c> (each dimension rounded up to a 16-voxel chunk multiple).
/// </summary>
internal sealed class DebugRoomBuilder
{
    private readonly int sizeX, sizeY, sizeZ;
    private readonly BlockId[] cells;
    private readonly Dictionary<(int X, int Y, int Z), string> ancientMasonry = [];
    private readonly List<DebugRoomIceSheet> iceSheets = [];
    private readonly List<DebugRoomFootingZone> footingZones = [];
    private readonly List<DebugRoomMarker> markers = [];
    private readonly List<DebugRoomZoneBox> zoneBoxes = [];
    private readonly List<DebugRoomLight> lights = [];
    private readonly List<DebugRoomMistRegion> mistRegions = [];
    private readonly List<DebugRoomCreatureSpawn> creatureSpawns = [];
    private readonly List<DebugRoomButton> buttons = [];
    private DebugRoomWanderArea? wanderArea;

    internal DebugRoomBuilder(int sizeX, int sizeY, int sizeZ)
    {
        const int Chunk = TerrainConstants.ChunkEdgeLength;
        if (sizeX <= 0 || sizeY <= 0 || sizeZ <= 0)
            throw new ArgumentOutOfRangeException(nameof(sizeX), "Debug room dimensions must be positive.");
        this.sizeX = ((sizeX + Chunk - 1) / Chunk) * Chunk;
        this.sizeY = ((sizeY + Chunk - 1) / Chunk) * Chunk;
        this.sizeZ = ((sizeZ + Chunk - 1) / Chunk) * Chunk;
        cells = new BlockId[this.sizeX * this.sizeY * this.sizeZ];
    }

    internal int SizeX => sizeX;
    internal int SizeY => sizeY;
    internal int SizeZ => sizeZ;

    internal DebugRoomBuilder Set(int x, int y, int z, BlockId block)
    {
        if (x >= 0 && y >= 0 && z >= 0 && x < sizeX && y < sizeY && z < sizeZ)
            cells[(((z * sizeY) + y) * sizeX) + x] = block;
        return this;
    }

    internal DebugRoomBuilder FillBox(int x0, int y0, int z0, int x1, int y1, int z1, BlockId block)
    {
        int ax0 = Math.Max(0, Math.Min(x0, x1)), ax1 = Math.Min(sizeX - 1, Math.Max(x0, x1));
        int ay0 = Math.Max(0, Math.Min(y0, y1)), ay1 = Math.Min(sizeY - 1, Math.Max(y0, y1));
        int az0 = Math.Max(0, Math.Min(z0, z1)), az1 = Math.Min(sizeZ - 1, Math.Max(z0, z1));
        for (int z = az0; z <= az1; z++)
        for (int y = ay0; y <= ay1; y++)
        for (int x = ax0; x <= ax1; x++)
        {
            cells[(((z * sizeY) + y) * sizeX) + x] = block;
        }
        return this;
    }

    internal DebugRoomBuilder ClearBox(int x0, int y0, int z0, int x1, int y1, int z1) =>
        FillBox(x0, y0, z0, x1, y1, z1, BlockId.Air);

    /// <summary>Builds a sunlit open-air courtyard with bedrock foundation, paved floor, perimeter walls, and corner lamps.</summary>
    internal DebugRoomBuilder AddCourtyard(int x0, int z0, int x1, int z1, BlockId floorBlock, BlockId wallBlock, int wallHeight = 4)
    {
        FillBox(x0, 0, z0, x1, 0, z1, BlockId.Bedrock);
        FillBox(x0, 1, z0, x1, 1, z1, floorBlock);
        int topY = 1 + wallHeight;
        FillBox(x0, 2, z0, x1, topY, z0, wallBlock);
        FillBox(x0, 2, z1, x1, topY, z1, wallBlock);
        FillBox(x0, 2, z0, x0, topY, z1, wallBlock);
        FillBox(x1, 2, z0, x1, topY, z1, wallBlock);
        Set(x0 + 1, topY, z0 + 1, BlockId.Lamp);
        Set(x1 - 1, topY, z0 + 1, BlockId.Lamp);
        Set(x0 + 1, topY, z1 - 1, BlockId.Lamp);
        Set(x1 - 1, topY, z1 - 1, BlockId.Lamp);
        return this;
    }

    /// <summary>Places a flat or sloped reflective ice sheet with matching collision and ice footing sensor.</summary>
    internal DebugRoomBuilder AddIceSheet(float minX, float minZ, float maxX, float maxZ, float startSurfaceY,
        float? endSurfaceY = null, bool slopesAlongZ = true, string label = "Ice")
    {
        iceSheets.Add(new DebugRoomIceSheet(minX, minZ, maxX, maxZ, startSurfaceY, endSurfaceY ?? startSurfaceY, slopesAlongZ, label));
        return this;
    }

    /// <summary>Registers an explicit wet-footing zone in room-local coordinates.</summary>
    internal DebugRoomBuilder AddWetZone(float minX, float minY, float minZ, float maxX, float maxY, float maxZ,
        string source = "wet-rock")
    {
        footingZones.Add(new DebugRoomFootingZone(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ), FootingKind.Wet, source));
        return this;
    }

    /// <summary>Fills a box of Ancient masonry cells that carry <see cref="MaterialHardness.Unbreakable"/>.</summary>
    internal DebugRoomBuilder AddAncientMasonry(int x0, int y0, int z0, int x1, int y1, int z1,
        BlockId visualBlock = BlockId.Brick, string label = "Ancient masonry")
    {
        int ax0 = Math.Max(0, Math.Min(x0, x1)), ax1 = Math.Min(sizeX - 1, Math.Max(x0, x1));
        int ay0 = Math.Max(0, Math.Min(y0, y1)), ay1 = Math.Min(sizeY - 1, Math.Max(y0, y1));
        int az0 = Math.Max(0, Math.Min(z0, z1)), az1 = Math.Min(sizeZ - 1, Math.Max(z0, z1));
        for (int z = az0; z <= az1; z++)
        for (int y = ay0; y <= ay1; y++)
        for (int x = ax0; x <= ax1; x++)
        {
            cells[(((z * sizeY) + y) * sizeX) + x] = visualBlock;
            ancientMasonry[(x, y, z)] = label;
        }
        return this;
    }

    internal DebugRoomBuilder AddMarker(Vector3 position, string label, Color color)
    {
        markers.Add(new DebugRoomMarker(position, label, color));
        return this;
    }

    internal DebugRoomBuilder AddZoneBox(Vector3 min, Vector3 max, string label, Color color)
    {
        zoneBoxes.Add(new DebugRoomZoneBox(min, max, label, color));
        return this;
    }

    internal DebugRoomBuilder AddLight(Vector3 position, Color color, float intensity = 4f, float range = 18f)
    {
        lights.Add(new DebugRoomLight(position, color, intensity, range));
        return this;
    }

    /// <summary>Builds a roofed cave chamber with bedrock foundation, stone floor, walls, and ceiling (#10173).</summary>
    internal DebugRoomBuilder AddEnclosedChamber(int x0, int z0, int x1, int z1, BlockId floorBlock, BlockId wallBlock, int ceilingHeight = 8)
    {
        FillBox(x0, 0, z0, x1, 0, z1, BlockId.Bedrock);
        FillBox(x0, 1, z0, x1, 1, z1, floorBlock);
        int ceilY = 2 + ceilingHeight;
        FillBox(x0, 2, z0, x1, ceilY, z0, wallBlock);
        FillBox(x0, 2, z1, x1, ceilY, z1, wallBlock);
        FillBox(x0, 2, z0, x0, ceilY, z1, wallBlock);
        FillBox(x1, 2, z0, x1, ceilY, z1, wallBlock);
        FillBox(x0, ceilY, z0, x1, ceilY, z1, wallBlock);
        return this;
    }

    /// <summary>Adds a stirrable volumetric mist region in room-local coordinates (#10173).</summary>
    internal DebugRoomBuilder AddMistRegion(
        Vector3 centre,
        Vector3 halfExtents,
        float density = 0.28f,
        Vector3? albedo = null,
        Vector3? glow = null,
        Vector3? current = null,
        float yawDegrees = 0f,
        float cellMetres = 1.0f,
        float settleSeconds = 6.0f)
    {
        mistRegions.Add(new DebugRoomMistRegion(
            centre,
            halfExtents,
            yawDegrees,
            density,
            albedo ?? new Vector3(0.45f, 0.48f, 0.52f),
            glow ?? new Vector3(0f, 0.11f, 0.12f),
            current ?? new Vector3(0.18f, 0f, 0.08f),
            cellMetres,
            SettleSeconds: settleSeconds));
        return this;
    }

    /// <summary>Declares a creature (e.g. <c>fade-ribbon</c>, <c>needle-mouth</c>, <c>gulper</c>) spawned when entering the room (#10173).</summary>
    internal DebugRoomBuilder AddCreatureSpawn(string kindId, Vector3 feet, int count = 1, string startState = "default")
    {
        creatureSpawns.Add(new DebugRoomCreatureSpawn(kindId, feet, count, startState));
        return this;
    }

    /// <summary>Places an interactive E-to-press console button on a stone pedestal in room-local coordinates.</summary>
    internal DebugRoomBuilder AddButton(string id, string action, Vector3 position, Color capColor, string prompt, string label)
    {
        buttons.Add(new DebugRoomButton(id, action, position, capColor, prompt, label));
        return this;
    }

    /// <summary>Configures passive wandering bounds for arena creatures inside this debug room.</summary>
    internal DebugRoomBuilder SetWanderArea(Vector2 min, Vector2 max, bool passiveByDefault = true)
    {
        wanderArea = new DebugRoomWanderArea(min, max, passiveByDefault);
        return this;
    }

    internal DebugRoomBlueprint Build(Vector3 spawnFeet, float spawnYawDegrees = 0f, float spawnPitchDegrees = -10f) =>
        new(sizeX, sizeY, sizeZ, cells, ancientMasonry, iceSheets, footingZones, markers, zoneBoxes, lights,
            mistRegions, creatureSpawns, buttons, wanderArea, spawnFeet, spawnYawDegrees, spawnPitchDegrees);
}
