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
                $"in an earlier session, and the form cannot be filled again: {document.XfaFillRefusal ?? "it was not laid out on open"}.");
        }

        var undo = CarrierUndo.Capture(document);
        var notes = new List<string>();
        try
        {
            WriteData(document, session, info, value, field.FullName, notes);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            undo.Restore(document);
            throw;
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
    /// Check <paramref name="value"/> against the field and write it into the datasets, without laying
    /// the form out again. Throws <see cref="InvalidOperationException"/> (read-only, refused by the
    /// write-back) or <see cref="ArgumentException"/> (a value the field does not take); the caller
    /// restores the packets.
    /// </summary>
    private static void WriteData(PdfDocument document, XfaFillSession session, XfaFieldInfo info, string? value, string name, List<string> notes)
    {
        if (!info.Editable)
        {
            throw new InvalidOperationException(
                $"Field '{name}' of the XFA form cannot be filled: {string.Join("; ", info.ReadOnlyReasons)}.");
        }

        var data = DataValue(session, info, value, name);
        if (data != null)
        {
            try
            {
                XmlConvert.VerifyXmlChars(data);
            }
            catch (XmlException)
            {
                throw new ArgumentException(
                    $"Field '{name}' belongs to an XFA form, whose data is XML; the value contains a " +
                    "character XML cannot carry (a control character or an unpaired surrogate).",
                    nameof(value));
            }
        }

        var refusal = XfaStaticDataSync.WriteDynamic(document, info.SomPath, info.Node.Kind, data, notes.Add);
        if (refusal != null)
            throw new InvalidOperationException($"Field '{name}' of the XFA form was not filled: {refusal}");
    }

    /// <summary>
    /// #2031, decision 18: on reopening a form excise laid out, whose datasets still match the hash
    /// recorded with its widgets, a generated field whose <c>/V</c> differs from what the layout wrote
    /// was edited by another application after the save, and that edit is newer than the data. Each
    /// such value is written into the datasets the way a fill writes it (the same checks), and reported;
    /// one the field does not take is reported and left to the data. Returns whether the datasets
    /// changed (the caller then lays the form out again). A failure part-way restores the packets.
    /// </summary>
    internal static bool TakeWidgetEdits(PdfDocument document, XfaFillSession session)
    {
        if (document.GetAcroForm() is not { } form)
            return false;

        var undo = CarrierUndo.Capture(document);
        bool changed = false;
        try
        {
            foreach (var info in session.Fields)
            {
                // A calculated value is derived again on every layout (FormCalc runs on reopen too, and a
                // script may read the clock), so its /V is no record of an edit.
                if (info.InPageArea || info.HasCalculate || form.FindField(info.SomPath) is not { } field
                    || !IsGenerated(document, field))
                {
                    continue;
                }
                var shown = XfaWidgetWriter.ValueText(document, field.RawDictionary.GetOptional("V"));
                var laidOut = XfaWidgetWriter.ValueText(document, XfaWidgetWriter.ValueEntry(info));
                if (shown == laidOut)
                    continue;

                var notes = new List<string>();
                try
                {
                    WriteData(document, session, info, shown, info.SomPath, notes);
                    changed = true;
                    session.Note($"XFA: the value of '{info.SomPath}' was changed by another application after excise " +
                                 "saved the form; it was written into the form data");
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    session.Note($"XFA: the value of '{info.SomPath}' was changed by another application after excise " +
                                 $"saved the form and was not taken ({ex.Message}); the form data's value is shown");
                }
                foreach (var note in notes)
                    session.Note(note);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            undo.Restore(document);
            throw;
        }
        return changed;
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
                new[] { $"the form excise saved cannot be filled again: {document.XfaFillRefusal ?? "it was not laid out on open"}" },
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
    /// fill session (rebuilt when a form excise saved is reopened, #2031), and it has a widget a reader shows, with an area (a hidden field's one widget is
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
        var chain = XfaFormSom.ResolveChain(session.Form, NormalizeExpression(expression));
        if (chain == null)
            return null;
        var target = chain[^1];
        return session.Fields.FirstOrDefault(f => !f.InPageArea && ReferenceEquals(f.Node, target))?.SomPath;
    }

    /// <summary><c>xfa.form.</c> or <c>$form.</c> in front of a typed SOM expression read as <c>form.</c> (p72-73, p87).</summary>
    private static string NormalizeExpression(string expression)
    {
        var text = expression.Trim();
        foreach (var prefix in new[] { "xfa.form.", "$form." })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
                return "form." + text[prefix.Length..];
        }
        return text;
    }

    /// <summary>
    /// #2032: add an instance of the repeating subform each of <paramref name="expressions"/> names (SOM
    /// expressions, indices optional) after its last one, as the instance manager's <c>addInstance</c>
    /// does, and lay the form out once. Throws <see cref="InvalidOperationException"/> when the form
    /// cannot be filled or a subform takes no more instances; the document is then unchanged.
    /// </summary>
    public static void AddInstances(PdfDocument document, IReadOnlyList<string> expressions) => ChangeInstances(document, expressions, add: true);

    /// <summary>
    /// #2032: remove each instance of a repeating subform <paramref name="expressions"/> name, every index
    /// read against the form as it is before the change, and lay the form out once; as
    /// <see cref="AddInstances"/>.
    /// </summary>
    public static void RemoveInstances(PdfDocument document, IReadOnlyList<string> expressions) => ChangeInstances(document, expressions, add: false);

    /// <summary>#2032: <see cref="AddInstances"/> for one subform.</summary>
    public static void AddInstance(PdfDocument document, string expression) => ChangeInstances(document, new[] { expression }, add: true);

    /// <summary>#2032: <see cref="RemoveInstances"/> for one instance.</summary>
    public static void RemoveInstance(PdfDocument document, string expression) => ChangeInstances(document, new[] { expression }, add: false);

    private static void ChangeInstances(PdfDocument document, IReadOnlyList<string> expressions, bool add)
    {
        if (expressions.Count == 0)
            return;
        var verb = add ? "added" : "removed";
        if (document.XfaFillSession is not { } session)
        {
            throw new InvalidOperationException(
                $"No instance of the XFA form was {verb}: {document.XfaFillRefusal ?? "the document is not a dynamic XFA form excise laid out"}.");
        }

        var undo = CarrierUndo.Capture(document);
        var notes = new List<string>();
        var refusal = XfaStaticDataSync.WriteInstances(document, expressions.Select(NormalizeExpression).ToList(), add, notes.Add);
        if (refusal != null)
        {
            undo.Restore(document);
            throw new InvalidOperationException($"No instance of the XFA form was {verb}: {refusal}");
        }

        IReadOnlyList<string> layoutNotes;
        try
        {
            layoutNotes = PdfXfaLayout.Relayout(document, session);
        }
        catch (InvalidOperationException ex)
        {
            undo.Restore(document);
            throw new InvalidOperationException($"No instance of the XFA form was {verb}: {ex.Message}", ex);
        }

        foreach (var note in notes.Concat(layoutNotes))
            session.Note(note);
    }

    /// <summary>
    /// #2032: the repeating subforms of the form laid out in this session (an <c>occur</c> whose max is
    /// above its min, p786), each with its instances and what <see cref="AddInstance"/> and
    /// <see cref="RemoveInstance"/> would accept: the same resolution and checks, so a caller that
    /// enables its controls from <see cref="XfaRepeatingSection.CanAdd"/> and
    /// <see cref="XfaRepeatingSection.CanRemove"/> never offers a change the write refuses. A section
    /// whose instances cannot be managed (nameless, <c>match="none"</c>, global, read-only, a signed
    /// form) is listed with its reason. Empty when the document has no fill session.
    /// </summary>
    public static IReadOnlyList<XfaRepeatingSection> RepeatingSections(PdfDocument document)
    {
        if (document.XfaFillSession is not { } session)
            return Array.Empty<XfaRepeatingSection>();
        string? signed = XfaPackets.TryRead(document, out var packets, out _) && packets!.HasXmlSignature
            ? "the form carries an XML signature, whose signed data must not change (XFA 3.3 p559)."
            : null;
        var paths = XfaFormSom.Paths(session.Form, new XfaBudget(TimeSpan.FromSeconds(10), CancellationToken.None));
        var sections = new List<XfaRepeatingSection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Visit(session.Form, string.Empty);
        return sections;

        void Visit(XfaFormNode node, string enteredPath)
        {
            if (paths.TryGetValue(node, out var own) && own.Length > 0)
                enteredPath = own;
            foreach (var element in RepeatingChildren(node.Element))
            {
                var instances = node.Children.Where(c => ReferenceEquals(c.Element, element)).ToList();
                var name = element.Attr("name");
                string expression = instances.Count > 0 && paths.TryGetValue(instances[0], out var first)
                    ? first
                    : string.IsNullOrEmpty(name) ? string.Empty : (enteredPath.Length == 0 ? name : enteredPath + "." + name);
                if (expression.Length == 0 || !seen.Add(expression))
                    continue;
                if (!XfaStaticDataSync.QueryInstances(session.Form, NormalizeExpression(expression), out var count, out var min, out var max, out var refusal))
                {
                    (min, max, _) = XfaMerge.Occur(element);
                    count = instances.Count;
                    refusal = "the subform has no name excise can address.";
                }
                var listed = instances
                    .Select((instance, i) => paths.TryGetValue(instance, out var path)
                        ? Instance(session, path, i)
                        : null)
                    .OfType<XfaSectionInstance>()
                    .ToList();
                sections.Add(new XfaRepeatingSection(
                    string.IsNullOrEmpty(name) ? "(unnamed section)" : name, expression, count, min, max,
                    signed ?? (listed.Count == count ? refusal : refusal ?? "its rows have no name excise can address."), listed));
            }
            foreach (var child in node.Children)
            {
                if (child.IsContainer)
                    Visit(child, enteredPath);
            }
        }

        static IEnumerable<System.Xml.Linq.XElement> RepeatingChildren(System.Xml.Linq.XElement container)
        {
            foreach (var child in container.Elements())
            {
                if (child.Name.LocalName == "subformSet")
                {
                    foreach (var inner in RepeatingChildren(child))
                        yield return inner;
                }
                else if (child.Name.LocalName == "subform" && child.Child("occur") != null
                         && XfaMerge.Occur(child) is var (min, max, _) && max != min)
                {
                    yield return child;
                }
            }
        }

        static XfaSectionInstance Instance(XfaFillSession session, string path, int index)
        {
            int page = -1;
            PdfPageRect? area = null;
            foreach (var field in session.Fields)
            {
                if (field.InPageArea || field.PageIndex < 0 || !field.SomPath.StartsWith(path + ".", StringComparison.Ordinal))
                    continue;
                if (page < 0)
                    page = field.PageIndex;
                if (field.PageIndex == page && field.Rect is { } rect)
                    area = area is { } so ? Union(so, rect) : rect;
            }
            return new XfaSectionInstance(path, index, page, area);
        }

        static PdfPageRect Union(PdfPageRect a, PdfPageRect b)
        {
            double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return new PdfPageRect(a.PageNumber, x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Y2, b.Y2) - y, a.Space, a.UnitsPerPoint);
        }
    }

    /// <summary>
    /// #2032: the XFA packets as they are now, for <see cref="RestoreData"/>. An undo of a row change
    /// puts the data back exactly (a removed row's values and its place), which adding a row again
    /// could not.
    /// </summary>
    public static XfaDataSnapshot CaptureData(PdfDocument document) => new(CarrierUndo.Capture(document));

    /// <summary>
    /// #2032: put the XFA packets back as <paramref name="snapshot"/> holds them and lay the form out
    /// once, as a row change does. Throws <see cref="InvalidOperationException"/> when the document has
    /// no fill session or the layout fails; the document is then unchanged.
    /// </summary>
    public static void RestoreData(PdfDocument document, XfaDataSnapshot snapshot)
    {
        if (document.XfaFillSession is not { } session)
            throw new InvalidOperationException($"The XFA form data was not restored: {document.XfaFillRefusal ?? "the document is not a dynamic XFA form excise laid out"}.");
        var current = CarrierUndo.Capture(document);
        snapshot.Carrier.Restore(document);
        IReadOnlyList<string> layoutNotes;
        try
        {
            layoutNotes = PdfXfaLayout.Relayout(document, session);
        }
        catch (InvalidOperationException ex)
        {
            current.Restore(document);
            throw new InvalidOperationException($"The XFA form data was not restored: {ex.Message}", ex);
        }
        foreach (var note in layoutNotes)
            session.Note(note);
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
    internal sealed class CarrierUndo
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

/// <summary>#2032: the XFA packets of a document at one moment (<see cref="XfaDynamicFill.CaptureData"/>).</summary>
internal sealed class XfaDataSnapshot
{
    internal XfaDataSnapshot(XfaDynamicFill.CarrierUndo carrier) => Carrier = carrier;

    internal XfaDynamicFill.CarrierUndo Carrier { get; }
}

/// <summary>
/// #2032: one repeating subform of a laid-out dynamic XFA form (<see cref="XfaDynamicFill.RepeatingSections"/>).
/// <see cref="Expression"/> names it for <see cref="XfaDynamicFill.AddInstance"/>; <see cref="Max"/> is -1
/// when it has no upper bound; <see cref="Refusal"/> says why no instance can be added or removed.
/// </summary>
internal sealed record XfaRepeatingSection(
    string Name, string Expression, int Count, int Min, int Max, string? Refusal, IReadOnlyList<XfaSectionInstance> Instances)
{
    /// <summary>An instance can be added: the section is managed and below its occur max.</summary>
    public bool CanAdd => Refusal == null && (Max < 0 || Count < Max);

    /// <summary>An instance can be removed: the section is managed and above its occur min.</summary>
    public bool CanRemove => Refusal == null && Count > Min;
}

/// <summary>One instance of an <see cref="XfaRepeatingSection"/>: its SOM path (for <see cref="XfaDynamicFill.RemoveInstance"/>), 0-based index and page (-1 when it shows no field), and the area its fields cover on that page.</summary>
internal sealed record XfaSectionInstance(string SomPath, int Index, int PageIndex, PdfPageRect? Area);
