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
double? radiusOverride = null;
string? outDir = null;
int scale = 2;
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
        case "--no-peninsula": noPeninsula = true; break;
        case "-h" or "--help":
            Console.WriteLine("worldsketch [--design FILE|none] [--seed N] [--width N] [--radius KM] [--random N] [--scale N] [--no-peninsula] [--out DIR]");
            return 0;
        default: throw new ArgumentException($"Unknown argument {args[k]} (try --help).");
    }
}

Stopwatch clock = Stopwatch.StartNew();
WorldDesign design = designPath == "none"
    ? new WorldDesign { Name = "random", Random = new DesignRandom { Count = 5 } }
    : WorldDesign.Load(Path.IsPathRooted(designPath) ? designPath : Path.Combine(Environment.CurrentDirectory, designPath));
if (radiusOverride is { } radius) design = design with { RadiusKm = radius };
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

WorldLayout layout = WorldLayout.Build(design, seed, root, grid.CellNorthKm, notes);
Noise noise = new(seed, design.RadiusKm);
ReliefModel model = new(design, layout, noise);
ReliefGrid relief = new(grid, model);
Stage("relief");
Climate climate = new(grid, design, relief);
Stage("climate");
Drainage drainage = new(grid, relief, climate);
Stage("drainage");
WanderingLayers wandering = new(grid, design, layout, relief, climate, drainage, noise);
Stage("chaos, blackouts, crossings");
Sketch sketch = new(design, seed, grid, layout, model, relief, climate, drainage, wandering);

string output = outDir ?? Path.Combine(root, "authoring/assets/worldsketch-out", $"{design.Name}-seed{seed}");
Directory.CreateDirectory(output);
MapView world = new(-180, 360, 90, 180, grid.Width * scale, grid.Height * scale, true);
Image reliefImage = Render.Relief(sketch, world, 6);
reliefImage.Save(Path.Combine(output, "relief.png"));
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
string stats = Stats.Write(sketch, notes, clock.Elapsed);
string timing = string.Join(", ", stages.Select(s => $"{s.Stage} {s.Seconds:0.0} s"));
stats += $"\nTiming: {timing}\n";
File.WriteAllText(Path.Combine(output, "stats.txt"), stats);
files.Add("stats.txt");
File.WriteAllText(Path.Combine(output, "run.json"), JsonSerializer.Serialize(new
{
    design.Name,
    Seed = seed,
    Design = designPath,
    design.RadiusKm,
    grid.Width,
    grid.Height,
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
