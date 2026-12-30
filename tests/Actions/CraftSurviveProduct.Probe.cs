using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Moving;

namespace CraftSurvive.Game;

/// <summary>
/// Test-only observation probes on <see cref="CraftSurviveProduct"/> compiled solely into
/// <c>tests/Actions</c> so baseline recordings can inspect real product routing (observer-camera
/// handoff #11667, Command Radial button handling #11783, MenuOpen &amp; combat-vs-dig #12727)
/// without altering production sources.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    internal PlayerController ProbePlayer => player;

    internal CombatModule ProbeCombat => combat;

    internal Modules.Manipulation.BlastModule ProbeBlast => blast;

    internal CreatureModule ProbeCreatures => creatures;

    internal Modules.Wildlife.WildlifeModule ProbeWildlife => wildlife;

    internal GameActors ProbeActors => actors;

    internal WorldFrame ProbeFrame => frame;

    internal PlayerActionModule ProbeActions => actions;

    internal InventoryModule ProbeInventory => inventory;

    internal Holdings ProbeHoldings => holdings;

    internal QuestsModule ProbeQuests => quests;

    internal WanderingNoticingModule? ProbeNoticing => noticing;

    internal WanderingTradeModule ProbeTrade => trade;

    internal bool ProbeFlushExpeditionSaves() => FlushExpeditionSaves();

    internal SurvivalModule ProbeSurvival => survival;

    internal WorldConditionsModule ProbeConditions => conditions;

    internal WanderingOptions ProbeOptions => options;

    internal TerrainWorld ProbeTerrain => terrain;

    internal WorldThingsModule ProbeThings => worldThings;

    internal Modules.Manipulation.BlockEntityIndex ProbeEntities => entities;

    internal WorldBarriers ProbeBarriers => worldBarriers;

    internal PowderSmokeModule ProbePowderSmoke => powderSmoke;

    internal ProductStore ProbeStore => store;

    internal ExpeditionAutosave? ProbeAutosave => autosave;

    internal IEngineContext ProbeEngine => engine;

    internal ProductUiPublisher ProbeUi => ui;

    internal ObserverCamera ProbeObserverCamera => observerCamera;

    internal WanderingPackScreen ProbePackScreen => packScreen;

    internal TownModule ProbeTown => town;

    internal bool ProbePaused => paused;

    internal bool ProbeOnTitle => OnTitle;

    internal long ProbeRadialOpenSequence => radialOpenSequence;

    internal long ProbeScreenOpenSequence => screenOpenSequence;

    internal string ProbeScreenOpenTarget => screenOpenTarget;

    internal void ProbeEnterPlay() => EnterPlay();

    internal void ProbeEnterObserverOverhead(Vector3 focusWorld, float altitudeMetres) =>
        observerCamera.EnterOverheadTown(focusWorld, altitudeMetres);

    internal void ProbeExitObserver() => observerCamera.Reset(() =>
    {
        player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
        player.ActivateCamera();
    });

    internal void ProbeSetWorldTimePaused(bool pausedState) => simulationTime.TrySetScale(pausedState ? 0d : 1d);

    internal void ProbeSetMapOpen(bool open) => mapOpen = open;

    internal void ProbeSetScreenFocus(string? owner)
    {
        explicitScreenFocusOwner = owner;
        if (!worldBuilt) return;
        if (owner is not null)
            player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, owner);
        else if (!paused && !OnTitle && !town.Open && !mapOpen && !observerCamera.Active && !packScreen.IsOpen && !worldThings.IsUseMenuOpen)
            player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
    }

    internal ViewDebugModule ProbeCreateViewDebug() => new(
        () => worldBuilt ? player.Camera : null,
        () => worldBuilt ? player.InputState : null,
        () => worldBuilt ? player.Motion : null,
        () => worldBuilt ? player.LocalEyePosition : Vector3.Zero);
}
