using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Input;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// The player-facing UI's way into the game. It reads the UI's action claims from an update's
/// input, aims each at what the player is looking at, hands it to the owner that performs it - the
/// blast or build module - and publishes what it came to. It holds no game state of its own beyond
/// those counts; the UI only claims intents and reads the projection.
/// </summary>
internal sealed class PlayerActionModule : IDisposable
{
    /// <summary>What a UI-placed door, light and container start as: closed, lit, empty.</summary>
    private const long DoorClosed = 0;
    private const long LightLit = 1;
    private const long ContainerEmpty = 0;

    /// <summary>The middle of a cell, from its corner.</summary>
    private const double CellCentre = 0.5d;

    private static readonly byte[] ContractUtf8 = Encoding.UTF8.GetBytes(PlayerAction.Contract);

    private readonly PlayerController player;
    private readonly BlastModule blast;
    private readonly BuildModule build;
    private readonly InventoryModule inventory;
    private readonly SurvivalModule survival;
    private readonly WorldConditionsModule conditions;
    private readonly DungeonModule dungeons;
    private readonly ProductUiPublisher ui;
    private readonly Cues cues;
    private readonly WorldFrame frame;
    private readonly CombatModule? combat;
    private WanderingActions? unified;
    private const int MaximumOutcomeLog = 6;

    private long applied;
    private long refused;
    private long outcomeSequence;
    private string last = "none";
    private bool published;
    private bool lastPublishedCanUndo;
    private readonly List<UiOutcomeEntry> outcomes = [];
    private readonly Dictionary<int, HotbarSlotBinding> hotbarBindings = [];

    internal PlayerActionModule(PlayerController player, BlastModule blast, BuildModule build, InventoryModule inventory,
        SurvivalModule survival, WorldConditionsModule conditions, DungeonModule dungeons, ProductUiPublisher ui, Cues cues, WorldFrame frame,
        CombatModule? combat = null)
    {
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.dungeons = dungeons ?? throw new ArgumentNullException(nameof(dungeons));
        this.survival = survival ?? throw new ArgumentNullException(nameof(survival));
        this.conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.blast = blast ?? throw new ArgumentNullException(nameof(blast));
        this.build = build ?? throw new ArgumentNullException(nameof(build));
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        this.combat = combat;

        this.player.OnInputCleared += () => unified?.Reset();
        this.player.OnPreStepActionEdge = ev => Unified.HandleEdge(ev);
        this.player.OnUseKeyCancel = () => unified?.UseKey.LetGo();
        this.player.OnUseKeyStep = (isDown, elapsed, eyes, forward, gatherOffers) =>
        {
            (bool acted, string? outcome) = Unified.UseKey.Update(isDown, elapsed, eyes, forward, gatherOffers);
            if (acted && !string.IsNullOrEmpty(outcome))
            {
                this.player.PublishNotice(outcome);
            }
        };
        if (this.combat is not null)
        {
            this.combat.OnStepped = dt => Unified.Stepped(dt);
        }
    }

    /// <summary>Callback wired by <see cref="CraftSurviveProduct"/> to open the Command Radial from shared <see cref="WanderingActions"/> (#12727 R12727-1).</summary>
    internal Action? OpenRadial { get; set; }

    /// <summary>Callback wired by <see cref="CraftSurviveProduct"/> to open a player screen (pack/character/fieldcraft/journal) from shared <see cref="WanderingActions"/> (#12646 R12646-7).</summary>
    internal Action<string>? OpenScreen { get; set; }

    /// <summary>Unified <see cref="WanderingActions"/> router for keys, buffered presses, UseKey, and words commands (#12727).</summary>
    internal WanderingActions Unified => unified ??= CreateUnified();

    public void Dispose()
    {
        unified?.Dispose();
        unified = null;
    }

