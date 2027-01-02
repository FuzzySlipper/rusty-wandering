using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.FirstPerson;
using RustyWorlds.Actors;
using RustyWorlds.Holding;
using RustyWorlds.Playing;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused verification for adopting <c>RustyWorlds.Holding</c> (<see cref="HeldHands"/>, <see cref="HeldItemSpec"/>,
/// <see cref="HeldTimeline"/>) across Wandering Years (#13194):
/// <list type="number">
/// <item>Mid-swing switches (wind-up, contact, mid-return) preserve contact and swap strictly while lowered without shortening <see cref="Doing"/> recovery; mid-draw re-selections (3rd item, cancel-to-shown, mid-raise reversal) transition cleanly.</item>
/// <item>Two-hand support return on rifles/longarms (<c>UsesSupport = true</c> tracking <c>OnItem -&gt; Away -&gt; Returning -&gt; OnItem</c> along <see cref="Doing"/> recovery), detachable Dragoon stock toggling support hand, and true 2H carry (<c>Occupies = Hands.Both</c>) yielding/restoring off-hand props.</item>
/// <item>Resumable firearm reload work on <see cref="HeldHands.BeginWork"/> with 140 ms regrip, mid-regrip save/restore, single ammo spend, off-hand yield during reload, and zero spare-time leak on interruption.</item>
/// <item>Waiting-world <see cref="RustyWorlds.Time.PlayTime"/> integration via <see cref="HeldHands.IsChanging"/>.</item>
/// <item>Documented save/restore order (ledger -&gt; roster -&gt; Doing/Guard -&gt; Strikes -&gt; HeldHands) with missing-item fallback.</item>
/// <item>Hidden-view invariance: skipping <see cref="FirstPersonHeldView.Facts"/> produces identical gameplay, swap, hit, and reload outcomes.</item>
/// </list>
/// </summary>
internal static class HoldingRuns
{
    private const float StepDt = 1f / 60f;

    private static readonly DebugRoomSpec HoldingDigHall = new(
        "holding-dig-hall",
        "Holding Dig Hall",
        "Editable dirt wall directly ahead for mid-swing pickaxe swap verification (#13194 R13194-2).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: true,
        () =>
        {
            DebugRoomBuilder room = new(32, 16, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            room.FillBox(12, 2, 14, 20, 6, 14, BlockId.Dirt);
            return room.Build(spawnFeet: new Vector3(16f, 2f, 16.5f));
        });

    internal static void SwapsSupportReloadSaveAndHiddenView(Stage stage)
    {
        VerifySpecCatalogParity();
        using (ProductHarness shared = new())
        {
            VerifyBuildToolGatedUntilHammerReady(shared);
            VerifyMidSwingAndMidDrawSwaps(shared);
            VerifyMidSwingSwitchPreservesShotAndDigIntent(shared);
            VerifySaveRestoreOrderAndMissingItemFallback(shared);
        }
        VerifyTwoHandSupportReturnAndOffHandYield();
        VerifyResumableReloadRegripSingleSpendAndInterruption();
        VerifyWaitingWorldPlayTime(stage);
        VerifyHiddenViewInvariance();
    }

    private static void VerifySpecCatalogParity()
    {
        foreach (FirearmSpec spec in FirearmSpecs.All)
        {
            Check.Equal(spec.IsLongarm, WeaponCatalog.IsLongarm(spec.WeaponId),
                $"WeaponCatalog.IsLongarm matches FirearmSpecs for '{spec.WeaponId}' (#13194)");
            HeldItemSpec held = WeaponCatalog.HeldSpecFor(spec.WeaponId);
            Check.Equal(spec.IsLongarm, held.UsesSupport,
                $"longarm '{spec.WeaponId}' uses support hand while pistols do not (#13194)");
            Check.Equal(Hands.Right, held.Occupies,
                $"firearm '{spec.WeaponId}' is carried in Hands.Right (#13194)");
        }

        // Detachable stock on 1848 Dragoon toggles UsesSupport and ActionHands cleanly.
        Check.That(!WeaponCatalog.HeldSpecFor(WeaponCatalog.DragoonRevolverId, stockAttached: false).UsesSupport,
            "unstocked 1848 Dragoon does not use support hand");
        Check.That(WeaponCatalog.HeldSpecFor(WeaponCatalog.DragoonRevolverId, stockAttached: true).UsesSupport,
            "shoulder-stocked 1848 Dragoon enables support hand (#13194)");
        Check.Equal(Hands.Right, WeaponCatalog.ActionHandsFor(WeaponCatalog.DragoonRevolverId, stockAttached: false),
            "unstocked Dragoon acts one-handed");
        Check.Equal(Hands.Both, WeaponCatalog.ActionHandsFor(WeaponCatalog.DragoonRevolverId, stockAttached: true),
            "stocked Dragoon acts two-handed");

        // Heavy 2H tools/polearms occupy Hands.Both; off-hand utility items occupy Hands.Left.
        Check.Equal(Hands.Both, WeaponCatalog.HeldSpecFor(WeaponCatalog.SpearId).Occupies, "Spear occupies Hands.Both");
        Check.Equal(Hands.Both, WeaponCatalog.HeldSpecFor(WeaponCatalog.PickaxeId).Occupies, "Pickaxe occupies Hands.Both");
        Check.Equal(Hands.Left, WeaponCatalog.HeldSpecFor("lantern").Occupies, "Lantern occupies Hands.Left");
    }

    private static void VerifyMidSwingAndMidDrawSwaps(ProductHarness harness)
    {
        // 1. Live Strikes mid-swing switches during wind-up, contact, and mid-return preserve hit contact and swap while lowered!
        {
            harness.Call(p => p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab));
            foreach (int switchFrame in new[] { 3, 11, 20 }) // wind-up (~0.05s), active/contact (~0.18s), mid-return (~0.33s)
            {
                harness.Call(p =>
                {
                    DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                    p.ProbeCreatures.ClearSpace(room.CreatureSpace);
                    p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
                    Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                    p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", feet + new Vector3(0f, 0f, -1.7f), 1, "idle");
                    p.ProbePlayer.LookTo(0d, 0d);
                    p.ProbeCombat.Fighting.Reset();
                    p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
                });
                harness.Update();

                int hitsBefore = harness.Product.ProbeCombat.TotalHits;
                Check.That(harness.Call(p => p.ProbeCombat.BeginStrike()), $"Blade swing starts for switchFrame={switchFrame}");

                bool switched = false;
                bool swappedWhileLowered = false;
                for (int f = 0; f < 80; f++)
                {
                    if (!switched && f == switchFrame)
                    {
                        harness.Call(p => p.ProbeCombat.SelectCombatLabWeapon(1)); // Cutlass
                        switched = true;
                        // While Blade is in Windup or Active, Shown MUST remain Blade!
                        if (harness.Product.ProbeCombat.Fighting.Phase is MeleeSwingPhase.Windup or MeleeSwingPhase.Active)
                        {
                            Check.Equal(WeaponCatalog.BladeId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
                                $"switchFrame={switchFrame}: Shown stays Blade through wind-up/contact (#13194)");
                            Check.Equal(WeaponCatalog.CutlassId, harness.Product.ProbeCombat.Fighting.Equipped.Id,
                                $"switchFrame={switchFrame}: Requested becomes Cutlass immediately (#13194)");
                        }
                    }

                    string prevShown = harness.Product.ProbeCombat.Fighting.ShownWeapon.Id;
                    harness.Update();
                    string nowShown = harness.Product.ProbeCombat.Fighting.ShownWeapon.Id;
                    if (prevShown != nowShown)
                    {
                        Check.Equal(WeaponCatalog.BladeId, prevShown, "swap departs from Blade");
                        Check.Equal(WeaponCatalog.CutlassId, nowShown, "swap lands on Cutlass");
                        swappedWhileLowered = true;
                    }
                }

                Check.That(swappedWhileLowered, $"switchFrame={switchFrame}: swap occurred cleanly (#13194)");
                Check.Equal(WeaponCatalog.CutlassId, harness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id,
                    $"switchFrame={switchFrame}: Cutlass finishes raising to Ready (#13194)");
                Check.That(harness.Product.ProbeCombat.TotalHits > hitsBefore,
                    $"switchFrame={switchFrame}: mid-swing weapon switch preserved Blade contact hit (#13194)");
            }
        }

        // 2. Changing items mid-recovery NEVER shortens Doing recovery!
        WanderingFighting recoveryCheck = new();
        recoveryCheck.EquipRightImmediate(WeaponCatalog.DirkId); // fast swap (0.10 lower + 0.10 raise empty = 0.20s)
        recoveryCheck.PlayerDoing.Begin(new BlowTimes(0.08f, 0.05f, 0.65f), Hands.Right);
        for (int i = 0; i < 10; i++) recoveryCheck.Step(0.015f); // 0.15s -> in Recovery with ~0.63s left
        Check.Equal(DoingIs.Recovery, recoveryCheck.PlayerDoing.Of(Hands.Right).Is, "in long recovery");
        Check.That(recoveryCheck.Select(WeaponCatalog.FistsId), "switch to empty hand mid-recovery");
        for (int i = 0; i < 25; i++) recoveryCheck.Step(0.01f); // 0.25s > 0.20s swap -> HeldHands is Ready, Doing still Recovery!
        Check.Equal(HeldPhase.Ready, recoveryCheck.SampleRight.Phase, "HeldHands swap finished during long recovery");
        Check.Equal(DoingIs.Recovery, recoveryCheck.PlayerDoing.Of(Hands.Right).Is, "Doing recovery was NOT shortened by swap (#13194)");
        Check.That(!recoveryCheck.CanActRight(), "CanActRight stays false until Doing recovery finishes (#13194)");

        // 3. Mid-draw re-selections: 3rd item (never shows 2nd), mid-lower cancel back to shown (no swap), mid-raise reversal!
        WanderingFighting redraw = new();
        redraw.EquipRightImmediate(WeaponCatalog.BladeId);
        redraw.Select(WeaponCatalog.CutlassId);
        redraw.Step(0.07f); // Lowered = 0.5
        Check.Equal(HeldPhase.Lowering, redraw.SampleRight.Phase, "Blade lowering toward Cutlass");
        redraw.Select(WeaponCatalog.HatchetId); // change mind mid-lower to Hatchet
        FightingStepOutcome toHatchet = redraw.Step(0.10f);
        Check.That(toHatchet.Held.Right.Swapped
            && toHatchet.Held.Right.From == WeaponCatalog.BladeId
            && toHatchet.Held.Right.To == WeaponCatalog.HatchetId,
            "mid-lower re-selection swaps Blade -> Hatchet directly without ever showing Cutlass (#13194)");
        Check.Equal(HeldPhase.Raising, redraw.SampleRight.Phase, "Hatchet is raising");

        // Mid-raise reversal toward Fists (null) reverses back to Lowering from current Lowered and settles empty.
        redraw.Select(WeaponCatalog.FistsId);
        Check.Equal(HeldPhase.Lowering, redraw.SampleRight.Phase, "mid-raise re-selection reverses cleanly to Lowering (#13194)");
        FightingStepOutcome toFists = redraw.Step(0.30f);
        Check.That(toFists.Held.Right.Swapped && toFists.Held.Right.To is null, "mid-raise reversal swaps cleanly to empty hand");
        Check.That(redraw.SampleRight.IsEmpty && redraw.SampleRight.IsReady, "empty hand settles Ready");

        // Mid-lower cancel back to shown item reverses straight to Raising with Swapped == false.
        redraw.EquipRightImmediate(WeaponCatalog.BladeId);
        redraw.Select(WeaponCatalog.CutlassId);
        redraw.Step(0.07f);
        redraw.Select(WeaponCatalog.BladeId);
        FightingStepOutcome cancelled = redraw.Step(0.25f);
        Check.That(!cancelled.Held.Right.Swapped && redraw.ReadyWeapon?.Id == WeaponCatalog.BladeId,
            "re-selecting shown item mid-lower reverses back to Ready without swapping (#13194)");
    }

    private static void VerifyBuildToolGatedUntilHammerReady(ProductHarness harness)
    {
        harness.Call(p => p.ProbePlayer.ReturnFromSeparateSpace());
        Work.Wait groundReady = Work.Until(() =>
        {
            harness.Call(p =>
            {
                p.ProbePlayer.HoldResidency();
                p.ProbePlayer.LookTo(0d, -0.68d);
            });
            harness.Update();
            return harness.Call(p => p.ProbePlayer.Aim().Outcome == TerrainPickOutcome.Picked);
        }, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(5));
        Check.That(groundReady.Done, $"overworld spawn ground became resident for build-tool gating ({groundReady})");

        // 1. Place one standing wall first so we can verify BOTH placement and removal stay refused during lowering/raising.
        int hammerSlot = harness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.BlacksmithHammer).Slot);
        harness.Call(p => p.ProbeInventory.Equip(hammerSlot));
        for (int i = 0; i < 28 && !harness.Product.ProbeCombat.HasBuildToolInHand; i++) harness.Update();
        harness.Update();
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "BlacksmithHammer reaches ready state after draw");

        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.68d));
        harness.Update();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count, "initial wall placed with ready BlacksmithHammer");
        PlacedPiece existingWall = harness.Product.ProbePlayer.Pieces!.Set.Pieces[^1];

        void LookAtExistingWall() => harness.Call(p =>
        {
            Vector3 wallCentre = existingWall.Anchor + (Vector3.UnitY * (PieceCatalog.WallHeight * 0.5f));
            Vector3 toWall = Vector3.Normalize(wallCentre - p.ProbePlayer.WorldEyePosition);
            double yaw = Math.Atan2(toWall.X, -toWall.Z);
            double pitch = Math.Asin(Math.Clamp(toWall.Y, -0.99f, 0.99f));
            p.ProbePlayer.LookTo(yaw, pitch);
        });

        // 2. Switch back to Blade -> building disables immediately as Hammer begins lowering!
        int bladeSlot = harness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Blade).Slot);
        harness.Call(p => p.ProbeInventory.Equip(bladeSlot));
        harness.Update();
        Check.That(!harness.Product.ProbeCombat.HasBuildToolInHand,
            "switching away from BlacksmithHammer immediately disables HasBuildToolInHand while lowering (#13194 R13194-1)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode,
            "switching away from BlacksmithHammer turns off BuildMode immediately (#13194 R13194-1)");
        for (int i = 0; i < 30 && harness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id != WeaponCatalog.BladeId; i++) harness.Update();
        harness.Update();
        Check.Equal(WeaponCatalog.BladeId, harness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id, "Blade is drawn and ready");

        // 3. Select BlacksmithHammer from drawn Blade -> verify placement & removal stay refused while Blade is lowering!
        int swingsBefore = harness.Product.ProbeCombat.Swing.SwingCount;
        int hammerSlotAgain = harness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.BlacksmithHammer).Slot);
        harness.Call(p => p.ProbeInventory.Equip(hammerSlotAgain));
        harness.Call(p => p.ProbePlayer.LookTo(0.85d, -0.68d)); // clear open ground to the right of existingWall
        harness.Update();

        HeldSample lowering = harness.Product.ProbeCombat.Fighting.SampleRight;
        Check.Equal(HeldPhase.Lowering, lowering.Phase, "Blade is actively lowering toward BlacksmithHammer (#13194 R13194-1)");
        Check.Equal(WeaponCatalog.BladeId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
            "Blade is still shown during lowering (#13194 R13194-1)");
        Check.Equal(WeaponCatalog.BlacksmithHammerId, harness.Product.ProbeCombat.Fighting.Equipped.Id,
            "BlacksmithHammer is requested immediately (#13194 R13194-1)");
        Check.That(lowering.Ready is null && !harness.Product.ProbeCombat.HasBuildToolInHand,
            "HasBuildToolInHand stays false while Blade is still lowering (#13194 R13194-1)");
        Check.That(harness.Product.ProbePlayer.InputState.LiveSet != WanderingControls.Building,
            "Building context set stays inactive while Blade is lowering (#13194 R13194-1)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode,
            "BuildMode stays Off while Blade is lowering (#13194 R13194-1)");

        // Press Primary AND ask build-place / place wall during lowering -> MUST NOT place or melee-swing!
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Primary press during Blade lowering does NOT place a piece (#13194 R13194-1)");
        Refusal? placeRefusalLowering = harness.Call(p => p.ProbeActions.Unified.Catalog.Ask(new Asked("build-place")));
        Check.That(placeRefusalLowering is { Kind: RefusalKind.NotReady, Why: WanderingActions.HandChangingRefusal },
            $"build-place refuses with HandChangingRefusal during lowering (got {placeRefusalLowering}, #13194 R13194-1)");
        string wordsPlaceLowering = harness.Call(p => p.ProbeActions.ExecuteWords("place wall"));
        Check.Equal($"refused: {WanderingActions.HandChangingRefusal}", wordsPlaceLowering,
            "typed 'place wall' refuses while Blade is lowering (#13194 R13194-1)");

        // Aim at existingWall and press Aim / build-remove during lowering -> MUST NOT remove or guard!
        LookAtExistingWall();
        harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Aim press during Blade lowering does NOT remove existing wall (#13194 R13194-1)");
        Refusal? removeRefusalLowering = harness.Call(p => p.ProbeActions.Unified.Catalog.Ask(new Asked("build-remove")));
        Check.That(removeRefusalLowering is { Kind: RefusalKind.NotReady, Why: WanderingActions.HandChangingRefusal },
            $"build-remove refuses with HandChangingRefusal during lowering (got {removeRefusalLowering}, #13194 R13194-1)");
        Check.That(!harness.Product.ProbeCombat.IsGuarding, "Aim during hammer draw does not raise melee Guard (#13194 R13194-1)");

        // 4. Advance until Blade swaps to Hammer and Hammer is actively Raising -> placement & removal STILL refused!
        for (int i = 0; i < 20 && harness.Product.ProbeCombat.Fighting.SampleRight.Phase != HeldPhase.Raising; i++)
            harness.Update();
        HeldSample raising = harness.Product.ProbeCombat.Fighting.SampleRight;
        Check.Equal(HeldPhase.Raising, raising.Phase, "BlacksmithHammer entered Raising phase (#13194 R13194-1)");
        Check.Equal(WeaponCatalog.BlacksmithHammerId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
            "BlacksmithHammer is shown while raising");
        Check.That(raising.Ready is null && !harness.Product.ProbeCombat.HasBuildToolInHand,
            "HasBuildToolInHand stays false while BlacksmithHammer is still raising (#13194 R13194-1)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode,
            "BuildMode stays Off while BlacksmithHammer is still raising (#13194 R13194-1)");

        harness.Call(p => p.ProbePlayer.LookTo(0.85d, -0.68d));
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Primary press during Hammer raising does NOT place a piece (#13194 R13194-1)");
        LookAtExistingWall();
        harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Aim press during Hammer raising does NOT remove existing wall (#13194 R13194-1)");

        // 5. Finish raising -> no delayed swing or delayed build from earlier refused presses; once ready, BOTH removal and placement succeed!
        for (int i = 0; i < 25 && !harness.Product.ProbeCombat.HasBuildToolInHand; i++) harness.Update();
        harness.Update(); // let PlayerController observe ready hammer
        Check.Equal(HeldPhase.Ready, harness.Product.ProbeCombat.Fighting.SampleRight.Phase, "BlacksmithHammer finished raising to Ready");
        Check.Equal(WeaponCatalog.BlacksmithHammerId, harness.Product.ProbeCombat.Fighting.SampleRight.Ready,
            "HeldSample.Ready reports BlacksmithHammer once raised (#13194 R13194-1)");
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "HasBuildToolInHand becomes true once hammer finishes raising (#13194 R13194-1)");
        Check.Equal(WanderingControls.Building, harness.Product.ProbePlayer.InputState.LiveSet,
            "Building context set activates once hammer finishes raising (#13194 R13194-1)");
        Check.Equal(BuildMode.Pieces, harness.Product.ProbePlayer.Pieces!.Mode,
            "BuildMode.Pieces activates once hammer finishes raising (#13194 R13194-1)");
        Check.Equal(swingsBefore, harness.Product.ProbeCombat.Swing.SwingCount,
            "refused Primary presses during hammer draw never buffered a melee swing (#13194 R13194-1)");
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "refused build presses during lowering/raising did not fire delayed placement/removal (#13194 R13194-1)");

        // Remove existing wall now that hammer is ready -> succeeds!
        LookAtExistingWall();
        harness.Update();
        harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));
        Check.Equal(0, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Aim press removes existing wall once BlacksmithHammer finishes raising (#13194 R13194-1)");

        // Place new wall on open ground now that hammer is ready -> succeeds with zero melee swings!
        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.68d));
        harness.Update();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Primary press places wall once BlacksmithHammer finishes raising (#13194 R13194-1)");
        Check.Equal(swingsBefore, harness.Product.ProbeCombat.Swing.SwingCount,
            "ready BlacksmithHammer placement does not swing melee (#13194 R13194-1)");
    }

    private static void VerifyMidSwingSwitchPreservesShotAndDigIntent(ProductHarness combatHarness)
    {
        // 1. Firing Flintlock Musket and switching to Cutlass during its 0.18 s wind-up produces ONLY its projectile
        //    (never flips resolveInstantStrike true or swings the Cutlass at contact, #13194 R13194-2).
        {
            combatHarness.Call(p =>
            {
                p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
                p.ProbeCombat.Fighting.Log.Switch(true);
            });
            Check.That(combatHarness.Product.ProbeCombat.Ballistics is not null, "Combat Lab has Ballistics attached");

            // 1a. Off-axis gaunt inside Cutlass's 48° / 2.55 m melee arc (28.7° right, 1.77 m away) but outside the
            //     straight-ahead musket trajectory: musket ball flies past, and switching to Cutlass MUST NOT melee-hit it!
            combatHarness.Call(p =>
            {
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbeCreatures.ClearSpace(room.CreatureSpace);
                p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", feet + new Vector3(0.85f, 0f, -1.55f), 1, "idle");
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeCombat.Fighting.Reset();
                p.ProbeCombat.Armory.RestockAll();
                p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.FlintlockMusketId);
            });
            combatHarness.Update();

            BallisticsModule ballistics = combatHarness.Product.ProbeCombat.Ballistics!;
            long shotsBefore = ballistics.ShotsLaunched;
            long projBefore = ballistics.ProjectilesLaunched;
            long ballHitsBefore = ballistics.ActorHits;
            int totalHitsBefore = combatHarness.Product.ProbeCombat.TotalHits;
            int logCountBefore = combatHarness.Product.ProbeCombat.Fighting.Log.Last.Count;

            Check.That(combatHarness.Call(p => p.ProbeCombat.BeginStrike()), "Flintlock Musket shot starts cleanly");
            combatHarness.Update();
            combatHarness.Update(); // ~0.033 s into 0.18 s wind-up
            Check.That(combatHarness.Call(p => p.ProbeCombat.SelectCombatLabWeapon(1)), "select Cutlass during musket wind-up");
            Check.Equal(WeaponCatalog.CutlassId, combatHarness.Product.ProbeCombat.Fighting.Equipped.Id,
                "Equipped becomes Cutlass immediately during musket wind-up");
            Check.Equal(WeaponCatalog.FlintlockMusketId, combatHarness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
                "Shown stays Flintlock Musket through wind-up and contact");

            for (int i = 0; i < 60; i++) combatHarness.Update();

            Check.Equal(shotsBefore + 1, ballistics.ShotsLaunched, "musket shot still launched its projectile (#13194 R13194-2)");
            Check.Equal(projBefore + 1, ballistics.ProjectilesLaunched, "exactly 1 musket projectile launched (#13194 R13194-2)");
            Check.Equal(ballHitsBefore, ballistics.ActorHits, "straight-ahead musket ball missed off-axis gaunt");
            Check.Equal(totalHitsBefore, combatHarness.Product.ProbeCombat.TotalHits,
                "switching to Cutlass mid-windup produced ZERO melee strike on off-axis gaunt (#13194 R13194-2)");
            Check.That(!combatHarness.Product.ProbeCombat.Fighting.Log.Last.Skip(logCountBefore)
                .Any(entry => !entry.IsShot || string.Equals(entry.With, WeaponCatalog.CutlassId, StringComparison.OrdinalIgnoreCase)),
                "StrikeLog recorded zero Cutlass or melee strikes when switching during a shot (#13194 R13194-2)");
            Check.Equal(WeaponCatalog.CutlassId, combatHarness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id,
                "Cutlass still swapped cleanly to Ready after the shot finished");

            // 1b. Direct-line gaunt at melee range (1.8 m straight ahead): musket projectile hits once, and switching to
            //     Cutlass during the 0.18 s wind-up MUST NOT add a second Cutlass melee hit!
            combatHarness.Call(p =>
            {
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbeCreatures.ClearSpace(room.CreatureSpace);
                p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", feet + new Vector3(0f, 0f, -1.8f), 1, "idle");
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeCombat.Fighting.Reset();
                p.ProbeCombat.Armory.RestockAll();
                p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.FlintlockMusketId);
            });
            combatHarness.Update();

            shotsBefore = ballistics.ShotsLaunched;
            ballHitsBefore = ballistics.ActorHits;
            totalHitsBefore = combatHarness.Product.ProbeCombat.TotalHits;
            logCountBefore = combatHarness.Product.ProbeCombat.Fighting.Log.Last.Count;

            Check.That(combatHarness.Call(p => p.ProbeCombat.BeginStrike()), "direct Flintlock Musket shot starts cleanly");
            combatHarness.Update();
            combatHarness.Update();
            Check.That(combatHarness.Call(p => p.ProbeCombat.SelectCombatLabWeapon(1)), "select Cutlass during direct musket wind-up");
            for (int i = 0; i < 60; i++) combatHarness.Update();

            Check.Equal(shotsBefore + 1, ballistics.ShotsLaunched, "direct musket shot launched");
            Check.Equal(ballHitsBefore + 1, ballistics.ActorHits, "direct musket projectile hit the gaunt once");
            Check.Equal(totalHitsBefore + 1, combatHarness.Product.ProbeCombat.TotalHits,
                "switching to Cutlass mid-windup produced ONLY the 1 projectile hit, zero extra Cutlass hit (#13194 R13194-2)");
            LoggedStrike[] shotLogs = [.. combatHarness.Product.ProbeCombat.Fighting.Log.Last.Skip(logCountBefore)];
            Check.That(shotLogs.Length == 1 && shotLogs[0].IsShot
                && string.Equals(shotLogs[0].With, WeaponCatalog.FlintlockMusketId, StringComparison.OrdinalIgnoreCase),
                $"StrikeLog recorded solely the Flintlock Musket projectile hit (entries={shotLogs.Length}, #13194 R13194-2)");
            Check.Equal(WeaponCatalog.CutlassId, combatHarness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id,
                "Cutlass finishes raising after direct shot");
        }

        // 2. Switching TO or FROM a pickaxe mid-swing preserves the original swing's dig intent (#13194 R13194-2).
        {
            ProductHarness digHarness = combatHarness;
            digHarness.Call(p =>
            {
                p.ProbePlayer.EnterDebugRoom(HoldingDigHall);
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeCombat.Fighting.Reset();
                p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
            });
            digHarness.Update();

            TerrainVoxelAddress target = digHarness.Call(p => p.ProbePlayer.Aim().Target);
            Check.Equal((ushort)BlockId.Dirt, digHarness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(target)),
                "target dirt block starts intact before mid-swing pickaxe tests");

            // 2a. Start a missed Blade swing, then equip Pickaxe during wind-up -> MUST NOT dig!
            int pickaxeSlot = digHarness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Pickaxe).Slot);
            Check.That(digHarness.Call(p => p.ProbeCombat.BeginStrike()), "missed Blade swing starts cleanly");
            digHarness.Update();
            digHarness.Update(); // mid-windup
            digHarness.Call(p => p.ProbeInventory.Equip(pickaxeSlot));
            Check.That(digHarness.Product.ProbeCombat.HasPickaxeInHand, "Equipped switched to Pickaxe during Blade wind-up");
            Check.Equal(WeaponCatalog.BladeId, digHarness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
                "Shown stays Blade through contact");

            for (int i = 0; i < 65; i++) digHarness.Update();

            Check.Equal((ushort)BlockId.Dirt, digHarness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(target)),
                "selecting Pickaxe during a missed Blade swing does NOT enable DigAimed (#13194 R13194-2)");
            Check.Equal(WeaponCatalog.PickaxeId, digHarness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id,
                "Pickaxe finishes raising cleanly after the Blade swing");

            // 2b. Start a real Pickaxe dig swing, then switch away to Blade during wind-up -> MUST STILL dig!
            int bladeSlot = digHarness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Blade).Slot);
            Check.That(digHarness.Call(p => p.ProbeCombat.BeginPickaxeDig()), "Pickaxe dig swing starts cleanly");
            Check.Equal((ushort)BlockId.Dirt, digHarness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(target)),
                "dirt block is still intact during Pickaxe wind-up");
            digHarness.Update();
            digHarness.Update(); // mid-windup well before 0.28 s active window
            digHarness.Call(p => p.ProbeInventory.Equip(bladeSlot));
            Check.That(!digHarness.Product.ProbeCombat.HasPickaxeInHand, "Equipped switched away to Blade during Pickaxe wind-up");
            Check.Equal(WeaponCatalog.PickaxeId, digHarness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
                "Shown stays Pickaxe through contact");

            for (int i = 0; i < 65; i++) digHarness.Update();

            Check.Equal((ushort)BlockId.Air, digHarness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(target)),
                "switching away from Pickaxe mid-swing preserves original dig intent and clears the voxel (#13194 R13194-2)");
            Check.Equal(WeaponCatalog.BladeId, digHarness.Product.ProbeCombat.Fighting.ReadyWeapon?.Id,
                "Blade finishes raising cleanly after the Pickaxe dig");
        }
    }

    private static void VerifyTwoHandSupportReturnAndOffHandYield()
    {
        WanderingFighting fight = new();
        fight.EquipRightImmediate(WeaponCatalog.PercussionRifleId);

        // 1. Rifle (Occupies = Right, UsesSupport = true): support rests OnItem when left hand is free.
        Check.Equal(SupportState.OnItem, fight.SampleRight.Support, "rifle support hand starts OnItem (#13194)");
        Check.That(fight.SampleRight.SupportShare >= 0.999f, "rifle support share is 1.0 when OnItem");
        Check.That(!fight.SampleLeft.IsYielded, "rifle carry leaves left hand free (not yielded, #13194)");

        // 2. Left-hand deed (e.g. left-hand bolt/cast): support moves Away and blocks two-handed rifle shot until left recovery ends!
        fight.PlayerDoing.Begin(new BlowTimes(Back: 0.20f, Strike: 0.05f, Recovery: 0.20f), Hands.Left);
        Check.Equal(SupportState.Away, fight.SampleRight.Support, "left-hand deed moves rifle support hand Away (#13194)");
        Check.That(!fight.CanActRight(), "two-handed rifle shot waits while left hand casts (#13194)");

        // Step into left-hand recovery (0.25s windup+strike + 0.10s = halfway through 0.20s recovery).
        for (int i = 0; i < 35; i++) fight.Step(0.01f);
        HeldSample returning = fight.SampleRight;
        Check.Equal(SupportState.Returning, returning.Support,
            "rifle support hand reports SupportState.Returning during left-hand Doing recovery (#13194)");
        Check.That(returning.SupportShare is > 0.35f and < 0.65f,
            $"rifle support share tracks Doing.Of(Left).Over smoothly ({returning.SupportShare:F3}, #13194)");

        // Finish left-hand recovery -> support immediately back OnItem with no extra wait!
        for (int i = 0; i < 15; i++) fight.Step(0.01f);
        Check.Equal(SupportState.OnItem, fight.SampleRight.Support, "rifle support hand returns OnItem with zero extra wait (#13194)");
        Check.That(fight.CanActRight(), "two-handed rifle shot is immediately actionable once left recovery ends (#13194)");

        // 3. True two-handed carry (Spear, Occupies = Hands.Both) yields off-hand lantern and restores it when switching back or stowing!
        fight.EquipRightImmediate(WeaponCatalog.BladeId);
        fight.EquipOffHandImmediate("lantern");
        Check.That(fight.SampleLeft.Visible && !fight.SampleLeft.IsYielded && fight.Hands.ReadyOf(Hands.Left) == "lantern",
            "lantern is visible and ready alongside 1H Blade");

        fight.Select(WeaponCatalog.SpearId);
        for (int i = 0; i < 60; i++) fight.Step(0.01f);
        Check.Equal(WeaponCatalog.SpearId, fight.ReadyWeapon?.Id, "Spear finishes drawing");
        Check.That(fight.SampleLeft.IsYielded && !fight.SampleLeft.Visible,
            "2H Spear yields off-hand lantern out of view (#13194)");

        // Stowing the 2H Spear automatically raises the lantern back up for travel light!
        fight.StowRight();
        for (int i = 0; i < 40; i++) fight.Step(0.01f);
        Check.That(fight.SampleRight.IsStowed && !fight.SampleLeft.IsYielded && fight.Hands.ReadyOf(Hands.Left) == "lantern",
            "stowing 2H Spear raises off-hand lantern back cleanly (#13194)");

        // Drawing 2H Spear yields lantern again; switching to 1H Blade restores lantern automatically!
        fight.DrawRight();
        for (int i = 0; i < 40; i++) fight.Step(0.01f);
        Check.That(fight.SampleLeft.IsYielded, "drawing 2H Spear yields lantern again");

        fight.Select(WeaponCatalog.BladeId);
        for (int i = 0; i < 60; i++) fight.Step(0.01f);
        Check.Equal(WeaponCatalog.BladeId, fight.ReadyWeapon?.Id, "1H Blade finishes drawing");
        Check.That(!fight.SampleLeft.IsYielded && fight.Hands.ReadyOf(Hands.Left) == "lantern",
            "leaving 2H Spear automatically raises off-hand lantern back (#13194)");
    }

    private static void VerifyResumableReloadRegripSingleSpendAndInterruption()
    {
        // 1. Pause 5 ms before Flintlock Musket's Charge->Ram spend threshold (0.22 * 5.40s = 1.188s),
        //    resume (140 ms regrip), step 130 ms (still Regripping, 0 spends!), save BOTH Fighting + Armory mid-regrip,
        //    restore into fresh instances, step 20 ms -> 10 ms finishes regrip, 10 ms advances work -> EXACTLY 1 spend!
        FirearmSpec musketSpec = FirearmSpecs.Get(WeaponCatalog.FlintlockMusketId);
        float spendCue = musketSpec.ReloadSeconds * FirearmReloadWork.FlintChargeEnd; // 1.188s

        WanderingFighting fight1 = new();
        FirearmArmory armory1 = new(fight1.Hands);
        fight1.IsStockAttached = armory1.StockAttachedFor;
        fight1.EquipRightImmediate(WeaponCatalog.FlintlockMusketId);
        fight1.EquipOffHandImmediate("lantern");
        int reserveStart = armory1.ReserveFor(FirearmAmmoPool.FlintlockBall);

        Check.That(armory1.ConsumeShot(WeaponCatalog.FlintlockMusketId).Fired, "musket fires initial round");
        // Wait out post-shot recovery delay first.
        FightingStepOutcome recWait = fight1.Step(musketSpec.RecoverySeconds + 0.02f);
        armory1.StepWithHeld(musketSpec.RecoverySeconds + 0.02f, recWait.Held.Right);

        Check.That(armory1.BeginReload(WeaponCatalog.FlintlockMusketId) is null, "begin musket reload");
        // Lantern yields for Hands.Both reload work (0.10s lower) before WorkAvailable starts!
        float lanternLower = WeaponCatalog.OffHandLowerSeconds;
        FightingStepOutcome preSpend = fight1.Step(lanternLower + spendCue - 0.005f);
        armory1.StepWithHeld(lanternLower + spendCue - 0.005f, preSpend.Held.Right);

        Check.That(fight1.SampleLeft.IsYielded && !fight1.SampleLeft.Visible,
            "off-hand lantern yields while Hands.Both firearm reload is active (#13194)");
        Check.Equal(reserveStart, armory1.ReserveFor(FirearmAmmoPool.FlintlockBall),
            "5 ms before charge threshold: 0 balls spent yet (#13194)");

        // Pause reload -> lantern starts returning; resume immediately triggers 140 ms regrip!
        armory1.PauseReload();
        Check.That(armory1.BeginReload(WeaponCatalog.FlintlockMusketId) is null, "resume musket reload");

        // Step 130 ms into 140 ms regrip: still HeldPhase.Regripping, STILL 0 spends!
        FightingStepOutcome midRegrip = fight1.Step(0.130f);
        armory1.StepWithHeld(0.130f, midRegrip.Held.Right);
        Check.Equal(HeldPhase.Regripping, fight1.SampleRight.Phase, "130 ms into 140 ms regrip stays Regripping (#13194)");
        Check.Equal(0f, midRegrip.Held.Right.WorkAvailable, "zero WorkAvailable during regrip");
        Check.Equal(reserveStart, armory1.ReserveFor(FirearmAmmoPool.FlintlockBall), "still 0 balls spent mid-regrip");

        // Save BOTH CombatFighting (HeldHandsState mid-regrip) and FirearmArmory, restore into brand-new owners!
        SaveIdentity saveId = new(1u, 13194UL);
        FightingStateCodec fightCodec = new(saveId);
        FirearmArmoryCodec armoryCodec = new(saveId);
        byte[] fightBytes = fightCodec.Encode(fight1.SaveSnapshot());
        byte[] armoryBytes = armoryCodec.Encode(armory1.Save());

        WanderingFighting fight2 = new();
        FirearmArmory armory2 = new(fight2.Hands);
        fight2.IsStockAttached = armory2.StockAttachedFor;
        armory2.Restore(armoryCodec.Decode(armoryBytes));
        FightingRestoreReceipt restoreReceipt = fight2.RestoreSnapshot(fightCodec.Decode(fightBytes), playerKeysReleased: true);
        Check.That(restoreReceipt.Restored && restoreReceipt.DroppedHeld.Count == 0, "mid-regrip save restores cleanly (#13194)");
        Check.Equal(HeldPhase.Regripping, fight2.SampleRight.Phase, "restored hand stays in HeldPhase.Regripping (#13194)");

        // Step 20 ms: 10 ms finishes regrip, 10 ms crosses charge threshold -> EXACTLY 1 ball spent!
        FightingStepOutcome cross = fight2.Step(0.020f);
        armory2.StepWithHeld(0.020f, cross.Held.Right);
        Check.Equal(reserveStart - 1, armory2.ReserveFor(FirearmAmmoPool.FlintlockBall),
            "crossing threshold after restored regrip spends EXACTLY 1 ball (#13194)");
        Check.Equal(1, armory2.CurrentReload!.Value.UnitsCharged, "1 charge committed");

        // Interrupt reload via weapon switch -> WorkInterrupted immediately, next step returns WorkAvailable == 0 (no spare time leak!),
        // and resuming later finishes with ZERO double-spend!
        Check.That(fight2.SelectRight(WeaponCatalog.BladeId, out bool interrupted) && interrupted,
            "switching away from reloading musket interrupts work immediately (#13194)");
        Check.That(fight2.SampleRight.WorkInterrupted, "WorkInterrupted is observable before next step");
        double elapsedAtInterrupt = armory2.CurrentReload!.Value.ElapsedSeconds;
        FightingStepOutcome afterInt = fight2.Step(0.50f);
        armory2.StepWithHeld(0.50f, afterInt.Held.Right);
        Check.That(afterInt.Held.Right.Interrupted && afterInt.Held.Right.WorkAvailable == 0f,
            "interrupted step reports Interrupted=true and WorkAvailable=0 (no spare draw time leaked, #13194)");
        Check.Equal(elapsedAtInterrupt, armory2.ReloadFor(WeaponCatalog.FlintlockMusketId)!.Value.ElapsedSeconds,
            "reload elapsed time never advances on interrupted step (#13194)");
        Check.That(!fight2.SampleLeft.IsYielded && fight2.Hands.ReadyOf(Hands.Left) == "lantern",
            "off-hand lantern raised back once reload was interrupted and Blade drawn (#13194)");

        // Switch back to musket and finish reload -> ZERO double-spend!
        fight2.Select(WeaponCatalog.FlintlockMusketId);
        FightingStepOutcome drawBack = fight2.Step(0.50f);
        armory2.StepWithHeld(0.50f, drawBack.Held.Right);
        Check.That(armory2.BeginReload(WeaponCatalog.FlintlockMusketId) is null, "resume musket reload after swap");
        FightingStepOutcome finish = fight2.Step(6.0f);
        Check.That(armory2.StepWithHeld(6.0f, finish.Held.Right), "resumed musket reload completes cleanly");
        Check.Equal(1, armory2.LoadedFor(WeaponCatalog.FlintlockMusketId), "musket is loaded 1/1");
        Check.Equal(reserveStart - 1, armory2.ReserveFor(FirearmAmmoPool.FlintlockBall),
            "single spend invariant: still exactly 1 ball spent across pause, mid-regrip save/restore, and swap interruption (#13194)");
    }

    private static void VerifyWaitingWorldPlayTime(Stage stage)
    {
        using ActionSession session = new(stage);
        stage.Call(_ => session.Player.EnterDebugRoom(DebugRoomCatalog.CombatLab));
        session.StepPlay();

        RustyWorlds.Time.PlayTime playTime = session.Actions.PlayTime;
        playTime.Waits = true;
        try
        {
            Check.That(!session.Combat.IsChangingHands && !playTime.Goes && playTime.Rate == 0d,
                "waiting world stands still when hands are idle (#13194)");

            // Request a weapon switch -> IsChangingHands becomes true immediately -> PlayTime runs!
            stage.Call(_ => session.Combat.SelectCombatLabWeapon(1)); // Cutlass
            Check.That(session.Combat.IsChangingHands && playTime.Goes && playTime.Rate == 1d,
                "waiting world runs (Rate=1) while HeldHands.IsChanging is true (#13194)");

            for (int i = 0; i < 30 && session.Combat.IsChangingHands; i++)
                session.StepPlay();

            Check.That(!session.Combat.IsChangingHands && !playTime.Goes && playTime.Rate == 0d,
                "waiting world stops (Rate=0) as soon as HeldHands finishes raising (#13194)");
        }
        finally
        {
            playTime.Waits = false;
        }
    }

    private static void VerifySaveRestoreOrderAndMissingItemFallback(ProductHarness harness)
    {
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            p.ProbeCombat.Fighting.Reset();
            p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
            p.ProbeCombat.Fighting.EquipOffHandImmediate("lantern");
        });
        harness.Update();

        // Start a Blade swing, queue switch to Hatchet during wind-up, step partway, then persist CombatFighting!
        Check.That(harness.Call(p => p.ProbeCombat.BeginStrike()), "start Blade swing before save");
        harness.Update();
        harness.Call(p => p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.HatchetId));
        harness.Update();
        Check.Equal(WeaponCatalog.BladeId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id, "Shown is Blade at save");
        Check.Equal(WeaponCatalog.HatchetId, harness.Product.ProbeCombat.Fighting.Equipped.Id, "Requested is Hatchet at save");
        Check.That(harness.Call(p => p.ProbeCombat.SaveFightingNow()), "SaveFightingNow saves mid-swing + mid-swap state (#13194)");

        // 1. Restore with all items carried -> preserves exact mid-swing + mid-swap + off-hand state!
        FightingRestoreReceipt fullReceipt = harness.Call(p =>
            p.ProbeCombat.RestoreFightingNow(playerKeysReleased: true, hasItem: static _ => true));
        Check.That(fullReceipt.Restored && fullReceipt.DroppedHeld.Count == 0,
            "full restore reports zero dropped held items (#13194)");
        Check.Equal(WeaponCatalog.BladeId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id, "Shown Blade restored");
        Check.Equal(WeaponCatalog.HatchetId, harness.Product.ProbeCombat.Fighting.Equipped.Id, "Requested Hatchet restored");
        Check.Equal("lantern", harness.Product.ProbeCombat.Hands.ShownOf(Hands.Left), "Off-hand lantern restored");

        // 2. Restore when BOTH Blade and Hatchet were lost from pack -> falls back cleanly to empty hand (Fists) and reports drops!
        FightingRestoreReceipt missingBoth = harness.Call(p =>
            p.ProbeCombat.RestoreFightingNow(
                playerKeysReleased: true,
                hasItem: id => string.Equals(id, "lantern", StringComparison.OrdinalIgnoreCase)));
        Check.That(missingBoth.Restored
            && missingBoth.DroppedHeld.Contains(WeaponCatalog.BladeId)
            && missingBoth.DroppedHeld.Contains(WeaponCatalog.HatchetId),
            $"missing both weapons reports both in DroppedHeld ([{string.Join(", ", missingBoth.DroppedHeld)}], #13194)");
        Check.That(harness.Product.ProbeCombat.Fighting.SampleRight.IsEmpty && harness.Product.ProbeCombat.Fighting.Equipped.Id == WeaponCatalog.FistsId,
            "missing right-hand weapons fall back cleanly to empty hand / Fists (#13194)");
        Check.Equal("lantern", harness.Product.ProbeCombat.Hands.ShownOf(Hands.Left),
            "still-carried off-hand lantern stays intact when right items drop (#13194)");

        // 3. Restore when ONLY Shown (Blade) is missing while Requested (Hatchet) is still carried -> Hatchet raises cleanly!
        FightingRestoreReceipt missingShown = harness.Call(p =>
            p.ProbeCombat.RestoreFightingNow(
                playerKeysReleased: true,
                hasItem: id => !string.Equals(id, WeaponCatalog.BladeId, StringComparison.OrdinalIgnoreCase)));
        Check.That(missingShown.Restored && missingShown.DroppedHeld.SequenceEqual([WeaponCatalog.BladeId]),
            "missing Shown item drops only Blade (#13194)");
        Check.Equal(WeaponCatalog.HatchetId, harness.Product.ProbeCombat.Fighting.ShownWeapon.Id,
            "valid Requested item (Hatchet) becomes Shown and raises from Lowered=1 (#13194)");
        Check.Equal(HeldPhase.Raising, harness.Product.ProbeCombat.Fighting.SampleRight.Phase,
            "valid Requested item raises cleanly after missing Shown fallback (#13194)");
    }

    private static void VerifyHiddenViewInvariance()
    {
        (string Requested, string Shown, string? Ready, HeldPhase Phase, float Lowered, SupportState Support,
            int Swings, int Hits, int Loaded, int Reserve, double ReloadElapsed, HeldHandsState SavedHands)
            RunTrial(bool renderFirstPerson, int extraZeroRedraws)
        {
            using ProductHarness harness = new();
            harness.Call(p =>
            {
                p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbeCreatures.ClearSpace(room.CreatureSpace);
                p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", feet + new Vector3(0f, 0f, -1.7f), 1, "idle");
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
            });

            void StepOne(params ProductInputEvent[] events)
            {
                harness.Update(events);
                harness.Call(p =>
                {
                    int passes = renderFirstPerson ? 1 + extraZeroRedraws : 1;
                    for (int pass = 0; pass < passes; pass++)
                    {
                        foreach (AppearanceFact _ in p.ProbeCombat.AppearanceFacts(showFirstPerson: renderFirstPerson)) { }
                        _ = p.ProbeCombat.Hands.Step(0f, p.ProbeCombat.Fighting.PlayerDoing);
                        _ = p.ProbeCombat.Fighting.SampleRight;
                        _ = p.ProbeCombat.Fighting.SampleLeft;
                    }
                });
            }

            StepOne();
            // 1. Strike with Blade, then request Flintlock Musket mid-windup!
            StepOne(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
            for (int i = 0; i < 4; i++) StepOne();
            harness.Call(p => p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId));
            for (int i = 0; i < 55; i++) StepOne();

            // 2. Fire musket, wait past recoil, start reload (KeyQ), advance 90 frames, pause, resume, advance 40 frames!
            StepOne(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int i = 0; i < 60; i++) StepOne();
            StepOne(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
            for (int i = 0; i < 90; i++) StepOne();
            StepOne(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
            StepOne(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
            for (int i = 0; i < 40; i++) StepOne();

            return harness.Call(p =>
            {
                CombatModule c = p.ProbeCombat;
                HeldSample right = c.Fighting.SampleRight;
                return (
                    c.Fighting.Equipped.Id,
                    c.Fighting.ShownWeapon.Id,
                    right.Ready,
                    right.Phase,
                    right.Lowered,
                    right.Support,
                    c.Fighting.SwingCount,
                    c.TotalHits,
                    c.Armory.LoadedFor(WeaponCatalog.FlintlockMusketId),
                    c.Armory.ReserveFor(FirearmAmmoPool.FlintlockBall),
                    c.Armory.ReloadFor(WeaponCatalog.FlintlockMusketId)?.ElapsedSeconds ?? -1d,
                    c.Hands.State);
            });
        }

        var visibleRun = RunTrial(renderFirstPerson: true, extraZeroRedraws: 3);
        var hiddenRun = RunTrial(renderFirstPerson: false, extraZeroRedraws: 0);

        Check.Equal(visibleRun.Requested, hiddenRun.Requested, "hidden-view invariance: Requested matches (#13194)");
        Check.Equal(visibleRun.Shown, hiddenRun.Shown, "hidden-view invariance: Shown matches (#13194)");
        Check.Equal(visibleRun.Ready, hiddenRun.Ready, "hidden-view invariance: Ready matches (#13194)");
        Check.Equal(visibleRun.Phase, hiddenRun.Phase, "hidden-view invariance: Phase matches (#13194)");
        Check.Equal(visibleRun.Lowered, hiddenRun.Lowered, "hidden-view invariance: Lowered matches (#13194)");
        Check.Equal(visibleRun.Support, hiddenRun.Support, "hidden-view invariance: Support matches (#13194)");
        Check.Equal(visibleRun.Swings, hiddenRun.Swings, "hidden-view invariance: SwingCount matches (#13194)");
        Check.Equal(visibleRun.Hits, hiddenRun.Hits, "hidden-view invariance: TotalHits matches (#13194)");
        Check.Equal(visibleRun.Loaded, hiddenRun.Loaded, "hidden-view invariance: Loaded matches (#13194)");
        Check.Equal(visibleRun.Reserve, hiddenRun.Reserve, "hidden-view invariance: Reserve matches (#13194)");
        Check.Equal(visibleRun.ReloadElapsed, hiddenRun.ReloadElapsed, "hidden-view invariance: ReloadElapsed matches (#13194)");
        Check.Equal(visibleRun.SavedHands, hiddenRun.SavedHands, "hidden-view invariance: HeldHandsState matches (#13194)");
        Check.That(visibleRun.Hits >= 1 && visibleRun.Swings == 2 && visibleRun.ReloadElapsed > 0.5d,
            "hidden-view invariance trial actually exercised melee hit, mid-swing swap, shot, and reload (#13194)");
    }
}
