namespace Excise.XfaJavaScript;

/// <summary>
/// Stage 1 JavaScript for XFA forms (#2754). A script that uses a loop, a function,
/// a pattern or a date is refused and named, and is not run. Nothing in this library
/// opens a file, uses the network or talks to the computer.
/// </summary>
public static class JsEngine
{
    /// <summary>
    /// Read <paramref name="source"/> without running it. Completed means stage 1 can start it; the script
    /// may still stop part-way.
    /// </summary>
    public static JsOutcome Check(string source, JsLimits? limits = null) =>
        TryParse(source, limits ?? new JsLimits(), out _) is { } reason
            ? JsOutcome.Refused(reason)
            : JsOutcome.Completed(null);

    /// <summary>Run <paramref name="source"/> if it is in stage 1. A refused script never touches the host.</summary>
    public static JsOutcome Run(string source, IJsHost? host = null, JsLimits? limits = null,
        CancellationToken cancellation = default)
    {
        limits ??= new JsLimits();
        if (TryParse(source, limits, out var script) is { } reason)
            return JsOutcome.Refused(reason);

        var interpreter = new JsInterpreter(host, new JsBudget(limits, cancellation));
        try
        {
            return JsOutcome.Completed(interpreter.Run(script!));
        }
        catch (JsRefuseException ex)
        {
            return JsOutcome.Stopped(ex.Construct);
        }
        catch (JsThrownException ex)
        {
            return JsOutcome.Stopped(ex.Describe());
        }
        catch (InsufficientExecutionStackException)
        {
            return JsOutcome.Stopped("nesting too deep");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return JsOutcome.Stopped("cancelled");
        }
    }

    /// <summary>A number as JavaScript writes it in text: 0.1, 1e+21, NaN.</summary>
    public static string NumberText(double value) => JsNumberText.Format(value);

    private static string? TryParse(string source, JsLimits limits, out JsScript? script)
    {
        script = null;
        try
        {
            script = JsParser.Parse(source ?? "", limits);
            return null;
        }
        catch (JsRefuseException ex)
        {
            return ex.Construct;
        }
        catch (JsSyntaxException ex)
        {
            return "syntax: " + ex.Message;
        }
        catch (InsufficientExecutionStackException)
        {
            return "nesting too deep";
        }
    }
}
