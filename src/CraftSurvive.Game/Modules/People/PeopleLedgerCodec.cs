using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Binary <see cref="SaveEnvelope"/> codec for <see cref="SaveManifest.PeopleLedger"/> (#11638).
/// Stores canonical <see cref="PersonId"/>-ordered sparse entries inside the shared 32-byte envelope
/// (<c>RecordBytes = 1</c>, payload byte count in header), refusing unsorted, duplicate, empty-baseline,
/// out-of-range, truncated, or tampered blobs. NativeAOT-safe (no JSON reflection).
/// </summary>
internal sealed class PeopleLedgerCodec(SaveIdentity identity) : IProductStateCodec<IReadOnlyList<PersonLedgerEntry>>
{
    /// <summary>Envelope record unit: one byte of the canonical binary ledger payload.</summary>
    internal const int RecordBytes = 1;

    /// <summary>Upper bound on the encoded ledger payload (4 MiB — enough for tens of thousands of diverged people).</summary>
    internal const int MaximumPayloadBytes = 4 * 1024 * 1024;

    /// <summary>Upper bound on sparse entries in one ledger payload.</summary>
    internal const int MaximumEntries = 65_536;

    /// <summary>Upper bound on memory tags carried by one person entry.</summary>
    internal const int MaximumMemoryTags = PersonMemoryDiff.MaximumTags;

    private const int MaximumTextBytes = 512;

    private const byte HasVitalsFlag = 1 << 0;
    private const byte HasLocationFlag = 1 << 1;
    private const byte HasIdentityFlag = 1 << 2;
    private const byte HasMemoryFlag = 1 << 3;

    private const byte HasGivenNameFlag = 1 << 0;
    private const byte HasSurnameFlag = 1 << 1;
    private const byte HasRoleIdFlag = 1 << 2;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaximumPayloadBytes, RecordBytes);

    private static SaveKey Key => SaveManifest.PeopleLedger;

    public void Encode(in IReadOnlyList<PersonLedgerEntry> state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(IReadOnlyList<PersonLedgerEntry> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ValidateCanonicalOrder(state);

        byte[] payload = EncodePayload(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, payload.Length);
        payload.CopyTo(bytes, SaveEnvelope.HeaderBytes);
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, payload));
        return bytes;
    }

    public IReadOnlyList<PersonLedgerEntry> Decode(ReadOnlySpan<byte> payload)
    {
        int payloadLength = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, payloadLength);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        if (payloadLength == 0) return [];
        IReadOnlyList<PersonLedgerEntry> entries = DecodePayload(body);
        ValidateCanonicalOrder(entries);
        return entries;
    }

    private static void ValidateCanonicalOrder(IReadOnlyList<PersonLedgerEntry> entries)
    {
        if (entries.Count > MaximumEntries)
            throw new InvalidOperationException($"{Key.Key} holds at most {MaximumEntries} entries, not {entries.Count}.");

        for (int index = 0; index < entries.Count; index++)
        {
            PersonLedgerEntry entry = entries[index] ?? throw new InvalidOperationException($"{Key.Key} contains a null entry.");
            entry.Validate();
            if (index > 0 && entries[index - 1].Id.CompareTo(entry.Id) >= 0)
                throw new InvalidOperationException($"{Key.Key} holds entries out of canonical PersonId order or with duplicate IDs.");
        }
    }

    private static byte[] EncodePayload(IReadOnlyList<PersonLedgerEntry> entries)
    {
        if (entries.Count == 0) return [];
        ArrayBufferWriter<byte> buffer = new();
        WriteInt32(buffer, entries.Count);

        foreach (PersonLedgerEntry entry in entries)
        {
            WriteUInt64(buffer, entry.Id.Value);
            WriteByte(buffer, (byte)entry.Origin.Kind);
            switch (entry.Origin.Kind)
            {
                case PersonOriginKind.TownSlot:
                    WriteText(buffer, entry.Origin.SettlementKey!);
                    WriteText(buffer, entry.Origin.SlotKey!);
                    break;
                case PersonOriginKind.Notable:
                    WriteText(buffer, entry.Origin.NotableId!);
                    break;
                case PersonOriginKind.Minted:
                    WriteUInt64(buffer, entry.Origin.CreationSeed!.Value);
                    WriteText(buffer, entry.Origin.RoleId!);
                    WriteText(buffer, entry.Origin.CultureShading!);
                    break;
            }

            byte flags = 0;
            if (entry.Vitals is not null) flags |= HasVitalsFlag;
            if (entry.Location is not null) flags |= HasLocationFlag;
            if (entry.Identity is not null) flags |= HasIdentityFlag;
            if (entry.Memory is not null) flags |= HasMemoryFlag;
            WriteByte(buffer, flags);

            if (entry.Vitals is { } vitals)
            {
                WriteByte(buffer, (byte)vitals.Kind);
                WriteInt64(buffer, vitals.Day);
                bool hasPos = vitals.X is not null;
                WriteByte(buffer, hasPos ? (byte)1 : (byte)0);
                if (hasPos)
                {
                    WriteDouble(buffer, vitals.X!.Value);
                    WriteDouble(buffer, vitals.Y!.Value);
                    WriteDouble(buffer, vitals.Z!.Value);
                }
            }

            if (entry.Location is { } location)
            {
                WriteByte(buffer, (byte)location.Kind);
                switch (location.Kind)
                {
                    case PersonLocationKind.Relocated:
                        WriteText(buffer, location.SettlementKey!);
                        WriteOptionalText(buffer, location.TargetSlotKey);
                        break;
                    case PersonLocationKind.Travelling:
                        WriteText(buffer, location.RouteId!);
                        break;
                    case PersonLocationKind.OffStage:
                        break;
                }
            }

            if (entry.Identity is { } idDiff)
            {
                byte idFlags = 0;
                if (idDiff.GivenName is not null) idFlags |= HasGivenNameFlag;
                if (idDiff.Surname is not null) idFlags |= HasSurnameFlag;
                if (idDiff.RoleId is not null) idFlags |= HasRoleIdFlag;
                WriteByte(buffer, idFlags);
                if (idDiff.GivenName is not null) WriteText(buffer, idDiff.GivenName);
                if (idDiff.Surname is not null) WriteText(buffer, idDiff.Surname);
                if (idDiff.RoleId is not null) WriteText(buffer, idDiff.RoleId);
            }

            if (entry.Memory is { } memory)
            {
                WriteByte(buffer, memory.Met ? (byte)1 : (byte)0);
                WriteInt32(buffer, memory.StandingDelta);
                string[] tags = memory.Tags ?? [];
                if (tags.Length > MaximumMemoryTags)
                    throw new InvalidOperationException($"{Key.Key} holds at most {MaximumMemoryTags} memory tags, not {tags.Length}.");
                WriteInt32(buffer, tags.Length);
                foreach (string tag in tags) WriteText(buffer, tag);
            }
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static IReadOnlyList<PersonLedgerEntry> DecodePayload(ReadOnlySpan<byte> body)
    {
        PayloadReader reader = new(body);
        int count = reader.Int32();
        if (count < 1 || count > MaximumEntries)
            throw new InvalidOperationException($"{Key.Key} declares invalid entry count {count}.");

        List<PersonLedgerEntry> entries = new(count);
        for (int index = 0; index < count; index++)
        {
            PersonId id = new(reader.UInt64());
            PersonOriginKind originKind = (PersonOriginKind)reader.Byte();
            PersonOrigin origin = originKind switch
            {
                PersonOriginKind.TownSlot => PersonOrigin.TownSlot(reader.Text(), reader.Text()),
                PersonOriginKind.Notable => PersonOrigin.Notable(reader.Text()),
                PersonOriginKind.Minted => PersonOrigin.Minted(reader.UInt64(), reader.Text(), reader.Text()),
                _ => throw new InvalidOperationException($"{Key.Key} holds unknown origin kind {(byte)originKind}."),
            };

            byte flags = reader.Byte();
            if ((flags & ~(HasVitalsFlag | HasLocationFlag | HasIdentityFlag | HasMemoryFlag)) != 0)
                throw new InvalidOperationException($"{Key.Key} holds unknown entry flags 0x{flags:x2}.");

            PersonVitalDiff? vitals = null;
            if ((flags & HasVitalsFlag) != 0)
            {
                PersonVitalKind vitalKind = (PersonVitalKind)reader.Byte();
                long day = reader.Int64();
                byte posFlag = reader.Byte();
                if (posFlag is not (0 or 1))
                    throw new InvalidOperationException($"{Key.Key} holds invalid vital position flag {posFlag}.");
                vitals = posFlag == 1
                    ? new PersonVitalDiff(vitalKind, day, reader.Double(), reader.Double(), reader.Double())
                    : new PersonVitalDiff(vitalKind, day);
            }

            PersonLocationDiff? location = null;
            if ((flags & HasLocationFlag) != 0)
            {
                PersonLocationKind locKind = (PersonLocationKind)reader.Byte();
                location = locKind switch
                {
                    PersonLocationKind.Relocated => new PersonLocationDiff(locKind, SettlementKey: reader.Text(), TargetSlotKey: reader.OptionalText()),
                    PersonLocationKind.Travelling => PersonLocationDiff.Travelling(reader.Text()),
                    PersonLocationKind.OffStage => PersonLocationDiff.OffStage,
                    _ => throw new InvalidOperationException($"{Key.Key} holds unknown location kind {(byte)locKind}."),
                };
            }

            PersonIdentityDiff? identityDiff = null;
            if ((flags & HasIdentityFlag) != 0)
            {
                byte idFlags = reader.Byte();
                if ((idFlags & ~(HasGivenNameFlag | HasSurnameFlag | HasRoleIdFlag)) != 0)
                    throw new InvalidOperationException($"{Key.Key} holds unknown identity flags 0x{idFlags:x2}.");
                string? given = (idFlags & HasGivenNameFlag) != 0 ? reader.Text() : null;
                string? surname = (idFlags & HasSurnameFlag) != 0 ? reader.Text() : null;
                string? role = (idFlags & HasRoleIdFlag) != 0 ? reader.Text() : null;
                identityDiff = new PersonIdentityDiff(given, surname, role);
            }

            PersonMemoryDiff? memory = null;
            if ((flags & HasMemoryFlag) != 0)
            {
                byte metFlag = reader.Byte();
                if (metFlag is not (0 or 1))
                    throw new InvalidOperationException($"{Key.Key} holds invalid memory met flag {metFlag}.");
                int standing = reader.Int32();
                int tagCount = reader.Int32();
                if (tagCount < 0 || tagCount > MaximumMemoryTags)
                    throw new InvalidOperationException($"{Key.Key} holds invalid memory tag count {tagCount}.");
                string[]? tags = tagCount == 0 ? null : new string[tagCount];
                for (int t = 0; t < tagCount; t++) tags![t] = reader.Text();
                memory = new PersonMemoryDiff(metFlag == 1, standing, tags);
            }

            entries.Add(new PersonLedgerEntry(id, origin, vitals, location, identityDiff, memory));
        }

        if (!reader.AtEnd)
            throw new InvalidOperationException($"{Key.Key} contains trailing bytes after the declared entries.");

        return entries;
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((long)payload.Length);
        int offset = 0;
        while (offset + sizeof(ulong) <= payload.Length)
        {
            hash.Mix(BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(offset, sizeof(ulong))));
            offset += sizeof(ulong);
        }

        while (offset < payload.Length)
        {
            hash.Mix((ulong)payload[offset]);
            offset++;
        }

        return hash.Value;
    }

    private static void WriteByte(IBufferWriter<byte> writer, byte value)
    {
        writer.GetSpan(1)[0] = value;
        writer.Advance(1);
    }

    private static void WriteInt32(IBufferWriter<byte> writer, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
        writer.Advance(sizeof(int));
    }

    private static void WriteInt64(IBufferWriter<byte> writer, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(writer.GetSpan(sizeof(long)), value);
        writer.Advance(sizeof(long));
    }

    private static void WriteUInt64(IBufferWriter<byte> writer, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(writer.GetSpan(sizeof(ulong)), value);
        writer.Advance(sizeof(ulong));
    }

    private static void WriteDouble(IBufferWriter<byte> writer, double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(writer.GetSpan(sizeof(double)), value);
        writer.Advance(sizeof(double));
    }

    private static void WriteText(IBufferWriter<byte> writer, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > MaximumTextBytes)
            throw new InvalidOperationException($"{Key.Key} text field exceeds {MaximumTextBytes} UTF-8 bytes.");
        WriteInt32(writer, utf8.Length);
        writer.Write(utf8);
    }

    private static void WriteOptionalText(IBufferWriter<byte> writer, string? value)
    {
        if (value is null)
        {
            WriteInt32(writer, -1);
            return;
        }

        WriteText(writer, value);
    }

    private ref struct PayloadReader(ReadOnlySpan<byte> source)
    {
        private ReadOnlySpan<byte> remaining = source;

        internal bool AtEnd => remaining.IsEmpty;

        internal byte Byte() => Take(1)[0];

        internal int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal long Int64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

        internal ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        internal double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(sizeof(double)));

        internal string Text()
        {
            int length = Int32();
            if (length < 0 || length > MaximumTextBytes)
                throw new InvalidOperationException($"{Key.Key} declares invalid text length {length}.");
            return Encoding.UTF8.GetString(Take(length));
        }

        internal string? OptionalText()
        {
            int length = Int32();
            if (length == -1) return null;
            if (length < 0 || length > MaximumTextBytes)
                throw new InvalidOperationException($"{Key.Key} declares invalid optional text length {length}.");
            return Encoding.UTF8.GetString(Take(length));
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > remaining.Length)
                throw new InvalidOperationException($"{Key.Key} ended unexpectedly while decoding.");
            ReadOnlySpan<byte> slice = remaining[..length];
            remaining = remaining[length..];
            return slice;
        }
    }
}
