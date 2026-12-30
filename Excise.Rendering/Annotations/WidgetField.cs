using Excise.Core.Document;
using Excise.Objects.Primitives;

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
    internal bool IsCheckBox => InheritedName("FT") == "Btn" && (Flags & 0x10000) == 0 && (Flags & 0x8000) == 0;

    /// <summary>
    /// What a push button without a drawing of its own says (<c>/MK /CA</c>), or null for none. Its
    /// <c>/TP</c> 1 asks for the icon alone.
    /// </summary>
    internal string? Caption
        => InheritedName("FT") == "Btn" && (Flags & 0x10000) != 0
            && widget.ResolveDictionary(document, "MK") is { } looks && looks.ResolveInt(document, "TP", 0) != 1
                ? TextOf(document.Resolve(looks.GetOptional("CA") ?? PdfNull.Instance))
                : null;

    /// <summary>
    /// True when the drawing a list box brings shows no text and the form asks the reader to draw its fields
    /// (<c>/NeedAppearances</c>). LibreOffice 6 writes only the background and leaves the rows to the reader.
    /// </summary>
    internal bool LeavesRowsToReader(PdfStream drawing)
        => IsListBox
            && document.Catalog.ResolveDictionary(document, "AcroForm")?.ResolveBool(document, "NeedAppearances") == true
            && !ShowsText(drawing.DecodedDataOrEmpty);

    // A form or picture it draws may hold text, so that counts as text too.
    private static bool ShowsText(ReadOnlySpan<byte> content)
        => content.IndexOf("Tj"u8) >= 0 || content.IndexOf("TJ"u8) >= 0 || content.IndexOf("Do"u8) >= 0
            || content.IndexOfAny((byte)'\'', (byte)'"') >= 0;

    /// <summary>
    /// True when the widget's <c>/AS</c> names an ON state — present and not
    /// <c>Off</c>. Absent <c>/AS</c> is NOT treated as on: a checkbox whose
    /// only evidence is <c>/V /Yes</c> draws nothing in mutool, pdftocairo or
    /// pdftoppm, and guessing a state is what put a tick in every empty box of
    /// a blank IRS W-9 once already (see <see cref="AnnotationAppearancePolicy"/>).
    /// </summary>
    internal bool IsOn => widget.ResolveName(document, "AS") is { } state && state != "Off";

    /// <summary>
    /// A text field's value, or null. A widget apart from its field, as each has when a field shows in
    /// several places, says neither /FT nor /V: both come from the field.
    /// </summary>
    internal string? TextValue => InheritedName("FT") == "Tx" ? TextOf(Inherited("V")) : null;

    internal string? DefaultAppearance => TextOf(Inherited("DA"));

    /// <summary><c>/Q</c>: 0 left, 1 centred, 2 right; null when the field leaves it to the form.</summary>
    internal int? Quadding => Inherited("Q") is { } q && q.TryGetNumber(out var number) ? (int)number : null;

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
                DefaultAppearance);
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
        => Chain().Select(d => d.ResolveName(document, key)).FirstOrDefault(name => name != null);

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
            current = current.ResolveDictionary(document, "Parent");
        }
    }

    /// <summary>
    /// The text of a value. A text field's /V is a text string (ISO 32000-2 §12.7.5.4). A name is not
    /// text: mutool, pdftocairo and Ghostscript draw nothing for one (#2425).
    /// </summary>
    internal static string? TextOf(PdfObject? value) => (value as PdfString)?.Value;
}
