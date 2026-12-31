using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Interaction;
using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Product module owning first-person melee combat, headless Parahuman held-weapon presentation,
/// and interactive debug-room console buttons (such as <c>combat-lab</c>'s enemy spawners, passive/hostile
/// AI toggle, weapon rack, and arena reset).
/// </summary>
internal sealed class CombatModule : IProductModule
{
    private const float NoticeDurationSeconds = 3.2f;
    private const float HoldingTargetReachSlackMetres = 1.0f;

    private static readonly (string KindId, Vector3 RoomFeet)[] DefaultArenaPack =
    [
        ("gaunt", new Vector3(11.0f, 2.0f, 16.0f)),
        ("drift-runner", new Vector3(17.0f, 2.0f, 13.0f)),
        ("axe-beak", new Vector3(23.0f, 2.0f, 15.0f)),
        ("collector", new Vector3(15.0f, 2.0f, 9.0f)),
    ];

    private readonly IEngineContext engine;
    private readonly PlayerController player;
    private readonly CreatureModule creatures;
    private readonly WorldFrame frame;
    private readonly Cues cues;
    private readonly WanderingFighting fighting;
    private readonly FirearmArmory armory;
    private readonly FirstPersonHeldView heldView;
    private readonly PlayerStrike strike;
    private readonly ProductSaveSlot<FirearmArmorySnapshot>? armorySaveSlot;
    private readonly ProductSaveSlot<FightingSaveSnapshot>? fightingSaveSlot;
    private readonly HashSet<object> struckThisSwing = new(ReferenceEqualityComparer.Instance);

    /// <summary>Snapshotted weapon and action intent captured when a swing starts so mid-swing weapon switches cannot alter contact or excavation (#13194 R13194-2).</summary>
    private readonly record struct ActiveSwingIntent(
        WeaponDefinition Weapon,
        bool StrikesOwned,
        bool BallisticShot,
        bool DigIntent);

    private string equippedMainHandWeaponId = WeaponCatalog.BladeId;
    private string? equippedOffHandItemId;
    private bool hasStepped;
    private bool isAimingDownSights;
    private WeaponDefinition? activeMeleeOverride;
    private ActiveSwingIntent? activeSwing;
    private bool cueEmittedThisSwing;
    private double sinceArmorySave;
    private bool aimHeld;
    private bool adsCommandOverride;
    private bool holdDigging;
    private bool dugThisSwing;
    private Vector3? digDirectionOverride;
    private string lastOutcome = "ready";
    private string notice = string.Empty;
    private float noticeLeft;
    private int totalHits;
    private int totalKills;
    private int spawnCursor;

    internal CombatModule(
        IEngineContext engine,
        ProductContent content,
        PlayerController player,
        CreatureModule creatures,
        PlayerStrike strike,
        WorldFrame frame,
        Cues cues,
        ProductStore? store = null,
        SaveIdentity? saveIdentity = null,
        WanderingFighting? fighting = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        ArgumentNullException.ThrowIfNull(content);
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.creatures = creatures ?? throw new ArgumentNullException(nameof(creatures));
        this.strike = strike ?? throw new ArgumentNullException(nameof(strike));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.fighting = fighting ?? new WanderingFighting();
        this.armory = new FirearmArmory(this.fighting.Hands);
        this.fighting.IsStockAttached = this.armory.StockAttachedFor;
        this.fighting.ResolveExtraWeapon = FirearmSpecs.FindMeleeProfile;
        this.fighting.PlayerGazeEyes = () => this.player.LocalGaze.Eyes;
        this.fighting.OnBlowCue = cue => this.player.TriggerBlowMotion(in cue);
        this.strike.Fighting = this.fighting;
        this.strike.OnLiveStrikeResult = Struck;
        this.fighting.LiveMelee = this.strike;
        this.creatures.Fighting = this.fighting;
        heldView = new FirstPersonHeldView(engine, content, this.fighting, this.player.Motion);
        this.player.ReadActionCalm = ReadActionCalm;
        if (store is not null && saveIdentity is SaveIdentity id)
        {
            armorySaveSlot = new ProductSaveSlot<FirearmArmorySnapshot>(
                engine, store, SaveManifest.FirearmArmory, new FirearmArmoryCodec(id));
            fightingSaveSlot = new ProductSaveSlot<FightingSaveSnapshot>(
                engine, store, SaveManifest.CombatFighting, new FightingStateCodec(id));
        }
    }

    /// <summary>Shared Rusty Worlds two-hand held-item transition owner (<see cref="RustyWorlds.Holding.HeldHands"/>, #13194).</summary>
    internal HeldHands Hands => fighting.Hands;

    /// <summary>Whether either hand is actively lowering, raising, or regripping (for waiting-world <see cref="RustyWorlds.Time.PlayTime"/>, #13194).</summary>
    internal bool IsChangingHands => fighting.IsChangingHands;

    /// <summary>Whether the equipped weapon is currently drawn rather than stowed (<see cref="WanderingFighting.WeaponReady"/>, #12728, #13194).</summary>
    internal bool WeaponReady => fighting.WeaponReady;

    /// <summary>Whether the right hand is currently stowed (<see cref="HeldSample.IsStowed"/>, #13194).</summary>
    internal bool IsRightStowed => fighting.IsRightStowed;

    /// <summary>Whether the right hand is ready to begin a strike or shot on the <see cref="HeldHands"/> + <see cref="Doing"/> timeline (#13194).</summary>
    internal bool CanRightHandAct => fighting.CanActRight();

    /// <summary>Gameplay-authoritative Aim Down Sights state (independent of viewmodel visibility, #13194).</summary>
    internal bool IsAimingDownSights => isAimingDownSights;

    /// <summary>Optional inventory ownership predicate passed to <see cref="HeldHands.Restore"/> so missing saved items fall back cleanly to empty hand (#13194).</summary>
    internal Func<string, bool>? HasCarriedItem { get; set; }

    /// <summary>Authoritative per-firearm chamber, barrel, reserve, and resumable reload state (#12145).</summary>
    internal FirearmArmory Armory => armory;

    /// <summary>Whether the player currently holds a readied firearm (#12145).</summary>
    internal bool HasFirearmInHand => WeaponCatalog.IsFirearm(fighting.Equipped.Id) && WeaponReady;

    /// <summary>Collects awake combat foes as fresh <see cref="InteractionCandidate"/>s for controller aim assist (#12728).</summary>
    internal void CollectFoeAimCandidates(Vector3 eye, Vector3 forward, List<InteractionCandidate> into) =>
        strike.CollectFoeAimCandidates(eye, forward, IsWallBlocked, into);