    private WanderingActions CreateUnified() => new(player.Spatial, () => player.Session, new WanderingActionBindings
    {
        HasPickaxeInHand = () => combat?.HasPickaxeInHand == true,
        HasBuildToolInHand = () => combat?.HasBuildToolInHand == true,
        IsSwingBusy = () => combat?.Swing.Busy == true,
        HasDigTarget = dir => player.HasDigTarget(dir),
        HasTorchInPack = () => inventory.Count(ItemCatalog.Torch) > 0,
        HasTorchSurface = dir => player.Aim(TerrainConstants.EditReach, dir).Outcome == TerrainPickOutcome.Picked,
        CanUndo = () => CanUndoBuild,
        BeginStrike = () => combat?.BeginStrike(),
        BeginPickaxeDig = dir => combat?.BeginPickaxeDig(dir),
        SetHoldDig = held => combat?.SetHoldDig(held),
        PlaceTorch = PlaceTorchFromWords,
        Undo = () =>
        {
            ExecuteUndo();
            return last;
        },
        UseFaced = _ => player.UseFacedNow(),
        Climb = () => player.RequestClimb(),
        ReadyWeapon = () => combat?.ToggleWeaponReady(),
        SetAiming = held => combat?.SetAimHeld(held),
        IsAimSwitched = () => player.InputState.IsAimSwitched,
        Cast = () =>
        {
            if (Casting is null)
            {
                Refuse("cast: casting is not ready");
                return;
            }
            string outcome = Casting.Cast();
            if (outcome.StartsWith("refused", StringComparison.Ordinal)) Refuse($"cast: {outcome}");
            else Accept($"cast: {outcome}");
        },
        OpenRadial = () => OpenRadial?.Invoke(),
        OpenScreen = tab => OpenScreen?.Invoke(tab),
        UseHotbar = UseSelected,
        SelectCombatWeapon = slot => combat?.SelectCombatLabWeapon(slot) == true,
        Rest = () =>
        {
            long refusedBefore = survival.RestsRefused;
            string outcome = survival.Rest();
            Settle("rest", outcome, survival.RestsRefused > refusedBefore);
            return outcome;
        },
        Talk = () =>
        {
            if (Talk?.Invoke() == true)
            {
                Accept("talk: opened conversation");
                return "opened conversation";
            }
            Refuse("talk: nobody is within reach to talk to");
            return "nobody is within reach to talk to";
        },
        EnterCave = () =>
        {
            long refusedBefore = dungeons.Refused;
            string outcome = dungeons.Enter();
            Settle("enter", outcome, dungeons.Refused > refusedBefore, Cue.Portal);
            return outcome;
        },
        LeaveCave = () =>
        {
            long refusedBefore = dungeons.Refused;
            string outcome = dungeons.Leave();
            Settle("leave", outcome, dungeons.Refused > refusedBefore, Cue.Portal);
            return outcome;
        },
        ResolveDirection = word => player.ResolveDirection(word),
    });

    /// <summary>Executes a typed spot-action line (<c>dig</c>, <c>place wall</c>, <c>place torch</c>, <c>undo</c>, etc.) through <see cref="Unified"/>.</summary>
    internal string ExecuteWords(string line)
    {
        RustyWorlds.Playing.Refusal? refusal = Unified.ExecuteWords(line, out string summary);
        if (refusal is not null)
        {
            Refuse(summary);
            PublishActionsSnapshot();
            return $"refused: {summary}";
        }

        Accept(summary);
        PublishActionsSnapshot();
        return summary;
    }

    private string PlaceTorchFromWords(Vector3? directionOverride)
    {
        TerrainPick aim = player.Aim(TerrainConstants.EditReach, directionOverride);
        if (aim.Outcome != TerrainPickOutcome.Picked)
            return WanderingActions.NothingForTorchRefusal;
        long builtBefore = Built;
        PlaceLight(aim.Adjacent);
        if (Built > builtBefore)
        {
            cues.RaiseAt(Cue.Place, frame.ToLocal(aim.Adjacent.X + CellCentre, aim.Adjacent.Y + CellCentre, aim.Adjacent.Z + CellCentre));
            return $"placed a torch at {aim.Adjacent.X},{aim.Adjacent.Y},{aim.Adjacent.Z}";
        }
        return build.Feedback.Message;
    }

    private void PublishActionsSnapshot()
    {
        bool canUndoNow = CanUndoBuild;
        lastPublishedCanUndo = canUndoNow;
        ui.PublishActions(new ActionUiFacts(
            applied, refused, last, BuildPalette.Names,
            SnapshotHotbarBindings(), [.. outcomes], SnapshotBindableEntries(),
            UndoAllowed: canUndoNow,
            UndoReason: canUndoNow ? string.Empty : BuildModule.NothingToUndoReason));
        published = true;
    }

