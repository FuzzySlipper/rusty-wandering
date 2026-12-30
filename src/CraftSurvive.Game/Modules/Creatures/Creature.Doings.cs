using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Wildlife;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// What a creature is about by its kind's own rules (#12609). It is the creature's alone and goes with it, so nobody has to
/// forget it. What takes hold of something else is a tie besides, which lets go when the creature falls asleep, dies or leaves.
/// </summary>
internal sealed partial class Creature
{
    /// <summary>Whether it is of a side that fights another (#12610).</summary>
    internal bool TakesSides { get; init; }

    /// <summary>The creature it is after (#12610); null while it is after the player, or nobody.</summary>
    internal Creature? Foe { get; set; }

    /// <summary>Whether it saw that foe itself when it last looked: only then can it bite it.</summary>
    internal bool FoeClear { get; set; }

    /// <summary>Who hurt it last since it was last at rest, the player or another creature: it goes for them first.</summary>
    internal ActorId? HurtBy { get; set; }

    /// <summary>Whom it was after when it last looked about, between the player and its foes: it keeps to them for a little. Nobody while it rests or idles.</summary>
    internal QuarryChoice Chose { get; set; }

    /// <summary>The step from which it looks about for foes again.</summary>
    internal long LooksAt { get; set; }

    /// <summary>How many looks in a row its foe was near enough to bite, and out of reach above or below it.</summary>
    internal int VainLooks { get; set; }

    /// <summary>What it uses up of itself and grows back; null for a kind that uses up nothing.</summary>
    internal Reserve? Reserve { get; init; }

    /// <summary>Somewhere it goes by its own rules (#10961).</summary>
    internal CreatureModule.Errand? Errand { get; set; }

    /// <summary>The bearer or vessel it was hatched from and guards (#10961), as long as that one is about.</summary>
    internal Creature? Guards { get; set; }

    /// <summary>The doorway a mender is on its way to (#10961): no other mender goes there.</summary>
    internal RuinDoorway? ToDoor { get; set; }

    /// <summary>A chime grazer's ring under way (#10962).</summary>
    internal CreatureModule.Ring? Ring { get; set; }

    /// <summary>A channel sifter's puff under way (#10971).</summary>
    internal CreatureModule.Puff? Puff { get; set; }

    /// <summary>It is drawn to the marked player (#10971), wherever they are, for as long as the mark lasts.</summary>
    internal bool Drawn { get; set; }

    /// <summary>A carrier raises its crescent at the player's lantern (#10966).</summary>
    internal bool Raising { get; set; }

    /// <summary>Where a fixture is in its act (#10963); null until it is first tended.</summary>
    internal FixtureState? Fixture { get; set; }

    /// <summary>A wall runner's body on the walls (#10975), once it has moved.</summary>
    internal CreatureModule.Crawler? Crawler { get; set; }

    /// <summary>Where it strolls to in a room where nobody hunts.</summary>
    internal CreatureModule.Stroll? Stroll { get; set; }

    /// <summary>What a test aid holds it to (#10926).</summary>
    internal CreatureModule.CreatureOverride? Override { get; set; }

    /// <summary>Shared RustyWorlds <see cref="Chooser{T}"/> / <see cref="ChoosingMind{T}"/> mind for this creature (#13246).</summary>
    internal CreatureMind? Mind { get; set; }

    /// <summary>Last tactical act decided by <see cref="Mind"/> (#13246).</summary>
    internal CreatureAct ChosenAct { get; set; } = CreatureAct.Idle;

    /// <summary>Last <see cref="Wish"/> emitted by <see cref="Mind"/> through <see cref="Minds"/> (#13246).</summary>
    internal Wish LastWish { get; set; }

    /// <summary>The update step at which this creature's quarry chooser was last stepped (#13246).</summary>
    internal long LastQuarryLookStep { get; set; }

    /// <summary>It falls asleep: what it was in the middle of is broken off. What its kind works through asleep goes on.</summary>
    internal void BreakOff() => (Ring, Puff, ToDoor, Foe, FoeClear) = (null, null, null, null, false);
}
