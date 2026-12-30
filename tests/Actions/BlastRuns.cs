using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Full live-product verification of Bucket B4 (#13111: shared <see cref="RustyWorlds.Actors.Blasts"/>):
/// <list type="number">
/// <item>Area damage, distance falloff, directional knockback, stagger cancelling pending hunter bite, and wall cover via <c>WorldBarriers</c>.</item>
/// <item>Patch's "only intended deaths" rule: protected townspeople and non-combat overworld wildlife take zero damage and never die from stray blasts.</item>
/// <item>Exposed player self-blast damage &amp; directional knockback vs shielding behind a stone wall.</item>
/// <item>Chain ignition across 3 placed powder kegs (ignited by a #12145 flintlock musket shot) with zero infinite re-ignition.</item>
/// <item>Hand-lighting, cooking fuse, <c>Blasts.Save</c>/<c>Restore</c> round-trip, and throwing via <see cref="Strikes"/>/<see cref="Blasts"/>.</item>
/// <item>Overworld terrain crater respecting <c>#11289</c> Ancient masonry hardness, <c>#12436</c> powder smoke, and <see cref="BlastsOverlay"/>.</item>
/// </list>
/// </summary>
internal static class BlastRuns
{
    private static DebugRoomSpec BlastLab { get; } = new(
        "blast-lab",
        "Blast Lab",
        "Stone chamber with a solid dividing wall for #13111 shared Blasts area damage, cover, chain ignition, and protection checks.",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            DebugRoomBuilder room = new(32, 14, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            // Solid stone cover wall along z=16 (x=11..21, y=2..6) separating south bay (z>=17) from north bay (z<=15).
            room.FillBox(11, 2, 16, 21, 6, 16, BlockId.Stone);
            return room.Build(spawnFeet: new Vector3(16.5f, 2f, 24.0f));
        });

    internal static void SharedBlastsCoverChainsAndProtection()
    {
        using ProductHarness harness = new();
        List<bool> townHeard = [];
        TownFolk folk = null!;

        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(BlastLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, false, new Vector2(4f, 4f), new Vector2(28f, 28f));
            folk = new TownFolk(p.ProbeActors.Ledger, () => p.ProbeActors.Roster, p.ProbeActors.PlaceOf(room.CreatureSpace));
            p.ProbeActors.Folk = folk;
            TownBlows blows = new(p.ProbeActors, p.ProbeFrame, new Cues(), (_, landed) => townHeard.Add(landed));
            folk.Came = (one, actor) => blows.Attach(one, actor);
        });

        PersonRecord MakeKeeper(string name, ulong id) => new(
            new PersonId(id), PersonOriginKind.TownSlot, "test", name, name, "", "none", HouseholdKind.None,
            PersonGender.Female, PersonAgeBand.Adult, "keeper", "keeper", "", "", Wealth: default,
            Home: new PersonAnchorRef(0, 0, "hall", "", "", null, null), Work: null, TraitTags: [], 0, 0,
            new PersonLookSpec("", "", "", 0, HeightMetres: 1.7, 0, 0, 0, "", "", "", "", "", new Dictionary<string, string>(), []), 0);

        // --- 1. Area damage, distance falloff, directional knockback, stagger-cancels-bite, and stone wall cover ---
        Vector3 blastOrigin = harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 26.0f))); // safely outside reach
            int s1 = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "collector", room.ToSession(new Vector3(16.5f, 2f, 18.4f)), 1, "idle");
            int s2 = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "collector", room.ToSession(new Vector3(16.5f, 2f, 20.1f)), 1, "idle");
            int s3 = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "collector", room.ToSession(new Vector3(16.5f, 2f, 14.8f)), 1, "idle");
            Check.Equal(3, s1 + s2 + s3, "spawned 3 ruin collectors (near, far, behind stone wall, #13111)");
            return room.ToSession(new Vector3(16.5f, 2.3f, 17.3f));
        });
        for (int i = 0; i < 4; i++) harness.Update(); // wake all 3 spawned creatures in Roster

        (Creature nearFoe, Creature farFoe, Creature walledFoe) = harness.Call(p =>
        {
            List<Creature> found = [];
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor)
                    && actor.TryGet(out Creature? c))
                    found.Add(c);
            }
            Check.Equal(3, found.Count, "all 3 ruin collectors registered in live Roster (#13111)");
            Creature behind = found.OrderBy(c => c.Position.Y).First();
            Creature far = found.OrderByDescending(c => c.Position.Y).First();
            Creature near = found.Single(c => c != behind && c != far);
            return (near, far, behind);
        });

        float nearZBefore = nearFoe.Position.Y;
        int nearHpBefore = nearFoe.HealthLeft;
        int farHpBefore = farFoe.HealthLeft;
        int walledHpBefore = walledFoe.HealthLeft;

        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            // Prime a bite windup on nearFoe so blast stagger cancels its pending blow!
            HunterRules.Bite(nearFoe.Hunter, nearFoe.Kind.Attack, 0.70d);
            nearFoe.Hunter.BlowInSeconds = 0.50d;
            Check.That(nearFoe.Hunter.Blow is not null, "near axe-beak has pending bite before blast (#13111)");
            p.ProbeBlast.DetonateSeparateSpace(p.ProbeActors.PlaceOf(room.CreatureSpace), blastOrigin, Vector3.UnitY, 2.5f, p.ProbeActors.Player);
        });
        harness.Update();

        int nearLost = nearHpBefore - nearFoe.HealthLeft;
        int farLost = farHpBefore - farFoe.HealthLeft;
        int walledLost = walledHpBefore - walledFoe.HealthLeft;
        Check.That(nearLost > 0, $"near exposed ruin collector took blast damage ({nearHpBefore} -> {nearFoe.HealthLeft}, #13111)");
        Check.That(farLost > 0 && farLost < nearLost,
            $"far exposed ruin collector took less damage than near foe via distance falloff (farLost={farLost} < nearLost={nearLost}, #13111)");
        Check.Equal(0, walledLost,
            $"ruin collector behind solid stone wall took zero damage via WorldBarriers cover (walledLost={walledLost}, #13111)");
        Check.That(nearFoe.Position.Y > nearZBefore + 0.05f,
            $"blast pushed near ruin collector radially southward away from blast (z {nearZBefore:F2} -> {nearFoe.Position.Y:F2}, #13111)");
        Check.That(nearFoe.Hunter.Blow is null && nearFoe.Hunter.BlowInSeconds <= 0d,
            "heavy blast stagger cancelled near ruin collector's pending bite windup (#13111)");

        // --- 2. Protected townspeople protection ("only intended deaths") ---
        Townsperson keeper = harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            Vector3 at = room.ToSession(new Vector3(16.5f, 2f, 18.3f));
            TownAnchor spot = new("hall", TownAnchorKind.StreetStroll, (at.X, at.Y, at.Z), 0, 0, 0, "hall", Service: null, Covered: false);
            Townsperson one = new(MakeKeeper("Clara", 99111UL), spot) { State = TownPersonState.Anchored, WorldPos = at };
            folk.Call([one]);
            // Place a hostile gaunt right beside the keeper at the same distance!
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(17.5f, 2f, 18.3f)), 1, "idle");
            return one;
        });
        for (int i = 0; i < 4; i++) harness.Update();

        Creature besideKeeper = harness.Call(p =>
        {
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? a)
                    && a.TryGet(out Creature? c))
                    return c;
            }
            throw new InvalidOperationException("Hostile gaunt beside keeper not found");
        });
        int gauntHpBefore = besideKeeper.HealthLeft;
        townHeard.Clear();

        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeBlast.DetonateSeparateSpace(p.ProbeActors.PlaceOf(room.CreatureSpace), room.ToSession(new Vector3(16.5f, 2.3f, 17.5f)), Vector3.UnitY, 3.0f, p.ProbeActors.Player);
        });
        harness.Update();

        Check.Equal(TownFolk.MostHealth, (int)keeper.Health!.Current,
            "stray blast right beside town keeper deals zero damage (#13111)");
        Check.Equal(Fate.Alive, harness.Product.ProbeActors.Ledger.FateOf(keeper.Who),
            "protected town keeper remains Alive after point-blank blast (#13111)");
        Check.That(harness.Product.ProbeBlast.LastMet.Any(m => m.Who == keeper.Who && m.Spared),
            "Blasts records town keeper as Spared in BurstMet (#13111)");
        Check.That(besideKeeper.HealthLeft < gauntHpBefore,
            $"hostile gaunt right beside spared keeper still takes full blast damage ({gauntHpBefore} -> {besideKeeper.HealthLeft}, #13111)");

        // --- 3. Player self-blast damage & directional knockback (exposed vs shielded behind wall) ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 18.8f)));
        });
        harness.Update();
        int playerHpBefore = harness.Product.ProbePlayer.Vitals.State.Health;
        float playerZBefore = harness.Product.ProbePlayer.WorldFeetPosition.Z;

        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeBlast.DetonateSeparateSpace(p.ProbeActors.PlaceOf(room.CreatureSpace), room.ToSession(new Vector3(16.5f, 2.3f, 17.3f)), Vector3.UnitY, 2.5f, p.ProbeActors.Player);
        });
        for (int i = 0; i < 6; i++) harness.Update();

        Check.That(harness.Product.ProbePlayer.Vitals.State.Health < playerHpBefore,
            $"exposed player takes blast damage ({playerHpBefore} -> {harness.Product.ProbePlayer.Vitals.State.Health}, #13111)");
        Check.That(harness.Product.ProbePlayer.WorldFeetPosition.Z > playerZBefore + 0.05f,
            $"exposed player receives directional knockback away from blast (z {playerZBefore:F2} -> {harness.Product.ProbePlayer.WorldFeetPosition.Z:F2}, #13111)");

        // Step behind the solid stone wall -> zero damage from identical blast on the other side!
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 14.5f)));
        });
        harness.Update();
        int playerShieldedHpBefore = harness.Product.ProbePlayer.Vitals.State.Health;
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeBlast.DetonateSeparateSpace(p.ProbeActors.PlaceOf(room.CreatureSpace), room.ToSession(new Vector3(16.5f, 2.3f, 17.3f)), Vector3.UnitY, 2.5f, p.ProbeActors.Player);
        });
        harness.Update();
        Check.Equal(playerShieldedHpBefore, harness.Product.ProbePlayer.Vitals.State.Health,
            "player behind solid stone wall takes zero damage from blast on the other side (#13111)");

        // --- 4. Chain ignition across 3 placed powder kegs (ignited by #12145 Flintlock Musket shot!) ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            // Stand player on south bay at (12.5, 2, 24.5) facing -Z straight at keg1 (12.5, 2, 20.0)!
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(12.5f, 2f, 24.5f)));
            p.ProbePlayer.LookTo(0d, -0.26d); // Aim down from eye (3.62) onto keg1 box (2.0..2.75) at distance 4.5 m
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId);
            p.ProbeCombat.Armory.RestockAll();

            // Place 3 kegs along +X: keg1 at x=12.5, keg2 at x=15.2, keg3 at x=17.9 (2.7 m apart < 3.5 m keg reach).
            p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(12.5f, 2f, 20.0f)), radius: 2);
            p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(15.2f, 2f, 20.0f)), radius: 2);
            p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(17.9f, 2f, 20.0f)), radius: 2);

            // Spawn axe-beak beside keg3 at x=19.4 (6.9 m from keg1 -> ONLY keg3's chained blast can reach it!).
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "axe-beak", room.ToSession(new Vector3(19.4f, 2f, 20.0f)), 1, "idle");
        });
        for (int i = 0; i < 4; i++) harness.Update();
        Creature chainTarget = harness.Call(p =>
        {
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? a)
                    && a.TryGet(out Creature? c))
                    return c;
            }
            throw new InvalidOperationException("Chain target axe-beak not found");
        });
        int chainTargetHpBefore = chainTarget.HealthLeft;
        long chainsBefore = harness.Product.ProbeBlast.ChainsTriggered;
        Check.Equal(3, harness.Product.ProbeBlast.PlacedCount, "3 powder kegs placed in chain (#13111)");

        // Shoot keg1 with Flintlock Musket -> ignites keg1 -> chains keg2 -> chains keg3 -> harms axe-beak!
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 90; i++) harness.Update(); // 1.5 s: pan delay + flight + 3 × 0.16 s staggered chain detonations

        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount, "all 3 chained powder kegs detonated and were removed (#13111)");
        Check.Equal(0, harness.Product.ProbeBlast.LitCount, "no burning charges linger after chain finishes (#13111)");
        Check.That(harness.Product.ProbeBlast.ChainsTriggered >= chainsBefore + 3L,
            $"shooting keg1 chained through all 3 powder kegs (chains {chainsBefore} -> {harness.Product.ProbeBlast.ChainsTriggered}, #13111)");
        Check.That(chainTarget.HealthLeft < chainTargetHpBefore,
            $"chained keg3 blast wounded axe-beak 6.9 m from keg1 ({chainTargetHpBefore} -> {chainTarget.HealthLeft}, #13111)");

        // Stepping further causes ZERO extra chain ignitions (removed kegs never re-ignite).
        long chainsAfter = harness.Product.ProbeBlast.ChainsTriggered;
        for (int i = 0; i < 30; i++) harness.Update();
        Check.Equal(chainsAfter, harness.Product.ProbeBlast.ChainsTriggered, "exploded kegs never re-ignite (#13111)");

        // --- 5. Hand lighting, cooking fuse, Blasts.Save/Restore round-trip, and throwing via Strikes/Blasts ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 25.0f)));
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BladeId);
        });
        for (int i = 0; i < 40; i++) harness.Update(); // finish musket recovery

        Check.That(harness.Call(p => p.ProbeBlast.LightChargeInHand()), "LightChargeInHand lights fuse in player hand (#13111)");
        Check.Equal(1, harness.Product.ProbeBlast.LitCount, "1 charge burning in hand (#13111)");
        for (int i = 0; i < 30; i++) harness.Update(); // cook for 0.5 s

        LitState[] savedLit = harness.Call(p => p.ProbeBlast.SaveLitCharges());
        Check.Equal(1, savedLit.Length, "Blasts.Save captures active lit fuse (#13111)");
        Check.That(savedLit[0].Fuse > 1.0f && savedLit[0].Fuse < BlastModule.DefaultFuseSeconds - 0.35f,
            $"cooked fuse ticked down cleanly in hand (remaining={savedLit[0].Fuse:F2}s, #13111)");
        harness.Call(p => p.ProbeBlast.RestoreLitCharges(savedLit));
        Check.Equal(1, harness.Product.ProbeBlast.LitCount, "Blasts.Restore preserves active lit charge (#13111)");

        long firedBeforeThrow = harness.Product.ProbeBlast.Fired;
        Check.That(harness.Call(p => p.ProbeBlast.ThrowCharge(new Vector3(0f, 0f, -1f), 7.5f)),
            "ThrowCharge launches cooked charge via live Strikes + Blasts (#13111)");
        for (int i = 0; i < 140; i++) harness.Update(); // ~2.3 s -> flies, bounces/rolls, and detonates on remaining cooked fuse
        Check.Equal(0, harness.Product.ProbeBlast.LitCount, "thrown charge detonated cleanly after cooked fuse expired (#13111)");
        Check.That(harness.Product.ProbeBlast.Fired > firedBeforeThrow,
            $"thrown charge triggered WentOff cleanly (fired {firedBeforeThrow} -> {harness.Product.ProbeBlast.Fired}, #13111)");

        // --- 5B. Leaving separate space clears separate-space placed/lit charges cleanly ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(16.5f, 2f, 20.0f)), radius: 2);
            Check.Equal(1, p.ProbeBlast.PlacedCount, "placed charge inside debug room before exit (#13111)");
            Check.That(p.ProbeBlast.LightChargeInHand(), "lit charge inside debug room before exit (#13111)");
            Check.Equal(1, p.ProbeBlast.LitCount, "1 lit charge active inside debug room before exit (#13111)");
            p.ProbePlayer.ReturnFromSeparateSpace();
            p.ProbeWildlife.SleepAll();
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
        });
        harness.Update();
        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount, "leaving separate space clears debug-room placed charges (#13111)");
        Check.Equal(0, harness.Product.ProbeBlast.LitCount, "leaving separate space clears debug-room lit fuses (#13111)");

        (ActorId beaverId, WildlifeMember beaverMember, TerrainVoxelAddress plankCell, TerrainVoxelAddress masonryCell) = harness.Call(p =>
        {
            string spawnText = p.ProbeWildlife.Spawn("giant-beaver", east: 0, south: -1.5, size: 1, pressed: PressedResponse.Stand);
            Check.That(!spawnText.Contains("sanctuary", StringComparison.OrdinalIgnoreCase) && !spawnText.Contains("no kind", StringComparison.OrdinalIgnoreCase),
                $"spawned overworld giant beaver for blast protection check ({spawnText}, #13111)");
            (ActorId id, WildlifeMember m) found = default;
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? a) && a.TryGet(out WildlifeMember? wm))
                {
                    found = (who, wm);
                    break;
                }
            }
            Check.That(found.m is not null, "giant beaver registered in live overworld Roster (#13111)");

            Vector3 feet = p.ProbePlayer.WorldFeetPosition;
            long cx = (long)Math.Floor(feet.X);
            long cy = (long)Math.Floor(feet.Y) + 1;
            long cz = (long)Math.Floor(feet.Z) - 2;
            TerrainVoxelAddress plank = new(cx, cy, cz);
            TerrainVoxelAddress masonry = new(cx + 1, cy, cz);
            p.ProbeTerrain.TryEditCells([plank], TerrainEditKind.Set, (ushort)BlockId.Planks);
            p.ProbeTerrain.TryEditCells([masonry], TerrainEditKind.Set, (ushort)BlockId.Brick);

            Vector2 beaverPos = new(feet.X - 0.5f, feet.Z - 1.5f);
            found.m!.Position = beaverPos;
            found.m.Under = false;
            p.ProbeActors.Roster.Walk(found.id, new Vector3(beaverPos.X, feet.Y, beaverPos.Y), 0f);
            return (found.id, found.m, plank, masonry);
        });
        harness.Update();

        double beaverHpBefore = harness.Call(p =>
            p.ProbeActors.Roster.TryGet(beaverId, out Rusty.Engine.Entities.Actor? a) ? GameActors.HealthOf(a).Current : 0d);
        Check.That(beaverHpBefore > 0d, "overworld giant beaver starts alive (#13111)");
        long smokeBefore = harness.Product.ProbePowderSmoke.OutdoorShotCount + harness.Product.ProbePowderSmoke.IndoorPuffCount;

        Func<TerrainVoxelAddress, ushort, CellHardness?>? originalHardness = harness.Product.ProbeTerrain.MaterialHardnessOverride;
        try
        {
            harness.Call(p =>
            {
                // Mark masonryCell as #11289 Ancient ruin masonry (Unbreakable) while plankCell stays ordinary timber!
                p.ProbeTerrain.MaterialHardnessOverride = (cell, slot) =>
                    cell == masonryCell
                        ? CellHardness.AncientMasonry("Ancient ruin masonry")
                        : originalHardness?.Invoke(cell, slot);
                p.ProbeBlast.Fire(plankCell.X, plankCell.Y, plankCell.Z, radius: 2);
            });
            harness.Update();
            harness.Update();

            Check.Equal((ushort)BlockId.Air, harness.Product.ProbeTerrain.MaterialAt(plankCell),
                "overworld blast clears ordinary timber plank voxel (#13111)");
            Check.Equal((ushort)BlockId.Brick, harness.Product.ProbeTerrain.MaterialAt(masonryCell),
                "overworld blast preserves #11289 Ancient masonry voxel completely (#13111)");
            long smokeAfter = harness.Product.ProbePowderSmoke.OutdoorShotCount + harness.Product.ProbePowderSmoke.IndoorPuffCount;
            Check.That(smokeAfter > smokeBefore,
                $"overworld blast preserves #12436 black-powder smoke emission ({smokeBefore} -> {smokeAfter}, #13111)");

            // Real WorldThingsModule swinging door (#13108): when shut, WorldBarriers shields the player from an overworld
            // blast directly on the other side; opening the door with E exposes the player to the exact same blast!
            Vector3 feetNow = harness.Product.ProbePlayer.WorldFeetPosition;
            long doorX = (long)Math.Floor(feetNow.X);
            long doorY = (long)Math.Floor(feetNow.Y);
            long doorZ = (long)Math.Floor(feetNow.Z) - 1;
            TerrainVoxelAddress doorCell = new(doorX, doorY, doorZ);
            string doorId = WorldThingsModule.BlockDoorId(doorCell);
            harness.Call(p =>
            {
                p.ProbePlayer.Teleport(doorX + 0.5d, feetNow.Y, doorZ + 1.5d);
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeEntities.Place(BlockEntityKind.Door, doorCell);
                p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            });
            harness.Update();
            Check.That(harness.Product.ProbeThings.DoorCount >= 1 && !harness.Product.ProbeThings.IsDoorOpen(doorId),
                "placed swinging door starts shut on WorldThingsModule / WorldBarriers (#13111)");

            harness.Call(p => p.ProbeBlast.Fire(doorX, doorY + 1, doorZ - 1, radius: 1));
            harness.Update();
            harness.Update();
            Check.Equal(harness.Product.ProbePlayer.Vitals.MaximumHealth, harness.Product.ProbePlayer.Vitals.State.Health,
                "shut swinging door in WorldBarriers shields player from overworld blast on the other side (#13111)");

            harness.Call(p =>
            {
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbePlayer.UseFacedNow();
            });
            for (int f = 0; f < 45; f++) harness.Update(); // let door swing fully open
            Check.That(harness.Product.ProbeThings.IsDoorOpen(doorId),
                "pressing E swings the door open on WorldThingsModule (#13111)");

            harness.Call(p => p.ProbeBlast.Fire(doorX, doorY + 1, doorZ - 1, radius: 1));
            harness.Update();
            harness.Update();
            Check.That(harness.Product.ProbePlayer.Vitals.State.Health < harness.Product.ProbePlayer.Vitals.MaximumHealth,
                $"opening swinging door exposes player to overworld blast ({harness.Product.ProbePlayer.Vitals.State.Health}/{harness.Product.ProbePlayer.Vitals.MaximumHealth}, #13111)");

            double beaverHpAfter = harness.Call(p =>
                p.ProbeActors.Roster.TryGet(beaverId, out Rusty.Engine.Entities.Actor? a) ? GameActors.HealthOf(a).Current : 0d);
            Check.Equal(beaverHpBefore, beaverHpAfter,
                "non-combat overworld giant beaver right beside blast takes zero damage (#13111)");
            Check.Equal(Fate.Alive, harness.Product.ProbeActors.Ledger.FateOf(beaverId),
                "non-combat overworld wildlife remains Alive after stray blast (#13111)");
            Check.That(harness.Product.ProbeBlast.LastMet.Any(m => m.Who == beaverId && m.Spared),
                "Blasts marks non-combat wildlife as Spared in BurstMet (#13111)");

            // Verify BlastsOverlay draws cleanly on shared Overlays after a live blast!
            Overlays overlayCheck = new(harness.Product.ProbeEngine.Graphics);
            overlayCheck.Are([harness.Product.ProbeCombat.Fighting.CreateBlastsOverlay()]);
            overlayCheck.Switch("blasts", true);
            Check.That(overlayCheck.On.Contains("blasts"), "BlastsOverlay registers and toggles under shared Overlays (#13111)");
            overlayCheck.Draw("overworld", harness.Product.ProbePlayer.WorldEyePosition, 1, fromWithin: true);
        }
        finally
        {
            harness.Product.ProbeTerrain.MaterialHardnessOverride = originalHardness;
        }
    }

    /// <summary>
    /// Proves that ordinary player input — ZERO debug commands and ZERO direct <see cref="BlastModule"/>
    /// probe action calls — places chain-ignitable powder kegs, lights a charge in hand, cooks it, throws
    /// the burning charge via Primary click (and via direct UI / hotbar / words actions), and chain-ignites
    /// the placed keg beside a hostile creature (#13111 R13111-1).
    /// </summary>
    internal static void PlayerInputChargesAndChains()
    {
        using ProductHarness harness = new();
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(BlastLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
            // Stand at (16.5, 2, 20.5) facing -Z -> placing a keg puts it 2.0 m ahead at (16.5, 2, 18.5).
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 20.5f)));
            p.ProbePlayer.LookTo(0d, 0d);
            // Spawn a hostile collector right beside the keg spot at (17.2, 2, 18.0).
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "collector", room.ToSession(new Vector3(17.2f, 2f, 18.0f)), 1, "idle");
        });
        for (int i = 0; i < 4; i++) harness.Update();

        Creature targetFoe = harness.Call(p =>
        {
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor)
                    && actor.TryGet(out Creature? creature))
                    return creature;
            }
            throw new InvalidOperationException("Target ruin collector not found in BlastLab");
        });
        int foeHpBefore = targetFoe.HealthLeft;
        long chainsBefore = harness.Product.ProbeBlast.ChainsTriggered;
        long firedBefore = harness.Product.ProbeBlast.Fired;

        // 1. Place a chain-ignitable powder keg through the ordinary Command Radial UI action (place-keg).
        harness.Update(InputEvents.UiAction("""{"action":"place-keg"}"""));
        Check.Equal(1, harness.Product.ProbeBlast.PlacedCount,
            "ordinary UI action place-keg places a chain-ignitable powder keg ahead of the player (#13111 R13111-1)");

        // 2. Step back to throwing range, aim down at the placed keg ahead of the dividing stone wall,
        //    light a charge in hand through ordinary UI action (blast-light), cook it, and release with Primary click!
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 24.5f)));
            p.ProbePlayer.LookTo(0d, -0.32d);
        });
        harness.Update();

        harness.Update(InputEvents.UiAction("""{"action":"light-charge"}"""));
        Check.That(harness.Product.ProbeBlast.HasLitChargeInHand,
            "ordinary UI action light-charge lights a black-powder charge in the player's hand (#13111 R13111-1)");
        Check.Equal(1, harness.Product.ProbeBlast.LitCount,
            "one burning charge active in player hand after light-charge (#13111 R13111-1)");

        // Cook the fuse in hand for ~0.4 s.
        for (int i = 0; i < 24; i++) harness.Update();
        Check.That(harness.Product.ProbeBlast.HasLitChargeInHand,
            "charge stays burning in hand while cooking before Primary release (#13111 R13111-1)");

        // Release the burning charge via ordinary Primary mouse button (Left-Click / RT).
        harness.Update(
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 15; i++) harness.Update(); // past 0.14 s throw windup
        Check.That(!harness.Product.ProbeBlast.HasLitChargeInHand,
            "clicking Primary while holding a lit charge throws it out of the player's hand (#13111 R13111-1)");
        Check.Equal(1, harness.Product.ProbeBlast.LitCount,
            "thrown burning charge stays lit while flying/rolling toward the placed keg (#13111 R13111-1)");

        // Advance until the thrown charge detonates and chain-ignites the placed powder keg.
        for (int i = 0; i < 160; i++) harness.Update();
        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount,
            "thrown charge blast chain-ignited and removed the player-placed powder keg (#13111 R13111-1)");
        Check.Equal(0, harness.Product.ProbeBlast.LitCount,
            "both thrown charge and chained powder keg completed detonation (#13111 R13111-1)");
        Check.That(harness.Product.ProbeBlast.ChainsTriggered >= chainsBefore + 1L,
            $"ordinary player input triggered chain ignition on placed keg (chains {chainsBefore} -> {harness.Product.ProbeBlast.ChainsTriggered}, #13111 R13111-1)");
        Check.That(harness.Product.ProbeBlast.Fired >= firedBefore + 2L,
            $"both thrown charge and chained keg detonated (fired {firedBefore} -> {harness.Product.ProbeBlast.Fired}, #13111 R13111-1)");
        Check.That(targetFoe.HealthLeft < foeHpBefore,
            $"player-thrown charge + chained keg damaged nearby ruin collector ({foeHpBefore} -> {targetFoe.HealthLeft}, #13111 R13111-1)");

        // 3. Hotbar binding + direct blast-throw (throws a freshly lit charge in one action) + words parity.
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 20.5f)));
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update();

        // Bind place-keg to hotbar slot 8 (index 7) and trigger it with Key8!
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":7,"kind":"action","id":"place-keg"}"""));
        harness.Update(InputEvents.Key(KeyboardControl.Digit8, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit8, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbeBlast.PlacedCount,
            "hotbar-bound place-keg places a powder keg when pressing its hotbar key (#13111 R13111-1)");

        // Step back and trigger direct blast-throw (Command Radial -> Field Tools -> Throw Charge) without pre-lighting.
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 24.5f)));
            p.ProbePlayer.LookTo(0d, -0.32d);
        });
        harness.Update();

        long chainsBeforeDirect = harness.Product.ProbeBlast.ChainsTriggered;
        harness.Update(InputEvents.UiAction("""{"action":"throw-charge"}"""));
        for (int i = 0; i < 180; i++) harness.Update();
        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount,
            "direct throw-charge action lights, throws, and chain-ignites the placed keg (#13111 R13111-1)");
        Check.That(harness.Product.ProbeBlast.ChainsTriggered >= chainsBeforeDirect + 1L,
            $"direct throw-charge triggered chain ignition (chains {chainsBeforeDirect} -> {harness.Product.ProbeBlast.ChainsTriggered}, #13111 R13111-1)");

        // Words commands route through the exact same WanderingActions catalog.
        string placeWords = harness.Call(p => p.ProbeActions.ExecuteWords("place keg"));
        Check.That(!placeWords.StartsWith("refused", StringComparison.OrdinalIgnoreCase),
            $"words 'place keg' succeeds through WanderingActions ({placeWords}, #13111 R13111-1)");
        Check.Equal(1, harness.Product.ProbeBlast.PlacedCount, "words 'place keg' placed 1 keg (#13111 R13111-1)");

        string lightWords = harness.Call(p => p.ProbeActions.ExecuteWords("light charge"));
        Check.That(!lightWords.StartsWith("refused", StringComparison.OrdinalIgnoreCase),
            $"words 'light charge' succeeds through WanderingActions ({lightWords}, #13111 R13111-1)");
        Check.That(harness.Product.ProbeBlast.HasLitChargeInHand, "words 'light charge' lit charge in hand (#13111 R13111-1)");

        string throwWords = harness.Call(p => p.ProbeActions.ExecuteWords("throw charge"));
        Check.That(!throwWords.StartsWith("refused", StringComparison.OrdinalIgnoreCase),
            $"words 'throw charge' succeeds through WanderingActions ({throwWords}, #13111 R13111-1)");
        for (int i = 0; i < 15; i++) harness.Update();
        Check.That(!harness.Product.ProbeBlast.HasLitChargeInHand, "words 'throw charge' released burning charge from hand (#13111 R13111-1)");
    }

    /// <summary>
    /// End-to-end live verification of Rusty Worlds <c>v0.1.107-dev</c>/<c>v0.1.108-dev</c> active-fight persistence
    /// (<c>#13157</c>, <c>#13181</c>, <c>#13182</c>) under <see cref="SaveManifest.CombatFighting"/>:
    /// <list type="number">
    /// <item>Live mid-swing <see cref="Strikes"/> save &amp; reload: saving during player windup + staggered foe restores
    /// both and finishes the blow cleanly against the foe while <see cref="ExpeditionAutosave"/> still waits for a quiet moment.</item>
    /// <item>Live mid-chain keg + cooked hand fuse save &amp; reload: saving while keg1 is burning toward keg2 and a cooked
    /// charge burns in hand preserves both across full in-memory reset, then completes the chain detonation on time.</item>
    /// <item>Drop safety &amp; post-restore key release: unknown attack/charge names are dropped cleanly and reported in
    /// <see cref="FightingRestoreReceipt"/> without throwing; a held-back drawn blow is dropped via <see cref="Strikes.Drops"/>
    /// on <c>playerKeysReleased: true</c> while active recovery is never cancelled.</item>
    /// </list>
    /// </summary>
    internal static void ActiveFightSaveAndRestore()
    {
        using ProductHarness harness = new();
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(BlastLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BladeId);
            p.ProbeCombat.SetReadyFromCommand("on");
        });
        for (int i = 0; i < 6; i++) harness.Update();

        // --- 1. Live mid-swing melee save & reload (Strikes.Save/Restore + staggered foe DoingState) ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 21.0f)));
            p.ProbePlayer.LookTo(0d, 0d);
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16.5f, 2f, 19.4f)), 1, "idle");
            Check.Equal(1, spawned, "spawned gaunt in front of player (#13182)");
        });
        for (int i = 0; i < 4; i++) harness.Update();

        (ActorId foeActorId, Creature foe, int hpBefore) = harness.Call(p =>
        {
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? a)
                    && a.TryGet(out Creature? c))
                {
                    if (!a.TryGet(out Doing? d)) a.Add(d = new Doing());
                    d.State = new DoingState { Is = DoingIs.Stagger, Into = 0.1f, Lasts = 0.85f, SinceFlinch = 0.1f, Count = 1u };
                    return (who, c, c.HealthLeft);
                }
            }
            return (ActorId.Nobody, null!, 0);
        });
        Check.That(foeActorId != ActorId.Nobody && foe is not null, "spawned gaunt is awake in live Roster (#13182)");
        Creature liveFoe = foe!;

        // Begin a live Strikes melee swing and step partway through windup (still before strike window).
        Check.That(harness.Call(p => p.ProbeCombat.BeginStrike()), "live Strikes melee swing begins (#13182)");
        for (int i = 0; i < 3; i++) harness.Update(); // ~0.05 s into windup
        Check.Equal(MeleeSwingPhase.Windup, harness.Product.ProbeCombat.Fighting.Phase, "swing is partway through windup before save (#13182)");
        Check.That(harness.Product.ProbeAutosave?.NotNow is not null,
            $"ExpeditionAutosave still waits for a quiet moment during an active swing (notNow={harness.Product.ProbeAutosave?.NotNow}, #13157)");
        Check.That(harness.Call(p => p.ProbeCombat.SaveFightingNow()), "SaveFightingNow persists active swing under SaveManifest.CombatFighting (#13157)");

        // Wipe in-memory fighting & foe Doing, then restore from SaveManifest.CombatFighting!
        harness.Call(p =>
        {
            p.ProbeCombat.Fighting.Reset();
            if (p.ProbeActors.Roster.TryGet(foeActorId, out Rusty.Engine.Entities.Actor? a) && a.TryGet(out Doing? d))
                d.State = new DoingState();
        });
        Check.Equal(MeleeSwingPhase.Idle, harness.Product.ProbeCombat.Fighting.Phase, "reset clears in-memory swing before restore (#13182)");
        Check.That(!harness.Product.ProbeCombat.Fighting.IsCreatureStaggered(liveFoe.Id, foeActorId), "reset clears foe stagger before restore (#13182)");

        FightingRestoreReceipt meleeReceipt = harness.Call(p => p.ProbeCombat.RestoreFightingNow(playerKeysReleased: true));
        Check.That(meleeReceipt.Restored && meleeReceipt.DroppedAttacks.Count == 0 && meleeReceipt.DroppedCharges.Count == 0,
            "RestoreFightingNow restores mid-swing melee fight with zero drops (#13157)");
        Check.Equal(MeleeSwingPhase.Windup, harness.Product.ProbeCombat.Fighting.Phase,
            "ordinary unheld swing in windup survives playerKeysReleased restore (#13157)");
        Check.That(harness.Product.ProbeCombat.Fighting.IsCreatureStaggered(liveFoe.Id, foeActorId),
            "foe stagger DoingState survives SaveManifest.CombatFighting reload (#13157)");

        // Step forward -> restored swing reaches its strike window and wounds the foe!
        for (int i = 0; i < 45; i++) harness.Update();
        Check.That(liveFoe.HealthLeft < hpBefore,
            $"restored mid-windup swing completed and wounded gaunt ({hpBefore} -> {liveFoe.HealthLeft}, #13157)");
        Check.Equal(MeleeSwingPhase.Idle, harness.Product.ProbeCombat.Fighting.Phase,
            "restored swing completed recovery back to Idle (#13157)");

        // --- 2. Live mid-blast-chain + cooked hand fuse save & reload ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 26.0f)));
            p.ProbePlayer.LookTo(0d, 0d);
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "axe-beak", room.ToSession(new Vector3(16.5f, 2f, 17.5f)), 1, "idle");
            Check.Equal(1, spawned, "spawned axe-beak in south bay for blast chain save (#13157)");
        });
        for (int i = 0; i < 4; i++) harness.Update();

        (Creature chainFoe, int chainFoeHpBefore) = harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            Creature found = null!;
            foreach (ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? a)
                    && a.TryGet(out Creature? c))
                {
                    found = c;
                    break;
                }
            }
            Check.That(found is not null, "axe-beak registered in live Roster (#13157)");
            ulong kegA = p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(16.5f, 2f, 21.2f)), radius: 2);
            _ = p.ProbeBlast.PlaceCharge(room.ToSession(new Vector3(16.5f, 2f, 19.0f)), radius: 2);
            Check.That(p.ProbeBlast.LightChargeInHand(), "lit charge in hand before blast save (#13157)");
            Check.That(p.ProbeBlast.IgnitePlacedCharge(kegA, p.ProbeActors.Player), "ignited kegA before blast save (#13157)");
            return (found!, found!.HealthLeft);
        });
        for (int i = 0; i < 4; i++) harness.Update(); // ~0.067 s into kegA's 0.16 s fuse and hand charge's 2.2 s fuse

        Check.Equal(2, harness.Product.ProbeBlast.PlacedCount, "both kegA (ignited) and kegB (un-ignited) present before save (#13157)");
        Check.Equal(2, harness.Product.ProbeBlast.LitCount, "both hand fuse and kegA fuse burning before save (#13157)");
        Check.Equal(ExpeditionAutosave.BadShot, harness.Product.ProbeAutosave?.NotNow,
            "ExpeditionAutosave waits while a black-powder fuse is burning (#13157)");
        Check.That(harness.Call(p => p.ProbeCombat.SaveFightingNow()), "SaveFightingNow persists burning fuses and placed kegs (#13157)");

        // Clear all in-memory placed & lit charges, then reload from SaveManifest.CombatFighting!
        harness.Call(p => p.ProbeBlast.Restart());
        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount, "Restart cleared in-memory placed kegs before restore (#13157)");
        Check.Equal(0, harness.Product.ProbeBlast.LitCount, "Restart cleared in-memory burning fuses before restore (#13157)");

        FightingRestoreReceipt blastReceipt = harness.Call(p => p.ProbeCombat.RestoreFightingNow(playerKeysReleased: true));
        Check.That(blastReceipt.Restored && blastReceipt.DroppedAttacks.Count == 0 && blastReceipt.DroppedCharges.Count == 0,
            "RestoreFightingNow restores burning fuses and placed kegs cleanly (#13157)");
        Check.Equal(2, harness.Product.ProbeBlast.PlacedCount, "both placed kegs restored (#13157)");
        Check.Equal(2, harness.Product.ProbeBlast.LitCount, "both burning fuses restored (#13157)");
        Check.That(harness.Product.ProbeBlast.HasLitChargeInHand, "cooked hand charge still held in hand after restore (#13157)");

        // Step ~0.6 s -> kegA detonates, chains kegB, kegB detonates and wounds axe-beak, while cooked hand fuse is still burning!
        for (int i = 0; i < 36; i++) harness.Update();
        Check.Equal(0, harness.Product.ProbeBlast.PlacedCount, "restored kegA chained and detonated restored kegB (#13157)");
        Check.Equal(1, harness.Product.ProbeBlast.LitCount, "cooked hand fuse remains burning after keg chain finished (#13157)");
        Check.That(chainFoe.HealthLeft < chainFoeHpBefore,
            $"restored chained powder kegs wounded axe-beak ({chainFoeHpBefore} -> {chainFoe.HealthLeft}, #13157)");

        // Extinguish remaining hand charge cleanly.
        harness.Call(p => p.ProbeBlast.Restart());

        // --- 3. Unknown attack/charge drop-safety + post-restore Drops on held-back drawn blow (v0.1.107-dev) ---
        FightingRestoreReceipt dropReceipt = harness.Call(p =>
        {
            ActorId pid = p.ProbeActors.Player;
            string place = p.ProbeActors.PlaceOf(p.ProbeActors.PlayerSpace!);
            FightingSaveSnapshot synthetic = FightingSaveSnapshot.Empty with
            {
                Strikes = new StrikesState(
                    NextDeed: 99UL,
                    UnderWay:
                    [
                        new UnderWayState(pid)
                        {
                            Hand = "right",
                            Attack = WeaponCatalog.BladeId,
                            Deed = 90UL,
                            Is = DoingIs.Warning,
                            IsHeld = true,
                            Times = new BlowTimes(0.18f, 0.12f, 0.28f) { Holds = 2.0f },
                            Into = 0.05f,
                            Aim = -Vector3.UnitZ,
                            IsAimed = true,
                        },
                        new UnderWayState(pid)
                        {
                            Hand = "left",
                            Attack = "retired-legacy-swing",
                            Deed = 91UL,
                            Is = DoingIs.Warning,
                            Times = new BlowTimes(0.2f, 0.1f, 0.2f),
                            Aim = -Vector3.UnitZ,
                        },
                    ],
                    Shots: []),
                LitCharges =
                [
                    new LitState("retired-legacy-bomb", place, p.ProbePlayer.WorldFeetPosition, Vector3.Zero, Quaternion.Identity, 1.5f, pid, null, null, 92UL),
                ],
                StrikesOwnsActiveSwing = true,
            };
            return p.ProbeCombat.Fighting.RestoreSnapshot(synthetic, playerKeysReleased: true);
        });
        Check.That(dropReceipt.Restored, "synthetic legacy snapshot restores without throwing (#13157)");
        Check.That(dropReceipt.DroppedAttacks.Contains("retired-legacy-swing"),
            $"unknown attack name reported in DroppedAttacks ([{string.Join(", ", dropReceipt.DroppedAttacks)}], #13157)");
        Check.That(dropReceipt.DroppedCharges.Contains("retired-legacy-bomb"),
            $"unknown charge name reported in DroppedCharges ([{string.Join(", ", dropReceipt.DroppedCharges)}], #13157)");
        Check.Equal(DoingIs.Free, harness.Product.ProbeCombat.Fighting.PlayerDoing.Is,
            "held-back drawn blow is dropped cleanly via Strikes.Drops when playerKeysReleased=true (#13157)");
        Check.That(!harness.Product.ProbeCombat.Fighting.StrikesOwnsActiveSwing,
            "StrikesOwnsActiveSwing reconciles to false after drawn blow is dropped (#13157)");

        // Recovery must NOT be cancelled by playerKeysReleased=true!
        FightingRestoreReceipt recoveryReceipt = harness.Call(p =>
        {
            ActorId pid = p.ProbeActors.Player;
            FightingSaveSnapshot syntheticRecovery = FightingSaveSnapshot.Empty with
            {
                Strikes = new StrikesState(
                    NextDeed: 120UL,
                    UnderWay:
                    [
                        new UnderWayState(pid)
                        {
                            Attack = WeaponCatalog.BladeId,
                            Deed = 115UL,
                            Is = DoingIs.Recovery,
                            IsOver = true,
                            Loosed = true,
                            Times = new BlowTimes(0.18f, 0.12f, 0.40f),
                            Into = 0.08f,
                            Aim = -Vector3.UnitZ,
                            IsAimed = true,
                        },
                    ],
                    Shots: []),
                StrikesOwnsActiveSwing = true,
            };
            return p.ProbeCombat.Fighting.RestoreSnapshot(syntheticRecovery, playerKeysReleased: true);
        });
        Check.That(recoveryReceipt.Restored && recoveryReceipt.DroppedAttacks.Count == 0, "recovery snapshot restores cleanly (#13157)");
        Check.Equal(DoingIs.Recovery, harness.Product.ProbeCombat.Fighting.PlayerDoing.Is,
            "post-restore key release never cancels active recovery (#13157)");
    }

    /// <summary>
    /// End-to-end fresh-world reload regression covering <c>R13182-1</c> and <c>R13182-2</c>:
    /// <list type="number">
    /// <item><c>R13182-1</c>: Saves a live overworld fight with a staggered creature (<c>foeA</c>), a second creature
    /// (<c>foeB</c>) carrying both a non-default <see cref="DoingState"/> and an active <see cref="Strikes"/> recovery,
    /// and a player swing mid-windup, then loads into a completely fresh <see cref="CraftSurviveProduct"/> (fresh
    /// <see cref="Roster"/> where living overworld foes start away). Verifies deferred restoration applies
    /// <c>Doing</c>-before-<c>Strikes</c> when each foe rejoins and wakes, preserving stagger, recovery, and letting
    /// the resumed player blow wound <c>foeA</c>.</item>
    /// <item><c>R13182-2</c>: Reloads with a brand-new unrelated creature (<c>foeC</c>) spawned first (taking session-local
    /// <c>Id == 1</c>) and <c>foeB</c>/<c>foeA</c> spawned in reversed order (<c>Id == 2</c>, <c>Id == 3</c>). Verifies
    /// <c>foeC</c> inherits zero stagger or threat state from <c>foeA</c>, while <c>foeA</c> and <c>foeB</c> each keep
    /// their own stable-<see cref="ActorId"/> <see cref="ThreatState"/> and <see cref="DoingState"/>.</item>
    /// </list>
    /// </summary>
    internal static void FreshWorldLoadAndThreatIdentity()
    {
        string sharedFolder = Directory.CreateTempSubdirectory("actions-fresh-fight-").FullName;
        try
        {
            const string HerdKeyA = "gaunt@r13182-a";
            const string HerdKeyB = "axe-beak@r13182-b";
            const string HerdKeyC = "gaunt@r13182-c";

            ActorId foeAId = ActorId.Nobody;
            ActorId foeBId = ActorId.Nobody;
            int foeAHpBefore = 0;
            Vector2 spotA = default;
            Vector2 spotB = default;
            Vector2 spotC = default;

            // --- Session 1: live overworld fight with persistent herds, stagger, UnderWay, threats, and player windup ---
            using (ProductHarness session1 = new(sharedFolder, enterClimbHall: false))
            {
                session1.Call(p =>
                {
                    p.ProbeWildlife.SleepAll();
                    p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
                    p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FellingAxeId);
                    p.ProbeCombat.SetReadyFromCommand("on");
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                // Step past HeldHands lower/raise draw so Felling Axe is ready and overworld ground is resident (#13194).
                for (int i = 0; i < 24; i++) session1.Update();

                (spotA, spotB, spotC) = session1.Call(p =>
                {
                    Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                    Vector2 a = new(feet.X, feet.Z - 1.5f);
                    Vector2 b = new(feet.X + 4.5f, feet.Z + 4.5f);
                    Vector2 c = new(feet.X - 4.5f, feet.Z + 4.5f);

                    WildlifeKind gauntKind = p.ProbeWildlife.HunterKinds.First(k => k.Id == "gaunt");
                    WildlifeKind axeBeakKind = p.ProbeWildlife.HunterKinds.First(k => k.Id == "axe-beak");

                    p.ProbeCreatures.AdmitHunter(new HerdRecord(HerdKeyA, "gaunt", a, 1), gauntKind, a, 1);
                    p.ProbeCreatures.AdmitHunter(new HerdRecord(HerdKeyB, "axe-beak", b, 1), axeBeakKind, b, 1);
                    return (a, b, c);
                });
                for (int i = 0; i < 3; i++) session1.Update();

                (foeAId, foeBId, foeAHpBefore) = session1.Call(p =>
                {
                    Creature? foundA = null;
                    Creature? foundB = null;
                    foreach (ActorId who in p.ProbeActors.Roster.Awake)
                    {
                        if (who == p.ProbeActors.Player) continue;
                        if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor) && actor.TryGet(out Creature? c))
                        {
                            if (c.Hunter.Record.Key == HerdKeyA) foundA = c;
                            else if (c.Hunter.Record.Key == HerdKeyB) foundB = c;
                        }
                    }

                    Check.That(foundA is not null && foundB is not null, "both persistent overworld foes woke in Session 1 Roster (#13182 R13182-1)");
                    Creature liveA = foundA!;
                    Creature liveB = foundB!;
                    Check.Equal(1, liveA.Id, "Session 1 spawned foeA first as session-local Id 1 (#13182 R13182-2)");
                    Check.Equal(2, liveB.Id, "Session 1 spawned foeB second as session-local Id 2 (#13182 R13182-2)");

                    // Place foeA right in front of the player (1.5 m along -Z) so the resumed player swing lands after reload.
                    float groundA = (float)p.ProbeTerrain.GroundAt(spotA.X, spotA.Y);
                    liveA.Position = spotA;
                    p.ProbeActors.Roster.Walk(liveA.Who, new Vector3(spotA.X, groundA, spotA.Y), 0f);

                    // Stagger foeA on its live Roster Doing.
                    if (p.ProbeActors.Roster.TryGet(liveA.Who, out Rusty.Engine.Entities.Actor? actorA))
                    {
                        if (!actorA.TryGet(out Doing? doingA)) actorA.Add(doingA = new Doing());
                        doingA.State = new DoingState { Is = DoingIs.Stagger, Into = 0.08f, Lasts = 0.85f, SinceFlinch = 0.08f, Count = 1u };
                    }

                    // Give foeB both non-default DoingState (SinceFlinch/Count) and an active Strikes recovery UnderWay entry.
                    if (p.ProbeActors.Roster.TryGet(liveB.Who, out Rusty.Engine.Entities.Actor? actorB))
                    {
                        if (!actorB.TryGet(out Doing? doingB)) actorB.Add(doingB = new Doing());
                        doingB.State = new DoingState { Is = DoingIs.Free, SinceFlinch = 0.25f, Count = 4u };
                        StrikesState liveStrikes = p.ProbeCombat.Fighting.LiveStrikes!.Save();
                        List<UnderWayState> withFoeB =
                        [
                            .. liveStrikes.UnderWay,
                            new UnderWayState(liveB.Who)
                            {
                                Attack = WeaponCatalog.BladeId,
                                Deed = Math.Max(10UL, liveStrikes.NextDeed),
                                Is = DoingIs.Recovery,
                                IsOver = true,
                                Loosed = true,
                                Times = new BlowTimes(0.18f, 0.12f, 0.60f),
                                Into = 0.05f,
                                Aim = -Vector3.UnitZ,
                                IsAimed = true,
                                Count = 4u,
                            },
                        ];
                        _ = p.ProbeCombat.Fighting.LiveStrikes.Restore(
                            new StrikesState(Math.Max(11UL, liveStrikes.NextDeed + 1UL), withFoeB, liveStrikes.Shots),
                            (_, name) => WeaponCatalog.Find(name) is WeaponDefinition def
                                ? new Attack(def.Id, def.ReachMetres, def.WindupSeconds, def.RecoverySeconds) { Lasts = def.ActiveSeconds }
                                : null);
                    }

                    // Give foeA a freshly noticed Threat (SinceKnown == 0) while foeB remains unseen behind player.
                    Vector3 pFeet = p.ProbePlayer.WorldFeetPosition;
                    p.ProbeCombat.Fighting.NoticeThreat(liveA.Id, pFeet, -Vector3.UnitZ, new Vector3(spotA.X, groundA, spotA.Y), clearSight: true, actorId: liveA.Who);
                    p.ProbeCombat.Fighting.NoticeThreat(liveB.Id, pFeet, -Vector3.UnitZ, new Vector3(spotB.X, pFeet.Y, spotB.Y), clearSight: false, actorId: liveB.Who);

                    // Begin a live player Blade swing aimed at foeA.
                    Check.That(p.ProbeCombat.BeginStrike(), "Session 1 live player swing started before save (#13182 R13182-1)");
                    return (liveA.Who, liveB.Who, liveA.HealthLeft);
                });

                // Advance ~0.033 s into windup (still before strike window), then persist ActorLedger, PlayerContinuation, and CombatFighting!
                session1.Update();
                session1.Update();
                Check.Equal(MeleeSwingPhase.Windup, session1.Product.ProbeCombat.Fighting.Phase,
                    "Session 1 player swing is mid-windup at save time (#13182 R13182-1)");
                session1.Call(p =>
                {
                    p.ProbeActors.Changed();
                    Check.That(p.ProbeActors.Save(), "Session 1 saved ActorLedger (#13182 R13182-1)");
                    Check.That(p.ProbePlayer.SaveContinuationNow(), "Session 1 saved PlayerContinuation (#13182 R13182-1)");
                    Check.That(p.ProbeCombat.SaveFightingNow(), "Session 1 saved CombatFighting (#13182 R13182-1)");
                });
            }

            // --- Session 2: brand-new CraftSurviveProduct, fresh Roster, reversed spawn order + unrelated replacement at Id 1 ---
            using (ProductHarness session2 = new(sharedFolder, enterClimbHall: false))
            {
                ActorOrigin originA = ActorOrigin.Born(HerdKeyA, 0);
                ActorOrigin originB = ActorOrigin.Born(HerdKeyB, 0);
                // Right after StartWorld(), living overworld foes are away (not in Roster yet), so their combat state MUST be deferred by ActorOrigin rather than lost!
                session2.Call(p =>
                {
                    p.ProbeWildlife.SleepAll();
                    p.ProbePlayer.LookTo(0d, 0d);
                    Check.That(p.ProbeCombat.Fighting.HasPendingRestoreFor(originA), "foeA stagger DoingState + Threat deferred by ActorOrigin until rejoin (#13182 R13182-1)");
                    Check.That(p.ProbeCombat.Fighting.HasPendingRestoreFor(originB), "foeB DoingState + Strikes UnderWay + Threat deferred by ActorOrigin until rejoin (#13182 R13182-1)");
                    Check.Equal(MeleeSwingPhase.Windup, p.ProbeCombat.Fighting.Phase, "player mid-windup swing restored immediately in fresh world (#13182 R13182-1)");

                    // Saving again before away actors rejoin must preserve their pending ActorOrigin records without losing them.
                    FightingSaveSnapshot intermediate = p.ProbeCombat.Fighting.SaveSnapshot();
                    Check.That(intermediate.ActorOrigins.Any(o => o.Origin == originA) && intermediate.ActorOrigins.Any(o => o.Origin == originB),
                        "intermediate SaveSnapshot keeps pending ActorOrigin records before actors rejoin (#13182 R13182-1)");
                });

                // Stream overworld terrain chunks around the player (Felling Axe has 0.32 s windup so 3 ticks leaves >0.23 s before strike window!).
                for (int i = 0; i < 3; i++) session2.Update();

                session2.Call(p =>
                {
                    // Spawn in REVERSED order with an unrelated brand-new creature FIRST (taking session-local Id 1)!
                    WildlifeKind gauntKind = p.ProbeWildlife.HunterKinds.First(k => k.Id == "gaunt");
                    WildlifeKind axeBeakKind = p.ProbeWildlife.HunterKinds.First(k => k.Id == "axe-beak");
                    p.ProbeCreatures.AdmitHunter(new HerdRecord(HerdKeyC, "gaunt", spotC, 1), gauntKind, spotC, 1);
                    p.ProbeCreatures.AdmitHunter(new HerdRecord(HerdKeyB, "axe-beak", spotB, 1), axeBeakKind, spotB, 1);
                    p.ProbeCreatures.AdmitHunter(new HerdRecord(HerdKeyA, "gaunt", spotA, 1), gauntKind, spotA, 1);
                });

                // One update wakes all three creatures on resident ground and triggers deferred Doing -> Strikes binding!
                session2.Update();

                (Creature foeA2, Creature foeB2, Creature foeC2) = session2.Call(p =>
                {
                    Creature? foundA = null;
                    Creature? foundB = null;
                    Creature? foundC = null;
                    foreach (ActorId who in p.ProbeActors.Roster.Awake)
                    {
                        if (who == p.ProbeActors.Player) continue;
                        if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor) && actor.TryGet(out Creature? c))
                        {
                            if (c.Hunter.Record.Key == HerdKeyA) foundA = c;
                            else if (c.Hunter.Record.Key == HerdKeyB) foundB = c;
                            else if (c.Hunter.Record.Key == HerdKeyC) foundC = c;
                        }
                    }

                    Check.That(foundA is not null && foundB is not null && foundC is not null,
                        "all three creatures woke in Session 2 fresh Roster (#13182 R13182-1/R13182-2)");
                    Creature liveA = foundA!;
                    Creature liveB = foundB!;
                    Creature liveC = foundC!;

                    // Verify session-local Ids actually shifted / reversed!
                    Check.Equal(1, liveC.Id, "unrelated foeC took session-local Id 1 (foeA's old Id) (#13182 R13182-2)");
                    Check.Equal(2, liveB.Id, "foeB took session-local Id 2 (#13182 R13182-2)");
                    Check.Equal(3, liveA.Id, "foeA moved to session-local Id 3 while matching by ActorOrigin (#13182 R13182-2)");
                    Check.Equal(originA, p.ProbeActors.Ledger.OriginOf(liveA.Who), "foeA carries its durable ActorOrigin (#13182 R13182-2)");
                    Check.Equal(originB, p.ProbeActors.Ledger.OriginOf(liveB.Who), "foeB carries its durable ActorOrigin (#13182 R13182-2)");
                    Check.That(liveC.Who != liveA.Who && liveC.Who != liveB.Who, "unrelated foeC has a distinct ActorId (#13182 R13182-2)");

                    // R13182-2: unrelated foeC at Id 1 inherits ZERO stagger and ZERO saved threat from foeA!
                    Check.That(!p.ProbeCombat.Fighting.IsCreatureStaggered(liveC.Id, liveC.Who),
                        "unrelated replacement foeC at Id 1 inherits no stagger from foeA (#13182 R13182-2)");
                    Check.That(p.ProbeCombat.Fighting.ThreatStateOf(liveC.Who) is not { SinceKnown: < 10f },
                        $"unrelated replacement foeC at Id 1 inherits no seen-threat state from foeA (sinceKnown={p.ProbeCombat.Fighting.ThreatStateOf(liveC.Who)?.SinceKnown}, #13182 R13182-2)");

                    // R13182-1 + R13182-2: foeA at new Id 3 kept BOTH its stagger DoingState AND its seen ThreatState!
                    Check.That(!p.ProbeCombat.Fighting.HasPendingRestoreFor(originA), "foeA deferred restore consumed on wake (#13182 R13182-1)");
                    Check.That(p.ProbeCombat.Fighting.IsCreatureStaggered(liveA.Id, liveA.Who),
                        "foeA stagger DoingState survived fresh world load and Sleep->Wake (#13182 R13182-1)");
                    Check.That(p.ProbeActors.Roster.TryGet(liveA.Who, out Rusty.Engine.Entities.Actor? actorA2)
                        && actorA2.TryGet(out Doing? doingA2)
                        && doingA2.Is == DoingIs.Stagger,
                        "foeA live Roster Doing is DoingIs.Stagger after fresh-world rejoin (#13182 R13182-1)");
                    Check.That(p.ProbeCombat.Fighting.ThreatStateOf(liveA.Who) is { SinceKnown: < 1.0f },
                        $"foeA preserved its own seen-threat state at new Id 3 (sinceKnown={p.ProbeCombat.Fighting.ThreatStateOf(liveA.Who)?.SinceKnown}, #13182 R13182-2)");

                    // R13182-1 + R13182-2: foeB preserved Doing-before-Strikes (Count/SinceFlinch + DoingIs.Recovery) AND unseen ThreatState!
                    Check.That(!p.ProbeCombat.Fighting.HasPendingRestoreFor(originB), "foeB deferred Doing+Strikes restore consumed on wake (#13182 R13182-1)");
                    Check.That(p.ProbeActors.Roster.TryGet(liveB.Who, out Rusty.Engine.Entities.Actor? actorB2)
                        && actorB2.TryGet(out Doing? doingB2)
                        && doingB2.Is == DoingIs.Recovery
                        && doingB2.State.Count == 4u
                        && doingB2.State.SinceFlinch < 1.0f,
                        "foeB restored DoingState (Count=4, SinceFlinch) before Strikes UnderWay Recovery on fresh-world wake (#13182 R13182-1)");
                    Check.That(p.ProbeCombat.Fighting.ThreatStateOf(liveB.Who) is { SinceKnown: > 100f },
                        $"foeB kept its own unseen threat state (sinceKnown={p.ProbeCombat.Fighting.ThreatStateOf(liveB.Who)?.SinceKnown}, #13182 R13182-2)");

                    // Position foeA right in front of the player at spotA so the resumed player swing lands cleanly.
                    float groundA = (float)p.ProbeTerrain.GroundAt(spotA.X, spotA.Y);
                    liveA.Position = spotA;
                    p.ProbeActors.Roster.Walk(liveA.Who, new Vector3(spotA.X, groundA, spotA.Y), 0f);
                    return (liveA, liveB, liveC);
                });

                // Step forward -> the resumed mid-windup Felling Axe blow lands on foeA and finishes recovery in the rebuilt world!
                for (int i = 0; i < 70; i++) session2.Update();
                Check.That(foeA2.HealthLeft < foeAHpBefore,
                    $"resumed player blow in fresh rebuilt world wounded foeA ({foeAHpBefore} -> {foeA2.HealthLeft}, #13182 R13182-1)");
                Check.Equal(MeleeSwingPhase.Idle, session2.Product.ProbeCombat.Fighting.Phase,
                    "resumed player swing completed cleanly to Idle (#13182 R13182-1)");
            }
        }
        finally
        {
            try { Directory.Delete(sharedFolder, recursive: true); } catch { }
        }
    }
}
