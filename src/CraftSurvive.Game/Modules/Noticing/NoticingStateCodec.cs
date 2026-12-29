using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Noticing;

namespace CraftSurvive.Game.Modules.Noticing;

/// <summary>
/// Persisted snapshot of Wandering Years' shared <see cref="RustyWorlds.Noticing.Noticing"/> state (#13112):
/// <see cref="KnowledgeState"/>, pruned <see cref="TracesState"/> (always pruned via <see cref="Traces.Forget"/>
/// before writing per Worlds 0.1.102-dev #13123), and active <see cref="Noticer"/> records.
/// </summary>
internal sealed record NoticingSaveData(
    KnowledgeState Knowledge,
    TracesState Traces,
    IReadOnlyList<Noticer> Noticers,
    long NextHappening)
{
    internal static NoticingSaveData Empty { get; } = new(
        new KnowledgeState(0, []),
        new TracesState(0, []),
        [],
        1);
}

/// <summary>
/// Strict binary codec for <see cref="NoticingSaveData"/> sealed under <see cref="SaveManifest.WorldNoticing"/>
/// with <see cref="SaveEnvelope"/> integrity checks and fail-closed bounds validation (#13112).
/// </summary>
internal sealed class NoticingStateCodec(SaveIdentity identity) : IProductStateCodec<NoticingSaveData>
{
    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxHolders = 4096;
    private const int MaxLearnedPerHolder = 256;
    private const int MaxTraces = 4096;
    private const int MaxNoticers = 4096;
    private const int MaxDawnsPerNoticer = 128;
    private const int MaxStringBytes = 2048;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.WorldNoticing;

    public void Encode(in NoticingSaveData state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(NoticingSaveData value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.NextHappening < 0)
            throw new InvalidOperationException("NoticingSaveData.NextHappening must be non-negative.");

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(value.NextHappening);

            // 1. KnowledgeState
            w.Write(value.Knowledge.Count);
            w.Write(value.Knowledge.Holders.Count);
            foreach (Knows holder in value.Knowledge.Holders)
            {
                WriteString(w, holder.Holder);
                w.Write(holder.Learned.Count);
                foreach (Learned learned in holder.Learned)
                {
                    WriteAccount(w, learned.Account);
                    w.Write((byte)learned.How);
                    w.Write(learned.Since);
                    WriteNullableString(w, learned.From);
                    w.Write(learned.Fresh);
                }
            }

            // 2. TracesState (already pruned via Traces.Forget before calling Encode)
            w.Write(value.Traces.Count);
            w.Write(value.Traces.Each.Count);
            foreach (Trace trace in value.Traces.Each)
            {
                w.Write(trace.Number);
                WriteString(w, trace.What);
                w.Write(trace.At);
                WriteSpot(w, trace.Where);
                WriteNullableLong(w, trace.Happening);
                WriteNullableString(w, trace.On);
            }

            // 3. Noticers (look schedules & pending dawns)
            w.Write(value.Noticers.Count);
            foreach (Noticer noticer in value.Noticers)
            {
                WriteString(w, noticer.Who);
                w.Write(noticer.Looked);

                w.Write(noticer.Dawns.Count);
                foreach (Dawns dawn in noticer.Dawns)
                {
                    WriteString(w, dawn.Of);
                    WriteAccount(w, dawn.Account);
                    w.Write((byte)dawn.How);
                    w.Write(dawn.At);
                    WriteNullableString(w, dawn.From);
                }
            }
        }

        byte[] raw = payload.ToArray();
        byte[] sealedBytes = SaveEnvelope.Allocate(Key, identity, Bounds, raw.Length);
        raw.CopyTo(sealedBytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(sealedBytes, ComputeFingerprint(raw));
        return sealedBytes;
    }

