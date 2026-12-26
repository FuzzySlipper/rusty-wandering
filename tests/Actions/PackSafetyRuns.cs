using System.Text.Json;
using CraftSurvive.Game.Modules.Inventory;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Verification of pack discard and move item-identity guards (#12779):
/// <list type="bullet">
/// <item>Discard naming the item seen refuses cleanly when another item replaces it or the slot empties between prompt and confirmation, leaving the other item untouched.</item>
/// <item>Discard of the same item whose stack shrank while the prompt was open discards only what remains in that slot without throwing or touching other slots.</item>
/// <item>Move (whole stack and split) naming the item seen refuses cleanly when the source slot changes or empties before arrival, leaving both slots and any hotbar binding on the target untouched.</item>
/// <item>Normal discard and move succeed when the expected item still occupies the slot (both in live play and while paused).</item>
/// </list>
/// </summary>
internal static class PackSafetyRuns
{
    internal static void DiscardAndMoveItemIdentity(Stage stage)
    {
        using ActionSession session = new(stage);

        string ReadLastInventory()
        {
            using JsonDocument doc = JsonDocument.Parse(session.LatestProjectionJson());
            return doc.RootElement.TryGetProperty("lastInventory", out JsonElement val) ? val.GetString() ?? "" : "";
        }

        SlotContents? At(int slot) =>
            session.Inventory.Held().FirstOrDefault(s => s.Slot == slot) is { Count: > 0 } found ? found : null;

        // Seed known slots: slot 0 = 5 ration, slot 1 = 1 felling_axe (underscore item id), slot 2 = 4 cloth,
        // slot 3 = 3 bandage, slot 15 = 4 ration (separate stack to prove shrunk discard stays scoped to its slot).
        stage.Call(_ =>
        {
            session.Inventory.Grant("ration", 5);       // slot 0
            session.Inventory.Grant("felling_axe", 1);  // slot 1
            session.Inventory.Grant("cloth", 4);        // slot 2
            session.Inventory.Grant("bandage", 3);      // slot 3
            session.Inventory.Grant("ration", 4);       // merges into slot 0 -> split 4 out to slot 15
            session.Inventory.Move(0, 15, 4);           // slot 0 = 5 ration, slot 15 = 4 ration
        });
        session.StepPlay();

        Check.Equal((ItemCatalog.Ration, 5), (At(0)!.Value.Item, At(0)!.Value.Count), "slot 0 starts with 5 ration");
        Check.Equal((ItemCatalog.FellingAxe, 1), (At(1)!.Value.Item, At(1)!.Value.Count), "slot 1 starts with 1 felling_axe");
        Check.Equal((ItemCatalog.Cloth, 4), (At(2)!.Value.Item, At(2)!.Value.Count), "slot 2 starts with 4 cloth");
        Check.Equal((ItemCatalog.Bandage, 3), (At(3)!.Value.Item, At(3)!.Value.Count), "slot 3 starts with 3 bandage");
        Check.Equal((ItemCatalog.Ration, 4), (At(15)!.Value.Item, At(15)!.Value.Count), "slot 15 starts with 4 ration");

        // 1. Stale discard: player opened "Permanently discard all 5 x Ration?" on slot 0,
        // then before confirming, slot 0's ration was cleared and replaced by Felling Axe.
        stage.Call(_ =>
        {
            session.Inventory.Drop(0, 5, "ration");
            session.Inventory.Move(1, 0, 0, "felling_axe");
        });
        Check.Equal(ItemCatalog.FellingAxe, At(0)!.Value.Item, "slot 0 now holds felling_axe before stale answer arrives");

        long invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"drop","slot":0,"count":5,"item":"ration"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "stale discard increments inventory refusal count");
        Check.Equal((ItemCatalog.FellingAxe, 1), (At(0)!.Value.Item, At(0)!.Value.Count),
            "item B (felling_axe) in slot 0 stays completely untouched when stale discard of ration arrives (#12779)");
        Check.Equal(4, At(15)!.Value.Count, "other ration stack in slot 15 is untouched by refused discard");
        Check.That(session.Actions.Readout().Contains(InventoryModule.DiscardSlotChangedRefusal, StringComparison.Ordinal),
            "stale discard publishes clear player-facing refusal in action readout");
        Check.Equal(InventoryModule.DiscardSlotChangedRefusal, ReadLastInventory(),
            "stale discard publishes clear player-facing refusal in lastInventory projection");

        // 2. Stale discard on an emptied slot: slot 1 is now empty; answer naming felling_axe refuses cleanly.
        Check.That(At(1) is null, "slot 1 is empty");
        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"drop","slot":1,"count":1,"item":"felling_axe"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "stale discard on empty slot is refused");
        Check.Equal(InventoryModule.DiscardSlotChangedRefusal, ReadLastInventory(),
            "stale discard on empty slot explains that the slot changed");
        Check.Equal((ItemCatalog.FellingAxe, 1), (At(0)!.Value.Item, At(0)!.Value.Count),
            "felling_axe now in slot 0 is unaffected by stale discard at slot 1");

        // 3. Normal discard with matching item (including underscore gear item id) succeeds.
        // First move felling_axe back to slot 1 and put 5 ration in slot 0; test shrunk stack edge case.
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":0,"to":1,"item":"felling_axe"}"""));
        Check.Equal((ItemCatalog.FellingAxe, 1), (At(1)!.Value.Item, At(1)!.Value.Count),
            "move naming matching underscore item id (felling_axe) succeeds");
        Check.That(At(0) is null, "slot 0 emptied after valid move");

        // Put 5 ration into slot 16 (Grant merges into slot 15's existing ration stack -> split 5 to slot 16),
        // then shrink slot 16 from 5 -> 2 while confirmation for count=5 is open, then confirm.
        stage.Call(_ =>
        {
            session.Inventory.Grant("ration", 5); // merges into slot 15 (4 -> 9)
            session.Inventory.Move(15, 16, 5, "ration"); // slot 15 = 4 ration, slot 16 = 5 ration
            session.Inventory.Drop(16, 3, "ration"); // slot 16 shrinks from 5 -> 2
        });
        Check.Equal((ItemCatalog.Ration, 2), (At(16)!.Value.Item, At(16)!.Value.Count), "slot 16 shrank to 2 ration");

        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"drop","slot":16,"count":5,"item":"ration"}"""));
        Check.Equal(invRefusedBefore, session.Inventory.Refused,
            "shrunk same-item stack discard succeeds cleanly without throwing or refusing");
        Check.That(At(16) is null, "shrunk same-item stack discards the 2 remaining rations in slot 16");
        Check.Equal((ItemCatalog.Ration, 4), (At(15)!.Value.Item, At(15)!.Value.Count),
            "shrunk discard never pulls from another ration stack in slot 15");
        Check.Equal("discarded 2 ration", ReadLastInventory(), "shrunk discard reports actual discarded count (2)");

        // Normal partial discard with matching item succeeds.
        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"drop","slot":15,"count":1,"item":"ration"}"""));
        Check.Equal(invRefusedBefore, session.Inventory.Refused, "matching partial discard succeeds");
        Check.Equal((ItemCatalog.Ration, 3), (At(15)!.Value.Item, At(15)!.Value.Count), "partial discard leaves 3 ration");

        // 4. Stale move (whole stack and split) when source slot changes from item A to item B:
        // Bind hotbar slot 4 to action "rest" so we also verify a refused move does NOT clear the target binding.
        session.StepPlay(InputEvents.UiAction("""{"action":"bind","slot":4,"kind":"action","id":"rest"}"""));
        // Swap cloth (slot 2) and bandage (slot 3) so slot 2 now holds bandage instead of cloth.
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":2,"to":3,"item":"cloth"}"""));
        Check.Equal((ItemCatalog.Bandage, 3), (At(2)!.Value.Item, At(2)!.Value.Count), "slot 2 now holds 3 bandage");
        Check.Equal((ItemCatalog.Cloth, 4), (At(3)!.Value.Item, At(3)!.Value.Count), "slot 3 now holds 4 cloth");

        // Stale move naming cloth at slot 2 -> target slot 4 (bound to rest) must refuse and leave both untouched.
        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":2,"to":4,"item":"cloth"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "stale whole-stack move is refused");
        Check.Equal((ItemCatalog.Bandage, 3), (At(2)!.Value.Item, At(2)!.Value.Count),
            "item B (bandage) in slot 2 stays untouched on stale move (#12779)");
        Check.That(At(4) is null, "destination slot 4 stays empty on stale move");
        Check.Equal(InventoryModule.MoveSlotChangedRefusal, ReadLastInventory(),
            "stale move publishes clear player-facing refusal");
        Check.That(session.LatestProjectionJson().Contains("\"slot\":4,\"kind\":\"action\",\"id\":\"rest\"", StringComparison.Ordinal),
            "refused stale move does not clear hotbar binding on destination slot 4");

        // Stale split move naming cloth at slot 2 -> slot 5 must also refuse.
        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":2,"to":5,"count":2,"item":"cloth"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "stale split move is refused");
        Check.Equal((ItemCatalog.Bandage, 3), (At(2)!.Value.Item, At(2)!.Value.Count), "bandage in slot 2 untouched after stale split move");
        Check.That(At(5) is null, "destination slot 5 untouched after stale split move");

        // Stale move from an emptied slot (slot 0 is empty) refuses with MoveSlotChangedRefusal.
        invRefusedBefore = session.Inventory.Refused;
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":0,"to":5,"item":"ration"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "stale move from empty slot is refused");
        Check.Equal(InventoryModule.MoveSlotChangedRefusal, ReadLastInventory(),
            "stale move from empty slot explains that the slot changed");

        // 5. Same safety applies in paused Player Menu claims (StepPausedMenu), and matching paused split/discard still work.
        invRefusedBefore = session.Inventory.Refused;
        session.StepPausedMenu(InputEvents.UiAction("""{"action":"drop","slot":2,"count":3,"item":"cloth"}"""));
        Check.Equal(invRefusedBefore + 1, session.Inventory.Refused, "paused stale discard is refused");
        Check.Equal((ItemCatalog.Bandage, 3), (At(2)!.Value.Item, At(2)!.Value.Count),
            "bandage in slot 2 stays untouched on paused stale discard");

        invRefusedBefore = session.Inventory.Refused;
        session.StepPausedMenu(InputEvents.UiAction("""{"action":"move","from":3,"to":5,"count":2,"item":"cloth"}"""));
        Check.Equal(invRefusedBefore, session.Inventory.Refused, "paused matching split move succeeds");
        Check.Equal((ItemCatalog.Cloth, 2), (At(3)!.Value.Item, At(3)!.Value.Count), "slot 3 keeps 2 cloth");
        Check.Equal((ItemCatalog.Cloth, 2), (At(5)!.Value.Item, At(5)!.Value.Count), "slot 5 receives 2 cloth");
    }
}
