using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.FirstPerson;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Options;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Footwork;
using RustyWorlds.Holding;
using RustyWorlds.Living;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Time;
using RustyWorlds.Walking;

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
    BodySize standingBody = new(body.Shape.Radius, height);
    // Engulfed 1 m into the stone top (feet at StoneTop - 1, top above StoneTop): deep enough for Engine refusal,
    // without being sealed completely beneath a separate overhead floor slab.
    Vector3 sunkFeet = new(8.5f, StoneTop - 1f, 8.5f);
    Vector3 sunk = PlayerRecovery.ToCapsuleCentre(sunkFeet, height, body.Shape.ContactSkin);
    Vector3 standingFeet = new(8.5f, StoneTop, 8.5f);
    WalkGround voxelGround = new(new Barriers(engine.Spatial, session));
    EngineCallException? sunkRefusal = null;

    Check.Section("the Engine refuses a step deep in collision with the code recovery listens for", () =>
    {
        try
        {
            engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, sunk, PlayerBody.AtRest(sunk), default,
                ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                body, default(CharacterControllerCommand) with { StepSeconds = (float)PlayerConstants.ControllerStepSeconds, Sequence = 1UL }));
        }
        catch (EngineCallException caught)
        {
            sunkRefusal = caught;
        }

        Check.That(sunkRefusal is not null && PlayerRecovery.IsPenetration(sunkRefusal),
            $"a body {StoneTop - sunk.Y:F0} m into stone must be refused with {PlayerRecovery.PenetrationCode}, was {sunkRefusal?.Message ?? "accepted"}");
    });

    Check.Section("BodyRecovery stands a sunk body at the first clear place above and adjusts velocity", () =>
    {
        BodyRecovery recovery = PlayerRecovery.Create();
        CharacterMotion movingIntoStone = PlayerBody.AtRest(sunk) with
        {
            ControlledVelocity = new Vector3(1.5f, -4f, 0f),
        };
        Spot stuckSpot = new(PlayerRecovery.OverworldPlace, sunkFeet, 0f);
        RecoveryResult result = recovery.Recover(
            voxelGround, in stuckSpot, in movingIntoStone, standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: sunkRefusal);

        Check.Equal(RecoveryOutcome.Recovered, result.Outcome, $"sunk body must recover above stone ({result.Report.Reason})");
        Check.Equal(RecoverySource.Above, result.Report.Source, "with no remembered spot, recovery searches straight above");
        Check.That(result.Spot is Spot found && found.Feet.Y >= StoneTop - 0.02f && found.Feet.Y <= StoneTop + 0.3f,
            $"recovered feet must stand on stone top {StoneTop}, was {result.Spot?.Feet}");
        // AdjustMotion strips only downward velocity pointing back into stone, keeping tangential X speed.
        Check.That(result.Motion.ControlledVelocity.Y >= -1e-4f && MathF.Abs(result.Motion.ControlledVelocity.X - 1.5f) < 0.05f,
            $"AdjustMotion must remove only obstacle-directed velocity (got {result.Motion.ControlledVelocity})");

        if (result.Spot is Spot placed)
        {
            Vector3 centre = PlayerRecovery.ToCapsuleCentre(placed.Feet, height, body.Shape.ContactSkin);
            CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, centre, result.Motion, default,
                ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                body, default(CharacterControllerCommand) with { StepSeconds = (float)PlayerConstants.ControllerStepSeconds, Sequence = 2UL }));
            Check.That(receipt.Transform.Translation.Y >= StoneTop + (height / 2f) - body.Recovery.NormalNudge,
                $"the next step from the recovered place must go ahead with the body on the stone, was at {receipt.Transform.Translation.Y:F2}");
        }
    });

    Check.Section("BodyRecovery remembers last sound spot in place coordinates and recovers back to it", () =>
    {
        BodyRecovery recovery = PlayerRecovery.Create();
        Spot remembered = new(PlayerRecovery.OverworldPlace, standingFeet, 0.5f);
        recovery.NoteHealthy(in remembered, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);

        Spot stuckSpot = new(PlayerRecovery.OverworldPlace, sunkFeet, 0f);
        RecoveryResult result = recovery.Recover(
            voxelGround, in stuckSpot, PlayerBody.AtRest(sunk), standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: sunkRefusal);

        Check.Equal(RecoveryOutcome.Recovered, result.Outcome, $"should recover to remembered spot ({result.Report.Reason})");
        Check.Equal(RecoverySource.Remembered, result.Report.Source, "remembered sound spot wins on tie/nearest");
        Check.That(result.Spot is Spot chosen && Vector3.Distance(chosen.Feet, standingFeet) < 0.05f,
            $"recovered spot must match remembered standing feet {standingFeet}, was {result.Spot?.Feet}");
    });

    Check.Section("BodyRecovery holds stable when buried deeper than reach, throttles retries, and ignores missing/pending cases", () =>
    {
        Vector3 buried = sunk with { Y = (height / 2f) + PlayerConstants.SpawnClearance };
        Vector3 buriedFeet = PlayerRecovery.ToFeet(buried, height);
        EngineCallException? buriedRefusal = null;
        try
        {
            engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, buried, PlayerBody.AtRest(buried), default,
                ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                body, default(CharacterControllerCommand) with { StepSeconds = (float)PlayerConstants.ControllerStepSeconds, Sequence = 3UL }));
        }
        catch (EngineCallException caught)
        {
            buriedRefusal = caught;
        }
        Check.That(buriedRefusal is not null && PlayerRecovery.IsPenetration(buriedRefusal), "deeply buried capsule must be refused");

        BodyRecovery recovery = PlayerRecovery.Create();
        Spot buriedSpot = new(PlayerRecovery.OverworldPlace, buriedFeet, 0f);

        // Missing failure -> Ignored (never moves).
        RecoveryResult ignored = recovery.Recover(
            voxelGround, in buriedSpot, PlayerBody.AtRest(buried), standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: null);
        Check.Equal(RecoveryOutcome.Ignored, ignored.Outcome, "null failure must return Ignored");

        // Pending colliders -> WaitingForColliders (never moves).
        RecoveryResult waiting = recovery.Recover(
            voxelGround, in buriedSpot, PlayerBody.AtRest(buried), standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            collidersPending: true, failure: buriedRefusal);
        Check.Equal(RecoveryOutcome.WaitingForColliders, waiting.Outcome, "pending colliders must never teleport the body");

        // Colliders ready, buried deeper than reach -> HeldNoCandidate, FirstNotice once, then throttled until RetrySeconds.
        RecoveryResult firstHold = recovery.Recover(
            voxelGround, in buriedSpot, PlayerBody.AtRest(buried), standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: buriedRefusal, elapsedSeconds: 1f / 60f, groundRevision: 1);
        Check.Equal(RecoveryOutcome.HeldNoCandidate, firstHold.Outcome, "deeply buried body must stay put");
        Check.That(firstHold.FirstNotice && firstHold.Searched && recovery.Held, "first hold notifies once and searches");

        RecoveryResult throttled = recovery.Recover(
            voxelGround, in buriedSpot, PlayerBody.AtRest(buried), standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: buriedRefusal, elapsedSeconds: 0.25f, groundRevision: 1);
        Check.Equal(RecoveryOutcome.HeldNoCandidate, throttled.Outcome, "throttled retry stays HeldNoCandidate");
        Check.That(!throttled.FirstNotice && !throttled.Searched, "throttled retry within RetrySeconds skips redundant search and notice");
    });

    // A river's current on a swimmer (#9879, #13244): shared RustyWorlds.Moving.InWater builds exposure after a grace,
    // ramps smoothly to full force, weakens stroke to CharacterRules.SwimStroke, drains at 2x outside moving water,
    // and transfers carry once into ControlledVelocity on bank exit without allocating.
    Check.Section("a current sweeps a weak swimmer back and a strong one holds against it (shared InWater)", () =>
    {
        CharacterAttributes currentAttrs = CharacterAttributes.Starting;
        InWater rules = PlayerSwimming.Create(() => currentAttrs);
        BodySize standing = new(PlayerConstants.CapsuleRadius, height);
        WaterFact flowingFact = WaterFact.Flowing(surface: StoneTop + 3f, bed: StoneTop, current: new Vector3(2f, 0f, 0f), extent: PlayerConstants.WaterExtent);
        WaterFact stillFact = WaterFact.Flowing(surface: StoneTop + 3f, bed: StoneTop, current: new Vector3(0.01f, 0f, 0f), extent: PlayerConstants.WaterExtent);
        Vector3 feetIn = new(8.5f, StoneTop + 1.0f, 8.5f);
        CharacterMotion restMotion = PlayerBody.AtRest(feetIn + (Vector3.UnitY * (height * 0.5f)));

        SwimPlan gracePlan = rules.Prepare(flowingFact, feetIn, standing, verticalIntent: 0f, seconds: 0.5f, restMotion);
        Check.That(MathF.Abs(gracePlan.CurrentShare - PlayerSwimming.CurrentGraceShare) < 1e-6f
            && MathF.Abs(gracePlan.Carries.X - (2f * PlayerSwimming.CurrentGraceShare)) < 1e-5f
            && gracePlan.Movement.Speed > PlayerConstants.WaterSpeed * 0.8f,
            "within the grace the current only tugs, and the swimmer keeps most of their stroke");

        SwimPlan fullPlan = gracePlan;
        for (int i = 0; i < 10; i++)
            fullPlan = rules.Prepare(flowingFact, feetIn, standing, verticalIntent: 0f, seconds: 0.5f, restMotion);
        Check.That(MathF.Abs(fullPlan.CurrentShare - 1f) < 1e-6f
            && MathF.Abs(fullPlan.Carries.X - 2f) < 1e-5f
            && MathF.Abs(fullPlan.Movement.Speed - (float)CharacterRules.SwimStroke(CharacterAttributes.Starting)) < 1e-5f,
            "past the grace and the ramp the current bears in full, and the swimmer strokes only as strongly as they are");

        // Save/restore mid-ramp preserves exposure without restarting grace.
        float held = rules.CurrentExposure;
        WaterSaveState savedMid = rules.Read();
        InWater restored = PlayerSwimming.Create(() => currentAttrs);
        restored.Restore(savedMid);
        Check.That(MathF.Abs(restored.CurrentExposure - held) < 1e-5f && restored.Swimming,
            "WaterSaveState round-trip preserves current exposure and swimming mode");

        // Bank exit transfers last water carry once into ControlledVelocity and clears ExternalVelocity; exposure drains at 2x.
        CharacterMotion carriedMotion = restMotion with { ControlledVelocity = new Vector3(0.5f, 0f, 0f), ExternalVelocity = new Vector3(2f, 0f, 0f) };
        SwimPlan exitPlan = restored.Prepare(WaterFact.Dry, feetIn, standing, verticalIntent: 0f, seconds: 1f, carriedMotion);
        Check.That(exitPlan.ExitedSwimming
            && exitPlan.Carries == Vector3.Zero
            && exitPlan.Motion.ExternalVelocity == Vector3.Zero
            && exitPlan.Motion.ControlledVelocity == new Vector3(2.5f, 0f, 0f)
            && MathF.Abs(restored.CurrentExposure - (held - PlayerSwimming.CurrentRecoverRate)) < 1e-4f,
            "leaving moving water transfers carry once into ControlledVelocity, clears ExternalVelocity, and drains exposure at 2x");

        SwimPlan stillPlan = restored.Prepare(stillFact, feetIn, standing, verticalIntent: 0f, seconds: 1f, restMotion);
        Check.That(stillPlan.Carries == Vector3.Zero && MathF.Abs(stillPlan.Movement.Speed - PlayerConstants.WaterSpeed) < 1e-5f,
            "still water leaves swimming at full base speed with zero carry");
        Check.That(CharacterRules.SwimStroke(new CharacterAttributes(10, 5, 10, 5)) > CharacterRules.SwimStroke(CharacterAttributes.Starting)
            && CharacterRules.SwimStroke(new CharacterAttributes(1, 5, 1, 5)) == CharacterRules.SwimStrokeFloor, "might and vitality make the stroke");

        // In the Engine: a body swimming upstream for six seconds in a 2 m/s river through shared InWater + OnFoot.
        const float WaterTop = StoneTop + 3f;
        const float Upstream = -MathF.PI / 2;
        (float Total, float Last) Swum(CharacterAttributes swimmer, float riverSpeed)
        {
            float atFour = 0;
            Vector3 at = new(8.5f, StoneTop + 1.5f, 8.5f);
            CharacterMotion motion = PlayerBody.AtRest(at);
            OnFoot onFoot = PlayerMovement.Create(canSprint: static () => true);
            InWater swim = PlayerSwimming.Create(() => swimmer);
            const float Step = (float)PlayerConstants.ControllerStepSeconds;
            WaterFact river = WaterFact.Flowing(WaterTop, StoneTop, new Vector3(riverSpeed, 0f, 0f), extent: PlayerConstants.WaterExtent);
            for (int i = 0; i < (int)(6 / Step); i++)
            {
                float h = PlayerBody.Height(motion.Stance);
                Vector3 feet = at - (Vector3.UnitY * (h * 0.5f));
                SwimPlan swimPlan = swim.Prepare(river, feet, new BodySize(PlayerConstants.CapsuleRadius, h), verticalIntent: 0f, Step, motion);
                CharacterMotion before = swimPlan.Motion;
                MovePlan movePlan = onFoot.Prepare(body, before, new Vector2(0, 1), SurfaceGrip.Normal, Step, aside: swimPlan.Swimming);
                // Heading a quarter turn clockwise swims toward -X, against the river.
                CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    session, at, before, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, movePlan.Config,
                    new CharacterControllerCommand(swimPlan.Movement, movePlan.Wish, Upstream, false, false, movePlan.CrouchRequested,
                        swimPlan.Carries, movePlan.ExternalImpulse, Step, (ulong)i + 1)));
                MoveStep moveStep = onFoot.Settle(movePlan, before, receipt, Step);
                _ = swim.Settle(swimPlan, receipt, moveStep.Body);
                at = receipt.Transform.Translation;
                motion = moveStep.Motion;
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

    // Diving, wading, two-sided airway hysteresis, and zero-allocation hot path through shared InWater (#11485, #13244).
    Check.Section("a swimmer floats up, dives to the bed, wades shallow water, keeps hysteresis airway, and allocates zero bytes", () =>
    {
        const float DeepTop = StoneTop + 7f;
        const float Step = (float)PlayerConstants.ControllerStepSeconds;
        (float FeetY, SwimStep LastSwim) After(float seconds, bool dive, bool rise = false)
        {
            Vector3 at = new(8.5f, StoneTop + 4f, 8.5f);
            CharacterMotion motion = PlayerBody.AtRest(at);
            OnFoot onFoot = PlayerMovement.Create(canSprint: static () => true);
            InWater swim = PlayerSwimming.Create(() => CharacterAttributes.Starting);
            WaterFact deep = WaterFact.Still(DeepTop, StoneTop, extent: PlayerConstants.WaterExtent);
            SwimStep settled = default;
            onFoot.Crouch(dive, fromHold: true);
            for (int i = 0; i < (int)(seconds / Step); i++)
            {
                float h = PlayerBody.Height(motion.Stance);
                Vector3 feet = at - (Vector3.UnitY * (h * 0.5f));
                float vIntent = (rise ? 1f : 0f) - (dive ? 1f : 0f);
                SwimPlan swimPlan = swim.Prepare(deep, feet, new BodySize(PlayerConstants.CapsuleRadius, h), vIntent, Step, motion);
                MovePlan movePlan = onFoot.Prepare(body, swimPlan.Motion, Vector2.Zero, SurfaceGrip.Normal, Step, aside: swimPlan.Swimming);
                CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    session, at, swimPlan.Motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, movePlan.Config,
                    new CharacterControllerCommand(swimPlan.Movement, movePlan.Wish, 0f, false, rise, movePlan.CrouchRequested,
                        swimPlan.Carries, movePlan.ExternalImpulse, Step, (ulong)i + 1)));
                MoveStep moveStep = onFoot.Settle(movePlan, swimPlan.Motion, receipt, Step);
                settled = swim.Settle(swimPlan, receipt, moveStep.Body);
                at = receipt.Transform.Translation;
                motion = moveStep.Motion;
            }

            return (at.Y - (PlayerBody.Height(motion.Stance) / 2f), settled);
        }

        float start = StoneTop + 4f - (height / 2f);
        var floated = After(2f, dive: false);
        var dived = After(1f, dive: true);
        var bed = After(4f, dive: true);
        Console.WriteLine($"from feet {start:F2} in water to {DeepTop}: floating 2 s {floated.FeetY:F2}, diving 1 s {dived.FeetY:F2}, diving 4 s {bed.FeetY:F2} (the bed at {StoneTop})");
        Check.That(floated.FeetY > start + 0.5f, $"left alone a swimmer rises toward the surface ({start:F2} to {floated.FeetY:F2})");
        Check.That(dived.FeetY < start - 0.5f && dived.LastSwim.AirwaysSubmerged && dived.LastSwim.State == WaterState.Submerged,
            $"holding crouch strokes down against buoyancy with submerged airways ({start:F2} to {dived.FeetY:F2} in 1 s)");
        Check.That(bed.FeetY < StoneTop + 0.3f, $"and reaches the bed ({bed.FeetY:F2})");

        // Shallow wading vs crouched airway submersion + two-sided airway hysteresis (0.06 m slack).
        InWater shallowWater = PlayerSwimming.Create(() => CharacterAttributes.Starting);
        OnFoot shallowFoot = PlayerMovement.Create(canSprint: static () => true);
        Vector3 standPos = new(8.5f, StoneTop + (height * 0.5f) + body.Shape.ContactSkin, 8.5f);
        CharacterMotion standMotion = PlayerBody.AtRest(standPos);
        WaterFact shallowWave = new() { Present = true, Surface = StoneTop + 0.9f, Bed = StoneTop, WaveSurface = StoneTop + 1.55f, Extent = PlayerConstants.WaterExtent };
        SwimPlan wadePlan = shallowWater.Prepare(shallowWave, new Vector3(8.5f, StoneTop, 8.5f), new BodySize(PlayerConstants.CapsuleRadius, height), 0f, Step, standMotion);
        MovePlan wadeMove = shallowFoot.Prepare(body, wadePlan.Motion, Vector2.Zero, SurfaceGrip.Normal, Step, aside: wadePlan.Swimming);
        CharacterStepReceipt wadeReceipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
            session, standPos, wadePlan.Motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, wadeMove.Config,
            new CharacterControllerCommand(wadePlan.Movement, wadeMove.Wish, 0f, false, false, false, Vector3.Zero, Vector3.Zero, Step, 1UL)));
        MoveStep wadeMoveStep = shallowFoot.Settle(wadeMove, wadePlan.Motion, wadeReceipt, Step);
        SwimStep wadeStep = shallowWater.Settle(wadePlan, wadeReceipt, wadeMoveStep.Body);
        Check.That(!wadeStep.Swimming && wadeStep.Wading && !wadeStep.AirwaysSubmerged && wadeStep.State == WaterState.Wading,
            $"shallow calm depth (0.9 m <= 1.2 m) stays Wading even with 1.55 m wave crest (state={wadeStep.State})");

        // Crouching in 1.0 m shallow water keeps Swimming=false while submerging airways -> WaterState.Submerged.
        float crouchedH = PlayerBody.Height(CharacterStance.Crouched);
        Vector3 crouchPos = new(8.5f, StoneTop + (crouchedH * 0.5f) + body.Shape.ContactSkin, 8.5f);
        CharacterMotion crouchMotion = PlayerBody.AtRest(crouchPos, CharacterStance.Crouched);
        OnFoot crouchFoot = PlayerMovement.Create(canSprint: static () => true);
        crouchFoot.Place(CharacterStance.Crouched);
        InWater crouchWater = PlayerSwimming.Create(() => CharacterAttributes.Starting);
        WaterFact shallowSubmerge = WaterFact.Still(StoneTop + 1.0f, StoneTop, extent: PlayerConstants.WaterExtent);
        SwimPlan csPlan = crouchWater.Prepare(shallowSubmerge, new Vector3(8.5f, StoneTop, 8.5f), new BodySize(PlayerConstants.CapsuleRadius, crouchedH), 0f, Step, crouchMotion);
        MovePlan csMove = crouchFoot.Prepare(body, csPlan.Motion, Vector2.Zero, SurfaceGrip.Normal, Step, aside: csPlan.Swimming);
        CharacterStepReceipt csReceipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
            session, crouchPos, csPlan.Motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, csMove.Config,
            new CharacterControllerCommand(csPlan.Movement, csMove.Wish, 0f, false, false, true, Vector3.Zero, Vector3.Zero, Step, 2UL)));
        MoveStep csMoveStep = crouchFoot.Settle(csMove, csPlan.Motion, csReceipt, Step);
        SwimStep csStep = crouchWater.Settle(csPlan, csReceipt, csMoveStep.Body);
        Check.That(!csStep.Swimming && csStep.AirwaysSubmerged && csStep.State == WaterState.Submerged,
            $"crouching in 1.0 m shallow water submerges airways without entering Swimming (state={csStep.State}, swim={csStep.Swimming})");
        WaterSaveState crouchSaved = crouchWater.Read();
        Check.That(!crouchSaved.Swimming && crouchSaved.AirwaysSubmerged && crouchSaved.State == WaterState.Submerged,
            "WaterSaveState preserves Swimming=false for crouched submerged wader");

        // Ice and under-bed caves stay Dry.
        SwimPlan icePlan = shallowWater.Prepare(WaterFact.Still(StoneTop + 3f, StoneTop) with { OnIce = true }, new Vector3(8.5f, StoneTop, 8.5f), new BodySize(PlayerConstants.CapsuleRadius, height), 0f, Step, standMotion);
        SwimPlan cavePlan = shallowWater.Prepare(WaterFact.Still(StoneTop + 3f, StoneTop) with { UnderBed = true }, new Vector3(8.5f, StoneTop, 8.5f), new BodySize(PlayerConstants.CapsuleRadius, height), 0f, Step, standMotion);
        Check.That(icePlan.State == WaterState.Dry && !icePlan.Swimming && cavePlan.State == WaterState.Dry && !cavePlan.Swimming,
            "OnIce and UnderBed stay Dry");

        // Zero-allocation hot path proof for dry and swimming steps through InWater.Prepare + Settle.
        InWater allocWater = PlayerSwimming.Create(() => CharacterAttributes.Starting);
        BodySize allocBody = new(PlayerConstants.CapsuleRadius, height);
        Vector3 allocFeet = new(8.5f, StoneTop, 8.5f);
        WaterFact allocSwimFact = WaterFact.Flowing(StoneTop + 3f, StoneTop, new Vector3(1.5f, 0f, 0f), PlayerConstants.WaterExtent);
        // Warm up JIT.
        for (int i = 0; i < 4; i++)
        {
            SwimPlan pDry = allocWater.Prepare(WaterFact.Dry, allocFeet, allocBody, 0f, Step, standMotion);
            _ = allocWater.Settle(pDry, wadeReceipt, allocBody);
            SwimPlan pWet = allocWater.Prepare(allocSwimFact, allocFeet, allocBody, 0f, Step, standMotion);
            _ = allocWater.Settle(pWet, wadeReceipt, allocBody);
        }

        long beforeDryAlloc = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++)
        {
            SwimPlan p = allocWater.Prepare(WaterFact.Dry, allocFeet, allocBody, 0f, Step, standMotion);
            _ = allocWater.Settle(p, wadeReceipt, allocBody);
        }
        long dryAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeDryAlloc;

        long beforeSwimAlloc = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++)
        {
            SwimPlan p = allocWater.Prepare(allocSwimFact, allocFeet, allocBody, -1f, Step, standMotion);
            _ = allocWater.Settle(p, wadeReceipt, allocBody);
        }
        long swimAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeSwimAlloc;
        Check.Equal(0L, dryAlloc, $"InWater dry hot path allocates zero bytes (allocated {dryAlloc})");
        Check.Equal(0L, swimAlloc, $"InWater swimming hot path allocates zero bytes (allocated {swimAlloc})");
    });

    // Shared Airway over Bodies + Harm + Clock (#13244): independent of exertion stamina/breath,
    // long-vs-short save equivalence, mid-drowning ActiveDrowning reload without duplicate pulse,
    // protected vs mortal actors, and unseen time-advance refusal while submerged.
    Check.Section("shared PlayerAirway handles oxygen, drowning policies, protected actors, unseen refusal, and save equivalence", () =>
    {
        Difficulty difficulty = Difficulty.Normal;
        AirConsequence? consequenceOverride = null;
        bool waterBreathing = false;

        AirwayTestHarness BuildHarness(
            LedgerState<AirwayTestChart, string>? savedLedger = null,
            ClockState? savedClock = null,
            AirwayState? savedAirway = null)
        {
            Airway airway = new(PlayerAirway.CreateRules(
                () => difficulty,
                needsAir: (_, _) => !waterBreathing,
                consequenceOf: (_, _) => consequenceOverride ?? PlayerAirway.ConsequenceFor(difficulty)));
            return new AirwayTestHarness(airway, savedLedger, savedClock, savedAirway);
        }

        // 1. Separate exertion "breath" track stays untouched while "air" drains & drowns;
        //    saving right before depletion matches 1 long advance against 1/60s short steps identically.
        AirwayTestHarness origin = BuildHarness();
        ActorId mortal = origin.Admit("mortal", maxHealth: 6d, protect: false);
        ActorId protectedPlayer = origin.Admit("player", maxHealth: 6d, protect: true);
        origin.Bodies.Change(mortal, AirwayTestHarness.ExertionBreathGauge, -40d);
        origin.Airway.SetSubmerged(mortal, true, origin.Bodies, origin.Roster, origin.Harm);
        origin.Airway.SetSubmerged(protectedPlayer, true, origin.Bodies, origin.Roster, origin.Harm);

        // Unseen time advance is refused while submerged, permitted when water-breathing or surfaced.
        Check.Equal(AirRules.DefaultUnseenRefusal, origin.Airway.RefusesUnseen(protectedPlayer, origin.ActorOf(protectedPlayer)),
            "unseen time advance is refused while submerged");
        waterBreathing = true;
        Check.That(origin.Airway.RefusesUnseen(protectedPlayer, origin.ActorOf(protectedPlayer)) is null,
            "water-breathing actor may advance time unseen under water");
        waterBreathing = false;

        // Submerge 18 s -> 2 s of 20 s air left, full health, exertion breath untouched at 60.
        origin.Advance(18d, 1d / 60d);
        AirRead beforeSaveRead = origin.Airway.Read(mortal, origin.ActorOf(mortal))!.Value;
        Check.That(Math.Abs(beforeSaveRead.Current - 2d) < 0.02 && beforeSaveRead.Showing && !beforeSaveRead.Depleted,
            $"after 18 s submerged, 2 s air remain and Showing=true (air={beforeSaveRead.Current:F2})");
        Check.That(Math.Abs(origin.TrackOf(mortal, AirwayTestHarness.ExertionBreathGauge) - 60d) < 1e-6,
            "exertion breath track is never touched by Airway");

        (LedgerState<AirwayTestChart, string> savedLedger, ClockState savedClock, AirwayState savedAir) = origin.Save();
        AirwayTestHarness longRun = BuildHarness(savedLedger, savedClock, savedAir);
        longRun.RestoreActors(["mortal", "player"], savedAir);
        longRun.Advance(10d, step: 10d);

        AirwayTestHarness shortRun = BuildHarness(savedLedger, savedClock, savedAir);
        shortRun.RestoreActors(["mortal", "player"], savedAir);
        shortRun.Advance(10d, step: 1d / 60d);

        Check.Equal(Fate.Dead, longRun.Ledger.FateOf(mortal), "unprotected actor dies when drowning depletes health");
        Check.Equal(Fate.Down, longRun.Ledger.FateOf(protectedPlayer), "protected actor goes Down and never dies when drowning");
        Check.Equal(longRun.Ledger.FateOf(mortal), shortRun.Ledger.FateOf(mortal), "long and short runs agree on mortal fate");
        Check.Equal(longRun.Ledger.FateOf(protectedPlayer), shortRun.Ledger.FateOf(protectedPlayer), "long and short runs agree on protected fate");
        Check.That(Math.Abs(longRun.HealthOf(mortal) - shortRun.HealthOf(mortal)) < 1e-6
            && Math.Abs(longRun.HealthOf(protectedPlayer) - shortRun.HealthOf(protectedPlayer)) < 1e-6,
            "long and short runs agree on exact remaining health");
        Check.That(Math.Abs(longRun.TotalHarm - shortRun.TotalHarm) < 1e-6 && Math.Abs(longRun.TotalHarm - 12d) < 1e-6,
            $"long and short runs deal the exact same total drowning harm (long={longRun.TotalHarm:F2}, short={shortRun.TotalHarm:F2})");
        Check.That(Math.Abs(longRun.Ledger.FateSince(mortal) - shortRun.Ledger.FateSince(mortal)) < 1e-6
            && Math.Abs(longRun.Ledger.FateSince(mortal) - 27.5d) < 1e-6,
            $"long and short runs kill mortal at the exact same moment t=27.5 (long={longRun.Ledger.FateSince(mortal):F3}, short={shortRun.Ledger.FateSince(mortal):F3})");
        Check.That(Math.Abs(longRun.Ledger.FateSince(protectedPlayer) - shortRun.Ledger.FateSince(protectedPlayer)) < 1e-6
            && Math.Abs(longRun.Ledger.FateSince(protectedPlayer) - 27.5d) < 1e-6,
            $"long and short runs down protected actor at the exact same moment t=27.5 (long={longRun.Ledger.FateSince(protectedPlayer):F3}, short={shortRun.Ledger.FateSince(protectedPlayer):F3})");
        Check.That(Math.Abs(longRun.HurtTimes[^1] - shortRun.HurtTimes[^1]) < 1e-6,
            "final drowning blow timestamp matches across long vs short steps");

        // 2. Save while actively drowning (ActiveDrowning populated with DrowningOf) -> reload must NOT fire a duplicate pulse.
        AirwayTestHarness mid = BuildHarness(savedLedger, savedClock, savedAir);
        mid.RestoreActors(["mortal", "player"], savedAir);
        mid.Advance(2.5d, step: 1d / 60d); // t = 20.5: 1 pulse fired at t = 20.0 -> health = 5
        Check.That(Math.Abs(mid.HealthOf(protectedPlayer) - 5d) < 1e-6, "first drowning pulse deals 1 HP at t=20.0");
        (LedgerState<AirwayTestChart, string> midLedger, ClockState midClock, AirwayState midAir) = mid.Save();
        Check.That(midAir.ActiveDrowning is { Count: 2 } && midAir.ActiveDrowning.Any(d => d.Who == protectedPlayer && d.Effect == PlayerAirway.DrowningSame),
            "mid-drowning AirwayState captures ActiveDrowning DrowningOf entries");

        AirwayTestHarness reloadedMid = BuildHarness(midLedger, midClock, midAir);
        reloadedMid.RestoreActors(["mortal", "player"], midAir);
        reloadedMid.Advance(0.5d, step: 1d / 60d); // t = 21.0: next pulse is at 21.5 -> ZERO pulse yet!
        Check.That(Math.Abs(reloadedMid.HealthOf(protectedPlayer) - 5d) < 1e-6, "reloading mid-drowning does not fire a duplicate pulse");
        reloadedMid.Advance(0.6d, step: 1d / 60d); // t = 21.6: pulse 2 fires cleanly at t = 21.5 -> health = 4!
        Check.That(Math.Abs(reloadedMid.HealthOf(protectedPlayer) - 4d) < 1e-6, "next drowning pulse fires on exact 1.5 s cadence after reload");

        // Surfacing immediately ends gradual drowning without waiting for Depleted mark recovery.
        reloadedMid.Airway.SetSubmerged(protectedPlayer, false, reloadedMid.Bodies, reloadedMid.Roster, reloadedMid.Harm);
        reloadedMid.Advance(2.0d, step: 1d / 60d);
        Check.That(Math.Abs(reloadedMid.HealthOf(protectedPlayer) - 4d) < 1e-6, "surfacing immediately ends gradual drowning");
        Check.That(reloadedMid.Airway.Read(protectedPlayer, reloadedMid.ActorOf(protectedPlayer))!.Value.Current > 7d, "surfacing recovers air at 4/s");

        // 3. Immediate drowning policy via Harm: mortal dies, protected goes Down.
        consequenceOverride = AirConsequence.Immediate("drowning");
        AirwayTestHarness imm = BuildHarness();
        ActorId immMortal = imm.Admit("imm-mortal", maxHealth: 20d, protect: false);
        ActorId immProtected = imm.Admit("imm-hero", maxHealth: 20d, protect: true);
        imm.Airway.SetSubmerged(immMortal, true, imm.Bodies, imm.Roster, imm.Harm);
        imm.Airway.SetSubmerged(immProtected, true, imm.Bodies, imm.Roster, imm.Harm);
        imm.Advance(20.5d, step: 0.5d);
        Check.Equal(Fate.Dead, imm.Ledger.FateOf(immMortal), "Immediate drowning kills unprotected actor via Harm");
        Check.Equal(Fate.Down, imm.Ledger.FateOf(immProtected), "Immediate drowning downs protected actor without killing them");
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

    // --- Shared RustyWorlds.Moving.OnFoot parity (#13193) ---
    Check.Section("OnFoot parity: Wandering speeds, SurfaceGrip, crouch hold-vs-switch, shoves vs knockback, wall-stop, carry, step-aside, and save/restore (#13193)", () =>
    {
        // 1. SurfaceGrip shares reproduce PlayerBody.WithFooting for Normal, Wet, and Ice.
        foreach (FootingKind kind in new[] { FootingKind.Normal, FootingKind.Wet, FootingKind.Ice })
        {
            CharacterGroundConfig expected = PlayerBody.WithFooting(body, kind).Ground;
            CharacterGroundConfig actual = PlayerMovement.GripFor(kind).Apply(body.Ground);
            Check.That(MathF.Abs(actual.Acceleration - expected.Acceleration) < 1e-4f
                && MathF.Abs(actual.Braking - expected.Braking) < 1e-4f
                && MathF.Abs(actual.Friction - expected.Friction) < 1e-4f
                && MathF.Abs(actual.ForwardSpeed - expected.ForwardSpeed) < 1e-4f,
                $"SurfaceGrip for {kind} must match PlayerBody.WithFooting (got accel={actual.Acceleration}, brake={actual.Braking}, fric={actual.Friction})");
        }

        // 2. WanderingMoveRules enforces stamina/hazard sprint gates and load/status speed scaling.
        bool canSprint = true;
        float speedScale = 1f;
        OnFoot rulesFoot = PlayerMovement.Create(() => canSprint, () => speedScale);
        CharacterMotion groundedStanding = PlayerBody.AtRest(Vector3.Zero) with { Grounded = true };

        rulesFoot.Sprint(true);
        MovePlan sprintPlan = rulesFoot.Prepare(body, groundedStanding, new(0f, 1f), SurfaceGrip.Normal, 1f / 60f);
        Check.Equal(PlayerConstants.SprintSpeed, sprintPlan.Config.Ground.ForwardSpeed, "standing sprint uses Wandering SprintSpeed (8 m/s)");

        canSprint = false;
        MovePlan exhaustedPlan = rulesFoot.Prepare(body, groundedStanding, new(0f, 1f), SurfaceGrip.Normal, 1f / 60f);
        Check.Equal(PlayerConstants.GroundSpeed, exhaustedPlan.Config.Ground.ForwardSpeed, "exhausted/numbed/seized body falls back to GroundSpeed (7 m/s)");

        canSprint = true;
        speedScale = 0.6f;
        MovePlan encumberedPlan = rulesFoot.Prepare(body, groundedStanding, new(0f, 1f), SurfaceGrip.Normal, 1f / 60f);
        Check.That(MathF.Abs(encumberedPlan.Config.Ground.ForwardSpeed - (PlayerConstants.SprintSpeed * 0.6f)) < 1e-4f,
            $"MoveSpeedScale must scale speeds cleanly (got {encumberedPlan.Config.Ground.ForwardSpeed})");

        // 3. Real Engine low-lintel & wall test chamber:
        //    Floor y = 0, low lintel y = [1.35 .. 3.0] from z = -4 to z = -1, solid north wall at z = -6.5..-6.
        using SpatialSession onFootSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        List<Vector3> roomVerts = [];
        List<Triangle> roomTris = [];
        static void Box(List<Vector3> v, List<Triangle> t, Vector3 min, Vector3 max)
        {
            uint b = (uint)v.Count;
            v.AddRange([
                new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
                new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
            ]);
            int[][] faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [3, 7, 6], [3, 6, 2], [0, 4, 7], [0, 7, 3], [1, 2, 6], [1, 6, 5]];
            foreach (int[] f in faces) t.Add(new(b + (uint)f[0], b + (uint)f[1], b + (uint)f[2]));
        }
        Box(roomVerts, roomTris, new(-10f, -1f, -10f), new(10f, 0f, 10f));      // floor
        Box(roomVerts, roomTris, new(-4f, 1.35f, -4f), new(4f, 3f, -1f));       // low lintel (fits crouched 1.0 m, blocks standing 1.75 m)
        Box(roomVerts, roomTris, new(-10f, 0f, -6.5f), new(10f, 4f, -6f));      // solid wall
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
            onFootSession,
            new[] { new StaticMeshAsset(101UL, 0u, (uint)roomVerts.Count, 0u, (uint)roomTris.Count) },
            roomVerts.ToArray(), roomTris.ToArray(),
            new[] { new StaticMeshInstance(101UL, 101UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));

        const float Dt = (float)PlayerConstants.ControllerStepSeconds;
        ulong seq = 0;

        MoveStep RunStep(OnFoot foot, ref Vector3 pos, ref CharacterMotion mot, Vector2 wish, SurfaceGrip grip = default,
            Vector3 shove = default, Vector3 impulse = default, bool aside = false,
            CharacterSupport support = default, ReadOnlyMemory<CharacterObstacle> obstacles = default)
        {
            CharacterMotion before = mot;
            MovePlan plan = foot.Prepare(body, before, wish, grip, Dt, shove, impulse, aside);
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                onFootSession, pos, before, support, obstacles, ReadOnlyMemory<CharacterMeshInstance>.Empty, plan.Config,
                new CharacterControllerCommand(plan.Wish, 0f, false, false, plan.CrouchRequested, plan.ExternalVelocity, plan.ExternalImpulse, Dt, ++seq)));
            MoveStep s = foot.Settle(plan, before, r, Dt);
            pos = r.Transform.Translation;
            mot = s.Motion;
            return s;
        }

        // 3a. Hold-mode crouch under low lintel -> StandWaits -> save/restore OnFootState -> walk out -> stands up.
        OnFoot holdFoot = PlayerMovement.Create(() => true);
        Vector3 pos = PlayerRecovery.ToCapsuleCentre(new(0f, 0f, 1.5f), height, body.Shape.ContactSkin);
        CharacterMotion mot = PlayerBody.AtRest(pos);
        holdFoot.Crouch(true, fromHold: true);
        MoveStep last = default;
        for (int i = 0; i < 65; i++) last = RunStep(holdFoot, ref pos, ref mot, new(0f, 1f));
        Check.Equal(CharacterStance.Crouched, last.Stance, "held crouch enters low lintel");
        Check.That(last.Feet.Z < -1.3f && last.Feet.Z > -3.8f, $"player walked under low lintel (z={last.Feet.Z:F2})");

        holdFoot.Crouch(false, fromHold: true);
        last = RunStep(holdFoot, ref pos, ref mot, Vector2.Zero);
        Check.That(last.StandBlocked && holdFoot.StandWaits && !holdFoot.AboutTo && last.Stance == CharacterStance.Crouched,
            "releasing held crouch under low roof sets StandWaits and clears AboutTo while staying crouched");

        // Save OnFootState while sprint is on: sprint is never saved, Stance + StandWaits survive restore.
        holdFoot.Sprint(true);
        OnFootState savedFoot = holdFoot.Read();
        Check.Equal(new OnFootState(CharacterStance.Crouched, true), savedFoot, "OnFootState keeps Crouched + StandWaits");
        OnFoot restoredFoot = PlayerMovement.Create(() => true);
        restoredFoot.Restore(savedFoot);
        Check.That(restoredFoot.Stance == CharacterStance.Crouched && restoredFoot.StandWaits && !restoredFoot.SprintOn,
            "restored OnFoot keeps Crouched + StandWaits and clears SprintOn");

        for (int i = 0; i < 160; i++) last = RunStep(restoredFoot, ref pos, ref mot, new(0f, 1f));
        Check.That(last.Stance == CharacterStance.Standing && !restoredFoot.StandWaits && last.Feet.Z < -4.2f,
            $"restored player stands automatically once clear of low roof (stance={last.Stance}, waits={restoredFoot.StandWaits}, z={last.Feet.Z:F2})");

        // 3b. Switch-mode crouch drops refused stand under low roof and stays crouched after exiting until toggled again.
        OnFoot switchFoot = PlayerMovement.Create(() => true);
        pos = PlayerRecovery.ToCapsuleCentre(new(0f, 0f, -2.5f), PlayerConstants.CrouchedHeight, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos, CharacterStance.Crouched);
        switchFoot.Place(CharacterStance.Crouched);
        RunStep(switchFoot, ref pos, ref mot, Vector2.Zero);
        switchFoot.ToggleCrouch();
        last = RunStep(switchFoot, ref pos, ref mot, Vector2.Zero);
        Check.That(last.StandBlocked && !switchFoot.StandWaits && switchFoot.WantsCrouch,
            "switched crouch drops refused stand under low roof");
        for (int i = 0; i < 160; i++) last = RunStep(switchFoot, ref pos, ref mot, new(0f, 1f));
        Check.Equal(CharacterStance.Crouched, last.Stance, "switched crouch stays crouched after leaving low roof");
        switchFoot.ToggleCrouch();
        last = RunStep(switchFoot, ref pos, ref mot, Vector2.Zero);
        Check.Equal(CharacterStance.Standing, last.Stance, "second switched crouch toggle stands up in open room");

        // 3c. Pushing into solid wall earns zero deliberate steps and reports Blocked + !Sprinting.
        PlayerFootfalls footfalls = new();
        for (int i = 0; i < 180; i++) last = RunStep(switchFoot, ref pos, ref mot, new(0f, 1f)); // walk up to z = -6 wall
        long stepsAtWall = switchFoot.TotalSteps;
        switchFoot.Sprint(true);
        int wallFootsteps = 0;
        for (int i = 0; i < 120; i++)
        {
            bool groundedBefore = mot.Grounded;
            last = RunStep(switchFoot, ref pos, ref mot, new(0f, 1f));
            Check.That(last.Travelled == 0f && last.StepsEarned == 0 && !last.Sprinting && last.Blocked,
                $"pushing into solid wall earns no steps and reports Blocked (travel={last.Travelled}, blocked={last.Blocked})");
            BodySound heard = footfalls.Hear(new BodyStep(groundedBefore, last.Grounded, 0f, 0f, last.Travelled, 0f, 0f, false, false, false, last.StepsEarned));
            if (heard.HasFlag(BodySound.Footstep)) wallFootsteps++;
        }
        Check.Equal(stepsAtWall, switchFoot.TotalSteps, "TotalSteps does not advance while pushing into a wall");
        Check.Equal(0, wallFootsteps, "PlayerFootfalls emits zero footsteps while pushing into a wall");

        // 3d. One-step shove (Doing.Goes style) vs decaying knockback impulse + simultaneous shove+knockback.
        OnFoot shoveFoot = PlayerMovement.Create(() => true);
        pos = PlayerRecovery.ToCapsuleCentre(new(0f, 0f, 4f), height, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos);
        for (int i = 0; i < 20; i++) RunStep(shoveFoot, ref pos, ref mot, Vector2.Zero);

        float xBeforeShove = pos.X;
        last = RunStep(shoveFoot, ref pos, ref mot, Vector2.Zero, shove: new(0.08f, 0f, 0f));
        Check.That(last.Shoved > 0.05f && last.Travelled == 0f && last.StepsEarned == 0 && mot.ExternalVelocity == Vector3.Zero,
            $"one-step shove sweeps once and strips ExternalVelocity (shoved={last.Shoved:F3}, ext={mot.ExternalVelocity})");
        float xAfterShove = pos.X;
        Check.That(xAfterShove - xBeforeShove > 0.05f, "one-step shove moved body sideways");
        RunStep(shoveFoot, ref pos, ref mot, Vector2.Zero);
        Check.That(MathF.Abs(pos.X - xAfterShove) < 0.002f, "one-step shove never coasts into the next step");

        last = RunStep(shoveFoot, ref pos, ref mot, Vector2.Zero, impulse: new(6f, 0f, 0f));
        Check.That(mot.ExternalVelocity.X > 1f && last.StepsEarned == 0, "knockback impulse stays in ExternalVelocity and earns zero steps");
        float knockX = mot.ExternalVelocity.X;
        // Simultaneous orthogonal shove preserves decaying X knockback while stripping Z shove.
        RunStep(shoveFoot, ref pos, ref mot, Vector2.Zero, shove: new(0f, 0f, 0.05f));
        Check.That(mot.ExternalVelocity.X > knockX * 0.7f && MathF.Abs(mot.ExternalVelocity.Z) < 0.001f,
            $"simultaneous shove keeps knockback X and strips shove Z (ext={mot.ExternalVelocity})");
        Check.Equal(0L, shoveFoot.TotalSteps, "shoves and knockback never earn deliberate footsteps");

        // 3e. Moving platform carry and MoveOrigin earn zero steps; stepping aside resets switched sprint and stride.
        OnFoot carryFoot = PlayerMovement.Create(() => true);
        Vector3 platPos = new(0f, 0.5f, 7f);
        Vector3 platVel = new(3f, 0f, 0f);
        pos = PlayerRecovery.ToCapsuleCentre(new(0f, 1.0f, 7f), height, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos);
        bool onPlat = false;
        float carriedTotal = 0f;
        for (int i = 0; i < 60; i++)
        {
            platPos += platVel * Dt;
            CharacterObstacle deck = new(999, new Transform(platPos, Quaternion.Identity, Vector3.One),
                new(-2f, -0.5f, -2f), new(2f, 0.5f, 2f), true, platVel, Vector3.Zero);
            CharacterSupport sup = onPlat ? new CharacterSupport(true, CharacterSupportLifecycle.Active, 999, deck.Transform) : default;
            CharacterControllerConfig carryCfg = body with { Platform = body.Platform with { CarryTranslation = true } };
            CharacterMotion before = mot;
            MovePlan plan = carryFoot.Prepare(carryCfg, before, Vector2.Zero, SurfaceGrip.Normal, Dt);
            CharacterStepReceipt r = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                onFootSession, pos, before, sup, new[] { deck }, ReadOnlyMemory<CharacterMeshInstance>.Empty, plan.Config,
                new CharacterControllerCommand(plan.Wish, 0f, false, false, plan.CrouchRequested, plan.ExternalVelocity, plan.ExternalImpulse, Dt, ++seq)));
            MoveStep s = carryFoot.Settle(plan, before, r, Dt);
            pos = r.Transform.Translation;
            mot = s.Motion;
            onPlat = (r.Platform.Present && r.Platform.Entity == 999) || (r.Ground.Present && r.Ground.SourceEntity == 999);
            carriedTotal += s.Carried;
            Check.Equal(0, s.StepsEarned, "standing on a moving platform earns zero deliberate steps");
        }
        Check.That(carriedTotal > 0.5f && carryFoot.TotalSteps == 0, $"platform carried body ({carriedTotal:F2} m) with zero deliberate steps");
        carryFoot.MoveOrigin(new(1024f, 0f, -1024f));
        Check.Equal(0L, carryFoot.TotalSteps, "MoveOrigin earns zero steps");

        // Stepping aside cancels switched sprint and clears partial stride progress.
        carryFoot.Place(CharacterStance.Standing);
        pos = PlayerRecovery.ToCapsuleCentre(new(0f, 0f, 4f), height, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos);
        for (int i = 0; i < 15; i++) RunStep(carryFoot, ref pos, ref mot, new(0f, 1f));
        carryFoot.ToggleSprint();
        Check.That(carryFoot.SprintOn && carryFoot.StrideProgress > 0f, "switched sprint and partial stride active before step-aside");
        last = RunStep(carryFoot, ref pos, ref mot, new(0f, 1f), aside: true);
        Check.That(last.SteppedAside && !carryFoot.SprintOn && carryFoot.StrideProgress == 0f && last.StepsEarned == 0,
            "stepping aside cancels switched sprint, resets stride progress, and earns zero steps");
    });

    // --- Shared RustyWorlds.Places.BodyRecovery parity (#13193) ---
    Check.Section("BodyRecovery parity: 0-alloc healthy steps, origin-rebase survival, shut-door & crouched recovery, hole rejection, invalidation, and reload revalidation (#13193)", () =>
    {
        // 1. Healthy steps (NoteHealthy) allocate zero bytes.
        BodyRecovery zeroAllocRecovery = PlayerRecovery.Create();
        Spot warmSpot = new(PlayerRecovery.OverworldPlace, new(1f, 0f, 2f), 0f);
        zeroAllocRecovery.NoteHealthy(in warmSpot, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            Spot s = new(PlayerRecovery.OverworldPlace, new(1f + (i * 0.01f), 0f, 2f), 0f);
            zeroAllocRecovery.NoteHealthy(in s, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, bytesAfter - bytesBefore, "NoteHealthy must perform zero allocations on healthy steps");

        // Helper to replace static mesh collision in a fresh session.
        using SpatialSession recSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        WalkGround recGround = new(new Barriers(engine.Spatial, recSession));
        ulong recSeq = 0;
        void LayBoxes((Vector3 Min, Vector3 Max)[] boxes)
        {
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            int[][] faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [3, 7, 6], [3, 6, 2], [0, 4, 7], [0, 7, 3], [1, 2, 6], [1, 6, 5]];
            foreach ((Vector3 min, Vector3 max) in boxes)
            {
                uint b = (uint)verts.Count;
                verts.AddRange([
                    new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
                    new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
                ]);
                foreach (int[] f in faces) tris.Add(new(b + (uint)f[0], b + (uint)f[1], b + (uint)f[2]));
            }
            engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(recSession,
                new[] { new StaticMeshAsset(201UL, 0u, (uint)verts.Count, 0u, (uint)tris.Count) },
                verts.ToArray(), tris.ToArray(),
                new[] { new StaticMeshInstance(201UL, 201UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));
        }
        static (Vector3 Min, Vector3 Max) Engulfing(Vector3 feet, float h) =>
            (new(feet.X - 0.2f, feet.Y, feet.Z - 0.2f), new(feet.X + 0.2f, feet.Y + h, feet.Z + 0.2f));
        EngineCallException ExpectPenetration(Vector3 feetScene, CharacterStance stance, ReadOnlyMemory<CharacterObstacle> obs = default)
        {
            float h = PlayerBody.Height(stance);
            Vector3 centre = PlayerRecovery.ToCapsuleCentre(feetScene, h, body.Shape.ContactSkin);
            try
            {
                engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    recSession, centre, PlayerBody.AtRest(centre, stance), default, obs, ReadOnlyMemory<CharacterMeshInstance>.Empty,
                    body, new CharacterControllerCommand(Vector2.Zero, 0f, false, false, stance == CharacterStance.Crouched, Vector3.Zero, Vector3.Zero, (float)PlayerConstants.ControllerStepSeconds, ++recSeq)));
            }
            catch (EngineCallException ex) when (PlayerRecovery.IsPenetration(ex))
            {
                return ex;
            }
            throw new InvalidOperationException($"Expected unresolved penetration at {feetScene}");
        }

        // 2. Origin-rebase survival: place-coordinate remembered spot survives a 128,-256 scene origin shift.
        Vector3 originShift = new(128f, 0f, -256f);
        BodyRecovery rebaseRecovery = PlayerRecovery.Create();
        Spot rememberedPlace = new(PlayerRecovery.OverworldPlace, new(0f, 0f, 0.625f), 0.25f);
        rebaseRecovery.NoteHealthy(in rememberedPlace, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        LayBoxes([
            (new Vector3(-6f, -1f, -6f) + originShift, new Vector3(6f, 0f, 6f) + originShift),
            Engulfing(originShift, 2f),
        ]);
        EngineCallException rebaseFailure = ExpectPenetration(originShift, CharacterStance.Standing);
        Spot stuckAfterRebase = new(PlayerRecovery.OverworldPlace, Vector3.Zero, 0f);
        RecoveryResult rebaseResult = rebaseRecovery.Recover(
            recGround, in stuckAfterRebase, PlayerBody.AtRest(PlayerRecovery.ToCapsuleCentre(originShift, height, body.Shape.ContactSkin)),
            standingBody, body.Shape.ContactSkin,
            s => s.Feet + originShift, v => new Spot(PlayerRecovery.OverworldPlace, v - originShift, 0f),
            failure: rebaseFailure);
        Check.Equal(RecoveryOutcome.Recovered, rebaseResult.Outcome, "origin-rebased body recovers cleanly");
        Check.Equal(RecoverySource.Remembered, rebaseResult.Report.Source, "remembered place-coordinate spot survives origin rebase");
        Check.That(rebaseResult.Spot is Spot rs && Vector3.Distance(rs.Feet, rememberedPlace.Feet) < 0.03f,
            $"recovered place-coord spot must match remembered spot (got {rebaseResult.Spot?.Feet})");

        // 3. Shut door barrier is never crossed during recovery.
        CharacterObstacle[] shutDoor =
        [
            new CharacterObstacle(4242, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new(-3f, 0f, -0.05f), new(3f, 2.5f, 0.05f), true, Vector3.Zero, Vector3.Zero),
        ];
        LayBoxes([
            (new(-6f, -1f, -6f), new(6f, 0f, 6f)),
            (new(-3f, 0f, -4f), new(-0.5f, 3f, 4f)),
            (new(0.5f, 0f, -4f), new(3f, 3f, 4f)),
            Engulfing(new(0f, 0f, 0.4f), 2.2f),
        ]);
        BodyRecovery doorRecovery = PlayerRecovery.Create();
        EngineCallException doorFailure = ExpectPenetration(new(0f, 0f, 0.4f), CharacterStance.Standing, shutDoor);
        Spot doorStuck = new(PlayerRecovery.OverworldPlace, new(0f, 0f, 0.4f), 0f);
        RecoveryResult doorResult = doorRecovery.Recover(
            recGround, in doorStuck, PlayerBody.AtRest(PlayerRecovery.ToCapsuleCentre(doorStuck.Feet, height, body.Shape.ContactSkin)),
            standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            obstacles: shutDoor, failure: doorFailure);
        Check.Equal(RecoveryOutcome.Recovered, doorResult.Outcome, "recovery beside shut door succeeds on same side");
        Check.That(doorResult.Spot is Spot ds && ds.Feet.Z > 0.5f && doorResult.Report.RejectedBarrier > 0,
            $"recovery must never cross shut door at z=0 (got {doorResult.Spot?.Feet}, rejectedBarrier={doorResult.Report.RejectedBarrier})");

        // 4. Crouched-only space recovers using crouched BodySize and keeps crouched stance.
        BodySize crouchedBody = new(body.Shape.Radius, PlayerConstants.CrouchedHeight);
        LayBoxes([
            (new(-6f, -1f, -6f), new(6f, 0f, 6f)),
            (new(-6f, 1.35f, -6f), new(6f, 3f, 6f)),
            Engulfing(Vector3.Zero, 1.35f),
        ]);
        BodyRecovery crouchRecovery = PlayerRecovery.Create();
        EngineCallException crouchFailure = ExpectPenetration(Vector3.Zero, CharacterStance.Crouched);
        Spot crouchStuck = new(PlayerRecovery.OverworldPlace, Vector3.Zero, 0f);
        RecoveryResult crouchResult = crouchRecovery.Recover(
            recGround, in crouchStuck, PlayerBody.AtRest(PlayerRecovery.ToCapsuleCentre(Vector3.Zero, crouchedBody.Height, body.Shape.ContactSkin), CharacterStance.Crouched),
            crouchedBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: crouchFailure);
        Check.Equal(RecoveryOutcome.Recovered, crouchResult.Outcome, "crouched body recovers in low 1.35 m space");
        Check.Equal(CharacterStance.Crouched, crouchResult.Motion.Stance, "recovered crouched body keeps crouched stance");

        // 5. Hole rejection + save/restore revalidation + Invalidate on crossing.
        LayBoxes([
            (new(0.45f, -1f, -6f), new(6f, 0f, 6f)), // -X side has no floor (hole)
            Engulfing(Vector3.Zero, 2f),
        ]);
        BodyRecovery holeRecovery = PlayerRecovery.Create();
        Spot overHole = new(PlayerRecovery.OverworldPlace, new(-0.8f, 0f, 0f), 0f);
        holeRecovery.NoteHealthy(in overHole, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        RecoveryState savedRec = holeRecovery.Read();
        BodyRecovery reloadedRec = PlayerRecovery.Create();
        reloadedRec.Restore(savedRec);
        EngineCallException holeFailure = ExpectPenetration(Vector3.Zero, CharacterStance.Standing);
        Spot atEdge = new(PlayerRecovery.OverworldPlace, Vector3.Zero, 0f);
        RecoveryResult holeResult = reloadedRec.Recover(
            recGround, in atEdge, PlayerBody.AtRest(PlayerRecovery.ToCapsuleCentre(Vector3.Zero, height, body.Shape.ContactSkin)),
            standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
            failure: holeFailure);
        Check.Equal(RecoveryOutcome.Recovered, holeResult.Outcome, "reloaded recovery finds supported +X floor");
        Check.That(holeResult.Spot is Spot hs && hs.Feet.X >= 0.45f && holeResult.Report.RejectedNoFloor > 0,
            $"reloaded recovery must revalidate remembered spot and reject hole (got {holeResult.Spot?.Feet}, noFloor={holeResult.Report.RejectedNoFloor})");

        reloadedRec.Invalidate();
        Check.That(reloadedRec.LastSound is null && !reloadedRec.Held, "Invalidate clears stale remembered spot and hold on crossings/teleports");

        // 6. ClosedVolume (#13264): wide voxel terrain refill merged seamlessly against a pre-existing voxel wall
        //    recovers safely out the open side without crossing the pre-existing wall, while holding without ClosedVolume.
        using (SpatialSession closedSession = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes)))
        {
            engine.Voxel.ConfigureMaterialCollision(new VoxelMaterialCollisionRequest(
                closedSession, new[] { new VoxelMaterialCollision(StoneSlot, true) }));
            uint[] closedVoxels = new uint[Edge * Edge * Edge];
            void FillVoxels(int x0, int y0, int z0, int x1, int y1, int z1)
            {
                for (int z = z0; z < z1; z++)
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                            closedVoxels[(z * Edge * Edge) + (y * Edge) + x] = StoneSlot;
            }
            // Floor (y < 4), solid ceiling (y in [7, 9]) so upward exit is blocked, pre-existing wall at x in [5, 6),
            // and a wide 2 m voxel refill at x in [6, 8), y in [4, 7), z in [6, 10) flush with the wall.
            FillVoxels(0, 0, 0, Edge, 4, Edge);
            FillVoxels(0, 7, 0, Edge, 9, Edge);
            FillVoxels(5, 4, 2, 6, 7, 14);
            FillVoxels(6, 4, 6, 8, 7, 10);
            engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(closedSession,
                new[] { new VoxelResidencyOperation(VoxelResidencyOperationKind.Admit, new VoxelChunkIdentity(0, 0, 0), 0U, (uint)closedVoxels.Length) },
                closedVoxels));

            WalkGround closedGround = new(new Barriers(engine.Spatial, closedSession));
            Vector3 mergedStuckFeet = new(6.6f, 4f, 8f);
            Vector3 mergedCentre = PlayerRecovery.ToCapsuleCentre(mergedStuckFeet, height, body.Shape.ContactSkin);
            CharacterMotion mergedMotion = PlayerBody.AtRest(mergedCentre);
            EngineCallException? mergedFailure = null;
            try
            {
                engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    closedSession, mergedCentre, mergedMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty,
                    ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                    new CharacterControllerCommand(Vector2.Zero, 0f, false, false, false, Vector3.Zero, Vector3.Zero,
                        (float)PlayerConstants.ControllerStepSeconds, ++recSeq)));
            }
            catch (EngineCallException ex) when (PlayerRecovery.IsPenetration(ex))
            {
                mergedFailure = ex;
            }
            Check.That(mergedFailure is not null, "stationary body engulfed in wide merged voxel refill triggers unresolved penetration (#13264)");

            Spot mergedSpot = new(PlayerRecovery.OverworldPlace, mergedStuckFeet, 0f);
            BodyRecovery withoutClosed = PlayerRecovery.Create();
            RecoveryResult heldMerged = withoutClosed.Recover(
                closedGround, in mergedSpot, in mergedMotion, standingBody, body.Shape.ContactSkin,
                static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
                failure: mergedFailure);
            Check.Equal(RecoveryOutcome.HeldNoCandidate, heldMerged.Outcome,
                "without ClosedVolume, wide merged voxel refill holds safely instead of crossing a merged wall (#13264)");

            BodyRecovery withClosed = PlayerRecovery.Create();
            ClosedVolume[] refillVolume = [new ClosedVolume(new(6f, 4f, 6f), new(8f, 7f, 10f))];
            RecoveryResult freedMerged = withClosed.Recover(
                closedGround, in mergedSpot, in mergedMotion, standingBody, body.Shape.ContactSkin,
                static s => s.Feet, static v => new Spot(PlayerRecovery.OverworldPlace, v, 0f),
                failure: mergedFailure,
                closedVolumes: refillVolume);
            Check.Equal(RecoveryOutcome.Recovered, freedMerged.Outcome,
                $"with ClosedVolume covering only the refill, wide merged refill recovers safely ({freedMerged.Report.Reason})");
            Check.That(freedMerged.Spot is Spot fms && fms.Feet.X >= 6f,
                $"ClosedVolume recovery never crosses the pre-existing wall at x < 6 (got {freedMerged.Spot?.Feet})");
        }

        // 7. RecoveryRules.Places (#13264): ConnectedPlaceRules keeps remembered sound spot valid across connected
        //    overworld places (land <-> town:* <-> cave:*) while rejecting disconnected separate spaces (room:* / apart:*).
        LayBoxes([
            (new(-6f, -1f, -6f), new(6f, 0f, 6f)),
            Engulfing(Vector3.Zero, 2f),
        ]);
        EngineCallException placeFailure = ExpectPenetration(Vector3.Zero, CharacterStance.Standing);
        CharacterMotion placeMotion = PlayerBody.AtRest(PlayerRecovery.ToCapsuleCentre(Vector3.Zero, height, body.Shape.ContactSkin));

        BodyRecovery connectedRec = PlayerRecovery.Create(places: new PlayerRecovery.ConnectedPlaceRules());
        Spot rememberedLand = new(PlayerRecovery.OverworldPlace, new(0f, 0f, 0.625f), 0f);
        connectedRec.NoteHealthy(in rememberedLand, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        Spot stuckInTown = new("town:port-lee", Vector3.Zero, 0f);
        RecoveryResult townResult = connectedRec.Recover(
            recGround, in stuckInTown, in placeMotion, standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot("town:port-lee", v, 0f),
            failure: placeFailure);
        Check.Equal(RecoveryOutcome.Recovered, townResult.Outcome, "connected overworld town recovers cleanly");
        Check.Equal(RecoverySource.Remembered, townResult.Report.Source,
            "RecoveryRules.Places keeps remembered 'land' spot valid across connected 'town:port-lee' (#13264)");

        BodyRecovery disconnectedRec = PlayerRecovery.Create(places: new PlayerRecovery.ConnectedPlaceRules());
        disconnectedRec.NoteHealthy(in rememberedLand, standingBody, CharacterStance.Standing, grounded: true, collidersReady: true);
        Spot stuckInRoom = new("room:combat-lab", Vector3.Zero, 0f);
        RecoveryResult roomResult = disconnectedRec.Recover(
            recGround, in stuckInRoom, in placeMotion, standingBody, body.Shape.ContactSkin,
            static s => s.Feet, static v => new Spot("room:combat-lab", v, 0f),
            failure: placeFailure);
        Check.Equal(RecoveryOutcome.Recovered, roomResult.Outcome, "separate room recovers locally");
        Check.That(roomResult.Report.Source != RecoverySource.Remembered,
            $"RecoveryRules.Places rejects remembered 'land' spot from disconnected separate space (got {roomResult.Report.Source})");
    });

    Check.Section("FirstPersonView via PlayerCamera: gaze alignment, ADS lenses, ViewClearance, CameraMotion=0, worldHeld, explicit cuts, and zero allocations (#13264)", () =>
    {
        using PlayerOptions options = new(engine);
        options.Use(PlayerOptionPart.FieldOfView, PlayerConstants.CameraFieldOfViewDegrees);
        options.Use(PlayerOptionPart.CameraMotion);
        using PlayerInputState inputState = new(engine);
        using PlayerCamera playerCamera = new(engine);
        LookState startLook = new(0f, 0f);
        Vector3 standCentre = new(8.5f, StoneTop + (PlayerConstants.StandingHeight * 0.5f), 8.5f);
        Vector3 crouchCentre = new(8.5f, StoneTop + (PlayerConstants.CrouchedHeight * 0.5f), 8.5f);
        BodySize standSize = new(PlayerConstants.CapsuleRadius, PlayerConstants.StandingHeight);
        BodySize crouchSize = new(PlayerConstants.CapsuleRadius, PlayerConstants.CrouchedHeight);

        Vector3 standEye = playerCamera.EyesFromCentre(standCentre, standSize, CharacterStance.Standing);
        Vector3 crouchEye = playerCamera.EyesFromCentre(crouchCentre, crouchSize, CharacterStance.Crouched);
        Check.That(MathF.Abs(standEye.Y - (StoneTop + PlayerConstants.StandingEyeHeight)) < 1e-4f,
            $"standing eye height matches {PlayerConstants.StandingEyeHeight} m (got {standEye.Y - StoneTop:F4})");
        Check.That(MathF.Abs(crouchEye.Y - (StoneTop + PlayerConstants.CrouchedEyeHeight)) < 1e-4f,
            $"crouched eye height matches {PlayerConstants.CrouchedEyeHeight} m (got {crouchEye.Y - StoneTop:F4})");

        playerCamera.Create(standEye, startLook, inputState.FpsInput, update: 1UL);
        Check.That(playerCamera.CutPending, "initial camera state starts with CutPending = true");

        // 1. Wandering ADS framing: hip (70/0), rifle ADS (narrowed world, unzoomed hand=70), pistol ADS (narrowed world, hand=45), far plane override.
        ViewLens hipLens = playerCamera.Lens(inputState.FpsInput);
        Check.That(Math.Abs(hipLens.WorldFovDegrees - 70d) < 0.05d && hipLens.HandFovDegrees == 0d && hipLens.TurnScale == 1f,
            $"hip lens is 70 deg world / 0 hand / 1x turn (got {hipLens})");

        playerCamera.AimedViewmodelFovDegrees = 0d;
        playerCamera.Aiming = 1f;
        ViewLens rifleAds = playerCamera.Lens(inputState.FpsInput);
        double expectedAdsWorld = FirstPersonView.Narrowed(70d, PlayerConstants.AimedViewScale);
        Check.That(Math.Abs(rifleAds.WorldFovDegrees - expectedAdsWorld) < 0.05d,
            $"rifle ADS narrows world FOV to {expectedAdsWorld:F2} deg (got {rifleAds.WorldFovDegrees:F2})");
        Check.That(Math.Abs(rifleAds.EffectiveHandFovDegrees - 70d) < 0.05d && MathF.Abs(rifleAds.TurnScale - PlayerConstants.AimedViewScale) < 1e-4f,
            $"rifle ADS keeps unzoomed 70 deg hand FOV and {PlayerConstants.AimedViewScale} turn scale (got {rifleAds})");

        playerCamera.AimedViewmodelFovDegrees = 45d;
        ViewLens pistolAds = playerCamera.Lens(inputState.FpsInput);
        Check.That(Math.Abs(pistolAds.EffectiveHandFovDegrees - 45d) < 0.05d,
            $"pistol ADS narrows held-item lens to 45 deg (got {pistolAds.EffectiveHandFovDegrees:F2})");
        ViewFraming pistolFraming = playerCamera.Framing(inputState.FpsInput, 0.55f);
        Check.That(pistolFraming.HalfHeight < hipLens.Framing(0.55f).HalfHeight,
            "pistol ADS framing at 0.55 m is strictly narrower than hip framing");

        playerCamera.Aiming = 0f;
        playerCamera.AimedViewmodelFovDegrees = 0d;
        playerCamera.FarDistance = 2048d;

        // 2. Explicit cuts vs smooth normal steps (even across large position moves) and Gaze invariance under ViewOffset.
        ViewOffset bigSway = new(new Vector3(0.03f, -0.025f, 0f), PitchDegrees: 0.2f, YawDegrees: -0.15f, RollDegrees: 1.5f);
        playerCamera.Publish(standEye, inputState.FpsInput, 0.1d, 2UL, in bigSway);
        Check.Equal((byte)1, playerCamera.LastSample.Cut, "first Publish consumes initial Cut = 1");
        Check.Equal(2048d, playerCamera.LastSample.Descriptor.Projection.Far, "FarDistance override reaches CameraSampleRequest");
        Check.That(Vector3.Distance(playerCamera.GazeAt(standEye).Eyes, standEye) == 0f
            && playerCamera.GazeAt(standEye).Forward == -Vector3.UnitZ,
            "authoritative Gaze stays strictly unaffected by visual ViewOffset");
        Check.That(playerCamera.LastDrawnPose.Position != standEye && Math.Abs(playerCamera.LastRollDegrees) > 0.1d,
            "drawn pose applies bounded visual offset and roll when CameraMotion > 0");

        playerCamera.Publish(standEye + new Vector3(10f, 0f, 0f), inputState.FpsInput, 0.116d, 3UL, in bigSway);
        Check.Equal((byte)0, playerCamera.LastSample.Cut, "ordinary Publish emits Cut = 0 without guessing from position jumps");

        // worldHeld: true freezes the previous offset even when a different offset is passed.
        CameraPose heldBefore = playerCamera.LastDrawnPose;
        playerCamera.Publish(standEye + new Vector3(10f, 0f, 0f), inputState.FpsInput, 0.132d, 4UL, ViewOffset.None, worldHeld: true);
        Check.Equal(heldBefore.Position, playerCamera.LastDrawnPose.Position, "worldHeld=true freezes previous visual offset");

        playerCamera.MoveOrigin();
        playerCamera.Publish(standEye, inputState.FpsInput, 0.148d, 5UL, in bigSway);
        Check.Equal((byte)1, playerCamera.LastSample.Cut, "MoveOrigin emits explicit Cut = 1");
        playerCamera.Publish(standEye, inputState.FpsInput, 0.164d, 6UL, in bigSway);
        Check.Equal((byte)0, playerCamera.LastSample.Cut, "subsequent step returns to Cut = 0");

        // 3. ViewClearance clamps eye offsets against solid walls and water surface!
        Vector3 nearWallEye = new(8.5f, StoneTop + 0.04f, 8.5f); // 4 cm above stone floor
        Barriers stoneBarriers = new(engine.Spatial, session);
        ViewOffset downIntoFloor = new(new Vector3(0f, -0.05f, 0f));
        playerCamera.Publish(nearWallEye, inputState.FpsInput, 0.180d, 7UL, in downIntoFloor, new ViewClearance(stoneBarriers));
        Check.That(playerCamera.LastDrawnPose.Position.Y >= nearWallEye.Y - 0.001f,
            $"ViewClearance prevents eye offset from pushing into solid floor (eye={nearWallEye.Y:F3}, drawn={playerCamera.LastDrawnPose.Position.Y:F3})");

        Vector3 aboveWaterEye = new(8.5f, 12.02f, 8.5f);
        playerCamera.Publish(aboveWaterEye, inputState.FpsInput, 0.196d, 8UL, in downIntoFloor, new ViewClearance(WaterSurfaceY: 12.00f));
        Check.That(playerCamera.LastDrawnPose.Position.Y >= 12.00f,
            $"ViewClearance keeps above-water eye from dipping across water surface (drawnY={playerCamera.LastDrawnPose.Position.Y:F4})");

        Vector3 belowWaterEye = new(8.5f, 11.98f, 8.5f);
        ViewOffset upThroughWater = new(new Vector3(0f, 0.05f, 0f));
        playerCamera.Publish(belowWaterEye, inputState.FpsInput, 0.212d, 9UL, in upThroughWater, new ViewClearance(WaterSurfaceY: 12.00f));
        Check.That(playerCamera.LastDrawnPose.Position.Y <= 12.00f,
            $"ViewClearance keeps submerged eye from poking above water surface (drawnY={playerCamera.LastDrawnPose.Position.Y:F4})");

        // 4. CameraMotion = 0 is bit-exact with Gaze!
        Check.That(options.TryChange("cameraMotion", "0", out _), "Engine cameraMotion sets to 0");
        inputState.Consume([], 1f / 60f); // refresh FpsInput cached options readout
        playerCamera.Publish(standEye, inputState.FpsInput, 0.228d, 10UL, in bigSway);
        Check.Equal(standEye, playerCamera.LastDrawnPose.Position, "CameraMotion=0 keeps drawn eye bit-exact with Gaze.Eyes");
        Check.Equal(0d, playerCamera.LastDrawnPose.PitchDegrees, "CameraMotion=0 keeps drawn pitch bit-exact with Gaze");
        Check.Equal(0d, playerCamera.LastDrawnPose.YawDegrees, "CameraMotion=0 keeps drawn yaw bit-exact with Gaze");
        Check.Equal(0d, playerCamera.LastRollDegrees, "CameraMotion=0 produces exact zero roll");
        Check.Equal(CameraBasisMode.Derived, playerCamera.LastSample.Descriptor.BasisMode, "CameraMotion=0 uses Derived basis");
        Check.That(options.TryChange("cameraMotion", "100", out _), "restore cameraMotion to 100");
        inputState.Consume([], 1f / 60f);

        // 5. SetLook and Place clamp pitch and normalize yaw through Engine Look.IntegrateClamped (#13264).
        playerCamera.SetLook(new LookState(3f * MathF.PI, -MathF.PI / 2f));
        Check.That(playerCamera.Look.PitchRadians >= PlayerConstants.MinimumPitchRadians - 1e-5f
            && playerCamera.Look.PitchRadians <= PlayerConstants.MaximumPitchRadians + 1e-5f,
            $"PlayerCamera.SetLook clamps negative pitch to Engine bounds (got {playerCamera.Look.PitchRadians:F4})");
        playerCamera.Place(new LookState(-3f * MathF.PI, MathF.PI / 2f), resetAim: false);
        Check.That(playerCamera.Look.PitchRadians >= PlayerConstants.MinimumPitchRadians - 1e-5f
            && playerCamera.Look.PitchRadians <= PlayerConstants.MaximumPitchRadians + 1e-5f,
            $"PlayerCamera.Place clamps positive pitch to Engine bounds (got {playerCamera.Look.PitchRadians:F4})");
        playerCamera.SetLook(startLook);

        // 6. Steady-state Publish performs zero heap allocations.
        playerCamera.Publish(standEye, inputState.FpsInput, 0.244d, 11UL, in bigSway);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
            playerCamera.Publish(standEye, inputState.FpsInput, 0.260d + (i * 0.016d), (ulong)(12 + i), in bigSway);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, allocAfter - allocBefore, $"steady-state PlayerCamera.Publish allocates 0 bytes (allocated {allocAfter - allocBefore})");
    });

    Check.Section("BodyMotion + OnFoot.Settle: deliberate gait, single landing dip, calming, all 8 BlowOutcomes, zero-channel parity, and zero allocations (#13264)", () =>
    {
        const float Step = (float)PlayerConstants.ControllerStepSeconds;
        BodyMotion motion = new(amounts: MotionAmounts.Gentle);

        // 1. Non-deliberate movement (wall block, shove, aside/swim, origin move) contributes 0 gait!
        MoveStep blocked = new() { Grounded = true, Travelled = 0f, Speed = 0f, Blocked = true, Body = standingBody };
        MoveStep asideSwim = new() { Grounded = false, SteppedAside = true, Travelled = 0.2f, Speed = 3f, Body = standingBody };
        for (int i = 0; i < 20; i++)
        {
            motion.Step(in blocked, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
            motion.Step(in asideSwim, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        }
        motion.MoveOrigin();
        Check.Equal(0f, motion.GaitDistance, "blocked push, stepped-aside swim, and MoveOrigin advance 0 gait distance");
        Check.Equal(ViewOffset.None, motion.ViewOffset, "zero gait and zero blows produce exact ViewOffset.None");

        // 2. Deliberate grounded travel advances gait and produces bounded eye & hand offsets.
        MoveStep walkStep = new() { Grounded = true, Travelled = PlayerConstants.GroundSpeed * Step, Speed = PlayerConstants.GroundSpeed, Body = standingBody };
        for (int i = 0; i < 30; i++)
            motion.Step(in walkStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        Check.That(motion.GaitDistance > 1.5f, $"deliberate grounded walk advances gaitDistance ({motion.GaitDistance:F2} m)");
        Check.That(motion.ViewOffset != ViewOffset.None && motion.RightHand != HandOffset.None,
            "deliberate grounded walk produces non-zero ViewOffset and RightHand sway");

        // 3. ActionCalm calms aiming & crouching; SupportOnItem makes LeftHand == RightHand!
        float uncalmedRightMag = motion.RightHand.Position.Length();
        BodyMotion aimedMotion = new(amounts: MotionAmounts.Gentle);
        ActionCalm aimedCalm = new(Aiming: 1f, SupportOnItem: true, Crouched: true);
        for (int i = 0; i < 30; i++)
            aimedMotion.Step(in walkStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step, in aimedCalm);
        Check.That(aimedMotion.RightHand.Position.Length() < uncalmedRightMag,
            $"ActionCalm aiming+crouch calms hand sway ({aimedMotion.RightHand.Position.Length():F5} < {uncalmedRightMag:F5})");
        Check.Equal(aimedMotion.RightHand, aimedMotion.LeftHand,
            "SupportOnItem makes supporting LeftHand match RightHand exactly");

        // 4. Real OnFoot.Settle landing produces MoveStep.Landed + LandingSpeed and fires BodyMotion landing dip once!
        OnFoot landFoot = PlayerMovement.Create(canSprint: static () => true);
        Vector3 fallStart = new(8.5f, StoneTop + 2.6f, 8.5f);
        CharacterMotion fallMotion = PlayerBody.AtRest(fallStart);
        BodyMotion landBodyMotion = new(amounts: MotionAmounts.Gentle);
        bool sawOnFootLand = false;
        float observedLandingSpeed = 0f;
        ulong landSeq = 5000UL;
        for (int i = 0; i < 90; i++)
        {
            MovePlan plan = landFoot.Prepare(body, fallMotion, Vector2.Zero, SurfaceGrip.Normal, Step);
            CharacterControllerCommand cmd = new(plan.Wish, 0f, false, false, false, plan.ExternalVelocity, plan.ExternalImpulse, Step, ++landSeq);
            CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, fallStart, fallMotion, default, ReadOnlyMemory<CharacterObstacle>.Empty,
                ReadOnlyMemory<CharacterMeshInstance>.Empty, plan.Config, cmd));
            MoveStep settled = landFoot.Settle(plan, fallMotion, receipt, Step);
            landBodyMotion.Step(in settled, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
            fallStart = receipt.Transform.Translation;
            fallMotion = settled.Motion;
            if (settled.Landed)
            {
                sawOnFootLand = true;
                observedLandingSpeed = settled.LandingSpeed;
            }
        }
        Check.That(sawOnFootLand && observedLandingSpeed > 3f,
            $"real Engine drop emits MoveStep.Landed with LandingSpeed > 3 m/s (landed={sawOnFootLand}, speed={observedLandingSpeed:F2})");
        Check.Equal(1L, landBodyMotion.LandingCount, "single drop triggers BodyMotion landing dip exactly once");

        // 5. Independent per-hand cues & all 8 BlowOutcomes (with HitstopScale=0 -> exact 1.0, HitstopScale>0 -> < 1.0).
        BodyMotion cueMotion = new(amounts: MotionAmounts.Gentle with { IdleBreath = 0f });
        cueMotion.Trigger(new BlowCue(BlowOutcome.Fired, Hands.Left, -Vector3.UnitZ, Weight: 1f));
        cueMotion.Step(in blocked, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        Check.That(cueMotion.LeftHand != HandOffset.None && cueMotion.RightHand == HandOffset.None,
            "independent Left blow moves LeftHand while leaving RightHand untouched");

        BodyMotion solidM = new(amounts: MotionAmounts.Gentle);
        BodyMotion looseM = new(amounts: MotionAmounts.Gentle);
        solidM.Trigger(new BlowCue(BlowOutcome.HitSolid, Hands.Right, -Vector3.UnitZ, Weight: 1f));
        looseM.Trigger(new BlowCue(BlowOutcome.HitLoose, Hands.Right, -Vector3.UnitZ, Weight: 1f));
        solidM.Step(in blocked, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        looseM.Step(in blocked, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        Check.That(solidM.RightHand.Position.Length() > looseM.RightHand.Position.Length(),
            "HitSolid rebounds strictly stronger than HitLoose");

        foreach (BlowOutcome outcome in Enum.GetValues<BlowOutcome>())
        {
            cueMotion.Trigger(new BlowCue(outcome, Hands.Right, new Vector3(-0.6f, 0f, -0.8f), Weight: 1f, Killing: outcome == BlowOutcome.HitFlesh));
            cueMotion.Step(in blocked, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        }
        Check.Equal(1d, cueMotion.HitstopRate, "HitstopScale=0 keeps HitstopRate exact 1.0 even after HitFlesh");

        cueMotion.Amounts = cueMotion.Amounts with { HitstopScale = 0.65f };
        cueMotion.Trigger(new BlowCue(BlowOutcome.HitFlesh, Hands.Right, -Vector3.UnitZ, Weight: 1.2f, Killing: true));
        Check.That(cueMotion.HitstopRate < 1d, $"HitstopScale>0 briefly slows HitstopRate ({cueMotion.HitstopRate:F2})");
        cueMotion.Cut();
        Check.Equal(1d, cueMotion.HitstopRate, "Cut clears active hitstop cleanly");
        Check.Equal(ViewOffset.None, cueMotion.ViewOffset, "Cut clears active blow offsets cleanly");

        // 6. MotionAmounts.None is bit-exact zero across walk, land, and blow cues.
        BodyMotion zeroMotion = new(amounts: MotionAmounts.None);
        MoveStep landingWalk = walkStep with { Landed = true, LandingSpeed = 8f };
        zeroMotion.Trigger(new BlowCue(BlowOutcome.HitFlesh, Hands.Both, -Vector3.UnitZ, Weight: 1.5f, Killing: true));
        for (int i = 0; i < 20; i++)
            zeroMotion.Step(in landingWalk, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step);
        Check.Equal(ViewOffset.None, zeroMotion.ViewOffset, "MotionAmounts.None returns exact ViewOffset.None");
        Check.Equal(HandOffset.None, zeroMotion.RightHand, "MotionAmounts.None returns exact RightHand == HandOffset.None");
        Check.Equal(HandOffset.None, zeroMotion.LeftHand, "MotionAmounts.None returns exact LeftHand == HandOffset.None");
        Check.Equal(HeldPose.Rest, zeroMotion.RightHand.ToHeldPose(), "MotionAmounts.None converts to exact HeldPose.Rest");
        Check.Equal(1d, zeroMotion.HitstopRate, "MotionAmounts.None keeps exact HitstopRate == 1.0");

        // 7. Steady-state BodyMotion.Step allocates zero bytes (matching RustyWorlds BodyMotionTests).
        ActionCalm calmSample = new(Aiming: 0.25f, RightActing: false, Crouched: false);
        for (int i = 0; i < 20; i++)
            motion.Step(in walkStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step, in calmSample);
        long mAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            motion.Step(in walkStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step, in calmSample);
            _ = motion.ViewOffset;
        }
        long mAllocAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, mAllocAfter - mAllocBefore,
            $"steady-state BodyMotion.Step allocates 0 bytes (allocated {mAllocAfter - mAllocBefore})");
    });
});

Check.Section("WalkerFootsteps adopts Footwork.Steps + Footsteps with surface-aware cadence, brisk trailing-foot recovery, and zero per-step allocations (#13421)", () =>
{
    // 1. Surface classification covers town paving, wood planks, grass, snow, water, ice, and wet earth (mud).
    SurfaceTag stone = WalkerFootsteps.ClassifySurface(BlockId.Paving, FootingKind.Normal);
    SurfaceTag wood = WalkerFootsteps.ClassifySurface(BlockId.Planks, FootingKind.Normal);
    SurfaceTag grass = WalkerFootsteps.ClassifySurface(BlockId.Grass, FootingKind.Normal);
    SurfaceTag snow = WalkerFootsteps.ClassifySurface(BlockId.Snow, FootingKind.Normal);
    SurfaceTag mud = WalkerFootsteps.ClassifySurface(BlockId.TrodEarth, FootingKind.Wet);
    SurfaceTag ice = WalkerFootsteps.ClassifySurface(BlockId.Paving, FootingKind.Ice);
    SurfaceTag water = WalkerFootsteps.ClassifySurface(BlockId.Dirt, FootingKind.Normal, inWater: true);
    Check.Equal("stone", stone.Name, "Paving classifies as stone");
    Check.Equal("wood", wood.Name, "Planks classifies as wood");
    Check.Equal("grass", grass.Name, "Grass classifies as grass");
    Check.Equal("snow", snow.Name, "Snow classifies as snow");
    Check.Equal("mud", mud.Name, "Wet TrodEarth classifies as mud");
    Check.Equal("ice", ice.Name, "Ice footing classifies as ice");
    Check.Equal("water", water.Name, "Water classifies as water");
    Check.That(stone.Loudness > grass.Loudness && grass.Loudness > snow.Loudness,
        "surface loudness hierarchy orders stone > grass > snow");

    // 2. Grounded walking on stone vs snow emits alternating left/right Footfalls with finite cadence & surface loudness.
    SurfaceTag currentSurface = stone;
    WalkerFootsteps walker = new((at, kind) => currentSurface);
    Vector3 feet = Vector3.Zero;
    float yaw = 0f; // Facing 0 looks along -Z
    walker.Appear(feet, yaw);
    Check.Equal(0, walker.TotalFootfalls, "Appear emits zero phantom footfalls");

    Footfall[] buf = new Footfall[4];
    List<Footfall> stoneSteps = [];
    const float Dt = 1f / 30f;
    FootstepPosture normalWalk = new() { MoveSpeed = 1.4f };
    for (int i = 0; i < 60; i++)
    {
        feet += new Vector3(0f, 0f, -1.4f * Dt);
        int n = walker.Step(feet, yaw, Dt, normalWalk, buf);
        for (int k = 0; k < n; k++) stoneSteps.Add(buf[k]);
    }
    Check.That(stoneSteps.Count >= 2, $"walking 2.8m on stone emits multiple footfalls (got {stoneSteps.Count})");
    Check.That(stoneSteps.Any(f => f.Side == FootstepSide.Left) && stoneSteps.Any(f => f.Side == FootstepSide.Right),
        "WalkerFootsteps alternates left and right footfalls");
    Check.That(stoneSteps[^1].Cadence > 0.5f && float.IsFinite(stoneSteps[^1].Cadence),
        $"steady walking emits positive finite cadence (got {stoneSteps[^1].Cadence:F2})");

    currentSurface = snow;
    List<Footfall> snowCrouchSteps = [];
    FootstepPosture crouchedWalk = new() { Crouched = true, MoveSpeed = 1.0f };
    for (int i = 0; i < 60; i++)
    {
        feet += new Vector3(0f, 0f, -1.0f * Dt);
        int n = walker.Step(feet, yaw, Dt, crouchedWalk, buf);
        for (int k = 0; k < n; k++) snowCrouchSteps.Add(buf[k]);
    }
    Check.That(snowCrouchSteps.Count >= 1, "crouched snow walk emits footfalls");
    Check.Equal(FootstepGait.Crouch, snowCrouchSteps[^1].Gait, "crouched walk reports FootstepGait.Crouch");
    Check.That(snowCrouchSteps[^1].Loudness < stoneSteps[^1].Loudness
        && snowCrouchSteps[^1].Carries < stoneSteps[^1].Carries,
        "crouched snow footfalls are quieter and carry shorter distance than standing stone steps");

    // 3. Brisk trailing-foot recovery settles back to Planted after stopping.
    for (int i = 0; i < 40; i++)
        walker.Step(feet, yaw, Dt, default, buf);
    Check.That(walker.Steps.Planted, "stopped walker settles cleanly onto planted feet");

    // 4. MoveOrigin rebase and Appear teleport emit zero phantom footfalls.
    int beforeRebase = walker.TotalFootfalls;
    walker.MoveOrigin(new Vector3(100f, 0f, -100f));
    feet += new Vector3(100f, 0f, -100f);
    walker.Step(feet, yaw, Dt, default, buf);
    Check.Equal(beforeRebase, walker.TotalFootfalls, "MoveOrigin emits zero phantom footfalls");
    walker.Appear(new Vector3(500f, 12f, 500f), 1.2f);
    walker.Step(new Vector3(500f, 12f, 500f), 1.2f, Dt, default, buf);
    Check.Equal(beforeRebase, walker.TotalFootfalls, "Appear teleport emits zero phantom footfalls");

    // 5. Swim, climb, and landing impact hooks produce surface-aware non-ground Footfalls.
    currentSurface = water;
    List<Footfall> swimEvents = [];
    FootstepPosture swimPosture = new() { Swimming = true, MoveSpeed = 1.6f };
    for (int i = 0; i < 45; i++)
    {
        int n = walker.Step(new Vector3(500f, 12f, 500f), 1.2f, Dt, swimPosture, buf);
        for (int k = 0; k < n; k++) swimEvents.Add(buf[k]);
    }
    Check.That(swimEvents.Count >= 1 && swimEvents.All(e => e.Kind == FootstepKind.Swim && e.Surface.Name == "water"),
        "swimming emits surface-aware Swim footfalls");

    currentSurface = stone;
    Footfall softLand = walker.Land(Vector3.Zero, 3.5f, default);
    Footfall heavyLand = walker.Land(Vector3.Zero, 9.5f, new FootstepPosture { Encumbrance = 0.8f });
    Check.Equal(FootstepKind.Land, softLand.Kind, "Land emits FootstepKind.Land");
    Check.That(heavyLand.Loudness > softLand.Loudness && heavyLand.Carries > softLand.Carries,
        "faster encumbered landing is louder and carries farther than light landing");

    // 6. Steady-state WalkerFootsteps.Step allocates 0 bytes.
    WalkerFootsteps allocWalker = new((_, _) => stone);
    Vector3 ap = Vector3.Zero;
    allocWalker.Appear(ap, 0f);
    for (int i = 0; i < 20; i++)
    {
        ap += new Vector3(0f, 0f, -1.4f * Dt);
        allocWalker.Step(ap, 0f, Dt, normalWalk, buf);
    }
    long wAllocBefore = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 600; i++)
    {
        ap += new Vector3(0f, 0f, -1.4f * Dt);
        allocWalker.Step(ap, 0f, Dt, normalWalk, buf);
    }
    long wAllocAfter = GC.GetAllocatedBytesForCurrentThread();
    Check.Equal(0L, wAllocAfter - wAllocBefore,
        $"steady-state WalkerFootsteps.Step allocates 0 bytes (allocated {wAllocAfter - wAllocBefore})");
});

Check.Section("Live player footstep feedback path (PlayerFootstepFeedback -> Footwork.Footsteps + Cues) tracks paving-to-snow surface transitions, deliberate movement gating, and zero duplicate cues (#13421)", () =>
{
    host.Call(engine =>
    {
        using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.GreedyCubes));
        List<Vector3> walkVerts = [];
        List<Triangle> walkTris = [];
        static void WalkBox(List<Vector3> v, List<Triangle> t, Vector3 min, Vector3 max)
        {
            uint b = (uint)v.Count;
            v.AddRange([
                new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
                new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
            ]);
            int[][] faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [3, 7, 6], [3, 6, 2], [0, 4, 7], [0, 7, 3], [1, 2, 6], [1, 6, 5]];
            foreach (int[] f in faces) t.Add(new(b + (uint)f[0], b + (uint)f[1], b + (uint)f[2]));
        }
        // Flat walkway from z = +8 to z = -8 with a solid wall at z = -6.0: z > 0 is paving, z <= 0 is snow.
        WalkBox(walkVerts, walkTris, new(-6f, -1f, -8f), new(6f, 0f, 8f));
        WalkBox(walkVerts, walkTris, new(-6f, 0f, -6.5f), new(6f, 4f, -6f));
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
            session,
            new[] { new StaticMeshAsset(201UL, 0u, (uint)walkVerts.Count, 0u, (uint)walkTris.Count) },
            walkVerts.ToArray(), walkTris.ToArray(),
            new[] { new StaticMeshInstance(201UL, 201UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));
        CharacterObstacle[] obstacles = [];

        CharacterControllerConfig body = PlayerBody.Configure(engine.Spatial.DefaultCharacterControllerConfig());
        float height = PlayerConstants.StandingHeight;
        const float Dt = (float)PlayerConstants.ControllerStepSeconds;
        ulong seq = 0;

        OnFoot onFoot = PlayerMovement.Create(() => true);
        Cues cues = new();
        PlayerFootstepFeedback feedback = new((at, _) =>
        {
            BlockId block = at.Z > 0f ? BlockId.Paving : BlockId.Snow;
            return WalkerFootsteps.ClassifySurface(block, FootingKind.Normal);
        });

        Vector3 startFeet = new(0f, 0f, 4.5f);
        Vector3 pos = PlayerRecovery.ToCapsuleCentre(startFeet, height, body.Shape.ContactSkin);
        CharacterMotion mot = PlayerBody.AtRest(pos);
        onFoot.Place(CharacterStance.Standing);
        feedback.Appear(startFeet, 0f);

        (CharacterStepReceipt Receipt, MoveStep Move, BodySound Heard, Footfall? Footfall, RaisedCue[] Raised) StepPlayer(
            Vector2 intent,
            Vector3 shove = default,
            Vector3 impulse = default,
            bool aside = false,
            bool aboard = false,
            CharacterSupport support = default,
            CharacterObstacle[]? customObstacles = null,
            CharacterControllerConfig? customCfg = null)
        {
            CharacterMotion before = mot;
            CharacterControllerConfig cfg = customCfg ?? body;
            MovePlan plan = onFoot.Prepare(cfg, before, intent, SurfaceGrip.Normal, Dt, shove, impulse, aside);
            CharacterStepReceipt receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                session, pos, before, support, customObstacles ?? obstacles,
                ReadOnlyMemory<CharacterMeshInstance>.Empty, plan.Config,
                new CharacterControllerCommand(plan.Wish, 0f, false, false, plan.CrouchRequested, plan.ExternalVelocity, plan.ExternalImpulse, Dt, ++seq)));
            MoveStep move = onFoot.Settle(plan, before, receipt, Dt);
            BodyStep bodyStep = new(
                before.Grounded,
                receipt.Motion.Grounded,
                -before.ControlledVelocity.Y,
                receipt.Motion.ControlledVelocity.Y,
                move.Travelled,
                0f,
                0f,
                false,
                false,
                before.Wedged,
                DeliberateSteps: move.StepsEarned);
            BodySound heard = feedback.HearStep(
                in bodyStep,
                in move,
                facingYawRadians: 0f,
                deltaSeconds: Dt,
                aboard: aboard,
                crouched: move.Stance == CharacterStance.Crouched,
                encumbrance: 0f,
                cues,
                out Footfall? emitted);
            pos = receipt.Transform.Translation;
            mot = move.Motion;
            return (receipt, move, heard, emitted, cues.Take());
        }

        // Settle cleanly on paving before walking.
        for (int i = 0; i < 12; i++)
            _ = StepPlayer(Vector2.Zero);

        // 1. Walk across paving (z > 0) onto snow (z <= 0): verify surface classification, loudness/carries drop, and zero duplicate cues.
        List<(Footfall Fall, RaisedCue Cue)> stoneSteps = [];
        List<(Footfall Fall, RaisedCue Cue)> snowSteps = [];
        for (int i = 0; i < 180; i++)
        {
            var (_, move, heard, fall, raised) = StepPlayer(new Vector2(0f, 1f));
            int stepCues = raised.Count(r => r.Cue == Cue.Footstep);
            Check.That(stepCues <= 1, $"live player step emits at most 1 Cue.Footstep (zero duplicates, got {stepCues})");
            Check.Equal(stepCues == 1, heard.HasFlag(BodySound.Footstep),
                "Cue.Footstep matches BodySound.Footstep 1:1 on every step");
            if (stepCues == 1)
            {
                RaisedCue rc = raised.Single(r => r.Cue == Cue.Footstep);
                Check.That(fall is not null, "Cue.Footstep is backed by a Footwork.Footsteps Footfall");
                Check.Equal(fall!.Value.Surface.Name, rc.Surface, "RaisedCue surface matches Footfall.Surface.Name");
                Check.That(MathF.Abs(rc.VolumeScale - fall.Value.Loudness) < 1e-4f,
                    "RaisedCue VolumeScale matches Footfall.Loudness");
                if (rc.Surface == "stone") stoneSteps.Add((fall.Value, rc));
                else if (rc.Surface == "snow") snowSteps.Add((fall.Value, rc));
            }

            if (move.Feet.Z <= -5.2f)
                break;
        }

        Check.That(stoneSteps.Count >= 2, $"walking across paving emits multiple stone cues (got {stoneSteps.Count}, endZ={pos.Z:F2}, walks={feedback.Walker.Steps.Walks:F2}, runs={feedback.Walker.Steps.Runs:F2}, total={feedback.TotalFootfalls})");
        Check.That(snowSteps.Count >= 2, $"walking across snow emits multiple snow cues (got {snowSteps.Count}, endZ={pos.Z:F2}, total={feedback.TotalFootfalls})");
        if (stoneSteps.Count > 0 && snowSteps.Count > 0)
        {
            Check.That(snowSteps[^1].Cue.VolumeScale < stoneSteps[^1].Cue.VolumeScale,
                $"snow Cue.Footstep VolumeScale ({snowSteps[^1].Cue.VolumeScale:F3}) is quieter than paving ({stoneSteps[^1].Cue.VolumeScale:F3})");
            Check.That(snowSteps[^1].Fall.Carries < stoneSteps[^1].Fall.Carries,
                $"snow Footfall.Carries ({snowSteps[^1].Fall.Carries:F2}m) is shorter than paving ({stoneSteps[^1].Fall.Carries:F2}m)");
        }

        // 2. Deliberate movement gating: pushing into solid wall emits ZERO Footstep cues/sounds.
        for (int i = 0; i < 60; i++) _ = StepPlayer(new Vector2(0f, 1f)); // arrive at wall
        int wallStepCues = 0;
        for (int i = 0; i < 60; i++)
        {
            var (_, _, heard, _, raised) = StepPlayer(new Vector2(0f, 1f));
            if (heard.HasFlag(BodySound.Footstep) || raised.Any(r => r.Cue == Cue.Footstep))
                wallStepCues++;
        }
        Check.Equal(0, wallStepCues, "pushing into solid wall emits 0 Footstep cues through live feedback path");

        // 3. Deliberate movement gating: combat shove, knockback impulse, MoveOrigin, and Appear emit ZERO Footstep cues/sounds.
        pos = PlayerRecovery.ToCapsuleCentre(new Vector3(0f, 0f, 3.0f), height, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos);
        onFoot.Place(CharacterStance.Standing);
        feedback.Appear(new Vector3(0f, 0f, 3.0f), 0f);
        for (int i = 0; i < 10; i++) _ = StepPlayer(Vector2.Zero);

        var (_, _, shoveHeard, _, shoveRaised) = StepPlayer(Vector2.Zero, shove: new Vector3(0.08f, 0f, 0f));
        Check.That(!shoveHeard.HasFlag(BodySound.Footstep) && !shoveRaised.Any(r => r.Cue == Cue.Footstep),
            "combat shove emits 0 Footstep cues through live feedback path");

        int knockStepCues = 0;
        for (int i = 0; i < 20; i++)
        {
            var (_, _, kh, _, kr) = StepPlayer(Vector2.Zero, impulse: i == 0 ? new Vector3(5.5f, 0f, 0f) : Vector3.Zero);
            if (kh.HasFlag(BodySound.Footstep) || kr.Any(r => r.Cue == Cue.Footstep))
                knockStepCues++;
        }
        Check.Equal(0, knockStepCues, "knockback impulse emits 0 Footstep cues through live feedback path");

        // 4. Moving platform carry emits ZERO Footstep cues/sounds.
        Vector3 platPos = new(0f, 0.5f, 3.0f);
        Vector3 platVel = new(2.8f, 0f, 0f);
        pos = PlayerRecovery.ToCapsuleCentre(new Vector3(0f, 1.0f, 3.0f), height, body.Shape.ContactSkin);
        mot = PlayerBody.AtRest(pos);
        onFoot.Place(CharacterStance.Standing);
        feedback.Appear(new Vector3(0f, 1.0f, 3.0f), 0f);
        bool onPlat = false;
        int carryStepCues = 0;
        CharacterControllerConfig carryCfg = body with { Platform = body.Platform with { CarryTranslation = true } };
        for (int i = 0; i < 45; i++)
        {
            platPos += platVel * Dt;
            CharacterObstacle deck = new(99, new Transform(platPos, Quaternion.Identity, Vector3.One),
                new(-2f, -0.5f, -2f), new(2f, 0.5f, 2f), true, platVel, Vector3.Zero);
            CharacterSupport sup = onPlat ? new CharacterSupport(true, CharacterSupportLifecycle.Active, 99, deck.Transform) : default;
            var (r, _, ch, _, cr) = StepPlayer(Vector2.Zero, aboard: onPlat, support: sup, customObstacles: [deck], customCfg: carryCfg);
            onPlat = (r.Platform.Present && r.Platform.Entity == 99) || (r.Ground.Present && r.Ground.SourceEntity == 99);
            if (ch.HasFlag(BodySound.Footstep) || cr.Any(c => c.Cue == Cue.Footstep))
                carryStepCues++;
        }
        Check.Equal(0, carryStepCues, "moving platform carry emits 0 Footstep cues through live feedback path");

        // 5. MoveOrigin emits ZERO phantom cues.
        int beforeRebase = feedback.TotalFootfalls;
        Vector3 shift = new(128f, 0f, -128f);
        onFoot.MoveOrigin(shift);
        feedback.MoveOrigin(shift);
        Check.Equal(beforeRebase, feedback.TotalFootfalls, "MoveOrigin rebase emits 0 phantom footfalls");

        // 6. Surface-aware landing on stone vs snow emits exactly 1 Cue.Land (zero duplicates, zero simultaneous Cue.Footstep).
        BodyStep landBodyStep = new(
            GroundedBefore: false,
            Grounded: true,
            FallSpeedBefore: 5.0f,
            RiseSpeed: 0f,
            PlanarMetres: 0f,
            ImmersionBefore: 0f,
            Immersion: 0f,
            HeldBefore: false,
            Held: false);
        MoveStep stoneLandMove = new()
        {
            Motion = mot,
            Feet = new Vector3(0f, 0f, 2.0f),
            Body = new BodySize(body.Shape.Radius, height),
            Stance = CharacterStance.Standing,
            Grounded = true,
            Landed = true,
            LandingSpeed = 5.0f,
        };
        BodySound stoneLandHeard = feedback.HearStep(in landBodyStep, in stoneLandMove, 0f, Dt, false, false, 0f, cues, out Footfall? stoneLandFall);
        RaisedCue[] stoneLandCues = cues.Take();
        Check.That(stoneLandHeard.HasFlag(BodySound.Land) && !stoneLandHeard.HasFlag(BodySound.Footstep),
            "stone landing raises BodySound.Land without duplicate BodySound.Footstep");
        Check.Equal(1, stoneLandCues.Length, "stone landing emits exactly 1 cue");
        Check.Equal(Cue.Land, stoneLandCues[0].Cue, "stone landing emits Cue.Land");
        Check.Equal("stone", stoneLandCues[0].Surface, "stone landing classifies as stone");

        MoveStep snowLandMove = stoneLandMove with { Feet = new Vector3(0f, 0f, -2.0f) };
        BodySound snowLandHeard = feedback.HearStep(in landBodyStep, in snowLandMove, 0f, Dt, false, false, 0f, cues, out Footfall? snowLandFall);
        RaisedCue[] snowLandCues = cues.Take();
        Check.That(snowLandHeard.HasFlag(BodySound.Land) && !snowLandHeard.HasFlag(BodySound.Footstep),
            "snow landing raises BodySound.Land without duplicate BodySound.Footstep");
        Check.Equal(1, snowLandCues.Length, "snow landing emits exactly 1 cue");
        Check.Equal("snow", snowLandCues[0].Surface, "snow landing classifies as snow");
        Check.That(snowLandFall is not null && stoneLandFall is not null && snowLandFall.Value.Loudness < stoneLandFall.Value.Loudness,
            $"snow landing loudness ({snowLandFall?.Loudness:F3}) is quieter than stone landing ({stoneLandFall?.Loudness:F3})");
    });
});

