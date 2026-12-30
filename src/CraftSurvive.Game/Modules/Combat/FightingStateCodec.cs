using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Saved state of a placed chain-ignitable powder charge in <c>BlastModule</c> (#13111, #13157, #13182).</summary>
internal readonly record struct SavedPlacedCharge(
    ulong Id,
    string Place,
    Vector3 WorldCentre,
    int Radius,
    string ChargeName,
    bool Ignited);

/// <summary>Saved <see cref="DoingState"/> of a live <see cref="Roster"/> actor (stagger, flinch, push, recovery, blow count).</summary>
internal readonly record struct SavedActorDoing(ActorId Who, DoingState Doing);

/// <summary>Durable <see cref="ActorOrigin"/> identity paired with a saved <see cref="ActorId"/> so unhurt actors omitted from <c>ActorLedger</c> remap cleanly across fresh loads (#13182 R13182-1/R13182-2).</summary>
internal readonly record struct SavedActorOrigin(ActorId Who, ActorOrigin Origin);

/// <summary>
/// Result of restoring <see cref="FightingSaveSnapshot"/> through <see cref="Strikes.Restore(StrikesState, Func{ActorId, string, Attack?})"/>,
/// <see cref="Blasts.Restore(IEnumerable{LitState}, Func{string, Charge?})"/>, and <see cref="HeldHands.Restore(in HeldHandsState, Func{string, bool}?)"/>
/// (#13157, #13182, #13194).
/// </summary>
internal readonly record struct FightingRestoreReceipt(
    bool Restored,
    IReadOnlyList<string> DroppedAttacks,
    IReadOnlyList<string> DroppedCharges,
    IReadOnlyList<string>? DroppedHeldItems = null)
{
    internal IReadOnlyList<string> DroppedHeld => DroppedHeldItems ?? [];
    internal static FightingRestoreReceipt None { get; } = new(false, [], [], []);
}

/// <summary>
/// Complete persisted combat snapshot under <see cref="SaveManifest.CombatFighting"/> (#13157, #13181, #13182, #13194):
/// keeps blows, throws, recoveries, lunges, shots in flight, burning fuses, placed powder kegs, player &amp; actor
/// <see cref="DoingState"/>, player <see cref="GuardState"/>, <see cref="Pressure"/>, and two-hand <see cref="HeldHandsState"/> across saves.
/// </summary>
internal sealed record FightingSaveSnapshot(
    StrikesState Strikes,
    IReadOnlyList<LitState> LitCharges,
    IReadOnlyList<SavedPlacedCharge> PlacedCharges,
    ulong NextPlacedChargeOrdinal,
    DoingState PlayerDoing,
    GuardState PlayerGuard,
    float GuardBreath,
    string ActiveSwingWeaponId,
    Vector3 ActiveSwingAim,
    bool ActiveSwingIsThrow,
    float ActiveThrowSpeed,
    bool StrikesOwnsActiveSwing,
    ActorId? ActiveSwingTarget,
    float? ActiveSwingReachOverride,
    int SwingCount,
    bool HitAnyThisSwing,
    IReadOnlyList<SavedActorDoing> ActorDoings,
    PressureState? StrikesPlayerPressure,
    float PlayerPressureLeft,
    IReadOnlyList<ThreatOf> ActorThreats,
    IReadOnlyList<SavedActorOrigin> ActorOrigins,
    HeldHandsState? PlayerHands = null)
{
    internal static FightingSaveSnapshot Empty { get; } = new(
        Strikes: new StrikesState(1UL, [], []),
        LitCharges: [],
        PlacedCharges: [],
        NextPlacedChargeOrdinal: 0UL,
        PlayerDoing: new DoingState(),
        PlayerGuard: default,
        GuardBreath: 100f,
        ActiveSwingWeaponId: WeaponCatalog.BladeId,
        ActiveSwingAim: -Vector3.UnitZ,
        ActiveSwingIsThrow: false,
        ActiveThrowSpeed: 11.5f,
        StrikesOwnsActiveSwing: false,
        ActiveSwingTarget: null,
        ActiveSwingReachOverride: null,
        SwingCount: 0,
        HitAnyThisSwing: false,
        ActorDoings: [],
        StrikesPlayerPressure: null,
        PlayerPressureLeft: 0f,
        ActorThreats: [],
        ActorOrigins: [],
        PlayerHands: null);
}

/// <summary>
/// Strict fail-closed binary codec for <see cref="FightingSaveSnapshot"/> sealed under <see cref="SaveManifest.CombatFighting"/>
/// with <see cref="SaveEnvelope"/> integrity checks and bounded lengths (#13157, #13181, #13182).
/// </summary>
internal sealed class FightingStateCodec(SaveIdentity identity) : IProductStateCodec<FightingSaveSnapshot>
{
    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxUnderWay = 512;
    private const int MaxShots = 1024;
    private const int MaxLitCharges = 512;
    private const int MaxPlacedCharges = 512;
    private const int MaxActorDoings = 1024;
    private const int MaxThreats = 512;
    private const int MaxListIds = 256;
    private const int MaxStringBytes = 512;
    private const int MaxPlacedChargeRadius = 16;

    private const ulong FnvOffsetBasis = 0xCBF2_9CE4_8422_2325UL;
    private const ulong FnvPrime = 0x0000_0100_0000_01B3UL;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.CombatFighting;

    public void Encode(in FightingSaveSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(FightingSaveSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            // 1. StrikesState
            WriteStrikesState(w, state.Strikes);

            // 2. LitCharges (Blasts.Save)
            w.Write(state.LitCharges.Count);
            foreach (LitState lit in state.LitCharges)
                WriteLitState(w, lit);

            // 3. Placed powder charges
            w.Write(state.NextPlacedChargeOrdinal);
            w.Write(state.PlacedCharges.Count);
            foreach (SavedPlacedCharge placed in state.PlacedCharges)
            {
                w.Write(placed.Id);
                WriteString(w, placed.Place);
                WriteVector3(w, placed.WorldCentre);
                w.Write(placed.Radius);
                WriteString(w, placed.ChargeName);
                w.Write(placed.Ignited);
            }

            // 4. Player Doing, Guard, and active swing metadata
            WriteDoingState(w, state.PlayerDoing);
            WriteGuardState(w, state.PlayerGuard);
            w.Write(state.GuardBreath);
            WriteString(w, state.ActiveSwingWeaponId);
            WriteVector3(w, state.ActiveSwingAim);
            w.Write(state.ActiveSwingIsThrow);
            w.Write(state.ActiveThrowSpeed);
            w.Write(state.StrikesOwnsActiveSwing);
            WriteNullableActorId(w, state.ActiveSwingTarget);
            WriteNullableFloat(w, state.ActiveSwingReachOverride);
            w.Write(state.SwingCount);
            w.Write(state.HitAnyThisSwing);

            // 5. Active roster actor Doing states
            w.Write(state.ActorDoings.Count);
            foreach (SavedActorDoing entry in state.ActorDoings)
            {
                w.Write(entry.Who.Value);
                WriteDoingState(w, entry.Doing);
            }

            // 6. Pressure (Strikes pressure + standalone playerPressure / threats / creature doings)
            w.Write(state.StrikesPlayerPressure is not null);
            if (state.StrikesPlayerPressure is PressureState sp)
            {
                w.Write(sp.Left);
                w.Write(sp.Threats.Count);
                foreach (ThreatOf threat in sp.Threats)
                    WriteThreatOf(w, threat);
            }

            w.Write(state.PlayerPressureLeft);
            w.Write(state.ActorThreats.Count);
            foreach (ThreatOf threat in state.ActorThreats)
                WriteThreatOf(w, threat);

            // 7. Durable ActorOrigin identity map (so unhurt actors omitted by ActorLedger still remap cleanly on fresh load).
            w.Write(state.ActorOrigins.Count);
            foreach (SavedActorOrigin entry in state.ActorOrigins)
            {
                w.Write(entry.Who.Value);
                w.Write((byte)entry.Origin.Kind);
                WriteString(w, entry.Origin.Name);
                WriteNullableString(w, entry.Origin.Place);
                w.Write(entry.Origin.Seed);
            }

            // 8. Two-hand HeldHandsState (omits derived support/yielding fields, #13194).
            w.Write(state.PlayerHands.HasValue);
            if (state.PlayerHands is HeldHandsState playerHands)
            {
                WriteHeldHandState(w, playerHands.Right);
                WriteHeldHandState(w, playerHands.Left);
            }
        }

        byte[] raw = payload.ToArray();
        byte[] sealedBytes = SaveEnvelope.Allocate(Key, identity, Bounds, raw.Length);
        raw.CopyTo(sealedBytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(sealedBytes, ComputeFingerprint(raw));
        return sealedBytes;
    }

    public FightingSaveSnapshot Decode(ReadOnlySpan<byte> data)
    {
        int payloadLength = SaveEnvelope.Open(Key, identity, Bounds, data);
        ReadOnlySpan<byte> body = data.Slice(SaveEnvelope.HeaderBytes, payloadLength);
        SaveEnvelope.Verify(Key, data, ComputeFingerprint(body));

        int offset = 0;

        // 1. StrikesState
        StrikesState strikes = ReadStrikesState(body, ref offset);

        // 2. LitCharges
        int litCount = ReadCount(body, ref offset, MaxLitCharges, "lit charges");
        List<LitState> litCharges = new(litCount);
        for (int i = 0; i < litCount; i++)
            litCharges.Add(ReadLitState(body, ref offset));

        // 3. Placed charges
        ulong nextPlacedOrdinal = ReadUInt64(body, ref offset, "next placed ordinal");
        int placedCount = ReadCount(body, ref offset, MaxPlacedCharges, "placed charges");
        List<SavedPlacedCharge> placedCharges = new(placedCount);
        for (int i = 0; i < placedCount; i++)
        {
            ulong id = ReadUInt64(body, ref offset, "placed id");
            string place = ReadString(body, ref offset, "placed place");
            Vector3 centre = ReadVector3(body, ref offset, "placed centre");
            int radius = ReadInt32(body, ref offset, "placed radius");
            string chargeName = ReadString(body, ref offset, "placed charge name");
            bool ignited = ReadBool(body, ref offset, "placed ignited");
            if (radius < 1 || radius > MaxPlacedChargeRadius || string.IsNullOrEmpty(place) || string.IsNullOrEmpty(chargeName))
                throw new InvalidOperationException($"{Key.Key} holds an invalid placed powder charge.");
            placedCharges.Add(new SavedPlacedCharge(id, place, centre, radius, chargeName, ignited));
        }

        // 4. Player Doing, Guard, and active swing metadata
        DoingState playerDoing = ReadDoingState(body, ref offset);
        GuardState playerGuard = ReadGuardState(body, ref offset);
        float guardBreath = ReadFiniteFloat(body, ref offset, "guard breath");
        string activeSwingWeaponId = ReadString(body, ref offset, "active weapon id");
        Vector3 activeSwingAim = ReadVector3(body, ref offset, "active swing aim");
        bool activeSwingIsThrow = ReadBool(body, ref offset, "active swing is throw");
        float activeThrowSpeed = ReadFiniteFloat(body, ref offset, "active throw speed");
        bool strikesOwnsActiveSwing = ReadBool(body, ref offset, "strikes owns active swing");
        ActorId? activeSwingTarget = ReadNullableActorId(body, ref offset, "active swing target");
        float? activeSwingReachOverride = ReadNullableFiniteFloat(body, ref offset, "active swing reach");
        int swingCount = ReadInt32(body, ref offset, "swing count");
        bool hitAnyThisSwing = ReadBool(body, ref offset, "hit any this swing");

        // 5. Active roster actor Doing states
        int actorDoingCount = ReadCount(body, ref offset, MaxActorDoings, "actor doings");
        List<SavedActorDoing> actorDoings = new(actorDoingCount);
        for (int i = 0; i < actorDoingCount; i++)
        {
            ActorId who = new(ReadUInt64(body, ref offset, "actor doing id"));
            DoingState doing = ReadDoingState(body, ref offset);
            actorDoings.Add(new SavedActorDoing(who, doing));
        }

        // 6. Pressure
        bool hasStrikesPressure = ReadBool(body, ref offset, "has strikes pressure");
        PressureState? strikesPressure = null;
        if (hasStrikesPressure)
        {
            float left = ReadFiniteFloat(body, ref offset, "strikes pressure left");
            int threatCount = ReadCount(body, ref offset, MaxThreats, "strikes pressure threats");
            List<ThreatOf> threats = new(threatCount);
            for (int i = 0; i < threatCount; i++)
                threats.Add(ReadThreatOf(body, ref offset, "threat"));
            strikesPressure = new PressureState(left, threats);
        }

        float playerPressureLeft = ReadFiniteFloat(body, ref offset, "player pressure left");
        int actorThreatCount = ReadCount(body, ref offset, MaxThreats, "actor threats");
        List<ThreatOf> actorThreats = new(actorThreatCount);
        for (int i = 0; i < actorThreatCount; i++)
            actorThreats.Add(ReadThreatOf(body, ref offset, "actor threat"));

        // 7. Durable ActorOrigin identity map
        int actorOriginCount = ReadCount(body, ref offset, MaxActorDoings, "actor origins");
        List<SavedActorOrigin> actorOrigins = new(actorOriginCount);
        for (int i = 0; i < actorOriginCount; i++)
        {
            ActorId who = new(ReadUInt64(body, ref offset, "actor origin id"));
            OriginKind kind = (OriginKind)ReadByte(body, ref offset, "actor origin kind");
            string name = ReadString(body, ref offset, "actor origin name");
            string? place = ReadNullableString(body, ref offset, "actor origin place");
            ulong seed = ReadUInt64(body, ref offset, "actor origin seed");
            if (!Enum.IsDefined(kind)
                || string.IsNullOrWhiteSpace(name)
                || (kind == OriginKind.Seeded && string.IsNullOrWhiteSpace(place)))
            {
                throw new InvalidOperationException($"{Key.Key} holds an invalid actor origin record.");
            }
            actorOrigins.Add(new SavedActorOrigin(who, new ActorOrigin(kind, name, place, seed)));
        }

        // 8. Two-hand HeldHandsState (#13194)
        HeldHandsState? playerHands = null;
        if (ReadBool(body, ref offset, "has player hands"))
        {
            HeldHandState rightHand = ReadHeldHandState(body, ref offset);
            HeldHandState leftHand = ReadHeldHandState(body, ref offset);
            playerHands = new HeldHandsState(rightHand, leftHand);
        }

        if (offset != body.Length)
            throw new InvalidOperationException($"{Key.Key} has {body.Length - offset} trailing bytes.");

        FightingSaveSnapshot snapshot = new(
            Strikes: strikes,
            LitCharges: litCharges,
            PlacedCharges: placedCharges,
            NextPlacedChargeOrdinal: nextPlacedOrdinal,
            PlayerDoing: playerDoing,
            PlayerGuard: playerGuard,
            GuardBreath: guardBreath,
            ActiveSwingWeaponId: activeSwingWeaponId,
            ActiveSwingAim: activeSwingAim,
            ActiveSwingIsThrow: activeSwingIsThrow,
            ActiveThrowSpeed: activeThrowSpeed,
            StrikesOwnsActiveSwing: strikesOwnsActiveSwing,
            ActiveSwingTarget: activeSwingTarget,
            ActiveSwingReachOverride: activeSwingReachOverride,
            SwingCount: swingCount,
            HitAnyThisSwing: hitAnyThisSwing,
            ActorDoings: actorDoings,
            StrikesPlayerPressure: strikesPressure,
            PlayerPressureLeft: playerPressureLeft,
            ActorThreats: actorThreats,
            ActorOrigins: actorOrigins,
            PlayerHands: playerHands);

        Validate(snapshot);
        return snapshot;
    }

    private static void Validate(FightingSaveSnapshot state)
    {
        if (state.Strikes is null)
            throw new InvalidOperationException($"{Key.Key} is missing StrikesState.");
        if (state.Strikes.UnderWay.Count > MaxUnderWay || state.Strikes.Shots.Count > MaxShots)
            throw new InvalidOperationException($"{Key.Key} exceeds StrikesState bounds.");
        if (state.LitCharges.Count > MaxLitCharges || state.PlacedCharges.Count > MaxPlacedCharges)
            throw new InvalidOperationException($"{Key.Key} exceeds Blasts/placed-charge bounds.");
        if (state.ActorDoings.Count > MaxActorDoings
            || state.ActorThreats.Count > MaxThreats
            || state.ActorOrigins.Count > MaxActorDoings)
            throw new InvalidOperationException($"{Key.Key} exceeds actor doing/threat/origin bounds.");
        if (!float.IsFinite(state.GuardBreath) || state.GuardBreath < 0f)
            throw new InvalidOperationException($"{Key.Key} holds an invalid guard breath.");
        if (!float.IsFinite(state.ActiveThrowSpeed) || state.ActiveThrowSpeed < 0f)
            throw new InvalidOperationException($"{Key.Key} holds an invalid throw speed.");
        if (state.ActiveSwingReachOverride is float reach && (!float.IsFinite(reach) || reach < 0f))
            throw new InvalidOperationException($"{Key.Key} holds an invalid reach override.");
        if (state.SwingCount < 0)
            throw new InvalidOperationException($"{Key.Key} holds a negative swing count.");
        if (!float.IsFinite(state.PlayerPressureLeft) || state.PlayerPressureLeft < 0f)
            throw new InvalidOperationException($"{Key.Key} holds an invalid player pressure timer.");
        if (state.StrikesPlayerPressure is PressureState sp)
        {
            if (!float.IsFinite(sp.Left) || sp.Left < 0f || sp.Threats.Count > MaxThreats)
                throw new InvalidOperationException($"{Key.Key} holds an invalid Strikes pressure record.");
            foreach (ThreatOf threat in sp.Threats)
                ValidateThreatState(threat.State);
        }
        foreach (ThreatOf threat in state.ActorThreats)
            ValidateThreatState(threat.State);
        foreach (UnderWayState one in state.Strikes.UnderWay)
        {
            ValidateHandName(one.Hand);
            if (!Enum.IsDefined(one.Is))
                throw new InvalidOperationException($"{Key.Key} holds an unknown DoingIs value.");
            if (one.Settled is Spared settled && !Enum.IsDefined(settled))
                throw new InvalidOperationException($"{Key.Key} holds an unknown Spared value.");
            if (one.Making is HeldState mk) ValidateHandName(mk.Hand);
            if (one.Ready is HeldState rd) ValidateHandName(rd.Hand);
            if (one.Up is UpheldState up && up.Turn < 0)
                throw new InvalidOperationException($"{Key.Key} holds a negative UpheldState.Turn value.");
        }
        foreach (ShotState shot in state.Strikes.Shots)
        {
            if (!Enum.IsDefined(shot.Spared))
                throw new InvalidOperationException($"{Key.Key} holds an unknown shot Spared value.");
        }
        ValidateDoing(state.PlayerDoing);
        ValidateGuard(state.PlayerGuard);
        foreach (SavedActorDoing entry in state.ActorDoings) ValidateDoing(entry.Doing);
        if (state.PlayerHands is HeldHandsState playerHands)
        {
            ValidateHeldHand(playerHands.Right);
            ValidateHeldHand(playerHands.Left);
        }
    }

    private static void ValidateHeldHand(in HeldHandState hand)
    {
        if (!Enum.IsDefined(hand.Phase))
            throw new InvalidOperationException($"{Key.Key} holds an unknown HeldPhase value.");
        if ((hand.WorkNeeds & ~Hands.Both) != 0)
            throw new InvalidOperationException($"{Key.Key} holds an invalid HeldHandState.WorkNeeds value.");
        if (!float.IsFinite(hand.Lowered) || hand.Lowered < 0f || hand.Lowered > 1f)
            throw new InvalidOperationException($"{Key.Key} holds an out-of-range HeldHandState.Lowered value.");
        if (!float.IsFinite(hand.RegripLeft) || hand.RegripLeft < 0f
            || !float.IsFinite(hand.RegripTotal) || hand.RegripTotal < 0f
            || !float.IsFinite(hand.WorkDelay) || hand.WorkDelay < 0f
            || !float.IsFinite(hand.WorkRegrip) || hand.WorkRegrip < 0f)
        {
            throw new InvalidOperationException($"{Key.Key} holds an invalid HeldHandState timer value.");
        }
    }

    private static void ValidateHandName(string? hand)
    {
        if (hand is not (null or "both" or "right" or "left" or "none"))
            throw new InvalidOperationException($"{Key.Key} holds an invalid hand lane '{hand}'.");
    }

    private static void ValidateDoing(in DoingState doing)
    {
        if (!Enum.IsDefined(doing.Is))
            throw new InvalidOperationException($"{Key.Key} holds an unknown DoingState.Is value.");
        if (!float.IsFinite(doing.PushWhole.X) || !float.IsFinite(doing.PushWhole.Y) || !float.IsFinite(doing.PushWhole.Z))
            throw new InvalidOperationException($"{Key.Key} holds a non-finite DoingState.PushWhole value.");
        if (!float.IsFinite(doing.PushTakes) || doing.PushTakes < 0f)
            throw new InvalidOperationException($"{Key.Key} holds an invalid DoingState.PushTakes value.");
        if (doing.Fallen is float fallen && (!float.IsFinite(fallen) || fallen < 0f))
            throw new InvalidOperationException($"{Key.Key} holds an invalid DoingState.Fallen value.");
        if (doing.Blow is BlowState b) ValidateBlow(in b);
        if (doing.Left is BlowState l) ValidateBlow(in l);
        if (doing.None is BlowState n) ValidateBlow(in n);
    }

    private static void ValidateBlow(in BlowState blow)
    {
        if (!Enum.IsDefined(blow.Is))
            throw new InvalidOperationException($"{Key.Key} holds an unknown BlowState.Is value.");
        if ((blow.Hands & ~Hands.Both) != 0)
            throw new InvalidOperationException($"{Key.Key} holds an invalid BlowState.Hands value.");
    }

    private static void ValidateGuard(in GuardState guard)
    {
        if (!Enum.IsDefined(guard.Does))
            throw new InvalidOperationException($"{Key.Key} holds an unknown GuardState.Does value.");
    }

    private static void ValidateThreatState(in ThreatState threat)
    {
        if (!float.IsFinite(threat.SinceKnown) || threat.SinceKnown < 0f
            || !float.IsFinite(threat.Waited) || threat.Waited < 0f
            || !float.IsFinite(threat.SinceAsked) || threat.SinceAsked < 0f)
        {
            throw new InvalidOperationException($"{Key.Key} holds an invalid ThreatState timer value.");
        }
    }

    private static void WriteThreatOf(BinaryWriter w, in ThreatOf threat)
    {
        w.Write(threat.Who.Value);
        w.Write(threat.State.SinceKnown);
        w.Write(threat.State.HasShot);
        w.Write(threat.State.WantsTurn);
        w.Write(threat.State.Waited);
        w.Write(threat.State.SinceAsked);
    }

    private static ThreatOf ReadThreatOf(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        ActorId who = new(ReadUInt64(body, ref offset, $"{label} id"));
        float sinceKnown = ReadFiniteFloat(body, ref offset, $"{label} since known");
        bool hasShot = ReadBool(body, ref offset, $"{label} has shot");
        bool wantsTurn = ReadBool(body, ref offset, $"{label} wants turn");
        float waited = ReadFiniteFloat(body, ref offset, $"{label} waited");
        float sinceAsked = ReadFiniteFloat(body, ref offset, $"{label} since asked");
        return new ThreatOf(who, new ThreatState
        {
            SinceKnown = sinceKnown,
            HasShot = hasShot,
            WantsTurn = wantsTurn,
            Waited = waited,
            SinceAsked = sinceAsked,
        });
    }

    // --- Writers ---

    private static void WriteStrikesState(BinaryWriter w, StrikesState strikes)
    {
        w.Write(strikes.NextDeed);
        w.Write(strikes.UnderWay.Count);
        foreach (UnderWayState one in strikes.UnderWay)
        {
            w.Write(one.Who.Value);
            WriteNullableString(w, one.Hand);
            WriteNullableString(w, one.Attack);
            w.Write(one.Deed);
            WriteNullableFloat(w, one.Starts);
            w.Write((byte)one.Is);
            w.Write(one.IsHeld);
            WriteBlowTimes(w, one.Times);
            w.Write(one.Before);
            w.Write(one.Into);
            w.Write(one.Start);
            w.Write(one.Opens);
            w.Write(one.Commits);
            w.Write(one.Committed);
            WriteNullableActorId(w, one.At);
            WriteVector3(w, one.Aim);
            w.Write(one.IsAimed);
            w.Write(one.Loosed);
            w.Write(one.IsOver);
            w.Write(one.IsRelease);
            WriteNullableSpot(w, one.Spot);
            w.Write(one.Settled.HasValue);
            if (one.Settled is Spared settled) w.Write((byte)settled);
            w.Write(one.AimedOn);
            w.Write(one.Longer);
            w.Write(one.Kept);
            w.Write(one.HasLetGo);
            w.Write(one.Count);
            WriteNullableActorList(w, one.Struck);
            WriteNullableUInt64List(w, one.Broken);
            WriteNullableHeld(w, one.Making);
            WriteNullableHeld(w, one.Ready);
            WriteNullableUpheld(w, one.Up);
            WriteNullableLunge(w, one.Lunge);
        }

        w.Write(strikes.Shots.Count);
        foreach (ShotState shot in strikes.Shots)
        {
            w.Write(shot.By.Value);
            WriteString(w, shot.Attack);
            w.Write(shot.Deed);
            WriteString(w, shot.Place);
            WriteVector3(w, shot.At);
            WriteVector3(w, shot.Way);
            w.Write(shot.Gone);
            w.Write(shot.Force);
            WriteNullableActorId(w, shot.Whom);
            w.Write(shot.Inside);
            w.Write(shot.Passed);
            WriteNullableUInt64List(w, shot.Broken);
            w.Write((byte)shot.Spared);
        }
    }

    private static void WriteLitState(BinaryWriter w, LitState lit)
    {
        WriteString(w, lit.Of);
        WriteString(w, lit.Place);
        WriteVector3(w, lit.At);
        WriteVector3(w, lit.Going);
        WriteQuaternion(w, lit.Turn);
        w.Write(lit.Fuse);
        WriteNullableActorId(w, lit.By);
        WriteNullableActorId(w, lit.Holder);
        w.Write(lit.Thing.HasValue);
        if (lit.Thing is Breakable thing)
        {
            w.Write(thing.Key);
            WriteVector3(w, thing.Min);
            WriteVector3(w, thing.Max);
        }
        w.Write(lit.Deed);
    }

    private static void WriteDoingState(BinaryWriter w, in DoingState doing)
    {
        w.Write((byte)doing.Is);
        w.Write(doing.Into);
        w.Write(doing.Lasts);
        w.Write(doing.IsOpen);
        WriteVector3(w, doing.Push);
        w.Write(doing.PushLasts);
        WriteVector3(w, doing.PushWhole);
        w.Write(doing.PushTakes);
        WriteVector3(w, doing.Goes);
        WriteNullableFloat(w, doing.Fallen);
        w.Write(doing.SinceFlinch);
        w.Write(doing.Count);
        w.Write(doing.Rise);
        w.Write(doing.Longer);
        WriteNullableBlowState(w, doing.Blow);
        WriteNullableBlowState(w, doing.Left);
        WriteNullableBlowState(w, doing.None);
    }

    private static void WriteNullableBlowState(BinaryWriter w, BlowState? blow)
    {
        w.Write(blow.HasValue);
        if (blow is not BlowState b) return;
        WriteBlowTimes(w, b.Times);
        w.Write(b.Before);
        w.Write(b.Committed);
        w.Write(b.Commits);
        w.Write(b.Ended);
        w.Write(b.Hits);
        w.Write(b.Opens);
        w.Write(b.IsHeld);
        w.Write((byte)b.Is);
        w.Write(b.Into);
        w.Write((byte)b.Hands);
    }

    private static void WriteGuardState(BinaryWriter w, in GuardState guard)
    {
        w.Write((byte)guard.Does);
        w.Write(guard.Into);
        w.Write(guard.Height);
        w.Write(guard.Since);
        w.Write(guard.Up);
        w.Write(guard.Counted);
        w.Write(guard.WasDown);
        w.Write(guard.Tires);
        w.Write(guard.Out);
        w.Write(guard.Held);
        w.Write(guard.Asked);
        w.Write(guard.Anew);
    }

    private static void WriteHeldHandState(BinaryWriter w, in HeldHandState hand)
    {
        WriteNullableString(w, hand.Requested);
        WriteNullableString(w, hand.Shown);
        w.Write((byte)hand.Phase);
        w.Write(hand.Lowered);
        w.Write(hand.RegripLeft);
        w.Write(hand.RegripTotal);
        w.Write(hand.Stowed);
        w.Write((byte)hand.WorkNeeds);
        w.Write(hand.WorkDelay);
        w.Write(hand.WorkRegrip);
    }

    private static void WriteBlowTimes(BinaryWriter w, in BlowTimes times)
    {
        w.Write(times.Back);
        w.Write(times.Strike);
        w.Write(times.Recovery);
        w.Write(times.Holds);
        WriteNullableFloat(w, times.Commits);
    }

    private static void WriteNullableHeld(BinaryWriter w, HeldState? held)
    {
        w.Write(held is not null);
        if (held is null) return;
        WriteString(w, held.Attack);
        w.Write(held.Deed);
        WriteNullableActorId(w, held.At);
        w.Write(held.Aim.HasValue);
        if (held.Aim is Vector3 aim) WriteVector3(w, aim);
        w.Write(held.For);
        w.Write(held.LetsGo);
        w.Write(held.Refused);
        WriteNullableFloat(w, held.Starts);
        WriteNullableString(w, held.Hand);
    }

    private static void WriteNullableUpheld(BinaryWriter w, UpheldState? up)
    {
        w.Write(up is not null);
        if (up is null) return;
        WriteNullableActorId(w, up.At);
        w.Write(up.For);
        w.Write(up.Beats);
        WriteVector3(w, up.Wants);
        w.Write(up.Far);
        w.Write(up.Met.Count);
        foreach (UpheldMet met in up.Met)
        {
            w.Write(met.Who.Value);
            w.Write(met.Lost);
        }
        w.Write(up.Spared.Count);
        foreach (ActorId id in up.Spared) w.Write(id.Value);
        w.Write(up.Turn);
    }

    private static void WriteNullableLunge(BinaryWriter w, LungeState? lunge)
    {
        w.Write(lunge is not null);
        if (lunge is null) return;
        WriteString(w, lunge.Place);
        w.Write(lunge.IsCommitted);
        WriteVector3(w, lunge.From);
        w.Write(lunge.Comes);
        w.Write(lunge.Committed);
        w.Write(lunge.Rise);
        w.Write(lunge.Spin);
        WriteNullableActorList(w, lunge.Waiting);
    }

    private static void WriteNullableSpot(BinaryWriter w, Spot? spot)
    {
        w.Write(spot.HasValue);
        if (spot is not Spot s) return;
        WriteString(w, s.Place);
        WriteVector3(w, s.Feet);
        WriteQuaternion(w, s.Turn);
    }

    private static void WriteNullableActorList(BinaryWriter w, IReadOnlyList<ActorId>? ids)
    {
        w.Write(ids is not null);
        if (ids is null) return;
        w.Write(ids.Count);
        foreach (ActorId id in ids) w.Write(id.Value);
    }

    private static void WriteNullableUInt64List(BinaryWriter w, IReadOnlyList<ulong>? values)
    {
        w.Write(values is not null);
        if (values is null) return;
        w.Write(values.Count);
        foreach (ulong v in values) w.Write(v);
    }

    private static void WriteNullableActorId(BinaryWriter w, ActorId? id)
    {
        w.Write(id.HasValue);
        if (id is ActorId a) w.Write(a.Value);
    }

    private static void WriteNullableFloat(BinaryWriter w, float? value)
    {
        w.Write(value.HasValue);
        if (value is float f) w.Write(f);
    }

    private static void WriteVector3(BinaryWriter w, in Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static void WriteQuaternion(BinaryWriter w, in Quaternion q)
    {
        w.Write(q.X);
        w.Write(q.Y);
        w.Write(q.Z);
        w.Write(q.W);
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

    private static StrikesState ReadStrikesState(ReadOnlySpan<byte> body, ref int offset)
    {
        ulong nextDeed = ReadUInt64(body, ref offset, "strikes nextDeed");
        int underWayCount = ReadCount(body, ref offset, MaxUnderWay, "strikes underWay");
        List<UnderWayState> underWay = new(underWayCount);
        for (int i = 0; i < underWayCount; i++)
        {
            ActorId who = new(ReadUInt64(body, ref offset, "underWay who"));
            string? hand = ReadNullableString(body, ref offset, "underWay hand");
            string? attack = ReadNullableString(body, ref offset, "underWay attack");
            ulong deed = ReadUInt64(body, ref offset, "underWay deed");
            float? starts = ReadNullableFiniteFloat(body, ref offset, "underWay starts");
            DoingIs isDoing = (DoingIs)ReadByte(body, ref offset, "underWay is");
            bool isHeld = ReadBool(body, ref offset, "underWay isHeld");
            BlowTimes times = ReadBlowTimes(body, ref offset);
            float before = ReadFiniteFloat(body, ref offset, "underWay before");
            float into = ReadFiniteFloat(body, ref offset, "underWay into");
            float start = ReadFiniteFloat(body, ref offset, "underWay start");
            float opens = ReadFiniteFloat(body, ref offset, "underWay opens");
            bool commits = ReadBool(body, ref offset, "underWay commits");
            float committed = ReadFiniteFloat(body, ref offset, "underWay committed");
            ActorId? at = ReadNullableActorId(body, ref offset, "underWay at");
            Vector3 aim = ReadVector3(body, ref offset, "underWay aim");
            bool isAimed = ReadBool(body, ref offset, "underWay isAimed");
            bool loosed = ReadBool(body, ref offset, "underWay loosed");
            bool isOver = ReadBool(body, ref offset, "underWay isOver");
            bool isRelease = ReadBool(body, ref offset, "underWay isRelease");
            Spot? spot = ReadNullableSpot(body, ref offset);
            Spared? settled = ReadBool(body, ref offset, "underWay has settled")
                ? (Spared)ReadByte(body, ref offset, "underWay settled")
                : null;
            float aimedOn = ReadFiniteFloat(body, ref offset, "underWay aimedOn");
            float longer = ReadFiniteFloat(body, ref offset, "underWay longer");
            float kept = ReadFiniteFloat(body, ref offset, "underWay kept");
            bool hasLetGo = ReadBool(body, ref offset, "underWay hasLetGo");
            uint count = ReadUInt32(body, ref offset, "underWay count");
            IReadOnlyList<ActorId>? struck = ReadNullableActorList(body, ref offset, "underWay struck");
            IReadOnlyList<ulong>? broken = ReadNullableUInt64List(body, ref offset, "underWay broken");
            HeldState? making = ReadNullableHeld(body, ref offset);
            HeldState? ready = ReadNullableHeld(body, ref offset);
            UpheldState? up = ReadNullableUpheld(body, ref offset);
            LungeState? lunge = ReadNullableLunge(body, ref offset);

            underWay.Add(new UnderWayState(who)
            {
                Hand = hand,
                Attack = attack,
                Deed = deed,
                Starts = starts,
                Is = isDoing,
                IsHeld = isHeld,
                Times = times,
                Before = before,
                Into = into,
                Start = start,
                Opens = opens,
                Commits = commits,
                Committed = committed,
                At = at,
                Aim = aim,
                IsAimed = isAimed,
                Loosed = loosed,
                IsOver = isOver,
                IsRelease = isRelease,
                Spot = spot,
                Settled = settled,
                AimedOn = aimedOn,
                Longer = longer,
                Kept = kept,
                HasLetGo = hasLetGo,
                Count = count,
                Struck = struck,
                Broken = broken,
                Making = making,
                Ready = ready,
                Up = up,
                Lunge = lunge,
            });
        }

        int shotCount = ReadCount(body, ref offset, MaxShots, "strikes shots");
        List<ShotState> shots = new(shotCount);
        for (int i = 0; i < shotCount; i++)
        {
            ActorId by = new(ReadUInt64(body, ref offset, "shot by"));
            string attack = ReadString(body, ref offset, "shot attack");
            ulong deed = ReadUInt64(body, ref offset, "shot deed");
            string place = ReadString(body, ref offset, "shot place");
            Vector3 at = ReadVector3(body, ref offset, "shot at");
            Vector3 way = ReadVector3(body, ref offset, "shot way");
            float gone = ReadFiniteFloat(body, ref offset, "shot gone");
            float force = ReadFiniteFloat(body, ref offset, "shot force");
            ActorId? whom = ReadNullableActorId(body, ref offset, "shot whom");
            float inside = ReadFiniteFloat(body, ref offset, "shot inside");
            int passed = ReadInt32(body, ref offset, "shot passed");
            IReadOnlyList<ulong>? broken = ReadNullableUInt64List(body, ref offset, "shot broken");
            Spared spared = (Spared)ReadByte(body, ref offset, "shot spared");
            shots.Add(new ShotState(by, attack, deed, place, at, way, gone, force, whom, inside, passed, broken, spared));
        }

        return new StrikesState(nextDeed, underWay, shots);
    }

    private static LitState ReadLitState(ReadOnlySpan<byte> body, ref int offset)
    {
        string of = ReadString(body, ref offset, "lit of");
        string place = ReadString(body, ref offset, "lit place");
        Vector3 at = ReadVector3(body, ref offset, "lit at");
        Vector3 going = ReadVector3(body, ref offset, "lit going");
        Quaternion turn = ReadQuaternion(body, ref offset, "lit turn");
        float fuse = ReadFiniteFloat(body, ref offset, "lit fuse");
        ActorId? by = ReadNullableActorId(body, ref offset, "lit by");
        ActorId? holder = ReadNullableActorId(body, ref offset, "lit holder");
        Breakable? thing = null;
        if (ReadBool(body, ref offset, "lit has thing"))
        {
            ulong key = ReadUInt64(body, ref offset, "lit thing key");
            Vector3 min = ReadVector3(body, ref offset, "lit thing min");
            Vector3 max = ReadVector3(body, ref offset, "lit thing max");
            thing = new Breakable(key, min, max);
        }
        ulong deed = ReadUInt64(body, ref offset, "lit deed");
        return new LitState(of, place, at, going, turn, fuse, by, holder, thing, deed);
    }

    private static DoingState ReadDoingState(ReadOnlySpan<byte> body, ref int offset)
    {
        DoingIs isDoing = (DoingIs)ReadByte(body, ref offset, "doing is");
        float into = ReadFiniteFloat(body, ref offset, "doing into");
        float lasts = ReadFiniteFloat(body, ref offset, "doing lasts");
        bool isOpen = ReadBool(body, ref offset, "doing isOpen");
        Vector3 push = ReadVector3(body, ref offset, "doing push");
        float pushLasts = ReadFiniteFloat(body, ref offset, "doing pushLasts");
        Vector3 pushWhole = ReadVector3(body, ref offset, "doing pushWhole");
        float pushTakes = ReadFiniteFloat(body, ref offset, "doing pushTakes");
        Vector3 goes = ReadVector3(body, ref offset, "doing goes");
        float? fallen = ReadNullableFiniteFloat(body, ref offset, "doing fallen");
        float sinceFlinch = ReadFiniteFloat(body, ref offset, "doing sinceFlinch");
        uint count = ReadUInt32(body, ref offset, "doing count");
        float rise = ReadFiniteFloat(body, ref offset, "doing rise");
        float longer = ReadFiniteFloat(body, ref offset, "doing longer");
        BlowState? blow = ReadNullableBlowState(body, ref offset);
        BlowState? left = ReadNullableBlowState(body, ref offset);
        BlowState? none = ReadNullableBlowState(body, ref offset);
        return new DoingState
        {
            Is = isDoing,
            Into = into,
            Lasts = lasts,
            IsOpen = isOpen,
            Push = push,
            PushLasts = pushLasts,
            PushWhole = pushWhole,
            PushTakes = pushTakes,
            Goes = goes,
            Fallen = fallen,
            SinceFlinch = sinceFlinch,
            Count = count,
            Rise = rise,
            Longer = longer,
            Blow = blow,
            Left = left,
            None = none,
        };
    }

    private static BlowState? ReadNullableBlowState(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "has blow state")) return null;
        BlowTimes times = ReadBlowTimes(body, ref offset);
        float before = ReadFiniteFloat(body, ref offset, "blow before");
        float committed = ReadFiniteFloat(body, ref offset, "blow committed");
        bool commits = ReadBool(body, ref offset, "blow commits");
        bool ended = ReadBool(body, ref offset, "blow ended");
        bool hits = ReadBool(body, ref offset, "blow hits");
        float opens = ReadFiniteFloat(body, ref offset, "blow opens");
        bool isHeld = ReadBool(body, ref offset, "blow isHeld");
        DoingIs isDoing = (DoingIs)ReadByte(body, ref offset, "blow is");
        float into = ReadFiniteFloat(body, ref offset, "blow into");
        Hands hands = (Hands)ReadByte(body, ref offset, "blow hands");
        return new BlowState(times, before, committed, commits, ended, hits, opens, isHeld, isDoing, into, hands);
    }

    private static GuardState ReadGuardState(ReadOnlySpan<byte> body, ref int offset)
    {
        GuardIs does = (GuardIs)ReadByte(body, ref offset, "guard does");
        float into = ReadFiniteFloat(body, ref offset, "guard into");
        float height = ReadFiniteFloat(body, ref offset, "guard height");
        float since = ReadFiniteFloat(body, ref offset, "guard since");
        float up = ReadFiniteFloat(body, ref offset, "guard up");
        float counted = ReadFiniteFloat(body, ref offset, "guard counted");
        float wasDown = ReadFiniteFloat(body, ref offset, "guard wasDown");
        float tires = ReadFiniteFloat(body, ref offset, "guard tires");
        bool isOut = ReadBool(body, ref offset, "guard out");
        bool held = ReadBool(body, ref offset, "guard held");
        bool asked = ReadBool(body, ref offset, "guard asked");
        bool anew = ReadBool(body, ref offset, "guard anew");
        return new GuardState(does, into, height, since, up, counted, wasDown, tires, isOut, held, asked, anew);
    }

    private static HeldHandState ReadHeldHandState(ReadOnlySpan<byte> body, ref int offset)
    {
        string? requested = ReadNullableString(body, ref offset, "held requested");
        string? shown = ReadNullableString(body, ref offset, "held shown");
        HeldPhase phase = (HeldPhase)ReadByte(body, ref offset, "held phase");
        float lowered = ReadFiniteFloat(body, ref offset, "held lowered");
        float regripLeft = ReadFiniteFloat(body, ref offset, "held regripLeft");
        float regripTotal = ReadFiniteFloat(body, ref offset, "held regripTotal");
        bool stowed = ReadBool(body, ref offset, "held stowed");
        Hands workNeeds = (Hands)ReadByte(body, ref offset, "held workNeeds");
        float workDelay = ReadFiniteFloat(body, ref offset, "held workDelay");
        float workRegrip = ReadFiniteFloat(body, ref offset, "held workRegrip");
        return new HeldHandState(
            requested,
            shown,
            phase,
            lowered,
            regripLeft,
            regripTotal,
            stowed,
            workNeeds,
            workDelay,
            workRegrip);
    }

    private static BlowTimes ReadBlowTimes(ReadOnlySpan<byte> body, ref int offset)
    {
        float back = ReadFiniteFloat(body, ref offset, "times back");
        float strike = ReadFiniteFloat(body, ref offset, "times strike");
        float recovery = ReadFiniteFloat(body, ref offset, "times recovery");
        float holds = ReadFiniteFloat(body, ref offset, "times holds");
        float? commits = ReadNullableFiniteFloat(body, ref offset, "times commits");
        return new BlowTimes(back, strike, recovery) { Holds = holds, Commits = commits };
    }

    private static HeldState? ReadNullableHeld(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "has held")) return null;
        string attack = ReadString(body, ref offset, "held attack");
        ulong deed = ReadUInt64(body, ref offset, "held deed");
        ActorId? at = ReadNullableActorId(body, ref offset, "held at");
        Vector3? aim = ReadBool(body, ref offset, "held has aim") ? ReadVector3(body, ref offset, "held aim") : null;
        float forSec = ReadFiniteFloat(body, ref offset, "held for");
        bool letsGo = ReadBool(body, ref offset, "held letsGo");
        bool refused = ReadBool(body, ref offset, "held refused");
        float? starts = ReadNullableFiniteFloat(body, ref offset, "held starts");
        string? hand = ReadNullableString(body, ref offset, "held hand");
        return new HeldState(attack, deed, at, aim, forSec, letsGo, refused, starts, hand);
    }

    private static UpheldState? ReadNullableUpheld(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "has upheld")) return null;
        ActorId? at = ReadNullableActorId(body, ref offset, "upheld at");
        float forSec = ReadFiniteFloat(body, ref offset, "upheld for");
        int beats = ReadInt32(body, ref offset, "upheld beats");
        Vector3 wants = ReadVector3(body, ref offset, "upheld wants");
        float far = ReadFiniteFloat(body, ref offset, "upheld far");
        int metCount = ReadCount(body, ref offset, MaxListIds, "upheld met");
        List<UpheldMet> met = new(metCount);
        for (int i = 0; i < metCount; i++)
        {
            ActorId who = new(ReadUInt64(body, ref offset, "upheld met who"));
            double lost = ReadFiniteDouble(body, ref offset, "upheld met lost");
            met.Add(new UpheldMet(who, lost));
        }
        int sparedCount = ReadCount(body, ref offset, MaxListIds, "upheld spared");
        List<ActorId> spared = new(sparedCount);
        for (int i = 0; i < sparedCount; i++)
            spared.Add(new ActorId(ReadUInt64(body, ref offset, "upheld spared id")));
        int turn = ReadInt32(body, ref offset, "upheld turn");
        return new UpheldState(at, forSec, beats, wants, far, met, spared) { Turn = turn };
    }

    private static LungeState? ReadNullableLunge(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "has lunge")) return null;
        string place = ReadString(body, ref offset, "lunge place");
        bool isCommitted = ReadBool(body, ref offset, "lunge isCommitted");
        Vector3 from = ReadVector3(body, ref offset, "lunge from");
        float comes = ReadFiniteFloat(body, ref offset, "lunge comes");
        double committed = ReadFiniteDouble(body, ref offset, "lunge committed");
        float rise = ReadFiniteFloat(body, ref offset, "lunge rise");
        float spin = ReadFiniteFloat(body, ref offset, "lunge spin");
        IReadOnlyList<ActorId>? waiting = ReadNullableActorList(body, ref offset, "lunge waiting");
        return new LungeState(place, isCommitted, from, comes, committed, rise, spin, waiting);
    }

    private static Spot? ReadNullableSpot(ReadOnlySpan<byte> body, ref int offset)
    {
        if (!ReadBool(body, ref offset, "has spot")) return null;
        string place = ReadString(body, ref offset, "spot place");
        Vector3 feet = ReadVector3(body, ref offset, "spot feet");
        Quaternion turn = ReadQuaternion(body, ref offset, "spot turn");
        return new Spot(place, feet, turn);
    }

    private static IReadOnlyList<ActorId>? ReadNullableActorList(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (!ReadBool(body, ref offset, $"has {label}")) return null;
        int count = ReadCount(body, ref offset, MaxListIds, label);
        List<ActorId> list = new(count);
        for (int i = 0; i < count; i++)
            list.Add(new ActorId(ReadUInt64(body, ref offset, label)));
        return list;
    }

    private static IReadOnlyList<ulong>? ReadNullableUInt64List(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (!ReadBool(body, ref offset, $"has {label}")) return null;
        int count = ReadCount(body, ref offset, MaxListIds, label);
        List<ulong> list = new(count);
        for (int i = 0; i < count; i++)
            list.Add(ReadUInt64(body, ref offset, label));
        return list;
    }

    private static ActorId? ReadNullableActorId(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, $"has {label}")
            ? new ActorId(ReadUInt64(body, ref offset, label))
            : null;

    private static float? ReadNullableFiniteFloat(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, $"has {label}")
            ? ReadFiniteFloat(body, ref offset, label)
            : null;

    private static byte ReadByte(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + 1 > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        return body[offset++];
    }

    private static bool ReadBool(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        byte raw = ReadByte(body, ref offset, label);
        if (raw > 1)
            throw new InvalidOperationException($"{Key.Key} holds non-boolean byte {raw} for {label}.");
        return raw == 1;
    }

    private static int ReadInt32(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + sizeof(int) > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        int value = BinaryPrimitives.ReadInt32LittleEndian(body[offset..]);
        offset += sizeof(int);
        return value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + sizeof(uint) > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
        offset += sizeof(uint);
        return value;
    }

    private static ulong ReadUInt64(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + sizeof(ulong) > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(body[offset..]);
        offset += sizeof(ulong);
        return value;
    }

    private static float ReadFiniteFloat(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + sizeof(float) > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        float value = BinaryPrimitives.ReadSingleLittleEndian(body[offset..]);
        offset += sizeof(float);
        if (!float.IsFinite(value))
            throw new InvalidOperationException($"{Key.Key} holds a non-finite float for {label}.");
        return value;
    }

    private static double ReadFiniteDouble(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        if (offset + sizeof(double) > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        double value = BinaryPrimitives.ReadDoubleLittleEndian(body[offset..]);
        offset += sizeof(double);
        if (!double.IsFinite(value))
            throw new InvalidOperationException($"{Key.Key} holds a non-finite double for {label}.");
        return value;
    }

    private static Vector3 ReadVector3(ReadOnlySpan<byte> body, ref int offset, string label) =>
        new(
            ReadFiniteFloat(body, ref offset, $"{label}.X"),
            ReadFiniteFloat(body, ref offset, $"{label}.Y"),
            ReadFiniteFloat(body, ref offset, $"{label}.Z"));

    private static Quaternion ReadQuaternion(ReadOnlySpan<byte> body, ref int offset, string label) =>
        new(
            ReadFiniteFloat(body, ref offset, $"{label}.X"),
            ReadFiniteFloat(body, ref offset, $"{label}.Y"),
            ReadFiniteFloat(body, ref offset, $"{label}.Z"),
            ReadFiniteFloat(body, ref offset, $"{label}.W"));

    private static int ReadCount(ReadOnlySpan<byte> body, ref int offset, int max, string label)
    {
        int count = ReadInt32(body, ref offset, label);
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} declares out-of-range count {count} for {label}.");
        return count;
    }

    private static string ReadString(ReadOnlySpan<byte> body, ref int offset, string label)
    {
        int len = ReadCount(body, ref offset, MaxStringBytes, $"{label} length");
        if (offset + len > body.Length)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly reading {label}.");
        string result = Encoding.UTF8.GetString(body.Slice(offset, len));
        offset += len;
        return result;
    }

    private static string? ReadNullableString(ReadOnlySpan<byte> body, ref int offset, string label) =>
        ReadBool(body, ref offset, $"has {label}")
            ? ReadString(body, ref offset, label)
            : null;

    private ulong ComputeFingerprint(ReadOnlySpan<byte> raw)
    {
        ulong hash = FnvOffsetBasis ^ identity.Seed;
        for (int i = 0; i < raw.Length; i++)
            hash = unchecked((hash ^ raw[i]) * FnvPrime);
        return hash;
    }
}
