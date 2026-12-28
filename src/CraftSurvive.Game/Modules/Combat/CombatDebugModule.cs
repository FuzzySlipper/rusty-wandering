using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Live-debug commands for first-person melee combat, Parahuman arms, and the <c>combat-lab</c> arena.</summary>
public sealed class CombatDebugModule : IDebugCommandModule
{
    private readonly Func<string> status;
    private readonly Func<string, string> weapon;
    private readonly Func<string> swing;
    private readonly Func<string, string> aggro;
    private readonly Func<string, int, string> spawn;
    private readonly Func<string> respawn;
    private readonly Func<string> clear;
    private readonly Func<string, string> button;
    private readonly Func<string, float, string>? weaponClip;
    private readonly Func<string, string>? bayonet;
    private readonly Func<string, string>? stock;
    private readonly Func<string, string>? ready;
    private readonly Func<string, string>? ads;
    private readonly Func<string>? reload;
    private readonly Func<string>? armory;
    private readonly Func<string>? restock;
    private readonly Func<string>? gunMelee;
    private readonly Func<string>? ballistics;

    internal CombatDebugModule(
        Func<string> status,
        Func<string, string> weapon,
        Func<string> swing,
        Func<string, string> aggro,
        Func<string, int, string> spawn,
        Func<string> respawn,
        Func<string> clear,
        Func<string, string> button,
        Func<string, float, string>? weaponClip = null,
        Func<string, string>? bayonet = null,
        Func<string, string>? stock = null,
        Func<string, string>? ready = null,
        Func<string, string>? ads = null,
        Func<string>? reload = null,
        Func<string>? armory = null,
        Func<string>? restock = null,
        Func<string>? gunMelee = null,
        Func<string>? ballistics = null)
    {
        this.status = status ?? throw new ArgumentNullException(nameof(status));
        this.weapon = weapon ?? throw new ArgumentNullException(nameof(weapon));
        this.swing = swing ?? throw new ArgumentNullException(nameof(swing));
        this.aggro = aggro ?? throw new ArgumentNullException(nameof(aggro));
        this.spawn = spawn ?? throw new ArgumentNullException(nameof(spawn));
        this.respawn = respawn ?? throw new ArgumentNullException(nameof(respawn));
        this.clear = clear ?? throw new ArgumentNullException(nameof(clear));
        this.button = button ?? throw new ArgumentNullException(nameof(button));
        this.weaponClip = weaponClip;
        this.bayonet = bayonet;
        this.stock = stock;
        this.ready = ready;
        this.ads = ads;
        this.reload = reload;
        this.armory = armory;
        this.restock = restock;
        this.gunMelee = gunMelee;
        this.ballistics = ballistics;
    }

    [DebugCommand("craft.combat.status", Description = "Reads the equipped weapon, swing state, headless Parahuman arms status, and active combat arena targets/AI mode.")]
    public string Status() => status();

    [DebugCommand("craft.combat.weapon", Description = "Equips a melee weapon (blade, hatchet, spear, fists, or next).")]
    public string Weapon(string id = "next") => weapon(id);

    [DebugCommand("craft.combat.swing", Description = "Triggers one melee weapon swing along the player's current view.")]
    public string Swing() => swing();

    [DebugCommand("craft.combat.aggro", Description = "Sets combat arena enemies to passive (ignore player), hostile (live AI), or toggle.")]
    public string Aggro(string mode = "toggle") => aggro(mode);

    [DebugCommand("craft.combat.spawn", Description = "Spawns count of any hunter creature kind (e.g. gaunt, axe-beak, drift-runner, collector, reaper) into the active debug room.")]
    public string Spawn(string kind = "gaunt", int count = 1) => spawn(kind, count);

    [DebugCommand("craft.combat.respawn", Description = "Clears and respawns the default mixed target pack inside the active combat arena.")]
    public string Respawn() => respawn();

    [DebugCommand("craft.combat.clear", Description = "Clears all enemies in the active combat arena and restores player health to full.")]
    public string Clear() => clear();

    [DebugCommand("craft.combat.button", Description = "Presses the focused console button (use) or a specific debug-room button by id.")]
    public string Button(string id = "use") => button(id);

    [DebugCommand("craft.combat.weaponclip", Description = "Plays or samples a named animation clip (idle, cock, fire, reload_ram, bayonet_deploy) on a rigged firearm; pass sampleSec >= 0 to freeze at a timestamp.")]
    public string WeaponClip(string clip = "idle", float sampleSec = -1f) => weaponClip is not null ? weaponClip(clip, sampleSec) : "unavailable";

    [DebugCommand("craft.combat.bayonet", Description = "Fixes, unfixes, or toggles a compatible bayonet on the equipped military long arm (on, off, toggle).")]
    public string Bayonet(string mode = "toggle") => bayonet is not null ? bayonet(mode) : "unavailable";

    [DebugCommand("craft.combat.stock", Description = "Attaches, detaches, or toggles a detachable walnut/brass shoulder stock on compatible revolvers like the 1848 Dragoon (on, off, toggle).")]
    public string Stock(string mode = "toggle") => stock is not null ? stock(mode) : "unavailable";

    [DebugCommand("craft.combat.ready", Description = "Readies or puts away the equipped weapon for unobstructed travel (on, off, toggle).")]
    public string Ready(string mode = "toggle") => ready is not null ? ready(mode) : "unavailable";

    [DebugCommand("craft.combat.ads", Description = "Holds or releases Aim Down Sights on the equipped firearm (on, off, toggle).")]
    public string Ads(string mode = "toggle") => ads is not null ? ads(mode) : "unavailable";

    [DebugCommand("craft.combat.reload", Description = "Starts, pauses, or resumes staged reloading on the equipped firearm.")]
    public string Reload() => reload is not null ? reload() : "unavailable";

    [DebugCommand("craft.combat.armory", Description = "Reports loaded rounds, chamber/barrel index, reserves, attachments, and paused reload state for the equipped firearm.")]
    public string Armory() => armory is not null ? armory() : "unavailable";

    [DebugCommand("craft.combat.restock", Description = "Reloads all 18 firearms to full capacity and refills expedition black-powder ammunition reserves.")]
    public string Restock() => restock is not null ? restock() : "unavailable";

    [DebugCommand("craft.combat.gunmelee", Description = "Delivers a close-quarters bayonet thrust, buttstock bash, or pistol whip with the equipped firearm without losing paused reload work.")]
    public string GunMelee() => gunMelee is not null ? gunMelee() : "unavailable";

    [DebugCommand("craft.combat.ballistics", Description = "Reports active in-flight musket balls/pellets, actor hits, wall impacts, cover penetrations, chipped voxels, and glints.")]
    public string Ballistics() => ballistics is not null ? ballistics() : "unavailable";
}
