using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using WorldsTravelState = RustyWorlds.Roads.TravelState;
using WorldsTravelStop = RustyWorlds.Roads.TravelStop;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// Strict fail-closed binary codec for <see cref="RoadTravelSaveSnapshot"/> sealed under
/// <see cref="SaveManifest.TravelRoads"/> with <see cref="SaveEnvelope"/> integrity checks and bounded lengths (#13196).
/// </summary>
internal sealed class RoadTravelCodec(SaveIdentity identity) : IProductStateCodec<RoadTravelSaveSnapshot>
{
    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxRoads = 256;
    private const int MaxPointsPerRoad = 8192;
    private const int MaxGatesPerRoad = 256;
    private const int MaxSegmentsPerProfile = 4096;
    private const int MaxLegs = 256;
    private const int MaxCosts = 128;
    private const int MaxRates = 64;
    private const int MaxRanges = 512;
    private const int MaxJourneys = 256;
    private const int MaxPeoplePerJourney = 64;
    private const int MaxBackPoints = 256;
    private const int MaxPassages = 32;
    private const int MaxClosedGates = 512;
    private const int MaxStringBytes = 512;
    private const double MaximumFatigue = 1.5;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.TravelRoads;

    public void Encode(in RoadTravelSaveSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(RoadTravelSaveSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            WriteClockState(w, state.Clock);
            WriteNullableTravelState(w, state.Travel);

            w.Write(state.Ranges.Count);
            foreach (RangePairState pair in state.Ranges)
                WriteRangePairState(w, pair);

            WriteNullableMeetingOffer(w, state.Meeting);

            w.Write(state.Journeys.Count);
            foreach (JourneyState journey in state.Journeys)
                WriteJourneyState(w, journey);

            w.Write(state.Roads.Count);
            foreach (SavedRoadDefinition road in state.Roads)
                WriteRoadDefinition(w, road);

            w.Write(state.KnownClosedGates.Count);
            foreach (string gate in state.KnownClosedGates)
                WriteString(w, gate);

            w.Write(state.Fatigue);
            w.Write(state.Afloat);
            w.Write(state.SledWithParty);
            w.Write(state.WalkLoadMultiplier);
            w.Write(state.RefinedLegs);
            w.Write(state.BoatWithParty);

            IReadOnlyList<SavedRangeWatch> savedWatches = state.SavedWatches;
            w.Write(savedWatches.Count);
            foreach (SavedRangeWatch watch in savedWatches)
                WriteSavedRangeWatch(w, watch);
        }

        byte[] raw = payload.ToArray();
        byte[] sealedBytes = SaveEnvelope.Allocate(Key, identity, Bounds, raw.Length);
        raw.CopyTo(sealedBytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(sealedBytes, ComputeFingerprint(raw));
        return sealedBytes;
    }

    public RoadTravelSaveSnapshot Decode(ReadOnlySpan<byte> data)
    {
        int payloadLength = SaveEnvelope.Open(Key, identity, Bounds, data);
        ReadOnlySpan<byte> body = data.Slice(SaveEnvelope.HeaderBytes, payloadLength);
        SaveEnvelope.Verify(Key, data, ComputeFingerprint(body));

        int offset = 0;

        ClockState clock = ReadClockState(body, ref offset);
        WorldsTravelState? travel = ReadNullableTravelState(body, ref offset);

        int rangeCount = ReadCount(body, ref offset, MaxRanges, "ranges");
        List<RangePairState> ranges = new(rangeCount);
        for (int i = 0; i < rangeCount; i++)
            ranges.Add(ReadRangePairState(body, ref offset));

        MeetingOffer? meeting = ReadNullableMeetingOffer(body, ref offset);

        int journeyCount = ReadCount(body, ref offset, MaxJourneys, "journeys");
        List<JourneyState> journeys = new(journeyCount);
        for (int i = 0; i < journeyCount; i++)
            journeys.Add(ReadJourneyState(body, ref offset));

        int roadCount = ReadCount(body, ref offset, MaxRoads, "roads");
        List<SavedRoadDefinition> roads = new(roadCount);
        for (int i = 0; i < roadCount; i++)
            roads.Add(ReadRoadDefinition(body, ref offset));

        int closedCount = ReadCount(body, ref offset, MaxClosedGates, "known closed gates");
        List<string> closedGates = new(closedCount);
        for (int i = 0; i < closedCount; i++)
            closedGates.Add(ReadString(body, ref offset, "closed gate"));

        double fatigue = ReadFiniteDouble(body, ref offset, "fatigue");
        bool afloat = ReadBool(body, ref offset, "afloat");
        bool sledWithParty = ReadBool(body, ref offset, "sledWithParty");
        double walkLoad = ReadFiniteDouble(body, ref offset, "walkLoadMultiplier");
        int refinedLegs = ReadInt32(body, ref offset, "refinedLegs");
        bool boatWithParty = ReadBool(body, ref offset, "boatWithParty");

        int watchCount = ReadCount(body, ref offset, MaxRanges, "watches");
        List<SavedRangeWatch> watches = new(watchCount);
        for (int i = 0; i < watchCount; i++)
            watches.Add(ReadSavedRangeWatch(body, ref offset));

        if (offset != body.Length)
            throw new InvalidOperationException($"{Key.Key} has {body.Length - offset} trailing bytes.");

        RoadTravelSaveSnapshot snapshot = new(
            clock, travel, ranges, meeting, journeys, roads, closedGates,
            fatigue, afloat, sledWithParty, walkLoad, refinedLegs, boatWithParty, watches);
        Validate(snapshot);
        return snapshot;
    }

    private static void Validate(RoadTravelSaveSnapshot state)
    {
        if (state.Clock is null || !double.IsFinite(state.Clock.Now) || !double.IsFinite(state.Clock.Played) || state.Clock.Played < 0d)
            throw new InvalidOperationException($"{Key.Key} holds an invalid ClockState.");
        if (state.Clock.Passages.Count > MaxPassages)
            throw new InvalidOperationException($"{Key.Key} exceeds passage bounds.");
        if (!double.IsFinite(state.Fatigue) || state.Fatigue < 0d || state.Fatigue > MaximumFatigue + 1e-6)
            throw new InvalidOperationException($"{Key.Key} holds out-of-range fatigue {state.Fatigue}.");
        if (!double.IsFinite(state.WalkLoadMultiplier) || state.WalkLoadMultiplier < 1d)
            throw new InvalidOperationException($"{Key.Key} holds invalid walk load multiplier {state.WalkLoadMultiplier}.");
        if (state.RefinedLegs < 0)
            throw new InvalidOperationException($"{Key.Key} holds negative refinedLegs {state.RefinedLegs}.");
        if (state.Ranges.Count > MaxRanges || state.Journeys.Count > MaxJourneys || state.Roads.Count > MaxRoads
            || state.KnownClosedGates.Count > MaxClosedGates || state.SavedWatches.Count > MaxRanges)
            throw new InvalidOperationException($"{Key.Key} exceeds collection bounds.");
        if (state.Meeting is not null && state.Travel is null)
            throw new InvalidOperationException($"{Key.Key} cannot save an open MeetingOffer without an active TravelState.");

        HashSet<string> roadNames = new(StringComparer.Ordinal);
        foreach (SavedRoadDefinition road in state.Roads)
        {
            if (string.IsNullOrWhiteSpace(road.Name) || string.IsNullOrWhiteSpace(road.Place) || road.Points.Count < 2 || road.Points.Count > MaxPointsPerRoad)
                throw new InvalidOperationException($"{Key.Key} holds an invalid SavedRoadDefinition.");
            if (!roadNames.Add(road.Name))
                throw new InvalidOperationException($"{Key.Key} duplicates road '{road.Name}'.");
            if (road.Gates.Count > MaxGatesPerRoad)
                throw new InvalidOperationException($"{Key.Key} exceeds gate bounds on '{road.Name}'.");
            if (road.Profile is null || !Enum.IsDefined(road.Profile.PrimaryMode) || road.Profile.Segments.Count == 0 || road.Profile.Segments.Count > MaxSegmentsPerProfile)
                throw new InvalidOperationException($"{Key.Key} holds an invalid RoadProfile for '{road.Name}'.");
            if (!double.IsFinite(road.Profile.LaunchEntryHours) || road.Profile.LaunchEntryHours < 0d || road.Profile.RefinedLegs < 0)
                throw new InvalidOperationException($"{Key.Key} holds invalid profile metadata for '{road.Name}'.");
            foreach (RoadSegmentPace seg in road.Profile.Segments)
            {
                if (!Enum.IsDefined(seg.Mode) || !double.IsFinite(seg.StartMetres) || !double.IsFinite(seg.EndMetres)
                    || seg.StartMetres < 0d || seg.EndMetres < seg.StartMetres
                    || !double.IsFinite(seg.BaseSpeedMetresPerSecond) || !(seg.BaseSpeedMetresPerSecond > 0d))
                    throw new InvalidOperationException($"{Key.Key} holds an invalid RoadSegmentPace for '{road.Name}'.");
            }
        }

        if (state.Travel is WorldsTravelState t)
        {
            if (string.IsNullOrWhiteSpace(t.Road) || !Enum.IsDefined(t.Direction) || !Enum.IsDefined(t.Phase)
                || !double.IsFinite(t.Metres) || t.Metres < 0d || !double.IsFinite(t.Since)
                || !double.IsFinite(t.Speed) || !(t.Speed > 0d) || t.Passed < 0
                || !double.IsFinite(t.Playback) || t.Playback < 0d
                || !double.IsFinite(t.Elapsed) || t.Elapsed < 0d
                || !double.IsFinite(t.Distance) || t.Distance < 0d)
                throw new InvalidOperationException($"{Key.Key} holds an invalid TravelState.");
            if (t.Held is Held h && (!Enum.IsDefined(h.Kind) || string.IsNullOrWhiteSpace(h.By)))
                throw new InvalidOperationException($"{Key.Key} holds an invalid TravelState.Held.");
            if (t.LastLanding is TripEnd end && !Enum.IsDefined(end.How))
                throw new InvalidOperationException($"{Key.Key} holds an invalid TravelState.LastLanding.");
            if (t.Legs is not null && (t.Legs.Count > MaxLegs || t.LegIndex < 0 || (t.Legs.Count > 0 && t.LegIndex >= t.Legs.Count)))
                throw new InvalidOperationException($"{Key.Key} holds invalid TravelState.Legs/LegIndex.");
            if (t.Costs is not null && t.Costs.Count > MaxCosts)
                throw new InvalidOperationException($"{Key.Key} exceeds TravelState.Costs bounds.");
            if (t.SliceRates is not null && t.SliceRates.Count > MaxRates)
                throw new InvalidOperationException($"{Key.Key} exceeds TravelState.SliceRates bounds.");
        }

        foreach (RangePairState pair in state.Ranges)
        {
            if (string.IsNullOrWhiteSpace(pair.Id) || (pair.EnteredAt is double at && !double.IsFinite(at)))
                throw new InvalidOperationException($"{Key.Key} holds an invalid RangePairState.");
        }

        if (state.Meeting is MeetingOffer m)
        {
            if (string.IsNullOrWhiteSpace(m.WatchId) || string.IsNullOrWhiteSpace(m.OtherId) || string.IsNullOrWhiteSpace(m.Why) || !double.IsFinite(m.At))
                throw new InvalidOperationException($"{Key.Key} holds an invalid MeetingOffer.");
            if (m.PlayerDirection is RoadDirection pd && !Enum.IsDefined(pd))
                throw new InvalidOperationException($"{Key.Key} holds an invalid MeetingOffer.PlayerDirection.");
            if (m.OtherDirection is RoadDirection od && !Enum.IsDefined(od))
                throw new InvalidOperationException($"{Key.Key} holds an invalid MeetingOffer.OtherDirection.");
        }

        foreach (JourneyState j in state.Journeys)
        {
            if (string.IsNullOrWhiteSpace(j.Name) || string.IsNullOrWhiteSpace(j.Road) || !double.IsFinite(j.Metres) || !double.IsFinite(j.Since)
                || !double.IsFinite(j.Speed) || j.Speed < 0d || j.Passed < 0 || j.People.Count == 0 || j.People.Count > MaxPeoplePerJourney)
                throw new InvalidOperationException($"{Key.Key} holds an invalid JourneyState.");
            if (j.Held is Held jh && (!Enum.IsDefined(jh.Kind) || string.IsNullOrWhiteSpace(jh.By)))
                throw new InvalidOperationException($"{Key.Key} holds an invalid JourneyState.Held.");
            if (j.Back is not null && j.Back.Count > MaxBackPoints)
                throw new InvalidOperationException($"{Key.Key} exceeds JourneyState.Back bounds.");
        }

        HashSet<string> watchIds = new(StringComparer.Ordinal);
        foreach (SavedRangeWatch w in state.SavedWatches)
        {
            if (string.IsNullOrWhiteSpace(w.WatchId) || string.IsNullOrWhiteSpace(w.JourneyName) || string.IsNullOrWhiteSpace(w.OtherId)
                || !double.IsFinite(w.Range) || !(w.Range > 0d)
                || !double.IsFinite(w.ExitRange) || w.ExitRange < w.Range
                || !double.IsFinite(w.CheckEveryMetres) || !(w.CheckEveryMetres > 0d))
                throw new InvalidOperationException($"{Key.Key} holds an invalid SavedRangeWatch.");
            if (!watchIds.Add(w.WatchId))
                throw new InvalidOperationException($"{Key.Key} duplicates watch '{w.WatchId}'.");
        }
    }

    private ulong ComputeFingerprint(ReadOnlySpan<byte> payload)
    {
        SaveFingerprint fp = SaveFingerprint.Start(identity.Seed);
        int i = 0;
        for (; i + 8 <= payload.Length; i += 8)
            fp.Mix(BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(i, 8)));
        if (i < payload.Length)
        {
            ulong tail = 0UL;
            for (int shift = 0; i < payload.Length; i++, shift += 8)
                tail |= ((ulong)payload[i]) << shift;
            fp.Mix(tail);
        }
        return fp.Value;
    }

