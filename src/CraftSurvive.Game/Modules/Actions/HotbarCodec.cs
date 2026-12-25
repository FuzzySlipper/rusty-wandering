using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Hotbars;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// The stored form of the player's shared <see cref="HotbarState"/> under <see cref="SaveManifest.PlayerHotbar"/> (#12729):
/// chosen hotbar place (1-based or absent) followed by each slot's saved <see cref="Asked"/> request (<c>Do</c>, optional
/// <c>To</c>, optional <c>Much</c>). Legacy saves without this key start cleanly with an empty hotbar.
/// </summary>
internal sealed class HotbarCodec(SaveIdentity identity) : IProductStateCodec<HotbarState>
{
    /// <summary>The header counts bytes because each bound <see cref="Asked"/> carries variable-length UTF-8 text.</summary>
    internal const int RecordBytes = 1;

    /// <summary>Generous byte cap for 9 bound hotbar slots.</summary>
    internal const int MaximumPayloadBytes = 8 * 1024;

    private const int MaximumTextBytes = 128;

    [Flags]
    private enum PlaceFlags : byte
    {
        None = 0,
        Present = 1 << 0,
        HasTo = 1 << 1,
        HasMuch = 1 << 2,
    }

    private const PlaceFlags ValidFlags = PlaceFlags.Present | PlaceFlags.HasTo | PlaceFlags.HasMuch;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaximumPayloadBytes, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerHotbar;

    public void Encode(in HotbarState state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(HotbarState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        ArrayBufferWriter<byte> payload = new();
        Write(payload, state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, payload.WrittenCount);
        payload.WrittenSpan.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, payload.WrittenSpan));
        return bytes;
    }

    public HotbarState Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));
        PayloadReader reader = new(body);
        HotbarState state = Read(ref reader);
        if (!reader.AtEnd)
            throw new InvalidOperationException($"{Key.Key} has trailing bytes after its last hotbar slot.");
        Validate(state);
        return state;
    }

    private static void Validate(HotbarState state)
    {
        if (state.Places is null)
            throw new InvalidOperationException($"{Key.Key} is missing its places list.");
        if (state.Places.Count > InventorySlots.HotbarSlots)
            throw new InvalidOperationException($"{Key.Key} holds {state.Places.Count} places (maximum {InventorySlots.HotbarSlots}).");
        if (state.Chosen is int chosen && (chosen < 1 || chosen > InventorySlots.HotbarSlots))
            throw new InvalidOperationException($"{Key.Key} chooses out-of-range place {chosen}.");

        for (int i = 0; i < state.Places.Count; i++)
        {
            if (state.Places[i] is not Asked asked) continue;
            if (string.IsNullOrWhiteSpace(asked.Do) || Encoding.UTF8.GetByteCount(asked.Do) > MaximumTextBytes)
                throw new InvalidOperationException($"{Key.Key} slot {i + 1} holds an invalid action name.");
            if (asked.To is string to && Encoding.UTF8.GetByteCount(to) > MaximumTextBytes)
                throw new InvalidOperationException($"{Key.Key} slot {i + 1} holds an oversized target.");
            if (asked.Much is double much && !double.IsFinite(much))
                throw new InvalidOperationException($"{Key.Key} slot {i + 1} holds a non-finite amount.");
        }
    }

    private static void Write(IBufferWriter<byte> into, HotbarState state)
    {
        WriteInt32(into, state.Chosen ?? 0);
        WriteInt32(into, state.Places.Count);
        foreach (Asked? place in state.Places)
        {
            if (place is not Asked asked)
            {
                WriteByte(into, (byte)PlaceFlags.None);
                continue;
            }

            PlaceFlags flags = PlaceFlags.Present
                | (asked.To is not null ? PlaceFlags.HasTo : PlaceFlags.None)
                | (asked.Much.HasValue ? PlaceFlags.HasMuch : PlaceFlags.None);
            WriteByte(into, (byte)flags);
            WriteText(into, asked.Do);
            if (asked.To is string to) WriteText(into, to);
            if (asked.Much is double much) WriteDouble(into, much);
        }
    }

    private static HotbarState Read(ref PayloadReader reader)
    {
        int rawChosen = reader.ReadInt32();
        int? chosen = rawChosen == 0 ? null : rawChosen;
        int count = reader.ReadInt32();
        if (count < 0 || count > InventorySlots.HotbarSlots)
            throw new InvalidOperationException($"{Key.Key} holds an invalid slot count {count}.");

        Asked?[] places = new Asked?[count];
        for (int i = 0; i < count; i++)
        {
            PlaceFlags flags = (PlaceFlags)reader.ReadByte();
            if ((flags & ~ValidFlags) != 0)
                throw new InvalidOperationException($"{Key.Key} holds unknown flags 0x{(byte)flags:X2}.");
            if ((flags & PlaceFlags.Present) == 0)
            {
                if (flags != PlaceFlags.None)
                    throw new InvalidOperationException($"{Key.Key} sets data flags on an empty slot.");
                places[i] = null;
                continue;
            }

            string action = reader.ReadText();
            string? target = (flags & PlaceFlags.HasTo) != 0 ? reader.ReadText() : null;
            double? much = (flags & PlaceFlags.HasMuch) != 0 ? reader.ReadDouble() : null;
            places[i] = new Asked(action, target, much);
        }

        return new HotbarState(places, chosen);
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((long)payload.Length);
        for (; payload.Length >= sizeof(ulong); payload = payload[sizeof(ulong)..])
            hash.Mix(BinaryPrimitives.ReadUInt64LittleEndian(payload));
        foreach (byte left in payload) hash.Mix((ulong)left);
        return hash.Value;
    }

    private static void WriteByte(IBufferWriter<byte> into, byte value)
    {
        Span<byte> span = into.GetSpan(1);
        span[0] = value;
        into.Advance(1);
    }

    private static void WriteInt32(IBufferWriter<byte> into, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(into.GetSpan(sizeof(int)), value);
        into.Advance(sizeof(int));
    }

    private static void WriteDouble(IBufferWriter<byte> into, double value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(into.GetSpan(sizeof(long)), BitConverter.DoubleToInt64Bits(value));
        into.Advance(sizeof(long));
    }

    private static void WriteText(IBufferWriter<byte> into, string text)
    {
        int length = Encoding.UTF8.GetByteCount(text);
        WriteInt32(into, length);
        if (length > 0)
        {
            Encoding.UTF8.GetBytes(text, into.GetSpan(length));
            into.Advance(length);
        }
    }

    private ref struct PayloadReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int offset;

        internal bool AtEnd => offset == data.Length;

        internal byte ReadByte()
        {
            if (offset + 1 > data.Length) throw new InvalidOperationException($"{Key.Key} ended unexpectedly.");
            return data[offset++];
        }

        internal int ReadInt32()
        {
            if (offset + sizeof(int) > data.Length) throw new InvalidOperationException($"{Key.Key} ended unexpectedly.");
            int value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, sizeof(int)));
            offset += sizeof(int);
            return value;
        }

        internal double ReadDouble()
        {
            if (offset + sizeof(long) > data.Length) throw new InvalidOperationException($"{Key.Key} ended unexpectedly.");
            double value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data.Slice(offset, sizeof(long))));
            offset += sizeof(long);
            return value;
        }

        internal string ReadText()
        {
            int length = ReadInt32();
            if (length < 0 || length > MaximumTextBytes || offset + length > data.Length)
                throw new InvalidOperationException($"{Key.Key} holds an invalid text length {length}.");
            string text = Encoding.UTF8.GetString(data.Slice(offset, length));
            offset += length;
            return text;
        }
    }
}