return Check.Finish("PlayerBody");

internal sealed record AirwayTestChart(double Health, double AirMax, double HealthMax, ConditionState? On = null);

internal sealed class AirwayTestHarness : IActorMaker<AirwayTestChart, string>, IRosterRules, IHarmRules, IBodyRules, ITimeRules
{
    private const string PoolPlace = "pool";
    private static readonly TrackId HealthTrack = TrackId.Parse("health");
    private static readonly TrackId ExertionBreathTrack = TrackId.Parse("breath");
    private static readonly BodySize Standing = new(PlayerConstants.CapsuleRadius, PlayerConstants.StandingHeight);

    internal static readonly GaugeKind ExertionBreathGauge = new("breath", ExertionBreathTrack);

    private readonly EntityStore store = new();
    private readonly Dictionary<string, (double AirMax, double HealthMax)> specs = new(StringComparer.Ordinal);

    internal AirwayTestHarness(
        Airway airway,
        LedgerState<AirwayTestChart, string>? savedLedger = null,
        ClockState? savedClock = null,
        AirwayState? savedAirway = null)
    {
        store.Register(EngineComponentTypes.Transform);
        Airway = airway;
        Ledger = new Ledger<AirwayTestChart, string>(this);
        if (savedLedger is not null) Ledger.Restore(savedLedger);
        double start = savedClock?.Now ?? 0d;
        Roster = new Roster(store, Ledger, this, start);
        Harm = new Harm(Ledger, Roster, this);
        Bodies = new Bodies(Ledger, Roster, Harm, this);
        Clock = new Clock(this,
        [
            new Steady("bodies", stretch =>
            {
                foreach (ActorId who in Roster.Awake)
                    if (Roster.TryGet(who, out Actor? actor)) Bodies.Live(who, actor, stretch.To);
                Roster.Lived(stretch.To);
            }),
            new Due("bodies", () => Bodies.Next, Bodies.Happen),
        ], savedClock ?? new ClockState(start));
        _ = savedAirway;
    }