    // --- Writers ---

    private static void WriteClockState(BinaryWriter w, ClockState clock)
    {
        w.Write(clock.Now);
        w.Write(clock.Played);
        w.Write(clock.Passages.Count);
        foreach (PassageState p in clock.Passages)
        {
            WriteString(w, p.Doing);
            w.Write(p.Began);
            WriteNullableDouble(w, p.Length);
            w.Write(p.Waited);
            WriteNullableDouble(w, p.WaitingSince);
            w.Write(p.Inside);
        }
        w.Write(clock.StoppedBy.HasValue);
        if (clock.StoppedBy is Interruption stopped)
        {
            WriteString(w, stopped.By);
            WriteString(w, stopped.Why);
        }
    }

    private static void WriteNullableTravelState(BinaryWriter w, WorldsTravelState? travel)
    {
        w.Write(travel is not null);
        if (travel is null) return;

        WriteString(w, travel.Road);
        w.Write(travel.Metres);
        w.Write(travel.Since);
        w.Write(travel.Speed);
        w.Write(travel.Passed);
        w.Write((byte)travel.Direction);
        w.Write((byte)travel.Phase);

        WriteNullableHeld(w, travel.Held);

        w.Write(travel.Pending is not null);
        if (travel.Pending is WorldsTravelStop pending)
        {
            WriteString(w, pending.By);
            WriteString(w, pending.Why);
            w.Write(pending.At);
        }

        WriteNullableDouble(w, travel.WaitUntil);
        w.Write(travel.Playback);

        w.Write(travel.Landing is not null);
        if (travel.Landing is TravelLanding landing)
        {
            WriteString(w, landing.Why);
            WriteSpot(w, landing.To);
        }

        w.Write(travel.LastLanding.HasValue);
        if (travel.LastLanding is TripEnd end)
        {
            w.Write((byte)end.How);
            WriteNullableString(w, end.Why);
            WriteNullableActorId(w, end.Who);
        }

        w.Write(travel.Arrived);
        WriteNullableDouble(w, travel.Destination);

        w.Write(travel.Legs is not null);
        if (travel.Legs is not null)
        {
            w.Write(travel.Legs.Count);
            foreach (RouteLegState leg in travel.Legs)
            {
                WriteString(w, leg.Road);
                w.Write(leg.FromMetres);
                w.Write(leg.ToMetres);
                w.Write((byte)leg.Direction);
                WriteNullableString(w, leg.ViaJunction);
            }
        }
        w.Write(travel.LegIndex);
        WriteNullableString(w, travel.Goal);
        w.Write(travel.Elapsed);
        w.Write(travel.Distance);

        w.Write(travel.Costs is not null);
        if (travel.Costs is not null)
        {
            w.Write(travel.Costs.Count);
            foreach (TravelCost cost in travel.Costs)
            {
                WriteString(w, cost.Kind);
                w.Write(cost.Amount);
            }
        }

        WriteNullableDouble(w, travel.SliceMetres);
        WriteNullableDouble(w, travel.SliceSince);

        w.Write(travel.SliceRates is not null);
        if (travel.SliceRates is not null)
        {
            w.Write(travel.SliceRates.Count);
            foreach (TravelCostRate rate in travel.SliceRates)
            {
                WriteString(w, rate.Kind);
                w.Write(rate.PerMetre);
                w.Write(rate.PerTime);
            }
        }

        WriteNullableDouble(w, travel.ConditionUntil);
        WriteNullableDouble(w, travel.ConditionUntilMetres);
        WriteNullableString(w, travel.ConditionNote);
    }

