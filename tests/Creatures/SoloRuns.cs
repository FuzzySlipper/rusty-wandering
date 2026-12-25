namespace CraftSurvive.Game.Tests;

/// <summary>Run D: each hunting kind alone with the player. It rests, wakes, threatens, bites, loses the player, looks for them, rests, and is killed.</summary>
internal static class SoloRuns
{
    /// <summary>Every hunting kind, with what its run always came to.</summary>
    internal static readonly (string Kind, string Always)[] All =
    [
        ("axe-beak", "71FDF1C6990B4157"),
        ("drift-runner", "39C5D46226875ECC"),
        ("gaunt", "C04E63F5E3350CE4"),
        ("root-adder", "B3BD5B4D304D587D"),
        ("needle-mouth", "BB937AF0EAE59D69"),
        ("fade-ribbon", "CAAA30CBDDAB2509"),
        ("gulper", "C269B8E1F97FA6A8"),
        ("mouldback", "8E5847AB0E06CC58"),
        ("drowner", "B9D369EC30D505B0"),
        ("hummock", "0557F99DD3D2635D"),
        ("ribbon-stalker", "C2FC68E12BDEE95F"),
        ("stalk-bill", "0D37C27537E9D46E"),
        ("drop-sloth", "851929B70F9DE92E"),
        ("draft-hound", "21DB82F531FA817F"),
        ("salt-monitor", "3C87060225D7436D"),
        ("glass-courser", "0C3843F77F44D94C"),
        ("seep-rat", "511C5126ECF09C97"),
        ("plume-neck", "F66DAE175CA6C8F0"),
        ("collector", "27B9A514747F8775"),
        ("skitterer", "48BAD802822C9604"),
        ("carrier", "1071C26E78491243"),
        ("reaper", "8E2742D0C67B7187"),
        ("threshold-lurker", "685F8B68EF75063B"),
        ("shard-dweller", "0EA6F7BD6B4AACC1"),
        ("wall-runner", "20C0A17367AB9319"),
        ("channel-sifter", "8D2A9B2C1CBA03D3"),
        ("stilt-pack", "A34A690B38D3D937"),
        ("brood-bearer", "26F754CC1BB6B376"),
        ("mender", "F689BED2634C5112"),
        ("chime-grazer", "FFD440E05F74D1D7"),
        ("brood-skitterer", "0053A9475CEB8319"),
        ("niche-unfolder", "34447B5F399911FD"),
        ("vault-filter", "708B168842CEE3C5"),
        ("folding-bower", "0E6E73C6DD2A8FDA"),
        ("brood-vessel", "420508CF56B6F7B6"),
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
        arena.Fight(25, until: () => arena.Seen.Count == 0);
        arena.Stand(1);
        arena.End(always);
    }
}