    internal Airway Airway { get; }
    internal Ledger<AirwayTestChart, string> Ledger { get; }
    internal Roster Roster { get; }
    internal Harm Harm { get; }
    internal Bodies Bodies { get; }
    internal Clock Clock { get; }
    internal List<double> HurtTimes { get; } = [];
    internal double TotalHarm { get; private set; }

    internal ActorId Admit(string name, double maxHealth, bool protect, double airMax = SurvivalRules.MaximumBreathSeconds)
    {
        specs[name] = (airMax, maxHealth);
        ActorOrigin origin = ActorOrigin.Seeded(PoolPlace, name);
        Roster.Belong(PoolPlace, [new Placing(origin, new Spot(PoolPlace, Vector3.Zero, 0f))]);
        Roster.Step(Clock.Now);
        ActorId id = Ledger.Know(origin);
        Ledger.Protect(id, protect);
        return id;
    }

    internal void RestoreActors(IEnumerable<string> names, AirwayState savedAirway)
    {
        Placing[] placings = [.. names.Select(static name => new Placing(ActorOrigin.Seeded(PoolPlace, name), new Spot(PoolPlace, Vector3.Zero, 0f)))];
        Roster.Belong(PoolPlace, placings);
        Roster.Step(Clock.Now);
        Airway.Restore(savedAirway);
    }

