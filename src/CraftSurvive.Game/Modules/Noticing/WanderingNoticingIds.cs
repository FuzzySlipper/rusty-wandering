using System.Globalization;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Noticing;
using RustyWorlds.Weather;

namespace CraftSurvive.Game.Modules.Noticing;

/// <summary>
/// Canonical holder/watcher/subject identifiers, named sound-carry distances, trace lifetimes,
/// weather-hiding constants, and <see cref="Taking"/> profiles for Wandering Years' shared
/// <see cref="RustyWorlds.Noticing.Noticing"/> integration (#13112, <c>docs/noticing.md</c>).
/// </summary>
internal static class WanderingNoticingIds
{
    /// <summary>Canonical subject &amp; holder id for the player.</summary>
    internal const string PlayerId = "player";

    /// <summary>Canonical overworld place name matching <c>GameActors.Land</c>.</summary>
    internal const string LandPlace = "land";

    /// <summary>Player body dimensions used for shared Noticing subjects.</summary>
    internal const float PlayerRadiusMetres = 0.35f;
    internal const float PlayerStandingHeightMetres = 1.8f;
    internal const float PlayerCrouchedHeightMetres = 1.0f;

    private const string CreaturePrefix = "creature:";
    private const string WildlifePrefix = "wildlife:";
    private const string PersonPrefix = "person:";
    private const string ShopTracePrefix = "shop:";
    private const string SporeTracePrefix = "spores:";
    private const string TraceSubjectPrefix = "trace:";

    // Named sound carry distances in open air (metres, matching docs/noticing.md & FogRules).
    internal const float WalkingStepCarryMetres = 8f;
    internal const float RunningStepCarryMetres = 18f;
    internal const float JumpCarryMetres = 10f;
    internal const float LandingCarryMetres = 14f;
    internal const float HardLandingCarryMetres = 24f;
    internal const float SplashCarryMetres = 15f;
    internal const float MeleeSwingCarryMetres = 18f;
    internal const float TownBlowCarryMetres = 28f;
    internal const float GunshotBaseCarryMetres = 90f;
    internal const float GunshotCarryPerGramMetres = 3.5f;
    internal const float GunshotMaxCarryMetres = 160f;
    internal const float BlastBaseCarryMetres = 100f;
    internal const float BlastCarryPerRadiusMetres = 16f;
    internal const float BlastMaxCarryMetres = 180f;
    internal const float DefaultPackCallCarryMetres = 32f;
    internal const float DoorCreakCarryMetres = 14f;

    // Sight & awareness tuning constants (named, zero magic numbers in behaviour).
    internal const float HostileNightSightFactor = 1.5f;
    internal const float SporeMarkSightFactor = 4.0f;
    internal const float RestingHearingFactor = 0.45f;
    internal const float IndoorsHearingFactor = 0.50f;
    internal const float FogFoeMistHearingFactor = 1.6f;
    internal const float DefaultPlayerStandingLight = 1.0f;
    internal const float NightAmbientLight = 0.12f;
    internal const float LanternPlayerLight = 0.75f;
    internal const float DaylightEyeHeightMetres = 1.5f;
    internal const float TownspersonEyeHeightMetres = 1.55f;
    internal const float WildlifeEyeHeightShare = 0.8f;
    internal const float OverlayReachMetres = 64f;
    internal const float CreatureAlertSoundThreshold = 0.35f;
    internal const float WildlifeStartleCarryThreshold = 35f;
    internal const float TownAlarmCarryThreshold = 24f;
    internal const float TownCloseGunshotMetres = 75f;
    internal const float TownCloseBlastMetres = 95f;
    internal const float GunflashPlainFactor = 3.0f;
    internal const float TownBlowPlainFactor = 3.5f;
    internal const float TheftPlainFactor = 2.5f;
    /// <summary>Smoke transmittance threshold below which dense smoke hides targets completely, matching <c>PowderSmokeRules.SightHiddenBelow</c> (#12436, #13112 R13112-5).</summary>
    internal const float SmokeSightHiddenBelow = 0.18f;
    internal static bool SmokeHidesTarget(float transmittance) => transmittance < SmokeSightHiddenBelow;
    internal static readonly float AnimalAheadCosine = MathF.Cos(MathF.PI / 4f);
    internal static readonly float AnimalBesideCosine = MathF.Cos(100f * MathF.PI / 180f);
    internal const float AnimalSideFacingFactor = 0.6f;
    internal const float AnimalRearFacingFactor = 0.35f;
    internal const string InfluenceSideFacing = "in the corner of the eye";
    internal const string InfluenceRearFacing = "behind";

