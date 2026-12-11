using System.Buffers;
using System.Globalization;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// One swap as it is saved (#11407): its town and block by their keys' hashes (<see cref="TownPlanner.Hash"/>), the block's turn and
/// flip, its cell and the day it was made.
/// </summary>
internal readonly record struct StoredSwap(ulong Town, int Column, int Row, ulong Block, int Turn, bool Flip, long Since);

/// <summary>The town development's stored form under <see cref="SaveManifest.TownDevelopment"/>: one record per swap, in town and cell order.</summary>
internal sealed class TownDevelopmentCodec(SaveIdentity identity) : IProductStateCodec<IReadOnlyList<StoredSwap>>
{
    /// <summary>Two 64-bit hashes, three 32-bit integers, a flag byte and a 64-bit day.</summary>
    internal const int RecordBytes = (sizeof(ulong) * 2) + (sizeof(int) * 3) + sizeof(byte) + sizeof(long);

    /// <summary>The most swaps a save holds: far more than any expedition's towns have cells.</summary>
    internal const int MostSwaps = 4096;

    /// <summary>The farthest a cell stands from its town's corner, in blocks.</summary>
    private const int MostCells = 16;

    private const int QuarterTurn = 90, FullTurn = 360;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MostSwaps, RecordBytes);

    private static SaveKey Key => SaveManifest.TownDevelopment;

    public void Encode(in IReadOnlyList<StoredSwap> state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(IReadOnlyList<StoredSwap> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, state.Count);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (StoredSwap swap in state)
        {
            writer.Int64(unchecked((long)swap.Town));
            writer.Int32(swap.Column);
            writer.Int32(swap.Row);
            writer.Int64(unchecked((long)swap.Block));
            writer.Int32(swap.Turn);
            writer.Byte(swap.Flip ? (byte)1 : (byte)0);
            writer.Int64(swap.Since);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        return bytes;
    }

    public IReadOnlyList<StoredSwap> Decode(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<StoredSwap> swaps = new(count);
        for (int index = 0; index < count; index++)
            swaps.Add(new(unchecked((ulong)reader.Int64()), reader.Int32(), reader.Int32(), unchecked((ulong)reader.Int64()), reader.Int32(),
                reader.Byte() != 0, reader.Int64()));
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, swaps));
        Validate(swaps);
        return swaps;
    }

    /// <summary>Refuses a development no session could have made: a cell off any grid, a turn not a quarter, a cell twice or out of order.</summary>
    private static void Validate(IReadOnlyList<StoredSwap> state)
    {
        for (int index = 0; index < state.Count; index++)
        {
            StoredSwap swap = state[index];
            if (swap.Column is < 0 or >= MostCells || swap.Row is < 0 or >= MostCells)
                throw new InvalidOperationException($"{Key.Key} holds a cell off any town's grid.");
            if (swap.Turn is < 0 or >= FullTurn || swap.Turn % QuarterTurn != 0)
                throw new InvalidOperationException($"{Key.Key} holds a block turned other than by quarters.");
            if (index > 0 && (state[index - 1].Town, state[index - 1].Column, state[index - 1].Row).CompareTo((swap.Town, swap.Column, swap.Row)) >= 0)
                throw new InvalidOperationException($"{Key.Key} holds its swaps out of order.");
        }
    }

    private static ulong Fingerprint(ulong seed, IReadOnlyList<StoredSwap> state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (StoredSwap swap in state)
        {
            hash.Mix(swap.Town);
            hash.Mix((long)swap.Column);
            hash.Mix((long)swap.Row);
            hash.Mix(swap.Block);
            hash.Mix((long)swap.Turn);
            hash.Mix(swap.Flip ? 1L : 0L);
            hash.Mix(swap.Since);
        }

        return hash.Value;
    }
}
