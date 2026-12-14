// The data collections' check (#11519): one content file, in place of its own, read by the product's reader for it.
//
//   dotnet DataCheck.dll <content/game> <file> <candidate.json>
//
// <file> is the file's path under content/game: towns/services.json (the town content, read whole with
// every block held to the services it names), settlements/names.json, or culture/catalog.json. Prints {"problems": [...]}
// and exits 0, whether or not there are problems; 2 when it cannot run.
//
//   dotnet DataCheck.dll culture <content/game> <golden-seed dir>
//
// The culture preview (#11565): the golden seed's settlements, each in its valley (from the exported drainage), with the
// traditions the product's rules (TownCulture) draw for a typical spread of its buildings. See CulturePreview.cs.
//
//   dotnet DataCheck.dll wildlife <content/game> <golden-seed dir>
//   dotnet DataCheck.dll wildlife-herds <content/game> <golden-seed dir> <minX> <minZ> <maxX> <maxZ>
//
// The wildlife preview (#10616): the golden seed's continent seeded by WildlifeSeeding over wildlife/kinds.json and
// birds/birds.json, with per-kind counts, per-biome breakdown, hostile homes and zoomed-in herd queries. See WildlifePreview.cs.
using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Audio;
using CraftSurvive.Game.Modules.Birds;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

// Meshes and sounds are never read by the readers: leaving them out keeps the check to a moment.
string[] unread = [".glb", ".ogg", ".wav", ".mp3"];
string[] townFiles = ["towns/services.json"];
const string NamesFile = "settlements/names.json";
const string CultureFile = "culture/catalog.json";
const string WildlifeFile = "wildlife/kinds.json";
const string BirdsFile = "birds/birds.json";
const string MusicFile = "music/catalog.json";
string[] peopleFiles = [PeopleCatalog.SettlementsFile, PeopleCatalog.RolesFile, PeopleCatalog.CulturesFile, PeopleCatalog.LooksFile, PeopleCatalog.SchedulesFile, PeopleCatalog.NotablesFile, PeopleCatalog.AnimationsFile];

if (args.Length == 3 && args[0] == "people")
{
    try
    {
        string rootDir = Path.GetFullPath(args[1]);
        TownContent townContent = ReadTownContent(rootDir, unread);
        TownCulture culture = TownCulture.Read(File.ReadAllText(Path.Combine(rootDir, CultureFile)));
        PeopleCatalog people = ReadPeopleCatalog(rootDir, culture);
        Console.WriteLine(PeoplePreview.Run(townContent, culture, people, args[2]));
        return 0;
    }
    catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or IOException)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
}

if (args.Length == 3 && args[0] == "culture")
{
    try
    {
        string rootDir = Path.GetFullPath(args[1]);
        TownContent townContent = ReadTownContent(rootDir, unread);
        TownCulture culture = TownCulture.Read(File.ReadAllText(Path.Combine(rootDir, CultureFile)));
        Console.WriteLine(CulturePreview.Run(culture, args[2], townContent));
        return 0;
    }
    catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or IOException)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
}

if (args.Length == 3 && args[0] == "wildlife")
{
    try
    {
        WildlifeCatalog wildlife = WildlifeKinds.Parse(File.ReadAllText(Path.Combine(args[1], WildlifeFile)));
        string birdsText = File.ReadAllText(Path.Combine(args[1], BirdsFile));
        BirdCatalog birds = BirdCatalog.Parse(birdsText);
        PartyCatalog parties = PartyCatalog.Parse(birdsText);
        Console.WriteLine(WildlifePreview.Run(wildlife, birds, parties, args[2]));
        return 0;
    }
    catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or IOException)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
}

if (args.Length == 7 && args[0] == "wildlife-herds")
{
    try
    {
        WildlifeCatalog wildlife = WildlifeKinds.Parse(File.ReadAllText(Path.Combine(args[1], WildlifeFile)));
        double minX = double.Parse(args[3], CultureInfo.InvariantCulture);
        double minZ = double.Parse(args[4], CultureInfo.InvariantCulture);
        double maxX = double.Parse(args[5], CultureInfo.InvariantCulture);
        double maxZ = double.Parse(args[6], CultureInfo.InvariantCulture);
        Console.WriteLine(WildlifePreview.HerdsInBox(wildlife, args[2], minX, minZ, maxX, maxZ));
        return 0;
    }
    catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or IOException or FormatException)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
}

