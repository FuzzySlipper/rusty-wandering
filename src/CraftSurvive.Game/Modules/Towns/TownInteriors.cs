using System.Numerics;
using System.Text.Json;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>A box in a kit piece's own frame (glTF: x across, y up, z toward its front).</summary>
internal readonly record struct KitBox(Vector3 Min, Vector3 Max)
{
    internal Vector3 Size => Max - Min;
}

/// <summary>A fitting an interior block stands: a kit piece, where on the room's floor (m from the back wall's middle) and its yaw.</summary>
internal sealed record InteriorPiece(string Piece, Vector2 At, float Yaw);

/// <summary>
/// An interior block (#11406; den-wiki wandering-years/towns-and-explorers, "Interiors and shops"): what stands in a building's
/// room for one trade, behind a stall's counter or through the inn's door. A shop is two draws: its town draws the building for a
/// slot, then an interior of the slot's trade from those that fit that building's room. Like a town block it is data, one file
/// <c>content/game/towns/interiors/&lt;key&gt;.json</c>, held by its validator (<see cref="Problems"/>).
/// </summary>
/// <para>
/// Its frame is the room's: x across from the middle of the back wall, z out from the back wall toward the front, y up from the
/// floor; a piece faces +z at yaw 0, as a block's pieces do. <see cref="Space"/> is the room it needs (across, high, deep): it fits
/// a building whose room (<see cref="KitPiece.Space"/>) is at least that big, standing against its back wall.
/// </para>
internal sealed record TownInterior(string Key, string Trade, Vector3 Space, InteriorPiece[] Pieces)
{
    internal const string Directory = TownContent.Root + "interiors/";

    /// <summary>The kit kind an interior's pieces are.</summary>
    internal const string FittingKind = "fitting";

    /// <summary>Two pieces overlap when their footprints share more than this (m²), as in a block.</summary>
    private const float OverlapArea = TownBlock.OverlapArea;

    private const float Tolerance = .01f;

    /// <summary>Whether this interior fits a building's room.</summary>
    internal bool Fits(KitPiece building) => building.Space is KitBox room
        && Space.X <= room.Size.X + Tolerance && Space.Y <= room.Size.Y + Tolerance && Space.Z <= room.Size.Z + Tolerance;

    /// <summary>A point of the room's frame in the building's own frame: from the middle of its room's back wall, on its floor.</summary>
    internal static Vector3 InBuilding(KitBox room, Vector3 local) =>
        new(((room.Min.X + room.Max.X) / 2) + local.X, room.Min.Y + local.Y, room.Min.Z + local.Z);

    /// <summary>Reads every interior in <c>towns/interiors/</c>; a malformed one fails the read.</summary>
    internal static Dictionary<string, TownInterior> ReadAll(ProductContent content) =>
        content.ReadDirectory(Directory, false)
            .Where(file => file.RelativePath.EndsWith(".json", StringComparison.Ordinal))
            .Select(file => Read(file.RelativePath, content.ReadText(file.RelativePath)))
            .ToDictionary(interior => interior.Key);

    internal static TownInterior Read(string path, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string key = root.GetProperty("key").GetString()!;
        if (!path.EndsWith("/" + key + ".json", StringComparison.Ordinal))
            throw new InvalidDataException($"Town interior '{key}' must be stored as {key}.json, not {path}.");
        JsonElement space = root.GetProperty("space");
        return new(key, root.GetProperty("trade").GetString()!, new(space[0].GetSingle(), space[1].GetSingle(), space[2].GetSingle()),
            [.. root.GetProperty("pieces").EnumerateArray().Select(piece => new InteriorPiece(piece.GetProperty("piece").GetString()!,
                new(piece.GetProperty("at")[0].GetSingle(), piece.GetProperty("at")[1].GetSingle()),
                piece.TryGetProperty("yaw", out JsonElement yaw) ? yaw.GetSingle() : 0))]);
    }

    /// <summary>A piece's footprint corners in the room's frame (x across, z out from the back wall).</summary>
    internal static Vector2[] Footprint(InteriorPiece piece, KitPiece kit) =>
        TownBlock.Corners(piece.At, piece.Yaw, new(kit.Min.X, kit.Min.Z), new(kit.Max.X, kit.Max.Z));

