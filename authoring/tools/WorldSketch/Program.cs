using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using WorldSketch;

// WorldSketch (#11494): sketches Wandering Years' whole globe from a world design, for planning only. Usage is in
// README.md beside this file.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string root = RepositoryRoot();
string designPath = Path.Combine(root, "authoring/tools/WorldSketch/designs/wandering-globe.json");
int? seedOverride = null, widthOverride = null, randomOverride = null;
double? radiusOverride = null, freedomOverride = null;
string? outDir = null;
string? namesPath = null;
string? checkNames = null;
int scale = 2;
int detailWidth = 0;
// The detailed globe's cells are smaller, so its slopes are steeper than the sketch's; its hillshade is gentler.
const double DetailExaggeration = 10;
bool noPeninsula = false;
for (int k = 0; k < args.Length; k++)
{
    string Next() => k + 1 < args.Length ? args[++k] : throw new ArgumentException($"{args[k]} needs a value.");
    switch (args[k])
    {
        case "--design": designPath = Next(); break;
        case "--seed": seedOverride = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--width": widthOverride = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--radius": radiusOverride = double.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--random": randomOverride = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--scale": scale = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--out": outDir = Next(); break;
        case "--freedom": freedomOverride = double.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--detail": detailWidth = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--no-peninsula": noPeninsula = true; break;
        case "--names": namesPath = Next(); break;
        case "--check-names": checkNames = Next(); break;
        case "-h" or "--help":
            Console.WriteLine("worldsketch [--design FILE|none] [--names FILE|none] [--seed N] [--width N] [--radius KM] [--random N] [--scale N] [--detail N] [--freedom 0-2] [--no-peninsula] [--out DIR]");
            Console.WriteLine("worldsketch [--design FILE] --check-names FILE   (checks a names file against the design; prints {\"problems\": [...]})");
            return 0;
        default: throw new ArgumentException($"Unknown argument {args[k]} (try --help).");
    }
}

Stopwatch clock = Stopwatch.StartNew();
(int Width, int Height)? detailGrid = null;
WorldDesign design = designPath == "none"
    ? new WorldDesign { Name = "random", Random = new DesignRandom { Count = 5 } }
    : WorldDesign.Load(Path.IsPathRooted(designPath) ? designPath : Path.Combine(Environment.CurrentDirectory, designPath));
if (radiusOverride is { } radius) design = design with { RadiusKm = radius };
if (freedomOverride is { } freedom) design = design with { Freedom = Math.Clamp(freedom, 0, ReliefModel.MaxFreedom) };
if (widthOverride is { } width) design = design with { Width = width - (width % 2) };
if (noPeninsula) design = design with { Peninsula = null, Sites = [.. design.Sites.Where(s => s.Design is null)], Chaos = design.Chaos with { Wards = [] } };
if (randomOverride is { } count) design = design with { Random = (design.Random ?? new DesignRandom()) with { Count = count } };
int seed = seedOverride ?? design.Seed;
if (seedOverride is not null && design.Random is { Seed: not null } fixedRandom) design = design with { Random = fixedRandom with { Seed = null } };

Grid grid = new(design.Width, design.RadiusKm);
List<string> notes = [];
List<(string Stage, double Seconds)> stages = [];
double last = 0;
void Stage(string name)
{
    stages.Add((name, clock.Elapsed.TotalSeconds - last));
    last = clock.Elapsed.TotalSeconds;
}

