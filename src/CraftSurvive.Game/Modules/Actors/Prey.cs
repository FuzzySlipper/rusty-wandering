using CraftSurvive.Game.Modules.Rpg;

namespace CraftSurvive.Game.Modules.Actors;

/// <summary>The part of someone that says how they take a blow, and what killing them is worth to the player (#12607).</summary>
internal sealed record Prey(DefenceProfile Defence, int Experience, LootTable Loot);
