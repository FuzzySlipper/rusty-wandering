using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Live-debug commands for black-powder smoke, weapon discharges, volleys, charges, and persistence (#12436).</summary>
public sealed class PowderDebugModule : IDebugCommandModule
{
    private readonly Func<PowderSmokeModule> powderSource;
    private readonly Func<string> equippedWeaponId;
    private readonly Func<bool> aimingDownSights;

    internal PowderDebugModule(
        Func<PowderSmokeModule> powderSource,
        Func<string> equippedWeaponId,
        Func<bool> aimingDownSights)
    {
        this.powderSource = powderSource ?? throw new ArgumentNullException(nameof(powderSource));
        this.equippedWeaponId = equippedWeaponId ?? throw new ArgumentNullException(nameof(equippedWeaponId));
        this.aimingDownSights = aimingDownSights ?? throw new ArgumentNullException(nameof(aimingDownSights));
    }

    [DebugCommand("craft.powder.status", Description = "Reads open-air powder smoke clouds, hides (m^2), burnt powder, indoor puffs, sight threshold, 10 m transmittance, and save state.")]
    public string Status() => powderSource().StatusReadout();

    [DebugCommand("craft.powder.fire", Description = "Fires a named black-powder firearm (or 'equipped') from the player's muzzle with smoke, flash, sparks, and muzzle lamp.")]
    public string Fire(string weaponId = "equipped") =>
        powderSource().FireCommand(weaponId, equippedWeaponId(), aimingDownSights());

    [DebugCommand("craft.powder.volley", Description = "Fires a line volley of black-powder muskets (count 1..64, optional weaponId) across the view.")]
    public string Volley(int count = 12, string weaponId = "flintlock_musket") =>
        powderSource().VolleyCommand(count, weaponId);

    [DebugCommand("craft.powder.charge", Description = "Detonates a black-powder blasting charge ahead of the player (outdoors on PowderSmoke, indoors on engine.Smoke).")]
    public string Charge(float radius = 2f) => powderSource().ChargeCommand(radius);

    [DebugCommand("craft.powder.clear", Description = "Clears all open-air black-powder smoke clouds, pending flintlock shots, and muzzle flash lights.")]
    public string Clear() => powderSource().ClearCommand();

    [DebugCommand("craft.powder.save", Description = "Flushes current open-air black-powder smoke clouds to persistence immediately.")]
    public string Save() => powderSource().SaveCommand();
}
