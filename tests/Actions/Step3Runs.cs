using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Step 3 (#12646) focused verification runs covering:
/// 1. Every Wandering product option (viewDistance, groundCover, weatherEffects) and Engine option part
///    (fieldOfView, cameraMotion, interfaceSize, mouse/stick look, deadzone, sound volumes, video/lighting)
///    declared on Engine PlayerOptions and applying immediately to live product state.
/// 2. Mouse speed/inversion, stick swap, and Hold-or-Switch (Crouch, Sprint, Aim) options.
/// 3. Key rebinding via PlayerControls taking effect immediately in live play and dynamic Controls.Label prompts.
/// 4. Prompt device following the last active gameplay device (PlayerControls.OnController) rather than menu focus.
/// </summary>
internal static class Step3Runs
{
    private const float StepDt = 1f / 60f;

    internal static void OptionsAndLiveApply()
    {
        using ProductHarness harness = new();

        // 1. Every expected product and Engine option is present in PlayerOptions.All.
        HashSet<string> ids = [];
        harness.Call(p =>
        {
            foreach (var entry in p.ProbeOptions.EngineOptions.All.Span)
                ids.Add(entry.Name);
        });

        string[] required =
        [
            "viewDistance", "groundCover", "seaWaves", "weatherEffects", "valleyFog",
            "fieldOfView", "cameraMotion", "interfaceSize",
            "mouseSpeed", "mouseInverted",
            "stickSpeed", "stickInverted", "sticksSwapped", "stickDeadZone",
            "soundVolume", "musicVolume", "effectsVolume", "ambienceVolume", "interfaceVolume",
        ];
        foreach (string id in required)
        {
            Check.That(ids.Contains(id), $"Engine PlayerOptions exposes '{id}' (#12646)");
        }

        // 2. Changing product and Engine options updates live product state on the very next update.
        harness.Call(p =>
        {
            Check.That(p.ProbeOptions.TryChange("viewDistance", "8", out _), "viewDistance accepts 8");
            Check.That(p.ProbeOptions.TryChange("groundCover", "192", out _), "groundCover accepts 192");
            Check.That(p.ProbeOptions.TryChange("seaWaves", "false", out _), "seaWaves accepts false (#12715)");
            Check.That(p.ProbeOptions.TryChange("weatherEffects", "25", out _), "weatherEffects accepts 25");
            Check.That(p.ProbeOptions.TryChange("valleyFog", "0", out _), "valleyFog accepts 0 (turns dawn valley fog off)");
            Check.That(p.ProbeOptions.TryChange("fieldOfView", "90", out _), "fieldOfView accepts 90");
            Check.That(p.ProbeOptions.TryChange("cameraMotion", "0", out _), "cameraMotion accepts 0");
            Check.That(!p.ProbeOptions.TryChange("viewDistance", "far", out _), "non-numeric viewDistance is refused");
            Check.That(!p.ProbeOptions.TryChange("nonexistentOption", "1", out _), "unknown option id is refused");
        });
        harness.Update();

        harness.Call(p =>
        {
            Check.Equal(8, p.ProbeTerrain.ViewDistanceChunks, "TerrainWorld.ViewDistanceChunks updates live from PlayerOptions");
            Check.Equal(192, p.ProbeTerrain.GroundCoverMetres, "TerrainWorld.GroundCoverMetres updates live from PlayerOptions");
            Check.That(!p.ProbeTerrain.SeaWavesEnabled && !p.ProbeTerrain.Ocean.IsActive, "TerrainWorld.SeaWavesEnabled disables engine.Ocean live (#12715)");
            Check.That(p.ProbeOptions.TryChange("seaWaves", "true", out _), "seaWaves restores to true (#12715)");
            Check.Equal(25, p.ProbeOptions.WeatherEffectsPercent, "WeatherEffectsPercent updates live from PlayerOptions");
            Check.Equal(0, p.ProbeOptions.ValleyFogPercent, "ValleyFogPercent updates live from PlayerOptions (0 disables dawn valley fog)");
            Check.Equal(90d, p.ProbePlayer.FieldOfViewDegrees, "PlayerController.FieldOfViewDegrees updates live from PlayerOptions");
            Check.Equal(0f, p.ProbeOptions.CameraMotion, "CameraMotion updates live from PlayerOptions");
            Check.That(p.ProbeOptions.TryChange("viewDistance", "99", out _), "Engine PlayerOptions clamps out-of-range numeric range inputs");
            Check.Equal(16, p.ProbeOptions.ViewDistanceChunks, "out-of-range viewDistance=99 clamps to maximum 16");
        });

        // 3. Mouse speed, mouse inversion, and stick swap apply to PlayerInputState.
        harness.Call(p =>
        {
            PlayerInputState input = p.ProbePlayer.InputState;
            input.ApplyLookOptions(new PlayerLookReadout(
                MouseSpeed: 2f,
                MouseInverted: true,
                StickSpeed: 1f,
                StickInverted: false,
                SticksSwapped: true,
                StickDeadZone: 0.18f,
                FieldOfViewDegrees: 70f,
                CameraMotion: 1f));
            PlayerInputFrame scaled = input.Consume([InputEvents.PointerDelta(10f, 4f)], StepDt);
            Check.Equal(20f, scaled.LookDelta.X, "mouseSpeed=2x doubles horizontal mouse delta (#12646)");
            Check.Equal(-8f, scaled.LookDelta.Y, "mouseInverted=true negates and scales vertical mouse delta (#12646)");

            // With sticksSwapped=true, Axis2/Axis3 drive PlanarIntent instead of look.
            PlayerInputFrame swapped = input.Consume(
            [
                InputEvents.ControllerAxis(ControllerAxis.Axis2, 1f),
                InputEvents.ControllerAxis(ControllerAxis.Axis3, 0f),
            ], StepDt);
            Check.That(swapped.PlanarIntent.X > 0.9f, "sticksSwapped=true routes right stick (Axis2) to movement (#12646)");
            input.Reset();
            input.ApplyLookOptions(p.ProbeOptions.Look);
        });

        // 4. Hold-or-Switch mode on Crouch and Sprint via PlayerControls.TrySwitch.
        harness.Call(p =>
        {
            PlayerInputState input = p.ProbePlayer.InputState;
            Check.That(input.Controls.TrySwitch("crouch", true, out string crouchRefusal), $"crouch switches to toggle mode ({crouchRefusal})");
            Check.That(input.Controls.TrySwitch("sprint", true, out string sprintRefusal), $"sprint switches to toggle mode ({sprintRefusal})");

            // Tap+release ControlLeft -> crouch toggles ON and stays ON across idle frames until tapped again.
            PlayerInputFrame crouchOn = input.Consume(
            [
                InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released),
            ], StepDt);
            Check.That(crouchOn.CrouchRequested, "switched crouch toggles ON on tap (#12646)");
            PlayerInputFrame crouchHeld = input.Consume([], StepDt);
            Check.That(crouchHeld.CrouchRequested, "switched crouch stays ON without holding key (#12646)");
            PlayerInputFrame crouchOff = input.Consume(
            [
                InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released),
            ], StepDt);
            Check.That(!crouchOff.CrouchRequested, "second switched crouch tap toggles OFF (#12646)");

            // Tap+release ShiftLeft while holding W -> sprint stays ON across subsequent W frames.
            input.Consume([InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed)], StepDt);
            PlayerInputFrame sprintOn = input.Consume(
            [
                InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released),
            ], StepDt);
            Check.That(sprintOn.SprintRequested, "switched sprint toggles ON on tap while moving (#12646)");
            PlayerInputFrame sprintStay = input.Consume([InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held)], StepDt);
            Check.That(sprintStay.SprintRequested, "switched sprint stays ON while moving (#12646)");
            PlayerInputFrame sprintStop = input.Consume([InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released)], StepDt);
            Check.That(!sprintStop.SprintRequested, "switched sprint clears cleanly when movement stops (#12646)");

            // Restore Hold defaults cleanly.
            Check.That(input.Controls.TrySwitch("crouch", false, out _), "crouch restores to Hold mode");
            Check.That(input.Controls.TrySwitch("sprint", false, out _), "sprint restores to Hold mode");
            input.Reset();
        });
    }

    internal static void RebindingAndDynamicPrompts()
    {
        using ProductHarness harness = new();

        int useCalls = 0;
        bool prevUseDown = false;
        harness.Call(p =>
        {
            Action<bool, float, Vector3, Vector3, Func<IReadOnlyList<UseOffer>>>? inner = p.ProbePlayer.OnUseKeyStep;
            p.ProbePlayer.OnUseKeyStep = (down, dt, eyes, fwd, gather) =>
            {
                if (down && !prevUseDown) useCalls++;
                prevUseDown = down;
                inner?.Invoke(down, dt, eyes, fwd, gather);
            };
            p.ProbeUi.PublishDungeon(new DungeonUiFacts("outside", 0, "Old Crypt", true, false, ""));
        });

        // 1. Default Use key is E (keyboard) / X (controller) in Controls.Label and projection prompt.
        harness.Update();
        harness.Call(p =>
        {
            Check.Equal("E", p.ProbePlayer.ActionLabel(WanderingControls.Use, false), "default keyboard Use label is E");
            Check.Equal("X", p.ProbePlayer.ActionLabel(WanderingControls.Use, true), "default controller Use label is X");
        });
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "keyboard", expectedKb: "E", expectedPad: "X", expectedActive: "E");

        // 2. Rebind Use from E -> G: takes effect immediately in both Controls.Label, prompt projection, and live input!
        harness.Call(p =>
        {
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("use", "key-g", PlayerBindingClash.Refuse, out string refusal),
                $"rebind Use to key-g succeeds ({refusal})");
        });
        harness.Update();
        harness.Call(p => Check.Equal("G", p.ProbePlayer.ActionLabel(WanderingControls.Use, false), "rebound keyboard Use label updates to G (#12646)"));
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "keyboard", expectedKb: "G", expectedPad: "X", expectedActive: "G");

        // Old key E no longer triggers Use; rebound key G triggers Use immediately!
        harness.Update(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
        Check.Equal(0, useCalls, "old KeyE no longer triggers Use after rebinding to KeyG (#12646)");
        harness.Update(InputEvents.Key(KeyboardControl.KeyG, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyG, InputEdge.Released));
        Check.Equal(1, useCalls, "rebound KeyG triggers Use immediately in live play (#12646)");

        // 2b. Rebinding Use to KeyI clashes with Pack (registered in WanderingControls, #12646 R12646-4).
        harness.Call(p =>
        {
            Check.Equal("I", p.ProbePlayer.ActionLabel(WanderingControls.Pack, false), "Pack defaults to I (#12646 R12646-4)");
            Check.Equal("U", p.ProbePlayer.ActionLabel(WanderingControls.Character, false), "Character defaults to U");
            Check.Equal("K", p.ProbePlayer.ActionLabel(WanderingControls.Fieldcraft, false), "Fieldcraft defaults to K");
            Check.Equal("M", p.ProbePlayer.ActionLabel(WanderingControls.Journal, false), "Journal defaults to M");
            Check.That(!p.ProbePlayer.InputState.Controls.TryBind("use", "key-i", PlayerBindingClash.Refuse, out string clashRefusal),
                "Refuse mode blocks binding Use to I while Pack holds I (#12646 R12646-4)");
            Check.That(clashRefusal.Contains("Pack", StringComparison.OrdinalIgnoreCase),
                $"clash refusal names Pack (got: '{clashRefusal}')");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("use", "key-i", PlayerBindingClash.Take, out string takeRefusal),
                $"Take mode lets Use claim I from Pack ({takeRefusal})");
        });
        harness.Update();
        harness.Call(p =>
        {
            Check.Equal("I", p.ProbePlayer.ActionLabel(WanderingControls.Use, false), "Use now holds I after Take");
            Check.Equal(string.Empty, p.ProbePlayer.ActionLabel(WanderingControls.Pack, false), "Pack is unbound after Use takes I (#12646 R12646-4)");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("use", "key-g", PlayerBindingClash.Refuse, out string rebindBack),
                $"rebind Use back to key-g ({rebindBack})");
        });
        harness.Update();

        // 2c. Combat Lab console button prompts reflect live rebound Use key without retaining 'Press E ·' (#12646 R12646-3),
        // and when Use's keyboard slot is cleared (or both slots cleared), never fall back to 'E' (#12646 R12646-6).
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            Check.Equal(7, room.Blueprint.Buttons.Count, "Combat Lab has 7 console buttons");
            foreach (DebugRoomButton btn in room.Blueprint.Buttons)
            {
                string prompt = p.ProbeCombat.FormatPrompt(btn, room);
                Check.That(!prompt.Contains("Press E", StringComparison.Ordinal),
                    $"Combat Lab button '{btn.Id}' prompt must not retain hardcoded 'Press E' (got: '{prompt}')");
                Check.That(prompt.StartsWith("G · ", StringComparison.Ordinal),
                    $"Combat Lab button '{btn.Id}' prompt reflects rebound Use key 'G · ' (got: '{prompt}')");
            }

            // Clear Use's keyboard slot while controller slot 'X' remains bound: must show 'X · ', never 'E · ' (#12646 R12646-6).
            Check.That(p.ProbePlayer.InputState.Controls.TryUnbind("use", "key-g", out string unbindKb),
                $"unbind Use keyboard key-g succeeds ({unbindKb})");
        });
        harness.Update();
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            foreach (DebugRoomButton btn in room.Blueprint.Buttons)
            {
                string prompt = p.ProbeCombat.FormatPrompt(btn, room);
                Check.That(!prompt.StartsWith("E · ", StringComparison.Ordinal) && !prompt.Contains("Press E", StringComparison.Ordinal),
                    $"Combat Lab button '{btn.Id}' must not advertise 'E' when keyboard Use is unbound (got: '{prompt}')");
                Check.That(prompt.StartsWith("X · ", StringComparison.Ordinal),
                    $"Combat Lab button '{btn.Id}' falls back to available controller binding 'X · ' (got: '{prompt}')");
            }

            // Clear controller slot 'button-2' too -> both slots unbound -> must show 'Unbound · ', never 'E · ' (#12646 R12646-6).
            Check.That(p.ProbePlayer.InputState.Controls.TryUnbind("use", "button-2", out string unbindPad),
                $"unbind Use controller button-2 succeeds ({unbindPad})");
        });
        harness.Update();
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            foreach (DebugRoomButton btn in room.Blueprint.Buttons)
            {
                string prompt = p.ProbeCombat.FormatPrompt(btn, room);
                Check.That(prompt.StartsWith("Unbound · ", StringComparison.Ordinal),
                    $"Combat Lab button '{btn.Id}' shows 'Unbound · ' when Use has no bindings (got: '{prompt}')");
            }
        });
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "keyboard", expectedKb: "", expectedPad: "", expectedActive: "Unbound");
        harness.Call(p =>
        {
            // Restore Use to key-g + button-2 for remaining Step 3 checks, and return to ClimbHall.
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("use", "key-g", PlayerBindingClash.Refuse, out _), "restore Use key-g");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("use", "button-2", PlayerBindingClash.Refuse, out _), "restore Use button-2");
            p.ProbePlayer.EnterDebugRoom(Stage.ClimbHall);
        });
        harness.Update();

        // 2d. Screen shortcuts (Pack/Character/Fieldcraft/Journal) route keyboard, mouse button, AND controller button through
        // shared WanderingActions in live gameplay, updating on remap and stopping when cleared (#12646 R12646-7).
        // Step 5 (#12729) assigns Button11/Button13 to Building-only controls, so Take mode cleanly tests claiming them.
        harness.Call(p =>
        {
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("pack", "mouse-back", PlayerBindingClash.Refuse, out string mp),
                $"bind Pack to mouse-back ({mp})");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("pack", "button-11", PlayerBindingClash.Take, out string bp),
                $"bind Pack to button-11 ({bp})");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("journal", "button-13", PlayerBindingClash.Take, out string bj),
                $"bind Journal to button-13 ({bj})");
        });
        harness.Update();
        long screenSeqBefore = harness.Product.ProbeScreenOpenSequence;
        harness.Update(InputEvents.PointerButton(PointerButton.Back, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Back, InputEdge.Released));
        Check.Equal(screenSeqBefore + 1, harness.Product.ProbeScreenOpenSequence, "assigned mouse-back opens Pack in gameplay (#12646 R12646-7)");
        Check.Equal("pack", harness.Product.ProbeScreenOpenTarget, "mouse-back targets Pack screen");
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));

        harness.Update(InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Released));
        Check.Equal(screenSeqBefore + 2, harness.Product.ProbeScreenOpenSequence, "assigned controller button-11 opens Pack in gameplay (#12646 R12646-7)");
        Check.Equal("pack", harness.Product.ProbeScreenOpenTarget, "controller button-11 targets Pack screen");
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));

        harness.Update(InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Released));
        Check.Equal(screenSeqBefore + 3, harness.Product.ProbeScreenOpenSequence, "assigned controller button-13 opens Journal in gameplay (#12646 R12646-7)");
        Check.Equal("journal", harness.Product.ProbeScreenOpenTarget, "controller button-13 targets Journal screen");
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));

        // Clearing Pack's mouse & controller bindings stops them from opening Pack.
        harness.Call(p =>
        {
            Check.That(p.ProbePlayer.InputState.Controls.TryUnbind("pack", "mouse-back", out _), "unbind Pack mouse-back");
            Check.That(p.ProbePlayer.InputState.Controls.TryUnbind("pack", "button-11", out _), "unbind Pack button-11");
            Check.That(p.ProbePlayer.InputState.Controls.TryUnbind("journal", "button-13", out _), "unbind Journal button-13");
        });
        harness.Update();
        long screenSeqCleared = harness.Product.ProbeScreenOpenSequence;
        harness.Update(InputEvents.PointerButton(PointerButton.Back, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Back, InputEdge.Released));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Released));
        Check.Equal(screenSeqCleared, harness.Product.ProbeScreenOpenSequence, "cleared mouse/controller bindings no longer open Pack (#12646 R12646-7)");

        // Switch gameplay device back to keyboard before Climb/Radial checks.
        harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));

        // 3. Rebind Climb from F -> T and Radial from X -> B; verify both take effect immediately.
        harness.Call(p =>
        {
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("climb", "key-t", PlayerBindingClash.Refuse, out string cr),
                $"rebind Climb to key-t succeeds ({cr})");
            Check.That(p.ProbePlayer.InputState.Controls.TryBind("radial", "key-b", PlayerBindingClash.Refuse, out string rr),
                $"rebind Radial to key-b succeeds ({rr})");
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
        for (int i = 0; i < 45; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
        harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));

        harness.Update(InputEvents.Key(KeyboardControl.KeyF, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyF, InputEdge.Released));
        Check.That(!harness.Product.ProbePlayer.ClimbState.Held, "old KeyF no longer climbs after rebinding to KeyT (#12646)");
        harness.Update(InputEvents.Key(KeyboardControl.KeyT, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyT, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.ClimbState.Held, "rebound KeyT climbs immediately in live play (#12646)");
        harness.Update(InputEvents.Key(KeyboardControl.KeyT, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyT, InputEdge.Released));

        long radialBefore = harness.Product.ProbeRadialOpenSequence;
        harness.Update(InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyX, InputEdge.Released));
        Check.Equal(radialBefore, harness.Product.ProbeRadialOpenSequence, "old KeyX no longer opens radial after rebinding to KeyB (#12646)");
        harness.Update(InputEvents.Key(KeyboardControl.KeyB, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyB, InputEdge.Released));
        Check.Equal(radialBefore + 1, harness.Product.ProbeRadialOpenSequence, "rebound KeyB opens Command Radial immediately (#12646)");
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));

        // 4. Prompt device follows the last active GAMEPLAY device — NOT menu focus or paused menu inputs!
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.LastGameplayOnController, "controller gameplay input switches prompt device to controller");
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "controller", expectedKb: "G", expectedPad: "X", expectedActive: "X");

        // Pause and send keyboard events while MenuOpen -> LastGameplayOnController MUST stay true!
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
        Check.That(harness.Product.ProbePaused, "game paused");
        harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.LastGameplayOnController,
            "keyboard input while paused in MenuOpen does NOT flip gameplay prompt device away from controller (#12646)");
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "controller", expectedKb: "G", expectedPad: "X", expectedActive: "X");

        // Resume and press a gameplay keyboard key -> prompt device switches back to keyboard (showing rebound 'G')!
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
        harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
        Check.That(!harness.Product.ProbePlayer.LastGameplayOnController, "live gameplay keyboard input switches prompt device back to keyboard");
        CheckPrompt(harness.LatestProjectionJson(), expectedDevice: "keyboard", expectedKb: "G", expectedPad: "X", expectedActive: "G");

        // 5. ResetAllKeys restores defaults cleanly.
        harness.Call(p => p.ProbePlayer.InputState.Controls.ResetAllKeys());
        harness.Update();
        harness.Call(p =>
        {
            Check.Equal("E", p.ProbePlayer.ActionLabel(WanderingControls.Use, false), "ResetAllKeys restores Use to E");
            Check.Equal("F", p.ProbePlayer.ActionLabel(WanderingControls.Climb, false), "ResetAllKeys restores Climb to F");
            Check.Equal("X", p.ProbePlayer.ActionLabel(WanderingControls.Radial, false), "ResetAllKeys restores Radial to X");
        });
    }

    private static void CheckPrompt(string json, string expectedDevice, string expectedKb, string expectedPad, string expectedActive)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        Check.Equal(expectedDevice, doc.RootElement.GetProperty("promptDevice").GetString(), $"top-level promptDevice={expectedDevice}");
        JsonElement prompt = doc.RootElement.GetProperty("prompt");
        Check.Equal(expectedDevice, prompt.GetProperty("device").GetString(), $"prompt.device={expectedDevice}");
        Check.Equal(expectedKb, prompt.GetProperty("keyboardKey").GetString(), $"prompt.keyboardKey={expectedKb}");
        Check.Equal(expectedPad, prompt.GetProperty("controllerButton").GetString(), $"prompt.controllerButton={expectedPad}");
        Check.Equal(expectedActive, prompt.GetProperty("activeKey").GetString(), $"prompt.activeKey={expectedActive}");
    }
}
