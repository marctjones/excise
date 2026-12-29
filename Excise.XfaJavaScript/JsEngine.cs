namespace Excise.XfaJavaScript;

/// <summary>
/// JavaScript for XFA forms (#2754): expressions, conditions, loops and functions. A script that uses
/// a part left out is refused and named, and is not run; inside a function, it is stopped
/// when it gets there. Nothing in this library opens a file, uses the network or talks to the computer; dates read its clock and time zone.
/// </summary>
public static class JsEngine
{
    /// <summary>
    /// Read <paramref name="source"/> without running it. Completed means it can start; the script
    /// may still stop part-way.
    /// </summary>
    public static JsOutcome Check(string source, JsLimits? limits = null) =>
        TryParse(source, limits ?? new JsLimits(), null, out _) is { } reason
            ? JsOutcome.Refused(reason)
            : JsOutcome.Completed(null);

    /// <summary>Run <paramref name="source"/> if the library runs all it needs. A refused script never touches the host.</summary>
    public static JsOutcome Run(string source, IJsHost? host = null, JsLimits? limits = null,
        CancellationToken cancellation = default)
    {
        limits ??= new JsLimits();
        return Run(JsProgram.Read(source, limits), host, limits, cancellation);
    }

    /// <summary>Run a script that was read before; a form can have the same one in a thousand fields.</summary>
    public static JsOutcome Run(JsProgram program, IJsHost? host = null, JsLimits? limits = null, CancellationToken cancellation = default) =>
        program.Script is { } script
            ? Finish(host, limits ?? new JsLimits(), cancellation, interpreter => interpreter.Run(script))
            : JsOutcome.Refused(program.Reason!);

    /// <summary>
    /// Run a library's own statements, so that its variables start with what the host answers now and not when a
    /// script first uses it. One already started is left alone.
    /// </summary>
    public static JsOutcome Start(JsLibrary library, IJsHost? host = null, JsLimits? limits = null, CancellationToken cancellation = default) =>
        library.Memory != null ? JsOutcome.Completed(JsUndefined.Value)
            : Finish(host, limits ?? new JsLimits(), cancellation, interpreter => interpreter.Start(library));

    private static JsOutcome Finish(IJsHost? host, JsLimits limits, CancellationToken cancellation, Func<JsInterpreter, object?> run)
    {
        try
        {
            return JsOutcome.Completed(run(new JsInterpreter(host, new JsBudget(limits, cancellation))));
        }
        catch (JsRefuseException ex)
        {
            return JsOutcome.Stopped(ex.Construct, ex.Limit);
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

    /// <summary>Where <paramref name="source"/> stops being JavaScript; null when it doesn't, or when that is unknown because it uses a part left out.</summary>
    internal static int? SyntaxErrorAt(string source)
    {
        try
        {
            JsParser.Parse(source, new JsLimits());
            return null;
        }
        catch (JsSyntaxException ex)
        {
            return ex.Position;
        }
        catch (Exception ex) when (ex is JsRefuseException or InsufficientExecutionStackException)
        {
            return null;
        }
    }

    /// <summary>A number as JavaScript writes it in text: 0.1, 1e+21, NaN.</summary>
    public static string NumberText(double value) => JsNumberText.Format(value);

    internal static string? TryParse(string source, JsLimits limits, string? library, out JsScript? script)
    {
        script = null;
        try
        {
            script = JsParser.Parse(source ?? "", limits, library);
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

/// <summary>A script read once, to run any number of times, also at the same time.</summary>
public sealed class JsProgram
{
    private JsProgram(JsScript? script, string? reason) => (Script, Reason) = (script, reason);

    internal JsScript? Script { get; }

    /// <summary>Why it is refused, or null.</summary>
    public string? Reason { get; }

    public static JsProgram Read(string source, JsLimits? limits = null)
    {
        var reason = JsEngine.TryParse(source, limits ?? new JsLimits(), null, out var script);
        return new JsProgram(reason == null ? script : null, reason);
    }
}
