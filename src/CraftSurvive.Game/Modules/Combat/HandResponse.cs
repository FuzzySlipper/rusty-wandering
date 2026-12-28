using System.Numerics;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Critically damped first-person grip inertia spring driven by actual post-collision player body motion
/// and landing speed (#12145, ported from worlds-chaos HandResponse). Never steers gameplay aim and scales
/// cleanly to zero during Aim Down Sights so iron sights remain rock steady.
/// </summary>
internal sealed class HandResponse
{
    private const float Damping = 19f;
    private const float MotionGain = 2.8f;
    private const float LandingThresholdMetresPerSecond = 1.5f;
    private const float LandingGain = 0.17f;
    private const float MaxVelocityMetresPerSecond = 1.4f;
    private const float MaxOffsetMetres = 0.032f;

    private Vector3 velocity;

    internal Vector3 Offset { get; private set; }

    internal void Impulse(float landingSpeed, Vector3 displacement, Vector3 forward)
    {
        Vector3 flatForward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        Vector3 right = Vector3.Cross(flatForward, Vector3.UnitY);
        right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
        Vector3 up = Vector3.Cross(right, flatForward);

        Vector3 local = new(
            Vector3.Dot(displacement, right),
            Vector3.Dot(displacement, up),
            -Vector3.Dot(displacement, flatForward));

        velocity -= (MotionGain * local) + (Vector3.UnitY * (LandingGain * MathF.Max(0f, landingSpeed - LandingThresholdMetresPerSecond)));
        if (velocity.LengthSquared() > MaxVelocityMetresPerSecond * MaxVelocityMetresPerSecond)
        {
            velocity = MaxVelocityMetresPerSecond * Vector3.Normalize(velocity);
        }
    }

    internal void Contact(Vector3 impulse, Vector3 forward, bool loose)
    {
        Impulse(0f, impulse * (loose ? 0.009f : 0.018f), forward);
    }

    internal void Step(float seconds)
    {
        if (seconds <= 0f)
            return;

        float decay = MathF.Exp(-Damping * seconds);
        Vector3 slope = velocity + (Damping * Offset);
        Offset = Vector3.Clamp((Offset + (seconds * slope)) * decay, new Vector3(-MaxOffsetMetres), new Vector3(MaxOffsetMetres));
        velocity = (velocity - (Damping * seconds * slope)) * decay;
    }

    internal Vector3 CarryOffset(float aimShare, float motionScale) =>
        Offset * (Math.Clamp(1f - aimShare, 0f, 1f) * Math.Clamp(motionScale, 0f, 1f));

    internal void Reset()
    {
        Offset = Vector3.Zero;
        velocity = Vector3.Zero;
    }
}
