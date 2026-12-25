namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What carries a canyon bridge from rim to rim (#11251).</summary>
internal enum CanyonBridgeKind : byte
{
    /// <summary>A timber strut bridge: a level deck with lattice rails, carried out from each rim on raking struts footed in the walls.</summary>
    Timber = 0,

    /// <summary>A rope-and-plank suspension footbridge between posts on the rims.</summary>
    Rope = 1,

    /// <summary>A Primary bridge on piers that did not survive whole: standing sections, its gaps crossed by recent rope and timber.</summary>
    Primary = 2,
}

/// <summary>One stretch of a canyon bridge's deck, along the span from the near rim (#11251).</summary>
internal enum CanyonPieceKind : byte
{
    /// <summary>Standing Primary deck: a whole bay from pier to pier (or rim), or the broken stub of a fallen one.</summary>
    PrimaryDeck = 0,

    /// <summary>A sagging rope-and-plank span between two supports.</summary>
    Rope = 1,

    /// <summary>A timber span: a strut bridge from rim to rim, or log stringers laid across a short fallen bay.</summary>
    Timber = 2,

    /// <summary>Recent planks on joists over a hole in a standing Primary deck.</summary>
    Planks = 3,

    /// <summary>A timber truss slung across a long fallen bay of a towered Primary bridge, from stub to stub.</summary>
    Truss = 4,
}

/// <summary>
/// A Primary tower standing clear of a bridge's deck beside one of its piers (#11251): <see cref="Along"/> the span, on the
/// <see cref="Side"/> (-1 left, +1 right of the deck), rising <see cref="Rise"/> metres above the deck to a flared crown.
/// </summary>
internal readonly record struct CanyonTower(double Along, int Side, double Rise);

/// <summary>
/// One stretch of deck from <see cref="From"/> to <see cref="To"/> metres along the span. A Primary stretch broken off at an end
/// (a stub of a fallen bay, or the edge of a hole) says so, so its broken end is drawn snapped, with its ribs showing.
/// </summary>
internal readonly record struct CanyonPiece(CanyonPieceKind Kind, double From, double To, bool BrokenAtFrom = false, bool BrokenAtTo = false)
{
    internal double Length => To - From;
}

/// <summary>
/// The kit and patchwork of one canyon bridge (#11251): what carries it, its deck stretches end to end over [0, span], and for a
/// Primary bridge where its piers stand, which of its bays fell and which towers stand beside it.
/// </summary>
internal sealed record CanyonBridgePlan(
    CanyonBridgeKind Kind,
    double SpanMetres,
    CanyonPiece[] Pieces,
    double[] Piers,
    bool[] FallenBays,
    CanyonTower[] Towers,
    ulong Hash)
{
    internal int Bays => FallenBays.Length;
}

/// <summary>
/// Which kit carries a canyon bridge, and for a Primary bridge which sections still stand (#11251), as a pure function of the
/// crossing (its cell and its two abutments), so every query, export and census draws the same bridge.
///
/// Settled design (wiki World and setting, "Crossing and settling canyons"): rim bridges come in rope and plank, timber and
/// Primary-made combinations; the largest spans are crossed only on Primary work; none of those survived whole, each a patchwork
/// of standing Primary sections with recent rope and timber over the gaps; nothing spans more than
/// <see cref="CrossingDistribution.CanyonMaximumSpanMetres"/>.
///
/// Tiers by span:
/// <list type="bullet">
/// <item>up to <see cref="TimberMaximumSpanMetres"/>: a timber strut bridge or a rope bridge;</item>
/// <item>up to <see cref="PrimaryAssistedOverMetres"/>: a rope bridge, one in four from <see cref="PrimaryShortestSpanMetres"/> the remains of a Primary one;</item>
/// <item>longer: always on Primary piers.</item>
/// </list>
/// </summary>
internal static class CanyonBridgePlans
{
    /// <summary>The longest a timber strut bridge reaches from rim to rim (m): two strutted arms and the span between their tips.</summary>
    internal const double TimberMaximumSpanMetres = 50.0;

    /// <summary>
    /// Over this span (m) a crossing stands on Primary piers: no recent rope or timber alone crosses it. On seed 19 (generator 107)
    /// over 75 m would put 21 of its 34 canyon bridges on Primary piers, so over 100 m keeps Primary work to the largest spans and
    /// to a share of the rest (#11251 census).
    /// </summary>
    internal const double PrimaryAssistedOverMetres = 100.0;

    /// <summary>The shortest canyon bridge that may be the remains of a Primary one (m): three bays of at least 15 m.</summary>
    internal const double PrimaryShortestSpanMetres = 45.0;

    /// <summary>Of the spans a rope bridge could cross, the share left by a Primary bridge: this many in <see cref="PrimaryShareScale"/>.</summary>
    private const ulong PrimaryShareOfRopeSpans = 1;
    private const ulong PrimaryShareScale = 4;

    /// <summary>Of the spans a timber strut bridge could cross, the share that is one: this many in <see cref="TimberShareScale"/>.</summary>
    private const ulong TimberShareOfShortSpans = 3;
    private const ulong TimberShareScale = 5;

    /// <summary>A Primary bridge's bays are about this long (m) between piers, and there are at least <see cref="PrimaryLeastBays"/>.</summary>
    internal const double PrimaryBayMetres = 32.0;
    internal const int PrimaryLeastBays = 3;

    /// <summary>A fallen bay leaves a stub on each pier (or rim abutment) between these shares of the bay.</summary>
    internal const double StubLeastShare = 0.10, StubMostShare = 0.30;

    /// <summary>A fallen bay's gap up to this long (m) is crossed by logs laid from stub to stub; longer, by a rope span or a truss.</summary>
    internal const double TimberPatchMaximumMetres = 14.0;

    /// <summary>
    /// One Primary bridge in this many is towered: one or two Primary towers stand clear beside its piers, rising above the deck,
    /// and its long gaps are crossed by timber trusses rather than rope (Patch's pick, 2026-12-11: mostly the cliff-side branching
    /// piers, now and then the offset towers and truss spans).
    /// </summary>
    internal const ulong PrimaryTowersOneIn = 3;

    /// <summary>A tower rises this far above the deck at least, plus up to <see cref="TowerRiseExtraMetres"/>.</summary>
    internal const double TowerRiseLeastMetres = 8.0, TowerRiseExtraMetres = 14.0;

    /// <summary>One standing bay in this many has a hole in its deck, planked over.</summary>
    private const ulong HoledBayOneIn = 3;

    /// <summary>A hole in a standing deck is this long (m) at least, plus up to <see cref="HoleExtraMetres"/>, and keeps this far from the bay's ends.</summary>
    internal const double HoleLeastMetres = 2.5, HoleExtraMetres = 2.0, HoleEndClearShare = 0.25;

    private const ulong ChanceScale = 1 << 16;

    /// <summary>The plan for a canyon bridge (<see cref="CrossingStyle.CanyonBridge"/>) at <paramref name="site"/>.</summary>
    internal static CanyonBridgePlan For(in CrossingSite site)
    {
        ulong hash = Hash(site);
        double span = site.SpanMetres;
        CanyonBridgeKind kind = KindFor(span, hash);
        return kind switch
        {
            CanyonBridgeKind.Timber => new(kind, span, [new(CanyonPieceKind.Timber, 0, span)], [], [], [], hash),
            CanyonBridgeKind.Rope => new(kind, span, [new(CanyonPieceKind.Rope, 0, span)], [], [], [], hash),
            _ => Primary(span, hash),
        };
    }

    /// <summary>The kit a span is crossed with, by its tier and, where tiers overlap, the crossing's own draw.</summary>
    internal static CanyonBridgeKind KindFor(double span, ulong hash)
    {
        if (span > PrimaryAssistedOverMetres) return CanyonBridgeKind.Primary;
        ulong draw = Draw(hash, 1) % ChanceScale;
        if (span <= TimberMaximumSpanMetres)
            return draw < ChanceScale * TimberShareOfShortSpans / TimberShareScale ? CanyonBridgeKind.Timber : CanyonBridgeKind.Rope;
        return span >= PrimaryShortestSpanMetres && draw < ChanceScale * PrimaryShareOfRopeSpans / PrimaryShareScale
            ? CanyonBridgeKind.Primary
            : CanyonBridgeKind.Rope;
    }

    /// <summary>
    /// The patchwork rule: the span splits into equal bays between Primary piers; at least one bay fell and at least one stands,
    /// the rest by the crossing's draw. A fallen bay leaves a broken stub on each side, and its gap is crossed by logs when short
    /// and, when long, by a rope span (or on a towered bridge a timber truss). A standing bay may have a hole planked over.
    /// </summary>
    private static CanyonBridgePlan Primary(double span, ulong hash)
    {
        int bays = Math.Max(PrimaryLeastBays, (int)Math.Ceiling(span / PrimaryBayMetres));
        double bay = span / bays;
        double[] piers = new double[bays - 1];
        for (int i = 0; i < piers.Length; i++) piers[i] = bay * (i + 1);

        // Which bays fell: a count from 1 to bays - 1, then that many bays in the crossing's own order.
        int fallenCount = 1 + (int)(Draw(hash, 2) % (ulong)(bays - 1));
        int[] order = [.. Enumerable.Range(0, bays).OrderBy(i => Draw(hash, 100 + (ulong)i))];
        bool[] fallen = new bool[bays];
        for (int i = 0; i < fallenCount; i++) fallen[order[i]] = true;

        // A towered bridge: one or two towers beside distinct piers, each on its own side and height.
        CanyonTower[] towers = [];
        if (Draw(hash, 3) % PrimaryTowersOneIn == 0)
        {
            int count = Math.Min(piers.Length, 1 + (int)(Draw(hash, 4) % 2));
            towers = [.. Enumerable.Range(0, piers.Length).OrderBy(i => Draw(hash, 700 + (ulong)i)).Take(count).Order()
                .Select(i => new CanyonTower(piers[i], Draw(hash, 800 + (ulong)i) % 2 == 0 ? -1 : 1,
                    TowerRiseLeastMetres + (TowerRiseExtraMetres * Share(Draw(hash, 900 + (ulong)i), 0, 1))))];
        }

        CanyonPieceKind longPatch = towers.Length > 0 ? CanyonPieceKind.Truss : CanyonPieceKind.Rope;
        List<CanyonPiece> pieces = [];
        for (int i = 0; i < bays; i++)
        {
            double from = bay * i, to = bay * (i + 1);
            if (fallen[i])
            {
                double nearStub = bay * Share(Draw(hash, 200 + (ulong)i), StubLeastShare, StubMostShare);
                double farStub = bay * Share(Draw(hash, 300 + (ulong)i), StubLeastShare, StubMostShare);
                double gap = bay - nearStub - farStub;
                pieces.Add(new(CanyonPieceKind.PrimaryDeck, from, from + nearStub, BrokenAtTo: true));
                pieces.Add(new(gap <= TimberPatchMaximumMetres ? CanyonPieceKind.Timber : longPatch, from + nearStub, to - farStub));
                pieces.Add(new(CanyonPieceKind.PrimaryDeck, to - farStub, to, BrokenAtFrom: true));
            }
            else if (Draw(hash, 400 + (ulong)i) % HoledBayOneIn == 0)
            {
                double length = HoleLeastMetres + (HoleExtraMetres * Share(Draw(hash, 500 + (ulong)i), 0, 1));
                double room = bay * (1 - (2 * HoleEndClearShare)) - length;
                double start = from + (bay * HoleEndClearShare) + (Math.Max(0, room) * Share(Draw(hash, 600 + (ulong)i), 0, 1));
                pieces.Add(new(CanyonPieceKind.PrimaryDeck, from, start, BrokenAtTo: true));
                pieces.Add(new(CanyonPieceKind.Planks, start, start + length));
                pieces.Add(new(CanyonPieceKind.PrimaryDeck, start + length, to, BrokenAtFrom: true));
            }
            else
            {
                pieces.Add(new(CanyonPieceKind.PrimaryDeck, from, to));
            }
        }

        return new CanyonBridgePlan(CanyonBridgeKind.Primary, span, [.. pieces], piers, fallen, towers, hash);
    }

    /// <summary>A crossing's own hash: its cell and both abutments, so the plan never depends on query order or another crossing.</summary>
    internal static ulong Hash(in CrossingSite site)
    {
        ulong hash = 0x9E37_79B9_7F4A_7C15UL;
        foreach (long value in (ReadOnlySpan<long>)[site.CellX, site.CellZ, site.FromX, site.FromZ, site.ToX, site.ToZ])
            hash = Mix(hash ^ (ulong)value);
        return hash;
    }

    /// <summary>The crossing's draw for one purpose.</summary>
    internal static ulong Draw(ulong hash, ulong purpose) => Mix(hash + (purpose * 0xD1B5_4A32_D192_ED03UL));

    /// <summary>A draw mapped into [least, most].</summary>
    internal static double Share(ulong draw, double least, double most) => least + ((most - least) * ((draw >> 11) * (1.0 / (1UL << 53))));

    /// <summary>A 64-bit finaliser (splitmix's).</summary>
    private static ulong Mix(ulong value)
    {
        value ^= value >> 33;
        value *= 0xFF51_AFD7_ED55_8CCDUL;
        value ^= value >> 33;
        value *= 0xC4CE_B9FE_1A85_EC53UL;
        return value ^ (value >> 33);
    }
}
