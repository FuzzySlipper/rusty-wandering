using System.Diagnostics;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Waits and budgets judged by the work this process does, not by the clock, so a lane means the same on a busy machine as on an
/// idle one. A lane that gets little of the machine waits longer; one that is stuck still fails: a wait that spins or has grown
/// far past its cost overruns its processor budget, and one whose work has stopped uses next to no processor time.
/// </summary>
internal static class Work
{
    /// <summary>A wait is stuck when this long passes with less than <see cref="StallWork"/> done.</summary>
    private static readonly TimeSpan StallWindow = TimeSpan.FromMinutes(2);
    /// <summary>More than polling and an idle runtime use over a <see cref="StallWindow"/>, and under 3% of one core.</summary>
    private static readonly TimeSpan StallWork = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromMilliseconds(20);

    /// <summary>Processor time this process has used, over all its threads.</summary>
    internal static TimeSpan Used => Environment.CpuUsage.TotalTime;

    /// <summary>
    /// Polls until <paramref name="done"/> or until the work is stuck. <paramref name="budget"/> is processor time over all threads:
    /// several times what the work costs, as sharing a core's caches makes the same work cost more.
    /// </summary>
    internal static Wait Until(Func<bool> done, TimeSpan budget, TimeSpan? poll = null)
    {
        ArgumentNullException.ThrowIfNull(done);
        TimeSpan from = Used, windowWork = from;
        long started = Stopwatch.GetTimestamp(), window = started;
        while (true)
        {
            // Read before asking, so work that finishes as the budget runs out still counts as done.
            TimeSpan used = Used;
            string? stuck = null;
            if (used - from > budget) stuck = "over its processor budget";
            else if (Stopwatch.GetElapsedTime(window) > StallWindow)
            {
                if (used - windowWork < StallWork) stuck = "stalled";
                (window, windowWork) = (Stopwatch.GetTimestamp(), used);
            }

            bool finished = done();
            if (finished || stuck is not null) return new(finished, Stopwatch.GetElapsedTime(started), Used - from, finished ? "done" : stuck!);
            Thread.Sleep(poll ?? DefaultPoll);
        }
    }

    /// <summary>What a wait came to; it prints its outcome, wall time and processor time.</summary>
    internal readonly record struct Wait(bool Done, TimeSpan Elapsed, TimeSpan Processor, string Outcome)
    {
        public override string ToString() => FormattableString.Invariant(
            $"{Outcome}: {Elapsed.TotalMilliseconds:F0} ms, {Processor.TotalMilliseconds:F0} ms of processor");
    }
}
