using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Forms;

/// <summary>
/// Fills in form fields, and gives the text that a field shows for its value. <see cref="PdfField"/> reads what
/// the file holds.
/// </summary>
public static class PdfFieldFilling
{
    extension(PdfField formField)
    {
        /// <summary>What the field's format, keystroke, validate and calculate scripts ask for (#2369).</summary>
        internal Excise.Forms.Calculation.FormFieldScripts Scripts => Excise.Forms.Calculation.FormFieldScripts.Read(formField.Document, formField);

        /// <summary>
        /// What a text field shows when it is not being edited: "$1,234.50" for a stored "1234.5" in a field with a
        /// currency format (#2369), or the text a dynamic XFA form draws (#2033). The stored value when the field
        /// has no format or its value does not fit it.
        /// </summary>
        public string? DisplayText => formField.XfaDisplayText ?? formField.Formatted(formField.Value).Text;

        /// <summary>The field's format draws its present value in red: a negative number, which may carry no other sign.</summary>
        internal bool IsDisplayedRed => formField.Formatted(formField.Value).IsRed;

        /// <summary>What an input shows while the field is edited: the stored value, with the format's own decimal mark.</summary>
        internal string? EditText => formField.Value is { } value && formField.FieldType == PdfFieldType.Text && formField.Scripts.Input is { } input ? input.Edit(value) : formField.Value;
    }

    /// <summary>
    /// Set the field's value (/V entry). For Text and Choice fields, the value
    /// is stored as a PDF string. For Button (checkbox/radio) fields, the value
    /// is stored as a PDF name (e.g. "Yes" / "Off") and each widget annotation's
    /// /AS appearance state is updated to match.
    ///
    /// Redraws each text or choice widget's appearance for the new value, or,
    /// where it cannot, removes the stale appearance and sets
    /// /NeedAppearances=true so PDF readers regenerate it (#2017: the old
    /// appearance never survives a change). Callers who want
    /// to bake the value into static page content should call
    /// <see cref="PdfFormFlattening.FlattenAcroForm"/> after setting all values.
    ///
    /// Pass null to clear the value (removes /V).
    ///
    /// Throws InvalidOperationException if the field is read-only or is a
    /// Signature field. Throws ArgumentException if the value isn't valid
    /// for the field's type (e.g. a Choice field's options), or — for a widget
    /// authored in this session with a non-embedded font — contains a character
    /// that font cannot represent (#1671; the field is left unchanged).
    ///
    /// A field the XFA layout generated for a dynamic form (#2029) is set through
    /// its datasets instead: the data node is written, FormCalc runs again and the
    /// pages are laid out again in place, replacing this document's generated
    /// fields (read them again from <see cref="PdfDocument.GetAcroForm"/>). The
    /// value is the form's: a choice's save value or display text, a check's on
    /// value or "Off", a date as its bind picture or YYYY-MM-DD. A refusal throws
    /// InvalidOperationException (field not editable, the layout would move user
    /// annotations, a stale handle) or ArgumentException (value outside the field's
    /// rules) and leaves the document unchanged.
    ///
    /// The value is stored as given, and no other field is calculated; <see cref="Fill(PdfField, string?)"/> is what a person
    /// filling the form does.
    /// </summary>
    public static void SetValue(this PdfField field, string? value)
    {
        field.CalculationProblems = [];
        // #2029: a field excise generated for a dynamic XFA form is filled through the form's data
        // (datasets written, form laid out again); its /V is regenerated, never set alone.
        if (XfaSupport.Current.TrySetValue(field.Document, field, value))
            return;

        field.RefuseIfReadOnly();
        field.StoreValue(value);
    }

    /// <summary>
    /// Fill the field as a person does (#2369): <paramref name="typed"/> is checked against the field's standard
    /// Acrobat format and range and stored plain ("$1,234.50" as 1234.50), the page shows it formatted, and the
    /// form's calculated fields are calculated again. <see cref="PdfField.LinkedChanges"/> then lists every other field
    /// that changed, and <see cref="PdfField.CalculationProblems"/> any total that could not be updated. Scripts that are
    /// not a call to a standard function are never run.
    /// </summary>
    /// <exception cref="ArgumentException">The text does not fit the field; nothing changed. Also as <see cref="SetValue(PdfField, string?)"/>.</exception>
    /// <exception cref="InvalidOperationException">As <see cref="SetValue(PdfField, string?)"/>.</exception>
    public static void Fill(this PdfField field, string? typed)
    {
        field.SetValue(field.FieldType == PdfFieldType.Text && !field.IsReadOnly ? field.Scripts.Accept(typed) : typed);
        var problems = new List<string>();
        // A calculated field typed into is calculated over; it is this edit, not a change beside it.
        var calculated = Excise.Forms.Calculation.FormCalculation.Recalculate(field.Document, problems)
            .Where(c => !ReferenceEquals(c.Field.RawDictionary, field.RawDictionary)).ToList();
        field.CalculationProblems = problems;
        if (calculated.Count > 0)
            field.LinkedChanges = [.. field.LinkedChanges, .. calculated];
    }

