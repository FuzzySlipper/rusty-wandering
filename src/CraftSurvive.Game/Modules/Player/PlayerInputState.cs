using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Moving;
using RustyWorlds.Pressing;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Owns the product interpretation of physical input facts via Engine <see cref="FpsInput"/>,
/// <see cref="PlayerControls"/>, shared <see cref="StickControl"/>, and Wandering's single
/// <see cref="WanderingControls"/> action catalog (#12727, #13264).
/// <para>
/// Routes controller stick movement, look, fine-aim slowdown, optional stick assistance gating,
/// once-per-update host-interval consumption, and independent two-way post-deadzone focus latches
/// through <see cref="StickControl"/> while leaving mouse <see cref="FpsInputFrame.PointerDelta"/>
/// free of stick curves, stick fine-aim slowdown, and stick assistance.
/// </para>
/// </summary>
internal sealed class PlayerInputState : IDisposable
{
    /// <summary>
    /// Physical stick bindings for <see cref="FpsInput"/>: keyboard movement/jump/crouch/sprint/use
    /// stay owned by <see cref="WanderingControls.All"/> (preserving Wandering's exact action names and
    /// dual Shift/Ctrl second keys) while <see cref="FpsInput"/> owns Engine look options, stick swap,
    /// dead zones, quadratic look curve, and <see cref="PlayerControls"/>.
    /// </summary>
    private static readonly FpsInputBindings StickBindings = new(
        ForwardKey: KeyboardControl.None,
        BackwardKey: KeyboardControl.None,
        RightKey: KeyboardControl.None,
        LeftKey: KeyboardControl.None,
        JumpKey: KeyboardControl.None,
        CrouchKey: KeyboardControl.None,
        SprintKey: KeyboardControl.None,
        UseKey: KeyboardControl.None,
        JumpButton: ControllerButton.None,
        CrouchButton: ControllerButton.None,
        SprintButton: ControllerButton.None,
        UseButton: ControllerButton.None,
        MoveHorizontalAxis: ControllerAxis.Axis0,
        MoveVerticalAxis: ControllerAxis.Axis1,
        LookHorizontalAxis: ControllerAxis.Axis2,
        LookVerticalAxis: ControllerAxis.Axis3,
        InvertMoveVerticalAxis: true);

    internal static readonly LookConfig PointerLookConfig = new(
        PlayerConstants.LookRadiansPerInputUnit,
        PlayerConstants.LookRadiansPerInputUnit,
        PlayerConstants.MinimumPitchRadians,
        PlayerConstants.MaximumPitchRadians,
        PlayerConstants.LookMaximumDeltaRadians,
        false,
        true,
        true);

    internal static readonly FpsInputConfig DefaultFpsConfig = new(
        StickBindings,
        MoveDeadzone: new RadialDeadzone(
            PlayerConstants.ControllerStickDeadzone,
            PlayerConstants.ControllerStickOuterRadius,
            PlayerConstants.ControllerMoveCurveExponent),
        LookDeadzone: new RadialDeadzone(
            PlayerConstants.ControllerStickDeadzone,
            PlayerConstants.ControllerStickOuterRadius,
            PlayerConstants.ControllerLookCurveExponent),
        PointerLookConfig: PointerLookConfig,
        ControllerHorizontalRadiansPerSecond: PlayerConstants.ControllerLookDegreesPerSecond * MathF.PI / 180f,
        ControllerVerticalRadiansPerSecond: PlayerConstants.ControllerLookDegreesPerSecond * MathF.PI / 180f,
        InvertControllerHorizontal: false,
        InvertControllerVertical: true)
    {
        FieldOfViewDegrees = (float)PlayerConstants.CameraFieldOfViewDegrees,
        MovesCamera = true,
    };

    /// <summary>Default stick tuning: neutral curves/scales until opted in, with stick assistance synced to AimHelp.</summary>
    internal static StickTuning DefaultStickTuning { get; } = new()
    {
        MoveCurveExponent = PlayerConstants.ControllerMoveCurveExponent,
        FineAimTurnScale = 1f,
        FineAimMoveScale = 1f,
        FineLookScale = 1f,
        AssistEnabled = PlayerConstants.AimHelpDefaultPercent > 0f,
        AssistWhileFineAiming = true,
    };