if (args.Length != 3)
{
    Console.Error.WriteLine("usage: DataCheck <content/game> <file> <candidate.json>");
    return 2;
}

string root = Path.GetFullPath(args[0]);
string file = args[1].Replace('\\', '/');
string candidate = File.ReadAllText(args[2]);
List<string> problems = [];
try
{
    if (townFiles.Contains(file))
    {
        string towns = Path.Combine(root, "towns");
        Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(towns, "*", SearchOption.AllDirectories)
            .Where(path => !unread.Contains(Path.GetExtension(path)))
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), path => (ReadOnlyMemory<byte>)File.ReadAllBytes(path));
        files[file] = Encoding.UTF8.GetBytes(candidate);
        TownContent read = TownContent.Read(new ProductContent(files.Select(entry => new ProductContentFile(Encoding.UTF8.GetBytes(entry.Key), entry.Value)).ToArray()));
        foreach (TownBlock block in read.Blocks.Values)
            problems.AddRange(block.Problems(read.Kit, [.. read.Services.Keys]));
    }
    else if (file == NamesFile)
    {
        SettlementNames.Read(candidate);
    }
    else if (file == CultureFile)
    {
        TownCulture culture = TownCulture.Read(candidate);
        if (peopleFiles.All(f => File.Exists(Path.Combine(root, f))))
            ReadPeopleCatalog(root, culture);
    }
    else if (peopleFiles.Contains(file))
    {
        TownCulture? culture = File.Exists(Path.Combine(root, CultureFile))
            ? TownCulture.Read(File.ReadAllText(Path.Combine(root, CultureFile)))
            : null;
        ReadPeopleCatalog(root, culture, file, candidate);
    }
    else if (file == WildlifeFile)
    {
        WildlifeKinds.Parse(candidate);
    }
    else if (file == BirdsFile)
    {
        BirdCatalog.Parse(candidate);
        PartyCatalog.Parse(candidate);
    }
    else if (file == MusicFile)
    {
        MusicCatalog.Parse(candidate);
    }
    else
    {
        Console.Error.WriteLine($"no reader for {file}");
        return 2;
    }
}
catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException
                                   or IndexOutOfRangeException or ArgumentException)
{
    problems.Add(error.Message);
}

Console.WriteLine(JsonSerializer.Serialize(new { problems },
    new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return 0;

static TownContent ReadTownContent(string contentRoot, string[] ignoredExtensions)
{
    string towns = Path.Combine(contentRoot, "towns");
    ProductContentFile[] files = Directory.GetFiles(towns, "*", SearchOption.AllDirectories)
        .Where(path => !ignoredExtensions.Contains(Path.GetExtension(path)))
        .Select(path => new ProductContentFile(
            Encoding.UTF8.GetBytes(Path.GetRelativePath(contentRoot, path).Replace('\\', '/')),
            File.ReadAllBytes(path)))
        .ToArray();
    return TownContent.Read(new ProductContent(files));
}

static PeopleCatalog ReadPeopleCatalog(string contentRoot, TownCulture? culture, string? overrideFile = null, string? overrideJson = null)
{
    string Text(string relative) => string.Equals(relative, overrideFile, StringComparison.Ordinal)
        ? overrideJson!
        : File.ReadAllText(Path.Combine(contentRoot, relative));
    string animPath = Path.Combine(contentRoot, PeopleCatalog.AnimationsFile);
    string? animJson = string.Equals(PeopleCatalog.AnimationsFile, overrideFile, StringComparison.Ordinal)
        ? overrideJson
        : File.Exists(animPath) ? File.ReadAllText(animPath) : null;
    ParahumanArchetypeCatalog? archetypes = ParahumanArchetypeCatalog.TryReadFromDirectory(
        Path.Combine(contentRoot, "people", "parahuman", "overlay"));
    return PeopleCatalog.Read(
        Text(PeopleCatalog.SettlementsFile),
        Text(PeopleCatalog.RolesFile),
        Text(PeopleCatalog.CulturesFile),
        Text(PeopleCatalog.LooksFile),
        Text(PeopleCatalog.SchedulesFile),
        culture,
        Text(PeopleCatalog.NotablesFile),
        archetypes,
        animJson);
}
