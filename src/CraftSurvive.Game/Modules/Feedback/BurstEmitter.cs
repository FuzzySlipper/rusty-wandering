using System.Numerics;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Feedback;

/// <summary>
/// Shows cues as Engine GPU <see cref="ParticleEffects"/> bursts (<see cref="Bursts.DescribeCue"/>) through the
/// Engine's one-shot emission (#12436). A cue raised with an identity always looks the same; one without takes the
/// next of a running count. A burst the Engine refuses is counted and reported, and play goes on.
/// </summary>
internal sealed class BurstEmitter
{
    /// <summary>Mixed into a running count, so bursts without an identity of their own still differ.</summary>
    private const ulong SequenceMix = 0x9E37_79B9_7F4A_7C15UL;

    private readonly IEngineContext engine;
    private ulong sequence;
    private long emitted;
    private long refused;
    private string lastFailure = "none";

    internal BurstEmitter(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    internal void Start()
    {
        // Engine GPU ParticleEffects use built-in procedural visuals (Puff, Glow, Flash, Cube, Leaf) and require no texture open.
    }

    /// <summary>Shows one cue, if it has a burst and a place.</summary>
    internal void Show(RaisedCue raised)
    {
        if (raised.At is not Vector3 at || !Bursts.HasBurst(raised.Cue))
        {
            return;
        }

        ulong identity = raised.Identity != 0UL ? raised.Identity : unchecked(++sequence * SequenceMix);
        PresentationParticleDescriptor[] descriptors = Bursts.DescribeCue(raised.Cue, at, identity, raised.Surface);
        for (int index = 0; index < descriptors.Length; index++)
        {
            try
            {
                engine.Presentation.EmitParticles(descriptors[index]);
                emitted++;
            }
            catch (EngineCallException exception)
            {
                refused++;
                lastFailure = exception.Message;
            }
        }
    }

    internal string Readout() => $"bursts emitted={emitted} refused={refused} failure={lastFailure}";
}
