using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// How far below a canyon bridge's deck the ground lies at a point in its local frame: local x (across) and z (along) in, local y
/// of the ground's top out (negative below the deck), or NaN where it is not known.
/// </summary>
internal delegate float CanyonGroundBelow(float localX, float localZ);

/// <summary>
/// The canyon bridge kit (#11251) as oriented boxes in a bridge's local frame (see <see cref="CrossingBox"/>): rope-and-plank
/// suspension spans between tall gateway posts, with hand ropes, hangers and a sagging plank deck; timber strut bridges, a level
/// deck with lattice rails carried out from each rim on raking struts; Primary piers with flared capitals and branching shell
/// struts, deck sections with fitted inserts, broken ends with their ribs showing and fallen blocks below; now and then Primary
/// towers standing clear beside the deck; Primary fragments scattered on the rims around a Primary bridge, the site its builders
/// found; and the recent patches (rope spans, laid logs, slung trusses, planks over holes) across a Primary bridge's gaps.
/// Each stretch of <see cref="CanyonBridgePlan.Pieces"/> is drawn by one builder, so pieces stay reusable (a rim town's way down
/// can lay the same rope span or log stringers). Looks follow Patch's concept picks (2026-12-11): rope A, timber D, Primary F
/// with some G/H.
/// </summary>
internal static class CanyonBridgeKit
{
    // --- deck widths (m) ---
    internal const float RopeDeckWidth = 1.5f;
    internal const float TimberDeckWidth = 2.4f;
    internal const float PrimaryDeckWidth = 4.4f;
    /// <summary>A patch over a Primary gap or hole is as wide as the kit it is made of; a laid-log patch is narrower than a strut bridge.</summary>
    internal const float LogPatchWidth = 1.8f;

    // --- rope and plank ---
    /// <summary>A rope span sags this share of its length at mid-span (1/18: a firm footbridge, its end slopes ~13 degrees).</summary>
    internal const float RopeSagShare = 1f / 18f;
    internal const float PlankPitch = 0.34f, PlankLength = 0.24f, PlankThickness = 0.06f;
    /// <summary>One plank in this many is missing (never two together, never in the first or last few).</summary>
    internal const int MissingPlankOneIn = 11, SoundPlanksAtEnds = 4;
    internal const float RopeThickness = 0.07f;
    internal const float RopeSegmentMetres = 2.0f;
    internal const float HandRopeAtPost = 1.55f, HandRopeAtMid = 1.0f;
    internal const float HangerSpacing = 1.4f, HangerThickness = 0.035f;
    /// <summary>A rope span's posts are tall poles (concept A), lashed to a crossbar at the top and braced back by a raking pole.</summary>
    internal const float RopePostSide = 0.24f, RopePostBelow = 0.6f, RopePostAbove = 3.1f;
    internal const float CrossbarSide = 0.2f, BraceFrom = 2.3f, BraceRun = 2.4f, BraceSide = 0.16f;
    internal const float BackstayRun = 3.2f, AnchorSide = 0.32f;

    // --- timber strut bridge, laid logs and slung trusses ---
    /// <summary>A strut bridge's struts reach this share of the span from each rim, at most <see cref="StrutMostReach"/> m (concept D).</summary>
    internal const float StrutReachShare = 0.3f, StrutMostReach = 15f;
    /// <summary>A raking strut drops this far below the deck per metre it reaches out, to its foot in the wall.</summary>
    internal const float StrutRake = 1.05f, StrutSide = 0.32f, StrutFootInWall = 0.4f;
    /// <summary>A strut's foot is sought along the wall in steps this long, up to this far back into the bank behind the rim.</summary>
    internal const float WallSearchStep = 0.5f, WallSearchIntoBank = 8f;
    internal const float StringerDepth = 0.55f, StringerSide = 0.32f, StringerBearing = 1.5f;
    internal const float TimberPlankThickness = 0.12f;
    internal const float LogDiameter = 0.42f, LogBearing = 1.2f;
    internal const float RailPostSpacing = 2.4f, RailPostSide = 0.14f, RailHeight = 0.95f, RailSide = 0.12f, LatticeSide = 0.08f;
    /// <summary>A slung truss's depth under its deck and its panel length (concept H).</summary>
    internal const float TrussDepth = 1.8f, TrussPanel = 2.4f, TrussMember = 0.2f, TrussBearing = 1.0f;