    private static void WriteRangePairState(BinaryWriter w, RangePairState pair)
    {
        WriteString(w, pair.Id);
        w.Write(pair.InRange);
        WriteNullableDouble(w, pair.EnteredAt);
        WriteNullableSpot(w, pair.LastFirst);
        WriteNullableSpot(w, pair.LastSecond);
    }

    private static void WriteNullableMeetingOffer(BinaryWriter w, MeetingOffer? offer)
    {
        w.Write(offer is not null);
        if (offer is null) return;

        WriteString(w, offer.WatchId);
        WriteNullableString(w, offer.Kind);
        w.Write(offer.At);
        WriteString(w, offer.OtherId);
        WriteSpot(w, offer.PlayerAt);
        WriteSpot(w, offer.OtherAt);
        WriteSpot(w, offer.SuggestedSpot);
        WriteString(w, offer.Why);
        WriteNullableActorId(w, offer.OtherActor);
        WriteNullableString(w, offer.Journey);
        w.Write(offer.PlayerDirection.HasValue);
        if (offer.PlayerDirection is RoadDirection pd) w.Write((byte)pd);
        w.Write(offer.OtherDirection.HasValue);
        if (offer.OtherDirection is RoadDirection od) w.Write((byte)od);
        w.Write(offer.Forced);
    }

