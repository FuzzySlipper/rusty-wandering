using System.Numerics;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>Live-debug adapter over <c>engine.Fire</c> (#12405) and the lazy Bagua casting field (#10529).</summary>
public sealed class ChemistryDebugModule : IDebugCommandModule
{
    private readonly Func<ChemistryModule> chemistrySource;
    private readonly Func<(double X, double Z)> playerColumn;
    private readonly Func<ChemistryCasting> castingSource;

    internal ChemistryDebugModule(Func<ChemistryModule> chemistry, Func<(double X, double Z)> playerColumn, Func<ChemistryCasting> casting)
    {
        chemistrySource = chemistry ?? throw new ArgumentNullException(nameof(chemistry));
        this.playerColumn = playerColumn ?? throw new ArgumentNullException(nameof(playerColumn));
        castingSource = casting ?? throw new ArgumentNullException(nameof(casting));
    }

    [DebugCommand("craft.chem.readout", Description = "Reads engine.Fire (#12405) and lazy Bagua casting state: burning count, MW, worker cost, write-back budget, and burn scars.")]
    public string Readout() => chemistrySource().Readout();

    [DebugCommand("craft.chem.chunks", Description = "Lists loaded chunks in the lazy Bagua casting field (or reports engine.Fire chunk counts when casting is idle).")]
    public string Chunks() => chemistrySource().ChunksReadout();

    [DebugCommand("craft.chem.changes", Description = "Diagnoses sleep in the lazy Bagua casting field: compares loaded chunk quantities between two calls.")]
    public string Changes() => chemistrySource().ChangesReadout();

    [DebugCommand("craft.chem.inline", Description = "Comparison (#10384): 1 steps the lazy Bagua casting field inline on the update; 0 (the default) steps on its worker.")]
    public string Inline(int on) => chemistrySource().SetInline(on != 0);

    [DebugCommand("craft.chem.weather", Description = "Reads the wind (m/s), rain (mm/h), snow cover, and effective wetting handed to engine.Fire.")]
    public string Weather() => chemistrySource().AmbientReadout();

    [DebugCommand("craft.chem.pace", Description = "Switches engine.Fire still-air spread pace between Engine FireMatters defaults (default) and Wandering-tuned Skin/Creeps (wandering) (#12405).")]
    public string Pace(string pace) => chemistrySource().SetPace(pace);

    [DebugCommand("craft.chem.reset", Description = "Assisted: resets engine.Fire on the current session (clears dampness, active fires, and decals).")]
    public string Reset() => chemistrySource().ResetFire();

    [DebugCommand("craft.chem.wind", Description = "Diagnostic wind override in m/s for engine.Fire: craft.chem.wind <x> <z>.")]
    public string Wind(float x, float z) => chemistrySource().SetWindOverride(new Vector3(x, 0f, z));

    [DebugCommand("craft.chem.wind.auto", Description = "Clears any diagnostic wind override so engine.Fire follows WeatherModule again.")]
    public string WindAuto() => chemistrySource().SetWindOverride(null);

    [DebugCommand("craft.chem.ignite", Description = "Assisted: holds a torch and flare on the top surface of world column x z on engine.Fire.")]
    public string Ignite(double x, double z) => chemistrySource().IgniteAt(x, z);

    [DebugCommand("craft.chem.ignite.at", Description = "Assisted: holds a torch and flare at exact 3D coordinates x y z on the active session's engine.Fire (overworld or separate cave/dungeon).")]
    public string IgniteAt(double x, double y, double z) => chemistrySource().IgniteAt3D(x, y, z);

    [DebugCommand("craft.chem.campfire", Description = "Assisted: places a 2x1x2 stack of burnable Log voxels at x y z and lights it on the active session's engine.Fire with zero manual smoke injection (#12339).")]
    public string Campfire(double x, double y, double z) => chemistrySource().CampfireAt(x, y, z);

    [DebugCommand("craft.chem.campfire.here", Description = "Assisted: places a 2x1x2 stack of burnable Log voxels ahead of the player and lights it on the active session's engine.Fire with zero manual smoke injection (#12339).")]
    public string CampfireHere() => chemistrySource().CampfireAhead();

    [DebugCommand("craft.chem.ignite.near", Description = "Assisted: lights the surface this many metres east and south of the player on engine.Fire.")]
    public string IgniteNear(double east, double south)
    {
        (double x, double z) = playerColumn();
        return chemistrySource().IgniteAt(x + east, z + south);
    }

    [DebugCommand("craft.chem.flare", Description = "Assisted: calls engine.Fire.Flare at world x y z with radius (m) and joules.")]
    public string Flare(double x, double y, double z, float radius, float joules) => chemistrySource().FlareAt(x, y, z, radius, joules);

    [DebugCommand("craft.chem.wet", Description = "Assisted: splashes water (mm) over a box around world x y z with radius (m) on engine.Fire.")]
    public string Wet(double x, double y, double z, float radius, float waterMm) => chemistrySource().WetAt(x, y, z, radius, waterMm);

    [DebugCommand("craft.chem.sample", Description = "Samples engine.Fire at world x y z: burning, skin warmth (K), flame (W), and radiant glare (W/m2).")]
    public string Sample(double x, double y, double z) => chemistrySource().SampleReadout(x, y, z);

    [DebugCommand("craft.chem.cell", Description = "Reads a world cell: engine.Fire sample plus lazy Bagua casting field quantities if loaded.")]
    public string Cell(long x, long y, long z) => chemistrySource().CellReadout(x, y, z);

    [DebugCommand("craft.chem.compose", Description = "The magic compiler (#10529): composes a hexagram, outer (upper) trigram over inner (lower), and says what it compiles to: craft.chem.compose heaven fire.")]
    public string Compose(string outer, string inner) => castingSource().Compose(outer, inner);

    [DebugCommand("craft.chem.cast", Description = "Casts the composed formula where the player aims, as the C key does.")]
    public string Cast() => castingSource().Cast();

    [DebugCommand("craft.chem.cast.at", Description = "Casts the composed formula at a world cell, as aiming at its top face would: craft.chem.cast.at x y z.")]
    public string CastAt(long x, long y, long z) => castingSource().CastAt(x, y, z);

    [DebugCommand("craft.chem.formula", Description = "The composed formula as compiled JSON: what a relic would carry, castable without the grammar.")]
    public string Formula() => castingSource().FormulaJson();

    [DebugCommand("craft.chem.formula.cast", Description = "Casts one of the formulas the game carries (content/game/chemistry/formulas.json) at a world cell: craft.chem.formula.cast torch x y z.")]
    public string CastFormula(string id, long x, long y, long z) => castingSource().CastFormula(id, (x, y, z));

    [DebugCommand("craft.chem.table", Description = "What each of the 64 hexagrams compiles to in the grammar, one line each.")]
    public string Table() => castingSource().Table();

    [DebugCommand("craft.chem.overlay", Description = "Shows one quantity of the field as cubes (heat, moisture, smoke, charge, gust, bind), none, or cast: whatever each cast acts through (the default).")]
    public string Overlay(string quantity) => castingSource().ShowOverlay(quantity);
}
