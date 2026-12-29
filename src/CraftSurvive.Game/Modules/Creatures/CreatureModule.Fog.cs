using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// The fog foes (#10985; den-wiki wandering-years/fog-wildlife, "Roster and rules"): they swim a mist sump's air over the
/// floor and never leave the mist, hunt by what they hear rather than what they see, click their teeth faster as they
/// come, and circle off after each bite before they come again. <see cref="FogRules"/> decides; this applies.
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>Whether a point in the session's frame lies in a mist sump's mist, from the dungeon's owner; with none, nowhere does.</summary>
    internal Func<Vector3, bool>? InMist { get; set; }

    /// <summary>Selects an exposed mist node on the active guideline for a fade-ribbon in this session to gnaw (#10173).</summary>
    internal Func<Rusty.Engine.SpatialSession, Vector3, GuidelineAttackTarget?>? SelectLineTarget { get; set; }

    /// <summary>Applies continuous fade-ribbon gnawing to the active guideline (#10173).</summary>
    internal Func<Rusty.Engine.SpatialSession, int, int, float, GuidelineEvent>? GnawLine { get; set; }

    /// <summary>
    /// A place is tested for mist this far over its floor: about where a fog foe swims and a player's waist. A sump's mist
    /// lies thin along its floor and fills its passage higher up.
    /// </summary>
    private const float MistTestRiseMetres = 1.0f;

    /// <summary>A fog foe's teeth click from about its head: this far over its lift. A ribbon flutters from its middle, at its lift.</summary>
    private const float ClickOverLiftMetres = 0.3f;

    /// <summary>How loud the player was in the last update, and how many noises fog foes have heard, for the readout.</summary>
    private double lastLoudness;

    private long noisesHeard;

    /// <summary>The last fog foe's circling off after a bite: where to, or why it stayed.</summary>
    private string lastCircle = "none";

    /// <summary>The last darter's loop round the player or dart in (#10986).</summary>
    private string lastLoop = "none";

    /// <summary>The last fade-ribbon line-gnaw action (#10173), for diagnostics.</summary>
    private string lastLineGnaw = "none";

    private bool FeetInMist(Vector3 feet) => InMist?.Invoke(feet + (Vector3.UnitY * MistTestRiseMetres)) ?? false;

    private bool FeetInMist(Vector2 ground, float floor) => FeetInMist(new Vector3(ground.X, floor, ground.Y));

    /// <summary>
    /// Before sensing: how loud the player was, and each fog foe in their space within its hearing of it hears it there. A
    /// resting one wakes to it.
    /// </summary>
    private void Listen(Vector3 playerFeet, CreatureSpace? here, double seconds)
    {
        BodySound bodySounds = player.TakeBodySounds();
        lastLoudness = FogRules.Loudness(bodySounds, player.Sprinting, player.AttackRequested);
        if (Noticing is not null && here is not null && (bodySounds != BodySound.None || player.AttackRequested))
        {
            Noticing.ReportPlayerBodySounds(
                footstep: bodySounds.HasFlag(BodySound.Footstep),
                sprinting: player.Sprinting,
                jump: bodySounds.HasFlag(BodySound.Jump),
                land: bodySounds.HasFlag(BodySound.Land),
                hardLanding: bodySounds.HasFlag(BodySound.HardLanding),
                splash: bodySounds.HasFlag(BodySound.Splash),
                swung: player.AttackRequested,
                localPos: here.ToLocal(playerFeet),
                worldPos: playerFeet);
        }
        foreach (Creature creature in about)
        {
            Hunter hunter = creature.Hunter;
            if (hunter.Kind.Hunt is not WildlifeHunt hunt || hunt.Fog is null) continue;
            hunter.HeardAgoSeconds += seconds;
            if (!creature.Awake || creature.Space != here) continue;
            // A fade-ribbon (#10173) senses an exposed guideline strung in its mist even if the player walks quietly.
            if (hunt.Fog.DartMetres is not null && SelectLineTarget is not null
                && SelectLineTarget(SpaceOf(creature).Session, Feet(creature)) is GuidelineAttackTarget lineTarget
                && Vector3.Distance(Feet(creature), lineTarget.Point) <= hunt.SightMetres)
            {
                if (creature.Behavior.State == CreatureState.Resting && !HeldToRest(creature))
                {
                    creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
                }
            }
            if (!FogRules.Hears(lastLoudness, hunt.SightMetres, Vector3.Distance(Feet(creature), playerFeet))) continue;
            hunter.HeardAgoSeconds = 0;
            hunter.HeardAt = playerFeet;
            noisesHeard++;
            if (creature.Behavior.State == CreatureState.Resting && !HeldToRest(creature))
            {
                creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
            }
        }
    }

    /// <summary>The fog foes with a clear line to the player this update, from the Engine's sight: only they may bite (R10985-1).</summary>
    private readonly HashSet<int> fogClear = [];

    /// <summary>The fog foes that sense the player this update, by hearing or feel (#10987: a waiter rests when it no longer does).</summary>
    private readonly HashSet<int> fogSensing = [];

    /// <summary>
    /// What fog foes sense, in place of sight: one senses the player while they are in the mist with it and it heard them
    /// lately or they are within its feel. One that heard them but does not sense them goes to where it heard them. The
    /// Engine's sight, asked as for any hunter, decides only whether a bite has a clear line.
    /// </summary>
    private void SenseFog(HashSet<int> seeing, Vector3 playerFeet)
    {
        bool playerInMist = FeetInMist(playerFeet);
        fogClear.Clear();
        fogSensing.Clear();
        foreach (Creature creature in about)
        {
            (int id, Hunter hunter) = (creature.Id, creature.Hunter);
            if (hunter.Kind.Hunt?.Fog is not WildlifeFog fog || !creature.Awake) continue;
            // What the Engine's sight found is kept as the clear line a bite needs; the hunt itself goes by hearing.
            if (seeing.Remove(id)) fogClear.Add(id);
            if (FogRules.Senses(fog, playerInMist, hunter.HeardAgoSeconds, CreatureSimulation.PlanarDistance(creature.Position, playerFeet)))
            {
                seeing.Add(id);
                fogSensing.Add(id);
            }
            else if (hunter.HeardAgoSeconds <= fog.HeardSeconds && hunter.HeardAt is Vector3 heard)
            {
                creature.LastSeen = heard;
            }
        }
    }

    /// <summary>
    /// Whether a body may step to these feet: a fog foe never steps out of the mist, and one that finds itself outside it
    /// (set down there, or where the floor rises at a mouth) only swims back toward its home, which is in the mist.
    /// </summary>
    private bool MayStep(Hunter hunter, Vector2 from, float fromFloor, Vector3 to)
    {
        if (hunter.Kind.Hunt?.Fog is null || FeetInMist(to)) return true;
        if (FeetInMist(from, fromFloor)) return false;
        Vector2 home = hunter.Record.Home;
        return Vector2.Distance(new Vector2(to.X, to.Z), home) < Vector2.Distance(from, home);
    }

    /// <summary>
    /// A fog foe's own update, after its threat, bite and flinch moved on: it swims at its float, its teeth click while it
    /// hunts, and a bite just finished sends it circling off.
    /// </summary>
    /// <param name="wasBiting">Whether it was biting before this update moved its bite on.</param>
    private void ShowFog(Creature creature, Hunter hunter, Vector3 playerWorld, bool wasBiting, double seconds)
    {
        WildlifeFog fog = hunter.Kind.Hunt!.Fog!;
        WildlifeMember member = hunter.Member;
        member.Lift = FogRules.Float(fog, step / HunterRules.StepsPerSecond, hunter.BobPhase, dead: false, member.Lift, seconds);
        hunter.Circling = creature.Errand?.Why == CircleErrand;

        Vector2 player = new(playerWorld.X, playerWorld.Z);
        double distance = CreatureSimulation.PlanarDistance(creature.Position, playerWorld);
        // Its own sound (#10986): the needle-mouth's teeth click from its head while it hunts; the fade-ribbon flutters
        // from its middle whenever it swims. Either quickens as it nears.
        if (FogRules.Sounds(fog.Sound, creature.Behavior.State))
        {
            hunter.ClickInSeconds -= seconds;
            if (hunter.ClickInSeconds <= 0)
            {
                (Cue cue, float over) = fog.Sound switch
                {
                    FogSound.Flutter => (Cue.RibbonFlutter, 0f),
                    FogSound.Pulse => (Cue.GulperPulse, 0f),
                    _ => (Cue.NeedleClick, ClickOverLiftMetres),
                };
                cues.RaiseAt(cue, SpaceOf(creature).ToLocal(creature.Position.X, StandingAt(creature) + member.Lift + over, creature.Position.Y));
                hunter.ClickInSeconds = FogRules.ClickEvery(fog, hunter.Kind.Hunt.SightMetres, distance);
            }
        }
        else
        {
            hunter.ClickInSeconds = 0;
        }

        if (fog.DartMetres is not null)
        {
            if (!TendLineCutter(creature, hunter, fog, playerWorld, player, distance, seconds))
                Loop(creature, hunter, fog, player, distance);
        }
        else
        {
            hunter.GnawingLine = false;
        }
        if (fog.Waits) Wait(creature, hunter, fog, player, distance);
        if (!wasBiting || hunter.BiteSeconds > 0 || hunter.Circling) return;
        float floor = StandingAt(creature);
        // A waiter (#10987) withdraws as far as the mist allows; the others circle off at their distance or stay.
        Vector2? off = fog.Waits
            ? FogRules.WithdrawTo(creature.Position, player, fog.CircleMetres, hunter.Kind.Hunt.ReachMetres + WithdrawPastReachMetres, hunter.CircleSide, point => FeetInMist(point, floor))
            : FogRules.CircleTo(creature.Position, player, fog.CircleMetres, hunter.CircleSide, point => FeetInMist(point, floor));
        if (off is Vector2 to)
        {
            Send(creature, to, fog.CircleSeconds, CircleErrand);
            hunter.Circling = true;
            lastCircle = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} to {to.X:F1},{to.Y:F1}");
        }
        else
        {
            lastCircle = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} stayed: no place {fog.CircleMetres:F1} m off in the mist");
        }
    }

    /// <summary>The errand a fog foe circles off on.</summary>
    private const string CircleErrand = "circle";

    /// <summary>The errand a darter loops round the player on (#10986).</summary>
    private const string LoopErrand = "loop";

    /// <summary>The errand a fade-ribbon swims to and gnaws the player's guideline on (#10173).</summary>
    private const string GnawErrand = "gnaw-line";

    /// <summary>
    /// Fade-ribbon line-cutting behavior (#10173, den-wiki wandering-years/fog-wildlife): goes for an exposed
    /// guideline in the mist rather than the player, gnaws it slowly, breaks off to dart-bite if the player comes
    /// within <c>DartMetres</c> to drive it off, circles away when struck, and immediately disengages once the
    /// guideline is secured or severed. Returns true while line-cutting owns this ribbon's course.
    /// </summary>
    private bool TendLineCutter(Creature creature, Hunter hunter, WildlifeFog fog, Vector3 playerWorld, Vector2 player, double playerDistance, double seconds)
    {
        bool onGnaw = creature.Errand?.Why == GnawErrand;
        if (creature.Behavior.State == CreatureState.Dead)
        {
            hunter.GnawingLine = false;
            if (onGnaw) creature.Errand = null;
            return false;
        }

        CreatureSpace space = SpaceOf(creature);
        GuidelineAttackTarget? maybeTarget = SelectLineTarget?.Invoke(space.Session, Feet(creature));

        // If no exposed mist line exists (inactive, secured, severed, or outside range), disengage immediately.
        if (maybeTarget is not GuidelineAttackTarget target
            || Vector2.Distance(creature.Position, new Vector2(target.Point.X, target.Point.Z)) > hunter.Kind.Hunt!.SightMetres)
        {
            hunter.GnawingLine = false;
            if (onGnaw) creature.Errand = null;
            return false;
        }

        // Struck by the player while gnawing/approaching: break off and circle/withdraw away to give a real reprieve!
        if (hunter.HurtSeconds > 0 && !hunter.Circling)
        {
            hunter.GnawingLine = false;
            if (onGnaw) creature.Errand = null;
            float floor = StandingAt(creature);
            Vector2? away = FogRules.CircleTo(creature.Position, player, fog.CircleMetres, hunter.CircleSide, point => FeetInMist(point, floor))
                ?? FogRules.WithdrawTo(creature.Position, player, fog.CircleMetres, hunter.Kind.Hunt.ReachMetres + WithdrawPastReachMetres, hunter.CircleSide, point => FeetInMist(point, floor));
            if (away is Vector2 fleeTo)
            {
                Send(creature, fleeTo, fog.CircleSeconds, CircleErrand);
                hunter.Circling = true;
                lastLineGnaw = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} driven off at step {step} -> {fleeTo.X:F1},{fleeTo.Y:F1}");
            }
            return true;
        }

        // Already circling off or mid-bite on the player: let that maneuver finish.
        if (hunter.Circling || hunter.BiteSeconds > 0)
        {
            hunter.GnawingLine = false;
            return true;
        }

        // Player closed within DartMetres to drive it off: drop the line and dart in for a defensive bite!
        bool playerInMist = InMist?.Invoke(playerWorld) ?? false;
        if (playerInMist && FogRules.Darts(fog, playerDistance, creature.Behavior.CooledDown(step, creature.Kind.Tuning) && fogClear.Contains(creature.Id)))
        {
            hunter.GnawingLine = false;
            if (onGnaw) creature.Errand = null;
            creature.Behavior = creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 };
            lastLineGnaw = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} breaks off line to dart at player ({playerDistance:F1}m)");
            return true;
        }

        Vector2 linePos2 = new(target.Point.X, target.Point.Z);
        float distToLine = Vector2.Distance(creature.Position, linePos2);
        if (distToLine <= GuidelineConstants.GnawReachMetres)
        {
            // Hold beside the line, face the rope, match its height, and gnaw!
            Send(creature, creature.Position, 0.5, GnawErrand, stays: true);
            hunter.GnawingLine = true;
            Vector2 towardLine = linePos2 - creature.Position;
            if (towardLine.LengthSquared() > 1e-4f)
                hunter.Member.Yaw = HunterRules.Turned(hunter.Member.Yaw, towardLine, hunter.Kind.Speeds.TurnDegrees, seconds);
            float desiredLift = Math.Clamp(target.Point.Y - StandingAt(creature), 0.35f, 1.8f);
            hunter.Member.Lift += (desiredLift - hunter.Member.Lift) * (float)Math.Min(1d, seconds * 4d);
            GnawLine?.Invoke(space.Session, creature.Id, target.NodeIndex, (float)seconds);
            lastLineGnaw = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} gnawing node {target.NodeIndex} ({distToLine:F1}m)");
            return true;
        }

        // Swim straight toward the exposed line node inside the mist.
        hunter.GnawingLine = false;
        if (!onGnaw || Vector2.Distance(new Vector2(creature.Errand!.To.X, creature.Errand.To.Z), linePos2) > 0.75f)
        {
            Send(creature, linePos2, 1.5, GnawErrand);
            lastLineGnaw = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} swimming to line node {target.NodeIndex} ({distToLine:F1}m)");
        }
        return true;
    }

    /// <summary>The errand a waiter holds still on (#10987): where it hangs, for as long as it hears the player.</summary>
    private const string HoldErrand = "hold";

    /// <summary>A waiter withdraws at least this far beyond its reach.</summary>
    private const double WithdrawPastReachMetres = 0.5;

    /// <summary>How long a waiter's hold may last before it is renewed, seconds: far longer than any wait.</summary>
    private const double HoldSeconds = 3600;

    /// <summary>The last waiter's hold, strike, withdrawal or rest (#10987).</summary>
    private string lastWait = "none";

    /// <summary>
    /// A waiter (#10987, the gulper) hearing the player: it holds still where it hangs, strikes once they come within its
    /// reach, withdraws while it is still cooling down from its last bite, and rests where it is when it no longer senses
    /// them. After a bite it withdraws as any fog foe circles off.
    /// </summary>
    private void Wait(Creature creature, Hunter hunter, WildlifeFog fog, Vector2 player, double distance)
    {
        bool holding = creature.Errand?.Why == HoldErrand;
        WaiterMove move = FogRules.Waiter(distance, hunter.Kind.Hunt!.ReachMetres, creature.Behavior.State, fogSensing.Contains(creature.Id), holding,
            creature.Errand is not null && !holding, hunter.BiteSeconds > 0, creature.Behavior.CooledDown(step, creature.Kind.Tuning), fogClear.Contains(creature.Id));
        switch (move)
        {
            case WaiterMove.Hold:
                Send(creature, creature.Position, HoldSeconds, HoldErrand, stays: true);
                lastWait = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} holds at {distance:F1} m");
                break;
            case WaiterMove.Strike:
                creature.Errand = null;
                creature.Behavior = creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 };
                lastWait = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} strikes at {distance:F1} m");
                break;
            case WaiterMove.Withdraw:
                creature.Errand = null;
                float floor = StandingAt(creature);
                Vector2? away = FogRules.WithdrawTo(creature.Position, player, fog.CircleMetres, hunter.Kind.Hunt.ReachMetres + WithdrawPastReachMetres, hunter.CircleSide,
                    point => FeetInMist(point, floor));
                if (away is Vector2 to)
                {
                    Send(creature, to, fog.CircleSeconds, CircleErrand);
                    hunter.Circling = true;
                }

                lastWait = away is Vector2 at
                    ? string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} withdraws at {distance:F1} m to {at.X:F1},{at.Y:F1}, cooling down")
                    : string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} has no room in the mist to withdraw at {distance:F1} m");
                break;
            case WaiterMove.Rest:
                creature.Errand = null;
                creature.Behavior = creature.Behavior with { State = creature.Kind.Tuning.Calm, SearchUntilTick = -1 };
                lastWait = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} rests, hearing nothing");
                break;
        }
    }

    /// <summary>
    /// A darter (#10986: the fade-ribbon, before the line exists) hunting or searching: it loops round the player, a step of
    /// its loop at a time, while they stay out of its dart; when they come within it, as one driving it off does, it drops
    /// its loop and darts in to bite. After the bite it circles off as any fog foe does, then loops again. One within its
    /// dart that cannot bite yet (cooling down, or with no clear line) loops away rather than waiting in the player's face.
    /// </summary>
    private void Loop(Creature creature, Hunter hunter, WildlifeFog fog, Vector2 player, double distance)
    {
        bool looping = creature.Errand?.Why == LoopErrand;
        DarterMove move = FogRules.Darter(fog, distance, creature.Behavior.State, looping, creature.Errand is not null && !looping, hunter.BiteSeconds > 0,
            creature.Behavior.CooledDown(step, creature.Kind.Tuning), fogClear.Contains(creature.Id));
        if (move == DarterMove.Dart)
        {
            creature.Errand = null;
            creature.Behavior = creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 };
            lastLoop = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} darts in at {distance:F1} m");
            return;
        }

        if (move != DarterMove.Loop) return;
        float floor = StandingAt(creature);
        if (FogRules.LoopTo(creature.Position, player, fog.CircleMetres, fog.LoopDegrees, hunter.CircleSide, point => FeetInMist(point, floor)) is Vector2 to)
        {
            Send(creature, to, fog.CircleSeconds, LoopErrand);
            lastLoop = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} loops to {to.X:F1},{to.Y:F1}");
        }
        else
        {
            lastLoop = string.Create(CultureInfo.InvariantCulture, $"{creature.Id} at step {step} stayed: no place {fog.CircleMetres:F1} m round in the mist");
        }
    }

    /// <summary>A fog foe's part of the readout: how loud the player was, how many noises were heard, and each foe's hearing.</summary>
    private string FogReadout() => about.Exists(creature => creature.Hunter.Floats)
        ? string.Create(CultureInfo.InvariantCulture,
            $" fog: loudness={lastLoudness:F1} heard={noisesHeard} circle={lastCircle} loop={lastLoop} lineGnaw={lastLineGnaw} wait={lastWait} [{string.Join(" ", about.Where(one => one.Hunter.Floats).Select(one => string.Create(CultureInfo.InvariantCulture, $"{one.Id}:ago={Math.Min(one.Hunter.HeardAgoSeconds, 999):F1},lift={one.Hunter.Member.Lift:F2},circling={one.Hunter.Circling},gnawing={one.Hunter.GnawingLine},clear={fogClear.Contains(one.Id)}")))}]")
        : "";
}
