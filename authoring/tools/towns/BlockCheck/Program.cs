// The town block check (#11517): what tests/Towns asserts of every town block ("every town block passes the block
// validator", and the content's own read checks, swaps included), over content/game with one block in place of its file.
//
//   dotnet BlockCheck.dll <content/game> [<block key> <candidate.json>]
//
// Prints {"problems": [...], "checked": [...]} and exits 0, whether or not there are problems; 2 when it cannot run.
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

// Meshes and sounds are never read by the validator: leaving them out keeps the check to a moment.
string[] unread = [".glb", ".ogg", ".wav", ".mp3"];
// The roles tests/Towns asserts some block plays, for the towns and for the villages (#11452).
string[] townRoles = ["inn", "provisioner", "quay", "market", "houses"];
string[] villageRoles = ["inn", "provisioner", "market", "houses", TownPlanner.Yard];

if (args.Length is not (1 or 3))
{
    Console.Error.WriteLine("usage: BlockCheck <content/game> [<block key> <candidate.json>]");
    return 2;
}

string root = Path.GetFullPath(args[0]);
string towns = Path.Combine(root, "towns");
if (!Directory.Exists(towns))
{
    Console.Error.WriteLine($"no towns content under {root}");
    return 2;
}

Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(towns, "*", SearchOption.AllDirectories)
    .Where(file => !unread.Contains(Path.GetExtension(file)))
    .ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
string? key = args.Length == 3 ? args[1] : null;
if (key is not null) files[TownBlock.Directory + key + ".json"] = File.ReadAllBytes(args[2]);

List<string> problems = [];
List<string> checkedKeys = [];
ProductContent Content(Dictionary<string, ReadOnlyMemory<byte>> from) =>
    new(from.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
try
{
    TownContent read = TownContent.Read(Content(files));
    foreach (string role in townRoles)
        if (!read.Blocks.Values.Any(block => block.Role == role && block.Suits(SettlementKind.Town))) problems.Add($"no town block plays the role '{role}'");
    foreach (string role in villageRoles)
        if (!read.Blocks.Values.Any(block => block.Role == role && block.Suits(SettlementKind.Village))) problems.Add($"no village block plays the role '{role}' (#11452)");
    foreach (TownBlock block in read.Blocks.Values.Where(block => key is null || block.Key == key))
    {
        checkedKeys.Add(block.Key);
        problems.AddRange(block.Problems(read.Kit, [.. read.Services.Keys]));
    }
}
catch (Exception error) when (Refused(error))
{
    // The read refuses the content (a block of the wrong size, an unknown letter, a broken swap): its message names the
    // block. The candidate is then held to the block validator on its own, against the content's kit and services.
    problems.Add(error.Message);
    if (key is not null)
    {
        try
        {
            // The kit and services alone: the other blocks may lean on this one (a swap of it).
            Dictionary<string, ReadOnlyMemory<byte>> without = files.Where(file => !file.Key.StartsWith(TownBlock.Directory, StringComparison.Ordinal)).ToDictionary();
            TownContent read = TownContent.Read(Content(without));
            TownBlock block = TownBlock.Read(TownBlock.Directory + key + ".json", File.ReadAllText(args[2]));
            checkedKeys.Add(block.Key);
            problems.AddRange(block.Problems(read.Kit, [.. read.Services.Keys]).Where(problem => !problems.Contains(problem)));
        }
        catch (Exception again) when (Refused(again))
        {
            if (!problems.Contains(again.Message)) problems.Add(again.Message);
        }
    }
}

Console.WriteLine(JsonSerializer.Serialize(new { problems, @checked = checkedKeys },
    new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return 0;

static bool Refused(Exception error) =>
    error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException;
