using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Represents a single PDF form field from an interactive form (AcroForm).
/// A field may have a text value (/V), a default value (/DV), flags (/Ff),
/// and widget annotations that define its visual representation on pages.
/// PDF spec §12.7.
/// </summary>
public sealed class PdfField
{
    private readonly PdfDocument _document;
    internal PdfDocument Document => _document;

    /// <summary>
    /// The fully-qualified field name, formed by concatenating the /T entries
    /// of the field and its ancestors with dots. For example, "Address.City".
    /// </summary>
    public string FullName { get; }

    /// <summary>
    /// The partial field name (/T entry) for this specific field, not including parent names.
    /// </summary>
    public string PartialName { get; }

    /// <summary>
    /// The field type (Button, Text, Choice, Signature, or Unknown).
    /// </summary>
    public PdfFieldType FieldType { get; }

    /// <summary>
    /// The field's current value (/V entry), or null if not set.
    /// For text fields, this is a string. For choice fields, this is
    /// typically one of the option values. For buttons, this is usually
    /// a name like /Yes or /Off.
    ///
    /// This property re-reads the underlying dictionary, so it reflects
    /// any mutation made via <see cref="SetValue(string?)"/>.
    /// </summary>
    public string? Value => ResolveString(RawDictionary.GetOptional("V"));

    /// <summary>
    /// The field's default value (/DV entry), or null if not set.
    /// Used when the field has no explicit value.
    /// </summary>
    public string? DefaultValue => ResolveString(RawDictionary.GetOptional("DV"));

    /// <summary>
    /// The field's alternate field name (/TU, §12.7.3.3) -- its accessible
    /// name in every reader that exposes one, and the tooltip authoring
    /// already writes via <c>AcroFormAuthoring.SetTooltip</c> / the
    /// <c>tooltip:</c> parameters on <c>AddTextField</c> etc. (#1443).
    /// Read-only: reading was the gap, the authoring path already covers
    /// writing.
    /// </summary>
    public string? Tooltip => ResolveString(RawDictionary.GetOptional("TU"));

    /// <summary>
    /// For choice fields, the list of available options (/Opt array).
    /// Each element is a string (the display/export value) or a 2-element
    /// array [exportValue, displayValue]. This property contains the
    /// display values. Null for non-choice fields.
    /// </summary>
    public IReadOnlyList<string>? Options { get; }

    /// <summary>
    /// #2030: for a field excise generated for a dynamic XFA form, why it is read-only and the form's
    /// validation hints; null for any other field. Read each time: a fill replaces the generated fields.
    /// </summary>
    internal Excise.Core.Xfa.XfaFieldEditInfo? XfaEditInfo => Excise.Core.Xfa.XfaDynamicFill.Describe(_document, this);

    /// <summary>
    /// Who locked this read-only field by signing (#2616), as a sentence; null for any other field. The
    /// signatures are read once for the document: signing makes a new file, which is opened again.
    /// </summary>
    internal string? SigningLock => IsReadOnly
        ? SigningRulesOf.GetValue(_document, Excise.Core.Signatures.SigningRules.For).RefusalToFill(FullName)
        : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfDocument, Excise.Core.Signatures.SigningRules> SigningRulesOf = new();

    /// <summary>
    /// #2033: for a text field excise generated for a dynamic XFA form, the text its page draws (the
    /// value through the form's format picture, XFA 3.3 p164); null for any other field. <see cref="Value"/>
    /// stays the canonical value. Read each time: a fill replaces the generated fields.
    /// </summary>
    internal string? XfaDisplayText => Excise.Core.Xfa.XfaDynamicFill.DisplayText(_document, this);

    /// <summary>What the field's format, keystroke, validate and calculate scripts ask for (#2369).</summary>
    internal Excise.Core.Forms.FormFieldScripts Scripts => Excise.Core.Forms.FormFieldScripts.Read(_document, this);

    /// <summary>
    /// What a text field shows when it is not being edited: "$1,234.50" for a stored "1234.5" in a field with a
    /// currency format (#2369), or the text a dynamic XFA form draws (#2033). The stored value when the field
    /// has no format or its value does not fit it.
    /// </summary>
    public string? DisplayText => XfaDisplayText ?? Formatted(Value).Text;

