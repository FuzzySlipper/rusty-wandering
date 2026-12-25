using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Engine-free input math, context-set completeness, and build-mode policy checks.
/// Full <see cref="PlayerInputState"/> / <see cref="Rusty.Engine.Input.PlayerControls"/> runs live in <c>tests/Actions</c>.
/// </summary>
internal static class PlayerInputChecks
{
    internal static void Run()
    {
        // Radial deadzone math (pure, Engine-free).
        Vector2 inside = PlayerInputState.ApplyRadialDeadzone(new Vector2(PlayerConstants.ControllerStickDeadzone, 0f));
        Check.That(inside == Vector2.Zero, "stick value at deadzone threshold maps to zero");
        Vector2 outside = PlayerInputState.ApplyRadialDeadzone(new Vector2(0.30f, 0.80f));
        Check.That(outside.X > 0f && outside.Y > 0f && outside.Length() is > 0f and < 1f,
            "stick value outside deadzone remaps smoothly into (0, 1)");

        // Context-set completeness: every play set includes jump, crouch, use, radial, and hotbar (#12724/#12727).
        foreach (string set in WanderingControls.PlaySets)
        {
            foreach (var required in WanderingControls.RequiredInEveryPlaySet)
            {
                Check.That(WanderingControls.IsLiveIn(required, set),
                    $"context set '{set}' keeps required action '{required.Name}' active");
            }
        }

        // Build-mode policy rules (retained for debug build mode and Step 5 build tool).
        Check.That(Modules.Building.BuildModes.Next(Modules.Building.BuildMode.Off) == Modules.Building.BuildMode.Pieces
            && Modules.Building.BuildModes.Next(Modules.Building.BuildMode.Pieces) == Modules.Building.BuildMode.Earthworks
            && Modules.Building.BuildModes.Next(Modules.Building.BuildMode.Earthworks) == Modules.Building.BuildMode.Off,
            "build modes cycle off -> pieces -> earthworks -> off");
        Check.That(!Modules.Building.BuildModes.ShowsGhost(Modules.Building.BuildMode.Off)
            && Modules.Building.BuildModes.ShowsGhost(Modules.Building.BuildMode.Pieces)
            && !Modules.Building.BuildModes.ShowsGhost(Modules.Building.BuildMode.Earthworks),
            "the ghost shows only while building with pieces");
        Check.That(Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Off, TerrainEditKind.Set, false) == Modules.Building.BuildEditOutcome.Refused
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Off, TerrainEditKind.Set, true) == Modules.Building.BuildEditOutcome.Refused,
            "out of building nothing is placed");
        Check.That(Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Off, TerrainEditKind.Clear, false) == Modules.Building.BuildEditOutcome.Terrain
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Off, TerrainEditKind.Clear, true) == Modules.Building.BuildEditOutcome.Refused,
            "out of building digging works, but stops at a piece rather than taking it down");
        Check.That(Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Pieces, TerrainEditKind.Set, false) == Modules.Building.BuildEditOutcome.Pieces
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Pieces, TerrainEditKind.Clear, true) == Modules.Building.BuildEditOutcome.Pieces
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Pieces, TerrainEditKind.Clear, false) == Modules.Building.BuildEditOutcome.Terrain,
            "building with pieces places them and takes them down, and digs past none");
        Check.That(Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Earthworks, TerrainEditKind.Set, false) == Modules.Building.BuildEditOutcome.Terrain
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Earthworks, TerrainEditKind.Clear, false) == Modules.Building.BuildEditOutcome.Terrain
            && Modules.Building.BuildModes.Edit(Modules.Building.BuildMode.Earthworks, TerrainEditKind.Set, true) == Modules.Building.BuildEditOutcome.Refused,
            "the terrain brush places and digs the ground, but not through a piece");
        Check.That(!Modules.Building.BuildModes.Places(Modules.Building.BuildMode.Off)
            && Modules.Building.BuildModes.Places(Modules.Building.BuildMode.Pieces)
            && Modules.Building.BuildModes.Places(Modules.Building.BuildMode.Earthworks),
            "only building places anything");
        Check.That(new[] { PlayerActionKind.Plate, PlayerActionKind.Wall, PlayerActionKind.Door, PlayerActionKind.Container }
                .All(PlayerActions.Builds)
            && !new[] { PlayerActionKind.Blast, PlayerActionKind.Light, PlayerActionKind.Undo, PlayerActionKind.Craft }
                .Any(PlayerActions.Builds),
            "floor, wall, door and chest build; blast, light and undo do not");
    }
}
