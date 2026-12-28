using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// One persisted open-air <see cref="PowderSmokeCloud"/> stored in world coordinates so a reload restores active
/// smoke banks cleanly regardless of the restored session's <see cref="WorldFrame"/> origin (#12436).
/// </summary>
internal readonly record struct SavedPowderCloud(
    double WorldX,
    double WorldY,
    double WorldZ,
    float Hides,
    Vector3 Spread,
    Vector3 Lean,
    Vector3 Direction,
    float Jet,
    float AgeSeconds,
    double WorldGround,
    float Rise)
{
    /// <summary>Maximum clouds persisted per world (above the Engine's 384 default policy cap with room for custom policies).</summary>
    internal const int MostClouds = 512;

    internal static SavedPowderCloud FromLocal(in PowderSmokeCloud cloud, WorldFrame frame)
    {
        (long ox, long oy, long oz) = frame.Origin;
        return new SavedPowderCloud(
            cloud.At.X + (double)ox,
            cloud.At.Y + (double)oy,
            cloud.At.Z + (double)oz,
            cloud.Hides,
            cloud.Spread,
            cloud.Lean,
            cloud.Direction,
            cloud.Jet,
            cloud.AgeSeconds,
            cloud.Ground + (double)oy,
            cloud.Rise);
    }

    internal PowderSmokeCloud ToLocal(WorldFrame frame)
    {
        (long ox, long oy, long oz) = frame.Origin;
        return new PowderSmokeCloud(
            new Vector3((float)(WorldX - ox), (float)(WorldY - oy), (float)(WorldZ - oz)),
            Hides,
            Spread,
            Lean,
            Direction,
            Jet,
            AgeSeconds,
            (float)(WorldGround - oy),
            Rise);
    }
}

/// <summary>
/// Persisted form of open-air <c>engine.PowderSmoke</c> clouds under <see cref="SaveManifest.PowderSmoke"/> (#12436):
/// the shared <see cref="SaveEnvelope"/> header followed by fixed-size little-endian cloud records.
/// </summary>
internal sealed class PowderSmokeCodec(SaveIdentity identity) : IProductStateCodec<IReadOnlyList<SavedPowderCloud>>
{
    /// <summary>4 doubles (world position + world ground) and 13 singles (hides, spread, lean, direction, jet, age, rise).</summary>
    internal const int RecordBytes = (sizeof(double) * 4) + (sizeof(float) * 13);

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: SavedPowderCloud.MostClouds, RecordBytes);

    private static SaveKey Key => SaveManifest.PowderSmoke;

    public void Encode(in IReadOnlyList<SavedPowderCloud> state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(IReadOnlyList<SavedPowderCloud> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, state.Count);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (SavedPowderCloud cloud in state)
        {
            writer.Double(cloud.WorldX);
            writer.Double(cloud.WorldY);
            writer.Double(cloud.WorldZ);
            writer.Single(cloud.Hides);
            writer.Single(cloud.Spread.X);
            writer.Single(cloud.Spread.Y);
            writer.Single(cloud.Spread.Z);
            writer.Single(cloud.Lean.X);
            writer.Single(cloud.Lean.Y);
            writer.Single(cloud.Lean.Z);
            writer.Single(cloud.Direction.X);
            writer.Single(cloud.Direction.Y);
            writer.Single(cloud.Direction.Z);
            writer.Single(cloud.Jet);
            writer.Single(cloud.AgeSeconds);
            writer.Double(cloud.WorldGround);
            writer.Single(cloud.Rise);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        return bytes;
    }

    public IReadOnlyList<SavedPowderCloud> Decode(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<SavedPowderCloud> clouds = new(count);
        for (int index = 0; index < count; index++)
        {
            double worldX = reader.Double();
            double worldY = reader.Double();
            double worldZ = reader.Double();
            float hides = reader.Single();
            Vector3 spread = new(reader.Single(), reader.Single(), reader.Single());
            Vector3 lean = new(reader.Single(), reader.Single(), reader.Single());
            Vector3 direction = new(reader.Single(), reader.Single(), reader.Single());
            float jet = reader.Single();
            float ageSeconds = reader.Single();
            double worldGround = reader.Double();
            float rise = reader.Single();
            clouds.Add(new SavedPowderCloud(worldX, worldY, worldZ, hides, spread, lean, direction, jet, ageSeconds, worldGround, rise));
        }

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, clouds));
        Validate(clouds);
        return clouds;
    }

    private static void Validate(IReadOnlyList<SavedPowderCloud> state)
    {
        if (state.Count > SavedPowderCloud.MostClouds)
        {
            throw new InvalidOperationException($"{Key.Key} keeps more clouds than the limit allows.");
        }

        for (int index = 0; index < state.Count; index++)
        {
            SavedPowderCloud cloud = state[index];
            if (!double.IsFinite(cloud.WorldX)
                || !double.IsFinite(cloud.WorldY)
                || !double.IsFinite(cloud.WorldZ)
                || !double.IsFinite(cloud.WorldGround)
                || !float.IsFinite(cloud.Hides)
                || !Finite(cloud.Spread)
                || !Finite(cloud.Lean)
                || !Finite(cloud.Direction)
                || !float.IsFinite(cloud.Jet)
                || !float.IsFinite(cloud.AgeSeconds)
                || !float.IsFinite(cloud.Rise))
            {
                throw new InvalidOperationException($"{Key.Key} holds a non-finite powder smoke cloud.");
            }

            if (cloud.Hides < 0f || cloud.AgeSeconds < 0f || cloud.Spread.X < 0f || cloud.Spread.Y < 0f || cloud.Spread.Z < 0f)
            {
                throw new InvalidOperationException($"{Key.Key} holds an out-of-range powder smoke cloud.");
            }
        }
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static ulong Fingerprint(ulong seed, IReadOnlyList<SavedPowderCloud> state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (SavedPowderCloud cloud in state)
        {
            hash.Mix(cloud.WorldX);
            hash.Mix(cloud.WorldY);
            hash.Mix(cloud.WorldZ);
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Hides));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Spread.X));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Spread.Y));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Spread.Z));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Lean.X));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Lean.Y));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Lean.Z));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Direction.X));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Direction.Y));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Direction.Z));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Jet));
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.AgeSeconds));
            hash.Mix(cloud.WorldGround);
            hash.Mix(BitConverter.SingleToUInt32Bits(cloud.Rise));
        }

        return hash.Value;
    }
}
