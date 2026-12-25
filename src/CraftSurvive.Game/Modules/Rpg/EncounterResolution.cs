namespace CraftSurvive.Game.Modules.Rpg;

/// <summary>What a defeated creature leaves behind.</summary>
internal readonly record struct EncounterReward(ExperienceAward Experience, LootDrop[] Drops);

internal static class EncounterResolutionRules
{
    /// <summary>
    /// What killing one creature is worth. The award is a combat award by
    /// construction, so it can only ever arrive through the source progression
    /// accepts, and the drops come from the table under the caller's keyed draw.
    /// </summary>
    internal static EncounterReward Reward(int experience, LootTable table, string scope, LootRules.Draw draw)
    {
        if (experience <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(experience), experience, "A defeat must be worth experience.");
        }

        return new EncounterReward(new ExperienceAward(ExperienceSource.Combat, experience), LootRules.Roll(table, scope, draw));
    }
}
