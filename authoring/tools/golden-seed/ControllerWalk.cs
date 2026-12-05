using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace GoldenSeed;

/// <summary>
/// A way in walked by the live controller (#11385): the walking world's chunks about it, generated as the walking session
/// generates them with the structure's boxes admitted, handed to an Engine test host's voxel session configured as the walking
/// session's (its surfaces and material rules), and the player's own controller (<see cref="PlayerBody"/>) held walking from a
/// start, steered at the goal, as a player holding the forward key and aiming at the way in does. Voxels only: the kit's pieces, drawn as meshes, are not stood in.
/// A voxel walker passes a metre's step the controller refuses on the smooth ground; this walks what the player walks.
/// </summary>
internal sealed class ControllerWalk : IDisposable
{
    /// <summary>The walk gives up when the body has gone this little further along its heading in this long.</summary>
    private const float StuckMetres = 0.25f, StuckSeconds = 2f;

    /// <summary>The walk stops steering at its goal this near it (it walks on along its last heading).</summary>
    private const float SteerLeastMetres = 0.5f;

    /// <summary>The body is let down from this far over its start, so it never starts in collision.</summary>
    private const float DropMetres = 0.6f;

    /// <summary>Chunks generated about the walk: this many beside its line and below it, and this many above.</summary>
    private const int ChunksAside = 1, ChunksBelow = 1, ChunksAbove = 1;

