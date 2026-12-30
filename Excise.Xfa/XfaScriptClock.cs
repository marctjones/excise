using System.Diagnostics;

namespace Excise.Core.Xfa;

/// <summary>
/// One limit for all the scripts an entry or the opening of a form sets off, over every layout that takes
/// (#2754). A script has limits of its own; hundreds of them, or calculations that set each other off, could
/// still add up to minutes. Counts the time scripts run, not the layout between them.
/// </summary>
internal sealed class XfaScriptClock(CancellationToken stop, TimeSpan? limit = null)
{
    private readonly Stopwatch _clock = new();
    private readonly TimeSpan _limit = limit ?? XfaScripts.TotalTimeLimit;

    /// <summary>Ends the script that is running.</summary>
    public CancellationToken Stop => stop;

    /// <summary>Set where a script may ask the person something; null where there is nobody to ask.</summary>
    public XfaQuestions? Questions { get; init; }

    /// <summary>Why no more scripts run; null while they may.</summary>
    public string? Ended { get; private set; }

    /// <summary>The script that runs now, as problems name it.</summary>
    public string? Running { get; set; }

    public TimeSpan Remaining => _limit > _clock.Elapsed ? _limit - _clock.Elapsed : TimeSpan.Zero;

    /// <summary>Count time until the result is disposed.</summary>
    public Counting Count()
    {
        _clock.Start();
        return new Counting(this);
    }

    /// <summary>Whether another script may start.</summary>
    public bool MayRun()
    {
        if (Ended == null && stop.IsCancellationRequested)
            Ended = "the form's scripts were stopped" + While();
        else if (Ended == null && Remaining == TimeSpan.Zero)
            Ended = $"the form's scripts took longer than {_limit.TotalSeconds:0.#} seconds and were stopped" + While();
        return Ended == null;
    }

    private string While() => Running == null ? "" : $" while {Running} ran";

    internal readonly struct Counting(XfaScriptClock clock) : IDisposable
    {
        public void Dispose() => clock._clock.Stop();
    }
}
