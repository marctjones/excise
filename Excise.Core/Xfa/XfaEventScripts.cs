namespace Excise.Core.Xfa;

/// <summary>One script a fill sets off: the object it belongs to, by SOM path, and the event that runs it.</summary>
internal sealed record XfaEventScript(string Path, string Activity, XfaScriptSource Source);

/// <summary>
/// What an event script changed, by SOM path, or why it did not finish. A failed script changed nothing.
/// <paramref name="State"/> holds entries of <see cref="XfaScriptState"/>.
/// </summary>
internal sealed record XfaEventRun(
    IReadOnlyList<XfaValueChange> Values, IReadOnlyList<(string Key, string Value)> State, string? Failure)
{
    /// <summary>The messages it shows (#2754).</summary>
    public IReadOnlyList<string> Messages { get; init; } = [];

    /// <summary>What it did that the page does not show.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>What a <c>change</c> script let through of the text typed (<see cref="XfaTyping"/>); null when all of it.</summary>
    public string? Left { get; init; }

    /// <summary>What it changed about data that no field shows (#2633).</summary>
    public IReadOnlyList<XfaRecordChange> Records { get; init; } = [];

    /// <summary>The rows it added and removed (#2920), in order.</summary>
    public IReadOnlyList<XfaRowChange> Rows { get; init; } = [];

    /// <summary>Where each part of the form that another row's coming or going moved is now, by its path before; null for a part that is gone.</summary>
    public IReadOnlyDictionary<string, string?> Moved { get; init; } = new Dictionary<string, string?>();

    public static XfaEventRun Failed(string why) => new([], [], why);

    public bool ChangedAnything => Values.Count > 0 || State.Count > 0 || Left != null || Rows.Count > 0 || Records.Count > 0;
}

/// <summary>A data node a script wrote: its place under the record, its name there, and what it holds now. A null value is left as it is.</summary>
internal sealed record XfaRecordChange(IReadOnlyList<int> Path, string Name, string? TypeName, string? Value);

/// <summary>A value an event script set, and what the object held before.</summary>
internal readonly record struct XfaValueChange(string Path, string? Old, string? New);

/// <summary>
/// #2690: the scripts, FormCalc and JavaScript (#2754), a person sets off by filling a field: its <c>change</c>, <c>click</c> and
/// <c>exit</c> events and its <c>validate</c> script, or by pressing a button (#2878): its <c>click</c> event. They run once each, in that order, on the form as it is
/// after the entry, and only for the field that was filled and the exclusion group around it: a value a script
/// sets is no user action, so it sets off no further event and nothing can loop.
/// </summary>
/// <remarks>
/// The same interpreters, limits and transaction as a calculation. Two things are stricter, because what these
/// scripts write is stored as an answer and not worked out again: a root or property excise does not provide
/// (<c>$host</c>, <c>access</c>...) ends the script instead of reading as blank, and the
/// caller undoes the script when a value it wrote has nowhere to be stored.
/// </remarks>
internal static class XfaEventScripts
{
    /// <summary>Wall-clock time for all event scripts of one fill, the merges they need included.</summary>
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The scripts to run after <paramref name="filled"/> took <paramref name="data"/>, or was pressed; empty for most fields.
    /// </summary>
    public static IReadOnlyList<XfaEventScript> After(XfaFillSession session, XfaFieldInfo filled, string? data)
    {
        var objects = Objects(session, filled, data);
        var scripts = new List<XfaEventScript>();
        foreach (var activity in filled.UiKind == "button" ? ["click"] : new[] { "change", "click", "exit" })
        {
            foreach (var info in objects)
            {
                // Text is typed, not clicked; a click on a list only opens it.
                if (activity == "click" && info.UiKind is not ("checkButton" or "exclGroup" or "button"))
                    continue;
                foreach (var ev in info.Node.Element.ChildrenNamed("event"))
                {
                    // An event can listen to another object (ref); only the field's own are its scripts.
                    if (ev.AttrOr("activity", "") == activity && ev.AttrOr("ref", "$") is "" or "$"
                        && XfaScripts.ClientSource(ev.Child("script")) is { } source)
                        scripts.Add(new XfaEventScript(info.SomPath, activity, source));
                }
            }
        }
        return scripts;
    }

    /// <summary>
    /// The <c>validate</c> scripts of the field filled, each with the message to show when it answers no. None
    /// for a cleared field, which the null test speaks for (XFA 3.3 p381).
    /// </summary>
    public static IReadOnlyList<(XfaEventScript Script, string Message)> Checks(XfaFillSession session, XfaFieldInfo filled, string? data)
    {
        if (string.IsNullOrEmpty(data))
            return [];
        var checks = new List<(XfaEventScript, string)>();
        foreach (var info in Objects(session, filled, data))
        {
            var validate = info.Node.Element.Child("validate");
            if (validate == null || validate.AttrOr("scriptTest", "error") == "disabled"
                || XfaScripts.ClientSource(validate.Child("script")) is not { } source)
                continue;
            checks.Add((new XfaEventScript(info.SomPath, "validate", source),
                XfaValidation.Message(validate, "scriptTest") ?? "The form's own check does not accept this value."));
        }
        return checks;
    }

    /// <summary>The field, or the chosen member of an exclusion group and then the group.</summary>
    private static List<XfaFieldInfo> Objects(XfaFillSession session, XfaFieldInfo filled, string? data)
    {
        var objects = new List<XfaFieldInfo>();
        if (filled.UiKind == "exclGroup" && !string.IsNullOrEmpty(data)
            && session.Fields.FirstOrDefault(m => m.GroupSomPath == filled.SomPath && m.OnValue == data) is { } member)
            objects.Add(member);
        objects.Add(filled);
        return objects;
    }
}
