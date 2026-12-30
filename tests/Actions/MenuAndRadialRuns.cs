using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Inventory;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Baseline recordings of paused Player Menu action claims (#11784), Command Radial handoff &amp;
/// undo eligibility (#11783), and malformed browser payload refusal (#8904).
///
/// Explicitly omits the Command Radial's Build Mode action ("buildmode"), which Step 2 removes.
///
/// Known deliberate change in Step 6:
/// - Named pack use while paused currently completes instantly with no owed play-time hold-up;
///   Step 6 adds recovery time owed once the paused pack closes.
/// </summary>
internal static class MenuAndRadialRuns
{
    internal static void PausedMenuClaims(Stage stage)
    {
        Recording rec = new("menu-paused-claims", seed: 12725);
        using ActionSession session = new(stage);
        long step = 0;

        // Seed pack items and injure the player so every paused-menu action has a meaningful effect.
        stage.Call(_ =>
        {
            session.Inventory.Grant("bandage", 2);  // slot 0
            session.Inventory.Grant("cloth", 4);    // slot 1
            session.Inventory.Grant("hide", 2);     // slot 2 (with cloth -> crafts bandage)
            session.Inventory.Grant("hat", 1);      // slot 3
            session.Player.Vitals.TakeHit(12, "baseline");
        });

        int optionCalls = 0;
        session.Actions.ChooseOption = (name, val) =>
        {
            optionCalls++;
            return $"{name}={val}";
        };

        Vector3 feetBefore = session.Player.WorldFeetPosition;
        long simStepBefore = session.Step;

        void ClaimPaused(string label, string json)
        {
            session.StepPausedMenu(InputEvents.UiAction(json));
            rec.Line(step++, label, null, string.Create(CultureInfo.InvariantCulture,
                $"{session.Actions.Readout()} | sel={session.Inventory.Selected} hp={session.Player.Vitals.State.Health}/{session.Player.Vitals.MaximumHealth} "
                + $"slots=[{DescribeSlots(session.Inventory)}] worn=[{DescribeWorn(session.Inventory)}]"));
        }

        // 1. All 8 allowed Player Menu actions succeed while paused (#11784 R11784-22).
        ClaimPaused("paused-select", """{"action":"select","slot":2}""");
        Check.Equal(2, session.Inventory.Selected, "select works while paused");

        ClaimPaused("paused-bind", """{"action":"bind","slot":4,"kind":"action","id":"rest"}""");
        ClaimPaused("paused-move-clears-bind", """{"action":"move","from":0,"to":4,"count":1}""");
        Check.Equal(1, session.Inventory.Held().First(s => s.Slot == 4).Count, "move transfers partial stack while paused");

        ClaimPaused("paused-drop", """{"action":"drop","slot":1,"count":1}""");
        Check.Equal(3, session.Inventory.Count(ItemCatalog.Cloth), "drop discards requested count while paused");

        ClaimPaused("paused-equip", """{"action":"equip","slot":3}""");
        Check.That(session.Inventory.Equipped().Any(e => e.Slot == EquipmentSlot.Head && e.Item == ItemCatalog.Hat),
            "equip wears gear while paused");

        ClaimPaused("paused-unequip", """{"action":"unequip","equipSlot":"head"}""");
        Check.That(!session.Inventory.Equipped().Any(e => e.Slot == EquipmentSlot.Head),
            "unequip stows gear while paused");

        int bandagesBeforeCraft = session.Inventory.Count(ItemCatalog.Bandage);
        ClaimPaused("paused-craft", """{"action":"craft","recipe":"bandage"}""");
        Check.Equal(bandagesBeforeCraft + 2, session.Inventory.Count(ItemCatalog.Bandage),
            "craft creates 2 bandages while paused");
        int hpBeforeUse = session.Player.Vitals.State.Health;
        ClaimPaused("paused-use-named", """{"action":"use","item":"bandage","slot":4}""");
        Check.That(session.Player.Vitals.State.Health > hpBeforeUse, "named bandage use heals while paused");

        // 2. Options apply through UpdateOptions while paused (and are ignored by UpdatePausedMenu).
        ClaimPaused("paused-option", """{"action":"option","name":"fov","value":75}""");
        Check.Equal(1, optionCalls, "option claims still reach UpdateOptions while paused");

        // 3. Disallowed play actions while paused are REFUSED clearly, never silently dropped (#11784 R11784-23).
        string[] disallowed =
        [
            """{"action":"use"}""",
            """{"action":"use","slot":0}""",
            """{"action":"rest"}""",
            """{"action":"talk"}""",
            """{"action":"undo"}""",
            """{"action":"light"}""",
            """{"action":"enter"}""",
            """{"action":"leave"}""",
        ];
        foreach (string payload in disallowed)
        {
            ClaimPaused($"paused-refuse-{JsonDocument.Parse(payload).RootElement.GetProperty("action").GetString()}", payload);
            Check.That(session.Actions.Readout().Contains("resume play to use this action", StringComparison.Ordinal),
                $"disallowed paused claim {payload} must refuse with clear message (#11784)");
        }

        // Simulation never advanced while paused.
        Check.Equal(simStepBefore, session.Step, "paused menu actions do not advance simulation step");
        Check.Equal(feetBefore, session.Player.WorldFeetPosition, "paused menu actions do not move player body");

        // Step 2 (#12727): updated from C07A46BFBE17BE51 -> 46CAE6AF5539B6A1 because a new game's starting
        // pack now carries Pickaxe (slot 9) and BlacksmithHammer (slot 10) in pack slots.
        rec.End("46CAE6AF5539B6A1");
    }

    internal static void RadialAndPayloads(Stage stage)
    {
        Recording rec = new("menu-radial-and-payloads", seed: 12725);
        using ActionSession session = new(stage);
        session.WaitForSpawnGround();
        long step = 0;

        string ReadRadialUndo()
        {
            using JsonDocument doc = JsonDocument.Parse(session.LatestProjectionJson());
            JsonElement radial = doc.RootElement.GetProperty("radialContext");
            bool undoAllowed = radial.GetProperty("undoAllowed").GetBoolean();
            string undoReason = radial.GetProperty("undoReason").GetString() ?? "";
            return $"undoAllowed={undoAllowed} undoReason=[{undoReason}]";
        }

        // 1. Initial projection: undo is unavailable with BuildModule.NothingToUndoReason (#11783 R11783-15).
        session.StepPlay();
        rec.Line(step++, "radial-initial", null, $"{session.Actions.Readout()} | {ReadRadialUndo()}");
        Check.That(ReadRadialUndo().Contains("undoAllowed=False", StringComparison.Ordinal),
            "radial context starts with undoAllowed=False");

        // 2. Place a deterministic debug build stamp on the aimed open face so undo eligibility flips true, then undo via UI action.
        stage.Call(_ =>
        {
            var aim = session.Player.Aim();
            Check.That(aim.Outcome == CraftSurvive.Game.Modules.Terrain.TerrainPickOutcome.Picked,
                "spawn aim hits terrain for deterministic build stamp");
            session.Build.Plate(aim.Adjacent.X, aim.Adjacent.Y, aim.Adjacent.Z, 1, 1, (long)BlockId.Stone);
            Check.That(session.Build.CanUndo, $"debug build stamp enables Undo ({session.Build.Feedback.Message})");
        });
        session.StepPlay();
        rec.Line(step++, "radial-after-stamp", null, $"{session.Actions.Readout()} | {ReadRadialUndo()}");
        Check.That(ReadRadialUndo().Contains("undoAllowed=True", StringComparison.Ordinal),
            "radial context publishes undoAllowed=True once a build stamp can be undone (#11783)");

        session.StepPlay(InputEvents.UiAction("""{"action":"undo"}"""));
        rec.Line(step++, "radial-after-undo", null, $"{session.Actions.Readout()} | {ReadRadialUndo()}");
        Check.That(ReadRadialUndo().Contains("undoAllowed=False", StringComparison.Ordinal),
            "radial context flips back to undoAllowed=False after Undo executes");

        // 3. Radial Talk action routes through Talk hook cleanly.
        bool keeperInFront = false;
        session.Actions.Talk = () => keeperInFront;
        session.StepPlay(InputEvents.UiAction("""{"action":"talk"}"""));
        rec.Line(step++, "talk-nobody", null, session.Actions.Readout());
        Check.That(session.Actions.Readout().Contains("nobody is within reach", StringComparison.Ordinal),
            "talk refuses cleanly when no keeper is faced");

        keeperInFront = true;
        session.StepPlay(InputEvents.UiAction("""{"action":"talk"}"""));
        rec.Line(step++, "talk-keeper", null, session.Actions.Readout());
        Check.That(session.Actions.Readout().Contains("opened conversation", StringComparison.Ordinal),
            "talk accepts when a keeper is faced");

        // 4. Real CraftSurviveProduct.Update Command Radial button routing (#11783):
        // Y (Button3) and Select (Button8) trigger RequestRadialOpen(), incrementing radialOpenSequence
        // in both product state and published UI projection while clearing held player input; while
        // paused (Start / Button9), Y must not open the radial.
        using ProductHarness harness = new();
        long ReadProjectedRadialSeq()
        {
            using JsonDocument doc = JsonDocument.Parse(harness.LatestProjectionJson());
            return doc.RootElement.TryGetProperty("radialOpenSequence", out JsonElement seq) ? seq.GetInt64() : -1L;
        }

        harness.Update(
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
        Check.That(harness.Product.ProbePlayer.Sprinting, "player is sprinting before Y radial request");
        Check.Equal(0L, harness.Product.ProbeRadialOpenSequence, "radialOpenSequence starts at 0");

        // Press Y (ControllerButton.Button3) in live gameplay -> RequestRadialOpen increments sequence & clears input.
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Pressed));
        long seqAfterY = ReadProjectedRadialSeq();
        rec.Line(step++, "radial-y-button", null,
            $"seq={harness.Product.ProbeRadialOpenSequence} projSeq={seqAfterY} sprinting={harness.Product.ProbePlayer.Sprinting}");
        Check.Equal(1L, harness.Product.ProbeRadialOpenSequence, "Y (Button3) increments radialOpenSequence (#11783)");
        Check.Equal(1L, seqAfterY, "UI projection publishes incremented radialOpenSequence after Y (#11783)");
        Check.That(!harness.Product.ProbePlayer.Sprinting, "RequestRadialOpen clears held sprint on Y (#11783)");

        // Close the radial via the real UI screen-focus handoff, resume sprinting, then press Select (ControllerButton.Button8) -> increments sequence to 2 & clears input.
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));
        harness.Update(
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
        Check.That(harness.Product.ProbePlayer.Sprinting, "player resumes sprinting before Select radial request");

        harness.Update(InputEvents.ControllerButton(ControllerButton.Button8, InputEdge.Pressed));
        long seqAfterSelect = ReadProjectedRadialSeq();
        rec.Line(step++, "radial-select-button", null,
            $"seq={harness.Product.ProbeRadialOpenSequence} projSeq={seqAfterSelect} sprinting={harness.Product.ProbePlayer.Sprinting}");
        Check.Equal(2L, harness.Product.ProbeRadialOpenSequence, "Select (Button8) increments radialOpenSequence (#11783)");
        Check.Equal(2L, seqAfterSelect, "UI projection publishes incremented radialOpenSequence after Select (#11783)");
        Check.That(!harness.Product.ProbePlayer.Sprinting, "RequestRadialOpen clears held sprint on Select (#11783)");

        // Close the radial, then pause (ControllerButton.Button9 Start): pressing Y must NOT open the radial while paused.
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
        Check.That(harness.Product.ProbePaused, "Start (Button9) pauses gameplay");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Pressed));
        rec.Line(step++, "radial-ignored-while-paused", null,
            $"paused={harness.Product.ProbePaused} seq={harness.Product.ProbeRadialOpenSequence}");
        Check.Equal(2L, harness.Product.ProbeRadialOpenSequence, "Y does not increment radialOpenSequence while paused");

        // 5. Malformed browser payloads are refused safely and never throw (#8904).
        (string Tag, string Payload)[] badPayloads =
        [
            ("bad-json", "{not valid json"),
            ("missing-action", """{"slot":0}"""),
            ("unknown-action", """{"action":"fly"}"""),
            ("select-neg", """{"action":"select","slot":-1}"""),
            ("select-oob", """{"action":"select","slot":9}"""),
            ("move-oob", """{"action":"move","from":0,"to":99}"""),
            ("use-uppercase", """{"action":"use","item":"Bandage"}"""),
            ("bind-unknown-kind", """{"action":"bind","slot":0,"kind":"spell","id":"fire"}"""),
            ("bind-unknown-action", """{"action":"bind","slot":0,"kind":"action","id":"teleport"}"""),
            ("unequip-unknown", """{"action":"unequip","equipSlot":"wings"}"""),
        ];
        foreach ((string tag, string payload) in badPayloads)
        {
            session.StepPlay(InputEvents.UiAction(payload));
            rec.Line(step++, $"malformed-{tag}", null, session.Actions.Readout());
        }

        rec.End("7B173901F5DC5E63");
    }

    private static string DescribeSlots(InventoryModule inv) =>
        string.Join(",", inv.Held().Select(s => $"{s.Slot}:{s.Item.Id}*{s.Count}"));

    private static string DescribeWorn(InventoryModule inv) =>
        string.Join(",", inv.Equipped().Select(e => $"{EquipmentSlots.Id(e.Slot)}={e.Item.Id}"));
}