    /// <summary>Whether the player currently holds a pickaxe in hand (<see cref="WeaponCatalog.PickaxeId"/>).</summary>
    internal bool HasPickaxeInHand => string.Equals(fighting.Equipped.Id, WeaponCatalog.PickaxeId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the player currently holds a ready build tool in hand (<see cref="WeaponCatalog.BlacksmithHammerId"/>, #12729, #13194).</summary>
    internal bool HasBuildToolInHand =>
        string.Equals(fighting.SampleRight.Ready, WeaponCatalog.BlacksmithHammerId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the build tool (<see cref="WeaponCatalog.BlacksmithHammerId"/>) is requested and still lowering, raising, or regripping toward ready (#13194).</summary>
    internal bool IsBuildToolTransitioning =>
        !HasBuildToolInHand
        && !IsRightStowed
        && string.Equals(fighting.Equipped.Id, WeaponCatalog.BlacksmithHammerId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the build tool (<see cref="WeaponCatalog.BlacksmithHammerId"/>) is the selected right-hand item (including while transitioning or stowed, #13194).</summary>
    internal bool IsBuildToolSelected =>
        string.Equals(fighting.Equipped.Id, WeaponCatalog.BlacksmithHammerId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether holding primary is actively continuing pickaxe dig swings (<see cref="RustyWorlds.Pressing.PlayerKey.While"/>).</summary>
    internal bool IsHoldingDig => holdDigging;

    /// <summary>Optional callback invoked after each combat step with elapsed seconds so <see cref="RustyWorlds.Pressing.Presses"/> advances buffered early strikes.</summary>
    internal Action<double>? OnStepped { get; set; }

    /// <summary>Optional predicate returning true while the player's hands are held up by a pack use (<see cref="Actions.WanderingPackUses.IsBusy"/>, #12730).</summary>
    internal Func<bool>? IsHandBusy { get; set; }

    /// <summary>Optional reader returning hands currently occupied by carried loose physical objects (<see cref="RustyWorlds.Handling.Carrying"/>, #13267).</summary>
    internal Func<Hands>? CarriedOccupiedHands { get; set; }

    /// <summary>Unified black-powder smoke, muzzle flash, spark, and flash-light owner (#12436).</summary>
    internal PowderSmokeModule? PowderSmoke { get; set; }

    /// <summary>Notifies shared <c>WanderingNoticingModule</c> when the player fires a black-powder firearm (#13112): (localPos, worldPos, powderGrams, weaponId).</summary>
    internal Action<Vector3, Vector3, float, string>? OnFirearmDischarged { get; set; }

    /// <summary>Physical musket ball and pellet ballistics owner (#12145).</summary>
    internal BallisticsModule? Ballistics { get; set; }

    /// <summary>Whether the player is in the middle of a melee swing, firearm melee strike, or flinch/stagger (for <see cref="World.ExpeditionAutosave"/>).</summary>
    internal bool IsSwinging => fighting.Busy;

    /// <summary>Whether the player's shared Rusty Worlds <see cref="RustyWorlds.Actors.Guard"/> is actively raised (#13109).</summary>
    internal bool IsGuarding => fighting.IsGuarding;

    /// <summary>Returns the hands occupied by drawing <paramref name="weaponId"/> (defaulting to the currently equipped weapon).</summary>
    private RustyWorlds.Actors.Hands RequiredDrawHands(string? weaponId = null)
    {
        string id = string.IsNullOrWhiteSpace(weaponId) ? fighting.Equipped.Id : weaponId;
        string? heldId = WeaponCatalog.ToHeldRightId(id);
        if (string.IsNullOrEmpty(heldId))
            return RustyWorlds.Actors.Hands.None;
        HeldItemSpec spec = WeaponCatalog.HeldSpecFor(heldId, armory.StockAttachedFor(heldId));
        return spec.Occupies != RustyWorlds.Actors.Hands.None
            ? spec.Occupies
            : RustyWorlds.Actors.Hands.Right;
    }

    /// <summary>Returns a refusal reason when carried loose objects occupy any hand needed to draw <paramref name="weaponId"/>, or null when free (#13267).</summary>
    internal string? WouldRefuseDrawRight(string? weaponId = null)
    {
        RustyWorlds.Actors.Hands carried = CarriedOccupiedHands?.Invoke() ?? RustyWorlds.Actors.Hands.None;
        if (carried == RustyWorlds.Actors.Hands.None)
            return null;
        RustyWorlds.Actors.Hands needed = RequiredDrawHands(weaponId);
        return (carried & needed) != 0 ? Actions.WanderingActions.RightHandCarryingRefusal : null;
    }

    /// <summary>Returns a refusal reason when <see cref="ToggleWeaponReady"/> would draw into carried hands; stowing is always allowed (#13267).</summary>
    internal string? WouldRefuseToggleWeaponReady() =>
        WeaponReady ? null : WouldRefuseDrawRight();

    /// <summary>Toggles between ready and put-away weapon stances (<c>KeyV</c>, #11308, #13194, #13267).</summary>
    internal bool ToggleWeaponReady()
    {
        bool nextReady = !WeaponReady;
        if (!nextReady)
        {
            adsCommandOverride = false;
            isAimingDownSights = false;
            holdDigging = false;
            if (fighting.StowRight() || armory.IsReloading)
                armory.PauseReloadFromInterruption();
            heldView.SetAimingDownSights(false);
            SetNotice("Weapon put away");
            return true;
        }
        if (WouldRefuseDrawRight() is string refusal)
        {
            SetNotice(refusal);
            return false;
        }
        fighting.DrawRight();
        SetNotice($"Readied {fighting.Equipped.Name}");
        return true;
    }

    /// <summary>Draws a stowed right hand without toggling off when already drawn (used before buffered strike/melee presses, #13194, #13267).</summary>
    internal void DrawRightIfStowed()
    {
        if (WouldRefuseDrawRight() is not null)
            return;
        if (fighting.IsRightStowed)
            fighting.DrawRight();
    }

    /// <summary>Starts, pauses, or resumes staged reloading on the currently equipped firearm (<c>KeyQ</c> / D-pad Down, #12145, #13194).</summary>
    internal string ToggleReloadFromAction()
    {
        if (!WeaponCatalog.IsFirearm(fighting.Equipped.Id))
            return "not a firearm";
        if (fighting.IsRightStowed)
        {
            if (WouldRefuseDrawRight() is string refusal)
            {
                SetNotice(refusal);
                return refusal;
            }
            fighting.DrawRight();
        }
        (bool nowReloading, string message) = armory.ToggleReload(fighting.Equipped.Id);
        if (nowReloading)
        {
            adsCommandOverride = false;
            isAimingDownSights = false;
            heldView.SetAimingDownSights(false);
        }
        SetNotice(message);
        return message;
    }

    /// <summary>
    /// Delivers a close-quarters bayonet thrust, buttstock bash, or pistol whip with the equipped firearm
    /// (<c>KeyZ</c> / D-pad Right, #12145, #13194). Pauses any active reload without discarding saved progress.
    /// </summary>
    internal string BeginFirearmMelee()
    {
        string weaponId = fighting.ShownWeapon.Id;
        if (!WeaponCatalog.IsFirearm(weaponId))
            return WeaponCatalog.IsFirearm(fighting.Equipped.Id) ? "busy" : "not a firearm";
        if (fighting.Busy || IsHandBusy?.Invoke() == true || player.Vitals.IsDown)
            return "busy";
        (FirearmMeleeKind kind, WeaponDefinition profile) = FirearmSpecs.MeleeProfileFor(
            weaponId,
            armory.BayonetFixedFor(weaponId),
            armory.StockAttachedFor(weaponId));
        RustyWorlds.Actors.Hands carried = CarriedOccupiedHands?.Invoke() ?? RustyWorlds.Actors.Hands.None;
        RustyWorlds.Actors.Hands neededHands = WeaponCatalog.ActionHandsFor(profile.Id, armory.StockAttachedFor(weaponId));
        if ((carried & neededHands) != 0)
            return "busy";
        if (fighting.IsRightStowed)
        {
            if (WouldRefuseDrawRight() is not null)
                return "busy";
            fighting.DrawRight();
        }
        if (!fighting.CanActRight(neededHands))
            return "busy";
        armory.PauseReload();

        Vector3 meleeAim = player.ResolveShotAim(player.AimForward);
        ActorId? holderTarget = null;
        float? holderReach = null;
        if (strike.TryFindHoldingActor(out ActorId holderId, out Vector3 towardHolder, out float holderDist))
        {
            meleeAim = towardHolder;
            holderTarget = holderId;
            holderReach = holderDist + HoldingTargetReachSlackMetres;
        }
        if (!fighting.BeginSwing(profile, meleeAim, useStrikes: true, targetActor: holderTarget, reachOverride: holderReach))
            return "busy";

        activeMeleeOverride = profile;
        activeSwing = new ActiveSwingIntent(
            Weapon: profile,
            StrikesOwned: fighting.StrikesOwnsActiveSwing,
            BallisticShot: false,
            DigIntent: false);
        struckThisSwing.Clear();
        cueEmittedThisSwing = false;
        dugThisSwing = false;
        digDirectionOverride = null;
        cues.Raise(Cue.Swing);
        SetNotice(profile.Name);
        return profile.Name;
    }

    /// <summary>Toggles bayonet (on military longarms/blunderbuss) or shoulder stock (on 1848 Dragoon) via <c>KeyY</c> / R3 (#12145).</summary>
    internal string ToggleFirearmAttachmentFromAction()
    {
        if (!WeaponCatalog.IsFirearm(fighting.Equipped.Id))
            return "not a firearm";
        if (WeaponCatalog.BayonetMountFor(fighting.Equipped.Id) != BayonetMountKind.None)
            return SetBayonetFromCommand("toggle");
        if (WeaponCatalog.SupportsDetachableStock(fighting.Equipped.Id))
            return SetShoulderStockFromCommand("toggle");
        string msg = $"{fighting.Equipped.Name} has no bayonet or stock mount";
        SetNotice(msg);
        return msg;
    }

    /// <summary>Persists <see cref="Armory"/> immediately under <see cref="SaveManifest.FirearmArmory"/> (#12145).</summary>
    internal bool SaveArmoryNow()
    {
        if (armorySaveSlot is null) return false;
        bool ok = armorySaveSlot.Save(armory.Save());
        if (ok) armory.ClearDirty();
        return ok;
    }

    /// <summary>Restores <see cref="Armory"/> from <see cref="SaveManifest.FirearmArmory"/> (for save/load tests, #12145).</summary>
    internal void RestoreArmoryNow()
    {
        if (armorySaveSlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: FirearmArmorySnapshot saved })
        {
            armory.Restore(saved);
            SyncAttachmentsForActiveWeapon();
        }
    }

    /// <summary>Persists active combat &amp; blast state under <see cref="SaveManifest.CombatFighting"/> (#13157, #13182).</summary>
    internal bool SaveFightingNow()
    {
        if (fightingSaveSlot is null) return false;
        return fightingSaveSlot.Save(fighting.SaveSnapshot());
    }

    /// <summary>
    /// Restores active combat &amp; blast state from <see cref="SaveManifest.CombatFighting"/> in the documented
    /// <c>v0.1.107-dev</c>/<c>v0.1.110-dev</c> order: ledger -&gt; roster -&gt; Doing/Guard -&gt; Strikes -&gt; HeldHands (#13157, #13182, #13194).
    /// Call after ledger, roster, barriers, inventory, and blast sink are live.
    /// </summary>
    internal FightingRestoreReceipt RestoreFightingNow(bool playerKeysReleased = true, Func<string, bool>? hasItem = null)
    {
        if (fightingSaveSlot?.Restore() is not { Outcome: SaveRestoreOutcome.Restored, State: FightingSaveSnapshot saved })
            return FightingRestoreReceipt.None;

        Func<string, bool>? effectiveHasItem = hasItem
            ?? (player.ActiveDebugRoom?.Spec.Id == DebugRoomCatalog.CombatLabId ? null : HasCarriedItem);
        FightingRestoreReceipt receipt = fighting.RestoreSnapshot(saved, playerKeysReleased, effectiveHasItem);
        struckThisSwing.Clear();
        if (fighting.Busy && !fighting.IsThrowing)
        {
            WeaponDefinition restoredWeapon = fighting.ActiveSwingWeapon;
            activeMeleeOverride = FirearmSpecs.FindMeleeProfile(restoredWeapon.Id);
            bool restoredFirearm = activeMeleeOverride is null && WeaponCatalog.IsFirearm(restoredWeapon.Id);
            bool restoredPickaxe = string.Equals(restoredWeapon.Id, WeaponCatalog.PickaxeId, StringComparison.OrdinalIgnoreCase);
            activeSwing = new ActiveSwingIntent(
                Weapon: restoredWeapon,
                StrikesOwned: fighting.StrikesOwnsActiveSwing,
                BallisticShot: restoredFirearm && Ballistics is not null,
                DigIntent: restoredPickaxe && !fighting.HitAnyThisSwing);
            dugThisSwing = fighting.HitAnyThisSwing;
        }
        else
        {
            activeMeleeOverride = null;
            activeSwing = null;
            dugThisSwing = false;
        }
        digDirectionOverride = null;
        if (receipt.DroppedHeld.Count > 0 && armory.ReloadingWeaponId is string relId
            && receipt.DroppedHeld.Any(d => string.Equals(d, relId, StringComparison.OrdinalIgnoreCase)))
        {
            armory.PauseReloadFromInterruption();
        }
        heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
        SyncAttachmentsForActiveWeapon();
        if (playerKeysReleased)
        {
            aimHeld = false;
            isAimingDownSights = false;
            heldView.SetAimingDownSights(false);
        }
        return receipt;
    }

    /// <summary>Sets whether the secondary aim control is currently held (Aim Down Sights on firearms).</summary>
    internal void SetAimHeld(bool held) => aimHeld = held;

    /// <summary>Enables or disables continuous pickaxe digging while primary is held (<c>PlayerKey.While</c>).</summary>
    internal void SetHoldDig(bool held) => holdDigging = held && HasPickaxeInHand;

    /// <summary>Immediately equips a weapon in hand without a draw transition (spawn, room setup, or arena setup, #13194).</summary>
    internal bool EquipWeaponImmediate(string weaponId)
    {
        WeaponDefinition? picked = WeaponCatalog.Find(weaponId);
        if (picked is null)
            return false;
        if (armory.IsReloading)
            armory.PauseReload();
        if (!fighting.Busy)
        {
            activeMeleeOverride = null;
            activeSwing = null;
        }
        fighting.EquipRightImmediate(picked.Id);
        armory.Handling.EquipImmediate(picked.Id);
        heldView.OnWeaponChanged(picked.Id);
        SyncAttachmentsForActiveWeapon();
        return true;
    }

    /// <summary>Selects a Combat Lab weapon slot (<c>0..3</c>) through <see cref="HeldHands"/> (waits through active contact, swaps while lowered, #13194).</summary>
    internal bool SelectCombatLabWeapon(int index)
    {
        if (player.ActiveDebugRoom?.Spec.Id != DebugRoomCatalog.CombatLabId)
            return false;
        if (index < 0 || index >= WeaponCatalog.All.Count)
            return false;
        WeaponDefinition picked = WeaponCatalog.All[index];
        if (!fighting.SelectRight(picked.Id, out bool interruptedWork))
            return false;
        if (interruptedWork || (armory.IsReloading && !string.Equals(armory.ReloadingWeaponId, picked.Id, StringComparison.OrdinalIgnoreCase)))
            armory.PauseReloadFromInterruption();
        if (WouldRefuseDrawRight(picked.Id) is not null)
            fighting.StowRight();
        else if (fighting.IsRightStowed && !string.Equals(picked.Id, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase))
            fighting.DrawRight();
        heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
        SyncAttachmentsForActiveWeapon();
        SetNotice($"Equipped {picked.Name}");
        return true;
    }

    /// <summary>Starts a melee strike or firearm shot through the unified <c>strike</c> action.</summary>
    internal bool BeginStrike()
    {
        if (fighting.Busy || IsHandBusy?.Invoke() == true)
            return false;
        RustyWorlds.Actors.Hands carried = CarriedOccupiedHands?.Invoke() ?? RustyWorlds.Actors.Hands.None;
        if ((carried & RustyWorlds.Actors.Hands.Right) != 0 || WouldRefuseDrawRight() is not null)
            return false;
        if (fighting.IsRightStowed)
            fighting.DrawRight();
        string? shown = fighting.Hands.ShownOf(RustyWorlds.Actors.Hands.Right);
        RustyWorlds.Actors.Hands needs = WeaponCatalog.ActionHandsFor(WeaponCatalog.FromHeldRightId(shown), shown is not null && armory.StockAttachedFor(shown));
        if ((carried & needs) != 0)
            return false;
        if (!fighting.CanActRight())
            return false;
        return TryBeginSwing(allowDig: true, digDirection: null);
    }

    /// <summary>Starts a pickaxe swing that digs at the strike window (button press, hold repeat, or <c>dig</c> in words).</summary>
    internal bool BeginPickaxeDig(Vector3? directionOverride = null)
    {
        if (!HasPickaxeInHand || fighting.Busy || IsHandBusy?.Invoke() == true)
            return false;
        if (WouldRefuseDrawRight(WeaponCatalog.PickaxeId) is not null)
            return false;
        if (fighting.IsRightStowed)
            fighting.DrawRight();
        if (!fighting.CanActRight())
            return false;
        if (!string.Equals(fighting.ShownWeapon.Id, WeaponCatalog.PickaxeId, StringComparison.OrdinalIgnoreCase))
            return false;
        return TryBeginSwing(allowDig: true, digDirection: directionOverride);
    }

    internal WanderingFighting Swing => fighting;
    internal WanderingFighting Fighting => fighting;
    internal FirstPersonHeldView HeldView => heldView;
    internal int TotalHits => totalHits;
    internal int TotalKills => totalKills;

    internal IEnumerable<AppearanceFact> AppearanceFacts(bool showFirstPerson) =>
        heldView.Facts(fighting, visible: showFirstPerson);

    internal void AfterAppearanceSnapshot(bool drawn) => heldView.AfterAppearanceSnapshot(drawn);

    internal void MarkViewUnpublished() => heldView.MarkUnpublished();

    /// <summary>Synchronizes the active melee weapon and first-person held mesh with the Main Hand equipment slot (#11804, #13194).</summary>
    internal void SyncEquippedWeapon(string? weaponId)
    {
        string targetId = string.IsNullOrWhiteSpace(weaponId) ? WeaponCatalog.FistsId : weaponId;
        equippedMainHandWeaponId = targetId;
        ApplyWeapon(targetId, immediate: !hasStepped);
    }

    /// <summary>Shows or hides the equipped off-hand utility item (lantern, pitch torch) in first-person view through <see cref="HeldHands"/> (#13194).</summary>
    internal void SyncOffHandItem(string? itemId)
    {
        equippedOffHandItemId = WeaponCatalog.NormalizeOffHandId(itemId);
        if (!hasStepped)
        {
            fighting.EquipOffHandImmediate(equippedOffHandItemId);
            return;
        }
        if (fighting.SelectOffHand(equippedOffHandItemId))
            armory.PauseReloadFromInterruption();
    }

    /// <summary>Applies the Engine's Camera Motion option [0..1] to first-person viewmodel sway (#12646).</summary>
    internal void SetCameraMotion(float scale) => heldView.CameraMotionScale = scale;

    private void ApplyWeapon(string targetId, bool immediate = false)
    {
        if (immediate)
        {
            EquipWeaponImmediate(targetId);
            return;
        }

        if (string.Equals(fighting.Equipped.Id, targetId, StringComparison.OrdinalIgnoreCase) && !fighting.IsRightStowed)
            return;

        if (fighting.SelectRight(targetId, out bool interruptedWork))
        {
            if (interruptedWork || (armory.IsReloading && !string.Equals(armory.ReloadingWeaponId, targetId, StringComparison.OrdinalIgnoreCase)))
                armory.PauseReloadFromInterruption();
            if (WouldRefuseDrawRight(targetId) is not null)
                fighting.StowRight();
            else if (!string.Equals(targetId, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase) && fighting.IsRightStowed)
                fighting.DrawRight();
            heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
            SyncAttachmentsForActiveWeapon();
        }
    }

    /// <summary>HUD status line published on the product projection.</summary>
    internal string HudSummary
    {
        get
        {
            DebugRoomSession? room = player.ActiveDebugRoom;
            bool inCombatLab = room?.Spec.Id == DebugRoomCatalog.CombatLabId;
            bool isFirearm = WeaponCatalog.IsFirearm(fighting.Equipped.Id) && WeaponReady;
            if (!inCombatLab && !isFirearm && !fighting.Busy && !fighting.IsGuarding && noticeLeft <= 0f)
                return string.Empty;

            string strikeLabel = player.ActionLabel(Modules.Actions.WanderingControls.Primary);
            string weaponPart = string.IsNullOrEmpty(strikeLabel)
                ? fighting.Equipped.Name
                : $"{fighting.Equipped.Name} [1-4/{strikeLabel}]";
            if (isFirearm)
            {
                string reloadLabel = ResolveActionLabel(Modules.Actions.WanderingControls.ReloadFirearm);
                string armoryText = armory.HudStatusFor(fighting.Equipped.Id, reloadLabel);
                if (armoryText.Length > 0)
                    weaponPart = $"{fighting.Equipped.Name} · {armoryText}";
            }
            else if (fighting.IsGuarding)
            {
                weaponPart = $"{fighting.Equipped.Name} · Guarding";
            }
            string? prompt = null;
            if (room is not null && room.Blueprint.Buttons.Count > 0)
            {
                DebugRoomButton? focused = room.FocusedButton(player.WorldFeetPosition, player.WorldEyePosition, player.AimForward);
                if (focused is DebugRoomButton btn)
                    prompt = FormatPrompt(btn, room);
            }

            if (inCombatLab && room is not null)
            {
                bool passive = creatures.IsSpacePassive(room.CreatureSpace);
                int alive = creatures.CountInSpace(room.CreatureSpace);
                string aiText = passive ? "AI: PASSIVE (ignore)" : "AI: HOSTILE";
                string tail = prompt is not null
                    ? $" · {prompt}"
                    : noticeLeft > 0f && notice.Length > 0
                        ? $" · {notice}"
                        : string.Empty;
                return string.Create(CultureInfo.InvariantCulture,
                    $"{weaponPart} · {aiText} · targets {alive}{tail}");
            }

            return noticeLeft > 0f && notice.Length > 0
                ? $"{weaponPart} · {notice}"
                : weaponPart;
        }
    }

    public void Start()
    {
        heldView.Start();
        if (armorySaveSlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: FirearmArmorySnapshot saved })
            armory.Restore(saved);
        fighting.EquipRightImmediate(fighting.Equipped.Id);
        fighting.EquipOffHandImmediate(equippedOffHandItemId);
        heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
        SyncAttachmentsForActiveWeapon();
    }

    public void Update(ProductStep step)
    {
        hasStepped = true;
        float dt = (float)Math.Min(step.ElapsedSeconds, 0.1d);
        if (noticeLeft > 0f)
            noticeLeft = MathF.Max(0f, noticeLeft - dt);

        DebugRoomSession? room = player.ActiveDebugRoom;
        room?.StepButtons(dt);

        // When CombatModule runs standalone without PlayerActionModule (e.g. headless creature arenas),
        // honor the player's latest input frame directly; in live play PlayerActionModule routes through WanderingActions.
        if (OnStepped is null)
        {
            aimHeld = player.SecondaryHeld;
            if (player.ReadyWeaponToggleRequested)
                ToggleWeaponReady();
            if (player.AttackRequested)
                BeginStrike();
        }

        // Right-click hold aims down sights on 19th-century firearms, and raises shared Rusty Worlds Guard on melee weapons/fists (#12727, #13109).
        bool requestedFirearm = WeaponCatalog.IsFirearm(fighting.Equipped.Id);
        bool wantsAds = requestedFirearm && (aimHeld || adsCommandOverride) && !armory.IsReloading;
        bool wantsGuard = !requestedFirearm && aimHeld && !player.Vitals.IsDown && IsHandBusy?.Invoke() != true;
        if ((wantsAds || wantsGuard) && fighting.IsRightStowed && WouldRefuseDrawRight() is null)
            fighting.DrawRight();
        isAimingDownSights = wantsAds && WeaponReady && WeaponCatalog.IsFirearm(fighting.ShownWeapon.Id);
        heldView.SetAimingDownSights(wantsAds && WeaponReady);

        // Pickaxe digging repeats swing-by-swing while primary is held (PlayerKey.While, #12724/#12727).
        if (holdDigging && !HasPickaxeInHand)
            holdDigging = false;
        if (holdDigging && !fighting.Busy && fighting.CanActRight() && IsHandBusy?.Invoke() != true)
            BeginPickaxeDig(null);

        // Advance shared Rusty Worlds HeldHands (strictly BEFORE Guard & Strikes), Doing, Guard, Pressure, and Strikes (#13109, #13194).
        // Live melee runs through Strikes.Begin/Step (#13109 R13109-1); firearms with Ballistics attached resolve hits
        // through physical musket-ball / pellet flight (#12145); headless/unbound harnesses fall back to strike.Swing.
        Vector3 liveAim = player.ResolveShotAim(player.AimForward);
        bool shownFirearmBeforeStep = WeaponCatalog.IsFirearm(fighting.ShownWeapon.Id);
        FightingStepOutcome stepOutcome = fighting.Step(
            dt,
            wantsGuard: wantsGuard && WeaponReady,
            guardForbidden: requestedFirearm || shownFirearmBeforeStep || IsHandBusy?.Invoke() == true,
            equippedGuardBonus: player.EquippedGuardBonus,
            aim: liveAim,
            playerDown: player.Vitals.IsDown);

        if (stepOutcome.Held.Right.Swapped)
        {
            heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
            SyncAttachmentsForActiveWeapon();
        }

        // Advance resumable staged firearm reload strictly from HeldHands WorkAvailable (single spend, zero leak on interruption, #12145, #13194).
        string shownId = fighting.ShownWeapon.Id;
        bool isFirearmShown = WeaponCatalog.IsFirearm(shownId);
        if (armory.StepWithHeld(dt, stepOutcome.Held.Right))
        {
            string loadedLabel = FirearmSpecs.TryGet(shownId, out FirearmSpec doneSpec)
                ? doneSpec.Label
                : fighting.ShownWeapon.Name;
            SetNotice($"Reloaded {loadedLabel}");
            cues.Raise(Cue.Pickup);
        }

        if (isFirearmShown && WeaponReady)
        {
            if (armory.CurrentReload is FirearmReloadWork activeReload
                && string.Equals(activeReload.WeaponId, shownId, StringComparison.OrdinalIgnoreCase)
                && FirearmSpecs.TryGet(shownId, out FirearmSpec relSpec))
            {
                (string mechClip, float mechNorm) = activeReload.MechanicalClipFor(relSpec.ReloadFamily);
                heldView.SyncArmoryReload(
                    reloading: true,
                    progressNormalized: activeReload.Progress,
                    mechanicalClip: mechClip,
                    mechanicalNormalized: mechNorm,
                    emptySpentHammer: false,
                    swinging: fighting.Busy);
            }
            else
            {
                heldView.SyncArmoryReload(
                    reloading: false,
                    progressNormalized: 0f,
                    mechanicalClip: null,
                    mechanicalNormalized: 0f,
                    emptySpentHammer: armory.LoadedFor(shownId) <= 0,
                    swinging: fighting.Busy);
            }
        }
        else if (armory.IsReloading && (!WeaponCatalog.IsFirearm(fighting.Equipped.Id) || !WeaponReady))
        {
            armory.PauseReload();
        }

        isAimingDownSights = wantsAds && WeaponReady && isFirearmShown;
        heldView.SetAimingDownSights(wantsAds && WeaponReady);

        if (stepOutcome.GuardBroke)
        {
            cues.Raise(Cue.Refused);
            SetNotice("Guard broken!");
        }

        if (!player.Vitals.IsDown && stepOutcome.PlayerShove.LengthSquared() > 1e-10f)
        {
            player.ApplyShove(stepOutcome.PlayerShove);
        }

        if (!player.Vitals.IsDown && stepOutcome.PlayerPush.LengthSquared() > 1e-6f)
        {
            player.ApplyCombatKnockback(new Vector3(stepOutcome.PlayerPush.X, 0f, stepOutcome.PlayerPush.Z));
        }

        if (stepOutcome.ActiveWindow)
        {
            WeaponDefinition swingWeapon = activeSwing?.Weapon
                ?? activeMeleeOverride
                ?? stepOutcome.ActiveWindowWeapon
                ?? fighting.ActiveSwingWeapon;
            bool strikesOwned = activeSwing?.StrikesOwned ?? stepOutcome.ActiveWindowStrikesOwned;
            bool ballisticShot = activeSwing?.BallisticShot
                ?? (activeMeleeOverride is null && WeaponCatalog.IsFirearm(swingWeapon.Id) && Ballistics is not null);
            bool resolveInstantStrike = !strikesOwned && !ballisticShot;

            if (resolveInstantStrike)
            {
                StrikeResult hitResult = strike.Swing(swingWeapon, struckThisSwing, IsWallBlocked);
                Struck(hitResult);
            }

            // R12727-5: once a pickaxe swing strikes a creature or breakable, suppress terrain excavation for the rest of this swing's active window.
            // R13194-2: resolve excavation strictly from the swing's snapshotted dig intent rather than live Equipped.
            bool digIntent = activeSwing?.DigIntent
                ?? (!fighting.IsThrowing && string.Equals(swingWeapon.Id, WeaponCatalog.PickaxeId, StringComparison.OrdinalIgnoreCase));
            if (fighting.HitAnyThisSwing || fighting.IsThrowing)
            {
                dugThisSwing = true;
                cueEmittedThisSwing = true;
            }
            else if (digIntent && !dugThisSwing)
            {
                dugThisSwing = true;
                TerrainWorldEditResult digResult = player.DigAimed(digDirectionOverride);
                digDirectionOverride = null;
                if (digResult is TerrainWorldEditApplied)
                {
                    cues.Raise(Cue.Break);
                    EmitSwingBlowCue(BlowOutcome.HitLoose, swingWeapon, -Vector3.UnitZ, 0.95f);
                }
                else if (digResult is TerrainWorldEditRejected { Rejection.Reason: TerrainEditRejectionReason.Unyielding or TerrainEditRejectionReason.TooHard })
                {
                    EmitSwingBlowCue(BlowOutcome.HitSolid, swingWeapon, -Vector3.UnitZ, 1.15f);
                }
            }

            if (!cueEmittedThisSwing && !ballisticShot && !fighting.IsThrowing && !WeaponCatalog.IsFirearm(swingWeapon.Id))
            {
                if (HitsSolidAhead(swingWeapon.ReachMetres))
                    EmitSwingBlowCue(BlowOutcome.HitSolid, swingWeapon, -Vector3.UnitZ, 1.0f);
                else
                    EmitSwingBlowCue(BlowOutcome.SwingAir, swingWeapon, new Vector3(-1f, -0.15f, -0.4f), 0.85f);
            }
        }

        if (!fighting.Busy)
        {
            if (struckThisSwing.Count > 0)
                struckThisSwing.Clear();
            activeSwing = null;
            activeMeleeOverride = null;
            cueEmittedThisSwing = false;
            dugThisSwing = false;
            digDirectionOverride = null;
        }

        sinceArmorySave += dt;
        if (armory.IsDirty && sinceArmorySave >= 3.0d)
        {
            sinceArmorySave = 0d;
            SaveArmoryNow();
        }

        // Advance buffered early presses (such as an early strike or mid-draw strike) after swing & hand cadence updates.
        OnStepped?.Invoke(dt);
        if (holdDigging && !fighting.Busy && fighting.CanActRight() && HasPickaxeInHand && IsHandBusy?.Invoke() != true)
            BeginPickaxeDig(null);

        float horizSpeed = new Vector2(player.Velocity.X, player.Velocity.Z).Length();
        heldView.Step(dt, horizSpeed, player.Grounded, fighting.Busy);
        (float aiming, float aimedFov) = heldView.AimView;
        player.AimView(aiming, aimedFov);
    }

    /// <summary>
    /// A blow at whoever is nearest, at once and whichever way the player looks (a live-debug command): but for the time it
    /// takes and the aim, the same blow as any.
    /// </summary>
    internal string StrikeNearest()
    {
        if (WeaponCatalog.IsFirearm(fighting.ShownWeapon.Id))
        {
            PowderSmoke?.FirePlayerWeapon(fighting.ShownWeapon.Id, isAimingDownSights);
            NotifyFirearmDischarged(fighting.ShownWeapon.Id);
            EmitFirearmBlowCue(fighting.ShownWeapon);
        }
        StrikeResult result = strike.Swing(fighting.ShownWeapon, new HashSet<object>(ReferenceEqualityComparer.Instance), IsWallBlocked, aimed: false);
        Struck(result);
        return result.Summary.Length > 0 ? result.Summary : "nobody in reach";
    }

    /// <summary>Records an actor hit or kill landed by a physical ballistic projectile (#12145).</summary>
    internal void RecordBallisticStrike(StrikeResult result)
    {
        if (result.Hits > 0)
        {
            totalHits += result.Hits;
            totalKills += result.Kills;
            if (result.Summary.Length > 0)
            {
                lastOutcome = creatures.LastStrike = result.Summary;
                SetNotice(result.Summary);
            }
        }
        else if (result.Missed > 0 && result.Summary.Length > 0)
        {
            lastOutcome = creatures.LastStrike = result.Summary;
            SetNotice(result.Summary);
        }
    }

    /// <summary>The player sees and feels what their blow came to.</summary>
    private void Struck(StrikeResult result)
    {
        if (result.Hits > 0)
        {
            totalHits += result.Hits;
            totalKills += result.Kills;
            fighting.Landed();
            WeaponDefinition swingWeapon = activeSwing?.Weapon ?? activeMeleeOverride ?? fighting.ActiveSwingWeapon;
            if (!WeaponCatalog.IsFirearm(swingWeapon.Id) || activeMeleeOverride is not null)
            {
                float weight = swingWeapon.KnockbackMetres >= WanderingFighting.HeavyPushThresholdMetres ? 1.25f : 0.95f;
                EmitSwingBlowCue(BlowOutcome.HitFlesh, swingWeapon, new Vector3(-0.7f, -0.1f, -0.7f), weight, killing: result.Kills > 0);
            }
        }
        else if (result.Missed == 0 || fighting.HitAnyThisSwing)
        {
            return;
        }

        lastOutcome = creatures.LastStrike = result.Summary;
        SetNotice(result.Summary);
    }

    public void Restart()
    {
        fighting.Reset(clearTrackedActors: true);
        activeSwing = null;
        activeMeleeOverride = null;
        armory.PauseReload();
        struckThisSwing.Clear();
        cueEmittedThisSwing = false;
        aimHeld = false;
        adsCommandOverride = false;
        isAimingDownSights = false;
        holdDigging = false;
        dugThisSwing = false;
        digDirectionOverride = null;
        lastOutcome = "ready";
        notice = string.Empty;
        noticeLeft = 0f;
        fighting.EquipRightImmediate(equippedMainHandWeaponId);
        fighting.EquipOffHandImmediate(equippedOffHandItemId);
        heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
        SyncAttachmentsForActiveWeapon();
        heldView.MarkUnpublished();
    }

    public void Dispose()
    {
        SaveArmoryNow();
        OnStepped = null;
        heldView.Dispose();
    }

    /// <summary>Called when the player presses E near a debug-room console button; returns true if a button was pressed.</summary>
    internal bool TryPressFocusedButton()
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room || room.Blueprint.Buttons.Count == 0)
            return false;
        if (room.PressFocusedButton(player.WorldFeetPosition, player.WorldEyePosition, player.AimForward) is not DebugRoomButton btn)
            return false;
        ExecuteButtonAction(room, btn);
        return true;
    }

    /// <summary>Executes a debug-room button action by id (for live debug scripts and tests).</summary>
    internal string PressButtonFromCommand(string idOrUse)
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room)
            return "not in a debug room";
        DebugRoomButton? btn = string.Equals(idOrUse, "use", StringComparison.OrdinalIgnoreCase)
            ? room.PressFocusedButton(player.WorldFeetPosition, player.WorldEyePosition, player.AimForward)
            : room.PressButtonById(idOrUse);
        if (btn is not DebugRoomButton pressed)
            return $"no button '{idOrUse}'";
        return ExecuteButtonAction(room, pressed);
    }

    /// <summary>Applies room-level passive/wander defaults when entering a debug room, and restores equipped Main Hand gear on exit (#11804 R11804-3).</summary>
    internal void OnDebugRoomEntered(DebugRoomSession? room)
    {
        fighting.Reset();
        activeSwing = null;
        activeMeleeOverride = null;
        struckThisSwing.Clear();
        dugThisSwing = false;
        digDirectionOverride = null;
        heldView.MarkUnpublished();

        if (room is null)
        {
            EquipRestoredMainHandRespectingCarry(equippedMainHandWeaponId);
            fighting.EquipOffHandImmediate(equippedOffHandItemId);
            return;
        }

        if (room.Blueprint.WanderArea is DebugRoomWanderArea wander)
        {
            creatures.SetSpacePassive(room.CreatureSpace, wander.PassiveByDefault, wander.Min, wander.Max);
        }

        if (room.Spec.Id == DebugRoomCatalog.CombatLabId)
        {
            EquipWeaponImmediate(WeaponCatalog.BladeId);
            string useLabel = ResolveActionLabel(Modules.Actions.WanderingControls.Use);
            string strikeLabel = ResolveActionLabel(Modules.Actions.WanderingControls.Primary);
            SetNotice($"Combat Arena ready · targets PASSIVE ({useLabel} on buttons, {strikeLabel} to swing, 1-4 weapons)");
        }
        else
        {
            EquipRestoredMainHandRespectingCarry(equippedMainHandWeaponId);
            fighting.EquipOffHandImmediate(equippedOffHandItemId);
        }
    }

    private void EquipRestoredMainHandRespectingCarry(string weaponId)
    {
        bool blockedByCarry = WouldRefuseDrawRight(weaponId) is not null;
        if (blockedByCarry
            && fighting.IsRightStowed
            && string.Equals(fighting.Equipped.Id, weaponId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        EquipWeaponImmediate(weaponId);
        if (blockedByCarry)
            fighting.StowRight();
    }

    internal string SelectWeaponFromCommand(string idOrNext)
    {
        if (string.Equals(idOrNext, "next", StringComparison.OrdinalIgnoreCase))
        {
            WeaponDefinition next = fighting.CycleWeapon();
            if (armory.IsReloading && !string.Equals(armory.ReloadingWeaponId, next.Id, StringComparison.OrdinalIgnoreCase))
                armory.PauseReloadFromInterruption();
            if (WouldRefuseDrawRight(next.Id) is not null)
                fighting.StowRight();
            else if (fighting.IsRightStowed && !string.Equals(next.Id, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase))
                fighting.DrawRight();
            heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
            SyncAttachmentsForActiveWeapon();
            SetNotice($"Equipped {next.Name}");
            return Readout();
        }
        if (!fighting.SelectRight(idOrNext, out bool interruptedWork))
            return $"unknown weapon '{idOrNext}'; available: {string.Join(", ", WeaponCatalog.All.Select(w => w.Id))}";
        if (interruptedWork || (armory.IsReloading && !string.Equals(armory.ReloadingWeaponId, fighting.Equipped.Id, StringComparison.OrdinalIgnoreCase)))
            armory.PauseReloadFromInterruption();
        if (WouldRefuseDrawRight(fighting.Equipped.Id) is not null)
            fighting.StowRight();
        else if (fighting.IsRightStowed && !string.Equals(fighting.Equipped.Id, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase))
            fighting.DrawRight();
        heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
        SyncAttachmentsForActiveWeapon();
        SetNotice($"Equipped {fighting.Equipped.Name}");
        return Readout();
    }

    internal string SwingFromCommand()
    {
        if (!TryBeginSwing(allowDig: true, digDirection: null))
            return $"busy: {Readout()}";
        return Readout();
    }

    internal string PlayWeaponClipFromCommand(string clipName, float sampleTimeSeconds)
    {
        if (!WeaponCatalog.IsFirearm(fighting.Equipped.Id))
            return $"not a rigged firearm ({fighting.Equipped.Id})";
        float? sample = sampleTimeSeconds >= 0f ? sampleTimeSeconds : null;
        bool loop = string.Equals(clipName, "idle", StringComparison.OrdinalIgnoreCase);
        heldView.PlayWeaponClip(clipName, sample, loop, fromCommand: true);
        return $"clip={clipName} sample={(sample.HasValue ? sample.Value.ToString("F2", CultureInfo.InvariantCulture) : "play")} {Readout()}";
    }

    internal string ReloadFromCommand() => $"{ToggleReloadFromAction()} | {armory.ReadoutFor(fighting.Equipped.Id)}";

    internal string ArmoryFromCommand() => armory.ReadoutFor(fighting.Equipped.Id);

    internal string RestockFromCommand()
    {
        armory.RestockAll();
        SetNotice("Restocked all firearms and powder reserves");
        return $"restocked | {armory.ReadoutFor(fighting.Equipped.Id)}";
    }

    internal string GunMeleeFromCommand() => $"{BeginFirearmMelee()} | {Readout()}";

    internal string BallisticsFromCommand() => Ballistics?.Readout() ?? "ballistics=unavailable";

    internal string SetBayonetFromCommand(string mode)
    {
        BayonetMountKind mount = WeaponCatalog.BayonetMountFor(fighting.Equipped.Id);
        if (mount == BayonetMountKind.None)
            return $"no bayonet mount on {fighting.Equipped.Id} (civilian/carbine arm)";
        bool next = (mode ?? "toggle").Trim().ToLowerInvariant() switch
        {
            "on" or "fix" or "true" or "1" => true,
            "off" or "unfix" or "false" or "0" => false,
            _ => !armory.BayonetFixedFor(fighting.Equipped.Id),
        };
        armory.SetBayonetFixed(fighting.Equipped.Id, next);
        heldView.SetBayonetFixed(next);
        SetNotice(next ? $"Bayonet fixed on {fighting.Equipped.Name}" : $"Bayonet unfixed");
        return $"bayonet={(next ? "fixed" : "unfixed")} mount={mount} {Readout()}";
    }

    internal string SetShoulderStockFromCommand(string mode)
    {
        if (!WeaponCatalog.SupportsDetachableStock(fighting.Equipped.Id))
            return $"no shoulder stock mount on {fighting.Equipped.Id}";
        bool next = (mode ?? "toggle").Trim().ToLowerInvariant() switch
        {
            "on" or "attach" or "true" or "1" => true,
            "off" or "detach" or "false" or "0" => false,
            _ => !armory.StockAttachedFor(fighting.Equipped.Id),
        };
        armory.SetStockAttached(fighting.Equipped.Id, next);
        heldView.SetShoulderStockAttached(next);
        SetNotice(next ? "Shoulder stock attached" : "Shoulder stock detached");
        return $"stock={(next ? "attached" : "detached")} {Readout()}";
    }

    internal string SetReadyFromCommand(string mode)
    {
        bool next = (mode ?? "toggle").Trim().ToLowerInvariant() switch
        {
            "on" or "ready" or "draw" or "true" or "1" => true,
            "off" or "stow" or "holster" or "away" or "false" or "0" => false,
            _ => !WeaponReady,
        };
        if (!next)
        {
            adsCommandOverride = false;
            isAimingDownSights = false;
            if (fighting.StowRight() || armory.IsReloading)
                armory.PauseReloadFromInterruption();
            heldView.SetAimingDownSights(false);
        }
        else
        {
            if (WouldRefuseDrawRight() is string refusal)
            {
                SetNotice(refusal);
                return $"refused: {refusal} {Readout()}";
            }
            fighting.DrawRight();
        }
        SetNotice(next ? $"Readied {fighting.Equipped.Name}" : "Weapon put away");
        return $"ready={WeaponReady} {Readout()}";
    }

    internal string SetAdsFromCommand(string mode)
    {
        if (!WeaponCatalog.IsFirearm(fighting.Equipped.Id))
            return $"not a firearm ({fighting.Equipped.Id})";
        bool next = (mode ?? "toggle").Trim().ToLowerInvariant() switch
        {
            "on" or "aim" or "true" or "1" => true,
            "off" or "rest" or "hip" or "false" or "0" => false,
            _ => !adsCommandOverride,
        };
        adsCommandOverride = next;
        if (next && fighting.IsRightStowed && WouldRefuseDrawRight() is null)
            fighting.DrawRight();
        isAimingDownSights = next && WeaponReady && WeaponCatalog.IsFirearm(fighting.ShownWeapon.Id);
        heldView.SetAimingDownSights(next);
        return $"ads={isAimingDownSights} {Readout()}";
    }

    internal string SetAggroFromCommand(string mode)
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room)
            return "not in a debug room";
        bool currentlyPassive = creatures.IsSpacePassive(room.CreatureSpace);
        bool nextPassive = mode.ToLowerInvariant() switch
        {
            "passive" or "off" or "ignore" => true,
            "hostile" or "on" or "aggro" => false,
            "toggle" => !currentlyPassive,
            _ => currentlyPassive,
        };
        DebugRoomWanderArea? wander = room.Blueprint.WanderArea;
        creatures.SetSpacePassive(room.CreatureSpace, nextPassive, wander?.Min, wander?.Max);
        string msg = nextPassive ? "Enemies set to PASSIVE (ignore player)" : "Enemies set to HOSTILE (live AI)";
        SetNotice(msg);
        return $"{msg}; {Readout()}";
    }

    internal string SpawnInArenaFromCommand(string kindId, int count = 1)
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room)
            return "not in a debug room";
        int spawned = SpawnArenaCreature(room, kindId, count);
        string msg = spawned > 0
            ? $"Spawned {spawned} {kindId} in {room.Spec.Id}"
            : $"Could not spawn '{kindId}' (unknown hunter kind)";
        SetNotice(msg);
        return $"{msg}; {Readout()}";
    }

    internal string RespawnPackFromCommand()
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room)
            return "not in a debug room";
        int count = RespawnArenaPack(room);
        string msg = $"Respawned {count} arena targets";
        SetNotice(msg);
        return $"{msg}; {Readout()}";
    }

    internal string ClearArenaFromCommand()
    {
        if (player.ActiveDebugRoom is not DebugRoomSession room)
            return "not in a debug room";
        int removed = creatures.ClearSpace(room.CreatureSpace);
        player.Vitals.Restore(player.Vitals.MaximumHealth, player.Vitals.State.Defeats);
        string msg = $"Cleared {removed} targets & restored health";
        SetNotice(msg);
        return $"{msg}; {Readout()}";
    }

    internal string Readout()
    {
        DebugRoomSession? room = player.ActiveDebugRoom;
        string arena = room is null
            ? "arena=none"
            : string.Create(CultureInfo.InvariantCulture,
                $"arena={room.Spec.Id} passive={creatures.IsSpacePassive(room.CreatureSpace)} targets={creatures.CountInSpace(room.CreatureSpace)}");
        HeldSample right = fighting.SampleRight;
        return string.Create(CultureInfo.InvariantCulture,
            $"weapon={fighting.Equipped.Id} shown={fighting.ShownWeapon.Id} held={right.Phase} support={right.Support} phase={fighting.Phase} doing={fighting.PlayerDoing.Is} guard={fighting.GuardHeight:F2} swings={fighting.SwingCount} hits={totalHits} kills={totalKills} arms=[{heldView.StatusSummary}] {arena} last=[{lastOutcome}]");
    }

    private bool TryBeginSwing(bool allowDig, Vector3? digDirection = null)
    {
        if (player.Vitals.IsDown)
            return false;

        if (!fighting.CanActRight())
            return false;

        WeaponDefinition weapon = fighting.ShownWeapon;
        bool isFirearm = WeaponCatalog.IsFirearm(weapon.Id);
        bool digIntent = allowDig && !isFirearm && string.Equals(weapon.Id, WeaponCatalog.PickaxeId, StringComparison.OrdinalIgnoreCase);
        if (isFirearm)
        {
            if (!armory.CanFire(weapon.Id, out string? refusal))
            {
                if (!string.IsNullOrEmpty(refusal))
                {
                    lastOutcome = refusal;
                    SetNotice(refusal);
                }
                return false;
            }
        }

        Vector3 swingAim = player.ResolveShotAim(player.AimForward);
        ActorId? holderTarget = null;
        float? holderReach = null;
        if (!isFirearm && strike.TryFindHoldingActor(out ActorId holderId, out Vector3 towardHolder, out float holderDist))
        {
            swingAim = towardHolder;
            holderTarget = holderId;
            holderReach = holderDist + HoldingTargetReachSlackMetres;
        }
        if (!fighting.BeginSwing(overrideWeapon: weapon, aim: swingAim, useStrikes: !isFirearm, targetActor: holderTarget, reachOverride: holderReach))
            return false;
        bool ballisticShot = false;
        if (isFirearm)
        {
            FirearmShotReceipt receipt = armory.ConsumeShot(weapon.Id);
            string shotClip = receipt.UsedLeftBarrel ? "fire_left" : "fire";
            heldView.PlayWeaponClip(shotClip, loop: false);
            PowderSmoke?.FirePlayerWeapon(weapon.Id, isAimingDownSights);
            NotifyFirearmDischarged(weapon.Id);
            EmitFirearmBlowCue(weapon);
            if (Ballistics is not null && FirearmSpecs.TryGet(weapon.Id, out FirearmSpec firearmSpec))
            {
                Ballistics.QueuePlayerShot(firearmSpec, weapon, isAimingDownSights);
                ballisticShot = true;
            }
        }
        activeMeleeOverride = null;
        activeSwing = new ActiveSwingIntent(
            Weapon: weapon,
            StrikesOwned: fighting.StrikesOwnsActiveSwing,
            BallisticShot: ballisticShot,
            DigIntent: digIntent);
        struckThisSwing.Clear();
        cueEmittedThisSwing = isFirearm;
        dugThisSwing = false;
        digDirectionOverride = digIntent ? digDirection : null;
        cues.Raise(Cue.Swing);
        return true;
    }

    private ActionCalm ReadActionCalm() => ActionCalm.From(
        fighting.Hands,
        fighting.PlayerDoing,
        aiming: heldView.AimView.Amount,
        usingThing: IsHandBusy?.Invoke() == true || armory.IsReloading,
        crouched: player.Crouched);

    private void EmitFirearmBlowCue(WeaponDefinition weapon)
    {
        RustyWorlds.Actors.Hands hand = WeaponCatalog.ActionHandsFor(weapon.Id, armory.StockAttachedFor(weapon.Id));
        float weight = hand == RustyWorlds.Actors.Hands.Both ? 1.15f : 0.85f;
        player.TriggerBlowMotion(new BlowCue(BlowOutcome.Fired, hand, -Vector3.UnitZ, Weight: weight));
    }

    private void EmitSwingBlowCue(BlowOutcome outcome, WeaponDefinition weapon, Vector3 localDir, float weight, bool killing = false)
    {
        cueEmittedThisSwing = true;
        RustyWorlds.Actors.Hands hand = WeaponCatalog.ActionHandsFor(weapon.Id, armory.StockAttachedFor(weapon.Id));
        if (hand == RustyWorlds.Actors.Hands.None) hand = RustyWorlds.Actors.Hands.Right;
        player.TriggerBlowMotion(new BlowCue(outcome, hand, localDir, Weight: weight, Killing: killing));
    }

    private bool HitsSolidAhead(float reachMetres)
    {
        Vector3 dir = player.AimForward;
        if (dir.LengthSquared() <= 1e-6f || reachMetres <= 0.1f) return false;
        ReadOnlyMemory<SpatialEntityCollider> doors = ExtraWallColliders?.Invoke(player.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            player.Session,
            player.LocalEyePosition,
            Vector3.Normalize(dir),
            reachMetres,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            doors));
        return hit.Present;
    }

    private void NotifyFirearmDischarged(string weaponId)
    {
        if (OnFirearmDischarged is null) return;
        float grams = PowderWeaponSpecs.TryGet(weaponId, out PowderWeaponSpec spec) ? spec.PanGrams + spec.BarrelGrams : 8f;
        Vector3 world = player.WorldEyePosition;
        Vector3 local = player.InSeparateSpace ? world : frame.ToLocal(world);
        OnFirearmDischarged(local, world, grams, weaponId);
    }

    private void SyncAttachmentsForActiveWeapon()
    {
        string weaponId = fighting.ShownWeapon.Id;
        if (!WeaponCatalog.IsFirearm(weaponId))
            return;
        if (WeaponCatalog.BayonetMountFor(weaponId) != BayonetMountKind.None)
            heldView.SetBayonetFixed(armory.BayonetFixedFor(weaponId));
        if (WeaponCatalog.SupportsDetachableStock(weaponId))
            heldView.SetShoulderStockAttached(armory.StockAttachedFor(weaponId));
    }

    private string ExecuteButtonAction(DebugRoomSession room, DebugRoomButton btn)
    {
        cues.Raise(Cue.Pickup);
        switch (btn.Action)
        {
            case "respawn-pack":
            {
                int count = RespawnArenaPack(room);
                string msg = $"Respawned {count} wandering targets";
                SetNotice(msg);
                return msg;
            }
            case "toggle-aggro":
            {
                bool nextPassive = !creatures.IsSpacePassive(room.CreatureSpace);
                DebugRoomWanderArea? wander = room.Blueprint.WanderArea;
                creatures.SetSpacePassive(room.CreatureSpace, nextPassive, wander?.Min, wander?.Max);
                string msg = nextPassive ? "Enemies set to PASSIVE (ignore player)" : "Enemies set to HOSTILE (live AI)";
                SetNotice(msg);
                return msg;
            }
            case "cycle-weapon":
            {
                WeaponDefinition next = fighting.CycleWeapon();
                if (armory.IsReloading)
                    armory.PauseReloadFromInterruption();
                if (WouldRefuseDrawRight(next.Id) is not null)
                    fighting.StowRight();
                else if (fighting.IsRightStowed && !string.Equals(next.Id, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase))
                    fighting.DrawRight();
                heldView.OnWeaponChanged(fighting.ShownWeapon.Id);
                SyncAttachmentsForActiveWeapon();
                player.Vitals.Restore(player.Vitals.MaximumHealth, player.Vitals.State.Defeats);
                string msg = $"Equipped {next.Name} & refilled health";
                SetNotice(msg);
                return msg;
            }
            case "clear-all":
            {
                int removed = creatures.ClearSpace(room.CreatureSpace);
                player.Vitals.Restore(player.Vitals.MaximumHealth, player.Vitals.State.Defeats);
                string msg = $"Cleared {removed} targets & healed to full";
                SetNotice(msg);
                return msg;
            }
            default:
                if (btn.Action.StartsWith("spawn:", StringComparison.Ordinal))
                {
                    string kindId = btn.Action["spawn:".Length..];
                    int spawned = SpawnArenaCreature(room, kindId, 1);
                    string msg = spawned > 0 ? $"Spawned {kindId}" : $"Failed to spawn {kindId}";
                    SetNotice(msg);
                    return msg;
                }
                return $"unknown button action '{btn.Action}'";
        }
    }

    private int RespawnArenaPack(DebugRoomSession room)
    {
        creatures.ClearSpace(room.CreatureSpace);
        int total = 0;
        if (room.Blueprint.CreatureSpawns.Count > 0)
        {
            foreach (DebugRoomCreatureSpawn spawn in room.Blueprint.CreatureSpawns)
                total += creatures.SpawnInSpace(room.CreatureSpace, spawn.KindId, room.ToSession(spawn.Feet), spawn.Count, spawn.StartState);
        }
        else
        {
            foreach ((string kindId, Vector3 roomFeet) in DefaultArenaPack)
                total += creatures.SpawnInSpace(room.CreatureSpace, kindId, room.ToSession(roomFeet), 1, "idle");
        }
        return total;
    }

    private int SpawnArenaCreature(DebugRoomSession room, string kindId, int count)
    {
        DebugRoomWanderArea? wander = room.Blueprint.WanderArea;
        float x = wander is DebugRoomWanderArea w
            ? float.Lerp(w.Min.X + 2f, w.Max.X - 2f, ((spawnCursor * 37) % 100) / 100f)
            : 17f;
        float z = wander is DebugRoomWanderArea w2
            ? float.Lerp(w2.Min.Y + 3f, w2.Max.Y - 3f, ((spawnCursor * 53 + 29) % 100) / 100f)
            : 15f;
        spawnCursor++;
        Vector3 spot = room.ToSession(new Vector3(x, 2f, z));
        return creatures.SpawnInSpace(room.CreatureSpace, kindId, spot, count, "idle");
    }

    private string ResolveActionLabel(Rusty.Engine.Input.InputAction action)
    {
        string active = player.ActionLabel(action);
        if (!string.IsNullOrEmpty(active)) return active;
        string fallback = player.ActionLabel(action, !player.LastGameplayOnController);
        return !string.IsNullOrEmpty(fallback) ? fallback : "Unbound";
    }

    internal string FormatPrompt(DebugRoomButton btn, DebugRoomSession room)
    {
        string useLabel = ResolveActionLabel(Modules.Actions.WanderingControls.Use);
        if (btn.Action == "toggle-aggro")
        {
            bool passive = creatures.IsSpacePassive(room.CreatureSpace);
            return passive ? $"{useLabel} · Switch AI to HOSTILE" : $"{useLabel} · Switch AI to PASSIVE";
        }
        if (btn.Action == "cycle-weapon")
        {
            WeaponDefinition next = WeaponCatalog.NextAfter(fighting.Equipped);
            return $"{useLabel} · Equip {next.Name} & heal";
        }
        string actionText = btn.Prompt;
        if (actionText.StartsWith("Press E · ", StringComparison.Ordinal))
            actionText = actionText[10..];
        else if (actionText.StartsWith("E · ", StringComparison.Ordinal))
            actionText = actionText[4..];
        return $"{useLabel} · {actionText}";
    }

    private void SetNotice(string text)
    {
        notice = text;
        noticeLeft = NoticeDurationSeconds;
    }

    /// <summary>Extra dynamic wall colliders (such as shut swinging doors from <c>WorldBarriers</c>, #13108).</summary>
    internal Func<SpatialSession, ReadOnlyMemory<SpatialEntityCollider>>? ExtraWallColliders { get; set; }

    private bool IsWallBlocked(Vector3 fromWorld, Vector3 toWorld)
    {
        Vector3 a = player.InSeparateSpace ? fromWorld : frame.ToLocal(fromWorld);
        Vector3 b = player.InSeparateSpace ? toWorld : frame.ToLocal(toWorld);
        Vector3 delta = b - a;
        float dist = delta.Length();
        if (dist <= 0.35f) return false;
        ReadOnlyMemory<SpatialEntityCollider> doors = ExtraWallColliders?.Invoke(player.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            player.Session,
            a,
            delta / dist,
            dist - 0.15f,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            doors));
        return hit.Present;
    }
}
