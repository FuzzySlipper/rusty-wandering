using CraftSurvive.Game.Modules.Rpg;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Phase of an active melee weapon swing.</summary>
internal enum MeleeSwingPhase
{
    Idle = 0,
    Windup = 1,
    Active = 2,
    Recovery = 3,
}

/// <summary>Authored definition of one first-person melee weapon or stance in Wandering Years.</summary>
internal sealed record WeaponDefinition(
    string Id,
    string Name,
    DamageType DamageType,
    int Power,
    int AccuracyBonus,
    float ReachMetres,
    float ArcHalfAngleDegrees,
    float WindupSeconds,
    float ActiveSeconds,
    float RecoverySeconds,
    float KnockbackMetres,
    int MaxTargetsPerSwing,
    bool HasMesh)
{
    internal float TotalSwingSeconds => WindupSeconds + ActiveSeconds + RecoverySeconds;

    internal float MinAimDot => MathF.Cos(ArcHalfAngleDegrees * (MathF.PI / 180f));

    internal AttackProfile AttackFor(CharacterAttributes attributes, AttackProfile unarmed) =>
        Id == WeaponCatalog.FistsId
            ? unarmed
            : new AttackProfile(
                Accuracy: unarmed.Accuracy + AccuracyBonus,
                Power: unarmed.Power + Power,
                Type: DamageType);
}

/// <summary>Starter frontier melee weapon roster for combat testing and delving.</summary>
internal static class WeaponCatalog
{
    internal const string BladeId = "blade";
    internal const string HatchetId = "hatchet";
    internal const string PickaxeId = "pickaxe";
    internal const string SpearId = "spear";
    internal const string FistsId = "fists";

    internal static WeaponDefinition Blade { get; } = new(
        Id: BladeId,
        Name: "Frontier Blade",
        DamageType: DamageType.Cutting,
        Power: 7,
        AccuracyBonus: 18,
        ReachMetres: 2.75f,
        ArcHalfAngleDegrees: 44f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.26f,
        KnockbackMetres: 0.85f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Hatchet { get; } = new(
        Id: HatchetId,
        Name: "Camp Hatchet",
        DamageType: DamageType.Cutting,
        Power: 12,
        AccuracyBonus: 12,
        ReachMetres: 2.35f,
        ArcHalfAngleDegrees: 38f,
        WindupSeconds: 0.24f,
        ActiveSeconds: 0.14f,
        RecoverySeconds: 0.34f,
        KnockbackMetres: 1.35f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Pickaxe { get; } = new(
        Id: PickaxeId,
        Name: "Miner's Pickaxe",
        DamageType: DamageType.Piercing,
        Power: 14,
        AccuracyBonus: 10,
        ReachMetres: 2.55f,
        ArcHalfAngleDegrees: 32f,
        WindupSeconds: 0.28f,
        ActiveSeconds: 0.14f,
        RecoverySeconds: 0.36f,
        KnockbackMetres: 1.50f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Spear { get; } = new(
        Id: SpearId,
        Name: "Boar Spear",
        DamageType: DamageType.Piercing,
        Power: 9,
        AccuracyBonus: 24,
        ReachMetres: 3.65f,
        ArcHalfAngleDegrees: 24f,
        WindupSeconds: 0.19f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.05f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Fists { get; } = new(
        Id: FistsId,
        Name: "Unarmed",
        DamageType: DamageType.Blunt,
        Power: 0,
        AccuracyBonus: 0,
        ReachMetres: 2.15f,
        ArcHalfAngleDegrees: 36f,
        WindupSeconds: 0.12f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.22f,
        KnockbackMetres: 0.45f,
        MaxTargetsPerSwing: 1,
        HasMesh: false);

    internal static IReadOnlyList<WeaponDefinition> All { get; } = [Blade, Hatchet, Pickaxe, Spear, Fists];

    internal static WeaponDefinition? Find(string id) =>
        All.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static WeaponDefinition NextAfter(WeaponDefinition current)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].Id == current.Id)
                return All[(i + 1) % All.Count];
        }
        return Blade;
    }
}

/// <summary>
/// Pure Engine-free melee swing cadence machine: manages equipped weapon selection, windup -> active -> recovery
/// phases, per-swing hit deduplication, and swing counters.
/// </summary>
internal sealed class MeleeSwingMachine
{
    private readonly HashSet<int> struckThisSwing = [];
    private WeaponDefinition equipped = WeaponCatalog.Blade;
    private MeleeSwingPhase phase = MeleeSwingPhase.Idle;
    private float elapsed;
    private int swingCount;
    private bool hitAnyThisSwing;

    internal WeaponDefinition Equipped => equipped;
    internal MeleeSwingPhase Phase => phase;
    internal float Elapsed => elapsed;
    internal bool Busy => phase != MeleeSwingPhase.Idle;
    internal int SwingCount => swingCount;
    internal bool HitAnyThisSwing => hitAnyThisSwing;
    internal IReadOnlySet<int> StruckThisSwing => struckThisSwing;

    internal bool Select(string weaponId)
    {
        if (Busy) return false;
        WeaponDefinition? next = WeaponCatalog.Find(weaponId);
        if (next is null) return false;
        equipped = next;
        return true;
    }

    internal WeaponDefinition CycleWeapon()
    {
        if (Busy) return equipped;
        equipped = WeaponCatalog.NextAfter(equipped);
        return equipped;
    }

    internal bool BeginSwing()
    {
        if (Busy) return false;
        phase = MeleeSwingPhase.Windup;
        elapsed = 0f;
        struckThisSwing.Clear();
        hitAnyThisSwing = false;
        swingCount++;
        return true;
    }

    internal void MarkStruck(int entityId)
    {
        struckThisSwing.Add(entityId);
        hitAnyThisSwing = true;
    }

    internal void Reset()
    {
        phase = MeleeSwingPhase.Idle;
        elapsed = 0f;
        struckThisSwing.Clear();
        hitAnyThisSwing = false;
    }

    /// <summary>
    /// Advances the active swing by <paramref name="deltaSeconds"/> and returns whether the swing is currently
    /// inside its active hit window (or crossed through it on this step).
    /// </summary>
    internal bool Step(float deltaSeconds)
    {
        if (phase == MeleeSwingPhase.Idle || deltaSeconds <= 0f)
            return false;

        float prev = elapsed;
        elapsed += deltaSeconds;

        float activeStart = equipped.WindupSeconds;
        float activeEnd = activeStart + equipped.ActiveSeconds;
        float total = equipped.TotalSwingSeconds;

        bool activeThisStep = prev < activeEnd && elapsed >= activeStart;

        if (elapsed >= total)
        {
            phase = MeleeSwingPhase.Idle;
            elapsed = 0f;
        }
        else if (elapsed >= activeEnd)
        {
            phase = MeleeSwingPhase.Recovery;
        }
        else if (elapsed >= activeStart)
        {
            phase = MeleeSwingPhase.Active;
        }
        else
        {
            phase = MeleeSwingPhase.Windup;
        }

        return activeThisStep;
    }
}