    /// <summary>Maximum age of any persisted trace (half a game day on <see cref="WorldClock"/>); pruned via <see cref="Traces.Forget"/> before every save (#13123).</summary>
    internal const double MaxTraceLifetimeSeconds = WorldClock.DaySeconds / 2d;

    internal const double ShotTraceLifetimeSeconds = WorldClock.DaySeconds / 16d;
    internal const double BlastTraceLifetimeSeconds = WorldClock.DaySeconds / 4d;
    internal const double SporeTraceLifetimeSeconds = 60d;
    internal const double TracksTraceLifetimeSeconds = WorldClock.DaySeconds / 8d;
    internal const double MissingGoodsTraceLifetimeSeconds = WorldClock.DaySeconds / 2d;

    /// <summary>Named trace kinds left in <see cref="Traces"/>.</summary>
    internal const string TraceShot = "shot";
    internal const string TraceBlast = "blast-crater";
    internal const string TraceSpores = "spores";
    internal const string TraceMissingGoods = "missing-goods";
    internal const string TraceTracks = "tracks";

    /// <summary>Named account "what" tokens stored in <see cref="Knowledge"/>.</summary>
    internal const string AccountSeen = "seen";
    internal const string AccountHeard = "heard";
    internal const string AccountShot = "shot";
    internal const string AccountBlast = "blast";
    internal const string AccountStruck = "struck";
    internal const string AccountStolen = "stolen";
    internal const string AccountMissingGoods = "missing-goods";
    internal const string AccountPackCall = "pack-call";
    internal const string AccountFootsteps = "footsteps";
    internal const string AccountSpores = "spores";
    internal const string AccountRoadSpotted = "road-spotted";
    internal const string AccountRoadTracks = "road-tracks";
    internal const string AccountRoadDispatch = "road-dispatch";
    internal const string AccountQuestDone = "quest-done";
    internal const string DispatchHolder = "dispatch";
    internal const double RoadSightingMatterSeconds = WorldClock.DaySeconds;
    internal const double RoadDispatchMatterSeconds = 2d * WorldClock.DaySeconds;
    internal const float RoadTravellerDriftSpeedMetresPerSecond = 4.0f;

    /// <summary>Named influence labels reported in <see cref="Reason.Each"/>.</summary>
    internal const string InfluenceSmoke = "smoke";
    internal const string InfluenceNightSight = "night-sight";
    internal const string InfluenceSpores = "spores";
    internal const string InfluenceDownwind = "downwind";
    internal const string InfluenceSealed = "sealed";
    internal const string InfluenceResting = "resting";
    internal const string InfluenceIndoors = "indoors";
    internal const string InfluenceMistEar = "mist-ear";
    internal const string InfluenceBehindWall = "wall";
    internal const string InfluenceRangeCap = "out-of-range";

    /// <summary>Shared weather visibility and sound-drowning rules over Engine <c>WeatherAir</c>.</summary>
    internal static readonly WeatherHides WeatherRules = new(
        SeesInRain: 140f,
        SeesInSnow: 90f,
        Drowns: 8f);

