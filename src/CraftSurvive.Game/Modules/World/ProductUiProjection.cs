using System.Globalization;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// The product's one UI projection: keeps all existing flat root keys for backwards compatibility
/// while emitting structured nested <see cref="UiValue"/> sub-trees (<c>statuses</c>,
/// <c>hotbarEntries</c>, <c>uiScale</c>, <c>uiScaleRange</c>) for RPG surfaces (#11785, #11091).
/// </summary>
internal static class ProductUiProjection
{
    internal static UiValue Create(
        WorldUiFacts? sceneFacts,
        PlayerUiFacts? player,
        DiscoveryUiFacts? discovery,
        ActionUiFacts? actions,
        ConditionsUiFacts? conditions,
        SurvivalUiFacts? survival,
        InventoryUiFacts? inventory,
        DungeonUiFacts? dungeon,
        WorldMapUiFacts? map = null,
        SledUiFacts? sled = null,
        string? gameOptions = null,
        GameMenuUiFacts? menu = null,
        TownUiFacts? town = null,
        ChemistryUiFacts? chemistry = null,
        double? uiScale = null)
    {
        UiValueBuilder builder = new();
        List<(string Key, uint Value)> fields = [];

        void AddNumber(string key, double value) => fields.Add((key, builder.Number(value)));
        void AddText(string key, string value) => fields.Add((key, builder.String(value)));

        if (chemistry is ChemistryUiFacts casting)
        {
            AddText("castTrigrams", casting.Trigrams);
            AddText("castHexagrams", casting.Hexagrams);
            AddText("castUpper", casting.Upper);
            AddText("castLower", casting.Lower);
            AddText("castComposed", casting.Composed);
            AddText("castDetail", casting.Detail);
            AddText("castSteps", casting.Steps);
            AddText("castJson", casting.Json);
            AddText("castFormulas", casting.Formulas);
            AddText("castOverlays", casting.Overlays);
            AddText("castOverlay", casting.Overlay);
            AddText("castLast", casting.Last);
        }

        if (gameOptions is not null) AddText("gameOptions", gameOptions);

        fields.Add(("uiScale", uiScale is double explicitScale ? builder.Number(explicitScale) : builder.Null()));
        fields.Add(("uiScaleRange", builder.Object(
            ("minimum", builder.Number(GameOptions.UiScaleMinimum)),
            ("maximum", builder.Number(GameOptions.UiScaleMaximum)),
            ("step", builder.Number(GameOptions.UiScaleStep)))));

        if (menu is GameMenuUiFacts paused)
        {
            AddNumber("menuPaused", paused.Paused ? 1 : 0);
            AddNumber("menuQuit", paused.QuitAvailable ? 1 : 0);
            AddNumber("menuTitle", paused.OnTitle ? 1 : 0);
            AddNumber("menuHasWorld", paused.HasWorld ? 1 : 0);
            if (paused.DebugStartsJson.Length > 0) AddText("menuDebugStarts", paused.DebugStartsJson);
            if (paused.OverlayLayersJson.Length > 0) AddText("menuOverlayLayers", paused.OverlayLayersJson);
            AddText("menuDebugRoom", paused.ActiveDebugRoom ?? string.Empty);
        }

        if (town is TownUiFacts visit)
        {
            AddNumber("townOpen", visit.Open ? 1 : 0);
            AddText("townSelected", visit.Selected);
            AddText("townSelectedName", visit.SelectedName);
            AddText("townVisit", visit.Visit);
            AddText("townPrompt", visit.Prompt);
            if (visit.Service is TownServiceUiFacts service)
            {
                AddText("townSpeaker", service.Speaker);
                AddText("townRole", service.Role);
                AddText("townSpeech", service.Text);
                AddText("townPortrait", service.Portrait);
                AddText("townChoices", service.Choices);
                AddText("townOutcome", service.Outcome);
                AddText("townHint", service.Hint);
            }
        }

        if (sceneFacts is WorldUiFacts scene)
        {
            AddNumber("revision", scene.Scene.SourceRevision);
            AddNumber("residentChunks", scene.Scene.ResidentChunkCount);
            AddNumber("solidVoxels", scene.Scene.SolidVoxelCount);
            AddNumber("overlayEntries", scene.OverlayEntries);
        }

        if (player is PlayerUiFacts facts)
        {
            AddNumber("playerX", facts.EyeX);
            AddNumber("playerY", facts.EyeY);
            AddNumber("playerZ", facts.EyeZ);
            AddNumber("yawDegrees", facts.YawDegrees);
            AddNumber("pitchDegrees", facts.PitchDegrees);
            AddNumber("grounded", facts.Grounded ? 1d : 0d);
            AddNumber("crouched", facts.Crouched ? 1d : 0d);
            AddNumber("health", facts.Health);
            AddNumber("maximumHealth", facts.MaximumHealth);
            AddNumber("defeats", facts.Defeats);
            AddNumber("experience", facts.Experience);
            AddNumber("level", facts.Level);
            AddNumber("itemsCollected", facts.ItemsCollected);
            AddNumber("stamina", facts.Stamina);
            AddNumber("maximumStamina", facts.MaximumStamina);
            AddNumber("climbing", facts.Climbing ? 1d : 0d);
            AddNumber("hitsTaken", facts.HitsTaken);
            AddNumber("submerged", facts.Submerged ? 1d : 0d);
            AddNumber("sporeMark", facts.SporeMarkSeconds);
            AddNumber("sporeMarkShare", facts.SporeMarkShare);
            AddText("building", facts.Building ?? string.Empty);
            AddText("footing", facts.Footing ?? string.Empty);
            AddText("lastEditNotice", facts.LastEditNotice ?? string.Empty);
            AddNumber("editNoticeSeq", facts.EditNoticeSequence);
            AddText("debugRoom", facts.DebugRoom ?? string.Empty);
            AddText("guideline", facts.Guideline ?? string.Empty);
            AddText("combat", facts.Combat ?? string.Empty);
        }

        if (discovery is DiscoveryUiFacts journal)
        {
            AddNumber("discoveryPlaces", journal.Places);
            AddNumber("discoveryVisited", journal.Visited);
            AddNumber("discoverySeen", journal.Seen);
            AddNumber("discoveryRefused", journal.Refused);
            AddNumber("discoveryNearest", journal.NearestMetres);
            AddNumber("discoveryLastX", journal.LastX);
            AddNumber("discoveryLastZ", journal.LastZ);
            AddNumber("discoveryLastKind", journal.LastKind);
            AddNumber("discoveryLastStage", journal.LastStage);
            AddNumber("discoveryLastTick", journal.LastTick);
            AddText("discoveryLastFound", journal.LastFound);
            AddText("journalPlaces", journal.Journal);
        }

        if (actions is ActionUiFacts requests)
        {
            AddNumber("actionsApplied", requests.Applied);
            AddNumber("actionsRefused", requests.Refused);
            AddText("lastAction", requests.Last);
            AddText("buildPalette", requests.Palette);
        }

        if (conditions is ConditionsUiFacts world)
        {
            AddText("worldTime", world.Time);
            AddNumber("daylight", world.Daylight);
            AddNumber("night", world.Night ? 1d : 0d);
            AddText("difficulty", world.Difficulty);
            AddText("difficulties", world.Difficulties);
        }

        if (survival is SurvivalUiFacts tracks)
        {
            AddNumber("satiety", tracks.Satiety);
            AddNumber("breath", tracks.Breath);
            AddNumber("maximumBreath", tracks.MaximumBreath);
            AddText("lastHarm", tracks.LastHarm);
            AddNumber("wetness", tracks.Wetness);
            AddNumber("chill", tracks.Chill);
            AddText("weather", tracks.Weather);
            AddNumber("sheltered", tracks.Sheltered ? 1 : 0);
            AddNumber("weatherWounds", tracks.WeatherWounds ? 1 : 0);
        }

        if (inventory is InventoryUiFacts carried)
        {
            AddText("carried", carried.Carried);
            AddText("packItems", carried.Items);
            AddNumber("hotbarSlots", carried.HotbarSlots);
            AddNumber("packSlots", carried.PackSlots);
            AddNumber("hotbarSelected", carried.Selected);
            AddText("recipeBook", carried.RecipeBook);
            AddNumber("packLoad", carried.Load);
            AddNumber("packLimit", carried.Limit);
            AddNumber("torches", carried.Torches);
            AddText("lastInventory", carried.Last);
            fields.Add(("hotbarEntries", BuildHotbarEntries(builder, carried)));
        }

        if (dungeon is DungeonUiFacts below)
        {
            AddText("dungeonState", below.State);
            AddNumber("dungeonProgress", below.Progress);
            AddText("dungeonPrompt", below.Prompt);
            AddNumber("dungeonCanEnter", below.CanEnter ? 1d : 0d);
            AddNumber("dungeonCanLeave", below.CanLeave ? 1d : 0d);
            AddText("dungeonLast", below.Last);
        }

        if (sled is SledUiFacts hauled)
        {
            AddNumber("sledNear", hauled.Near ? 1 : 0);
            AddNumber("sledLoad", hauled.Load);
            AddNumber("sledLimit", hauled.Limit);
            AddText("sledCargo", hauled.Cargo);
            AddNumber("sledDistance", hauled.DistanceMetres);
            AddText("expeditionPrompt", hauled.ExpeditionPrompt);
        }

        if (map is WorldMapUiFacts geography)
        {
            AddNumber("worldMapOpen", geography.Open ? 1 : 0);
            AddText("worldSeed", geography.Seed);
            AddNumber("worldSize", geography.Size);
            AddText("worldSites", geography.Sites);
            AddText("worldMessage", geography.Message);
            AddNumber("worldGeneration", geography.Generation);
            AddText("worldTravel", geography.Travel);
            AddText("worldTravelPhase", geography.TravelPhase);
            AddText("worldTravelSupplies", geography.Supplies);
            AddText("worldTravelEvent", geography.Event);
            AddNumber("worldTravelSpeed", geography.TravelSpeed);
        }

        // Single C#-owned status effect list (#11091) shared by HUD icon row & Character Sheet tooltips.
        IReadOnlyList<PlayerStatusEffect> statuses = PlayerStatusEffects.Collect(player, survival, dungeon);
        List<uint> statusNodes = new(statuses.Count);
        foreach (PlayerStatusEffect status in statuses)
        {
            statusNodes.Add(builder.Object(
                ("id", builder.String(status.Id)),
                ("name", builder.String(status.Name)),
                ("icon", builder.String(status.Icon)),
                ("severity", builder.String(status.Severity)),
                ("secondsRemaining", status.SecondsRemaining is double left ? builder.Number(left) : builder.Null()),
                ("strength", status.Strength is double strength ? builder.Number(strength) : builder.Null()),
                ("description", builder.String(status.Description))));
        }

        fields.Add(("statuses", builder.Array(statusNodes)));

        return builder.Build(builder.Object(fields));
    }

