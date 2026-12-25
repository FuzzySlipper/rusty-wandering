using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>The encounter's stored form under <see cref="SaveManifest.TravelEncounter"/>: one record of two bytes, a count, and the stop: a byte of flags and two reals.</summary>
internal sealed class TravelEncounterCodec(SaveIdentity identity) : IProductStateCodec<TravelEncounter>
{
    internal const int RecordBytes = (sizeof(byte) * 3) + sizeof(int) + (sizeof(float) * 2);

    /// <summary>The stop's flags: whether there is one, and what <see cref="TravelStop"/> says of it.</summary>
    private const byte Stopped = 1, StoppedAfloat = 2, StoppedWithSled = 4;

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
        writer.Byte(FlagsOf(state.Stop));
        writer.Single(state.Stop?.At.X ?? 0);
        writer.Single(state.Stop?.At.Y ?? 0);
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
        bool asked = reader.Byte() != 0;
        TravelWater water = (TravelWater)reader.Byte();
        int hunters = reader.Int32();
        byte stop = reader.Byte();
        Vector2 at = new(reader.Single(), reader.Single());
        TravelEncounter state = new(asked, water, hunters,
            (stop & Stopped) == 0 ? null : new TravelStop(at, (stop & StoppedAfloat) != 0, (stop & StoppedWithSled) != 0));
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, state));
        Validate(state);
        return state;
    }

    private static byte FlagsOf(TravelStop? stop) =>
        stop is not TravelStop made ? (byte)0 : (byte)(Stopped | (made.Afloat ? StoppedAfloat : 0) | (made.Sled ? StoppedWithSled : 0));

    private static void Validate(TravelEncounter state)
    {
        if (!Enum.IsDefined(state.Water) || state.Hunters < 0 || (state.Asked && state.Hunters > 0)
            || (state.Stop is TravelStop stop && (state.Hunters > 0 || !float.IsFinite(stop.At.X) || !float.IsFinite(stop.At.Y))))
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
        hash.Mix((long)FlagsOf(state.Stop));
        hash.Mix((double)(state.Stop?.At.X ?? 0));
        hash.Mix((double)(state.Stop?.At.Y ?? 0));
        return hash.Value;
    }
}
