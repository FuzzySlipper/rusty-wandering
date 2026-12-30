using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// One run in the hall: the game's own player, combat, creatures and wildlife, stepped in the game's order by the keys and
/// the look a player would give. It writes down what can be seen of them: at every step a line for everyone who moved by a
/// centimetre or changed.
/// </summary>
internal sealed class Arena : IDisposable
{
    internal const int StepsPerSecond = 60;

    /// <summary>A player walking to a point is there within this far.</summary>
    private const float ThereMetres = 0.3f;

    /// <summary>What the player wears in a run about a creature: enough that no one blow of any kind ends it.</summary>
    private const int Armour = 60;

    /// <summary>A player striking comes this near first, and strikes from there.</summary>
    private const float StrikeFromMetres = 1.9f;

    /// <summary>What reaches a body high over the player.</summary>
    internal const string Gun = WeaponCatalog.PepperboxRevolverId;

    private static readonly KeyboardControl[] WalkKeys = [KeyboardControl.KeyW, KeyboardControl.ShiftLeft];

    private readonly Grounds grounds;
    private readonly Recording recording;
    private readonly HallSpace space;
    private readonly GameActors actors;
    private readonly TownFolk folk;
    private readonly TownBlows blows;
    private readonly HashSet<KeyboardControl> held = [];
    private readonly List<KeyboardControl> pressed = [];
    private readonly Dictionary<int, string> names = [];
    private readonly Dictionary<string, int> named = [];
    private readonly Dictionary<string, string> shown = [];
    private Vector2 look;
    private SurvivalModule? survival;
    private bool outside;
    private double day;

    /// <param name="day">What day of the world it is, with the hour as a fraction.</param>
    internal Arena(Grounds grounds, string run, double day = 1.5)
    {
        this.day = day;
        this.grounds = grounds;
        recording = new Recording(run, seed: 12606);
        Cues cues = new();
        (Player, actors, Creatures, Wildlife, Combat) = grounds.Call(engine =>
        {
            PlayerController player = new(engine, grounds.Terrain, grounds.Frame, grounds.Store, grounds.Ui, cues);
            player.Start();
            WalkingCreatureSpace walking = new(grounds.Terrain, grounds.Frame, () => !player.InSeparateSpace);
            static WorldTime Noon() => new(1, 0.5);
            GameActors actors = new(engine, grounds.Store, grounds.Terrain.SaveIdentity, player, walking, () => new WorldTime(0, this.day + (Step / (StepsPerSecond * WorldClock.DaySeconds))));
            // Nobody heals, so that a run's blows are all that changes anyone's health.
            actors.HealingDays = double.PositiveInfinity;
            CreatureModule creatures = new(engine, actors, grounds.Terrain, player, walking, () => false, cues);
            WildlifeModule wildlife = new(engine, grounds.Content, actors, grounds.Terrain, player, grounds.Frame, walking, Noon, cues);
            player.Barriers = creatures.Barriers;
            wildlife.Seals = creatures.SealFacts;
            creatures.Wildlife = wildlife;
            wildlife.HunterNear = creatures.AdmitHunter;
            wildlife.Hunters = creatures.HunterFacts;
            CombatModule combat = new(engine, grounds.Content, player, creatures, new PlayerStrike(player, grounds.Terrain.Recipe.Contract.Seed, actors, creatures), grounds.Frame, cues);
            actors.Start();
            combat.Start();
            creatures.Start();
            wildlife.Start();
            return (player, actors, creatures, wildlife, combat);
        });
        grounds.Call(_ => Player.EnterDebugRoom(Grounds.Hall));
        space = new HallSpace(Player.ActiveDebugRoom!);
        actors.SeparateSpace = () => space;
        actors.Folk = folk = new TownFolk(actors.Ledger, () => actors.Roster, space.Name);
        blows = new TownBlows(actors, grounds.Frame, cues, (_, landed) => TownHeard.Add(landed));
        folk.Came = (one, actor) => blows.Attach(one, actor);
        Creatures.InMist = _ => Mist;
        Creatures.Lantern = Lantern;
        Weapon(WeaponCatalog.BladeId);
    }

    internal PlayerController Player { get; }

    internal GameActors Actors => actors;

    internal void Call(Action<IEngineContext> call) => grounds.Call(call);

    internal Vector3 SpaceAt(float x, float z) => space.At(x, z);