    internal string Readout() => $"actions applied={applied} refused={refused} last={last}";

    /// <summary>Changes one of the game's own options (#9759) and says what it now is; refuses with <see cref="FormatException"/>.</summary>
    internal Func<string, int, string>? ChooseOption { get; set; }

    /// <summary>Talks to the town keeper the player faces (#11405), before the use key uses what the hotbar holds; false when none is faced.</summary>
    internal Func<bool>? Talk { get; set; }

    /// <summary>The development magic compiler (#10529), which composes, casts and shows the field's quantities.</summary>
    internal Chemistry.ChemistryCasting? Casting { get; set; }

    private enum ClaimFilter
    {
        Options,
        PausedMenu,
        Play,
    }

    /// <summary>
    /// Returns true for Pack &amp; Gear and Fieldcraft menu actions that remain valid while the game
    /// is held under the unified Player Menu pause state (#11784 R11784-22) without advancing simulation.
    /// </summary>
    internal static bool IsPausedMenuAction(PlayerAction action) => action.Kind switch
    {
        PlayerActionKind.Move
        or PlayerActionKind.Drop
        or PlayerActionKind.Equip
        or PlayerActionKind.Unequip
        or PlayerActionKind.Craft
        or PlayerActionKind.Select
        or PlayerActionKind.Bind => true,
        PlayerActionKind.Use => !string.IsNullOrEmpty(action.Name),
        _ => false,
    };

    /// <summary>
    /// Applies the player's hotbar selection, routes physical action edges through <see cref="WanderingActions"/>
    /// (combat, pickaxe dig, aiming, ready/stow, cast, hotbar use, Combat Lab weapon switching), then claims UI
    /// payloads in arrival order.
    /// </summary>
    internal void Update(ProductUpdate update)
    {
        (int pick, int steps, bool hotbarUse) = player.HotbarRequests;
        inventory.Select(pick, steps);

        bool acted = false;
        foreach (ActionEvent ev in player.InputState.Happened)
        {
            // Climb, Use, and Radial are dispatched via shared WanderingActions during PlayerController.Update
            // before StepCharacter so movement, boarding, and radial handoff occur on the same step.
            if (ev.Action == WanderingControls.Climb
                || ev.Action == WanderingControls.Use
                || ev.Action == WanderingControls.Radial
                || ev.Action == WanderingControls.RadialSelect)
            {
                continue;
            }

            if (ev.Action == WanderingControls.HotbarUse && ev.Edge == ActionEdge.Pressed)
                acted = true;

            Unified.HandleEdge(ev);
        }

        Claimed(update, ClaimFilter.Play, acted || hotbarUse);
    }

    /// <summary>
    /// Applies the option changes the UI claimed in this update (#9916 review). They are the install's,
    /// not play, so they apply while the game is held under the pause menu or the map is open, where
    /// the rest of the actions wait.
    /// </summary>
    internal void UpdateOptions(ProductUpdate update) => Claimed(update, ClaimFilter.Options, false);

    /// <summary>
    /// Applies Pack &amp; Gear and Fieldcraft actions claimed while paused under the unified Player Menu
    /// (#11784 R11784-22), publishing updated inventory/action projections without advancing world simulation.
    /// </summary>
    internal void UpdatePausedMenu(ProductUpdate update) => Claimed(update, ClaimFilter.PausedMenu, false);