    public NoticingSaveData Decode(ReadOnlySpan<byte> data)
    {
        int payloadLength = SaveEnvelope.Open(Key, identity, Bounds, data);
        ReadOnlySpan<byte> body = data.Slice(SaveEnvelope.HeaderBytes, payloadLength);
        SaveEnvelope.Verify(Key, data, ComputeFingerprint(body));

        int offset = 0;

        if (!TryReadInt64(body, ref offset, out long nextHappening) || nextHappening < 0)
            throw new InvalidOperationException("world/noticing has an invalid happening counter.");

        // 1. KnowledgeState
        if (!TryReadInt64(body, ref offset, out long knowledgeCount) || knowledgeCount < 0
            || !TryReadCount(body, ref offset, MaxHolders, out int holderCount))
            throw new InvalidOperationException("world/noticing has an invalid knowledge header.");

        List<Knows> holders = new(holderCount);
        for (int h = 0; h < holderCount; h++)
        {
            if (!TryReadString(body, ref offset, out string holderName)
                || !TryReadCount(body, ref offset, MaxLearnedPerHolder, out int learnedCount))
                throw new InvalidOperationException("world/noticing has an invalid holder record.");

            List<Learned> entries = new(learnedCount);
            for (int l = 0; l < learnedCount; l++)
            {
                if (!TryReadAccount(body, ref offset, out Account? account)
                    || !TryReadByte(body, ref offset, out byte howByte) || !Enum.IsDefined((How)howByte)
                    || !TryReadDouble(body, ref offset, out double since)
                    || !TryReadNullableString(body, ref offset, out string? from)
                    || !TryReadDouble(body, ref offset, out double fresh))
                    throw new InvalidOperationException("world/noticing has an invalid learned record.");

                entries.Add(new Learned(account!, (How)howByte, since) { From = from, Fresh = fresh });
            }

            holders.Add(new Knows(holderName, entries));
        }

        // 2. TracesState
        if (!TryReadInt64(body, ref offset, out long tracesCount) || tracesCount < 0
            || !TryReadCount(body, ref offset, MaxTraces, out int traceCount))
            throw new InvalidOperationException("world/noticing has an invalid traces header.");

        List<Trace> traces = new(traceCount);
        for (int t = 0; t < traceCount; t++)
        {
            if (!TryReadInt64(body, ref offset, out long number)
                || !TryReadString(body, ref offset, out string what)
                || !TryReadDouble(body, ref offset, out double at)
                || !TryReadSpot(body, ref offset, out Spot where)
                || !TryReadNullableInt64(body, ref offset, out long? happening)
                || !TryReadNullableString(body, ref offset, out string? on))
                throw new InvalidOperationException("world/noticing has an invalid trace record.");

            traces.Add(new Trace(number, what, at, where) { Happening = happening, On = on });
        }

        // 3. Noticers
        if (!TryReadCount(body, ref offset, MaxNoticers, out int noticerCount))
            throw new InvalidOperationException("world/noticing has an invalid noticers header.");

        List<Noticer> noticers = new(noticerCount);
        for (int n = 0; n < noticerCount; n++)
        {
            if (!TryReadString(body, ref offset, out string who)
                || !TryReadInt64(body, ref offset, out long looked)
                || !TryReadCount(body, ref offset, MaxDawnsPerNoticer, out int dawnCount))
                throw new InvalidOperationException("world/noticing has an invalid noticer header.");

            List<Dawns> dawns = new(dawnCount);
            for (int d = 0; d < dawnCount; d++)
            {
                if (!TryReadString(body, ref offset, out string of)
                    || !TryReadAccount(body, ref offset, out Account? account)
                    || !TryReadByte(body, ref offset, out byte howByte) || !Enum.IsDefined((How)howByte)
                    || !TryReadDouble(body, ref offset, out double at)
                    || !TryReadNullableString(body, ref offset, out string? from))
                    throw new InvalidOperationException("world/noticing has an invalid dawn record.");

                dawns.Add(new Dawns(of, account!, (How)howByte, at) { From = from });
            }

            noticers.Add(new Noticer(who, looked, [], dawns));
        }

        if (offset != body.Length)
            throw new InvalidOperationException("world/noticing has trailing bytes.");

        return new NoticingSaveData(
            new KnowledgeState(knowledgeCount, holders),
            new TracesState(tracesCount, traces),
            noticers,
            nextHappening);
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

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    private static void WriteNullableString(BinaryWriter w, string? value)
    {
        if (value is null)
        {
            w.Write(-1);
            return;
        }

        WriteString(w, value);
    }

    private static void WriteNullableLong(BinaryWriter w, long? value)
    {
        w.Write(value.HasValue);
        if (value.HasValue) w.Write(value.Value);
    }

    private static void WriteNullableDouble(BinaryWriter w, double? value)
    {
        w.Write(value.HasValue);
        if (value.HasValue) w.Write(value.Value);
    }

    private static void WriteVector3(BinaryWriter w, Vector3 value)
    {
        w.Write(value.X);
        w.Write(value.Y);
        w.Write(value.Z);
    }

    private static void WriteSpot(BinaryWriter w, Spot value)
    {
        WriteString(w, value.Place);
        WriteVector3(w, value.Feet);
        w.Write(value.Turn.X);
        w.Write(value.Turn.Y);
        w.Write(value.Turn.Z);
        w.Write(value.Turn.W);
    }

    private static void WriteNullableSpot(BinaryWriter w, Spot? value)
    {
        w.Write(value.HasValue);
        if (value.HasValue) WriteSpot(w, value.Value);
    }

    private static void WriteAccount(BinaryWriter w, Account account)
    {
        WriteString(w, account.Matter);
        WriteString(w, account.What);
        w.Write(account.Number);
        WriteNullableString(w, account.Began);
        WriteNullableLong(w, account.Happening);
        WriteNullableString(w, account.Who);
        WriteNullableString(w, account.By);
        WriteNullableDouble(w, account.Much);
        w.Write(account.At);
        w.Write(account.GiveOrTake);
        WriteNullableSpot(w, account.Where);
        w.Write(account.Within);
        w.Write((byte)account.Sure);
    }

    private static bool TryReadByte(ReadOnlySpan<byte> buf, ref int offset, out byte value)
    {
        if (offset + 1 > buf.Length) { value = 0; return false; }
        value = buf[offset++];
        return true;
    }

    private static bool TryReadBool(ReadOnlySpan<byte> buf, ref int offset, out bool value)
    {
        if (!TryReadByte(buf, ref offset, out byte b) || b > 1) { value = false; return false; }
        value = b == 1;
        return true;
    }

    private static bool TryReadInt32(ReadOnlySpan<byte> buf, ref int offset, out int value)
    {
        if (offset + 4 > buf.Length) { value = 0; return false; }
        value = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset, 4));
        offset += 4;
        return true;
    }

    private static bool TryReadCount(ReadOnlySpan<byte> buf, ref int offset, int max, out int count) =>
        TryReadInt32(buf, ref offset, out count) && count >= 0 && count <= max;

    private static bool TryReadInt64(ReadOnlySpan<byte> buf, ref int offset, out long value)
    {
        if (offset + 8 > buf.Length) { value = 0; return false; }
        value = BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(offset, 8));
        offset += 8;
        return true;
    }

    private static bool TryReadNullableInt64(ReadOnlySpan<byte> buf, ref int offset, out long? value)
    {
        if (!TryReadBool(buf, ref offset, out bool has)) { value = null; return false; }
        if (!has) { value = null; return true; }
        if (!TryReadInt64(buf, ref offset, out long v)) { value = null; return false; }
        value = v;
        return true;
    }

    private static bool TryReadSingle(ReadOnlySpan<byte> buf, ref int offset, out float value)
    {
        if (offset + 4 > buf.Length) { value = 0f; return false; }
        value = BinaryPrimitives.ReadSingleLittleEndian(buf.Slice(offset, 4));
        offset += 4;
        return float.IsFinite(value);
    }

    private static bool TryReadDouble(ReadOnlySpan<byte> buf, ref int offset, out double value)
    {
        if (offset + 8 > buf.Length) { value = 0d; return false; }
        value = BinaryPrimitives.ReadDoubleLittleEndian(buf.Slice(offset, 8));
        offset += 8;
        return double.IsFinite(value);
    }

    private static bool TryReadNullableDouble(ReadOnlySpan<byte> buf, ref int offset, out double? value)
    {
        if (!TryReadBool(buf, ref offset, out bool has)) { value = null; return false; }
        if (!has) { value = null; return true; }
        if (!TryReadDouble(buf, ref offset, out double v)) { value = null; return false; }
        value = v;
        return true;
    }

    private static bool TryReadString(ReadOnlySpan<byte> buf, ref int offset, out string value)
    {
        if (!TryReadCount(buf, ref offset, MaxStringBytes, out int len) || offset + len > buf.Length)
        {
            value = string.Empty;
            return false;
        }

        value = Encoding.UTF8.GetString(buf.Slice(offset, len));
        offset += len;
        return true;
    }

    private static bool TryReadNullableString(ReadOnlySpan<byte> buf, ref int offset, out string? value)
    {
        if (!TryReadInt32(buf, ref offset, out int len))
        {
            value = null;
            return false;
        }

        if (len == -1)
        {
            value = null;
            return true;
        }

        if (len < 0 || len > MaxStringBytes || offset + len > buf.Length)
        {
            value = null;
            return false;
        }

        value = Encoding.UTF8.GetString(buf.Slice(offset, len));
        offset += len;
        return true;
    }

    private static bool TryReadVector3(ReadOnlySpan<byte> buf, ref int offset, out Vector3 value)
    {
        if (!TryReadSingle(buf, ref offset, out float x)
            || !TryReadSingle(buf, ref offset, out float y)
            || !TryReadSingle(buf, ref offset, out float z))
        {
            value = Vector3.Zero;
            return false;
        }

        value = new Vector3(x, y, z);
        return true;
    }

    private static bool TryReadSpot(ReadOnlySpan<byte> buf, ref int offset, out Spot value)
    {
        if (!TryReadString(buf, ref offset, out string place)
            || !TryReadVector3(buf, ref offset, out Vector3 feet)
            || !TryReadSingle(buf, ref offset, out float qx)
            || !TryReadSingle(buf, ref offset, out float qy)
            || !TryReadSingle(buf, ref offset, out float qz)
            || !TryReadSingle(buf, ref offset, out float qw))
        {
            value = default;
            return false;
        }

        value = new Spot(place, feet, new Quaternion(qx, qy, qz, qw));
        return true;
    }

    private static bool TryReadNullableSpot(ReadOnlySpan<byte> buf, ref int offset, out Spot? value)
    {
        if (!TryReadBool(buf, ref offset, out bool has)) { value = null; return false; }
        if (!has) { value = null; return true; }
        if (!TryReadSpot(buf, ref offset, out Spot s)) { value = null; return false; }
        value = s;
        return true;
    }

    private static bool TryReadAccount(ReadOnlySpan<byte> buf, ref int offset, out Account? value)
    {
        if (!TryReadString(buf, ref offset, out string matter)
            || !TryReadString(buf, ref offset, out string what)
            || !TryReadInt64(buf, ref offset, out long number)
            || !TryReadNullableString(buf, ref offset, out string? began)
            || !TryReadNullableInt64(buf, ref offset, out long? happening)
            || !TryReadNullableString(buf, ref offset, out string? who)
            || !TryReadNullableString(buf, ref offset, out string? by)
            || !TryReadNullableDouble(buf, ref offset, out double? much)
            || !TryReadDouble(buf, ref offset, out double at)
            || !TryReadDouble(buf, ref offset, out double giveOrTake)
            || !TryReadNullableSpot(buf, ref offset, out Spot? where)
            || !TryReadSingle(buf, ref offset, out float within)
            || !TryReadByte(buf, ref offset, out byte sureByte) || !Enum.IsDefined((Sure)sureByte))
        {
            value = null;
            return false;
        }

        value = new Account(matter, what)
        {
            Number = number,
            Began = began ?? string.Empty,
            Happening = happening,
            Who = who,
            By = by,
            Much = much,
            At = at,
            GiveOrTake = giveOrTake,
            Where = where,
            Within = within,
            Sure = (Sure)sureByte,
        };
        return true;
    }
}
