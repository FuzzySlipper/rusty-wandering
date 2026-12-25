using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Product-owned catalog of small artificial debug rooms. Every entry declared here is automatically
/// surfaced in the Title Screen Debug Menu, Pause Menu Debug Menu, <c>debug.start.launch</c>, and
/// <c>craft.debugroom.*</c> commands.
/// </summary>
internal static class DebugRoomCatalog
{
    internal const string FootingLabId = "footing-lab";
    internal const string HardnessLabId = "hardness-lab";
    internal const string LineLabId = "line-lab";
    internal const string CombatLabId = "combat-lab";

    internal static readonly DebugRoomSpec FootingLab = new(
        Id: FootingLabId,
        Label: "Footing & Slip Lab (#11275)",
        Description: "Compact 4-lane arena: dry stone control, flat ice sheet, gentle ice ramp, and wet cave rock side-by-side.",
        SurfaceMode: VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        BuildBlueprint: BuildFootingLab);

    internal static readonly DebugRoomSpec HardnessLab = new(
        Id: HardnessLabId,
        Label: "Material Hardness Lab (#11289)",
        Description: "Editable 5-bay workshop: soft earth (H=1), timber (H=2), stone (H=3), Ancient masonry & sealed gate (H=∞), and bedrock (H=∞).",
        SurfaceMode: VoxelSurfaceMode.GreedyCubes,
        AllowEditing: true,
        BuildBlueprint: BuildHardnessLab);

    internal static readonly DebugRoomSpec LineLab = new(
        Id: LineLabId,
        Label: "Guideline & Mist Sump Lab (#10173)",
        Description: "Controlled mist sump arena: anchor & lay Verlet guideline (craft.guideline.toggle), test tug/fray/sever physics against live fade-ribbons (J to drive off), and cross to secure.",
        SurfaceMode: VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        BuildBlueprint: BuildLineLab);

    internal static readonly DebugRoomSpec CombatLab = new(
        Id: CombatLabId,
        Label: "Combat Test Arena",
        Description: "Sunlit melee range with headless Parahuman FPS arms, weapon rack (1-4 / LMB / J), passive wandering targets (ignore player by default), and E-to-press spawn/AI console buttons.",
        SurfaceMode: VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        BuildBlueprint: BuildCombatLab);

    internal static readonly IReadOnlyList<DebugRoomSpec> All =
    [
        FootingLab,
        HardnessLab,
        LineLab,
        CombatLab,
    ];