    /// <summary>What a town heard of the player's blows at its people: whether each landed.</summary>
    internal List<bool> TownHeard { get; } = [];

    internal CreatureModule Creatures { get; }

    internal WildlifeModule Wildlife { get; }

    internal CombatModule Combat { get; }

    /// <summary>Optional hook stepped right before <see cref="Creatures"/> and <see cref="Wildlife"/> each update (e.g. shared Noticing, #13112).</summary>
    internal Action<ProductStep>? BeforeCreatures { get; set; }

    /// <summary>The player's lantern, which the dungeon keeps in the game: carried lit when the run says so.</summary>
    internal LanternDrain Lantern { get; } = new();

    /// <summary>Whether the hall is full of mist, which fog foes live in.</summary>
    internal bool Mist { get; set; }

    /// <summary>Whether the player wears armour and is whole again on the step after each blow, so that no run but the one about it ends in a defeat.</summary>
    internal bool Tough { get; set; } = true;

    internal long Step { get; private set; }

    /// <summary>Times what the creatures, the herds and the player's blows take, while there is one.</summary>
    internal Cost? Cost { get; set; }

    internal Vector2 PlayerAt => new(Player.WorldFeetPosition.X, Player.WorldFeetPosition.Z);

    internal IReadOnlyList<CreatureModule.SeenCreature> Seen => Creatures.Seen();

    /// <summary>Sets creatures of a kind down at a place of the hall, as its home would.</summary>
    /// <param name="up">How far over the hall's floor.</param>
    internal void Place(string kind, float x, float z, int count = 1, string start = "default", float up = 0, Vector2? upwind = null)
    {
        int made = grounds.Call(_ => Creatures.SpawnInSpace(space, kind, space.At(x, z) + (up * Vector3.UnitY), count, start, upwind));
        Check.Equal(count, made, $"{kind}: all set down in the hall");
        Observe();
    }

    /// <summary>One of a town's people comes and stands in the hall. Nobody has them do anything but the run.</summary>
    internal Townsperson Stands(PersonRecord person, float x, float z)
    {
        Vector3 at = space.At(x, z);
        TownAnchor spot = new("hall", TownAnchorKind.StreetStroll, (at.X, at.Y, at.Z), 0, 0, 0, "hall", Service: null, Covered: false);
        Townsperson one = new(person, spot) { State = TownPersonState.Anchored, WorldPos = at };
        grounds.Call(_ => folk.Call([one]));
        return one;
    }

    /// <summary>One of them goes home, as when the player leaves the town.</summary>
    internal void GoesHome(Townsperson one) => grounds.Call(_ => folk.SendHome([one]));

    internal bool IsDown(Townsperson one) => folk.IsDown(one.Person);

    internal void Weapon(string id)
    {
        grounds.Call(_ => Combat.EquipWeaponImmediate(id));
        Check.Equal(id, Combat.Swing.Equipped.Id, "the weapon is in hand");
    }

    /// <summary>No creature sees the player for so long.</summary>
    internal void Unseen(double seconds) => grounds.Call(_ => Creatures.Unseen(seconds));

    /// <summary>So many close in round the player, as on a journey, in a run <see cref="Outside"/>.</summary>
    internal void Ambush(int count) => grounds.Call(_ => Creatures.Ambush(count));

    /// <summary>Every creature is up, as if it had seen the player.</summary>
    internal void Rouse() => grounds.Call(_ => Creatures.RouseAll());

    /// <summary>The player is somewhere else in the hall at once.</summary>
    /// <param name="up">How far over the hall's floor.</param>
    internal void Jump(float x, float z, float up = 0) => grounds.Call(_ => Player.MoveWithinSeparateSpace(space.At(x, z) + (up * Vector3.UnitY)));

    /// <summary>Every creature of the hall is gone.</summary>
    internal void Clear() => grounds.Call(_ => Creatures.ClearSpace(space));

    /// <summary>One of the creatures is somewhere else on the hall's floor at once.</summary>
    internal void Shift(CreatureModule.SeenCreature one, float x, float z) => Creatures.Shift(one, new Vector2(x, z));

    /// <summary>One step of the game, in the game's order.</summary>
    internal void Advance(int steps = 1)
    {
        for (int i = 0; i < steps; i++) Advance(PlayerStep, asleep: false);
    }