    private readonly EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());

    /// <summary>
    /// How a walk went: whether it came within the goal's reach, how far it went along its heading, where it stopped and what
    /// stopped it (the controller's block flags at the last step that moved too little), and its height along the way.
    /// </summary>
    internal sealed record Result(bool Reached, float Along, Vector3 End, string Stop, IReadOnlyList<float> Heights)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{(Reached ? "reached" : "STOPPED")} after {Along:F1} m at {End.X:F1},{End.Y:F1},{End.Z:F1}{(Reached ? "" : $" ({Stop})")}");
    }

    /// <summary>
    /// Walks from a start on the ground (feet, world metres) facing a heading (degrees, 0 looking along -z, as a resume's) to a
    /// goal: reached when the body has gone as far along the heading as the goal lies and stands within a reach of it.
    /// </summary>
    internal Result Walk(TerrainRecipe recipe, IReadOnlyList<(CavePlacement Placement, UndergroundCave Cave)> boxes, Vector3 start, float headingDegrees,
        Vector3 goal, float reach, float seconds)
    {
        foreach ((CavePlacement placement, UndergroundCave cave) in boxes) recipe.Caves.Admit(placement, cave.Interior);
        try
        {
            return Run(recipe, start, headingDegrees, goal, reach, seconds);
        }
        finally
        {
            foreach ((CavePlacement placement, _) in boxes) recipe.Caves.Release(placement);
        }
    }

    private Result Run(TerrainRecipe recipe, Vector3 start, float headingDegrees, Vector3 goal, float reach, float seconds)
    {
        int edge = TerrainConstants.ChunkEdgeLength;
        long Chunk(double metres) => (long)Math.Floor(metres / edge);
        long x0 = Math.Min(Chunk(start.X), Chunk(goal.X)) - ChunksAside, x1 = Math.Max(Chunk(start.X), Chunk(goal.X)) + ChunksAside;
        long z0 = Math.Min(Chunk(start.Z), Chunk(goal.Z)) - ChunksAside, z1 = Math.Max(Chunk(start.Z), Chunk(goal.Z)) + ChunksAside;
        long y0 = Math.Min(Chunk(start.Y), Chunk(goal.Y)) - ChunksBelow, y1 = Math.Max(Chunk(start.Y), Chunk(goal.Y)) + ChunksAbove;
        TerrainChunkGenerator generator = new(recipe);
        TerrainOverlaySnapshot overlay = new(0, []);
        List<TerrainChunk> chunks = [];
        for (long cz = z0; cz <= z1; cz++)
        for (long cy = y0; cy <= y1; cy++)
        for (long cx = x0; cx <= x1; cx++)
        {
            chunks.Add(generator.GenerateUncached(new TerrainChunkAddress(cx, cy, cz), overlay));
        }

        if (Environment.GetEnvironmentVariable("WALK_SLICE") is not null) Slice(chunks, start, headingDegrees, goal);

        // The body's frame: the origin at the start's voxel, as the walking session rebases to the player's cell.
        (long ox, long oy, long oz) = ((long)Math.Floor(start.X), (long)Math.Floor(start.Y), (long)Math.Floor(start.Z));
        Vector3 Local(Vector3 world) => new(world.X - ox, world.Y - oy, world.Z - oz);
        Vector3 World(Vector3 local) => new(local.X + ox, local.Y + oy, local.Z + oz);

        Result? result = null;
        host.Call(engine =>
        {
            using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(
                TerrainConstants.VoxelSize, TerrainConstants.VoxelChunkSize, VoxelSurfaceMode.DualContouring));
            TerrainSurfaces.Apply(engine, session);
            VoxelMaterialRules.Apply(engine, session);
            using (WorldOriginPrepared prepared = engine.WorldOrigin.Prepare(new WorldOriginPrepareRequest(session, ox, oy, oz, Array.Empty<WorldOriginEntityRow>())))
            {
                engine.WorldOrigin.Commit(new WorldOriginCommitRequest(prepared));
            }

            List<VoxelResidencyOperation> operations = [];
            List<uint> materials = [];
            List<float> densities = [];
            foreach (TerrainChunk chunk in chunks)
            {
                operations.Add(new VoxelResidencyOperation(VoxelResidencyOperationKind.Admit, new VoxelChunkIdentity(chunk.Address.X, chunk.Address.Y, chunk.Address.Z),
                    (uint)materials.Count, (uint)chunk.Materials.Length, (uint)densities.Count, (uint)chunk.Densities.Length));
                foreach (ushort m in chunk.Materials.Span) materials.Add(m);
                densities.AddRange(chunk.Densities.Span.ToArray());
            }

            engine.Voxel.ApplyResidency(new VoxelResidencyTransaction(ReadOnlyMemory<uint>.Empty, session, operations.ToArray(), materials.ToArray(), densities.ToArray()));

            CharacterControllerConfig body = PlayerBody.Configure(engine.Spatial.DefaultCharacterControllerConfig());
            float height = PlayerBody.Height(CharacterStance.Standing);
            float yaw = Angles.ToRadians(headingDegrees);
            Vector3 heading = new(MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
            float goalAlong = Vector3.Dot(goal - start, heading);
            Vector3 position = Local(start) + new Vector3(0f, (height / 2f) + DropMetres, 0f);
            CharacterMotion motion = PlayerBody.AtRest(position);
            float step = (float)PlayerConstants.ControllerStepSeconds;
            int steps = (int)(seconds / step), stuckSteps = (int)(StuckSeconds / step);
            List<float> heights = [];
            float bestAlong = float.NegativeInfinity;
            int sinceBest = 0;
            string stop = "time";
            bool trace = Environment.GetEnvironmentVariable("WALK_TRACE") is not null;
            for (int i = 0; i < steps; i++)
            {
                // Steered at the goal as a player aims at the way in, so a slope's sideways push does not walk it into a wall.
                Vector3 toGoal = Local(goal) - (position - new Vector3(0f, height / 2f, 0f));
                float steer = new Vector2(toGoal.X, toGoal.Z).Length() > SteerLeastMetres ? MathF.Atan2(toGoal.X, -toGoal.Z) : yaw;
                CharacterStepReceipt receipt;
                try
                {
                    receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                        session, position, motion, default, ReadOnlyMemory<CharacterObstacle>.Empty, ReadOnlyMemory<CharacterMeshInstance>.Empty, body,
                        new CharacterControllerCommand(new Vector2(0f, 1f), steer, false, false, false, Vector3.Zero, Vector3.Zero, step, (ulong)i + 1)));
                }
                catch (EngineCallException refusal)
                {
                    stop = "refused: " + refusal.Message;
                    break;
                }

                position = receipt.Transform.Translation;
                motion = receipt.Motion;
                Vector3 feet = World(position) - new Vector3(0f, height / 2f, 0f);
                float along = Vector3.Dot(feet - start, heading);
                if (i % (int)(0.5f / step) == 0) heights.Add(MathF.Round(feet.Y, 2));
                if (trace && i % 12 == 0) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  t {i * step:F2} along {along:F2} aside {Vector3.Dot(feet - start, new Vector3(-heading.Z, 0f, heading.X)):F2} feet {feet.Y:F2} {receipt.BlockFlags} {receipt.Motion.ControlledVelocity}"));
                Vector3 off = goal - feet;
                if (along >= goalAlong - 0.5f && new Vector2(off.X, off.Z).Length() <= reach && MathF.Abs(off.Y) <= reach)
                {
                    result = new Result(true, along, feet, "reached", heights);
                    return;
                }

                if (along > bestAlong + StuckMetres) { bestAlong = along; sinceBest = 0; }
                else if (++sinceBest > stuckSteps) { stop = $"blocked={receipt.BlockFlags}"; break; }
            }

            Vector3 end = World(position) - new Vector3(0f, height / 2f, 0f);
            result = new Result(false, Vector3.Dot(end - start, heading), end, stop, heights);
        });

        return result!;
    }

    /// <summary>
    /// Debug (WALK_SLICE set): the composed voxels in rows up the walk's line, from a little behind its start to past its goal,
    /// for each of a few lines beside it: '.' air, '#' rock and ground, the first letter of any other block; with WALK_DENS set
    /// too, the voxels' signed densities on the line itself. (WALK_TRACE prints the controller's steps as it walks.)
    /// </summary>
    private static void Slice(List<TerrainChunk> chunks, Vector3 start, float headingDegrees, Vector3 goal)
    {
        int edge = TerrainConstants.ChunkEdgeLength;
        Dictionary<TerrainChunkAddress, TerrainChunk> at = chunks.ToDictionary(c => c.Address);
        float yaw = Angles.ToRadians(headingDegrees);
        (int hx, int hz) = ((int)MathF.Round(MathF.Sin(yaw)), (int)MathF.Round(-MathF.Cos(yaw)));
        int length = (int)MathF.Ceiling(Vector3.Dot(goal - start, new Vector3(hx, 0, hz))) + 4;
        int yLow = (int)MathF.Floor(MathF.Min(start.Y, goal.Y)) - 4, yHigh = (int)MathF.Ceiling(MathF.Max(start.Y, goal.Y)) + 8;
        long sx = (long)MathF.Floor(start.X), sz = (long)MathF.Floor(start.Z);
        BlockId Block(long x, long y, long z)
        {
            TerrainChunkAddress address = new(Math.DivRem(x, edge) is var (qx, rx) && rx < 0 ? qx - 1 : qx,
                Math.DivRem(y, edge) is var (qy, ry) && ry < 0 ? qy - 1 : qy, Math.DivRem(z, edge) is var (qz, rz) && rz < 0 ? qz - 1 : qz);
            if (!at.TryGetValue(address, out TerrainChunk? chunk)) return BlockId.Air;
            int i = (int)(x - (address.X * edge)), j = (int)(y - (address.Y * edge)), k = (int)(z - (address.Z * edge));
            return (BlockId)chunk.Materials.Span[(((k * edge) + j) * edge) + i];
        }

        foreach (int aside in new[] { -3, -2, -1, 0, 1, 2, 3 })
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"slice {aside:+0;-0;0} beside the line, along -3..{length} (x {sx - (3 * hx) + (hz * aside)}.., z {sz - (3 * hz) - (hx * aside)}..):"));
            for (int y = yHigh; y >= yLow; y--)
            {
                System.Text.StringBuilder row = new(string.Create(CultureInfo.InvariantCulture, $"  {y,5} "));
                for (int t = -3; t <= length; t++)
                {
                    BlockId b = Block(sx + (t * hx) + (hz * aside), y, sz + (t * hz) - (hx * aside));
                    row.Append(b == BlockId.Air ? '.' : Environment.GetEnvironmentVariable("WALK_IDS") is not null ? (char)((int)b < 26 ? 'A' + (int)b : 'a' + (int)b - 26) : b is BlockId.Stone or BlockId.Dirt or BlockId.Grass ? '#' : b.ToString()[0]);
                }

                Console.WriteLine(row.ToString());
            }

            if (aside != 0 || Environment.GetEnvironmentVariable("WALK_DENS") is null) continue;
            for (int y = yHigh; y >= yLow; y--)
            {
                System.Text.StringBuilder row = new(string.Create(CultureInfo.InvariantCulture, $"  d{y,4} "));
                for (int t = -3; t <= length; t++)
                {
                    float d = Density(sx + (t * hx), y, sz + (t * hz));
                    row.Append(string.Create(CultureInfo.InvariantCulture, $"{d,6:F2}"));
                }

                Console.WriteLine(row.ToString());
            }
        }

        float Density(long x, long y, long z)
        {
            TerrainChunkAddress address = new((long)Math.Floor((double)x / edge), (long)Math.Floor((double)y / edge), (long)Math.Floor((double)z / edge));
            if (!at.TryGetValue(address, out TerrainChunk? chunk)) return float.NaN;
            int i = (int)(x - (address.X * edge)), j = (int)(y - (address.Y * edge)), k = (int)(z - (address.Z * edge));
            return chunk.Densities.Span[(((k * edge) + j) * edge) + i];
        }
    }

    public void Dispose() => host.Dispose();
}
