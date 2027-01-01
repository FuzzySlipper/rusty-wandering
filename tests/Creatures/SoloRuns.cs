namespace CraftSurvive.Game.Tests;

/// <summary>Run D: each hunting kind alone with the player. It rests, wakes, threatens, bites, loses the player, looks for them, rests, and is killed.</summary>
internal static class SoloRuns
{
    /// <summary>
    /// Every hunting kind, with what its run always came to.
    /// Updated for #13246 R13246-1 (post-DecideMinds waypoint resolution and Flank/Ring gating), #13266
    /// (living wildlife &amp; cave predators adopt RustyWorlds Courage; axe-beak and stalk-bill waver under heavy wounds
    /// during the closing fight), and #13421 R13421-2 (PlayerController.Hear moved from legacy PlayerFootfalls to
    /// RustyWorlds.Footwork.Footsteps stride-cycle footfalls, shifting the exact footstep-hearing wake tick for
    /// mist-sump predators needle-mouth and fade-ribbon while all 33 other kinds remain unchanged).
    /// </summary>
    internal static readonly (string Kind, string Always)[] All =
    [
        ("axe-beak", "C54502DB6B390CE7"),
        ("drift-runner", "A6C55958FA3FBC05"),
        ("gaunt", "8396C6434884974B"),
        ("root-adder", "2C99967F638E933B"),
        ("needle-mouth", "FBB0CC63EC2FB395"),
        ("fade-ribbon", "88BB1FE7B0EDADD6"),
        ("gulper", "1E536B8F0B20CC51"),
        ("mouldback", "EDD85053E18FC4E7"),
        ("drowner", "C7D27C0C20921EB2"),
        ("hummock", "8C8D3C3929C66191"),
        ("ribbon-stalker", "82BE077E4A05FC4B"),
        ("stalk-bill", "7738809EFB60BA83"),
        ("drop-sloth", "B9040A95696EDFF9"),
        ("draft-hound", "1E8447222819D8C3"),
        ("salt-monitor", "7C9FCF0BE096BD17"),
        ("glass-courser", "C1A36D5403026BEC"),
        ("seep-rat", "D2B2B70398381C86"),
        ("plume-neck", "EE904D85879B8C38"),
        ("collector", "59A510DFC0792C7B"),
        ("skitterer", "F5406721CC870234"),
        ("carrier", "7A03FFDBBF726C04"),
        ("reaper", "D3FEA63460BAD093"),
        ("threshold-lurker", "4FBC2E45549355BD"),
        ("shard-dweller", "BCFA8053DE58D290"),
        ("wall-runner", "40222EA6E21A02FD"),
        ("channel-sifter", "90B8DB362A400419"),
        ("stilt-pack", "9755257FE48A3BB2"),
        // #13182 / #13246 R13246-1: brood-skitterer group obeys current ChosenAct waypoint and pre-choice MeleeCircle turns.
        ("brood-bearer", "740ED91EB6ABF7B3"),
        ("mender", "0F63A222B837DC54"),
        ("chime-grazer", "B4042DD9456EE2E9"),
        ("brood-skitterer", "3D591F3E506B8A56"),
        ("niche-unfolder", "E02BB281F7CFF2B4"),
        ("vault-filter", "DADC838477C629AC"),
        ("folding-bower", "9FFBE9C93CB7F8F2"),
        ("brood-vessel", "F983420A71CDC1DA"),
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