    // --- Primary ---
    internal const float PrimaryDeckThickness = 0.9f;
    internal const float CurbHeight = 0.35f, CurbWidth = 0.35f;
    internal const float InsertSpacing = 3.2f, InsertLength = 1.0f, InsertHeight = 0.42f, InsertDepth = 0.05f;
    /// <summary>One recess in this many still holds its fitted insert; the rest are empty (and not drawn).</summary>
    internal const int InsertKeptOneIn = 3;
    internal const float PierHalfX = 1.25f, PierHalfZ = 1.0f, PierFootHeight = 3f;
    /// <summary>A tall pier is thicker at its foot: its half-width grows by this share of its height, tapering to <see cref="PierHalfX"/> under the capital.</summary>
    internal const float PierGirthPerHeight = 0.022f;
    /// <summary>A pier's shaft is drawn in this many courses, each narrower than the one below.</summary>
    internal const int PierCourses = 4;
    internal const float PierFootFlare = 1.3f;
    internal static readonly (float HalfX, float HalfZ, float Height)[] Capital = [(1.5f, 1.35f, 1.6f), (1.85f, 1.9f, 1.4f), (2.2f, 2.7f, 1.2f)];
    /// <summary>The shell struts sweep from the capital to this share of the bay on each side of a pier.</summary>
    internal const float ShellReachShare = 0.32f, ShellThickness = 0.7f;
    /// <summary>A pier stands this deep below the deck where the ground below is not known (m).</summary>
    internal const float PrimaryDefaultDepth = 40f;
    internal const float RibReachLeast = 0.8f, RibReachExtra = 1.6f, RibDroop = 0.18f;
    internal const float JaggedStepShare = 0.16f;
    internal const int FallenBlocksPerBay = 3;
    internal const float FallenBlockLeast = 1.0f, FallenBlockExtra = 1.6f, FallenScatter = 4f;
    /// <summary>A pier's lower branches leave the shaft this far below the capital at most, reaching this share of the bay (concept F).</summary>
    internal const float BranchDropMost = 9f, BranchDropShare = 0.3f, BranchReachShare = 0.17f, BranchThickness = 0.55f;

    // --- Primary towers (concepts G/H) ---
    internal const float TowerHalf = 1.7f, TowerGirthPerHeight = 0.012f, TowerCollarHeight = 0.6f, TowerCollarFlare = 0.35f;
    /// <summary>A tower stands this far clear of the deck's edge, beyond the pier's capital.</summary>
    internal const float TowerClearance = 1.2f;
    /// <summary>A tower's chalice crown in courses, each flaring this far (m) beyond the shaft's top, bottom course first.</summary>
    internal static readonly (float Flare, float Height)[] TowerCrown = [(0.6f, 1.6f), (1.5f, 1.4f), (2.6f, 1.2f)];
    /// <summary>The widest a crown reaches from a tower's centre line, on the slenderest shaft.</summary>
    internal static float CrownHalf => TowerHalf + TowerCrown[^1].Flare;
    internal const float CrownWall = 0.35f;

    // --- the Primary site on the rims ---
    /// <summary>Each rim of a Primary bridge has at least this many Primary fragments, plus up to <see cref="SiteFragmentsExtra"/>.</summary>
    internal const int SiteFragmentsLeast = 3, SiteFragmentsExtra = 3;
    /// <summary>The fragment kinds drawn from (0 stump, 1 drums, 2 platform, 3 crown), repeated by how common each is.</summary>
    private static readonly int[] SiteFragmentKinds = [0, 0, 1, 1, 2, 3];
    /// <summary>A fallen crown sits upright, buried this deep in the rim.</summary>
    internal const float CrownBuried = 1.2f;
    /// <summary>Fragments lie beyond the ramp's toe, up to this far along (m), and keep this clear of the walking line.</summary>
    internal const float SiteReach = 30f, SiteToeGap = 2f, SiteLineClear = 3f, SiteSpread = 16f, SiteSink = 0.5f;
    /// <summary>
    /// A fragment is left out where the ground there is this far below the ramp's toe: down in a canyon. A rim's raised lip often
    /// falls away 5-15 m behind the toe, and fragments lie on that slope.
    /// </summary>
    internal const float SiteDropLimit = 20f;

    internal static float DeckWidth(CanyonBridgeKind kind) => kind switch
    {
        CanyonBridgeKind.Timber => TimberDeckWidth,
        CanyonBridgeKind.Rope => RopeDeckWidth,
        _ => PrimaryDeckWidth,
    };

