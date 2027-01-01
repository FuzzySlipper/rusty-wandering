using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game;

/// <summary>
/// Towns in the expedition (#9895; Patch, 2026-12-05: walkable, #11405). Each settlement's town stands beside its water and is
/// walked into like anywhere else: its pieces collide, and a map journey to it, or a new game at the port, ends at its arrival
/// point. Facing a keeper at their door within reach, the use key opens their conversation; talking costs no time and Back
/// returns the traveller to walking where they stand. A service's real action (a meal, a rest, supplies) goes through the
/// survival and inventory owners. A game saved in a town resumes there.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>A town counts as wet when this much falls, or when the traveller arrives this soaked.</summary>
    private const double WetPrecipitation = .2, SoakedWetness = .5;

    /// <summary>How far about a town's seat (m) no creature is placed: a town is a sanctuary.</summary>
    private const double SanctuaryMetres = 160;

    /// <summary>
    /// How far ahead of the traveller (m) a walked place's town is stood (#11514): past the reach the nearest town is drawn from
    /// (<see cref="TownPresence.ReachMetres"/>), so it is ready before it is drawn; and how far the traveller moves before the
    /// places about them are looked at again.
    /// </summary>
    private const double TownLookaheadMetres = 1500, TownLookStepMetres = 64;


    private const string NoTownHere = "No town by that name in this world.";
    private const string LeaveTownFirst = "Finish talking before changing the expedition.";
    /// <summary>How far in front of a door (m) the traveller is stood to talk to its keeper (debug assistance).</summary>
    private const double DoorstepMetres = 2.2;

    private static readonly byte[] TownContractUtf8 = Encoding.UTF8.GetBytes(TownContract);
    private const string TownContract = "craftsurvive.town.action.v1";

    private readonly TownContent townContent;
    private TownDevelopmentStore townDevelopment = null!;
    private readonly TownModule town;
    private TownPresence? townPresence;
    private TownSite[] townSites = [];
    private Settlements.WalkedPlaces walkedPlaces = Settlements.WalkedPlaces.None;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WalkedPlace, byte> townsAsked = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(int World, TownSite Site)> townsStood = new();
    private int pendingTownStands;
    private bool townsFollowedOnce;
    private int townWorld;
    private (double X, double Z)? townsLookedFrom;
    private readonly TownCollision townCollision;
    private ulong townCollided;
    private (TownSite Site, int FateChanges, bool PeopleActive, int AttendanceRevision)? countersSeen;

    /// <summary>
    /// This world's walked places (#11452, #11453), each stood as a town when the traveller first comes near it (#11514), and the
    /// sea port's stood before the player stands anywhere: a new expedition starts at its arrival point.
    /// </summary>
    private void LocateTowns()
    {
        townWorld++;
        townsAsked.Clear();
        townsStood.Clear();
        townsLookedFrom = null;
        townsFollowedOnce = false;
        townSites = [];
        walkedPlaces = Settlements.Walking(worlds.Current.Map);
        if (walkedPlaces.All.FirstOrDefault(place => place.Site.Kind == SettlementKind.Port) is WalkedPlace port) StandTown(port);
    }

    /// <summary>
    /// A walked place's town stood now, on this thread (the sea port, and the debug commands that name a town): seated first if it
    /// was not, which reads the region tiles about it. None where it is passed over or the library lays it no plan.
    /// </summary>
    private TownSite? StandTown(WalkedPlace place)
    {
        if (townSites.FirstOrDefault(site => site.Key == place.Site.Key) is TownSite known) return known;
        townsAsked.TryAdd(place, 0);
        if (!place.Stands || TownSite.For(place.Seated, townContent, TownGroundAt, WaterDepthAt, townDevelopment.For(place.Site.Key)) is not TownSite stood) return null;
        townSites = [.. townSites, stood];
        return stood;
    }

    /// <summary>
    /// Stands the towns of the walked places about the traveller (#11514), each seated and laid off the update and taken in here
    /// once ready, so the nearest is stood before it is drawn and a world's start waits on none but the port's.
    /// </summary>
    private void StandTownsNear(double x, double z)
    {
        while (townsStood.TryDequeue(out (int World, TownSite Site) ready))
            if (ready.World == townWorld && townSites.All(site => site.Key != ready.Site.Key)) townSites = [.. townSites, ready.Site];
        if (townsLookedFrom is (double lx, double lz) && ((lx - x) * (lx - x)) + ((lz - z) * (lz - z)) < TownLookStepMetres * TownLookStepMetres) return;
        townsLookedFrom = (x, z);
        int world = townWorld;
        foreach (WalkedPlace place in walkedPlaces.Within(x, z, TownLookaheadMetres))
        {
            if (!townsAsked.TryAdd(place, 0)) continue;
            Interlocked.Increment(ref pendingTownStands);
            _ = Task.Run(() =>
            {
                try
                {
                    MapRegions.Carrying(true, () =>
                    {
                        if (place.Stands && TownSite.For(place.Seated, townContent, TownGroundAt, WaterDepthAt, townDevelopment.For(place.Site.Key)) is TownSite stood)
                            townsStood.Enqueue((world, stood));
                        return 0;
                    });
                }
                finally
                {
                    Interlocked.Decrement(ref pendingTownStands);
                }
            });
        }
    }

    /// <summary>Every walked place's town, all stood now on this thread (the world export, debug assistance).</summary>
    private IReadOnlyList<TownSite> EveryTown()
    {
        if (!worldBuilt) return [];
        _ = Settlements.WalkedPlaces.Seat(walkedPlaces.All);
        foreach (WalkedPlace place in walkedPlaces.All) StandTown(place);
        return [.. walkedPlaces.All.Select(place => townSites.FirstOrDefault(site => site.Key == place.Site.Key)).OfType<TownSite>()];
    }

    /// <summary>
    /// Towns stand on the recipe's continuous ground, which the drawn surface follows wherever it has
    /// streamed in yet, so a town placed from afar does not float or sink once its ground arrives.
    /// </summary>
    private double TownGroundAt(double x, double z) =>
        terrain.Recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + GroundTopFace;

    /// <summary>The water's depth over the walked ground at a point (m; negative on land): where a town's piers can reach (#10004).</summary>
    private double WaterDepthAt(double x, double z)
    {
        long column = (long)Math.Floor(x), row = (long)Math.Floor(z);
        return terrain.Recipe.WaterSurfaceAt(column, row) - terrain.Recipe.ContinuousHeightAt(column, row);
    }

    /// <summary>Where a new expedition starts: the sea port's arrival point, or the spawn column without one.</summary>
    private System.Numerics.Vector2 StartColumn() => townSites.FirstOrDefault(site => site.Port) is TownSite port
        ? new((float)port.Arrival.X, (float)port.Arrival.Z)
        : PlayerConstants.SpawnColumn;

    /// <summary>Stands this world's towns: the presence that draws the nearest, and their sanctuary.</summary>
    private void CreateTowns()
    {
        townPresence = new TownPresence(engine, townContent, frame, TownGroundAt);
        town.Blocked = TownBlocked;
        town.ConditionsNow = TownConditionsNow;
        town.KeeperName = (site, service) => (ResolveAttendingServiceKeeper(site, service) ?? ResolveServiceKeeper(site, service))?.FullName;
        town.IsServiceAttended = IsServiceKeeperAtCounter;
        town.ServiceClosedReason = ServiceClosedReason;
        town.HasPortrait = true;
        creatures.Sanctuary = (x, z) => townSites.Any(site =>
            ((site.Frame.X - x) * (site.Frame.X - x)) + ((site.Frame.Z - z) * (site.Frame.Z - z)) < SanctuaryMetres * SanctuaryMetres);
        // Herds neither make their home nor graze there (#10567).
        wildlife.Sanctuary = creatures.Sanctuary;
        CreateTownPeople();
    }

    /// <summary>Withdraws this world's towns; the caller publishes the empty snapshot and then disposes.</summary>
    private void ReleaseTowns()
    {
        ReleaseTownPeople();
        town.Back();
        townPresence?.Release();
        if (townPresence is not null) town.Stand(townPresence, frame);
        terrain.TownCollision = null;
        townCollided = 0;
        countersSeen = null;
        townGoodsSyncedSite = null;
        townGoodsSyncedRevision = 0;
        townsFollowedOnce = false;
    }

    private void DisposeTowns()
    {
        DisposeTownPeople();
        townPresence?.Dispose();
        townPresence = null;
        townSites = [];
        walkedPlaces = Settlements.WalkedPlaces.None;
        townsFollowedOnce = false;
        townWorld++;
    }

    /// <summary>The standing town's draw facts; none from a separate space.</summary>
    private AppearanceFact[] TownFacts() => player.InSeparateSpace || townPresence is null ? [] : townPresence.Facts;

    /// <summary>Whether the traveller stands on a town's grid, where its sounds are heard.</summary>
    private bool InTown()
    {
        if (!worldBuilt || player.InSeparateSpace || town.Site is not TownSite site) return false;
        System.Numerics.Vector3 feet = player.WorldFeetPosition;
        return site.Holds(feet.X, feet.Z);
    }

    /// <summary>
    /// The walking update's towns: the nearest stands in the world, collides and swings its signs, and the keeper the traveller
    /// faces within reach is offered.
    /// </summary>
    private void FollowTowns(double hostSeconds)
    {
        if (townPresence is null) return;
        System.Numerics.Vector3 feet = player.WorldFeetPosition;
        StandTownsNear(feet.X, feet.Z);
        townPresence.Follow(townSites, feet.X, feet.Z);
        townPresence.Advance(hostSeconds);
        town.Stand(townPresence, frame);
        SyncTownCounters();

        town.Aim(player.InSeparateSpace ? null : player.LocalEyePosition, player.AimForward);
        townsFollowedOnce = true;
    }

    /// <summary>
    /// Whether <see cref="FollowTowns"/> has run and no nearby walked-place standing task is still pending
    /// completion, so live trade shelves for the player's current spot can be considered fully synchronized (#13417).
    /// </summary>
    private bool TownPlacementReadyForReload =>
        townsFollowedOnce
        && Volatile.Read(ref pendingTownStands) == 0
        && townsStood.IsEmpty;

    /// <summary>
    /// Keeps <see cref="TownPresence.LeaveCounters"/> and walking collision synchronized with live keeper workpost
    /// attendance as well as town changes and knockdowns (#12612, #13114 R13114-1).
    /// </summary>
    private void SyncTownCounters()
    {
        if (townPresence is null) return;
        TownSite? here = townPresence.Site;
        bool peopleActive = here is not null && townPeople is not null && ReferenceEquals(townPeople.ActiveSite, here);
        int attendanceRevision = peopleActive ? townPeople!.AttendanceRevision : 0;
        (TownSite Site, int FateChanges, bool PeopleActive, int AttendanceRevision)? counters =
            here is not null && actors.Folk is TownFolk folk
                ? (here, folk.FateChanges, peopleActive, attendanceRevision)
                : null;
        if (counters != countersSeen)
        {
            countersSeen = counters;
            if (counters is not null)
                townPresence.LeaveCounters(service => !IsServiceKeeperAtCounter(counters.Value.Site, service));
        }

        if (townPresence.Revision != townCollided)
        {
            townCollided = townPresence.Revision;
            TownSolid[] solids = [.. townPresence.Solids];
            terrain.TownCollision = solids.Length == 0 ? null
                : (assets, vertices, triangles, instances) => townCollision.Add(solids, assets, vertices, triangles, instances);
        }
    }

    /// <summary>Talks to the keeper the traveller faces, for the use key; false when there is none.</summary>
    private bool TalkInTown() => worldBuilt && !player.InSeparateSpace && town.Talk() && OpenedTownTalk();

    /// <summary>A conversation opened: walking waits, held keys are let go, and the keeper turns to face the traveller at once (#12804).</summary>
    private bool OpenedTownTalk()
    {
        SyncControlFocus();
        player.ClearHoldsForFocusHandoff();
        SyncTownTalkTarget();
        SyncTownPeoplePresence();
        PublishAppearanceSnapshot();
        return true;
    }

    /// <summary>The conditions a visit answers to: the weather falling or the traveller soaked, the hour and the kind of place.</summary>
    private TownConditions TownConditionsNow(TownSite site) => new(
        sky.Look.Precipitation >= WetPrecipitation || survival.State.Wetness >= SoakedWetness, conditions.IsNight, site.Port);

    /// <summary>Plans a journey to a known place, as the map's place list does; a town's journey ends at its arrival point (#9895).</summary>
    private void PlanToPlace(string key)
    {
        if (KnownPlacesNow().FirstOrDefault(known => known.Key == key) is not { Key: not null } place)
            throw new FormatException("Choose a known place.");
        PlanTravel(TownArrival(place.Key) is (double ax, double az) ? new((float)ax, (float)az) : place.Position, place.Name);
    }

    /// <summary>The place-list journey, for the live check; reads where the plan ends.</summary>
    private string PlanToPlaceReadout(string key)
    {
        if (!mapOpen) return "refused: open the map first";
        try { PlanToPlace(key); }
        catch (FormatException refused) { return $"refused: {refused.Message}"; }
        string end = party?.Route is TravelRoute route ? string.Create(CultureInfo.InvariantCulture, $"end={route.Points[^1].X:F1},{route.Points[^1].Y:F1} | ") : "";
        return $"{end}{worldMessage} | {TravelReadout()}";
    }

    /// <summary>
    /// The arrival point of a town by its known-place key, for planning a journey there: a town not stood yet is stood now
    /// (#11514), so a journey ends at the same arrival whether or not the traveller has come near the town.
    /// </summary>
    private (double X, double Z)? TownArrival(string key) => townSites.FirstOrDefault(site => site.Key == key)?.Arrival
        ?? (walkedPlaces.All.FirstOrDefault(place => place.Site.Key == key) is WalkedPlace place ? StandTown(place)?.Arrival : null);

    /// <summary>The live reasons a service choice cannot be taken now.</summary>
    private string? TownBlocked(ServiceChoice choice) => choice.Action switch
    {
        "resupply" when ItemCatalog.TryFind(choice.Item, out CatalogItem item) && inventory.Count(item) >= choice.Allotment => choice.Full,
        _ => null,
    };

    /// <summary>Applies a service's real action through the expedition's owners and says what changed.</summary>
    private TownServiceOutcome ApplyTownService(TownServiceRequest request)
    {
        ServiceChoice choice = request.Choice;
        IReadOnlyDictionary<string, string> said = townContent.Outcomes;
        switch (choice.Action)
        {
            case "meal":
            {
                double before = survival.State.Satiety;
                survival.Eat(choice.Nourishment);
                holdings.SaveIfUnsaved();
                autosave?.Ask(Modules.World.ExpeditionAutosave.Town);
                return new(true, said["meal"].Replace("{food}", Change(before, survival.State.Satiety), StringComparison.Ordinal));
            }
            case "rest":
            {
                (int health, double food, double wet, double chill) before = (player.Vitals.State.Health, survival.State.Satiety,
                    survival.State.Wetness * 100, survival.State.Chill * 100);
                WorldTime start = conditions.Time;
                long refused = survival.RestsRefused;
                string result = conditions.IsNight ? survival.Rest(Meal) : survival.RestFor(choice.Hours / PlayHoursPerSecond, Meal);
                if (survival.RestsRefused != refused) return new(false, said["rest-refused"].Replace("{reason}", result, StringComparison.Ordinal));
                if (town.Site is TownSite innSite)
                    trade.RecordPaidInnAccess(innSite.Key, worldThings.PlayerActor);
                SaveJourney();
                double hours = (conditions.Time.Day - start.Day + conditions.Time.DayFraction - start.DayFraction) * 24;
                return new(true, said["rest"]
                    .Replace("{hours}", hours.ToString("F1", CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("{health}", $"{before.health} → {player.Vitals.State.Health}", StringComparison.Ordinal)
                    .Replace("{food}", Change(before.food, survival.State.Satiety), StringComparison.Ordinal)
                    .Replace("{wet}", Change(before.wet, survival.State.Wetness * 100), StringComparison.Ordinal)
                    .Replace("{chill}", Change(before.chill, survival.State.Chill * 100), StringComparison.Ordinal));
            }
            case "trade" when town.Site is TownSite tradeSite:
            {
                string tradeService = request.Service;
                town.Back();
                if (packScreen.OpenShop(tradeSite, tradeService, () => IsServiceKeeperAtCounter(tradeSite, tradeService), () => ServiceClosedReason(tradeSite, tradeService)) is null)
                {
                    RequestScreenOpen("pack");
                    return new(true, "");
                }

                return new(false, packScreen.LastSaid);
            }
            case "resupply" when ItemCatalog.TryFind(choice.Item, out CatalogItem item):
            {
                int before = inventory.Count(item);
                int wanted = Math.Max(0, choice.Allotment - before);
                // Route free town road allotments through RustyWorlds.Handling.Deal (docs/goods.md, #13113).
                int taken = wanted > 0 ? trade.GrantFreeAllotment(item, wanted) : 0;
                holdings.SaveIfUnsaved();
                autosave?.Ask(Modules.World.ExpeditionAutosave.Town);
                if (taken == 0) return new(false, said["pack-full"]);
                return new(true, said["resupply"].Replace("{item}", item.Name, StringComparison.Ordinal)
                    .Replace("{before}", before.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("{after}", inventory.Count(item).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            }
            default:
                return new(false, "");
        }

        static string Change(double before, double after) => string.Create(CultureInfo.InvariantCulture, $"{before:F0}% → {after:F0}%");
    }

    /// <summary>
    /// This world's towns stood so far (#11514): key, kind, seat, pad, facing, recipe and means (#11486), one per line; then how many
    /// walked places are not stood yet (a named one is stood when asked for).
    /// </summary>
    private string TownSites()
    {
        if (walkedPlaces.All.Count == 0) return "no towns in this world";
        string[] waiting = [.. walkedPlaces.All.Select(place => place.Site.Key).Where(key => townSites.All(site => site.Key != key))];
        return string.Join('\n', townSites.Select(site => site.Describe))
            + (waiting.Length == 0 ? "" : $"\n{waiting.Length} not stood yet: {string.Join(", ", waiting)}");
    }

    /// <summary>Stands the traveller at a town's arrival point (debug assistance).</summary>
    private string ApproachTown(string key)
    {
        if (!worldBuilt || town.Open) return town.Readout();
        if (TownNamed(key) is not TownSite site) return NoTownHere;
        if (mapOpen) CloseMap();
        (double x, double z) = site.Arrival;
        return player.Teleport(x, terrain.GroundAt(x, z) + ArrivalClearance, z) is null ? $"No clear ground at {site.Name}'s arrival point." : site.Describe;
    }

    /// <summary>A town by its key (town:Name), name or slug, any case (#11404), stood now if it was not yet (#11514).</summary>
    private TownSite? TownNamed(string text) => walkedPlaces.All.FirstOrDefault(place =>
        string.Equals(place.Site.Key, text, StringComparison.OrdinalIgnoreCase) || string.Equals(place.Site.Name, text, StringComparison.OrdinalIgnoreCase)
        || string.Equals(place.Site.Name.Replace(' ', '-'), text, StringComparison.OrdinalIgnoreCase)) is WalkedPlace place ? StandTown(place) : null;

    /// <summary>The town nearest the traveller's feet.</summary>
    private TownSite? NearestTown()
    {
        System.Numerics.Vector3 feet = player.WorldFeetPosition;
        return townSites.MinBy(site => Math.Pow(site.Frame.X - feet.X, 2) + Math.Pow(site.Frame.Z - feet.Z, 2));
    }

    /// <summary>Resolves the expedition's origin sea port and nearest upriver settlement for event-driven frontier asks (#13247).</summary>
    private (string OriginKey, string OriginName, string DestKey, string DestName) ResolveFrontierQuestRoute()
    {
        WalkedPlace? port = walkedPlaces.All.FirstOrDefault(p => p.Site.Kind == SettlementKind.Port);
        string originKey = port?.Site.Key ?? Modules.Quests.SilentSignalPost.DefaultOriginTownKey;
        string originName = port?.Site.Name ?? Modules.Quests.SilentSignalPost.DefaultOriginTownName;

        WalkedPlace? dest = null;
        double bestDistSq = double.PositiveInfinity;
        double ox = port?.Site.X ?? 0d;
        double oz = port?.Site.Z ?? 0d;
        foreach (WalkedPlace candidate in walkedPlaces.All)
        {
            if (string.Equals(candidate.Site.Key, originKey, StringComparison.OrdinalIgnoreCase)) continue;
            double dx = candidate.Site.X - ox;
            double dz = candidate.Site.Z - oz;
            double d2 = (dx * dx) + (dz * dz);
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                dest = candidate;
            }
        }

        string destKey = dest?.Site.Key ?? Modules.Quests.SilentSignalPost.DefaultDestinationTownKey;
        string destName = dest?.Site.Name ?? Modules.Quests.SilentSignalPost.DefaultDestinationTownName;
        return (originKey, originName, destKey, destName);
    }

    /// <summary>Resolves a town service keeper's display name for frontier asks (#13247).</summary>
    private string? ResolveQuestKeeperName(string townKey, string service) =>
        TownNamed(townKey) is TownSite site
            ? (ResolveAttendingServiceKeeper(site, service) ?? ResolveServiceKeeper(site, service))?.FullName
            : null;

    /// <summary>Resolves a town service keeper's shared <see cref="RustyWorlds.Noticing.Knowledge"/> holder id for <see cref="RustyWorlds.Questing.QuestStep.Offers"/> (#13265).</summary>
    private string? ResolveQuestAskerHolder(string townKey, string service) =>
        TownNamed(townKey) is TownSite site
        && (ResolveAttendingServiceKeeper(site, service) ?? ResolveServiceKeeper(site, service)) is PersonRecord keeper
            ? Modules.Noticing.WanderingNoticingIds.PersonHolderId(keeper.Id)
            : null;

    /// <summary>Names a provenance world spot by its nearest town if within sanctuary distance, or separate space (#13247).</summary>
    private string? ResolveProvenancePlaceName(RustyWorlds.Actors.Spot spot)
    {
        if (!string.Equals(spot.Place, HoldingsProvenance.OverworldPlace, StringComparison.Ordinal))
            return spot.Place;
        foreach (TownSite site in townSites)
        {
            double dx = site.Frame.X - spot.Feet.X;
            double dz = site.Frame.Z - spot.Feet.Z;
            if ((dx * dx) + (dz * dz) <= SanctuaryMetres * SanctuaryMetres)
                return site.Name;
        }
        return null;
    }

    /// <summary>
    /// Stands the traveller at a town's arrival point by its key, name or slug (#11404, debug assistance): a far one waits for its
    /// ground (craft.player.where says when it has arrived).
    /// </summary>
    private string GotoTown(string name)
    {
        if (!worldBuilt) return "no world";
        if (TownNamed(name) is not TownSite site) return $"No town '{name}'; this world's towns: {string.Join(", ", walkedPlaces.All.Select(place => place.Site.Key))}.";
        (double x, double z) = site.Arrival;
        string stood = ApproachTown(site.Key);
        // Looking into the town, toward its seat.
        player.LookTo(Math.Atan2(site.Frame.X - x, -(site.Frame.Z - z)), 0);
        return string.Create(CultureInfo.InvariantCulture, $"arrival={x:F1},{z:F1};") + stood;
    }

    /// <summary>
    /// A town's grid (#11404): its size and fit, the largest step between blocks, and its plan row by row across the town, each cell
    /// from land to water with its block's level. "near" reads the town nearest the traveller.
    /// </summary>
    private string TownBlocksReadout(string name)
    {
        if (!worldBuilt) return "no world";
        if ((name is "" or "near" ? NearestTown() : TownNamed(name)) is not TownSite site) return $"No town '{name}'.";
        TownGrid grid = site.Settlement.Ground.Grid;
        return string.Create(CultureInfo.InvariantCulture,
            $"{site.Key} grid={grid.Columns}x{grid.Rows} fit={grid.Fit} plan={site.Plan.Source} arrival={site.Plan.Arrival.ToString().ToLowerInvariant()}@{site.Plan.ArrivalColumn} largestStep={grid.LargestStep:F0}\n")
            + string.Join('\n', site.BlockRows());
    }

    /// <summary>
    /// A town's development (#11407): each cell as the rules laid it and as it stands now, since when, and the blocks it may swap
    /// to (<see cref="TownDevelopment.Choices"/>). "near" reads the town nearest the traveller.
    /// </summary>
    private string TownSwapsReadout(string name)
    {
        if (!worldBuilt) return "no world";
        if ((name is "" or "near" ? NearestTown() : TownNamed(name)) is not TownSite site) return $"No town '{name}'.";
        TownPlan laid = TownPlanner.For(site.Settlement, townContent)!;
        IEnumerable<string> cells = site.Plan.All().Select(entry =>
        {
            TownSwap[] made = [.. site.Plan.Swaps.Where(swap => swap.Column == entry.Column && swap.Row == entry.Row)];
            string[] choices = TownDevelopment.Choices(laid, townContent, entry.Column, entry.Row);
            return string.Create(CultureInfo.InvariantCulture,
                $"  {entry.Column},{entry.Row} laid={laid.At(entry.Column, entry.Row).Variant} now={entry.Cell.Variant}{(made.Length > 0 ? $" since day {made[0].Since}" : "")} swaps={(choices.Length == 0 ? "none" : string.Join(",", choices))}");
        });
        return $"{site.Key} swapped={site.Plan.Swaps.Count} {townDevelopment.Readout}\n" + string.Join('\n', cells);
    }

    /// <summary>
    /// Swaps a block of a town (#11407, debug assistance until a rule decides swaps): the cell at a column and row takes a block of its
    /// swap group, named by its key or variant, from today; "back" lays the block the rules laid there again. The town is stood again
    /// at once, its pieces and collision with it; the walked ground under it is the same.
    /// </summary>
    private string SwapTownBlock(string name, long column, long row, string block)
    {
        if (!worldBuilt) return "no world";
        if ((name is "" or "near" ? NearestTown() : TownNamed(name)) is not TownSite site) return $"No town '{name}'.";
        TownPlan laid = TownPlanner.For(site.Settlement, townContent)!;
        if (column < 0 || row < 0 || column >= laid.Columns || row >= laid.Rows) return $"Cell {column},{row} is off {site.Key}'s {laid.Columns}x{laid.Rows} grid.";
        int c = (int)column, r = (int)row;
        string[] choices = TownDevelopment.Choices(laid, townContent, c, r);
        string? variant = block is "back" || block == laid.At(c, r).Variant ? null
            : choices.FirstOrDefault(choice => choice == block) ?? choices.FirstOrDefault(choice => PlanCell.Parse(choice).Block == block);
        if (variant is null && block is not "back" && block != laid.At(c, r).Variant)
            return $"{block} does not swap with {laid.At(c, r).Variant} in {site.Key}; it swaps with {(choices.Length == 0 ? "none" : string.Join(", ", choices))}.";
        townDevelopment.Set(site.Key, c, r, variant is null ? null : PlanCell.Parse(variant), conditions.Time.Day);
        if (TownSite.For(site.Settlement, townContent, TownGroundAt, WaterDepthAt, townDevelopment.For(site.Key)) is TownSite restood)
            townSites = [.. townSites.Select(known => known.Key == site.Key ? restood : known)];
        return TownSwapsReadout(site.Key);
    }

    /// <summary>What a point of a town is (#11404): the block, its level and the ground tile, or how far the nearest town's grid is.</summary>
    private string TownProbe(long x, long z)
    {
        if (!worldBuilt) return "no world";
        double px = x + 0.5, pz = z + 0.5;
        foreach (TownSite site in townSites)
        {
            if (site.Probe(px, pz, townContent) is not { } at) continue;
            // The terrain's own worked ground (#11423): what the recipe draws there, paving, trodden earth or the country's.
            string drawn = terrain.Recipe.TownWorkedGround(px, pz)?.ToString() ?? "natural";
            return string.Create(CultureInfo.InvariantCulture,
                $"{site.Key} block={at.Cell.Variant} cell={at.Column},{at.Row} level={at.Level:F0} tile={at.TileX},{at.TileZ} ground={TownBlock.Letter(at.Tile)} drawn={drawn} walked={TownGroundAt(px, pz):F2}");
        }

        return NearestTown() is TownSite near
            ? string.Create(CultureInfo.InvariantCulture, $"off every grid; nearest {near.Key}, {near.FromEdge(px, pz):F0} m from its grid's land edge")
            : "no towns in this world";
    }

    /// <summary>
    /// Talks to a service's keeper in the standing town as the use key does, or ends the conversation with "back" (debug
    /// assistance): only within reach and in sight, so stand at the door first (craft.town.door).
    /// </summary>
    private string SelectTownService(string service)
    {
        if (service == "back") town.Back();
        else if (!town.Open && town.Select(service)) OpenedTownTalk();
        return town.Readout();
    }

    /// <summary>
    /// Stands the traveller in front of a service's door in the standing town, looking at its keeper (debug assistance), so the
    /// use key or craft.town.select talks to them; "inn:12" stands them 12 m out, to walk up on held keys.
    /// </summary>
    private string StandAtTownDoor(string spec)
    {
        string[] parts = spec.Split(':');
        string service = parts[0];
        double outward = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double metres) ? metres : DoorstepMetres;
        if (!worldBuilt || town.Open) return town.Readout();
        if (townPresence?.Services.FirstOrDefault(s => s.Service == service) is not PlacedService place)
            return $"No {service} stands near; craft.town.goto a town first.";
        (double kx, double ky, double kz) = place.Keeper ?? place.Entrance;
        (double ex, _, double ez) = place.Entrance;
        // Out from the door, away from the building's middle.
        double cx = (place.Min.X + place.Max.X) / 2, cz = (place.Min.Z + place.Max.Z) / 2;
        double ox = ex - cx, oz = ez - cz, length = Math.Max(1e-6, Math.Sqrt((ox * ox) + (oz * oz)));
        double x = kx + (ox / length * outward), z = kz + (oz / length * outward);
        if (player.Teleport(x, terrain.GroundAt(x, z) + ArrivalClearance, z) is null) return $"No clear ground at {place.Name}'s door.";
        player.LookTo(Math.Atan2(kx - x, -(kz - z)), 0);
        return string.Create(CultureInfo.InvariantCulture, $"door={place.Service};at={x:F1},{z:F1};keeper={kx:F1},{ky:F1},{kz:F1}");
    }

    /// <summary>The standing town's services (#11405): each keeper's spot and door, and how far the traveller's eye is from them.</summary>
    private string TownKeepers()
    {
        if (!worldBuilt || townPresence?.Site is not TownSite site) return "no town stands near";
        System.Numerics.Vector3 eye = player.WorldEyePosition;
        return $"{site.Key} focused={(town.Focused.Length > 0 ? town.Focused : "none")}\n" + string.Join('\n', townPresence.Services.Select(place =>
        {
            (double kx, double ky, double kz) = place.Keeper ?? place.Entrance;
            double distance = Math.Sqrt(Math.Pow(kx - eye.X, 2) + Math.Pow(ky - eye.Y, 2) + Math.Pow(kz - eye.Z, 2));
            bool attending = place.Keeper is null || IsServiceKeeperAtCounter(site, place.Service);
            bool open = ServiceClosedReason(site, place.Service) is null;
            string keeperName = (ResolveAttendingServiceKeeper(site, place.Service) ?? ResolveServiceKeeper(site, place.Service))?.FullName
                ?? townContent.Services[place.Service].Role;
            return string.Create(CultureInfo.InvariantCulture,
                $"{place.Service} '{place.Name}' keeper={keeperName}@{kx:F1},{ky:F1},{kz:F1} open={open} attending={attending} door={place.Entrance.X:F1},{place.Entrance.Y:F1},{place.Entrance.Z:F1} eyeDistance={distance:F1}");
        }));
    }

    /// <summary>Takes a choice in the open service as the menu does, and reads what was said and done.</summary>
    private string ChooseTownService(string service, string choice)
    {
        if (!town.Open || town.Site is not TownSite site) return town.Readout();
        if (town.Choose(service, choice, town.Visit) is TownServiceRequest request)
            town.Record(request, ApplyTownService(request), TownConditionsNow(site));
        return town.Readout() + ";" + town.ServiceReadout;
    }

    private bool HandleTownActions(ProductUpdate update)
    {
        bool handled = townTalk?.HandleInput(update.Input) == true;
        foreach (ProductInputEvent input in update.Input)
        {
            if (input.ValueKind != InputValueKind.ProductPayload || !input.PayloadContract.Span.SequenceEqual(TownContractUtf8)) continue;
            handled = true;
            try
            {
                using JsonDocument payload = JsonDocument.Parse(input.PayloadData);
                JsonElement root = payload.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("action", out JsonElement action) || action.ValueKind != JsonValueKind.String) continue;
                string destination = root.TryGetProperty("destination", out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                switch (action.GetString())
                {
                    case "back" when town.Open: town.Back(); break;
                    case "choose" when town.Open:
                        if (root.TryGetProperty("service", out JsonElement service) && service.ValueKind == JsonValueKind.String
                            && root.TryGetProperty("visit", out JsonElement visit) && visit.ValueKind == JsonValueKind.String
                            && ulong.TryParse(visit.GetString(), out ulong revision)
                            && town.Choose(service.GetString()!, destination, revision) is TownServiceRequest request
                            && town.Site is TownSite site)
                        {
                            TownServiceOutcome outcome = ApplyTownService(request);
                            town.Record(request, outcome, TownConditionsNow(site));
                        }

                        break;
                }
            }
            catch (JsonException)
            {
                // A malformed UI payload makes no state change.
            }
        }

        return handled;
    }

    // --- Trade debug commands (#13113) ---

    private string TradePurseReadout() => worldBuilt ? trade.Readout() : "no world";

    private TownSite? TradeSiteNow() => !worldBuilt ? null : (town.Site ?? townPresence?.Site ?? NearestTown());

    private string TradeShopReadout(string service)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!trade.TryGetShopInfo(site, service, out ShopCounterInfo info))
            return $"'{service}' is not a trading counter (provisioner|butcher|goods).";
        string stock = string.Join(", ", info.Items.Select(i => $"{i.Item.Id}:{i.Count}"));
        return $"{info.ShopKey} '{info.PlaceName}' till={FrontierCurrency.Format(info.TillCopper)} ({info.TillCopper} copper) stock=[{stock}]";
    }

    private string TradePriceReadout(string service, string itemId, long count)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!TradeCatalog.IsShopService(service)) return $"'{service}' is not a trading counter (provisioner|butcher|goods).";
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) return $"unknown item '{itemId}'";
        int qty = (int)Math.Clamp(count, 1L, 99L);
        RustyWorlds.Trading.Price buy = TradeCatalog.BuyPrice(item, qty, site, service);
        RustyWorlds.Trading.Price sell = TradeCatalog.SellPrice(item, qty, site, service);
        return $"{site.Name}/{service} {qty}x {item.Id}: buy={FrontierCurrency.Format(buy.Total)} ({buy}) | sell={FrontierCurrency.Format(sell.Total)} ({sell})";
    }

    private string TradeBuyCommand(string service, string itemId, long count)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) return $"unknown item '{itemId}'";
        TradeOutcome result = trade.Buy(site, service, item, (int)Math.Clamp(count, 1L, 99L), keeperAtCounter: () => IsServiceKeeperAtCounter(site, service), closedReason: () => ServiceClosedReason(site, service));
        return $"{(result.Succeeded ? "ok" : "refused")}: {result.Message} | purse={trade.PurseText}";
    }

    private string TradeSellCommand(string service, string itemId, long count)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) return $"unknown item '{itemId}'";
        TradeOutcome result = trade.Sell(site, service, item, (int)Math.Clamp(count, 1L, 99L), keeperAtCounter: () => IsServiceKeeperAtCounter(site, service), closedReason: () => ServiceClosedReason(site, service));
        return $"{(result.Succeeded ? "ok" : "refused")}: {result.Message} | purse={trade.PurseText}";
    }

    private string TradeSwapCommand(string service, string buyId, long buyCount, string offerId, long offerCount)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!ItemCatalog.TryFind(buyId, out CatalogItem buyItem)) return $"unknown item '{buyId}'";
        if (!ItemCatalog.TryFind(offerId, out CatalogItem offerItem)) return $"unknown item '{offerId}'";
        TradeOutcome result = trade.Swap(site, service, buyItem, (int)Math.Clamp(buyCount, 1L, 99L), offerItem, (int)Math.Clamp(offerCount, 1L, 99L), keeperAtCounter: () => IsServiceKeeperAtCounter(site, service), closedReason: () => ServiceClosedReason(site, service));
        return $"{(result.Succeeded ? "ok" : "refused")}: {result.Message} | purse={trade.PurseText}";
    }

    private string TradeStealCommand(string service, string itemId, long count)
    {
        if (TradeSiteNow() is not TownSite site) return "no town stands near";
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) return $"unknown item '{itemId}'";
        TradeOutcome result = trade.Steal(site, service, item, (int)Math.Clamp(count, 1L, 99L));
        return $"{(result.Succeeded ? "ok" : "refused")}: {result.Message}";
    }

    private string TradeRestockCommand()
    {
        if (!worldBuilt) return "no world";
        trade.SettleFlows((conditions.Time.Day + conditions.Time.DayFraction) * 24d);
        return trade.DeveloperGoodsSummary(TradeSiteNow());
    }
}
