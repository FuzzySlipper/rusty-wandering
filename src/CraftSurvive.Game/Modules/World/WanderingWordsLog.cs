using CraftSurvive.Game.Modules.Towns;
using Rusty.Engine;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Owns Wandering's shared <see cref="TextLog"/> and <see cref="WordsPage"/> (<c>worlds.words</c> /
/// <c>payload:worlds.words.v1</c>, #13195) without requiring <c>--live-debug</c>.
/// <para>
/// Feeds every keeper greeting, conversation reply, action outcome, refusal, survival harm, edit notice,
/// and discovery into one ordered 300-entry log streamed incrementally via <see cref="WordsPage"/>'s
/// <c>have</c>/<c>want</c> acknowledgement protocol.
/// </para>
/// </summary>
internal sealed class WanderingWordsLog : IDisposable
{
    private readonly ProductUiPublisher publisher;
    private TownModule? town;
    private readonly TextLog log = new();
    private readonly WordsPage page = new();
    private bool disposed;

    internal WanderingWordsLog(ProductUiPublisher publisher, TownModule? town = null)
    {
        this.publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        this.town = town;
        this.publisher.OnTextLogged += OnOutcomeLogged;
        if (this.town is not null)
            this.town.OnSpoken += OnTownSpoken;
    }

    /// <summary>Underlying shared <see cref="TextLog"/> (for tests and inspection).</summary>
    internal TextLog Log => log;

    /// <summary>Underlying shared <see cref="WordsPage"/> (for tests and inspection).</summary>
    internal WordsPage Page => page;

    /// <summary>Clears the log on world reset or new expedition, incrementing <see cref="TextLog.Generation"/>.</summary>
    internal void Clear() => log.Clear();

    /// <summary>
    /// Preserves the session's <see cref="TextLog"/> across world creation/reload while incrementing
    /// <see cref="TextLog.Generation"/> via <see cref="TextLog.Clear"/> and rebinding town speech (#13195 R13195-2).
    /// </summary>
    internal void ResetForWorld(TownModule? nextTown)
    {
        if (disposed) return;
        if (town is not null)
            town.OnSpoken -= OnTownSpoken;
        town = nextTown;
        if (town is not null)
            town.OnSpoken += OnTownSpoken;
        log.Clear();
    }

    /// <summary>Detaches the current town and clears the log when returning to title without resetting generation to 0 (#13195 R13195-2).</summary>
    internal void DetachTown()
    {
        if (disposed) return;
        if (town is not null)
        {
            town.OnSpoken -= OnTownSpoken;
            town = null;
        }
        log.Clear();
    }

    /// <summary>Appends a line directly into the player's text log.</summary>
    internal long Add(TextKind kind, string text, string? speaker = null, bool wrong = false) =>
        log.Add(kind, text, speaker: speaker, wrong: wrong);

    /// <summary>Handles incoming <c>worlds.words</c> intents (<c>have</c>/<c>want</c> acknowledgements).</summary>
    internal bool HandleInput(ReadOnlySpan<ProductInputEvent> input)
    {
        if (disposed) return false;
        bool anyHandled = false;
        for (int i = 0; i < input.Length; i++)
        {
            ProductInputEvent ev = input[i];
            if (ev.ValueKind != InputValueKind.ProductPayload || !WordsPage.Intent.Matches(ev))
                continue;
            _ = page.Do(log, console: null, ev);
            anyHandled = true;
        }
        return anyHandled;
    }

    /// <summary>Writes <c>worldsWords</c> incremental log facts into <paramref name="values"/>.</summary>
    internal uint Write(Rusty.Engine.UiValueBuilder values, bool hidden = false) =>
        page.Write(values, log, console: null, hidden: hidden);

    private void OnOutcomeLogged(string kind, string text, string? speaker, bool wrong)
    {
        TextKind parsed = kind switch
        {
            "speech" => TextKind.Speech,
            "happened" => TextKind.Happened,
            "deed" => TextKind.Deed,
            "refusal" => TextKind.Refusal,
            _ => TextKind.Notice,
        };
        log.Add(parsed, text, speaker: speaker, wrong: wrong);
    }

    private void OnTownSpoken(string speaker, string speech, string outcome)
    {
        if (!string.IsNullOrWhiteSpace(speech))
            log.Add(TextKind.Speech, speech, speaker: speaker);
        if (!string.IsNullOrWhiteSpace(outcome))
            log.Add(TextKind.Deed, outcome);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        publisher.OnTextLogged -= OnOutcomeLogged;
        if (town is not null)
            town.OnSpoken -= OnTownSpoken;
    }
}
