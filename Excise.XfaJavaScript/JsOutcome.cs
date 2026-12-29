namespace Excise.XfaJavaScript;

/// <summary>How far a script got.</summary>
public enum JsStatus
{
    /// <summary>The script finished.</summary>
    Completed,

    /// <summary>The script is outside what the library runs or is not JavaScript. None of it ran.</summary>
    Refused,

    /// <summary>
    /// The script started and did not finish: it threw an error, reached a limit, was cancelled, or needed
    /// something the library does not have. What it did to the host before that is still done, so a caller
    /// that wants all or nothing has to put the host back.
    /// </summary>
    Stopped,
}

/// <summary>The result of checking or running one script.</summary>
public sealed class JsOutcome
{
    private JsOutcome(JsStatus status, object? value, string? reason, JsLimit limit = JsLimit.None)
    {
        Limit = limit;
        Status = status;
        Value = value;
        Reason = reason;
    }

    /// <summary>Whether the script finished, never started, or stopped part-way.</summary>
    public JsStatus Status { get; }

    /// <summary>True when the script finished.</summary>
    public bool Ran => Status == JsStatus.Completed;

    /// <summary>
    /// The value of the last expression statement that ran, or <see cref="JsUndefined.Value"/> when none
    /// did. Null unless <see cref="Ran"/> is true. The types are those of <see cref="IJsObject"/>.
    /// </summary>
    public object? Value { get; }

    /// <summary>
    /// Why the script did not finish: the construct, the limit, the syntax fault or the script's own error.
    /// Null when <see cref="Ran"/> is true.
    /// </summary>
    public string? Reason { get; }

    /// <summary>The bound that ended a <see cref="JsStatus.Stopped"/> script, when one did.</summary>
    public JsLimit Limit { get; }

    internal static JsOutcome Completed(object? value) => new(JsStatus.Completed, value, null);

    internal static JsOutcome Refused(string reason) => new(JsStatus.Refused, null, reason);

    internal static JsOutcome Stopped(string reason, JsLimit limit = JsLimit.None) => new(JsStatus.Stopped, null, reason, limit);
}
