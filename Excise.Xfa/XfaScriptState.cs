namespace Excise.Core.Xfa;

/// <summary>
/// What scripts changed about the form's parts that the form data has no place for (#2690, #2754): one entry
/// for each part and property, kept in <see cref="XfaFillSession.Presence"/> and with the pages. A presence is
/// under the part's SOM path alone; another property adds its name behind the path, which always ends in "]".
/// </summary>
internal static class XfaScriptState
{
    private const string IsFilled = "@filled";

    /// <summary>
    /// The entry for a value a person or an event script gave a field that a script also sets when the form
    /// opens. That script runs in every layout, and must not take the value back.
    /// </summary>
    public static string Filled(string path) => path + IsFilled;

    /// <summary>The same entries after rows came and went: under the parts' new paths (<see cref="XfaEventRun.Moved"/>), without the parts that are gone.</summary>
    public static IReadOnlyDictionary<string, string> AfterMoves(IReadOnlyDictionary<string, string> state, IReadOnlyDictionary<string, string?> moved)
    {
        if (state.Count == 0 || moved.Count == 0)
            return state;
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in state)
        {
            var at = key.LastIndexOf('@');
            var end = at > key.LastIndexOf(']') ? at : key.Length;
            if (!moved.TryGetValue(key[..end], out var place))
                kept[key] = value;
            else if (place != null)
                kept[place + key[end..]] = value;
        }
        return kept;
    }

    /// <summary>The changes between two states of the part at <paramref name="path"/>, as entries.</summary>
    public static IEnumerable<(string Key, string Value)> Changes(string path, in XfaNodeState before, XfaFormNode now)
    {
        var changes = new List<(string, string)>();
        foreach (var property in XfaScriptProperty.All)
        {
            if (property.Key != null && now.Scripted[property] is { } value && value != before.Scripted[property])
                changes.Add((path + property.Key, value));
        }
        return changes;
    }

    /// <summary>Set on the form what <paramref name="state"/> records; an entry for a part that is not there is passed over.</summary>
    public static void Apply(XfaFormNode root, IReadOnlyDictionary<string, string> state, XfaBudget budget)
    {
        if (state.Count == 0)
            return;
        foreach (var (node, path) in XfaFormSom.Paths(root, budget))
        {
            foreach (var property in XfaScriptProperty.All)
            {
                if (property.Key != null && state.TryGetValue(path + property.Key, out var value))
                    node.Scripted = node.Scripted.With(property, value);
            }
        }
    }

    /// <summary>
    /// Give a freshly merged form what the scripts did to the form before it, for when they may not run again: what
    /// they show, hide and lock, and the values they work out. Every other value is the data's.
    /// </summary>
    public static void CarryOver(XfaFormNode last, XfaFormNode root, IReadOnlyDictionary<string, string> state, XfaBudget budget)
    {
        var before = new Dictionary<string, XfaFormNode>(StringComparer.Ordinal);
        foreach (var (node, path) in XfaFormSom.Paths(last, budget))
            before.TryAdd(path, node);
        foreach (var (node, path) in XfaFormSom.Paths(root, budget))
        {
            if (!before.TryGetValue(path, out var old) || !ReferenceEquals(old.Element, node.Element))
                continue;
            var own = XfaNodeState.Of(node);
            XfaNodeState.Of(old).PutBack(node);
            if ((!old.ValueSetOnOpen && old.Element.Child("calculate") == null) || state.ContainsKey(Filled(path)))
                own.PutValueBack(node);
            node.ValueSetOnOpen |= old.ValueSetOnOpen;
        }
        Apply(root, state, budget);
    }

    /// <summary>The values of the fields marked <see cref="Filled"/>, a group's members included, to put back after the opening scripts.</summary>
    public static List<(XfaFormNode Node, XfaNodeState State)> FilledValues(
        XfaFormNode root, IReadOnlyDictionary<string, string>? state, XfaBudget budget)
    {
        var values = new List<(XfaFormNode, XfaNodeState)>();
        if (state == null || !state.Keys.Any(k => k.EndsWith(IsFilled, StringComparison.Ordinal)))
            return values;
        foreach (var (node, path) in XfaFormSom.Paths(root, budget))
        {
            if (!state.ContainsKey(Filled(path)))
                continue;
            values.Add((node, XfaNodeState.Of(node)));
            values.AddRange(node.Children.Select(member => (member, XfaNodeState.Of(member))));
        }
        return values;
    }

    /// <summary>An entry that goes into the file.</summary>
    public static bool IsSaved(string key) => PropertyOf(key) is not { IsSaved: false };

    /// <summary>An entry read from a file, which may be anyone's: whether excise writes such an entry, with a value the property can have.</summary>
    public static bool IsValid(string key, string value) => key.EndsWith(IsFilled, StringComparison.Ordinal)
        ? value == "1"
        : PropertyOf(key) is { IsSaved: true } property && property.IsValid(value);

    private static XfaScriptProperty? PropertyOf(string key)
    {
        var at = key.LastIndexOf('@');
        var end = at > key.LastIndexOf(']') ? key[at..] : "";
        return XfaScriptProperty.All.FirstOrDefault(p => p.Key == end);
    }
}

/// <summary>What a script can change about one object of the form, to compare it and to put it back when the script fails.</summary>
internal readonly record struct XfaNodeState(string? Value, System.Xml.Linq.XElement? Rich, XfaScripted Scripted)
{
    public static XfaNodeState Of(XfaFormNode node) => new(node.Value, node.RichValue, node.Scripted);

    public void PutBack(XfaFormNode node)
    {
        PutValueBack(node);
        node.Scripted = Scripted;
    }

    public void PutValueBack(XfaFormNode node)
    {
        node.Value = Value;
        node.RichValue = Rich;
    }
}