    /// <summary>
    /// Adds a canyon bridge's span (everything between its abutments) to <paramref name="boxes"/>. <paramref name="nearRamp"/> and
    /// <paramref name="farRamp"/> are each approach ramp's run and drop (local y at its toe), where a rope bridge's backstays come down.
    /// </summary>
    internal static void Add(CanyonBridgePlan plan, CanyonGroundBelow? ground, (float Run, float Y) nearRamp, (float Run, float Y) farRamp, List<CrossingBox> boxes)
    {
        float halfSpan = (float)(plan.SpanMetres * 0.5);
        float Z(double along) => (float)along - halfSpan;
        float Below(float x, float z)
        {
            float y = ground?.Invoke(x, z) ?? float.NaN;
            return float.IsFinite(y) ? Math.Min(y, -PrimaryDeckThickness - PierFootHeight) : -PrimaryDefaultDepth;
        }

        int index = 0;
        foreach (CanyonPiece piece in plan.Pieces)
        {
            ulong draw = CanyonBridgePlans.Draw(plan.Hash, 1000 + (ulong)index++);
            float from = Z(piece.From), to = Z(piece.To);
            switch (piece.Kind)
            {
                case CanyonPieceKind.Rope:
                    bool rimNear = piece.From <= 0, rimFar = piece.To >= plan.SpanMetres;
                    AddRopeSpan(from, to, draw, boxes,
                        rimNear ? (BackstayRun, StayDrop(nearRamp)) : (BackstayRun * 0.6f, 0f),
                        rimFar ? (BackstayRun, StayDrop(farRamp)) : (BackstayRun * 0.6f, 0f));
                    break;
                case CanyonPieceKind.Timber when plan.Kind == CanyonBridgeKind.Timber:
                    AddStrutBridge(from, to, ground, boxes);
                    break;
                case CanyonPieceKind.Truss:
                    AddTrussSpan(from, to, boxes);
                    break;
                case CanyonPieceKind.Timber:
                    AddLaidLogs(from, to, boxes);
                    break;
                case CanyonPieceKind.Planks:
                    AddPlankPatch(from, to, boxes);
                    break;
                default:
                    AddPrimaryDeck(piece, from, to, draw, boxes);
                    break;
            }
        }

        if (plan.Kind != CanyonBridgeKind.Primary) return;
        double bay = plan.SpanMetres / plan.Bays;
        for (int i = 0; i < plan.Piers.Length; i++)
        {
            float z = Z(plan.Piers[i]);
            AddPier(z, Below(0, z), (float)bay, plan.FallenBays[i], plan.FallenBays[i + 1], boxes);
        }

        foreach (CanyonTower tower in plan.Towers)
        {
            float z = Z(tower.Along);
            float x = tower.Side * ((PrimaryDeckWidth * 0.5f) + (Capital[^1].HalfX - (PrimaryDeckWidth * 0.5f)) + TowerClearance + CrownHalf);
            AddTower(x, z, Below(x, z), (float)tower.Rise, boxes);
        }

        for (int i = 0; i < plan.Bays; i++)
        {
            if (!plan.FallenBays[i]) continue;
            for (int b = 0; b < FallenBlocksPerBay; b++)
            {
                ulong draw = CanyonBridgePlans.Draw(plan.Hash, 2000 + (ulong)((i * FallenBlocksPerBay) + b));
                float z = Z((bay * i) + (bay * CanyonBridgePlans.Share(draw, 0.2, 0.8)));
                float x = (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 1), -FallenScatter, FallenScatter);
                float size = FallenBlockLeast + (FallenBlockExtra * (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 2), 0, 1));
                float tilt = (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 3), -0.5, 0.5);
                float floor = Below(x, z);
                boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floor + (size * 0.35f), z),
                    new Vector3(size * 0.9f, size * 0.5f, size * 0.6f), tilt));
            }
        }

        AddPrimarySite(plan.Hash, ground, -halfSpan - nearRamp.Run, nearRamp.Y, -1, boxes);
        AddPrimarySite(plan.Hash, ground, halfSpan + farRamp.Run, farRamp.Y, 1, boxes);
    }

    /// <summary>
    /// The Primary site around a Primary bridge (Patch, 2026-12-11: "a prime site people took advantage of"): beyond one approach
    /// ramp's toe (local z <paramref name="toeZ"/>, ground y <paramref name="toeY"/>, the rim running away in direction
    /// <paramref name="outward"/>), a few Primary fragments on the rim clear of the walking line: broken column stumps, fallen
    /// drums, layered platform slabs with an insert in their edge, and a tower crown lying where it fell.
    /// </summary>
    internal static void AddPrimarySite(ulong hash, CanyonGroundBelow? ground, float toeZ, float toeY, int outward, List<CrossingBox> boxes)
    {
        ulong rim = CanyonBridgePlans.Draw(hash, outward < 0 ? 3000UL : 4000UL);
        int count = SiteFragmentsLeast + (int)(rim % (SiteFragmentsExtra + 1));
        for (int f = 0; f < count; f++)
        {
            ulong draw = CanyonBridgePlans.Draw(rim, 10 + (ulong)f);
            float Share(ulong purpose, double least, double most) => (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, purpose), least, most);
            // Stumps and drums most often, a platform now and then, a fallen crown rarely.
            int kind = SiteFragmentKinds[(int)(draw % (ulong)SiteFragmentKinds.Length)];
            float halfX = kind switch { 0 => Share(12, 1.4, 2.4), 1 => Share(13, 1.0, 1.5), 2 => Share(1, 2.5, 5.0), _ => CrownHalf };
            float halfZ = kind switch { 0 => halfX, 1 => Share(2, 2.0, 4.0), 2 => Share(3, 2.2, 4.0), _ => CrownHalf };
            float side = CanyonBridgePlans.Draw(draw, 4) % 2 == 0 ? -1f : 1f;
            float x = side * (SiteLineClear + halfX + Share(5, 0, SiteSpread));
            float z = toeZ + (outward * (SiteToeGap + halfZ + Share(6, 0, SiteReach)));
            float floor = ground?.Invoke(x, z) ?? float.NaN;
            if (!float.IsFinite(floor)) floor = toeY;
            if (floor < toeY - SiteDropLimit) continue;
            floor -= SiteSink;
            switch (kind)
            {
                case 0:
                    // A broken column stump in narrowing courses, its top course knocked askew.
                    float height = Share(7, 3.0, 10.0);
                    float y = floor;
                    for (int c = 0; c < 3; c++)
                    {
                        float h = height / 3f, half = halfX * (1f - (c * 0.12f));
                        boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, y + (h * 0.5f), z), new Vector3(half, (h * 0.5f) + 0.03f, half * 0.85f),
                            c == 2 ? Share(8, -0.25, 0.25) : 0f));
                        y += h;
                    }

                    break;
                case 1:
                    // Fallen drums of a column, lying along the rim, one tipped against the other.
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floor + halfX, z), new Vector3(halfX, halfX, halfZ), Share(9, -0.12, 0.12)));
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floor + (halfX * 1.2f), z + (outward * (halfZ + 1.3f))),
                        new Vector3(halfX * 0.9f, halfX * 0.9f, 1.0f), Share(10, 0.3, 0.6)));
                    break;
                case 2:
                    // Layered platform slabs, the upper one set back, an insert still seated in the lower one's edge.
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floor + 0.45f, z), new Vector3(halfX, 0.45f, halfZ)));
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x + (side * 0.6f), floor + 1.2f, z), new Vector3(halfX * 0.7f, 0.3f, halfZ * 0.75f)));
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryInsert, new Vector3(x - (side * (halfX + (InsertDepth * 0.5f))), floor + 0.5f, z),
                        new Vector3(InsertDepth * 0.5f, InsertHeight * 0.5f, InsertLength * 0.5f), Collidable: false));
                    break;
                default:
                    // A tower's crown where it fell, upright and half buried in the rim.
                    AddCrown(x, floor - CrownBuried, z, TowerHalf, boxes);
                    break;
            }
        }
    }

    /// <summary>A backstay's anchor along an approach ramp: its local y where the stay comes down, so it meets the ramp's ground.</summary>
    private static float StayDrop((float Run, float Y) ramp) => ramp.Run <= 0 ? 0f : ramp.Y * Math.Min(1f, BackstayRun / ramp.Run);

    /// <summary>
    /// A rope-and-plank suspension span from <paramref name="from"/> to <paramref name="to"/> (local z, deck level at both ends):
    /// planks on a sagging curve with now and then one missing, two deck ropes under the plank ends, posts at each end, hand ropes
    /// from post top to post top, hangers between them, and backstays (run back from the span, drop) to anchor stakes.
    /// </summary>
    internal static void AddRopeSpan(float from, float to, ulong draw, List<CrossingBox> boxes, (float Run, float Drop) nearStay, (float Run, float Drop) farStay)
    {
        float length = to - from;
        float sag = length * RopeSagShare;
        float half = RopeDeckWidth * 0.5f;
        float DeckY(float u) => -4f * sag * u * (1 - u);
        float HandY(float u) => HandRopeAtPost - (4f * (sag + HandRopeAtPost - HandRopeAtMid) * u * (1 - u));

        // The first and last planks lie on the supports themselves, so the deck meets them without a gap.
        int planks = Math.Max(2, (int)MathF.Floor(length / PlankPitch) + 1);
        bool lastMissing = false;
        for (int i = 0; i < planks; i++)
        {
            bool missing = !lastMissing && i >= SoundPlanksAtEnds && i < planks - SoundPlanksAtEnds
                && CanyonBridgePlans.Draw(draw, 10 + (ulong)i) % MissingPlankOneIn == 0;
            lastMissing = missing;
            if (missing) continue;
            float u = (float)i / (planks - 1);
            float slope = -4f * sag * (1 - (2 * u)) / length;
            boxes.Add(new CrossingBox(CrossingMaterial.Planks, new Vector3(0, DeckY(u) - (PlankThickness * 0.5f), from + (u * length)),
                new Vector3(half, PlankThickness * 0.5f, PlankLength * 0.5f), -MathF.Atan(slope)));
        }

        int segments = Math.Max(4, (int)MathF.Ceiling(length / RopeSegmentMetres));
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            AddCurve(boxes, side * (half - 0.1f), from, length, segments, u => DeckY(u) - PlankThickness - (RopeThickness * 0.5f));
            AddCurve(boxes, side * (half + 0.04f), from, length, segments, HandY);
            int hangers = Math.Max(1, (int)MathF.Floor(length / HangerSpacing));
            for (int h = 1; h < hangers; h++)
            {
                float u = (float)h / hangers;
                float bottom = DeckY(u) - PlankThickness, top = HandY(u);
                boxes.Add(new CrossingBox(CrossingMaterial.Rope, new Vector3(side * (half + 0.02f), (bottom + top) * 0.5f, from + (u * length)),
                    new Vector3(HangerThickness, (top - bottom) * 0.5f, HangerThickness)));
            }

            AddRopePost(boxes, side * (half + 0.16f), from, -1, nearStay);
            AddRopePost(boxes, side * (half + 0.16f), to, 1, farStay);
        }

        // A crossbar lashed across each pair of posts, well overhead: the span's gateway.
        foreach (float z in (ReadOnlySpan<float>)[from, to])
        {
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(0, RopePostAbove - (CrossbarSide * 0.5f), z),
                new Vector3(half + 0.16f + (RopePostSide * 0.5f) + 0.15f, CrossbarSide * 0.5f, CrossbarSide * 0.5f), Collidable: false));
        }
    }

    /// <summary>
    /// A tall post at a rope span's end (concept A), its backstay running away from the span (<paramref name="outward"/>) down to a
    /// stake and a raking pole bracing it the same way.
    /// </summary>
    private static void AddRopePost(List<CrossingBox> boxes, float x, float z, int outward, (float Run, float Drop) stay)
    {
        float height = RopePostBelow + RopePostAbove;
        boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, (RopePostAbove - RopePostBelow) * 0.5f, z),
            new Vector3(RopePostSide * 0.5f, height * 0.5f, RopePostSide * 0.5f)));
        Vector3 top = new(x, RopePostAbove - 0.3f, z);
        Vector3 foot = new(x, stay.Drop, z + (outward * stay.Run));
        AddMember(boxes, CrossingMaterial.Rope, top, foot, RopeThickness * 0.5f);
        boxes.Add(new CrossingBox(CrossingMaterial.Timber, foot + new Vector3(0, 0.1f, 0), new Vector3(AnchorSide * 0.5f, 0.35f, AnchorSide * 0.5f)));
        float braceX = x + (MathF.Sign(x) * (RopePostSide + BraceSide) * 0.5f);
        float braceFootY = stay.Run <= 0 ? 0f : stay.Drop * Math.Min(1f, BraceRun / stay.Run);
        AddMember(boxes, CrossingMaterial.Timber, new Vector3(braceX, BraceFrom, z), new Vector3(braceX, braceFootY - 0.3f, z + (outward * BraceRun)), BraceSide * 0.5f, collidable: false);
    }

    /// <summary>
    /// A timber strut bridge from <paramref name="from"/> to <paramref name="to"/> (concept D): a level plank deck on two deep
    /// stringers bearing on both rims, with lattice rails; from each rim a post stands against the wall and two raking struts climb
    /// from feet set in the wall to the stringers, tied back to the post, with a cap beam across under each strut head. Where the
    /// <paramref name="ground"/> is known, each foot is set where the wall actually stands at its depth.
    /// </summary>
    internal static void AddStrutBridge(float from, float to, CanyonGroundBelow? ground, List<CrossingBox> boxes)
    {
        float length = to - from;
        float half = TimberDeckWidth * 0.5f;
        float reach = Math.Min(length * StrutReachShare, StrutMostReach);
        float drop = reach * StrutRake;
        float under = -TimberPlankThickness - StringerDepth;
        AddPlankDeck(boxes, from, to, TimberDeckWidth);
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * (half - (StringerSide * 0.5f)), -TimberPlankThickness - (StringerDepth * 0.5f), (from + to) * 0.5f),
                new Vector3(StringerSide * 0.5f, StringerDepth * 0.5f, (length * 0.5f) + StringerBearing)));
        }

        foreach (int end in (ReadOnlySpan<int>)[-1, 1])
        {
            // At the near end (end -1) the bank is at z < from: a strut's foot is set into the wall at edge + end * StrutFootInWall.
            float edge = end < 0 ? from : to;
            float foot = WallAt(ground, edge, end, -drop, reach) + (end * StrutFootInWall);
            float head = edge - (end * reach), innerHead = edge - (end * reach * 0.5f);
            foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
            {
                float x = side * (half - (StrutSide * 0.5f));
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(x, -drop, foot), new Vector3(x, under, head), StrutSide * 0.5f, collidable: false);
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(x, -drop * 0.55f, foot), new Vector3(x, under, innerHead), StrutSide * 0.45f, collidable: false);
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, (under - drop) * 0.5f, foot - (end * 0.2f)),
                    new Vector3(StrutSide * 0.5f, (drop + under) * 0.5f, StrutSide * 0.5f), Collidable: false));
                // A tie from the post out to the long strut, halfway down.
                float tieY = (under - drop) * 0.5f;
                float tieZ = foot + ((head - foot) * ((tieY + drop) / (under + drop)));
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, tieY, (foot + tieZ) * 0.5f),
                    new Vector3(StrutSide * 0.4f, StrutSide * 0.4f, MathF.Abs(tieZ - foot) * 0.5f), Collidable: false));
            }

            foreach (float z in (ReadOnlySpan<float>)[head, innerHead])
            {
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(0, under - 0.15f, z), new Vector3(half + 0.25f, 0.15f, 0.18f), Collidable: false));
            }
        }

        AddLatticeRails(boxes, from, to, TimberDeckWidth);
    }

    /// <summary>
    /// Where the canyon wall stands at local height <paramref name="depth"/> near a rim at <paramref name="edge"/> (the bank lying
    /// toward <paramref name="end"/>): the first point, walking from <paramref name="reach"/>/2 out over the span back into the
    /// bank, whose ground is at or above that depth; the rim's edge where the ground is not known or no wall is found.
    /// </summary>
    private static float WallAt(CanyonGroundBelow? ground, float edge, int end, float depth, float reach)
    {
        if (ground is null) return edge;
        for (float offset = -reach * 0.5f; offset <= WallSearchIntoBank; offset += WallSearchStep)
        {
            float z = edge + (end * offset);
            float y = ground(0, z);
            if (float.IsFinite(y) && y >= depth) return z;
        }

        return edge;
    }

    /// <summary>
    /// A timber truss slung across a long Primary gap from stub to stub (concept H): a plank deck with lattice rails over two
    /// Warren trusses hung beneath it, their chords bearing on the stubs.
    /// </summary>
    internal static void AddTrussSpan(float from, float to, List<CrossingBox> boxes)
    {
        float length = to - from;
        float half = TimberDeckWidth * 0.5f;
        float top = -TimberPlankThickness - (TrussMember * 0.5f), bottom = -TrussDepth;
        AddPlankDeck(boxes, from - 0.3f, to + 0.3f, TimberDeckWidth);
        int panels = Math.Max(2, (int)MathF.Round(length / TrussPanel));
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            float x = side * (half - (TrussMember * 0.5f));
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, top, (from + to) * 0.5f),
                new Vector3(TrussMember * 0.5f, TrussMember * 0.5f, (length * 0.5f) + TrussBearing)));
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, bottom, (from + to) * 0.5f),
                new Vector3(TrussMember * 0.5f, TrussMember * 0.5f, length * 0.5f), Collidable: false));
            for (int p = 0; p < panels; p++)
            {
                float a = from + (length * p / panels), b = from + (length * (p + 1) / panels);
                bool up = p % 2 == 0;
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(x, up ? bottom : top, a), new Vector3(x, up ? top : bottom, b), TrussMember * 0.5f, collidable: false);
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, (top + bottom) * 0.5f, b), new Vector3(TrussMember * 0.4f, (top - bottom) * 0.5f, TrussMember * 0.4f), Collidable: false));
            }
        }

        AddLatticeRails(boxes, from, to, TimberDeckWidth);
    }

    /// <summary>Recent logs laid across a Primary gap from stub to stub, bearing on each, with a plank deck and post-and-rail sides.</summary>
    internal static void AddLaidLogs(float from, float to, List<CrossingBox> boxes)
    {
        float half = LogPatchWidth * 0.5f;
        AddPlankDeck(boxes, from - 0.2f, to + 0.2f, LogPatchWidth);
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * (half - (LogDiameter * 0.5f)), -TimberPlankThickness - (LogDiameter * 0.5f), (from + to) * 0.5f),
                new Vector3(LogDiameter * 0.5f, LogDiameter * 0.5f, ((to - from) * 0.5f) + LogBearing)));
        }

        AddRails(boxes, from, to, LogPatchWidth);
    }

    /// <summary>Planks on two joists over a hole in a standing Primary deck, flush with the stone on either side.</summary>
    internal static void AddPlankPatch(float from, float to, List<CrossingBox> boxes)
    {
        AddPlankDeck(boxes, from - 0.3f, to + 0.3f, LogPatchWidth);
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * ((LogPatchWidth * 0.5f) - 0.25f), -TimberPlankThickness - 0.15f, (from + to) * 0.5f),
                new Vector3(0.14f, 0.15f, ((to - from) * 0.5f) + 0.8f)));
        }
    }

    /// <summary>
    /// A standing Primary deck section: a thick slab with curbs along both edges and, now and then, a fitted insert still seated in its
    /// recess on the fascia. A broken end is snapped in a jagged line, with the shell's ribs reaching out past it.
    /// </summary>
    internal static void AddPrimaryDeck(CanyonPiece piece, float from, float to, ulong draw, List<CrossingBox> boxes)
    {
        float half = PrimaryDeckWidth * 0.5f;
        float strip = PrimaryDeckWidth / 3f;
        bool brokenFrom = piece.BrokenAtFrom, brokenTo = piece.BrokenAtTo;
        float length = to - from;
        // Three strips across the deck; at a broken end the outer two stop short by their own amounts, so the edge is jagged.
        for (int s = 0; s < 3; s++)
        {
            float x = -half + (strip * (s + 0.5f));
            float shortFrom = brokenFrom && s != 1 ? length * JaggedStepShare * (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 20 + (ulong)s), 0.3, 1) : 0f;
            float shortTo = brokenTo && s != 1 ? length * JaggedStepShare * (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 30 + (ulong)s), 0.3, 1) : 0f;
            float a = from + shortFrom, b = to - shortTo;
            if (b - a <= 0.2f) continue;
            boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, -PrimaryDeckThickness * 0.5f, (a + b) * 0.5f),
                new Vector3(strip * 0.5f, PrimaryDeckThickness * 0.5f, (b - a) * 0.5f)));
            if (s != 1)
            {
                float cx = (s == 0 ? -1 : 1) * (half - (CurbWidth * 0.5f));
                boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(cx, CurbHeight * 0.5f, (a + b) * 0.5f),
                    new Vector3(CurbWidth * 0.5f, CurbHeight * 0.5f, (b - a) * 0.5f)));
                int recesses = (int)MathF.Floor((b - a) / InsertSpacing);
                for (int r = 0; r < recesses; r++)
                {
                    if (CanyonBridgePlans.Draw(draw, 40 + (ulong)((s * 1000) + r)) % (ulong)InsertKeptOneIn != 0) continue;
                    float z = a + ((r + 0.5f) * ((b - a) / recesses));
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryInsert, new Vector3((s == 0 ? -1 : 1) * (half + (InsertDepth * 0.5f)), -PrimaryDeckThickness * 0.5f, z),
                        new Vector3(InsertDepth * 0.5f, InsertHeight * 0.5f, InsertLength * 0.5f), Collidable: false));
                }
            }
        }

        foreach ((bool broken, float edge, int outward) in (ReadOnlySpan<(bool, float, int)>)[(brokenFrom, from, -1), (brokenTo, to, 1)])
        {
            if (!broken) continue;
            for (int rib = 0; rib < 3; rib++)
            {
                float reach = RibReachLeast + (RibReachExtra * (float)CanyonBridgePlans.Share(CanyonBridgePlans.Draw(draw, 50 + (ulong)rib + (outward > 0 ? 10UL : 0UL)), 0, 1));
                float x = (rib - 1) * (half - 0.5f);
                Vector3 root = new(x, -PrimaryDeckThickness - 0.15f, edge - (outward * 1.5f));
                Vector3 tip = new(x, root.Y - (reach * RibDroop), edge + (outward * reach));
                // Ribs only show the break; a walker steps off the snapped deck, not onto them.
                AddMember(boxes, CrossingMaterial.PrimaryStone, root, tip, 0.17f, collidable: false);
            }
        }
    }

    /// <summary>
    /// A Primary pier at <paramref name="z"/>: a foot on the ground, a shaft, a capital flaring out in three courses under the deck,
    /// and on each side a shell strut sweeping up from the capital to the deck's underside, short and snapped where its bay fell.
    /// </summary>
    internal static void AddPier(float z, float floorY, float bay, bool nearBayFell, bool farBayFell, List<CrossingBox> boxes)
    {
        float capitalHeight = 0;
        foreach ((float _, float _, float h) in Capital) capitalHeight += h;
        float capitalBottom = -PrimaryDeckThickness - capitalHeight;
        float shaftBottom = floorY + PierFootHeight;
        float height = Math.Max(0, capitalBottom - shaftBottom);
        float girth = height * PierGirthPerHeight;
        boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(0, floorY + (PierFootHeight * 0.5f) - 0.5f, z),
            new Vector3((PierHalfX + girth) * PierFootFlare, (PierFootHeight * 0.5f) + 0.5f, (PierHalfZ + (girth * 0.8f)) * PierFootFlare)));
        // The shaft in courses, broad at the foot and narrowing toward the capital, which flares out again under the deck.
        for (int course = 0; course < PierCourses && height > 0; course++)
        {
            float bottom = shaftBottom + (height * course / PierCourses), top = shaftBottom + (height * (course + 1) / PierCourses);
            float spare = girth * (1f - ((float)course / PierCourses));
            boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(0, (bottom + top) * 0.5f, z),
                new Vector3(PierHalfX + spare, ((top - bottom) * 0.5f) + 0.05f, PierHalfZ + (spare * 0.8f))));
        }

        float y = capitalBottom;
        foreach ((float halfX, float halfZ, float course) in Capital)
        {
            boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(0, y + (course * 0.5f), z), new Vector3(halfX, course * 0.5f, halfZ)));
            y += course;
        }

        // Lower branches (concept F): from partway down the shaft, sweeping up to the deck's underside under a standing bay, so the
        // pier reads as branching with an opening between branch and capital.
        float branchDrop = Math.Min(BranchDropMost, height * BranchDropShare);
        foreach ((bool fell, int side) in (ReadOnlySpan<(bool, int)>)[(nearBayFell, -1), (farBayFell, 1)])
        {
            if (fell || branchDrop < 2f) continue;
            Vector3 root = new(0, capitalBottom - branchDrop, z + (side * PierHalfZ));
            Vector3 tip = new(0, -PrimaryDeckThickness - (BranchThickness * 0.5f), z + (side * (Capital[^1].HalfZ + (bay * BranchReachShare) + (bay * ShellReachShare * 0.5f))));
            foreach (float x in (ReadOnlySpan<float>)[-(PierHalfX * 0.7f), PierHalfX * 0.7f])
                AddMember(boxes, CrossingMaterial.PrimaryStone, root with { X = x }, tip with { X = x * 1.6f }, BranchThickness * 0.5f, collidable: false);
        }

        foreach ((bool fell, int side) in (ReadOnlySpan<(bool, int)>)[(nearBayFell, -1), (farBayFell, 1)])
        {
            float reach = bay * ShellReachShare * (fell ? 0.45f : 1f);
            Vector3 root = new(0, capitalBottom + 0.4f, z + (side * Capital[0].HalfZ));
            Vector3 tip = new(0, -PrimaryDeckThickness - (ShellThickness * 0.5f), z + (side * (Capital[^1].HalfZ + reach)));
            if (fell) tip.Y -= reach * 0.25f;
            foreach (float x in (ReadOnlySpan<float>)[-(PierHalfX * 0.8f), PierHalfX * 0.8f])
                AddMember(boxes, CrossingMaterial.PrimaryStone, root with { X = x }, tip with { X = x * 1.4f }, ShellThickness * 0.5f);
        }
    }

    /// <summary>
    /// A Primary tower standing clear beside the deck at (<paramref name="x"/>, <paramref name="z"/>) (concepts G/H): a flared foot,
    /// a shaft tapering in courses, a collar where it passes the deck's level, and above it a chalice crown
    /// <paramref name="rise"/> metres over the deck.
    /// </summary>
    internal static void AddTower(float x, float z, float floorY, float rise, List<CrossingBox> boxes)
    {
        float crownHeight = 0;
        foreach ((float _, float h) in TowerCrown) crownHeight += h;
        float shaftTop = rise - crownHeight;
        float shaftBottom = floorY + PierFootHeight;
        float height = Math.Max(0, shaftTop - shaftBottom);
        float girth = height * TowerGirthPerHeight;
        boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floorY + (PierFootHeight * 0.5f) - 0.5f, z),
            new Vector3((TowerHalf + girth) * PierFootFlare, (PierFootHeight * 0.5f) + 0.5f, (TowerHalf + girth) * PierFootFlare)));
        for (int course = 0; course < PierCourses && height > 0; course++)
        {
            float bottom = shaftBottom + (height * course / PierCourses), top = shaftBottom + (height * (course + 1) / PierCourses);
            float spare = girth * (1f - ((float)course / PierCourses));
            boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, (bottom + top) * 0.5f, z),
                new Vector3(TowerHalf + spare, ((top - bottom) * 0.5f) + 0.05f, TowerHalf + spare)));
        }

        float collarHalf = TowerHalf + (girth * 0.5f) + TowerCollarFlare;
        boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, -PrimaryDeckThickness, z), new Vector3(collarHalf, TowerCollarHeight * 0.5f, collarHalf)));
        boxes.Add(new CrossingBox(CrossingMaterial.PrimaryInsert, new Vector3(x, -PrimaryDeckThickness, z),
            new Vector3(collarHalf + InsertDepth, InsertHeight * 0.5f, InsertLength * 0.5f), Collidable: false));
        AddCrown(x, shaftTop, z, TowerHalf + (girth / PierCourses), boxes);
    }

    /// <summary>
    /// A tower's chalice crown from <paramref name="baseY"/> up on a shaft <paramref name="neck"/> half-wide: a solid lowest
    /// course, then two courses flaring wider as open walls round a hollow cup.
    /// </summary>
    private static void AddCrown(float x, float baseY, float z, float neck, List<CrossingBox> boxes)
    {
        float y = baseY;
        for (int c = 0; c < TowerCrown.Length; c++)
        {
            (float flare, float h) = TowerCrown[c];
            float half = neck + flare;
            Vector3 centre = new(x, y + (h * 0.5f), z);
            if (c == 0)
            {
                boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, centre, new Vector3(half, h * 0.5f, half)));
            }
            else
            {
                float wall = CrownWall * 0.5f;
                foreach (float s in (ReadOnlySpan<float>)[-1f, 1f])
                {
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, centre + new Vector3(s * (half - wall), 0, 0), new Vector3(wall, h * 0.5f, half)));
                    boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, centre + new Vector3(0, 0, s * (half - wall)), new Vector3(half - CrownWall, h * 0.5f, wall)));
                }
            }

            y += h;
        }
    }

    /// <summary>A level plank deck from <paramref name="from"/> to <paramref name="to"/>, its top at local y = 0.</summary>
    private static void AddPlankDeck(List<CrossingBox> boxes, float from, float to, float width) =>
        boxes.Add(new CrossingBox(CrossingMaterial.Planks, new Vector3(0, -TimberPlankThickness * 0.5f, (from + to) * 0.5f),
            new Vector3(width * 0.5f, TimberPlankThickness * 0.5f, (to - from) * 0.5f)));

    /// <summary>Post-and-rail sides along a level timber deck.</summary>
    private static void AddRails(List<CrossingBox> boxes, float from, float to, float width)
    {
        float x = (width * 0.5f) - (RailPostSide * 0.5f);
        int posts = Math.Max(1, (int)MathF.Ceiling((to - from) / RailPostSpacing));
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * x, RailHeight - (RailSide * 0.5f), (from + to) * 0.5f),
                new Vector3(RailSide * 0.5f, RailSide * 0.5f, (to - from) * 0.5f)));
            for (int p = 0; p <= posts; p++)
            {
                float z = from + ((to - from) * p / posts);
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * x, RailHeight * 0.5f, z),
                    new Vector3(RailPostSide * 0.5f, RailHeight * 0.5f, RailPostSide * 0.5f)));
            }
        }
    }

    /// <summary>Lattice rails along a level timber deck (concept D): post-and-rail sides with a crossed pair of braces in every panel.</summary>
    private static void AddLatticeRails(List<CrossingBox> boxes, float from, float to, float width)
    {
        AddRails(boxes, from, to, width);
        float x = (width * 0.5f) - (RailPostSide * 0.5f);
        int posts = Math.Max(1, (int)MathF.Ceiling((to - from) / RailPostSpacing));
        float low = 0.1f, high = RailHeight - RailSide;
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            for (int p = 0; p < posts; p++)
            {
                float a = from + ((to - from) * p / posts), b = from + ((to - from) * (p + 1) / posts);
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(side * x, low, a), new Vector3(side * x, high, b), LatticeSide * 0.5f, collidable: false);
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(side * x, high, a), new Vector3(side * x, low, b), LatticeSide * 0.5f, collidable: false);
            }
        }
    }

    /// <summary>A rope along a curve at <paramref name="x"/>: <paramref name="segments"/> straight lengths between points of <paramref name="y"/>(u).</summary>
    private static void AddCurve(List<CrossingBox> boxes, float x, float from, float length, int segments, Func<float, float> y)
    {
        for (int s = 0; s < segments; s++)
        {
            float u0 = (float)s / segments, u1 = (float)(s + 1) / segments;
            AddMember(boxes, CrossingMaterial.Rope, new Vector3(x, y(u0), from + (u0 * length)), new Vector3(x, y(u1), from + (u1 * length)), RopeThickness * 0.5f);
        }
    }

    /// <summary>
    /// A straight member (rope length, strut, rib) between two points in one x plane: a box along the chord, pitched to it. The
    /// kit's boxes turn only about x, so every member runs along the bridge, never across it.
    /// </summary>
    private static void AddMember(List<CrossingBox> boxes, CrossingMaterial material, Vector3 a, Vector3 b, float halfSide, bool collidable = true)
    {
        Vector3 d = b - a;
        float run = MathF.Sqrt((d.Z * d.Z) + (d.Y * d.Y));
        if (run < 1e-4f) return;
        // Positive pitch tips the +Z end down (CrossingBox), so a member rising toward +Z has negative pitch.
        float pitch = MathF.Atan2(-d.Y, d.Z);
        if (d.Z < 0) pitch = MathF.Atan2(d.Y, -d.Z);
        boxes.Add(new CrossingBox(material, (a + b) * 0.5f, new Vector3(halfSide, halfSide, run * 0.5f), pitch, collidable));
    }
}
