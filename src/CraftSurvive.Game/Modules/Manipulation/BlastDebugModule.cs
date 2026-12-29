using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Manipulation;

/// <summary>Live-debug adapters over <see cref="BlastModule"/>; it owns no state of its own.</summary>
public sealed class BlastDebugModule : IDebugCommandModule
{
    private readonly Func<BlastModule> blastSource;
    private BlastModule blast => blastSource();

    internal BlastDebugModule(Func<BlastModule> blast)
    {
        this.blastSource = blast ?? throw new ArgumentNullException(nameof(blast));
    }

    [DebugCommand("craft.blast.fire", Description = "Fires a charge at a cell: evaluates shared Blasts damage/cover/knockback, then breaks blocks within the radius respecting material hardness.")]
    public string Fire(long x, long y, long z, long radius) => blast.Fire(x, y, z, radius);

    [DebugCommand("craft.blast.place", Description = "Places a chain-ignitable black-powder charge ahead of the player.")]
    public string Place(long radius = 2) => blast.PlaceFromCommand(radius);

    [DebugCommand("craft.blast.light", Description = "Lights a black-powder charge in the player's hand (burns down until thrown or goes off in hand).")]
    public string Light() => blast.LightFromCommand();

    [DebugCommand("craft.blast.throw", Description = "Throws a lit (or freshly lit) black-powder charge along the player's aim via shared RustyWorlds Blasts.")]
    public string Throw(float speed = 11.5f) => blast.ThrowFromCommand(speed);

    [DebugCommand("craft.blast.readout", Description = "Reports charges fired, cells cleared, actors hurt/spared, chain ignitions, lit fuses, and the last charge's cost.")]
    public string Readout() => blast.Readout();
}
