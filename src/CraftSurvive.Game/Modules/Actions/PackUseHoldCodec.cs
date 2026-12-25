using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// Persists the player's remaining owed pack-use hold-up time in seconds under
/// <see cref="SaveManifest.PlayerPackUseHold"/> (#12730, #12724 msg 55868), so saving mid-recovery
/// or right after using items in a paused pack enforces the remaining hold-up on reload.
/// Legacy saves without this key restore cleanly with <c>0f</c> owed time.
/// </summary>
internal sealed class PackUseHoldCodec(SaveIdentity identity) : IProductStateCodec<float>
{
    /// <summary>One 64-bit IEEE double (exact seconds, matching <see cref="Survival.SurvivalCodec"/>).</summary>
    internal const int RecordBytes = sizeof(double);

    /// <summary>Upper bound for persisted owed hold-up time (10 minutes covers any realistic paused-pack queue).</summary>
    internal const float MaximumOwedSeconds = 600f;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: 1, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerPackUseHold;

    public void Encode(in float state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(float owedSeconds)
    {
        Validate(owedSeconds);
        double stored = owedSeconds;
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, count: 1);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        writer.Double(stored);
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, stored));
        return bytes;
    }

    public float Decode(ReadOnlySpan<byte> payload)
    {
        if (SaveEnvelope.Open(Key, identity, Bounds, payload) != 1)
        {
            throw new InvalidOperationException($"{Key.Key} holds exactly one record.");
        }

        SaveReader reader = SaveEnvelope.Records(payload);
        double stored = reader.Double();
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, stored));
        if (!double.IsFinite(stored) || stored < 0d || stored > MaximumOwedSeconds)
        {
            throw new InvalidOperationException($"{Key.Key} holds an out-of-range owed hold-up duration {stored}.");
        }

        return (float)stored;
    }

    private static void Validate(float owedSeconds)
    {
        if (!float.IsFinite(owedSeconds) || owedSeconds < 0f || owedSeconds > MaximumOwedSeconds)
        {
            throw new InvalidOperationException($"{Key.Key} holds an out-of-range owed hold-up duration {owedSeconds}.");
        }
    }

    private static ulong Fingerprint(ulong seed, double owedSeconds)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix(owedSeconds);
        return hash.Value;
    }
}