    /// <summary>Applies the claimed actions matching <paramref name="filter"/> and publishes the outcome.</summary>
    private void Claimed(ProductUpdate update, ClaimFilter filter, bool claimed)
    {
        foreach (ProductInputEvent input in update.Input)
        {
            if (input.ValueKind != InputValueKind.ProductPayload || !input.PayloadContract.Span.SequenceEqual(ContractUtf8))
            {
                continue;
            }

            try
            {
                PlayerAction action = PlayerAction.Parse(input.PayloadData.Span);
                if (filter == ClaimFilter.Options)
                {
                    if (action.Kind != PlayerActionKind.Option) continue;
                }
                else if (filter == ClaimFilter.PausedMenu)
                {
                    if (action.Kind == PlayerActionKind.Option) continue;
                    if (!IsPausedMenuAction(action))
                    {
                        // Never drop a non-option claim silently while paused (#11784 R11784-23).
                        claimed = true;
                        Refuse($"{action.Kind.ToString().ToLowerInvariant()}: resume play to use this action");
                        continue;
                    }
                }
                else if (action.Kind == PlayerActionKind.Option)
                {
                    continue;
                }

                claimed = true;
                Apply(action);
            }

            // Browser payloads are untrusted input: a bad one is refused and shown, never thrown
            // out of the update. The non-option pass reports it, once.
            catch (Exception malformed) when (malformed is FormatException or JsonException)
            {
                if (filter == ClaimFilter.Options)
                {
                    continue;
                }

                claimed = true;
                Refuse($"refused: {malformed.Message}");
            }
        }

        // The first update publishes too, so the UI has the palette before anything is claimed;
        // also republish whenever Build Mode piece or stamp undo eligibility changes (#11783 R11783-15, R11783-16).
        bool canUndoNow = CanUndoBuild;
        if (claimed || !published || canUndoNow != lastPublishedCanUndo)
        {
            lastPublishedCanUndo = canUndoNow;
            ui.PublishActions(new ActionUiFacts(
                applied, refused, last, BuildPalette.Names,
                SnapshotHotbarBindings(), [.. outcomes], SnapshotBindableEntries(),
                UndoAllowed: canUndoNow,
                UndoReason: canUndoNow ? string.Empty : BuildModule.NothingToUndoReason));
            published = true;
        }
    }

    /// <summary>A fresh session: nothing has been asked for yet.</summary>
    internal void Restart()
    {
        unified?.Reset();
        applied = 0;
        refused = 0;
        outcomeSequence = 0;
        last = "none";
        outcomes.Clear();
        hotbarBindings.Clear();
        lastPublishedCanUndo = false;
        // Publish cleared bindings, undo eligibility, and outcomes immediately on restart so HUD and radial stay in sync (#11785 R11785-13, #11783 R11783-15).
        ui.PublishActions(new ActionUiFacts(
            applied, refused, last, BuildPalette.Names,
            SnapshotHotbarBindings(), [.. outcomes], SnapshotBindableEntries(),
            UndoAllowed: false,
            UndoReason: BuildModule.NothingToUndoReason));
        published = true;
    }