    /// <summary>Everyone in the hall sleeps for a while, as when the player leaves it, and wakes on the step after.</summary>
    internal void Sleep(double seconds)
    {
        space.Asleep = true;
        Advance(PlayerStep, asleep: true);
        Step += (long)(seconds * StepsPerSecond);
        recording.Line(Step, "hall", null, $"slept {seconds:F0} s");
        space.Asleep = false;
    }

    /// <summary>The world's clock goes on by days at once, as when the player sleeps or travels.</summary>
    internal void Skip(double days)
    {
        day += days;
        Advance();
    }

    /// <summary>Walks or runs to a place, for at most a while; whether the player got there.</summary>
    internal bool Walk(float x, float z, bool run = false, double seconds = 30, Func<bool>? until = null)
    {
        Vector2 to = new(x, z);
        held.Clear();
        held.Add(WalkKeys[0]);
        if (run) held.Add(WalkKeys[1]);
        bool there = false;
        for (int i = 0; i < seconds * StepsPerSecond && !there && until?.Invoke() != true; i++)
        {
            Vector2 way = to - PlayerAt;
            look = new Vector2(MathF.Atan2(way.X, -way.Y), 0);
            Advance();
            there = Vector2.Distance(PlayerAt, to) <= ThereMetres;
        }

        held.Clear();
        return there;
    }

    /// <summary>Stands, looking at the nearest creature, for a while or until something is so.</summary>
    internal bool Stand(double seconds, Func<bool>? until = null)
    {
        for (int i = 0; i < seconds * StepsPerSecond; i++)
        {
            if (until?.Invoke() == true) return true;
            if (Nearest() is CreatureModule.SeenCreature near) LookAt(near);
            Advance();
        }

        return until?.Invoke() == true;
    }

    /// <summary>The player pushes on in the way they look, whatever comes of it.</summary>
    internal void Push(double seconds, Func<bool> until)
    {
        held.Add(WalkKeys[0]);
        for (int i = 0; i < seconds * StepsPerSecond && !until(); i++) Advance();
        held.Clear();
    }

    /// <summary>Goes up to the nearest creature of a kind and strikes it with what is in hand, for a while or until something is so.</summary>
    /// <param name="from">How near the player comes first; far off for a gun.</param>
    internal bool Fight(double seconds, Func<bool> until, string? kind = null, float from = StrikeFromMetres)
    {
        for (int i = 0; i < seconds * StepsPerSecond; i++)
        {
            if (until()) return true;
            if (Nearest(kind) is CreatureModule.SeenCreature near)
            {
                LookAt(near);
                bool there = Vector2.Distance(new Vector2(near.At.X, near.At.Z), PlayerAt) <= from;
                held.Clear();
                if (!there) held.Add(WalkKeys[0]);
                else if (!Combat.Swing.Busy)
                {
                    if (WeaponCatalog.IsFirearm(Combat.Swing.Equipped.Id)) Combat.Armory.RestockAll();
                    pressed.Add(KeyboardControl.KeyJ);
                }
            }

            Advance();
        }

        held.Clear();
        return until();
    }

    /// <summary>The player turns to a place of the hall.</summary>
    internal void Look(float x, float z)
    {
        Vector2 way = new Vector2(x, z) - PlayerAt;
        look = new Vector2(MathF.Atan2(way.X, -way.Y), 0);
        Advance();
    }

    /// <summary>Queues a single attack key press on the next <see cref="Advance(int)"/> step (#13246).</summary>
    internal void PressAttack() => pressed.Add(KeyboardControl.KeyJ);

