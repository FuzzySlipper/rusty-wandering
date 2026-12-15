using System.Numerics;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Pure cave and dungeon surface footing classification (#11275):
/// frozen cave pools/lakes read as <see cref="FootingKind.Ice"/> across the full exposed footprint of the
/// prepared <see cref="CaveWaterGeometry"/> sheet (including <see cref="CaveWaterShore"/> open extensions)
/// at flat sheet support height, while excluding rock-buried shore seal triangles and raised adjacent rock
/// lips; active stalactite drip landings (<see cref="DungeonLayout.DripFalls"/>), ruin drip marks, running
/// stream beds, and damp ruin kit pieces (preserving per-piece <see cref="KitPlacement.Wet"/> through
/// preparation and cache load) read as <see cref="FootingKind.Wet"/>.
/// </summary>
internal static class CaveFooting
{
    /// <summary>Fallback half-cell + capsule margin around raw open columns when no prepared sheet is attached.</summary>
    internal const float OpenIceColumnReach = 0.38f;

    /// <summary>Tight vertical support band around a flat frozen cave sheet so raised rock lips (e.g. +0.50 m) keep dry grip.</summary>
    internal const float IceSupportBelow = 0.14f;
    internal const float IceSupportAbove = 0.18f;

    /// <summary>Wet splash radius around an active cave drip landing (Tip - Fall) or ruin drip mark.</summary>
    internal const float DripLandingRadius = 1.25f;
    private const float DripLandingRadiusSq = DripLandingRadius * DripLandingRadius;

    /// <summary>Vertical band matching a drip landing or ruin drip floor to the player's grounded feet.</summary>
    private const float DripFloorTolerance = 0.65f;

    /// <summary>Margin around a stream floor patch where running water keeps the rock wet.</summary>
    private const float StreamFloorMargin = 0.35f;
    private const float StreamFloorVerticalTolerance = 1.25f;

    /// <summary>Vertical tolerance around a walked ruin kit floor or ledge surface (Origin.Y + 1 m).</summary>
    private const float KitFloorVerticalTolerance = 0.65f;
    private const float KitPieceInterior = ModuleCanvas.CellSize - 2f;

    /// <summary>
    /// Classifies cave footing at <paramref name="layoutFeet"/> (canonical cave layout metres).
    /// </summary>
    internal static FootingSample InLayout(DungeonLayout layout, Vector3 layoutFeet, bool liveStreams, bool dripsActive = true)
    {
        // 1. Frozen cave pools and lakes (#11234, #11275): bound strictly to the flat ice sheet height and exposed footprint.
        foreach (WaterZone zone in layout.WaterZones)
        {
            if (!zone.Frozen || zone.SurfaceColumns.Count == 0) continue;
            if (IsOnFrozenSheet(zone, layoutFeet))
                return FootingSample.Ice("cave-ice");
        }

        // 2. Running stream beds (#11277, #11275).
        if (liveStreams && layout.StreamFloors.Count > 0)
        {
            float span = StreamFloor.Step * (StreamFloor.Samples - 1);
            foreach (StreamFloor floor in layout.StreamFloors)
            {
                if (layoutFeet.X >= floor.Corner.X - StreamFloorMargin && layoutFeet.X <= floor.Corner.X + span + StreamFloorMargin
                    && layoutFeet.Z >= floor.Corner.Z - StreamFloorMargin && layoutFeet.Z <= floor.Corner.Z + span + StreamFloorMargin
                    && MathF.Abs(layoutFeet.Y - floor.Corner.Y) <= StreamFloorVerticalTolerance)
                    return FootingSample.Wet("cave-stream");
            }
        }

        // 3. Active stalactite drip landings (Tip - Fall) in natural/drained caves (#11275 R11275-1).
        if (dripsActive && layout.DripFalls.Count > 0)
        {
            foreach (DripFall fall in layout.DripFalls)
            {
                if (fall.OnWater) continue;
                float landingY = fall.Tip.Y - fall.Fall;
                if (MathF.Abs(layoutFeet.Y - landingY) > DripFloorTolerance) continue;
                float dx = layoutFeet.X - fall.Tip.X, dz = layoutFeet.Z - fall.Tip.Z;
                if ((dx * dx) + (dz * dz) <= DripLandingRadiusSq)
                    return FootingSample.Wet("cave-drip");
            }
        }

        // 4. Ruin drip marks on damp stone floors (#11275).
        if (dripsActive && layout.Drips.Count > 0)
        {
            foreach (DungeonDrips.Mark mark in layout.Drips)
            {
                if (MathF.Abs(layoutFeet.Y - mark.Centre.Y) > DripFloorTolerance) continue;
                float dx = layoutFeet.X - mark.Centre.X, dz = layoutFeet.Z - mark.Centre.Z;
                if ((dx * dx) + (dz * dz) <= DripLandingRadiusSq)
                    return FootingSample.Wet("cave-drip");
            }
        }

        // 5. Damp ruin kit stone (#10092, #11275 R11275-4): read per-piece KitPlacement.Wet directly so the cue survives
        //    UnderCaves.Prepare (which clears layout.Moisture) and CaveStore cache reload, falling back to DungeonMoisture
        //    in separate-space dungeons where Moisture is retained.
        if (!layout.Frozen)
        {
            if (IsOnWetKitPiece(layout.Kit, layoutFeet))
                return FootingSample.Wet("wet-kit");

            if (layout.Moisture is DungeonMoisture moisture
                && moisture.At(layoutFeet + (Vector3.UnitY * 0.5f)) >= PlayerConstants.WetKitMoistureThreshold)
            {
                return FootingSample.Wet("wet-kit");
            }
        }

        return FootingSample.Normal;
    }

    /// <summary>
    /// Whether <paramref name="layoutFeet"/> is supported by the flat frozen ice sheet of <paramref name="zone"/>.
    /// Uses the prepared <see cref="CaveWaterGeometry"/> exposed triangles (including <see cref="CaveWaterShore"/>
    /// open extensions while excluding zero-alpha rock-buried shore seal triangles, #11275 R11275-2 &amp; R11275-5),
    /// with a fallback to raw <see cref="WaterZone.SurfaceColumns"/> when unprepared.
    /// </summary>
    internal static bool IsOnFrozenSheet(WaterZone zone, Vector3 layoutFeet)
    {
        if (!zone.Frozen || zone.SurfaceColumns.Count == 0) return false;
        if (layoutFeet.Y < zone.Surface - IceSupportBelow || layoutFeet.Y > zone.Surface + IceSupportAbove)
            return false;

        if (CaveWaterGeometry.Of(zone) is CaveWaterGeometry sheet)
            return PointOnPreparedSheet(sheet, layoutFeet.X, layoutFeet.Z);

        foreach (Vector2 col in zone.SurfaceColumns)
        {
            if (MathF.Abs(layoutFeet.X - col.X) <= OpenIceColumnReach
                && MathF.Abs(layoutFeet.Z - col.Y) <= OpenIceColumnReach)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOnWetKitPiece(IReadOnlyList<KitPlacement> kit, Vector3 layoutFeet)
    {
        for (int i = 0; i < kit.Count; i++)
        {
            KitPlacement piece = kit[i];
            if (piece.Wet < PlayerConstants.WetKitMoistureThreshold) continue;
            if (IsStandingOnKitPiece(piece, layoutFeet)) return true;
        }

        return false;
    }

    private static bool IsStandingOnKitPiece(KitPlacement piece, Vector3 layoutFeet)
    {
        switch (piece.Piece)
        {
            case KitPiece.Floor:
            case KitPiece.FloorHeaved:
            {
                float surfaceY = piece.Origin.Y + 1f;
                if (MathF.Abs(layoutFeet.Y - surfaceY) > KitFloorVerticalTolerance) return false;
                Vector3 local = ToPieceLocal(piece, layoutFeet);
                float halfX = (piece.Stretch.X * KitPieceInterior * 0.5f) + 0.15f;
                float halfZ = (piece.Stretch.Y * KitPieceInterior * 0.5f) + 0.15f;
                return MathF.Abs(local.X) <= halfX && MathF.Abs(local.Z) <= halfZ;
            }
            case KitPiece.Ledge1:
            case KitPiece.Ledge2:
            case KitPiece.Ledge4:
            {
                float surfaceY = piece.Origin.Y + 1f;
                if (MathF.Abs(layoutFeet.Y - surfaceY) > KitFloorVerticalTolerance) return false;
                Vector3 local = ToPieceLocal(piece, layoutFeet);
                float baseDepth = piece.Piece == KitPiece.Ledge1 ? 1f : piece.Piece == KitPiece.Ledge2 ? 2f : 4f;
                float depth = baseDepth * piece.Stretch.Y;
                float halfX = (2f * piece.Stretch.X) + 0.15f;
                // A ledge's open lip lies at local Z = 0 and its walked deck extends inward along +Z to +depth (R11275-6).
                return MathF.Abs(local.X) <= halfX && local.Z >= -0.15f && local.Z <= depth + 0.15f;
            }
            case KitPiece.Stair:
            {
                if (layoutFeet.Y < piece.Origin.Y + 0.35f || layoutFeet.Y > piece.Origin.Y + ModuleCanvas.StoreyHeight + 1.25f)
                    return false;
                Vector3 local = ToPieceLocal(piece, layoutFeet);
                return local.X >= -0.25f && local.X <= 3.25f && local.Z >= -0.25f && local.Z <= ModuleCanvas.StoreyHeight + 1.25f;
            }
            default:
                return false;
        }
    }

    private static Vector3 ToPieceLocal(KitPlacement piece, Vector3 layoutPoint)
    {
        Vector3 delta = layoutPoint - piece.Origin;
        Vector3 unrotated = piece.Turn == 0f
            ? delta
            : Vector3.Transform(delta, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -piece.Turn));
        return new Vector3(unrotated.X - piece.Shift.X, unrotated.Y, unrotated.Z - piece.Shift.Y);
    }

    private static bool PointOnPreparedSheet(CaveWaterGeometry sheet, float x, float z)
    {
        const float Margin = 0.10f;
        Vector3[] positions = sheet.Positions;
        Vector3[] normals = sheet.Normals;
        Color[] colours = sheet.Colours;
        uint[] indices = sheet.Indices;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            uint ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
            if (normals[ia].Y <= 0.5f) continue;
            // Exclude purely rock-buried shore seal triangles whose corners all have zero water depth/coverage alpha.
            if (colours.Length > Math.Max(ia, Math.Max(ib, ic))
                && colours[ia].A <= 0f && colours[ib].A <= 0f && colours[ic].A <= 0f)
            {
                continue;
            }

            Vector3 a = positions[ia], b = positions[ib], c = positions[ic];
            float minX = MathF.Min(a.X, MathF.Min(b.X, c.X)) - Margin;
            float maxX = MathF.Max(a.X, MathF.Max(b.X, c.X)) + Margin;
            float minZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - Margin;
            float maxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) + Margin;
            if (x < minX || x > maxX || z < minZ || z > maxZ) continue;
            if (PointInOrNearTriangle2D(x, z, a.X, a.Z, b.X, b.Z, c.X, c.Z, Margin))
                return true;
        }

        return false;
    }

    private static bool PointInOrNearTriangle2D(float px, float pz, float ax, float az, float bx, float bz, float cx, float cz, float margin)
    {
        static float Cross(float ox, float oz, float ux, float uz, float vx, float vz) =>
            ((ux - ox) * (vz - oz)) - ((uz - oz) * (vx - ox));

        float d1 = Cross(px, pz, ax, az, bx, bz);
        float d2 = Cross(px, pz, bx, bz, cx, cz);
        float d3 = Cross(px, pz, cx, cz, ax, az);
        bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        if (!(hasNeg && hasPos)) return true;

        float marginSq = margin * margin;
        return DistSqToSegment2D(px, pz, ax, az, bx, bz) <= marginSq
            || DistSqToSegment2D(px, pz, bx, bz, cx, cz) <= marginSq
            || DistSqToSegment2D(px, pz, cx, cz, ax, az) <= marginSq;
    }

    private static float DistSqToSegment2D(float px, float pz, float ax, float az, float bx, float bz)
    {
        float abx = bx - ax, abz = bz - az;
        float lenSq = (abx * abx) + (abz * abz);
        float t = lenSq > 1e-8f ? Math.Clamp((((px - ax) * abx) + ((pz - az) * abz)) / lenSq, 0f, 1f) : 0f;
        float dx = px - (ax + (t * abx)), dz = pz - (az + (t * abz));
        return (dx * dx) + (dz * dz);
    }
}