// The names (#11520): --names, else the design's own names file; "none" keeps the design names.
string? namesFile = namesPath ?? design.Names;
if (checkNames is not null)
{
    // Studio's data editor asks this before it saves the names file: it reads as the sketch reads it and names what the design has.
    List<string> problems = [];
    try
    {
        GlobeNames candidate = GlobeNames.Read(File.ReadAllText(checkNames), checkNames);
        WorldLayout checkedLayout = WorldLayout.Build(design, seed, root, grid.CellNorthKm, notes);
        problems.AddRange(candidate.Unmatched(checkedLayout, design).Select(key => $"{key} names nothing in the design {design.Name}"));
    }
    catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
    {
        problems.Add(error.Message);
    }

    Console.WriteLine(JsonSerializer.Serialize(new { problems }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    return 0;
}

GlobeNames names = namesFile is null or "none" ? GlobeNames.None : GlobeNames.Load(Path.IsPathRooted(namesFile) ? namesFile : Path.Combine(namesPath is null ? root : Environment.CurrentDirectory, namesFile));
WorldLayout layout = WorldLayout.Build(design, seed, root, grid.CellNorthKm, notes);
notes.AddRange(names.Unmatched(layout, design).Select(key => $"the names file's {key} names nothing in this design"));
Noise noise = new(seed, design.RadiusKm);
ReliefModel model = new(design, layout, noise);
ReliefGrid relief = new(grid, model);
Stage("relief");
Climate climate = new(grid, design, relief);
Stage("climate");
Drainage drainage = new(grid, relief, climate, model.Smudge);
Stage("drainage");
WanderingLayers wandering = new(grid, design, layout, relief, climate, drainage, noise);
Stage("chaos, blackouts, crossings");
Sketch sketch = new(design, seed, grid, layout, model, relief, climate, drainage, wandering, names);

string output = outDir ?? Path.Combine(root, "authoring/assets/worldsketch-out", $"{design.Name}-seed{seed}");
Directory.CreateDirectory(output);
MapView world = new(-180, 360, 90, 180, grid.Width * scale, grid.Height * scale, true);
Image reliefImage = Render.Relief(sketch, world, 6);
Render.Named(sketch, world, reliefImage, scale, scale).Save(Path.Combine(output, "relief.png"));
Render.Design(sketch, world, reliefImage, scale, scale).Save(Path.Combine(output, "design.png"));
Render.Climate(sketch).Save(Path.Combine(output, "climate.png"));
Render.Chaos(sketch).Save(Path.Combine(output, "chaos.png"));
List<string> files = ["relief.png", "design.png", "climate.png", "chaos.png"];
if (Render.Peninsula(sketch, 1400, 900) is { } close)
{
    close.Save(Path.Combine(output, "peninsula.png"));
    files.Add("peninsula.png");
}

Stage("pictures");
string detailStats = "";
if (detailWidth > 0)
{
    double started = clock.Elapsed.TotalSeconds;
    DetailedRelief detail = new(sketch, Math.Max(detailWidth, grid.Width));
    MapView fine = new(-180, 360, 90, 180, detail.Grid.Width, detail.Grid.Height, true);
    Image detailImage = Render.Relief(sketch, fine, DetailExaggeration, detail);
    detailImage.Save(Path.Combine(output, "detail.png"));
    int atlasText = Math.Max(2, detail.Grid.Width / 1700);
    Render.Atlas(sketch, fine, detailImage, atlasText, atlasText * 0.75).Save(Path.Combine(output, "detail-map.png"));
    using (FileStream heights = File.Create(Path.Combine(output, "detail-height.f32")))
    {
        heights.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(detail.Height.AsSpan()));
    }

    files.AddRange(["detail-map.png", "detail.png", "detail-height.f32"]);
    detailStats = detail.Summary(sketch, clock.Elapsed.TotalSeconds - started);
    detailGrid = (detail.Grid.Width, detail.Grid.Height);
    Stage("detail");
}

string stats = Stats.Write(sketch, notes, clock.Elapsed);
if (detailStats.Length > 0) stats += $"\n{detailStats}";
string timing = string.Join(", ", stages.Select(s => $"{s.Stage} {s.Seconds:0.0} s"));
stats += $"\nTiming: {timing}\n";
File.WriteAllText(Path.Combine(output, "stats.txt"), stats);
files.Add("stats.txt");
File.WriteAllText(Path.Combine(output, "run.json"), JsonSerializer.Serialize(new
{
    design.Name,
    Seed = seed,
    Design = designPath,
    Names = names.Source,
    design.RadiusKm,
    design.Freedom,
    grid.Width,
    grid.Height,
    // detail-height.f32: little-endian float32 metres, rows from the north, columns east from 180°W.
    Detail = detailGrid is { } d ? new { d.Width, d.Height, Heights = "detail-height.f32" } : null,
    Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
    Files = files,
}, new JsonSerializerOptions { WriteIndented = true }));
Console.Write(stats);
Console.WriteLine($"Wrote {output}");
return 0;

static string RepositoryRoot()
{
    foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(dir.FullName, "authoring/tools"))) return dir.FullName;
        }
    }

    return Environment.CurrentDirectory;
}
