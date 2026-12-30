namespace CraftSurvive.Game.Tests;

/// <summary>Run D: each hunting kind alone with the player. It rests, wakes, threatens, bites, loses the player, looks for them, rests, and is killed.</summary>
internal static class SoloRuns
{
    /// <summary>
    /// Every hunting kind, with what its run always came to.
    /// Updated for #13109 (shared Rusty Worlds Fighting: Doing/HitSteps/Reels knockback on incoming bites,
    /// heavy/critical stagger cancelling pending bites on struck targets (R13109-2), and close-range firearm powder burn).
    /// </summary>
    internal static readonly (string Kind, string Always)[] All =
    [
        ("axe-beak", "227BDFDFAA666161"),
        ("drift-runner", "DC3B99C5B26915BD"),
        ("gaunt", "9C3CF9046414BB62"),
        ("root-adder", "88C1AAC024E39D0A"),
        // #13193 (OnFoot.Place resets strideProgress on Place/teleport instead of leaking pre-teleport stride):
        // single-line shift at step 2712 (Alert -> Pursuing at 2713); all other 2,750+ steps bit-for-bit identical.
        ("needle-mouth", "2AE38AD641D1465A"),
        ("fade-ribbon", "F22964BC21EDB259"),
        ("gulper", "1F1BCF596CFA5017"),
        ("mouldback", "0DC2B5A1CF50C58C"),
        ("drowner", "FBF641ABC563E096"),
        ("hummock", "0261E5964725C9D4"),
        ("ribbon-stalker", "05500ADE14B8F03C"),
        ("stalk-bill", "B203B2D342E0CA02"),
        ("drop-sloth", "BECD54F147994FBD"),
        ("draft-hound", "4DABE9BC9988EE22"),
        ("salt-monitor", "0D91F0F268798130"),
        ("glass-courser", "083AFA9A6837D2C1"),
        ("seep-rat", "4EF535F52C6FE94C"),
        ("plume-neck", "B6754E08FA0882F5"),
        ("collector", "C08F7C36F587C77E"),
        ("skitterer", "8DDA72A94368D364"),
        ("carrier", "EA07E22D9872276E"),
        ("reaper", "44B0DA34F23A1358"),
        ("threshold-lurker", "26CA1A856043A3CD"),
        ("shard-dweller", "464D6DCDECBCEFD1"),
        ("wall-runner", "40222EA6E21A02FD"),
        ("channel-sifter", "90B8DB362A400419"),
        ("stilt-pack", "EBB22E01F79BB18E"),
        // #13182 (Rusty Worlds v0.1.105-dev #12954): closer hatched brood-skitterer takes MeleeCircle slot from farther unarrived holder at step 764.
        ("brood-bearer", "82BAA302E2E839A0"),
        ("mender", "B2D8C5E041BEA7C7"),
        ("chime-grazer", "B4042DD9456EE2E9"),
        ("brood-skitterer", "948F801327045560"),
        ("niche-unfolder", "E02BB281F7CFF2B4"),
        ("vault-filter", "DADC838477C629AC"),
        ("folding-bower", "9FFBE9C93CB7F8F2"),
        ("brood-vessel", "8A2CE956B45DB03C"),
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
