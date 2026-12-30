using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Named mechanical work stage during a resumable firearm reload (#12145, adapted from worlds-chaos GunReload).</summary>
internal enum FirearmReloadStage
{
    Charge = 0,
    Ram = 1,
    ReturnRod = 2,
    OpenBreech = 3,
    InsertCartridge = 4,
    CloseBreech = 5,
    HalfCock = 6,
    LoadChamber = 7,
    SeatBall = 8,
    Prime = 9,
    ClosePan = 10,
    Cap = 11,
    Cock = 12,
    Recover = 13,
}

/// <summary>
/// One firearm's resumable reload progress along its authored stage timeline (#12145).
/// Pausing by stowing, swapping weapons, delivering a melee bash, or saving/reloading preserves exact elapsed
/// time and already-charged barrels/chambers so work resumes without double-spending powder or restarting from zero.
/// </summary>
internal readonly record struct FirearmReloadWork(
    string WeaponId,
    float DurationSeconds,
    double ElapsedSeconds = 0d,
    int UnitsTarget = 1,
    int UnitsCharged = 0,
    bool Latched = false,
    int UnitsReady = 0)
{
    // Normalized stage thresholds within a single unit's cycle (0..1).
    internal const float FlintChargeEnd = 0.22f;
    internal const float FlintRamEnd = 0.50f;
    internal const float FlintRodEnd = 0.68f;
    internal const float FlintPrimeEnd = 0.80f;
    internal const float FlintClosePanEnd = 0.89f;
    internal const float FlintCockEnd = 0.95f;

    internal const float PercChargeEnd = 0.24f;
    internal const float PercRamEnd = 0.56f;
    internal const float PercRodEnd = 0.76f;
    internal const float PercCapEnd = 0.88f;
    internal const float PercCockEnd = 0.95f;

    internal const float BreechOpenEnd = 0.22f;
    internal const float BreechInsertEnd = 0.48f;
    internal const float BreechCloseEnd = 0.68f;
    internal const float BreechCapEnd = 0.85f;
    internal const float BreechCockEnd = 0.94f;

    internal const float RevolverHalfCockEnd = 0.14f;
    internal const float RevolverLoadEnd = 0.48f;
    internal const float RevolverSeatEnd = 0.78f;
    internal const float RevolverCapEnd = 0.92f;

    internal float Progress => DurationSeconds > 0f ? Math.Clamp((float)(ElapsedSeconds / DurationSeconds), 0f, 1f) : 1f;

    /// <summary>How many discrete barrels/chambers have crossed their irreversible powder/ball charge point by <paramref name="progress"/>.</summary>
    internal int ChargedUnitsAt(FirearmReloadFamily family, float progress)
    {
        int total = Math.Max(1, UnitsTarget);
        float scaled = Math.Clamp(progress, 0f, 1f) * total;
        int whole = (int)MathF.Floor(scaled);
        float frac = scaled - whole;
        float commitThreshold = family switch
        {
            FirearmReloadFamily.FlintlockMuzzle => FlintChargeEnd,
            FirearmReloadFamily.PercussionMuzzle or FirearmReloadFamily.DoublePercussion => PercChargeEnd,
            FirearmReloadFamily.FallingBlockBreech => BreechInsertEnd,
            FirearmReloadFamily.CapAndBallRevolver => RevolverLoadEnd,
            _ => PercChargeEnd,
        };
        int reached = whole + (frac >= commitThreshold ? 1 : 0);
        return Math.Clamp(reached, 0, total);
    }

    /// <summary>
    /// How many discrete barrels/chambers are fully seated, rammed, and capped/primed to fire by <paramref name="progress"/>.
    /// Kept strictly separate from <see cref="ChargedUnitsAt"/> so an unrammed or uncapped charge can never fire early (#12145 R12145-3).
    /// </summary>
    internal int ReadyUnitsAt(FirearmReloadFamily family, float progress)
    {
        int total = Math.Max(1, UnitsTarget);
        float scaled = Math.Clamp(progress, 0f, 1f) * total;
        int whole = (int)MathF.Floor(scaled);
        float frac = scaled - whole;
        float readyThreshold = family switch
        {
            FirearmReloadFamily.FlintlockMuzzle => FlintCockEnd,
            FirearmReloadFamily.PercussionMuzzle or FirearmReloadFamily.DoublePercussion => PercCapEnd,
            FirearmReloadFamily.FallingBlockBreech => BreechCapEnd,
            FirearmReloadFamily.CapAndBallRevolver => RevolverCapEnd,
            _ => 1f,
        };
        int reached = whole + (frac >= readyThreshold ? 1 : 0);
        return Math.Clamp(reached, 0, total);
    }

    internal FirearmReloadStage StageFor(FirearmReloadFamily family)
    {
        int total = Math.Max(1, UnitsTarget);
        float scaled = Progress * total;
        float u = scaled >= total ? 1f : scaled - MathF.Floor(scaled);

        return family switch
        {
            FirearmReloadFamily.FlintlockMuzzle =>
                u < FlintChargeEnd ? FirearmReloadStage.Charge
                : u < FlintRamEnd ? FirearmReloadStage.Ram
                : u < FlintRodEnd ? FirearmReloadStage.ReturnRod
                : u < FlintPrimeEnd ? FirearmReloadStage.Prime
                : u < FlintClosePanEnd ? FirearmReloadStage.ClosePan
                : u < FlintCockEnd ? FirearmReloadStage.Cock
                : FirearmReloadStage.Recover,

            FirearmReloadFamily.PercussionMuzzle or FirearmReloadFamily.DoublePercussion =>
                u < PercChargeEnd ? FirearmReloadStage.Charge
                : u < PercRamEnd ? FirearmReloadStage.Ram
                : u < PercRodEnd ? FirearmReloadStage.ReturnRod
                : u < PercCapEnd ? FirearmReloadStage.Cap
                : u < PercCockEnd ? FirearmReloadStage.Cock
                : FirearmReloadStage.Recover,

            FirearmReloadFamily.FallingBlockBreech =>
                u < BreechOpenEnd ? FirearmReloadStage.OpenBreech
                : u < BreechInsertEnd ? FirearmReloadStage.InsertCartridge
                : u < BreechCloseEnd ? FirearmReloadStage.CloseBreech
                : u < BreechCapEnd ? FirearmReloadStage.Cap
                : u < BreechCockEnd ? FirearmReloadStage.Cock
                : FirearmReloadStage.Recover,

            FirearmReloadFamily.CapAndBallRevolver =>
                u < RevolverHalfCockEnd ? FirearmReloadStage.HalfCock
                : u < RevolverLoadEnd ? FirearmReloadStage.LoadChamber
                : u < RevolverSeatEnd ? FirearmReloadStage.SeatBall
                : u < RevolverCapEnd ? FirearmReloadStage.Cap
                : FirearmReloadStage.Recover,

            _ => FirearmReloadStage.Recover,
        };
    }

    internal string LabelFor(FirearmReloadFamily family) => StageFor(family) switch
    {
        FirearmReloadStage.Charge => "charging",
        FirearmReloadStage.Ram => "ramming",
        FirearmReloadStage.ReturnRod => "returning rod",
        FirearmReloadStage.OpenBreech => "opening breech",
        FirearmReloadStage.InsertCartridge => "inserting cartridge",
        FirearmReloadStage.CloseBreech => Latched ? "checking breech" : "closing breech",
        FirearmReloadStage.HalfCock => "half-cocking",
        FirearmReloadStage.LoadChamber => "charging chamber",
        FirearmReloadStage.SeatBall => "seating ball",
        FirearmReloadStage.Prime => "priming pan",
        FirearmReloadStage.ClosePan => "closing pan",
        FirearmReloadStage.Cap => "capping",
        FirearmReloadStage.Cock => "cocking",
        _ => "recovering",
    };

    /// <summary>
    /// Maps this reload stage onto the rigged firearm's baked mechanical clip (<c>reload_ram</c> or <c>cock</c>)
    /// and a normalized [0..1] sample point so ramrod, breech block, loading lever, and hammer track the reload timeline.
    /// </summary>
    internal (string ClipName, float NormalizedSample) MechanicalClipFor(FirearmReloadFamily family)
    {
        FirearmReloadStage stage = StageFor(family);
        int total = Math.Max(1, UnitsTarget);
        float scaled = Progress * total;
        float u = scaled >= total ? 1f : scaled - MathF.Floor(scaled);

        if (stage == FirearmReloadStage.Cock)
        {
            return ("cock", 0.85f);
        }

        if (stage == FirearmReloadStage.Recover)
        {
            return ("idle", 0f);
        }

        return ("reload_ram", Math.Clamp(u, 0f, 0.98f));
    }
}

/// <summary>
/// Draw, post-shot recoil recovery, and post-pause regrip gates for first-person firearm handling
/// (#12145, backed directly by <see cref="RustyWorlds.Holding.HeldHands"/> in #13194).
/// Steps purely on simulation time with no renderer dependency.
/// </summary>
internal sealed class FirearmHandling
{
    internal const float LowerSeconds = WeaponCatalog.DefaultLowerSeconds;
    internal const float RaiseSeconds = WeaponCatalog.DefaultRaiseSeconds;
    internal const float RegripSeconds = WeaponCatalog.FirearmRegripSeconds;

    private readonly HeldHands hands;
    private readonly bool ownsHands;
    private float recoveryRemaining;

    internal FirearmHandling(HeldHands? sharedHands = null)
    {
        if (sharedHands is not null)
        {
            hands = sharedHands;
            ownsHands = false;
        }
        else
        {
            hands = new HeldHands(static item => WeaponCatalog.HeldSpecFor(item));
            hands.Equip(RustyWorlds.Actors.Hands.Right, WeaponCatalog.BladeId);
            ownsHands = true;
        }
    }

    internal HeldHands Hands => hands;
    internal bool OwnsHands => ownsHands;
    internal string ShowingWeaponId => WeaponCatalog.FromHeldRightId(hands.ShownOf(RustyWorlds.Actors.Hands.Right));
    internal float Lowered => hands.Sample(RustyWorlds.Actors.Hands.Right).Lowered;
    internal bool Drawn => hands.Sample(RustyWorlds.Actors.Hands.Right).IsDrawn;
    internal bool CanReload => Drawn && recoveryRemaining <= 0.0001f;
    internal float Grip => hands.Sample(RustyWorlds.Actors.Hands.Right).Regrip;
    internal float RecoveryRemaining => recoveryRemaining;

    internal void EquipImmediate(string weaponId)
    {
        hands.Equip(RustyWorlds.Actors.Hands.Right, WeaponCatalog.ToHeldRightId(weaponId));
        recoveryRemaining = 0f;
    }

    internal void Switch(string weaponId)
    {
        if (ownsHands)
        {
            hands.Select(RustyWorlds.Actors.Hands.Right, WeaponCatalog.ToHeldRightId(weaponId));
        }
        recoveryRemaining = 0f;
    }

    internal void OnShotFired(FirearmSpec spec)
    {
        recoveryRemaining = MathF.Max(recoveryRemaining, spec.RecoverySeconds);
    }

    internal void StartReload(bool resuming)
    {
        hands.BeginWork(
            RustyWorlds.Actors.Hands.Right,
            needsHands: RustyWorlds.Actors.Hands.Both,
            regripSeconds: resuming ? RegripSeconds : 0f,
            delaySeconds: recoveryRemaining);
    }

    internal void EndReload()
    {
        hands.EndWork(RustyWorlds.Actors.Hands.Right);
    }

    internal void AdvanceRecoveryClock(float deltaSeconds)
    {
        if (deltaSeconds <= 0f)
            return;
        recoveryRemaining = MathF.Max(0f, recoveryRemaining - deltaSeconds);
    }

    /// <summary>
    /// Advances owned <see cref="HeldHands"/> (for standalone <see cref="FirearmArmory"/> usage) and post-shot recoil delay
    /// by <paramref name="deltaSeconds"/>, returning the <see cref="HandStep"/> for the right hand.
    /// </summary>
    internal HandStep StepOwned(float deltaSeconds, Doing? doing = null)
    {
        if (deltaSeconds <= 0f)
            return default;
        recoveryRemaining = MathF.Max(0f, recoveryRemaining - deltaSeconds);
        return hands.Step(deltaSeconds, doing).Right;
    }

    /// <summary>
    /// Advances handling gates by <paramref name="deltaSeconds"/> and returns the portion of the step
    /// during which the hands are free to progress active reload work.
    /// </summary>
    internal float Step(float deltaSeconds, Doing? doing = null) =>
        StepOwned(deltaSeconds, doing).WorkAvailable;
}