    private readonly IEngineContext engine;
    private readonly FpsInput fpsInput;
    private readonly StickControl stick;
    private readonly List<ProductInputEvent> filteredScratch = [];
    private PlayerLookReadout? lookOverride;
    private StickFrame lastStickFrame;
    private string? focusOwner;
    private Vector2 lastLookStick;
    private bool screenLookLatched;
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
        this.engine = engine;
        fpsInput = new FpsInput(engine, DefaultFpsConfig, WanderingControls.All);
        fpsInput.Controls.Live(WanderingControls.Afoot);
        stick = new StickControl(DefaultStickTuning);
    }

    /// <summary>Underlying Engine <see cref="FpsInput"/> owning physical sticks, options, and <see cref="PlayerControls"/>.</summary>
    internal FpsInput FpsInput => fpsInput;

    /// <summary>Underlying Engine controls instance managing context sets, bindings, and ordered edges.</summary>
    internal PlayerControls Controls => fpsInput.Controls;

    /// <summary>Shared <see cref="StickControl"/> managing focus ownership, per-stick latches, fine aim, and assistance gating.</summary>
    internal StickControl Stick => stick;

    /// <summary>Current stick/pointer focus owner.</summary>
    internal ControlFocus Focus => stick.Focus;

    /// <summary>Latest <see cref="StickFrame"/> produced by <see cref="StickControl.Consume"/>.</summary>
    internal StickFrame LastStickFrame => lastStickFrame;

    /// <summary>Post-deadzone, latch-protected screen navigation stick from the latest Screen slice (#13264 R13264-4).</summary>
    internal Vector2 ScreenStick =>
        stick.Focus == ControlFocus.Screen && !stick.MoveStickLatched
            ? lastStickFrame.ScreenStick
            : Vector2.Zero;

    /// <summary>Whether the look/right stick is suppressed on Screen/Map entry until returning to Engine rest (#13264 R13264-3).</summary>
    internal bool ScreenLookStickLatched => stick.Focus == ControlFocus.Screen && screenLookLatched;

    /// <summary>
    /// Post-deadzone, entry-latch-protected right/look stick for screens that bind right-stick controls
    /// (such as World Map waypoint steering and LB+right-stick orbit, #13264 R13264-3).
    /// </summary>
    internal Vector2 ScreenLookStick =>
        stick.Focus == ControlFocus.Screen && !screenLookLatched
            ? lastLookStick
            : Vector2.Zero;

    /// <summary>Optional developer toggle enabling stick fine-aim slowdown (0.45× stick turn, 1.0× mouse).</summary>
    internal bool FineAimOverride { get; set; }

    /// <summary>Currently active context set name.</summary>
    internal string LiveSet => Controls.LiveSet ?? WanderingControls.Afoot;

    /// <summary>Whether the player most recently used a controller.</summary>
    internal bool OnController => Controls.OnController;

    /// <summary>
    /// Last active gameplay input device (true = controller, false = keyboard/mouse) (#12646).
    /// Updated strictly on live gameplay <see cref="Consume"/> calls so menu clicks/focus never switch HUD prompts.
    /// </summary>
    internal bool LastGameplayOnController => lastGameplayOnController;

    /// <summary>Whether the player chose press-to-toggle (Switch) mode for Aim in the Engine Controls tab.</summary>
    internal bool IsAimSwitched => Controls.IsSwitched(WanderingControls.Aim);

    /// <summary>
    /// Applies Engine look, stick, and deadzone choices from <see cref="Rusty.Engine.Options.PlayerOptions.Look"/> (#12646).
    /// When <paramref name="look"/> matches live Engine <see cref="IPlayerOptionsService.ReadLook"/>, clears any
    /// synthetic test override so <see cref="FpsInput"/> reads Engine options directly.
    /// </summary>
    internal void ApplyLookOptions(PlayerLookReadout look)
    {
        PlayerLookReadout live = engine.PlayerOptions.ReadLook();
        lookOverride = look == live ? null : look;
    }

    /// <summary>Updates <see cref="StickTuning.AssistEnabled"/> without allocating when unchanged.</summary>
    internal void SetAssistEnabled(bool enabled)
    {
        if (stick.Tuning.AssistEnabled != enabled)
            stick.Tuning = stick.Tuning with { AssistEnabled = enabled };
    }

    /// <summary>Begins one host update so split event slices consume elapsed stick time at most once.</summary>
    internal void BeginUpdate(float hostSeconds) => stick.BeginUpdate(hostSeconds);

    /// <summary>
    /// Transitions input ownership to <paramref name="focus"/> through shared <see cref="StickControl.SetFocus"/>,
    /// dropping held triggers/guards/buffered early presses via <see cref="Presses.Lose"/> and maintaining independent
    /// two-way post-deadzone per-stick latches across <c>World &lt;-&gt; Screen</c> transitions.
    /// </summary>
    internal void SetFocus(ControlFocus focus, Presses? presses = null, string? ownerName = null)
    {
        ControlFocus previous = stick.Focus;
        string? previousOwner = focusOwner;
        string? nextOwner = focus == ControlFocus.World ? null : ownerName;
        bool focusChanged = focus != previous
            || (focus == ControlFocus.Screen && !string.Equals(previousOwner, nextOwner, StringComparison.Ordinal));
        stick.SetFocus(focus, fpsInput, presses, ownerName);
        focusOwner = nextOwner;
        if (focusChanged)
        {
            // Invalidate any cached World movement vector immediately on focus/owner transition so the opening
            // radial, journal, or map projection never leaks a pre-entry stick deflection before Screen consumes (#13264 R13264-4).
            lastStickFrame = lastStickFrame with { ScreenStick = Vector2.Zero };
            if (focus == ControlFocus.Screen)
            {
                // Independently latch a held right/look stick on Screen/Map entry until it returns to rest (#13264 R13264-3).
                lastLookStick = ReadPostDeadzoneLookStick();
                screenLookLatched = lastLookStick.LengthSquared() > 1e-8f;
            }
            else
            {
                screenLookLatched = false;
                if (focus == ControlFocus.Suspended
                    || (focus == ControlFocus.World && previous is ControlFocus.ExternalView or ControlFocus.Suspended))
                {
                    lastLookStick = Vector2.Zero;
                }
            }
        }
        if (focus != ControlFocus.World)
        {
            ClearGameplayHoldsPreservingLookAxes();
        }
    }

    /// <summary>Every action edge from the latest <see cref="Consume"/> call, in arrival order.</summary>
    internal ReadOnlySpan<ActionEvent> Happened => Controls.Happened;

    /// <summary>Switches the active context set, keeping shared held actions and dropping inactive ones.</summary>
    internal void SetLiveSet(string set)
    {
        if (!string.Equals(Controls.LiveSet, set, StringComparison.Ordinal))
        {
            Controls.Live(set);
        }
    }

    /// <summary>
    /// The latest published player input frame. Atomically reset to <see cref="PlayerInputFrame.Neutral"/>
    /// whenever <see cref="Reset"/> or non-world focus runs so downstream systems never observe stale sprint
    /// or one-shot action requests (#11667 R11667-1).
    /// </summary>
    internal PlayerInputFrame LastFrame { get; private set; } = PlayerInputFrame.Neutral();

    private bool ShouldPreserveLatchOnClear(in ProductInputEvent ev) =>
        ev.Kind == InputEventKind.Clear
        && ev.ClearReason is InputClearReason.InteractionModeLoss or InputClearReason.PointerLockLoss
        && (stick.Focus == ControlFocus.Screen || stick.MoveStickLatched || stick.LookStickLatched || screenLookLatched);

    private ReadOnlySpan<ProductInputEvent> FilterModeLossClears(
        ReadOnlySpan<ProductInputEvent> events,
        out bool droppedModeLossClear)
    {
        droppedModeLossClear = false;
        bool usingFiltered = false;
        for (int i = 0; i < events.Length; i++)
        {
            ProductInputEvent ev = events[i];
            if (ShouldPreserveLatchOnClear(in ev))
            {
                droppedModeLossClear = true;
                if (!usingFiltered)
                {
                    usingFiltered = true;
                    filteredScratch.Clear();
                    for (int j = 0; j < i; j++) filteredScratch.Add(events[j]);
                }
                continue;
            }

            if (usingFiltered) filteredScratch.Add(ev);
        }

        return usingFiltered
            ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(filteredScratch)
            : events;
    }

    /// <summary>
    /// Consumes input while focus is non-world (<see cref="ControlFocus.Screen"/>, <see cref="ControlFocus.ExternalView"/>,
    /// or <see cref="ControlFocus.Suspended"/>) so <see cref="StickControl"/> tracks live post-deadzone stick deflections
    /// and updates two-way latches cleanly without leaking world movement or look.
    /// </summary>
    internal StickFrame ConsumeNonWorld(ReadOnlySpan<ProductInputEvent> events, float hostSeconds, bool worldHeld = false)
    {
        ReadOnlySpan<ProductInputEvent> toConsume = FilterModeLossClears(events, out bool droppedModeLossClear);
        if (droppedModeLossClear)
            ClearGameplayHoldsPreservingLookAxes();
        stick.BeginUpdate(hostSeconds);
        lastStickFrame = stick.Consume(fpsInput, toConsume, consumeInterval: true, fineAim: false, worldHeld: worldHeld);
        if (lastStickFrame.FocusCleared)
        {
            wheelTravel = 0f;
            lastLookStick = Vector2.Zero;
            screenLookLatched = false;
        }
        else
        {
            lastLookStick = ReadPostDeadzoneLookStick();
            if (screenLookLatched && lastLookStick.LengthSquared() <= 1e-8f)
                screenLookLatched = false;
        }
        LastFrame = PlayerInputFrame.Neutral();
        return lastStickFrame;
    }

    /// <summary>
    /// Consumes look-only mouse pointer and controller right-stick input using real host-frame seconds
    /// while world simulation time is paused, keeping movement and gameplay actions cleared while preserving
    /// sustained look stick axes (#12728 R12728-1, #13264).
    /// </summary>
    internal (Vector2 MouseLookDelta, Vector2 ControllerLookDelta) ConsumeLookOnly(
        ReadOnlySpan<ProductInputEvent> events,
        float lookDeltaSeconds,
        bool fineAim = false)
    {
        ReadOnlySpan<ProductInputEvent> toConsume = FilterModeLossClears(events, out bool droppedModeLossClear);
        if (droppedModeLossClear)
            ClearGameplayHoldsPreservingLookAxes();
        stick.BeginUpdate(MathF.Max(0f, lookDeltaSeconds));
        StickFrame sf = stick.Consume(fpsInput, toConsume, consumeInterval: true, fineAim: fineAim || FineAimOverride, worldHeld: true);
        lastStickFrame = sf;
        if (sf.FocusCleared)
        {
            lastLookStick = Vector2.Zero;
            screenLookLatched = false;
        }
        else
        {
            lastLookStick = ReadPostDeadzoneLookStick();
        }

        // Always drop held gameplay controls and toggles while world time is paused, preserving sustained look
        // stick axes across paused frames so controller turning never stalls (#12728 R12728-1).
        ClearGameplayHoldsPreservingLookAxes();
        if (sf.FocusCleared)
        {
            return (Vector2.Zero, Vector2.Zero);
        }

        (Vector2 mouseLook, Vector2 controllerLookDelta) = ProjectLookDeltas(in sf, sf.IntervalConsumed);
        if (controllerLookDelta != Vector2.Zero)
            lastGameplayOnController = true;
        else if (mouseLook != Vector2.Zero)
            lastGameplayOnController = false;
        return (mouseLook, controllerLookDelta);
    }

    internal PlayerInputFrame Consume(
        ReadOnlySpan<ProductInputEvent> events,
        float lookDeltaSeconds,
        bool fineAim = false,
        bool worldHeld = false,
        bool beginUpdate = true)
    {
        bool holdListActive = HoldListActive?.Invoke() == true;
        int hotbarSteps = 0;
        int holdListSteps = 0;
        bool usingFiltered = false;

        bool droppedModeLossClear = false;

        for (int i = 0; i < events.Length; i++)
        {
            ProductInputEvent input = events[i];
            if (input.Kind == InputEventKind.Clear)
            {
                wheelTravel = 0f;
                if (ShouldPreserveLatchOnClear(in input))
                {
                    droppedModeLossClear = true;
                    if (!usingFiltered)
                    {
                        usingFiltered = true;
                        filteredScratch.Clear();
                        for (int j = 0; j < i; j++) filteredScratch.Add(events[j]);
                    }
                    continue;
                }
                if (usingFiltered) filteredScratch.Add(input);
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

                if (usingFiltered) filteredScratch.Add(input);
                continue;
            }

            if (holdListActive && input.Kind == InputEventKind.Key && input.Edge == InputEdge.Pressed
                && input.Keyboard is KeyboardControl.ArrowUp or KeyboardControl.ArrowDown)
            {
                holdListSteps += input.Keyboard == KeyboardControl.ArrowUp ? -1 : 1;
                if (!usingFiltered)
                {
                    usingFiltered = true;
                    filteredScratch.Clear();
                    for (int j = 0; j < i; j++) filteredScratch.Add(events[j]);
                }
                continue;
            }

            if (holdListActive && input.Kind == InputEventKind.ControllerButton && input.Edge == InputEdge.Pressed
                && input.ControllerButton is ControllerButton.Button12 or ControllerButton.Button13 or ControllerButton.Button4 or ControllerButton.Button5)
            {
                holdListSteps += input.ControllerButton is ControllerButton.Button12 or ControllerButton.Button4 ? -1 : 1;
                if (!usingFiltered)
                {
                    usingFiltered = true;
                    filteredScratch.Clear();
                    for (int j = 0; j < i; j++) filteredScratch.Add(events[j]);
                }
                continue;
            }

            if (usingFiltered) filteredScratch.Add(input);
        }

        ReadOnlySpan<ProductInputEvent> toConsume = usingFiltered
            ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(filteredScratch)
            : events;

        if (droppedModeLossClear)
            ClearGameplayHoldsPreservingLookAxes();

        if (beginUpdate)
            stick.BeginUpdate(MathF.Max(0f, lookDeltaSeconds));

        StickFrame sf = stick.Consume(
            fpsInput,
            toConsume,
            consumeInterval: true,
            fineAim: fineAim || FineAimOverride,
            worldHeld: worldHeld);
        lastStickFrame = sf;

        if (sf.FocusCleared)
        {
            wheelTravel = 0f;
            lastLookStick = Vector2.Zero;
            screenLookLatched = false;
            crouchSwitchedOn = false;
            sprintSwitchedOn = false;
            aimSwitchedOn = false;
        }
        else
        {
            lastLookStick = ReadPostDeadzoneLookStick();
        }

        PlayerControls controls = Controls;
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

        Vector2 controllerMove = sf.Focus == ControlFocus.World
            ? ProjectStickMovement(in sf)
            : Vector2.Zero;
        Vector2 keyboardMove = sf.Focus == ControlFocus.World
            ? new Vector2(
                Axis(controls.Held(WanderingControls.MoveRight), controls.Held(WanderingControls.MoveLeft)),
                Axis(controls.Held(WanderingControls.MoveForward), controls.Held(WanderingControls.MoveBackward)))
            : Vector2.Zero;
        Vector2 planarIntent = Vector2.Clamp(keyboardMove + controllerMove, -Vector2.One, Vector2.One);

        (Vector2 mouseLook, Vector2 controllerLookDelta) = sf.Focus == ControlFocus.World
            ? ProjectLookDeltas(in sf, sf.IntervalConsumed)
            : (Vector2.Zero, Vector2.Zero);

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

        LastFrame = frame;
        return frame;
    }

    /// <summary>Aligns switched sprint toggle state and <see cref="LastFrame"/> with authoritative controller sprint state (#13193).</summary>
    internal void SyncSwitchedSprint(bool active)
    {
        if (!Controls.IsSwitched(WanderingControls.Sprint))
            return;
        sprintSwitchedOn = active;
        if (LastFrame.SprintRequested != active)
            LastFrame = LastFrame with { SprintRequested = active };
    }

    /// <summary>Drops held, queued, and published player input facts when gameplay yields input (map, pause, observer camera).</summary>
    internal void Reset()
    {
        ClearGameplayHoldsPreservingLookAxes();
        stick.Reset(fpsInput);
        focusOwner = null;
        lastLookStick = Vector2.Zero;
        screenLookLatched = false;
        lastStickFrame = default;
    }

    internal void ClearGameplayHoldsPreservingLookAxes()
    {
        Controls.DropAll();
        wheelTravel = 0f;
        crouchSwitchedOn = false;
        sprintSwitchedOn = false;
        aimSwitchedOn = false;
        LastFrame = PlayerInputFrame.Neutral();
    }

    public void Dispose() => fpsInput.Dispose();

    private Vector2 ReadPostDeadzoneLookStick()
    {
        PlayerLookReadout live = lookOverride ?? engine.PlayerOptions.ReadLook();
        float deadzone = lookOverride is not null
            ? (live.StickDeadZone >= 0f ? Math.Clamp(live.StickDeadZone, 0f, 0.9f) : PlayerConstants.ControllerStickDeadzone)
            : (live.StickDeadZone > 0f ? Math.Clamp(live.StickDeadZone, 0f, 0.9f) : PlayerConstants.ControllerStickDeadzone);
        Vector2 rawLook = live.SticksSwapped
            ? new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis0), fpsInput.Physical.Axis(ControllerAxis.Axis1))
            : new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis2), fpsInput.Physical.Axis(ControllerAxis.Axis3));
        return ApplyRadialDeadzone(rawLook, deadzone);
    }

    private Vector2 ProjectStickMovement(in StickFrame sf)
    {
        if (lookOverride is not PlayerLookReadout ov)
            return sf.WorldMovement;

        if (sf.MoveLatched)
            return Vector2.Zero;

        float deadzone = ov.StickDeadZone >= 0f
            ? Math.Clamp(ov.StickDeadZone, 0f, 0.9f)
            : PlayerConstants.ControllerStickDeadzone;
        Vector2 rawMove = ov.SticksSwapped
            ? new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis2), -fpsInput.Physical.Axis(ControllerAxis.Axis3))
            : new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis0), -fpsInput.Physical.Axis(ControllerAxis.Axis1));
        return ApplyRadialDeadzone(rawMove, deadzone);
    }

    private (Vector2 MouseLookDelta, Vector2 ControllerLookDelta) ProjectLookDeltas(in StickFrame sf, float dt)
    {
        if (lookOverride is PlayerLookReadout ov)
        {
            float ms = ov.MouseSpeed > 0f ? ov.MouseSpeed : 1f;
            float ss = ov.StickSpeed > 0f ? ov.StickSpeed : 1f;
            float dz = ov.StickDeadZone >= 0f
                ? Math.Clamp(ov.StickDeadZone, 0f, 0.9f)
                : PlayerConstants.ControllerStickDeadzone;
            Vector2 rawLook = ov.SticksSwapped
                ? new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis0), fpsInput.Physical.Axis(ControllerAxis.Axis1))
                : new Vector2(fpsInput.Physical.Axis(ControllerAxis.Axis2), fpsInput.Physical.Axis(ControllerAxis.Axis3));
            Vector2 curved = sf.LookLatched ? Vector2.Zero : ApplyLookStickCurve(rawLook, dz);
            if (ov.StickInverted) curved.Y = -curved.Y;
            curved *= ss;
            Vector2 mouseOv = new(sf.PointerDelta.X * ms, sf.PointerDelta.Y * ms * (ov.MouseInverted ? -1f : 1f));
            Vector2 stickOv = curved * (PlayerConstants.ControllerLookInputUnitsPerSecond * MathF.Max(0f, dt));
            return (mouseOv, stickOv);
        }

        PlayerLookReadout live = engine.PlayerOptions.ReadLook();
        float mouseSpeed = live.MouseSpeed > 0f ? live.MouseSpeed : 1f;
        Vector2 mouse = new(sf.PointerDelta.X * mouseSpeed, sf.PointerDelta.Y * mouseSpeed * (live.MouseInverted ? -1f : 1f));
        Vector2 controllerUnits = sf.StickLookRadians / PlayerConstants.LookRadiansPerInputUnit;
        if (live.StickInverted) controllerUnits.Y = -controllerUnits.Y;
        return (mouse, controllerUnits);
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
