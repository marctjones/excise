namespace Excise.Core.Xfa;

/// <summary>
/// What scripts changed about the form's parts that the form data has no place for (#2690, #2754): one entry
/// for each part and property, kept in <see cref="XfaFillSession.Presence"/> and with the pages. A presence is
/// under the part's SOM path alone; another property adds its name behind the path, which always ends in "]".
/// </summary>
internal static class XfaScriptState
{
    private const string Access = "@access", NullTest = "@nullTest", TextColor = "@textColor", IsFilled = "@filled", Own = "@own", Items = "@items", Caption = "@caption";
    private const int MaxCaption = 10_000;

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
        Add("", before.Presence, now.PresenceOverride);
        Add(Access, before.Access, now.AccessOverride);
        Add(NullTest, before.NullTest, now.NullTestOverride);
        Add(TextColor, before.TextColor, now.TextColorOverride);
        Add(Items, before.Items, now.ItemsOverride);
        Add(Caption, before.Caption, now.CaptionOverride);
        Add(Own, before.OwnValues, now.OwnValues);
        return changes;

        void Add(string property, string? old, string? value)
        {
            if (value != null && value != old)
                changes.Add((path + property, value));
        }
    }

    /// <summary>Set on the form what <paramref name="state"/> records; an entry for a part that is not there is passed over.</summary>
    public static void Apply(XfaFormNode root, IReadOnlyDictionary<string, string> state, XfaBudget budget)
    {
        if (state.Count == 0)
            return;
        foreach (var (node, path) in XfaFormSom.Paths(root, budget))
        {
            node.PresenceOverride = state.GetValueOrDefault(path, node.PresenceOverride!);
            node.AccessOverride = state.GetValueOrDefault(path + Access, node.AccessOverride!);
            node.NullTestOverride = state.GetValueOrDefault(path + NullTest, node.NullTestOverride!);
            node.TextColorOverride = state.GetValueOrDefault(path + TextColor, node.TextColorOverride!);
            node.ItemsOverride = state.GetValueOrDefault(path + Items, node.ItemsOverride!);
            node.CaptionOverride = state.GetValueOrDefault(path + Caption, node.CaptionOverride!);
            node.OwnValues = state.GetValueOrDefault(path + Own, node.OwnValues!);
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

    /// <summary>An entry that goes into the file. What scripts keep under names of their own does not: it can hold what was answered.</summary>
    public static bool IsSaved(string key) => !key.EndsWith(Own, StringComparison.Ordinal);

    /// <summary>An entry read from a file, which may be anyone's: whether its value is one the property can have.</summary>
    public static bool IsValid(string key, string value)
    {
        var at = key.LastIndexOf('@');
        return (at > key.LastIndexOf(']') ? key[at..] : "") switch
        {
            Access => IsAccess(value),
            NullTest => IsNullTest(value),
            TextColor => XfaColor.TryParse(value, out _),
            Items => XfaListItems.IsValid(value),
            Caption => IsCaption(value),
            IsFilled => value == "1",
            _ => IsPresence(value),
        };
    }

    public static bool IsCaption(string value) => value.Length <= MaxCaption;

    public static bool IsPresence(string value) => value is "visible" or "hidden" or "invisible" or "inactive";

    public static bool IsAccess(string value) => value is "open" or "readOnly" or "protected" or "nonInteractive";

    public static bool IsNullTest(string value) => value is "disabled" or "warning" or "error";
}

/// <summary>What a script can change about one object of the form, to put it back when the script fails.</summary>
internal readonly record struct XfaNodeState(
    string? Value, System.Xml.Linq.XElement? Rich, string? Presence, string? TextColor, string? Access, string? NullTest, string? ToolTip, string? OwnValues,
    string? Items, string? Caption)
{
    public static XfaNodeState Of(XfaFormNode node) => new(node.Value, node.RichValue, node.PresenceOverride,
        node.TextColorOverride, node.AccessOverride, node.NullTestOverride, node.ToolTipOverride, node.OwnValues,
        node.ItemsOverride, node.CaptionOverride);

    public void PutBack(XfaFormNode node)
    {
        PutValueBack(node);
        node.PresenceOverride = Presence;
        node.TextColorOverride = TextColor;
        node.AccessOverride = Access;
        node.NullTestOverride = NullTest;
        node.ToolTipOverride = ToolTip;
        node.OwnValues = OwnValues;
        node.ItemsOverride = Items;
        node.CaptionOverride = Caption;
    }

    public void PutValueBack(XfaFormNode node)
    {
        node.Value = Value;
        node.RichValue = Rich;
    }
}
