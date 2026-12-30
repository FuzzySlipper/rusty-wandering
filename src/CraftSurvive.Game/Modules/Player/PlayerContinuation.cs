using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// What a player carries from one session of a world into the next: where their feet stand in
/// world coordinates, which way they look, their health and defeats, what they have earned,
/// their <see cref="OnFootState"/> stance (standing/crouched + waiting stand; running is never saved),
/// and their place-coordinate <see cref="RecoveryState"/> (always revalidated on reload).
/// Level is not stored; it follows from experience by the progression rules.
/// </summary>
internal readonly record struct PlayerContinuation(
    double FeetX,
    double FeetY,
    double FeetZ,
    double YawRadians,
    double PitchRadians,
    int Health,
    int Defeats,
    int Experience,
    int ItemsCollected,
    CharacterStance Stance = CharacterStance.Standing,
    bool StandWaits = false,
    bool HasLastSound = false,
    double LastSoundX = 0d,
    double LastSoundY = 0d,
    double LastSoundZ = 0d,
    float LastSoundYaw = 0f,
    CharacterStance LastSoundStance = CharacterStance.Standing,
    bool RecoveryHeld = false)
{
    /// <summary>Reconstructs the saved <see cref="OnFootState"/>.</summary>
    internal OnFootState ToOnFootState() => new(Stance, Stance == CharacterStance.Crouched && StandWaits);

    /// <summary>Reconstructs the saved <see cref="RecoveryState"/> in <paramref name="place"/> coordinates.</summary>
    internal RecoveryState ToRecoveryState(string place, float capsuleRadius, float standingHeight, float crouchedHeight)
    {
        if (!HasLastSound)
            return new RecoveryState(null, null, CharacterStance.Standing, RecoveryHeld, Last: null);

        Spot sound = new(place, new Vector3((float)LastSoundX, (float)LastSoundY, (float)LastSoundZ), LastSoundYaw);
        float height = LastSoundStance == CharacterStance.Crouched ? crouchedHeight : standingHeight;
        BodySize body = new(capsuleRadius, height);
        return new RecoveryState(sound, body, LastSoundStance, RecoveryHeld, Last: null);
    }
}

/// <summary>The continuation's stored form under <see cref="SaveManifest.PlayerContinuation"/>: the shared header and one record.</summary>
internal sealed class PlayerContinuationCodec(SaveIdentity identity, int maximumHealth) : IProductStateCodec<PlayerContinuation>
{
    /// <summary>Eight 64-bit reals, one 32-bit real, four 32-bit counts, and five flag/stance bytes.</summary>
    internal const int RecordBytes = (sizeof(double) * 8) + sizeof(float) + (sizeof(int) * 4) + (sizeof(byte) * 5);

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: 1, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerContinuation;

