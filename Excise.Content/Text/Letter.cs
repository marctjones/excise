using Excise.Objects.Primitives;

namespace Excise.Content.Text;

/// <summary>
/// Represents a single letter (glyph) extracted from a PDF page.
/// Contains the character value, position, font information, and bounding box.
/// </summary>
public class Letter
{
    /// <summary>
    /// The Unicode character(s) represented by this glyph.
    /// May be more than one character for ligatures.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// The bounding box of the glyph in PDF coordinates (origin at bottom-left).
    /// </summary>
    public PdfRectangle GlyphRectangle { get; }

    /// <summary>
    /// The font size in points.
    /// </summary>
    public double FontSize { get; }

    /// <summary>
    /// The name of the font used to render this glyph.
    /// </summary>
    public string FontName { get; }

    /// <summary>
    /// The X coordinate of the glyph start position.
    /// </summary>
    public double StartX { get; }

    /// <summary>
    /// The Y coordinate of the glyph baseline.
    /// </summary>
    public double StartY { get; }

    /// <summary>
    /// The width of the glyph in text space units.
    /// </summary>
    public double Width { get; }

    /// <summary>
    /// The character code in the font's encoding (before Unicode mapping).
    /// </summary>
    public int CharacterCode { get; }

    /// <summary>
    /// Number of bytes the source code occupies in the content stream: 1 for
    /// simple fonts and for Type0/CID fonts with a 1-byte codespace (#659),
    /// 2 for Type0/CID fonts using Identity-H/V (the common CJK case) or any
    /// other 2-byte codespace.
    /// </summary>
    public int CodeByteLength { get; }

    /// <summary>
    /// Whether this letter came from a Type0/composite (CID-keyed) font, of
    /// ANY byte-code stride. Used by redaction to re-encode kept glyphs with
    /// their original CID bytes instead of Unicode, which a CID font cannot
    /// render (issue #353). Deliberately independent of
    /// <see cref="CodeByteLength"/>: before #659, "is this a CID font" and
    /// "is the code 2 bytes" were the same test, because every real-world
    /// Type0 font used Identity-H/V's 2-byte codespace. #659 broke that
    /// correlation — a Type0 font can legally use a 1-byte codespace — so a
    /// 1-byte CID-keyed glyph still needs its original byte preserved on
    /// reconstruction, exactly like a 2-byte one.
    /// </summary>
    public bool IsCidFont { get; set; }

    /// <summary>
    /// Whether the font was in vertical writing mode (§9.7.4.3, WMode 1) when
    /// this glyph was shown: the glyph advances DOWN a column rather than along
    /// a horizontal line. Geometry alone cannot tell a vertical column from a
    /// stack of one-glyph horizontal lines; the font can (#1902).
    /// </summary>
    public bool IsVerticalWriting { get; internal set; }

    /// <summary>
    /// The marked-content ID (/MCID) of the innermost marked-content sequence
    /// this glyph was drawn inside, or null if it was not inside any MCID-tagged
    /// span. Set during extraction from the enclosing <c>BDC ... EMC</c> nesting
    /// (§14.6). Lets a tagged-PDF structure element resolve its real body glyphs
    /// in reading order by matching its /MCID references against the page's
    /// letters (#776 — the accessibility MCID→letter bridge). Additive: it does
    /// not affect <see cref="Value"/>, letter order, or which letters are
    /// emitted, so it is invisible to text extraction output.
    /// </summary>
    public int? MarkedContentId
    {
        get => _hasMarkedContentId ? _markedContentId : null;
        set
        {
            _hasMarkedContentId = value.HasValue;
            _markedContentId = value.GetValueOrDefault();
        }
    }

    // #1485: MarkedContentId's backing store. An auto-property's Nullable<int>
    // is a struct field, which the runtime lays out 8-aligned after the
    // primitives; an int and a bool pack into the tail beside the other ints
    // and flags instead, taking every Letter from 136 to 128 bytes (595,373
    // letters on irs-1040-instructions.pdf). Every int value, including
    // negatives, round-trips unchanged: no sentinel.
    private int _markedContentId;
    private bool _hasMarkedContentId;

    /// <summary>
    /// Whether this letter was rendered inside an Optional Content Group (OCG)
    /// that is OFF by default (hidden). This is a security concern: while invisible
    /// in the default viewer, the text is fully extractable via the structure tree
    /// or by toggling the OCG on in other tools. When true, redaction operations
    /// should include this letter to prevent recovery of "hidden" content.
    /// Defaults to false (not in a hidden OCG).
    /// </summary>
    public bool IsInHiddenOptionalContent { get; set; }