    private static void WriteJourneyState(BinaryWriter w, JourneyState journey)
    {
        WriteString(w, journey.Name);
        WriteString(w, journey.Road);
        w.Write(journey.Metres);
        w.Write(journey.Since);
        w.Write(journey.Speed);
        w.Write(journey.Passed);
        w.Write(journey.People.Count);
        foreach (ActorId who in journey.People)
            w.Write(who.Value);
        WriteNullableHeld(w, journey.Held);
        w.Write(journey.Back is not null);
        if (journey.Back is not null)
        {
            w.Write(journey.Back.Count);
            foreach (Vector3 pt in journey.Back)
                WriteVector3(w, pt);
        }
        w.Write(journey.Rejoins);
    }

    private static void WriteRoadDefinition(BinaryWriter w, SavedRoadDefinition road)
    {
        WriteString(w, road.Name);
        WriteString(w, road.Place);
        w.Write(road.Points.Count);
        foreach (Vector3 pt in road.Points)
            WriteVector3(w, pt);
        w.Write(road.Gates.Count);
        foreach (SavedRoadGate gate in road.Gates)
        {
            WriteString(w, gate.Name);
            w.Write(gate.Metres);
        }

        RoadProfile profile = road.Profile;
        WriteString(w, profile.RoadName);
        w.Write((byte)profile.PrimaryMode);
        w.Write(profile.RequiresBoat);
        w.Write(profile.RequiresUpstreamBoat);
        w.Write(profile.RequiresPortageBoat);
        w.Write(profile.RefinedLegs);
        w.Write(profile.LaunchEntryHours);
        w.Write(profile.IgnoresSledLoad);
        w.Write(profile.Segments.Count);
        foreach (RoadSegmentPace seg in profile.Segments)
        {
            w.Write(seg.StartMetres);
            w.Write(seg.EndMetres);
            w.Write(seg.BaseSpeedMetresPerSecond);
            w.Write((byte)seg.Mode);
        }
    }

