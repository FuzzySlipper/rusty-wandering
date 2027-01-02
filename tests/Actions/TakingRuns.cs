using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using ProductAction = CraftSurvive.Game.Modules.Actions.PlayerAction;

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
    private const int TownWorldMetres = 2048;
    private static readonly double TownX = PlayerConstants.SpawnColumn.X;
    private static readonly double TownZ = PlayerConstants.SpawnColumn.Y;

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
                        initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, 2)],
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

                    // 1b. R13273-4 / #13417: Inspecting an owned SupplyCrate via PackScreen in full view submits through
                    //     live LotRef + UseBridge without stepping Uses synchronously: immediate Pending + witness callout,
                    //     then stopped under DiscoveryPolicy.Prevented once world time advances!
                    int bandagesBeforeCratePack = p.ProbeInventory.Count(ItemCatalog.Bandage);
                    int cratePackCalloutsBefore = productCallouts.Count;
                    Check.Equal(null, p.ProbePackScreen.OpenWorldContainer(CrateId),
                        "opened owned SupplyCrate in WanderingPackScreen while witnessed");
                    if (p.ProbePackScreen.Search.OnOwn)
                        p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
                    string? crateSingleSubmit = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
                    Check.Equal(null, crateSingleSubmit, "PackScreen single Take submitted as live Pending use (not stepped synchronously, #13417)");
                    Check.That(p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Pending },
                        "PackScreen surfaced UseStatus.Pending immediately on owned SupplyCrate Take (#13417)");
                    Check.That(productCallouts.Count > cratePackCalloutsBefore,
                        "PackScreen single Take on witnessed SupplyCrate triggered immediate UsedHow.Began witness callout");
                    Check.Equal(bandagesBeforeCratePack, p.ProbeInventory.Count(ItemCatalog.Bandage),
                        "zero synchronous transfer before world ticks (#13417)");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    int bandagesBeforeCratePack = p.ProbeInventory.Count(ItemCatalog.Bandage);
                    Check.That(!p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Refused }
                        && p.ProbePackScreen.LastSaid.Contains("stops your hand", StringComparison.Ordinal),
                        $"PackScreen single Take from witnessed owned SupplyCrate settled to Refused under DiscoveryPolicy.Prevented (outcome={p.ProbePackScreen.LastWorldUseOutcome}, lastSaid='{p.ProbePackScreen.LastSaid}')");

                    UseOutcome crateAllSubmit = p.ProbeThings.SubmitContainerTakeAll(CrateId);
                    Check.Equal(UseStatus.Pending, crateAllSubmit.Status,
                        "SubmitContainerTakeAll on witnessed SupplyCrate enters live Pending without stepping time (#13417)");
                    Check.Equal(bandagesBeforeCratePack, p.ProbeInventory.Count(ItemCatalog.Bandage),
                        "player pack unchanged before Take All ticks complete (#13417)");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(!p.ProbeThings.Bridge.HasPending(p.ProbeThings.PlayerActor),
                        "Take All on witnessed SupplyCrate settled after world ticks");
                    Check.That(p.ProbeThings.LastOutcome is string allWhy && allWhy.Contains("stops your hand", StringComparison.Ordinal),
                        $"Take All prevented on witnessed SupplyCrate ({p.ProbeThings.LastOutcome})");
                    p.ProbePackScreen.Close();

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

    /// <summary>
    /// End-to-end generated-town regression coverage for #13273 R13273-1 and R13273-2:
    /// <list type="number">
    /// <item>Normal town loading binds live <c>WanderingTradeModule</c> shop shelves, unattended shop goods, an
    /// owned inn crate, and occupied household supplies to world uses without injecting goods or witnesses.</item>
    /// <item>Attempting minded take at a live shop counter in sight of the real generated shopkeeper emits an
    /// immediate callout and stops transfer under <see cref="DiscoveryPolicy.Prevented"/>.</item>
    /// <item>Leaving town, revisiting, and reloading preserve exact mutated shop stock and seeded town goods with
    /// zero duplication or respawning.</item>
    /// <item>When the real innkeeper is absent indoors and another live outdoors resident witnesses the player
    /// carrying off the town's owned inn crate, the innkeeper knows nothing while absent; once the innkeeper returns
    /// outdoors through live town simulation (without calling <c>TellOn</c> directly), the witness's account is
    /// passed to the innkeeper and appears in their <see cref="Knowledge"/> with <see cref="How.Told"/> (and
    /// survives reload).</item>
    /// </list>
    /// </summary>
    internal static void GeneratedTownOwnedGoodsRevisitAndWitnessReporting()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-taking-town-").FullName;
        try
        {
            string targetTownKey = string.Empty;
            string shopService = string.Empty;
            string shopGroup = string.Empty;
            string shelfThingId = string.Empty;
            string innCrateId = string.Empty;
            string houseThingId = string.Empty;
            string witnessHolderId = string.Empty;
            string ownerHolderId = string.Empty;
            CatalogItem boughtItem = ItemCatalog.Ration;
            int expectedStockAfterBuy = 0;

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: TownWorldMetres, includePeopleMeshes: false))
            {
                TownSite site = StandGeneratedTownAtMidday(harness, out PlacedService shopPlace);
                targetTownKey = site.Key;
                shopService = shopPlace.Service;
                shopGroup = WanderingTradeModule.ShopKeyFor(site.Key, shopService);
                shelfThingId = $"shop-shelf:{shopGroup}";

                List<string> callouts = [];
                string liveKeeperName = string.Empty;
                string liveKeeperHolder = string.Empty;
                int playerItemBefore = 0;
                int shelfCountBefore = 0;

                harness.Call(p =>
                {
                    // 1. Verify normal town loading automatically exposed shop counter, unattended good, inn crate, and household goods!
                    Check.That(p.ProbeThings.HasSeededTown(site.Key),
                        $"normal town load marked '{site.Key}' seeded (#13273 R13273-2)");
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo shelfInfo)
                        && shelfInfo.Items.Count > 0,
                        $"normal town load bound live trade shop shelf '{shelfThingId}' as world take target");
                    Check.That(p.ProbeThings.TryGetContainerHolds(shelfThingId, out HoldsThings? shelfHolds)
                        && shelfHolds is not null
                        && shelfHolds.Lots.Count > 0,
                        "live bound shop counter exposes HoldsThings lots directly to Uses");

                    string townTag = ShortTownTagForTest(site.Key);
                    string shortSvc = shopService.Length > 4 ? shopService[..4] : shopService;
                    string stallGoodId = $"tg:{townTag}:{shortSvc}";
                    innCrateId = $"tic:{townTag}";
                    houseThingId = $"thc:{townTag}:0";
                    string house2LooseId = $"thg:{townTag}:1";
                    string house2CrateId = $"thc:{townTag}:1";
                    Check.That(p.ProbeThings.TryGetContainerInfo(stallGoodId, out _),
                        $"normal town load seeded unattended shop good '{stallGoodId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(innCrateId, out _)
                        && string.Equals(p.ProbeThings.Ownership.Of(innCrateId).Group, WanderingTradeModule.InnGroupFor(site.Key), StringComparison.Ordinal),
                        $"normal town load seeded owned inn crate '{innCrateId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(houseThingId, out _)
                        && (p.ProbeThings.Ownership.Of(houseThingId).Group?.Contains("/house/", StringComparison.Ordinal) ?? false),
                        $"normal town load seeded owned household supply '{houseThingId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(house2LooseId, out _),
                        $"normal town load seeded second household loose ration '{house2LooseId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(house2CrateId, out WorldThingsModule.WorldContainerInfo house2CrateInfo)
                        && house2CrateInfo.TakesIn
                        && string.Equals(p.ProbeThings.Ownership.Of(house2CrateId).Group, p.ProbeThings.Ownership.Of(house2LooseId).Group, StringComparison.Ordinal),
                        $"normal town load seeded matching TakesIn household crate '{house2CrateId}' for second household (#13273 R13273-3)");

                    // 2. Locate the live generated keeper on duty at this shop counter (ZERO witness injection!).
                    ActiveTownPersonSnapshot keeperSnap = p.ProbeTownPeople!.AllPeople()
                        .First(person => string.Equals(person.Person.Work?.Service, shopService, StringComparison.Ordinal)
                            && person.State is TownPersonState.Anchored or TownPersonState.Walking);
                    liveKeeperName = keeperSnap.Person.FullName;
                    liveKeeperHolder = WanderingNoticingIds.PersonHolderId(keeperSnap.Person.Id);

                    // Stand right in front of the live shop counter facing the counter stock.
                    Vector3 forward = ServiceForward(shopPlace.Turn);
                    double standX = shelfInfo.WorldX + (forward.X * 1.15d);
                    double standZ = shelfInfo.WorldZ + (forward.Z * 1.15d);
                    p.ProbePlayer.Teleport(standX, p.ProbeTerrain.GroundAt(standX, standZ), standZ);
                    p.ProbeThings.OnWitnessCallout += (_, _, _, line) => callouts.Add(line);
                });

                for (int i = 0; i < 6; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo shelfInfo),
                        "shop counter still present after stepping up to counter");
                    Check.That(p.ProbeThings.TryGetContainerHolds(shelfThingId, out HoldsThings? shelfHolds) && shelfHolds is not null,
                        "shop counter HoldsThings available");
                    boughtItem = ItemCatalog.Of(shelfHolds!.Lots[0].Item);
                    playerItemBefore = p.ProbeInventory.Count(boughtItem);
                    shelfCountBefore = p.ProbeTrade.TryGetShopInfo(site, shopService, out ShopCounterInfo info)
                        ? info.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count)
                        : 0;
                    Check.That(shelfCountBefore > 0, $"live shop carries {boughtItem.Name} (count={shelfCountBefore})");

                    Vector3 targetLocal = p.ProbeFrame.ToLocal(shelfInfo.WorldX, shelfInfo.WorldY + 0.45d, shelfInfo.WorldZ);
                    Vector3 eyeLocal = p.ProbePlayer.LocalGaze.Eyes;
                    p.ProbeThings.RefreshGaze(eyeLocal, Vector3.Normalize(targetLocal - eyeLocal));

                    Refusal? begin = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, shelfThingId, "take", new Portion(shelfHolds.Lots[0], 1UL));
                    Check.Equal(null, begin, "timed minded take began against live generated shop counter");
                    Check.That(callouts.Any(c => c.Contains("Hands off", StringComparison.Ordinal)),
                        $"live generated town resident/keeper emitted immediate callout ({string.Join(" | ", callouts)})");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.Equal(playerItemBefore, p.ProbeInventory.Count(boughtItem),
                        "DiscoveryPolicy.Prevented stopped transfer from live generated shop counter (#13273 R13273-2)");
                    int shelfCountAfterPrevented = p.ProbeTrade.TryGetShopInfo(site, shopService, out ShopCounterInfo infoAfter)
                        ? infoAfter.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count)
                        : -1;
                    Check.Equal(shelfCountBefore, shelfCountAfterPrevented,
                        "live shop counter stock unchanged after prevented taking attempt");

                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> deeds = [];
                    noticing.Knowledge.OfMatter(liveKeeperHolder, matter, noticing.ClockNow, deeds);
                    bool anyWitnessRecorded = deeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("tried to steal", StringComparison.Ordinal));
                    if (!anyWitnessRecorded)
                    {
                        foreach (ActiveTownPersonSnapshot person in p.ProbeTownPeople!.AllPeople())
                        {
                            deeds.Clear();
                            noticing.Knowledge.OfMatter(WanderingNoticingIds.PersonHolderId(person.Person.Id), matter, noticing.ClockNow, deeds);
                            if (deeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("tried to steal", StringComparison.Ordinal)))
                            {
                                anyWitnessRecorded = true;
                                break;
                            }
                        }
                    }
                    Check.That(anyWitnessRecorded,
                        $"live generated town witness recorded 'tried to steal' in WanderingNoticingModule.Knowledge (keeper={liveKeeperName})");

                    // 2b. R13273-4 / #13417: Inspecting the live shop counter in full view submits through live
                    //     LotRef + UseBridge (single Take, drag-to-pack, and bulk Take All) without stepping time
                    //     synchronously: each begins Pending with an immediate witness callout and stops on completion!
                    int calloutsBeforePack = callouts.Count;
                    string inspectOutcome = p.ProbeThings.UseThing(shelfThingId, WorldThingsModule.InspectVerb.Name);
                    Check.That(p.ProbePackScreen.IsOpen && string.Equals(p.ProbePackScreen.OpenContainerId, shelfThingId, StringComparison.Ordinal),
                        $"inspecting live shop counter opened WanderingPackScreen on '{shelfThingId}' ({inspectOutcome})");

                    // Single Take via WanderingPackScreen HandlePackNav("use") on open counter side
                    if (p.ProbePackScreen.Search.OnOwn)
                        p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
                    Check.That(!p.ProbePackScreen.Search.OnOwn && p.ProbePackScreen.Search.Open.Places.Count > 0,
                        "PackScreen cursor is on live shop counter stock");
                    string? singlePackSubmit = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
                    Check.Equal(null, singlePackSubmit, "PackScreen single Take submitted Pending via UseBridge (#13417)");
                    Check.That(p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Pending },
                        "PackScreen single Take is live Pending before world ticks (#13417)");
                    Check.That(callouts.Count > calloutsBeforePack,
                        "PackScreen single Take triggered live witness callout on UsedHow.Began");
                    Check.Equal(playerItemBefore, p.ProbeInventory.Count(boughtItem),
                        "player pack unchanged while single Take is pending");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(!p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Refused }
                        && p.ProbePackScreen.LastSaid.Contains("stops your hand", StringComparison.Ordinal),
                        $"PackScreen single Take from witnessed shop counter settled Refused (outcome={p.ProbePackScreen.LastWorldUseOutcome}, lastSaid='{p.ProbePackScreen.LastSaid}')");
                    Check.Equal(playerItemBefore, p.ProbeInventory.Count(boughtItem),
                        "player pack unchanged after prevented PackScreen single Take (#13273 R13273-4)");
                    Check.Equal(shelfCountBefore,
                        p.ProbeTrade.TryGetShopInfo(site, shopService, out ShopCounterInfo afterSinglePack)
                            ? afterSinglePack.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count)
                            : -1,
                        "shop counter stock unchanged after prevented PackScreen single Take (#13273 R13273-4)");

                    // Drag-to-pack via PackPage intent (pick on counter + put onto empty pack slot)
                    int emptySlot = Enumerable.Range(0, InventorySlots.Count)
                        .First(s => !p.ProbeInventory.Held().Any(h => h.Slot == s));
                    string counterLotKey = p.ProbePackScreen.Search.Open.Places[0]!.Value.Lot.Key;
                    int calloutsBeforeDrag = callouts.Count;
                    p.ProbePackScreen.HandleInput([
                        PackPayload(new { act = "pick", own = false, place = 0, key = counterLotKey }),
                        PackPayload(new { act = "put", own = true, place = emptySlot, key = (string?)null, carries = counterLotKey, dragged = true }),
                    ]);
                    Check.That(p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Pending },
                        "PackScreen drag submitted live Pending via UseBridge (#13417)");
                    Check.That(callouts.Count > calloutsBeforeDrag,
                        "PackScreen drag triggered live witness callout on UsedHow.Began");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                int calloutsBeforeAll = 0;
                harness.Call(p =>
                {
                    Check.That(!p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Refused }
                        && p.ProbePackScreen.LastSaid.Contains("stops your hand", StringComparison.Ordinal),
                        $"PackScreen drag from witnessed shop counter settled Refused (lastSaid='{p.ProbePackScreen.LastSaid}')");
                    Check.Equal(playerItemBefore, p.ProbeInventory.Count(boughtItem),
                        "player pack unchanged after prevented PackScreen drag (#13273 R13273-4)");

                    // Bulk Take All via PackScreen ("another" -> Take all verb -> "use", or SubmitContainerTakeAll)
                    if (p.ProbePackScreen.Search.OnOwn)
                        p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
                    int takeAllIdx = Enumerable.Range(0, p.ProbePackScreen.Search.Offered.Count)
                        .FirstOrDefault(i => p.ProbePackScreen.Search.Offered[i].Words.Contains("all", StringComparison.OrdinalIgnoreCase), -1);
                    calloutsBeforeAll = callouts.Count;
                    if (takeAllIdx >= 0)
                    {
                        while (p.ProbePackScreen.Search.Doing != takeAllIdx)
                            p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "another", Count: 1));
                        string? takeAllSubmit = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
                        Check.Equal(null, takeAllSubmit, "PackScreen Take All submitted Pending via UseBridge (#13417)");
                        Check.That(p.ProbePackScreen.HasPendingWorldUse, "PackScreen Take All is live Pending (#13417)");
                    }
                    else
                    {
                        UseOutcome bulkSubmit = p.ProbeThings.SubmitContainerTakeAll(shelfThingId);
                        Check.Equal(UseStatus.Pending, bulkSubmit.Status, "SubmitContainerTakeAll submitted Pending via UseBridge (#13417)");
                    }
                    Check.Equal(1, callouts.Count - calloutsBeforeAll,
                        "PackScreen Take All emitted exactly one witness callout (not one per item)");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(!p.ProbeThings.Bridge.HasPending(p.ProbeThings.PlayerActor),
                        "PackScreen Take All settled after world ticks");
                    Check.That((p.ProbePackScreen.LastSaid.Contains("stops your hand", StringComparison.Ordinal))
                        || (p.ProbeThings.LastOutcome is string o && o.Contains("stops your hand", StringComparison.Ordinal)),
                        $"PackScreen Take All from witnessed shop counter prevented (lastSaid='{p.ProbePackScreen.LastSaid}', lastOutcome='{p.ProbeThings.LastOutcome}')");
                    Check.Equal(playerItemBefore, p.ProbeInventory.Count(boughtItem),
                        "player pack unchanged after prevented PackScreen Take All (#13273 R13273-4)");
                    Check.Equal(shelfCountBefore,
                        p.ProbeTrade.TryGetShopInfo(site, shopService, out ShopCounterInfo afterAllPack)
                            ? afterAllPack.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count)
                            : -1,
                        "shop counter stock unchanged after prevented PackScreen Take All (#13273 R13273-4)");
                    p.ProbePackScreen.Close();

                    // 3. Mutate the live shop shelf legitimately (buy 1 item), verify world shelf reflects it immediately,
                    //    leave town past TownPresence.ReachMetres so town unloads, and revisit to confirm stock preservation.
                    p.ProbeTrade.SetPurseCopper(5_000UL);
                    TradeOutcome bought = p.ProbeTrade.Buy(site, shopService, boughtItem, 1);
                    Check.That(bought.Succeeded, $"legitimate purchase from live shop succeeded ({bought.Message})");
                    expectedStockAfterBuy = shelfCountBefore - 1;

                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo liveAfterBuy)
                        && liveAfterBuy.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count) == expectedStockAfterBuy,
                        "world counter target immediately reflects WanderingTradeModule purchase on shared ShelfContainer");

                    double farX = site.Frame.X + (site.Frame.X >= 0d ? -760d : 760d);
                    double farZ = site.Frame.Z + (site.Frame.Z >= 0d ? -760d : 760d);
                    p.ProbePlayer.Teleport(farX, p.ProbeTerrain.GroundAt(farX, farZ), farZ);
                });

                for (int i = 0; i < 12; i++) harness.Update();
                harness.Call(p =>
                {
                    Check.That(p.ProbeTownPresence?.Site is null || !string.Equals(p.ProbeTownPresence.Site.Key, targetTownKey, StringComparison.Ordinal),
                        "departed town past TownPresence reach");
                    (double ax, double az) = site.Arrival;
                    p.ProbePlayer.Teleport(ax, p.ProbeTerrain.GroundAt(ax, az), az);
                });
                for (int i = 0; i < 15; i++) harness.Update();

                // 4. Verify revisit preserved stock & zero duplicate seeding; then verify R13273-1 live absent-owner TellOn!
                PersonRecord ownerPerson = null!;
                PersonRecord witnessPerson = null!;
                Vector3 crateStart = default;

                harness.Call(p =>
                {
                    Check.Equal(targetTownKey, p.ProbeTownPresence?.Site?.Key, "re-entered same generated town");
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo revisitShelf)
                        && revisitShelf.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count) == expectedStockAfterBuy,
                        "revisiting town preserves exact mutated shop stock (no reset/duplication)");
                    Check.Equal(1, p.ProbeThings.Carrying.Read().Objects.Count(o => o.Id == innCrateId),
                        "revisiting town keeps exactly one inn crate (no duplicate seeding)");

                    Check.That(p.ProbeThings.TryGetContainerInfo(innCrateId, out WorldThingsModule.WorldContainerInfo crateInfo),
                        $"inn crate '{innCrateId}' present on revisit");
                    crateStart = new Vector3((float)crateInfo.WorldX, (float)crateInfo.WorldY, (float)crateInfo.WorldZ);

                    TownPeopleSim people = p.ProbeTownPeople!;
                    ActiveTownPersonSnapshot ownerSnap = people.AllPeople().First(s =>
                        string.Equals(s.Person.Work?.Service, "inn", StringComparison.Ordinal)
                        || string.Equals(s.Person.Home.Service, "inn", StringComparison.Ordinal));
                    ownerPerson = ownerSnap.Person;
                    ownerHolderId = WanderingNoticingIds.PersonHolderId(ownerPerson.Id);

                    // Send real innkeeper indoors so they are absent when the player carries off the inn crate!
                    TownAnchor ownerHome = people.ActiveAnchors!.HomeDoorFor(ownerPerson.Home);
                    Check.That(people.BeginErrand(ownerPerson.Id, "cellar-stock", "resting", ownerHome, indoors: true, durationSeconds: 1800d),
                        "sent real innkeeper indoors on an errand");
                    p.ProbeConditions.Pass(10d, save: false);
                });

                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    TownPeopleSim people = p.ProbeTownPeople!;
                    ActiveTownPersonSnapshot ownerNow = people.AllPeople().First(s => s.Person.Id == ownerPerson.Id);
                    Check.Equal(TownPersonState.IndoorsOffStage, ownerNow.State,
                        "real innkeeper is genuinely absent indoors before the carry-off");

                    PlacedService innPlace = p.ProbeTownPresence!.Services.First(s => string.Equals(s.Service, "inn", StringComparison.Ordinal));
                    Vector3 innForward = ServiceForward(innPlace.Turn);
                    Vector3 approach = crateStart + (innForward * 1.15f);
                    p.ProbePlayer.Teleport(approach.X, p.ProbeTerrain.GroundAt(approach.X, approach.Z), approach.Z);
                });
                for (int i = 0; i < 4; i++) harness.Update();

                harness.Call(p =>
                {
                    Vector3 crateTargetLocal = p.ProbeFrame.ToLocal(crateStart.X, crateStart.Y + 0.35d, crateStart.Z);
                    Vector3 toCrate = Vector3.Normalize(crateTargetLocal - p.ProbePlayer.LocalGaze.Eyes);
                    p.ProbePlayer.LookTo(Math.Atan2(toCrate.X, -toCrate.Z), Math.Asin(Math.Clamp(toCrate.Y, -0.99f, 0.99f)));
                });
                harness.Update();
                harness.Call(p =>
                {
                    string lifted = p.ProbeActions.ExecuteWords("lift");
                    Check.That(!lifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted town inn crate ({lifted})");
                    Check.Equal(innCrateId, p.ProbeThings.CarriedByPlayer, "holding town inn crate");
                });

                // Pick a live outdoors resident with an unobstructed line of sight to a point > 4.2 m from the inn crate
                // (preferring a clear straight street path and anchored residents who won't walk away mid-carry).
                Vector3 carryDest = default;
                Vector3 startFeet = default;
                double walkYaw = 0d;
                bool usedFallback = false;
                harness.Call(p =>
                {
                    startFeet = p.ProbePlayer.WorldFeetPosition;
                    Vector3 startEyeLocal = p.ProbeFrame.ToLocal(startFeet) + (Vector3.UnitY * 1.55f);
                    Vector3 startMidLocal = p.ProbeFrame.ToLocal(startFeet) + (Vector3.UnitY * 0.95f);

                    ActiveTownPersonSnapshot? chosenWitness = null;
                    Vector3 chosenDest = default;
                    float bestScore = float.MaxValue;

                    ActiveTownPersonSnapshot? losOnlyWitness = null;
                    Vector3 losOnlyDest = default;
                    float bestLosScore = float.MaxValue;

                    foreach (ActiveTownPersonSnapshot cand in p.ProbeTownPeople!.AllPeople())
                    {
                        if (cand.Person.Id == ownerPerson.Id) continue;
                        if (cand.State is not (TownPersonState.Anchored or TownPersonState.Walking)) continue;
                        Vector3 wForward = new(MathF.Sin(cand.YawRadians), 0f, MathF.Cos(cand.YawRadians));
                        Vector3 wEyeLocal = p.ProbeFrame.ToLocal(cand.WorldPos) + (Vector3.UnitY * MathF.Max(1.3f, (float)cand.Person.Look.HeightMetres * 0.9f));
                        float statePenalty = cand.State == TownPersonState.Anchored ? 0f : 25f;

                        foreach (float ahead in new[] { 2.2f, 3.2f, 4.4f })
                        {
                            Vector3 pt = cand.WorldPos + (wForward * ahead);
                            float fromCrate = Vector3.Distance(pt, crateStart);
                            if (fromCrate < 4.2f) continue;
                            float walkDist = Vector3.Distance(startFeet, pt);
                            float score = walkDist + statePenalty;
                            float gy = p.ProbeTerrain.GroundAt(pt.X, pt.Z);
                            if (MathF.Abs(gy - cand.WorldPos.Y) > 1.2f) continue;
                            Vector3 ptWorld = new(pt.X, gy, pt.Z);
                            Vector3 ptEyeLocal = p.ProbeFrame.ToLocal(ptWorld) + (Vector3.UnitY * 1.55f);
                            Vector3 ptWaistLocal = p.ProbeFrame.ToLocal(ptWorld) + (Vector3.UnitY * 0.9f);
                            Vector3 ptMidLocal = p.ProbeFrame.ToLocal(ptWorld) + (Vector3.UnitY * 0.95f);
                            EndpointCollider candCollider = p.ProbeThings.ColliderOfActor(p.ProbeThings.KnowOrigin(TownFolk.OriginOf(cand.Person)));
                            if (p.ProbeBarriers.Stops(Reaching.Look, wEyeLocal, ptEyeLocal, in candCollider)) continue;
                            if (p.ProbeBarriers.Stops(Reaching.Look, wEyeLocal, ptWaistLocal, in candCollider)) continue;

                            if (score < bestLosScore)
                            {
                                bestLosScore = score;
                                losOnlyWitness = cand;
                                losOnlyDest = ptWorld;
                            }

                            if (score >= bestScore) continue;
                            if (p.ProbeBarriers.Stops(Reaching.Body, startMidLocal, ptMidLocal)) continue;
                            if (p.ProbeBarriers.Stops(Reaching.Hand, startEyeLocal, ptEyeLocal)) continue;

                            bestScore = score;
                            chosenWitness = cand;
                            chosenDest = ptWorld;
                        }
                    }

                    if (chosenWitness is ActiveTownPersonSnapshot picked)
                    {
                        witnessPerson = picked.Person;
                        carryDest = chosenDest;
                    }
                    else if (losOnlyWitness is ActiveTownPersonSnapshot pickedLos)
                    {
                        witnessPerson = pickedLos.Person;
                        carryDest = losOnlyDest;
                    }
                    else
                    {
                        usedFallback = true;
                        // Fallback: pick closest live outdoors resident and walk to a clear point in front of them.
                        ActiveTownPersonSnapshot fallback = p.ProbeTownPeople!.AllPeople()
                            .Where(s => s.Person.Id != ownerPerson.Id && s.State is TownPersonState.Anchored or TownPersonState.Walking)
                            .OrderBy(s => Vector3.Distance(s.WorldPos, crateStart))
                            .First();
                        witnessPerson = fallback.Person;
                        Vector3 wForward = new(MathF.Sin(fallback.YawRadians), 0f, MathF.Cos(fallback.YawRadians));
                        Vector3 pt = fallback.WorldPos + (wForward * (Vector3.Distance(fallback.WorldPos + (wForward * 2.4f), crateStart) >= 4.2f ? 2.4f : 4.6f));
                        carryDest = new Vector3(pt.X, p.ProbeTerrain.GroundAt(pt.X, pt.Z), pt.Z);
                    }

                    Vector3 walkDir = carryDest - startFeet;
                    walkDir.Y = 0f;
                    walkYaw = walkDir.LengthSquared() > 1e-4f ? Math.Atan2(walkDir.X, -walkDir.Z) : 0d;
                });

                int walkSteps = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(startFeet, carryDest) / 0.35f), 12, 90);
                bool anyResidentSaw = false;
                for (int stepIdx = 1; stepIdx <= walkSteps; stepIdx++)
                {
                    float t = (float)stepIdx / walkSteps;
                    harness.Call(p =>
                    {
                        double x = startFeet.X + ((carryDest.X - startFeet.X) * t);
                        double z = startFeet.Z + ((carryDest.Z - startFeet.Z) * t);
                        double gy = p.ProbeTerrain.GroundAt(x, z);
                        p.ProbePlayer.Teleport(x, gy + 0.05d, z);
                        p.ProbePlayer.LookTo(walkYaw, 0d);
                    });
                    harness.Update();
                    harness.Update();
                    harness.Call(p =>
                    {
                        WanderingNoticingModule noticing = p.ProbeNoticing!;
                        string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                        List<Learned> seen = [];
                        foreach (ActiveTownPersonSnapshot s in p.ProbeTownPeople!.AllPeople())
                        {
                            if (s.Person.Id == ownerPerson.Id) continue;
                            seen.Clear();
                            noticing.Knowledge.OfMatter(WanderingNoticingIds.PersonHolderId(s.Person.Id), matter, noticing.ClockNow, seen);
                            if (seen.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)))
                            {
                                witnessPerson = s.Person;
                                anyResidentSaw = true;
                                break;
                            }
                        }
                    });
                    if (anyResidentSaw) break;
                }

                // If nobody witnessed along the walk (e.g. chosen witness turned or held crate lagged behind),
                // stand in front of the chosen witness's current position and step gently so the held crate
                // settles squarely inside their unobstructed field of view.
                if (!anyResidentSaw)
                {
                    Vector3 spot = default;
                    double faceYaw = 0d;
                    harness.Call(p =>
                    {
                        ActiveTownPersonSnapshot liveWitness = p.ProbeTownPeople!.AllPeople()
                            .FirstOrDefault(s => s.Person.Id == witnessPerson.Id && s.State is TownPersonState.Anchored or TownPersonState.Walking);
                        if (liveWitness.Person is not null)
                        {
                            Vector3 wFwd = new(MathF.Sin(liveWitness.YawRadians), 0f, MathF.Cos(liveWitness.YawRadians));
                            spot = liveWitness.WorldPos + (wFwd * 2.4f);
                            Vector3 toWitness = liveWitness.WorldPos - spot;
                            faceYaw = Math.Atan2(toWitness.X, -toWitness.Z);
                            double gy = p.ProbeTerrain.GroundAt(spot.X, spot.Z);
                            p.ProbePlayer.Teleport(spot.X, gy + 0.05d, spot.Z);
                            p.ProbePlayer.LookTo(faceYaw, 0d);
                        }
                    });
                    for (int settle = 0; settle < 16 && !anyResidentSaw; settle++)
                    {
                        int nudgeIdx = settle;
                        harness.Call(p =>
                        {
                            if (spot != default)
                            {
                                double nx = spot.X + ((nudgeIdx % 4) * 0.12d);
                                double nz = spot.Z;
                                p.ProbePlayer.Teleport(nx, p.ProbeTerrain.GroundAt(nx, nz) + 0.05d, nz);
                                p.ProbePlayer.LookTo(faceYaw, 0d);
                            }
                        });
                        harness.Update();
                        harness.Update();
                        harness.Call(p =>
                        {
                            WanderingNoticingModule noticing = p.ProbeNoticing!;
                            string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                            List<Learned> seen = [];
                            foreach (ActiveTownPersonSnapshot s in p.ProbeTownPeople!.AllPeople())
                            {
                                if (s.Person.Id == ownerPerson.Id) continue;
                                seen.Clear();
                                noticing.Knowledge.OfMatter(WanderingNoticingIds.PersonHolderId(s.Person.Id), matter, noticing.ClockNow, seen);
                                if (seen.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)))
                                {
                                    witnessPerson = s.Person;
                                    anyResidentSaw = true;
                                    break;
                                }
                            }
                        });
                    }
                }

                witnessHolderId = WanderingNoticingIds.PersonHolderId(witnessPerson.Id);

                harness.Call(p =>
                {
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);

                    List<Learned> witnessDeeds = [];
                    noticing.Knowledge.OfMatter(witnessHolderId, matter, noticing.ClockNow, witnessDeeds);
                    Check.That(witnessDeeds.Any(l => l.How == How.Saw && Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        $"live outdoors resident '{witnessPerson.FullName}' witnessed the inn crate carry-off (How.Saw; fallback={usedFallback}, carried={p.ProbeThings.CarriedByPlayer}, distFromCrate={Vector3.Distance(p.ProbePlayer.WorldFeetPosition, crateStart):F1}m, carriedOffCount={p.ProbeThings.Taking!.ReadCarriedOff().Count})");

                    List<Learned> ownerDeedsBefore = [];
                    noticing.Knowledge.OfMatter(ownerHolderId, matter, noticing.ClockNow, ownerDeedsBefore);
                    Check.Equal(0, ownerDeedsBefore.Count(l => Uniforms.IsDeed(l.Account)),
                        $"absent innkeeper '{ownerPerson.FullName}' knows zero deeds while still indoors");

                    // End the innkeeper's indoor errand and advance 6 game minutes so they return outdoors — NEVER call ProbeThings.TellOn!
                    Check.That(p.ProbeTownPeople!.EndErrand(ownerPerson.Id, "cellar-stock"),
                        "ended innkeeper indoor errand so they return to duty");
                    p.ProbeConditions.Pass(10d, save: false);
                });

                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    ActiveTownPersonSnapshot ownerReturned = p.ProbeTownPeople!.AllPeople().First(s => s.Person.Id == ownerPerson.Id);
                    Check.That(ownerReturned.State is TownPersonState.Anchored or TownPersonState.Walking,
                        $"innkeeper '{ownerPerson.FullName}' returned outdoors in town (state={ownerReturned.State})");

                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> ownerDeedsAfter = [];
                    noticing.Knowledge.OfMatter(ownerHolderId, matter, noticing.ClockNow, ownerDeedsAfter);
                    Check.That(ownerDeedsAfter.Any(l =>
                            l.How == How.Told
                            && string.Equals(l.From, witnessHolderId, StringComparison.Ordinal)
                            && Uniforms.IsDeed(l.Account)
                            && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        $"returning innkeeper '{ownerPerson.FullName}' learned of the carry-off with How.Told from '{witnessPerson.FullName}' via live town reporting without calling TellOn directly (#13273 R13273-1)");

                    Check.That(p.ProbeThings.ReleaseCarried().Succeeded, "released inn crate before final save flush");
                });

                // 4b. R13273-3 & R13273-4: Verify second household's loose ration (thg:<tag>:1) has BOTH a persistent
                //     porch return crate (thc:<tag>:1) AND a live outdoors resident "give" target, AND verify PackScreen
                //     unseen taking marks stolen goods while PackScreen Put returns them cleanly!
                string townTagR3 = ShortTownTagForTest(targetTownKey);
                string house2LooseId = $"thg:{townTagR3}:1";
                string house2CrateId = $"thc:{townTagR3}:1";
                string house2Group = string.Empty;
                Vector3 house2LoosePos = default;
                Vector3 house2CratePos = default;
                PersonRecord house2Resident = null!;
                string house2ResidentHolder = string.Empty;
                List<PersonId> quietedBystanders = [];

                harness.Call(p =>
                {
                    Check.That(p.ProbeThings.TryGetContainerInfo(house2LooseId, out WorldThingsModule.WorldContainerInfo looseInfo),
                        $"second household loose ration '{house2LooseId}' present");
                    Check.That(p.ProbeThings.TryGetContainerInfo(house2CrateId, out WorldThingsModule.WorldContainerInfo crate2Info) && crate2Info.TakesIn,
                        $"second household porch crate '{house2CrateId}' present with TakesIn=true");
                    house2LoosePos = new Vector3((float)looseInfo.WorldX, (float)looseInfo.WorldY, (float)looseInfo.WorldZ);
                    house2CratePos = new Vector3((float)crate2Info.WorldX, (float)crate2Info.WorldY, (float)crate2Info.WorldZ);
                    house2Group = p.ProbeThings.Ownership.Of(house2LooseId).Group ?? string.Empty;
                    Check.That(house2Group.Contains("/house/", StringComparison.Ordinal),
                        $"second household loose ration has household group '{house2Group}'");

                    TownPeopleSim people = p.ProbeTownPeople!;
                    ActiveTownPersonSnapshot residentSnap = people.AllPeople().First(s =>
                        string.Equals(WanderingTradeModule.HouseholdGroupFor(targetTownKey, s.Person.Home.Key), house2Group, StringComparison.Ordinal));
                    house2Resident = residentSnap.Person;
                    house2ResidentHolder = WanderingNoticingIds.PersonHolderId(house2Resident.Id);

                    // Quiet any outdoors resident near house #1's doorstep so we can take thg:1 & thc:1's bandage unseen.
                    foreach (ActiveTownPersonSnapshot s in people.AllPeople())
                    {
                        if (s.State is not (TownPersonState.Anchored or TownPersonState.Walking)) continue;
                        if (Vector3.Distance(s.WorldPos, house2LoosePos) > 16f && Vector3.Distance(s.WorldPos, house2CratePos) > 16f) continue;
                        TownAnchor homeDoor = people.ActiveAnchors!.HomeDoorFor(s.Person.Home);
                        if (people.BeginErrand(s.Person.Id, "r3-quiet-house", "indoors", homeDoor, indoors: true, durationSeconds: 1800d))
                            quietedBystanders.Add(s.Person.Id);
                    }
                    if (quietedBystanders.Count > 0)
                        p.ProbeConditions.Pass(10d, save: false);

                    // Stand in the open street directly in front of house #1's doorstep using its actual door facing
                    // (never an arbitrary +X/+Z offset that can land inside the house wall and trigger BodyRecovery).
                    TownAnchor houseDoor = people.ActiveAnchors!.HomeDoorFor(house2Resident.Home);
                    Vector3 doorPos = new((float)houseDoor.WorldPos.X, (float)houseDoor.WorldPos.Y, (float)houseDoor.WorldPos.Z);
                    Vector3 doorFwd = ServiceForward(Quaternion.CreateFromAxisAngle(Vector3.UnitY, houseDoor.YawRadians));
                    Vector3 looseTargetLocal = p.ProbeFrame.ToLocal(house2LoosePos) + (Vector3.UnitY * 0.25f);
                    Vector3 crateTargetLocal = p.ProbeFrame.ToLocal(house2CratePos) + (Vector3.UnitY * 0.35f);
                    Vector3 porchStand = doorPos + (doorFwd * 2.05f);
                    double porchStandY = Math.Max(Math.Max(doorPos.Y, house2LoosePos.Y), p.ProbeTerrain.GroundAt(porchStand.X, porchStand.Z)) + 0.05d;
                    foreach (float outDist in new[] { 2.05f, 2.35f, 1.75f, 2.75f })
                    {
                        Vector3 cand = doorPos + (doorFwd * outDist);
                        double cy = Math.Max(Math.Max(doorPos.Y, house2LoosePos.Y), p.ProbeTerrain.GroundAt(cand.X, cand.Z)) + 0.05d;
                        Vector3 candEyeLocal = p.ProbeFrame.ToLocal(cand.X, cy + 1.62d, cand.Z);
                        if (!p.ProbeBarriers.Stops(Reaching.Hand, candEyeLocal, looseTargetLocal)
                            && !p.ProbeBarriers.Stops(Reaching.Hand, candEyeLocal, crateTargetLocal))
                        {
                            porchStand = cand;
                            porchStandY = cy;
                            break;
                        }
                    }
                    p.ProbePlayer.Teleport(porchStand.X, porchStandY, porchStand.Z);
                });

                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    ActorId house2ResidentActor = p.ProbeThings.KnowOrigin(TownFolk.OriginOf(house2Resident));
                    int rationsBeforeLoose = p.ProbeInventory.Count(ItemCatalog.Ration);

                    // Take the second household's unattended loose ration unseen -> loose thing disappears on empty!
                    Vector3 looseLocal = p.ProbeFrame.ToLocal(house2LoosePos) + (Vector3.UnitY * 0.25f);
                    p.ProbeThings.RefreshGaze(p.ProbePlayer.LocalGaze.Eyes, Vector3.Normalize(looseLocal - p.ProbePlayer.LocalGaze.Eyes));
                    string takeLoose = p.ProbeThings.UseThing(house2LooseId, WorldThingsModule.TakeVerb.Name);
                    Check.Equal(rationsBeforeLoose + 1, p.ProbeInventory.Count(ItemCatalog.Ration),
                        $"took second household loose ration unseen ({takeLoose})");
                    Check.That(!p.ProbeThings.TryGetContainerInfo(house2LooseId, out _),
                        "second household loose ration removed on empty");
                    Check.That(p.ProbeThings.HasClaimedPackItemsFor(house2ResidentActor),
                        "player pack carries marked ration claimed by second household resident (#13273 R13273-3)");

                    // Also test PackScreen unseen Take from thc:<tag>:1 submits Pending, completes via world ticks
                    // with household ownership mark, then PackScreen Put returns it cleanly!
                    int bandagesBeforeCrate = p.ProbeInventory.Count(ItemCatalog.Bandage);
                    Vector3 crate2Local = p.ProbeFrame.ToLocal(house2CratePos) + (Vector3.UnitY * 0.35f);
                    p.ProbeThings.RefreshGaze(p.ProbePlayer.LocalGaze.Eyes, Vector3.Normalize(crate2Local - p.ProbePlayer.LocalGaze.Eyes));
                    Check.Equal(null, p.ProbePackScreen.OpenWorldContainer(house2CrateId),
                        $"opened second household porch crate '{house2CrateId}' in PackScreen");
                    if (p.ProbePackScreen.Search.OnOwn)
                        p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
                    string? unseenTakeSubmit = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
                    Check.Equal(null, unseenTakeSubmit, "unseen PackScreen Take from household porch crate submitted Pending (#13417)");
                    Check.That(p.ProbePackScreen.HasPendingWorldUse, "unseen PackScreen Take is live Pending before world ticks (#13417)");
                    Check.Equal(bandagesBeforeCrate, p.ProbeInventory.Count(ItemCatalog.Bandage),
                        "zero synchronous transfer before world ticks (#13417)");
                });

                for (int i = 0; i < 45; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(!p.ProbePackScreen.HasPendingWorldUse
                        && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Finished },
                        $"unseen PackScreen Take from household porch crate settled Finished (outcome={p.ProbePackScreen.LastWorldUseOutcome})");

                    // Find the marked Bandage slot in pack (verifies PackScreen applied household ownership mark!)
                    int markedBandageSlot = p.ProbeInventory.Held()
                        .FirstOrDefault(s => s.Item == ItemCatalog.Bandage
                            && string.Equals(p.ProbeHoldings.Marks.Of(new StackPlace(p.ProbeHoldings.Pack.Owner, InventorySlots.Stack(s.Slot))).Of.Group, house2Group, StringComparison.Ordinal))
                        .Slot;
                    Check.That(p.ProbeInventory.Held().Any(s => s.Slot == markedBandageSlot && s.Item == ItemCatalog.Bandage
                            && string.Equals(p.ProbeHoldings.Marks.Of(new StackPlace(p.ProbeHoldings.Pack.Owner, InventorySlots.Stack(s.Slot))).Of.Group, house2Group, StringComparison.Ordinal)),
                        "unseen PackScreen Take applied household ownership mark to stolen Bandage (#13273 R13273-4)");

                    int bandagesWithStolen = p.ProbeInventory.Count(ItemCatalog.Bandage);
                    // Put the marked Bandage back into house #1's porch crate via TransferToContainer (UseBridge Put) -> clears mark and restores crate!
                    (int putMoved, string putMsg) = p.ProbeThings.TransferToContainer(house2CrateId, markedBandageSlot, ItemCatalog.Bandage, 1);
                    Check.Equal(1, putMoved, $"returned stolen Bandage to second household porch crate via TransferToContainer ({putMsg})");
                    Check.Equal(bandagesWithStolen - 1, p.ProbeInventory.Count(ItemCatalog.Bandage),
                        "Bandage returned from player pack into second household porch crate");
                    p.ProbePackScreen.Close();

                    // Bring bystanders & second household resident back outdoors so resident:<shortHex> offers "give"!
                    TownPeopleSim people = p.ProbeTownPeople!;
                    for (int i = 0; i < quietedBystanders.Count; i++)
                        people.EndErrand(quietedBystanders[i], "r3-quiet-house");
                    if (quietedBystanders.Count > 0)
                        p.ProbeConditions.Pass(10d, save: false);
                });

                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    TownPeopleSim people = p.ProbeTownPeople!;
                    ActiveTownPersonSnapshot residentOutdoors = people.AllPeople().First(s => s.Person.Id == house2Resident.Id);
                    Check.That(residentOutdoors.State is TownPersonState.Anchored or TownPersonState.Walking,
                        $"second household resident '{house2Resident.FullName}' is outdoors (state={residentOutdoors.State})");

                    // Walk right up to house #1's live resident at an unobstructed spot so SyncLiveWorldThings exposes resident:<shortHex>!
                    Vector3 rFwd = new(MathF.Sin(residentOutdoors.YawRadians), 0f, MathF.Cos(residentOutdoors.YawRadians));
                    Vector3 rRight = new(rFwd.Z, 0f, -rFwd.X);
                    Vector3 rTargetLocal = p.ProbeFrame.ToLocal(residentOutdoors.WorldPos) + (Vector3.UnitY * 0.95f);
                    Vector3 standNear = residentOutdoors.WorldPos + (rFwd * 1.35f);
                    double standNearY = Math.Max(residentOutdoors.WorldPos.Y, p.ProbeTerrain.GroundAt(standNear.X, standNear.Z)) + 0.05d;
                    foreach (Vector3 dir in new[] { rFwd, -rFwd, rRight, -rRight })
                    {
                        Vector3 cand = residentOutdoors.WorldPos + (dir * 1.35f);
                        double cy = Math.Max(residentOutdoors.WorldPos.Y, p.ProbeTerrain.GroundAt(cand.X, cand.Z)) + 0.05d;
                        Vector3 candEyeLocal = p.ProbeFrame.ToLocal(cand.X, cy + 1.62d, cand.Z);
                        if (!p.ProbeBarriers.Stops(Reaching.Hand, candEyeLocal, rTargetLocal))
                        {
                            standNear = cand;
                            standNearY = cy;
                            break;
                        }
                    }
                    p.ProbePlayer.Teleport(standNear.X, standNearY, standNear.Z);
                });

                for (int i = 0; i < 6; i++) harness.Update();

                harness.Call(p =>
                {
                    string residentThingId = $"resident:{house2Resident.Id.ShortHex}";
                    ActorId house2ResidentActor = p.ProbeThings.KnowOrigin(TownFolk.OriginOf(house2Resident));
                    bool hasResidentTarget = p.ProbeThings.Things.TryGet(residentThingId, out Usable residentUsable);
                    Check.That(hasResidentTarget,
                        $"SyncLiveWorldThings exposed live household resident return target '{residentThingId}' (#13273 R13273-3)");
                    if (hasResidentTarget)
                    {
                        List<Use> offers = [];
                        p.ProbeThings.Uses.Of(p.ProbeThings.PlayerActor, in residentUsable, offers);
                        Check.That(offers.Any(u => string.Equals(u.Verb.Name, WanderingTaking.GiveBackVerb.Name, StringComparison.Ordinal)),
                            $"household resident '{residentThingId}' offers 'give' verb (offers=[{string.Join(", ", offers.Select(o => o.Verb.Name))}])");
                    }

                    int crateRationsBefore = p.ProbeThings.TryGetContainerInfo(house2CrateId, out WorldThingsModule.WorldContainerInfo crateBefore)
                        ? crateBefore.Items.Where(i => i.Item == ItemCatalog.Ration).Sum(i => i.Count)
                        : 0;

                    string giveOutcome = p.ProbeThings.UseThing(residentThingId, WanderingTaking.GiveBackVerb.Name);
                    Check.That(!giveOutcome.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                        $"handed stolen loose ration back to household resident '{house2Resident.FullName}' ({giveOutcome})");
                    Check.That(!p.ProbeThings.HasClaimedPackItemsFor(house2ResidentActor),
                        "stolen household ration mark cleared after returning to household resident (#13273 R13273-3)");
                    Check.Equal(crateRationsBefore + 1,
                        p.ProbeThings.TryGetContainerInfo(house2CrateId, out WorldThingsModule.WorldContainerInfo crateAfter)
                            ? crateAfter.Items.Where(i => i.Item == ItemCatalog.Ration).Sum(i => i.Count)
                            : -1,
                        "returned household ration routed cleanly into house #1's household crate");

                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> residentDeeds = [];
                    noticing.Knowledge.OfMatter(house2ResidentHolder, matter, noticing.ClockNow, residentDeeds);
                    Check.That(residentDeeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("returned", StringComparison.Ordinal)),
                        $"household resident '{house2Resident.FullName}' recorded genuine 'returned' deed in WanderingNoticingModule.Knowledge (#13273 R13273-3)");

                    Check.That(p.ProbeFlushExpeditionSaves(), "flushed expedition saves after town revisit, PackScreen checks, and household return");
                });
            }

            // 5. Reload in a brand-new ProductHarness and enter the town again -> shop stock, seeded goods, and told deed all survive!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: TownWorldMetres, includePeopleMeshes: false))
            {
                reloaded.Call(p =>
                {
                    TownSite? site = p.ProbeStandGeneratedTown(x: TownX, z: TownZ);
                    Check.That(site is not null && string.Equals(site.Key, targetTownKey, StringComparison.Ordinal), $"stood '{targetTownKey}' on reload");
                    (double ax, double az) = site!.Arrival;
                    p.ProbePlayer.Teleport(ax, p.ProbeTerrain.GroundAt(ax, az), az);
                });
                for (int i = 0; i < 20; i++) reloaded.Update();

                reloaded.Call(p =>
                {
                    Check.That(p.ProbeThings.HasSeededTown(targetTownKey),
                        "SeededTowns marker persisted across full expedition reload");
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo reloadedShelf)
                        && reloadedShelf.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count) == expectedStockAfterBuy,
                        "reloaded generated town preserves exact shop shelf stock without resetting (#13273 R13273-2)");
                    Check.Equal(1, p.ProbeThings.Carrying.Read().Objects.Count(o => o.Id == innCrateId),
                        "reloaded generated town keeps single persisted inn crate without respawning duplicates");
                    Check.That(p.ProbeThings.TryGetContainerInfo(houseThingId, out _),
                        "reloaded generated town preserves seeded household supply");

                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> reloadedOwnerDeeds = [];
                    noticing.Knowledge.OfMatter(ownerHolderId, matter, noticing.ClockNow, reloadedOwnerDeeds);
                    Check.That(reloadedOwnerDeeds.Any(l =>
                            l.How == How.Told
                            && string.Equals(l.From, witnessHolderId, StringComparison.Ordinal)
                            && Uniforms.IsDeed(l.Account)
                            && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        "innkeeper's How.Told deed persisted cleanly across full expedition reload (#13273 R13273-1)");
                });
            }
        }
        finally
        {
            if (Directory.Exists(saveDir))
                Directory.Delete(saveDir, recursive: true);
        }
    }

    /// <summary>
    /// End-to-end product reload regression for <c>#13417 R13417-1</c>: saving mid-take against a live
    /// trade-backed <c>shop-shelf:*</c> counter in a generated town and continuing in a fresh
    /// <see cref="CraftSurviveProduct"/> session must defer UseBridge restore past the early pre-placement
    /// use-key sync and <c>WorldThingsModule.Update</c> until <c>FollowTowns</c> and post-placement
    /// <c>SyncLiveWorldThings</c> bind the trade shelf, retaining progress and completing once without
    /// duplicating stock or firing duplicate witness <c>Began</c> deeds.
    /// </summary>
    internal static void ShopShelfPendingTakeSurvivesFullProductReload()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-taking-shelf-reload-").FullName;
        try
        {
            string targetTownKey = string.Empty;
            string shopService = string.Empty;
            string shelfThingId = string.Empty;
            CatalogItem takenItem = ItemCatalog.Ration;
            int playerBefore = 0;
            int shelfBefore = 0;
            long pendingId = 0L;
            float progressBeforeSave = 0f;
            string keeperHolderId = string.Empty;
            int beganDeedsBeforeSave = 0;

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: TownWorldMetres, includePeopleMeshes: false))
            {
                TownSite site = StandGeneratedTownAtMidday(harness, out PlacedService shopPlace);
                targetTownKey = site.Key;
                shopService = shopPlace.Service;
                string shopGroup = WanderingTradeModule.ShopKeyFor(site.Key, shopService);
                shelfThingId = $"shop-shelf:{shopGroup}";

                harness.Call(p =>
                {
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo shelfInfo)
                        && shelfInfo.Items.Count > 0,
                        $"generated town bound trade-backed counter '{shelfThingId}'");
                    ActiveTownPersonSnapshot keeperSnap = p.ProbeTownPeople!.AllPeople()
                        .First(person => string.Equals(person.Person.Work?.Service, shopService, StringComparison.Ordinal)
                            && person.State is TownPersonState.Anchored or TownPersonState.Walking);
                    keeperHolderId = WanderingNoticingIds.PersonHolderId(keeperSnap.Person.Id);

                    Vector3 forward = ServiceForward(shopPlace.Turn);
                    double standX = shelfInfo.WorldX + (forward.X * 1.15d);
                    double standZ = shelfInfo.WorldZ + (forward.Z * 1.15d);
                    p.ProbePlayer.Teleport(standX, p.ProbeTerrain.GroundAt(standX, standZ), standZ);
                });

                for (int i = 0; i < 6; i++) harness.Update();

                harness.Call(p =>
                {
                    p.ProbeThings.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo shelfInfo)
                        && shelfInfo.Items.Count > 0,
                        "trade-backed shop shelf available after stepping up to counter");
                    takenItem = shelfInfo.Items[0].Item;
                    shelfBefore = shelfInfo.Items.Where(i => i.Item == takenItem).Sum(i => i.Count);
                    playerBefore = p.ProbeInventory.Count(takenItem);
                    Check.That(shelfBefore >= 1, $"shop counter stocks at least 1 {takenItem.Code} (found {shelfBefore})");

                    UseOutcome submitted = p.ProbeThings.SubmitContainerTake(shelfThingId, takenItem, 1);
                    Check.Equal(UseStatus.Pending, submitted.Status, "trade-backed shop-shelf:* take entered Pending");
                    pendingId = submitted.Id;
                });

                // Step ~0.2 s (12 frames at 60 Hz) so progress is mid-flight, then save!
                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(p.ProbeThings.Bridge.TryGet(pendingId, out UseOutcome mid) && mid.Status == UseStatus.Pending,
                        $"shop-shelf:* take still Pending before save ({mid})");
                    Check.That(p.ProbeThings.Bridge.TryGetProgress(pendingId, out progressBeforeSave, out float takesBefore)
                        && progressBeforeSave >= 0.12f && progressBeforeSave < takesBefore,
                        $"shop-shelf:* take recorded mid-action progress before save ({progressBeforeSave}/{takesBefore})");

                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                    List<Learned> deeds = [];
                    noticing.Knowledge.OfMatter(keeperHolderId, matter, noticing.ClockNow, deeds);
                    beganDeedsBeforeSave = deeds.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal));

                    Check.That(p.ProbeFlushExpeditionSaves(), "flushed expedition saves mid-take on trade-backed shop-shelf:*");
                });
            }

            // Fresh world session reload: do NOT teleport — resume right at the saved counter position!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: TownWorldMetres, includePeopleMeshes: false))
            {
                reloaded.Call(p =>
                {
                    p.ProbeThings.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                    Check.That(p.ProbeThings.HasPendingRestoredUseBridge,
                        "fresh reloaded session starts with deferred restored UseBridgeState before town sync");
                    p.ProbeStandGeneratedTown(x: TownX, z: TownZ);
                });

                // Frame 1 executes early OnUseKeyStep -> FollowTowns -> WorldThingsModule.Update -> post-placement SyncLiveWorldThings -> RefreshGaze.
                bool resumedVerified = false;
                for (int frameIdx = 1; frameIdx <= 12 && !resumedVerified; frameIdx++)
                {
                    reloaded.Update();
                    reloaded.Call(p =>
                    {
                        if (p.ProbeThings.HasPendingRestoredUseBridge)
                            return;

                        Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out _),
                            $"reloaded town bound live trade shelf '{shelfThingId}' before UseBridge flush");
                        Check.That(p.ProbeThings.Bridge.TryGet(pendingId, out UseOutcome resumed)
                            && resumed.Status == UseStatus.Pending,
                            $"reloaded trade-backed shop-shelf:* take resumed Pending instead of BrokeOff ({resumed})");
                        Check.That(p.ProbeThings.Bridge.TryGetProgress(pendingId, out float resumedInto, out float resumedTakes)
                            && resumedInto >= progressBeforeSave - 0.02f && resumedInto < resumedTakes,
                            $"reloaded trade-backed shop-shelf:* take retained elapsed progress ({resumedInto}/{resumedTakes} vs {progressBeforeSave})");

                        WanderingNoticingModule noticing = p.ProbeNoticing!;
                        string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                        List<Learned> deedsAfterResume = [];
                        noticing.Knowledge.OfMatter(keeperHolderId, matter, noticing.ClockNow, deedsAfterResume);
                        Check.Equal(beganDeedsBeforeSave,
                            deedsAfterResume.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal)),
                            "reloaded trade-backed shop-shelf:* take fired ZERO duplicate 'reached for' deeds");
                        resumedVerified = true;
                    });
                }

                Check.That(resumedVerified, "reloaded trade-backed shop-shelf:* take resumed Pending once town shelf bound");

                // Establish a clean FlushExpeditionSaves baseline while the resumed take is still pending (#13417 R13417-2).
                reloaded.Call(p =>
                {
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "FlushExpeditionSaves succeeded while resumed shop-shelf:* take is still pending (#13417 R13417-2)");
                });

                // Advance remaining frames for the resumed take to complete once.
                for (int i = 0; i < 45; i++) reloaded.Update();

                reloaded.Call(p =>
                {
                    Check.That(p.ProbeThings.Bridge.TryGet(pendingId, out UseOutcome finished)
                        && finished.Status == UseStatus.Finished,
                        $"reloaded trade-backed shop-shelf:* take completed cleanly ({finished})");
                    Check.Equal(1, WorldThingsModule.CountOutcomeMoved(finished),
                        "reloaded trade-backed shop-shelf:* take moved exactly 1 item once");
                    Check.Equal(playerBefore + 1, p.ProbeInventory.Count(takenItem),
                        "player pack gained exact taken item once across full product reload");
                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo shelfAfter)
                        && shelfAfter.Items.Where(i => i.Item == takenItem).Sum(i => i.Count) == shelfBefore - 1,
                        "world shop-shelf:* stock reflects exact single deduction with zero duplication");
                    TownSite? liveSite = p.ProbeTownPresence?.Site;
                    Check.That(liveSite is not null && string.Equals(liveSite.Key, targetTownKey, StringComparison.Ordinal),
                        $"reloaded session standing in saved town '{targetTownKey}'");
                    Check.Equal(shelfBefore - 1,
                        p.ProbeTrade.TryGetShopInfo(liveSite!, shopService, out ShopCounterInfo shopAfter)
                            ? shopAfter.Items.Where(i => i.Item == takenItem).Sum(i => i.Count)
                            : -1,
                        "WanderingTradeModule shop stock matches world shelf deduction with zero duplication");

                    // FlushExpeditionSaves after completion with no unrelated world-thing edits must clear WorldUseBridge on disk (#13417 R13417-2).
                    Check.Equal(0, p.ProbeThings.Bridge.PendingCount,
                        "Bridge.PendingCount returned to 0 after restored shop-shelf:* take finished");
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "FlushExpeditionSaves persists cleared WorldUseBridge after restored shop-shelf:* take finishes (#13417 R13417-2)");
                });
            }

            // Second reload at the same stocked counter must NOT repeat the completed take (#13417 R13417-2).
            using (ProductHarness secondReload = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: TownWorldMetres, includePeopleMeshes: false))
            {
                secondReload.Call(p =>
                {
                    Check.That(!p.ProbeThings.HasPendingRestoredUseBridge,
                        "second reload after completion + FlushExpeditionSaves has NO deferred pending UseBridge entry (#13417 R13417-2)");
                    Check.Equal(0, p.ProbeThings.Bridge.PendingCount,
                        "second reload starts with zero pending bridge entries (#13417 R13417-2)");
                    p.ProbeStandGeneratedTown(x: TownX, z: TownZ);
                });

                for (int i = 0; i < 45; i++) secondReload.Update();

                secondReload.Call(p =>
                {
                    Check.Equal(0, p.ProbeThings.Bridge.PendingCount,
                        "second reload keeps zero pending bridge entries after stepping at same counter (#13417 R13417-2)");
                    Check.That(!p.ProbeThings.Bridge.TryGet(pendingId, out _),
                        "completed shop-shelf:* take id is not resurrected on second reload (#13417 R13417-2)");
                    Check.Equal(playerBefore + 1, p.ProbeInventory.Count(takenItem),
                        "second reload at same stocked counter does NOT repeat the completed take (#13417 R13417-2)");
                    TownSite? liveSite = p.ProbeTownPresence?.Site;
                    Check.Equal(shelfBefore - 1,
                        liveSite is not null && p.ProbeTrade.TryGetShopInfo(liveSite, shopService, out ShopCounterInfo shopAfter)
                            ? shopAfter.Items.Where(i => i.Item == takenItem).Sum(i => i.Count)
                            : -1,
                        "second reload keeps WanderingTradeModule shop stock untouched (#13417 R13417-2)");
                });
            }
        }
        finally
        {
            if (Directory.Exists(saveDir))
                Directory.Delete(saveDir, recursive: true);
        }
    }

    private static TownSite StandGeneratedTownAtMidday(ProductHarness harness, out PlacedService shopPlace)
    {
        TownSite? chosen = null;
        PlacedService? foundShop = null;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
            p.ProbeConditions.SetHour(10.0d);

            // Stand our deterministic generated port town on the fast regional world (real TownSite, TownPeopleSim, Trade & Things!).
            chosen = p.ProbeStandGeneratedTown(x: TownX, z: TownZ);
            Check.That(chosen is not null && chosen.ServiceNames.Keys.Any(TradeCatalog.IsShopService) && chosen.ServiceNames.ContainsKey("inn"),
                "located a generated town with both a shop service and an inn");
            (double ax, double az) = chosen!.Arrival;
            p.ProbePlayer.Teleport(ax, p.ProbeTerrain.GroundAt(ax, az), az);
        });

        for (int i = 0; i < 40; i++)
        {
            harness.Update();
            bool ready = false;
            harness.Call(p =>
            {
                if (p.ProbeTownPresence?.Site is TownSite stood
                    && string.Equals(stood.Key, chosen!.Key, StringComparison.Ordinal)
                    && p.ProbeTownPeople?.ActiveSite == stood
                    && p.ProbeTownPeople.OutdoorsCount >= 2)
                {
                    foundShop = p.ProbeTownPresence.Services.FirstOrDefault(s => TradeCatalog.IsShopService(s.Service));
                    ready = foundShop is not null;
                }
            });
            if (ready && i >= 8) break;
        }

        Check.That(chosen is not null && foundShop is not null, "generated town stood with active residents and shop counter");
        shopPlace = foundShop!;
        return chosen!;
    }

    private static Vector3 ServiceForward(Quaternion turn)
    {
        if (turn == default) turn = Quaternion.Identity;
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, turn);
        fwd.Y = 0f;
        return fwd.LengthSquared() > 1e-6f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
    }

    private static ProductInputEvent PackPayload(object body) => new()
    {
        Kind = InputEventKind.DirectProductPayload,
        ValueKind = InputValueKind.ProductPayload,
        Intent = Encoding.UTF8.GetBytes("worlds.pack"),
        PayloadContract = Encoding.UTF8.GetBytes("worlds.pack.v1"),
        PayloadData = JsonSerializer.SerializeToUtf8Bytes(body),
    };

    private static string ShortTownTagForTest(string townKey)
    {
        uint hash = 2166136261U;
        for (int i = 0; i < townKey.Length; i++)
            hash = (hash ^ townKey[i]) * 16777619U;
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