    internal static DebugRoomSpec? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string needle = id.Trim();
        for (int i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i].Id, needle, StringComparison.OrdinalIgnoreCase))
                return All[i];
        }

        return null;
    }

    private static DebugRoomBlueprint BuildFootingLab()
    {
        // 48 x 16 x 48 m courtyard with 4 parallel 30 m test lanes running along -Z (z = 38 down to 8).
        DebugRoomBuilder room = new(48, 16, 48);
        room.AddCourtyard(1, 1, 46, 46, BlockId.Paving, BlockId.Cobblestone, wallHeight: 5);

        Color dryColor = new(0.92f, 0.88f, 0.72f, 1f);
        Color iceColor = new(0.55f, 0.88f, 1.0f, 1f);
        Color wetColor = new(0.45f, 0.78f, 0.62f, 1f);

        // Lane 1 (x = 5..10): Dry cobblestone control lane.
        room.FillBox(5, 1, 8, 10, 1, 38, BlockId.Cobblestone);
        room.AddMarker(new Vector3(8f, 4.0f, 36.5f), "1. DRY STONE (NORMAL)", dryColor);
        room.AddZoneBox(new Vector3(5f, 2f, 8f), new Vector3(11f, 2.15f, 39f), "Dry control", dryColor);

        // Lane 2 (x = 14..19): Flat reflective ice sheet at y = 2.0 flush with the paving apron.
        room.ClearBox(14, 1, 8, 19, 1, 38);
        room.FillBox(14, 0, 8, 19, 0, 38, BlockId.CaveLimestone);
        room.AddIceSheet(14f, 8f, 20f, 39f, startSurfaceY: 2.0f, label: "Flat ice sheet");
        room.AddMarker(new Vector3(17f, 4.0f, 36.5f), "2. FLAT ICE SHEET (SLIDE)", iceColor);
        room.AddZoneBox(new Vector3(14f, 2f, 8f), new Vector3(20f, 2.2f, 39f), "Ice sheet", iceColor);

        // Lane 3 (x = 23..28): Gentle ice ramp (~12° slope: rises 3 m over 14 m from z=30 to z=16) onto an upper terrace.
        room.ClearBox(23, 1, 16, 28, 1, 38);
        room.FillBox(23, 0, 16, 28, 0, 38, BlockId.CaveLimestone);
        // Flat ice run-in (z = 30..39 at y = 2.0), sloped ice ramp (z = 16..30, y = 5.0 down to 2.0), upper ice terrace (z = 8..16 at y = 5.0).
        room.FillBox(23, 1, 8, 28, 4, 15, BlockId.Stone);
        room.AddIceSheet(23f, 30f, 29f, 39f, startSurfaceY: 2.0f, label: "Ice ramp approach");
        room.AddIceSheet(23f, 16f, 29f, 30f, startSurfaceY: 5.0f, endSurfaceY: 2.0f, slopesAlongZ: true, label: "Ice slope (~12 deg)");
        room.AddIceSheet(23f, 8f, 29f, 16f, startSurfaceY: 5.0f, label: "Upper ice terrace");
        room.AddMarker(new Vector3(26f, 4.2f, 36.5f), "3. ICE RAMP (~12 DEG)", iceColor);
        room.AddMarker(new Vector3(26f, 6.8f, 12f), "UPPER ICE TERRACE", iceColor);

        // Lane 4 (x = 32..37): Wet cave rock (WashedRock, SlimyRock, Flowstone) + explicit wet footing zone.
        room.FillBox(32, 1, 28, 37, 1, 38, BlockId.WashedRock);
        room.FillBox(32, 1, 18, 37, 1, 27, BlockId.SlimyRock);
        room.FillBox(32, 1, 8, 37, 1, 17, BlockId.Flowstone);
        room.AddWetZone(32f, 1.5f, 8f, 38f, 3.0f, 39f, source: "wet-rock");
        room.AddMarker(new Vector3(35f, 4.0f, 36.5f), "4. WET CAVE ROCK (SLIGHT SLIP)", wetColor);
        room.AddZoneBox(new Vector3(32f, 2f, 8f), new Vector3(38f, 2.15f, 39f), "Wet rock", wetColor);

        // 5 m distance marker posts along lane dividers so slide & braking distances read at a glance.
        for (int z = 38; z >= 8; z -= 5)
        {
            int dist = 38 - z;
            room.Set(12, 2, z, BlockId.Planks);
            room.Set(21, 2, z, BlockId.Planks);
            room.Set(30, 2, z, BlockId.Planks);
            if (dist % 10 == 0)
            {
                room.Set(12, 3, z, BlockId.Lamp);
                room.Set(30, 3, z, BlockId.Lamp);
                room.AddMarker(new Vector3(12.5f, 4.2f, z + 0.5f), $"{dist}m", dryColor);
            }
        }

        // Warm overhead fill lights so the test lanes read clearly regardless of time of day.
        room.AddLight(new Vector3(24f, 9f, 36f), new Color(1f, 0.95f, 0.86f, 1f), intensity: 6f, range: 36f);
        room.AddLight(new Vector3(24f, 9f, 18f), new Color(0.92f, 0.96f, 1f, 1f), intensity: 6f, range: 36f);

        return room.Build(spawnFeet: new Vector3(21.5f, 2.0f, 42.5f), spawnYawDegrees: 0f, spawnPitchDegrees: -12f);
    }

    private static DebugRoomBlueprint BuildHardnessLab()
    {
        // 32 x 16 x 32 m editable workshop with 5 side-by-side material bays facing the spawn.
        DebugRoomBuilder room = new(32, 16, 32);
        room.AddCourtyard(1, 1, 30, 30, BlockId.Paving, BlockId.Cobblestone, wallHeight: 5);

        Color softColor = new(0.76f, 0.62f, 0.42f, 1f);
        Color timberColor = new(0.86f, 0.68f, 0.36f, 1f);
        Color stoneColor = new(0.75f, 0.78f, 0.82f, 1f);
        Color ancientColor = new(0.95f, 0.42f, 0.32f, 1f);
        Color bedrockColor = new(0.62f, 0.56f, 0.72f, 1f);

        // Bay 1 (x = 3..5, z = 11..13): Soft earth (Hardness 1: Dirt, Sand, Gravel).
        room.FillBox(3, 2, 11, 5, 2, 13, BlockId.Dirt);
        room.FillBox(3, 3, 11, 5, 3, 13, BlockId.Sand);
        room.FillBox(3, 4, 11, 5, 4, 13, BlockId.Gravel);
        room.AddMarker(new Vector3(4.5f, 5.7f, 12.5f), "1. SOFT EARTH (H=1)", softColor);

        // Bay 2 (x = 8..10, z = 11..13): Timber (Hardness 2: Log, Planks).
        room.FillBox(8, 2, 11, 10, 3, 13, BlockId.Log);
        room.FillBox(8, 4, 11, 10, 4, 13, BlockId.Planks);
        room.AddMarker(new Vector3(9.5f, 5.7f, 12.5f), "2. TIMBER (H=2)", timberColor);

        // Bay 3 (x = 13..15, z = 11..13): Natural stone (Hardness 3: Stone, Cobblestone, CaveLimestone).
        room.FillBox(13, 2, 11, 15, 2, 13, BlockId.Stone);
        room.FillBox(13, 3, 11, 15, 3, 13, BlockId.Cobblestone);
        room.FillBox(13, 4, 11, 15, 4, 13, BlockId.CaveLimestone);
        room.AddMarker(new Vector3(14.5f, 5.7f, 12.5f), "3. STONE (H=3)", stoneColor);

        // Bay 4 (x = 18..22, z = 11..13): Ancient masonry surround + recessed sealed tower gate shell (H=∞),
        // with a diggable dirt breach pile beside the doorway so players can dig earth right off the Ancient wall.
        room.AddAncientMasonry(18, 2, 11, 22, 5, 13, BlockId.Brick, label: "Ancient tower masonry");
        // Cut doorway recess on the +Z (front) face and set the recessed sealed gate shell at z=12.
        room.ClearBox(19, 2, 13, 21, 4, 13);
        room.AddAncientMasonry(19, 2, 12, 21, 4, 12, BlockId.Cobblestone, label: "Ancient tower gate");
        // Diggable breach dirt hugging the right cheek of the doorway.
        room.FillBox(21, 2, 14, 22, 3, 14, BlockId.Dirt);
        room.AddMarker(new Vector3(20.5f, 6.4f, 12.5f), "4. ANCIENT MASONRY & SEALED GATE (H=INF)", ancientColor);
        room.AddZoneBox(new Vector3(18f, 2f, 11f), new Vector3(23f, 6f, 14f), "Ancient masonry", ancientColor);

        // Bay 5 (x = 25..27, z = 11..13): Bedrock monolith (Hardness ∞).
        room.FillBox(25, 2, 11, 27, 4, 13, BlockId.Bedrock);
        room.AddMarker(new Vector3(26.5f, 5.7f, 12.5f), "5. BEDROCK (H=INF)", bedrockColor);

        // Overhead workshop lights + helper marker.
        room.AddMarker(new Vector3(16f, 4.5f, 17.5f), "EQUIP PICKAXE & LMB/J TO DIG · craft.dig.strength <soft|timber|pick> · craft.debugroom.reset", stoneColor);
        room.AddLight(new Vector3(16f, 9f, 18f), new Color(1f, 0.96f, 0.88f, 1f), intensity: 6f, range: 30f);

        return room.Build(spawnFeet: new Vector3(16.0f, 2.0f, 22.5f), spawnYawDegrees: 0f, spawnPitchDegrees: -8f);
    }

    private static DebugRoomBlueprint BuildLineLab()
    {
        // 48 x 16 x 64 m enclosed cave chamber: Near Safe Bank (z=47..61), Mist Sump Crossing (z=16..46) with
        // two stone guide pillars and two live fade-ribbons, and Far Safe Bank (z=2..15).
        DebugRoomBuilder room = new(48, 16, 64);
        room.AddEnclosedChamber(1, 1, 46, 62, BlockId.CaveLimestone, BlockId.Stone, ceilingHeight: 9);

        Color nearColor = new(0.96f, 0.84f, 0.52f, 1f);
        Color mistColor = new(0.42f, 0.86f, 0.90f, 1f);
        Color farColor = new(0.55f, 0.96f, 0.74f, 1f);

        // Near Safe Bank (z = 48..61): paved staging bank outside the mist, with warm entry lamps.
        room.FillBox(6, 1, 48, 41, 1, 61, BlockId.Paving);
        room.Set(18, 2, 48, BlockId.Cobblestone);
        room.Set(18, 3, 48, BlockId.Lamp);
        room.Set(30, 2, 48, BlockId.Cobblestone);
        room.Set(30, 3, 48, BlockId.Lamp);
        room.AddLight(new Vector3(24f, 7.5f, 54f), new Color(1.0f, 0.90f, 0.72f, 1f), intensity: 5.5f, range: 22f);
        room.AddMarker(new Vector3(24f, 4.6f, 49.5f), "1. NEAR SAFE BANK · craft.line.toggle TO ANCHOR & LAY LINE", nearColor);
        room.AddZoneBox(new Vector3(6f, 2f, 48f), new Vector3(42f, 2.15f, 61f), "Near safe bank", nearColor);

        // Mist Sump Crossing (z = 16..46, x = 6..42): volumetric stirrable fog region + 2 offset stone guide pillars
        // so the rope wraps naturally around obstacles and tests corner piton pinning.
        room.FillBox(18, 2, 34, 20, 10, 36, BlockId.CaveLimestone);
        room.FillBox(28, 2, 24, 30, 10, 26, BlockId.CaveLimestone);
        // Subtle wet-washed edges along the sump walls.
        room.FillBox(2, 1, 16, 5, 1, 46, BlockId.WashedRock);
        room.FillBox(42, 1, 16, 45, 1, 46, BlockId.WashedRock);

        room.AddMistRegion(
            centre: new Vector3(24f, 4.75f, 31f),
            halfExtents: new Vector3(22.5f, 3.0f, 15f),
            density: 0.28f,
            albedo: new Vector3(0.44f, 0.49f, 0.54f),
            glow: new Vector3(0.0f, 0.11f, 0.12f),
            current: new Vector3(0.16f, 0f, 0.06f),
            cellMetres: 1.0f,
            settleSeconds: 6.0f);
        // Low dim ambient fill inside the mist chamber so silhouettes, frayed rope, and coalescing ribbons read clearly.
        room.AddLight(new Vector3(24f, 8.5f, 31f), new Color(0.55f, 0.75f, 0.82f, 1f), intensity: 2.2f, range: 28f);
        room.AddMarker(new Vector3(24f, 5.2f, 31f), "2. MIST SUMP · FADE-RIBBONS GNAW LINE · STRIKE TO DRIVE OFF", mistColor);
        room.AddZoneBox(new Vector3(2f, 2f, 16f), new Vector3(46f, 7.75f, 46f), "Mist sump", mistColor);

        // Live fade-ribbons patrolling the mist flanks (never leave mist; converge on exposed guideline).
        room.AddCreatureSpawn("fade-ribbon", new Vector3(33.0f, 2.0f, 35.0f), count: 1, startState: "idle");
        room.AddCreatureSpawn("fade-ribbon", new Vector3(15.0f, 2.0f, 24.0f), count: 1, startState: "idle");

        // Far Safe Bank (z = 3..14): dry paved refuge outside the mist — reaching it auto-secures the line!
        room.FillBox(6, 1, 3, 41, 1, 14, BlockId.Paving);
        room.Set(18, 2, 14, BlockId.Cobblestone);
        room.Set(18, 3, 14, BlockId.Lamp);
        room.Set(30, 2, 14, BlockId.Cobblestone);
        room.Set(30, 3, 14, BlockId.Lamp);
        room.AddLight(new Vector3(24f, 7.5f, 9f), new Color(0.76f, 0.98f, 0.86f, 1f), intensity: 5.5f, range: 22f);
        room.AddMarker(new Vector3(24f, 4.6f, 13.0f), "3. FAR SAFE BANK · STEP HERE TO SECURE LINE", farColor);
        room.AddZoneBox(new Vector3(6f, 2f, 3f), new Vector3(42f, 2.15f, 14f), "Far safe bank", farColor);

        return room.Build(spawnFeet: new Vector3(24.0f, 2.0f, 54.0f), spawnYawDegrees: 0f, spawnPitchDegrees: -8f);
    }

    private static DebugRoomBlueprint BuildCombatLab()
    {
        // 34 x 12 x 42 m sunlit enclosed courtyard modeled on rusty-riders' RangeScene:
        // raised-trim console deck along the south end (z = 31..39), open melee gallery (z = 3..30)
        // with 5 m distance stripes, passive wandering enemies ignoring the player by default, and
        // 7 E-to-press console pedestals along the firing/sparring line.
        DebugRoomBuilder room = new(34, 12, 42);
        room.AddCourtyard(1, 1, 32, 40, BlockId.Stone, BlockId.Cobblestone, wallHeight: 5);

        // Console apron along the south end (z = 31..39) where the player spawns facing -Z.
        room.FillBox(3, 1, 31, 30, 1, 39, BlockId.Paving);

        // 5 m / 10 m / 15 m / 20 m distance stripes across the arena floor for melee reach reads.
        Color stripeColor = new(0.88f, 0.84f, 0.72f, 1f);
        int[] stripeZ = [26, 21, 16, 11];
        for (int i = 0; i < stripeZ.Length; i++)
        {
            int z = stripeZ[i];
            int metres = (i + 1) * 5;
            room.FillBox(3, 1, z, 30, 1, z, BlockId.Paving);
            room.Set(3, 2, z, BlockId.Planks);
            room.Set(30, 2, z, BlockId.Planks);
            if (metres % 10 == 0)
            {
                room.Set(3, 3, z, BlockId.Lamp);
                room.Set(30, 3, z, BlockId.Lamp);
            }
            room.AddMarker(new Vector3(3.5f, 3.8f, z + 0.5f), $"{metres}m", stripeColor);
        }

        // Corner courtyard lamps + warm overhead fill so weapon silhouette and creatures read cleanly.
        room.Set(8, 2, 31, BlockId.Cobblestone);
        room.Set(8, 3, 31, BlockId.Lamp);
        room.Set(25, 2, 31, BlockId.Cobblestone);
        room.Set(25, 3, 31, BlockId.Lamp);
        room.AddLight(new Vector3(17f, 9f, 34f), new Color(1.0f, 0.96f, 0.88f, 1f), intensity: 6.5f, range: 30f);
        room.AddLight(new Vector3(17f, 9f, 16f), new Color(0.95f, 0.96f, 1.0f, 1f), intensity: 6.5f, range: 34f);

        // Passive wander zone: spawned enemies roam naturally and ignore the player by default.
        room.SetWanderArea(new Vector2(4.5f, 4.5f), new Vector2(29.5f, 27.5f), passiveByDefault: true);
        room.AddZoneBox(new Vector3(4.5f, 2.0f, 4.5f), new Vector3(29.5f, 2.18f, 27.5f), "Target gallery (passive by default)", new Color(0.55f, 0.90f, 0.65f, 1f));
        room.AddMarker(new Vector3(17f, 4.8f, 31.5f), "COMBAT CONSOLE · AIM & USE BUTTONS · 1-4 WEAPONS", new Color(0.96f, 0.88f, 0.56f, 1f));

        // 7 tactile console pedestals along z = 31.5 (spaced 2.2 m apart centered around x = 17.0).
        // Prompts store pure action text; CombatModule.FormatPrompt prepends the live Controls.Label(Use) (#12646 R12646-3).
        const float buttonZ = 31.5f;
        room.AddButton("respawn-pack", "respawn-pack", new Vector3(10.4f, 2.0f, buttonZ), new Color(0.90f, 0.28f, 0.24f, 1f), "Respawn Pack", "RESPAWN PACK");
        room.AddButton("spawn-gaunt", "spawn:gaunt", new Vector3(12.6f, 2.0f, buttonZ), new Color(0.92f, 0.54f, 0.22f, 1f), "Spawn Gaunt", "+ GAUNT");
        room.AddButton("spawn-axe-beak", "spawn:axe-beak", new Vector3(14.8f, 2.0f, buttonZ), new Color(0.94f, 0.78f, 0.24f, 1f), "Spawn Axe-Beak", "+ AXE-BEAK");
        room.AddButton("spawn-drift-runner", "spawn:drift-runner", new Vector3(17.0f, 2.0f, buttonZ), new Color(0.46f, 0.84f, 0.34f, 1f), "Spawn Runner", "+ RUNNER");
        room.AddButton("toggle-aggro", "toggle-aggro", new Vector3(19.2f, 2.0f, buttonZ), new Color(0.24f, 0.82f, 0.76f, 1f), "Toggle Passive/Hostile AI", "AI PASSIVE / HOSTILE");
        room.AddButton("cycle-weapon", "cycle-weapon", new Vector3(21.4f, 2.0f, buttonZ), new Color(0.32f, 0.68f, 0.96f, 1f), "Next Weapon", "SWITCH WEAPON");
        room.AddButton("clear-all", "clear-all", new Vector3(23.6f, 2.0f, buttonZ), new Color(0.72f, 0.44f, 0.92f, 1f), "Clear & Heal", "CLEAR & HEAL");

        // Default mixed enemy pack standing in the courtyard gallery (passive & wandering by default).
        room.AddCreatureSpawn("gaunt", new Vector3(11.0f, 2.0f, 16.0f), count: 1, startState: "idle");
        room.AddCreatureSpawn("drift-runner", new Vector3(17.0f, 2.0f, 13.0f), count: 1, startState: "idle");
        room.AddCreatureSpawn("axe-beak", new Vector3(23.0f, 2.0f, 15.0f), count: 1, startState: "idle");
        room.AddCreatureSpawn("collector", new Vector3(15.0f, 2.0f, 9.0f), count: 1, startState: "idle");

        return room.Build(spawnFeet: new Vector3(17.0f, 2.0f, 36.2f), spawnYawDegrees: 0f, spawnPitchDegrees: -8f);
    }
}
