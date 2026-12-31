using System.Numerics;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Trading;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Full-product <see cref="CraftSurviveProduct"/> verification for #13273:
/// verifies live <see cref="TakingWitnesses"/> wiring (<see cref="DiscoveryPolicy.Prevented"/>, single
/// <see cref="WanderingNoticingModule.Knowledge"/> store, immediate witness callouts, keeper <c>IsOf</c>
/// &amp; <c>"give"</c> returns, <see cref="TakingWitnesses.CheckCarriedOff"/> across full expedition save/reload
/// with zero duplicate deeds, and <see cref="TakingWitnesses.TellOn"/>).
/// </summary>
internal static class TakingRuns
{
    internal static void ProductTakingWitnessesPreventedCarryOffAndReload()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-taking-").FullName;
        try
        {
            const string TownKey = "town:Port Lee";
            const string ShopGroup = "town:Port Lee/provisioner";
            const string KeeperHolder = "person:prod-keeper";
            const string AbsentHolder = "person:prod-absent";
            const string StallId = "stall:prod-1";
            const string CrateId = "crate:prod-carryoff";
            ActorOrigin keeperOrigin = ActorOrigin.Seeded(TownKey, "keeper:prod");
            ActorOrigin absentOrigin = ActorOrigin.Seeded(TownKey, "absent:prod");
            Vector3 baseFeet = Vector3.Zero;

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                harness.Call(p =>
                {
                    Check.Equal(DiscoveryPolicy.Prevented, p.ProbeThings.DiscoveryPolicy,
                        "CraftSurviveProduct defaults WorldThingsModule to DiscoveryPolicy.Prevented");
                    Check.That(p.ProbeNoticing is not null && ReferenceEquals(p.ProbeThings.WitnessUniforms, p.ProbeNoticing.Uniforms),
                        "CraftSurviveProduct shares WanderingNoticingModule.Uniforms as the single witness store");

                    // Clear player hands so carrying works cleanly.
                    if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                });
                for (int i = 0; i < 15; i++) harness.Update();

                List<string> productCallouts = [];
                ActorId keeperId = default;
                ActorId absentId = default;
                int rationsBefore = 0;

                harness.Call(p =>
                {
                    baseFeet = p.ProbePlayer.WorldFeetPosition;
                    rationsBefore = p.ProbeInventory.Count(ItemCatalog.Ration);
                    p.ProbeThings.OnWitnessCallout += (_, _, _, line) => productCallouts.Add(line);

                    p.ProbeTrade.RegisterGroupLabel(ShopGroup, "Port Provisioner");
                    keeperId = p.ProbeThings.RegisterWitness(
                        keeperOrigin,
                        KeeperHolder,
                        "Caleb Mercer",
                        ShopGroup,
                        baseFeet + new Vector3(0f, 0f, -2.5f),
                        facingYawRadians: MathF.PI); // faces +Z toward player
                    absentId = p.ProbeThings.RegisterWitness(
                        absentOrigin,
                        AbsentHolder,
                        "Bram Hollis",
                        ShopGroup,
                        baseFeet + new Vector3(0f, 0f, -4.0f),
                        facingYawRadians: MathF.PI,
                        canSeeAndHear: false);
                    p.ProbeTrade.RegisterGroupMember(keeperId, ShopGroup);

                    p.ProbeThings.SpawnOwnedStall(
                        StallId,
                        baseFeet.X, baseFeet.Y, baseFeet.Z - 1.3f,
                        ShopGroup,
                        [new SavedWorldItem(ItemCatalog.Ration.Code, 3)]);
                    p.ProbeThings.SpawnLooseObject(
                        CrateId,
                        WorldContainerKind.SupplyCrate,
                        baseFeet.X + 1.2f, baseFeet.Y, baseFeet.Z - 1.3f,
                        ownerGroup: ShopGroup);

                    // 1. Minded take in sight of Caleb Mercer: Began emits immediate "Hands off!" callout,
                    //    and completion under DiscoveryPolicy.Prevented refuses with zero transfer!
                    p.ProbeThings.RefreshGaze(
                        p.ProbeFrame.ToLocal(baseFeet) + new Vector3(0f, 1.62f, 0f),
                        -Vector3.UnitZ);
                    Check.That(p.ProbeThings.TryGetContainerHolds(StallId, out HoldsThings? stallHolds) && stallHolds is not null,
                        "found spawned stall in CraftSurviveProduct");
                    Refusal? begin = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, StallId, "take", new Portion(stallHolds!.Lots[0], 1UL));
                    Check.Equal(null, begin, "timed minded take began in CraftSurviveProduct");
                    Check.That(productCallouts.Any(c => c.Contains("Caleb Mercer", StringComparison.Ordinal) && c.Contains("Hands off", StringComparison.Ordinal)),
                        $"CraftSurviveProduct emitted immediate witness callout ({string.Join(" | ", productCallouts)})");
                });

                // Step past 0.5 s so Uses completes and DiscoveryPolicy.Prevented stops it.
                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.Equal(rationsBefore, p.ProbeInventory.Count(ItemCatalog.Ration),
                        "DiscoveryPolicy.Prevented prevented ration transfer in CraftSurviveProduct");
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> deeds = [];
                    noticing.Knowledge.OfMatter(KeeperHolder, matter, noticing.ClockNow, deeds);
                    Check.That(deeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
                        "CraftSurviveProduct recorded 'tried to steal' directly in WanderingNoticingModule.Knowledge");

