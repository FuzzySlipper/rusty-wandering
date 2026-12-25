using System.Buffers;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>The encounter's stored form under <see cref="SaveManifest.TravelEncounter"/>: one record of two bytes and a count.</summary>
internal sealed class TravelEncounterCodec(SaveIdentity identity) : IProductStateCodec<TravelEncounter>
{
    internal const int RecordBytes = (sizeof(byte) * 2) + sizeof(int);

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: 1, RecordBytes);

    private static SaveKey Key => SaveManifest.TravelEncounter;

    public void Encode(in TravelEncounter state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Validate(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, count: 1);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        writer.Byte(state.Asked ? (byte)1 : (byte)0);
        writer.Byte((byte)state.Water);
        writer.Int32(state.Hunters);
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        destination.Write(bytes);
    }

    public TravelEncounter Decode(ReadOnlySpan<byte> payload)
    {
        if (SaveEnvelope.Open(Key, identity, Bounds, payload) != 1)
        {
            throw new InvalidOperationException($"{Key.Key} holds exactly one record.");
        }

        SaveReader reader = SaveEnvelope.Records(payload);
        TravelEncounter state = new(reader.Byte() != 0, (TravelWater)reader.Byte(), reader.Int32());
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, state));
        Validate(state);
        return state;
    }

    private static void Validate(TravelEncounter state)
    {
        if (!Enum.IsDefined(state.Water) || state.Hunters < 0 || (state.Asked && state.Hunters > 0))
        {
            throw new InvalidOperationException($"{Key.Key} holds an encounter no journey comes to.");
        }
    }

    private static ulong Fingerprint(ulong seed, TravelEncounter state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix(state.Asked ? 1L : 0L);
        hash.Mix((long)state.Water);
        hash.Mix((long)state.Hunters);
        return hash.Value;
    }
}
