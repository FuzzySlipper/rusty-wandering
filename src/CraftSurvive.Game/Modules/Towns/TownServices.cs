using System.Text;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>The conditions a service's lines and choices answer to, read from the world at the visit.</summary>
internal readonly record struct TownConditions(bool Wet, bool Night, bool Port)
{
    internal bool Hold(IReadOnlyCollection<string> when)
    {
        foreach (string tag in when)
        {
            bool holds = tag switch
            {
                "wet" => Wet,
                "dry" => !Wet,
                "night" => Night,
                "day" => !Night,
                "port" => Port,
                "town" => !Port,
                _ => false,
            };
            if (!holds) return false;
        }

        return true;
    }
}

/// <summary>What a service choice asks the expedition's owners to do; talk asks nothing.</summary>
internal readonly record struct TownServiceRequest(string Service, ServiceChoice Choice);

/// <summary>What the expedition's owners did: whether it happened, and its outcome in real game terms.</summary>
internal readonly record struct TownServiceOutcome(bool Done, string Text);

/// <summary>One structured choice currently offered by a town keeper, in stable authored order (#13195).</summary>
internal readonly record struct OfferedTownChoice(string Key, string Label, string Detail, string Reason, string Kind, bool Asked);

/// <summary>What a product-supplied dynamic town topic said and did when chosen (#13247).</summary>
internal readonly record struct TownExtraTopicOutcome(string Speech, string Outcome, bool Done = true, bool EndsConversation = false);

/// <summary>One dynamic topic offered during a town conversation (such as an event-driven frontier ask, #13247).</summary>
internal sealed record TownExtraTopic(
    string Key,
    string Label,
    string Detail,
    string Reason,
    string Kind,
    Func<TownExtraTopicOutcome> Run);

