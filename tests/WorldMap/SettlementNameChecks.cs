using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The settlement names (#11519): the shipped file reads, and the reader refuses a file the recipe could not draw from, which is
/// also what the authoring CMS's check holds an edited file to.
/// </summary>
internal static class SettlementNameChecks
{
    internal static void Run()
    {
        SettlementNames names = SettlementNames.Shared;
        Check.Equal("Port Lee", names.Capital, "the capital is Port Lee, the settled working name");
        foreach (SettlementKind kind in SettlementNames.Named)
            Check.That(names.Of(kind).Length % SettlementNames.Step != 0, $"{kind}'s list ({names.Of(kind).Length}) is not a multiple of the draw's step");

        static string File(string ports, string capital = "Port Lee") =>
            "{\"kinds\": {\"Port\": {\"capital\": \"" + capital + "\", \"names\": [" + ports + "]}, \"Town\": {\"names\": [\"Highwater\"]}, "
                + "\"Village\": {\"names\": [\"Pine Creek\"]}, \"Hamlet\": {\"names\": [\"Oat Hill\"]}, \"TradingPost\": {\"names\": [\"Lastwater\"]}}}";
        Check.Equal("Saltgate", SettlementNames.Read(File("\"Saltgate\"")).Of(SettlementKind.Port)[0], "a sound file reads");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File(string.Join(", ", Enumerable.Range(0, 7).Select(i => $"\"Port {i}\"")))),
            "a list of seven names is refused: the step would draw one twice");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Highwater\"")), "a name in two lists is refused: a name is a key");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Port Lee\"")), "the capital's name in a list is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saltgate\"", capital: " ")), "a blank capital is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("")), "an empty list is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saltgate\"").Replace("\"TradingPost\"", "\"Farmstead\"", StringComparison.Ordinal)),
            "a kind that draws no names is refused");
    }
}
