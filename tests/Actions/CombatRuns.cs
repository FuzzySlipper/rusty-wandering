using System.Globalization;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Debugging;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Baseline recordings of Wandering's current combat input behavior (#12725):
/// - Single press strikes once and does NOT auto-repeat while held (c2b64618).
/// - Ready / put-away weapon toggle (currently KeyX; Step 2 moves it to KeyV and frees KeyX for the Command Radial).
/// - combat-lab Digit1..Digit4 weapon switching (preserved via CombatLab context set in Step 2).
/// - Firearm Aim Down Sights (SecondaryHeld) + PrimaryClickRequested firing while aiming.
///
/// Known baseline fault intentionally left unasserted here (fixed in Step 2):
/// - Right-clicking with a put-away firearm in the overworld still queues TerrainEditKind.Set on the
///   same frame before CombatModule readies the weapon (Step 2 removes bare-handed terrain edits).
/// </summary>
internal static class CombatRuns
{
    /// <summary>Ready/put-away weapon key (#11308, #12727: moved from KeyX to KeyV so KeyX belongs solely to Command Radial).</summary>
    private const KeyboardControl ReadyWeaponKey = KeyboardControl.KeyV;

    internal static void StrikeAndStance(Stage stage)
    {
        Recording rec = new("combat-strike-and-stance", seed: 12725);
        using ActionSession session = new(stage);
        stage.Call(_ => session.Player.EnterDebugRoom(DebugRoomCatalog.CombatLab));

        void Record(string label) => rec.Line(session.Step, label, null, string.Create(CultureInfo.InvariantCulture,
            $"weapon={session.Combat.Swing.Equipped.Id} phase={session.Combat.Swing.Phase} swings={session.Combat.Swing.SwingCount} "
            + $"ready={session.Combat.HeldView.WeaponReady} ads={session.Combat.HeldView.IsAimingDownSights}"));

        Record("start");

        // 1. Single press of KeyJ strikes once; holding KeyJ through and past the entire swing never auto-repeats (c2b64618).
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed));
        Record("j-pressed");
        Check.Equal(1, session.Combat.Swing.SwingCount, "single KeyJ press begins swing #1");

        for (int i = 0; i < 60; i++)
        {
            session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Held));
        }
        Record("j-held-1s");
        Check.Equal(1, session.Combat.Swing.SwingCount, "holding KeyJ does not auto-repeat a second swing (c2b64618)");
        Check.That(!session.Combat.Swing.Busy, "swing #1 finishes back to Idle while KeyJ remains held");

        // Releasing and pressing KeyJ again begins swing #2.
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed));
        Record("j-repressed");
        Check.Equal(2, session.Combat.Swing.SwingCount, "fresh KeyJ press starts swing #2");
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
        for (int i = 0; i < 44; i++) session.StepPlay();
        Record("after-swing-2");

        // 2. Primary click inside non-editable combat-lab triggers one swing and does not auto-repeat when held.
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        Record("lmb-pressed");
        Check.Equal(3, session.Combat.Swing.SwingCount, "Primary click in combat-lab starts swing #3");
        for (int i = 0; i < 50; i++)
        {
            session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Held));
        }
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Record("lmb-held-released");
        Check.Equal(3, session.Combat.Swing.SwingCount, "holding Primary click does not auto-repeat");

        // 3. Ready / put-away weapon toggle (KeyV), and attacking while stowed draws + buffers strike cleanly via HeldHands + Presses (#13194).
        session.StepPlay(InputEvents.Key(ReadyWeaponKey, InputEdge.Pressed), InputEvents.Key(ReadyWeaponKey, InputEdge.Released));
        Record("stowed");
        Check.That(!session.Combat.HeldView.WeaponReady, "ready toggle stows weapon");

        session.StepPlay(InputEvents.Key(ReadyWeaponKey, InputEdge.Pressed), InputEvents.Key(ReadyWeaponKey, InputEdge.Released));
        Record("readied-again");
        Check.That(session.Combat.HeldView.WeaponReady, "second ready toggle draws weapon");

        session.StepPlay(InputEvents.Key(ReadyWeaponKey, InputEdge.Pressed), InputEvents.Key(ReadyWeaponKey, InputEdge.Released));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
        for (int i = 0; i < 6 && session.Combat.Swing.SwingCount < 4; i++) session.StepPlay();
        Record("attack-while-stowed");
        Check.That(session.Combat.HeldView.WeaponReady && session.Combat.Swing.SwingCount == 4,
            "striking while stowed draws the weapon and executes the buffered swing once raised (#13194)");

        // 4. combat-lab Digit1..Digit4 weapon switching via HeldHands (#13194): requesting Digit2 mid-swing
        //    keeps Blade shown through contact and swaps cleanly to Cutlass once contact finishes.
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit2, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit2, InputEdge.Released));
        Record("digit2-while-busy");
        Check.Equal(WeaponCatalog.All[0].Id, session.Combat.Swing.ShownWeapon.Id, "Shown weapon stays Blade during active wind-up/contact (#13194)");
        Check.Equal(WeaponCatalog.All[1].Id, session.Combat.Swing.Equipped.Id, "Digit2 queues Cutlass as Requested mid-swing (#13194)");

        for (int i = 0; i < 55; i++) session.StepPlay();
        Record("digit2-idle");
        Check.Equal(WeaponCatalog.All[1].Id, session.Combat.Swing.ShownWeapon.Id, "queued Digit2 swaps to Cutlass once contact ends (#13194)");

        session.StepPlay(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Record("digit3-idle");
        Check.Equal(WeaponCatalog.All[2].Id, session.Combat.Swing.Equipped.Id, "Digit3 switches to weapon #3 in combat-lab");

        session.StepPlay(InputEvents.Key(KeyboardControl.Digit4, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit4, InputEdge.Released));
        Record("digit4-idle");
        Check.Equal(WeaponCatalog.All[3].Id, session.Combat.Swing.Equipped.Id, "Digit4 switches to weapon #4 in combat-lab");

        session.StepPlay(InputEvents.Key(KeyboardControl.Digit1, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit1, InputEdge.Released));
        Record("digit1-idle");
        Check.Equal(WeaponCatalog.All[0].Id, session.Combat.Swing.Equipped.Id, "Digit1 returns to Frontier Blade in combat-lab");

        rec.End("466B6FA2C80469ED");
    }

    internal static void FirearmAds(Stage stage)
    {
        Recording rec = new("combat-firearm-ads", seed: 12725);
        using ActionSession session = new(stage);
        stage.Call(_ =>
        {
            session.Player.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            session.Combat.SelectWeaponFromCommand(WeaponCatalog.PercussionRifleId);
        });

        void Record(string label)
        {
            (float aiming, _) = session.Combat.HeldView.AimView;
            rec.Line(session.Step, label, null, string.Create(CultureInfo.InvariantCulture,
                $"weapon={session.Combat.Swing.Equipped.Id} ready={session.Combat.HeldView.WeaponReady} "
                + $"ads={session.Combat.HeldView.IsAimingDownSights} sights={session.Player.AimingThroughSights} "
                + $"aiming={UiValueJson.FormatNum(aiming)} swings={session.Combat.Swing.SwingCount} busy={session.Combat.Swing.Busy}"));
        }

        Record("rifle-hip");
        Check.That(WeaponCatalog.IsFirearm(session.Combat.Swing.Equipped.Id), "equipped weapon is a firearm");
        Check.That(!session.Combat.HeldView.IsAimingDownSights, "firearm starts at the hip, not aiming down sights");

        // Let the rifle finish its swap-up animation, then hold Secondary to aim down sights.
        for (int i = 0; i < 24; i++) session.StepPlay();
        session.StepPlay(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed));
        for (int i = 0; i < 25; i++)
        {
            session.StepPlay(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Held));
        }
        Record("ads-aimed");
        Check.That(session.Combat.HeldView.IsAimingDownSights && session.Player.AimingThroughSights,
            "holding Secondary aims down sights on a readied firearm");

        // Press Primary while holding Secondary -> fires exactly once (no auto-repeat while Primary held).
        session.StepPlay(
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Held),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        Record("ads-fired");
        Check.Equal(1, session.Combat.Swing.SwingCount, "Primary click while aiming fires the firearm");

        for (int i = 0; i < 55; i++)
        {
            session.StepPlay(
                InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Held),
                InputEvents.PointerButton(PointerButton.Primary, InputEdge.Held));
        }
        Record("ads-held-after-shot");
        Check.Equal(1, session.Combat.Swing.SwingCount, "holding Primary while aiming does not auto-fire");

        // Release both mouse buttons -> exits ADS cleanly.
        session.StepPlay(
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));
        for (int i = 0; i < 25; i++) session.StepPlay();
        Record("ads-released");
        Check.That(!session.Combat.HeldView.IsAimingDownSights && !session.Player.AimingThroughSights,
            "releasing Secondary leaves Aim Down Sights");

        // ADS command override is cleared when putting the weapon away.
        stage.Call(_ => session.Combat.SetAdsFromCommand("on"));
        session.StepPlay();
        Record("ads-override-on");
        Check.That(session.Combat.HeldView.IsAimingDownSights, "ADS override enters sights");

        session.StepPlay(InputEvents.Key(ReadyWeaponKey, InputEdge.Pressed));
        Record("stowed-clears-ads");
        Check.That(!session.Combat.HeldView.WeaponReady && !session.Combat.HeldView.IsAimingDownSights,
            "putting the firearm away clears Aim Down Sights");

        rec.End("6E6A7D98A305B297");
    }
}
