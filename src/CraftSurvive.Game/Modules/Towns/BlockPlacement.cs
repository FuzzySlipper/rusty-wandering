using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// An authored town block set into a town's frame (#10004, R10004-1): a point of the block (x, z in metres from its north-west
/// corner) stands at <see cref="TownBlock.Place"/> of <see cref="Origin"/> and <see cref="Yaw"/> in the frame (x toward the water,
/// z across). A quay block is turned so its water edge faces the frame's +X and moved so that edge lies on
/// <see cref="TownGround.Waterfront"/>: the line the measured shore seats the town on.
/// </summary>
internal sealed record BlockPlacement(TownBlock Block, float Yaw, Vector2 Origin)
{
    /// <summary>A point of the block in the town's frame.</summary>
    internal Vector2 ToFrame(Vector2 local) => TownBlock.Place(Origin, Yaw, local);

    /// <summary>
    /// A block with a water edge stood on the waterfront: turned so that edge faces the water, its middle across the frame at
    /// <paramref name="across"/>. None for a block without a water edge.
    /// </summary>
    internal static BlockPlacement? OnWaterfront(TownBlock block, float across)
    {
        if (!block.Edges.Any(edge => edge.Value == BlockEdge.Water)) return null;
        BlockSide side = block.Edges.First(edge => edge.Value == BlockEdge.Water).Key;
        // The turn that brings the water side's outward normal onto the frame's +X (x' = x cos + z sin, z' = -x sin + z cos).
        float yaw = side switch { BlockSide.East => 0, BlockSide.South => 90, BlockSide.West => 180, _ => 270 };
        float half = side is BlockSide.East or BlockSide.West ? block.Width / 2 : block.Depth / 2;
        Vector2 middle = new(block.Width / 2, block.Depth / 2);
        // The block's middle a half block in from the waterfront; the origin is where its corner then stands.
        Vector2 centre = new((float)TownGround.Waterfront - half, across);
        return new(block, yaw, centre - (TownBlock.Place(Vector2.Zero, yaw, middle)));
    }

    /// <summary>
    /// The block's loose pieces in the town's frame, its piers fitted to the water as a layout's are (<see cref="TownSite.FitPier"/>):
    /// slid along the waterfront until their far end stands over water deep enough to tie up at, or dropped. Without
    /// <paramref name="depthAt"/> they stand where the block puts them.
    /// </summary>
    internal IReadOnlyList<LayoutPiece> Pieces(IReadOnlyDictionary<string, KitPiece> kit, TownFrame frame, Func<double, double, double>? depthAt)
    {
        List<LayoutPiece> pieces = [];
        foreach (BlockPiece piece in Block.Pieces)
        {
            Vector2 at = ToFrame(piece.At);
            LayoutPiece placed = new(piece.Piece, new(at.X, 0, at.Y), piece.Yaw + Yaw, null, null, piece.Pier);
            LayoutPiece? stood = piece.Pier && depthAt is not null ? TownSite.FitPier(placed, kit[piece.Piece], frame, depthAt) : placed;
            if (stood is not null) pieces.Add(stood);
        }

        return pieces;
    }
}
