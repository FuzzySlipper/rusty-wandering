namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The beds a canyon cuts through (#11288), laid by the world's height, so both walls of a canyon and its neighbours show
/// the same beds at the same heights. The height is cut into formations <see cref="FormationMetres"/> tall, each holding
/// <see cref="BedsPerFormation"/> beds whose thickness, hardness and colour come from a hash of the formation and the bed:
/// thin beds are common and thick ones rare, from about 3 to 40 m. The bedded rock's shaders (bedded-rock.wgsl,
/// far-cliff.wgsl) lay the same beds with the same hash, so the colour bands sit on the wall's own steps.
/// </summary>
internal static class CanyonStrata
{
    /// <summary>A formation's height, metres: the beds repeat no pattern shorter than this (the shaders read it from BeddedRock).</summary>
    internal const float FormationMetres = 96f;

    /// <summary>Beds in a formation, so about 16 m a bed, from about 3 to 40 m.</summary>
    internal const int BedsPerFormation = 6;

    /// <summary>The strata's salt, as the shaders have it; a bed's hardness takes the next salt, its colour the one after, its slope the next.</summary>
    internal const int Salt = 11288;

    /// <summary>A bed is hard (a cliff) when its hardness draw is at least this, as the shaders' step(0.45, ...).</summary>
    internal const float HardFrom = 0.45f;

    /// <summary>
    /// One bed: its bottom and top (world heights), whether it is hard, the formation and index it is drawn from, and its
    /// soft slope's draw (0 to 1) and its wander's noise seed, which the canyon profile reads.
    /// </summary>
    internal readonly record struct Bed(double Bottom, double Top, bool Hard, int Formation, int Index, double Slope, ulong WanderSeed)
    {
        internal double Thickness => Top - Bottom;
    }

    /// <summary>The formations laid ahead of time, from this one up (about -6 km to 18 km); heights beyond are laid on asking.</summary>
    private const int FirstTabled = -64, Tabled = 256;

    /// <summary>A bed's wander seed: this salt with its formation and index.</summary>
    private const ulong WanderSalt = 0x11288_5EEDUL;

    private static readonly Bed[][] Table = [.. Enumerable.Range(FirstTabled, Tabled).Select(Lay)];

    /// <summary>The shaders' hash (bedded-rock.wgsl hash3), 0 to 1.</summary>
    internal static float Hash(int x, int y, int z)
    {
        uint h = unchecked(((uint)x * 374761393u) + ((uint)y * 668265263u) + ((uint)z * 2246822519u));
        h = unchecked((h ^ (h >> 13)) * 1274126177u);
        h ^= h >> 16;
        return (h & 0xffffu) / 65535f;
    }

    /// <summary>A bed's raw thickness before its formation is scaled to its height: thin beds common, thick ones rare.</summary>
    private static double Raw(int formation, int bed)
    {
        float h = Hash(formation, bed, Salt);
        return 0.25 + (1.75 * h * h);
    }

    /// <summary>Every tabled bed from the bottom up, and the first tabled height and the last.</summary>
    internal static Bed[] TabledBeds { get; } = [.. Table.SelectMany(beds => beds)];
    internal static double TabledLow => FirstTabled * FormationMetres;
    internal static double TabledHigh => (FirstTabled + Tabled) * FormationMetres;

    /// <summary>The tabled bed holding a height (its bottom at or below, its top above), or -1 off the table.</summary>
    internal static int TabledAt(double y)
    {
        if (!(y >= TabledLow && y < TabledHigh)) return -1;
        int formation = FormationAt(y) - FirstTabled, index = formation * BedsPerFormation;
        Bed[] beds = Table[formation];
        for (int i = 0; i < BedsPerFormation; i++)
            if (y < beds[i].Top || i == BedsPerFormation - 1) return index + i;
        return index + BedsPerFormation - 1;
    }

    /// <summary>A formation's beds, from the bottom up.</summary>
    internal static Bed[] Formation(int formation) =>
        formation >= FirstTabled && formation < FirstTabled + Tabled ? Table[formation - FirstTabled] : Lay(formation);

    /// <summary>The formation holding a height.</summary>
    internal static int FormationAt(double y) => (int)Math.Floor(y / FormationMetres);

    private static Bed[] Lay(int formation)
    {
        double total = 0;
        for (int i = 0; i < BedsPerFormation; i++) total += Raw(formation, i);
        Bed[] beds = new Bed[BedsPerFormation];
        double bottom = formation * FormationMetres;
        for (int i = 0; i < BedsPerFormation; i++)
        {
            double top = i == BedsPerFormation - 1 ? (formation + 1) * FormationMetres : bottom + (FormationMetres * Raw(formation, i) / total);
            beds[i] = new Bed(bottom, top, Hash(formation, i, Salt + 1) >= HardFrom, formation, i, Hash(formation, i, Salt + 3),
                unchecked(WanderSalt + ((ulong)(uint)formation * 31UL) + (ulong)i));
            bottom = top;
        }

        return beds;
    }
}
