using System.Numerics;
using System.Text.Json.Serialization;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Days;
using RustyWorlds.Handling;
using RustyWorlds.Living;
using RustyWorlds.Noticing;
using RustyWorlds.Questing;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Source-generated JSON context for <see cref="RustyWorlds.Saving.StateSnapshot"/> round-trip fixtures (#13417).
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true)]
[JsonSerializable(typeof(QuestState))]
[JsonSerializable(typeof(JourneyState))]
[JsonSerializable(typeof(ThreatState))]
[JsonSerializable(typeof(CarriedOffState))]
[JsonSerializable(typeof(CarryState))]
[JsonSerializable(typeof(UseBridgeState))]
[JsonSerializable(typeof(ThingsState))]
[JsonSerializable(typeof(KnowledgeState))]
[JsonSerializable(typeof(ClockState))]
[JsonSerializable(typeof(ConditionState))]
[JsonSerializable(typeof(WeatherShelterState))]
[JsonSerializable(typeof(SetOutEntry))]
internal sealed partial class WorldsSnapshotJson : JsonSerializerContext;

internal sealed class SnapshotWitnessRules : IActorMaker<object, object>, IRosterRules, IKnowingRules, IUniformRules
{
    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes) =>
        actor.Add(new Body(new BodySize(0.35f, 1.8f)));
    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;
    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Vector3 SceneOffset(string place) => Vector3.Zero;
    public bool Together(string place, string other) => true;
    public Spot Innermost(in Spot at) => at;
    public bool Within(string place, string around) => true;
    public double Lasts(string holder, Learned learned) => 3600d;
    public float Weighs(string holder, Learned learned) => 1f;
    public string Name(string id) => id;
    public string Time(double at) => $"{at:0}s";
    public string Say(Account account) => account.What;
    public UniformPiece? PieceOf(in Lot lot) => null;
    public IReadOnlyList<Worn> WornBy(string subject) => [];
    public string? TrueSideOf(string subject) => null;
    public Attitude? AgainstDeed(string watcher, string? watcherSide, string victimSide, ReadOnlySpan<char> deed) => null;
}

internal sealed class SnapshotWeatherRules : IWeatherShelterRules
{
    public bool NeedsShelter(ActorId who, double at) => true;
    public InTown? ShelterFor(ActorId who, double at) => null;
}
