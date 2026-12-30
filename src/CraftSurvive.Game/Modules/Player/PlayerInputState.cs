using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using Rusty.Engine;
using Rusty.Engine.Input;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Owns the product interpretation of physical input facts via the Engine's <see cref="PlayerControls"/>
/// and Wandering's single <see cref="WanderingControls"/> action catalog (#12727).
/// <para>
/// Fixes all five Wandering key faults:
/// <list type="bullet">
/// <item><c>KeyX</c> belongs solely to the Command Radial; weapon ready/stow is on <c>KeyV</c>.</item>
/// <item>Single-step/sub-step jumps are preserved via <see cref="PlayerControls.Happened"/> (<see cref="PlayerInputFrame.JumpPressed"/>).</item>
/// <item>Dual Shift / Ctrl keys and keyboard/controller buttons are tracked independently by <see cref="PlayerControls"/>.</item>
/// <item>All hardcoded prototype terrain-edit/build-mode controls are retired.</item>
/// <item><c>Use</c> (<c>KeyE</c>/<c>Button2</c>), <c>Climb</c> (<c>KeyF</c>/<c>Button14</c>), and <c>HotbarUse</c> (<c>KeyR</c>/<c>Button12</c>) preserve full Pressed/Held/Released edges.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class PlayerInputState : IDisposable
{
    private readonly PlayerControls controls;
    private float controllerMoveX;
    private float controllerMoveY;
    private float controllerLookX;
    private float controllerLookY;
    private Vector2 pendingLookDelta;
    private float mouseSpeed = 1f;
    private bool mouseInverted;
    private float stickSpeed = 1f;
    private bool stickInverted;
    private bool sticksSwapped;
    private float stickDeadzone = PlayerConstants.ControllerStickDeadzone;
    private bool crouchSwitchedOn;
    private bool sprintSwitchedOn;
    private bool aimSwitchedOn;
    private bool lastGameplayOnController;

    /// <summary>Wheel travel not yet a whole step, so a touchpad's many small scrolls make steps at a mouse's rate (#8605).</summary>
    private float wheelTravel;

    /// <summary>
    /// Returns true while <see cref="Things.WorldThingsModule"/>'s multi-use hold list is open (#13108 R13108-2):
    /// wheel, arrow up/down, and controller D-pad/bumper presses then step the hold list instead of the hotbar.
    /// </summary>
    internal Func<bool>? HoldListActive { get; set; }

    internal PlayerInputState(IEngineContext engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        controls = new PlayerControls(engine, WanderingControls.All);
        controls.Live(WanderingControls.Afoot);
    }

    /// <summary>Underlying Engine controls instance managing context sets, bindings, and ordered edges.</summary>
    internal PlayerControls Controls => controls;

    /// <summary>Currently active context set name.</summary>
    internal string LiveSet => controls.LiveSet ?? WanderingControls.Afoot;

    /// <summary>Whether the player most recently used a controller.</summary>
    internal bool OnController => controls.OnController;

    /// <summary>
    /// Last active gameplay input device (true = controller, false = keyboard/mouse) (#12646).
    /// Updated strictly on live gameplay <see cref="Consume"/> calls so menu clicks/focus never switch HUD prompts.
    /// </summary>
    internal bool LastGameplayOnController => lastGameplayOnController;

    /// <summary>Whether the player chose press-to-toggle (Switch) mode for Aim in the Engine Controls tab.</summary>
    internal bool IsAimSwitched => controls.IsSwitched(WanderingControls.Aim);

    /// <summary>Applies Engine look, stick, and deadzone choices from <see cref="Rusty.Engine.Options.PlayerOptions.Look"/> (#12646).</summary>
    internal void ApplyLookOptions(PlayerLookReadout look)
    {
        mouseSpeed = look.MouseSpeed > 0f ? look.MouseSpeed : 1f;
        mouseInverted = look.MouseInverted;
        stickSpeed = look.StickSpeed > 0f ? look.StickSpeed : 1f;
        stickInverted = look.StickInverted;
        sticksSwapped = look.SticksSwapped;
        stickDeadzone = look.StickDeadZone >= 0f
            ? Math.Clamp(look.StickDeadZone, 0f, 0.9f)
            : PlayerConstants.ControllerStickDeadzone;
    }

    /// <summary>Every action edge from the latest <see cref="Consume"/> call, in arrival order.</summary>
    internal ReadOnlySpan<ActionEvent> Happened => controls.Happened;

    /// <summary>Switches the active context set, keeping shared held actions and dropping inactive ones.</summary>
    internal void SetLiveSet(string set)
    {
        if (!string.Equals(controls.LiveSet, set, StringComparison.Ordinal))
        {
            controls.Live(set);
        }
    }

    /// <summary>
    /// The latest published player input frame. Atomically reset to <see cref="PlayerInputFrame.Neutral"/>
    /// whenever <see cref="Reset"/> runs (e.g., while anchored under <c>ObserverCamera</c>, map, or pause)
    /// so downstream systems never observe stale sprint or one-shot action requests (#11667 R11667-1).
    /// </summary>
    internal PlayerInputFrame LastFrame { get; private set; } = PlayerInputFrame.Neutral();

    /// <summary>
    /// Consumes look-only mouse pointer and controller right-stick input using real host-frame seconds
    /// while world simulation time is paused, keeping movement and gameplay actions cleared (#12728).
    /// </summary>
    internal (Vector2 MouseLookDelta, Vector2 ControllerLookDelta) ConsumeLookOnly(
        ReadOnlySpan<ProductInputEvent> events,
        float lookDeltaSeconds)
    {
        bool cleared = false;
        foreach (ProductInputEvent input in events)
        {
            if (input.Kind == InputEventKind.Clear)
            {
                ClearAnalogAndWheel();
                cleared = true;
                continue;
            }

            if (input.Kind == InputEventKind.PointerDelta)
            {
                pendingLookDelta += new Vector2(input.X, input.Y);
                continue;
            }

            if (input.Kind == InputEventKind.ControllerAxis)
            {
                ApplyControllerAxis(input.ControllerAxis, input.X);
            }
        }

        // Always drop held gameplay controls and toggles while world time is paused, preserving sustained look
        // stick axes across paused frames so controller turning never stalls (#12728 R12728-1).
        ClearGameplayHoldsPreservingLookAxes();
        if (cleared)
        {
            return (Vector2.Zero, Vector2.Zero);
        }

        Vector2 rawLookStick = sticksSwapped
            ? new Vector2(controllerMoveX, controllerMoveY)
            : new Vector2(controllerLookX, controllerLookY);
        Vector2 controllerLook = ApplyLookStickCurve(rawLookStick, stickDeadzone);
        if (stickInverted)
            controllerLook.Y = -controllerLook.Y;
        controllerLook *= stickSpeed;

        Vector2 mouseLook = new(pendingLookDelta.X * mouseSpeed, pendingLookDelta.Y * mouseSpeed * (mouseInverted ? -1f : 1f));
        Vector2 controllerLookDelta = controllerLook * (PlayerConstants.ControllerLookInputUnitsPerSecond * MathF.Max(0f, lookDeltaSeconds));
        pendingLookDelta = Vector2.Zero;
        if (controllerLookDelta != Vector2.Zero)
            lastGameplayOnController = true;
        else if (mouseLook != Vector2.Zero)
            lastGameplayOnController = false;
        return (mouseLook, controllerLookDelta);
    }

    internal PlayerInputFrame Consume(ReadOnlySpan<ProductInputEvent> events, float lookDeltaSeconds)
    {
        bool holdListActive = HoldListActive?.Invoke() == true;
        int hotbarSteps = 0;
        int holdListSteps = 0;
        List<ProductInputEvent>? filteredForControls = null;

        for (int i = 0; i < events.Length; i++)
        {
            ProductInputEvent input = events[i];
            if (input.Kind == InputEventKind.Clear)
            {
                ClearAnalogAndWheel();
                filteredForControls?.Add(input);
                continue;
            }

            if (input.Kind == InputEventKind.Wheel)
            {
                wheelTravel += input.Y;
                while (MathF.Abs(wheelTravel) >= PlayerConstants.WheelStep)
                {
                    int step = wheelTravel > 0f ? 1 : -1;
                    if (holdListActive)
                        holdListSteps += step;
                    else
                        hotbarSteps += step;
                    wheelTravel -= step * PlayerConstants.WheelStep;
                }

                filteredForControls?.Add(input);
                continue;
            }

            if (holdListActive && input.Kind == InputEventKind.Key && input.Edge == InputEdge.Pressed
                && input.Keyboard is KeyboardControl.ArrowUp or KeyboardControl.ArrowDown)
            {
                holdListSteps += input.Keyboard == KeyboardControl.ArrowUp ? -1 : 1;
                if (filteredForControls is null)
                {
                    filteredForControls = new List<ProductInputEvent>(events.Length);
                    for (int j = 0; j < i; j++) filteredForControls.Add(events[j]);
                }
                continue;
            }

            if (holdListActive && input.Kind == InputEventKind.ControllerButton && input.Edge == InputEdge.Pressed
                && input.ControllerButton is ControllerButton.Button12 or ControllerButton.Button13 or ControllerButton.Button4 or ControllerButton.Button5)
            {
                holdListSteps += input.ControllerButton is ControllerButton.Button12 or ControllerButton.Button4 ? -1 : 1;
                if (filteredForControls is null)
                {
                    filteredForControls = new List<ProductInputEvent>(events.Length);
                    for (int j = 0; j < i; j++) filteredForControls.Add(events[j]);
                }
                continue;
            }

            if (input.Kind == InputEventKind.PointerDelta)
            {
                pendingLookDelta += new Vector2(input.X, input.Y);
                filteredForControls?.Add(input);
                continue;
            }

            if (input.Kind == InputEventKind.ControllerAxis)
            {
                ApplyControllerAxis(input.ControllerAxis, input.X);
            }

            filteredForControls?.Add(input);
        }

        controls.Consume(filteredForControls is not null ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(filteredForControls) : events);
        lastGameplayOnController = controls.OnController;

        if (controls.IsSwitched(WanderingControls.Crouch))
        {
            if (controls.Pressed(WanderingControls.Crouch))
                crouchSwitchedOn = !crouchSwitchedOn;
        }
        else
        {
            crouchSwitchedOn = false;
        }

        if (controls.IsSwitched(WanderingControls.Sprint))
        {
            if (controls.Pressed(WanderingControls.Sprint))
                sprintSwitchedOn = !sprintSwitchedOn;
        }
        else
        {
            sprintSwitchedOn = false;
        }

        if (controls.IsSwitched(WanderingControls.Aim))
        {
            if (controls.Pressed(WanderingControls.Aim))
                aimSwitchedOn = !aimSwitchedOn;
        }
        else
        {
            aimSwitchedOn = false;
        }

        int hotbarPick = -1;
        int combatWeaponPick = -1;
        foreach (ActionEvent ev in controls.Happened)
        {
            if (ev.Edge != ActionEdge.Pressed)
                continue;

            if (ev.Action == WanderingControls.HotbarPrev)
            {
                hotbarSteps--;
                continue;
            }

            if (ev.Action == WanderingControls.HotbarNext)
            {
                hotbarSteps++;
                continue;
            }

            for (int i = 0; i < WanderingControls.HotbarSlots.Length; i++)
            {
                if (ev.Action == WanderingControls.HotbarSlots[i])
                {
                    hotbarPick = i;
                    break;
                }
            }

            for (int i = 0; i < WanderingControls.CombatLabWeapons.Length; i++)
            {
                if (ev.Action == WanderingControls.CombatLabWeapons[i])
                {
                    combatWeaponPick = i;
                    break;
                }
            }
        }

        Vector2 rawMoveStick = sticksSwapped
            ? new Vector2(controllerLookX, -controllerLookY)
            : new Vector2(controllerMoveX, -controllerMoveY);
        Vector2 rawLookStick = sticksSwapped
            ? new Vector2(controllerMoveX, controllerMoveY)
            : new Vector2(controllerLookX, controllerLookY);
        Vector2 controllerMove = ApplyRadialDeadzone(rawMoveStick, stickDeadzone);
        Vector2 controllerLook = ApplyLookStickCurve(rawLookStick, stickDeadzone);
        if (stickInverted)
            controllerLook.Y = -controllerLook.Y;
        controllerLook *= stickSpeed;

        Vector2 mouseLook = new(pendingLookDelta.X * mouseSpeed, pendingLookDelta.Y * mouseSpeed * (mouseInverted ? -1f : 1f));
        Vector2 controllerLookDelta = controllerLook * (PlayerConstants.ControllerLookInputUnitsPerSecond * MathF.Max(0f, lookDeltaSeconds));
        Vector2 keyboardMove = new(
            Axis(controls.Held(WanderingControls.MoveRight), controls.Held(WanderingControls.MoveLeft)),
            Axis(controls.Held(WanderingControls.MoveForward), controls.Held(WanderingControls.MoveBackward)));
        Vector2 planarIntent = Vector2.Clamp(keyboardMove + controllerMove, -Vector2.One, Vector2.One);

        bool crouchRequested = controls.IsSwitched(WanderingControls.Crouch)
            ? crouchSwitchedOn
            : controls.Held(WanderingControls.Crouch);
        if (sprintSwitchedOn && crouchRequested)
            sprintSwitchedOn = false;
        if (sprintSwitchedOn && planarIntent == Vector2.Zero && !controls.Pressed(WanderingControls.Sprint))
            sprintSwitchedOn = false;

        bool sprintRequested = controls.IsSwitched(WanderingControls.Sprint)
            ? sprintSwitchedOn
            : controls.Held(WanderingControls.Sprint);
        bool aimRequested = controls.IsSwitched(WanderingControls.Aim)
            ? aimSwitchedOn
            : controls.Held(WanderingControls.Aim);

        PlayerInputFrame frame = new(
            PlanarIntent: planarIntent,
            JumpHeld: controls.Held(WanderingControls.Jump),
            JumpPressed: controls.Pressed(WanderingControls.Jump),
            CrouchRequested: crouchRequested,
            SprintRequested: sprintRequested,
            ImpulseHeld: controls.Held(WanderingControls.Impulse),
            ImpulsePressed: controls.Pressed(WanderingControls.Impulse),
            LookDelta: mouseLook + controllerLookDelta,
            ClimbRequested: controls.Pressed(WanderingControls.Climb),
            ClimbHeld: controls.Held(WanderingControls.Climb),
            ClimbReleased: controls.Released(WanderingControls.Climb),
            HotbarPick: holdListActive ? -1 : hotbarPick,
            HotbarSteps: holdListActive ? 0 : hotbarSteps,
            HotbarUseRequested: !holdListActive && controls.Pressed(WanderingControls.HotbarUse),
            HotbarUseHeld: !holdListActive && controls.Held(WanderingControls.HotbarUse),
            HotbarUseReleased: controls.Released(WanderingControls.HotbarUse),
            UseRequested: controls.Pressed(WanderingControls.Use),
            UseHeld: controls.Held(WanderingControls.Use),
            UseReleased: controls.Released(WanderingControls.Use),
            PrimaryPressed: controls.Pressed(WanderingControls.Primary),
            PrimaryHeld: controls.Held(WanderingControls.Primary),
            PrimaryReleased: controls.Released(WanderingControls.Primary),
            SecondaryHeld: aimRequested,
            ReadyWeaponToggleRequested: controls.Pressed(WanderingControls.ReadyWeapon),
            CastRequested: controls.Pressed(WanderingControls.Cast),
            RadialRequested: controls.Pressed(WanderingControls.Radial) || controls.Pressed(WanderingControls.RadialSelect),
            CombatWeaponPick: combatWeaponPick,
            MouseLookDelta: mouseLook,
            ControllerLookDelta: controllerLookDelta,
            HoldListSteps: holdListSteps);

        pendingLookDelta = Vector2.Zero;
        LastFrame = frame;
        return frame;
    }

    /// <summary>Aligns switched sprint toggle state and <see cref="LastFrame"/> with authoritative controller sprint state (#13193).</summary>
    internal void SyncSwitchedSprint(bool active)
    {
        if (!controls.IsSwitched(WanderingControls.Sprint))
            return;
        sprintSwitchedOn = active;
        if (LastFrame.SprintRequested != active)
            LastFrame = LastFrame with { SprintRequested = active };
    }

    /// <summary>Drops held, queued, and published player input facts when gameplay yields input (map, pause, observer camera).</summary>
    internal void Reset()
    {
        ClearGameplayHoldsPreservingLookAxes();
        ClearAnalogAndWheel();
    }

    internal void ClearGameplayHoldsPreservingLookAxes()
    {
        controls.DropAll();
        wheelTravel = 0f;
        crouchSwitchedOn = false;
        sprintSwitchedOn = false;
        aimSwitchedOn = false;
        LastFrame = PlayerInputFrame.Neutral();
    }

    public void Dispose() => controls.Dispose();

    private void ClearAnalogAndWheel()
    {
        controllerMoveX = 0f;
        controllerMoveY = 0f;
        controllerLookX = 0f;
        controllerLookY = 0f;
        pendingLookDelta = Vector2.Zero;
        wheelTravel = 0f;
    }

    private void ApplyControllerAxis(ControllerAxis axis, float value)
    {
        switch (axis)
        {
            case ControllerAxis.Axis0:
                controllerMoveX = value;
                break;
            case ControllerAxis.Axis1:
                controllerMoveY = value;
                break;
            case ControllerAxis.Axis2:
                controllerLookX = value;
                break;
            case ControllerAxis.Axis3:
                controllerLookY = value;
                break;
        }
    }

    internal static Vector2 ApplyRadialDeadzone(Vector2 value) =>
        ApplyRadialDeadzone(value, PlayerConstants.ControllerStickDeadzone);

    internal static Vector2 ApplyRadialDeadzone(Vector2 value, float deadzone)
    {
        float inner = Math.Clamp(deadzone, 0f, PlayerConstants.ControllerStickOuterRadius - 1e-4f);
        return AnalogInput.ApplyRadialDeadzone(value, new RadialDeadzone(inner, PlayerConstants.ControllerStickOuterRadius, PlayerConstants.ControllerMoveCurveExponent));
    }

    /// <summary>Applies Engine <see cref="RadialDeadzone"/> with Wandering's smooth quadratic look response curve (#12728).</summary>
    internal static Vector2 ApplyLookStickCurve(Vector2 value, float deadzone)
    {
        float inner = Math.Clamp(deadzone, 0f, PlayerConstants.ControllerStickOuterRadius - 1e-4f);
        return AnalogInput.ApplyRadialDeadzone(value, new RadialDeadzone(inner, PlayerConstants.ControllerStickOuterRadius, PlayerConstants.ControllerLookCurveExponent));
    }

    private static float Axis(bool positive, bool negative) => positive == negative ? 0f : positive ? 1f : -1f;
}

