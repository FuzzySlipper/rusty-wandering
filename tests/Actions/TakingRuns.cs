using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Actors;
using RustyWorlds.Between;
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
    private static readonly Lazy<WorldMap> ContinentalWorld = new(() =>
        WorldMapGenerator.Generate(new TerrainConfiguration(TerrainConstants.DefaultSeed, MapScale.DefaultContinentalSize)));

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

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false, prebuiltMap: ContinentalWorld.Value, includePeopleMeshes: true))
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
                    Check.That(p.ProbeThings.TryGetContainerInfo(stallGoodId, out _),
                        $"normal town load seeded unattended shop good '{stallGoodId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(innCrateId, out _)
                        && string.Equals(p.ProbeThings.Ownership.Of(innCrateId).Group, WanderingTradeModule.InnGroupFor(site.Key), StringComparison.Ordinal),
                        $"normal town load seeded owned inn crate '{innCrateId}'");
                    Check.That(p.ProbeThings.TryGetContainerInfo(houseThingId, out _)
                        && (p.ProbeThings.Ownership.Of(houseThingId).Group?.Contains("/house/", StringComparison.Ordinal) ?? false),
                        $"normal town load seeded owned household supply '{houseThingId}'");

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

                    // 3. Mutate the live shop shelf legitimately (buy 1 item), verify world shelf reflects it immediately,
                    //    leave town past TownPresence.ReachMetres so town unloads, and revisit to confirm stock preservation.
                    p.ProbeTrade.SetPurseCopper(5_000UL);
                    TradeOutcome bought = p.ProbeTrade.Buy(site, shopService, boughtItem, 1);
                    Check.That(bought.Succeeded, $"legitimate purchase from live shop succeeded ({bought.Message})");
                    expectedStockAfterBuy = shelfCountBefore - 1;

                    Check.That(p.ProbeThings.TryGetContainerInfo(shelfThingId, out WorldThingsModule.WorldContainerInfo liveAfterBuy)
                        && liveAfterBuy.Items.Where(i => i.Item == boughtItem).Sum(i => i.Count) == expectedStockAfterBuy,
                        "world counter target immediately reflects WanderingTradeModule purchase on shared ShelfContainer");

                    double farX = site.Frame.X + 950d;
                    double farZ = site.Frame.Z + 950d;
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

                // Pick a live outdoors resident with a clear unobstructed street path from our current spot to a point
                // > 4.2 m from the inn crate inside that resident's unobstructed line of sight!
                Vector3 carryDest = default;
                Vector3 startFeet = default;
                double walkYaw = 0d;
                harness.Call(p =>
                {
                    startFeet = p.ProbePlayer.WorldFeetPosition;
                    Vector3 startEyeLocal = p.ProbeFrame.ToLocal(startFeet) + (Vector3.UnitY * 1.55f);
                    Vector3 startMidLocal = p.ProbeFrame.ToLocal(startFeet) + (Vector3.UnitY * 0.95f);

                    ActiveTownPersonSnapshot? chosenWitness = null;
                    Vector3 chosenDest = default;
                    float bestDist = float.MaxValue;

                    foreach (ActiveTownPersonSnapshot cand in p.ProbeTownPeople!.AllPeople())
                    {
                        if (cand.Person.Id == ownerPerson.Id) continue;
                        if (cand.State is not (TownPersonState.Anchored or TownPersonState.Walking)) continue;
                        Vector3 wForward = new(MathF.Sin(cand.YawRadians), 0f, MathF.Cos(cand.YawRadians));
                        Vector3 wEyeLocal = p.ProbeFrame.ToLocal(cand.WorldPos) + (Vector3.UnitY * MathF.Max(1.3f, (float)cand.Person.Look.HeightMetres * 0.9f));

                        foreach (float ahead in new[] { 2.2f, 3.2f, 4.4f })
                        {
                            Vector3 pt = cand.WorldPos + (wForward * ahead);
                            float fromCrate = Vector3.Distance(pt, crateStart);
                            if (fromCrate < 4.2f) continue;
                            float walkDist = Vector3.Distance(startFeet, pt);
                            if (walkDist >= bestDist) continue;
                            float gy = p.ProbeTerrain.GroundAt(pt.X, pt.Z);
                            Vector3 ptWorld = new(pt.X, gy, pt.Z);
                            Vector3 ptEyeLocal = p.ProbeFrame.ToLocal(ptWorld) + (Vector3.UnitY * 1.55f);
                            Vector3 ptMidLocal = p.ProbeFrame.ToLocal(ptWorld) + (Vector3.UnitY * 0.95f);
                            if (p.ProbeBarriers.Stops(Reaching.Look, wEyeLocal, ptEyeLocal)) continue;
                            if (p.ProbeBarriers.Stops(Reaching.Body, startMidLocal, ptMidLocal)) continue;
                            if (p.ProbeBarriers.Stops(Reaching.Hand, startEyeLocal, ptEyeLocal)) continue;

                            bestDist = walkDist;
                            chosenWitness = cand;
                            chosenDest = ptWorld;
                        }
                    }

                    if (chosenWitness is ActiveTownPersonSnapshot picked)
                    {
                        witnessPerson = picked.Person;
                        carryDest = chosenDest;
                    }
                    else
                    {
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
                for (int stepIdx = 1; stepIdx <= walkSteps; stepIdx++)
                {
                    float t = (float)stepIdx / walkSteps;
                    bool alreadySeen = false;
                    harness.Call(p =>
                    {
                        double x = startFeet.X + ((carryDest.X - startFeet.X) * t);
                        double z = startFeet.Z + ((carryDest.Z - startFeet.Z) * t);
                        double gy = p.ProbeTerrain.GroundAt(x, z);
                        p.ProbePlayer.Teleport(x, gy + 0.05d, z);
                        p.ProbePlayer.LookTo(walkYaw, 0d);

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
                                alreadySeen = true;
                                break;
                            }
                        }
                    });
                    harness.Update();
                    harness.Update();
                    if (alreadySeen) break;
                }

                witnessHolderId = WanderingNoticingIds.PersonHolderId(witnessPerson.Id);

                harness.Call(p =>
                {
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);

                    List<Learned> witnessDeeds = [];
                    noticing.Knowledge.OfMatter(witnessHolderId, matter, noticing.ClockNow, witnessDeeds);
                    Check.That(witnessDeeds.Any(l => l.How == How.Saw && Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                        $"live outdoors resident '{witnessPerson.FullName}' witnessed the inn crate carry-off (How.Saw)");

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
                    Check.That(p.ProbeFlushExpeditionSaves(), "flushed expedition saves after town revisit and live witness reporting");
                });
            }

            // 5. Reload in a brand-new ProductHarness and enter the town again -> shop stock, seeded goods, and told deed all survive!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false, includePeopleMeshes: true))
            {
                reloaded.Call(p =>
                {
                    TownSite? site = p.ProbeEnsureTownStood(targetTownKey);
                    Check.That(site is not null, $"stood '{targetTownKey}' on reload");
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

    private static TownSite StandGeneratedTownAtMidday(ProductHarness harness, out PlacedService shopPlace)
    {
        TownSite? chosen = null;
        PlacedService? foundShop = null;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
            p.ProbeConditions.SetHour(10.0d);

            // Start with the already-stood port town (or first walked settlement with both a trade shop and an inn).
            foreach (TownSite stood in p.ProbeTownSites)
            {
                if (stood.ServiceNames.Keys.Any(TradeCatalog.IsShopService) && stood.ServiceNames.ContainsKey("inn"))
                {
                    chosen = stood;
                    break;
                }
            }
            if (chosen is null)
            {
                foreach (string key in p.ProbeWalkedTownKeys)
                {
                    TownSite? candidate = p.ProbeEnsureTownStood(key);
                    if (candidate is null) continue;
                    if (candidate.ServiceNames.Keys.Any(TradeCatalog.IsShopService) && candidate.ServiceNames.ContainsKey("inn"))
                    {
                        chosen = candidate;
                        break;
                    }
                }
            }
            Check.That(chosen is not null, "located a generated town with both a shop service and an inn");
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

    private static string ShortTownTagForTest(string townKey)
    {
        uint hash = 2166136261U;
        for (int i = 0; i < townKey.Length; i++)
            hash = (hash ^ townKey[i]) * 16777619U;
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
