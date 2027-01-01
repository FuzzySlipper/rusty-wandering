using System.Buffers;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Places;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// Strict fail-closed binary codec for <see cref="LocationState"/> under <see cref="SaveManifest.PlayerLocations"/> (#13416),
/// preserving the recorded apart-place return stack (<see cref="Locations.Read"/> / <see cref="Locations.Restore"/>) across reloads.
/// </summary>
internal sealed class LocationStateCodec(SaveIdentity identity) : IProductStateCodec<LocationState>
{
    internal const int RecordBytes = 1;

    private const int MaxPayloadBytes = 64 * 1024;
    private const int MaxReturns = 32;
    private const int MaxStringBytes = 256;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.PlayerLocations;

    public void Encode(in LocationState state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(LocationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(state.Returns.Count);
            for (int i = 0; i < state.Returns.Count; i++)
            {
                ReturnEntry entry = state.Returns[i];
                WriteString(w, entry.ApartPlace);
                WriteSpot(w, entry.ReturnSpot);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public LocationState Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        int count = ReadCount(r, MaxReturns, "return entries");
        List<ReturnEntry> returns = new(count);
        HashSet<string> seenPlaces = new(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string apartPlace = ReadRequiredString(r, "apart place");
            if (!seenPlaces.Add(apartPlace))
                throw new InvalidOperationException($"{Key.Key} holds duplicate apart place '{apartPlace}'.");

            Spot returnSpot = ReadSpot(r, apartPlace);
            returns.Add(new ReturnEntry(apartPlace, returnSpot));
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} has {ms.Length - ms.Position} unexpected trailing bytes.");

        LocationState state = new(returns);
        Validate(state);
        return state;
    }

    private static void Validate(LocationState state)
    {
        if (state.Returns is null)
            throw new InvalidOperationException($"{Key.Key} holds a null return list.");
        if (state.Returns.Count > MaxReturns)
            throw new InvalidOperationException($"{Key.Key} holds {state.Returns.Count} return entries (max {MaxReturns}).");

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < state.Returns.Count; i++)
        {
            ReturnEntry entry = state.Returns[i];
            ValidateString(entry.ApartPlace, "apart place");
            if (!seen.Add(entry.ApartPlace))
                throw new InvalidOperationException($"{Key.Key} holds duplicate apart place '{entry.ApartPlace}'.");

            ValidateSpot(entry.ReturnSpot, entry.ApartPlace);
        }
    }

    private static void ValidateString(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} holds an empty {label}.");
        if (Encoding.UTF8.GetByteCount(value) > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {label} exceeds {MaxStringBytes} UTF-8 bytes.");
    }

    private static void ValidateSpot(in Spot spot, string context)
    {
        ValidateString(spot.Place, $"return spot place for '{context}'");
        foreach (float value in (ReadOnlySpan<float>)[spot.Feet.X, spot.Feet.Y, spot.Feet.Z, spot.Turn.X, spot.Turn.Y, spot.Turn.Z, spot.Turn.W])
        {
            if (!float.IsFinite(value))
                throw new InvalidOperationException($"{Key.Key} holds a non-finite return coordinate for '{context}'.");
        }

        if (Math.Abs(spot.Feet.X) > TerrainConstants.MaximumCoordinateMagnitude
            || Math.Abs(spot.Feet.Y) > TerrainConstants.MaximumCoordinateMagnitude
            || Math.Abs(spot.Feet.Z) > TerrainConstants.MaximumCoordinateMagnitude)
        {
            throw new InvalidOperationException($"{Key.Key} holds an out-of-world return spot for '{context}'.");
        }

        if (spot.Turn.LengthSquared() < 1e-6f)
            throw new InvalidOperationException($"{Key.Key} holds a zero return orientation for '{context}'.");
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        w.Write(utf8.Length);
        w.Write(utf8);
    }

    private static void WriteSpot(BinaryWriter w, in Spot spot)
    {
        WriteString(w, spot.Place);
        w.Write(spot.Feet.X);
        w.Write(spot.Feet.Y);
        w.Write(spot.Feet.Z);
        w.Write(spot.Turn.X);
        w.Write(spot.Turn.Y);
        w.Write(spot.Turn.Z);
        w.Write(spot.Turn.W);
    }

    private static int ReadCount(BinaryReader r, int max, string label)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} declares {count} {label} (max {max}).");
        return count;
    }

    private static string ReadRequiredString(BinaryReader r, string label)
    {
        int byteCount = r.ReadInt32();
        if (byteCount <= 0 || byteCount > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} has invalid {label} length {byteCount}.");
        byte[] bytes = r.ReadBytes(byteCount);
        if (bytes.Length != byteCount)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly while reading {label}.");
        string decoded = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(decoded))
            throw new InvalidOperationException($"{Key.Key} holds a blank {label}.");
        return decoded;
    }

    private static Spot ReadSpot(BinaryReader r, string context)
    {
        string place = ReadRequiredString(r, $"return spot place for '{context}'");
        Vector3 feet = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        Quaternion turn = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        return new Spot(place, feet, turn);
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> body)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((ulong)body.Length);
        for (int i = 0; i < body.Length; i++)
            hash.Mix(body[i]);
        return hash.Value;
    }
}