    private void Apply(PlayerAction action)
    {
        string name = action.Kind.ToString().ToLowerInvariant();
        if (action.Kind == PlayerActionKind.Option)
        {
            if (ChooseOption is null)
            {
                Refuse($"{name}: the options are not ready");
                return;
            }

            try
            {
                // The panel shows the new value itself: a slider dragged through its range raises no
                // message per step. A refusal is still shown.
                _ = ChooseOption(action.Name, action.OptionValue);
                applied++;
            }
            catch (FormatException refusal)
            {
                Refuse($"{name}: {refusal.Message}");
            }

            return;
        }

        if (action.Kind == PlayerActionKind.Cast)
        {
            AskShared("cast");
            return;
        }

        if (action.Kind is PlayerActionKind.Compose or PlayerActionKind.Formula or PlayerActionKind.Overlay)
        {
            if (Casting is null)
            {
                Refuse($"{name}: casting is not ready");
                return;
            }

            string outcome = action.Kind switch
            {
                PlayerActionKind.Compose => Casting.Compose(action.Name, action.Other),
                PlayerActionKind.Formula => Casting.CastFormula(action.Name),
                _ => Casting.ShowOverlay(action.Name),
            };
            if (outcome.StartsWith("refused", StringComparison.Ordinal)) Refuse($"{name}: {outcome}");
            else Accept($"{name}: {outcome}");
            return;
        }

        if (action.Kind == PlayerActionKind.Landscape)
        {
            if (player.VisitLandscape(action.Name)) Accept($"Visiting {action.Name}");
            else Refuse("Landscape visit unavailable: leave the dungeon first and choose a known study.");
            return;
        }
        if (action.Kind == PlayerActionKind.Craft)
        {
            long refusedBefore = inventory.Refused;
            Settle(name, inventory.Craft(action.Name), inventory.Refused > refusedBefore, Cue.Craft);
            return;
        }

        if (action.Kind == PlayerActionKind.Use)
        {
            if (string.IsNullOrEmpty(action.Name))
            {
                int slot = action.Slot >= 0 ? action.Slot : inventory.Selected;
                UseSlot(slot);
                return;
            }

            long refusedBefore = inventory.Refused;
            Settle(name, inventory.Use(action.Name, action.Slot), inventory.Refused > refusedBefore);
            return;
        }

        if (action.Kind == PlayerActionKind.Select)
        {
            inventory.Select(action.FromSlot, 0);
            Accept($"{name}: slot {inventory.Selected}");
            return;
        }

        if (action.Kind == PlayerActionKind.Bind)
        {
            BindHotbar(action.FromSlot, action.Name, action.Other);
            return;
        }

        if (action.Kind == PlayerActionKind.Drop)
        {
            long refusedBefore = inventory.Refused;
            Settle(name, inventory.Drop(action.FromSlot, action.Count), inventory.Refused > refusedBefore);
            return;
        }

        if (action.Kind == PlayerActionKind.Equip)
        {
            EquipmentSlot? targetSlot = null;
            if (!string.IsNullOrEmpty(action.Name))
            {
                if (!EquipmentSlots.TryParse(action.Name, out EquipmentSlot parsedTarget))
                {
                    Refuse($"equip refused: unknown equipment slot \"{action.Name}\"");
                    return;
                }
                targetSlot = parsedTarget;
            }

            long refusedBefore = inventory.Refused;
            Settle(name, inventory.Equip(action.FromSlot, targetSlot), inventory.Refused > refusedBefore);
            return;
        }

        if (action.Kind == PlayerActionKind.Unequip)
        {
            if (!EquipmentSlots.TryParse(action.Name, out EquipmentSlot equipSlot))
            {
                Refuse($"unequip refused: unknown equipment slot \"{action.Name}\"");
                return;
            }

            long refusedBefore = inventory.Refused;
            HashSet<int>? boundHotbarSlots = hotbarBindings.Count > 0 ? [.. hotbarBindings.Keys] : null;
            string outcome = inventory.Unequip(equipSlot, action.Slot, out int placedSlot, boundHotbarSlots);
            bool wasRefused = inventory.Refused > refusedBefore;
            if (!wasRefused && placedSlot >= 0)
            {
                // Placing an unequipped item into a bound hotbar slot clears the binding so the stowed item is immediately visible and selectable (#11804 R11804-4).
                hotbarBindings.Remove(placedSlot);
            }

            Settle(name, outcome, wasRefused);
            return;
        }

        if (action.Kind == PlayerActionKind.Talk)
        {
            AskShared("talk");
            return;
        }

        if (action.Kind == PlayerActionKind.ReadyWeapon)
        {
            AskShared("ready-weapon");
            return;
        }

        if (action.Kind == PlayerActionKind.Move)
        {
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Move(action.FromSlot, action.ToSlot, action.Count);
            bool wasRefused = inventory.Refused > refusedBefore;
            if (!wasRefused)
            {
                // Moving an item into a hotbar slot replaces any formula/action binding on that slot (#11784 R11784-8).
                hotbarBindings.Remove(action.ToSlot);
            }
            Settle(name, outcome, wasRefused);
            return;
        }

        if (action.Kind is PlayerActionKind.Enter or PlayerActionKind.Leave)
        {
            AskShared(action.Kind == PlayerActionKind.Enter ? "enter" : "leave");
            return;
        }

        if (action.Kind == PlayerActionKind.Rest)
        {
            AskShared("rest");
            return;
        }

        if (action.Kind == PlayerActionKind.Difficulty)
        {
            long refusedBefore = conditions.DifficultyRefused;
            Settle(name, conditions.SetDifficulty(action.Name), conditions.DifficultyRefused > refusedBefore);
            return;
        }

        // Building by hand stays off until Step 5 equips the build tool; debug build mode may enable it explicitly.
        if (PlayerActions.Builds(action.Kind) && !Building.BuildModes.Places(player.Pieces?.Mode ?? Building.BuildMode.Off))
        {
            Refuse($"{name}: {WanderingActions.NeedBuildToolRefusal}");
            return;
        }

        if (action.Kind == PlayerActionKind.Light && inventory.Count(ItemCatalog.Torch) <= 0)
        {
            Refuse("light: carrying no torch");
            return;
        }

        if (action.Kind == PlayerActionKind.Undo)
        {
            AskShared("undo");
            return;
        }

        TerrainPick aim = player.Aim();
        if (aim.Outcome != TerrainPickOutcome.Picked)
        {
            Refuse($"{name}: nothing within reach to aim at");
            return;
        }

        // A charge breaks what is aimed at; everything built goes on the aimed block's open face,
        // and a floor or wall is laid relative to where the player faces.
        VoxelAddress at = action.Kind == PlayerActionKind.Blast ? aim.Target : aim.Adjacent;
        (int X, int Z) facing = BuildStamp.Cardinal(player.AimForward.X, player.AimForward.Z);
        switch (action.Kind)
        {
            case PlayerActionKind.Blast:
                blast.Fire(at.X, at.Y, at.Z, action.Radius);
                Accept($"{name} r{action.Radius} at {at.X},{at.Y},{at.Z}: {blast.LastOutcome}");
                return;
            case PlayerActionKind.Plate:
                build.PlateAhead(at, action.Size1, action.Size2, facing, (ushort)action.Material);
                break;
            case PlayerActionKind.Wall:
                build.WallAcross(at, action.Size1, action.Size2, facing, (ushort)action.Material);
                break;
            case PlayerActionKind.Door:
                build.Door(at.X, at.Y, at.Z, DoorClosed);
                break;
            case PlayerActionKind.Light:
                PlaceLight(at);
                break;
            case PlayerActionKind.Container:
                build.Container(at.X, at.Y, at.Z, ContainerEmpty);
                break;
        }

        if (build.Feedback.Accepted)
        {
            // Seen where it was built: the middle of the aimed cell, in the session's local frame.
            Accept(build.Feedback.Message);
            cues.RaiseAt(Cue.Place, frame.ToLocal(at.X + CellCentre, at.Y + CellCentre, at.Z + CellCentre));
            return;
        }

        Refuse(build.Feedback.Message);
    }

