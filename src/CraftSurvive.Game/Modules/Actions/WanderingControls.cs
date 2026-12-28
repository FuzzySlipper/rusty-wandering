using Rusty.Engine;
using Rusty.Engine.Input;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// Wandering's single input action catalog and context sets (<see cref="PlayerControls"/>),
/// replacing scattered key/button checks across PlayerInputState, CombatModule, GameMenu, and UI (#12727).
/// <para>Every play set keeps jump, crouch, use, command radial, and hotbar active with zero intra-set key clashes.</para>
/// </summary>
internal static class WanderingControls
{
    // Context sets: each active mode declares which actions live there.
    internal const string Afoot = "afoot";
    internal const string Swimming = "swimming";
    internal const string Climbing = "climbing";
    internal const string Boat = "boat";
    internal const string Aiming = "aiming";
    internal const string Firearm = "firearm";
    internal const string Building = "building";
    internal const string CombatLab = "combat-lab";
    internal const string MenuOpen = "menu-open";

    /// <summary>Every live play context set (excluding menus).</summary>
    internal static readonly string[] PlaySets = [Afoot, Swimming, Climbing, Boat, Aiming, Firearm, Building, CombatLab];

    /// <summary>Play sets where Digit1..Digit4 select hotbar slots rather than CombatLab weapons.</summary>
    internal static readonly string[] NonCombatLabPlaySets = [Afoot, Swimming, Climbing, Boat, Aiming, Firearm, Building];

    /// <summary>Play sets where firearm-specific reload, bayonet/stock, and gun-melee actions are live (#12145).</summary>
    internal static readonly string[] FirearmSets = [Firearm, Aiming, CombatLab];

    /// <summary>All declared context sets including menus.</summary>
    internal static readonly string[] AllSets = [Afoot, Swimming, Climbing, Boat, Aiming, Firearm, Building, CombatLab, MenuOpen];

    internal const int HotbarSlotCount = 9;
    internal const int CombatLabWeaponSlots = 4;

    // Movement
    internal static readonly InputAction MoveForward = new("move-forward", "Move forward", KeyboardControl.KeyW)
    { Group = "Movement", Sets = PlaySets };

    internal static readonly InputAction MoveBackward = new("move-backward", "Move backward", KeyboardControl.KeyS)
    { Group = "Movement", Sets = PlaySets };

    internal static readonly InputAction MoveLeft = new("move-left", "Move left", KeyboardControl.KeyA)
    { Group = "Movement", Sets = PlaySets };

    internal static readonly InputAction MoveRight = new("move-right", "Move right", KeyboardControl.KeyD)
    { Group = "Movement", Sets = PlaySets };

    internal static readonly InputAction Jump = new("jump", "Jump", KeyboardControl.Space, ControllerButton.Button0)
    { Group = "Movement", Sets = PlaySets };

    internal static readonly InputAction Crouch = new("crouch", "Crouch / Dive", KeyboardControl.ControlLeft, ControllerButton.Button1)
    { SecondKey = KeyboardControl.ControlRight, Group = "Movement", Sets = PlaySets, Switching = PlayerActionSwitching.Hold };

    internal static readonly InputAction Sprint = new("sprint", "Sprint", KeyboardControl.ShiftLeft, ControllerButton.Button10)
    { SecondKey = KeyboardControl.ShiftRight, Group = "Movement", Sets = PlaySets, Switching = PlayerActionSwitching.Hold };

    /// <summary>Climb wall / let go (#11308: moved from KeyE to KeyF; D-pad Left on controller).</summary>
    internal static readonly InputAction Climb = new("climb", "Climb", KeyboardControl.KeyF, ControllerButton.Button14)
    { Group = "Movement", Sets = PlaySets };

    /// <summary>Diagnostic sidestep impulse (keyboard-only; controller X moved to Use per #11308).</summary>
    internal static readonly InputAction Impulse = new("impulse", "Sidestep impulse", KeyboardControl.KeyH)
    { Group = "Movement", Sets = PlaySets };

    // World interaction (#11308: KeyE / controller X = Use what you face)
    internal static readonly InputAction Use = new("use", "Use", KeyboardControl.KeyE, ControllerButton.Button2)
    { Group = "World", Sets = PlaySets };

