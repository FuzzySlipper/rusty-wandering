using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// The channel sifter's spore mark (#10971), as settled with Patch on the wiki's Ruins wildlife page ("Channel sifter: its
/// spore mark"). A sifter that sees the player within its reach rears and puffs in its display; the spores burst into a
/// cloud that hangs where it burst; a player in it is marked (the player's hazards own the mark); and while the player is
/// marked every ruin hunter that comes within the mark's reach of them is drawn to them unseen, for as long as the mark
/// lasts. The rules are <see cref="MarkRules"/>.
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>A sifter's puff under way: the update step it began, and whether its spores have burst yet.</summary>
    internal sealed record Puff(long Began, bool Burst);

    /// <summary>A cloud of spores hanging where it burst, until an update step, in its space.</summary>
    private sealed record SporeCloud(int By, CreatureSpace Space, Vector3 Feet, long Until, WildlifeMarking Marking);

    /// <summary>A hunter drawn to a marked player sees them this far, wherever it was drawn from.</summary>
    private const double DrawnSightMetres = 200;

    private readonly List<SporeCloud> clouds = [];

    /// <summary>How far the mark on the player draws from: the reach of the sifter whose cloud marked them.</summary>
    private double markDrawMetres;

    private long puffsBurst;
    private string lastMark = "none";

    /// <summary>
    /// A channel sifter (#10971). Hunting the player within its puff's reach, rested, it puffs: it stands for its display, its
    /// spores bursting into a cloud partway through, and once the display has run it flees. Resting from its last puff, it
    /// keeps away.
    /// </summary>
    private void TendSifter(Creature creature, Hunter hunter, WildlifeMarking marking, Vector2 player)
    {
        if (creature.Puff is Puff puff)
        {
            if (!puff.Burst && (step - puff.Began) / HunterRules.StepsPerSecond >= marking.BurstSeconds)
            {
                long until = step + (long)Math.Ceiling(marking.CloudSeconds * HunterRules.StepsPerSecond);
                Vector3 burstFeet = new(creature.Position.X, StandingAt(creature), creature.Position.Y);
                clouds.Add(new SporeCloud(creature.Id, SpaceOf(creature), burstFeet, until, marking));
                Noticing?.ReportSporeCloud(creature.Id, burstFeet);
                creature.Puff = puff with { Burst = true };
                puffsBurst++;
                lastMark = $"sifter {creature.Id} puffed: its cloud hangs {marking.CloudSeconds:F0} s";
            }

            if (hunter.ThreatSeconds > 0) return;
            creature.Puff = null;
            Use(creature);
            Send(creature, TenderRules.AwayFrom(creature.Position, player, RetreatMetres), RetreatSeconds, "flee");
            return;
        }

        bool hunting = creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking;
        if (!hunting || creature.Errand is not null) return;
        switch (MarkRules.Turn(marking, SinceUsed(creature), Vector2.Distance(creature.Position, player)))
        {
            case PuffTurn.Puffs:
                StartPuff(creature, hunter);
                break;
            case PuffTurn.KeepsAway:
                hunter.ThreatSeconds = 0;
                Send(creature, TenderRules.AwayFrom(creature.Position, player, RetreatMetres), RetreatSeconds, "retreat");
                break;
            case PuffTurn.None:
                break;
        }
    }

    /// <summary>A sifter starts to puff: it stands showing its display, its first threat of a hunt or a fresh one.</summary>
    private void StartPuff(Creature creature, Hunter hunter)
    {
        creature.Errand = null;
        if (hunter.ThreatSeconds <= 0) hunter.ThreatSeconds = hunter.Kind.Hunt!.Display!.Seconds;
        hunter.Threatened = true;
        creature.Puff = new Puff(step, false);
    }

    /// <summary>A sifter struck before it puffs is disturbed as being seen would disturb it: rested, it puffs.</summary>
    private void SifterStruck(Creature creature, Hunter hunter, WildlifeMarking marking)
    {
        if (creature.Puff is not null || MarkRules.Turn(marking, SinceUsed(creature), 0) != PuffTurn.Puffs) return;
        StartPuff(creature, hunter);
    }

    /// <summary>After the creatures have moved: clouds that have hung their while go, whatever became of who burst them, and one the player stands in marks them.</summary>
    private void TendClouds(Vector3 playerFeet, CreatureSpace? here)
    {
        clouds.RemoveAll(cloud => step > cloud.Until);
        if (here is null || player.Vitals.IsDown) return;
        foreach (SporeCloud cloud in clouds)
        {
            if (cloud.Space != here || !MarkRules.InCloud(cloud.Marking, cloud.Feet, playerFeet)) continue;
            bool fresh = !player.Hazards.Spores.Marked;
            player.Hazards.Spores.Mark(cloud.By, cloud.Marking.MarkSeconds);
            markDrawMetres = cloud.Marking.DrawMetres;
            if (fresh) lastMark = $"sifter {cloud.By}'s cloud marked the player for {cloud.Marking.MarkSeconds:F0} s";
        }
    }

    /// <summary>
    /// Before the creatures move (#10971): while the player is marked, every awake ruin hunter of their space within the mark's
    /// reach is drawn to them, and stays drawn while the mark lasts; drawn, it knows where they are, wakes if it rested, and
    /// hunts them as if it saw them.
    /// </summary>
    private void DrawToMark(HashSet<int> alerted, Vector3 playerFeet, CreatureSpace? here)
    {
        if (!player.Hazards.Spores.Marked || here is null || player.Vitals.IsDown)
        {
            int left = about.Count(creature => creature.Drawn);
            if (left > 0) lastMark = $"the mark ended: {left} drawn hunter(s) left to their own rules";
            foreach (Creature creature in about) creature.Drawn = false;
            return;
        }

        Vector2 at = new(playerFeet.X, playerFeet.Z);
        foreach (Creature creature in about)
        {
            creature.Drawn = creature.Awake
                && (creature.Drawn || (SpaceOf(creature) == here && MarkRules.Draws(creature.Hunter.Kind, Vector2.Distance(creature.Position, at), markDrawMetres)));
            if (!creature.Drawn) continue;
            alerted.Add(creature.Id);
            creature.LastSeen = playerFeet;
            if (creature.Behavior.State == CreatureState.Resting && !HeldToRest(creature)) creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
        }
    }

    /// <summary>Assisted: marks the player as a sifter's cloud would, for <paramref name="seconds"/>, drawing from the default reach.</summary>
    internal string MarkPlayer(double seconds, double drawMetres)
    {
        player.Hazards.Spores.Mark(-1, seconds);
        markDrawMetres = drawMetres;
        lastMark = string.Create(CultureInfo.InvariantCulture, $"assisted: the player is marked for {seconds:F0} s, drawing from {drawMetres:F0} m");
        return MarksReadout();
    }

    /// <summary>For the readout: the player's mark, the clouds hanging, each sifter's puff and rest, and the hunters drawn.</summary>
    internal string MarksReadout()
    {
        Vector3 feet = player.WorldFeetPosition;
        Vector2 at = new(feet.X, feet.Z);
        IEnumerable<string> sifters = about.Where(sifter => sifter.Hunter.Kind.Hunt!.Marks is not null).Select(sifter =>
        {
            double metres = Vector2.Distance(sifter.Position, at);
            double? since = SinceUsed(sifter);
            return string.Create(CultureInfo.InvariantCulture,
                $"{sifter.Id} {(sifter.Puff is Puff puff ? (puff.Burst ? "puffed" : "puffing") : "-")} state={sifter.Behavior.State} player={metres:F1}m display={sifter.Hunter.ThreatSeconds:F2}s since={(since is double t ? t.ToString("F1", CultureInfo.InvariantCulture) + "s" : "never")}{(sifter.Errand is Errand errand ? $" errand={errand.Why}" : "")}");
        });
        IEnumerable<string> hanging = clouds.Select(cloud => string.Create(CultureInfo.InvariantCulture,
            $"by {cloud.By} at {cloud.Feet.X:F1},{cloud.Feet.Y:F1},{cloud.Feet.Z:F1} {(cloud.Until - step) / HunterRules.StepsPerSecond:F1}s left player={Vector2.Distance(new Vector2(cloud.Feet.X, cloud.Feet.Z), at):F1}m"));
        IEnumerable<string> drawn = about.Where(creature => creature.Drawn).Select(creature => string.Create(CultureInfo.InvariantCulture,
            $"{creature.Id} {creature.Hunter.Kind.Id} {creature.Behavior.State} {Vector2.Distance(creature.Position, at):F1}m"));
        return string.Create(CultureInfo.InvariantCulture,
            $"player=[{player.Hazards.Spores.Readout()}] draws={markDrawMetres:F0}m clouds=[{string.Join("; ", hanging)}] puffs={puffsBurst} sifters=[{string.Join("; ", sifters)}] drawn=[{string.Join("; ", drawn)}] last=[{lastMark}]");
    }

    private void ClearMarks()
    {
        clouds.Clear();
        lastMark = "none";
    }
}
