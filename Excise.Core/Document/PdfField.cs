using Excise.Objects;
using Excise.Objects.Primitives;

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
    /// any mutation made via <c>SetValue</c>.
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
    internal Excise.Core.Document.XfaFieldEditInfo? XfaEditInfo => XfaSupport.Current.Describe(_document, this);

    /// <summary>
    /// Who locked this read-only field by signing (#2616), as a sentence; null for any other field. The
    /// signatures are read once for the document: signing makes a new file, which is opened again.
    /// </summary>
    internal string? SigningLock => IsReadOnly
        ? SigningRulesOf.GetValue(_document, Excise.Core.Document.Signing.SigningRules.For).RefusalToFill(FullName)
        : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfDocument, Excise.Core.Document.Signing.SigningRules> SigningRulesOf = new();

    /// <summary>
    /// #2033: for a text field excise generated for a dynamic XFA form, the text its page draws (the
    /// value through the form's format picture, XFA 3.3 p164); null for any other field. <see cref="Value"/>
    /// stays the canonical value. Read each time: a fill replaces the generated fields.
    /// </summary>
    internal string? XfaDisplayText => XfaSupport.Current.DisplayText(_document, this);

    /// <summary>The field's widget is not shown on screen: its Hidden or NoView flag is set (ISO 32000-2 §12.5.3).</summary>
    internal bool IsHidden
    {
        get
        {
            var flags = (PdfAnnotationFlags)(WidgetDictionaries.Count > 0 ? WidgetDictionaries[0] : RawDictionary).ResolveInt(_document, "F", 0);
            return (flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0;
        }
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
    internal IEnumerable<PdfName> GetWidgetOnStates(PdfDictionary widget)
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
            _ = DefaultAppearanceText.TryParse(da, out _, out _, out var colorOps);
            return DefaultAppearanceText.TextColor(colorOps);
        }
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

    /// <summary>Why a calculated field was not updated by the last <c>Fill</c>, one sentence each; empty when all were.</summary>
    public IReadOnlyList<string> CalculationProblems { get; internal set; } = [];

    /// <summary>
    /// The other fields the last <c>SetValue</c> on this object changed, each with the value
    /// it held before; empty when it changed only this field. A static XFA form can bind several
    /// check boxes to one value (the W-9's tax-classification boxes, #2285): checking one unchecks
    /// the others, and an undo of the edit has to put them back too.
    /// </summary>
    public IReadOnlyList<PdfFieldLinkedChange> LinkedChanges { get; internal set; } = Array.Empty<PdfFieldLinkedChange>();

    private static readonly char[] DaSeparators = { ' ', '\t', '\n', '\r' };

    internal string? ResolveString(PdfObject? obj)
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