    /// <summary>A light burns a torch - from the slot asked for, when it holds one - but only once one is actually placed.</summary>
    private void PlaceLight(VoxelAddress at, int fromSlot = -1)
    {
        long placedBefore = build.EntitiesPlaced;
        build.Light(at.X, at.Y, at.Z, LightLit);
        if (build.EntitiesPlaced > placedBefore)
        {
            inventory.Spend(ItemCatalog.Torch, fromSlot);
        }
    }

    /// <summary>
    /// Binds a typed non-item entry (<c>formula</c>, <c>action</c>, or <c>technique</c>) to a hotbar
    /// slot, or clears it with <c>empty</c> (#11785). Bound slots activate through the normal hotbar Use path.
    /// </summary>
    internal void BindHotbar(int slot, string kind, string id)
    {
        if (slot < 0 || slot >= InventorySlots.HotbarSlots)
        {
            Refuse($"bind: hotbar slot {slot} is out of range");
            return;
        }

        switch (kind)
        {
            case "empty":
                hotbarBindings.Remove(slot);
                Accept($"bind: cleared slot {slot + 1}");
                return;

            case "formula":
                if (Casting is null)
                {
                    Refuse("bind: casting is not ready");
                    return;
                }

                if (string.Equals(id, "composed", StringComparison.Ordinal))
                {
                    hotbarBindings[slot] = new HotbarSlotBinding(slot, "formula", "composed", Casting.Composed.Label, "formula");
                    Accept($"bind: {Casting.Composed.Label} bound to slot {slot + 1}");
                    return;
                }

                var formula = Casting.Formulas.FirstOrDefault(known => string.Equals(known.Id, id, StringComparison.Ordinal));
                if (formula is null)
                {
                    Refuse($"bind: unknown formula \"{id}\"");
                    return;
                }

                hotbarBindings[slot] = new HotbarSlotBinding(slot, "formula", formula.Id, formula.Label, "formula");
                Accept($"bind: {formula.Label} bound to slot {slot + 1}");
                return;

            case "action":
                string? actionLabel = id switch
                {
                    "rest" => "Rest",
                    "enter" => "Enter Cave",
                    "leave" => "Leave Cave",
                    "undo" => "Undo Build",
                    "light" => "Place Light",
                    _ => null,
                };
                if (actionLabel is null)
                {
                    Refuse($"bind: unknown field action \"{id}\"");
                    return;
                }

                hotbarBindings[slot] = new HotbarSlotBinding(slot, "action", id, actionLabel, "action");
                Accept($"bind: {actionLabel} bound to slot {slot + 1}");
                return;

            case "technique":
                string? techniqueLabel = id switch
                {
                    "steady" => "Steady Footing",
                    _ => null,
                };
                if (techniqueLabel is null)
                {
                    Refuse($"bind: unknown technique \"{id}\"");
                    return;
                }

                hotbarBindings[slot] = new HotbarSlotBinding(slot, "technique", id, techniqueLabel, "technique");
                Accept($"bind: {techniqueLabel} bound to slot {slot + 1}");
                return;

            default:
                Refuse($"bind: unsupported binding kind \"{kind}\"");
                return;
        }
    }