    /// <summary>
    /// Emits typed mixed-slot hotbar entries (<c>item</c> or <c>empty</c> today; extensible to
    /// <c>technique</c>, <c>formula</c>, and <c>action</c> without changing the DOM companion).
    /// </summary>
    private static uint BuildHotbarEntries(UiValueBuilder builder, InventoryUiFacts carried)
    {
        int slotCount = Math.Max(0, (int)Math.Round(carried.HotbarSlots));
        Dictionary<int, (string Id, string Name, int Count, string Use)> occupied = [];
        if (!string.IsNullOrEmpty(carried.Items))
        {
            foreach (string entry in carried.Items.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split('|');
                if (parts.Length >= 4 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
                    && slot >= 0 && slot < slotCount)
                {
                    _ = int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count);
                    occupied[slot] = (parts[1], parts[2], count, parts.Length >= 5 ? parts[4] : "material");
                }
            }
        }

        List<uint> nodes = new(slotCount);
        for (int slot = 0; slot < slotCount; slot++)
        {
            if (occupied.TryGetValue(slot, out (string Id, string Name, int Count, string Use) item))
            {
                nodes.Add(builder.Object(
                    ("slot", builder.Number(slot)),
                    ("kind", builder.String("item")),
                    ("id", builder.String(item.Id)),
                    ("label", builder.String(item.Name)),
                    ("use", builder.String(item.Use)),
                    ("count", builder.Number(item.Count)),
                    ("usable", builder.Boolean(true)),
                    ("refusal", builder.String(string.Empty))));
            }
            else
            {
                nodes.Add(builder.Object(
                    ("slot", builder.Number(slot)),
                    ("kind", builder.String("empty")),
                    ("id", builder.String(string.Empty)),
                    ("label", builder.String(string.Empty)),
                    ("use", builder.String("material")),
                    ("count", builder.Number(0)),
                    ("usable", builder.Boolean(true)),
                    ("refusal", builder.String(string.Empty))));
            }
        }

        return builder.Array(nodes);
    }
}