    /// <summary>The field's format draws its present value in red: a negative number, which may carry no other sign.</summary>
    internal bool IsDisplayedRed => Formatted(Value).IsRed;

    /// <summary>What an input shows while the field is edited: the stored value, with the format's own decimal mark.</summary>
    internal string? EditText => Value is { } value && FieldType == PdfFieldType.Text && Scripts.Input is { } input ? input.Edit(value) : Value;

    /// <summary>
    /// The text a page draws for this field, null when it draws none (#2537): <paramref name="shown"/> when
    /// the widget's normal appearance shows text, or, with no appearance, the stored value the renderer draws
    /// in its place.
    /// </summary>
    internal string? TextOnPage(string shown)
    {
        var widget = WidgetDictionaries.Count > 0 ? WidgetDictionaries[0] : RawDictionary;
        if (IsHidden)
            return null;
        if (Entry(widget, "AP") is not PdfDictionary appearances || Entry(appearances, "N") is not { } normal)
            return FieldType == PdfFieldType.Text && !string.IsNullOrEmpty(Value) ? Value : null;
        var page = WidgetPageNumbers.Count > 0 ? WidgetPageNumbers[0] : PageNumber;
        if (normal is not PdfStream appearance || page is not { } number || number < 1 || number > _document.PageCount)
            return null;
        try
        {
            return ShowsText(new Content.ContentStreamParser(appearance.DecodedData, _document.GetPage(number),
                Entry(appearance, "Resources") as PdfDictionary).Parse().Operators)
                ? shown
                : null;
        }
        catch (System.Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>The field's widget is not shown on screen: its Hidden or NoView flag is set (ISO 32000-2 §12.5.3).</summary>
    internal bool IsHidden
    {
        get
        {
            var flags = (PdfAnnotationFlags)(WidgetDictionaries.Count > 0 ? WidgetDictionaries[0] : RawDictionary).ResolveInt(_document, "F", 0);
            return (flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0;
        }
    }

    private PdfObject? Entry(PdfDictionary dictionary, string key) =>
        dictionary.GetOptional(key) is { } value ? _document.Resolve(value) : null;

    private static bool ShowsText(IEnumerable<Content.ContentOperator> operators) => operators.Any(op => op.Name switch
    {
        "Do" => true,
        "Tj" or "TJ" or "'" or "\"" => op.Operands.Any(o =>
            o is PdfString { Bytes.Length: > 0 } || (o is PdfArray items && items.OfType<PdfString>().Any(i => i.Bytes.Length > 0))),
        _ => false,
    });

    private (string? Text, bool IsRed) Formatted(string? value) =>
        FieldType == PdfFieldType.Text && !string.IsNullOrEmpty(value) && Scripts.Format?.Display(value) is { } shown
            ? (shown.Text, shown.IsRed)
            : (value, false);

    /// <summary>
    /// #2030: the entry of <see cref="Options"/> that shows <paramref name="value"/>. A choice whose
    /// <c>/Opt</c> holds [export, display] pairs (every field excise generates for an XFA choice list:
    /// "081" shown as "Albania") stores the export value in <c>/V</c>, which is not in
    /// <see cref="Options"/>. Returns <paramref name="value"/> itself when no pair exports it.
    /// </summary>
    internal string? OptionShowing(string? value)
    {
        if (value == null || Options == null || Options.Contains(value))
            return value;
        if (RawDictionary.ResolveArray(_document, "Opt") is not { } opt)
            return value;
        foreach (var item in opt)
        {
            if (_document.Resolve(item) is PdfArray { Count: >= 2 } pair
                && ResolveString(pair[0]) == value
                && ResolveString(pair[1]) is { } display)
            {
                return display;
            }
        }
        return value;
    }

    /// <summary>
    /// For a <see cref="PdfFieldType.Button"/> field, the selectable "on" export
    /// values — the appearance-state names from each widget's <c>/AP /N</c>
    /// dictionary other than <c>Off</c>, in widget order, de-duplicated. A radio
    /// group exposes one value per option (its widgets); a single checkbox
    /// typically exposes one. Empty for non-Button fields (and for buttons with
    /// no on-state appearances). Lets consumers map a radio group to a
    /// choice/dropdown rather than a generic boolean (#424).
    /// </summary>
    public IReadOnlyList<string> ButtonExportValues
    {
        get
        {
            if (FieldType != PdfFieldType.Button)
                return Array.Empty<string>();

            var values = new List<string>();
            foreach (var widget in WidgetDictionaries)
                foreach (var state in GetWidgetOnStates(widget))
                    if (!values.Contains(state.Text))
                        values.Add(state.Text);
            return values;
        }
    }

    /// <summary>
    /// The effective field flags (<c>/Ff</c>) after inheriting from ancestor
    /// fields. See PDF §12.7.4.2.
    /// </summary>
    public int Flags { get; }

    /// <summary>
    /// True when this button field represents a radio group rather than a
    /// single checkbox.
    /// </summary>
    public bool IsRadioButton => FieldType == PdfFieldType.Button && (Flags & 0x8000) != 0;

    /// <summary>True when this button field is a push button.</summary>
    public bool IsPushButton => FieldType == PdfFieldType.Button && (Flags & 0x10000) != 0;

    /// <summary>True when this choice field is a combo box.</summary>
    public bool IsComboBox => FieldType == PdfFieldType.Choice && (Flags & 0x20000) != 0;

    /// <summary>A combo box that also takes text not on its list: the Edit flag, bit 19 (#2639).</summary>
    internal bool TakesTypedChoice => IsComboBox && (Flags & 0x40000) != 0;

    /// <summary>The non-<c>Off</c> appearance states under a widget's <c>/AP /N</c>, by the names the file holds.</summary>
    private IEnumerable<PdfName> GetWidgetOnStates(PdfDictionary widget)
    {
        if (widget.ResolveDictionary(_document, "AP") is not { } ap)
            yield break;
        var nObj = ap.GetOptional("N");
        // One appearance stream has no states: its own keys (/BBox, /Length) are not on-values.
        if (nObj == null || _document.Resolve(nObj) is not PdfDictionary normal || normal is PdfStream)
            yield break;
        foreach (var key in normal.Keys)
            if (key.Value != "Off")
                yield return key;
    }

    /// <summary>
    /// The field's bounding rectangle on the page (from /Rect in the
    /// associated Widget annotation), or null if the field has no visual
    /// representation or the rectangle could not be parsed.
    /// </summary>
    public PdfRectangle? Rect { get; }

    /// <summary>
    /// The 1-based page number where the field's Widget annotation is located,
    /// or null if the field is not associated with any page or the page
    /// number could not be determined.
    /// </summary>
    public int? PageNumber { get; }

    /// <summary>
    /// Whether the field is read-only (flag Ff bit 0 set).
    /// Read-only fields cannot be modified by the user.
    /// </summary>
    public bool IsReadOnly { get; }

    /// <summary>
    /// Whether the field is required (flag Ff bit 1 set).
    /// Required fields must have a value when the form is submitted.
    /// </summary>
    public bool IsRequired { get; }

    /// <summary>
    /// For text fields, whether the field allows multiple lines of text:
    /// flag Ff bit 12, OR'd with the static-XFA template's own multi-line
    /// signal when the document carries one (#1898). A static-XFA form's
    /// AcroForm shadow fields are generated by whatever authored the
    /// template, and that bit is not guaranteed to agree with the template
    /// it came from. Only applies to /FT /Tx fields.
    /// </summary>
    public bool IsMultiline { get; }

    /// <summary>
    /// The font size in the nearest default appearance string (<c>/DA</c>),
    /// inherited through ancestor fields and then the AcroForm dictionary
    /// (ISO 32000-2 §12.7.4.3). Null when that appearance requests automatic
    /// sizing, is absent, or cannot be parsed; callers retain their own fallback.
    /// </summary>
    public double? DefaultAppearanceFontSize => ParseDefaultAppearanceFontSize(NearestDefaultAppearance());

    /// <summary>
    /// The text colour of the nearest <c>/DA</c> (same inheritance as <see cref="DefaultAppearanceFontSize"/>)
    /// as red, green and blue in 0..1: its last <c>g</c>, <c>rg</c> or <c>k</c>, black when it sets none or
    /// there is no <c>/DA</c> (#2274: the colour a form input draws typed text in).
    /// </summary>
    internal (double R, double G, double B) DefaultAppearanceTextColor
    {
        get
        {
            var da = NearestDefaultAppearance();
            if (da == null)
                return (0, 0, 0);
            // A DA with no colour operator leaves colorOps at "0 g": black, the initial fill colour of the graphics state.
            _ = FieldAppearanceRegenerator.TryParseDefaultAppearance(da, out _, out _, out var colorOps);
            return TextColor(colorOps);
        }
    }

    /// <summary>The colour a <c>g</c>, <c>rg</c> or <c>k</c> with its operands sets, as red, green and blue in 0..1.</summary>
    internal static (double R, double G, double B) TextColor(string colorOps)
    {
        var tokens = colorOps.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var v = tokens[..^1].Select(t => Math.Clamp(double.Parse(t, System.Globalization.CultureInfo.InvariantCulture), 0, 1)).ToArray();
        return tokens[^1] switch
        {
            "rg" => (v[0], v[1], v[2]),
            // The device conversion of ISO 32000-2 §10.4.2; a text colour, not a rendering.
            "k" => (1 - Math.Min(1, v[0] + v[3]), 1 - Math.Min(1, v[1] + v[3]), 1 - Math.Min(1, v[2] + v[3])),
            _ => (v[0], v[0], v[0]),
        };
    }

    /// <summary>
    /// The nearest default appearance string (<c>/DA</c>), inherited through ancestor fields and then
    /// the AcroForm dictionary (ISO 32000-2 §12.7.4.3); null when none applies.
    /// </summary>
    private string? NearestDefaultAppearance()
    {
        // Read each time (#1922): the dictionaries can change.
        if (FieldTree.Inherited(_document.Resolve, RawDictionary, "DA") is { } own)
            return (own as PdfString)?.Value;
        var acroForm = _document.Catalog.GetOptional("AcroForm");
        var root = acroForm == null ? null : _document.Resolve(acroForm) as PdfDictionary;
        return root?.GetOptional("DA") is { } rootAppearance
            ? (_document.Resolve(rootAppearance) as PdfString)?.Value : null;
    }

    /// <summary>
    /// Parse "(/Helv 10 Tf 0 g)" for the "&lt;n&gt; Tf" font-size token. Null
    /// when <paramref name="da"/> is null or carries no usable token.
    /// </summary>
    internal static double? ParseDefaultAppearanceFontSize(string? da)
    {
        if (da == null) return null;

        var tokens = da.Split(DaSeparators, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < tokens.Length; i++)
        {
            if (tokens[i] == "Tf" &&
                double.TryParse(tokens[i - 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var size) &&
                size > 0)
            {
                return size;
            }
        }
        return null;
    }

    /// <summary>
    /// The raw field dictionary (/FT, /T, /V, /DV, /Ff, etc.).
    /// Allows access to additional entries not exposed by properties.
    /// </summary>
    public PdfDictionary RawDictionary { get; }

    /// <summary>
    /// The Widget annotation dictionaries associated with this field. May be empty.
    /// The /Subtype /Widget dictionaries among <see cref="FieldTree.Boxes"/>: the field's
    /// own, its /Kids without a name, or both.
    /// </summary>
    internal IReadOnlyList<PdfDictionary> WidgetDictionaries { get; }

    /// <summary>
    /// #2040: the page each of <see cref="WidgetDictionaries"/> is on, index for
    /// index: the page whose <c>/Annots</c> lists it (where a reader draws it,
    /// ISO 32000-2 12.5.2), else the page its <c>/P</c> names, else null.
    /// <see cref="PageNumber"/> is the first widget's page only; a field
    /// repeated on several pages has a widget, and text, on each.
    /// </summary>
    internal IReadOnlyList<int?> WidgetPageNumbers { get; }

    /// <summary>
    /// Widget annotations associated with this field, including per-widget
    /// rectangles and export values when available.
    /// </summary>
    public IReadOnlyList<PdfFieldWidget> Widgets { get; }

    internal PdfField(
        PdfDocument document,
        string fullName,
        string partialName,
        PdfFieldType fieldType,
        IReadOnlyList<string>? options,
        PdfRectangle? rect,
        int? pageNumber,
        bool isReadOnly,
        bool isRequired,
        bool isMultiline,
        PdfDictionary rawDictionary,
        IReadOnlyList<PdfDictionary> widgetDictionaries,
        int flags,
        IReadOnlyList<PdfFieldWidget> widgets,
        IReadOnlyList<int?>? widgetPageNumbers = null)
    {
        _document = document;
        FullName = fullName;
        PartialName = partialName;
        FieldType = fieldType;
        Flags = flags;
        Options = options;
        Rect = rect;
        PageNumber = pageNumber;
        IsReadOnly = isReadOnly;
        IsRequired = isRequired;
        IsMultiline = isMultiline;
        RawDictionary = rawDictionary;
        WidgetDictionaries = widgetDictionaries;
        Widgets = widgets;
        WidgetPageNumbers = widgetPageNumbers is { } pages && pages.Count == widgetDictionaries.Count
            ? pages
            : widgetDictionaries.Select(_ => pageNumber).ToList();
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
    /// <see cref="PdfDocument.FlattenAcroForm"/> after setting all values.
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
    /// The value is stored as given, and no other field is calculated; <see cref="Fill"/> is what a person
    /// filling the form does.
    /// </summary>
    public void SetValue(string? value)
    {
        CalculationProblems = [];
        // #2029: a field excise generated for a dynamic XFA form is filled through the form's data
        // (datasets written, form laid out again); its /V is regenerated, never set alone.
        if (Excise.Core.Xfa.XfaDynamicFill.TrySetValue(_document, this, value))
            return;

        RefuseIfReadOnly();
        StoreValue(value);
    }

    /// <summary>
    /// Fill the field as a person does (#2369): <paramref name="typed"/> is checked against the field's standard
    /// Acrobat format and range and stored plain ("$1,234.50" as 1234.50), the page shows it formatted, and the
    /// form's calculated fields are calculated again. <see cref="LinkedChanges"/> then lists every other field
    /// that changed, and <see cref="CalculationProblems"/> any total that could not be updated. Scripts that are
    /// not a call to a standard function are never run.
    /// </summary>
    /// <exception cref="ArgumentException">The text does not fit the field; nothing changed. Also as <see cref="SetValue"/>.</exception>
    /// <exception cref="InvalidOperationException">As <see cref="SetValue"/>.</exception>
    public void Fill(string? typed)
    {
        SetValue(FieldType == PdfFieldType.Text && !IsReadOnly ? Scripts.Accept(typed) : typed);
        var problems = new List<string>();
        // A calculated field typed into is calculated over; it is this edit, not a change beside it.
        var calculated = Excise.Core.Forms.FormCalculation.Recalculate(_document, problems)
            .Where(c => !ReferenceEquals(c.Field.RawDictionary, RawDictionary)).ToList();
        CalculationProblems = problems;
        if (calculated.Count > 0)
            LinkedChanges = [.. LinkedChanges, .. calculated];
    }

    /// <summary>Why a calculated field was not updated by the last <see cref="Fill"/>, one sentence each; empty when all were.</summary>
    public IReadOnlyList<string> CalculationProblems { get; private set; } = [];

    /// <summary>Set the value of a calculated field, which its form usually marks read-only (#2369).</summary>
    internal void SetCalculatedValue(string value) => StoreValue(value);

    /// <summary>
    /// Undo and redo: put back a value the field held, calculated (and so usually read-only) or not. Nothing is
    /// calculated again.
    /// </summary>
    internal void RestoreValue(string? value) => StoreValue(value, isHeld: true);

    /// <summary>
    /// Undo of an edit: <see cref="SetValue"/> with a value the field held before, which a dynamic XFA form
    /// takes as it is and never reads as typed text (#2636).
    /// </summary>
    internal void SetHeldValue(string? value)
    {
        CalculationProblems = [];
        if (Excise.Core.Xfa.XfaDynamicFill.TrySetValue(_document, this, value, held: true))
            return;
        if (FieldType != PdfFieldType.Choice)
        {
            SetValue(value);
            return;
        }
        RefuseIfReadOnly();
        StoreValue(value, isHeld: true);
    }

    private void RefuseIfReadOnly()
    {
        if (IsReadOnly)
            throw new InvalidOperationException(
                $"Field '{FullName}' is read-only (Ff bit 0 set) and cannot be modified.");
    }

    /// <summary>
    /// What <c>/V</c> holds for the option a person chose (ISO 32000-2 Table 234): the export value of an
    /// [export, display] pair, given its display text or the export value itself. Display text comes first,
    /// because it is what <see cref="Options"/> offers. Null when no option has either.
    /// </summary>
    private string? StoredOption(string chosen)
    {
        var options = RawDictionary.ResolveArray(_document, "Opt")?.Select(_document.Resolve).ToList() ?? [];
        foreach (var option in options)
        {
            if (option is not PdfArray { Count: >= 2 } pair)
            {
                if (ResolveString(option) == chosen)
                    return chosen;
            }
            else if (ResolveString(pair[1]) == chosen)
            {
                return ResolveString(pair[0]) ?? chosen;
            }
        }
        return options.Any(o => o is PdfArray { Count: >= 2 } pair && ResolveString(pair[0]) == chosen)
            || Options?.Contains(chosen) == true ? chosen : null;
    }

    /// <param name="isHeld">The value is one the field held, and goes back as it was.</param>
    private void StoreValue(string? value, bool isHeld = false)
    {
        if (FieldType == PdfFieldType.Signature)
            throw new InvalidOperationException(
                $"Field '{FullName}' is a Signature field. Use the signing API to populate signatures.");

        // #2013: a static XFA form keeps a second copy of each value in its
        // datasets packet. Refuse a value XML cannot carry before /V changes.
        Excise.Core.Xfa.XfaStaticDataSync.EnsureValueWritable(_document, value, FullName);

        if (value == null)
        {
            RawDictionary.Remove("V");
            // For buttons, also reset /AS on widgets to /Off.
            if (FieldType == PdfFieldType.Button)
                SetButtonAppearanceState("Off");
            else if (FieldType == PdfFieldType.Choice)
                RawDictionary.Remove("I");
            RefreshAppearances(null);
            LinkedChanges = Excise.Core.Xfa.XfaStaticDataSync.Apply(_document, this, null);
            return;
        }

        // #1671: an authored text widget redraws its appearance through its font,
        // and a character that font cannot represent would be written as '?'.
        // Refuse here, before /V changes, so a refusal leaves the field as it was.
        if (FieldType != PdfFieldType.Button)
        {
            IReadOnlyList<PdfDictionary> targets = WidgetDictionaries.Count > 0
                ? WidgetDictionaries
                : new[] { RawDictionary };
            var shown = Formatted(value).Text;
            foreach (var widget in targets)
                AcroFormAuthoring.EnsureValueDrawable(_document, widget, shown, FullName);
        }

        switch (FieldType)
        {
            case PdfFieldType.Button:
                // Checkbox / radio: /V is a name, and each widget's /AS reflects state.
                value = ButtonStateFor(value);
                RawDictionary.Set("V", StateNamed(value));
                SetButtonAppearanceState(value);
                break;

            case PdfFieldType.Choice:
                if (!isHeld && Options is { Count: > 0 })
                {
                    value = StoredOption(value) ?? (TakesTypedChoice ? value : throw new ArgumentException(
                        $"Value '{value}' is not one of the choice field options for '{FullName}'. " +
                        $"Allowed: {string.Join(", ", Options)}",
                        nameof(value)));
                }
                RawDictionary.Set("V", new PdfString(value));
                // The rows chosen before; readers that go by them would still mark those.
                RawDictionary.Remove("I");
                break;

            case PdfFieldType.Text:
            default:
                RawDictionary.Set("V", new PdfString(value));
                break;
        }

        RefreshAppearances(value);

        // ISO 32000-2 Annex K.2: the XFA field values shall be consistent with
        // the AcroForm /V. Writes the same value into the datasets of a static
        // XFA form; a no-op for any other document (#2013).
        LinkedChanges = Excise.Core.Xfa.XfaStaticDataSync.Apply(_document, this, value);
    }

    /// <summary>
    /// The other fields the last <see cref="SetValue"/> on this object changed, each with the value
    /// it held before; empty when it changed only this field. A static XFA form can bind several
    /// check boxes to one value (the W-9's tax-classification boxes, #2285): checking one unchecks
    /// the others, and an undo of the edit has to put them back too.
    /// </summary>
    public IReadOnlyList<PdfFieldLinkedChange> LinkedChanges { get; private set; } = Array.Empty<PdfFieldLinkedChange>();

    private static readonly char[] DaSeparators = { ' ', '\t', '\n', '\r' };

    /// <summary>
    /// #2285: set a check box to <paramref name="state"/> (an on-state or <c>Off</c>) because another
    /// box bound to the same XFA value changed: <c>/V</c> and each widget's <c>/AS</c>, and nothing
    /// written back to the datasets, which already hold the value. Returns whether it changed.
    /// </summary>
    internal bool SetLinkedButtonState(string state)
    {
        if (FieldType != PdfFieldType.Button || string.Equals(Value ?? "Off", state, StringComparison.Ordinal))
            return false;
        RawDictionary.Set("V", StateNamed(state));
        SetButtonAppearanceState(state);
        ForgetPageText();
        return true;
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
    private void RefreshAppearances(string? value)
    {
        // #2017: a rich-text value (/RV, §12.7.4.3) is the OLD value in markup;
        // a plain /V replaces it, so it must not survive the change.
        if (FieldType == PdfFieldType.Text && RawDictionary.ContainsKey("RV"))
            RawDictionary.Remove("RV");

        IReadOnlyList<PdfDictionary> widgets = WidgetDictionaries.Count > 0
            ? WidgetDictionaries
            : new[] { RawDictionary };

        // #2369: the page shows the value through the field's format; /V stays plain.
        var (shown, isRed) = Formatted(value);
        var allRedrawn = true;
        foreach (var widget in widgets)
        {
            if (AcroFormAuthoring.TryRegenerateAppearance(_document, widget, FieldType == PdfFieldType.Button ? value : shown))
                continue;

            if (FieldType != PdfFieldType.Button)
            {
                // #2017: the existing appearance draws the OLD value. Detach it
                // first, unconditionally, so it is neither drawn by a reader that
                // ignores NeedAppearances nor saved: replacing the widget's own
                // /AP entry never edits an /AP or stream another widget shares,
                // and the writer saves only what is still reachable. Then redraw
                // from /DA and /DR where that can be done faithfully; otherwise
                // the widget is left with no /AP and the reader regenerates it.
                var previousResources = PreviousAppearanceResources(widget);
                widget.Remove("AP");
                if (FieldAppearanceRegenerator.TryRegenerate(_document, this, widget, shown, previousResources, isRed ? "1 0 0 rg" : null))
                    continue;
            }

            // Buttons keep their /AP: /AS selects among fixed on/off states that
            // carry no value text.
            allRedrawn = false;
        }

        if (!allRedrawn)
            _document.SetAcroFormNeedAppearances();
        ForgetPageText();
    }

    /// <summary>
    /// Have every page that shows the field read its text again: a page's text includes the values its fields
    /// show, and searching and redacting the same open document must see the new one.
    /// </summary>
    private void ForgetPageText()
    {
        IReadOnlyList<PdfDictionary> widgets = WidgetDictionaries.Count > 0 ? WidgetDictionaries : [RawDictionary];
        for (var i = 0; i < widgets.Count; i++)
        {
            var number = (i < WidgetPageNumbers.Count ? WidgetPageNumbers[i] : null) ?? PageNumber;
            if (number is { } known && known >= 1 && known <= _document.PageCount && Lists(_document.GetPage(known), widgets[i]))
            {
                _document.GetPage(known).InvalidateTextExtractionCache();
                continue;
            }
            // The pages were moved since this field was read, or the file does not say which page it is.
            for (var page = 1; page <= _document.PageCount; page++)
            {
                if (Lists(_document.GetPage(page), widgets[i]))
                    _document.GetPage(page).InvalidateTextExtractionCache();
            }
        }
    }

    private bool Lists(PdfPage page, PdfDictionary widget) =>
        page.Dictionary.ResolveArray(_document, "Annots") is { } annotations &&
        annotations.Any(entry => ReferenceEquals(_document.Resolve(entry), widget));

    /// <summary>The <c>/Resources</c> of the widget's current <c>/AP /N</c> stream, read before it is detached.</summary>
    private PdfDictionary? PreviousAppearanceResources(PdfDictionary widget)
    {
        if (widget.ResolveDictionary(_document, "AP") is not { } ap) return null;
        if (ap.ResolveStream(_document, "N") is not { } normal) return null;
        return normal.ResolveDictionary(_document, "Resources");
    }

    /// <summary>
    /// Update the /AS (appearance state) entry on each widget dictionary so
    /// readers without /NeedAppearances support still display the correct
    /// state.
    /// </summary>
    private void SetButtonAppearanceState(string state)
    {
        // §12.7.5.2.3: /AS names a key of the widget's /AP /N. A radio kid that
        // has no appearance for the chosen state is off; a widget with no
        // appearance states at all takes the name as given.
        foreach (var widget in WidgetDictionaries)
        {
            var onStates = GetWidgetOnStates(widget).ToList();
            widget.Set("AS", state == "Off" ? new PdfName("Off")
                : onStates.Count == 0 ? StateNamed(state)
                : onStates.Find(s => s.Text == state) ?? new PdfName("Off"));
        }
    }

    /// <summary>The name the file gives an appearance state, or the UTF-8 one for a state it does not hold.</summary>
    private PdfName StateNamed(string state)
        => WidgetDictionaries.SelectMany(GetWidgetOnStates).FirstOrDefault(s => s.Text == state) ?? PdfName.FromText(state);

    /// <summary>
    /// The appearance state a checkbox or radio value selects (#2051): <c>Off</c>
    /// or an on-state, also when written with the leading slash the field listing
    /// prints. Any other name would be stored as /V while every widget draws
    /// unchecked, so it is refused, as a choice field refuses a value that is not
    /// an option. The on-states are <see cref="ButtonExportValues"/>. A button
    /// with no appearance states has any non-Off name its producer already
    /// stored in /V or /DV and, for a checkbox, the name the spec recommends for
    /// the on state, <c>Yes</c> (ISO 32000-2 §12.7.5.2.3). A radio group with
    /// neither has no knowable states and takes the name as given.
    /// </summary>
    private string ButtonStateFor(string value)
    {
        // The name as the file spells it is taken too: it is what earlier versions returned (#2632).
        value = new PdfName(value).Text;
        var states = ButtonExportValues.ToList();
        if (states.Count == 0)
        {
            if (!IsRadioButton) states.Add("Yes");
            foreach (var stored in new[] { Value, DefaultValue })
                if (!string.IsNullOrEmpty(stored) && stored != "Off" && !states.Contains(stored))
                    states.Add(stored);
            if (states.Count == 0) return value;
        }
        if (value == "Off" || states.Contains(value))
            return value;
        if (value.Length > 1 && value[0] == '/' && (value[1..] == "Off" || states.Contains(value[1..])))
            return value[1..];
        throw new ArgumentException(
            $"Value '{value}' is not an appearance state of the {(IsRadioButton ? "radio button" : "checkbox")} '{FullName}'. " +
            $"Allowed: Off, {string.Join(", ", states)}",
            nameof(value));
    }

    private string? ResolveString(PdfObject? obj)
    {
        if (obj == null) return null;
        obj = _document.Resolve(obj);
        if (obj is PdfString s) return s.Value;
        if (obj is PdfName n) return n.Text;
        return null;
    }

    public override string ToString()
    {
        var parts = new List<string> { $"{FieldType} '{FullName}'" };

        if (Value != null)
            parts.Add($"= \"{Value}\"");

        if (PageNumber.HasValue)
            parts.Add($"on page {PageNumber}");

        if (IsReadOnly)
            parts.Add("(read-only)");

        return string.Join(" ", parts);
    }
}
