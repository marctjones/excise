namespace Excise.XfaJavaScript;

/// <summary>
/// Stage 1 JavaScript for XFA forms (#2754). A script that uses a loop, a function,
/// a pattern or a date is refused and named, and is not run. Nothing in this library
/// opens a file, uses the network or talks to the computer.
/// </summary>
public static class JsEngine
{
    /// <summary>Parse <paramref name="source"/> and say whether stage 1 can run it.</summary>
    public static JsOutcome Check(string source, JsLimits? limits = null)
    {
        try
        {
            JsParser.Parse(source ?? "", limits ?? new JsLimits());
            return JsOutcome.Ok(null);
        }
        catch (Exception ex) when (ex is JsRefuseException or JsSyntaxException)
        {
            return JsOutcome.Refused(Name(ex));
        }
    }

    /// <summary>
    /// Run <paramref name="source"/> if it is in stage 1. A refused script leaves
    /// <paramref name="host"/> unchanged by this library.
    /// </summary>
    public static JsOutcome Run(string source, IJsHost? host = null, JsLimits? limits = null,
        CancellationToken cancellation = default)
    {
        limits ??= new JsLimits();
        JsScript script;
        try
        {
            script = JsParser.Parse(source ?? "", limits);
        }
        catch (Exception ex) when (ex is JsRefuseException or JsSyntaxException)
        {
            return JsOutcome.Refused(Name(ex));
        }

        try
        {
            var interpreter = new JsInterpreter(host, limits, cancellation);
            return JsOutcome.Ok(interpreter.Run(script));
        }
        catch (JsRefuseException ex)
        {
            return JsOutcome.Refused(ex.Construct);
        }
        catch (JsRuntimeException ex)
        {
            return JsOutcome.Refused(ex.Message);
        }
        catch (JsThrowValue ex)
        {
            return JsOutcome.Refused("throw: " + JsConvert.ToJsString(ex.Value));
        }
        catch (InsufficientExecutionStackException)
        {
            return JsOutcome.Refused("nesting too deep");
        }
        catch (OperationCanceledException)
        {
            return JsOutcome.Refused("cancelled");
        }
    }

    private static string Name(Exception ex) => ex switch
    {
        JsRefuseException r => r.Construct,
        JsSyntaxException s => "syntax: " + s.Message,
        _ => ex.Message,
    };
}
