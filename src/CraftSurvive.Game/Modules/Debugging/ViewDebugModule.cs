using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Developer commands inspecting and tuning Wandering's shared first-person rig (<see cref="FirstPersonView"/>,
/// <see cref="StickControl"/>, and <see cref="BodyMotion"/>, #13264): world/held-item lenses, stick assistance,
/// stick-only fine aim, and per-channel gait/landing/breath/blow/hitstop sliders.
/// </summary>
internal sealed class ViewDebugModule(
    Func<PlayerCamera?> getCamera,
    Func<PlayerInputState?> getInput,
    Func<BodyMotion?> getMotion,
    Func<Vector3> getLocalEyes) : IDebugCommandModule
{
    private const float FineAimSlowdownScale = 0.45f;
    private const float HandFramingDepthMetres = 0.55f;
    private const float DefaultAspectRatio = 16f / 9f;

    internal static MotionAmounts StrongFeelPreset { get; } = new()
    {
        EyeBob = 0.75f,
        HandSway = 0.85f,
        LandingDip = 0.80f,
        IdleBreath = 0.50f,
        ViewBlow = 0.80f,
        HandBlow = 0.90f,
        HitstopScale = 0.65f,
    };

    public string Name => "view";

    [DebugCommand("view.read", Description = "Read authoritative gaze, drawn pose, lenses, framing, focus/latches, and BodyMotion feel channels.")]
    public DebugCommandResult Read()
    {
        if (getCamera() is not PlayerCamera camera || getInput() is not PlayerInputState input || getMotion() is not BodyMotion motion)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");

        FirstPersonView view = camera.View;
        Gaze gaze = camera.GazeAt(getLocalEyes());
        ViewLens lens = camera.Lens(input.FpsInput);
        ViewFraming framing = lens.Framing(HandFramingDepthMetres, DefaultAspectRatio);
        CameraSampleRequest sample = view.LastSample;
        CameraPose drawn = view.LastDrawnPose;
        StickControl stick = input.Stick;
        MotionAmounts a = motion.Amounts;
        HandOffset right = motion.RightHand;
        HandOffset left = motion.LeftHand;
        ViewOffset offset = motion.ViewOffset;

        JsonObject json = new()
        {
            ["gazeEyes"] = Vec(gaze.Eyes),
            ["gazeForward"] = Vec(gaze.Forward),
            ["drawnEyes"] = Vec(drawn.Position),
            ["drawnPitchDegrees"] = Math.Round(drawn.PitchDegrees, 4),
            ["drawnYawDegrees"] = Math.Round(drawn.YawDegrees, 4),
            ["drawnRollDegrees"] = Math.Round(view.LastRollDegrees, 4),
            ["worldFovDegrees"] = Math.Round(lens.WorldFovDegrees, 3),
            ["handFovDegrees"] = Math.Round(lens.HandFovDegrees, 3),
            ["effectiveHandFovDegrees"] = Math.Round(lens.EffectiveHandFovDegrees, 3),
            ["cameraMotion"] = Math.Round(input.FpsInput.CameraMotion, 3),
            ["aimProgress"] = Math.Round(view.AimProgress, 3),
            ["cut"] = sample.Cut,
            ["cutPending"] = view.CutPending,
            ["focus"] = stick.Focus.ToString(),
            ["moveStickLatched"] = stick.MoveStickLatched,
            ["lookStickLatched"] = stick.LookStickLatched,
            ["assistEnabled"] = stick.Tuning.AssistEnabled,
            ["fineAim"] = input.FineAimOverride,
            ["fineAimTurnScale"] = Math.Round(stick.Tuning.FineAimTurnScale, 3),
            ["framingAt055m"] = new JsonObject
            {
                ["handHalfWidth"] = Math.Round(framing.HalfWidth, 4),
                ["handHalfHeight"] = Math.Round(framing.HalfHeight, 4),
                ["worldHalfWidth"] = Math.Round(framing.WorldHalfWidth, 4),
                ["worldHalfHeight"] = Math.Round(framing.WorldHalfHeight, 4),
            },
            ["motion"] = new JsonObject
            {
                ["amounts"] = new JsonObject
                {
                    ["eyeBob"] = Math.Round(a.EyeBob, 3),
                    ["handSway"] = Math.Round(a.HandSway, 3),
                    ["landingDip"] = Math.Round(a.LandingDip, 3),
                    ["idleBreath"] = Math.Round(a.IdleBreath, 3),
                    ["viewBlow"] = Math.Round(a.ViewBlow, 3),
                    ["handBlow"] = Math.Round(a.HandBlow, 3),
                    ["hitstopScale"] = Math.Round(a.HitstopScale, 3),
                },
                ["gaitDistance"] = Math.Round(motion.GaitDistance, 4),
                ["landingCount"] = motion.LandingCount,
                ["cueCount"] = motion.CueCount,
                ["lastOutcome"] = motion.LastCue?.Outcome.ToString() ?? "none",
                ["lastHand"] = motion.LastCue?.Hand.ToString() ?? "None",
                ["hitstopRate"] = Math.Round(motion.HitstopRate, 3),
                ["viewOffset"] = new JsonObject
                {
                    ["x"] = Math.Round(offset.LocalPosition.X, 4),
                    ["y"] = Math.Round(offset.LocalPosition.Y, 4),
                    ["z"] = Math.Round(offset.LocalPosition.Z, 4),
                    ["pitch"] = Math.Round(offset.PitchDegrees, 4),
                    ["yaw"] = Math.Round(offset.YawDegrees, 4),
                    ["roll"] = Math.Round(offset.RollDegrees, 4),
                },
                ["rightHand"] = Vec(right.Position),
                ["leftHand"] = Vec(left.Position),
            },
        };
        return DebugCommandResult.Success(json.ToJsonString());
    }

    [DebugCommand("view.hand-lens", Description = "Override held-item vertical FOV in degrees (0 follows world, e.g. 55.1 fixed, or 'default').")]
    public DebugCommandResult SetHandLens(string value)
    {
        if (getCamera() is not PlayerCamera camera)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        if (string.Equals(value, "default", StringComparison.OrdinalIgnoreCase))
        {
            camera.DeveloperHandFovOverride = null;
            return Read();
        }
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float deg)
            || !float.IsFinite(deg) || deg < 0f || deg >= 179f)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Give degrees in [0, 179) or 'default'.");
        camera.DeveloperHandFovOverride = deg;
        return Read();
    }

    [DebugCommand("view.world-fov", Description = "Temporarily override world vertical FOV in degrees (0 or 'default' returns to Engine option).")]
    public DebugCommandResult SetWorldFov(string value)
    {
        if (getCamera() is not PlayerCamera camera)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        if (string.Equals(value, "default", StringComparison.OrdinalIgnoreCase) || value == "0")
        {
            camera.DeveloperWorldFovOverride = null;
            return Read();
        }
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg)
            || !double.IsFinite(deg) || deg <= 1d || deg >= 179d)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Give degrees in (1, 179), 0, or 'default'.");
        camera.DeveloperWorldFovOverride = deg;
        return Read();
    }

    [DebugCommand("view.stick-help", Description = "Turn StickControl stick aiming help on or off (never applies to mouse deltas).")]
    public DebugCommandResult SetStickHelp(string state)
    {
        if (getInput() is not PlayerInputState input)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        if (string.Equals(state, "on", StringComparison.OrdinalIgnoreCase))
            input.SetAssistEnabled(true);
        else if (string.Equals(state, "off", StringComparison.OrdinalIgnoreCase))
            input.SetAssistEnabled(false);
        else
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Say 'on' or 'off'.");
        return Read();
    }

    [DebugCommand("view.fine-aim", Description = "Turn stick-only fine-aim slowdown (0.45x stick turn, 1.0x mouse) on or off.")]
    public DebugCommandResult SetFineAim(string state)
    {
        if (getInput() is not PlayerInputState input)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        if (string.Equals(state, "on", StringComparison.OrdinalIgnoreCase))
        {
            input.Stick.Tuning = input.Stick.Tuning with { FineAimTurnScale = FineAimSlowdownScale };
            input.FineAimOverride = true;
        }
        else if (string.Equals(state, "off", StringComparison.OrdinalIgnoreCase))
        {
            input.FineAimOverride = false;
            input.Stick.Tuning = input.Stick.Tuning with { FineAimTurnScale = 1f };
        }
        else
        {
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Say 'on' or 'off'.");
        }
        return Read();
    }

    [DebugCommand("view.feel.preset", Description = "Apply a BodyMotion preset: 'off' (all 0), 'gentle' (default), or 'strong'.")]
    public DebugCommandResult SetFeelPreset(string name)
    {
        if (getMotion() is not BodyMotion motion)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        switch ((name ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "off" or "none" or "zero":
                motion.Amounts = MotionAmounts.None;
                break;
            case "gentle" or "small" or "default":
                motion.Amounts = MotionAmounts.Gentle;
                break;
            case "strong" or "full":
                motion.Amounts = StrongFeelPreset;
                break;
            default:
                return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Unknown preset. Use off, gentle, or strong.");
        }
        return Read();
    }

    [DebugCommand("view.feel.amount", Description = "Set one BodyMotion slider in [0, 1]: eye, hand, land, breath, view-blow, hand-blow, or hitstop.")]
    public DebugCommandResult SetFeelAmount(string channel, string value)
    {
        if (getMotion() is not BodyMotion motion)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "No active player view yet.");
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
            || !float.IsFinite(v) || v < 0f || v > 1f)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Give a number in [0, 1].");

        MotionAmounts a = motion.Amounts;
        MotionAmounts? updated = (channel ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "eye" => a with { EyeBob = v },
            "hand" => a with { HandSway = v },
            "land" => a with { LandingDip = v },
            "breath" => a with { IdleBreath = v },
            "view-blow" => a with { ViewBlow = v },
            "hand-blow" => a with { HandBlow = v },
            "hitstop" => a with { HitstopScale = v },
            _ => null,
        };
        if (updated is null)
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                "Unknown channel. Use eye, hand, land, breath, view-blow, hand-blow, or hitstop.");

        motion.Amounts = updated;
        return Read();
    }

    private static JsonArray Vec(Vector3 v) => new(Math.Round(v.X, 4), Math.Round(v.Y, 4), Math.Round(v.Z, 4));
}