    /// <summary>How often <see cref="GameActors"/> has saved to disk since this arena started (#13246).</summary>
    internal int ActorSaves => int.Parse(
        actors.Readout().Split(' ').Single(part => part.StartsWith("saves=", StringComparison.Ordinal))["saves=".Length..],
        System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One blow or shot at the nearest creature of a kind from where the player stands, watched to its end or until something is so.</summary>
    internal void Strike(string? kind = null, Func<bool>? until = null)
    {
        if (WeaponCatalog.IsFirearm(Combat.Swing.Equipped.Id)) Combat.Armory.RestockAll();
        if (Nearest(kind) is CreatureModule.SeenCreature near) LookAt(near);
        Advance();
        pressed.Add(KeyboardControl.KeyJ);
        for (int i = 0; i < StepsPerSecond && (i == 0 || Combat.Swing.Busy) && until?.Invoke() != true; i++)
        {
            if (Nearest(kind) is CreatureModule.SeenCreature still) LookAt(still);
            Advance();
        }
    }

    /// <summary>One blow or shot at a point, so far over the hall's floor, from where the player stands, watched to its end.</summary>
    internal void StrikeAt(float x, float up, float z)
    {
        if (WeaponCatalog.IsFirearm(Combat.Swing.Equipped.Id)) Combat.Armory.RestockAll();
        LookAt(space.At(x, z) + (up * Vector3.UnitY));
        Advance();
        pressed.Add(KeyboardControl.KeyJ);
        for (int i = 0; i < StepsPerSecond && (i == 0 || Combat.Swing.Busy); i++) Advance();
    }

    internal CreatureModule.SeenCreature? Nearest(string? kind = null) => Creatures.Seen().Where(one => kind is null || one.Kind == kind)
        .OrderBy(one => Vector2.Distance(new Vector2(one.At.X, one.At.Z), PlayerAt)).Cast<CreatureModule.SeenCreature?>().FirstOrDefault();

    /// <summary>
    /// The player leaves the hall for a place of the open world, once the ground round some others there is loaded. What is seen
    /// of the creatures there is not written down.
    /// </summary>
    internal void Outside(Vector2 at, IReadOnlyList<Vector2> loaded)
    {
        grounds.Call(_ => Player.ReturnFromSeparateSpace());
        WalkingCreatureSpace land = new(grounds.Terrain, grounds.Frame, () => true);
        Work.Wait ground = Work.Until(() => grounds.Call(_ =>
        {
            Player.HoldResidency();
            return loaded.All(place => land.IsResident(new Vector3(place.X, land.GroundAt(place.X, place.Y) - 1, place.Y)));
        }), TimeSpan.FromMinutes(3));
        Check.That(ground.Done, $"the ground round home is loaded: {ground}");
        Put(at);
        outside = true;
    }

    /// <summary>One step, and then the wall runners' ways are there before anyone moves on: the Engine works them out on threads of its own, in its own time.</summary>
    internal void AwaitWallWays()
    {
        Advance();
        Work.Wait ways = Work.Until(() => grounds.Call(_ => Creatures.WallWaysReady(space)), TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(1));
        Check.That(ways.Done, $"the wall runners' ways are worked out: {ways}");
    }

    /// <summary>A home's hunters are near the player, as wildlife tells of them.</summary>
    internal void Admit(HerdRecord home, int alive)
    {
        grounds.Call(_ => Creatures.AdmitHunter(home, Wildlife.SeenKind(home.KindId), home.Home, alive));
        Advance();
    }

    internal IReadOnlyList<CreatureModule.SeenCreature> OfHome(HerdRecord home) => [.. Seen.Where(one => one.Name.StartsWith($"{home.Key}/", StringComparison.Ordinal))];

    /// <summary>One of the creatures loses health to the player.</summary>
    internal void Hurt(CreatureModule.SeenCreature one, int points) => grounds.Call(_ => Creatures.Hurt(one, points));

    /// <summary>A home's place is made anew, as when a cave is grown afresh.</summary>
    internal void Forget(HerdRecord home) => grounds.Call(_ => Wildlife.Forget(home));

    /// <summary>The player stands somewhere on the land at once, in a run <see cref="Outside"/>.</summary>
    internal void Put(Vector2 at) => grounds.Call(_ => Player.Put(at.X, grounds.Terrain.GroundAt(at.X, at.Y), at.Y));

    /// <summary>
    /// The player's feet are on the loaded ground at once, in a run <see cref="Outside"/>, where others find a way to them.
    /// <see cref="Put"/> sets their middle at the height of the land's plan, and so their feet under the ground.
    /// </summary>
    internal void StandOn(Vector2 at) => grounds.Call(_ =>
    {
        WalkingCreatureSpace land = new(grounds.Terrain, grounds.Frame, () => true);
        Player.Put(at.X, land.GroundAt(at.X, at.Y) + Player.WorldPosition.Y - Player.WorldFeetPosition.Y, at.Y);
    });

    /// <summary>The player stands so far from a place on the land, on the side where the ground is most nearly as high as there.</summary>
    internal void PutBeside(Vector2 place, float metres)
    {
        const int Sides = 24;
        Put(grounds.Call(_ => Enumerable.Range(0, Sides)
            .Select(side => place + (metres * new Vector2(MathF.Cos(side * MathF.Tau / Sides), MathF.Sin(side * MathF.Tau / Sides))))
            .MinBy(at => Math.Abs(grounds.Terrain.GroundAt(at.X, at.Y) - grounds.Terrain.GroundAt(place.X, place.Y)))));
    }

    /// <summary>How many lie dead.</summary>
    internal int Fallen => Wildlife.SeenFallen().Count;

    /// <summary>From now on the player hungers and tires as in the game, and the weather can hurt them.</summary>
    internal void Endure() => survival = grounds.Call(engine =>
    {
        WorldConditionsModule conditions = new(engine, grounds.Store, grounds.Terrain.SaveIdentity, sky: null, () => false, grounds.Ui);
        conditions.Start();
        Holdings holdings = new(engine, grounds.Store, grounds.Terrain.SaveIdentity);
        SurvivalModule made = new(holdings, Player, conditions, grounds.Ui,
            () => Creatures.NearestAwakeHostileMetres(Player.WorldFeetPosition), () => Weather, () => "storm");
        made.Start();
        return made;
    });

    /// <summary>The weather the player stands in, in a run in which they <see cref="Endure"/>.</summary>
    internal WeatherExposure Weather { get; set; } = WeatherExposure.None;

    /// <summary>The player's hunger, with nothing left in their stomach.</summary>
    internal SurvivalModule Starving()
    {
        Fed(0);
        return survival!;
    }

    internal void Fed(double satiety = SurvivalRules.MaximumSatiety) => survival!.Set(satiety, SurvivalRules.MaximumBreathSeconds);

    /// <summary>The live command that strikes the player.</summary>
    internal void StruckByCommand(int damage) => new CraftDebugModule(() => Player, () => "", () => grounds.Terrain, null!).StrikePlayer(damage);

    /// <summary>Something other than a creature hurts the player, by its own way into the game, at once or for a while, and the health before and after is written.</summary>
    internal void Hurts(string what, Action how, double seconds = 0)
    {
        int before = Player.Vitals.State.Health;
        grounds.Call(_ => how());
        Stand(seconds);
        Note($"{what}: health {before} to {Player.Vitals.State.Health}");
        Observe();
        Advance();
    }

    /// <summary>A line of the run's own: what the player did, or what the run counted.</summary>
    internal void Note(string what) => recording.Line(Step, "run", null, what);

    internal int Draw(int below) => recording.Draw(below);

    internal void End(string always) => recording.End(always);

    public void Dispose() => grounds.Call(_ =>
    {
        Creatures.Dispose();
        Wildlife.Dispose();
        Combat.Dispose();
        survival?.Dispose();
        actors.Dispose();
        Player.ReturnFromSeparateSpace();
        Player.Dispose();
    });

    private void LookAt(CreatureModule.SeenCreature one) => LookAt(one.Chest);

    private void LookAt(Vector3 point)
    {
        Vector3 way = point - Player.WorldEyePosition;
        look = new Vector2(MathF.Atan2(way.X, -way.Z), MathF.Atan2(way.Y, new Vector2(way.X, way.Z).Length()));
    }

    private readonly HashSet<KeyboardControl> heldLastStep = [];

    private void PlayerStep(IEngineContext engine)
    {
        List<ProductInputEvent> keys = [];
        foreach (KeyboardControl key in held)
            keys.Add(Key(key, heldLastStep.Contains(key) ? InputEdge.Held : InputEdge.Pressed));
        foreach (KeyboardControl key in heldLastStep)
        {
            if (!held.Contains(key))
                keys.Add(Key(key, InputEdge.Released));
        }
        foreach (KeyboardControl key in pressed)
        {
            keys.Add(Key(key, InputEdge.Pressed));
            keys.Add(Key(key, InputEdge.Released));
        }
        heldLastStep.Clear();
        heldLastStep.UnionWith(held);
        pressed.Clear();
        Player.LookTo(look.X, look.Y);
        Player.Update(new ProductUpdate(new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 0, (ulong)Step, StepsPerSecond, 1, 0, 1d / StepsPerSecond), keys.ToArray()));
    }