    private IReadOnlyList<HotbarBindOption> SnapshotBindableEntries()
    {
        List<HotbarBindOption> options = [];
        if (Casting is not null)
        {
            options.Add(new HotbarBindOption("formula", "composed", $"Formula: {Casting.Composed.Label}"));
            foreach (var formula in Casting.Formulas)
            {
                options.Add(new HotbarBindOption("formula", formula.Id, $"Formula: {formula.Label}"));
            }
        }
        options.Add(new HotbarBindOption("action", "rest", "Action: Rest"));
        options.Add(new HotbarBindOption("action", "light", "Action: Place Light"));
        options.Add(new HotbarBindOption("action", "enter", "Action: Enter Cave"));
        options.Add(new HotbarBindOption("action", "leave", "Action: Leave Cave"));
        options.Add(new HotbarBindOption("action", "undo", "Action: Undo Build"));
        options.Add(new HotbarBindOption("technique", "steady", "Technique: Steady Footing"));
        return options;
    }

    private IReadOnlyList<HotbarSlotBinding> SnapshotHotbarBindings()
    {
        if (hotbarBindings.Count == 0) return [];
        List<HotbarSlotBinding> list = new(hotbarBindings.Count);
        foreach (HotbarSlotBinding binding in hotbarBindings.Values.OrderBy(b => b.Slot))
        {
            if (binding.Kind == "formula")
            {
                bool ready = Casting is not null;
                string label = binding.Id == "composed" && Casting is not null ? Casting.Composed.Label : binding.Label;
                list.Add(binding with { Label = label, Usable = ready, Refusal = ready ? string.Empty : "Casting is not ready" });
            }
            else if (binding.Kind == "action")
            {
                (bool usable, string why) = binding.Id switch
                {
                    "light" => inventory.Count(ItemCatalog.Torch) > 0 ? (true, string.Empty) : (false, "Carrying no torch"),
                    _ => (true, string.Empty),
                };
                list.Add(binding with { Usable = usable, Refusal = why });
            }
            else
            {
                list.Add(binding);
            }
        }

        return list;
    }

    /// <summary>
    /// Uses what the selected hotbar slot holds: a bound formula/action/technique activates directly;
    /// otherwise food is eaten and a bandage applied from that slot, and a torch is placed as a light.
    /// </summary>
    private void UseSelected() => UseSlot(inventory.Selected);

    private void UseSlot(int slot)
    {
        if (hotbarBindings.TryGetValue(slot, out HotbarSlotBinding bound))
        {
            ActivateBinding(bound);
            return;
        }

        if (slot != inventory.Selected)
        {
            inventory.Select(slot, 0);
        }

        if (inventory.SelectedContents is not SlotContents held)
        {
            Refuse("use: the selected slot is empty");
            return;
        }

        switch (held.Item.Use)
        {
            case ItemUse.Food or ItemUse.Healing:
                long refusedBefore = inventory.Refused;
                Settle("use", inventory.Use(held.Item.Id, held.Slot), inventory.Refused > refusedBefore);
                return;
            case ItemUse.Light:
                TerrainPick aim = player.Aim();
                if (aim.Outcome != TerrainPickOutcome.Picked)
                {
                    Refuse("use: nothing within reach to place the torch on");
                    return;
                }

                long builtBefore = Built;
                PlaceLight(aim.Adjacent, held.Slot);
                if (Built > builtBefore)
                {
                    Accept($"use: placed a torch at {aim.Adjacent.X},{aim.Adjacent.Y},{aim.Adjacent.Z}");
                    cues.RaiseAt(Cue.Place, frame.ToLocal(aim.Adjacent.X + CellCentre, aim.Adjacent.Y + CellCentre, aim.Adjacent.Z + CellCentre));
                    return;
                }

                Refuse(build.Feedback.Message);
                return;
            default:
                Refuse($"use: {held.Item.Name.ToLowerInvariant()} is for crafting, not using");
                return;
        }
    }

