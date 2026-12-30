using System.Globalization;
using RustyWorlds.Developing;
using RustyWorlds.Saving;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Coordinates Wandering's automatic saves over <see cref="RustyWorlds.Saving.Autosave"/> and
/// <see cref="RustyWorlds.Developing.Meddling"/> (docs/saving.md, #12510): keeps Wandering's multi-file
/// save layout while writing related state together (including pack, worn gear, sled goods and survival
/// tracks in one atomic <see cref="Inventory.Holdings"/> write) only at good moments, never during a
/// fall, blow, shot in flight, pack use, fight, conversation, load, travel march, defeat, or diagnostic
/// time/weather meddling (#11666).
/// </summary>
internal sealed class ExpeditionAutosave
{
    /// <summary>Shortest gap between two automatic saves, in seconds of active play.</summary>
    internal const double LeastApartSeconds = 15d;

    /// <summary>Periodic automatic save cadence, in seconds of active play (menus and pauses do not count).</summary>
    internal const double PeriodicIntervalSeconds = 60d;

    /// <summary>Reason names registered on <see cref="Autosave"/>.</summary>
    internal const string Playing = "playing";
    internal const string Provisions = "provisions";
    internal const string Arriving = "arriving";
    internal const string Town = "town";
    internal const string Rest = "rest";
    internal const string Journey = "journey";
    internal const string Sled = "sled";
    internal const string Title = "title";
    internal const string Quitting = "quitting";

    /// <summary>Bad-moment names registered on <see cref="Autosave"/> via <see cref="Autosave.NotWhile"/>.</summary>
    internal const string BadFall = "a fall";
    internal const string BadBlow = "a blow";
    internal const string BadShot = "a shot in flight";
    internal const string BadUsing = "using something";
    internal const string BadFight = "a fight";
    internal const string BadConversation = "a conversation";
    internal const string BadLoading = "loading";
    internal const string BadHoursPassing = "hours passing";
    internal const string BadDefeated = "defeated";

    /// <summary>Notice shown once when an automatic save fails to write.</summary>
    internal const string FailureNotice = "The expedition couldn't be saved.";

    private readonly Func<bool> isOn;
    private readonly Func<bool> writeAll;
    private readonly Action<string>? onFailureNotice;
    private readonly Autosave autosave;

    internal ExpeditionAutosave(
        Func<bool> isDiagnosticSuppressed,
        Func<bool> writeAll,
        Action<string>? onFailureNotice = null,
        double leastApartSeconds = LeastApartSeconds,
        double periodicIntervalSeconds = PeriodicIntervalSeconds,
        Meddling? meddling = null)
    {
        ArgumentNullException.ThrowIfNull(isDiagnosticSuppressed);
        this.writeAll = writeAll ?? throw new ArgumentNullException(nameof(writeAll));
        this.onFailureNotice = onFailureNotice;
        Meddling = meddling ?? new Meddling();
        isOn = () => !isDiagnosticSuppressed() && !Meddling.Happened;
        autosave = new Autosave(leastApartSeconds, isOn);
        autosave.Every(Playing, () => periodicIntervalSeconds);
        autosave.For(Provisions);
        autosave.For(Arriving);
        autosave.For(Town);
        autosave.For(Rest);
        autosave.For(Journey);
        autosave.For(Sled);
        autosave.For(Title);
        autosave.For(Quitting);
    }

    /// <summary>Tracks developer meddling (time scaling, explicit stepping, jumps) that turns autosave off until restart/load.</summary>
    internal Meddling Meddling { get; }

    /// <summary>Whether an automatic save is waiting for a good moment or the shortest gap.</summary>
    internal bool IsDue => autosave.IsDue;

    /// <summary>Why this moment is not a good one to save, or null when it is.</summary>
    internal string? NotNow => autosave.NotNow;

    /// <summary>Whether automatic saving is currently permitted.</summary>
    internal bool IsOn => isOn();

    /// <summary>Total successful automatic saves in this session.</summary>
    internal long Saves { get; private set; }

    /// <summary>Reasons that triggered the most recent save attempt, if any.</summary>
    internal IReadOnlyList<string> LastReasons { get; private set; } = [];

    /// <summary>Whether the most recent automatic save attempt failed.</summary>
    internal bool LastFailed { get; private set; }

    /// <summary>Registers a bad-moment predicate during which automatic saves wait.</summary>
    internal void NotWhile(string name, Func<bool> isSo) => autosave.NotWhile(name, isSo);

    /// <summary>Records active play time toward periodic saves and minimum spacing (never call while paused or in menus).</summary>
    internal void Passed(double seconds)
    {
        if (seconds > 0d && double.IsFinite(seconds))
            autosave.Passed(seconds);
    }

    /// <summary>Marks a save due for <paramref name="reason"/> at the next good moment.</summary>
    internal void Ask(string reason) => autosave.Ask(reason);

    /// <summary>Records developer meddling that stops automatic saves until a fresh world begins.</summary>
    internal string MarkMeddled(string what) => Meddling.Did(what);

    /// <summary>Checks once per update (including while paused or waiting) and flushes if due at a good moment.</summary>
    internal bool Poll() => autosave.Look() is { } reasons && Execute(reasons);

    /// <summary>
    /// Saves immediately for something that cannot wait (rest, camp, journey stop, quitting) if enabled and at a good moment.
    /// </summary>
    internal bool SaveNow(string reason, bool evenSoSoon = false) =>
        autosave.Now(reason, evenSoSoon) is { } reasons && Execute(reasons);

    /// <summary>Notifies <see cref="Autosave"/> that the world was saved explicitly, clearing due reasons and resetting timers.</summary>
    internal void NoteSaved() => autosave.SavedByHand();

    /// <summary>Starts a fresh session over the world, clearing meddling and resetting autosave timers.</summary>
    internal void Reset()
    {
        Meddling.Begin();
        autosave.SavedByHand();
        LastFailed = false;
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"autosave on={IsOn} due={IsDue} notNow={NotNow ?? "none"} saves={Saves} lastFailed={LastFailed} meddled={Meddling.By ?? "none"} lastReasons=[{string.Join(", ", LastReasons)}]");

    private bool Execute(IReadOnlyList<string> reasons)
    {
        LastReasons = [.. reasons];
        bool ok = false;
        try
        {
            ok = writeAll();
        }
        catch
        {
            autosave.NotWritten();
            throw;
        }

        if (ok)
        {
            autosave.Written();
            Saves++;
            LastFailed = false;
            return true;
        }

        LastFailed = true;
        if (autosave.NotWritten())
            onFailureNotice?.Invoke(FailureNotice);
        return false;
    }
}
