namespace Excise.XfaJavaScript;

/// <summary>The result of checking or running one script.</summary>
public sealed class JsOutcome
{
    private JsOutcome(bool ran, object? value, string? refusal)
    {
        Ran = ran;
        Value = value;
        Refusal = refusal;
    }

    /// <summary>True when the script was in stage 1 and finished.</summary>
    public bool Ran { get; }

    /// <summary>The value of the last expression, when <see cref="Ran"/> is true.</summary>
    public object? Value { get; }

    /// <summary>
    /// Why the script was not run, when <see cref="Ran"/> is false. The name of the
    /// construct, the limit, or the syntax fault is in this text.
    /// </summary>
    public string? Refusal { get; }

    internal static JsOutcome Ok(object? value) => new(true, value, null);

    internal static JsOutcome Refused(string reason) => new(false, null, reason);
}