    /// <summary>
    /// Everything wrong with this interior on its own (#11406): its trade, its pieces kit fittings on the snap, inside the room it
    /// asks for and clear of each other. Each problem names the interior and what is wrong.
    /// </summary>
    internal IReadOnlyList<string> Problems(IReadOnlyDictionary<string, KitPiece> kit, ICollection<string> services)
    {
        List<string> problems = [];
        void Problem(string text) => problems.Add($"{Key}: {text}");
        if (!services.Contains(Trade)) Problem($"its trade '{Trade}' is not a town service");
        if (Space.X <= 0 || Space.Y <= 0 || Space.Z <= 0) Problem("its space is not a room");
        List<(string Name, Vector2[] Corners)> placed = [];
        foreach (InteriorPiece piece in Pieces)
        {
            string name = $"piece '{piece.Piece}' at ({piece.At.X}, {piece.At.Y})";
            if (MathF.Abs(MathF.IEEERemainder(piece.At.X, TownBlock.Snap / 5)) > Tolerance || MathF.Abs(MathF.IEEERemainder(piece.At.Y, TownBlock.Snap / 5)) > Tolerance)
                Problem($"{name} is not on the {TownBlock.Snap / 5} m snap");
            if (MathF.Abs(MathF.IEEERemainder(piece.Yaw, TownBlock.YawStep)) > Tolerance) Problem($"{name}'s yaw {piece.Yaw} is not a multiple of {TownBlock.YawStep} degrees");
            if (!kit.TryGetValue(piece.Piece, out KitPiece? fitting))
            {
                Problem($"{name} is not in the kit");
                continue;
            }

            if (fitting.Kind != FittingKind) Problem($"{name} is a {fitting.Kind}, not a fitting");
            Vector2[] corners = Footprint(piece, fitting);
            if (corners.Any(corner => corner.X < (-Space.X / 2) - Tolerance || corner.X > (Space.X / 2) + Tolerance || corner.Y < -Tolerance || corner.Y > Space.Z + Tolerance))
                Problem($"{name} leaves its {Space.X} x {Space.Z} m floor");
            if (fitting.Max.Y > Space.Y + Tolerance) Problem($"{name} stands {fitting.Max.Y} m high, over its {Space.Y} m room");
            placed.Add((name, corners));
        }

        for (int first = 0; first < placed.Count; first++)
            for (int second = first + 1; second < placed.Count; second++)
                if (TownBlock.Overlap(placed[first].Corners, placed[second].Corners) > OverlapArea)
                    Problem($"{placed[first].Name} and {placed[second].Name} overlap, so their faces would fight");
        return problems;
    }

    /// <summary>
    /// Everything wrong with this interior standing in a building it fits: a piece inside a place the building keeps clear (the
    /// keeper behind a counter, a doorway and its swung doors).
    /// </summary>
    internal IReadOnlyList<string> ProblemsIn(KitPiece building, IReadOnlyDictionary<string, KitPiece> kit)
    {
        List<string> problems = [];
        if (building.Space is not KitBox room) return [$"{Key}: '{building.Key}' has no room to fill"];
        foreach (InteriorPiece piece in Pieces)
        {
            if (!kit.TryGetValue(piece.Piece, out KitPiece? fitting)) continue;
            Vector2[] corners = [.. Footprint(piece, fitting).Select(corner =>
            {
                Vector3 at = InBuilding(room, new(corner.X, 0, corner.Y));
                return new Vector2(at.X, at.Z);
            })];
            foreach (KitBox clear in building.Clear)
            {
                Vector2[] kept = [new(clear.Min.X, clear.Min.Z), new(clear.Max.X, clear.Min.Z), new(clear.Max.X, clear.Max.Z), new(clear.Min.X, clear.Max.Z)];
                if (TownBlock.Overlap(corners, kept) > OverlapArea)
                    problems.Add($"{Key}: piece '{piece.Piece}' at ({piece.At.X}, {piece.At.Y}) stands where '{building.Key}' keeps clear");
            }
        }

        return problems;
    }
}
