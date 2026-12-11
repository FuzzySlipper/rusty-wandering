using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>A kit piece's hanging sign: its own mesh, swung about its suspension point.</summary>
internal sealed record KitSign(string Mesh, string[] Materials, Vector3 Pivot, Vector3 Axis);

/// <summary>A building's wear overlay at one upkeep level (#11486): a mesh standing in the building's own frame, over it.</summary>
internal sealed record KitWear(string Mesh, string[] Materials);

/// <summary>
/// A mill's water wheel (#11487): its mesh turning about its axle (<see cref="Axle"/>, the building's frame, along <see cref="Axis"/>)
/// at <see cref="Spin"/> radians a second, and its pit (bearings, a race) standing still about the same axle. The kit builds them for
/// water <see cref="Radius"/> less <see cref="Dip"/> under the axle; the town lifts both to its own water.
/// </summary>
internal sealed record KitWheel(string Mesh, string[] Materials, string PitMesh, string[] PitMaterials, Vector3 Axle, Vector3 Axis,
    float Radius, float Dip, float Spin);

/// <summary>
/// One placeable piece of the town kit (authoring/tools/towns/export_kit.py), in its own frame: glTF Y-up, front
/// facing +Z. A building also has an entrance, a selection box and a sign. A market stall (#11406) is a <see cref="Counter"/>
/// building: its entrance is where the customer stands at its counter, not a doorway. A building with a <see cref="Space"/> has a
/// room an interior block fills, which leaves its <see cref="Clear"/> boxes (the keeper's place, a doorway) empty.
/// </summary>
internal sealed record KitPiece(string Key, string Kind, string Mesh, string[] Materials, Vector3 Min, Vector3 Max,
    Vector3[] Lamps, Vector3[] Chimneys, Vector3? Entrance = null, Vector3 SelectionCentre = default, Vector3 SelectionSize = default,
    KitSign? Sign = null, Vector3? Keeper = null, bool Counter = false, KitBox? Space = null, KitBox[]? ClearBoxes = null,
    SettlementKind[]? Settlements = null, Wealth[]? Wealths = null, IReadOnlyDictionary<Upkeep, KitWear>? Wear = null,
    KitWheel? Wheel = null)
{
    /// <summary>
    /// Whether it is a building lot (#11407): a plot staked out where a building is still to be raised, filling a lot slot
    /// (<see cref="TownBlock.LotType"/>) in a block that swaps with the block whose building stands there. No door, keeper or wear.
    /// </summary>
    internal bool Lot { get; init; }

    /// <summary>The places in its room an interior leaves empty.</summary>
    internal KitBox[] Clear => ClearBoxes ?? [];

    /// <summary>Whether the piece is built for a settlement type (#11468): a generated building names the types its palette set suits.</summary>
    internal bool Suits(SettlementKind kind) => Settlements is null || Settlements.Contains(kind);

    /// <summary>How many steps of wealth the piece stands from one it may be built for (#11486): 0 for a piece built for any.</summary>
    internal int WealthFrom(Wealth wealth) => Wealths is null ? 0 : Wealths.Min(built => Math.Abs((int)built - (int)wealth));
}

/// <summary>
/// A piece as a town's plan places it, in the town's frame (#11403); a service piece is kept by a keeper the traveller talks to at
/// its door (#11405). A pier reaches out over the water along its +X and is fitted to the measured shore when its town stands (#10004);
/// a mill's wheel (#11487) is stood at its town's water.
/// </summary>
internal sealed record TownPiece(string Piece, Vector3 At, float Yaw, string? Service, bool Pier = false, Upkeep Upkeep = Upkeep.Kept,
    StoodWheel? Wheel = null);

/// <summary>
/// A mill's wheel as its town stands it (#11487): its axle's height in the building's frame, over the town's water by the wheel's
/// radius less its dip, and whether it finds water under it to turn in.
/// </summary>
internal sealed record StoodWheel(float Height, bool Turns)
{
    /// <summary>Where its axle stands (world x, z) and the water's depth there, when it was read (m), for readouts.</summary>
    internal (double X, double Z, double Depth)? Water { get; init; }
}