                    // 2. Lift owned crate and carry it > 3.5 m past lift spot in sight of witness -> "carried off" once!
                    Vector3 cratePos = baseFeet + new Vector3(1.2f, 0f, -1.3f);
                    Vector3 liftEye = p.ProbeFrame.ToLocal(baseFeet + new Vector3(1.2f, 0f, 0f)) + new Vector3(0f, 1.62f, 0f);
                    p.ProbeThings.RefreshGaze(liftEye, Vector3.Normalize(p.ProbeFrame.ToLocal(cratePos) + new Vector3(0f, 0.3f, 0f) - liftEye));
                    p.ProbeThings.UseThing(CrateId, Carryable.LiftVerb.Name);
                    Check.Equal(CrateId, p.ProbeThings.CarriedByPlayer, "lifted owned crate in CraftSurviveProduct");

                    // Position witness watching the carry-off destination; walk smoothly in small steps so carried crate stays within reach!
                    double watchY = p.ProbeTerrain.GroundAt(baseFeet.X + 1.2d, baseFeet.Z - 9.0d);
                    p.ProbeThings.MoveWitness(keeperId, new Vector3(baseFeet.X + 1.2f, (float)watchY, baseFeet.Z - 9.0f), facingYawRadians: MathF.PI);
                    p.ProbePlayer.LookTo(0d, 0d);
                });

                // Walk smoothly 5.6 m north in 0.35 m steps along the terrain so the held crate travels smoothly past the 3.5 m boundary!
                for (int stepIdx = 1; stepIdx <= 16; stepIdx++)
                {
                    int idx = stepIdx;
                    harness.Call(p =>
                    {
                        double x = baseFeet.X + 1.2d;
                        double z = baseFeet.Z - (idx * 0.35d);
                        double gy = p.ProbeTerrain.GroundAt(x, z);
                        p.ProbePlayer.Teleport(x, gy + 0.05d, z);
                        p.ProbePlayer.LookTo(0d, 0d);
                    });
                    harness.Update();
                    harness.Update();
                }

                harness.Call(p =>
                {
                    Check.Equal(CrateId, p.ProbeThings.CarriedByPlayer, "crate remained held while walking past 3.5 m boundary");
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> deeds = [];
                    noticing.Knowledge.OfMatter(KeeperHolder, matter, noticing.ClockNow, deeds);
                    int carryOffCount = deeds.Count(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal));
                    Check.Equal(1, carryOffCount, "CheckCarriedOff recorded exactly 1 'carried off' deed in CraftSurviveProduct");
                    Check.Equal(1, p.ProbeThings.Taking!.ReadCarriedOff().Count, "CarriedOff deduplication key present before save");

                    // 3. TellOn absent keeper Bram -> Bram learns via Knowledge.Hears!
                    Check.That(p.ProbeThings.TellOn(keeperId, absentId), "TellOn transferred deeds to absent keeper in CraftSurviveProduct");
                    List<Learned> absentDeeds = [];
                    noticing.Knowledge.OfMatter(AbsentHolder, matter, noticing.ClockNow, absentDeeds);
                    Check.That(absentDeeds.Any(l => l.How == How.Told && l.From == KeeperHolder && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        "absent keeper holds told 'carried off' deed in CraftSurviveProduct");

                    // Flush all expedition saves (WorldThings + WorldCarrying + WorldNoticing) while still holding crate past 3.5 m!
                    Check.That(p.ProbeFlushExpeditionSaves(), "ProbeFlushExpeditionSaves succeeded with CarriedOff + Noticing deeds");
                });
            }

            // 4. Reload in a brand-new ProductHarness: CarriedOff + WorldNoticing persist and produce ZERO duplicate carry-off deeds!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                reloaded.Call(p =>
                {
                    Check.Equal(CrateId, p.ProbeThings.CarriedByPlayer, "carried crate survived full expedition reload");
                    Check.Equal(1, p.ProbeThings.Taking!.ReadCarriedOff().Count, "CarriedOff deduplication key survived full expedition reload");
                    double watchY = p.ProbeTerrain.GroundAt(baseFeet.X + 1.2d, baseFeet.Z - 9.0d);
                    p.ProbeThings.RegisterWitness(
                        keeperOrigin,
                        KeeperHolder,
                        "Caleb Mercer",
                        ShopGroup,
                        new Vector3(baseFeet.X + 1.2f, (float)watchY, baseFeet.Z - 9.0f),
                        facingYawRadians: MathF.PI);
                });

                for (int i = 0; i < 12; i++) reloaded.Update();

                reloaded.Call(p =>
                {
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> keeperDeeds = [];
                    noticing.Knowledge.OfMatter(KeeperHolder, matter, noticing.ClockNow, keeperDeeds);
                    Check.Equal(1, keeperDeeds.Count(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        "full expedition reload produces ZERO duplicate 'carried off' deeds");

                    List<Learned> absentDeeds = [];
                    noticing.Knowledge.OfMatter(AbsentHolder, matter, noticing.ClockNow, absentDeeds);
                    Check.That(absentDeeds.Any(l => l.How == How.Told && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        "absent keeper's told deed survived full expedition reload");
                });
            }
        }
        finally
        {
            if (Directory.Exists(saveDir))
                Directory.Delete(saveDir, recursive: true);
        }
    }
}