    /// <summary>Set the value of a calculated field, which its form usually marks read-only (#2369).</summary>
    internal static void SetCalculatedValue(this PdfField field, string value) => field.StoreValue(value);

    /// <summary>
    /// Undo and redo: put back a value the field held, calculated (and so usually read-only) or not. Nothing is
    /// calculated again.
    /// </summary>
    internal static void RestoreValue(this PdfField field, string? value) => field.StoreValue(value, isHeld: true);

    /// <summary>
    /// Undo of an edit: <see cref="SetValue(PdfField, string?)"/> with a value the field held before, which a dynamic XFA form
    /// takes as it is and never reads as typed text (#2636).
    /// </summary>
    internal static void SetHeldValue(this PdfField field, string? value)
    {
        field.CalculationProblems = [];
        if (XfaSupport.Current.TrySetValue(field.Document, field, value, held: true))
            return;
        if (field.FieldType != PdfFieldType.Choice)
        {
            field.SetValue(value);
            return;
        }
        field.RefuseIfReadOnly();
        field.StoreValue(value, isHeld: true);
    }

    /// <summary>
    /// #2285: set a check box to <paramref name="state"/> (an on-state or <c>Off</c>) because another
    /// box bound to the same XFA value changed: <c>/V</c> and each widget's <c>/AS</c>, and nothing
    /// written back to the datasets, which already hold the value. Returns whether it changed.
    /// </summary>
    internal static bool SetLinkedButtonState(this PdfField field, string state)
    {
        if (field.FieldType != PdfFieldType.Button || string.Equals(field.Value ?? "Off", state, StringComparison.Ordinal))
            return false;
        field.RawDictionary.Set("V", field.StateNamed(state));
        field.SetButtonAppearanceState(state);
        field.ForgetPageText();
        return true;
    }

