namespace CraftSurvive.Game.Modules.Actions;

/// <summary>One action offered by the object or world feature the player is currently facing.</summary>
/// <param name="Id">Stable identifier of the use offer (e.g. <c>button</c>, <c>talk</c>, <c>gate</c>, <c>boat</c>, <c>enter</c>, <c>leave</c>).</param>
/// <param name="Label">Short player-facing label for the offer.</param>
/// <param name="Run">Performs the use and returns a refusal/outcome message, or null when handled silently.</param>
internal readonly record struct UseOffer(string Id, string Label, Func<string?> Run);

/// <summary>
/// Press-and-hold interaction controller wired underneath <c>KeyE</c> / controller <c>X</c> (#11308, #12727),
/// matching <see cref="RustyWorlds.Handling.UseKey"/>'s tap-vs-hold contract:
/// <list type="bullet">
/// <item>When a single use is offered, it runs immediately on press so a drifting boat or button never slips away.</item>
/// <item>When several uses are offered, a quick tap runs the first use on release, while holding past
/// <see cref="HoldForSeconds"/> exposes the full offer list for multi-use objects without rework.</item>
/// <item><see cref="LetGo"/> cancels any pending hold cleanly on focus loss or menu handoff.</item>
/// </list>
/// </summary>
internal sealed class WanderingUseKey
{
    /// <summary>How long Use must be held to open a multi-use offer list (matches <see cref="RustyWorlds.Handling.UseKey.HoldFor"/>).</summary>
    internal const float HoldForSeconds = 0.35f;

    private readonly List<UseOffer> pendingOffers = [];
    private readonly List<UseOffer> shownOffers = [];
    private bool down;
    private bool waitingTapOrHold;
    private float heldSeconds;

    /// <summary>Offers currently shown after holding Use on a multi-use object; empty when no list is open.</summary>
    internal IReadOnlyList<UseOffer> Shown => shownOffers;

    /// <summary>Whether a multi-use list is currently shown.</summary>
    internal bool ShowingList => shownOffers.Count > 0;

    /// <summary>Whether the key is currently tracked as held down.</summary>
    internal bool IsDown => down;

    /// <summary>
    /// Advances tap/hold state for one update. Returns <c>(Acted, Outcome)</c> when a use ran or was refused.
    /// </summary>
    internal (bool Acted, string? Outcome) Update(bool pressed, bool isDown, bool released, float elapsedSeconds, Func<IReadOnlyList<UseOffer>> gatherOffers)
    {
        ArgumentNullException.ThrowIfNull(gatherOffers);

        if (pressed)
        {
            down = true;
            waitingTapOrHold = false;
            heldSeconds = 0f;
            pendingOffers.Clear();

            if (shownOffers.Count > 0)
            {
                UseOffer first = shownOffers[0];
                shownOffers.Clear();
                return (true, first.Run());
            }

            IReadOnlyList<UseOffer> offers = gatherOffers();
            if (offers.Count == 0)
            {
                return (false, null);
            }

            if (offers.Count == 1)
            {
                // Single use executes on press (matching RustyWorlds.Handling.UseKey).
                return (true, offers[0].Run());
            }

            pendingOffers.AddRange(offers);
            waitingTapOrHold = true;
            if (released)
            {
                // Press and release inside one frame -> immediate tap on the first offer.
                down = false;
                waitingTapOrHold = false;
                UseOffer tapped = pendingOffers[0];
                pendingOffers.Clear();
                return (true, tapped.Run());
            }

            return (false, null);
        }

        if (!waitingTapOrHold)
        {
            if (released || !isDown) down = false;
            return (false, null);
        }

        if (released || !isDown)
        {
            down = false;
            waitingTapOrHold = false;
            UseOffer tapped = pendingOffers[0];
            pendingOffers.Clear();
            return (true, tapped.Run());
        }

        heldSeconds += MathF.Max(0f, elapsedSeconds);
        if (heldSeconds >= HoldForSeconds)
        {
            waitingTapOrHold = false;
            shownOffers.Clear();
            shownOffers.AddRange(pendingOffers);
            pendingOffers.Clear();
            return (true, null);
        }

        return (false, null);
    }

    /// <summary>Forgets any held press on focus loss or menu handoff without firing a tap.</summary>
    internal void LetGo()
    {
        down = false;
        waitingTapOrHold = false;
        heldSeconds = 0f;
        pendingOffers.Clear();
        shownOffers.Clear();
    }
}
