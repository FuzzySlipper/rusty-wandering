using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The settlement names (#11519, #11726): the shipped file reads with shading-partitioned and Keld pools,
/// and the reader refuses a file the recipe could not draw from, which is also what the authoring CMS's check holds an edited file to.
/// </summary>
internal static class SettlementNameChecks
{
    internal static void Run()
    {
        SettlementNames names = SettlementNames.Shared;
        Check.Equal("Port Lee", names.Capital, "the capital is Port Lee, the settled working name");
        Check.That(names.KeldMouthOf(SettlementKind.Village).Contains("Keldmouth"), "Village.keldMouth restores Keldmouth (#11726 R11726-1)");
        Check.That(names.KeldOf(SettlementKind.Town).Contains("Keld Crossing"), "Town.keld restores Keld Crossing (#11726)");
        foreach (SettlementKind kind in SettlementNames.Named)
        {
            foreach (string shading in SettlementNames.Shadings)
                Check.That(names.Of(kind, shading).Length > 0, $"{kind}.{shading} has at least one name");
        }

        // Drawing aligns with requested shading and Keld anchors without repeating within a world.
        HashSet<string> used = new(StringComparer.Ordinal) { names.Capital };
        string firstKeldTown = names.Pick(SettlementKind.Town, "english", keldAnchored: true, seed: 19UL, used);
        Check.Equal("Keld Crossing", firstKeldTown, "first Keld-anchored town draws Keld Crossing");
        string frenchTown = names.Pick(SettlementKind.Town, "french", keldAnchored: true, seed: 19UL, used);
        Check.Equal("french", names.PoolOf(frenchTown), "a French valley town draws from the French pool even on the Keld once Keld Crossing is placed");
        string estuaryVillage = names.Pick(SettlementKind.Village, "french", keldAnchored: false, seed: 19UL, used, keldMouthAnchored: true);
        Check.Equal("Keldmouth", estuaryVillage, "a Keld-estuary village draws Keldmouth regardless of valley shading (#11726 R11726-1)");
        string spanishVillage = names.Pick(SettlementKind.Village, "spanish", keldAnchored: false, seed: 19UL, used);
        Check.Equal("spanish", names.PoolOf(spanishVillage), "a Spanish valley village draws from the Spanish pool");
        string englishHamlet = names.Pick(SettlementKind.Hamlet, "english", keldAnchored: false, seed: 19UL, used);
        Check.Equal("english", names.PoolOf(englishHamlet), "an English valley hamlet draws from the English pool");

        static string File(string portEnglish, string capital = "Port Lee", string villageKeldMouth = "\"Keldmouth\"") =>
            "{\"kinds\": {"
                + "\"Port\": {\"capital\": \"" + capital + "\", \"english\": [" + portEnglish + "], \"french\": [\"Saint-Luc\"], \"spanish\": [\"Puerto Cal\"]}, "
                + "\"Town\": {\"keld\": [\"Keld Crossing\"], \"english\": [\"Highwater\"], \"french\": [\"Grand Portage\"], \"spanish\": [\"Santa Clara\"]}, "
                + "\"Village\": {\"keldMouth\": [" + villageKeldMouth + "], \"keld\": [\"Keld Ford\"], \"english\": [\"Pine Creek\"], \"french\": [\"Saint-Remi\"], \"spanish\": [\"Loma Roja\"]}, "
                + "\"Hamlet\": {\"english\": [\"Oat Hill\"], \"french\": [\"Petit Champ\"], \"spanish\": [\"Loma Seca\"]}, "
                + "\"TradingPost\": {\"english\": [\"Lastwater\"], \"french\": [\"Garde-Roche\"], \"spanish\": [\"Mirador Post\"]}"
            + "}}";

        SettlementNames parsed = SettlementNames.Read(File("\"Saltgate\""));
        Check.Equal("Saltgate", parsed.Of(SettlementKind.Port, "english")[0], "a sound partitioned file reads");
        Check.Equal("Keldmouth", parsed.KeldMouthOf(SettlementKind.Village)[0], "optional keldMouth pool reads");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Highwater\"")), "a name in two lists is refused: a name is a key");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saint-Luc\"")), "a name repeated across shadings is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Keldmouth\"")), "a name repeated between keldMouth and shading pools is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Port Lee\"")), "the capital's name in a list is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saltgate\"", capital: " ")), "a blank capital is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("")), "an empty shading list is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saltgate\"").Replace("\"spanish\": [\"Puerto Cal\"]", "\"spanish\": []", StringComparison.Ordinal)),
            "an empty spanish list is refused");
        Check.Throws<InvalidDataException>(() => SettlementNames.Read(File("\"Saltgate\"").Replace("\"TradingPost\"", "\"Farmstead\"", StringComparison.Ordinal)),
            "a kind that draws no names is refused");
    }
}