    private void Advance(Action<IEngineContext> playerStep, bool asleep)
    {
        grounds.Call(engine =>
        {
            Player.EquippedArmour = Tough ? Armour : 0;
            if (Tough) Player.Vitals.Heal(Player.Vitals.MaximumHealth);
            if (!outside) playerStep(engine);
            Step++;
            ProductStep step = new(Step, 1, 1d / StepsPerSecond);
            Lantern.Step(step.ElapsedSeconds);
            void Creature()
            {
                actors.Update(step);
                Combat.Update(step);
                survival?.Update(step);
                BeforeCreatures?.Invoke(step);
                Creatures.Update(step);
                Wildlife.Update(step);
            }

            if (Cost is null) Creature();
            else Cost.Of(Creature);
        });
        if (!asleep && !outside) Observe();
    }

    private static ProductInputEvent Key(KeyboardControl key, InputEdge edge) => new(InputEventKind.Key, edge, InputDevice.Keyboard, InputChannel.Key, default, key,
        default, default, default, default, default, default, default, default, default, default, 0f, 0f, default, default, default, default, default);

    /// <summary>Writes down everyone who is not as they were.</summary>
    private void Observe()
    {
        PlayerSeen();
        HashSet<string> here = [];
        foreach (CreatureModule.SeenCreature one in Creatures.Seen())
        {
            if (!names.TryGetValue(one.Number, out string? who)) names[one.Number] = who = $"{one.Kind} {named[one.Kind] = named.GetValueOrDefault(one.Kind) + 1}";
            here.Add(who);
            string does = $"{one.Does} {one.Shows} {one.Health}{(one.Look.Length > 0 ? $" {one.Look}" : "")}";
            Say(who, (one.At.X, one.At.Y - space.Floor + one.Lift, one.At.Z), does);
        }

        foreach (string gone in shown.Keys.Where(who => names.ContainsValue(who) && !here.Contains(who)).ToArray())
        {
            recording.Line(Step, gone, null, "gone");
            shown.Remove(gone);
        }

        foreach ((string what, string now) in Creatures.SeenAround()) Say(what, null, now);
    }

