using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>Kinds of parts of a form that have a property.</summary>
[Flags]
internal enum XfaParts
{
    None = 0,
    Field = 1,
    Draw = 2,
    ExclGroup = 4,
    Container = 8,
    Any = Field | Draw | ExclGroup | Container,
}

/// <summary>
/// A name scripts have for a property: a plain one, or the way to it through the template, with dots. JavaScript
/// reads it of the parts in <paramref name="Reads"/> and sets it of those in <paramref name="Sets"/>; a formula does
/// both of those in <paramref name="Formulas"/>.
/// </summary>
internal sealed record XfaPropertyName(string Path, XfaParts Reads, XfaParts Sets, XfaParts Formulas = XfaParts.None);

/// <summary>
/// What scripts can change about a part of the form, beside its value (#2690, #2754): one row for each property in
/// <see cref="All"/>. Scripts read and set it, a failed script is undone, a new layout gets it and the file keeps it
/// from what the row says; only what draws or uses the property needs to know it by name.
/// </summary>
/// <remarks>What a script reads that nobody sets, such as an object's index, is in <c>XfaScripts.JavaScript.cs</c>.</remarks>
internal sealed class XfaScriptProperty
{
    private const int MaxCaption = 10_000;

    public static readonly XfaScriptProperty Presence = new()
    {
        Key = "",
        Names = [new("presence", XfaParts.Any, XfaParts.Any, Formulas: XfaParts.Any)],
        InTemplate = e => e.Presence(),
        IsValid = v => v is "visible" or "hidden" or "invisible" or "inactive",
        FormulasInEvents = true,
        TemplateCounts = true,
        SetByRowScripts = true,
    };

    public static readonly XfaScriptProperty Access = new()
    {
        Key = "@access",
        Names = [new("access", XfaParts.Any, XfaParts.Any)],
        InTemplate = e => e.AttrOr("access", "open"),
        IsValid = v => v is "open" or "readOnly" or "protected" or "nonInteractive",
    };

    public static readonly XfaScriptProperty NullTest = new()
    {
        Key = "@nullTest",
        Names = [new("mandatory", XfaParts.Field | XfaParts.ExclGroup, XfaParts.Field | XfaParts.ExclGroup)],
        InTemplate = e => e.Child("validate").AttrOr("nullTest", "disabled"),
        IsValid = v => v is "disabled" or "warning" or "error",
    };

    /// <summary>The color of a field's or label's text (#2633), "r,g,b" with 0 to 255 each. Nothing else about the font can be set.</summary>
    public static readonly XfaScriptProperty TextColor = new()
    {
        Key = "@textColor",
        Names =
        [
            new("fontColor", XfaParts.Any, XfaParts.Field | XfaParts.Draw, Formulas: XfaParts.Field | XfaParts.Draw),
            new("font.fill.color.value", XfaParts.Any, XfaParts.Any, Formulas: XfaParts.Field | XfaParts.Draw),
        ],
        InTemplate = e => e.Child("font")?.Child("fill")?.Child("color")?.Attr("value") ?? "0,0,0",
        IsValid = v => XfaColor.TryParse(v, out _),
    };

    /// <summary>The items a script gave a choice list (<see cref="XfaListItems"/>, #2924). Scripts change them item by item, not by a name.</summary>
    public static readonly XfaScriptProperty Items = new() { Key = "@items", IsValid = XfaListItems.IsValid };

    public static readonly XfaScriptProperty Caption = new()
    {
        Key = "@caption",
        Names =
        [
            new("caption.value.text.value", XfaParts.Any, XfaParts.Field),
            new("caption.value.text", XfaParts.None, XfaParts.Field),
        ],
        InTemplate = e => e.Child("caption")?.Child("value")?.Child("text")?.Value ?? "",
        IsValid = v => v.Length <= MaxCaption,
        CanSet = e => e.Child("caption") != null,
    };

    /// <summary>
    /// What names a field that has no caption. It is not kept for a new layout: a script that runs as the form opens
    /// sets it again there, and one an event runs changes nothing, because excise shows no tooltips.
    /// </summary>
    public static readonly XfaScriptProperty ToolTip = new()
    {
        Key = null,
        Names = [new("assist.toolTip.value", XfaParts.Any, XfaParts.Any)],
        InTemplate = e => e.Child("assist")?.Child("toolTip")?.Value ?? "",
        NotShownInEvents = true,
    };

    /// <summary>What JavaScript keeps on an object under names of its own (<see cref="XfaOwnValues"/>). It can hold what was answered, so it never goes into the file.</summary>
    public static readonly XfaScriptProperty OwnValues = new() { Key = "@own", IsSaved = false };

    public static readonly ImmutableArray<XfaScriptProperty> All = [Presence, Access, NullTest, TextColor, Items, Caption, ToolTip, OwnValues];

    /// <summary>
    /// Names a script may set that the page does not show. They hold what it set until the scripts of the layout or entry are done.
    /// </summary>
    private static readonly FrozenSet<string> NotShown = FrozenSet.Create(StringComparer.Ordinal,
        "fillColor", "borderColor", "formatMessage", "validationMessage", "mandatoryMessage",
        "caption.font.fill.color.value", "border.fill.color.value", "border.edge.color.value", "border.presence",
        "border.fill.presence", "border.edge.presence", "border.edge.thickness");

    private static readonly FrozenDictionary<string, (XfaScriptProperty Property, XfaPropertyName Name)> ByName =
        All.SelectMany(p => p.Names.Select(n => (p, n))).ToFrozenDictionary(x => x.n.Path, StringComparer.Ordinal);

