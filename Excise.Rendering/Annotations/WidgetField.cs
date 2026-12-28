using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Rendering.Annotations;

/// <summary>The rows a list box shows: every option, the chosen ones, and the first one in view.</summary>
internal sealed record ListBoxRows(
    IReadOnlyList<string> Options, IReadOnlySet<int> Selected, int First, string? DefaultAppearance);

/// <summary>What a widget and the fields above it say. An entry a widget leaves out comes from its parents (§12.7.4.1).</summary>
internal sealed class WidgetField(PdfDocument document, PdfDictionary widget)
{
    // Stops at this depth so a /Parent cycle cannot hang the renderer.
    private const int MaxDepth = 32;

    /// <summary>A /Ch field without the combo flag (bit 18, §12.7.5.4).</summary>
    internal bool IsListBox => InheritedName("FT") == "Ch" && (Flags & 0x20000) == 0;

    /// <summary>
    /// A button that is neither a push button (field flag bit 17) nor a radio button (bit 16), §12.7.5.2.
    /// </summary>
    internal bool IsCheckBox => widget.GetNameOrNull("FT") == "Btn" && (Flags & 0x10000) == 0 && (Flags & 0x8000) == 0;

    /// <summary>
    /// True when the widget's <c>/AS</c> names an ON state — present and not
    /// <c>Off</c>. Absent <c>/AS</c> is NOT treated as on: a checkbox whose
    /// only evidence is <c>/V /Yes</c> draws nothing in mutool, pdftocairo or
    /// pdftoppm, and guessing a state is what put a tick in every empty box of
    /// a blank IRS W-9 once already (see <see cref="AnnotationAppearancePolicy"/>).
    /// </summary>
    internal bool IsOn => widget.GetNameOrNull("AS") is { } state && state != "Off";

    /// <summary>The value a text field widget holds itself, or null.</summary>
    internal string? TextValue
        => widget.GetNameOrNull("FT") == "Tx" && widget.GetOptional("V") is { } value
            ? TextOf(document.Resolve(value))
            : null;

    /// <summary>
    /// <c>/Ff</c> from the widget, or from the nearest ancestor field that
    /// states one (§12.7.4.2 makes /Ff inheritable, and a widget merged into
    /// its field commonly carries it on the parent). One that is no integer is passed over.
    /// </summary>
    private int Flags
        => Chain().Select(d => d.GetOptional("Ff") is { } flags ? document.Resolve(flags) : null)
            .OfType<PdfInteger>().FirstOrDefault() is { } found ? (int)found.Value : 0;

    /// <summary>A list box's rows, or null when it has no options.</summary>
    internal ListBoxRows? ListBox()
    {
        var options = ListBoxOptions();
        return options.Count == 0
            ? null
            : new ListBoxRows(
                options.ConvertAll(o => o.Shown),
                ListBoxSelection(options),
                Math.Max(0, Inherited("TI") is PdfInteger first ? (int)first.Value : 0),
                TextOf(Inherited("DA")));
    }

    // An option is a string, or an [export shown] pair.
    private List<(string Export, string Shown)> ListBoxOptions()
    {
        var result = new List<(string, string)>();
        if (Inherited("Opt") is not PdfArray options)
            return result;
        foreach (var item in options)
        {
            var option = document.Resolve(item);
            if (option is not PdfArray pair)
            {
                var text = TextOf(option) ?? "";
                result.Add((text, text));
                continue;
            }

            var export = pair.Count >= 1 ? TextOf(document.Resolve(pair[0])) ?? "" : "";
            // A pair with one entry has no text to show.
            var shown = pair.Count >= 2 ? TextOf(document.Resolve(pair[1])) ?? export : "";
            result.Add((export, shown));
        }
        return result;
    }

    // /I decides; without a usable one, /V names the chosen options by either of their strings.
    private HashSet<int> ListBoxSelection(List<(string Export, string Shown)> options)
    {
        if (Inherited("I") is PdfArray indices)
        {
            var stated = indices.Select(document.Resolve).OfType<PdfInteger>().Select(i => (int)i.Value).ToHashSet();
            if (stated.Count > 0)
                return stated;
        }

        var value = Inherited("V");
        var chosen = value is PdfArray values
            ? values.Select(v => TextOf(document.Resolve(v)))
            : [TextOf(value)];
        var names = chosen.Where(v => !string.IsNullOrEmpty(v)).ToHashSet();
        return Enumerable.Range(0, options.Count)
            .Where(i => names.Contains(options[i].Shown) || names.Contains(options[i].Export))
            .ToHashSet();
    }

    private string? InheritedName(string key)
        => Chain().Select(d => d.GetNameOrNull(key)).FirstOrDefault(name => name != null);

    private PdfObject? Inherited(string key)
        => Chain().Select(d => d.GetOptional(key)).FirstOrDefault(value => value != null) is { } found
            ? document.Resolve(found)
            : null;

    /// <summary>The widget, then its field, then the fields above that.</summary>
    private IEnumerable<PdfDictionary> Chain()
    {
        PdfDictionary? current = widget;
        for (var depth = 0; depth < MaxDepth && current != null; depth++)
        {
            yield return current;
            current = current.GetOptional("Parent") is { } parent ? document.Resolve(parent) as PdfDictionary : null;
        }
    }

    /// <summary>
    /// The text of a value. A text field's /V is a text string (ISO 32000-2 §12.7.5.4). A name is not
    /// text: mutool, pdftocairo and Ghostscript draw nothing for one (#2425).
    /// </summary>
    internal static string? TextOf(PdfObject? value) => (value as PdfString)?.Value;
}