    internal Actor ActorOf(ActorId who) => Roster.TryGet(who, out Actor? actor) ? actor : throw new KeyNotFoundException($"Actor {who} not awake");

    internal double HealthOf(ActorId who)
    {
        if (Roster.TryGet(who, out Actor? actor))
            return actor.Get<StatsComponent>().GetTrack(HealthTrack).Current;
        using Visit visit = Roster.Visit(who);
        return visit.Actor.Get<StatsComponent>().GetTrack(HealthTrack).Current;
    }

    internal double TrackOf(ActorId who, GaugeKind gauge)
    {
        if (Roster.TryGet(who, out Actor? actor))
            return actor.Get<StatsComponent>().GetTrack(gauge.Track).Current;
        using Visit visit = Roster.Visit(who);
        return visit.Actor.Get<StatsComponent>().GetTrack(gauge.Track).Current;
    }

    internal void Advance(double total, double step)
    {
        double remaining = total;
        while (remaining > 1e-9d)
        {
            double dt = Math.Min(step, remaining);
            Clock.Step(dt);
            Roster.Step(Clock.Now);
            remaining -= dt;
        }
    }

    internal (LedgerState<AirwayTestChart, string> Ledger, ClockState Clock, AirwayState Airway) Save() =>
        (Ledger.Read(), Clock.Read(), Airway.Capture());

