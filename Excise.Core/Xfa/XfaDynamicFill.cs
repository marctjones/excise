using System.Globalization;
using System.Xml;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// What a dynamic XFA form laid out in this session needs for filling (#2029): the layout options (so a
/// re-layout runs as the first one did), the merged form and its field map. Kept on
/// <see cref="PdfDocument.XfaFillSession"/> and replaced by every re-layout.
/// </summary>
internal sealed class XfaFillSession
{
    private readonly List<string> _notes = new();

    public XfaFillSession(XfaLayoutOptions options, XfaFormNode form, IReadOnlyList<XfaFieldInfo> fields)
    {
        Options = options;
        Form = form;
        Fields = fields;
    }

    public XfaLayoutOptions Options { get; }

    /// <summary>The merged form of the latest layout (SOM paths resolve against it).</summary>
    public XfaFormNode Form { get; private set; }

    /// <summary>The field map of the latest layout.</summary>
    public IReadOnlyList<XfaFieldInfo> Fields { get; private set; }

    /// <summary>What filling reported (a reset form packet, layout omissions), one line each.</summary>
    public IReadOnlyList<string> Notes => _notes;

    public void Update(XfaFormNode form, IReadOnlyList<XfaFieldInfo> fields)
    {
        Form = form;
        Fields = fields;
    }

    public void Note(string line)
    {
        if (!_notes.Contains(line))
            _notes.Add(line);
    }

    /// <summary>The body field or exclusion group whose SOM path is <paramref name="somPath"/>; null otherwise.</summary>
    public XfaFieldInfo? Find(string somPath)
        => Fields.FirstOrDefault(f => !f.InPageArea && f.SomPath == somPath);
}

/// <summary>
/// #2030: what the form overlay shows about a field excise generated for a dynamic XFA form. A
/// non-empty <see cref="ReadOnlyReasons"/> means the field takes no value; <see cref="Hints"/> are the
/// form's declarative validation tests, shown and never enforced. Both hold document text (designer
/// messages): escape for display.
/// </summary>
/// <param name="InputRect">
/// #2275: where the field's input goes, in content-stream points: the widget box the form draws, without
/// its caption. The generated widget's <c>/Rect</c> is the whole field (its appearance redraws the
/// caption too), so an input sized from it covered the caption and, on a row-wide field, the row.
/// Null when the layout drew no widget box; the caller falls back to the field's rectangle.
/// </param>
internal sealed record XfaFieldEditInfo(IReadOnlyList<string> ReadOnlyReasons, IReadOnlyList<string> Hints, PdfRectangle? InputRect = null)
{
    public bool Editable => ReadOnlyReasons.Count == 0;
}

/// <summary>
/// #2029 (XFA Phase 3 S2): set a value of a dynamic XFA form excise laid out, the way an XFA processor
/// does. <see cref="PdfField.SetValue(string?)"/> on a generated field comes here and never changes
/// <c>/V</c> itself. In order:
/// <list type="number">
/// <item>the value is checked against the field (access, calculation, binding, bind picture, XML
/// signature, items, maximum length) and mapped to the data text: a choice's save value, a check
/// button's on or off value, an exclusion group's member on value, a bind picture's local format;</item>
/// <item>the data node is written by the static write-back's writer (<see cref="XfaStaticDataSync"/>),
/// created along the normal or <c>dataRef</c> path when absent (XFA 3.3 p199); a non-empty
/// <c>form</c> packet is reset and reported (decision 14);</item>
/// <item>the form is merged again and laid out again in place (<see cref="PdfXfaLayout.Relayout"/>),
/// which regenerates every field's <c>/V</c> and appearance from the data (K.2 consistency by
/// construction) and runs FormCalc only.</item>
/// </list>
/// A refusal or a failure at any step leaves the datasets, pages and fields as they were.
/// </summary>
internal static class XfaDynamicFill
{
    /// <summary>
    /// Handle <paramref name="field"/> when it is a field excise generated for a dynamic XFA form; false
    /// for any other field (the caller then sets <c>/V</c> as usual). Throws as
    /// <see cref="PdfField.SetValue(string?)"/> documents.
    /// </summary>
    public static bool TrySetValue(PdfDocument document, PdfField field, string? value)
    {
        // Zero cost for other documents: one /AcroForm /XFA lookup.
        if (!PdfXfaLayout.HasXfaEntry(document))
            return false;

        var session = document.XfaFillSession;
        var info = session?.Find(field.FullName);
        if (!IsGenerated(document, field))
        {
            if (info == null)
                return false;
            // A field object read before the last fill: the re-layout replaced it, and setting it would
            // change nothing the document holds.
            throw new InvalidOperationException(
                $"Field '{field.FullName}' was replaced when the XFA form was laid out again after a fill; read the " +
                "form's fields again (PdfDocument.GetAcroForm) and set the new one.");
        }
        if (session == null || info == null)
        {
            throw new InvalidOperationException(
                $"Field '{field.FullName}' was generated by excise from the XFA form when the form was laid out " +
                "in an earlier session. Filling a form excise saved before is not supported yet (#2031); fill the " +
                "original form instead.");
        }
        if (!info.Editable)
        {
            throw new InvalidOperationException(
                $"Field '{field.FullName}' of the XFA form cannot be filled: {string.Join("; ", info.ReadOnlyReasons)}.");
        }

        var data = DataValue(session, info, value, field.FullName);
        if (data != null)
        {
            try
            {
                XmlConvert.VerifyXmlChars(data);
            }
            catch (XmlException)
            {
                throw new ArgumentException(
                    $"Field '{field.FullName}' belongs to an XFA form, whose data is XML; the value contains a " +
                    "character XML cannot carry (a control character or an unpaired surrogate).",
                    nameof(value));
            }
        }

        var undo = CarrierUndo.Capture(document);
        var notes = new List<string>();
        var refusal = XfaStaticDataSync.WriteDynamic(document, info.SomPath, info.Node.Kind, data, notes.Add);
        if (refusal != null)
        {
            undo.Restore(document);
            throw new InvalidOperationException($"Field '{field.FullName}' of the XFA form was not filled: {refusal}");
        }

        IReadOnlyList<string> layoutNotes;
        try
        {
            layoutNotes = PdfXfaLayout.Relayout(document, session);
        }
        catch (InvalidOperationException ex)
        {
            undo.Restore(document);
            throw new InvalidOperationException($"Field '{field.FullName}' of the XFA form was not filled: {ex.Message}", ex);
        }

        foreach (var note in notes.Concat(layoutNotes))
            session.Note(note);
        return true;
    }

