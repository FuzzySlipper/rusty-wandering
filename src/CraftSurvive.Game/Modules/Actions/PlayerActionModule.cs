using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Handling;
using RustyWorlds.Hotbars;
using RustyWorlds.Playing;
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
    private WorldThingsModule? worldThings;
    private readonly ProductSaveSlot<HotbarState>? hotbarSaveSlot;
    private readonly ProductSaveSlot<float>? packUseHoldSaveSlot;
    private WanderingActions? unified;
    private WanderingPackUses? packUses;
    private Hotbar? hotbar;
    private HotbarUseMode hotbarMode = HotbarUseMode.ByKind;
    private bool hotbarVisible = true;
    private bool pausedMenuActive;
    private long hotbarLookEvaluations;
    private bool hotbarDirty;
    private bool executingHotbar;
    private bool lastPublishedHotbarVisible = true;
    private IReadOnlyList<HotbarSlotBinding> lastPublishedHotbar = [];
    private const int MaximumOutcomeLog = 6;

    private long applied;
    private long refused;
    private long outcomeSequence;
    private string last = "none";
    private bool published;
    private bool lastPublishedCanUndo;
    private readonly List<UiOutcomeEntry> outcomes = [];
    private readonly HashSet<int> explicitBoundSlots = [];
    private readonly Dictionary<int, string> explicitActionIds = [];
    private long hotbarRevision = 1L;

    internal PlayerActionModule(PlayerController player, BlastModule blast, BuildModule build, InventoryModule inventory,
        SurvivalModule survival, WorldConditionsModule conditions, DungeonModule dungeons, ProductUiPublisher ui, Cues cues, WorldFrame frame,
        CombatModule? combat = null, IEngineContext? engine = null, ProductStore? store = null, SaveIdentity? saveIdentity = null)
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
        if (engine is not null && store is not null && saveIdentity is SaveIdentity id)
        {
            hotbarSaveSlot = new ProductSaveSlot<HotbarState>(engine, store, SaveManifest.PlayerHotbar, new HotbarCodec(id));
            packUseHoldSaveSlot = new ProductSaveSlot<float>(engine, store, SaveManifest.PlayerPackUseHold, new PackUseHoldCodec(id));
        }

        this.inventory.ReservedHotbarSlots = () => explicitBoundSlots.Count > 0 ? new HashSet<int>(explicitBoundSlots) : null;
        this.inventory.SlotsChanged += OnInventorySlotsChanged;
        this.inventory.PackUseHandler = HandleInventoryUseViaPackUses;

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
            this.combat.IsHandBusy = () => PackUses.IsBusy;
        }
    }

    /// <summary>Callback wired by <see cref="CraftSurviveProduct"/> to route Pack &amp; Hotbar keyboard/controller actions to <c>WanderingPackScreen</c> (#13110).</summary>
    internal Func<PlayerAction, string?>? PackNavHandler { get; set; }

    /// <summary>Binds <see cref="WorldThingsModule"/> so loose-object carrying actions and hand occupancy route through <see cref="Unified"/> (#13267).</summary>
    internal void BindWorldThings(WorldThingsModule things) =>
        worldThings = things ?? throw new ArgumentNullException(nameof(things));

    internal long Applied => applied;

    internal long Refused => refused;

    /// <summary>Monotonic revision incremented whenever explicit hotbar bindings or hotbar selection change (#13110).</summary>
    internal long HotbarRevision => hotbarRevision;

    /// <summary>Snapshot of explicit non-item bindings currently placed on hotbar slots 0..8 (#13110).</summary>
    internal Dictionary<int, Asked> SnapshotExplicitBindings()
    {
        EnsureHotbarReady();
        SyncHotbarPackSlots();
        Dictionary<int, Asked> map = [];
        foreach (int slot in explicitBoundSlots)
        {
            if (SharedHotbar[slot + 1] is Asked asked)
                map[slot] = asked;
        }
        return map;
    }

    /// <summary>Replaces explicit non-item bindings on hotbar slots 0..8 after shared <see cref="RustyWorlds.Hotbars.Arranging"/> edits (#13110).</summary>
    internal void ApplyExplicitBindings(IReadOnlyDictionary<int, Asked> next)
    {
        EnsureHotbarReady();
        explicitBoundSlots.Clear();
        explicitActionIds.Clear();
        for (int s = 0; s < InventorySlots.HotbarSlots; s++)
        {
            if (next.TryGetValue(s, out Asked asked))
            {
                explicitBoundSlots.Add(s);
                if (string.Equals(asked.Do, "place-torch", StringComparison.OrdinalIgnoreCase))
                    explicitActionIds[s] = "place-torch";
                SharedHotbar.Put(s + 1, asked);
            }
            else
            {
                SharedHotbar.Put(s + 1, null);
            }
        }
        hotbarRevision++;
        SyncHotbarPackSlots();
        SaveHotbarNow();
        PublishActionsSnapshot();
    }

    /// <summary>Human-readable label for a hotbar <see cref="Asked"/> request (#13110).</summary>
    internal string DescribeAskedLabel(Asked asked)
    {
        if (string.Equals(asked.Do, "formula", StringComparison.OrdinalIgnoreCase))
        {
            string id = asked.To ?? "composed";
            return id == "composed" && Casting is not null
                ? Casting.Composed.Label
                : Casting?.Formulas.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal))?.Label ?? id;
        }

        if (string.Equals(asked.Do, "technique", StringComparison.OrdinalIgnoreCase))
            return string.Equals(asked.To, "steady", StringComparison.OrdinalIgnoreCase) ? "Steady Footing" : (asked.To ?? "Technique");

        if (string.Equals(asked.Do, "use-item", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(asked.To)
            && ItemCatalog.TryFind(asked.To, out CatalogItem item))
            return item.Name;

        return asked.Do switch
        {
            "rest" => "Rest",
            "enter" => "Enter Cave",
            "leave" => "Leave Cave",
            "undo" => "Undo Build",
            "light" => "Place Light",
            "place-torch" => "Place Torch",
            "ready-weapon" => "Ready Weapon",
            "cast" => "Cast Formula",
            _ => asked.ToString(),
        };
    }

    /// <summary>Resolves a bindable entry spec (<c>kind:id</c>) into a live <see cref="Asked"/> request for <see cref="RustyWorlds.Hotbars.Arranging"/> (#13110).</summary>
    internal bool TryResolveBindSpec(string spec, out Asked asked, out string label)
    {
        asked = default;
        label = string.Empty;
        int sep = spec.IndexOf(':');
        if (sep <= 0 || sep >= spec.Length - 1) return false;
        string kind = spec[..sep];
        string id = spec[(sep + 1)..];
        switch (kind)
        {
            case "formula":
                if (Casting is null) return false;
                if (string.Equals(id, "composed", StringComparison.Ordinal))
                {
                    asked = new Asked("formula", To: "composed");
                    label = Casting.Composed.Label;
                    return true;
                }
                var formula = Casting.Formulas.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal));
                if (formula is null) return false;
                asked = new Asked("formula", To: formula.Id);
                label = formula.Label;
                return true;

            case "action":
                (Asked? resolved, string? name) = id switch
                {
                    "rest" => (new Asked("rest"), "Rest"),
                    "enter" => (new Asked("enter"), "Enter Cave"),
                    "leave" => (new Asked("leave"), "Leave Cave"),
                    "undo" => (new Asked("undo"), "Undo Build"),
                    "light" => (new Asked("place-torch"), "Place Light"),
                    "place-torch" => (new Asked("place-torch"), "Place Torch"),
                    "ready-weapon" => (new Asked("ready-weapon"), "Ready Weapon"),
                    "cast" => (new Asked("cast"), "Cast Formula"),
                    "light-charge" => (new Asked("light-charge"), "Light Charge"),
                    "throw-charge" => (new Asked("throw-charge"), "Throw Charge"),
                    "place-keg" => (new Asked("place-keg"), "Place Powder Keg"),
                    _ => ((Asked?)null, (string?)null),
                };
                if (resolved is not Asked act || name is null) return false;
                asked = act;
                label = name;
                return true;

            case "technique":
                if (!string.Equals(id, "steady", StringComparison.Ordinal)) return false;
                asked = new Asked("technique", To: id);
                label = "Steady Footing";
                return true;

            default:
                return false;
        }
    }

    /// <summary>Callback wired by <see cref="CraftSurviveProduct"/> to open the Command Radial from shared <see cref="WanderingActions"/> (#12727 R12727-1).</summary>
    internal Action? OpenRadial { get; set; }

    /// <summary>Callback wired by <see cref="CraftSurviveProduct"/> to open a player screen (pack/character/fieldcraft/journal) from shared <see cref="WanderingActions"/> (#12646 R12646-7).</summary>
    internal Action<string>? OpenScreen { get; set; }

    /// <summary>Predicate wired by <see cref="CraftSurviveProduct"/> returning true while the pause menu is active (pack uses pass time directly, #12787).</summary>
    internal Func<bool>? IsPaused { get; set; }

    /// <summary>Predicate wired by <see cref="CraftSurviveProduct"/> returning true under a hard hold (title, town conversation, world map, or frozen diagnostic time, #12787).</summary>
    internal Func<bool>? IsHardHeld { get; set; }

    /// <summary>Shared <see cref="RustyWorlds.Time.PlayTime"/> governing pack-use time passing in pause (#12787).</summary>
    internal RustyWorlds.Time.PlayTime PlayTime => PackUses.PlayTime;

    /// <summary>Wandering's <see cref="RustyWorlds.Handling.PackUses"/> owner for timed eating, bandaging, torch placement, and paused-pack time passing (#12730, #12787).</summary>
    internal WanderingPackUses PackUses => packUses ??= CreatePackUses();

    /// <summary>Live hotbar activation mode (<c>ByKind</c> default, <c>ActAtOnce</c>, or <c>ChooseFirst</c>, #12729).</summary>
    internal HotbarUseMode HotbarMode
    {
        get => hotbarMode;
        set => hotbarMode = value;
    }

    /// <summary>Whether the hotbar HUD is currently visible on screen; <see cref="Hotbar.Look"/> only runs while true (#12729).</summary>
    internal bool HotbarVisible
    {
        get => hotbarVisible;
        set => hotbarVisible = value;
    }

    /// <summary>Diagnostic counter incremented each time <see cref="Hotbar.Look"/> evaluates a slot for visible HUD projection.</summary>
    internal long HotbarLookEvaluations => hotbarLookEvaluations;

    /// <summary>Shared <see cref="RustyWorlds.Hotbars.Hotbar"/> owning all 9 hotbar places, activation policy, and saved state (#12729).</summary>
    internal Hotbar SharedHotbar => hotbar ??= CreateHotbar();

    /// <summary>Unified <see cref="WanderingActions"/> router for keys, buffered presses, UseKey, and words commands (#12727).</summary>
    internal WanderingActions Unified => unified ??= CreateUnified();

    public void Dispose()
    {
        SaveHotbarNow();
        SavePackUseHoldNow();
        inventory.SlotsChanged -= OnInventorySlotsChanged;
        inventory.ReservedHotbarSlots = null;
        inventory.PackUseHandler = null;
        if (combat is not null) combat.IsHandBusy = null;
        packUses?.Dispose();
        packUses = null;
        unified?.Dispose();
        unified = null;
    }

    private WanderingPackUses CreatePackUses()
    {
        WanderingPackUses created = new(
            player.Spatial,
            () => player.Session,
            player,
            inventory,
            survival,
            () => pausedMenuActive || (IsPaused?.Invoke() ?? false),
            () => IsHardHeld?.Invoke() ?? false,
            dir => player.Aim(TerrainConstants.EditReach, dir).Outcome == TerrainPickOutcome.Picked,
            PlaceTorchEntityAtAim);

        if (packUseHoldSaveSlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: float savedOwed } && savedOwed > 0f)
        {
            created.RestoreOwed(savedOwed);
        }

        if (combat is not null)
        {
            // Keep waiting worlds advancing while hands swap, draw, regrip, or reload (#13194, docs/holding.md).
            created.PlayTime.Takes("changing hands", () => combat.IsChangingHands, canAct: true);
            created.PlayTime.Takes("reloading firearm", () => combat.Hands.IsWorking, canAct: true);
        }
        created.PlayTime.Changes("impact catch", () => player.Motion.HitstopRate);

        created.OnUsed += OnPackItemUsed;
        created.OnOwedCleared += () => SavePackUseHoldNow();
        return created;
    }

    private void OnPackItemUsed(PackUseNotice notice)
    {
        player.PublishNotice(notice.Message);
        SavePackUseHoldNow();
    }

    /// <summary>Saves the remaining owed pack-use hold-up time under <see cref="SaveManifest.PlayerPackUseHold"/> (#12730).</summary>
    internal bool SavePackUseHoldNow()
    {
        if (packUseHoldSaveSlot is null || packUses is null) return false;
        return packUseHoldSaveSlot.Save(packUses.OwedSeconds);
    }

    /// <summary>Reloads persisted owed hold-up time from <see cref="SaveManifest.PlayerPackUseHold"/> (for save/load verification, #12730).</summary>
    internal void RestorePackUseHoldNow()
    {
        float owed = packUseHoldSaveSlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: float restored }
            ? restored
            : 0f;
        PackUses.RestoreOwed(owed);
        PublishActionsSnapshot();
    }

    private (bool Handled, bool Refused, string Outcome) HandleInventoryUseViaPackUses(string itemId, int fromSlot)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
        {
            return (true, true, $"use refused: \"{itemId}\" is not an item");
        }

        if (item.Use is not (ItemUse.Food or ItemUse.Healing))
        {
            return (true, true, $"use refused: {item.Id} is not eaten or applied");
        }

        PackUseResult result = PackUses.Use(item, fromSlot);
        if (!result.Succeeded)
        {
            return (true, true, $"use refused: {result.Outcome}");
        }

        return (true, false, result.Outcome);
    }

    private (bool Placed, string Outcome) PlaceTorchEntityAtAim(Vector3? directionOverride)
    {
        TerrainPick aim = player.Aim(TerrainConstants.EditReach, directionOverride);
        if (aim.Outcome != TerrainPickOutcome.Picked)
            return (false, WanderingActions.NothingForTorchRefusal);

        long placedBefore = build.EntitiesPlaced;
        build.Light(aim.Adjacent.X, aim.Adjacent.Y, aim.Adjacent.Z, LightLit);
        if (build.EntitiesPlaced > placedBefore)
        {
            cues.RaiseAt(Cue.Place, frame.ToLocal(aim.Adjacent.X + CellCentre, aim.Adjacent.Y + CellCentre, aim.Adjacent.Z + CellCentre));
            return (true, $"placed a torch at {aim.Adjacent.X},{aim.Adjacent.Y},{aim.Adjacent.Z}");
        }

        return (false, build.Feedback.Message);
    }

    private WanderingActions CreateUnified() => new(player.Spatial, () => player.Session, new WanderingActionBindings
    {
        HasLiveBody = () => player.WorldLocations?.HasLivePlayerBody ?? true,
        HasPickaxeInHand = () => combat?.HasPickaxeInHand == true,
        HasBuildToolInHand = () => combat?.HasBuildToolInHand == true,
        IsBuildToolTransitioning = () => combat?.IsBuildToolTransitioning == true,
        IsBuildToolSelected = () => combat?.IsBuildToolSelected == true,
        HasFirearmInHand = () => combat?.HasFirearmInHand == true,
        HasLitChargeInHand = () => blast.HasLitChargeInHand,
        IsSwingBusy = () => combat?.Swing.Busy == true,
        IsRightHandChanging = () => combat is not null && !combat.IsRightStowed && !combat.CanRightHandAct,
        IsWeaponStowed = () => combat?.IsRightStowed == true,
        DrawWeapon = () => combat?.DrawRightIfStowed(),
        IsPackUseBusy = () => PackUses.IsBusy,
        PackUseBusyReason = () => PackUses.BusyReason,
        HasDigTarget = dir => player.HasDigTarget(dir),
        HasTorchInPack = () => inventory.Count(ItemCatalog.Torch) > 0,
        HasTorchSurface = dir => player.Aim(TerrainConstants.EditReach, dir).Outcome == TerrainPickOutcome.Picked,
        WouldRefusePlaceTorch = dir => PackUses.WouldRefuse(ItemCatalog.Torch, torchDirection: dir)?.Why,
        Eat = ExecuteEatFromWords,
        WouldRefuseEat = WouldRefuseEatFromWords,
        Bandage = ExecuteBandageFromWords,
        WouldRefuseBandage = () => PackUses.WouldRefuse(ItemCatalog.Bandage)?.Why,
        CanUndo = () => CanUndoBuild,
        BeginStrike = () => combat?.BeginStrike(),
        BeginPickaxeDig = dir => combat?.BeginPickaxeDig(dir),
        SetHoldDig = held => combat?.SetHoldDig(held),
        BuildPlace = PlaceBuildPieceUnified,
        BuildRemove = RemoveBuildPieceUnified,
        BuildCyclePiece = CycleBuildPieceUnified,
        BuildCycleMaterial = CycleBuildMaterialUnified,
        PlaceTorch = PlaceTorchFromWords,
        Undo = () =>
        {
            ExecuteUndo();
            return last;
        },
        UseFaced = _ => player.UseFacedNow(),
        Climb = () => player.RequestClimb(),
        ReadyWeapon = () => _ = combat?.ToggleWeaponReady(),
        WouldRefuseReadyWeapon = () => combat?.WouldRefuseToggleWeaponReady(),
        WouldRefuseDrawWeapon = () => combat?.WouldRefuseDrawRight(),
        ReloadFirearm = () => combat?.ToggleReloadFromAction(),
        FirearmMelee = () => combat?.BeginFirearmMelee(),
        ToggleFirearmAttachment = () => combat?.ToggleFirearmAttachmentFromAction(),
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
        WouldRefuseCast = () => Casting is null ? "Casting is not ready" : Casting.WouldRefuseCast("composed"),
        OpenRadial = () => OpenRadial?.Invoke(),
        OpenScreen = tab => OpenScreen?.Invoke(tab),
        UseHotbar = UseSelected,
        UseSlot = ExecutePackOrHotbarSlot,
        WouldRefuseSlot = WouldRefusePackOrHotbarSlot,
        UseItem = ExecuteNamedItem,
        WouldRefuseItem = WouldRefuseNamedItem,
        CastFormula = ExecuteBoundFormula,
        WouldRefuseFormula = WouldRefuseBoundFormula,
        FormulaChoices = GetLiveFormulaChoices,
        UseTechnique = ExecuteBoundTechnique,
        WouldRefuseTechnique = WouldRefuseBoundTechnique,
        SelectCombatWeapon = slot => combat?.SelectCombatLabWeapon(slot) == true,
        Rest = () =>
        {
            long refusedBefore = survival.RestsRefused;
            string outcome = survival.Rest();
            Settle("rest", outcome, survival.RestsRefused > refusedBefore);
            return outcome;
        },
        WouldRefuseRest = () => survival.WouldRefuseRest(),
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
        WouldRefuseEnterCave = () => dungeons.WouldRefuseEnter(),
        LeaveCave = () =>
        {
            long refusedBefore = dungeons.Refused;
            string outcome = dungeons.Leave();
            Settle("leave", outcome, dungeons.Refused > refusedBefore, Cue.Portal);
            return outcome;
        },
        WouldRefuseLeaveCave = () => dungeons.WouldRefuseLeave(),
        LightCharge = () =>
        {
            bool ok = blast.TryLightChargeInHand(out string outcome);
            Settle("light-charge", outcome, !ok);
            return ok ? outcome : $"refused: {outcome}";
        },
        WouldRefuseLightCharge = () => blast.WouldRefuseLightCharge(),
        ThrowCharge = () =>
        {
            bool ok = blast.TryThrowCharge(null, out string outcome);
            Settle("throw-charge", outcome, !ok);
            return ok ? outcome : $"refused: {outcome}";
        },
        WouldRefuseThrowCharge = () => blast.WouldRefuseThrowCharge(),
        PlaceKeg = radius =>
        {
            bool ok = blast.TryPlaceChargeAhead(radius ?? BlastModule.PlacedKegDefaultRadius, out string outcome);
            Settle("place-keg", outcome, !ok);
            return ok ? outcome : $"refused: {outcome}";
        },
        WouldRefusePlaceKeg = () => blast.WouldRefusePlaceKeg(),
        ResolveDirection = word => player.ResolveDirection(word),
        IsCarryingLoose = () => worldThings?.IsCarryingPlayer == true,
        CarriedHands = () => worldThings?.PlayerOccupiedCarryHands ?? Hands.None,
        PutDownCarried = () =>
        {
            if (worldThings is null) return "refused: You aren't carrying anything.";
            CarryResult res = worldThings.PutDownCarried();
            return res.Succeeded ? "Set it down." : $"refused: {res.WhyNot ?? "There is no room to set it down there."}";
        },
        WouldRefusePutDownCarried = () => worldThings is null
            ? "You aren't carrying anything."
            : worldThings.Carrying.WouldRefuseAct(worldThings.CurrentCarryHand(), CarryAction.PutDown),
        ReleaseCarried = () =>
        {
            if (worldThings is null) return "refused: You aren't carrying anything.";
            CarryResult res = worldThings.ReleaseCarried();
            return res.Succeeded ? "Let go." : $"refused: {res.WhyNot ?? "You aren't carrying anything."}";
        },
        WouldRefuseReleaseCarried = () => worldThings is null
            ? "You aren't carrying anything."
            : worldThings.Carrying.WouldRefuseAct(worldThings.CurrentCarryHand(), CarryAction.Release),
        ThrowCarried = () =>
        {
            if (worldThings is null) return "refused: You aren't carrying anything.";
            CarryResult res = worldThings.ThrowCarried();
            return res.Succeeded ? "Threw it." : $"refused: {res.WhyNot ?? "You aren't carrying anything."}";
        },
        WouldRefuseThrowCarried = () => worldThings is null
            ? "You aren't carrying anything."
            : worldThings.Carrying.WouldRefuseAct(worldThings.CurrentCarryHand(), CarryAction.Throw),
        LiftLoose = targetId =>
        {
            if (worldThings is null)
            {
                const string reason = "Nothing to lift.";
                return (new RustyWorlds.Playing.Refusal(RustyWorlds.Playing.RefusalKind.AgainstTheRules, reason), reason);
            }
            if (!string.IsNullOrWhiteSpace(targetId))
            {
                RustyWorlds.Playing.Refusal? byIdRefusal = worldThings.TryUseThing(targetId, Carryable.LiftVerb.Name, out string byIdOutcome);
                return (byIdRefusal, byIdOutcome);
            }
            worldThings.RefreshGaze(player.LocalGaze.Eyes, player.LocalGaze.Forward);
            if (worldThings.Pointing.At is RustyWorlds.Handling.Usable pointed)
            {
                RustyWorlds.Playing.Refusal? pointedRefusal = worldThings.TryUseThing(pointed.Id, Carryable.LiftVerb.Name, out string pointedOutcome);
                return (pointedRefusal, pointedOutcome);
            }
            const string nothingInReach = "Nothing within reach to lift.";
            return (new RustyWorlds.Playing.Refusal(RustyWorlds.Playing.RefusalKind.TooFar, nothingInReach), nothingInReach);
        },
    }, PackUses.PlayTime);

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
        PackUseResult result = PackUses.Use(ItemCatalog.Torch, fromSlot: -1, torchDirection: directionOverride);
        return result.Succeeded ? result.Outcome : $"refused: {result.Outcome}";
    }

    private CatalogItem? ResolveFoodForWords(string foodId)
    {
        if (!string.IsNullOrWhiteSpace(foodId))
        {
            return ItemCatalog.TryFind(foodId, out CatalogItem named) && named.Use == ItemUse.Food ? named : null;
        }
        if (inventory.Count(ItemCatalog.Ration) > 0) return ItemCatalog.Ration;
        if (inventory.Count(ItemCatalog.Meat) > 0) return ItemCatalog.Meat;
        return ItemCatalog.Ration;
    }

    private string? WouldRefuseEatFromWords(string foodId)
    {
        CatalogItem? food = ResolveFoodForWords(foodId);
        if (food is null) return $"\"{foodId}\" is not food";
        return PackUses.WouldRefuse(food)?.Why;
    }

    private string ExecuteEatFromWords(string foodId)
    {
        CatalogItem? food = ResolveFoodForWords(foodId);
        if (food is null) return $"refused: \"{foodId}\" is not food";
        // Verb.OneAtATime: "eat ration" / "eat meat" always consumes 1 item from the stack (#12730).
        PackUseResult result = PackUses.Use(food, fromSlot: -1, count: 1UL);
        return result.Succeeded ? result.Outcome : $"refused: {result.Outcome}";
    }

    private string ExecuteBandageFromWords()
    {
        PackUseResult result = PackUses.Use(ItemCatalog.Bandage, fromSlot: -1, count: 1UL);
        return result.Succeeded ? result.Outcome : $"refused: {result.Outcome}";
    }

    private void PublishActionsSnapshot()
    {
        bool canUndoNow = CanUndoBuild;
        IReadOnlyList<HotbarSlotBinding> hotbarSnapshot = SnapshotHotbarBindings();
        lastPublishedCanUndo = canUndoNow;
        lastPublishedHotbarVisible = hotbarVisible;
        lastPublishedHotbar = hotbarSnapshot;
        ui.PublishActions(new ActionUiFacts(
            applied, refused, last, BuildPalette.Names,
            hotbarSnapshot, [.. outcomes], SnapshotBindableEntries(),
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
        or PlayerActionKind.Bind
        or PlayerActionKind.PackNav => true,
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
        pausedMenuActive = false;
        EnsureHotbarReady();
        float elapsedSeconds = (float)(update.Facts.AdmittedStepCount * update.Facts.FixedDeltaSeconds);
        PackUses.Step(elapsedSeconds);
        (int pick, int steps, bool hotbarUse) = player.HotbarRequests;
        bool acted = false;
        if (pick >= 0)
        {
            acted |= PressHotbarSlot(pick);
        }
        if (steps != 0)
        {
            GoHotbar(steps);
            acted = true;
        }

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

        if (hotbarDirty)
        {
            SaveHotbarNow();
            acted = true;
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
    internal void UpdatePausedMenu(ProductUpdate update)
    {
        pausedMenuActive = true;
        try
        {
            if (update.Facts.AdmittedStepCount > 0 && PackUses.PlayTime.Goes)
            {
                float elapsedSeconds = (float)(update.Facts.AdmittedStepCount * update.Facts.FixedDeltaSeconds);
                PackUses.Step(elapsedSeconds);
            }
            Claimed(update, ClaimFilter.PausedMenu, false);
        }
        finally
        {
            pausedMenuActive = false;
        }
    }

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

        // Publish on first update, on any claim, on undo-eligibility change, or whenever visible hotbar
        // usability/counts/visibility changed passively (damage, stamina, aim, pickup, #12729 R12729-2).
        bool canUndoNow = CanUndoBuild;
        bool checkHotbar = filter != ClaimFilter.Options;
        IReadOnlyList<HotbarSlotBinding>? hotbarSnapshot = checkHotbar ? SnapshotHotbarBindings() : null;
        bool hotbarChanged = checkHotbar
            && (hotbarVisible != lastPublishedHotbarVisible || !HotbarSnapshotsEqual(lastPublishedHotbar, hotbarSnapshot!));
        if (claimed || !published || canUndoNow != lastPublishedCanUndo || hotbarChanged)
        {
            hotbarSnapshot ??= SnapshotHotbarBindings();
            lastPublishedCanUndo = canUndoNow;
            lastPublishedHotbarVisible = hotbarVisible;
            lastPublishedHotbar = hotbarSnapshot;
            ui.PublishActions(new ActionUiFacts(
                applied, refused, last, BuildPalette.Names,
                hotbarSnapshot, [.. outcomes], SnapshotBindableEntries(),
                UndoAllowed: canUndoNow,
                UndoReason: canUndoNow ? string.Empty : BuildModule.NothingToUndoReason));
            published = true;
        }
    }

    /// <summary>A fresh session: nothing has been asked for yet.</summary>
    internal void Restart()
    {
        pausedMenuActive = false;
        unified?.Reset();
        packUses?.Reset();
        SavePackUseHoldNow();
        applied = 0;
        refused = 0;
        outcomeSequence = 0;
        last = "none";
        outcomes.Clear();
        explicitBoundSlots.Clear();
        explicitActionIds.Clear();
        if (hotbar is not null)
        {
            for (int place = 1; place <= InventorySlots.HotbarSlots; place++)
            {
                hotbar.Put(place, null);
            }
        }
        SyncHotbarPackSlots();
        SaveHotbarNow();
        lastPublishedCanUndo = false;
        IReadOnlyList<HotbarSlotBinding> restartHotbar = SnapshotHotbarBindings();
        lastPublishedHotbarVisible = hotbarVisible;
        lastPublishedHotbar = restartHotbar;
        // Publish cleared bindings, undo eligibility, and outcomes immediately on restart so HUD and radial stay in sync (#11785 R11785-13, #11783 R11783-15).
        ui.PublishActions(new ActionUiFacts(
            applied, refused, last, BuildPalette.Names,
            restartHotbar, [.. outcomes], SnapshotBindableEntries(),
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
            SelectHotbarSlot(action.FromSlot);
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
            Settle(name, inventory.Drop(action.FromSlot, action.Count, action.Name), inventory.Refused > refusedBefore);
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
            HashSet<int>? boundHotbarSlots = explicitBoundSlots.Count > 0 ? new HashSet<int>(explicitBoundSlots) : null;
            string outcome = inventory.Unequip(equipSlot, action.Slot, out int placedSlot, boundHotbarSlots);
            bool wasRefused = inventory.Refused > refusedBefore;
            if (!wasRefused && placedSlot >= 0)
            {
                // Placing an unequipped item into a bound hotbar slot clears the binding so the stowed item is immediately visible and selectable (#11804 R11804-4).
                ClearExplicitBinding(placedSlot);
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

        if (action.Kind == PlayerActionKind.PackNav)
        {
            if (PackNavHandler is null)
            {
                Refuse("pack-nav: pack screen is not ready");
                return;
            }
            string? refusal = PackNavHandler(action);
            if (!string.IsNullOrEmpty(refusal)) Refuse(refusal);
            else applied++;
            return;
        }

        if (action.Kind == PlayerActionKind.Move)
        {
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Move(action.FromSlot, action.ToSlot, action.Count, action.Name);
            bool wasRefused = inventory.Refused > refusedBefore;
            if (!wasRefused)
            {
                // Moving an item into a hotbar slot replaces any formula/action binding on that slot (#11784 R11784-8).
                ClearExplicitBinding(action.ToSlot);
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

        if (action.Kind == PlayerActionKind.Light)
        {
            PackUseResult torchResult = PackUses.Use(ItemCatalog.Torch);
            if (torchResult.Succeeded) Accept(torchResult.Outcome);
            else Refuse($"light: {torchResult.Outcome}");
            return;
        }

        if (action.Kind == PlayerActionKind.Undo)
        {
            AskShared("undo");
            return;
        }

        if (action.Kind == PlayerActionKind.BlastLight)
        {
            AskShared("light-charge");
            return;
        }

        if (action.Kind == PlayerActionKind.BlastThrow)
        {
            AskShared("throw-charge");
            return;
        }

        if (action.Kind == PlayerActionKind.BlastPlace)
        {
            Asked asked = action.Radius > 0
                ? new Asked("place-keg", Much: action.Radius)
                : new Asked("place-keg");
            if (Unified.Catalog.Ask(asked) is Refusal refusal)
            {
                Refuse(refusal.Why.StartsWith("place-keg:", StringComparison.OrdinalIgnoreCase)
                    ? refusal.Why
                    : $"place-keg: {refusal.Why}");
            }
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

    /// <summary>
    /// Binds a typed request (<c>formula</c>, <c>action</c>, <c>technique</c>, <c>item</c>, <c>slot</c>, or
    /// <c>words</c>/<c>request</c>) to a shared <see cref="Hotbar"/> slot, or clears it with <c>empty</c> (#11785, #12729).
    /// Sized placement requests (such as <c>place 3x3 floor</c>) are refused explicitly rather than flattened.
    /// </summary>
    internal void BindHotbar(int slot, string kind, string id)
    {
        EnsureHotbarReady();
        if (slot < 0 || slot >= InventorySlots.HotbarSlots)
        {
            Refuse($"bind: hotbar slot {slot} is out of range");
            return;
        }

        if (WanderingActions.IsSizedPlacementRequest(id))
        {
            Refuse($"bind: {WanderingActions.SizedHotbarBindRefusal}");
            return;
        }

        if (WanderingActions.IsNonBindableHotbarAction(id))
        {
            Refuse($"bind: {WanderingActions.NonBindableHotbarActionRefusal}");
            return;
        }

        int place = slot + 1;
        switch (kind)
        {
            case "empty":
                explicitBoundSlots.Remove(slot);
                explicitActionIds.Remove(slot);
                SharedHotbar.Put(place, null);
                SyncHotbarPackSlots();
                SaveHotbarNow();
                Accept($"bind: cleared slot {place}");
                return;

            case "formula":
                if (Casting is null)
                {
                    Refuse("bind: casting is not ready");
                    return;
                }

                if (string.Equals(id, "composed", StringComparison.Ordinal))
                {
                    if (!TryVacateHotbarSlotForBinding(slot, out string vacateWhy))
                    {
                        Refuse(vacateWhy);
                        return;
                    }
                    SetExplicitBinding(slot, new Asked("formula", To: "composed"));
                    Accept($"bind: {Casting.Composed.Label} bound to slot {place}");
                    return;
                }

                var formula = Casting.Formulas.FirstOrDefault(known => string.Equals(known.Id, id, StringComparison.Ordinal));
                if (formula is null)
                {
                    Refuse($"bind: unknown formula \"{id}\"");
                    return;
                }

                if (!TryVacateHotbarSlotForBinding(slot, out string formulaVacateWhy))
                {
                    Refuse(formulaVacateWhy);
                    return;
                }
                SetExplicitBinding(slot, new Asked("formula", To: formula.Id));
                Accept($"bind: {formula.Label} bound to slot {place}");
                return;

            case "action":
                (Asked? actionAsked, string? actionLabel) = id switch
                {
                    "rest" => (new Asked("rest"), "Rest"),
                    "enter" => (new Asked("enter"), "Enter Cave"),
                    "leave" => (new Asked("leave"), "Leave Cave"),
                    "undo" => (new Asked("undo"), "Undo Build"),
                    "light" => (new Asked("place-torch"), "Place Light"),
                    "place-torch" => (new Asked("place-torch"), "Place Torch"),
                    "ready-weapon" => (new Asked("ready-weapon"), "Ready Weapon"),
                    "cast" => (new Asked("cast"), "Cast Formula"),
                    "light-charge" => (new Asked("light-charge"), "Light Charge"),
                    "throw-charge" => (new Asked("throw-charge"), "Throw Charge"),
                    "place-keg" => (new Asked("place-keg"), "Place Powder Keg"),
                    _ => ((Asked?)null, (string?)null),
                };
                if (actionAsked is not Asked resolvedAction || actionLabel is null)
                {
                    Refuse($"bind: unknown field action \"{id}\"");
                    return;
                }

                if (!TryVacateHotbarSlotForBinding(slot, out string actionVacateWhy))
                {
                    Refuse(actionVacateWhy);
                    return;
                }
                SetExplicitBinding(slot, resolvedAction, uiActionId: id);
                Accept($"bind: {actionLabel} bound to slot {place}");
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

                if (!TryVacateHotbarSlotForBinding(slot, out string techVacateWhy))
                {
                    Refuse(techVacateWhy);
                    return;
                }
                SetExplicitBinding(slot, new Asked("technique", To: id));
                Accept($"bind: {techniqueLabel} bound to slot {place}");
                return;

            case "item":
                if (!ItemCatalog.TryFind(id, out CatalogItem item))
                {
                    Refuse($"bind: unknown item \"{id}\"");
                    return;
                }

                if (!TryVacateHotbarSlotForBinding(slot, out string itemVacateWhy))
                {
                    Refuse(itemVacateWhy);
                    return;
                }
                SetExplicitBinding(slot, new Asked("use-item", To: item.Id));
                Accept($"bind: {item.Name} bound to slot {place}");
                return;

            case "slot":
                if (!int.TryParse(id, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int packSlot)
                    || !InventorySlots.IsSlot(packSlot))
                {
                    Refuse($"bind: pack slot \"{id}\" is out of range");
                    return;
                }

                if (!TryVacateHotbarSlotForBinding(slot, out string slotVacateWhy))
                {
                    Refuse(slotVacateWhy);
                    return;
                }
                SetExplicitBinding(slot, new Asked("use-slot", Much: packSlot + 1));
                Accept($"bind: pack slot {packSlot + 1} bound to slot {place}");
                return;

            case "words":
            case "request":
                if (BindHotbarWords(slot, id))
                    return;
                return;

            default:
                Refuse($"bind: unsupported binding kind \"{kind}\"");
                return;
        }
    }

    /// <summary>Binds a typed words request to a hotbar slot; explicitly refuses sized placement and hotbar meta requests (#12729).</summary>
    internal bool BindHotbarWords(int slot, string words)
    {
        EnsureHotbarReady();
        if (slot < 0 || slot >= InventorySlots.HotbarSlots)
        {
            Refuse($"bind: hotbar slot {slot} is out of range");
            return false;
        }

        if (string.IsNullOrWhiteSpace(words))
        {
            Refuse("bind: request cannot be empty");
            return false;
        }

        if (WanderingActions.IsSizedPlacementRequest(words))
        {
            Refuse($"bind: {WanderingActions.SizedHotbarBindRefusal}");
            return false;
        }

        if (Unified.Catalog.Read(words.Trim()) is not Asked parsed)
        {
            Refuse($"bind: unknown request \"{words.Trim()}\"");
            return false;
        }

        if (WanderingActions.IsNonBindableHotbarAction(parsed.Do))
        {
            Refuse($"bind: {WanderingActions.NonBindableHotbarActionRefusal}");
            return false;
        }

        if (!TryVacateHotbarSlotForBinding(slot, out string vacateWhy))
        {
            Refuse(vacateWhy);
            return false;
        }

        SetExplicitBinding(slot, parsed);
        Accept($"bind: {parsed} bound to slot {slot + 1}");
        return true;
    }

    /// <summary>
    /// Resolves occupancy BEFORE accepting an explicit hotbar binding on <paramref name="slot"/> (#12729 R12729-4):
    /// moves any preexisting item into an open non-reserved pack/hotbar slot, or refuses cleanly if the pack is full.
    /// </summary>
    private bool TryVacateHotbarSlotForBinding(int slot, out string refusal)
    {
        refusal = string.Empty;
        IReadOnlyList<SlotContents> held = inventory.Held();
        SlotContents? occupied = held.FirstOrDefault(c => c.Slot == slot) is { Count: > 0 } found ? found : null;
        if (occupied is not SlotContents existing)
            return true;

        HashSet<int> usedSlots = [.. held.Select(c => c.Slot)];
        int freeSlot = -1;
        // Prefer free pack slots first so other hotbar slots stay undisturbed.
        for (int s = InventorySlots.HotbarSlots; s < InventorySlots.Count; s++)
        {
            if (!usedSlots.Contains(s))
            {
                freeSlot = s;
                break;
            }
        }
        if (freeSlot < 0)
        {
            for (int s = 0; s < InventorySlots.HotbarSlots; s++)
            {
                if (s != slot && !usedSlots.Contains(s) && !explicitBoundSlots.Contains(s))
                {
                    freeSlot = s;
                    break;
                }
            }
        }

        if (freeSlot < 0)
        {
            refusal = $"bind: slot {slot + 1} holds {existing.Item.Name}; free a pack slot first";
            return false;
        }

        long refusedBefore = inventory.Refused;
        string outcome = inventory.Move(slot, freeSlot, 0, existing.Item.Id);
        if (inventory.Refused > refusedBefore)
        {
            refusal = $"bind: could not vacate slot {slot + 1} ({outcome})";
            return false;
        }

        return true;
    }

    /// <summary>Saves the current explicit hotbar bindings and chosen slot via <see cref="SaveManifest.PlayerHotbar"/> (#12729).</summary>
    internal bool SaveHotbarNow()
    {
        hotbarDirty = false;
        if (hotbarSaveSlot is null || hotbar is null) return false;
        Asked?[] savedPlaces = new Asked?[InventorySlots.HotbarSlots];
        for (int s = 0; s < InventorySlots.HotbarSlots; s++)
        {
            savedPlaces[s] = explicitBoundSlots.Contains(s) ? hotbar[s + 1] : null;
        }
        return hotbarSaveSlot.Save(new HotbarState(savedPlaces, inventory.Selected + 1));
    }

    /// <summary>Reloads saved hotbar bindings from <see cref="SaveManifest.PlayerHotbar"/> (for save/load round-trip checks, #12729).</summary>
    internal void RestoreHotbarNow()
    {
        hotbar = CreateHotbar();
        PublishActionsSnapshot();
    }

    private void EnsureHotbarReady() => _ = SharedHotbar;

    private Hotbar CreateHotbar()
    {
        explicitBoundSlots.Clear();
        explicitActionIds.Clear();
        HotbarState? restored = hotbarSaveSlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: HotbarState saved }
            ? saved
            : null;
        Hotbar bar = new(InventorySlots.HotbarSlots, ExecuteHotbarAsked, WouldRefuseHotbarAsked, restored)
        {
            GoesInHand = IsHeldGearRequest,
            DoesAtOnce = (asked, lot) => hotbarMode switch
            {
                HotbarUseMode.ActAtOnce => true,
                HotbarUseMode.ChooseFirst => false,
                _ => !IsHeldGearRequest(asked, lot),
            },
        };

        if (restored is not null)
        {
            for (int s = 0; s < Math.Min(InventorySlots.HotbarSlots, restored.Places.Count); s++)
            {
                if (restored.Places[s] is Asked bound)
                {
                    explicitBoundSlots.Add(s);
                    if (string.Equals(bound.Do, "place-torch", StringComparison.OrdinalIgnoreCase))
                        explicitActionIds[s] = "place-torch";
                }
            }

            if (restored.Chosen is int chosen && chosen is >= 1 and <= InventorySlots.HotbarSlots)
            {
                inventory.Select(chosen - 1, 0);
            }
        }

        hotbar = bar;
        SyncHotbarPackSlots();
        return bar;
    }

    private void SetExplicitBinding(int slot, Asked asked, string? uiActionId = null)
    {
        explicitBoundSlots.Add(slot);
        if (uiActionId is not null) explicitActionIds[slot] = uiActionId;
        else explicitActionIds.Remove(slot);
        SharedHotbar.Put(slot + 1, asked);
        hotbarRevision++;
        SaveHotbarNow();
    }

    private void ClearExplicitBinding(int slot)
    {
        if (!InventorySlots.IsHotbar(slot)) return;
        bool removed = explicitBoundSlots.Remove(slot);
        explicitActionIds.Remove(slot);
        if (removed)
        {
            hotbarRevision++;
            SyncHotbarPackSlots();
            SaveHotbarNow();
        }
    }

    private void OnInventorySlotsChanged()
    {
        if (hotbar is null) return;
        SyncHotbarPackSlots();
    }

    private void SyncHotbarPackSlots()
    {
        if (hotbar is null) return;
        HashSet<int> occupiedHotbar = [];
        foreach (SlotContents contents in inventory.Held())
        {
            if (InventorySlots.IsHotbar(contents.Slot))
                occupiedHotbar.Add(contents.Slot);
        }

        bool clearedAnyExplicit = false;
        for (int s = 0; s < InventorySlots.HotbarSlots; s++)
        {
            int place = s + 1;
            if (explicitBoundSlots.Contains(s))
            {
                // If an item landed in a bound hotbar slot anyway (full pack or explicit drop), the item takes over so nothing ever hides behind a binding (#12729).
                if (occupiedHotbar.Contains(s))
                {
                    explicitBoundSlots.Remove(s);
                    explicitActionIds.Remove(s);
                    hotbar.Put(place, new Asked("use-slot", Much: place));
                    clearedAnyExplicit = true;
                }
            }
            else
            {
                Asked? desired = occupiedHotbar.Contains(s) ? new Asked("use-slot", Much: place) : null;
                if (!Equals(hotbar[place], desired))
                {
                    hotbar.Put(place, desired);
                }
            }
        }

        if (clearedAnyExplicit)
        {
            hotbarDirty = true;
        }
    }

    private bool PressHotbarSlot(int slot0)
    {
        if (!InventorySlots.IsHotbar(slot0)) return false;
        SyncHotbarPackSlots();
        int place = slot0 + 1;
        Asked? atPlace = SharedHotbar[place];
        bool isHeldGear = atPlace is Asked heldReq && IsHeldGearRequest(heldReq, null);
        bool acted = false;
        long beforeTotal = applied + refused;

        Refusal? refusal = SharedHotbar.Press(place);
        inventory.Select(slot0, 0);
        hotbarDirty = true;

        // ByKind default: pressing a held weapon/tool puts it straight into the player's hand (#12729).
        if (hotbarMode == HotbarUseMode.ByKind && isHeldGear && atPlace is Asked gearAsked)
        {
            ExecuteHotbarAsked(gearAsked);
            acted = true;
        }
        else if (refusal is Refusal why && applied + refused == beforeTotal && atPlace is not null)
        {
            Refuse(why.Why);
            acted = true;
        }
        else if (applied + refused > beforeTotal)
        {
            acted = true;
        }

        return acted;
    }

    private void GoHotbar(int steps)
    {
        SyncHotbarPackSlots();
        EnsureHotbarChosenSynced();
        SharedHotbar.Go(steps);
        int next = (SharedHotbar.Chosen ?? 1) - 1;
        inventory.Select(next, 0);
        hotbarDirty = true;
    }

    private void SelectHotbarSlot(int slot0)
    {
        if (!InventorySlots.IsHotbar(slot0)) return;
        SyncHotbarPackSlots();
        inventory.Select(slot0, 0);
        EnsureHotbarChosenSynced();
        hotbarDirty = true;
    }

    private void EnsureHotbarChosenSynced()
    {
        int want = inventory.Selected + 1;
        if (SharedHotbar.Chosen == want) return;
        int current = SharedHotbar.Chosen ?? 1;
        int delta = want - current;
        if (SharedHotbar.Chosen is null)
        {
            SharedHotbar.Go(want);
        }
        else if (delta != 0)
        {
            SharedHotbar.Go(delta);
        }
    }

    private bool IsHeldGearRequest(Asked asked, RustyWorlds.Handling.Lot? _)
    {
        CatalogItem? item = ResolveItemForAsked(asked);
        return item?.Gear is { Slot: EquipmentSlot.MainHand or EquipmentSlot.OffHand };
    }

    private CatalogItem? ResolveItemForAsked(Asked asked)
    {
        if (string.Equals(asked.Do, "use-slot", StringComparison.OrdinalIgnoreCase))
        {
            int slot0 = Math.Max(0, (int)Math.Round(asked.Much ?? 1d) - 1);
            return inventory.Held().FirstOrDefault(c => c.Slot == slot0) is { Count: > 0 } found ? found.Item : null;
        }
        if (string.Equals(asked.Do, "use-item", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(asked.To))
        {
            return ItemCatalog.TryFind(asked.To, out CatalogItem item) ? item : null;
        }
        return null;
    }

    private void ExecuteHotbarAsked(Asked asked)
    {
        if (WanderingActions.IsNonBindableHotbarAction(asked.Do) || executingHotbar)
        {
            Refuse($"use: {WanderingActions.NonBindableHotbarActionRefusal}");
            return;
        }

        executingHotbar = true;
        try
        {
            long before = applied + refused;
            Refusal? refusal = Unified.Catalog.Ask(asked);
            if (refusal is Refusal why && applied + refused == before)
            {
                bool isInternalUse = string.Equals(asked.Do, "use-slot", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(asked.Do, "use-item", StringComparison.OrdinalIgnoreCase);
                Refuse(isInternalUse || why.Why.StartsWith($"{asked.Do}:", StringComparison.OrdinalIgnoreCase)
                    ? why.Why
                    : $"{asked.Do}: {why.Why}");
            }
            else if (refusal is null && applied + refused == before)
            {
                string outcome = Unified.LastWordOutcome;
                if (outcome.StartsWith("refused:", StringComparison.OrdinalIgnoreCase))
                    Refuse(outcome["refused:".Length..].Trim());
                else
                    Accept(string.IsNullOrEmpty(outcome) ? asked.Do : $"{asked.Do}: {outcome}");
            }
        }
        finally
        {
            executingHotbar = false;
        }
    }

    private Refusal? WouldRefuseHotbarAsked(Asked asked) =>
        WanderingActions.IsNonBindableHotbarAction(asked.Do)
            ? new Refusal(RefusalKind.AgainstTheRules, WanderingActions.NonBindableHotbarActionRefusal)
            : Unified.Catalog.WouldRefuse(asked);

    private IEnumerable<string> GetLiveFormulaChoices()
    {
        if (Casting is null) return ["composed"];
        List<string> choices = new(Casting.Formulas.Count + 1) { "composed" };
        foreach (var f in Casting.Formulas)
        {
            choices.Add(f.Id);
        }
        return choices;
    }

    private static bool HotbarSnapshotsEqual(IReadOnlyList<HotbarSlotBinding> a, IReadOnlyList<HotbarSlotBinding> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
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
        options.Add(new HotbarBindOption("action", "ready-weapon", "Action: Ready Weapon"));
        options.Add(new HotbarBindOption("action", "light-charge", "Action: Light Charge"));
        options.Add(new HotbarBindOption("action", "throw-charge", "Action: Throw Charge"));
        options.Add(new HotbarBindOption("action", "place-keg", "Action: Place Powder Keg"));
        options.Add(new HotbarBindOption("technique", "steady", "Technique: Steady Footing"));
        return options;
    }

    private IReadOnlyList<HotbarSlotBinding> SnapshotHotbarBindings()
    {
        EnsureHotbarReady();
        SyncHotbarPackSlots();
        if (!hotbarVisible)
        {
            // While the hotbar is hidden, never run Hotbar.Look per-slot refusal checks (#12729).
            return [];
        }

        List<HotbarSlotBinding> list = new(InventorySlots.HotbarSlots);
        IReadOnlyList<SlotContents> held = inventory.Held();
        for (int slot = 0; slot < InventorySlots.HotbarSlots; slot++)
        {
            HotbarPlace looked = SharedHotbar.Look(slot + 1);
            hotbarLookEvaluations++;
            if (looked.Asks is not Asked asked) continue;

            bool usable = looked.WhyNot is null;
            string refusal = looked.WhyNot?.Why ?? string.Empty;

            if (!explicitBoundSlots.Contains(slot))
            {
                SlotContents? contents = held.FirstOrDefault(c => c.Slot == slot) is { Count: > 0 } occupied ? occupied : null;
                if (contents is not SlotContents itemSlot) continue;
                list.Add(new HotbarSlotBinding(
                    slot,
                    "item",
                    itemSlot.Item.Id,
                    itemSlot.Item.Name,
                    UseLabel(itemSlot.Item.Use),
                    itemSlot.Count,
                    usable,
                    refusal));
                continue;
            }

            list.Add(DescribeExplicitBinding(slot, asked, held, usable, refusal));
        }

        return list;
    }

    private HotbarSlotBinding DescribeExplicitBinding(int slot, Asked asked, IReadOnlyList<SlotContents> held, bool usable, string refusal)
    {
        if (string.Equals(asked.Do, "formula", StringComparison.OrdinalIgnoreCase))
        {
            string id = asked.To ?? "composed";
            string label = id == "composed" && Casting is not null
                ? Casting.Composed.Label
                : Casting?.Formulas.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal))?.Label ?? id;
            return new HotbarSlotBinding(slot, "formula", id, label, "formula", 0, usable, refusal);
        }

        if (string.Equals(asked.Do, "technique", StringComparison.OrdinalIgnoreCase))
        {
            string id = asked.To ?? "steady";
            string label = id == "steady" ? "Steady Footing" : id;
            return new HotbarSlotBinding(slot, "technique", id, label, "technique", 0, usable, refusal);
        }

        if (string.Equals(asked.Do, "use-item", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(asked.To)
            && ItemCatalog.TryFind(asked.To, out CatalogItem namedItem))
        {
            int count = inventory.Count(namedItem);
            return new HotbarSlotBinding(slot, "item", namedItem.Id, namedItem.Name, UseLabel(namedItem.Use), count, usable, refusal);
        }

        if (string.Equals(asked.Do, "use-slot", StringComparison.OrdinalIgnoreCase))
        {
            int targetSlot = Math.Max(0, (int)Math.Round(asked.Much ?? 1d) - 1);
            if (held.FirstOrDefault(c => c.Slot == targetSlot) is { Count: > 0 } found)
            {
                return new HotbarSlotBinding(slot, "item", found.Item.Id, found.Item.Name, UseLabel(found.Item.Use), found.Count, usable, refusal);
            }
            return new HotbarSlotBinding(slot, "action", $"slot-{targetSlot + 1}", $"Pack {targetSlot + 1}", "action", 0, false, "Slot is empty");
        }

        string actionId = explicitActionIds.TryGetValue(slot, out string? savedId) ? savedId : asked.Do;
        string actionLabel = actionId switch
        {
            "rest" => "Rest",
            "enter" => "Enter Cave",
            "leave" => "Leave Cave",
            "undo" => "Undo Build",
            "light" => "Place Light",
            "place-torch" => "Place Torch",
            "ready-weapon" => "Ready Weapon",
            "cast" => "Cast Formula",
            "light-charge" => "Light Charge",
            "throw-charge" => "Throw Charge",
            "place-keg" => "Place Powder Keg",
            _ => actionId,
        };
        return new HotbarSlotBinding(slot, "action", actionId, actionLabel, "action", 0, usable, refusal);
    }

    private static string UseLabel(ItemUse use) => use switch
    {
        ItemUse.Food => "food",
        ItemUse.Healing => "healing",
        ItemUse.Light => "light",
        ItemUse.Equipment => "equipment",
        _ => "material",
    };

    /// <summary>Uses what the selected hotbar slot holds through shared <see cref="RustyWorlds.Hotbars.Hotbar"/>.</summary>
    private void UseSelected()
    {
        if (executingHotbar)
        {
            Refuse($"use: {WanderingActions.NonBindableHotbarActionRefusal}");
            return;
        }

        EnsureHotbarReady();
        SyncHotbarPackSlots();
        EnsureHotbarChosenSynced();
        if (SharedHotbar[inventory.Selected + 1] is null)
        {
            Refuse("use: the selected slot is empty");
            return;
        }
        long before = applied + refused;
        if (SharedHotbar.Use() is Refusal refusal && applied + refused == before)
        {
            Refuse(refusal.Why);
        }
    }

    private void UseSlot(int slot)
    {
        EnsureHotbarReady();
        SyncHotbarPackSlots();
        if (!InventorySlots.IsHotbar(slot))
        {
            ExecutePackOrHotbarSlot(slot);
            return;
        }

        if (slot != inventory.Selected)
        {
            inventory.Select(slot, 0);
            EnsureHotbarChosenSynced();
        }

        if (SharedHotbar[slot + 1] is not Asked asked)
        {
            Refuse("use: the selected slot is empty");
            return;
        }

        ExecuteHotbarAsked(asked);
    }

    private string ExecutePackOrHotbarSlot(int slot)
    {
        if (inventory.Held().FirstOrDefault(c => c.Slot == slot) is not { Count: > 0 } held)
        {
            Refuse("use: the selected slot is empty");
            return "the selected slot is empty";
        }

        return ExecuteCarriedItem(held.Item, held.Slot);
    }

    private string? WouldRefusePackOrHotbarSlot(int slot)
    {
        if (inventory.Held().FirstOrDefault(c => c.Slot == slot) is not { Count: > 0 } held)
            return "Selected slot is empty";
        return WouldRefuseCarriedItem(held.Item, carryingItem: true, fromSlot: slot);
    }

    private string ExecuteNamedItem(string itemId)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
        {
            Refuse($"use: \"{itemId}\" is not an item");
            return $"\"{itemId}\" is not an item";
        }

        // If the named item is already equipped in MainHand/OffHand, ready it cleanly!
        if (item.Gear is GearProfile gear && inventory.Equipped().Any(e => e.Slot == gear.Slot && e.Item == item))
        {
            if (gear.Slot == EquipmentSlot.MainHand && combat is not null && !combat.WeaponReady)
            {
                if (!combat.ToggleWeaponReady())
                {
                    string why = combat.WouldRefuseDrawRight(gear.WeaponId) ?? WanderingActions.RightHandCarryingRefusal;
                    Refuse($"use: {why}");
                    return $"refused: {why}";
                }
            }
            Accept($"use: readied {item.Name}");
            return $"readied {item.Name}";
        }

        // Pick highest spend-rank slot holding this item (pack before hotbar) for consumables, or first slot for gear.
        SlotContents? found = inventory.Held()
            .Where(c => c.Item == item && c.Count > 0)
            .OrderBy(c => InventorySlots.SpendRank(c.Slot))
            .FirstOrDefault();
        if (found is not { Count: > 0 } carried)
        {
            Refuse($"use: carrying no {item.Id}");
            return $"carrying no {item.Id}";
        }

        return ExecuteCarriedItem(item, carried.Slot);
    }

    private string? WouldRefuseNamedItem(string itemId)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
            return $"Unknown item \"{itemId}\"";
        bool equipped = item.Gear is GearProfile gear && inventory.Equipped().Any(e => e.Slot == gear.Slot && e.Item == item);
        bool carried = equipped || inventory.Count(item) > 0;
        return WouldRefuseCarriedItem(item, carried);
    }

    private string ExecuteCarriedItem(CatalogItem item, int fromSlot)
    {
        if (item.Gear is GearProfile gear)
        {
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Equip(fromSlot, gear.Slot);
            Settle("equip", outcome, inventory.Refused > refusedBefore);
            return outcome;
        }

        if (WanderingPackUses.VerbFor(item) is not null)
        {
            PackUseResult result = PackUses.Use(item, fromSlot);
            if (result.Succeeded)
            {
                Accept($"use: {result.Outcome}");
                return result.Outcome;
            }

            Refuse($"use: {result.Outcome}");
            return result.Outcome;
        }

        string why = $"use: {item.Name.ToLowerInvariant()} is for crafting, not using";
        Refuse(why);
        return why;
    }

    private string? WouldRefuseCarriedItem(CatalogItem item, bool carryingItem, int fromSlot = -1)
    {
        if (!carryingItem)
            return $"Carrying no {item.Name.ToLowerInvariant()}";
        if (item.Gear is not null)
            return null;
        if (WanderingPackUses.VerbFor(item) is not null)
            return PackUses.WouldRefuse(item, fromSlot)?.Why;
        return $"{item.Name} is for crafting, not using";
    }

    private string ExecuteBoundFormula(string id)
    {
        if (Casting is null)
        {
            Refuse("formula: casting is not ready");
            return "casting is not ready";
        }

        string outcome = id == "composed" ? Casting.Cast() : Casting.CastFormula(id);
        if (outcome.StartsWith("refused", StringComparison.Ordinal)) Refuse($"formula: {outcome}");
        else Accept($"formula: {outcome}");
        return outcome;
    }

    private string? WouldRefuseBoundFormula(string id)
    {
        if (Casting is null) return "Casting is not ready";
        return Casting.WouldRefuseCast(id);
    }

    private string ExecuteBoundTechnique(string id)
    {
        if (string.Equals(id, "steady", StringComparison.Ordinal))
        {
            (bool ok, string msg) = player.SteadyFooting();
            if (ok) Accept(msg);
            else Refuse(msg);
            return msg;
        }
        string why = $"use: unknown technique \"{id}\"";
        Refuse(why);
        return why;
    }

    private string? WouldRefuseBoundTechnique(string id) =>
        string.Equals(id, "steady", StringComparison.Ordinal)
            ? player.WouldRefuseSteadyFooting()
            : $"Unknown technique \"{id}\"";

    /// <summary>
    /// Unified building placement handler called identically by the build hammer key (<c>Primary</c> / <c>RT</c>)
    /// and typed words (<c>place wall</c>, <c>place stone wall</c>, <c>place 3x3 floor</c>, <c>place 4x2 wall</c>, #12729).
    /// </summary>
    private string PlaceBuildPieceUnified(SpotPlacementRequest? request)
    {
        if (player.Pieces is not BuildPieceModule pieces || player.InSeparateSpace)
        {
            const string why = "refused: cannot build pieces here";
            Refuse(why);
            return why;
        }

        PieceKind? kindOverride = null;
        PieceMaterial? materialOverride = null;
        int width = 1;
        int heightOrDepth = 1;
        Vector3 forward = player.AimForward;

        if (request is SpotPlacementRequest req)
        {
            if (BuildPieceModule.TryParseKind(req.Kind, out PieceKind parsedKind))
                kindOverride = parsedKind;
            if (!string.IsNullOrEmpty(req.Material))
            {
                if (!BuildPieceModule.TryParseMaterial(req.Material, out PieceMaterial parsedMat))
                {
                    string why = $"refused: unknown building material \"{req.Material}\"";
                    Refuse(why);
                    return why;
                }
                materialOverride = parsedMat;
            }
            width = req.Width;
            heightOrDepth = req.HeightOrDepth;
            if (!string.IsNullOrEmpty(req.Direction))
                forward = player.ResolveDirection(req.Direction);
        }

        BuildPieceModule.BuildPlaceResult result = pieces.TryPlaceFromView(
            player.LocalEyePosition,
            forward,
            kindOverride,
            materialOverride,
            width,
            heightOrDepth);
        if (result.Succeeded)
        {
            Accept(result.Message);
            return result.Message;
        }

        string refusedMsg = $"refused: {result.Message}";
        Refuse(result.Message);
        return refusedMsg;
    }

    private string RemoveBuildPieceUnified()
    {
        if (player.Pieces is not BuildPieceModule pieces || player.InSeparateSpace)
        {
            const string why = "refused: cannot remove pieces here";
            Refuse(why);
            return why;
        }

        BuildPieceModule.BuildPlaceResult result = pieces.TryRemoveFromView(player.LocalEyePosition, player.AimForward);
        if (result.Succeeded)
        {
            Accept(result.Message);
            return result.Message;
        }

        string refusedMsg = $"refused: {result.Message}";
        Refuse(result.Message);
        return refusedMsg;
    }

    private string CycleBuildPieceUnified()
    {
        if (player.Pieces is not BuildPieceModule pieces) return string.Empty;
        string msg = pieces.CyclePiece(1);
        Accept(msg);
        return msg;
    }

    private string CycleBuildMaterialUnified()
    {
        if (player.Pieces is not BuildPieceModule pieces) return string.Empty;
        string msg = pieces.CycleMaterial(1);
        Accept(msg);
        return msg;
    }

    private bool CanUndoBuild => (player.Pieces?.CanUndo ?? false) || build.CanUndo;

    /// <summary>Dispatches a UI or bound-hotbar action through Wandering's shared <see cref="WanderingActions.Catalog"/> (#12727 R12727-1).</summary>
    private void AskShared(string actionName)
    {
        if (Unified.Catalog.Ask(new RustyWorlds.Playing.Asked(actionName)) is RustyWorlds.Playing.Refusal refusal)
        {
            Refuse(refusal.Why.StartsWith($"{actionName}:", StringComparison.OrdinalIgnoreCase)
                ? refusal.Why
                : $"{actionName}: {refusal.Why}");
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