    /// <summary>
    /// The text a page draws for this field, null when it draws none (#2537): <paramref name="shown"/> when
    /// the widget's normal appearance shows text, or, with no appearance, the stored value the renderer draws
    /// in its place.
    /// </summary>
    internal static string? TextOnPage(this PdfField field, string shown)
    {
        var widget = field.WidgetDictionaries.Count > 0 ? field.WidgetDictionaries[0] : field.RawDictionary;
        if (field.IsHidden)
            return null;
        if (field.Entry(widget, "AP") is not PdfDictionary appearances || field.Entry(appearances, "N") is not { } normal)
            return field.FieldType == PdfFieldType.Text && !string.IsNullOrEmpty(field.Value) ? field.Value : null;
        var page = field.WidgetPageNumbers.Count > 0 ? field.WidgetPageNumbers[0] : field.PageNumber;
        if (normal is not PdfStream appearance || page is not { } number || number < 1 || number > field.Document.PageCount)
            return null;
        try
        {
            return ShowsText(new Excise.Content.ContentStreamParser(appearance.DecodedData, field.Document.GetPage(number),
                field.Entry(appearance, "Resources") as PdfDictionary).Parse().Operators)
                ? shown
                : null;
        }
        catch (System.Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// #2030: the entry of <see cref="PdfField.Options"/> that shows <paramref name="value"/>. A choice whose
    /// <c>/Opt</c> holds [export, display] pairs (every field excise generates for an XFA choice list:
    /// "081" shown as "Albania") stores the export value in <c>/V</c>, which is not in
    /// <see cref="PdfField.Options"/>. Returns <paramref name="value"/> itself when no pair exports it.
    /// </summary>
    internal static string? OptionShowing(this PdfField field, string? value)
    {
        if (value == null || field.Options == null || field.Options.Contains(value))
            return value;
        if (field.RawDictionary.ResolveArray(field.Document, "Opt") is not { } opt)
            return value;
        foreach (var item in opt)
        {
            if (field.Document.Resolve(item) is PdfArray { Count: >= 2 } pair
                && field.ResolveString(pair[0]) == value
                && field.ResolveString(pair[1]) is { } display)
            {
                return display;
            }
        }
        return value;
    }

    private static void RefuseIfReadOnly(this PdfField field)
    {
        if (field.IsReadOnly)
            throw new InvalidOperationException(
                $"Field '{field.FullName}' is read-only (Ff bit 0 set) and cannot be modified.");
    }

    /// <summary>
    /// What <c>/V</c> holds for the option a person chose (ISO 32000-2 Table 234): the export value of an
    /// [export, display] pair, given its display text or the export value itself. Display text comes first,
    /// because it is what <see cref="PdfField.Options"/> offers. Null when no option has either.
    /// </summary>
    private static string? StoredOption(this PdfField field, string chosen)
    {
        var options = field.RawDictionary.ResolveArray(field.Document, "Opt")?.Select(field.Document.Resolve).ToList() ?? [];
        foreach (var option in options)
        {
            if (option is not PdfArray { Count: >= 2 } pair)
            {
                if (field.ResolveString(option) == chosen)
                    return chosen;
            }
            else if (field.ResolveString(pair[1]) == chosen)
            {
                return field.ResolveString(pair[0]) ?? chosen;
            }
        }
        return options.Any(o => o is PdfArray { Count: >= 2 } pair && field.ResolveString(pair[0]) == chosen)
            || field.Options?.Contains(chosen) == true ? chosen : null;
    }

    /// <param name="isHeld">The value is one the field held, and goes back as it was.</param>
    private static void StoreValue(this PdfField field, string? value, bool isHeld = false)
    {
        if (field.FieldType == PdfFieldType.Signature)
            throw new InvalidOperationException(
                $"Field '{field.FullName}' is a Signature field. Use the signing API to populate signatures.");

        // #2013: a static XFA form keeps a second copy of each value in its
        // datasets packet. Refuse a value XML cannot carry before /V changes.
        XfaSupport.Current.EnsureValueWritable(field.Document, value, field.FullName);

        if (value == null)
        {
            field.RawDictionary.Remove("V");
            // For buttons, also reset /AS on widgets to /Off.
            if (field.FieldType == PdfFieldType.Button)
                field.SetButtonAppearanceState("Off");
            else if (field.FieldType == PdfFieldType.Choice)
                field.RawDictionary.Remove("I");
            field.RefreshAppearances(null);
            field.LinkedChanges = XfaSupport.Current.TakeValue(field.Document, field, null);
            return;
        }

        // #1671: an authored text widget redraws its appearance through its font,
        // and a character that font cannot represent would be written as '?'.
        // Refuse here, before /V changes, so a refusal leaves the field as it was.
        if (field.FieldType != PdfFieldType.Button)
        {
            IReadOnlyList<PdfDictionary> targets = field.WidgetDictionaries.Count > 0
                ? field.WidgetDictionaries
                : new[] { field.RawDictionary };
            var shown = field.Formatted(value).Text;
            foreach (var widget in targets)
                AcroFormAuthoring.EnsureValueDrawable(field.Document, widget, shown, field.FullName);
        }

        switch (field.FieldType)
        {
            case PdfFieldType.Button:
                // Checkbox / radio: /V is a name, and each widget's /AS reflects state.
                value = field.ButtonStateFor(value);
                field.RawDictionary.Set("V", field.StateNamed(value));
                field.SetButtonAppearanceState(value);
                break;

            case PdfFieldType.Choice:
                if (!isHeld && field.Options is { Count: > 0 })
                {
                    value = field.StoredOption(value) ?? (field.TakesTypedChoice ? value : throw new ArgumentException(
                        $"Value '{value}' is not one of the choice field options for '{field.FullName}'. " +
                        $"Allowed: {string.Join(", ", field.Options)}",
                        nameof(value)));
                }
                field.RawDictionary.Set("V", new PdfString(value));
                // The rows chosen before; readers that go by them would still mark those.
                field.RawDictionary.Remove("I");
                break;

            case PdfFieldType.Text:
            default:
                field.RawDictionary.Set("V", new PdfString(value));
                break;
        }

        field.RefreshAppearances(value);

        // ISO 32000-2 Annex K.2: the XFA field values shall be consistent with
        // the AcroForm /V. Writes the same value into the datasets of a static
        // XFA form; a no-op for any other document (#2013).
        field.LinkedChanges = XfaSupport.Current.TakeValue(field.Document, field, value);
    }

    /// <summary>
    /// Bring every widget's appearance in line with the new value.
    /// <list type="bullet">
    /// <item>A widget excise authored in this session is redrawn with its
    /// authored font (#1444).</item>
    /// <item>Any other text or choice widget (every document opened from a file,
    /// including one Acrobat filled) has its old <c>/AP</c> detached, because it
    /// draws the OLD value (#2017), and is redrawn from its <c>/DA</c> and the
    /// AcroForm <c>/DR</c> font by <see cref="FieldAppearanceRegenerator"/>.
    /// When that cannot be done faithfully the widget keeps no <c>/AP</c> and
    /// NeedAppearances is set, so the reader regenerates it from <c>/V</c>.</item>
    /// <item>A button keeps its <c>/AP</c>; <c>/AS</c> selects the state. A
    /// button value naming no authored state sets NeedAppearances.</item>
    /// </list>
    /// <para>⚠️ NeedAppearances costs PDF/A conformance (ISO 19005-2 6.4.1#3,
    /// ISO 19005-1 6.9#1, #1508); it is now set only for the widgets the
    /// regenerator refuses.</para>
    /// </summary>
    private static void RefreshAppearances(this PdfField field, string? value)
    {
        // #2017: a rich-text value (/RV, §12.7.4.3) is the OLD value in markup;
        // a plain /V replaces it, so it must not survive the change.
        if (field.FieldType == PdfFieldType.Text && field.RawDictionary.ContainsKey("RV"))
            field.RawDictionary.Remove("RV");

        IReadOnlyList<PdfDictionary> widgets = field.WidgetDictionaries.Count > 0
            ? field.WidgetDictionaries
            : new[] { field.RawDictionary };

        // #2369: the page shows the value through the field's format; /V stays plain.
        var (shown, isRed) = field.Formatted(value);
        var allRedrawn = true;
        foreach (var widget in widgets)
        {
            if (AcroFormAuthoring.TryRegenerateAppearance(field.Document, widget, field.FieldType == PdfFieldType.Button ? value : shown))
                continue;

            if (field.FieldType != PdfFieldType.Button)
            {
                // #2017: the existing appearance draws the OLD value. Detach it
                // first, unconditionally, so it is neither drawn by a reader that
                // ignores NeedAppearances nor saved: replacing the widget's own
                // /AP entry never edits an /AP or stream another widget shares,
                // and the writer saves only what is still reachable. Then redraw
                // from /DA and /DR where that can be done faithfully; otherwise
                // the widget is left with no /AP and the reader regenerates it.
                var previousResources = field.PreviousAppearanceResources(widget);
                widget.Remove("AP");
                if (FieldAppearanceRegenerator.TryRegenerate(field.Document, field, widget, shown, previousResources, isRed ? "1 0 0 rg" : null))
                    continue;
            }

            // Buttons keep their /AP: /AS selects among fixed on/off states that
            // carry no value text.
            allRedrawn = false;
        }

        if (!allRedrawn)
            field.Document.SetAcroFormNeedAppearances();
        field.ForgetPageText();
    }

    /// <summary>
    /// Have every page that shows the field read its text again: a page's text includes the values its fields
    /// show, and searching and redacting the same open document must see the new one.
    /// </summary>
    private static void ForgetPageText(this PdfField field)
    {
        IReadOnlyList<PdfDictionary> widgets = field.WidgetDictionaries.Count > 0 ? field.WidgetDictionaries : [field.RawDictionary];
        for (var i = 0; i < widgets.Count; i++)
        {
            var number = (i < field.WidgetPageNumbers.Count ? field.WidgetPageNumbers[i] : null) ?? field.PageNumber;
            if (number is { } known && known >= 1 && known <= field.Document.PageCount && field.Lists(field.Document.GetPage(known), widgets[i]))
            {
                field.Document.GetPage(known).InvalidateTextExtractionCache();
                continue;
            }
            // The pages were moved since this field was read, or the file does not say which page it is.
            for (var page = 1; page <= field.Document.PageCount; page++)
            {
                if (field.Lists(field.Document.GetPage(page), widgets[i]))
                    field.Document.GetPage(page).InvalidateTextExtractionCache();
            }
        }
    }

    private static bool Lists(this PdfField field, PdfPage page, PdfDictionary widget) =>
        page.Dictionary.ResolveArray(field.Document, "Annots") is { } annotations &&
        annotations.Any(entry => ReferenceEquals(field.Document.Resolve(entry), widget));

    /// <summary>The <c>/Resources</c> of the widget's current <c>/AP /N</c> stream, read before it is detached.</summary>
    private static PdfDictionary? PreviousAppearanceResources(this PdfField field, PdfDictionary widget)
    {
        if (widget.ResolveDictionary(field.Document, "AP") is not { } ap) return null;
        if (ap.ResolveStream(field.Document, "N") is not { } normal) return null;
        return normal.ResolveDictionary(field.Document, "Resources");
    }

    /// <summary>
    /// Update the /AS (appearance state) entry on each widget dictionary so
    /// readers without /NeedAppearances support still display the correct
    /// state.
    /// </summary>
    private static void SetButtonAppearanceState(this PdfField field, string state)
    {
        // §12.7.5.2.3: /AS names a key of the widget's /AP /N. A radio kid that
        // has no appearance for the chosen state is off; a widget with no
        // appearance states at all takes the name as given.
        foreach (var widget in field.WidgetDictionaries)
        {
            var onStates = field.GetWidgetOnStates(widget).ToList();
            widget.Set("AS", state == "Off" ? new PdfName("Off")
                : onStates.Count == 0 ? field.StateNamed(state)
                : onStates.Find(s => s.Text == state) ?? new PdfName("Off"));
        }
    }

    /// <summary>The name the file gives an appearance state, or the UTF-8 one for a state it does not hold.</summary>
    private static PdfName StateNamed(this PdfField field, string state)
        => field.WidgetDictionaries.SelectMany(field.GetWidgetOnStates).FirstOrDefault(s => s.Text == state) ?? PdfName.FromText(state);

    /// <summary>
    /// The appearance state a checkbox or radio value selects (#2051): <c>Off</c>
    /// or an on-state, also when written with the leading slash the field listing
    /// prints. Any other name would be stored as /V while every widget draws
    /// unchecked, so it is refused, as a choice field refuses a value that is not
    /// an option. The on-states are <see cref="PdfField.ButtonExportValues"/>. A button
    /// with no appearance states has any non-Off name its producer already
    /// stored in /V or /DV and, for a checkbox, the name the spec recommends for
    /// the on state, <c>Yes</c> (ISO 32000-2 §12.7.5.2.3). A radio group with
    /// neither has no knowable states and takes the name as given.
    /// </summary>
    private static string ButtonStateFor(this PdfField field, string value)
    {
        // The name as the file spells it is taken too: it is what earlier versions returned (#2632).
        value = new PdfName(value).Text;
        var states = field.ButtonExportValues.ToList();
        if (states.Count == 0)
        {
            if (!field.IsRadioButton) states.Add("Yes");
            foreach (var stored in new[] { field.Value, field.DefaultValue })
                if (!string.IsNullOrEmpty(stored) && stored != "Off" && !states.Contains(stored))
                    states.Add(stored);
            if (states.Count == 0) return value;
        }
        if (value == "Off" || states.Contains(value))
            return value;
        if (value.Length > 1 && value[0] == '/' && (value[1..] == "Off" || states.Contains(value[1..])))
            return value[1..];
        throw new ArgumentException(
            $"Value '{value}' is not an appearance state of the {(field.IsRadioButton ? "radio button" : "checkbox")} '{field.FullName}'. " +
            $"Allowed: Off, {string.Join(", ", states)}",
            nameof(value));
    }

    private static PdfObject? Entry(this PdfField field, PdfDictionary dictionary, string key) =>
        dictionary.GetOptional(key) is { } value ? field.Document.Resolve(value) : null;

    private static bool ShowsText(IEnumerable<Excise.Content.ContentOperator> operators) => operators.Any(op => op.Name switch
    {
        "Do" => true,
        "Tj" or "TJ" or "'" or "\"" => op.Operands.Any(o =>
            o is PdfString { Bytes.Length: > 0 } || (o is PdfArray items && items.OfType<PdfString>().Any(i => i.Bytes.Length > 0))),
        _ => false,
    });

    private static (string? Text, bool IsRed) Formatted(this PdfField field, string? value) =>
        field.FieldType == PdfFieldType.Text && !string.IsNullOrEmpty(value) && field.Scripts.Format?.Display(value) is { } shown
            ? (shown.Text, shown.IsRed)
            : (value, false);
}