    private void PlayerSeen()
    {
        Vector3 at = Player.WorldFeetPosition;
        PlayerHazards hazards = Player.Hazards;
        string does = $"health {Player.Vitals.State.Health}/{Player.Vitals.MaximumHealth}{(Player.Vitals.IsInvulnerable(Step) ? " spared" : "")} defeats {Player.Vitals.State.Defeats} experience {Player.Progress.Experience}"
            + $"{(hazards.SeizedBy is null ? "" : " held")}{(hazards.Numb ? " numb" : "")}{(hazards.Spores.Marked ? " marked" : "")}"
            + $"{(Lantern.Carried ? $" lantern {Lantern.Phase}" : "")}";
        Say("player", (at.X, at.Y - space.Floor, at.Z), does);
    }

    private void Say(string who, (double X, double Y, double Z)? at, string does)
    {
        string seen = Recording.Seen(at, does);
        if (shown.GetValueOrDefault(who) == seen) return;
        shown[who] = seen;
        recording.Line(Step, who, seen);
    }

    /// <summary>The hall as a space creatures live in: the debug room's own, with a ruin's doorway in it, that can fall asleep.</summary>
    private sealed class HallSpace(DebugRoomSession room) : CreatureSpace
    {
        private readonly DebugRoomCreatureSpace under = room.CreatureSpace;
        private readonly RuinDoorway[] doorways = [Grounds.Doorway with { Floor = room.ToSession(Grounds.Doorway.Floor) }];

        internal bool Asleep { get; set; }

        /// <summary>The height of the hall's floor in its session: places are written over it.</summary>
        internal float Floor => room.SpawnFeet.Y;

        internal Vector3 At(float x, float z) => new(x, Floor, z);

        internal override string Name => "hall";

        internal override SpatialSession Session => under.Session;

        public override bool Live => !Asleep && under.Live;

        internal override bool Gone => under.Gone;

        internal override Vector3 ToLocal(Vector3 world) => under.ToLocal(world);

        internal override Vector3 ToWorld(Vector3 local) => under.ToWorld(local);

        public override bool IsResident(Vector3 world) => under.IsResident(world);

        internal override float GroundAt(double x, double z) => under.GroundAt(x, z);

        public override float? FloorBelow(double x, double z, double feet, double climb) => under.FloorBelow(x, z, feet, climb);

        public override bool UnderRock(Vector3 feet) => under.UnderRock(feet);

        internal override IReadOnlyList<RuinDoorway> Doorways => doorways;

        internal override object CollisionRevision => under.CollisionRevision;

        internal override double MaximumHeightDifference => under.MaximumHeightDifference;
    }
}
