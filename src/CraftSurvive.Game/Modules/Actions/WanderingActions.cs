using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Things;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Pressing;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using WorldActions = RustyWorlds.Playing.Actions;
using WorldPlayerAction = RustyWorlds.Playing.PlayerAction;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>Parsed spot-placement request preserving piece kind, optional material, both dimensions, and optional direction (#12727 R12727-3).</summary>
internal readonly record struct SpotPlacementRequest(
    string Kind,
    string? Material,
    int Width,
    int HeightOrDepth,
    string? Direction);

/// <summary>
/// Callbacks supplied by Wandering's owning modules so every button press, word command, UI/hotbar action,
/// and buffered early press flows through one <see cref="WorldActions"/> list and one <see cref="Presses"/> router (#12727).
/// </summary>
internal sealed class WanderingActionBindings
{
    internal Func<string?>? IsHeld { get; init; }
    internal Func<bool>? HasLiveBody { get; init; }
    internal Func<bool>? HasPickaxeInHand { get; init; }
    internal Func<bool>? HasBuildToolInHand { get; init; }
    internal Func<bool>? IsBuildToolTransitioning { get; init; }
    internal Func<bool>? IsBuildToolSelected { get; init; }
    internal Func<bool>? HasFirearmInHand { get; init; }
    internal Func<bool>? HasLitChargeInHand { get; init; }
    internal Func<bool>? IsSwingBusy { get; init; }
    internal Func<bool>? IsRightHandChanging { get; init; }
    internal Func<bool>? IsWeaponStowed { get; init; }
    internal Action? DrawWeapon { get; init; }
    internal Func<bool>? IsPackUseBusy { get; init; }
    internal Func<string>? PackUseBusyReason { get; init; }
    internal Func<bool>? CanStrikeNow { get; init; }
    internal Func<Vector3?, bool>? HasDigTarget { get; init; }
    internal Func<bool>? HasTorchInPack { get; init; }
    internal Func<Vector3?, bool>? HasTorchSurface { get; init; }
    internal Func<Vector3?, string?>? WouldRefusePlaceTorch { get; init; }
    internal Func<string, string?>? Eat { get; init; }
    internal Func<string, string?>? WouldRefuseEat { get; init; }
    internal Func<string?>? Bandage { get; init; }
    internal Func<string?>? WouldRefuseBandage { get; init; }
    internal Func<bool>? CanUndo { get; init; }

    internal Action? BeginStrike { get; init; }
    internal Action<Vector3?>? BeginPickaxeDig { get; init; }
    internal Action<bool>? SetHoldDig { get; init; }
    internal Func<SpotPlacementRequest?, string?>? BuildPlace { get; init; }
    internal Func<string?>? BuildRemove { get; init; }
    internal Func<string?>? BuildCyclePiece { get; init; }
    internal Func<string?>? BuildCycleMaterial { get; init; }
    internal Func<Vector3?, string?>? PlaceTorch { get; init; }
    internal Func<string?>? Undo { get; init; }
    internal Func<string?, string?>? UseFaced { get; init; }
    internal Action? Climb { get; init; }
    internal Action? ReadyWeapon { get; init; }
    internal Func<string?>? WouldRefuseReadyWeapon { get; init; }
    internal Func<string?>? WouldRefuseDrawWeapon { get; init; }
    internal Func<string?>? ReloadFirearm { get; init; }
    internal Func<string?>? FirearmMelee { get; init; }
    internal Func<string?>? ToggleFirearmAttachment { get; init; }
    internal Action<bool>? SetAiming { get; init; }
    internal Func<bool>? IsAimSwitched { get; init; }
    internal Action? Cast { get; init; }
    internal Func<string?>? WouldRefuseCast { get; init; }
    internal Action? OpenRadial { get; init; }
    internal Action<string>? OpenScreen { get; init; }
    internal Action? UseHotbar { get; init; }
    internal Func<int, string?>? UseSlot { get; init; }
    internal Func<int, string?>? WouldRefuseSlot { get; init; }
    internal Func<string, string?>? UseItem { get; init; }
    internal Func<string, string?>? WouldRefuseItem { get; init; }
    internal Func<string, string?>? CastFormula { get; init; }
    internal Func<string, string?>? WouldRefuseFormula { get; init; }
    internal Func<IEnumerable<string>>? FormulaChoices { get; init; }
    internal Func<string, string?>? UseTechnique { get; init; }
    internal Func<string, string?>? WouldRefuseTechnique { get; init; }
    internal Func<int, bool>? SelectCombatWeapon { get; init; }
    internal Func<string?>? Rest { get; init; }
    internal Func<string?>? WouldRefuseRest { get; init; }
    internal Func<string?>? Talk { get; init; }
    internal Func<string?>? EnterCave { get; init; }
    internal Func<string?>? WouldRefuseEnterCave { get; init; }
    internal Func<string?>? LeaveCave { get; init; }
    internal Func<string?>? WouldRefuseLeaveCave { get; init; }
    internal Func<string?>? LightCharge { get; init; }
    internal Func<string?>? WouldRefuseLightCharge { get; init; }
    internal Func<string?>? ThrowCharge { get; init; }
    internal Func<string?>? WouldRefuseThrowCharge { get; init; }
    internal Func<int?, string?>? PlaceKeg { get; init; }
    internal Func<string?>? WouldRefusePlaceKeg { get; init; }
    internal Func<string, Vector3?>? ResolveDirection { get; init; }
    internal Func<bool>? IsCarryingLoose { get; init; }
    internal Func<Hands>? CarriedHands { get; init; }
    internal Func<string?>? PutDownCarried { get; init; }
    internal Func<string?>? WouldRefusePutDownCarried { get; init; }
    internal Func<string?>? ReleaseCarried { get; init; }
    internal Func<string?>? WouldRefuseReleaseCarried { get; init; }
    internal Func<string?>? ThrowCarried { get; init; }
    internal Func<string?>? WouldRefuseThrowCarried { get; init; }
    internal Func<string?, (Refusal? Refusal, string Summary)>? LiftLoose { get; init; }
}

/// <summary>
/// Wandering's unified <see cref="WorldActions"/> + <see cref="Presses"/> + <see cref="WanderingUseKey"/> layer (#12727).
/// <list type="bullet">
/// <item>Registers every gameplay action once in <see cref="Catalog"/>.</item>
/// <item>Routes physical <see cref="ActionEvent"/> edges through <see cref="Presses"/> with Patch's
/// <see cref="EarlyStrikeBufferSeconds"/> early-strike buffer (including quick pickaxe taps during recovery).</item>
/// <item>Separates pickaxe initial swing (<see cref="PlayerKey.Once"/>, bufferable on <see cref="RefusalKind.NotReady"/>)
/// from continuous hold-to-dig (<see cref="PlayerKey.While"/>) so both hold-repeat and buffered quick-tap work cleanly.</item>
/// <item>Drives <c>Use</c> (<c>KeyE</c> / controller <c>X</c>) through the real <see cref="RustyWorlds.Handling.UseKey"/>.</item>
/// <item>Parses and runs words commands (<c>dig</c>, <c>dig down</c>, <c>place stone wall</c>, <c>place 3x3 floor</c>,
/// <c>place 4x2 wall</c>, <c>place torch</c>, <c>undo</c>, etc.) through the exact same refusal and execution checks.</item>
/// </list>
/// </summary>
internal sealed class WanderingActions : IDisposable
{
    /// <summary>Early-strike buffer duration in seconds of play (matches Crossroads' 0.30 s buffer).</summary>
    internal const double EarlyStrikeBufferSeconds = 0.30d;

    internal const string NeedPickaxeRefusal = "You need a pickaxe in your hand.";
    internal const string NeedBuildToolRefusal = "You need a build tool in your hand.";
    internal const string NeedFirearmRefusal = "You need a firearm in your hand.";
    internal const string NothingToDigRefusal = "Nothing within reach to dig.";
    internal const string NoTorchRefusal = "Carrying no torch.";
    internal const string NothingForTorchRefusal = "Nothing within reach to place the torch on.";
    internal const string NothingToUndoRefusal = "Nothing to undo.";
    internal const string StillSwingingRefusal = "Still swinging.";
    internal const string HandChangingRefusal = "Hand is still changing.";
    internal const string PackUseBusyRefusal = "Hands busy.";
    internal const string RightHandCarryingRefusal = "Your hands are full carrying something.";
    internal const string SizedHotbarBindRefusal = "Sized placement requests cannot be bound to the hotbar.";
    internal const string NonBindableHotbarActionRefusal = "Hotbar controls cannot be bound to a hotbar slot.";

    private const int MinDimension = 1;
    private const int MaxDimension = 8;

    private static readonly string[] Directions = ["ahead", "down", "up", "left", "right", "here"];
    private static readonly HashSet<string> Materials = new(StringComparer.OrdinalIgnoreCase)
        { "planks", "timber", "masonry", "stone", "shingles", "brick", "cobblestone", "wood", "dirt" };
    private static readonly HashSet<string> DirectionSet = new(Directions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PlaceFillers = new(StringComparer.OrdinalIgnoreCase)
        { "a", "an", "the", "of", "at", "to", "with" };

    private readonly WanderingActionBindings bindings;
    private readonly WorldActions catalog;
    private readonly Presses presses;
    private readonly WanderingUseKey useKey;

    private readonly PlayerKey strikeKey = PlayerKey.Once(new Asked("strike"));
    private readonly PlayerKey throwChargeKey = PlayerKey.Once(new Asked("throw-charge"));
    private readonly PlayerKey throwCarriedKey = PlayerKey.Once(new Asked(WorldThingsModule.ThrowActionName));
    private readonly PlayerKey digSwingKey = PlayerKey.Once(new Asked("dig-swing"));
    private readonly PlayerKey digHoldKey = PlayerKey.While(new Asked("dig-hold-begin"), new Asked("dig-hold-end"));
    private readonly PlayerKey buildPlaceKey = PlayerKey.Once(new Asked("build-place"));
    private readonly PlayerKey buildRemoveKey = PlayerKey.Once(new Asked("build-remove"));
    private readonly PlayerKey buildCyclePieceKey = PlayerKey.Once(new Asked("build-cycle-piece"));
    private readonly PlayerKey buildCycleMaterialKey = PlayerKey.Once(new Asked("build-cycle-material"));
    private readonly PlayerKey undoKey = PlayerKey.Once(new Asked("undo"));
    private readonly PlayerKey aimKey = PlayerKey.While(new Asked("aim-start"), new Asked("aim-end"));
    private readonly PlayerKey climbKey = PlayerKey.Once(new Asked("climb"));
    private readonly PlayerKey readyWeaponKey = PlayerKey.Once(new Asked("ready-weapon"));
    private readonly PlayerKey reloadKey = PlayerKey.Once(new Asked("reload"));
    private readonly PlayerKey firearmMeleeKey = PlayerKey.Once(new Asked("gun-melee"));
    private readonly PlayerKey bayonetKey = PlayerKey.Once(new Asked("bayonet"));
    private readonly PlayerKey castKey = PlayerKey.Once(new Asked("cast"));
    private readonly PlayerKey hotbarUseKey = PlayerKey.Once(new Asked("hotbar-use"));
    private readonly PlayerKey radialKey = PlayerKey.Once(new Asked("radial"));
    private readonly PlayerKey packScreenKey = PlayerKey.Once(new Asked("screen", To: "pack"));
    private readonly PlayerKey characterScreenKey = PlayerKey.Once(new Asked("screen", To: "character"));
    private readonly PlayerKey fieldcraftScreenKey = PlayerKey.Once(new Asked("screen", To: "fieldcraft"));
    private readonly PlayerKey journalScreenKey = PlayerKey.Once(new Asked("screen", To: "journal"));
    private readonly PlayerKey[] combatWeaponKeys;

    private bool primaryBeganAsDig;
    private bool primaryBeganAsBuild;
    private bool primaryBeganAsThrow;
    private bool aimBeganAsBuildRemove;
    private bool aimBeganAsThrowCarried;
    private bool aimSwitchActive;
    private bool carryActionsRegistered;
    private string lastWordOutcome = string.Empty;
    private SpotPlacementRequest? pendingPlaceRequest;

    internal WanderingActions(ISpatialService spatial, Func<SpatialSession> currentSession, WanderingActionBindings bindings, PlayTime? playTime = null)
    {
        ArgumentNullException.ThrowIfNull(spatial);
        ArgumentNullException.ThrowIfNull(currentSession);
        this.bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        Sight sight = new(new WanderingSightRules(this.bindings.HasLiveBody), new WalkGround(new Barriers(spatial, currentSession())));
        catalog = new WorldActions(sight, static _ => { })
        {
            Held = () => this.bindings.IsHeld?.Invoke(),
            Time = playTime,
        };

        RegisterActions();

        combatWeaponKeys =
        [
            .. Enumerable.Range(1, WanderingControls.CombatLabWeaponSlots)
                .Select(slot => PlayerKey.Once(new Asked("combat-weapon", Much: slot))),
        ];

        presses = new Presses(catalog.Ask, catalog.WouldRefuse)
        {
            // Keep early strike/dig/gun-melee presses for 0.30 s while mid-swing or finishing a hand draw/swap;
            // never buffer pack-use hold-ups or weapon switches (#12727, #13194).
            KeepsFor = static (asked, why) =>
                why.Kind == RefusalKind.NotReady
                && asked.Do is "strike" or "dig" or "dig-swing" or "gun-melee"
                && (string.Equals(why.Why, StillSwingingRefusal, StringComparison.Ordinal)
                    || string.Equals(why.Why, HandChangingRefusal, StringComparison.Ordinal))
                    ? EarlyStrikeBufferSeconds
                    : 0d,
        };

        useKey = new WanderingUseKey(spatial, currentSession, asked =>
            catalog.Ask(new Asked("use", To: asked.Do)));
    }

    /// <summary>The unified <see cref="WorldActions"/> catalog of every action Wandering exposes.</summary>
    internal WorldActions Catalog => catalog;

    /// <summary>The <see cref="Presses"/> router handling edges and early-strike buffering.</summary>
    internal Presses Presses => presses;

    /// <summary>Press-and-hold interaction controller backed by <see cref="RustyWorlds.Handling.UseKey"/>.</summary>
    internal WanderingUseKey UseKey => useKey;

    /// <summary>Last refusal or outcome produced by a words or shared catalog action.</summary>
    internal string LastWordOutcome => lastWordOutcome;

    /// <summary>Structured placement request parsed from the latest <c>place ...</c> words command (#12727 R12727-3).</summary>
    internal SpotPlacementRequest? LastPlacementRequest { get; private set; }

    public void Dispose() => useKey.Dispose();

    private void RegisterActions()
    {
        catalog.Add(new WorldPlayerAction("strike", "Strike with your readied weapon", _ =>
        {
            bindings.BeginStrike?.Invoke();
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (RightHandCarrying() is Refusal carryingRefusal)
                    return carryingRefusal;
                if (bindings.WouldRefuseDrawWeapon?.Invoke() is string drawWhy)
                    return new Refusal(RefusalKind.AgainstTheRules, drawWhy);
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                if (bindings.IsRightHandChanging?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, HandChangingRefusal);
                if (bindings.CanStrikeNow is { } canStrike && !canStrike())
                    return new Refusal(RefusalKind.AgainstTheRules, "Cannot strike right now.");
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("dig", "Dig where you are looking with a pickaxe", asked =>
        {
            Vector3? dir = ResolveOptionalDirection(asked.To);
            bindings.BeginPickaxeDig?.Invoke(dir);
        })
        {
            On = ActsOn.AChoice,
            Choices = () => Directions,
            Refuses = asked =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (BothHandsCarrying() is Refusal carryingRefusal)
                    return carryingRefusal;
                if (bindings.HasPickaxeInHand?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NeedPickaxeRefusal);
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                if (bindings.IsRightHandChanging?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, HandChangingRefusal);
                Vector3? dir = ResolveOptionalDirection(asked.To);
                if (bindings.HasDigTarget is { } hasTarget && !hasTarget(dir))
                    return new Refusal(RefusalKind.TooFar, NothingToDigRefusal);
                return null;
            },
        });

        // Bufferable pickaxe primary swing (R12727-4): returns NotReady when busy so quick taps during recovery buffer cleanly.
        catalog.Add(new WorldPlayerAction("dig-swing", "Swing your pickaxe to dig or strike", _ =>
        {
            bindings.BeginPickaxeDig?.Invoke(null);
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (BothHandsCarrying() is Refusal carryingRefusal)
                    return carryingRefusal;
                if (bindings.HasPickaxeInHand?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NeedPickaxeRefusal);
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                if (bindings.IsRightHandChanging?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, HandChangingRefusal);
                return null;
            },
        });

        // Continuous pickaxe dig hold state (PlayerKey.While): independent of the bufferable initial swing.
        catalog.Add(new WorldPlayerAction("dig-hold-begin", "Continue digging while held", _ =>
        {
            bindings.SetHoldDig?.Invoke(true);
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (BothHandsCarrying() is Refusal carryingRefusal)
                    return carryingRefusal;
                return bindings.HasPickaxeInHand?.Invoke() == true
                    ? null
                    : new Refusal(RefusalKind.AgainstTheRules, NeedPickaxeRefusal);
            },
        });

        catalog.Add(new WorldPlayerAction("dig-hold-end", "Stop continuous digging", _ =>
        {
            bindings.SetHoldDig?.Invoke(false);
        })
        {
            WhileHeld = true,
        });

        // Building actions: both build hammer Primary/RT (`build-place`) and typed words (`place`, `place-wall`, `place-floor`)
        // route through the EXACT same BuildPlace handler with the same ready build-tool, reach, and material checks (#12729, #13194).
        catalog.Add(new WorldPlayerAction("build-place", "Place the selected building piece with your build tool", _ =>
        {
            lastWordOutcome = bindings.BuildPlace?.Invoke(null) ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (RightHandCarrying() is Refusal carryingRefusal)
                    return carryingRefusal;
                return BuildToolRefusal();
            },
        });

        catalog.Add(new WorldPlayerAction("build-remove", "Remove the aimed building piece with your build tool", _ =>
        {
            lastWordOutcome = bindings.BuildRemove?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return BuildToolRefusal();
            },
        });

        catalog.Add(new WorldPlayerAction("build-cycle-piece", "Cycle selected building piece", _ =>
        {
            lastWordOutcome = bindings.BuildCyclePiece?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => BuildToolRefusal(),
        });

        catalog.Add(new WorldPlayerAction("build-cycle-material", "Cycle selected building material", _ =>
        {
            lastWordOutcome = bindings.BuildCycleMaterial?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => BuildToolRefusal(),
        });

        catalog.Add(new WorldPlayerAction("reload", "Reload or pause/resume reloading your firearm", _ =>
        {
            lastWordOutcome = bindings.ReloadFirearm?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.HasFirearmInHand?.Invoke() == true
                    ? null
                    : new Refusal(RefusalKind.AgainstTheRules, NeedFirearmRefusal);
            },
        });

        catalog.Add(new WorldPlayerAction("gun-melee", "Strike close-quarters with bayonet, buttstock, or pistol grip", _ =>
        {
            lastWordOutcome = bindings.FirearmMelee?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (bindings.HasFirearmInHand?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NeedFirearmRefusal);
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                if (bindings.IsRightHandChanging?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, HandChangingRefusal);
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("bayonet", "Fix or unfix a bayonet, or attach/detach a revolver shoulder stock", _ =>
        {
            lastWordOutcome = bindings.ToggleFirearmAttachment?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.HasFirearmInHand?.Invoke() == true
                    ? null
                    : new Refusal(RefusalKind.AgainstTheRules, NeedFirearmRefusal);
            },
        });

        catalog.Add(new WorldPlayerAction("place", "Place a building piece where you look", asked =>
        {
            SpotPlacementRequest req = pendingPlaceRequest ?? BuildPlacementFromAsked(asked, null);
            pendingPlaceRequest = null;
            lastWordOutcome = bindings.BuildPlace?.Invoke(req) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = () => ["wall", "floor", "doorway", "window", "post", "beam", "roof", "stairs", "torch", .. Directions],
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return BuildToolRefusal();
            },
        });

        catalog.Add(new WorldPlayerAction("place-wall", "Place a wall where you look", asked =>
        {
            SpotPlacementRequest req = pendingPlaceRequest ?? BuildPlacementFromAsked(asked, "wall");
            pendingPlaceRequest = null;
            lastWordOutcome = bindings.BuildPlace?.Invoke(req) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = () => [.. Materials, .. Directions],
            Much = new Amount("metres", MinDimension, MaxDimension),
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return BuildToolRefusal();
            },
        });

        catalog.Add(new WorldPlayerAction("place-floor", "Place a floor where you look", asked =>
        {
            SpotPlacementRequest req = pendingPlaceRequest ?? BuildPlacementFromAsked(asked, "floor");
            pendingPlaceRequest = null;
            lastWordOutcome = bindings.BuildPlace?.Invoke(req) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = () => [.. Materials, .. Directions],
            Much = new Amount("metres", MinDimension, MaxDimension),
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return BuildToolRefusal();
            },
        });

        catalog.Add(new WorldPlayerAction("place-torch", "Place a torch where you look", asked =>
        {
            Vector3? dir = ResolveOptionalDirection(asked.To);
            lastWordOutcome = bindings.PlaceTorch?.Invoke(dir) ?? "placed a torch";
        })
        {
            On = ActsOn.AChoice,
            Choices = () => Directions,
            Refuses = asked =>
            {
                Vector3? dir = ResolveOptionalDirection(asked.To);
                if (bindings.WouldRefusePlaceTorch is { } checkTorch)
                {
                    return checkTorch(dir) is string why
                        ? new Refusal(bindings.IsPackUseBusy?.Invoke() == true ? RefusalKind.NotReady : RefusalKind.AgainstTheRules, why)
                        : null;
                }
                if (bindings.HasTorchInPack?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NoTorchRefusal);
                if (bindings.HasTorchSurface is { } hasSurface && !hasSurface(dir))
                    return new Refusal(RefusalKind.TooFar, NothingForTorchRefusal);
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("eat", "Eat food from your pack (one at a time)", asked =>
        {
            lastWordOutcome = bindings.Eat?.Invoke(asked.To ?? string.Empty) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = static () => [Inventory.ItemCatalog.Meat.Id, Inventory.ItemCatalog.Ration.Id],
            Refuses = asked => bindings.WouldRefuseEat?.Invoke(asked.To ?? string.Empty) is string why
                ? new Refusal(bindings.IsPackUseBusy?.Invoke() == true ? RefusalKind.NotReady : RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("bandage", "Apply a bandage from your pack", _ =>
        {
            lastWordOutcome = bindings.Bandage?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => bindings.WouldRefuseBandage?.Invoke() is string why
                ? new Refusal(bindings.IsPackUseBusy?.Invoke() == true ? RefusalKind.NotReady : RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("undo", "Undo the last build placement", _ =>
        {
            lastWordOutcome = bindings.Undo?.Invoke() ?? "undone";
        })
        {
            Refuses = _ => bindings.CanUndo?.Invoke() == true
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, NothingToUndoRefusal),
        });

        // Use what you face (dispatched from real RustyWorlds.Handling.UseKey or typed 'use').
        catalog.Add(new WorldPlayerAction("use", "Use what you face", asked =>
        {
            string? outcome = asked.To is { Length: > 0 } verbId
                ? useKey.ExecuteOffer(verbId)
                : bindings.UseFaced?.Invoke(null);
            lastWordOutcome = outcome ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = () => useKey.CurrentOfferIds.Count > 0
                ? useKey.CurrentOfferIds
                : ["button", "talk", "gate", "boat", "dungeon", "world", "open", "take"],
        });

        catalog.Add(new WorldPlayerAction("climb", "Take hold of or let go of a climbable face", _ =>
        {
            bindings.Climb?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("ready-weapon", "Ready or put away your weapon", _ =>
        {
            bindings.ReadyWeapon?.Invoke();
        })
        {
            Refuses = _ => bindings.WouldRefuseReadyWeapon?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("aim-start", "Aim down sights", _ =>
        {
            bindings.SetAiming?.Invoke(true);
        }));

        catalog.Add(new WorldPlayerAction("aim-end", "Lower sights", _ =>
        {
            bindings.SetAiming?.Invoke(false);
        })
        {
            WhileHeld = true,
        });

        catalog.Add(new WorldPlayerAction("cast", "Cast composed formula", _ =>
        {
            bindings.Cast?.Invoke();
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.WouldRefuseCast?.Invoke() is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        catalog.Add(new WorldPlayerAction("radial", "Open the Command Radial", _ =>
        {
            bindings.OpenRadial?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("screen", "Open a player menu screen", asked =>
        {
            if (asked.To is { Length: > 0 } tab)
            {
                bindings.OpenScreen?.Invoke(tab);
            }
        })
        {
            On = ActsOn.AChoice,
            Choices = static () => ["pack", "character", "fieldcraft", "journal"],
        });

        catalog.Add(new WorldPlayerAction("hotbar-use", "Use the selected hotbar slot", _ =>
        {
            bindings.UseHotbar?.Invoke();
        }));

        // Shared Hotbar item, pack-place, formula, and technique actions (#12729) so Hotbar.Look/Press/Use
        // evaluate usability and execute through the exact same WanderingActions catalog.
        catalog.Add(new WorldPlayerAction("use-slot", "Use or equip what sits in a pack or hotbar place", asked =>
        {
            int slot0 = Math.Max(0, (int)Math.Round(asked.Much ?? 1d) - 1);
            lastWordOutcome = bindings.UseSlot?.Invoke(slot0) ?? string.Empty;
        })
        {
            Much = new Amount("slot", 1, Inventory.InventorySlots.Count),
            NeedsMuch = true,
            Refuses = asked =>
            {
                int slot0 = Math.Max(0, (int)Math.Round(asked.Much ?? 1d) - 1);
                return bindings.WouldRefuseSlot?.Invoke(slot0) is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        catalog.Add(new WorldPlayerAction("use-item", "Use or equip a named item you carry", asked =>
        {
            lastWordOutcome = bindings.UseItem?.Invoke(asked.To ?? string.Empty) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = static () => [.. Inventory.ItemCatalog.All.Select(i => i.Id)],
            Refuses = asked => bindings.WouldRefuseItem?.Invoke(asked.To ?? string.Empty) is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("formula", "Cast a bound formula", asked =>
        {
            lastWordOutcome = bindings.CastFormula?.Invoke(asked.To ?? "composed") ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = () => bindings.FormulaChoices?.Invoke() ?? ["composed"],
            Refuses = asked =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.WouldRefuseFormula?.Invoke(asked.To ?? "composed") is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        catalog.Add(new WorldPlayerAction("technique", "Use a bound technique", asked =>
        {
            lastWordOutcome = bindings.UseTechnique?.Invoke(asked.To ?? string.Empty) ?? string.Empty;
        })
        {
            On = ActsOn.AChoice,
            Choices = static () => ["steady"],
            Refuses = asked => bindings.WouldRefuseTechnique?.Invoke(asked.To ?? string.Empty) is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("combat-weapon", "Switch Combat Lab weapon", asked =>
        {
            int slot = Math.Clamp((int)Math.Round(asked.Much ?? 1d), 1, WanderingControls.CombatLabWeaponSlots);
            bindings.SelectCombatWeapon?.Invoke(slot - 1);
        })
        {
            Much = new Amount("slot", 1, WanderingControls.CombatLabWeaponSlots),
            NeedsMuch = true,
            Takes = "changing hands",
        });

        catalog.Add(new WorldPlayerAction("rest", "Rest until dawn", _ =>
        {
            lastWordOutcome = bindings.Rest?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => bindings.WouldRefuseRest?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("talk", "Talk to who you face", _ =>
        {
            lastWordOutcome = bindings.Talk?.Invoke() ?? string.Empty;
        }));

        catalog.Add(new WorldPlayerAction("enter", "Enter cave or dungeon", _ =>
        {
            lastWordOutcome = bindings.EnterCave?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => bindings.WouldRefuseEnterCave?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        catalog.Add(new WorldPlayerAction("leave", "Leave cave or dungeon", _ =>
        {
            lastWordOutcome = bindings.LeaveCave?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ => bindings.WouldRefuseLeaveCave?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
        });

        // Ordinary-play black-powder charge & chain-ignitable powder keg actions (#13111).
        catalog.Add(new WorldPlayerAction("light-charge", "Light a black-powder charge in your hand", _ =>
        {
            lastWordOutcome = bindings.LightCharge?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.WouldRefuseLightCharge?.Invoke() is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        catalog.Add(new WorldPlayerAction("throw-charge", "Throw a lit (or freshly lit) black-powder charge where you look", _ =>
        {
            lastWordOutcome = bindings.ThrowCharge?.Invoke() ?? string.Empty;
        })
        {
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                return bindings.WouldRefuseThrowCharge?.Invoke() is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        catalog.Add(new WorldPlayerAction("place-keg", "Place a chain-ignitable powder keg ahead of you", asked =>
        {
            int? radius = asked.Much is double m && m >= 1d ? (int)Math.Round(m) : null;
            lastWordOutcome = bindings.PlaceKeg?.Invoke(radius) ?? string.Empty;
        })
        {
            Much = new Amount("radius", PlayerAction.MinimumBlastRadius, PlayerAction.MaximumBlastRadius),
            Refuses = _ =>
            {
                if (PackUseBusy() is Refusal busy)
                    return busy;
                return bindings.WouldRefusePlaceKeg?.Invoke() is string why
                    ? new Refusal(RefusalKind.AgainstTheRules, why)
                    : null;
            },
        });

        // Loose-object carrying actions (#13267): registered either through shared RustyWorlds CarryActions
        // (via BindCarryActions) or fallback catalog actions backed by bindings when running standalone.
        if (bindings.PutDownCarried is not null || bindings.ReleaseCarried is not null || bindings.ThrowCarried is not null)
            RegisterFallbackCarryActions();
    }

    /// <summary>
    /// Registers shared <see cref="RustyWorlds.Handling.CarryActions"/> (<c>put-down</c>, <c>release</c>, <c>throw</c>)
    /// onto <see cref="Catalog"/> so keyboard, controller, radial, and typed words go through one path (#13267).
    /// </summary>
    internal void BindCarryActions(
        Carrying carrying,
        ActorId player,
        Func<CarryHand> handOf,
        Func<bool> isCarrying,
        Action<string>? tell = null)
    {
        ArgumentNullException.ThrowIfNull(carrying);
        ArgumentNullException.ThrowIfNull(handOf);
        ArgumentNullException.ThrowIfNull(isCarrying);
        if (carryActionsRegistered) return;
        carryActionsRegistered = true;

        _ = new CarryActions(
            catalog,
            carrying,
            player,
            handOf,
            placeName: WorldThingsModule.PutDownActionName,
            releaseName: WorldThingsModule.ReleaseActionName,
            throwName: WorldThingsModule.ThrowActionName,
            tell: why =>
            {
                lastWordOutcome = $"refused: {why}";
                tell?.Invoke(why);
            },
            includeRelease: true,
            includeThrow: true,
            held: bindings.IsHeld,
            placeRadial: new RadialPlace("Carry", Words: "Put down") { When = _ => isCarrying() },
            releaseRadial: new RadialPlace("Carry", Words: "Let go") { When = _ => isCarrying() },
            throwRadial: new RadialPlace("Carry", Words: "Throw") { When = _ => isCarrying() });
    }

    private void RegisterFallbackCarryActions()
    {
        if (carryActionsRegistered) return;
        carryActionsRegistered = true;

        catalog.Add(new WorldPlayerAction(WorldThingsModule.PutDownActionName, "Sets down what you are carrying where you look.", _ =>
        {
            lastWordOutcome = bindings.PutDownCarried?.Invoke() ?? string.Empty;
        })
        {
            Plain = true,
            Refuses = _ => bindings.WouldRefusePutDownCarried?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
            Radial = new RadialPlace("Carry", Words: "Put down") { When = _ => bindings.IsCarryingLoose?.Invoke() == true },
        });

        catalog.Add(new WorldPlayerAction(WorldThingsModule.ReleaseActionName, "Lets go of what you are carrying.", _ =>
        {
            lastWordOutcome = bindings.ReleaseCarried?.Invoke() ?? string.Empty;
        })
        {
            Plain = true,
            Refuses = _ => bindings.WouldRefuseReleaseCarried?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
            Radial = new RadialPlace("Carry", Words: "Let go") { When = _ => bindings.IsCarryingLoose?.Invoke() == true },
        });

        catalog.Add(new WorldPlayerAction(WorldThingsModule.ThrowActionName, "Throws what you are carrying.", _ =>
        {
            lastWordOutcome = bindings.ThrowCarried?.Invoke() ?? string.Empty;
        })
        {
            Plain = true,
            Refuses = _ => bindings.WouldRefuseThrowCarried?.Invoke() is string why
                ? new Refusal(RefusalKind.AgainstTheRules, why)
                : null,
            Radial = new RadialPlace("Carry", Words: "Throw") { When = _ => bindings.IsCarryingLoose?.Invoke() == true },
        });
    }

    /// <summary>Routes one physical <see cref="ActionEvent"/> from <see cref="PlayerControls.Happened"/> into <see cref="Presses"/>.</summary>
    internal void HandleEdge(ActionEvent ev)
    {
        if (ev.Action == WanderingControls.Primary)
        {
            if (ev.Edge == ActionEdge.Pressed)
            {
                primaryBeganAsThrow = bindings.HasLitChargeInHand?.Invoke() == true;
                primaryBeganAsBuild = !primaryBeganAsThrow
                    && (bindings.HasBuildToolInHand?.Invoke() == true || bindings.IsBuildToolSelected?.Invoke() == true);
                primaryBeganAsDig = !primaryBeganAsThrow && !primaryBeganAsBuild && bindings.HasPickaxeInHand?.Invoke() == true;
                if (primaryBeganAsThrow)
                {
                    presses.Take(throwChargeKey, ActionEdge.Pressed);
                }
                else if (primaryBeganAsBuild)
                {
                    if (bindings.IsWeaponStowed?.Invoke() == true)
                        bindings.DrawWeapon?.Invoke();
                    presses.Take(buildPlaceKey, ActionEdge.Pressed);
                }
                else if (primaryBeganAsDig)
                {
                    if (bindings.IsWeaponStowed?.Invoke() == true)
                        bindings.DrawWeapon?.Invoke();
                    presses.Take(digHoldKey, ActionEdge.Pressed);
                    presses.Take(digSwingKey, ActionEdge.Pressed);
                }
                else
                {
                    if (bindings.IsWeaponStowed?.Invoke() == true && RightHandCarrying() is null)
                        bindings.DrawWeapon?.Invoke();
                    presses.Take(strikeKey, ActionEdge.Pressed);
                }
            }
            else
            {
                if (primaryBeganAsThrow)
                {
                    presses.Take(throwChargeKey, ev.Edge);
                    if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                        primaryBeganAsThrow = false;
                }
                else if (primaryBeganAsBuild)
                {
                    presses.Take(buildPlaceKey, ev.Edge);
                    if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                        primaryBeganAsBuild = false;
                }
                else if (primaryBeganAsDig)
                {
                    presses.Take(digHoldKey, ev.Edge);
                    presses.Take(digSwingKey, ev.Edge);
                    if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                        primaryBeganAsDig = false;
                }
                else
                {
                    presses.Take(strikeKey, ev.Edge);
                }
            }
            return;
        }

        if (ev.Action == WanderingControls.Aim)
        {
            if (ev.Edge == ActionEdge.Pressed && bindings.IsCarryingLoose?.Invoke() == true)
            {
                aimBeganAsThrowCarried = true;
                presses.Take(throwCarriedKey, ActionEdge.Pressed);
                return;
            }
            if (aimBeganAsThrowCarried)
            {
                presses.Take(throwCarriedKey, ev.Edge);
                if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                    aimBeganAsThrowCarried = false;
                return;
            }

            if (ev.Edge == ActionEdge.Pressed
                && (bindings.HasBuildToolInHand?.Invoke() == true || bindings.IsBuildToolSelected?.Invoke() == true))
            {
                aimBeganAsBuildRemove = true;
                presses.Take(buildRemoveKey, ActionEdge.Pressed);
                return;
            }
            if (aimBeganAsBuildRemove)
            {
                presses.Take(buildRemoveKey, ev.Edge);
                if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                    aimBeganAsBuildRemove = false;
                return;
            }

            if (bindings.IsAimSwitched?.Invoke() == true)
            {
                if (ev.Edge == ActionEdge.Pressed)
                {
                    aimSwitchActive = !aimSwitchActive;
                    bindings.SetAiming?.Invoke(aimSwitchActive);
                }
                else if (ev.Edge == ActionEdge.Dropped)
                {
                    aimSwitchActive = false;
                    bindings.SetAiming?.Invoke(false);
                }
            }
            else
            {
                aimSwitchActive = false;
                presses.Take(aimKey, ev.Edge);
            }
            return;
        }

        if (ev.Action == WanderingControls.BuildCyclePiece)
        {
            presses.Take(buildCyclePieceKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.BuildCycleMaterial)
        {
            presses.Take(buildCycleMaterialKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.BuildUndo)
        {
            presses.Take(undoKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Climb)
        {
            presses.Take(climbKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.ReadyWeapon)
        {
            presses.Take(readyWeaponKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.ReloadFirearm)
        {
            presses.Take(reloadKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.FirearmMelee)
        {
            if (ev.Edge == ActionEdge.Pressed && bindings.IsWeaponStowed?.Invoke() == true)
                bindings.DrawWeapon?.Invoke();
            presses.Take(firearmMeleeKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.ToggleBayonet)
        {
            presses.Take(bayonetKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Cast)
        {
            presses.Take(castKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.HotbarUse)
        {
            presses.Take(hotbarUseKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Radial || ev.Action == WanderingControls.RadialSelect)
        {
            presses.Take(radialKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Pack)
        {
            presses.Take(packScreenKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Character)
        {
            presses.Take(characterScreenKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Fieldcraft)
        {
            presses.Take(fieldcraftScreenKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Journal)
        {
            presses.Take(journalScreenKey, ev.Edge);
            return;
        }

        for (int i = 0; i < WanderingControls.CombatLabWeapons.Length; i++)
        {
            if (ev.Action == WanderingControls.CombatLabWeapons[i])
            {
                presses.Take(combatWeaponKeys[i], ev.Edge);
                return;
            }
        }
    }

    /// <summary>Advances buffered presses (such as an early strike or quick pickaxe tap) by <paramref name="seconds"/> of play.</summary>
    internal void Stepped(double seconds) => presses.Stepped(seconds);

    /// <summary>Drops all held/buffered presses and pending Use holds on focus loss, pause, or camera handoff.</summary>
    internal void Reset()
    {
        primaryBeganAsDig = false;
        primaryBeganAsBuild = false;
        primaryBeganAsThrow = false;
        aimBeganAsBuildRemove = false;
        aimBeganAsThrowCarried = false;
        aimSwitchActive = false;
        pendingPlaceRequest = null;
        bindings.SetHoldDig?.Invoke(false);
        bindings.SetAiming?.Invoke(false);
        useKey.LetGo();
        presses.Forget();
    }

    /// <summary>
    /// True when <paramref name="actionName"/> is a hotbar dispatcher/meta action (such as <c>hotbar-use</c>)
    /// that must never be bound to a hotbar slot to prevent self-recursion (#12729 R12729-3).
    /// </summary>
    internal static bool IsNonBindableHotbarAction(string? actionName) =>
        !string.IsNullOrWhiteSpace(actionName) && actionName.Trim().ToLowerInvariant() is
            "hotbar-use" or "hotbar-select" or "hotbar-next" or "hotbar-prev" or "hotbar-bind" or "hotbar";

    /// <summary>
    /// True when <paramref name="words"/> is a sized placement request (such as <c>place 3x3 floor</c> or
    /// <c>place 4x2 wall</c>) that must be explicitly refused rather than silently flattened when binding to the hotbar (#12729).
    /// </summary>
    internal static bool IsSizedPlacementRequest(string? words)
    {
        if (string.IsNullOrWhiteSpace(words)) return false;
        if (TryParsePlaceWords(words, out SpotPlacementRequest req) && (req.Width > 1 || req.HeightOrDepth > 1))
            return true;
        string[] tokens = words.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length >= 2 && tokens[0].ToLowerInvariant() is "place" or "place-wall" or "place-floor")
        {
            for (int i = 1; i < tokens.Length; i++)
            {
                if (TryParseDimensions(tokens[i].ToLowerInvariant(), out int w, out int h) && (w > 1 || h > 1))
                    return true;
                if (int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 1)
                    return true;
            }
        }
        return false;
    }

    private static SpotPlacementRequest BuildPlacementFromAsked(Asked asked, string? fixedKind)
    {
        string kind = fixedKind ?? (asked.To?.ToLowerInvariant() is "wall" or "floor" or "doorway" or "window" or "post" or "beam" or "roof" or "stairs"
            ? asked.To.ToLowerInvariant()
            : "wall");
        string? material = asked.To is string to && Materials.Contains(to) ? to.ToLowerInvariant() : null;
        string? direction = asked.To is string dir && DirectionSet.Contains(dir) ? dir.ToLowerInvariant() : null;
        int w = asked.Much is double m && m >= MinDimension ? Math.Clamp((int)Math.Round(m), MinDimension, MaxDimension) : 1;
        int h = kind == "floor" ? w : 1;
        return new SpotPlacementRequest(kind, material, w, h, direction);
    }

    /// <summary>
    /// Parses spot-placement words including material-first and dimensioned forms (#12727 R12727-3):
    /// <c>place wall</c>, <c>place stone wall</c>, <c>place 3x3 floor</c>, <c>place 4x2 wall</c>,
    /// <c>place stone 4x2 wall ahead</c>, <c>place torch</c>, <c>place torch here</c>.
    /// </summary>
    internal static bool TryParsePlaceWords(string line, out SpotPlacementRequest request)
    {
        request = default;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 2 || !string.Equals(tokens[0], "place", StringComparison.OrdinalIgnoreCase))
            return false;

        string? kind = null;
        string? material = null;
        string? direction = null;
        int width = 0;
        int heightOrDepth = 0;

        for (int i = 1; i < tokens.Length; i++)
        {
            string token = tokens[i].ToLowerInvariant();
            if (PlaceFillers.Contains(token))
                continue;

            if (token is "wall" or "floor" or "plate" or "torch" or "doorway" or "window" or "post" or "beam" or "roof" or "stairs")
            {
                if (kind is not null) return false;
                kind = token == "plate" ? "floor" : token;
                continue;
            }

            if (Materials.Contains(token))
            {
                if (material is not null) return false;
                material = token;
                continue;
            }

            if (DirectionSet.Contains(token))
            {
                if (direction is not null) return false;
                direction = token;
                continue;
            }

            if (TryParseDimensions(token, out int w, out int h))
            {
                if (width > 0) return false;
                width = w;
                heightOrDepth = h;
                continue;
            }

            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int scalar)
                && scalar is >= MinDimension and <= MaxDimension)
            {
                if (width == 0)
                {
                    width = scalar;
                }
                else if (heightOrDepth == 0)
                {
                    heightOrDepth = scalar;
                }
                else
                {
                    return false;
                }
                continue;
            }

            return false;
        }

        if (kind is null)
            return false;

        if (kind == "torch" && (material is not null || width > 0 || heightOrDepth > 0))
            return false;

        int resolvedWidth = width > 0 ? width : 1;
        int resolvedHeightOrDepth = heightOrDepth > 0
            ? heightOrDepth
            : (kind == "floor" ? resolvedWidth : 1);

        request = new SpotPlacementRequest(kind, material, resolvedWidth, resolvedHeightOrDepth, direction);
        return true;
    }

    private static bool TryParseDimensions(string token, out int width, out int heightOrDepth)
    {
        width = 0;
        heightOrDepth = 0;
        int sep = token.IndexOf('x');
        if (sep < 0) sep = token.IndexOf('×');
        if (sep <= 0 || sep >= token.Length - 1)
            return false;

        return int.TryParse(token[..sep], NumberStyles.Integer, CultureInfo.InvariantCulture, out width)
            && int.TryParse(token[(sep + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out heightOrDepth)
            && width is >= MinDimension and <= MaxDimension
            && heightOrDepth is >= MinDimension and <= MaxDimension;
    }

    /// <summary>
    /// Parses and runs a typed spot-action command (e.g. <c>dig</c>, <c>dig down</c>, <c>place stone wall</c>,
    /// <c>place 3x3 floor</c>, <c>place 4x2 wall</c>, <c>place torch</c>, <c>undo</c>) through the
    /// unified <see cref="WorldActions"/> list. Returns the refusal if refused, or null on success.
    /// </summary>
    internal Refusal? ExecuteWords(string line, out string summary)
    {
        ArgumentNullException.ThrowIfNull(line);
        lastWordOutcome = string.Empty;
        LastPlacementRequest = null;
        string trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            summary = "Say an action (dig, place wall, place floor, place torch, undo).";
            return new Refusal(RefusalKind.NoSuchCommand, summary);
        }

        Asked? asked;
        pendingPlaceRequest = null;
        if (TryParseChargeWords(trimmed, out Asked chargeAsked))
        {
            asked = chargeAsked;
        }
        else if (TryParseCarryWords(trimmed, out Asked carryAsked, out string? liftTarget))
        {
            if (liftTarget is not null)
            {
                if (bindings.IsHeld?.Invoke() is { Length: > 0 } heldReason)
                {
                    summary = heldReason;
                    return new Refusal(RefusalKind.NotReady, heldReason);
                }
                if (bindings.LiftLoose is null)
                {
                    summary = "Nothing to lift.";
                    return new Refusal(RefusalKind.AgainstTheRules, summary);
                }
                (Refusal? liftRefusal, string liftOutcome) = bindings.LiftLoose(liftTarget.Length > 0 ? liftTarget : null);
                if (liftRefusal is not null)
                {
                    summary = !string.IsNullOrWhiteSpace(liftRefusal.Why) ? liftRefusal.Why : liftOutcome;
                    return liftRefusal;
                }
                summary = !string.IsNullOrWhiteSpace(liftOutcome) ? liftOutcome : "Lifted.";
                return null;
            }
            asked = carryAsked;
        }
        else if (TryParsePlaceWords(trimmed, out SpotPlacementRequest parsedPlace))
        {
            LastPlacementRequest = parsedPlace;
            pendingPlaceRequest = parsedPlace;
            asked = parsedPlace.Kind switch
            {
                "torch" => new Asked("place-torch", To: parsedPlace.Direction),
                "wall" => new Asked("place-wall", To: parsedPlace.Material ?? parsedPlace.Direction, Much: parsedPlace.Width),
                "floor" => new Asked("place-floor", To: parsedPlace.Material ?? parsedPlace.Direction, Much: parsedPlace.Width),
                _ => new Asked("place", To: parsedPlace.Kind),
            };
        }
        else
        {
            asked = catalog.Read(trimmed);
        }

        if (asked is not Asked parsed)
        {
            pendingPlaceRequest = null;
            summary = $"Could not understand '{trimmed}'.";
            return new Refusal(RefusalKind.NoSuchCommand, summary);
        }

        Refusal? refusal = catalog.Ask(parsed);
        pendingPlaceRequest = null;
        if (refusal is Refusal why)
        {
            summary = why.Why;
            return why;
        }

        if (lastWordOutcome.StartsWith("refused:", StringComparison.OrdinalIgnoreCase))
        {
            string cleanReason = lastWordOutcome["refused:".Length..].Trim();
            summary = cleanReason;
            return new Refusal(RefusalKind.AgainstTheRules, cleanReason);
        }

        summary = lastWordOutcome.Length > 0
            ? lastWordOutcome
            : string.Create(CultureInfo.InvariantCulture, $"{parsed.Do}{(parsed.To is { Length: > 0 } to ? $" {to}" : "")}");
        return null;
    }

    private static bool TryParseChargeWords(string line, out Asked asked)
    {
        string normalized = string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToLowerInvariant();
        if (normalized is "light charge" or "light powder charge" or "light-charge")
        {
            asked = new Asked("light-charge");
            return true;
        }
        if (normalized is "throw charge" or "throw powder charge" or "throw-charge")
        {
            asked = new Asked("throw-charge");
            return true;
        }
        if (normalized is "place keg" or "place powder keg" or "place charge" or "place-keg")
        {
            asked = new Asked("place-keg");
            return true;
        }
        asked = default!;
        return false;
    }

    private static bool TryParseCarryWords(string line, out Asked asked, out string? liftTarget)
    {
        liftTarget = null;
        string normalized = string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToLowerInvariant();
        if (normalized is "put down" or "put-down" or "set down")
        {
            asked = new Asked(WorldThingsModule.PutDownActionName);
            return true;
        }
        if (normalized is "let go" or "release")
        {
            asked = new Asked(WorldThingsModule.ReleaseActionName);
            return true;
        }
        if (normalized is "throw" or "throw carried")
        {
            asked = new Asked(WorldThingsModule.ThrowActionName);
            return true;
        }
        if (normalized == "lift" || normalized.StartsWith("lift ", StringComparison.Ordinal))
        {
            liftTarget = normalized.Length > 4 ? line.Trim()[4..].Trim() : string.Empty;
            asked = new Asked("lift", To: liftTarget);
            return true;
        }
        asked = default!;
        return false;
    }

    private Refusal? RightHandCarrying() =>
        bindings.CarriedHands is { } read && (read() & Hands.Right) != 0
            ? new Refusal(RefusalKind.AgainstTheRules, RightHandCarryingRefusal)
            : null;

    private Refusal? BothHandsCarrying() =>
        bindings.CarriedHands is { } read && read() != Hands.None
            ? new Refusal(RefusalKind.AgainstTheRules, RightHandCarryingRefusal)
            : null;

    private Refusal? PackUseBusy() =>
        bindings.IsPackUseBusy?.Invoke() == true
            ? new Refusal(RefusalKind.NotReady, bindings.PackUseBusyReason?.Invoke() ?? PackUseBusyRefusal)
            : null;

    private Refusal? BuildToolRefusal()
    {
        if (bindings.HasBuildToolInHand?.Invoke() == true)
            return null;
        if (bindings.IsBuildToolTransitioning?.Invoke() == true)
            return new Refusal(RefusalKind.NotReady, HandChangingRefusal);
        return new Refusal(RefusalKind.AgainstTheRules, NeedBuildToolRefusal);
    }

    private Vector3? ResolveOptionalDirection(string? word)
    {
        if (string.IsNullOrWhiteSpace(word))
            return null;
        return bindings.ResolveDirection?.Invoke(word.Trim().ToLowerInvariant());
    }

    private sealed class WanderingSightRules(Func<bool>? hasLiveBody) : ISightRules
    {
        public string Self => "player";
        public bool HasLiveBody => hasLiveBody?.Invoke() ?? true;
        public void About(List<Thing> things) { }
    }
}