    /// <summary>
    /// Zero-chance deterministic profile for Wandering's puzzle creatures (draft-hounds, fog foes,
    /// ruin fixtures, sifters, menders, carriers — Patch decision #1, <c>docs/noticing.md</c>).
    /// <see cref="Taking.Fades"/> is the per-second decay rate (0.05/s = fades over 20s).
    /// </summary>
    internal static readonly Taking PuzzleCreatureTaking = new()
    {
        Fades = 0.05f,
        Warns = 0f,
        Follows = 1.5f,
        Chance = 0f,
    };

    /// <summary>Above-ground &amp; general hostile creature profile: brief uneasy warning and deterministic timing.</summary>
    internal static readonly Taking HostileCreatureTaking = new()
    {
        Fades = 0.05f,
        Warns = 0.5f,
        Follows = 1.5f,
        Chance = 0f,
    };

    /// <summary>Grazing wildlife profile: quarter-chance variation matching Patch decision #1.</summary>
    internal static readonly Taking WildlifeTaking = new()
    {
        Fades = 0.05f,
        Warns = 0.5f,
        Follows = 1.5f,
        Chance = 0.25f,
    };

    /// <summary>Town resident profile: quarter-chance variation and half-second uneasy warning.</summary>
    internal static readonly Taking TownspersonTaking = new()
    {
        Fades = 0.05f,
        Warns = 0.5f,
        Follows = 1.5f,
        Chance = 0.25f,
    };

    internal static string CreatureId(int id) =>
        string.Create(CultureInfo.InvariantCulture, $"{CreaturePrefix}{id}");

    internal static bool TryParseCreatureId(string id, out int creatureId)
    {
        if (id.StartsWith(CreaturePrefix, StringComparison.Ordinal)
            && int.TryParse(id.AsSpan(CreaturePrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out creatureId))
        {
            return true;
        }

        creatureId = 0;
        return false;
    }

    internal static string WildlifeId(string herdKey, int number) =>
        string.Create(CultureInfo.InvariantCulture, $"{WildlifePrefix}{herdKey}#{number}");

    internal static bool TryParseWildlifeId(string id, out string herdKey, out int number)
    {
        if (id.StartsWith(WildlifePrefix, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> rest = id.AsSpan(WildlifePrefix.Length);
            int hash = rest.LastIndexOf('#');
            if (hash > 0
                && int.TryParse(rest[(hash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                herdKey = rest[..hash].ToString();
                return true;
            }
        }

        herdKey = string.Empty;
        number = 0;
        return false;
    }

    internal static string PersonHolderId(PersonId id) => $"{PersonPrefix}{id.ShortHex}";

    internal static bool TryParsePersonId(string id, out string shortHex)
    {
        if (id.StartsWith(PersonPrefix, StringComparison.Ordinal) && id.Length > PersonPrefix.Length)
        {
            shortHex = id[PersonPrefix.Length..];
            return true;
        }

        shortHex = string.Empty;
        return false;
    }

    internal static string ShopTraceOn(string shopKey) => $"{ShopTracePrefix}{shopKey}";

    internal static string SporeTraceOn(int creatureId) =>
        string.Create(CultureInfo.InvariantCulture, $"{SporeTracePrefix}{creatureId}");

    internal static string TraceSubjectId(long traceNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"{TraceSubjectPrefix}{traceNumber}");

    internal static bool IsTraceSubject(string id) => id.StartsWith(TraceSubjectPrefix, StringComparison.Ordinal);

    internal static float GunshotCarryMetres(float powderGrams) =>
        Math.Clamp(GunshotBaseCarryMetres + (MathF.Max(0f, powderGrams) * GunshotCarryPerGramMetres), GunshotBaseCarryMetres, GunshotMaxCarryMetres);

    internal static float BlastCarryMetres(float radiusMetres) =>
        Math.Clamp(BlastBaseCarryMetres + (MathF.Max(0f, radiusMetres) * BlastCarryPerRadiusMetres), BlastBaseCarryMetres, BlastMaxCarryMetres);
}
