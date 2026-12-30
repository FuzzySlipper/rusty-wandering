using System.Globalization;
using CraftSurvive.Game.Modules.Towns;
using Rusty.Engine;
using RustyWorlds.Conversing;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Adapts Wandering's <see cref="TownModule"/> onto Rusty Worlds' <see cref="TalkView"/> and <see cref="TalkPage"/>
/// (<c>worlds.talk</c> / <c>payload:worlds.talk.v1</c>, #13195) while preserving Wandering's live 3D
/// <c>rusty-parahuman</c> portrait cutout (<c>viewport.anchor</c>) and town service execution.
/// <para>
/// Topics stay in stable authored order across answers so selection never jumps under the player's hand,
/// asked questions carry a <c>✓</c> mark, disabled follow-ups remain reachable with their reason, and clicks
/// validate both topic id and label (rule 9).
/// </para>
/// </summary>
internal sealed class WanderingTownTalk : ITalkViewRules
{
    private readonly TownModule town;
    private readonly Func<TownServiceRequest, TownServiceOutcome> applyService;
    private readonly Func<TownSite, TownConditions> conditionsNow;
    private readonly Action? onChanged;
    private readonly TalkView view;
    private readonly TalkPage page = new();

    private string? syncedWho;
    private ulong syncedVisit;
    private string lastSaid = string.Empty;
    private bool partingFromView;

    internal WanderingTownTalk(
        TownModule town,
        Func<TownServiceRequest, TownServiceOutcome> applyService,
        Func<TownSite, TownConditions> conditionsNow,
        Action? onChanged = null)
    {
        this.town = town ?? throw new ArgumentNullException(nameof(town));
        this.applyService = applyService ?? throw new ArgumentNullException(nameof(applyService));
        this.conditionsNow = conditionsNow ?? throw new ArgumentNullException(nameof(conditionsNow));
        this.onChanged = onChanged;
        view = new TalkView(this);
    }

    /// <summary>Underlying shared <see cref="TalkView"/> (for tests and inspection).</summary>
    internal TalkView View => view;

    /// <summary>Underlying shared <see cref="TalkPage"/> (for tests and inspection).</summary>
    internal TalkPage Page => page;

    /// <summary>Latest refusal or status sentence shown on the conversation panel.</summary>
    internal string LastSaid => lastSaid;

    /// <summary>Keeps <see cref="TalkView"/> synchronized with <see cref="TownModule.Open"/> and the active visit.</summary>
    internal void Sync()
    {
        if (!town.Open || town.Selected is not PlacedService selected)
        {
            if (view.IsOpen)
            {
                partingFromView = true;
                try { view.Close(); }
                finally { partingFromView = false; }
            }
            syncedWho = null;
            syncedVisit = 0;
            lastSaid = string.Empty;
            return;
        }

        string who = $"{town.Visit.ToString(CultureInfo.InvariantCulture)}:{selected.Service}";
        if (!view.IsOpen || !string.Equals(syncedWho, who, StringComparison.Ordinal) || syncedVisit != town.Visit)
        {
            syncedWho = who;
            syncedVisit = town.Visit;
            lastSaid = string.Empty;
            _ = view.Open(who);
        }
        else
        {
            _ = view.Look();
        }
    }

    /// <summary>Writes <c>worldsTalk</c> into the product's <see cref="Rusty.Engine.UiValueBuilder"/>, or null while closed.</summary>
    internal uint Write(Rusty.Engine.UiValueBuilder values, Func<int, string>? numberLabel = null, string keys = "")
    {
        Sync();
        if (!view.IsOpen) return page.Write(values, null);
        return page.Write(values, view, numberLabel, lastSaid, keys);
    }

    /// <summary>Handles incoming <c>worlds.talk</c> product payload intents. True when any conversation input was processed.</summary>
    internal bool HandleInput(ReadOnlySpan<ProductInputEvent> input)
    {
        bool anyHandled = false;
        for (int i = 0; i < input.Length; i++)
        {
            ProductInputEvent ev = input[i];
            if (ev.ValueKind != InputValueKind.ProductPayload || !TalkPage.Intent.Matches(ev))
                continue;

            Sync();
            if (!page.Do(view, ev, out Refusal? refused))
                continue;

            anyHandled = true;
            lastSaid = refused?.Why ?? string.Empty;
            Sync();
            onChanged?.Invoke();
        }

        return anyHandled;
    }

    // --- ITalkViewRules ---

    public string Name(string id) => town.CurrentSpeakerName;

    public void Topics(string id, List<TalkTopic> into)
    {
        if (!town.Open) return;
        IReadOnlyList<OfferedTownChoice> choices = town.CurrentChoices;
        for (int i = 0; i < choices.Count; i++)
        {
            OfferedTownChoice one = choices[i];
            into.Add(new TalkTopic(one.Key, one.Label)
            {
                WhyNot = one.Reason.Length > 0 ? one.Reason : null,
                Asked = one.Asked,
            });
        }
    }

    public TalkReply Ask(string id, string topicId)
    {
        string? reply = town.AskTopic(topicId, applyService, conditionsNow, out string? refusal, out bool ended);
        if (refusal is { Length: > 0 })
            return new TalkReply(string.Empty) { Refused = new Refusal(RefusalKind.AgainstTheRules, refusal), Ends = ended };

        return new TalkReply(reply ?? string.Empty) { Ends = ended };
    }

    public string? WhyLost(string id) => town.Open ? null : "The conversation has ended.";

    public void Part(string id)
    {
        if (!partingFromView && town.Open)
            town.Back();
    }
}