    public void Make(ActorId who, Actor actor, ActorOrigin origin, AirwayTestChart? kept, string? place)
    {
        (double airMax, double healthMax) = kept is not null ? (kept.AirMax, kept.HealthMax) : specs[origin.Name];
        actor.Add(new Body(Standing));
        StatsComponent stats = new();
        stats.AddTrack(HealthTrack, new Track(healthMax));
        stats.AddTrack(PlayerAirway.AirTrack, new Track(airMax));
        stats.AddTrack(ExertionBreathTrack, new Track(100d));
        actor.Add(stats);
        GaugeKind[] gauges = [PlayerAirway.AirGauge, ExertionBreathGauge];
        Condition.Give(actor, kept?.On, PlayerAirway.ResolveEffectKind, gauges);
        if (kept is not null) stats.GetTrack(HealthTrack).SetCurrent(kept.Health);
    }

    public AirwayTestChart? Read(ActorId who, Actor actor, ActorOrigin origin)
    {
        StatsComponent stats = actor.Get<StatsComponent>();
        Track health = stats.GetTrack(HealthTrack);
        Track airTrack = stats.GetTrack(PlayerAirway.AirTrack);
        return new AirwayTestChart(health.Current, airTrack.MaximumValue, health.MaximumValue, Condition.Read(actor));
    }

    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) => Bodies.CatchUp(who, actor, lapse);
    TrackId IHarmRules.Health => HealthTrack;
    public bool Protects(ActorId who, ActorOrigin origin) => false;
    public Fate WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Dead;
    public void Hurt(ActorId who, Actor actor, in Blow blow, double lost)
    {
        HurtTimes.Add(Clock.Now);
        TotalHarm += lost;
    }
    public void FateChanged(in FateChange change, Actor actor) => Bodies.FateChanged(change, actor);
    public double Mends(ActorId who, Actor actor) => 0d;
    public double Rate(ActorId who, Actor actor, GaugeKind gauge, double at) => Airway.Rate(who, actor, gauge);
    public void Reached(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark) => Airway.Reached(who, actor, gauge, mark, Bodies, Harm);
    public void Recovered(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark) => Airway.Recovered(who, actor, gauge, mark, Bodies);
}
