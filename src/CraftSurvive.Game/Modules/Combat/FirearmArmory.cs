using System.Globalization;
using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Serializable per-firearm state captured in <see cref="FirearmArmorySnapshot"/>.</summary>
internal readonly record struct SavedFirearmState(
    int WeaponCode,
    int Loaded,
    int ChamberIndex,
    bool NextLeftBarrel,
    bool BayonetFixed,
    bool StockAttached,
    FirearmReloadWork? SavedReload);

/// <summary>Complete persisted snapshot of <see cref="FirearmArmory"/> (#12145).</summary>
internal sealed record FirearmArmorySnapshot(
    int ReserveFlintlockBall,
    int ReservePercussionBall,
    int ReserveRevolverBall,
    int ReserveScatterShot,
    int ActiveReloadWeaponCode,
    IReadOnlyList<SavedFirearmState> Firearms);

/// <summary>Outcome of firing one shot from <see cref="FirearmArmory"/>.</summary>
internal readonly record struct FirearmShotReceipt(
    bool Fired,
    bool UsedLeftBarrel,
    int RemainingLoaded,
    string? Refusal);

/// <summary>
/// Authoritative firearm ammunition, chamber/barrel indexing, bayonet/stock state, and resumable staged reload
/// state across all 18 Wandering firearms (#12145, adapted from worlds-chaos ChaosArmory).
/// <para>
/// Every firearm starts loaded at full capacity and retains its own paused reload work across weapon swaps,
/// stowing, melee strikes, and save/load round trips without double-spending powder or ball.
/// </para>
/// </summary>
internal sealed class FirearmArmory
{
    private sealed class GunState
    {
        internal int Loaded;
        internal int ChamberIndex;
        internal bool NextLeftBarrel;
        internal bool BayonetFixed;
        internal bool StockAttached;
        internal FirearmReloadWork? Reload;
    }

    private readonly Dictionary<string, GunState> guns = new(StringComparer.OrdinalIgnoreCase);
    private readonly int[] reserves = new int[4];

    private readonly FirearmHandling handling;
    private string? activeReloadWeaponId;
    private bool dirty;

    internal FirearmArmory(HeldHands? sharedHands = null)
    {
        handling = new FirearmHandling(sharedHands);
        ResetToDefaults();
    }

    internal FirearmHandling Handling => handling;

    internal string? ReloadingWeaponId => activeReloadWeaponId;

    internal bool IsReloading => activeReloadWeaponId is not null;

    internal FirearmReloadWork? CurrentReload =>
        activeReloadWeaponId is { } id && guns.TryGetValue(id, out GunState? state) ? state.Reload : null;

    internal bool IsDirty => dirty;

    internal void ClearDirty() => dirty = false;

    internal void ResetToDefaults()
    {
        guns.Clear();
        if (activeReloadWeaponId is not null)
        {
            handling.EndReload();
            activeReloadWeaponId = null;
        }
        reserves[(int)FirearmAmmoPool.FlintlockBall] = FirearmSpecs.StartingFlintlockBall;
        reserves[(int)FirearmAmmoPool.PercussionBall] = FirearmSpecs.StartingPercussionBall;
        reserves[(int)FirearmAmmoPool.RevolverBall] = FirearmSpecs.StartingRevolverBall;
        reserves[(int)FirearmAmmoPool.ScatterShot] = FirearmSpecs.StartingScatterShot;

        foreach (FirearmSpec spec in FirearmSpecs.All)
        {
            guns[spec.WeaponId] = new GunState
            {
                Loaded = spec.Capacity,
                ChamberIndex = 0,
                NextLeftBarrel = false,
                BayonetFixed = false,
                StockAttached = false,
                Reload = null,
            };
        }

        dirty = false;
    }

    internal int LoadedFor(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) ? state.Loaded : 0;

    internal int ChamberFor(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) ? state.ChamberIndex : 0;

    internal bool NextBarrelIsLeft(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) && state.NextLeftBarrel;

    internal bool BayonetFixedFor(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) && state.BayonetFixed;

    internal bool StockAttachedFor(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) && state.StockAttached;

    internal FirearmReloadWork? ReloadFor(string weaponId) =>
        guns.TryGetValue(weaponId, out GunState? state) ? state.Reload : null;

    internal int ReserveFor(FirearmAmmoPool pool) => reserves[(int)pool];

