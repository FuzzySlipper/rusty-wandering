using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>Where the sled stands, as stored. Its goods are saved with the pack's.</summary>
internal sealed record SledSave(double X, double Z);

/// <summary>The sled's stored form under <see cref="SaveManifest.TravelSled"/>: one record of two reals.</summary>
internal sealed class SledCodec(SaveIdentity identity) : IProductStateCodec<SledSave>
{
    /// <summary>Two 64-bit reals.</summary>
    internal const int RecordBytes = sizeof(double) * 2;
    private const double MaximumCoordinate = 1 << 20;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: 1, RecordBytes);

    private static SaveKey Key => SaveManifest.TravelSled;

    public void Encode(in SledSave state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(destination);
        Validate(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, count: 1);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        writer.Double(state.X);
        writer.Double(state.Z);
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        destination.Write(bytes);
    }

    public SledSave Decode(ReadOnlySpan<byte> payload)
    {
        if (SaveEnvelope.Open(Key, identity, Bounds, payload) != 1) throw new InvalidOperationException($"{Key.Key} holds exactly one record.");
        SaveReader reader = SaveEnvelope.Records(payload);
        SledSave state = new(reader.Double(), reader.Double());
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, state));
        Validate(state);
        return state;
    }

    private static void Validate(SledSave state)
    {
        if (!double.IsFinite(state.X) || !double.IsFinite(state.Z) || Math.Abs(state.X) > MaximumCoordinate || Math.Abs(state.Z) > MaximumCoordinate)
            throw new InvalidOperationException($"{Key.Key} stands off any world.");
    }

    private static ulong Fingerprint(ulong seed, SledSave state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix(state.X);
        hash.Mix(state.Z);
        return hash.Value;
    }
}
