using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Persisted form of <see cref="FirearmArmory"/> under <see cref="SaveManifest.FirearmArmory"/> (#12145):
/// fixed-size little-endian records (1 reserve/header record followed by 1 record per firearm) sealed by <see cref="SaveEnvelope"/>.
/// </summary>
internal sealed class FirearmArmoryCodec(SaveIdentity identity) : IProductStateCodec<FirearmArmorySnapshot>
{
    private const int HeaderRecordKind = 0;
    private const int FirearmRecordKind = 1;
    private const int MaxFirearmRecords = 32;
    private const int MaxReserveCount = 100_000;

    private const byte FlagNextLeftBarrel = 1 << 0;
    private const byte FlagBayonetFixed = 1 << 1;
    private const byte FlagStockAttached = 1 << 2;
    private const byte FlagHasReload = 1 << 3;
    private const byte FlagReloadLatched = 1 << 4;

    /// <summary>
    /// 1 byte kind + 1 byte flags + 2 bytes weapon code + 5 ints (20 B) + 1 float (4 B) + 1 double (8 B) = 36 bytes per record.
    /// </summary>
    internal const int RecordBytes = 36;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxFirearmRecords + 1, RecordBytes);

    private static SaveKey Key => SaveManifest.FirearmArmory;

    public void Encode(in FirearmArmorySnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(FirearmArmorySnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        int recordCount = 1 + state.Firearms.Count;
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, recordCount);
        SaveWriter writer = SaveEnvelope.Records(bytes);

        // Record 0: reserves + active reload weapon code.
        writer.Byte(HeaderRecordKind);
        writer.Byte(0);
        writer.UInt16(0);
        writer.Int32(state.ReserveFlintlockBall);
        writer.Int32(state.ReservePercussionBall);
        writer.Int32(state.ReserveRevolverBall);
        writer.Int32(state.ReserveScatterShot);
        writer.Int32(state.ActiveReloadWeaponCode);
        writer.Single(0f);
        writer.Double(0d);

        foreach (SavedFirearmState gun in state.Firearms)
        {
            byte flags = 0;
            if (gun.NextLeftBarrel) flags |= FlagNextLeftBarrel;
            if (gun.BayonetFixed) flags |= FlagBayonetFixed;
            if (gun.StockAttached) flags |= FlagStockAttached;
            FirearmReloadWork reload = gun.SavedReload ?? default;
            if (gun.SavedReload.HasValue)
            {
                flags |= FlagHasReload;
                if (reload.Latched) flags |= FlagReloadLatched;
            }

            writer.Byte(FirearmRecordKind);
            writer.Byte(flags);
            writer.UInt16(checked((ushort)gun.WeaponCode));
            writer.Int32(gun.Loaded);
            writer.Int32(gun.ChamberIndex);
            writer.Int32(gun.SavedReload.HasValue ? reload.UnitsTarget : 0);
            writer.Int32(gun.SavedReload.HasValue ? reload.UnitsCharged : 0);
            writer.Int32(gun.SavedReload.HasValue ? reload.UnitsReady : 0);
            writer.Single(gun.SavedReload.HasValue ? reload.DurationSeconds : 0f);
            writer.Double(gun.SavedReload.HasValue ? reload.ElapsedSeconds : 0d);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state));
        return bytes;
    }

    public FirearmArmorySnapshot Decode(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        if (count < 1)
            throw new InvalidOperationException($"{Key.Key} is missing its armory header record.");

        SaveReader reader = SaveEnvelope.Records(payload);

        byte headerKind = reader.Byte();
        byte headerFlags = reader.Byte();
        ushort headerPad = reader.UInt16();
        int reserveFlint = reader.Int32();
        int reservePerc = reader.Int32();
        int reserveRev = reader.Int32();
        int reserveScatter = reader.Int32();
        int activeCode = reader.Int32();
        float headerFloat = reader.Single();
        double headerDouble = reader.Double();

        if (headerKind != HeaderRecordKind
            || headerFlags != 0
            || headerPad != 0
            || BitConverter.SingleToUInt32Bits(headerFloat) != 0u
            || BitConverter.DoubleToUInt64Bits(headerDouble) != 0UL)
        {
            throw new InvalidOperationException($"{Key.Key} has an invalid header record.");
        }

        List<SavedFirearmState> firearms = new(count - 1);
        for (int index = 1; index < count; index++)
        {
            byte kind = reader.Byte();
            byte flags = reader.Byte();
            int weaponCode = reader.UInt16();
            int loaded = reader.Int32();
            int chamber = reader.Int32();
            int unitsTarget = reader.Int32();
            int unitsCharged = reader.Int32();
            int unitsReady = reader.Int32();
            float duration = reader.Single();
            double elapsed = reader.Double();

            if (kind != FirearmRecordKind)
                throw new InvalidOperationException($"{Key.Key} holds an unknown firearm record kind.");
            if ((flags & ~(FlagNextLeftBarrel | FlagBayonetFixed | FlagStockAttached | FlagHasReload | FlagReloadLatched)) != 0)
                throw new InvalidOperationException($"{Key.Key} holds unknown firearm record flags.");
            if (!FirearmSpecs.TryGetByCode(weaponCode, out FirearmSpec spec))
                throw new InvalidOperationException($"{Key.Key} references unknown firearm code {weaponCode}.");

            bool hasReload = (flags & FlagHasReload) != 0;
            if (!hasReload && ((flags & FlagReloadLatched) != 0
                || unitsTarget != 0
                || unitsCharged != 0
                || unitsReady != 0
                || BitConverter.SingleToUInt32Bits(duration) != 0u
                || BitConverter.DoubleToUInt64Bits(elapsed) != 0UL))
            {
                throw new InvalidOperationException($"{Key.Key} holds unexpected reload bytes on an idle firearm record.");
            }

            FirearmReloadWork? reload = hasReload
                ? new FirearmReloadWork(
                    spec.WeaponId,
                    duration,
                    elapsed,
                    unitsTarget,
                    unitsCharged,
                    (flags & FlagReloadLatched) != 0,
                    unitsReady)
                : null;

            firearms.Add(new SavedFirearmState(
                weaponCode,
                loaded,
                chamber,
                (flags & FlagNextLeftBarrel) != 0,
                (flags & FlagBayonetFixed) != 0,
                (flags & FlagStockAttached) != 0,
                reload));
        }

        FirearmArmorySnapshot snapshot = new(
            reserveFlint,
            reservePerc,
            reserveRev,
            reserveScatter,
            activeCode,
            firearms);

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, snapshot));
        Validate(snapshot);
        return snapshot;
    }

    private static void Validate(FirearmArmorySnapshot state)
    {
        if (state.Firearms.Count > MaxFirearmRecords)
            throw new InvalidOperationException($"{Key.Key} keeps more firearm records than allowed.");

        if (state.ReserveFlintlockBall < 0 || state.ReserveFlintlockBall > MaxReserveCount
            || state.ReservePercussionBall < 0 || state.ReservePercussionBall > MaxReserveCount
            || state.ReserveRevolverBall < 0 || state.ReserveRevolverBall > MaxReserveCount
            || state.ReserveScatterShot < 0 || state.ReserveScatterShot > MaxReserveCount)
        {
            throw new InvalidOperationException($"{Key.Key} holds an out-of-range ammunition reserve.");
        }

        if (state.ActiveReloadWeaponCode != -1 && !FirearmSpecs.TryGetByCode(state.ActiveReloadWeaponCode, out _))
            throw new InvalidOperationException($"{Key.Key} references an unknown active reload weapon.");

        HashSet<int> seen = [];
        foreach (SavedFirearmState gun in state.Firearms)
        {
            if (!FirearmSpecs.TryGetByCode(gun.WeaponCode, out FirearmSpec spec))
                throw new InvalidOperationException($"{Key.Key} references unknown firearm code {gun.WeaponCode}.");
            if (!seen.Add(gun.WeaponCode))
                throw new InvalidOperationException($"{Key.Key} holds duplicate firearm code {gun.WeaponCode}.");
            if (gun.Loaded < 0 || gun.Loaded > spec.Capacity)
                throw new InvalidOperationException($"{Key.Key} holds out-of-range loaded count for {spec.WeaponId}.");
            if (gun.ChamberIndex < 0 || gun.ChamberIndex >= spec.Capacity)
                throw new InvalidOperationException($"{Key.Key} holds out-of-range chamber index for {spec.WeaponId}.");

            if (gun.SavedReload is FirearmReloadWork work)
            {
                if (!float.IsFinite(work.DurationSeconds) || !double.IsFinite(work.ElapsedSeconds)
                    || work.DurationSeconds <= 0f || work.ElapsedSeconds < 0d || work.ElapsedSeconds > work.DurationSeconds + 0.001d
                    || work.UnitsTarget < 1 || work.UnitsTarget > spec.Capacity
                    || work.UnitsCharged < 0 || work.UnitsCharged > work.UnitsTarget
                    || work.UnitsReady < 0 || work.UnitsReady > work.UnitsCharged)
                {
                    throw new InvalidOperationException($"{Key.Key} holds an invalid reload state for {spec.WeaponId}.");
                }
            }
        }
    }

    private static ulong Fingerprint(ulong seed, FirearmArmorySnapshot state)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix(state.ReserveFlintlockBall);
        hash.Mix(state.ReservePercussionBall);
        hash.Mix(state.ReserveRevolverBall);
        hash.Mix(state.ReserveScatterShot);
        hash.Mix(state.ActiveReloadWeaponCode);

        foreach (SavedFirearmState gun in state.Firearms)
        {
            hash.Mix(gun.WeaponCode);
            hash.Mix(gun.Loaded);
            hash.Mix(gun.ChamberIndex);
            hash.Mix(gun.NextLeftBarrel ? 1 : 0);
            hash.Mix(gun.BayonetFixed ? 1 : 0);
            hash.Mix(gun.StockAttached ? 1 : 0);
            if (gun.SavedReload is FirearmReloadWork work)
            {
                hash.Mix(1);
                hash.Mix(work.Latched ? 1 : 0);
                hash.Mix(work.UnitsTarget);
                hash.Mix(work.UnitsCharged);
                hash.Mix(work.UnitsReady);
                hash.Mix(BitConverter.SingleToUInt32Bits(work.DurationSeconds));
                hash.Mix(work.ElapsedSeconds);
            }
            else
            {
                hash.Mix(0);
            }
        }

        return hash.Value;
    }
}