    private static void WriteSavedRangeWatch(BinaryWriter w, SavedRangeWatch watch)
    {
        WriteString(w, watch.WatchId);
        WriteString(w, watch.JourneyName);
        WriteString(w, watch.OtherId);
        WriteNullableActorId(w, watch.OtherActor);
        w.Write(watch.Range);
        w.Write(watch.ExitRange);
        WriteNullableString(w, watch.Kind);
        w.Write(watch.CheckEveryMetres);
        w.Write(watch.Hostile);
        WriteString(w, watch.DisplayName);
        w.Write(watch.PatrolLoop);
    }

    private static void WriteNullableHeld(BinaryWriter w, Held? held)
    {
        w.Write(held is not null);
        if (held is null) return;
        w.Write((byte)held.Kind);
        WriteString(w, held.By);
        w.Write(held.Stays);
    }

    private static void WriteSpot(BinaryWriter w, in Spot spot)
    {
        WriteString(w, spot.Place);
        WriteVector3(w, spot.Feet);
        w.Write(spot.Turn.X);
        w.Write(spot.Turn.Y);
        w.Write(spot.Turn.Z);
        w.Write(spot.Turn.W);
    }

    private static void WriteNullableSpot(BinaryWriter w, Spot? spot)
    {
        w.Write(spot.HasValue);
        if (spot is Spot s) WriteSpot(w, s);
    }

