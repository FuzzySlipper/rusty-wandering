namespace CraftSurvive.Game.Tests;

/// <summary>Run D: each hunting kind alone with the player. It rests, wakes, threatens, bites, loses the player, looks for them, rests, and is killed.</summary>
internal static class SoloRuns
{
    /// <summary>
    /// Every hunting kind, with what its run always came to.
    /// Updated for #13193 R13193-1 (incoming creature strikes now deliver Doing.Goes() one-step shoves through OnFoot
    /// with zero coasting/footsteps instead of decaying velocity knockback impulses).
    /// </summary>
    internal static readonly (string Kind, string Always)[] All =
    [
        ("axe-beak", "7037E785559922AA"),
        ("drift-runner", "A6C55958FA3FBC05"),
        ("gaunt", "2D8AED4DFECDE96C"),
        ("root-adder", "EA34CB912C11EB34"),
        ("needle-mouth", "CC9B83433FD8C3E5"),
        ("fade-ribbon", "F22964BC21EDB259"),
        ("gulper", "1E536B8F0B20CC51"),
        ("mouldback", "5C800F554D10AB5F"),
        ("drowner", "2A83EB637D9A6CFA"),
        ("hummock", "72ED4E4957E4EDDF"),
        ("ribbon-stalker", "5D0E0A638920B0E5"),
        ("stalk-bill", "F88360505A4053F6"),
        ("drop-sloth", "B9040A95696EDFF9"),
        ("draft-hound", "884C762BFC6BAF8F"),
        ("salt-monitor", "1539B26E329A383B"),
        ("glass-courser", "C1A36D5403026BEC"),
        ("seep-rat", "F7799527EC9273E3"),
        ("plume-neck", "D29893A2381FB181"),
        ("collector", "59A510DFC0792C7B"),
        ("skitterer", "F979BB99733DE04C"),
        ("carrier", "7A03FFDBBF726C04"),
        ("reaper", "E878565A5E976497"),
        ("threshold-lurker", "31A6EB554904727C"),
        ("shard-dweller", "8C9D80D96BF6F9D0"),
        ("wall-runner", "40222EA6E21A02FD"),
        ("channel-sifter", "90B8DB362A400419"),
        ("stilt-pack", "9755257FE48A3BB2"),
        // #13182 (Rusty Worlds v0.1.105-dev #12954): closer hatched brood-skitterer takes MeleeCircle slot from farther unarrived holder at step 764.
        ("brood-bearer", "82BAA302E2E839A0"),
        ("mender", "B2D8C5E041BEA7C7"),
        ("chime-grazer", "B4042DD9456EE2E9"),
        ("brood-skitterer", "3D591F3E506B8A56"),
        ("niche-unfolder", "E02BB281F7CFF2B4"),
        ("vault-filter", "DADC838477C629AC"),
        ("folding-bower", "9FFBE9C93CB7F8F2"),
        ("brood-vessel", "8E8F30205C9581AC"),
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
