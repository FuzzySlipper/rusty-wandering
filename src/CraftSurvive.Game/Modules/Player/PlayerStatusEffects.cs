using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// One active player status effect (#11091), owned solely by C# and published as a structured array
/// on the UI projection so both the HUD status icon row and the Character Sheet tooltips stay aligned.
/// </summary>
internal readonly record struct PlayerStatusEffect(
    string Id,
    string Name,
    string Icon,
    string Severity,
    double? SecondsRemaining,
    double? Strength,
    string Description);

/// <summary>
/// Single product-owned collector of active player statuses (#11091): gathers ruin hazards
/// (<see cref="PlayerHazards"/>: seized, numbed, spore mark), lantern drain (#10966), survival
/// exposure (wet, chilled/freezing, sheltered, hungry/starving, drowning), and footing into one
/// ordered list with player-facing names and explanations. Engine-free.
/// </summary>
internal static class PlayerStatusEffects
{
    internal const double FreezingThreshold = 60d;
    internal const double HungryThreshold = 25d;

    internal static IReadOnlyList<PlayerStatusEffect> Collect(
        PlayerUiFacts? player,
        SurvivalUiFacts? survival,
        DungeonUiFacts? dungeon)
    {
        List<PlayerStatusEffect> list = [];

        if (player is PlayerUiFacts p)
        {
            if (p.Seized)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "seized",
                    Name: "Seized",
                    Icon: "seized",
                    Severity: "danger",
                    SecondsRemaining: null,
                    Strength: Math.Clamp(p.SeizedStruggle, 0d, 1d),
                    Description: "Held fast by a ruin fixture. Sprint against the pull to break free."));
            }

            if (p.NumbSeconds > 0d)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "numbed",
                    Name: "Numbed",
                    Icon: "numbed",
                    Severity: "warn",
                    SecondsRemaining: p.NumbSeconds,
                    Strength: null,
                    Description: "Stamina is emptied and cannot recover until the numbness wears off."));
            }

            if (p.Exhausted && p.NumbSeconds <= 0d)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "exhausted",
                    Name: "Exhausted",
                    Icon: "exhausted",
                    Severity: "warn",
                    SecondsRemaining: null,
                    Strength: 0d,
                    Description: "Stamina is spent. Stand on solid ground to catch your breath before sprinting or climbing."));
            }

            if (p.SporeMarkSeconds > 0d)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "spore-mark",
                    Name: "Spore Mark",
                    Icon: "spore-mark",
                    Severity: "arcane",
                    SecondsRemaining: p.SporeMarkSeconds,
                    Strength: Math.Clamp(p.SporeMarkShare, 0d, 1d),
                    Description: "Ruin hunters sense the scent and close in. Wait for it to fade or wash it off in water."));
            }

            if (!string.IsNullOrEmpty(p.Footing) && !string.Equals(p.Footing, "normal", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new PlayerStatusEffect(
                    Id: "footing",
                    Name: $"Slippery ({p.Footing})",
                    Icon: "footing",
                    Severity: "warn",
                    SecondsRemaining: null,
                    Strength: null,
                    Description: "Traction is poor underfoot. Momentum carries farther on slopes and near drops."));
            }
        }

        if (dungeon is DungeonUiFacts d && !string.IsNullOrEmpty(d.LanternPhase)
            && !string.Equals(d.LanternPhase, "Steady", StringComparison.OrdinalIgnoreCase))
        {
            bool outDark = string.Equals(d.LanternPhase, "Out", StringComparison.OrdinalIgnoreCase);
            list.Add(new PlayerStatusEffect(
                Id: "lantern-dark",
                Name: outDark ? "Lantern Dark" : "Lantern Guttering",
                Icon: "lantern-dark",
                Severity: outDark ? "danger" : "arcane",
                SecondsRemaining: null,
                Strength: null,
                Description: outDark
                    ? "Your lantern has been drunk dark. Keep clear of the drinker until the flame returns."
                    : "Something in the dark is drinking your lantern's flame."));
        }

        if (survival is SurvivalUiFacts s)
        {
            if (s.Chill > 0d)
            {
                bool freezing = s.Chill >= FreezingThreshold;
                list.Add(new PlayerStatusEffect(
                    Id: "chill",
                    Name: freezing ? "Freezing" : "Chilled",
                    Icon: "chill",
                    Severity: freezing ? "danger" : "cold",
                    SecondsRemaining: null,
                    Strength: Math.Clamp(s.Chill / 100d, 0d, 1d),
                    Description: freezing
                        ? "Severe cold threatens your health. Seek shelter, dry off, or warm by fire."
                        : "Cold exposure is building. Take shelter from wind and rain to recover warmth."));
            }

            if (s.Wetness > 0d)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "wet",
                    Name: s.Sheltered ? "Wet (Drying)" : "Wet",
                    Icon: "wet",
                    Severity: "wet",
                    SecondsRemaining: null,
                    Strength: Math.Clamp(s.Wetness / 100d, 0d, 1d),
                    Description: s.Sheltered
                        ? "Under cover and drying out slowly. Wetness accelerates chill in cool air."
                        : "Soaked by rain or water. Find shelter or a roof to dry and slow chilling."));
            }
            else if (!string.IsNullOrEmpty(s.Weather) && s.Sheltered)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "sheltered",
                    Name: "Sheltered",
                    Icon: "sheltered",
                    Severity: "positive",
                    SecondsRemaining: null,
                    Strength: null,
                    Description: $"Overhead cover protects you from {s.Weather.ToLowerInvariant()}."));
            }

            if (s.Satiety < HungryThreshold)
            {
                bool starving = s.Satiety <= 0d;
                list.Add(new PlayerStatusEffect(
                    Id: "hunger",
                    Name: starving ? "Starving" : "Hungry",
                    Icon: "hunger",
                    Severity: starving ? "danger" : "warn",
                    SecondsRemaining: null,
                    Strength: Math.Clamp(s.Satiety / 100d, 0d, 1d),
                    Description: starving
                        ? "Rations are exhausted and health will suffer. Eat food from your pack or resupply in town."
                        : "Growing hungry on the road. Eat rations or forage before strength drops."));
            }

            if (s.MaximumBreath > 0d && s.Breath <= 0d)
            {
                list.Add(new PlayerStatusEffect(
                    Id: "drowning",
                    Name: "Out of Breath",
                    Icon: "drowning",
                    Severity: "danger",
                    SecondsRemaining: null,
                    Strength: 0d,
                    Description: "Air is gone. Surface immediately to breathe."));
            }
        }

        return list;
    }
}