    private static void WriteVector3(BinaryWriter w, in Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static void WriteNullableActorId(BinaryWriter w, ActorId? id)
    {
        w.Write(id.HasValue);
        if (id is ActorId a) w.Write(a.Value);
    }

    private static void WriteNullableDouble(BinaryWriter w, double? value)
    {
        w.Write(value.HasValue);
        if (value is double d) w.Write(d);
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        if (bytes.Length > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} string exceeds {MaxStringBytes} UTF-8 bytes.");
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    private static void WriteNullableString(BinaryWriter w, string? value)
    {
        w.Write(value is not null);
        if (value is not null) WriteString(w, value);
    }

    // --- Readers ---

    private static ClockState ReadClockState(ReadOnlySpan<byte> body, ref int offset)
    {
        double now = ReadFiniteDouble(body, ref offset, "clock now");
        double played = ReadFiniteDouble(body, ref offset, "clock played");
        int passageCount = ReadCount(body, ref offset, MaxPassages, "clock passages");
        List<PassageState> passages = new(passageCount);
        for (int i = 0; i < passageCount; i++)
        {
            string doing = ReadString(body, ref offset, "passage doing");
            double began = ReadFiniteDouble(body, ref offset, "passage began");
            double? length = ReadNullableFiniteDouble(body, ref offset, "passage length");
            double waited = ReadFiniteDouble(body, ref offset, "passage waited");
            double? waitingSince = ReadNullableFiniteDouble(body, ref offset, "passage waitingSince");
            bool inside = ReadBool(body, ref offset, "passage inside");
            passages.Add(new PassageState(doing, began, length, waited, waitingSince, inside));
        }

        Interruption? stoppedBy = null;
        if (ReadBool(body, ref offset, "clock hasStoppedBy"))
            stoppedBy = new Interruption(ReadString(body, ref offset, "stoppedBy by"), ReadString(body, ref offset, "stoppedBy why"));

        return new ClockState(now, played) { Passages = passages, StoppedBy = stoppedBy };
    }

    private static WorldsTravelState? ReadNullableTravelState(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "hasTravel")) return null;

        string road = ReadString(body, ref offset, "travel road");
        double metres = ReadFiniteDouble(body, ref offset, "travel metres");
        double since = ReadFiniteDouble(body, ref offset, "travel since");
        double speed = ReadFiniteDouble(body, ref offset, "travel speed");
        int passed = ReadInt32(body, ref offset, "travel passed");
        RoadDirection dir = (RoadDirection)ReadByte(body, ref offset, "travel direction");
        TravelPhase phase = (TravelPhase)ReadByte(body, ref offset, "travel phase");

        Held? held = ReadNullableHeld(body, ref offset);

        WorldsTravelStop? pending = null;
        if (ReadBool(body, ref offset, "travel hasPending"))
        {
            pending = new WorldsTravelStop(
                ReadString(body, ref offset, "pending by"),
                ReadString(body, ref offset, "pending why"),
                ReadFiniteDouble(body, ref offset, "pending at"));
        }

        double? waitUntil = ReadNullableFiniteDouble(body, ref offset, "travel waitUntil");
        double playback = ReadFiniteDouble(body, ref offset, "travel playback");

        TravelLanding? landing = null;
        if (ReadBool(body, ref offset, "travel hasLanding"))
            landing = new TravelLanding(ReadString(body, ref offset, "landing why"), ReadSpot(body, ref offset));

        TripEnd? lastLanding = null;
        if (ReadBool(body, ref offset, "travel hasLastLanding"))
        {
            TripOutcome how = (TripOutcome)ReadByte(body, ref offset, "lastLanding how");
            string? why = ReadNullableString(body, ref offset, "lastLanding why");
            ActorId? who = ReadNullableActorId(body, ref offset, "lastLanding who");
            lastLanding = new TripEnd(how, why, who);
        }

        bool arrived = ReadBool(body, ref offset, "travel arrived");
        double? destination = ReadNullableFiniteDouble(body, ref offset, "travel destination");

        IReadOnlyList<RouteLegState>? legs = null;
        if (ReadBool(body, ref offset, "travel hasLegs"))
        {
            int legCount = ReadCount(body, ref offset, MaxLegs, "travel legs");
            List<RouteLegState> list = new(legCount);
            for (int i = 0; i < legCount; i++)
            {
                string legRoad = ReadString(body, ref offset, "leg road");
                double fromM = ReadFiniteDouble(body, ref offset, "leg fromMetres");
                double toM = ReadFiniteDouble(body, ref offset, "leg toMetres");
                RoadDirection legDir = (RoadDirection)ReadByte(body, ref offset, "leg direction");
                string? via = ReadNullableString(body, ref offset, "leg viaJunction");
                if (!Enum.IsDefined(legDir))
                    throw new InvalidOperationException($"{Key.Key} holds an unknown RouteLegState.Direction.");
                list.Add(new RouteLegState(legRoad, fromM, toM, legDir, via));
            }
            legs = list;
        }

        int legIndex = ReadInt32(body, ref offset, "travel legIndex");
        string? goal = ReadNullableString(body, ref offset, "travel goal");
        double elapsed = ReadFiniteDouble(body, ref offset, "travel elapsed");
        double distance = ReadFiniteDouble(body, ref offset, "travel distance");

        IReadOnlyList<TravelCost>? costs = null;
        if (ReadBool(body, ref offset, "travel hasCosts"))
        {
            int costCount = ReadCount(body, ref offset, MaxCosts, "travel costs");
            List<TravelCost> list = new(costCount);
            for (int i = 0; i < costCount; i++)
            {
                string kind = ReadString(body, ref offset, "cost kind");
                double amount = ReadFiniteDouble(body, ref offset, "cost amount");
                if (string.IsNullOrWhiteSpace(kind))
                    throw new InvalidOperationException($"{Key.Key} holds an empty TravelCost.Kind.");
                list.Add(new TravelCost(kind, amount));
            }
            costs = list;
        }

        double? sliceMetres = ReadNullableFiniteDouble(body, ref offset, "travel sliceMetres");
        double? sliceSince = ReadNullableFiniteDouble(body, ref offset, "travel sliceSince");

        IReadOnlyList<TravelCostRate>? sliceRates = null;
        if (ReadBool(body, ref offset, "travel hasSliceRates"))
        {
            int rateCount = ReadCount(body, ref offset, MaxRates, "travel sliceRates");
            List<TravelCostRate> list = new(rateCount);
            for (int i = 0; i < rateCount; i++)
            {
                string kind = ReadString(body, ref offset, "rate kind");
                double perMetre = ReadFiniteDouble(body, ref offset, "rate perMetre");
                double perTime = ReadFiniteDouble(body, ref offset, "rate perTime");
                if (string.IsNullOrWhiteSpace(kind))
                    throw new InvalidOperationException($"{Key.Key} holds an empty TravelCostRate.Kind.");
                list.Add(new TravelCostRate(kind, perMetre, perTime));
            }
            sliceRates = list;
        }

        double? condUntil = ReadNullableFiniteDouble(body, ref offset, "travel conditionUntil");
        double? condUntilMetres = ReadNullableFiniteDouble(body, ref offset, "travel conditionUntilMetres");
        string? condNote = ReadNullableString(body, ref offset, "travel conditionNote");

        return new WorldsTravelState(road, metres, since, speed, passed, dir, phase)
        {
            Held = held,
            Pending = pending,
            WaitUntil = waitUntil,
            Playback = playback,
            Landing = landing,
            LastLanding = lastLanding,
            Arrived = arrived,
            Destination = destination,
            Legs = legs,
            LegIndex = legIndex,
            Goal = goal,
            Elapsed = elapsed,
            Distance = distance,
            Costs = costs,
            SliceMetres = sliceMetres,
            SliceSince = sliceSince,
            SliceRates = sliceRates,
            ConditionUntil = condUntil,
            ConditionUntilMetres = condUntilMetres,
            ConditionNote = condNote,
        };
    }

    private static RangePairState ReadRangePairState(ReadOnlySpan<byte> body, ref int offset)
    {
        string id = ReadString(body, ref offset, "range id");
        bool inRange = ReadBool(body, ref offset, "range inRange");
        double? enteredAt = ReadNullableFiniteDouble(body, ref offset, "range enteredAt");
        Spot? lastFirst = ReadNullableSpot(body, ref offset);
        Spot? lastSecond = ReadNullableSpot(body, ref offset);
        return new RangePairState(id, inRange, enteredAt, lastFirst, lastSecond);
    }