    /// <summary>What is on the way to a name: <c>font</c>, <c>font.fill</c> and <c>font.fill.color</c>.</summary>
    private static readonly FrozenSet<string> Steps = ByName.Keys.Concat(NotShown).Append("value.text.value").SelectMany(StepsTo).ToFrozenSet(StringComparer.Ordinal);

    private static readonly ILookup<string, string> FormulaSteps = ByName.Keys.Where(p => ByName[p].Name.Formulas != XfaParts.None)
        .SelectMany(p => StepsTo(p).Select(step => (step, p))).ToLookup(x => x.step, x => x.p, StringComparer.Ordinal);

    private XfaScriptProperty()
    {
    }

    /// <summary>What ends the property's entry in <see cref="XfaScriptState"/>; null when a new layout does not get it. It is in saved files, so it can't change.</summary>
    public required string? Key { get; init; }

    public IReadOnlyList<XfaPropertyName> Names { get; private init; } = [];

    /// <summary>What it is while no script has set it.</summary>
    public Func<XElement, string> InTemplate { get; private init; } = static _ => "";

    /// <summary>The values it can have, set by a script or read from a file, which may be anyone's.</summary>
    public Func<string, bool> IsValid { get; private init; } = static _ => true;

    /// <summary>Whether an object, by its template, has the property to set.</summary>
    public Func<XElement, bool> CanSet { get; private init; } = static _ => true;

    /// <summary>Its entry goes into the file.</summary>
    public bool IsSaved { get; private init; } = true;

    /// <summary>An event's formula has it too, not only one that runs as the form opens.</summary>
    public bool FormulasInEvents { get; private init; }

    /// <summary>What an event's script sets is only remembered, like <see cref="NotShown"/>.</summary>
    public bool NotShownInEvents { get; private init; }

    /// <summary>To set what the template says already is no change.</summary>
    public bool TemplateCounts { get; private init; }

    /// <summary>The scripts of a row just added may still set it, so another script can't read it yet.</summary>
    public bool SetByRowScripts { get; private init; }

    /// <summary>A script may set this name, but the page does not show it.</summary>
    public static bool IsNotShown(string path) => NotShown.Contains(path);

    /// <summary>This is on the way to a name JavaScript can use.</summary>
    public static bool IsStep(string path) => Steps.Contains(path);

    /// <summary>This is on the way to a name a formula can use of such a part.</summary>
    public static bool IsFormulaStep(string path, XfaNodeKind kind, bool forEvents) =>
        FormulaSteps[path].Any(to => InFormula(to, kind, forEvents) != null);

    /// <summary>The property with this name, when JavaScript can read it of such a part; else null.</summary>
    public static XfaScriptProperty? ToRead(string path, XfaNodeKind kind) => Find(path, kind, static n => n.Reads);

    /// <summary>The property with this name, when JavaScript can set it of such a part; else null.</summary>
    public static XfaScriptProperty? ToSet(string path, XfaNodeKind kind) => Find(path, kind, static n => n.Sets);

    /// <summary>The property with this name, when a formula can use it of such a part; else null.</summary>
    public static XfaScriptProperty? InFormula(string path, XfaNodeKind kind, bool forEvents) =>
        Find(path, kind, static n => n.Formulas) is { } property && (property.FormulasInEvents || !forEvents) ? property : null;

    /// <summary>What a part has: what a script set, else what the template says.</summary>
    public string Of(XfaFormNode node) => node.Scripted[this] ?? InTemplate(node.Element);

    private static XfaScriptProperty? Find(string path, XfaNodeKind kind, Func<XfaPropertyName, XfaParts> uses) =>
        ByName.TryGetValue(path, out var found) && uses(found.Name).HasFlag(PartOf(kind)) ? found.Property : null;

    private static XfaParts PartOf(XfaNodeKind kind) => kind switch
    {
        XfaNodeKind.Field => XfaParts.Field,
        XfaNodeKind.Draw => XfaParts.Draw,
        XfaNodeKind.ExclGroup => XfaParts.ExclGroup,
        _ => XfaParts.Container,
    };

    private static IEnumerable<string> StepsTo(string path)
    {
        for (var dot = path.IndexOf('.'); dot > 0; dot = path.IndexOf('.', dot + 1))
            yield return path[..dot];
    }
}

/// <summary>What scripts set on one part of the form: at most one text for each <see cref="XfaScriptProperty"/>. It never changes, so an earlier one can be kept.</summary>
internal readonly struct XfaScripted : IEquatable<XfaScripted>
{
    private readonly ImmutableDictionary<XfaScriptProperty, string>? _set;

    private XfaScripted(ImmutableDictionary<XfaScriptProperty, string> set) => _set = set;

    /// <summary>What a script set; null where none did.</summary>
    public string? this[XfaScriptProperty property] => _set?.GetValueOrDefault(property);

    public XfaScripted With(XfaScriptProperty property, string value) =>
        new((_set ?? ImmutableDictionary<XfaScriptProperty, string>.Empty).SetItem(property, value));

    public bool Equals(XfaScripted other)
    {
        if (ReferenceEquals(_set, other._set))
            return true;
        foreach (var property in XfaScriptProperty.All)
        {
            if (this[property] != other[property])
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is XfaScripted other && Equals(other);

    public override int GetHashCode() => _set?.Count ?? 0;
}