    public void Encode(in PlayerContinuation state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(PlayerContinuation state)
    {
        Validate(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, count: 1);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        writer.Double(state.FeetX);
        writer.Double(state.FeetY);
        writer.Double(state.FeetZ);
        writer.Double(state.YawRadians);
        writer.Double(state.PitchRadians);
        writer.Int32(state.Health);
        writer.Int32(state.Defeats);
        writer.Int32(state.Experience);
        writer.Int32(state.ItemsCollected);
        writer.Byte(EncodeStance(state.Stance));
        writer.Byte(state.StandWaits ? (byte)1 : (byte)0);
        writer.Byte(state.HasLastSound ? (byte)1 : (byte)0);
        writer.Double(state.LastSoundX);
        writer.Double(state.LastSoundY);
        writer.Double(state.LastSoundZ);
        writer.Single(state.LastSoundYaw);
        writer.Byte(EncodeStance(state.LastSoundStance));
        writer.Byte(state.RecoveryHeld ? (byte)1 : (byte)0);
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        return bytes;
    }

    public PlayerContinuation Decode(ReadOnlySpan<byte> payload)
    {
        if (SaveEnvelope.Open(Key, identity, Bounds, payload) != 1)
        {
            throw new InvalidOperationException($"{Key.Key} holds exactly one record.");
        }

        SaveReader reader = SaveEnvelope.Records(payload);
        double feetX = reader.Double();
        double feetY = reader.Double();
        double feetZ = reader.Double();
        double yaw = reader.Double();
        double pitch = reader.Double();
        int health = reader.Int32();
        int defeats = reader.Int32();
        int experience = reader.Int32();
        int itemsCollected = reader.Int32();
        CharacterStance stance = DecodeStance(reader.Byte(), "stance");
        bool standWaits = DecodeBool(reader.Byte(), "standWaits");
        bool hasLastSound = DecodeBool(reader.Byte(), "hasLastSound");
        double lastSoundX = reader.Double();
        double lastSoundY = reader.Double();
        double lastSoundZ = reader.Double();
        float lastSoundYaw = reader.Single();
        CharacterStance lastSoundStance = DecodeStance(reader.Byte(), "lastSoundStance");
        bool recoveryHeld = DecodeBool(reader.Byte(), "recoveryHeld");

        PlayerContinuation state = new(
            feetX, feetY, feetZ, yaw, pitch,
            health, defeats, experience, itemsCollected,
            stance, standWaits,
            hasLastSound, lastSoundX, lastSoundY, lastSoundZ, lastSoundYaw, lastSoundStance, recoveryHeld);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, state));
        Validate(state);
        return state;
    }

    /// <summary>Refuses a continuation no session could have produced.</summary>
    private void Validate(PlayerContinuation state)
    {
        foreach (double value in (ReadOnlySpan<double>)[state.FeetX, state.FeetY, state.FeetZ, state.YawRadians, state.PitchRadians,
            state.LastSoundX, state.LastSoundY, state.LastSoundZ, state.LastSoundYaw])
        {
            if (!double.IsFinite(value))
            {
                throw new InvalidOperationException($"{Key.Key} holds a value that is not a number.");
            }
        }

        if (Math.Abs(state.FeetX) > TerrainConstants.MaximumCoordinateMagnitude
            || Math.Abs(state.FeetY) > TerrainConstants.MaximumCoordinateMagnitude
            || Math.Abs(state.FeetZ) > TerrainConstants.MaximumCoordinateMagnitude)
        {
            throw new InvalidOperationException($"{Key.Key} stands outside any world.");
        }

        if (state.Health < 0 || state.Health > maximumHealth || state.Defeats < 0
            || state.Experience < 0 || state.ItemsCollected < 0)
        {
            throw new InvalidOperationException($"{Key.Key} holds vitals or progress out of range.");
        }

        if (state.Stance is not (CharacterStance.Standing or CharacterStance.Crouched))
        {
            throw new InvalidOperationException($"{Key.Key} holds an unsupported stance.");
        }

        if (state.StandWaits && state.Stance != CharacterStance.Crouched)
        {
            throw new InvalidOperationException($"{Key.Key} cannot wait to stand while already standing.");
        }

        if (state.LastSoundStance is not (CharacterStance.Standing or CharacterStance.Crouched))
        {
            throw new InvalidOperationException($"{Key.Key} holds an unsupported recovery stance.");
        }

        if (state.HasLastSound)
        {
            if (Math.Abs(state.LastSoundX) > TerrainConstants.MaximumCoordinateMagnitude
                || Math.Abs(state.LastSoundY) > TerrainConstants.MaximumCoordinateMagnitude
                || Math.Abs(state.LastSoundZ) > TerrainConstants.MaximumCoordinateMagnitude)
            {
                throw new InvalidOperationException($"{Key.Key} remembers a recovery spot outside any world.");
            }
        }
        else if (state.LastSoundX != 0d || state.LastSoundY != 0d || state.LastSoundZ != 0d
            || state.LastSoundYaw != 0f || state.LastSoundStance != CharacterStance.Standing)
        {
            throw new InvalidOperationException($"{Key.Key} carries recovery spot coordinates without HasLastSound.");
        }
    }

    private static byte EncodeStance(CharacterStance stance) => stance switch
    {
        CharacterStance.Standing => 0,
        CharacterStance.Crouched => 1,
        _ => throw new InvalidOperationException($"{Key.Key} holds an unsupported stance."),
    };

    private static CharacterStance DecodeStance(byte value, string field) => value switch
    {
        0 => CharacterStance.Standing,
        1 => CharacterStance.Crouched,
        _ => throw new InvalidOperationException($"{Key.Key} holds an unsupported {field} code {value}."),
    };

    private static bool DecodeBool(byte value, string field) => value switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidOperationException($"{Key.Key} holds an unsupported {field} flag {value}."),
    };

    private static ulong Fingerprint(ulong seed, PlayerContinuation state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix(state.FeetX);
        hash.Mix(state.FeetY);
        hash.Mix(state.FeetZ);
        hash.Mix(state.YawRadians);
        hash.Mix(state.PitchRadians);
        hash.Mix(state.Health);
        hash.Mix(state.Defeats);
        hash.Mix(state.Experience);
        hash.Mix(state.ItemsCollected);
        hash.Mix((ulong)EncodeStance(state.Stance));
        hash.Mix(state.StandWaits ? 1UL : 0UL);
        hash.Mix(state.HasLastSound ? 1UL : 0UL);
        hash.Mix(state.LastSoundX);
        hash.Mix(state.LastSoundY);
        hash.Mix(state.LastSoundZ);
        hash.Mix((double)state.LastSoundYaw);
        hash.Mix((ulong)EncodeStance(state.LastSoundStance));
        hash.Mix(state.RecoveryHeld ? 1UL : 0UL);
        return hash.Value;
    }
}