    // Combat & tools (Primary / Secondary follow held item: strike, pickaxe dig, firearm aim, or build hammer place/remove)
    internal static readonly InputAction Primary = new("primary", "Strike / Dig / Place", PointerButton.Primary, ControllerButton.Button7)
    { SecondKey = KeyboardControl.KeyJ, Group = "Combat", Sets = PlaySets };

    internal static readonly InputAction Aim = new("aim", "Aim / Remove piece", PointerButton.Secondary, ControllerButton.Button6)
    { Group = "Combat", Sets = PlaySets, Switching = PlayerActionSwitching.Hold };

    // Firearm context sets (active ONLY while holding a readied firearm, aiming, or in CombatLab; zero clash with Building or Afoot, #12145)
    internal static readonly InputAction ReloadFirearm = new("reload", "Reload / Resume firearm", KeyboardControl.KeyQ, ControllerButton.Button13)
    { Group = "Combat", Sets = FirearmSets };

    internal static readonly InputAction FirearmMelee = new("gun-melee", "Bayonet thrust / Buttstock bash", KeyboardControl.KeyZ, ControllerButton.Button15)
    { Group = "Combat", Sets = FirearmSets };

    internal static readonly InputAction ToggleBayonet = new("bayonet", "Fix bayonet / Attach stock", KeyboardControl.KeyY, ControllerButton.Button11)
    { Group = "Combat", Sets = FirearmSets };

    // Building context set (active ONLY while holding BlacksmithHammer; zero clash with general play controls, #12729)
    internal static readonly InputAction BuildCyclePiece = new("build-cycle-piece", "Cycle build piece", KeyboardControl.KeyQ, ControllerButton.Button13)
    { Group = "Building", Sets = [Building] };

    internal static readonly InputAction BuildCycleMaterial = new("build-cycle-material", "Cycle build material", KeyboardControl.KeyZ, ControllerButton.Button15)
    { Group = "Building", Sets = [Building] };

    internal static readonly InputAction BuildUndo = new("build-undo", "Undo build", KeyboardControl.Backspace, ControllerButton.Button11)
    { Group = "Building", Sets = [Building] };

    /// <summary>Ready or put away the equipped weapon (#11308: moved from KeyX to KeyV to resolve KeyX clash).</summary>
    internal static readonly InputAction ReadyWeapon = new("ready-weapon", "Ready / Put away weapon", KeyboardControl.KeyV)
    { Group = "Combat", Sets = PlaySets };

    internal static readonly InputAction Cast = new("cast", "Cast formula", KeyboardControl.KeyC)
    { Group = "Combat", Sets = PlaySets };

    // Hotbar
    internal static readonly InputAction[] HotbarSlots =
    [
        new("hotbar-1", "Hotbar 1", KeyboardControl.Digit1) { Group = "Hotbar", Sets = NonCombatLabPlaySets },
        new("hotbar-2", "Hotbar 2", KeyboardControl.Digit2) { Group = "Hotbar", Sets = NonCombatLabPlaySets },
        new("hotbar-3", "Hotbar 3", KeyboardControl.Digit3) { Group = "Hotbar", Sets = NonCombatLabPlaySets },
        new("hotbar-4", "Hotbar 4", KeyboardControl.Digit4) { Group = "Hotbar", Sets = NonCombatLabPlaySets },
        new("hotbar-5", "Hotbar 5", KeyboardControl.Digit5) { Group = "Hotbar", Sets = PlaySets },
        new("hotbar-6", "Hotbar 6", KeyboardControl.Digit6) { Group = "Hotbar", Sets = PlaySets },
        new("hotbar-7", "Hotbar 7", KeyboardControl.Digit7) { Group = "Hotbar", Sets = PlaySets },
        new("hotbar-8", "Hotbar 8", KeyboardControl.Digit8) { Group = "Hotbar", Sets = PlaySets },
        new("hotbar-9", "Hotbar 9", KeyboardControl.Digit9) { Group = "Hotbar", Sets = PlaySets },
    ];

