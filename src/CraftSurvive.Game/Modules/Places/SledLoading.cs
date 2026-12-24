using CraftSurvive.Game.Modules.Inventory;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>Moves goods between the pack and the sled and saves both (#9473). Whether the player stands near enough is the caller's to check.</summary>
internal sealed class SledLoading(SledStore sled, InventoryModule inventory)
{
    /// <summary>Stow items from the pack into the sled, or take them out (optional count, #11784). Returns what to tell the player.</summary>
    internal string Transfer(string op, string itemId, int? requestedCount)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) throw new FormatException("Choose something to move.");
        if (requestedCount is int chosen && chosen <= 0) throw new FormatException("Transfer count must be at least 1.");
        string notice;
        switch (op)
        {
            case "stow":
                int carry = inventory.Count(item);
                int toStow = requestedCount is int stowCount ? Math.Min(stowCount, carry) : carry;
                int stowed = sled.Sled.Stow(item, toStow);
                int spent = 0;
                while (spent < stowed && inventory.Spend(item)) spent++;
                if (spent < stowed) sled.Sled.Take(item, stowed - spent);
                notice = spent <= 0
                    ? "The sled is full."
                    : spent < toStow
                        ? $"Stowed {spent} of {toStow} {item.Name.ToLowerInvariant()} on the sled; the sled is full."
                        : $"Stowed {spent} {item.Name.ToLowerInvariant()} on the sled.";
                break;
            case "take":
                int onSled = sled.Sled.Count(item);
                int wanted = requestedCount is int takeCount ? Math.Min(takeCount, onSled) : onSled;
                int granted = inventory.Receive(item, wanted);
                sled.Sled.Take(item, granted);
                notice = granted <= 0
                    ? "The pack is full."
                    : granted < wanted
                        ? $"Took {granted} of {wanted} {item.Name.ToLowerInvariant()} from the sled; the pack is full."
                        : $"Took {granted} {item.Name.ToLowerInvariant()} from the sled.";
                break;
            default:
                throw new FormatException("Stow or take.");
        }
        sled.Save();
        inventory.SaveNow();
        return notice;
    }
}
