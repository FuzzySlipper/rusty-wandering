using System.Diagnostics;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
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

                // 3. Failed crossing rollback + atomic CarryAcross across EnterDebugRoom (overworld -> CarryHall) and ReturnFromSeparateSpace (#13267, #13416)!
                Vector3 departureOverworldFeet = Vector3.Zero;
                harness.Call(p =>
                {
                    departureOverworldFeet = p.ProbePlayer.WorldFeetPosition;
                    Check.That(p.ProbeLocations is { HasLivePlayerBody: true, IsPlayerInApartPlace: false },
                        "WorldLocations reports live resident body on outermost ground before entering CarryHall (#13416)");

                    // 3a. Refused crossing and NoRoom rollback keep crate held in overworld & return stack empty.
                    p.ProbePlayer.SeparateSpaceRefuseOverride = _ => "Door is barred.";
                    Check.That(!p.ProbePlayer.EnterDebugRoom(CarryHall), "refused EnterDebugRoom fails cleanly (#13416)");
                    Check.That(!p.ProbePlayer.InSeparateSpace && p.ProbeLocations!.Crossings.Returns.Count == 0,
                        "refused EnterDebugRoom leaves player in overworld with empty return stack (#13416)");
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "refused EnterDebugRoom keeps SupplyCrate intact in overworld (#13416)");

                    p.ProbePlayer.SeparateSpaceRefuseOverride = null;
                    p.ProbePlayer.SeparateSpaceRoomOverride = (_, _, _) => null;
                    Check.That(!p.ProbePlayer.EnterDebugRoom(CarryHall), "NoRoom EnterDebugRoom fails cleanly (#13416)");
                    Check.That(!p.ProbePlayer.InSeparateSpace && p.ProbeLocations!.Crossings.Returns.Count == 0,
                        "NoRoom EnterDebugRoom leaves player in overworld with empty return stack (#13416)");
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "NoRoom EnterDebugRoom keeps SupplyCrate intact in overworld (#13416)");

                    // 3b. Clear overrides -> atomic crossing enters CarryHall and moves crate inside ICrossingRules.Moved!
                    p.ProbePlayer.SeparateSpaceRoomOverride = null;
                    Check.That(p.ProbePlayer.EnterDebugRoom(CarryHall), "EnterDebugRoom succeeds via Crossings (#13416)");
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 6; i++) harness.Update();
                harness.Call(p =>
                {
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "ICrossingRules.Moved -> CarryAcrossOnCrossing keeps crate held inside debug room (#13267, #13416)");
                    Check.That(p.ProbeLocations is { IsPlayerInApartPlace: true, PlayerReturnSpot: RustyWorlds.Actors.Spot ret }
                        && Vector3.Distance(ret.Feet, departureOverworldFeet) < 0.25f,
                        "Locations.ReturnSpot records exact overworld departure spot (#13416)");
                    Check.That(p.ProbeThings.Carrying.TryGetPose(persistedCrateId, out RustyWorlds.Handling.CarryPose roomPose)
                        && roomPose.Spot.Place == $"room:{CarryHall.Id}",
                        $"carried crate immediately uses concrete apart place name ({roomPose.Spot.Place}, #13416)");
                    Check.That(p.ProbeThings.TryGetContainerInfo(persistedCrateId, out WorldThingsModule.WorldContainerInfo info)
                        && info.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2),
                        "carried crate retains its contents after entering debug room");

                    // 3c. Failed return (NoRoom) keeps debug room alive, crate held inside, and return stack intact!
                    p.ProbePlayer.SeparateSpaceRoomOverride = (_, _, _) => null;
                    p.ProbePlayer.ReturnFromSeparateSpace();
                    Check.That(p.ProbePlayer.InSeparateSpace && p.ProbePlayer.ActiveDebugRoom is not null,
                        "NoRoom ReturnFromSeparateSpace keeps player and debug room session alive (#13416)");
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "NoRoom ReturnFromSeparateSpace keeps crate held inside debug room (#13416)");
                    Check.Equal(1, p.ProbeLocations!.Crossings.Returns.Count,
                        "NoRoom ReturnFromSeparateSpace preserves return stack (#13416)");

                    // 3d. Clear override -> return moves crate back to overworld BEFORE old debug room unloads!
                    p.ProbePlayer.SeparateSpaceRoomOverride = null;
                    p.ProbePlayer.ReturnFromSeparateSpace();
                });
                for (int i = 0; i < 6; i++) harness.Update();
                harness.Call(p =>
                {
                    Check.That(p.ProbeLocations is { IsPlayerInApartPlace: false, Crossings.Returns.Count: 0 },
                        "ReturnFromSeparateSpace clears apart-place return stack (#13416)");
                    Check.Equal(persistedCrateId, p.ProbeThings.CarriedByPlayer,
                        "ReturnFromSeparateSpace carries held crate back into overworld before room closes (#13267, #13416)");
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

    /// <summary>
    /// Regression coverage for R13267-2 (Ready Weapon carry hand-occupancy guard preserving stowing and
    /// compatible one-handed draws) and R13267-4 (typed <c>lift</c> refusal propagation on heavy crate and busy hands).
    /// </summary>
    internal static void ReadyWeaponAndTypedLiftRefusals()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-carrying-refusals-").FullName;
        try
        {
            const string crateId = "crate:refusal-1";
            const string heavyId = "crate:heavy-refusal-1";
            const string parcelId = "parcel:refusal-1";

            using ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false);
            harness.Call(p =>
            {
                p.ProbePlayer.EnterDebugRoom(CarryHall);
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                Vector3 cratePos = room.ToSession(new Vector3(12f, 2f, 12.5f));
                Vector3 heavyPos = room.ToSession(new Vector3(9.5f, 2f, 12.5f));
                Vector3 parcelPos = room.ToSession(new Vector3(14.5f, 2f, 12.5f));
                p.ProbeThings.SpawnLooseObject(crateId, WorldContainerKind.SupplyCrate, cratePos.X, cratePos.Y, cratePos.Z, ephemeral: true);
                p.ProbeThings.SpawnLooseObject(heavyId, WorldContainerKind.HeavyCrate, heavyPos.X, heavyPos.Y, heavyPos.Z, ephemeral: true);
                p.ProbeThings.SpawnLooseObject(parcelId, WorldContainerKind.SmallParcel, parcelPos.X, parcelPos.Y, parcelPos.Z, ephemeral: true);
                p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
            });
            for (int i = 0; i < 10; i++) harness.Update();

            // 1. R13267-4 (busy hands): drawn Blade blocks typed "lift" on 2-hand SupplyCrate and records a Refusal, NOT Accept!
            harness.Call(p =>
            {
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(12f, 2f, 14f)));
                AimAt(p, room.ToSession(new Vector3(12f, 2.35f, 12.5f)));
            });
            harness.Update();
            harness.Call(p =>
            {
                long appliedBefore = p.ProbeActions.Applied;
                long refusedBefore = p.ProbeActions.Refused;
                string busyRes = p.ProbeActions.ExecuteWords("lift");
                Check.That(busyRes.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                    $"typed 'lift' with busy hands returns 'refused:' ({busyRes})");
                Check.That(busyRes.Contains("hands", StringComparison.OrdinalIgnoreCase),
                    $"typed 'lift' busy-hands refusal explains hand conflict ({busyRes})");
                Check.Equal(refusedBefore + 1, p.ProbeActions.Refused, "typed 'lift' busy-hands refusal increments Refused");
                Check.Equal(appliedBefore, p.ProbeActions.Applied, "typed 'lift' busy-hands refusal does not call Accept");
                Check.That(!p.ProbeThings.IsCarryingPlayer, "busy-hands refused lift leaves crate uncarried");
            });

            // 2. R13267-4 (heavy crate): stowed hands aimed at HeavyCrate refuses typed "lift" AND "lift <id>" cleanly!
            harness.Call(p =>
            {
                p.ProbeCombat.ToggleWeaponReady(); // stow Blade
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(9.5f, 2f, 14f)));
                AimAt(p, room.ToSession(new Vector3(9.5f, 2.35f, 12.5f)));
            });
            for (int i = 0; i < 20; i++) harness.Update();
            harness.Call(p =>
            {
                long appliedBefore = p.ProbeActions.Applied;
                long refusedBefore = p.ProbeActions.Refused;
                string heavyRes = p.ProbeActions.ExecuteWords("lift");
                Check.That(heavyRes.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                    $"typed 'lift' on HeavyCrate returns 'refused:' ({heavyRes})");
                Check.That(heavyRes.Contains(CarryableCatalog.TooHeavyMessage, StringComparison.Ordinal),
                    $"typed 'lift' on HeavyCrate preserves too-heavy message ({heavyRes})");
                Check.Equal(refusedBefore + 1, p.ProbeActions.Refused, "typed 'lift' on HeavyCrate increments Refused");
                Check.Equal(appliedBefore, p.ProbeActions.Applied, "typed 'lift' on HeavyCrate does not call Accept");
                Check.That(!p.ProbeThings.IsCarryingPlayer, "heavy-crate refused lift leaves crate uncarried");

                long appliedBeforeId = p.ProbeActions.Applied;
                long refusedBeforeId = p.ProbeActions.Refused;
                string heavyById = p.ProbeActions.ExecuteWords($"lift {heavyId}");
                Check.That(heavyById.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                    $"typed 'lift <heavyId>' returns 'refused:' ({heavyById})");
                Check.Equal(refusedBeforeId + 1, p.ProbeActions.Refused, "typed 'lift <heavyId>' increments Refused");
                Check.Equal(appliedBeforeId, p.ProbeActions.Applied, "typed 'lift <heavyId>' does not call Accept");
            });

            // 3. R13267-2 (2-hand crate blocks Ready Weapon across KeyV, UI claim, words, ToggleWeaponReady, and command):
            harness.Call(p =>
            {
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(12f, 2f, 14f)));
                AimAt(p, room.ToSession(new Vector3(12f, 2.35f, 12.5f)));
            });
            harness.Update();
            harness.Call(p =>
            {
                string lifted = p.ProbeActions.ExecuteWords("lift");
                Check.That(!lifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted 2-hand crate ({lifted})");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "carrying 2-hand SupplyCrate");
                Check.Equal(Hands.Both, p.ProbeThings.PlayerOccupiedCarryHands, "SupplyCrate occupies Both hands");
                Check.That(p.ProbeCombat.IsRightStowed && !p.ProbeCombat.WeaponReady, "Blade begins stowed before Ready Weapon checks");
            });

            // 3a. Physical KeyV press while carrying 2-hand crate MUST stay stowed!
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released));
            for (int i = 0; i < 6; i++) harness.Update();
            harness.Call(p =>
            {
                Check.That(p.ProbeCombat.IsRightStowed && !p.ProbeCombat.WeaponReady,
                    "KeyV Ready Weapon refuses drawing Blade into hands occupied by 2-hand SupplyCrate");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "2-hand SupplyCrate remains held after refused KeyV");
            });

            // 3b. Command Radial UI action ready-weapon MUST refuse and stay stowed!
            long uiRefusedBefore = 0;
            harness.Call(p => uiRefusedBefore = p.ProbeActions.Refused);
            harness.Update(InputEvents.UiAction("{\"action\":\"ready-weapon\"}"));
            harness.Call(p =>
            {
                Check.Equal(uiRefusedBefore + 1, p.ProbeActions.Refused, "UI ready-weapon claim increments Refused while carrying 2-hand crate");
                Check.That(p.ProbeCombat.IsRightStowed && !p.ProbeCombat.WeaponReady, "UI ready-weapon leaves Blade stowed");
            });

            // 3c. Words ready-weapon, direct ToggleWeaponReady, and SetReadyFromCommand("on") MUST all refuse!
            harness.Call(p =>
            {
                long wordsApplied = p.ProbeActions.Applied;
                long wordsRefused = p.ProbeActions.Refused;
                string wordsRes = p.ProbeActions.ExecuteWords("ready-weapon");
                Check.That(wordsRes.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"words 'ready-weapon' refused ({wordsRes})");
                Check.Equal(wordsRefused + 1, p.ProbeActions.Refused, "words 'ready-weapon' increments Refused");
                Check.Equal(wordsApplied, p.ProbeActions.Applied, "words 'ready-weapon' does not call Accept");
                Check.That(!p.ProbeCombat.ToggleWeaponReady(), "direct ToggleWeaponReady() returns false while carrying 2-hand crate");
                string cmdRes = p.ProbeCombat.SetReadyFromCommand("on");
                Check.That(cmdRes.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"SetReadyFromCommand('on') refused ({cmdRes})");
                Check.That(p.ProbeCombat.IsRightStowed && !p.ProbeCombat.WeaponReady, "Blade stays stowed across all draw paths");

                // Release crate -> KeyV now draws Blade cleanly!
                Check.That(p.ProbeThings.ReleaseCarried().Succeeded, "released SupplyCrate");
            });
            for (int i = 0; i < 6; i++) harness.Update();

            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released));
            for (int i = 0; i < 16; i++) harness.Update();
            harness.Call(p =>
            {
                Check.That(p.ProbeCombat.WeaponReady && !p.ProbeCombat.IsRightStowed,
                    "KeyV draws Blade cleanly once 2-hand SupplyCrate is released");
            });

            // 4. R13267-2 (compatible 1-hand use + stowing): Blade in Right + SmallParcel in Left allows stowing AND re-drawing 1-hand Blade,
            //    while refusing drawing a 2-hand Spear into the occupied Left hand!
            harness.Call(p =>
            {
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(14.5f, 2f, 14f)));
                AimAt(p, room.ToSession(new Vector3(14.5f, 2.15f, 12.5f)));
            });
            harness.Update();
            harness.Call(p =>
            {
                string liftedParcel = p.ProbeActions.ExecuteWords("lift");
                Check.That(!liftedParcel.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted SmallParcel in Left hand ({liftedParcel})");
                Check.Equal(parcelId, p.ProbeThings.CarriedByPlayer, "carrying SmallParcel");
                Check.Equal(Hands.Left, p.ProbeThings.PlayerOccupiedCarryHands, "SmallParcel occupies Left hand while Blade is drawn in Right");
            });

            // Stow Blade while carrying SmallParcel in Left hand -> MUST SUCCEED!
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released));
            for (int i = 0; i < 16; i++) harness.Update();
            harness.Call(p =>
            {
                Check.That(p.ProbeCombat.IsRightStowed && !p.ProbeCombat.WeaponReady,
                    "KeyV still stows drawn Blade cleanly while carrying SmallParcel in Left hand");
                Check.Equal(Hands.Left, p.ProbeThings.PlayerOccupiedCarryHands, "SmallParcel stays held in Left hand after stowing Blade");
            });

            // Re-draw 1-hand Blade into free Right hand while SmallParcel occupies Left hand -> MUST SUCCEED!
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released));
            for (int i = 0; i < 16; i++) harness.Update();
            harness.Call(p =>
            {
                Check.That(p.ProbeCombat.WeaponReady && !p.ProbeCombat.IsRightStowed,
                    "KeyV draws 1-hand Blade into free Right hand while SmallParcel occupies Left hand");
                // Stow Blade, switch to 2-hand Spear (kept stowed), and verify Ready Weapon refuses drawing Spear while Left carries SmallParcel!
                Check.That(p.ProbeCombat.ToggleWeaponReady(), "stowed Blade before testing 2-hand Spear draw guard");
                p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.SpearId);
            });
            for (int i = 0; i < 16; i++) harness.Update();
            harness.Call(p =>
            {
                Check.That(p.ProbeCombat.IsRightStowed, "selecting 2-hand Spear while Left carries SmallParcel keeps Spear stowed");
                Check.That(!p.ProbeCombat.ToggleWeaponReady(),
                    "ToggleWeaponReady refuses drawing 2-hand Spear while Left hand carries SmallParcel");
                Check.That(p.ProbeCombat.IsRightStowed, "2-hand Spear stays stowed after refused Ready Weapon");
            });
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }

    /// <summary>
    /// Regression coverage for R13267-3: lifting a loaded, owned overworld crate containing a followed named item,
    /// entering a separate space, flushing expedition saves BEFORE returning, and reloading into a fresh
    /// <see cref="ProductHarness"/> restores one intact held crate with contents, owner, and followed history at
    /// the overworld continuation location without leaking unheld separate-space objects.
    /// </summary>
    internal static void SeparateSpaceSaveAndReloadBeforeReturning()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-carrying-sep-save-").FullName;
        try
        {
            const string crateId = "crate:sep-save-1";
            const string hallEphemeralId = "crate:hall-ephemeral-only";
            const string shopOwner = "town:Port Lee/provisioner";
            const string followedName = "Charter satchel";
            Vector3 expectedReturnFeet = default;

            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                harness.Call(p =>
                {
                    if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                    Vector3 startFeet = p.ProbePlayer.WorldFeetPosition;
                    double clearX = startFeet.X + 7d;
                    double clearZ = startFeet.Z;
                    float clearY = p.ProbeTerrain.GroundAt(clearX, clearZ);
                    p.ProbePlayer.Teleport(clearX, clearY, clearZ);
                });
                for (int i = 0; i < 20; i++) harness.Update();

                harness.Call(p =>
                {
                    Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                    expectedReturnFeet = feet;
                    double crateX = feet.X;
                    double crateZ = feet.Z - 1.5d;
                    float crateY = p.ProbeTerrain.GroundAt(crateX, crateZ);

                    p.ProbeThings.SpawnLooseObject(
                        crateId,
                        WorldContainerKind.SupplyCrate,
                        crateX, crateY, crateZ,
                        initialItems:
                        [
                            new SavedWorldItem(ItemCatalog.Ration.Code, 2),
                            new SavedWorldItem(ItemCatalog.Bandage.Code, 3),
                        ],
                        ownerGroup: shopOwner);

                    Check.That(p.ProbeHoldings.AddFollowedItem(
                        ItemCatalog.MapCase,
                        followedName,
                        new Cause("issued", p.ProbeHoldings.Provenance.PlayerActor)),
                        "added followed MapCase before stowing into overworld crate");
                    int packSlot = p.ProbeHoldings.Held()
                        .Single(s => p.ProbeHoldings.FollowedNameOfSlot(s.Slot) == followedName).Slot;
                    Check.Equal(1, p.ProbeThings.TransferToContainer(crateId, packSlot, ItemCatalog.MapCase, 1).Moved,
                        "transferred followed Charter satchel into overworld SupplyCrate");

                    AimAt(p, p.ProbeFrame.ToLocal(crateX, crateY + 0.35d, crateZ));
                });
                harness.Update();

                harness.Call(p =>
                {
                    string lifted = p.ProbeActions.ExecuteWords("lift");
                    Check.That(!lifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted loaded overworld crate ({lifted})");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "holding loaded overworld crate before entering CarryHall");
                    expectedReturnFeet = p.ProbePlayer.WorldFeetPosition;
                });
                for (int i = 0; i < 6; i++) harness.Update();

                // Enter separate space (CarryHall), also spawn an unheld ephemeral crate inside CarryHall,
                // then flush expedition saves BEFORE returning!
                harness.Call(p =>
                {
                    p.ProbePlayer.EnterDebugRoom(CarryHall);
                    DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                    Vector3 sepPos = room.ToSession(new Vector3(10f, 2f, 12.5f));
                    p.ProbeThings.SpawnLooseObject(hallEphemeralId, WorldContainerKind.SupplyCrate, sepPos.X, sepPos.Y, sepPos.Z, ephemeral: true);
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 6; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(p.ProbePlayer.InSeparateSpace, "player is inside CarryHall when flushing saves");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "loaded crate stays held inside CarryHall");
                    Check.That(p.ProbeCombat.IsRightStowed, "entering CarryHall while carrying 2-hand crate keeps weapon stowed");
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "FlushExpeditionSaves succeeds while holding overworld crate inside separate space");
                });
                // Deliberately dispose WITHOUT returning to overworld!
            }

            // Reload fresh ProductHarness -> player resumes at overworld continuation spot holding the single intact crate!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                for (int i = 0; i < 15; i++) reloaded.Update();
                reloaded.Call(p =>
                {
                    Check.That(!p.ProbePlayer.InSeparateSpace, "reloaded session resumes in overworld at continuation spot");
                    Check.That(Vector3.Distance(p.ProbePlayer.WorldFeetPosition, expectedReturnFeet) < 1.5f,
                        $"reloaded player stands at overworld continuation spot (got {p.ProbePlayer.WorldFeetPosition}, expected {expectedReturnFeet})");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer,
                        "reloaded session restores held overworld crate saved while inside separate space (#13267 R13267-3)");
                    Check.Equal(Hands.Both, p.ProbeThings.PlayerOccupiedCarryHands,
                        "restored carried crate still occupies Both hands");

                    CarryState owState = p.ProbeThings.Carrying.Read();
                    Check.Equal(1, owState.Objects.Count(o => o.Id == crateId),
                        "reloaded overworld Carrying holds exactly one entry for the carried crate (no duplication)");
                    Check.That(!owState.Objects.Any(o => o.Id == hallEphemeralId)
                        && !p.ProbeThings.TryGetContainerInfo(hallEphemeralId, out _),
                        "unheld ephemeral separate-space crate is never leaked into overworld save");

                    Check.That(p.ProbeThings.TryGetContainerInfo(crateId, out WorldThingsModule.WorldContainerInfo info)
                        && info.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2)
                        && info.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 3)
                        && info.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                        "reloaded crate preserves all contents (Rations, Bandages, and MapCase)");
                    Check.That(p.ProbeThings.Ownership.Of(crateId) is Owner owner && !owner.IsNobody && owner.Group == shopOwner,
                        "reloaded crate preserves Belongs owner");
                    Check.That(p.ProbeThings.SnapshotFollowedContainerItems(crateId).Any(f => f.Name == followedName),
                        "reloaded crate preserves followed Charter satchel binding");
                    Check.That(p.ProbeHoldings.Histories.Of(followedName) is { IsOver: false },
                        "followed Charter satchel history stays live after separate-space save/reload");

                    Check.That(p.ProbeThings.ReleaseCarried().Succeeded, "reloaded carried crate can be released cleanly");
                });
            }
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }

    /// <summary>
    /// Regression coverage for R13267-5 (closing R13267-3): putting a carried overworld crate down inside a
    /// separate space, flushing expedition saves (clearing both dirty flags while omitting the unheld crate),
    /// then re-lifting via <see cref="RustyWorlds.Handling.Carryable"/> (<c>ExecuteWords("lift")</c>) MUST mark
    /// both <see cref="WorldThingsModule"/> and <see cref="WanderingCarrying"/> unsaved so a subsequent
    /// <see cref="CraftSurviveProduct.ProbeFlushExpeditionSaves"/> persists the re-lifted crate without any
    /// unrelated mutations—and symmetrically putting down via <c>ExecuteWords("put down")</c> after a clean
    /// held flush marks both unsaved and removes the crate from disk on reload.
    /// </summary>
    internal static void SeparateSpacePutDownAndReliftFlushBeforeReturning()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-carrying-sep-relift-").FullName;
        try
        {
            const string crateId = "crate:sep-relift-1";
            const string shopOwner = "town:Port Lee/provisioner";
            const string followedName = "Charter satchel";
            Vector3 expectedReturnFeet = default;

            // 1. Lift loaded owned overworld crate with followed Charter satchel, enter CarryHall, put down,
            //    flush #1 (omits unheld crate & clears dirty flags), re-lift via ExecuteWords("lift"),
            //    flush #2 with no unrelated mutations, and dispose WITHOUT returning to overworld!
            using (ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                harness.Call(p =>
                {
                    if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                    Vector3 startFeet = p.ProbePlayer.WorldFeetPosition;
                    double clearX = startFeet.X + 7d;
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
                        crateId,
                        WorldContainerKind.SupplyCrate,
                        crateX, crateY, crateZ,
                        initialItems:
                        [
                            new SavedWorldItem(ItemCatalog.Ration.Code, 2),
                            new SavedWorldItem(ItemCatalog.Bandage.Code, 3),
                        ],
                        ownerGroup: shopOwner);

                    Check.That(p.ProbeHoldings.AddFollowedItem(
                        ItemCatalog.MapCase,
                        followedName,
                        new Cause("issued", p.ProbeHoldings.Provenance.PlayerActor)),
                        "added followed MapCase before stowing into overworld crate");
                    int packSlot = p.ProbeHoldings.Held()
                        .Single(s => p.ProbeHoldings.FollowedNameOfSlot(s.Slot) == followedName).Slot;
                    Check.Equal(1, p.ProbeThings.TransferToContainer(crateId, packSlot, ItemCatalog.MapCase, 1).Moved,
                        "transferred followed Charter satchel into overworld SupplyCrate");

                    AimAt(p, p.ProbeFrame.ToLocal(crateX, crateY + 0.35d, crateZ));
                });
                harness.Update();

                harness.Call(p =>
                {
                    string lifted = p.ProbeActions.ExecuteWords("lift");
                    Check.That(!lifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted loaded overworld crate ({lifted})");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "holding loaded overworld crate before entering CarryHall");
                    expectedReturnFeet = p.ProbePlayer.WorldFeetPosition;
                });
                for (int i = 0; i < 6; i++) harness.Update();

                harness.Call(p =>
                {
                    p.ProbePlayer.EnterDebugRoom(CarryHall);
                    p.ProbePlayer.LookTo(0d, -0.50d);
                });
                for (int i = 0; i < 6; i++) harness.Update();

                // Put the carried crate down inside CarryHall via CarryActions ("put down"), let settle, and flush #1.
                harness.Call(p =>
                {
                    Check.That(p.ProbePlayer.InSeparateSpace, "player is inside CarryHall before putting crate down");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "loaded crate stays held on CarryHall entry");
                    string putDown = p.ProbeActions.ExecuteWords("put down");
                    Check.That(!putDown.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                        $"put down crate inside CarryHall via words ({putDown})");
                    Check.That(p.ProbeThings.CarriedByPlayer is null, "player is no longer carrying crate after put down");
                });
                for (int i = 0; i < 12; i++) harness.Update();

                harness.Call(p =>
                {
                    Check.That(p.ProbeFlushExpeditionSaves(), "first FlushExpeditionSaves after put-down succeeds");
                    Check.That(!p.ProbeThings.Unsaved && !p.ProbeThings.Carrying.Unsaved,
                        "first flush clears both WorldThings and WanderingCarrying dirty flags");
                    Check.That(!p.ProbeThings.BuildSnapshot().Containers.Any(c => c.Id == crateId)
                        && !p.ProbeThings.Carrying.Read().Objects.Any(o => o.Id == crateId),
                        "unheld crate inside CarryHall is absent from overworld snapshots after first flush");

                    Check.That(p.ProbeThings.Carrying.TryGetPose(crateId, out CarryPose settledPose, preferSeparate: true),
                        "settled crate pose is still tracked in CarryHall");
                    AimAt(p, settledPose.Spot.Feet + (Vector3.UnitY * 0.35f));
                });
                harness.Update();

                // Re-lift via Uses/Carryable ("lift") directly after clean flush with ZERO unrelated world mutations!
                harness.Call(p =>
                {
                    string relifted = p.ProbeActions.ExecuteWords("lift");
                    Check.That(!relifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                        $"re-lifted crate inside CarryHall via ExecuteWords(\"lift\") ({relifted})");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "player is carrying crate again inside CarryHall");
                    Check.That(p.ProbeThings.Unsaved && p.ProbeThings.Carrying.Unsaved,
                        "re-lifting crate inside CarryHall via ExecuteWords(\"lift\") marks both WorldThings and WanderingCarrying unsaved (#13267 R13267-5)");
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "second FlushExpeditionSaves after separate-space re-lift succeeds");
                    Check.That(!p.ProbeThings.Unsaved && !p.ProbeThings.Carrying.Unsaved,
                        "second flush clears both dirty flags after saving re-lifted crate");
                });
                // Deliberately dispose WITHOUT returning to overworld!
            }

            // 2. Reload fresh ProductHarness -> re-lifted crate MUST be restored intact at continuation spot!
            //    Then re-enter CarryHall, flush while held, put down via ExecuteWords("put down"), flush, and dispose!
            using (ProductHarness reloaded = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                for (int i = 0; i < 15; i++) reloaded.Update();
                reloaded.Call(p =>
                {
                    Check.That(!p.ProbePlayer.InSeparateSpace, "reloaded session resumes in overworld at continuation spot");
                    Check.That(Vector3.Distance(p.ProbePlayer.WorldFeetPosition, expectedReturnFeet) < 1.5f,
                        $"reloaded player stands at overworld continuation spot (got {p.ProbePlayer.WorldFeetPosition}, expected {expectedReturnFeet})");
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer,
                        "re-lifted crate flushed inside CarryHall before returning is restored on reload (#13267 R13267-5)");
                    Check.Equal(Hands.Both, p.ProbeThings.PlayerOccupiedCarryHands,
                        "restored re-lifted crate still occupies Both hands");

                    CarryState owState = p.ProbeThings.Carrying.Read();
                    Check.Equal(1, owState.Objects.Count(o => o.Id == crateId),
                        "reloaded overworld Carrying holds exactly one entry for the re-lifted crate");
                    Check.That(p.ProbeThings.TryGetContainerInfo(crateId, out WorldThingsModule.WorldContainerInfo info)
                        && info.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2)
                        && info.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 3)
                        && info.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                        "reloaded re-lifted crate preserves all contents (Rations, Bandages, MapCase)");
                    Check.That(p.ProbeThings.Ownership.Of(crateId) is Owner owner && !owner.IsNobody && owner.Group == shopOwner,
                        "reloaded re-lifted crate preserves Belongs owner");
                    Check.That(p.ProbeThings.SnapshotFollowedContainerItems(crateId).Any(f => f.Name == followedName),
                        "reloaded re-lifted crate preserves followed Charter satchel binding");
                    Check.That(p.ProbeHoldings.Histories.Of(followedName) is { IsOver: false },
                        "followed Charter satchel history stays live after separate-space put-down + re-lift reload");

                    // Now verify the symmetric transition: enter CarryHall holding crate -> flush clean -> put down via words -> flush!
                    p.ProbePlayer.EnterDebugRoom(CarryHall);
                    p.ProbePlayer.LookTo(0d, -0.50d);
                });
                for (int i = 0; i < 6; i++) reloaded.Update();

                reloaded.Call(p =>
                {
                    Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "holding restored crate on CarryHall re-entry");
                    Check.That(p.ProbeFlushExpeditionSaves(), "flush while held inside CarryHall succeeds");
                    Check.That(!p.ProbeThings.Unsaved && !p.ProbeThings.Carrying.Unsaved,
                        "held flush clears both dirty flags before put-down");

                    string putDownAgain = p.ProbeActions.ExecuteWords("put down");
                    Check.That(!putDownAgain.StartsWith("refused:", StringComparison.OrdinalIgnoreCase),
                        $"put down crate after clean held flush via CarryActions ({putDownAgain})");
                    Check.That(p.ProbeThings.CarriedByPlayer is null, "player released crate on second put-down");
                    Check.That(p.ProbeThings.Unsaved && p.ProbeThings.Carrying.Unsaved,
                        "putting down carried crate inside CarryHall via CarryActions marks both WorldThings and WanderingCarrying unsaved (#13267 R13267-5)");
                    Check.That(p.ProbeFlushExpeditionSaves(), "flush after CarryActions put-down succeeds");
                    Check.That(!p.ProbeThings.Unsaved && !p.ProbeThings.Carrying.Unsaved,
                        "put-down flush clears both dirty flags");
                });
                // Deliberately dispose WITHOUT returning to overworld!
            }

            // 3. Reload a third time -> crate put down and flushed inside CarryHall must NOT ghost back into the player's hands!
            using (ProductHarness afterDrop = new(persistenceFolder: saveDir, enterClimbHall: false))
            {
                for (int i = 0; i < 15; i++) afterDrop.Update();
                afterDrop.Call(p =>
                {
                    Check.That(p.ProbeThings.CarriedByPlayer is null,
                        "putting crate down via CarryActions and flushing removes held crate on reload (no stale carried ghost)");
                    Check.That(!p.ProbeThings.Carrying.Read().Objects.Any(o => o.Id == crateId)
                        && !p.ProbeThings.TryGetContainerInfo(crateId, out _),
                        "dropped separate-space crate is absent from both overworld Carrying and WorldThings on reload");
                });
            }
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }

    /// <summary>
    /// Regression coverage for R13267-1: carrying an overworld loose keg into a live <see cref="DungeonModule"/>
    /// dungeon binds the object's <see cref="Spot.Place"/> to <c>dungeon:&lt;name&gt;</c> (never fallback
    /// <c>"separate"</c>) so throwing it inside the dungeon hits a dungeon creature through <see cref="Harm.Hurt"/>.
    /// </summary>
    internal static void DungeonCarryPlaceAndThrowHit()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-carrying-dungeon-").FullName;
        try
        {
            const string kegId = "keg:into-dungeon-1";
            using ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: 2048);

            // 1. Locate nearest dungeon entrance POI and teleport player there.
            PoiSite entrance = default;
            bool foundEntrance = false;
            harness.Call(p =>
            {
                if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                Vector3 start = p.ProbePlayer.WorldFeetPosition;
                List<PoiSite> sites = [];
                foreach (long radius in new long[] { 512, 1024, 2048, 4096 })
                {
                    sites.Clear();
                    p.ProbeTerrain.Recipe.Placement.CollectSitesNear((long)Math.Floor(start.X), (long)Math.Floor(start.Z), radius, sites);
                    PoiSite? closest = sites
                        .Where(s => s.Kind == PoiKind.DungeonEntrance)
                        .OrderBy(s => Math.Pow(s.X - start.X, 2) + Math.Pow(s.Z - start.Z, 2))
                        .Select(s => (PoiSite?)s)
                        .FirstOrDefault();
                    if (closest is PoiSite picked)
                    {
                        entrance = picked;
                        foundEntrance = true;
                        break;
                    }
                }
                Check.That(foundEntrance, "found a PoiKind.DungeonEntrance in world placement");
                double ex = entrance.X + 0.5d;
                double ez = entrance.Z + 0.5d;
                float ey = p.ProbeTerrain.GroundAt(ex, ez);
                p.ProbePlayer.Teleport(ex, ey, ez);
            });

            // Wait until terrain around the entrance is resident and player is settled.
            for (int i = 0; i < 160; i++)
            {
                harness.Update();
                bool ready = false;
                harness.Call(p =>
                {
                    Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                    ready = p.ProbeTerrain.IsResident(new Modules.Terrain.VoxelAddress(
                        (long)Math.Floor(feet.X), (long)Math.Floor(feet.Y), (long)Math.Floor(feet.Z)));
                });
                if (ready && i >= 12) break;
            }

            // 2. Spawn and lift an overworld 24 kg Keg in clear view at the dungeon entrance, then enter the live dungeon!
            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                Vector3 eye = p.ProbePlayer.LocalGaze.Eyes;
                double kx = feet.X;
                double kz = feet.Z - 1.2d;
                float ky = feet.Y;
                for (int dirIdx = 0; dirIdx < 8; dirIdx++)
                {
                    double angle = dirIdx * (Math.PI * 2d / 8d);
                    double cx = feet.X + (Math.Sin(angle) * 1.25d);
                    double cz = feet.Z - (Math.Cos(angle) * 1.25d);
                    float cy = p.ProbeTerrain.GroundAt(cx, cz);
                    if (MathF.Abs(cy - feet.Y) > 0.8f) continue;
                    Vector3 candidateCentre = p.ProbeFrame.ToLocal(cx, cy + 0.35d, cz);
                    if (!p.ProbeBarriers.Stops(Reaching.Hand, eye, candidateCentre))
                    {
                        kx = cx;
                        ky = cy;
                        kz = cz;
                        break;
                    }
                }
                p.ProbeThings.SpawnLooseObject(kegId, WorldContainerKind.Keg, kx, ky, kz);
                AimAt(p, p.ProbeFrame.ToLocal(kx, ky + 0.35d, kz));
            });
            harness.Update();
            harness.Call(p =>
            {
                string lifted = p.ProbeActions.ExecuteWords("lift");
                Check.That(!lifted.StartsWith("refused:", StringComparison.OrdinalIgnoreCase), $"lifted overworld Keg at dungeon entrance ({lifted})");
                Check.Equal(kegId, p.ProbeThings.CarriedByPlayer, "holding overworld Keg before entering dungeon");
                string entered = p.ProbeDungeons.Enter();
                Check.Equal(DungeonState.Loading, p.ProbeDungeons.State, $"DungeonModule.Enter started loading ({entered})");
            });

            // Pump updates until background dungeon generation and chunk load complete and player enters the dungeon.
            Stopwatch deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                harness.Update();
                DungeonState st = DungeonState.Outside;
                harness.Call(p => st = p.ProbeDungeons.State);
                if (st == DungeonState.Inside) break;
                if (st == DungeonState.Outside) break;
                Thread.Sleep(5);
            }

            // 3. Verify carried Keg has the concrete "dungeon:<name>" place (NOT fallback "separate") and hits a dungeon creature on throw!
            string dungeonPlace = string.Empty;
            ActorId creatureActorId = default;
            double creatureHpBefore = 0d;
            List<CarryImpact> dungeonImpacts = [];
            harness.Call(p =>
            {
                Check.Equal(DungeonState.Inside, p.ProbeDungeons.State, "entered live dungeon carrying overworld Keg");
                CreatureSpace? dungeonSpace = p.ProbeDungeons.CreatureSpace;
                Check.That(dungeonSpace is not null, "DungeonModule.CreatureSpace is live upon entry");
                dungeonPlace = p.ProbeActors.PlaceOf(dungeonSpace!);
                Check.That(dungeonPlace.StartsWith("dungeon:", StringComparison.Ordinal),
                    $"dungeon place uses 'dungeon:<name>' (got '{dungeonPlace}')");
                Check.Equal(kegId, p.ProbeThings.CarriedByPlayer, "overworld Keg stayed carried across dungeon entry");
                Check.That(p.ProbeThings.Carrying.TryGetPose(kegId, out CarryPose pose) && pose.Spot.Place == dungeonPlace,
                    $"carried Keg Spot.Place is '{dungeonPlace}' instead of fallback 'separate' (got '{pose.Spot.Place}')");

                // Find a clear horizontal direction inside the dungeon arrival room to place a passive dungeon hunter 2.1 m ahead.
                p.ProbeCreatures.SetSpacePassive(dungeonSpace!, passive: true);
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                Vector3 eye = p.ProbePlayer.LocalGaze.Eyes;
                Vector3 chosenDir = -Vector3.UnitZ;
                Vector3 targetFeet = feet + (chosenDir * 2.1f);
                bool foundClear = false;
                for (int stepIdx = 0; stepIdx < 16; stepIdx++)
                {
                    float angle = stepIdx * (MathF.PI * 2f / 16f);
                    Vector3 dir = new(MathF.Sin(angle), 0f, -MathF.Cos(angle));
                    Vector3 probeEnd = eye + (dir * 2.7f);
                    if (p.ProbeBarriers.Stops(Reaching.Blow, eye, probeEnd)) continue;
                    Vector3 candidateAt = feet + (dir * 2.1f);
                    float? floorY = dungeonSpace!.FloorBelow(candidateAt.X, candidateAt.Z, feet.Y + 0.5f, 1.5d);
                    if (floorY is float fy && MathF.Abs(fy - feet.Y) < 0.75f)
                    {
                        chosenDir = dir;
                        targetFeet = new Vector3(candidateAt.X, fy, candidateAt.Z);
                        foundClear = true;
                        break;
                    }
                }
                Check.That(foundClear, "found unobstructed floor line inside dungeon arrival room");

                string hunterKindId = p.ProbeWildlife.HunterKinds.First().Id;
                int spawned = p.ProbeCreatures.SpawnInSpace(dungeonSpace!, hunterKindId, targetFeet, count: 1, start: "idle");
                Check.Equal(1, spawned, $"spawned dungeon hunter '{hunterKindId}' inside {dungeonPlace}");

                // Locate spawned hunter's ActorId in GameActors.Roster at dungeonPlace.
                foreach (ActorId actorId in p.ProbeActors.Roster.Here)
                {
                    if (actorId == p.ProbeActors.Player) continue;
                    Standing standing = p.ProbeActors.Roster.StandingOf(actorId);
                    if (string.Equals(standing.Place, dungeonPlace, StringComparison.Ordinal))
                    {
                        creatureActorId = actorId;
                        if (p.ProbeActors.Roster.TryGet(actorId, out Actor? actor) && actor is not null)
                            creatureHpBefore = GameActors.HealthOf(actor).Current;
                        break;
                    }
                }
                Check.That(creatureActorId.Value != 0UL && creatureHpBefore > 0d,
                    $"located spawned dungeon creature actor in '{dungeonPlace}' (id={creatureActorId.Value}, hp={creatureHpBefore})");

                // Aim straight at the dungeon creature's torso and hook impact listener.
                Standing targetStanding = p.ProbeActors.Roster.StandingOf(creatureActorId);
                Vector3 targetTorso = targetStanding.Feet + (Vector3.UnitY * (targetStanding.Body.Height * 0.5f));
                AimAt(p, targetTorso);
                p.ProbeThings.OnCarryImpact += dungeonImpacts.Add;
            });

            // Let held Keg settle onto the throw line, then throw it straight at the dungeon creature!
            for (int i = 0; i < 6; i++) harness.Update();
            harness.Call(p =>
            {
                Standing targetStanding = p.ProbeActors.Roster.StandingOf(creatureActorId);
                Vector3 targetTorso = targetStanding.Feet + (Vector3.UnitY * (targetStanding.Body.Height * 0.5f));
                AimAt(p, targetTorso);
                CarryResult thrown = p.ProbeThings.ThrowCarried();
                Check.That(thrown.Succeeded, $"threw incoming overworld Keg inside dungeon ({thrown.WhyNot})");
                Check.That(p.ProbeThings.Carrying.TryGetPose(kegId, out CarryPose thrownPose)
                    && thrownPose.Spot.Place == dungeonPlace,
                    $"thrown Keg keeps '{dungeonPlace}' place in flight (got '{thrownPose.Spot.Place}')");
            });

            for (int i = 0; i < 45 && !dungeonImpacts.Any(imp => imp.HitActor == creatureActorId); i++)
                harness.Update();

            harness.Call(p =>
            {
                Check.That(dungeonImpacts.Any(imp => imp.Id == kegId && imp.HitActor == creatureActorId),
                    $"incoming overworld Keg thrown inside '{dungeonPlace}' hit dungeon creature (impacts={dungeonImpacts.Count})");
                double hpAfter = p.ProbeActors.Roster.TryGet(creatureActorId, out Actor? actor) && actor is not null
                    ? GameActors.HealthOf(actor).Current
                    : 0d;
                Fate fateAfter = p.ProbeActors.Ledger.FateOf(creatureActorId);
                Check.That(hpAfter < creatureHpBefore || fateAfter == Fate.Dead,
                    $"thrown Keg dealt harm to dungeon creature via Harm.Hurt (before={creatureHpBefore}, after={hpAfter}, fate={fateAfter})");
            });
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }

    /// <summary>
    /// Regression coverage for #13416 R13416-2: exiting a live dungeon via <c>craft.player.teleport</c>
    /// (<see cref="PlayerController.Teleport"/>) and <c>craft.player.goto</c>
    /// (<see cref="PlayerController.TeleportToGround"/>) while carrying a populated crate commits through
    /// <see cref="RustyWorlds.Places.Crossings"/> so the crate transfers into the overworld before the dungeon
    /// closes, the return stack clears, the player lands at the requested destination, and crossing failures
    /// preserve the dungeon session, return stack, and carried crate intact.
    /// </summary>
    internal static void DungeonTeleportWithHeldGoodsAndFailureRollback()
    {
        string saveDir = Directory.CreateTempSubdirectory("actions-dungeon-teleport-").FullName;
        try
        {
            const string crateId = "crate:dungeon-teleport-r13416";
            using ProductHarness harness = new(persistenceFolder: saveDir, enterClimbHall: false, worldMetres: 2048);

            // 1. Locate the nearest dungeon entrance, teleport there, and wait for ground residency.
            Vector2 entrancePos = Vector2.Zero;
            harness.Call(p =>
            {
                if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
                Vector3 origin = p.ProbePlayer.WorldFeetPosition;
                List<PoiSite> sites = [];
                p.ProbeTerrain.Recipe.Placement.CollectSitesNear((long)Math.Floor(origin.X), (long)Math.Floor(origin.Z), 4096L, sites);
                PoiSite entrance = sites
                    .Where(s => s.Kind == PoiKind.DungeonEntrance)
                    .OrderBy(s => Math.Pow(s.X - origin.X, 2) + Math.Pow(s.Z - origin.Z, 2))
                    .First();
                double ex = entrance.X + 0.5d;
                double ez = entrance.Z + 0.5d;
                entrancePos = new Vector2((float)ex, (float)ez);
                float ey = p.ProbeTerrain.GroundAt(ex, ez);
                p.ProbePlayer.Teleport(ex, ey, ez);
            });
            WaitForResidentFeet(harness);

            static void EnterLiveDungeon(ProductHarness h)
            {
                h.Call(p =>
                {
                    string entered = p.ProbeDungeons.Enter();
                    Check.Equal(DungeonState.Loading, p.ProbeDungeons.State, $"DungeonModule.Enter started loading ({entered})");
                });
                Stopwatch deadline = Stopwatch.StartNew();
                while (deadline.Elapsed < TimeSpan.FromSeconds(30))
                {
                    h.Update();
                    DungeonState st = DungeonState.Outside;
                    h.Call(p => st = p.ProbeDungeons.State);
                    if (st == DungeonState.Inside || st == DungeonState.Outside) break;
                    Thread.Sleep(5);
                }
                h.Call(p => Check.Equal(DungeonState.Inside, p.ProbeDungeons.State, "entered live dungeon"));
            }

            static void WaitForResidentFeet(ProductHarness h)
            {
                for (int i = 0; i < 160; i++)
                {
                    h.Update();
                    bool ready = false;
                    h.Call(p =>
                    {
                        Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                        ready = p.ProbeTerrain.IsResident(new Modules.Terrain.VoxelAddress(
                            (long)Math.Floor(feet.X), (long)Math.Floor(feet.Y), (long)Math.Floor(feet.Z)));
                    });
                    if (ready && i >= 12) break;
                }
            }

            // Pick a fitting overworld destination 10-20 m away from the dungeon entrance and wait for ground arrival readiness.
            double destX = entrancePos.X;
            double destZ = entrancePos.Y;
            double destY = 0d;
            double gotoDestX = entrancePos.X;
            double gotoDestZ = entrancePos.Y;
            string gotoRef = string.Empty;
            harness.Call(p =>
            {
                bool found = false;
                GridReference grid = GridReference.For(p.ProbeTerrain.Recipe.Configuration);
                for (int r = 10; r <= 24 && !found; r += 2)
                {
                    for (int dir = 0; dir < 8 && !found; dir++)
                    {
                        double angle = dir * (Math.PI * 2d / 8d);
                        double cx = entrancePos.X + (Math.Sin(angle) * r);
                        double cz = entrancePos.Y - (Math.Cos(angle) * r);
                        float cy = p.ProbeTerrain.GroundAt(cx, cz);
                        if (!p.ProbePlayer.CanTeleport(cx, cy + 1.0d, cz)) continue;
                        GridCell? cell = grid.CellAt(cx, cz, GridReference.ReadoutDigits);
                        if (cell is not GridCell gCell) continue;
                        (double gx, double gz) = grid.Centre(gCell);
                        float gy = p.ProbeTerrain.GroundAt(gx, gz);
                        if (!p.ProbePlayer.CanTeleport(gx, gy + 1.0d, gz)) continue;
                        destX = cx;
                        destY = cy + 1.0d;
                        destZ = cz;
                        gotoDestX = gx;
                        gotoDestZ = gz;
                        gotoRef = GridReference.Format(gCell);
                        found = true;
                    }
                }
                Check.That(found, "found fitting overworld teleport and goto destinations distinct from dungeon entrance");
                _ = p.ProbePlayer.ArrivalReady(destX, destZ);
                _ = p.ProbePlayer.ArrivalReady(gotoDestX, gotoDestZ);
            });
            for (int i = 0; i < 200; i++)
            {
                bool bothReady = false;
                harness.Call(p => bothReady = p.ProbePlayer.ArrivalReady(destX, destZ) && p.ProbePlayer.ArrivalReady(gotoDestX, gotoDestZ));
                if (bothReady) break;
                harness.Update();
                Thread.Sleep(5);
            }

            // 2. Enter the live dungeon, spawn a SupplyCrate with Ration x3 and Bandage x2 inside it, and lift it.
            EnterLiveDungeon(harness);
            harness.Call(p =>
            {
                Check.Equal(1, p.ProbeLocations!.Crossings.Returns.Count, "dungeon entry populated apart-place return stack");
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                p.ProbeThings.SpawnLooseObject(
                    crateId,
                    WorldContainerKind.SupplyCrate,
                    feet.X,
                    feet.Y,
                    feet.Z - 1.0d,
                    initialItems:
                    [
                        new SavedWorldItem(ItemCatalog.Ration.Code, 3),
                        new SavedWorldItem(ItemCatalog.Bandage.Code, 2),
                    ]);
                string lifted = p.ProbeThings.UseThing(crateId, Carryable.LiftVerb.Name);
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, $"lifted SupplyCrate inside dungeon ({lifted})");
                Check.That(p.ProbeThings.Carrying.Contains(crateId, inSeparate: true),
                    "carried SupplyCrate starts in separate dungeon carrying registry");
            });
            for (int i = 0; i < 4; i++) harness.Update();

            // 3. Failure rollback checks via craft.player.teleport & craft.player.goto:
            //    Refused crossing, NoRoom crossing, and out-of-bounds destination MUST keep dungeon, return stack, and crate intact!
            harness.Call(p =>
            {
                CraftDebugModule debug = new(() => p.ProbePlayer, () => string.Empty, () => p.ProbeTerrain, null!);

                // 3a. Refused crossing on craft.player.teleport
                p.ProbeDungeons.CrossingRefuseOverride = _ => "Dungeon ward bars teleport.";
                string refusedTeleport = debug.Teleport(destX, destY, destZ);
                Check.That(refusedTeleport.Contains("refused:", StringComparison.OrdinalIgnoreCase)
                    && refusedTeleport.Contains("Dungeon ward bars teleport", StringComparison.Ordinal),
                    $"refused craft.player.teleport reports crossing refusal ({refusedTeleport})");
                Check.Equal(DungeonState.Inside, p.ProbeDungeons.State, "refused teleport keeps dungeon state Inside");
                Check.That(p.ProbeDungeons.ActiveSpace is not null && p.ProbePlayer.InSeparateSpace,
                    "refused teleport preserves active dungeon session and player separate-space state");
                Check.Equal(1, p.ProbeLocations!.Crossings.Returns.Count, "refused teleport preserves apart-place return stack");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "refused teleport keeps SupplyCrate held in dungeon");
                Check.That(p.ProbeThings.TryGetContainerInfo(crateId, out WorldThingsModule.WorldContainerInfo refusedInfo)
                    && refusedInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 3)
                    && refusedInfo.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 2),
                    "refused teleport preserves crate contents");

                // 3b. NoRoom crossing on craft.player.goto
                p.ProbeDungeons.CrossingRefuseOverride = null;
                p.ProbeDungeons.CrossingRoomOverride = (_, _, _) => null;
                string noRoomGoto = debug.GoTo(gotoRef);
                Check.That(noRoomGoto.Contains("refused:", StringComparison.OrdinalIgnoreCase),
                    $"NoRoom craft.player.goto refuses cleanly ({noRoomGoto})");
                Check.Equal(DungeonState.Inside, p.ProbeDungeons.State, "NoRoom goto keeps dungeon state Inside");
                Check.That(p.ProbeDungeons.ActiveSpace is not null && p.ProbePlayer.InSeparateSpace,
                    "NoRoom goto preserves active dungeon session");
                Check.Equal(1, p.ProbeLocations.Crossings.Returns.Count, "NoRoom goto preserves apart-place return stack");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "NoRoom goto keeps SupplyCrate held in dungeon");

                // 3c. Out-of-bounds destination on Teleport
                p.ProbeDungeons.CrossingRoomOverride = null;
                double outOfBounds = p.ProbeTerrain.Recipe.Radius + 100d;
                Check.That(p.ProbePlayer.Teleport(outOfBounds, 10d, outOfBounds) is null,
                    "out-of-bounds Teleport returns null");
                Check.Equal(DungeonState.Inside, p.ProbeDungeons.State, "out-of-bounds Teleport preserves dungeon state Inside");
                Check.Equal(1, p.ProbeLocations.Crossings.Returns.Count, "out-of-bounds Teleport preserves return stack");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer, "out-of-bounds Teleport keeps SupplyCrate held");

                // 4. Valid craft.player.teleport out of dungeon with held SupplyCrate!
                string teleported = debug.Teleport(destX, destY, destZ);
                Check.That(teleported.StartsWith("player=", StringComparison.Ordinal),
                    $"craft.player.teleport succeeded out of dungeon ({teleported})");
            });

            // Pump several updates so DungeonModule.Update and GameActors.FollowPlayer run after teleport.
            for (int i = 0; i < 8; i++) harness.Update();

            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                float distToDest = Vector2.Distance(new Vector2(feet.X, feet.Z), new Vector2((float)destX, (float)destZ));
                Check.That(distToDest < 1.5f,
                    $"craft.player.teleport landed at requested overworld destination (dist={distToDest:F2}m, feet={feet})");
                Check.Equal(DungeonState.Outside, p.ProbeDungeons.State, "dungeon closed cleanly after atomic teleport crossing");
                Check.That(p.ProbeDungeons.ActiveSpace is null && !p.ProbePlayer.InSeparateSpace,
                    "player is in overworld and dungeon space is retired after teleport");
                Check.That(p.ProbeLocations is { IsPlayerInApartPlace: false, Crossings.Returns.Count: 0 },
                    "apart-place return stack is empty after dungeon teleport (#13416 R13416-2)");
                Check.Equal(crateId, p.ProbeThings.CarriedByPlayer,
                    "held SupplyCrate transferred atomically to overworld before dungeon closed (#13416 R13416-2)");
                bool hasOverworldPose = p.ProbeThings.Carrying.TryGetPose(crateId, out CarryPose owPose);
                Check.That(p.ProbeThings.Carrying.Contains(crateId, inSeparate: false)
                    && hasOverworldPose
                    && owPose.Spot.Place == WorldThingsModule.PlaceName,
                    $"carried SupplyCrate lives in overworld carrying registry with place '{WorldThingsModule.PlaceName}' (got '{owPose.Spot.Place}')");
                Check.That(p.ProbeThings.Things.TryGet(crateId, out Usable _),
                    "carried SupplyCrate transferred to overworld Things registry");
                Check.That(p.ProbeThings.TryGetContainerInfo(crateId, out WorldThingsModule.WorldContainerInfo owInfo)
                    && owInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 3)
                    && owInfo.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 2),
                    "carried SupplyCrate contents (3 rations, 2 bandages) survived dungeon teleport intact");
            });

            // 5. Return to the dungeon entrance, lift an overworld crate into the dungeon, and verify craft.player.goto (TeleportToGround)!
            const string gotoCrateId = "crate:dungeon-goto-r13416";
            harness.Call(p =>
            {
                _ = p.ProbeThings.ReleaseCarried();
                float ey = p.ProbeTerrain.GroundAt(entrancePos.X, entrancePos.Y);
                Check.That(p.ProbePlayer.Teleport(entrancePos.X, ey, entrancePos.Y) is not null, "returned to dungeon entrance");
            });
            WaitForResidentFeet(harness);
            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                double cx = feet.X;
                double cz = feet.Z - 1.0d;
                float cy = p.ProbeTerrain.GroundAt(cx, cz);
                p.ProbeThings.SpawnLooseObject(
                    gotoCrateId,
                    WorldContainerKind.SupplyCrate,
                    cx,
                    cy,
                    cz,
                    initialItems:
                    [
                        new SavedWorldItem(ItemCatalog.Ration.Code, 3),
                        new SavedWorldItem(ItemCatalog.Bandage.Code, 2),
                    ]);
                string lifted = p.ProbeThings.UseThing(gotoCrateId, Carryable.LiftVerb.Name);
                Check.Equal(gotoCrateId, p.ProbeThings.CarriedByPlayer, $"lifted overworld SupplyCrate before second dungeon entry ({lifted})");
                Check.That(p.ProbePlayer.ArrivalReady(gotoDestX, gotoDestZ), "goto target cell ground is resident");
            });
            EnterLiveDungeon(harness);

            harness.Call(p =>
            {
                Check.Equal(1, p.ProbeLocations!.Crossings.Returns.Count, "second dungeon entry populated return stack");
                Check.Equal(gotoCrateId, p.ProbeThings.CarriedByPlayer, "SupplyCrate carried back into dungeon before craft.player.goto");
                CraftDebugModule debug = new(() => p.ProbePlayer, () => string.Empty, () => p.ProbeTerrain, null!);
                string went = debug.GoTo(gotoRef);
                Check.That(went.StartsWith("grid=", StringComparison.Ordinal),
                    $"craft.player.goto succeeded out of dungeon ({went})");
            });

            for (int i = 0; i < 8; i++) harness.Update();

            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                float distToGoto = Vector2.Distance(new Vector2(feet.X, feet.Z), new Vector2((float)gotoDestX, (float)gotoDestZ));
                Check.That(distToGoto < 1.5f,
                    $"craft.player.goto landed at grid cell centre (dist={distToGoto:F2}m, feet={feet})");
                Check.Equal(DungeonState.Outside, p.ProbeDungeons.State, "dungeon closed cleanly after craft.player.goto");
                Check.That(p.ProbeLocations is { IsPlayerInApartPlace: false, Crossings.Returns.Count: 0 },
                    "apart-place return stack is empty after craft.player.goto (#13416 R13416-2)");
                Check.Equal(gotoCrateId, p.ProbeThings.CarriedByPlayer,
                    "held SupplyCrate transferred atomically to overworld on craft.player.goto (#13416 R13416-2)");
                Check.That(p.ProbeThings.Carrying.Contains(gotoCrateId, inSeparate: false)
                    && p.ProbeThings.Things.TryGet(gotoCrateId, out Usable _)
                    && p.ProbeThings.TryGetContainerInfo(gotoCrateId, out WorldThingsModule.WorldContainerInfo gotoInfo)
                    && gotoInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 3)
                    && gotoInfo.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 2),
                    "carried SupplyCrate and its contents survived craft.player.goto intact");
            });
        }
        finally
        {
            Directory.Delete(saveDir, recursive: true);
        }
    }

    private static void AimAt(CraftSurviveProduct product, Vector3 localTarget)
    {
        Vector3 toTarget = Vector3.Normalize(localTarget - product.ProbePlayer.LocalGaze.Eyes);
        double yawRad = Math.Atan2(toTarget.X, -toTarget.Z);
        double pitchRad = Math.Asin(Math.Clamp(toTarget.Y, -0.99f, 0.99f));
        product.ProbePlayer.LookTo(yawRad, pitchRad);
    }
}