/// <summary>Text that holds under some conditions (all of its tags), or always when it names none.</summary>
internal sealed record TownLine(string[] When, string Text);

/// <summary>One thing the traveller can ask for at a service: what it does and what is said.</summary>
internal sealed record ServiceChoice(string Key, string Action, string[] When, TownLine[] Label, TownLine[] Reply, string Detail,
    string Spent, string Full, double Nourishment, double Hours, string Item, int Allotment);

/// <summary>A kind of service a building offers: its names by settlement, its welcome and its choices.</summary>
internal sealed record ServiceDefinition(string Key, IReadOnlyDictionary<SettlementKind, string[]> Names, string Summary, string Role,
    TownLine[] Welcome, ServiceChoice[] Choices);

/// <summary>
/// Someone who keeps a service, with a portrait or none, and a figure at their door or none (#10027).
/// </summary>
internal sealed record TownPerson(string Name, TownPortrait? Portrait, TownFigure? Figure = null);

/// <summary>
/// A keeper's portrait: a rig-c bust the Engine poses live in the dialogue's frame (#10027), its resting and talking
/// clips, its texel in rig units, and the square of its plane the frame shows (lower-left corner and side, rig units).
/// </summary>
internal sealed record TownPortrait(string Rig, string Rest, string Talk, float TexelUnits, Vector2 FrameMinimum, float FrameUnits);

/// <summary>
/// A keeper standing at their door (#10027): a rig-c parts rig the Engine poses at runtime, its looping clip, its size
/// (metres per rig unit), the screen pixels a block of the grid the Engine cuts its smooth draw into, the poses a
/// second its clip steps at, and the colours each block takes the nearest of once lit (none keeps the blocks' own).
/// </summary>
internal sealed record TownFigure(string Rig, string Clip, float MetresPerUnit, uint PixelGrid, float PoseRate, Color[] Palette);