    private void ActivateBinding(HotbarSlotBinding binding)
    {
        if (binding.Kind == "formula")
        {
            if (Casting is null)
            {
                Refuse("formula: casting is not ready");
                return;
            }

            string outcome = binding.Id == "composed" ? Casting.Cast() : Casting.CastFormula(binding.Id);
            if (outcome.StartsWith("refused", StringComparison.Ordinal)) Refuse($"formula: {outcome}");
            else Accept($"formula: {outcome}");
            return;
        }

        if (binding.Kind == "action")
        {
            switch (binding.Id)
            {
                case "rest":
                case "enter":
                case "leave":
                case "undo":
                    AskShared(binding.Id);
                    return;
                case "light":
                    if (inventory.Count(ItemCatalog.Torch) <= 0)
                    {
                        Refuse("light: carrying no torch");
                        return;
                    }

                    TerrainPick aim = player.Aim();
                    if (aim.Outcome != TerrainPickOutcome.Picked)
                    {
                        Refuse("light: nothing within reach to aim at");
                        return;
                    }

                    long builtBefore = Built;
                    PlaceLight(aim.Adjacent);
                    if (Built > builtBefore) Accept(build.Feedback.Message, Cue.Place);
                    else Refuse(build.Feedback.Message);
                    return;
            }
        }

        if (binding.Kind == "technique")
        {
            if (string.Equals(binding.Id, "steady", StringComparison.Ordinal))
            {
                (bool ok, string msg) = player.SteadyFooting();
                if (ok) Accept(msg);
                else Refuse(msg);
                return;
            }
            Refuse($"use: unknown technique \"{binding.Id}\"");
            return;
        }

        Refuse($"use: unsupported binding \"{binding.Kind}\"");
    }

    private bool CanUndoBuild => (player.Pieces?.CanUndo ?? false) || build.CanUndo;

    /// <summary>Dispatches a UI or bound-hotbar action through Wandering's shared <see cref="WanderingActions.Catalog"/> (#12727 R12727-1).</summary>
    private void AskShared(string actionName)
    {
        if (Unified.Catalog.Ask(new RustyWorlds.Playing.Asked(actionName)) is RustyWorlds.Playing.Refusal refusal)
        {
            Refuse(refusal.Why);
        }
    }

    private void ExecuteUndo()
    {
        // Prefer undoing Build Mode placed pieces over legacy debug terrain stamps (#11783 R11783-16).
        if (player.Pieces is { CanUndo: true } pieces && pieces.TryUndoLast(out string pieceMessage))
        {
            Accept(pieceMessage, Cue.Break);
            return;
        }

        build.Undo();
        if (build.Feedback.Accepted) Accept(build.Feedback.Message, Cue.Place);
        else Refuse(build.Feedback.Message);
    }

    /// <summary>Everything building has done so far, so an action can tell whether it built anything.</summary>
    private long Built => build.Stamps + build.EntitiesPlaced + build.Undone;

    /// <summary>Counts an owner's answer as applied or refused; an applied one is heard as <paramref name="heard"/>, if anything.</summary>
    private void Settle(string name, string outcome, bool wasRefused, Cue? heard = null)
    {
        if (wasRefused)
        {
            Refuse($"{name}: {outcome}");
        }
        else
        {
            Accept($"{name}: {outcome}", heard);
        }
    }

    private void RecordOutcome(string text, string tone)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        outcomes.Add(new UiOutcomeEntry(++outcomeSequence, text, tone));
        while (outcomes.Count > MaximumOutcomeLog) outcomes.RemoveAt(0);
    }

    private void Accept(string outcome, Cue? heard = null)
    {
        applied++;
        last = outcome;
        RecordOutcome(outcome, "ok");
        if (heard is Cue cue)
        {
            cues.Raise(cue);
        }
    }

    private void Refuse(string outcome)
    {
        refused++;
        last = outcome;
        RecordOutcome(outcome, "danger");
        cues.Raise(Cue.Refused);
    }
}