    private static MeetingOffer? ReadNullableMeetingOffer(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "hasMeeting")) return null;

        string watchId = ReadString(body, ref offset, "meeting watchId");
        string? kind = ReadNullableString(body, ref offset, "meeting kind");
        double at = ReadFiniteDouble(body, ref offset, "meeting at");
        string otherId = ReadString(body, ref offset, "meeting otherId");
        Spot playerAt = ReadSpot(body, ref offset);
        Spot otherAt = ReadSpot(body, ref offset);
        Spot suggested = ReadSpot(body, ref offset);
        string why = ReadString(body, ref offset, "meeting why");
        ActorId? otherActor = ReadNullableActorId(body, ref offset, "meeting otherActor");
        string? journey = ReadNullableString(body, ref offset, "meeting journey");
        RoadDirection? playerDir = ReadBool(body, ref offset, "meeting hasPlayerDir")
            ? (RoadDirection)ReadByte(body, ref offset, "meeting playerDir")
            : null;
        RoadDirection? otherDir = ReadBool(body, ref offset, "meeting hasOtherDir")
            ? (RoadDirection)ReadByte(body, ref offset, "meeting otherDir")
            : null;
        bool forced = ReadBool(body, ref offset, "meeting forced");

        return new MeetingOffer(watchId, kind, at, otherId, playerAt, otherAt, suggested, why)
        {
            OtherActor = otherActor,
            Journey = journey,
            PlayerDirection = playerDir,
            OtherDirection = otherDir,
            Forced = forced,
        };
    }

    private static JourneyState ReadJourneyState(ReadOnlySpan<byte> body, ref int offset)
    {
        string name = ReadString(body, ref offset, "journey name");
        string road = ReadString(body, ref offset, "journey road");
        double metres = ReadFiniteDouble(body, ref offset, "journey metres");
        double since = ReadFiniteDouble(body, ref offset, "journey since");
        double speed = ReadFiniteDouble(body, ref offset, "journey speed");
        int passed = ReadInt32(body, ref offset, "journey passed");
        int peopleCount = ReadCount(body, ref offset, MaxPeoplePerJourney, "journey people");
        List<ActorId> people = new(peopleCount);
        for (int i = 0; i < peopleCount; i++)
            people.Add(new ActorId(ReadUInt64(body, ref offset, "journey person")));
        Held? held = ReadNullableHeld(body, ref offset);
        IReadOnlyList<Vector3>? back = null;
        if (ReadBool(body, ref offset, "journey hasBack"))
        {
            int backCount = ReadCount(body, ref offset, MaxBackPoints, "journey back");
            List<Vector3> pts = new(backCount);
            for (int i = 0; i < backCount; i++)
                pts.Add(ReadVector3(body, ref offset, "journey back point"));
            back = pts;
        }
        double rejoins = ReadFiniteDouble(body, ref offset, "journey rejoins");
        return new JourneyState(name, road, metres, since, speed, passed, people)
        {
            Held = held,
            Back = back,
            Rejoins = rejoins,
        };
    }

    private static SavedRoadDefinition ReadRoadDefinition(ReadOnlySpan<byte> body, ref int offset)
    {
        string name = ReadString(body, ref offset, "road name");
        string place = ReadString(body, ref offset, "road place");
        int ptCount = ReadCount(body, ref offset, MaxPointsPerRoad, "road points");
        List<Vector3> pts = new(ptCount);
        for (int i = 0; i < ptCount; i++)
            pts.Add(ReadVector3(body, ref offset, "road point"));
        int gateCount = ReadCount(body, ref offset, MaxGatesPerRoad, "road gates");
        List<SavedRoadGate> gates = new(gateCount);
        for (int i = 0; i < gateCount; i++)
            gates.Add(new SavedRoadGate(ReadString(body, ref offset, "gate name"), ReadFiniteDouble(body, ref offset, "gate metres")));

        string profileName = ReadString(body, ref offset, "profile roadName");
        LegMode primaryMode = (LegMode)ReadByte(body, ref offset, "profile primaryMode");
        bool requiresBoat = ReadBool(body, ref offset, "profile requiresBoat");
        bool requiresUpstream = ReadBool(body, ref offset, "profile requiresUpstream");
        bool requiresPortage = ReadBool(body, ref offset, "profile requiresPortage");
        int refinedLegs = ReadInt32(body, ref offset, "profile refinedLegs");
        double launchEntryHours = ReadFiniteDouble(body, ref offset, "profile launchEntryHours");
        bool ignoresSledLoad = ReadBool(body, ref offset, "profile ignoresSledLoad");
        int segCount = ReadCount(body, ref offset, MaxSegmentsPerProfile, "profile segments");
        List<RoadSegmentPace> segments = new(segCount);
        for (int i = 0; i < segCount; i++)
        {
            double startM = ReadFiniteDouble(body, ref offset, "seg startMetres");
            double endM = ReadFiniteDouble(body, ref offset, "seg endMetres");
            double baseSpeed = ReadFiniteDouble(body, ref offset, "seg baseSpeed");
            LegMode mode = (LegMode)ReadByte(body, ref offset, "seg mode");
            segments.Add(new RoadSegmentPace(startM, endM, baseSpeed, mode));
        }

        RoadProfile profile = new(profileName, primaryMode, requiresBoat, requiresUpstream, requiresPortage, segments, refinedLegs, launchEntryHours, ignoresSledLoad);
        return new SavedRoadDefinition(name, place, pts, gates, profile);
    }

    private static SavedRangeWatch ReadSavedRangeWatch(ReadOnlySpan<byte> body, ref int offset)
    {
        string watchId = ReadString(body, ref offset, "watch id");
        string journeyName = ReadString(body, ref offset, "watch journeyName");
        string otherId = ReadString(body, ref offset, "watch otherId");
        ActorId? otherActor = ReadNullableActorId(body, ref offset, "watch otherActor");
        double range = ReadFiniteDouble(body, ref offset, "watch range");
        double exitRange = ReadFiniteDouble(body, ref offset, "watch exitRange");
        string? kind = ReadNullableString(body, ref offset, "watch kind");
        double checkEvery = ReadFiniteDouble(body, ref offset, "watch checkEvery");
        bool hostile = ReadBool(body, ref offset, "watch hostile");
        string displayName = ReadString(body, ref offset, "watch displayName");
        bool patrolLoop = ReadBool(body, ref offset, "watch patrolLoop");
        return new SavedRangeWatch(watchId, journeyName, otherId, otherActor, range, exitRange, kind, checkEvery, hostile, displayName, patrolLoop);
    }

    private static Held? ReadNullableHeld(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "hasHeld")) return null;
        Halt kind = (Halt)ReadByte(body, ref offset, "held kind");
        string by = ReadString(body, ref offset, "held by");
        bool stays = ReadBool(body, ref offset, "held stays");
        return new Held(kind, by, stays);
    }

    private static Spot ReadSpot(ReadOnlySpan<byte> body, ref int offset)
    {
        string place = ReadString(body, ref offset, "spot place");
        Vector3 feet = ReadVector3(body, ref offset, "spot feet");
        float qx = ReadFiniteFloat(body, ref offset, "spot qx");
        float qy = ReadFiniteFloat(body, ref offset, "spot qy");
        float qz = ReadFiniteFloat(body, ref offset, "spot qz");
        float qw = ReadFiniteFloat(body, ref offset, "spot qw");
        return new Spot(place, feet, new Quaternion(qx, qy, qz, qw));
    }

    private static Spot? ReadNullableSpot(ReadOnlySpan<byte> body, ref int offset) =>
        ReadBool(body, ref offset, "hasSpot") ? ReadSpot(body, ref offset) : null;

    private static Vector3 ReadVector3(ReadOnlySpan<byte> body, ref int offset, string label) => new(
        ReadFiniteFloat(body, ref offset, label + ".x"),
        ReadFiniteFloat(body, ref offset, label + ".y"),
        ReadFiniteFloat(body, ref offset, label + ".z"));

    private static byte ReadByte(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 1 > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated at {label}.");
        return body[offset++];
    }

    private static bool ReadBool(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        byte b = ReadByte(body, ref offset, label);
        if (b > 1) throw new InvalidOperationException($"{Key.Key} has invalid boolean at {label}.");
        return b == 1;
    }

    private static int ReadInt32(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 4 > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated at {label}.");
        int value = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset, 4));
        offset += 4;
        return value;
    }

    private static int ReadCount(ReadOnlySpan<byte> body, ref int offset, int max, string label)
    {
        int count = ReadInt32(body, ref offset, label);
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} has out-of-range count {count} at {label}.");
        return count;
    }

    private static ulong ReadUInt64(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 8 > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated at {label}.");
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(offset, 8));
        offset += 8;
        return value;
    }

    private static float ReadFiniteFloat(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 4 > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated at {label}.");
        float value = BinaryPrimitives.ReadSingleLittleEndian(body.Slice(offset, 4));
        offset += 4;
        if (!float.IsFinite(value))
            throw new InvalidOperationException($"{Key.Key} has non-finite float at {label}.");
        return value;
    }

    private static double ReadFiniteDouble(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 8 > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated at {label}.");
        double value = BinaryPrimitives.ReadDoubleLittleEndian(body.Slice(offset, 8));
        offset += 8;
        if (!double.IsFinite(value))
            throw new InvalidOperationException($"{Key.Key} has non-finite double at {label}.");
        return value;
    }

    private static double? ReadNullableFiniteDouble(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, "has_" + label) ? ReadFiniteDouble(body, ref offset, label) : null;

    private static ActorId? ReadNullableActorId(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, "has_" + label) ? new ActorId(ReadUInt64(body, ref offset, label)) : null;

    private static string ReadString(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        int len = ReadCount(body, ref offset, MaxStringBytes, label);
        if (offset + len > body.Length)
            throw new InvalidOperationException($"{Key.Key} is truncated in string {label}.");
        string value = Encoding.UTF8.GetString(body.Slice(offset, len));
        offset += len;
        return value;
    }

    private static string? ReadNullableString(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, "has_" + label) ? ReadString(body, ref offset, label) : null;
}