    /// <summary>#1091/#1092 — byte offset of this glyph's CODE within its string
    /// operand, for operand-level rewrite (the TJ-split). NOT the character
    /// index: for multi-byte/CID codes the two differ. -1 when unknown (a
    /// synthetic AcroForm/annotation letter that no content-stream operand backs).</summary>
    public int OperandByteOffset { get; set; } = -1;

    /// <summary>#1091/#1092 — which TJ array element the glyph's string was, or -1
    /// for a plain Tj / a synthetic letter.</summary>
    public int TjElementIndex { get; set; } = -1;

    /// <summary>#1091 — the glyph's raw horizontal advance in thousandths of text
    /// space (§9.4.4 w0), the unit a TJ number is expressed in, so removing a run
    /// can compensate its total advance with one adjustment (#1045).</summary>
    public double DisplacementThousandths { get; set; }

    /// <summary>
    /// §9.3.6 text rendering mode in force when this glyph was shown. 0 (fill)
    /// is the default and by far the commonest; <b>3 is INVISIBLE</b> and 7 is
    /// clip-only — neither paints anything.
    ///
    /// <para>#1607: a glyph with mode 3 is fully extractable text that never
    /// appears on the page. That is how every OCR layer in every
    /// searchable-image PDF is written, and it is also how text can be hidden
    /// without anything being drawn over it — a mechanism none of the
    /// contrast/occlusion pairings model. Settable like
    /// <see cref="MarkedContentId"/> because the walker assigns it after
    /// construction.</para>
    /// </summary>
    public int TextRenderMode { get; internal set; }

    /// <summary>
    /// #2008: the user-space direction this glyph advances along, in radians
    /// counterclockwise from +x, as the content-stream walker computed it from
    /// Tm × CTM and the signs of Th and Tfs. 0 for upright text and for synthetic
    /// letters (form values, annotation text). A line turned by its matrix
    /// runs along this direction, so line grouping reads it in that frame.
    /// </summary>
    internal double BaselineAngle { get; set; }

    /// <summary>#2242: the character spacing (<c>Tc</c>) the pen moved after
    /// this glyph, in user space along its advance. It is tracking the producer
    /// declared, not blank between words, so the copy word-gap rule leaves it
    /// out of the gap it measures.</summary>
    internal double CharSpacingAfter { get; set; }

    /// <summary>
    /// #2041: the widget annotation whose normal appearance drew this glyph, for a letter read
    /// from a shown widget's <c>/AP /N</c>; null for every other letter (page content, and the
    /// synthetic letters laid out from a field's <c>/V</c>). Redaction routes a match to the
    /// field by this identity, not by where the glyph lands: a scrolled multiline field draws
    /// lines outside its <c>/Rect</c> that the <c>/BBox</c> clips, still in the file.
    /// </summary>
    internal PdfDictionary? SourceWidget
    {
        get => _source as PdfDictionary ?? (_source as Excise.Content.Text.ActualTextSpan)?.Widget;
        set => _source = value;
    }

    /// <summary>
    /// #2607: the outermost marked-content span with an <c>/ActualText</c> this glyph was drawn
    /// in, or null. <see cref="Value"/> stays what the glyph itself says;
    /// <see cref="Excise.Content.Text.ActualTextReading"/> reads the span's text instead. Set after
    /// <see cref="SourceWidget"/>, which the span then carries.
    /// </summary>
    internal Excise.Content.Text.ActualTextSpan? ActualText
    {
        get => _source as Excise.Content.Text.ActualTextSpan;
        set => _source = value ?? (object?)SourceWidget;
    }

    // One field for both, a widget or a span that knows its widget: a letter's size is
    // counted in hundreds of thousands (#1485), and nearly every letter has neither.
    private object? _source;

    /// <summary>True when this glyph paints nothing (§9.3.6 modes 3 and 7).</summary>
    public bool IsInvisible => TextRenderMode == 3 || TextRenderMode == 7;

    public Letter(
        string value,
        PdfRectangle glyphRectangle,
        double fontSize,
        string fontName,
        double startX,
        double startY,
        double width,
        int characterCode,
        int codeByteLength = 1)
    {
        Value = value;
        GlyphRectangle = glyphRectangle;
        FontSize = fontSize;
        FontName = fontName;
        StartX = startX;
        StartY = startY;
        Width = width;
        CharacterCode = characterCode;
        CodeByteLength = codeByteLength < 1 ? 1 : codeByteLength;
    }

    public override string ToString() => $"'{Value}' at ({GlyphRectangle.Left:F1}, {GlyphRectangle.Bottom:F1})";
}