    internal static readonly InputAction[] CombatLabWeapons =
    [
        new("combat-weapon-1", "Combat Lab weapon 1", KeyboardControl.Digit1) { Group = "Combat", Sets = [CombatLab] },
        new("combat-weapon-2", "Combat Lab weapon 2", KeyboardControl.Digit2) { Group = "Combat", Sets = [CombatLab] },
        new("combat-weapon-3", "Combat Lab weapon 3", KeyboardControl.Digit3) { Group = "Combat", Sets = [CombatLab] },
        new("combat-weapon-4", "Combat Lab weapon 4", KeyboardControl.Digit4) { Group = "Combat", Sets = [CombatLab] },
    ];

    internal static readonly InputAction HotbarPrev = new("hotbar-prev", "Previous hotbar slot", default(ActionControl), ControllerButton.Button4)
    { Group = "Hotbar", Sets = PlaySets };

    internal static readonly InputAction HotbarNext = new("hotbar-next", "Next hotbar slot", default(ActionControl), ControllerButton.Button5)
    { Group = "Hotbar", Sets = PlaySets };

    /// <summary>Use chosen hotbar slot (#11308: KeyR / D-pad Up).</summary>
    internal static readonly InputAction HotbarUse = new("hotbar-use", "Use chosen hotbar slot", KeyboardControl.KeyR, ControllerButton.Button12)
    { Group = "Hotbar", Sets = PlaySets };

    // Menus & Command Radial (#11308: KeyX belongs solely to Command Radial)
    internal static readonly InputAction Radial = new("radial", "Command radial", KeyboardControl.KeyX, ControllerButton.Button3)
    { SecondKey = PointerButton.Middle, Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction RadialSelect = new("radial-select", "Command radial (Select)", default(ActionControl), ControllerButton.Button8)
    { Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction Pack = new("pack", "Pack & Gear", KeyboardControl.KeyI)
    { Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction Character = new("character", "Character & Status", KeyboardControl.KeyU)
    { Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction Fieldcraft = new("fieldcraft", "Fieldcraft", KeyboardControl.KeyK)
    { Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction Journal = new("journal", "Journal & Map", KeyboardControl.KeyM)
    { Group = "Menus", Sets = PlaySets };

    internal static readonly InputAction Pause = new("pause", "Pause", KeyboardControl.Escape, ControllerButton.Button9)
    { Group = "Menus", Sets = AllSets, FixedBecause = "Escape and the controller Menu button always open and close the menu." };

    /// <summary>Every action declared by Wandering, in menu order.</summary>
    internal static readonly InputAction[] All =
    [
        MoveForward, MoveBackward, MoveLeft, MoveRight,
        Jump, Crouch, Sprint, Climb, Impulse,
        Use,
        Primary, Aim, ReadyWeapon, Cast,
        ReloadFirearm, FirearmMelee, ToggleBayonet,
        BuildCyclePiece, BuildCycleMaterial, BuildUndo,
        .. HotbarSlots,
        .. CombatLabWeapons,
        HotbarPrev, HotbarNext, HotbarUse,
        Radial, RadialSelect, Pack, Character, Fieldcraft, Journal, Pause,
    ];

    /// <summary>Core actions that MUST remain active in every play context set (settled rule from #12724).</summary>
    internal static readonly InputAction[] RequiredInEveryPlaySet =
    [
        MoveForward, MoveBackward, MoveLeft, MoveRight,
        Jump, Crouch, Sprint,
        Use, Climb,
        Radial, RadialSelect, Pause,
        HotbarPrev, HotbarNext, HotbarUse,
        HotbarSlots[4], HotbarSlots[5], HotbarSlots[6], HotbarSlots[7], HotbarSlots[8],
    ];

    /// <summary>Chooses the active context set from current gameplay state.</summary>
    internal static string LiveSetFor(
        bool menuOpen,
        bool inCombatLab,
        bool aiming,
        bool climbing,
        bool aboard,
        bool swimming,
        bool building = false,
        bool firearm = false) =>
        menuOpen ? MenuOpen
        : inCombatLab ? CombatLab
        : building ? Building
        : aiming ? Aiming
        : firearm ? Firearm
        : climbing ? Climbing
        : aboard ? Boat
        : swimming ? Swimming
        : Afoot;

    /// <summary>Whether <paramref name="action"/> is live in <paramref name="set"/>.</summary>
    internal static bool IsLiveIn(InputAction action, string set) =>
        action.Sets is null || action.Sets.Count == 0 || action.Sets.Contains(set, StringComparer.Ordinal);
}