    /// <summary>
    /// #2030: what the form overlay says about <paramref name="field"/> when excise generated it for a
    /// dynamic XFA form: why it is read-only, and its validation hints (<see cref="XfaValidation"/>).
    /// Null for any other field, and for a field object a later fill replaced.
    /// </summary>
    public static XfaFieldEditInfo? Describe(PdfDocument document, PdfField field)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || !IsGenerated(document, field))
            return null;
        if (document.XfaFillSession?.Find(field.FullName) is not { } info)
        {
            return new XfaFieldEditInfo(
                new[] { "excise laid this form out when it saved it, and filling a form excise saved is not supported yet (#2031): fill the original form" },
                Array.Empty<string>());
        }
        return new XfaFieldEditInfo(info.ReadOnlyReasons, info.Editable ? XfaValidation.Hints(info) : Array.Empty<string>(),
            info.UiRect?.ToPdfRectangle());
    }

    /// <summary>
    /// #2033: the text the page draws for <paramref name="field"/>, a plain-text field of this session's
    /// fill: its canonical value through the format picture (<see cref="XfaFieldPictures.Display"/>), so
    /// the form overlay shows what the page shows. Null for any other field and for rich text.
    /// </summary>
    public static string? DisplayText(PdfDocument document, PdfField field)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || document.XfaFillSession?.Find(field.FullName) is not { } info
            || info.Node.RichValue != null)
            return null;
        return XfaFieldPictures.Display(info.Node.Element, info.Node.Value);
    }

    /// <summary>
    /// #2030: the validation tests the value just stored in the generated field
    /// <paramref name="fullName"/> fails (<see cref="XfaValidation.Problems"/>); empty for any other
    /// field. Warnings only: the value is stored and the document saves either way.
    /// </summary>
    public static IReadOnlyList<string> ValidationWarnings(PdfDocument document, string fullName, string? value)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || document.XfaFillSession?.Find(fullName) is not { Editable: true } info)
            return Array.Empty<string>();
        return XfaValidation.Problems(info, value);
    }

    /// <summary>
    /// #2030: <paramref name="field"/> belongs to the fill session of a dynamic XFA form, generated by
    /// this session's layout or replaced by a later fill. A fill replaces every generated field, so a
    /// caller that keeps a field object (an undo step) reads the field again by name.
    /// </summary>
    public static bool IsSessionField(PdfDocument document, PdfField field)
        => PdfXfaLayout.HasXfaEntry(document) && document.XfaFillSession?.Find(field.FullName) != null;

    /// <summary>
    /// #2030: the form overlay offers an input for this generated field: it belongs to this session's
    /// fill session (a form excise saved and reopened does not, #2031, and its pages already show the
    /// values), and it has a widget a reader shows, with an area (a hidden field's one widget is
    /// hidden and zero-size, #2028). Read-only fields are offered too, disabled, so the reason can be read.
    /// </summary>
    public static bool OffersInput(PdfDocument document, PdfField field)
    {
        if (!IsSessionField(document, field) || field.Rect is not { Width: > 0, Height: > 0 })
            return false;
        return field.WidgetDictionaries.Any(w =>
            document.Resolve(w.GetOptional("F") ?? PdfNull.Instance) is not PdfObject f
            || !f.TryGetNumber(out var flags)
            || ((int)flags & 2) == 0);
    }

    /// <summary>
    /// Resolve a SOM expression a user typed (<c>form1.Page1.Name</c>, indices optional and 0 by default,
    /// <c>xfa.form.</c>, <c>$form.</c> or <c>form.</c> in front, p72-73, p87) to the full name of the field
    /// excise generated for it; null when it names no field or exclusion group of the form.
    /// </summary>
    public static string? ResolveSomPath(PdfDocument document, string expression)
    {
        if (document.XfaFillSession is not { } session)
            return null;
        var text = expression.Trim();
        foreach (var prefix in new[] { "xfa.form.", "$form." })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                text = "form." + text[prefix.Length..];
                break;
            }
        }
        var chain = XfaFormSom.ResolveChain(session.Form, text);
        if (chain == null)
            return null;
        var target = chain[^1];
        return session.Fields.FirstOrDefault(f => !f.InPageArea && ReferenceEquals(f.Node, target))?.SomPath;
    }

    /// <summary>A widget of <paramref name="field"/> is listed in a page's generated-widget record (#2028).</summary>
    private static bool IsGenerated(PdfDocument document, PdfField field)
    {
        var mine = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { field.RawDictionary };
        var numbers = new HashSet<int>();
        foreach (var widget in field.WidgetDictionaries)
        {
            mine.Add(widget);
            if (widget.ObjectNumber is { } n)
                numbers.Add(n);
        }
        if (field.RawDictionary.ObjectNumber is { } own)
            numbers.Add(own);

        foreach (var page in document.Pages)
        {
            if (XfaWidgetWriter.Record(document, page) is not { } record
                || document.Resolve(record.GetOptional(XfaWidgetWriter.WidgetsKey) ?? PdfNull.Instance) is not PdfArray listed)
            {
                continue;
            }
            foreach (var item in listed)
            {
                if ((item is PdfReference r && numbers.Contains(r.ObjectNum))
                    || (document.Resolve(item) is PdfDictionary d && mine.Contains(d)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The text to store for a user value, checked against the field; null clears (the empty data value,
    /// a check button off). Throws <see cref="ArgumentException"/> for a value the field does not take.
    /// </summary>
    private static string? DataValue(XfaFillSession session, XfaFieldInfo info, string? value, string name)
    {
        var text = value?.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        switch (info.UiKind)
        {
            case "checkButton":
            {
                var on = info.OnValue ?? "1";
                if (string.IsNullOrEmpty(text) || text == "Off" || text == info.OffValue)
                    return null;
                if (text == on || text == XfaWidgetWriter.StateName(on))
                    return on;
                throw new ArgumentException(
                    $"Field '{name}' is a check box: use its on value \"{on}\", or \"Off\" (or its off value \"{info.OffValue}\") to clear it.");
            }

            case "exclGroup":
            {
                if (string.IsNullOrEmpty(text) || text == "Off")
                    return null;
                var members = session.Fields
                    .Where(m => m.GroupSomPath == info.SomPath && m.UiKind == "checkButton" && m.OnValue != null)
                    .ToList();
                var chosen = members.FirstOrDefault(m => m.OnValue == text || XfaWidgetWriter.StateName(m.OnValue!) == text);
                if (chosen != null)
                    return chosen.OnValue;
                throw new ArgumentException(
                    $"Field '{name}' is a group of radio buttons: use one of " +
                    string.Join(", ", members.Select(m => $"\"{m.OnValue}\"").Distinct()) + ", or \"Off\" to clear it.");
            }

            case "choiceList":
            {
                if (string.IsNullOrEmpty(text))
                    return string.Empty;
                var values = info.MultiSelect ? text.Split('\n') : new[] { text };
                var saved = values.Select(v => ChoiceSaveValue(info, v, name)).ToList();
                return string.Join("\n", saved);
            }

            default:
                return TextValue(info, text, name);
        }
    }

    private static string ChoiceSaveValue(XfaFieldInfo info, string value, string name)
    {
        if (info.Items.Count == 0)
            return value;
        // XfaItem is a value type: test for a match, never for a non-null FirstOrDefault.
        if (info.Items.Any(i => i.Save == value))
            return value;
        foreach (var item in info.Items)
        {
            if (item.Display == value)
                return item.Save;
        }
        if (info.Node.Element.Child("ui")?.Child("choiceList").AttrOr("textEntry", "0") == "1")
            return value;
        var shown = info.Items.Take(8).Select(i => i.Save == i.Display ? $"\"{i.Save}\"" : $"\"{i.Save}\" ({i.Display})");
        throw new ArgumentException(
            $"Value '{value}' is not one of the items of the XFA choice list '{name}'. Allowed: " +
            string.Join(", ", shown) + (info.Items.Count > 8 ? $", ... ({info.Items.Count} items)" : string.Empty));
    }

    private static string TextValue(XfaFieldInfo info, string? text, string name)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (!info.Multiline && text.Contains('\n', StringComparison.Ordinal))
            throw new ArgumentException($"Field '{name}' holds one line; the value contains a line break.");
        int? limit = info.CombCells > 0 ? info.CombCells : info.MaxChars is > 0 and var m ? m : null;
        if (limit is { } max && text.Length > max)
            throw new ArgumentException($"Field '{name}' takes at most {max} characters; the value has {text.Length}.");

        if (info.BindPicture is { } picture)
        {
            if (!picture.TryLocalize(text, out var local, out var error))
                throw new ArgumentException($"Field '{name}': {error}.");
            return local;
        }

        // p163 Rule 2: without a bind picture the data holds the canonical value; a ui picture reads the
        // user's text into it.
        var element = info.Node.Element;
        if (XfaFieldPictures.Picture(element, "ui") is { IsSupported: true } ui
            && ui.TryParse(text, XfaLocaleSet.Of(element), XfaFieldPictures.Locale(element), out var canonicalFromUi)
            && canonicalFromUi.Length > 0)
        {
            text = canonicalFromUi;
        }

        if (info.UiKind == "numericEdit" && !IsCanonicalNumber(text))
        {
            // p176: the canonical form of a number has "." as the decimal point and no thousands separator.
            throw new ArgumentException(
                $"Field '{name}' is numeric: write the number with a '.' decimal point and no grouping (for example 1234.5).");
        }
        if (info.UiKind == "dateTimeEdit" && info.Node.Element.Child("value")?.Child("date") != null
            && !(XfaDateTimeValue.TryParseCanonical(text, out var date, out var time) && date != null && time == null))
        {
            // p156: a date field without a bind picture holds the canonical date.
            throw new ArgumentException($"Field '{name}' is a date: write it YYYY-MM-DD.");
        }
        return text;
    }

    private static bool IsCanonicalNumber(string text)
    {
        int i = text.Length > 0 && (text[0] == '-' || text[0] == '+') ? 1 : 0;
        int digits = 0, dots = 0;
        for (; i < text.Length; i++)
        {
            if (char.IsAsciiDigit(text[i]))
                digits++;
            else if (text[i] == '.' && dots++ == 0)
                continue;
            else
                return false;
        }
        return digits > 0;
    }

    /// <summary>
    /// The XFA packets as they were before a fill: the <c>/XFA</c> entry, the packet array's items and
    /// every packet stream's bytes. A refused or failed fill puts them back, so the datasets never hold
    /// a value the pages do not show.
    /// </summary>
    private sealed class CarrierUndo
    {
        private readonly PdfDictionary? _acroForm;
        private readonly PdfObject? _entry;
        private readonly List<PdfObject>? _items;
        private readonly List<(PdfStream Stream, byte[] Bytes)> _streams = new();

        private CarrierUndo(PdfDocument document)
        {
            _acroForm = document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) as PdfDictionary;
            _entry = _acroForm?.GetOptional("XFA");
            var xfa = _entry == null ? null : document.Resolve(_entry);
            if (xfa is PdfStream single)
            {
                _streams.Add((single, single.DecodedData));
            }
            else if (xfa is PdfArray array)
            {
                _items = array.ToList();
                foreach (var item in array)
                {
                    if (document.Resolve(item) is PdfStream stream)
                        _streams.Add((stream, stream.DecodedData));
                }
            }
        }

        public static CarrierUndo Capture(PdfDocument document) => new(document);

        public void Restore(PdfDocument document)
        {
            if (_acroForm == null || _entry == null)
                return;
            _acroForm["XFA"] = _entry;
            if (_items != null && document.Resolve(_entry) is PdfArray array)
            {
                array.Clear();
                foreach (var item in _items)
                    array.Add(item);
            }
            foreach (var (stream, bytes) in _streams)
            {
                if (!ReferenceEquals(stream.DecodedData, bytes))
                    stream.DecodedData = bytes;
            }
        }
    }
}
