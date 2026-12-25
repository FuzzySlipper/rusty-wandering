using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;

// The player's body against the Engine's own collision, headless: a body sunk deep in stone is
// refused a step by the Engine, and the product's recovery stands it at the first clear place
// instead of letting the refusal stop the game.

const int Edge = TerrainConstants.ChunkEdgeLength;

// One chunk, stone below this height and air above.
const int StoneTop = 8;
const ushort StoneSlot = (ushort)BlockId.Stone;

using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
host.Call(engine =>
{
    using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
        TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
    engine.Voxel.ConfigureMaterialCollision(new VoxelMaterialCollisionRequest(session, new[] { new VoxelMaterialCollision(StoneSlot, true) }));
    uint[] materials = new uint[Edge * Edge * Edge];
    for (int z = 0; z < Edge; z++)
    {
        for (int y = 0; y < StoneTop; y++)
        {
            for (int x = 0; x < Edge; x++)
            {
                materials[(z * Edge * Edge) + (y * Edge) + x] = StoneSlot;
            }
        }
    }

    engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(session,
        new[] { new VoxelResidencyOperation(VoxelResidencyOperationKind.Admit, new VoxelChunkIdentity(0, 0, 0), 0U, (uint)materials.Length) },
        materials));

    CharacterControllerConfig body = PlayerBody.Configure(engine.Spatial.DefaultCharacterControllerConfig());
    float height = PlayerBody.Height(CharacterStance.Standing);
    Vector3 sunk = new(8.5f, StoneTop - 1f, 8.5f);
    Vector3 standing = new(8.5f, StoneTop + (height / 2f) + PlayerConstants.SpawnClearance, 8.5f);

    Check.Section("the Engine refuses a step deep in collision with the code recovery listens for", () =>
    {
        EngineCallException? refusal = null;
        try
        {
            engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, sunk, PlayerBody.AtRest(sunk), default,
                ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                body, default(CharacterControllerCommand) with { StepSeconds = (float)PlayerConstants.ControllerStepSeconds, Sequence = 1UL }));
        }
        catch (EngineCallException caught)
        {
            refusal = caught;
        }

        Check.That(refusal is not null && PlayerRecovery.IsPenetration(refusal),
            $"a body {StoneTop - sunk.Y:F0} m into stone must be refused with {PlayerRecovery.PenetrationCode}, was {refusal?.Message ?? "accepted"}");
    });

    Check.Section("recovery stands a sunk body at the first clear place above", () =>
    {
        Vector3? clear = PlayerRecovery.FirstClear(engine.Spatial, session, PlayerRecovery.Candidates(sunk, sunk),
            height, body.Shape.Radius, body.Shape.ContactSkin);
        Check.That(clear is Vector3 found && found.Y >= StoneTop + (height / 2f) && found.Y < StoneTop + (height / 2f) + PlayerRecovery.SearchStepMetres + 0.1f,
            $"the body must be stood just clear of the stone's top, was {clear}");
        if (clear is Vector3 place)
        {
            CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, place, PlayerBody.AtRest(place), default,
                ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                body, default(CharacterControllerCommand) with { StepSeconds = (float)PlayerConstants.ControllerStepSeconds, Sequence = 2UL }));
            Check.That(receipt.Transform.Translation.Y >= StoneTop + (height / 2f) - body.Recovery.NormalNudge,
                $"the next step from the recovered place must go ahead with the body on the stone, was at {receipt.Transform.Translation.Y:F2}");
        }
    });

    Check.Section("where the player last stood clear is tried first", () =>
    {
        Vector3? clear = PlayerRecovery.FirstClear(engine.Spatial, session, PlayerRecovery.Candidates(sunk, standing),
            height, body.Shape.Radius, body.Shape.ContactSkin);
        Check.Equal<Vector3?>(standing, clear, "a body sunk after standing clear must go back to where it stood");
    });

    Check.Section("a body buried deeper than the search reaches stays put rather than being placed in stone", () =>
    {
        // Low enough in the stone that the whole search, straight up, stays inside it.
        Vector3 buried = sunk with { Y = (height / 2f) + PlayerConstants.SpawnClearance };
        Vector3? clear = PlayerRecovery.FirstClear(engine.Spatial, session, PlayerRecovery.Candidates(buried, buried),
            height, body.Shape.Radius, body.Shape.ContactSkin);
        Check.Equal<Vector3?>(null, clear, "no place inside the stone may be called clear");
    });

    // A river's current on a swimmer (#9879): it builds after a grace, carries the swimmer, and weakens
    // their stroke to their own; a starting swimmer is swept back by a current a strong one swims against.
    Check.Section("a current sweeps a weak swimmer back and a strong one holds against it", () =>
    {
        SwimCurrent rules = new();
        rules.Step(0.5, new Vector2(2, 0), CharacterRules.SwimStroke(CharacterAttributes.Starting));
        Check.That(Math.Abs(rules.Share - SwimCurrent.GraceShare) < 1e-9 && Math.Abs(rules.Push.X - (2 * SwimCurrent.GraceShare)) < 1e-6
            && rules.Stroke > PlayerConstants.WaterSpeed * 0.8, "within the grace the current only tugs, and the swimmer keeps most of their stroke");
        for (int i = 0; i < 10; i++) rules.Step(0.5, new Vector2(2, 0), CharacterRules.SwimStroke(CharacterAttributes.Starting));
        Check.That(rules.Share == 1 && Math.Abs(rules.Push.X - 2) < 1e-6 && Math.Abs(rules.Stroke - CharacterRules.SwimStroke(CharacterAttributes.Starting)) < 1e-6,
            "past the grace and the ramp the current bears in full, and the swimmer strokes only as strongly as they are");
        double held = rules.Exposure;
        rules.Step(1, null, CharacterRules.SwimStroke(CharacterAttributes.Starting));
        Check.That(rules.Push == Vector2.Zero && rules.Stroke == PlayerConstants.WaterSpeed && Math.Abs(rules.Exposure - (held - SwimCurrent.RecoverRate)) < 1e-9,
            "out of the current it lets go at once, and its hold drains");
        rules.Step(1, new Vector2(0.01f, 0), CharacterRules.SwimStroke(CharacterAttributes.Starting));
        Check.That(rules.Push == Vector2.Zero && rules.Stroke == PlayerConstants.WaterSpeed, "still water leaves swimming as it was");
        Check.That(CharacterRules.SwimStroke(new CharacterAttributes(10, 5, 10, 5)) > CharacterRules.SwimStroke(CharacterAttributes.Starting)
            && CharacterRules.SwimStroke(new CharacterAttributes(1, 5, 1, 5)) == CharacterRules.SwimStrokeFloor, "might and vitality make the stroke");

        // In the Engine: a body swimming upstream for six seconds in a 2 m/s river, as the controller steps it.
        const float WaterTop = StoneTop + 3f;
        const float Upstream = -MathF.PI / 2;
        (float Total, float Last) Swum(CharacterAttributes swimmer, float riverSpeed)
        {
            float atFour = 0;
            Vector3 at = new(8.5f, StoneTop + 1.5f, 8.5f);
            CharacterMotion motion = PlayerBody.AtRest(at);
            SwimCurrent current = new();
            const float Step = (float)PlayerConstants.ControllerStepSeconds;
            for (int i = 0; i < (int)(6 / Step); i++)
            {
                current.Step(Step, new Vector2(riverSpeed, 0), CharacterRules.SwimStroke(swimmer));
                CharacterMovementRequest swim = PlayerBody.Swim(new Vector3(at.X, StoneTop, at.Z), new Vector3(at.X, WaterTop, at.Z)) with { Speed = current.Stroke };
                // Heading a quarter turn clockwise swims toward -X, against the river.
                CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    session, at, motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                    new CharacterControllerCommand(swim, new Vector2(0, 1), Upstream, false, false, false,
                        new Vector3(current.Push.X, 0, current.Push.Y), Vector3.Zero, Step, (ulong)i + 1)));
                at = receipt.Transform.Translation;
                motion = receipt.Motion;
                if (i == (int)(4 / Step)) atFour = at.X;
            }

            return (at.X - 8.5f, at.X - atFour);
        }

        var still = Swum(CharacterAttributes.Starting, 0);
        var weak = Swum(CharacterAttributes.Starting, 2);
        var strong = Swum(new CharacterAttributes(10, 5, 10, 5), 2);
        Console.WriteLine($"swimming upstream 6 s (the last 2 s at full force): still water {still.Total:F1} m, a 2 m/s river: starting swimmer {weak.Total:F1} m ({weak.Last:+0.0;-0.0} m in the last 2 s), strong swimmer {strong.Total:F1} m ({strong.Last:+0.0;-0.0} m)");
        Check.That(still.Total < -10, $"in still water the swimmer crosses quickly ({still.Total:F1} m)");
        Check.That(weak.Total > still.Total + 10, $"the grace lets a swimmer make some way before the current takes hold ({weak.Total:F1} m)");
        Check.That(weak.Last > 1, $"once a 2 m/s river bears in full a starting swimmer is swept back however they swim ({weak.Last:+0.0} m in 2 s)");
        Check.That(strong.Last < 0, $"a strong swimmer still makes way against it ({strong.Last:+0.0} m in 2 s)");
    });

    // Diving (#11485): crouch held strokes down at the Engine's full downward intent. With the product's water tuning a body
    // under the surface rides its buoyancy up, and one diving sinks against it to the bed of deep water.
    Check.Section("a swimmer floats up, and one holding crouch dives to the bed", () =>
    {
        const float DeepTop = StoneTop + 7f;
        const float Step = (float)PlayerConstants.ControllerStepSeconds;
        float After(float seconds, bool dive)
        {
            Vector3 at = new(8.5f, StoneTop + 4f, 8.5f);
            CharacterMotion motion = PlayerBody.AtRest(at);
            for (int i = 0; i < (int)(seconds / Step); i++)
            {
                CharacterMovementRequest swim = PlayerBody.Swim(new Vector3(at.X, StoneTop, at.Z), new Vector3(at.X, DeepTop, at.Z));
                CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    session, at, motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                    new CharacterControllerCommand(dive ? PlayerBody.Diving(swim) : swim, Vector2.Zero, 0f, false, false, dive, Vector3.Zero, Vector3.Zero, Step, (ulong)i + 1)));
                at = receipt.Transform.Translation;
                motion = receipt.Motion;
            }

            // Feet under the capsule, crouched while diving (the Engine shrinks it as crouch is held).
            return at.Y - (PlayerBody.Height(motion.Stance) / 2f);
        }

        float start = StoneTop + 4f - (height / 2f);
        float floated = After(2f, dive: false), dived = After(1f, dive: true), bed = After(4f, dive: true);
        Console.WriteLine($"from feet {start:F2} in water to {DeepTop}: floating 2 s {floated:F2}, diving 1 s {dived:F2}, diving 4 s {bed:F2} (the bed at {StoneTop})");
        Check.That(floated > start + 0.5f, $"left alone a swimmer rises toward the surface ({start:F2} to {floated:F2})");
        Check.That(dived < start - 0.5f, $"holding crouch strokes down against the buoyancy ({start:F2} to {dived:F2} in 1 s)");
        Check.That(bed < StoneTop + 0.3f, $"and reaches the bed ({bed:F2})");
    });

    // Creatures keep out of deep water (#9879 follow-up): a river across the floor, too deep to wade but
    // for a ford at its far end, laid over the Engine's collision-derived navigation as its overlay.
    Check.Section("creatures route round deep water, through a ford, and not at all with none", () =>
    {
        const long RiverFrom = 6, RiverTo = 10, FordFrom = 12;
        const double Deep = 1.2, Shallow = 0.5;
        CollisionNavigationConfig defaults = engine.Spatial.DefaultCollisionNavigationConfig();
        CollisionNavigationConfig navigation = defaults with
        {
            GridId = 1, CellSize = TerrainConstants.VoxelSize, ChunkSize = (uint)Edge, MaximumCells = 65_536,
            Character = defaults.Character with { Shape = defaults.Character.Shape with { Radius = 0.3f, StandingHeight = 1.8f } },
        };
        void Publish() => engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(
            session, new Vector3(0, StoneTop - 4, 0), new Vector3(Edge, StoneTop + 8, Edge), navigation));
        ColumnWater? River(long x, long z, bool ford) =>
            x >= RiverFrom && x < RiverTo ? new ColumnWater(StoneTop + (ford && z >= FordFrom ? Shallow : Deep), ford && z >= FordFrom ? Shallow : Deep, false) : null;
        NavigationStepResult Route(Vector3 from, Vector3 to) =>
            engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(session, from, to, 64f, 4096U));
        Vector3 west = new(2.5f, StoneTop, 2.5f), east = new(13.5f, StoneTop, 2.5f), midstream = new(8.5f, StoneTop, 2.5f);
        bool InRiver(PlanarNavCell cell) => cell.X >= RiverFrom && cell.X < RiverTo;

        Publish();
        NavigationStepResult open = Route(west, east);
        Check.That(open.Outcome == NavigationPathOutcome.Reached && open.Path.ToArray().Any(cell => InRiver(cell) && cell.Z < FordFrom),
            $"with no water laid over it the route goes straight across ({open.Outcome})");

        WaterAvoidance avoidance = new();
        Check.That(avoidance.Apply(engine.Spatial, session, navigation.GridId, (0, 0), (Edge, Edge), (x, z) => River(x, z, ford: true), 1)
            && avoidance.Closed == (RiverTo - RiverFrom) * FordFrom && avoidance.Fords == (RiverTo - RiverFrom) * (Edge - FordFrom),
            $"the river's deep cells are closed and its ford's cells cost more ({avoidance.Readout()})");
        NavigationStepResult forded = Route(west, east);
        Check.That(forded.Outcome == NavigationPathOutcome.Reached && forded.Path.ToArray().Where(InRiver).All(cell => cell.Z >= FordFrom),
            $"with the river laid over it the route crosses at the ford ({forded.Outcome}, {forded.Path.Length} cells)");
        Check.That(Route(midstream, east).Outcome == NavigationPathOutcome.StartBlocked, "a creature standing in deep water has no route by the map");

        Publish();
        Check.That(avoidance.Apply(engine.Spatial, session, navigation.GridId, (0, 0), (Edge, Edge), (x, z) => River(x, z, ford: false), 2)
            && Route(west, east).Outcome is not NavigationPathOutcome.Reached, "a river with no ford parts a creature from the far bank");
        Check.That(avoidance.Apply(engine.Spatial, session, navigation.GridId, (0, 0), (Edge, Edge), (x, z) => River(x, z, ford: false) is ColumnWater frozen ? frozen with { Ice = true } : null, 2)
            && avoidance.Closed == 0 && Route(west, east).Outcome == NavigationPathOutcome.Reached, "a frozen river is ground");
    });

    // A boat on waves (#9902): the Engine's platform carry takes a character along on a level collider, and
    // on one that rises and falls under them, so BoatStore heaves the boat's collider with the waves.
    Check.Section("a character rides a platform: level, and heaving", () =>
    {
        const ulong Raft = 9902;
        const float Speed = 1, Seconds = 4, PlatformY = StoneTop + 2f, HeaveAmplitude = 0.3f, HeavePeriod = 2.5f;
        Vector3 hullMin = new(-2.0f, -0.16f, -1.15f), hullMax = new(2.0f, 0.18f, 1.15f);
        (float Carried, float Moved, int Aboard, int Steps) Ride(bool heave, bool reportVertical)
        {
            const float Step = (float)PlayerConstants.ControllerStepSeconds;
            float startX = 4;
            Vector3 at = new(startX, PlatformY + hullMax.Y + (height / 2f) + 0.02f, 8.5f);
            CharacterMotion motion = PlayerBody.AtRest(at);
            bool aboard = false;
            int on = 0, steps = (int)(Seconds / Step);
            float platformX = startX;
            for (int i = 0; i < steps; i++)
            {
                float t = i * Step, omega = 2 * MathF.PI / HeavePeriod;
                platformX = startX + (Speed * t);
                float y = PlatformY + (heave ? HeaveAmplitude * MathF.Sin(omega * t) : 0);
                float vy = heave && reportVertical ? HeaveAmplitude * omega * MathF.Cos(omega * t) : 0;
                Transform pose = new(new Vector3(platformX, y, 8.5f), Quaternion.Identity, Vector3.One);
                CharacterObstacle hull = new(Raft, pose, hullMin, hullMax, CollisionEnabled: true, new Vector3(Speed, vy, 0), Vector3.Zero);
                CharacterSupport support = aboard ? new CharacterSupport(true, CharacterSupportLifecycle.Active, Raft, pose) : default;
                CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    session, at, motion, support, new[] { hull }, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                    default(CharacterControllerCommand) with { StepSeconds = Step, Sequence = (ulong)i + 1 }));
                aboard = (receipt.Platform.Present && receipt.Platform.Entity == Raft) || (receipt.Ground.Present && receipt.Ground.SourceEntity == Raft);
                if (aboard) on++;
                at = receipt.Transform.Translation;
                motion = receipt.Motion;
            }

            return (at.X - startX, platformX - startX, on, steps);
        }

        var level = Ride(heave: false, reportVertical: false);
        var heaved = Ride(heave: true, reportVertical: false);
        var told = Ride(heave: true, reportVertical: true);
        string Say((float Carried, float Moved, int Aboard, int Steps) r) => $"carried {r.Carried:F2} of {r.Moved:F2} m, aboard {r.Aboard}/{r.Steps} steps";
        Console.WriteLine($"platform carry: level {Say(level)}; heaving {HeaveAmplitude} m, pose only {Say(heaved)}; heaving with its vertical velocity {Say(told)}");
        Check.That(level.Aboard >= level.Steps - 2 && Math.Abs(level.Carried - level.Moved) < 0.2f, $"a level platform carries the character ({Say(level)})");
        Check.That(told.Aboard >= told.Steps - 2 && Math.Abs(told.Carried - told.Moved) < 0.2f,
            $"one heaving with the waves, and saying how fast, carries them up and down as well ({Say(told)})");
    });

    // Creatures move as bodies (#9737): the navigation capsule, stepped by the Engine against the session's
    // collision, stops at a wall, passes a doorway without touching its jambs and never enters a post.
    Check.Section("a creature's body cannot pass through walls, jambs or posts", () =>
    {
        const int WallX = 10, DoorZ = 7, WallTop = StoneTop + 3, PostX = 4, PostZ = 11;
        using SpatialSession walls = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        engine.Voxel.ConfigureMaterialCollision(new VoxelMaterialCollisionRequest(walls, new[] { new VoxelMaterialCollision(StoneSlot, true) }));
        uint[] built = new uint[Edge * Edge * Edge];
        for (int z = 0; z < Edge; z++)
        for (int y = 0; y < WallTop; y++)
        for (int x = 0; x < Edge; x++)
        {
            bool floor = y < StoneTop, wall = x == WallX && z != DoorZ, post = x == PostX && z == PostZ;
            if (floor || wall || post) built[(z * Edge * Edge) + (y * Edge) + x] = StoneSlot;
        }

        engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(walls,
            new[] { new VoxelResidencyOperation(VoxelResidencyOperationKind.Admit, new VoxelChunkIdentity(0, 0, 0), 0U, (uint)built.Length) },
            built));
        CharacterControllerConfig creature = CreatureBody.Configure(CreatureBody.Capsule(engine.Spatial.DefaultCharacterControllerConfig()), 3f);
        float radius = creature.Shape.Radius;
        const double Seconds = 6, UpdateSeconds = 4d / 60d;

        List<Vector3> Walk(Vector2 from, Vector2 to)
        {
            Vector3 centre = CreatureBody.CentreOver(new Vector3(from.X, StoneTop + 0.05f, from.Y), creature);
            CreatureBodyState body = new(centre, CreatureBody.AtRest(centre));
            ulong sequence = 0;
            List<Vector3> path = [centre];
            for (double t = 0; t < Seconds; t += UpdateSeconds)
            {
                if (CreatureBody.Step(engine.Spatial, walls, body, creature, to, 3d * UpdateSeconds, UpdateSeconds, () => ++sequence) is not CreatureBodyState next) break;
                body = next;
                path.Add(body.Centre);
            }

            return path;
        }

        // How far a body's centre stands into a stone block's box, past its radius (negative while clear).
        static float Into(Vector3 centre, float radius, int bx, int bz)
        {
            float dx = Math.Max(Math.Max(bx - centre.X, 0f), centre.X - (bx + 1)), dz = Math.Max(Math.Max(bz - centre.Z, 0f), centre.Z - (bz + 1));
            return radius - MathF.Sqrt((dx * dx) + (dz * dz));
        }

        float Deepest(List<Vector3> path, IEnumerable<(int X, int Z)> blocks) => path.Max(c => blocks.Max(b => Into(c, radius, b.X, b.Z)));
        IEnumerable<(int X, int Z)> wallBlocks = Enumerable.Range(0, Edge).Where(z => z != DoorZ).Select(z => (WallX, z));

        List<Vector3> blocked = Walk(new Vector2(6.5f, 3.5f), new Vector2(13.5f, 3.5f));
        List<Vector3> doorway = Walk(new Vector2(6.5f, DoorZ + 0.5f), new Vector2(13.5f, DoorZ + 0.5f));
        List<Vector3> past = Walk(new Vector2(2.5f, 14.5f), new Vector2(6.5f, 9.5f));
        float skin = creature.Shape.ContactSkin + 0.01f;
        Console.WriteLine(FormattableString.Invariant(
            $"creature bodies: at the wall stopped at x={blocked[^1].X:F2} (wall face {WallX}); through the doorway to x={doorway[^1].X:F2}, deepest into a jamb {Deepest(doorway, wallBlocks):F3} m; past the post to ({past[^1].X:F2},{past[^1].Z:F2}), deepest into it {Deepest(past, [(PostX, PostZ)]):F3} m"));
        Check.That(blocked[^1].X > 7.5f && blocked[^1].X <= WallX - radius + skin && Deepest(blocked, wallBlocks) <= skin,
            "a body walking at a wall reaches it and stops at its face, never inside");
        Check.That(doorway[^1].X > WallX + 1 + radius && Deepest(doorway, wallBlocks) <= skin,
            "a body walks through a doorway its width allows without entering either jamb");
        Check.That(Deepest(past, [(PostX, PostZ)]) <= skin, "a body walking at a post goes round it or stops; it never passes through");
    });

    // A body not walking is still stepped (#9737): asked for no metres it stands on its floor, falls when
    // the floor goes and finishes a fall it had begun.
    Check.Section("a creature's body asked for no walk still stands and falls", () =>
    {
        const int Low = 2, SlabTop = StoneTop;
        const double Seconds = 2, UpdateSeconds = 1d / 60d;
        using SpatialSession ground = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        engine.Voxel.ConfigureMaterialCollision(new VoxelMaterialCollisionRequest(ground, new[] { new VoxelMaterialCollision(StoneSlot, true) }));

        void Lay(bool slab, VoxelResidencyOperationKind kind)
        {
            uint[] blocks = new uint[Edge * Edge * Edge];
            for (int z = 0; z < Edge; z++)
            for (int y = 0; y < SlabTop; y++)
            for (int x = 0; x < Edge; x++)
            {
                if (y < Low || slab) blocks[(z * Edge * Edge) + (y * Edge) + x] = StoneSlot;
            }

            engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(ground,
                new[] { new VoxelResidencyOperation(kind, new VoxelChunkIdentity(0, 0, 0), 0U, (uint)blocks.Length) }, blocks));
        }

        CharacterControllerConfig creature = CreatureBody.Configure(CreatureBody.Capsule(engine.Spatial.DefaultCharacterControllerConfig()), 2f);
        Vector2 spot = new(8.5f, 8.5f);
        Vector3 centre = CreatureBody.CentreOver(new Vector3(spot.X, SlabTop + 0.05f, spot.Y), creature);
        CreatureBodyState body = new(centre, CreatureBody.AtRest(centre));
        ulong sequence = 0;

        void Hold()
        {
            for (double t = 0; t < Seconds; t += UpdateSeconds)
            {
                body = CreatureBody.Step(engine.Spatial, ground, body, creature, spot, 0, UpdateSeconds, () => ++sequence) ?? body;
            }
        }

        float Feet() => CreatureBody.FeetUnder(body.Centre, creature).Y;
        float Drift() => Vector2.Distance(new Vector2(body.Centre.X, body.Centre.Z), spot);
        const float Tolerance = 0.1f;

        Lay(slab: true, VoxelResidencyOperationKind.Admit);
        Hold();
        float onSlab = Feet();
        Check.That(Math.Abs(onSlab - SlabTop) < Tolerance && Drift() < Tolerance, $"a halted body stands on its floor, feet at {onSlab:F2} over {SlabTop}");

        engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(ground,
            new[] { new VoxelResidencyOperation(VoxelResidencyOperationKind.Evict, new VoxelChunkIdentity(0, 0, 0), 0U, 0U) }, Array.Empty<uint>()));
        Lay(slab: false, VoxelResidencyOperationKind.Admit);
        body = CreatureBody.Step(engine.Spatial, ground, body, creature, spot, 0, UpdateSeconds, () => ++sequence) ?? body;
        float falling = Feet();
        Check.That(falling < onSlab + Tolerance && falling > Low + Tolerance, $"with its floor gone it has begun to fall, feet at {falling:F2}");
        Hold();
        float landed = Feet();
        Console.WriteLine(FormattableString.Invariant($"bodies asked for no walk: stood at {onSlab:F2}, floor gone, landed at {landed:F2}, {Drift():F3} m from where it stood"));
        Check.That(Math.Abs(landed - Low) < Tolerance && Drift() < Tolerance, $"it falls straight down to the floor below, feet at {landed:F2} over {Low}");
    });

    // Slippery footing (#11275): ice slides on and turns wide while staying controllable and climbable on gentle slopes;
    // wet rock applies a milder slickness than ice without breaking traversal.
    Check.Section("slippery footing (#11275): ice slides and turns wide, wet slips gently, and gentle ice slopes stay walkable", () =>
    {
        // Pure footing classification checks.
        Check.Equal(FootingKind.Normal, PlayerFooting.FromBlock(BlockId.Stone).Kind, "dry stone is normal footing");
        Check.Equal(FootingKind.Wet, PlayerFooting.FromBlock(BlockId.SlimyRock).Kind, "slimy rock is wet footing");
        Check.Equal(FootingKind.Wet, PlayerFooting.FromBlock(BlockId.WashedRock).Kind, "washed rock is wet footing");
        Check.Equal(FootingKind.Wet, PlayerFooting.FromBlock(BlockId.Flowstone).Kind, "flowstone is wet footing");
        Check.Equal(FootingKind.Ice, PlayerFooting.FromOverworldWater(wet: true, ice: true, surfaceTop: 10d, feetY: 10.05d).Kind, "frozen overworld lake surface is ice footing");
        Check.Equal(FootingKind.Wet, PlayerFooting.FromOverworldWater(wet: true, ice: false, surfaceTop: 10d, feetY: 10.2d).Kind, "wet river/lake shore is wet footing");
        Check.Equal(FootingKind.Ice, FootingSample.Stronger(FootingSample.Wet("shore"), FootingSample.Ice("overworld-ice")).Kind, "ice overrides wet when overlapping");

        // Build a 4-chunk-long (64 m) flat stone runway + gentle ~12° static-mesh ice slope in the real Engine.
        using SpatialSession runway = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        engine.Voxel.ConfigureMaterialCollision(new VoxelMaterialCollisionRequest(runway, new[] { new VoxelMaterialCollision(StoneSlot, true) }));
        uint[] chunkBlocks = new uint[Edge * Edge * Edge];
        for (int z = 0; z < Edge; z++)
        for (int y = 0; y < StoneTop; y++)
        for (int x = 0; x < Edge; x++)
            chunkBlocks[(z * Edge * Edge) + (y * Edge) + x] = StoneSlot;

        VoxelResidencyOperation[] ops = new VoxelResidencyOperation[4];
        uint[] allBlocks = new uint[chunkBlocks.Length * 4];
        for (int c = 0; c < 4; c++)
        {
            Array.Copy(chunkBlocks, 0, allBlocks, c * chunkBlocks.Length, chunkBlocks.Length);
            ops[c] = new VoxelResidencyOperation(VoxelResidencyOperationKind.Admit, new VoxelChunkIdentity(0, 0, c), (uint)(c * chunkBlocks.Length), (uint)chunkBlocks.Length);
        }
        engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(runway, ops, allBlocks));

        // Add a ~12° sloped ice ramp in x=[10..15], z=[24..38] rising from y=StoneTop at z=38 up to y=StoneTop+3 at z=24.
        Vector3[] rampVerts =
        [
            new Vector3(10f, StoneTop + 3f, 24f),
            new Vector3(15f, StoneTop + 3f, 24f),
            new Vector3(15f, StoneTop, 38f),
            new Vector3(10f, StoneTop, 38f),
            new Vector3(10f, StoneTop + 3f, 16f),
            new Vector3(15f, StoneTop + 3f, 16f),
        ];
        Triangle[] rampTris =
        [
            new Triangle(0, 3, 2),
            new Triangle(0, 2, 1),
            new Triangle(4, 0, 1),
            new Triangle(4, 1, 5),
        ];
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
            runway,
            new[] { new StaticMeshAsset(1UL, 0u, (uint)rampVerts.Length, 0u, (uint)rampTris.Length) },
            rampVerts,
            rampTris,
            new[] { new StaticMeshInstance(1UL, 1UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));

        const float Step = (float)PlayerConstants.ControllerStepSeconds;
        ulong seq = 0;

        (float RunDist, float StopDist, float TurnForwardDrift, float PeakSpeed) MeasureSurface(FootingKind footing)
        {
            CharacterControllerConfig cfg = PlayerBody.WithFooting(body, footing);
            Vector3 at = new(4.5f, StoneTop + (height / 2f) + PlayerConstants.SpawnClearance, 58f);
            CharacterMotion m = PlayerBody.AtRest(at);
            float peak = 0f;

            // Settle for 0.1 s.
            for (int i = 0; i < (int)(0.1f / Step); i++)
            {
                CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    runway, at, m, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, cfg,
                    new CharacterControllerCommand(Vector2.Zero, 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
                at = r.Transform.Translation;
                m = r.Motion;
            }

            float startZ = at.Z;
            // Run forward (-Z) for 1.5 s.
            for (int i = 0; i < (int)(1.5f / Step); i++)
            {
                CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    runway, at, m, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, cfg,
                    new CharacterControllerCommand(new Vector2(0f, 1f), 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
                at = r.Transform.Translation;
                m = r.Motion;
                peak = MathF.Max(peak, new Vector2(m.ControlledVelocity.X, m.ControlledVelocity.Z).Length());
            }

            float releaseZ = at.Z;
            // Release input and coast/brake for 3.0 s.
            for (int i = 0; i < (int)(3.0f / Step); i++)
            {
                CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    runway, at, m, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, cfg,
                    new CharacterControllerCommand(Vector2.Zero, 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
                at = r.Transform.Translation;
                m = r.Motion;
            }
            float stopDist = releaseZ - at.Z;

            // Turn test: run forward 1.2 s, then switch to pure right strafe (+X) for 0.8 s and measure residual forward (-Z) slide.
            at = new(4.5f, StoneTop + (height / 2f) + PlayerConstants.SpawnClearance, 58f);
            m = PlayerBody.AtRest(at);
            for (int i = 0; i < (int)(1.2f / Step); i++)
            {
                CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    runway, at, m, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, cfg,
                    new CharacterControllerCommand(new Vector2(0f, 1f), 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
                at = r.Transform.Translation;
                m = r.Motion;
            }
            float turnStartZ = at.Z;
            for (int i = 0; i < (int)(0.8f / Step); i++)
            {
                CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    runway, at, m, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, cfg,
                    new CharacterControllerCommand(new Vector2(1f, 0f), 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
                at = r.Transform.Translation;
                m = r.Motion;
            }
            float forwardDrift = turnStartZ - at.Z;

            return (startZ - releaseZ, stopDist, forwardDrift, peak);
        }

        var dry = MeasureSurface(FootingKind.Normal);
        var wet = MeasureSurface(FootingKind.Wet);
        var ice = MeasureSurface(FootingKind.Ice);
        Console.WriteLine(FormattableString.Invariant(
            $"footing: dry(stop={dry.StopDist:F2}m turnDrift={dry.TurnForwardDrift:F2}m peak={dry.PeakSpeed:F2}) wet(stop={wet.StopDist:F2}m turnDrift={wet.TurnForwardDrift:F2}m peak={wet.PeakSpeed:F2}) ice(stop={ice.StopDist:F2}m turnDrift={ice.TurnForwardDrift:F2}m peak={ice.PeakSpeed:F2})"));

        Check.That(dry.StopDist > 0f && dry.StopDist < 1.2f, $"dry stone stops crisply ({dry.StopDist:F2} m)");
        Check.That(wet.StopDist > dry.StopDist * 1.4f && wet.StopDist < ice.StopDist * 0.65f,
            $"wet rock stops farther than dry ({dry.StopDist:F2} m) but stays tighter than ice ({ice.StopDist:F2} m): got {wet.StopDist:F2} m");
        Check.That(ice.StopDist > dry.StopDist * 3.0f && ice.StopDist < 15f,
            $"ice slides noticeably past dry stone while remaining bounded/controllable: got {ice.StopDist:F2} m");
        Check.That(ice.TurnForwardDrift > wet.TurnForwardDrift && wet.TurnForwardDrift > dry.TurnForwardDrift,
            $"turning widens progressively from dry ({dry.TurnForwardDrift:F2} m) to wet ({wet.TurnForwardDrift:F2} m) to ice ({ice.TurnForwardDrift:F2} m)");

        // Gentle ~12° ice slope traversal check: player walks smoothly up from y=StoneTop to top terrace y=StoneTop+3 on ice footing.
        CharacterControllerConfig iceCfg = PlayerBody.WithFooting(body, FootingKind.Ice);
        Vector3 slopePos = new(12.5f, StoneTop + (height / 2f) + PlayerConstants.SpawnClearance, 40f);
        CharacterMotion slopeMotion = PlayerBody.AtRest(slopePos);
        float maxSlopeFeetY = 0f;
        for (int i = 0; i < (int)(5.0f / Step) && slopePos.Z > 20f; i++)
        {
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                runway, slopePos, slopeMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, iceCfg,
                new CharacterControllerCommand(new Vector2(0f, 1f), 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
            slopePos = r.Transform.Translation;
            slopeMotion = r.Motion;
            maxSlopeFeetY = MathF.Max(maxSlopeFeetY, slopePos.Y - (height / 2f));
        }
        float slopeFeetY = slopePos.Y - (height / 2f);
        Console.WriteLine(FormattableString.Invariant($"ice slope climb: ended at z={slopePos.Z:F2}, feetY={slopeFeetY:F2}, maxFeetY={maxSlopeFeetY:F2} (target >= {StoneTop + 2.8f:F2})"));
        Check.That(slopePos.Z <= 21f && slopeFeetY >= StoneTop + 2.8f,
            $"gentle ice ramp must remain climbable to the upper terrace (z={slopePos.Z:F2}, feetY={slopeFeetY:F2})");

        // Frozen pool crossing + raised rock bank climb-out check (#11275 R11275-2, R11275-3):
        // Flat frozen pool at y=StoneTop (x in [20..28], z in [16..34]) meeting a raised rock ledge at y=StoneTop+0.50 (z in [4..16]).
        // Verify: crossing the pool runs on Ice grip and slides, stepping out onto the +0.50 m rock bank succeeds under live ice grip,
        // and once on the raised rock ledge (+0.50 m, even right beside the pool edge) footing reverts to dry Normal grip.
        using SpatialSession poolSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1d, 16, VoxelSurfaceMode.DualContouring));
        float bankTop = StoneTop + 0.50f;
        Vector3[] poolVerts =
        [
            // Frozen ice sheet quad at y = StoneTop, x in [20..28], z in [16..34]
            new(20f, StoneTop, 16f), new(28f, StoneTop, 16f), new(28f, StoneTop, 34f), new(20f, StoneTop, 34f),
            // Raised rock bank top at y = StoneTop + 0.50, x in [20..28], z in [4..16]
            new(20f, bankTop, 4f), new(28f, bankTop, 4f), new(28f, bankTop, 16f), new(20f, bankTop, 16f),
            // Vertical rock lip face at z = 16 from StoneTop to bankTop
            new(20f, StoneTop, 16f), new(28f, StoneTop, 16f), new(28f, bankTop, 16f), new(20f, bankTop, 16f),
        ];
        Triangle[] poolTris =
        [
            new(0, 2, 1), new(0, 3, 2),
            new(4, 6, 5), new(4, 7, 6),
            new(8, 10, 9), new(8, 11, 10),
        ];
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
            poolSession,
            new[] { new StaticMeshAsset(0x9002UL, 0, (uint)poolVerts.Length, 0, (uint)poolTris.Length) },
            poolVerts,
            poolTris,
            new[] { new StaticMeshInstance(0x9002UL, 0x9002UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));

        FootingSample PoolFooting(Vector3 feet)
        {
            bool inPoolFootprint = feet.X >= 20f - 0.14f && feet.X <= 28f + 0.14f && feet.Z >= 16f - 0.14f && feet.Z <= 34f + 0.14f;
            return PlayerFooting.FromOverworldWater(inPoolFootprint, true, StoneTop, feet.Y);
        }

        Vector3 poolPos = new(24f, StoneTop + (height / 2f) + PlayerConstants.SpawnClearance, 32f);
        CharacterMotion poolMotion = PlayerBody.AtRest(poolPos);
        int iceSteps = 0, rockBankSteps = 0;
        bool climbedOut = false;
        for (int i = 0; i < (int)(4.5f / Step) && poolPos.Z > 11f; i++)
        {
            Vector3 feet = new(poolPos.X, poolPos.Y - (height / 2f), poolPos.Z);
            FootingSample f = poolMotion.Grounded ? PoolFooting(feet) : FootingSample.Normal;
            if (poolMotion.Grounded)
            {
                if (f.Kind == FootingKind.Ice) iceSteps++;
                else if (feet.Z < 16f && feet.Y >= bankTop - 0.08f) rockBankSteps++;
            }

            CharacterControllerConfig stepCfg = PlayerBody.WithFooting(body, f.Kind);
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                poolSession, poolPos, poolMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, stepCfg,
                new CharacterControllerCommand(new Vector2(0f, 1f), 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
            poolPos = r.Transform.Translation;
            poolMotion = r.Motion;
            if (poolPos.Z < 15.2f && (poolPos.Y - (height / 2f)) >= bankTop - 0.08f)
                climbedOut = true;
        }

        // Release forward input on the raised rock bank right beside the pool: must brake crisply on Normal footing.
        float bankReleaseZ = poolPos.Z;
        for (int i = 0; i < (int)(1.5f / Step); i++)
        {
            Vector3 feet = new(poolPos.X, poolPos.Y - (height / 2f), poolPos.Z);
            FootingSample f = poolMotion.Grounded ? PoolFooting(feet) : FootingSample.Normal;
            CharacterControllerConfig stepCfg = PlayerBody.WithFooting(body, f.Kind);
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                poolSession, poolPos, poolMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, stepCfg,
                new CharacterControllerCommand(Vector2.Zero, 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
            poolPos = r.Transform.Translation;
            poolMotion = r.Motion;
        }

        float bankStopDist = bankReleaseZ - poolPos.Z;
        FootingSample lipEdgeFooting = PoolFooting(new(24f, bankTop + 0.02f, 15.9f));
        Console.WriteLine(FormattableString.Invariant(
            $"frozen pool crossing: iceSteps={iceSteps}, climbedOut={climbedOut}, rockBankSteps={rockBankSteps}, bankStop={bankStopDist:F2}m, lipEdge={lipEdgeFooting}"));
        Check.That(iceSteps > 60 && climbedOut && rockBankSteps > 10,
            $"crossing frozen pool exercises live ice grip and climbs cleanly onto +0.50 m rock bank (iceSteps={iceSteps}, climbedOut={climbedOut}, rockBankSteps={rockBankSteps})");
        Check.That(lipEdgeFooting.Kind == FootingKind.Normal && bankStopDist < 0.8f,
            $"raised +0.50 m rock lip beside frozen pool retains dry Normal grip (lip={lipEdgeFooting}, bankStop={bankStopDist:F2}m)");

        // R11275-7: weather rain cue respects the WeatherExposure shelter boundary while preserving local cues.
        FootingSample exposedStorm = PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.90f, 0f, sheltered: false, 0f);
        FootingSample shelteredCave = PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.90f, 0f, sheltered: true, 0f);
        FootingSample shelteredDrip = PlayerFooting.FromWalkingExternal(FootingSample.Wet("cave-drip"), false, 0.90f, 0f, sheltered: true, 0f);
        FootingSample shelteredChem = PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.90f, 0f, sheltered: true, 0.80f);
        Check.That(exposedStorm == FootingSample.Wet("rain-wet")
            && shelteredCave.Kind == FootingKind.Normal
            && shelteredDrip == FootingSample.Wet("cave-drip")
            && shelteredChem == FootingSample.Wet("chemistry-wet"),
            $"weather footing shelter gate (exposed={exposedStorm}, sheltered={shelteredCave}, drip={shelteredDrip}, chem={shelteredChem})");

        // R11275-8: crouching in place on a half-voxel surface (Y = StoneTop + 0.50 = 8.50 m) lowers the capsule
        // centre by (StandingHeight - CrouchedHeight)/2 = 0.375 m, but stance-aware feet and ChemistryModule's
        // underfoot cell sample stay locked to the same damp surface cell (Y = 8) rather than dropping to Y = 7.
        Vector3 stancePos = new(24f, bankTop + (height / 2f) + PlayerConstants.SpawnClearance, 10f);
        CharacterMotion stanceMotion = PlayerBody.AtRest(stancePos);
        for (int i = 0; i < 40; i++)
        {
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                poolSession, stancePos, stanceMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                new CharacterControllerCommand(Vector2.Zero, 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, ++seq)));
            stancePos = r.Transform.Translation;
            stanceMotion = r.Motion;
        }
        float standingCentreY = stancePos.Y;
        Vector3 standingFeet = stancePos - (Vector3.UnitY * (PlayerBody.Height(stanceMotion.Stance) / 2f));
        (long X, long Y, long Z) standingCell = PlayerFooting.UnderfootCell(standingFeet);

        for (int i = 0; i < 40; i++)
        {
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                poolSession, stancePos, stanceMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                new CharacterControllerCommand(Vector2.Zero, 0f, false, false, true, Vector3.Zero, Vector3.Zero, Step, ++seq)));
            stancePos = r.Transform.Translation;
            stanceMotion = r.Motion;
        }
        float crouchedCentreY = stancePos.Y;
        Vector3 crouchedFeet = stancePos - (Vector3.UnitY * (PlayerBody.Height(stanceMotion.Stance) / 2f));
        (long X, long Y, long Z) crouchedCell = PlayerFooting.UnderfootCell(crouchedFeet);
        float MoistureAt((long X, long Y, long Z) c) => c.Y == StoneTop ? 0.8f : 0f;
        FootingSample standingChemFooting = PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0f, 0f, sheltered: false, MoistureAt(standingCell));
        FootingSample crouchedChemFooting = PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0f, 0f, sheltered: false, MoistureAt(crouchedCell));
        Console.WriteLine(FormattableString.Invariant(
            $"crouch chemistry footing: standingCentre={standingCentreY:F3}->feet={standingFeet.Y:F3}->cellY={standingCell.Y} ({standingChemFooting}); crouchedCentre={crouchedCentreY:F3}->feet={crouchedFeet.Y:F3}->cellY={crouchedCell.Y} ({crouchedChemFooting})"));
        Check.That(stanceMotion.Grounded && stanceMotion.Stance == CharacterStance.Crouched
            && MathF.Abs((standingCentreY - crouchedCentreY) - ((PlayerConstants.StandingHeight - PlayerConstants.CrouchedHeight) / 2f)) < 0.05f,
            $"crouching in place lowers capsule centre by 0.375 m while staying grounded (drop={standingCentreY - crouchedCentreY:F3}m, stance={stanceMotion.Stance})");
        Check.That(standingCell == crouchedCell && standingCell.Y == StoneTop
            && standingChemFooting == FootingSample.Wet("chemistry-wet")
            && crouchedChemFooting == FootingSample.Wet("chemistry-wet"),
            $"standing and crouching on the same half-voxel surface sample the same damp chemistry cell (standing={standingCell.Y}/{standingChemFooting}, crouched={crouchedCell.Y}/{crouchedChemFooting})");
    });

    // Engine-backed mist-sump guideline dry-bank connectivity (#10173, R10173-1..R10173-4):
    // verifies real Engine collision navigation + ReplaceNavigationTraversal mist closure over:
    //  1) narrow mist bridge with 12 m side drop-offs (air beside mist is NOT walkable),
    //  2) 26-degree walkable ridge on the starting bank (climbable dry route stays same bank),
    //  3) solid rib x=28..30, z=46..55 on the starting bank (dry path behind rib stays same bank).
    Check.Section("guideline Engine-backed dry-bank navigation handles drops, walkable ridges, and solid ribs (#10173)", () =>
    {
        static void AddQuad(List<Vector3> verts, List<Triangle> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            uint o = (uint)verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            tris.Add(new Triangle(o, o + 1, o + 2));
            tris.Add(new Triangle(o, o + 2, o + 3));
        }

        static void AddBox(List<Vector3> verts, List<Triangle> tris, float x0, float y0, float z0, float x1, float y1, float z1)
        {
            // Top (+Y), Bottom (-Y), West (-X), East (+X), North (-Z), South (+Z) with CCW outward winding.
            AddQuad(verts, tris, new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0));
            AddQuad(verts, tris, new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1));
            AddQuad(verts, tris, new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0));
            AddQuad(verts, tris, new(x1, y0, z1), new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1));
            AddQuad(verts, tris, new(x1, y0, z0), new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0));
            AddQuad(verts, tris, new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1));
        }

        static void PublishMesh(IEngineContext ctx, SpatialSession targetSession, List<Vector3> verts, List<Triangle> tris)
        {
            StaticMeshAsset[] assets = [new StaticMeshAsset(10173UL, 0U, (uint)verts.Count, 0U, (uint)tris.Count)];
            StaticMeshInstance[] instances = [new StaticMeshInstance(10173UL, 10173UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One))];
            ctx.Spatial.ReplaceCollision(new CollisionReplaceRequest(targetSession, assets, verts.ToArray(), tris.ToArray(), instances));
        }

        static Vector3 Identity(Vector3 p) => p;

        // 1. Narrow mist bridge (x=22..26, z=21..41, y=2) with 12 m drop-offs (y=-10) on either side (R10173-4, R10173-1, R10173-3).
        using (SpatialSession bridgeSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes)))
        using (GuidelineDryNavigation dryNav = new(engine))
        {
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            AddBox(verts, tris, 18f, 0f, 41f, 30f, 2f, 48f);   // Starting dry bank (y=2)
            AddBox(verts, tris, 22f, 0f, 21f, 26f, 2f, 41f);   // Narrow mist bridge (y=2)
            AddBox(verts, tris, 18f, 0f, 14f, 30f, 2f, 21f);   // Far dry bank (y=2)
            AddBox(verts, tris, 10f, -12f, 14f, 38f, -10f, 48f); // Deep drop floor (y=-10)
            PublishMesh(engine, bridgeSession, verts, tris);

            static bool BridgeMist(Vector3 p) =>
                p.X >= 22f && p.X <= 26f && p.Z >= 21f && p.Z <= 41f && p.Y >= 1f && p.Y <= 5f;
            GuidelineBankRelation BridgeClassify(Vector3 a, Vector3 b) =>
                dryNav.ClassifyBank(bridgeSession, a, b, Identity, Identity, BridgeMist);

            // 1a. Intact crossing (24,2,44) -> (24,2,18) MUST auto-secure (air beside bridge is unsupported, NOT walkable!).
            GuidelineSimulation intact = new();
            Check.Equal(GuidelineEvent.Anchored, intact.ToggleAt(new Vector3(24f, 2f, 44f), false, BridgeClassify),
                "bridge: anchor at (24,2,44)");
            bool securedBridge = false;
            for (int i = 0; i < 180; i++)
            {
                Vector3 p = new(24f, 2f, 44f - (26f * ((i + 1) / 180f))); // (24,2,44) -> (24,2,18)
                GuidelineEvent ev = intact.Step(1d / 60d, p, BridgeMist(p + Vector3.UnitY), BridgeMist, null, BridgeClassify);
                if (ev.HasFlag(GuidelineEvent.Secured)) securedBridge = true;
            }
            Check.That(securedBridge && intact.Status == GuidelineStatus.Secured && !intact.IsAttackable,
                $"R10173-4: intact crossing over narrow mist bridge with 12 m side drops secures on far bank (status={intact.Status}, mist={intact.MistLengthMetres:F2}m)");

            // 1b. Cut mid-crossing at (24,2,31), continue to far bank (24,2,18), press L -> BLOCKED (cannot bypass via air!), return to (24,2,44) -> ALLOWED.
            GuidelineSimulation bridgeCut = new();
            Check.Equal(GuidelineEvent.Anchored, bridgeCut.ToggleAt(new Vector3(24f, 2f, 44f), false, BridgeClassify),
                "bridge cut: anchor at (24,2,44)");
            Vector3 startAnchor = bridgeCut.StartAnchor!.Value;
            for (int i = 0; i < 90; i++)
            {
                Vector3 p = new(24f, 2f, 44f - (13f * ((i + 1) / 90f))); // -> (24,2,31)
                bridgeCut.Step(1d / 60d, p, BridgeMist(p + Vector3.UnitY), BridgeMist, null, BridgeClassify);
            }
            Check.Equal(GuidelineEvent.Severed, bridgeCut.SeverAt(bridgeCut.Nodes.Count / 2), "bridge cut: sever at (24,2,31)");
            Check.Equal(GuidelineEvent.AnchorBlocked, bridgeCut.ToggleAt(new Vector3(24f, 2f, 31f), true, BridgeClassify),
                "bridge cut: L at (24,2,31) in mist blocked");
            for (int i = 0; i < 90; i++)
            {
                Vector3 p = new(24f, 2f, 31f - (13f * ((i + 1) / 90f))); // -> (24,2,18)
                bridgeCut.Step(1d / 60d, p, BridgeMist(p + Vector3.UnitY), BridgeMist, null, BridgeClassify);
            }
            Check.Equal(GuidelineEvent.AnchorBlocked, bridgeCut.ToggleAt(new Vector3(24f, 2f, 18f), false, BridgeClassify),
                "R10173-1/3/4: L on far bank (24,2,18) over drop-flanked mist bridge is blocked");
            Check.That(bridgeCut.Status == GuidelineStatus.Severed && bridgeCut.Integrity <= 0f && bridgeCut.StartAnchor == startAnchor,
                "bridge cut: far-bank L preserves Severed, 0 integrity, and original anchor");
            Check.Equal(GuidelineEvent.Anchored, bridgeCut.ToggleAt(new Vector3(24f, 2f, 44f), false, BridgeClassify),
                "bridge cut: returning to starting bank (24,2,44) allows L recovery");
            Check.That(bridgeCut.Status == GuidelineStatus.Laying && bridgeCut.Integrity >= 99.9f,
                "bridge cut: starting-bank recovery restores Laying with full integrity");

            // 1c. R10173-5: Low mist (top y=3.6) on narrow bridge — jumping in place at (24,2,30) up to (24,2.625,30) lifts
            // the waist sample above y=3.6, but MUST NOT secure via Step or manual L, and must stay attackable after landing.
            using GuidelineDryNavigation lowMistNav = new(engine);
            static bool LowBridgeMist(Vector3 p) =>
                p.X >= 22f && p.X <= 26f && p.Z >= 21f && p.Z <= 41f && p.Y >= 1f && p.Y <= 3.6f;
            GuidelineBankRelation LowBridgeClassify(Vector3 a, Vector3 b) =>
                lowMistNav.ClassifyBank(bridgeSession, a, b, Identity, Identity, LowBridgeMist);

            GuidelineSimulation jumpLine = new();
            Check.Equal(GuidelineEvent.Anchored, jumpLine.ToggleAt(new Vector3(24f, 2f, 44f), false, LowBridgeClassify),
                "R10173-5: anchor at (24,2,44) above low mist");
            for (int i = 0; i < 100; i++)
            {
                Vector3 p = new(24f, 2f, 44f - (14f * ((i + 1) / 100f))); // (24,2,44) -> (24,2,30)
                jumpLine.Step(1d / 60d, p, LowBridgeMist(p + Vector3.UnitY), LowBridgeMist, null, LowBridgeClassify);
            }
            Check.Equal(GuidelineStatus.Laying, jumpLine.Status, "R10173-5: Laying at (24,2,30) inside low mist");
            // Jump arc in place at (24, 2 -> 2.625 -> 2, 30), exercising both automatic Step and manual L at jump apex!
            float[] jumpHeights = [2.2f, 2.45f, 2.625f, 2.625f, 2.45f, 2.2f, 2.0f];
            foreach (float jy in jumpHeights)
            {
                Vector3 jp = new(24f, jy, 30f);
                GuidelineEvent ev = jumpLine.Step(1d / 60d, jp, LowBridgeMist(jp + Vector3.UnitY), LowBridgeMist, null, LowBridgeClassify);
                Check.That(!ev.HasFlag(GuidelineEvent.Secured) && jumpLine.Status == GuidelineStatus.Laying,
                    $"R10173-5: jump step at y={jy:F3} above low mist must not auto-secure (event={ev}, status={jumpLine.Status})");
            }
            Vector3 jumpApex = new(24f, 2.625f, 30f);
            GuidelineEvent apexL = jumpLine.ToggleAt(jumpApex, LowBridgeMist(jumpApex + Vector3.UnitY), LowBridgeClassify);
            Check.That(apexL != GuidelineEvent.Secured && jumpLine.Status == GuidelineStatus.Laying,
                $"R10173-5: manual L at jump apex (24,2.625,30) above low mist must not secure (event={apexL}, status={jumpLine.Status})");
            // Land back in mist at (24,2,30): line remains Laying and attackable by fade-ribbons.
            jumpLine.Step(1d / 60d, new Vector3(24f, 2f, 30f), true, LowBridgeMist, null, LowBridgeClassify);
            Check.That(jumpLine.Status == GuidelineStatus.Laying && jumpLine.IsAttackable
                && jumpLine.SelectTargetFor(new Vector3(24f, 2f, 32f)) is not null,
                "R10173-5: after landing back in low mist, line remains Laying and attackable");
            // Continuing to the confirmed dry far bank (24,2,18) DOES secure cleanly.
            bool securedAfterJump = false;
            for (int i = 0; i < 100; i++)
            {
                Vector3 p = new(24f, 2f, 30f - (12f * ((i + 1) / 100f))); // (24,2,30) -> (24,2,18)
                GuidelineEvent ev = jumpLine.Step(1d / 60d, p, LowBridgeMist(p + Vector3.UnitY), LowBridgeMist, null, LowBridgeClassify);
                if (ev.HasFlag(GuidelineEvent.Secured)) securedAfterJump = true;
            }
            Check.That(securedAfterJump && jumpLine.Status == GuidelineStatus.Secured,
                "R10173-5: reaching confirmed dry far bank (24,2,18) after low-mist jump secures cleanly");
            // Also verify Inactive anchor attempt mid-jump above low mist is blocked!
            GuidelineSimulation airAnchor = new();
            Check.Equal(GuidelineEvent.AnchorBlocked, airAnchor.ToggleAt(jumpApex, LowBridgeMist(jumpApex + Vector3.UnitY), LowBridgeClassify),
                "R10173-5: pressing L mid-jump above low mist while Inactive is blocked");

            // 1d. R10173-6: Jumping from the mist lip (24,2,21) onto the far bank (24,2,20.8) and stopping after landing
            // must secure immediately once Grounded becomes true, without needing another step outside a cache radius.
            bool grounded = true;
            GuidelineBankRelation GroundedBridgeClassify(Vector3 a, Vector3 b) =>
                !grounded ? GuidelineBankRelation.NoDryGround : BridgeClassify(a, b);
            GuidelineSimulation jumpToFar = new();
            Check.Equal(GuidelineEvent.Anchored, jumpToFar.ToggleAt(new Vector3(24f, 2f, 44f), false, GroundedBridgeClassify),
                "R10173-6: anchor at (24,2,44)");
            for (int i = 0; i < 160; i++)
            {
                Vector3 p = new(24f, 2f, 44f - (23f * ((i + 1) / 160f))); // walk to mist lip (24,2,21)
                jumpToFar.Step(1d / 60d, p, BridgeMist(p + Vector3.UnitY), BridgeMist, null, GroundedBridgeClassify);
            }
            Check.Equal(GuidelineStatus.Laying, jumpToFar.Status, "R10173-6: still Laying at mist lip (24,2,21)");
            // Airborne over far bank just 8 cm above landing spot (24, 2.08, 20.8): must stay Laying while !grounded!
            grounded = false;
            Vector3 airborneJustAboveLanding = new(24f, 2.08f, 20.8f);
            GuidelineEvent airEv = jumpToFar.Step(1d / 60d, airborneJustAboveLanding, BridgeMist(airborneJustAboveLanding + Vector3.UnitY), BridgeMist, null, GroundedBridgeClassify);
            Check.That(!airEv.HasFlag(GuidelineEvent.Secured) && jumpToFar.Status == GuidelineStatus.Laying,
                "R10173-6: airborne frame 8 cm above far bank stays Laying");
            // Land at (24, 2.0, 20.8) — only 8 cm away — and stop moving: MUST secure immediately on the landing frame!
            grounded = true;
            Vector3 landedSpot = new(24f, 2f, 20.8f);
            GuidelineEvent landEv = jumpToFar.Step(1d / 60d, landedSpot, BridgeMist(landedSpot + Vector3.UnitY), BridgeMist, null, GroundedBridgeClassify);
            Check.That(landEv.HasFlag(GuidelineEvent.Secured) && jumpToFar.Status == GuidelineStatus.Secured && !jumpToFar.IsAttackable,
                $"R10173-6: landing on dry far bank (24,2,20.8) after airborne frame secures immediately without another step (event={landEv}, status={jumpToFar.Status})");
        }

        // 2. Starting bank divided by a 26-degree walkable ridge (x=24.5..33.5, peak y=4.2 at x=29, z=46..62) (R10173-2).
        using (SpatialSession ridgeSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes)))
        using (GuidelineDryNavigation dryNav = new(engine))
        {
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            // Enclosed flat chamber floor y=2 (x=1..46, z=1..62) + outer walls so no off-map bypass exists.
            AddBox(verts, tris, 1f, 0f, 1f, 47f, 2f, 63f);
            AddBox(verts, tris, 0f, 2f, 1f, 1f, 12f, 63f);   // West wall
            AddBox(verts, tris, 47f, 2f, 1f, 48f, 12f, 63f); // East wall
            AddBox(verts, tris, 1f, 2f, 0f, 47f, 12f, 1f);   // North wall
            AddBox(verts, tris, 1f, 2f, 62f, 47f, 12f, 63f); // Rear south wall at z=62
            // 26-degree walkable triangular prism ridge across x=24.5..33.5, crest y=4.2 at x=29, running z=46..62.
            AddQuad(verts, tris, new(24.5f, 2f, 46f), new(24.5f, 2f, 62f), new(29f, 4.2f, 62f), new(29f, 4.2f, 46f));
            AddQuad(verts, tris, new(29f, 4.2f, 46f), new(29f, 4.2f, 62f), new(33.5f, 2f, 62f), new(33.5f, 2f, 46f));
            PublishMesh(engine, ridgeSession, verts, tris);

            static bool ChamberMist(Vector3 p) =>
                p.X >= 1.5f && p.X <= 46.5f && p.Z >= 16f && p.Z <= 46f && p.Y >= 1.75f && p.Y <= 7.75f;
            GuidelineBankRelation RidgeClassify(Vector3 a, Vector3 b) =>
                dryNav.ClassifyBank(ridgeSession, a, b, Identity, Identity, ChamberMist);

            GuidelineSimulation ridgeRetreat = new();
            Check.Equal(GuidelineEvent.Anchored, ridgeRetreat.ToggleAt(new Vector3(24f, 2f, 54f), false, RidgeClassify),
                "ridge: anchor at (24,2,54)");
            for (int i = 0; i < 120; i++)
            {
                Vector3 p = new(24f, 2f, 54f - (16f * ((i + 1) / 120f))); // -> (24,2,38)
                ridgeRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RidgeClassify);
            }
            for (int i = 0; i < 90; i++)
            {
                Vector3 p = new(24f + (11f * ((i + 1) / 90f)), 2f, 38f); // -> (35,2,38)
                ridgeRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RidgeClassify);
            }
            for (int i = 0; i < 160; i++)
            {
                Vector3 p = new(35f, 2f, 38f + (16f * ((i + 1) / 160f))); // -> (35,2,54) across (35,2,46.04)
                GuidelineEvent ev = ridgeRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RidgeClassify);
                Check.That(!ev.HasFlag(GuidelineEvent.Secured), $"R10173-2 ridge: retreat step at (35,2,{p.Z:F2}) must not emit Secured");
            }
            Check.That(ridgeRetreat.Status == GuidelineStatus.Laying && ridgeRetreat.IsAttackable,
                "R10173-2 ridge: lateral retreat across walkable 26-degree ridge keeps line Laying and vulnerable");
            GuidelineEvent ridgeL = ridgeRetreat.ToggleAt(new Vector3(35f, 2f, 46.04f), false, RidgeClassify);
            Check.That(ridgeL != GuidelineEvent.Secured && ridgeRetreat.Status == GuidelineStatus.Laying,
                $"R10173-2 ridge: pressing L at (35,2,46.04) must not secure (event={ridgeL})");
            // Crossing to Far Safe Bank (35,2,10) across the mist MUST secure!
            bool ridgeFarSecured = false;
            for (int i = 0; i < 300; i++)
            {
                Vector3 p = new(35f, 2f, 54f - (44f * ((i + 1) / 300f)));
                GuidelineEvent ev = ridgeRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RidgeClassify);
                if (ev.HasFlag(GuidelineEvent.Secured)) ridgeFarSecured = true;
            }
            Check.That(ridgeFarSecured && ridgeRetreat.Status == GuidelineStatus.Secured,
                "R10173-2 ridge: crossing to opposite mouth (35,2,10) auto-secures cleanly");
        }

        // 3. Starting bank with solid rib x=28..30, z=46..55 and dry corridor behind at z=56..61 (R10173-2).
        using (SpatialSession ribSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes)))
        using (GuidelineDryNavigation dryNav = new(engine))
        {
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            AddBox(verts, tris, 1f, 0f, 1f, 47f, 2f, 63f);
            AddBox(verts, tris, 0f, 2f, 1f, 1f, 12f, 63f);
            AddBox(verts, tris, 47f, 2f, 1f, 48f, 12f, 63f);
            AddBox(verts, tris, 1f, 2f, 0f, 47f, 12f, 1f);
            AddBox(verts, tris, 1f, 2f, 62f, 47f, 12f, 63f);
            AddBox(verts, tris, 28f, 2f, 46f, 30f, 8f, 55f); // Solid rib x=28..30, z=46..55
            PublishMesh(engine, ribSession, verts, tris);

            static bool ChamberMist(Vector3 p) =>
                p.X >= 1.5f && p.X <= 46.5f && p.Z >= 16f && p.Z <= 46f && p.Y >= 1.75f && p.Y <= 7.75f;
            GuidelineBankRelation RibClassify(Vector3 a, Vector3 b) =>
                dryNav.ClassifyBank(ribSession, a, b, Identity, Identity, ChamberMist);

            GuidelineSimulation ribRetreat = new();
            Check.Equal(GuidelineEvent.Anchored, ribRetreat.ToggleAt(new Vector3(24f, 2f, 54f), false, RibClassify),
                "rib: anchor at (24,2,54)");
            for (int i = 0; i < 120; i++)
            {
                Vector3 p = new(24f, 2f, 54f - (16f * ((i + 1) / 120f)));
                ribRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RibClassify);
            }
            for (int i = 0; i < 90; i++)
            {
                Vector3 p = new(24f + (11f * ((i + 1) / 90f)), 2f, 38f);
                ribRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RibClassify);
            }
            for (int i = 0; i < 180; i++)
            {
                Vector3 p = new(35f, 2f, 38f + (18f * ((i + 1) / 180f))); // -> (35,2,56)
                GuidelineEvent ev = ribRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RibClassify);
                Check.That(!ev.HasFlag(GuidelineEvent.Secured), $"R10173-2 rib: retreat step at (35,2,{p.Z:F2}) must not emit Secured");
            }
            Check.That(ribRetreat.Status == GuidelineStatus.Laying && ribRetreat.IsAttackable,
                "R10173-2 rib: retreating behind solid rib x=28..30, z=46..55 keeps line Laying and vulnerable");
            bool ribFarSecured = false;
            for (int i = 0; i < 300; i++)
            {
                Vector3 p = new(35f, 2f, 56f - (46f * ((i + 1) / 300f))); // -> (35,2,10)
                GuidelineEvent ev = ribRetreat.Step(1d / 60d, p, ChamberMist(p + Vector3.UnitY), ChamberMist, null, RibClassify);
                if (ev.HasFlag(GuidelineEvent.Secured)) ribFarSecured = true;
            }
            Check.That(ribFarSecured && ribRetreat.Status == GuidelineStatus.Secured,
                "R10173-2 rib: crossing to opposite mouth (35,2,10) auto-secures cleanly");
        }
    });
    Check.Section("starting climb reach constant matches PlayerStamina and CharacterRules", () =>
    {
        double derived = PlayerStamina.ClimbReachMetres(
            CharacterRules.Derive(CharacterAttributes.Starting, CharacterRules.MinimumLevel).MaximumStamina);
        Check.Equal(derived, PlayerConstants.StartingClimbReachMetres,
            "PlayerConstants.StartingClimbReachMetres must stay aligned with starting stamina and climb speed");
    });
});

return Check.Finish("PlayerBody");
