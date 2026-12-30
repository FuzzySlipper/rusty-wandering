using System.Globalization;
using System.Runtime.InteropServices;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;
using EngineUiValueBuilder = Rusty.Engine.UiValueBuilder;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// The product's one UI projection: keeps all existing flat root keys for backwards compatibility
/// while emitting structured nested <see cref="UiValue"/> sub-trees (<c>statuses</c>,
/// <c>hotbarEntries</c>, <c>prompt</c>, <c>character</c>, <c>outcomeLog</c>) for RPG surfaces (#11785, #11091, #11308, #12646).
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
        GameMenuUiFacts? menu = null,
        TownUiFacts? town = null,
        ChemistryUiFacts? chemistry = null,
        IReadOnlyList<UiOutcomeEntry>? outcomeLog = null,
        ThingsPromptSnapshot? thingsPrompt = null,
        Func<EngineUiValueBuilder, uint>? writeWorldsPack = null,
        Func<EngineUiValueBuilder, uint>? writeWorldsHotbar = null,
        Func<EngineUiValueBuilder, uint>? writeWorldsCommands = null,
        Func<EngineUiValueBuilder, uint>? writeWorldsTalk = null,
        Func<EngineUiValueBuilder, uint>? writeWorldsWords = null,
        IReadOnlyList<JournalNoteUiFact>? journalNotes = null)
    {
        EngineUiValueBuilder builder = new();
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

        if (player is PlayerUiFacts activePlayer)
        {
            AddText("promptDevice", activePlayer.OnController ? "controller" : "keyboard");
            AddNumber("weaponReady", activePlayer.WeaponReady ? 1 : 0);
        }

        if (menu is GameMenuUiFacts paused)
        {
            AddNumber("menuPaused", paused.Paused ? 1 : 0);
            AddNumber("menuPassing", paused.PassingInPause ? 1 : 0);
            AddNumber("menuQuit", paused.QuitAvailable ? 1 : 0);
            AddNumber("menuTitle", paused.OnTitle ? 1 : 0);
            AddNumber("menuHasWorld", paused.HasWorld ? 1 : 0);
            if (paused.DebugStartsJson.Length > 0) AddText("menuDebugStarts", paused.DebugStartsJson);
            if (paused.OverlayLayersJson.Length > 0) AddText("menuOverlayLayers", paused.OverlayLayersJson);
            AddText("menuDebugRoom", paused.ActiveDebugRoom ?? string.Empty);
            AddNumber("radialOpenSequence", paused.RadialOpenSequence);
            AddNumber("screenOpenSequence", paused.ScreenOpenSequence);
            if (!string.IsNullOrEmpty(paused.ScreenOpenTarget)) AddText("screenOpenTarget", paused.ScreenOpenTarget);
            AddNumber("screenStickOwned", paused.ScreenStickOwned ? 1 : 0);
            AddNumber("screenStickX", paused.ScreenStickX);
            AddNumber("screenStickY", paused.ScreenStickY);
            if (!string.IsNullOrEmpty(paused.ScreenFocusOwner)) AddText("screenFocusOwner", paused.ScreenFocusOwner);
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
            AddNumber("aiming", facts.AimingThroughSights ? 1d : 0d);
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
            AddNumber("airShowing", tracks.AirShowing ? 1d : 0d);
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
            fields.Add(("hotbarEntries", BuildHotbarEntries(builder, carried, actions)));
            fields.Add(("slotDropRules", BuildSlotDropRulesNode(builder, carried.SlotDropRules)));
            if (carried.Equipment is IReadOnlyList<EquippedSlotUiFact> wornSlots)
            {
                fields.Add(("equipment", BuildEquipmentNode(builder, wornSlots)));
            }
            if (carried.EquipmentSummary is EquipmentSummaryUiFact gearSummary)
            {
                fields.Add(("equipmentSummary", BuildEquipmentSummaryNode(builder, gearSummary)));
            }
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
            AddText("sledNotice", hauled.Notice);
            AddNumber("sledNoticeSeq", hauled.NoticeSequence);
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
            AddText("worldTravelWarning", geography.Warning);
            AddNumber("worldPreparing", geography.Preparing ? 1 : 0);
            AddNumber("worldWeatherPreparing", geography.WeatherPreparing ? 1 : 0);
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

        fields.Add(("statuses", builder.Array(CollectionsMarshal.AsSpan(statusNodes))));

        // Unified C#-owned contextual prompt (#11308, #11785, #12646, #13108): dynamic Controls.Label(Use) for last gameplay device.
        fields.Add(("prompt", BuildPrompt(builder, player, town, dungeon, thingsPrompt)));

        // Structured Character Sheet & Calendar facts (#11785).
        if (player is not null || conditions is not null || survival is not null || discovery is not null || inventory is not null)
        {
            fields.Add(("character", BuildCharacter(builder, player, conditions, survival, discovery, inventory)));
        }

        // Structured C#-owned outcome log with monotonic IDs so identical consecutive messages still appear (#11785).
        IReadOnlyList<UiOutcomeEntry> logSource = outcomeLog ?? actions?.Outcomes ?? [];
        List<uint> logNodes = new(logSource.Count);
        foreach (UiOutcomeEntry entry in logSource)
        {
            logNodes.Add(builder.Object(
                ("id", builder.Number(entry.Id)),
                ("text", builder.String(entry.Text)),
                ("tone", builder.String(entry.Tone))));
        }

        fields.Add(("outcomeLog", builder.Array(CollectionsMarshal.AsSpan(logNodes))));

        // Structured compass markers: journal landmarks + sled + home/camp + active waypoint (#11783 R11783-3, R11783-12).
        fields.Add(("compassMarkers", BuildCompassMarkers(builder, player, discovery, sled, dungeon, map)));

        // Structured Command Radial context: current place + C#-owned command availability & refusal reasons (#11783 R11783-5, R11783-15).
        fields.Add(("radialContext", BuildRadialContext(builder, player, survival, dungeon, town, map, actions)));

        // C#-owned bindable hotbar catalog (formulas, field actions, techniques) for Pack's hotbar binder (#11785 R11785-9).
        if (actions?.BindableEntries is IReadOnlyList<HotbarBindOption> bindables && bindables.Count > 0)
        {
            List<uint> bindNodes = new(bindables.Count);
            foreach (HotbarBindOption opt in bindables)
            {
                bindNodes.Add(builder.Object(
                    ("kind", builder.String(opt.Kind)),
                    ("id", builder.String(opt.Id)),
                    ("label", builder.String(opt.Label))));
            }

            fields.Add(("bindableHotbarEntries", builder.Array(CollectionsMarshal.AsSpan(bindNodes))));
        }

        if (writeWorldsPack is not null)
        {
            fields.Add(("worldsPack", writeWorldsPack(builder)));
        }

        if (writeWorldsHotbar is not null)
        {
            fields.Add(("worldsHotbar", writeWorldsHotbar(builder)));
        }

        if (writeWorldsCommands is not null)
        {
            fields.Add(("worldsCommands", writeWorldsCommands(builder)));
        }

        if (writeWorldsTalk is not null)
        {
            fields.Add(("worldsTalk", writeWorldsTalk(builder)));
        }

        if (writeWorldsWords is not null)
        {
            fields.Add(("worldsWords", writeWorldsWords(builder)));
        }

        if (journalNotes is { Count: > 0 })
        {
            List<uint> noteNodes = new(journalNotes.Count);
            foreach (JournalNoteUiFact note in journalNotes)
            {
                noteNodes.Add(builder.Object(
                    ("id", builder.String(note.Id)),
                    ("heading", builder.String(note.Heading)),
                    ("speaker", builder.String(note.Speaker)),
                    ("when", builder.String(note.When)),
                    ("body", builder.String(note.Body)),
                    ("settled", builder.Boolean(note.Settled))));
            }

            fields.Add(("journalNotes", builder.Array(CollectionsMarshal.AsSpan(noteNodes))));
        }

        return builder.Build(builder.Object(CollectionsMarshal.AsSpan(fields)));
    }

    private static uint BuildCompassMarkers(
        EngineUiValueBuilder builder,
        PlayerUiFacts? player,
        DiscoveryUiFacts? discovery,
        SledUiFacts? sled,
        DungeonUiFacts? dungeon,
        WorldMapUiFacts? map)
    {
        // Separate spaces (caves/dungeons, debug rooms) publish space-local coordinates; never project overworld bearings against them (#11783 R11783-12).
        if (player is { InSeparateSpace: true } || dungeon is { State: "inside" })
        {
            return builder.Array([]);
        }

        List<uint> nodes = [];

        if (sled is SledUiFacts hauled && !double.IsNaN(hauled.X) && !double.IsNaN(hauled.Z))
        {
            nodes.Add(builder.Object(
                ("id", builder.String("sled")),
                ("label", builder.String("Sled")),
                ("kind", builder.String("sled")),
                ("x", builder.Number(hauled.X)),
                ("z", builder.Number(hauled.Z)),
                ("visited", builder.Boolean(true))));
        }

        if (map is WorldMapUiFacts geography)
        {
            if (geography.HasWaypoint)
            {
                nodes.Add(builder.Object(
                    ("id", builder.String("waypoint")),
                    ("label", builder.String("Waypoint")),
                    ("kind", builder.String("waypoint")),
                    ("x", builder.Number(geography.WaypointX)),
                    ("z", builder.Number(geography.WaypointZ)),
                    ("visited", builder.Boolean(true))));
            }

            if (!string.IsNullOrEmpty(geography.Sites))
            {
                foreach (string entry in geography.Sites.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] parts = entry.Split('|');
                    if (parts.Length < 7) continue;
                    string kind = parts[6];
                    if (kind is not ("home" or "town" or "boat")) continue;
                    if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                        || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                        continue;
                    nodes.Add(builder.Object(
                        ("id", builder.String(parts[0])),
                        ("label", builder.String(parts[1])),
                        ("kind", builder.String(kind == "home" ? "camp" : kind)),
                        ("x", builder.Number(x)),
                        ("z", builder.Number(z)),
                        ("visited", builder.Boolean(true))));
                }
            }
        }

        if (discovery is DiscoveryUiFacts journal && !string.IsNullOrEmpty(journal.Journal))
        {
            foreach (string entry in journal.Journal.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split('|');
                if (parts.Length == 4
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double x4)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z4))
                {
                    // Live DiscoveryModule format: name|stage|x|z (#11783 R11783-7).
                    string label = parts[0];
                    string kind = label.Contains("cave", StringComparison.OrdinalIgnoreCase)
                        || label.Contains("dungeon", StringComparison.OrdinalIgnoreCase)
                        ? "cave"
                        : "landmark";
                    nodes.Add(builder.Object(
                        ("id", builder.String($"lm:{label}:{parts[2]}:{parts[3]}")),
                        ("label", builder.String(label)),
                        ("kind", builder.String(kind)),
                        ("x", builder.Number(x4)),
                        ("z", builder.Number(z4)),
                        ("visited", builder.Boolean(string.Equals(parts[1], "visited", StringComparison.OrdinalIgnoreCase)))));
                }
                else if (parts.Length >= 5
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double x5)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z5))
                {
                    nodes.Add(builder.Object(
                        ("id", builder.String($"lm:{parts[1]}:{parts[2]}:{parts[3]}")),
                        ("label", builder.String(parts[1])),
                        ("kind", builder.String(parts[0])),
                        ("x", builder.Number(x5)),
                        ("z", builder.Number(z5)),
                        ("visited", builder.Boolean(parts[4] == "1" || string.Equals(parts[4], "visited", StringComparison.OrdinalIgnoreCase)))));
                }
            }
        }

        return builder.Array(CollectionsMarshal.AsSpan(nodes));
    }

    private static uint BuildRadialContext(
        EngineUiValueBuilder builder,
        PlayerUiFacts? player,
        SurvivalUiFacts? survival,
        DungeonUiFacts? dungeon,
        TownUiFacts? town,
        WorldMapUiFacts? map,
        ActionUiFacts? actions)
    {
        string place = !string.IsNullOrEmpty(town?.SelectedName) ? town.Value.SelectedName
            : !string.IsNullOrEmpty(town?.PromptPlace) ? town.Value.PromptPlace
            : dungeon is { State: "inside" } ? "Underground Cavern"
            : !string.IsNullOrEmpty(map?.CurrentPlace) ? map.Value.CurrentPlace
            : !string.IsNullOrEmpty(player?.DebugRoom) ? player.Value.DebugRoom
            : "Wilderness";

        string restReason = survival?.RestRefusal ?? string.Empty;
        bool restAllowed = string.IsNullOrEmpty(restReason);

        bool canEnter = dungeon?.CanEnter ?? false;
        bool canLeave = dungeon?.CanLeave ?? false;
        bool inside = dungeon is { State: "inside" };
        string caveReason = inside
            ? (canLeave ? string.Empty : "Return to the cavern exit to leave")
            : (canEnter ? string.Empty : "Stand at a cave entrance to descend");

        bool undoAllowed = actions?.UndoAllowed ?? false;
        string undoReason = undoAllowed
            ? string.Empty
            : (!string.IsNullOrEmpty(actions?.UndoReason) ? actions.Value.UndoReason : "Nothing to undo.");

        return builder.Object(
            ("place", builder.String(place)),
            ("restAllowed", builder.Boolean(restAllowed)),
            ("restReason", builder.String(restReason)),
            ("enterAllowed", builder.Boolean(canEnter)),
            ("leaveAllowed", builder.Boolean(canLeave)),
            ("caveReason", builder.String(caveReason)),
            ("undoAllowed", builder.Boolean(undoAllowed)),
            ("undoReason", builder.String(undoReason)));
    }

    private static uint BuildPrompt(
        EngineUiValueBuilder builder,
        PlayerUiFacts? player,
        TownUiFacts? town,
        DungeonUiFacts? dungeon,
        ThingsPromptSnapshot? thingsPrompt = null)
    {
        bool townOpen = town is { Open: true };
        if (townOpen) return builder.Null();

        string useKb = player?.UseKeyLabel ?? "E";
        string usePad = player?.UseControllerLabel ?? "X";
        bool onController = player?.OnController == true;
        string activeUse = onController
            ? (usePad.Length > 0 ? usePad : (useKb.Length > 0 ? useKb : "Unbound"))
            : (useKb.Length > 0 ? useKb : (usePad.Length > 0 ? usePad : "Unbound"));
        string deviceName = onController ? "controller" : "keyboard";

        if (thingsPrompt is ThingsPromptSnapshot liveThing)
        {
            string refusal = liveThing.Refusal ?? string.Empty;
            string detail = refusal.Length > 0 ? refusal : liveThing.Detail;
            List<uint> choiceNodes = new(liveThing.Choices.Count);
            for (int i = 0; i < liveThing.Choices.Count; i++)
            {
                ThingsPromptChoice c = liveThing.Choices[i];
                choiceNodes.Add(builder.Object(
                    ("verbId", builder.String(c.VerbId)),
                    ("label", builder.String(c.Label)),
                    ("refusal", builder.String(c.Refusal ?? string.Empty))));
            }

            return builder.Object(
                ("action", builder.String(liveThing.Action)),
                ("label", builder.String(liveThing.Label)),
                ("verb", builder.String(string.Empty)),
                ("target", builder.String(liveThing.Label)),
                ("detail", builder.String(detail)),
                ("refusal", builder.String(refusal)),
                ("keyboardKey", builder.String(useKb)),
                ("controllerButton", builder.String(usePad)),
                ("activeKey", builder.String(activeUse)),
                ("device", builder.String(deviceName)),
                ("showingList", builder.Boolean(liveThing.ShowingList)),
                ("chosenIndex", builder.Number(liveThing.ChosenIndex)),
                ("choices", builder.Array(CollectionsMarshal.AsSpan(choiceNodes))));
        }

        if (town is TownUiFacts visit && !string.IsNullOrEmpty(visit.Prompt))
        {
            string speaker = !string.IsNullOrEmpty(visit.PromptSpeaker) ? visit.PromptSpeaker : visit.Prompt;
            string label = !string.IsNullOrEmpty(visit.PromptSpeaker) ? $"Talk to {visit.PromptSpeaker}" : visit.Prompt;
            return builder.Object(
                ("action", builder.String("talk")),
                ("label", builder.String(label)),
                ("verb", builder.String("Talk to")),
                ("target", builder.String(speaker)),
                ("detail", builder.String(visit.PromptPlace)),
                ("keyboardKey", builder.String(useKb)),
                ("controllerButton", builder.String(usePad)),
                ("activeKey", builder.String(activeUse)),
                ("device", builder.String(deviceName)));
        }

        if (dungeon is DungeonUiFacts below && !string.IsNullOrEmpty(below.Prompt))
        {
            // Publish complete C#-owned actionable labels for live dungeon entrance/exit copy (#11308, #11785, #12727, #12646).
            string action = below.CanEnter ? "enter" : below.CanLeave ? "leave" : "info";
            string label = below.CanEnter ? "Enter dungeon"
                : below.CanLeave ? "Leave dungeon"
                : below.Prompt;
            string verb = below.CanEnter ? "Enter" : below.CanLeave ? "Leave" : string.Empty;
            string target = below.CanEnter ? "dungeon" : below.CanLeave ? "dungeon" : below.Prompt;
            string detail = below.CanEnter || below.CanLeave
                ? below.Prompt
                : string.Empty;
            bool actionable = below.CanEnter || below.CanLeave;
            string kb = actionable ? useKb : string.Empty;
            string pad = actionable ? usePad : string.Empty;
            string active = actionable ? activeUse : string.Empty;
            return builder.Object(
                ("action", builder.String(action)),
                ("label", builder.String(label)),
                ("verb", builder.String(verb)),
                ("target", builder.String(target)),
                ("detail", builder.String(detail)),
                ("keyboardKey", builder.String(kb)),
                ("controllerButton", builder.String(pad)),
                ("activeKey", builder.String(active)),
                ("device", builder.String(deviceName)));
        }

        return builder.Null();
    }

    private static uint BuildCharacter(
        EngineUiValueBuilder builder,
        PlayerUiFacts? player,
        ConditionsUiFacts? conditions,
        SurvivalUiFacts? survival,
        DiscoveryUiFacts? discovery,
        InventoryUiFacts? inventory)
    {
        List<(string Key, uint Value)> entries = [];
        if (player is PlayerUiFacts p)
        {
            entries.Add(("level", builder.Number(p.Level)));
            entries.Add(("experience", builder.Number(p.Experience)));
            // Omit nextLevelExperience when no further level target exists (at level cap, #11785 R11785-23).
            if (p.NextLevelExperience > 0)
            {
                entries.Add(("nextLevelExperience", builder.Number(p.NextLevelExperience)));
            }
            entries.Add(("defeats", builder.Number(p.Defeats)));
            entries.Add(("itemsCollected", builder.Number(p.ItemsCollected)));
            entries.Add(("attributes", builder.Array([
                builder.Object(("id", builder.String("might")), ("name", builder.String("Might")), ("value", builder.Number(p.Might))),
                builder.Object(("id", builder.String("agility")), ("name", builder.String("Agility")), ("value", builder.Number(p.Agility))),
                builder.Object(("id", builder.String("vitality")), ("name", builder.String("Vitality")), ("value", builder.Number(p.Vitality))),
                builder.Object(("id", builder.String("will")), ("name", builder.String("Will")), ("value", builder.Number(p.Will))),
            ])));
        }

        if (conditions is ConditionsUiFacts c)
        {
            entries.Add(("calendar", builder.Object(
                ("year", builder.Number(c.Year)),
                ("season", builder.String(c.Season)),
                ("day", builder.Number(c.Day)),
                ("time", builder.String(c.Time)),
                ("night", builder.Boolean(c.Night)))));
        }

        if (survival is SurvivalUiFacts s)
        {
            entries.Add(("weather", builder.String(s.Weather)));
            entries.Add(("sheltered", builder.Boolean(s.Sheltered)));
        }

        if (inventory is InventoryUiFacts inv)
        {
            entries.Add(("packLoad", builder.Number(inv.Load)));
            entries.Add(("packLimit", builder.Number(inv.Limit)));
            if (inv.EquipmentSummary is EquipmentSummaryUiFact gear)
            {
                entries.Add(("armour", builder.Number(gear.Armour)));
                entries.Add(("guardBonus", builder.Number(gear.GuardBonus)));
                entries.Add(("warmth", builder.Number(Math.Round(gear.Warmth * 100d))));
                entries.Add(("waterproof", builder.Number(Math.Round(gear.Waterproof * 100d))));
                entries.Add(("weapon", builder.String(gear.WeaponName)));
            }
        }

        if (discovery is DiscoveryUiFacts disc)
        {
            entries.Add(("placesCharted", builder.Number(disc.Places)));
            entries.Add(("placesVisited", builder.Number(disc.Visited)));
        }

        return builder.Object(CollectionsMarshal.AsSpan(entries));
    }

    /// <summary>
    /// Emits typed mixed-slot hotbar entries merging C#-owned non-item bindings (<c>formula</c>,
    /// <c>action</c>, <c>technique</c>) with inventory <c>item</c> slots and <c>empty</c> slots (#11785).
    /// </summary>
    private static uint BuildSlotDropRulesNode(EngineUiValueBuilder builder, IReadOnlyList<SlotDropRule>? rules)
    {
        if (rules is null || rules.Count == 0) return builder.Object([]);
        List<(string Key, uint Value)> entries = new(rules.Count);
        foreach (SlotDropRule rule in rules)
        {
            List<uint> moveNodes = new(rule.MoveTargets.Count);
            foreach (int slot in rule.MoveTargets) moveNodes.Add(builder.Number(slot));
            List<uint> splitNodes = new(rule.SplitTargets.Count);
            foreach (int slot in rule.SplitTargets) splitNodes.Add(builder.Number(slot));
            entries.Add((rule.Slot.ToString(CultureInfo.InvariantCulture), builder.Object(
                ("move", builder.Array(CollectionsMarshal.AsSpan(moveNodes))),
                ("split", builder.Array(CollectionsMarshal.AsSpan(splitNodes))),
                ("equipSlot", builder.String(rule.EquipSlot ?? string.Empty)))));
        }

        return builder.Object(CollectionsMarshal.AsSpan(entries));
    }

    private static uint BuildEquipmentNode(EngineUiValueBuilder builder, IReadOnlyList<EquippedSlotUiFact> slots)
    {
        List<uint> nodes = new(slots.Count);
        foreach (EquippedSlotUiFact slot in slots)
        {
            List<uint> unequipNodes = [];
            if (slot.UnequipTargets is IReadOnlyList<int> targets)
            {
                foreach (int target in targets) unequipNodes.Add(builder.Number(target));
            }

            nodes.Add(builder.Object(
                ("slotId", builder.String(slot.SlotId)),
                ("label", builder.String(slot.Label)),
                ("equipped", builder.Boolean(slot.Equipped)),
                ("itemId", builder.String(slot.ItemId)),
                ("itemName", builder.String(slot.ItemName)),
                ("armour", builder.Number(slot.Armour)),
                ("guardBonus", builder.Number(slot.GuardBonus)),
                ("warmth", builder.Number(Math.Round(slot.Warmth * 100d))),
                ("waterproof", builder.Number(Math.Round(slot.Waterproof * 100d))),
                ("weaponId", builder.String(slot.WeaponId)),
                ("summary", builder.String(slot.Summary)),
                ("unequipTargets", builder.Array(CollectionsMarshal.AsSpan(unequipNodes)))));
        }

        return builder.Array(CollectionsMarshal.AsSpan(nodes));
    }

    private static uint BuildEquipmentSummaryNode(EngineUiValueBuilder builder, EquipmentSummaryUiFact summary) =>
        builder.Object(
            ("armour", builder.Number(summary.Armour)),
            ("guardBonus", builder.Number(summary.GuardBonus)),
            ("warmth", builder.Number(Math.Round(summary.Warmth * 100d))),
            ("waterproof", builder.Number(Math.Round(summary.Waterproof * 100d))),
            ("weapon", builder.String(summary.WeaponName)));

    private static uint BuildHotbarEntries(EngineUiValueBuilder builder, InventoryUiFacts carried, ActionUiFacts? actions)
    {
        int slotCount = Math.Max(0, (int)Math.Round(carried.HotbarSlots));
        Dictionary<int, HotbarSlotBinding> bound = [];
        if (actions?.HotbarBindings is IReadOnlyList<HotbarSlotBinding> bindings)
        {
            foreach (HotbarSlotBinding binding in bindings)
            {
                if (binding.Slot >= 0 && binding.Slot < slotCount)
                {
                    bound[binding.Slot] = binding;
                }
            }
        }

        Dictionary<int, (string Id, string Name, int Count, string Use)> occupied = [];
        bool carriesTorch = false;
        if (!string.IsNullOrEmpty(carried.Items))
        {
            foreach (string entry in carried.Items.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split('|');
                if (parts.Length >= 4 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot))
                {
                    _ = int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count);
                    if (string.Equals(parts[1], "torch", StringComparison.Ordinal) && count > 0)
                    {
                        carriesTorch = true;
                    }

                    if (slot >= 0 && slot < slotCount)
                    {
                        occupied[slot] = (parts[1], parts[2], count, parts.Length >= 5 ? parts[4] : "material");
                    }
                }
            }
        }

        List<uint> nodes = new(slotCount);
        for (int slot = 0; slot < slotCount; slot++)
        {
            if (bound.TryGetValue(slot, out HotbarSlotBinding custom))
            {
                // Preserve WanderingActions refusal reasons (e.g. no reachable surface, #12729 R12729-1) while keeping
                // Place Light's torch-count lockstep for legacy snapshots where only torch count changed (#11785 R11785-17).
                bool usable = custom.Usable;
                string refusal = custom.Refusal;
                if (string.Equals(custom.Kind, "action", StringComparison.Ordinal)
                    && (string.Equals(custom.Id, "light", StringComparison.Ordinal)
                        || string.Equals(custom.Id, "place-torch", StringComparison.Ordinal)))
                {
                    if (!carriesTorch)
                    {
                        usable = false;
                        refusal = "Carrying no torch";
                    }
                    else if (!usable && string.Equals(refusal.TrimEnd('.'), "Carrying no torch", StringComparison.OrdinalIgnoreCase))
                    {
                        usable = true;
                        refusal = string.Empty;
                    }
                }

                nodes.Add(builder.Object(
                    ("slot", builder.Number(slot)),
                    ("kind", builder.String(custom.Kind)),
                    ("id", builder.String(custom.Id)),
                    ("label", builder.String(custom.Label)),
                    ("use", builder.String(custom.Use)),
                    ("count", builder.Number(custom.Count)),
                    ("usable", builder.Boolean(usable)),
                    ("refusal", builder.String(refusal))));
            }
            else if (occupied.TryGetValue(slot, out (string Id, string Name, int Count, string Use) item))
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

        return builder.Array(CollectionsMarshal.AsSpan(nodes));
    }
}