/// <summary>
/// A visit's conversations and services (#9895), from the town content: the welcome, the choices on
/// offer under the visit's conditions, and what each one said and did. A choice that acts (a meal, a
/// rest, supplies) is applied by the product through the existing survival and inventory owners and
/// is then spent for the visit. Talking and browsing do nothing to the expedition.
/// </summary>
internal sealed class TownServices(
    TownContent content,
    TownSite site,
    Func<string, string?>? keeperName = null,
    Func<TownSite, string, IReadOnlyList<TownExtraTopic>>? extraTopics = null)
{
    internal const string Talk = "talk";
    internal const string Trade = "trade";
    private readonly HashSet<(string Service, string Choice)> spent = [];
    private readonly HashSet<(string Service, string Choice)> asked = [];
    private string reply = "", outcome = "";

    internal void Reset()
    {
        spent.Clear();
        Greet();
    }

    internal void Greet()
    {
        asked.Clear();
        (reply, outcome) = ("", "");
    }

    /// <summary>Whether <paramref name="key"/> has already been asked in the current conversation.</summary>
    internal bool WasAsked(string service, string key) => asked.Contains((service, key));

    /// <summary>Display name of the keeper speaking for <paramref name="service"/>.</summary>
    internal string CurrentSpeaker(string service) => NameOf(service);

    /// <summary>Latest spoken line for <paramref name="service"/> (reply if one was recorded, otherwise welcome).</summary>
    internal string CurrentSpeech(string service, TownConditions conditions) =>
        reply.Length > 0 ? reply : Fill(Pick(content.Services[service].Welcome, conditions), service, null);

    /// <summary>Latest action outcome line, or empty string.</summary>
    internal string CurrentOutcome => outcome;

    /// <summary>A choice the service offers now, or none.</summary>
    internal ServiceChoice? Offered(string service, string key, TownConditions conditions) =>
        content.Services.TryGetValue(service, out ServiceDefinition? definition)
            ? definition.Choices.FirstOrDefault(choice => choice.Key == key && conditions.Hold(choice.When))
            : null;

    /// <summary>Why a choice cannot be taken now (spent this visit, or the product's own reason), or none.</summary>
    internal string Unavailable(string service, ServiceChoice choice, Func<ServiceChoice, string?> blocked) =>
        spent.Contains((service, choice.Key)) ? choice.Spent : blocked(choice) ?? "";

    /// <summary>Records a choice's reply and, when it acted, its outcome; one-shot actions are spent for the visit (trade counters stay repeatable).</summary>
    internal void Record(string service, ServiceChoice choice, TownConditions conditions, TownServiceOutcome? acted)
    {
        reply = Fill(Pick(choice.Reply, conditions), service, choice);
        outcome = acted?.Text ?? "";
        asked.Add((service, choice.Key));
        if (acted is { Done: true } && choice.Action != Trade) spent.Add((service, choice.Key));
    }

    /// <summary>Finds a live product-supplied dynamic topic offered at <paramref name="service"/>, or null (#13247).</summary>
    internal TownExtraTopic? FindExtraTopic(string service, string key)
    {
        if (extraTopics is null) return null;
        foreach (TownExtraTopic topic in extraTopics(site, service))
            if (string.Equals(topic.Key, key, StringComparison.Ordinal)) return topic;
        return null;
    }

    /// <summary>Records the reply and outcome of a dynamic topic directly without modifying authored service tables (#13247).</summary>
    internal void RecordDirect(string service, string key, string spokenReply, string actionOutcome)
    {
        reply = spokenReply ?? "";
        outcome = actionOutcome ?? "";
        asked.Add((service, key));
    }

    /// <summary>Structured choices offered now in stable order, carrying availability reasons and asked marks (#13195).</summary>
    internal IReadOnlyList<OfferedTownChoice> DescribeChoices(string service, TownConditions conditions, Func<ServiceChoice, string?> blocked)
    {
        ServiceDefinition definition = content.Services[service];
        List<OfferedTownChoice> result = [];
        foreach (ServiceChoice choice in definition.Choices.Where(choice => conditions.Hold(choice.When)))
        {
            string reason = Unavailable(service, choice, blocked);
            result.Add(new OfferedTownChoice(
                Key: choice.Key,
                Label: Clean(Fill(Pick(choice.Label, conditions), service, choice)),
                Detail: Clean(Fill(choice.Detail, service, choice)),
                Reason: Clean(reason),
                Kind: choice.Action == Talk ? Talk : "service",
                Asked: asked.Contains((service, choice.Key))));
        }

        if (extraTopics is not null)
        {
            foreach (TownExtraTopic extra in extraTopics(site, service))
            {
                result.Add(new OfferedTownChoice(
                    Key: extra.Key,
                    Label: Clean(extra.Label),
                    Detail: Clean(extra.Detail),
                    Reason: Clean(extra.Reason),
                    Kind: string.IsNullOrEmpty(extra.Kind) ? Talk : extra.Kind,
                    Asked: asked.Contains((service, extra.Key))));
            }
        }
        return result;
    }

    /// <summary>The conversation at a service, without its portrait, which the town shows by who is speaking and when.</summary>
    internal TownServiceUiFacts Describe(string service, TownConditions conditions, Func<ServiceChoice, string?> blocked)
    {
        ServiceDefinition definition = content.Services[service];
        string speaker = NameOf(service);
        StringBuilder choices = new();
        foreach (OfferedTownChoice item in DescribeChoices(service, conditions, blocked))
        {
            if (choices.Length > 0) choices.Append(';');
            choices.Append(item.Key).Append('|').Append(item.Label).Append('|')
                .Append(item.Detail).Append('|').Append(item.Reason.Length == 0 ? 1 : 0).Append('|')
                .Append(item.Reason).Append('|').Append(item.Kind);
        }

        string speech = CurrentSpeech(service, conditions);
        return new(speaker, definition.Role, speech, "", choices.ToString(), outcome, content.Hint);
    }

    /// <summary>The first line whose conditions hold; the last line is the fallback.</summary>
    internal static string Pick(IReadOnlyList<TownLine> lines, TownConditions conditions) =>
        (lines.FirstOrDefault(line => conditions.Hold(line.When)) ?? lines[^1]).Text;

    private string NameOf(string service) => keeperName?.Invoke(service) ?? content.Services[service].Role;

    private string Fill(string text, string service, ServiceChoice? choice) => text
        .Replace("{town}", site.Name, StringComparison.Ordinal)
        .Replace("{host}", NameOf(service), StringComparison.Ordinal)
        .Replace("{service}", site.ServiceNames[service], StringComparison.Ordinal)
        .Replace("{allotment}", choice?.Allotment.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal);

    /// <summary>The UI rows use '|' and ';' as separators; authored text never carries them through.</summary>
    private static string Clean(string text) => text.Replace('|', '/').Replace(';', ',');
}