    internal int ReserveFor(string weaponId) =>
        FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) ? reserves[(int)spec.AmmoPool] : 0;

    internal void SetReserve(FirearmAmmoPool pool, int count)
    {
        reserves[(int)pool] = Math.Max(0, count);
        dirty = true;
    }

    internal void SetBayonetFixed(string weaponId, bool fixedState)
    {
        if (!guns.TryGetValue(weaponId, out GunState? state))
            return;
        if (state.BayonetFixed == fixedState)
            return;
        state.BayonetFixed = fixedState;
        dirty = true;
    }

    internal void SetStockAttached(string weaponId, bool attached)
    {
        if (!guns.TryGetValue(weaponId, out GunState? state))
            return;
        if (state.StockAttached == attached)
            return;
        state.StockAttached = attached;
        dirty = true;
    }

    /// <summary>Called when switching active weapon; pauses any in-progress reload without discarding saved progress.</summary>
    internal void OnWeaponSelected(string weaponId)
    {
        if (activeReloadWeaponId is not null && !string.Equals(activeReloadWeaponId, weaponId, StringComparison.OrdinalIgnoreCase))
        {
            PauseReload();
        }

        Handling.Switch(weaponId);
    }

    /// <summary>Checks whether <paramref name="weaponId"/> can fire a shot right now.</summary>
    internal bool CanFire(string weaponId, out string? refusal)
    {
        refusal = null;
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return true;

        if (string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase))
        {
            // Firing a partially-loaded revolver or double-barrel while reloading interrupts reload to shoot immediately.
            if (state.Loaded <= 0)
            {
                refusal = "reloading";
                return false;
            }
        }

        if (state.Loaded <= 0)
        {
            if (state.Reload is FirearmReloadWork paused && !NeedsAmmoBeforeNextCharge(spec, paused))
            {
                refusal = string.Create(CultureInfo.InvariantCulture,
                    $"reload paused ({paused.Progress * 100f:0}% — Q to resume)");
            }
            else if (ReserveFor(spec.AmmoPool) > 0)
            {
                refusal = "unloaded (press Q to reload)";
            }
            else
            {
                refusal = $"out of {FirearmSpecs.PoolLabel(spec.AmmoPool)}";
            }

            return false;
        }

        return true;
    }

    /// <summary>Consumes one loaded charge/barrel/chamber and returns the shot receipt.</summary>
    internal FirearmShotReceipt ConsumeShot(string weaponId)
    {
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return new FirearmShotReceipt(true, false, 0, null);

        if (!CanFire(spec.WeaponId, out string? refusal))
            return new FirearmShotReceipt(false, false, state.Loaded, refusal);

        if (string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase))
        {
            PauseReload();
        }

        FirearmReloadWork? beforeShot = state.Reload;
        bool usedLeft = false;
        if (spec.IsDoubleBarrel)
        {
            usedLeft = state.NextLeftBarrel;
            state.Loaded = Math.Max(0, state.Loaded - 1);
            state.NextLeftBarrel = state.Loaded > 0 && !usedLeft;
        }
        else if (spec.IsRevolving)
        {
            state.Loaded = Math.Max(0, state.Loaded - 1);
            state.ChamberIndex = (state.ChamberIndex + 1) % spec.Capacity;
        }
        else
        {
            state.Loaded = Math.Max(0, state.Loaded - 1);
        }

        // Preserve any already-paid unrammed/uncapped charge sitting in another barrel or chamber so firing a ready
        // barrel never deletes reserve that was already poured into the bore (R12145-4).
        state.Reload = PreservePaidReloadOnShot(spec, state, beforeShot);

        Handling.OnShotFired(spec);
        dirty = true;
        return new FirearmShotReceipt(true, usedLeft, state.Loaded, null);
    }

    /// <summary>Starts or resumes reloading <paramref name="weaponId"/>; returns an error/refusal string or null on success.</summary>
    internal string? BeginReload(string weaponId)
    {
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return "Nothing to reload.";

        if (string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase))
            return "Already reloading.";

        if (activeReloadWeaponId is not null)
            PauseReload();

        bool resuming = false;
        if (state.Reload is FirearmReloadWork saved)
        {
            if (NeedsAmmoBeforeNextCharge(spec, saved))
                return $"No {FirearmSpecs.PoolLabel(spec.AmmoPool)} left for {spec.Label}.";
            resuming = saved.ElapsedSeconds > 0d;
        }
        else
        {
            int missing = spec.Capacity - state.Loaded;
            if (missing <= 0)
                return $"{spec.Label} is already loaded.";

            int reserve = ReserveFor(spec.AmmoPool);
            if (reserve <= 0)
                return $"No {FirearmSpecs.PoolLabel(spec.AmmoPool)} left for {spec.Label}.";

            int units = Math.Min(missing, reserve);
            float duration = MathF.Max(0.15f, spec.SecondsPerUnit * units);
            state.Reload = new FirearmReloadWork(spec.WeaponId, duration, 0d, UnitsTarget: units, UnitsCharged: 0, Latched: false, UnitsReady: 0);
        }

        Handling.StartReload(resuming);
        activeReloadWeaponId = spec.WeaponId;
        dirty = true;
        return null;
    }

    /// <summary>Toggles reload on <paramref name="weaponId"/>: pauses if active, otherwise starts or resumes.</summary>
    internal (bool NowReloading, string Message) ToggleReload(string weaponId)
    {
        if (string.Equals(activeReloadWeaponId, weaponId, StringComparison.OrdinalIgnoreCase))
        {
            PauseReload();
            FirearmReloadWork? work = ReloadFor(weaponId);
            if (work is FirearmReloadWork paused && FirearmSpecs.TryGet(weaponId, out FirearmSpec spec))
            {
                return (false, string.Create(CultureInfo.InvariantCulture,
                    $"Reload paused ({paused.LabelFor(spec.ReloadFamily)}, {paused.Progress * 100f:0}%)"));
            }

            return (false, "Reload cancelled.");
        }

        string? err = BeginReload(weaponId);
        if (err is not null)
            return (false, err);

        FirearmReloadWork? started = CurrentReload;
        FirearmSpec activeSpec = FirearmSpecs.Get(weaponId);
        string verb = started is { ElapsedSeconds: > 0d } ? "Resuming" : "Reloading";
        return (true, $"{verb} {activeSpec.Label}");
    }

    /// <summary>Pauses the active reload while preserving its exact elapsed progress and any charged barrels/chambers.</summary>
    internal void PauseReload() => PauseReloadInternal(endHandsWork: true);

    /// <summary>
    /// Pauses the active reload in response to a <see cref="HeldHands"/> interruption (swap, stow, strike, guard, flinch, stagger, down)
    /// without clearing <see cref="HeldSample.WorkInterrupted"/> or discarding already-charged barrels/chambers (#13194).
    /// </summary>
    internal void PauseReloadFromInterruption() => PauseReloadInternal(endHandsWork: false);

    private void PauseReloadInternal(bool endHandsWork)
    {
        if (activeReloadWeaponId is null)
            return;

        if (guns.TryGetValue(activeReloadWeaponId, out GunState? state) && state.Reload is FirearmReloadWork work)
        {
            if (work.ElapsedSeconds <= 0d && work.UnitsCharged == 0)
            {
                state.Reload = null;
            }
            else if (FirearmSpecs.TryGet(work.WeaponId, out FirearmSpec spec)
                && work.StageFor(spec.ReloadFamily) == FirearmReloadStage.CloseBreech)
            {
                state.Reload = work with { Latched = true };
            }

            dirty = true;
        }

        activeReloadWeaponId = null;
        if (endHandsWork)
            handling.EndReload();
    }

    /// <summary>
    /// Advances standalone owned <see cref="HeldHands"/> handling gates and any active reload by <paramref name="deltaSeconds"/>.
    /// When wired into <see cref="CombatModule"/>, call <see cref="StepWithHeld(float, in HandStep)"/> instead so
    /// <see cref="WanderingFighting"/> steps <see cref="HeldHands"/> strictly once before <see cref="Strikes.Step"/> (#13194).
    /// Returns true if a reload completed on this step.
    /// </summary>
    internal bool Step(float deltaSeconds, Doing? doing = null)
    {
        if (deltaSeconds <= 0f)
            return false;

        HandStep rightStep = handling.StepOwned(deltaSeconds, doing);
        return ApplyWorkStep(rightStep);
    }

    /// <summary>
    /// Consumes the right-hand <see cref="HandStep"/> produced by <see cref="WanderingFighting.Step"/> so active reload
    /// progress advances strictly by <see cref="HandStep.WorkAvailable"/> and never leaks leftover seconds after an
    /// interruption (#13194). Returns true if a reload completed on this step.
    /// </summary>
    internal bool StepWithHeld(float deltaSeconds, in HandStep rightStep)
    {
        if (deltaSeconds <= 0f)
            return false;

        handling.AdvanceRecoveryClock(deltaSeconds);
        return ApplyWorkStep(rightStep);
    }

    private bool ApplyWorkStep(in HandStep rightStep)
    {
        if (rightStep.Interrupted)
        {
            PauseReloadFromInterruption();
            return false;
        }

        float available = rightStep.WorkAvailable;
        if (available <= 0f || activeReloadWeaponId is null)
            return false;

        if (!guns.TryGetValue(activeReloadWeaponId, out GunState? state)
            || state.Reload is not FirearmReloadWork before
            || !FirearmSpecs.TryGet(before.WeaponId, out FirearmSpec spec))
        {
            activeReloadWeaponId = null;
            handling.EndReload();
            return false;
        }

        // In live play (shared HeldHands), ensure the actively shown item matches the weapon being reloaded.
        if (!handling.OwnsHands
            && !string.Equals(handling.ShowingWeaponId, before.WeaponId, StringComparison.OrdinalIgnoreCase))
        {
            PauseReload();
            return false;
        }

        FirearmReloadWork after = before with
        {
            ElapsedSeconds = Math.Min(before.DurationSeconds, before.ElapsedSeconds + available),
        };

        // 1. Test irreversible powder/ball charge crossings (reserve commitment).
        //    A single large step may cross multiple chambers; spent powder stays committed across pauses.
        int targetCharged = after.ChargedUnitsAt(spec.ReloadFamily, after.Progress);
        int newlyCharged = Math.Max(0, targetCharged - before.UnitsCharged);
        int actuallyCharged = before.UnitsCharged;
        if (newlyCharged > 0)
        {
            int take = Math.Min(newlyCharged, reserves[(int)spec.AmmoPool]);
            reserves[(int)spec.AmmoPool] -= take;
            actuallyCharged += take;
            dirty = true;
        }

        // 2. Test barrel/chamber readiness crossings separately (only after ramming/seating & capping complete, R12145-3).
        //    Multi-barrel and revolving arms bank each fully seated & capped barrel/chamber so an already ready
        //    barrel can fire while the next is still being loaded, without letting an unrammed charge fire early.
        int targetReady = Math.Min(actuallyCharged, after.ReadyUnitsAt(spec.ReloadFamily, after.Progress));
        int newlyReady = Math.Max(0, targetReady - before.UnitsReady);
        int actuallyReady = before.UnitsReady;
        if (spec.Capacity > 1 && newlyReady > 0)
        {
            state.Loaded = Math.Min(spec.Capacity, state.Loaded + newlyReady);
            actuallyReady += newlyReady;
            if (spec.IsDoubleBarrel && state.Loaded == spec.Capacity)
                state.NextLeftBarrel = false;
            dirty = true;
        }

        after = after with { UnitsCharged = actuallyCharged, UnitsReady = actuallyReady };

        if (after.ElapsedSeconds < after.DurationSeconds)
        {
            state.Reload = after;
            dirty = true;
            return false;
        }

        // Reload finished: bank any final charged unit not yet promoted to ready.
        if (spec.Capacity == 1)
        {
            if (actuallyCharged > 0)
                state.Loaded = 1;
        }
        else
        {
            int remainingReady = Math.Max(0, actuallyCharged - actuallyReady);
            if (remainingReady > 0)
                state.Loaded = Math.Min(spec.Capacity, state.Loaded + remainingReady);
            if (spec.IsDoubleBarrel && state.Loaded >= 2)
                state.NextLeftBarrel = false;
        }

        state.Reload = null;
        activeReloadWeaponId = null;
        handling.EndReload();
        dirty = true;
        return true;
    }

    /// <summary>Refills all firearms and reserve pools to full expedition stock (debug / CombatLab restock).</summary>
    internal void RestockAll()
    {
        ResetToDefaults();
        dirty = true;
    }

    /// <summary>Sets loaded count and reserve for a single firearm (deterministic tests and live-debug tuning).</summary>
    internal void SetLoadedAndReserve(string weaponId, int loaded, int reserve)
    {
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return;

        if (string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase))
        {
            activeReloadWeaponId = null;
            handling.EndReload();
        }

        state.Reload = null;
        state.Loaded = Math.Clamp(loaded, 0, spec.Capacity);
        if (spec.IsDoubleBarrel)
            state.NextLeftBarrel = state.Loaded == 1;
        reserves[(int)spec.AmmoPool] = Math.Max(0, reserve);
        dirty = true;
    }

    /// <summary>Formats a concise HUD status fragment for the currently equipped firearm.</summary>
    internal string HudStatusFor(string weaponId, string reloadKeyLabel)
    {
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return string.Empty;

        string key = string.IsNullOrEmpty(reloadKeyLabel) ? "Q" : reloadKeyLabel;
        int reserve = reserves[(int)spec.AmmoPool];

        if (string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase)
            && state.Reload is FirearmReloadWork active)
        {
            string stage = Handling.CanReload && Handling.Grip >= 0.99f
                ? active.LabelFor(spec.ReloadFamily)
                : "readying";
            double left = Math.Max(0d, active.DurationSeconds - active.ElapsedSeconds);
            return string.Create(CultureInfo.InvariantCulture,
                $"Reloading {spec.Label} — {stage} · {active.Progress * 100f:0}% ({left:0.0}s) · {key} pause");
        }

        string countPart = string.Create(CultureInfo.InvariantCulture, $"{state.Loaded}/{spec.Capacity} (+{reserve})");
        if (state.Reload is FirearmReloadWork paused)
        {
            if (NeedsAmmoBeforeNextCharge(spec, paused))
                return $"{countPart} · reload paused (no shot)";
            return string.Create(CultureInfo.InvariantCulture,
                $"{countPart} · {key} resume ({paused.LabelFor(spec.ReloadFamily)} {paused.Progress * 100f:0}%)");
        }

        if (state.Loaded == 0)
        {
            return reserve > 0
                ? $"{countPart} · {key} reload"
                : $"{countPart} · empty";
        }

        return countPart;
    }

    internal string ReadoutFor(string weaponId)
    {
        if (!FirearmSpecs.TryGet(weaponId, out FirearmSpec spec) || !guns.TryGetValue(spec.WeaponId, out GunState? state))
            return "not-a-firearm";

        string reload = state.Reload is FirearmReloadWork work
            ? string.Create(CultureInfo.InvariantCulture,
                $" reload={(string.Equals(activeReloadWeaponId, spec.WeaponId, StringComparison.OrdinalIgnoreCase) ? "active" : "paused")}:{work.StageFor(spec.ReloadFamily)}:{work.Progress * 100f:0}%:{work.UnitsCharged}/{work.UnitsTarget}")
            : string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"loaded={state.Loaded}/{spec.Capacity} reserve={reserves[(int)spec.AmmoPool]} chamber={state.ChamberIndex} nextLeft={state.NextLeftBarrel} bayonet={state.BayonetFixed} stock={state.StockAttached}{reload}");
    }

    internal FirearmArmorySnapshot Save()
    {
        List<SavedFirearmState> list = new(FirearmSpecs.All.Count);
        int activeCode = activeReloadWeaponId is { } id && FirearmSpecs.TryGet(id, out FirearmSpec activeSpec)
            ? activeSpec.Code
            : -1;

        foreach (FirearmSpec spec in FirearmSpecs.All)
        {
            GunState state = guns[spec.WeaponId];
            list.Add(new SavedFirearmState(
                spec.Code,
                state.Loaded,
                state.ChamberIndex,
                state.NextLeftBarrel,
                state.BayonetFixed,
                state.StockAttached,
                state.Reload));
        }

        return new FirearmArmorySnapshot(
            reserves[(int)FirearmAmmoPool.FlintlockBall],
            reserves[(int)FirearmAmmoPool.PercussionBall],
            reserves[(int)FirearmAmmoPool.RevolverBall],
            reserves[(int)FirearmAmmoPool.ScatterShot],
            activeCode,
            list);
    }

    internal void Restore(FirearmArmorySnapshot? snapshot)
    {
        ResetToDefaults();
        if (snapshot is null)
            return;

        reserves[(int)FirearmAmmoPool.FlintlockBall] = Math.Max(0, snapshot.ReserveFlintlockBall);
        reserves[(int)FirearmAmmoPool.PercussionBall] = Math.Max(0, snapshot.ReservePercussionBall);
        reserves[(int)FirearmAmmoPool.RevolverBall] = Math.Max(0, snapshot.ReserveRevolverBall);
        reserves[(int)FirearmAmmoPool.ScatterShot] = Math.Max(0, snapshot.ReserveScatterShot);

        foreach (SavedFirearmState saved in snapshot.Firearms)
        {
            if (!FirearmSpecs.TryGetByCode(saved.WeaponCode, out FirearmSpec spec))
                continue;

            GunState state = guns[spec.WeaponId];
            state.Loaded = Math.Clamp(saved.Loaded, 0, spec.Capacity);
            state.ChamberIndex = spec.Capacity > 0 ? Math.Abs(saved.ChamberIndex) % spec.Capacity : 0;
            state.NextLeftBarrel = spec.IsDoubleBarrel && saved.NextLeftBarrel;
            state.BayonetFixed = WeaponCatalog.BayonetMountFor(spec.WeaponId) != BayonetMountKind.None && saved.BayonetFixed;
            state.StockAttached = WeaponCatalog.SupportsDetachableStock(spec.WeaponId) && saved.StockAttached;
            if (saved.SavedReload is FirearmReloadWork w && w.DurationSeconds > 0f)
            {
                int clampedTarget = Math.Clamp(w.UnitsTarget, 1, spec.Capacity);
                int clampedCharged = Math.Clamp(w.UnitsCharged, 0, clampedTarget);
                int clampedReady = Math.Clamp(w.UnitsReady, 0, clampedCharged);
                state.Reload = w with
                {
                    WeaponId = spec.WeaponId,
                    ElapsedSeconds = Math.Clamp(w.ElapsedSeconds, 0d, w.DurationSeconds),
                    UnitsTarget = clampedTarget,
                    UnitsCharged = clampedCharged,
                    UnitsReady = clampedReady,
                };
            }
            else
            {
                state.Reload = null;
            }
        }

        if (snapshot.ActiveReloadWeaponCode >= 0
            && FirearmSpecs.TryGetByCode(snapshot.ActiveReloadWeaponCode, out FirearmSpec activeSpec)
            && guns[activeSpec.WeaponId].Reload is not null)
        {
            activeReloadWeaponId = activeSpec.WeaponId;
            if (handling.OwnsHands)
                handling.StartReload(guns[activeSpec.WeaponId].Reload!.Value.ElapsedSeconds > 0d);
        }

        dirty = false;
    }

    private FirearmReloadWork? PreservePaidReloadOnShot(FirearmSpec spec, GunState state, FirearmReloadWork? beforeShot)
    {
        if (beforeShot is not FirearmReloadWork work)
            return null;

        int pendingCharged = Math.Max(0, work.UnitsCharged - work.UnitsReady);
        if (pendingCharged <= 0)
            return null;

        int originalUnits = Math.Max(1, work.UnitsTarget);
        float unitSeconds = work.DurationSeconds / originalUnits;
        int unchargedRemaining = Math.Max(0, (originalUnits - work.UnitsReady) - pendingCharged);
        int affordableUncharged = Math.Min(unchargedRemaining, ReserveFor(spec.AmmoPool));
        int maxFit = Math.Max(pendingCharged, spec.Capacity - state.Loaded);
        int newUnitsTarget = Math.Clamp(pendingCharged + affordableUncharged, pendingCharged, maxFit);
        float newDuration = MathF.Max(0.15f, unitSeconds * newUnitsTarget);
        double remainingElapsed = Math.Clamp(
            work.ElapsedSeconds - (work.UnitsReady * (double)unitSeconds),
            0d,
            newDuration);

        return work with
        {
            DurationSeconds = newDuration,
            ElapsedSeconds = remainingElapsed,
            UnitsTarget = newUnitsTarget,
            UnitsCharged = pendingCharged,
            UnitsReady = 0,
        };
    }

    private bool NeedsAmmoBeforeNextCharge(FirearmSpec spec, FirearmReloadWork work)
    {
        // Once a charge has already entered a barrel/chamber and isn't ready yet, finishing ramming/capping needs no extra reserve.
        if (work.UnitsCharged > work.UnitsReady || work.UnitsCharged >= work.UnitsTarget)
            return false;

        return reserves[(int)spec.AmmoPool] <= 0;
    }
}
