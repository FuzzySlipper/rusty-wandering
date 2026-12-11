using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// How far below a canyon bridge's deck the ground lies at a point along it: local z in, local y of the ground's top out (negative
/// below the deck), or NaN where it is not known.
/// </summary>
internal delegate float CanyonGroundBelow(float localZ);

/// <summary>
/// The canyon bridge kit (#11251) as oriented boxes in a bridge's local frame (see <see cref="CrossingBox"/>): rope-and-plank
/// suspension spans with posts, hand ropes, hangers and a sagging plank deck; timber cantilevers of stacked beams with a level
/// span between their tips; Primary piers with flared capitals and sweeping shell struts, deck sections with fitted inserts, broken
/// ends with their ribs showing and fallen blocks below; and the recent patches (rope spans, laid logs, planks over holes)
/// across a Primary bridge's gaps. Each stretch of <see cref="CanyonBridgePlan.Pieces"/> is drawn by one builder, so pieces stay
/// reusable (a rim town's way down can lay the same rope span or log stringers).
/// </summary>
internal static class CanyonBridgeKit
{
    // --- deck widths (m) ---
    internal const float RopeDeckWidth = 1.5f;
    internal const float TimberDeckWidth = 2.4f;
    internal const float PrimaryDeckWidth = 4.4f;
    /// <summary>A patch over a Primary gap or hole is as wide as the kit it is made of; a laid-log patch is narrower than a cantilever.</summary>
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
    internal const float RopePostSide = 0.2f, RopePostBelow = 0.6f, RopePostAbove = 1.7f;
    internal const float BackstayRun = 3.2f, AnchorSide = 0.32f;

    // --- timber cantilever and laid logs ---
    internal const float CantileverShare = 0.3f, CantileverMostReach = 15f;
    internal const int CantileverLayers = 4;
    internal const float BeamDepth = 0.4f, BeamSide = 0.36f, BeamTail = 4.5f;
    internal const float TimberPlankThickness = 0.12f;
    internal const float LogDiameter = 0.42f, LogBearing = 1.2f;
    internal const float WeightStoneSide = 1.0f;
    internal const float RailPostSpacing = 2.4f, RailPostSide = 0.14f, RailHeight = 0.95f, RailSide = 0.12f;
    internal const float KingPostTrussOver = 8f, TrussHeight = 1.3f, TrussMember = 0.18f;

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
        float Below(float z)
        {
            float y = ground?.Invoke(z) ?? float.NaN;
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
                    AddCantilever(from, to, boxes);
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
            AddPier(z, Below(z), (float)bay, plan.FallenBays[i], plan.FallenBays[i + 1], boxes);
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
                float floor = Below(z);
                boxes.Add(new CrossingBox(CrossingMaterial.PrimaryStone, new Vector3(x, floor + (size * 0.35f), z),
                    new Vector3(size * 0.9f, size * 0.5f, size * 0.6f), tilt));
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
    }

    /// <summary>A post at a rope span's end, its backstay running away from the span (<paramref name="outward"/>) down to a stake.</summary>
    private static void AddRopePost(List<CrossingBox> boxes, float x, float z, int outward, (float Run, float Drop) stay)
    {
        float height = RopePostBelow + RopePostAbove;
        boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, (RopePostAbove - RopePostBelow) * 0.5f, z),
            new Vector3(RopePostSide * 0.5f, height * 0.5f, RopePostSide * 0.5f)));
        Vector3 top = new(x, HandRopeAtPost, z);
        Vector3 foot = new(x, stay.Drop, z + (outward * stay.Run));
        AddMember(boxes, CrossingMaterial.Rope, top, foot, RopeThickness * 0.5f);
        boxes.Add(new CrossingBox(CrossingMaterial.Timber, foot + new Vector3(0, 0.1f, 0), new Vector3(AnchorSide * 0.5f, 0.35f, AnchorSide * 0.5f)));
    }

    /// <summary>
    /// A timber cantilever from <paramref name="from"/> to <paramref name="to"/>: from each end, <see cref="CantileverLayers"/> layers of
    /// paired beams stacked under the deck, each reaching further out than the one below and tailing back onto the rim under weight
    /// stones; a level plank deck end to end with post-and-rail sides, and a king-post truss over a long span between the tips.
    /// </summary>
    internal static void AddCantilever(float from, float to, List<CrossingBox> boxes)
    {
        float length = to - from;
        float half = TimberDeckWidth * 0.5f;
        float reach = Math.Min(length * CantileverShare, CantileverMostReach);
        AddPlankDeck(boxes, from, to, TimberDeckWidth);
        foreach (int end in (ReadOnlySpan<int>)[-1, 1])
        {
            float edge = end < 0 ? from : to;
            for (int layer = 0; layer < CantileverLayers; layer++)
            {
                float reachOut = reach * (1f - ((float)layer / CantileverLayers));
                float tip = edge - (end * reachOut), tail = edge + (end * BeamTail);
                float y = -TimberPlankThickness - ((layer + 0.5f) * BeamDepth);
                foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
                {
                    boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(side * (half - (BeamSide * 0.5f)), y, (tip + tail) * 0.5f),
                        new Vector3(BeamSide * 0.5f, BeamDepth * 0.5f, MathF.Abs(tail - tip) * 0.5f)));
                }
            }

            foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
            {
                boxes.Add(new CrossingBox(CrossingMaterial.Masonry,
                    new Vector3(side * (half + (WeightStoneSide * 0.6f)), 0f, edge + (end * (BeamTail - WeightStoneSide))),
                    new Vector3(WeightStoneSide * 0.5f, WeightStoneSide * 0.55f, WeightStoneSide * 0.5f)));
            }
        }

        float suspended = length - (2 * reach);
        float tipNear = from + reach, tipFar = to - reach;
        foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            float x = side * (half - (BeamSide * 0.5f));
            boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(x, -TimberPlankThickness - (BeamDepth * 0.5f), (tipNear + tipFar) * 0.5f),
                new Vector3(BeamSide * 0.5f, BeamDepth * 0.5f, (suspended * 0.5f) + 0.6f)));
            if (suspended > KingPostTrussOver)
            {
                float mid = (tipNear + tipFar) * 0.5f, trussX = side * (half + 0.1f);
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(trussX, 0f, tipNear), new Vector3(trussX, TrussHeight, mid), TrussMember * 0.5f);
                AddMember(boxes, CrossingMaterial.Timber, new Vector3(trussX, 0f, tipFar), new Vector3(trussX, TrussHeight, mid), TrussMember * 0.5f);
                boxes.Add(new CrossingBox(CrossingMaterial.Timber, new Vector3(trussX, TrussHeight * 0.5f, mid),
                    new Vector3(TrussMember * 0.5f, TrussHeight * 0.5f, TrussMember * 0.5f)));
            }
        }

        AddRails(boxes, from, to, TimberDeckWidth);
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
