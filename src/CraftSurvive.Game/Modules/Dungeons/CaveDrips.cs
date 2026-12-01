using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>How much live water a cave holds (#11277), from its style (#11234): none frozen, drips in a drained cave, running water in a live one.</summary>
internal enum CaveLiveWater
{
    /// <summary>Frozen, or a separate space: no drips, no running water.</summary>
    None,

    /// <summary>A drained cave (relict, hypogene): drips from its stalactites, and nothing runs.</summary>
    Drips,

    /// <summary>A cave whose streams still run (an active river, or a landmark cave): drips, and water running down its formations.</summary>
    Running,
}

/// <summary>
/// Drips in the caves (#11277; Patch, 2026-12-01: "water drips (particles?) ... should just feel dynamic"): drops falling from
/// the tips of the stalactites and straws the cave hung where its water drips, each on its own steady beat, with a splash
/// where it lands on the floor or a pool. Each drop and its splash are one-shot particles from the Engine's presentation
/// service, timed here so the splash comes as the drop arrives. Only the drips within reach of the player's lantern fall,
/// and they are as bright as the lantern lights them there: underground nothing shows but what a light shows.
/// </summary>
internal sealed class CaveDrips : IDisposable
{
    private const float Gravity = 9.8f;

    /// <summary>How long a site waits between drops (seconds) in a cave whose water runs; a drained cave's drip slower (<see cref="DrainedSlower"/>).</summary>
    private const float QuickestBeat = 1.2f, SlowestBeat = 5.5f, DrainedSlower = 1.8f;

    /// <summary>Drips fall within this reach of the lantern (metres, about its range), at most so many at once, the nearest first.</summary>
    private const float Reach = DungeonModule.LanternRange;
    private const int MostSites = 32;

    // A drop: a few particles falling from the tip a hair apart, so it reads as a short streak; their size (metres) and colour
    // at full light (linear), and how far they spread as they leave.
    private const uint DropParticles = 6;
    private const float DropSize = 0.04f, DropLead = 0.7f;
    private static readonly Vector3 DropColour = new(0.75f, 0.85f, 0.95f);
    private const float DropAlpha = 0.85f;

    // A splash: droplets thrown up and out where it lands, briefly.
    private const uint SplashParticles = 10;
    private const float SplashSize = 0.03f, SplashOut = 0.6f, SplashUpLeast = 0.5f, SplashUpMost = 1.3f, SplashLifeLeast = 0.18f, SplashLifeMost = 0.4f;
    private const float SplashAlpha = 0.7f;

    /// <summary>The site's light falls off with the lantern's: full near it, nothing at its reach.</summary>
    private const float LightFull = 3f;

    private const string DropSignal = "craftsurvive.cave.drip", SplashSignal = "craftsurvive.cave.splash";

    /// <summary>A drip site in a cave's own frame: the tip the drop leaves, how far it falls, and its beat.</summary>
    internal readonly record struct Site(Vector3 Tip, float Fall, bool OnWater, float Beat, float Offset);

    private readonly IEngineContext engine;
    private readonly RenderResource sprite;
    private double time;
    private long drops, splashes, refused;

    // The drips' own time on the update (#10907): how many updates moved them, their total and their slowest.
    private long advances;
    private double advanceMs, slowestMs;

    /// <param name="sprite">The drops' sprite, which this disposes.</param>
    internal CaveDrips(IEngineContext engine, RenderResource sprite)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.sprite = sprite;
    }

    /// <summary>How much live water a planned box holds by its system's style; a landmark cave's runs.</summary>
    internal static CaveLiveWater Of(DungeonLayout layout, CavePlacement cave) => layout.Frozen ? CaveLiveWater.None
        : cave.Planned?.System.Style switch
        {
            UndergroundStyle.Relict or UndergroundStyle.Hypogene => CaveLiveWater.Drips,
            UndergroundStyle.Ice => CaveLiveWater.Drips,
            _ => CaveLiveWater.Running,
        };

    /// <summary>The cave's drip sites now: its falls, each on its own beat (slower in a drained cave), none where it froze.</summary>
    internal static Site[] Sites(DungeonLayout layout, CaveLiveWater water)
    {
        if (water == CaveLiveWater.None)
        {
            return [];
        }

        float slower = water == CaveLiveWater.Drips ? DrainedSlower : 1f;
        return [.. layout.DripFalls.Select(fall =>
        {
            // Each site's own beat and offset, from where it hangs.
            uint hash = (uint)HashCode.Combine(MathF.Round(fall.Tip.X * 4f), MathF.Round(fall.Tip.Y * 4f), MathF.Round(fall.Tip.Z * 4f));
            float pick = (hash & 0xFFFF) / 65535f, offset = (hash >> 16) / 65535f;
            return new Site(fall.Tip, fall.Fall, fall.OnWater, (QuickestBeat + ((SlowestBeat - QuickestBeat) * pick)) * slower, offset);
        })];
    }

    /// <summary>
    /// Moves the drips on by <paramref name="seconds"/>: every site near the eye whose beat came round lets a drop go, and
    /// every drop that has fallen its height splashes. <paramref name="caves"/> are the dressed caves' sites with how a point
    /// of each one's frame stands in the walking session.
    /// </summary>
    internal void Advance(double seconds, IEnumerable<(Site[] Sites, Func<Vector3, Vector3> Local)> caves, Vector3 eye)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Move(seconds, caves, eye);
        }
        finally
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            advances++;
            advanceMs += ms;
            slowestMs = Math.Max(slowestMs, ms);
        }
    }

    private void Move(double seconds, IEnumerable<(Site[] Sites, Func<Vector3, Vector3> Local)> caves, Vector3 eye)
    {
        double before = time;
        time += seconds;
        if (seconds <= 0d)
        {
            return;
        }

        foreach ((Site site, Vector3 tip) in caves
            .SelectMany(cave => cave.Sites.Select(site => (Site: site, Tip: cave.Local(site.Tip))))
            .Where(s => Vector3.DistanceSquared(s.Tip, eye) < Reach * Reach)
            .OrderBy(s => Vector3.DistanceSquared(s.Tip, eye))
            .Take(MostSites))
        {
            float light = Light(Vector3.Distance(tip, eye));
            if (light <= 0f)
            {
                continue;
            }

            float fallTime = MathF.Sqrt(2f * site.Fall / Gravity);
            if (Beats(site, before, time))
            {
                Emit(Drop(tip, fallTime, light), ref drops);
            }

            if (Beats(site, before - fallTime, time - fallTime))
            {
                Emit(Splash(tip - new Vector3(0f, site.Fall, 0f), light, site.OnWater), ref splashes);
            }
        }
    }

    public void Dispose() => sprite.Dispose();

    internal string Readout => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"drips: drops={drops} splashes={splashes} refused={refused} updateMs mean={(advances == 0 ? 0d : advanceMs / advances):F3} slowest={slowestMs:F2} over {advances}");

    /// <summary>Whether a site's beat came round between two times.</summary>
    private static bool Beats(Site site, double from, double to) =>
        Math.Floor((to / site.Beat) + site.Offset) > Math.Floor((from / site.Beat) + site.Offset);

    private static float Light(float distance) => Math.Clamp((Reach - distance) / (Reach - LightFull), 0f, 1f);

    private void Emit(PresentationParticleDescriptor descriptor, ref long count)
    {
        try
        {
            engine.Presentation.EmitParticles(descriptor);
            count++;
        }
        catch (EngineCallException)
        {
            refused++;
        }
    }

    private PresentationParticleDescriptor Drop(Vector3 tip, float life, float light) => Burst(DropSignal, tip, DropParticles, DropSize,
        new Vector3(0f, -DropLead, 0f), Vector3.Zero, new Vector3(0f, -Gravity, 0f), life, life, DropColour * light, DropAlpha, (ulong)(time * 1000d));

    private PresentationParticleDescriptor Splash(Vector3 at, float light, bool onWater) => Burst(SplashSignal, at, SplashParticles, SplashSize,
        new Vector3(-SplashOut, SplashUpLeast * (onWater ? 1.4f : 1f), -SplashOut), new Vector3(SplashOut, SplashUpMost * (onWater ? 1.4f : 1f), SplashOut),
        new Vector3(0f, -Gravity, 0f), SplashLifeLeast, SplashLifeMost, DropColour * light, SplashAlpha, (ulong)(time * 1000d) ^ 0x5A5AUL);

    private PresentationParticleDescriptor Burst(string signal, Vector3 at, uint count, float size, Vector3 velocityMin, Vector3 velocityMax,
        Vector3 acceleration, float lifeMin, float lifeMax, Vector3 rgb, float alpha, ulong seed) => new()
    {
        SignalId = signal,
        Visible = true,
        Anchor = new PresentationAnchor { Kind = PresentationAnchorKind.World, Position = at },
        Sprite = sprite,
        SpriteFrameCount = 1,
        Visual = PresentationParticleVisual.Billboard,
        SizeMode = PresentationParticleSizeMode.World,
        Blend = PresentationParticleBlendMode.Alpha,
        BurstCount = count,
        RatePerSecond = 0f,
        // Room for the burst and a spare: an emitter filled to its last place drops one.
        MaxParticles = count + 1,
        LifetimeMinSeconds = lifeMin,
        LifetimeMaxSeconds = lifeMax,
        VelocityMin = velocityMin,
        VelocityMax = velocityMax,
        Acceleration = acceleration,
        SizeCurve = new PresentationParticleScalarKey[] { new() { Age = 0f, Value = size }, new() { Age = 1f, Value = size } },
        // Particle colour keys are linear (#9844).
        ColorCurve = new PresentationParticleColorKey[]
        {
            new() { Age = 0f, Color = new Color(rgb.X, rgb.Y, rgb.Z, alpha) },
            new() { Age = 1f, Color = new Color(rgb.X, rgb.Y, rgb.Z, alpha * 0.6f) },
        },
        Seed = seed == 0UL ? 1UL : seed,
    };
}