internal readonly record struct PlayerInputFrame(
    Vector2 PlanarIntent,
    bool JumpHeld,
    bool JumpPressed,
    bool CrouchRequested,
    bool SprintRequested,
    bool ImpulseHeld,
    bool ImpulsePressed,
    Vector2 LookDelta,
    bool ClimbRequested,
    bool ClimbHeld,
    bool ClimbReleased,
    int HotbarPick,
    int HotbarSteps,
    bool HotbarUseRequested,
    bool HotbarUseHeld,
    bool HotbarUseReleased,
    bool UseRequested,
    bool UseHeld,
    bool UseReleased,
    bool PrimaryPressed = false,
    bool PrimaryHeld = false,
    bool PrimaryReleased = false,
    bool SecondaryHeld = false,
    bool ReadyWeaponToggleRequested = false,
    bool CastRequested = false,
    bool RadialRequested = false,
    int CombatWeaponPick = -1,
    Vector2 MouseLookDelta = default,
    Vector2 ControllerLookDelta = default,
    int HoldListSteps = 0)
{
    /// <summary>Whether this frame represents active sprinting (sprint held with non-zero movement intent).</summary>
    internal bool IsSprinting => SprintRequested && PlanarIntent != Vector2.Zero;

    /// <summary>
    /// Neutral published input frame carrying zero intent, no one-shot actions, and the <c>-1</c> no-hotbar-pick
    /// sentinel (#11667 R11667-1).
    /// </summary>
    internal static PlayerInputFrame Neutral() => new(
        PlanarIntent: Vector2.Zero,
        JumpHeld: false,
        JumpPressed: false,
        CrouchRequested: false,
        SprintRequested: false,
        ImpulseHeld: false,
        ImpulsePressed: false,
        LookDelta: Vector2.Zero,
        ClimbRequested: false,
        ClimbHeld: false,
        ClimbReleased: false,
        HotbarPick: -1,
        HotbarSteps: 0,
        HotbarUseRequested: false,
        HotbarUseHeld: false,
        HotbarUseReleased: false,
        UseRequested: false,
        UseHeld: false,
        UseReleased: false);
}
