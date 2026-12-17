using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>Live-debug adapter over the inventory: read it, grant items, craft and use, as the UI does.</summary>
public sealed class InventoryDebugModule : IDebugCommandModule
{
    private readonly Func<InventoryModule> inventorySource;
    private InventoryModule inventory => inventorySource();

    internal InventoryDebugModule(Func<InventoryModule> inventory) =>
        this.inventorySource = inventory ?? throw new ArgumentNullException(nameof(inventory));

    [DebugCommand("craft.inventory.readout", Description = "Reads what the player carries, crafting and use counts, and how the inventory save is going.")]
    public string Readout() => inventory.Readout();

    [DebugCommand("craft.inventory.grant", Description = "Gives the player a count of an item (meat, hide, claw, cloth, oil, ration, bandage, torch, hat, coat, gloves, boots, blade, hatchet, spear, lantern, buckler).")]
    public string Grant(string item, long count) => inventory.Grant(item, (int)Math.Clamp(count, 0, 99));

    [DebugCommand("craft.inventory.craft", Description = "Crafts a recipe (ration, bandage, torch, hat, coat, gloves, boots, blade, hatchet, spear, lantern, buckler), as the UI's Craft does.")]
    public string Craft(string recipe) => inventory.Craft(recipe);

    [DebugCommand("craft.inventory.use", Description = "Eats or applies an item, as the UI's Use does.")]
    public string Use(string item) => inventory.Use(item);

    [DebugCommand("craft.inventory.equip", Description = "Equips the wearable item in the given pack/hotbar slot index (#11804).")]
    public string Equip(long slot) => inventory.Equip((int)slot);

    [DebugCommand("craft.inventory.unequip", Description = "Unequips the worn item in the given equipment slot (head, body, hands, feet, main-hand, off-hand, #11804).")]
    public string Unequip(string equipSlot) =>
        EquipmentSlots.TryParse(equipSlot, out EquipmentSlot parsed)
            ? inventory.Unequip(parsed)
            : $"unequip refused: unknown equipment slot \"{equipSlot}\"";
}
