using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Things;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Full-product <see cref="CraftSurviveProduct"/> verification for #13267:
/// authoritative <c>FirstPersonView</c> <c>LocalGaze</c>, real <c>HeldHands</c> + combat strike gating,
/// tap/hold <c>KeyE</c> + <c>CommandsPage</c> radial + Right-Click throw + typed words,
/// <c>CarryAcross</c> across debug-room space switches, and full expedition save/reload parity.
/// </summary>
internal static class CarryingRuns
{
    private static readonly DebugRoomSpec CarryHall = new(
        "carry-hall",
        "Carry Hall",
        "Open flat stone floor for full-product loose object carrying verification (#13267).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            DebugRoomBuilder room = new(24, 14, 24);
            room.AddEnclosedChamber(0, 0, 23, 23, BlockId.Stone, BlockId.Stone, 10);
            return room.Build(spawnFeet: new Vector3(12f, 2f, 14f));
        });

    internal static void ProductCarryingGazeHandsRadialAndReload()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-carrying-").FullName;
        try
        {
            string persistedCrateId = "crate:product-save-1";
            string sepCrateId = "crate:hall-1";
            string parcelId = "parcel:hall-1";

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                // 1. Enter CarryHall for live input checks: HeldHands gating, tap E / hold E radial, Right-Click throw, words!
                harness.Call(p =>
                {
                    p.ProbePlayer.EnterDebugRoom(CarryHall);
                    DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                    Vector3 cratePos = room.ToSession(new Vector3(12f, 2f, 12.5f));
                    Vector3 parcelPos = room.ToSession(new Vector3(14.5f, 2f, 12.5f));
                    p.ProbePlayer.LookTo(0d, -0.50d);
                    p.ProbeThings.SpawnLooseObject(sepCrateId, WorldContainerKind.SupplyCrate, cratePos.X, cratePos.Y, cratePos.Z, ephemeral: true);
                    p.ProbeThings.SpawnLooseObject(parcelId, WorldContainerKind.SmallParcel, parcelPos.X, parcelPos.Y, parcelPos.Z, ephemeral: true);
                });
                for (int i = 0; i < 6; i++) harness.Update();

                // With Blade drawn (Right hand occupied), 2-hand SupplyCrate lift is refused, while SmallParcel lifts in Left hand!
                harness.Call(p =>
                {
                    if (p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                });
                for (int i = 0; i < 20; i++) harness.Update();
                harness.Call(p =>
                {
                    string blocked = p.ProbeThings.UseThing(sepCrateId, Carryable.LiftVerb.Name);
                    Check.That(!p.ProbeThings.IsCarryingPlayer && blocked.Contains("hands", StringComparison.OrdinalIgnoreCase),
                        $"drawn Blade blocks 2-hand SupplyCrate in CraftSurviveProduct ({blocked})");

                    DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                    p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(14.5f, 2f, 14f)));
                    p.ProbePlayer.LookTo(0d, -0.60d);
                });
                harness.Update();
                harness.Call(p =>
                {
                    string liftedParcel = p.ProbeThings.UseThing(parcelId, Carryable.LiftVerb.Name);
                    Check.Equal(parcelId, p.ProbeThings.CarriedByPlayer, $"SmallParcel lifts into free Left hand ({liftedParcel})");
                    Check.Equal(Hands.Left, p.ProbeThings.PlayerOccupiedCarryHands, "SmallParcel occupies Left hand while Blade is in Right hand");
                    // Right-hand Blade swing MUST STILL BE ALLOWED while carrying SmallParcel in Left hand!
                    Check.That(p.ProbeActions.Unified.Catalog.WouldRefuse(new RustyWorlds.Playing.Asked("strike")) is null,
                        "carrying light SmallParcel in Left hand still permits right-hand Blade strike");
                    // Words "let go" releases SmallParcel!
                    string letGo = p.ProbeActions.ExecuteWords("let go");
                    Check.That(!p.ProbeThings.IsCarryingPlayer && !letGo.StartsWith("refused", StringComparison.Ordinal),
                        $"words 'let go' releases carried SmallParcel ({letGo})");
                });
                for (int i = 0; i < 10; i++) harness.Update();

                // Stow Blade, walk back to SupplyCrate, lift via KeyE, verify right-hand strike is blocked, then throw via Right-Click!
                harness.Call(p =>
                {
                    p.ProbeCombat.ToggleWeaponReady();
                    DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                    p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(12f, 2f, 14f)));
                    Vector3 crateTarget = room.ToSession(new Vector3(12f, 2.35f, 12.5f));
                    Vector3 toCrate = Vector3.Normalize(crateTarget - p.ProbePlayer.LocalGaze.Eyes);
                    double pitchRad = Math.Asin(Math.Clamp(toCrate.Y, -0.99f, 0.99f));
                    p.ProbePlayer.LookTo(0d, pitchRad);
                });
                for (int i = 0; i < 20; i++) harness.Update();

                harness.Update(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
                harness.Update(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
                harness.Call(p =>
                {
                    Check.Equal(sepCrateId, p.ProbeThings.CarriedByPlayer, "real KeyE tap lifts SupplyCrate in CraftSurviveProduct");
                    RustyWorlds.Playing.Refusal? strikeRefusal = p.ProbeActions.Unified.Catalog.WouldRefuse(new RustyWorlds.Playing.Asked("strike"));
                    Check.That(strikeRefusal is not null, "carrying 2-hand SupplyCrate blocks melee strike cleanly");
                });

                // Hold KeyE to open carry radial, then release KeyE and close before Right-Click throw.
                harness.Update(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
                for (int i = 0; i < 24; i++) harness.Update();
                harness.Update(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
                harness.Call(p =>
                {
                    Check.That(p.ProbeThings.IsUseMenuOpen && p.ProbeThings.CurrentPrompt is { ShowingList: true, Choices.Count: 3 },
                        "holding KeyE while carrying opens 3-choice CommandsPage carry radial in CraftSurviveProduct");
                    p.ProbeThings.CloseUseList();
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 4; i++) harness.Update();

                // Right-click (PointerButton.Secondary -> WanderingControls.Aim) throws carried crate!
                harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed));
                harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));
                harness.Call(p =>
                {
                    Check.That(!p.ProbeThings.IsCarryingPlayer, "Right-Click (WanderingControls.Aim) throws carried crate");
                    Check.That(p.ProbeThings.Carrying.TryGetPose(sepCrateId, out CarryPose thrown) && thrown.Phase == CarryPhase.Airborne,
                        $"Right-Click throw launches crate into CarryPhase.Airborne (phase={thrown.Phase})");
                });

                // 2. Return to overworld, stow weapon if re-drawn on leaving debug room, step clear of the starting sled,
                //    spawn an overworld SupplyCrate ahead, and lift via authoritative FirstPersonView LocalGaze & words "lift".
                harness.Call(p =>
                {
                    p.ProbePlayer.ReturnFromSeparateSpace();
                    if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                    Vector3 startFeet = p.ProbePlayer.WorldFeetPosition;
                    double clearX = startFeet.X + 6d;
                    double clearZ = startFeet.Z;
                    float clearY = p.ProbeTerrain.GroundAt(clearX, clearZ);
                    p.ProbePlayer.Teleport(clearX, clearY, clearZ);
                });
                for (int i = 0; i < 20; i++) harness.Update();

                harness.Call(p =>
                {
                    Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                    double crateX = feet.X;
                    double crateZ = feet.Z - 1.5d;
                    float crateY = p.ProbeTerrain.GroundAt(crateX, crateZ);
                    p.ProbeThings.SpawnLooseObject(
                        persistedCrateId,
                        WorldContainerKind.SupplyCrate,
                        crateX, crateY, crateZ,
                        initialItems: [new SavedWorldItem(ItemCatalog.Ration.Code, 2)]);
                    Vector3 crateCentreLocal = p.ProbeFrame.ToLocal(crateX, crateY + 0.35d, crateZ);
                    Vector3 toCrate = Vector3.Normalize(crateCentreLocal - p.ProbePlayer.LocalGaze.Eyes);
                    double yawRad = Math.Atan2(toCrate.X, -toCrate.Z);
                    double pitchRad = Math.Asin(Math.Clamp(toCrate.Y, -0.99f, 0.99f));
                    p.ProbePlayer.LookTo(yawRad, pitchRad);
                });
                harness.Update();

                harness.Call(p =>
                {
                    string liftRes = p.ProbeActions.ExecuteWords("lift");
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        $"words 'lift' uses authoritative FirstPersonView LocalGaze to lift overworld crate ({liftRes})");
                    Check.Equal(Hands.Both, p.ProbeThings.PlayerOccupiedCarryHands,
                        "carrying overworld SupplyCrate occupies Both hands");
                });
                for (int i = 0; i < 6; i++) harness.Update();

                // 3. CarryAcross across EnterDebugRoom (overworld -> CarryHall) and ReturnFromSeparateSpace!
                harness.Call(p =>
                {
                    p.ProbePlayer.EnterDebugRoom(CarryHall);
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 6; i++) harness.Update();
                harness.Call(p =>
                {
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "PlayerController.SpaceChanged -> CarryAcrossToCurrentSpace keeps crate held inside debug room (#13267)");
                    Check.That(p.ProbeThings.TryGetContainerInfo(persistedCrateId, out WorldThingsModule.WorldContainerInfo info)
                        && info.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2),
                        "carried crate retains its contents after entering debug room");
                });

                harness.Call(p => p.ProbePlayer.ReturnFromSeparateSpace());
                for (int i = 0; i < 6; i++) harness.Update();
                harness.Call(p =>
                {
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "ReturnFromSeparateSpace carries held crate back into overworld (#13267)");
                    Check.That(p.ProbeFlushExpeditionSaves(), "ProbeFlushExpeditionSaves persists carried WorldCarrying state");
                });
            }

            // 4. Reload full CraftSurviveProduct from saveDir -> overworld SupplyCrate resumes Carried & retains contents!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                reloaded.Update();
                reloaded.Call(p =>
                {
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "reloaded CraftSurviveProduct resumes carrying persisted SupplyCrate (#13267)");
                    Check.That(p.ProbeThings.TryGetContainerInfo(persistedCrateId, out WorldThingsModule.WorldContainerInfo restoredInfo)
                        && restoredInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2),
                        "reloaded CraftSurviveProduct preserves SupplyCrate contents");
                });
            }
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }
}
