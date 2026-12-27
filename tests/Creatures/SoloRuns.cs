namespace CraftSurvive.Game.Tests;

/// <summary>Run D: each hunting kind alone with the player. It rests, wakes, threatens, bites, loses the player, looks for them, rests, and is killed.</summary>
internal static class SoloRuns
{
    /// <summary>Every hunting kind, with what its run always came to.</summary>
    internal static readonly (string Kind, string Always)[] All =
    [
        ("axe-beak", "00EED266BC90E528"),
        // #12978 (Worlds 0.1.71-dev / Engine 0.1.0-dev.71dfdee69b52): A68A8CA19333C7BD -> 400DDDF0A09E410C
        // (wall-contact and corner-walking updates from #12796, #12812, #12849, #12731).
        ("drift-runner", "400DDDF0A09E410C"),
        ("gaunt", "6B97330DED9C8CCA"),
        ("root-adder", "576C3D10CF0A27BB"),
        ("needle-mouth", "D82D131A801A40F9"),
        ("fade-ribbon", "F22964BC21EDB259"),
        ("gulper", "2F2B5F42AF1DF2CD"),
        ("mouldback", "6252F881B1F7788B"),
        ("drowner", "4FB009C31C20BFC2"),
        ("hummock", "3F8437783AAAD9CE"),
        ("ribbon-stalker", "64A23E14F0AE0F22"),
        ("stalk-bill", "1C10C0A711AF93B2"),
        ("drop-sloth", "129302D61AE0279E"),
        ("draft-hound", "0304BC46F3E37C9F"),
        ("salt-monitor", "1AD9FF69B8A1D62B"),
        ("glass-courser", "276DBCEC8323E944"),
        ("seep-rat", "2EBF7C3B9739CB0E"),
        ("plume-neck", "880B66A4ACB85473"),
        ("collector", "D6F27CFEFDFC430B"),
        ("skitterer", "C9C3404B18A1989A"),
        ("carrier", "28A0D4A92B5F2CD5"),
        ("reaper", "48722AF9844D07FA"),
        ("threshold-lurker", "B74E7F937C0B7D9D"),
        ("shard-dweller", "DAB8102E3B146D57"),
        ("wall-runner", "40222EA6E21A02FD"),
        ("channel-sifter", "4D18F21CC9D8E5B1"),
        ("stilt-pack", "D517B94F8939AA85"),
        ("brood-bearer", "27F59F2CD9ED69DB"),
        ("mender", "B2D8C5E041BEA7C7"),
        ("chime-grazer", "B4042DD9456EE2E9"),
        ("brood-skitterer", "28C41212A8075186"),
        ("niche-unfolder", "E02BB281F7CFF2B4"),
        ("vault-filter", "DCC013C68413D3E5"),
        ("folding-bower", "9FFBE9C93CB7F8F2"),
        ("brood-vessel", "6284AB1A2129F318"),
    ];

    internal static void Run(Grounds grounds, string kind, string always)
    {
        using Arena arena = new(grounds, $"D-{kind}");
        arena.Mist = true;
        arena.Jump(48, 90);
        arena.Place(kind, 48, 25);
        arena.Note("the player stands behind the wall");
        arena.Stand(2);
        arena.Note("the player comes through the doorway and on, until it stirs");
        arena.Walk(48, 57);
        string resting = arena.Nearest()?.Does ?? "";
        arena.Walk(48, 27, until: () => arena.Nearest()?.Does != resting);
        arena.Note("the player stands");
        arena.Stand(12);
        arena.Note("the player is gone behind the wall");
        arena.Jump(12, 90);
        arena.Stand(22);
        arena.Note("the player comes back and strikes");
        if (arena.Nearest() is { } left) arena.Jump(left.At.X, Math.Min(left.At.Z + 6, 58));
        // The hall's ceiling is high, and nobody comes down from it to a player with a blade but those that drop.
        if (kind == "vault-filter") arena.Weapon(Arena.Gun);
        arena.Fight(25, until: () => arena.Seen.Count == 0);
        arena.Stand(1);
        Check.Equal(0, arena.Player.Progress.Experience, "a debug room pays for nobody");
        arena.End(always);
    }
}