/// <summary>
/// The town content (#9895): the kit, the services and their people, the timber palettes, the town blocks (#11401) and the
/// hand-laid plans (#11403), all read from <c>content/game/towns</c>. A missing reference
/// between them is an authoring error and fails the read; a block's geometry is held by its validator
/// (<see cref="TownBlock.Problems"/>), which the Towns tests run over every block.
/// </summary>
internal sealed record TownContent(IReadOnlyDictionary<string, KitPiece> Kit,
    IReadOnlyDictionary<string, ServiceDefinition> Services, IReadOnlyDictionary<string, string> Outcomes, string Hint,
    IReadOnlyDictionary<string, TownPerson[]> People, IReadOnlyDictionary<string, IReadOnlyDictionary<string, Color>> Palettes)
{
    internal const string Root = "towns/";

    /// <summary>The town blocks by key (#11401).</summary>
    internal IReadOnlyDictionary<string, TownBlock> Blocks { get; init; } = new Dictionary<string, TownBlock>();

    /// <summary>Every block's sound turns and flips by variant key (#11403): what town plans lay.</summary>
    internal IReadOnlyDictionary<string, TownBlock> Variants { get; init; } = new Dictionary<string, TownBlock>();

    /// <summary>The interior blocks by key (#11406): what fills a building's room for its trade.</summary>
    internal IReadOnlyDictionary<string, TownInterior> Interiors { get; init; } = new Dictionary<string, TownInterior>();

    /// <summary>
    /// Each variant's swap group (#11407), by variant key: the other variants with its <see cref="TownBlock.SlotSignature"/>, in
    /// key order, any of which may replace it in a town (<see cref="TownDevelopment"/>). A variant that swaps with none is absent.
    /// </summary>
    internal IReadOnlyDictionary<string, string[]> SwapGroups { get; init; } = new Dictionary<string, string[]>();

    /// <summary>The hand-laid town plans (#11403), the start port's among them.</summary>
    internal IReadOnlyList<HandLaidPlan> HandLaid { get; init; } = [];

    /// <summary>The plans laid so far, by what each is laid from (<see cref="TownPlanner.For"/>): read on the terrain's workers too.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<PlanIdentity, TownPlan?> Plans { get; } = new();
    private const string KitPath = Root + "kit.json", ServicesPath = Root + "services.json";
    private const string PeoplePath = Root + "people.json", PalettesPath = Root + "palettes.json";
    /// <summary>The largest block the Engine cuts a parts rig's screen-pixel grid into (rusty-engine #10716).</summary>
    private const uint MaximumPixelGrid = 16;
    /// <summary>The most colours a parts rig's palette names (rusty-engine #10716).</summary>
    private const int MaximumPaletteColours = 256;
    private const int HexDigits = 16;

    internal static TownContent Read(ProductContent content)
    {
        Dictionary<string, KitPiece> kit = ReadKit(content);
        using JsonDocument services = JsonDocument.Parse(content.ReadText(ServicesPath));
        Dictionary<string, ServiceDefinition> definitions = services.RootElement.GetProperty("services").EnumerateObject()
            .ToDictionary(service => service.Name, service => ReadService(service.Name, service.Value));
        Dictionary<string, string> outcomes = services.RootElement.GetProperty("outcomes").EnumerateObject()
            .ToDictionary(outcome => outcome.Name, outcome => outcome.Value.GetString()!);
        string hint = services.RootElement.GetProperty("hint").GetString()!;
        using JsonDocument people = JsonDocument.Parse(content.ReadText(PeoplePath));
        Dictionary<string, TownPerson[]> keepers = people.RootElement.GetProperty("people").EnumerateObject().ToDictionary(
            service => service.Name, service => service.Value.GetProperty("keepers").EnumerateArray().Select(person => new TownPerson(
                person.GetProperty("name").GetString()!, ReadPortrait(person), ReadFigure(content, person))).ToArray());
        using JsonDocument palettes = JsonDocument.Parse(content.ReadText(PalettesPath));
        Dictionary<string, IReadOnlyDictionary<string, Color>> treatments = palettes.RootElement.GetProperty("palettes").EnumerateObject()
            .ToDictionary(palette => palette.Name, palette => (IReadOnlyDictionary<string, Color>)palette.Value.EnumerateObject()
                .ToDictionary(tint => tint.Name, tint => Colour(tint.Value)));

        Dictionary<string, TownBlock> blocks = TownBlock.ReadAll(content);
        Dictionary<string, TownInterior> interiors = TownInterior.ReadAll(content);
        TownContent read = new(kit, definitions, outcomes, hint, keepers, treatments)
        {
            Blocks = blocks,
            Interiors = interiors,
            Variants = TownPlanner.VariantsOf(blocks, kit, definitions.Keys, interiors),
            HandLaid = HandLaidPlan.ReadAll(content),
        };
        read = read with { SwapGroups = TownDevelopment.GroupsOf(read.Variants) };
        read.Check();
        return read;
    }

    private void Check()
    {
        foreach (TownBlock block in Blocks.Values)
        {
            foreach (string piece in block.Buildings.SelectMany(building => building.Fill).Concat(block.Pieces.Select(piece => piece.Piece)))
                if (!Kit.ContainsKey(piece)) throw new InvalidDataException($"Town block '{block.Key}' places unknown piece '{piece}'.");
            foreach (BlockBuilding building in block.Buildings)
                if (building.Service is string service && !Services.ContainsKey(service))
                    throw new InvalidDataException($"Town block '{block.Key}' offers unknown service '{service}'.");
            // A block authored to swap in (#11407) keeps the slots, sides and ground of the block it swaps with.
            if (block.SwapOf is string of && (!Blocks.TryGetValue(of, out TownBlock? swapped) || swapped.SlotSignature != block.SlotSignature))
                throw new InvalidDataException($"Town block '{block.Key}' swaps with '{of}', which is not a block with its sides, ground and building slots.");
        }

        foreach (TownInterior interior in Interiors.Values)
        {
            foreach (InteriorPiece piece in interior.Pieces)
                if (!Kit.ContainsKey(piece.Piece)) throw new InvalidDataException($"Town interior '{interior.Key}' places unknown piece '{piece.Piece}'.");
            if (!Services.ContainsKey(interior.Trade)) throw new InvalidDataException($"Town interior '{interior.Key}' is for unknown trade '{interior.Trade}'.");
        }

        foreach (string service in Services.Keys)
            if (!People.TryGetValue(service, out TownPerson[]? keepers) || keepers.Length == 0)
                throw new InvalidDataException($"Town service '{service}' has nobody to keep it.");

        foreach (TownPerson person in People.Values.SelectMany(keepers => keepers))
            if (person.Figure is { } figure && (figure.MetresPerUnit <= 0 || figure.PixelGrid is 0 or > MaximumPixelGrid || figure.PoseRate < 0))
                throw new InvalidDataException($"Town keeper '{person.Name}' has a door figure without a positive size, a pixel grid of 1 to {MaximumPixelGrid} or a pose rate.");
            else if (person.Figure is { } paletted && paletted.Palette.Length > MaximumPaletteColours)
                throw new InvalidDataException($"Town keeper '{person.Name}' has a door palette of more than {MaximumPaletteColours} colours.");
            else if (person.Portrait is { } portrait && (portrait.TexelUnits <= 0 || portrait.FrameUnits <= 0))
                throw new InvalidDataException($"Town keeper '{person.Name}' has a portrait without a positive texel and frame.");
    }

    private static Dictionary<string, KitPiece> ReadKit(ProductContent content)
    {
        using JsonDocument document = JsonDocument.Parse(content.ReadText(KitPath));
        return document.RootElement.GetProperty("pieces").EnumerateObject().ToDictionary(entry => entry.Name, entry =>
        {
            JsonElement piece = entry.Value;
            JsonElement bounds = piece.GetProperty("bounds");
            KitPiece read = new(entry.Name, piece.GetProperty("kind").GetString()!, piece.GetProperty("mesh").GetString()!,
                Strings(piece.GetProperty("materials")), Vector(bounds.GetProperty("min")), Vector(bounds.GetProperty("max")),
                Vectors(piece.GetProperty("lamps")), Vectors(piece.GetProperty("chimneys")));
            if (piece.TryGetProperty("entrance", out JsonElement entrance))
            {
                JsonElement selection = piece.GetProperty("selection");
                read = read with
                {
                    Entrance = Vector(entrance),
                    SelectionCentre = Vector(selection.GetProperty("centre")),
                    SelectionSize = Vector(selection.GetProperty("size")),
                };
            }

            if (piece.TryGetProperty("keeper", out JsonElement keeper)) read = read with { Keeper = Vector(keeper) };
            if (piece.TryGetProperty("lot", out JsonElement lot) && lot.GetBoolean()) read = read with { Lot = true };
            if (piece.TryGetProperty("counter", out JsonElement counter) && counter.GetBoolean()) read = read with { Counter = true };
            if (piece.TryGetProperty("space", out JsonElement space)) read = read with { Space = Box(space) };
            if (piece.TryGetProperty("settlements", out JsonElement settlements))
                read = read with { Settlements = [.. settlements.EnumerateArray().Select(kind => Enum.Parse<SettlementKind>(kind.GetString()!))] };
            if (piece.TryGetProperty("wealth", out JsonElement wealth))
                read = read with { Wealths = [.. wealth.EnumerateArray().Select(step => Enum.Parse<Wealth>(step.GetString()!, ignoreCase: true))] };
            if (piece.TryGetProperty("wear", out JsonElement wear))
                read = read with
                {
                    Wear = wear.EnumerateObject().ToDictionary(level => Enum.Parse<Upkeep>(level.Name, ignoreCase: true),
                        level => new KitWear(level.Value.GetProperty("mesh").GetString()!, Strings(level.Value.GetProperty("materials")))),
                };
            if (piece.TryGetProperty("clear", out JsonElement clear)) read = read with { ClearBoxes = [.. clear.EnumerateArray().Select(Box)] };
            if (piece.TryGetProperty("wheel", out JsonElement wheel))
            {
                JsonElement pit = wheel.GetProperty("pit");
                read = read with
                {
                    Wheel = new(wheel.GetProperty("mesh").GetString()!, Strings(wheel.GetProperty("materials")), pit.GetProperty("mesh").GetString()!,
                        Strings(pit.GetProperty("materials")), Vector(wheel.GetProperty("axle")), Vector3.Normalize(Vector(wheel.GetProperty("axis"))),
                        wheel.GetProperty("radius").GetSingle(), wheel.GetProperty("dip").GetSingle(), wheel.GetProperty("spin").GetSingle()),
                };
            }

            if (piece.TryGetProperty("sign", out JsonElement sign))
                read = read with
                {
                    Sign = new(sign.GetProperty("mesh").GetString()!, Strings(sign.GetProperty("materials")),
                        Vector(sign.GetProperty("pivot")), Vector3.Normalize(Vector(sign.GetProperty("axis")))),
                };
            return read;
        });
    }

    private static KitBox Box(JsonElement box) => new(Vector(box.GetProperty("min")), Vector(box.GetProperty("max")));

    private static ServiceDefinition ReadService(string key, JsonElement service) => new(key,
        service.GetProperty("names").EnumerateObject().ToDictionary(names => Enum.Parse<SettlementKind>(names.Name), names => Strings(names.Value)),
        service.GetProperty("summary").GetString()!, service.GetProperty("role").GetString()!, Lines(service.GetProperty("welcome")),
        [.. service.GetProperty("choices").EnumerateArray().Select(choice => new ServiceChoice(
            choice.GetProperty("key").GetString()!, choice.GetProperty("action").GetString()!,
            choice.TryGetProperty("when", out JsonElement when) ? Strings(when) : [],
            Lines(choice.GetProperty("label")), Lines(choice.GetProperty("reply")), choice.GetProperty("detail").GetString()!,
            Optional(choice, "spent") ?? "", Optional(choice, "full") ?? "", Number(choice, "nourishment"), Number(choice, "hours"),
            Optional(choice, "item") ?? "", choice.TryGetProperty("allotment", out JsonElement allotment) ? allotment.GetInt32() : 0))]);

    private static TownLine[] Lines(JsonElement lines) => [.. lines.EnumerateArray().Select(line => new TownLine(
        line.TryGetProperty("when", out JsonElement when) ? Strings(when) : [], line.GetProperty("text").GetString()!))];

    /// <summary>A portrait is an object naming its rig, rest and talk clips, texel and frame <c>[x, y, side]</c>, or absent.</summary>
    private static TownPortrait? ReadPortrait(JsonElement person)
    {
        if (!person.TryGetProperty("portrait", out JsonElement portrait)) return null;
        JsonElement frame = portrait.GetProperty("frame");
        return new(portrait.GetProperty("rig").GetString()!, portrait.GetProperty("rest").GetString()!, portrait.GetProperty("talk").GetString()!,
            Number(portrait, "texel"), Point(frame), frame[2].GetSingle());
    }

    /// <summary>A door figure is an object naming its rig, clip, metres per rig unit, pixel grid, pose rate and, optionally,
    /// a palette file of sRGB hex colours, or absent.</summary>
    private static TownFigure? ReadFigure(ProductContent content, JsonElement person) => person.TryGetProperty("figure", out JsonElement figure)
        ? new(figure.GetProperty("rig").GetString()!, figure.GetProperty("clip").GetString()!, Number(figure, "metresPerUnit"),
            figure.GetProperty("pixelGrid").GetUInt32(), Number(figure, "poseRate"),
            Optional(figure, "palette") is string palette ? ReadPalette(content, palette) : [])
        : null;

    /// <summary>A figure's palette: a file whose "colours" are sRGB hex strings ("#rrggbb").</summary>
    private static Color[] ReadPalette(ProductContent content, string path)
    {
        using JsonDocument palette = JsonDocument.Parse(content.ReadText(path));
        return [.. palette.RootElement.GetProperty("colours").EnumerateArray()
            .Select(colour => Color.FromSrgbHex(Convert.ToInt32(colour.GetString()!.TrimStart('#'), HexDigits)))];
    }

    private static string? Optional(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static float Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) ? value.GetSingle() : 0;

    private static string[] Strings(JsonElement values) => [.. values.EnumerateArray().Select(value => value.GetString()!)];

    private static Vector3 Vector(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());

    private static Vector3[] Vectors(JsonElement values) => [.. values.EnumerateArray().Select(Vector)];

    private static Vector2 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle());

    private static Color Colour(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle());
}
