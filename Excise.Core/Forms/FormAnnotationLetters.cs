using System.Linq;
using System.Text;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Core.Forms;

/// <summary>
/// Letters that are not in the page content stream: AcroForm field values,
/// widget appearances, and markup annotations. Extraction of the page walk
/// stays on <see cref="TextExtractor"/>; this owner adds the letters a reader
/// can find on those fields and notes.
/// </summary>
internal sealed class FormAnnotationLetters(TextExtractor extractor, PdfPage page) : IFormAnnotationLetters
{
    private readonly TextExtractor _e = extractor;
    private readonly PdfPage _page = page;

    // The walk for widget appearances: one per extraction, so its font caches
    // serve every widget, and never the page's own walker, whose graphics and
    // text state are whatever the page content left (an appearance starts from
    // the defaults, §12.5.5 and §8.4.1). RunNested restores this walker's
    // default state after each appearance.
    private ContentStreamWalker? _appearanceWalker;

    // While an appearance is walked: the "AcroForm:" font name its letters
    // carry (see AddLetter). Null on every other walk.
    public string? AppearanceFontName { get; private set; }

    // While an appearance is walked: the widget whose appearance it is (see
    // AddLetter, #2041). Null on every other walk.
    public PdfDictionary? AppearanceWidget { get; private set; }

    /// <summary>
    /// Walk the page's AcroForm fields and emit their text: what each widget's
    /// appearance DRAWS, and, where that does not already read as the field's
    /// value carriers, synthetic letters for those carriers.
    ///
    /// <para><b>The appearance (#2039).</b> A widget's <c>/AP /N</c> is the ink
    /// every reader paints (ISO 32000-2 12.5.5) when <c>/NeedAppearances</c> is
    /// not asking it to redraw. Its glyphs are walked through the one
    /// content-stream walk, from the default graphics and text state, with the
    /// form-to-page transform of Algorithm 8.1 (<see cref="AppearanceMapping"/>),
    /// so each letter sits where its glyph is drawn. The text can differ from
    /// <c>/V</c>: a choice field's <c>/V</c> is its SAVE value (§12.7.4.4; XFA
    /// 3.3 p758-760) while the widget shows the display text ("CAN" against
    /// "Canada"), and a producer may format a value it draws. Reading only
    /// <c>/V</c> left the shown text unfindable, so a redaction of it removed
    /// nothing and reported success. The letters carry the "AcroForm:" font
    /// prefix so a match routes to <see cref="Redaction.InteractiveRedactionScrubber"/>,
    /// which rewrites the appearance and the value carriers; no page operand
    /// backs them (<see cref="Letter.OperandByteOffset"/> -1).</para>
    ///
    /// <para><b>The carriers.</b> <c>/V</c> (or <c>/DV</c>), and a list box's
    /// option list (#661), are text the file holds and a reader honouring
    /// <c>/NeedAppearances</c> draws. Each is emitted as before, as synthetic
    /// letters placed by estimate inside <c>/Rect</c>, UNLESS a search of the
    /// appearance letters already finds it (a value drawn as written is read
    /// once, not twice) or, for a choice field, the appearance draws the
    /// display text of the option whose save value it is. Anything else (no
    /// appearance, an appearance that draws no text or a stale value, a font
    /// with no usable Unicode mapping, a comb whose cells read apart) keeps the
    /// synthetic letters, so nothing findable before is unfindable now.</para>
    /// </summary>
    public void EmitFormFieldLetters()
    {
        IReadOnlyList<PdfField> fields;
        // #2040: every field with a widget on this page, not only those whose
        // first widget is here.
        try { fields = _page.GetFormFieldsWithWidgetsOnPage(); }
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex)) { return; }

        var pageWidgets = PageWidgetSet();
        foreach (var field in fields)
        {
            // The rect of the field's widget on THIS page: Field.Rect is the
            // first widget's, on whichever page that is (#2040).
            if (FieldRectOnThisPage(field) is not { } rect) continue;
            var fontName = $"AcroForm:{field.FieldType}";

            var drawn = ReadFieldAppearanceLetters(field, pageWidgets, fontName, out var hidden);
            _e._letters.AddRange(drawn);
            if (_e.OnlyAsDrawn && (drawn.Count > 0 || hidden.Count > 0)) continue;

            // Signature (#669: a "Digitally signed by…" block) and Button
            // (#1760: a pushbutton's caption; a checkbox's /V is a state name)
            // have no text carrier: what the appearance draws is all there is.
            // A hidden widget's appearance text is read as before #2039: its
            // text, laid out by estimate in /Rect.
            if (field.FieldType is PdfFieldType.Signature or PdfFieldType.Button)
            {
                foreach (var widget in hidden)
                {
                    var text = ExtractWidgetAppearanceText(widget);
                    if (!string.IsNullOrEmpty(text))
                        EmitMultiLineLettersInRect(text, rect, fontName);
                }
                if (field.IsPushButton)
                    EmitCaptions(field, pageWidgets, fontName);
                continue;
            }

            // List box (Choice, non-combo): the widget renders its option list,
            // not only the selection (#661). Options the appearance does not
            // draw (scrolled out of view, or no appearance) are still in the
            // file. A combo box shows only its value: the /V path below.
            if (field.FieldType == PdfFieldType.Choice && !field.IsComboBox &&
                field.Options is { Count: > 0 } options)
            {
                var missing = options.Where(o => !AppearanceReads(drawn, o)).ToList();
                if (missing.Count > 0)
                    EmitMultiLineLettersInRect(string.Join("\n", missing), rect, fontName);
                continue;
            }

            var value = field.Value ?? field.DefaultValue;
            if (string.IsNullOrEmpty(value)) continue;
            if (AppearanceReads(drawn, value) || AppearanceReadsChoiceDisplay(field, drawn, value)) continue;

            // Plain multiline text fields (/Ff bit 12) can hold far more than
            // fits on one line — the same reasoning as the Choice-listbox
            // branch above, just for /FT /Tx instead of /FT /Ch (#672). The
            // single-line EmitLettersInRect silently truncates to whatever
            // fits the rect's width, which is wrong for one long line.
            if (field.IsMultiline)
                EmitMultiLineLettersInRect(value, rect, fontName);
            else
                EmitLettersInRect(value, rect, fontName);
        }
    }


    /// <summary>The caption of each button here without an appearance: a reader draws it from <c>/MK /CA</c>.</summary>
    private void EmitCaptions(PdfField field, HashSet<PdfDictionary> pageWidgets, string fontName)
    {
        var document = _page.Document;
        foreach (var widget in field.WidgetDictionaries)
        {
            if (pageWidgets.Contains(widget) && !IsHidden(widget) && ResolveNormalAppearance(widget) == null
                && widget.ResolveDictionary(document, "MK")?.GetOptional("CA") is { } entry
                && document.Resolve(entry) is PdfString { Value.Length: > 0 } caption
                && widget.ResolveArray(document, "Rect") is { } rectArray
                && rectArray.TryGetNumbers(document, 4, out var r))
                EmitLettersInRect(caption.Value, new PdfRectangle(r[0], r[1], r[2], r[3]), fontName);
        }
    }

    /// <summary>The widget annotations in this page's <c>/Annots</c>.</summary>
    private HashSet<PdfDictionary> PageWidgetSet()
    {
        var set = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (_page.Dictionary.ResolveArray(_page.Document, "Annots") is not { } annots)
            return set;
        foreach (var item in annots)
        {
            if (_page.Document.Resolve(item) is PdfDictionary annot && annot.ResolveName(_page.Document, "Subtype") == "Widget")
                set.Add(annot);
        }
        return set;
    }

    /// <summary>
    /// The letters a field's widgets on this page draw, at their drawn
    /// positions. Each widget is read on its own page
    /// (<see cref="PdfField.WidgetPageNumbers"/>: the page whose <c>/Annots</c>
    /// lists it, #2040); a widget on another page contributes nothing here.
    /// </summary>
    /// <remarks>
    /// A widget flagged Hidden or NoView (§12.5.3 Table 167) paints nothing on
    /// screen, so its appearance is not page text; it is listed in
    /// <paramref name="hidden"/> and keeps the reading it had before #2039. Its
    /// appearance is a carrier the redaction profile removes and reports
    /// (<c>RemoveHiddenAnnotationAppearances</c>, #1581). A widget of a
    /// multi-widget field that no page's <c>/Annots</c> lists is not drawn
    /// either: it is listed there too, on the page its <c>/P</c> names, or with
    /// no <c>/P</c>, on the field's first page.
    /// </remarks>
    private List<Letter> ReadFieldAppearanceLetters(
        PdfField field, HashSet<PdfDictionary> pageWidgets, string fontName, out List<PdfDictionary> hidden)
    {
        var letters = new List<Letter>();
        hidden = new List<PdfDictionary>();
        var widgets = field.WidgetDictionaries;
        for (var i = 0; i < widgets.Count; i++)
        {
            var widget = widgets[i];
            if (!WidgetIsOnThisPage(field, i))
                continue;   // read on its own page (#2040)
            if (widgets.Count > 1 && !pageWidgets.Contains(widget))
            {
                // Not painted on any page: the pre-#2039 reading, as for a
                // hidden widget.
                hidden.Add(widget);
                continue;
            }
            if (IsHidden(widget))
            {
                hidden.Add(widget);
                continue;
            }
            letters.AddRange(ReadWidgetAppearanceLetters(widget, fontName));
        }
        return letters;
    }

    private bool IsHidden(PdfDictionary annotation) =>
        _page.Document.Resolve(annotation.GetOptional("F") ?? PdfNull.Instance) is PdfObject f
        && f.TryGetNumber(out var flags) && ((int)flags & (AnnotationFlagHidden | AnnotationFlagNoView)) != 0;

    /// <summary>#2040: whether a field's widget <paramref name="index"/> is on this page; one on no page belongs to the field's first page.</summary>
    private bool WidgetIsOnThisPage(PdfField field, int index)
        => (field.WidgetPageNumbers[index] ?? field.PageNumber) == _page.PageNumber;

    /// <summary>
    /// #2040: the <c>/Rect</c> of the field's first widget on this page, where
    /// its value carriers are laid out when no appearance reads them; the
    /// field's first widget's rect when none of its widgets here parses one.
    /// </summary>
    private PdfRectangle? FieldRectOnThisPage(PdfField field)
    {
        var widgets = field.WidgetDictionaries;
        for (var i = 0; i < widgets.Count; i++)
        {
            if (WidgetIsOnThisPage(field, i)
                && widgets[i].ResolveArray(_page.Document, "Rect") is { } rectArray
                && rectArray.TryGetNumbers(_page.Document, 4, out var r))
                return new PdfRectangle(r[0], r[1], r[2], r[3]);
        }
        return field.Rect;
    }

    private const int AnnotationFlagHidden = 1 << 1;
    private const int AnnotationFlagNoView = 1 << 5;

    /// <summary>
    /// Walk one widget's normal appearance (by <c>/AS</c> for a state
    /// dictionary) and return its letters in page space: Algorithm 8.1's
    /// <c>Matrix × A</c> is the walk's starting CTM, so the walker itself puts
    /// every glyph, nested forms included, where the page draws it.
    /// </summary>
    private List<Letter> ReadWidgetAppearanceLetters(PdfDictionary widget, string fontName)
    {
        var result = new List<Letter>();
        if (ResolveNormalAppearance(widget) is not { } appearance)
            return result;
        if (widget.ResolveArray(_page.Document, "Rect") is not { } rectArray
            || !rectArray.TryGetNumbers(_page.Document, 4, out var r)
            || !AppearanceMapping.TryFormToPage(_page.Document, appearance,
                new PdfRectangle(r[0], r[1], r[2], r[3]), out var formToPage))
            return result;

        var start = _e._letters.Count;
        // Marked content of the page does not enclose an annotation: the walk
        // starts outside every span the page left open, and leaves none.
        var savedHidden = _e._hiddenOptionalContentDepth;
        var savedUnscoped = _e._unscopedHiddenDepth;
        var savedUnscopedCount = _e._unscopedHiddenStack.Count;
        var savedMcid = _e._currentMcid;
        var savedActualText = _e._currentActualText;
        _e._actualTextStack.Push(_e._currentActualText = null);
        _e._hiddenOptionalContentDepth = 0;
        _e._unscopedHiddenDepth = 0;
        AppearanceFontName = fontName;
        AppearanceWidget = widget;
        try
        {
            _e.RunFormXObject(_appearanceWalker ??= _e.CreateWalker(Array.Empty<byte>()), appearance,
                fromIdentityCtm: true, matrixOverride: formToPage);
        }
        finally
        {
            AppearanceFontName = null;
            AppearanceWidget = null;
            while (_e._unscopedHiddenStack.Count > savedUnscopedCount)
                _e._unscopedHiddenStack.Pop();
            _e._hiddenOptionalContentDepth = savedHidden;
            _e._unscopedHiddenDepth = savedUnscoped;
            _e._currentMcid = savedMcid;
            _e._actualTextStack.Pop();
            _e._currentActualText = savedActualText;
        }

        result.AddRange(_e._letters.Skip(start));
        _e._letters.RemoveRange(start, _e._letters.Count - start);
        // An appearance is a content stream like any other: RTL runs in it
        // are in visual order (#632).
        BidiReorderer.ReorderVisualRtlRuns(result);
        return result;
    }

    /// <summary>A widget's <c>/AP /N</c> form, by <c>/AS</c> for a state dictionary (first entry when <c>/AS</c> is absent or names none).</summary>
    private PdfStream? ResolveNormalAppearance(PdfDictionary widget)
    {
        if (widget.ResolveDictionary(_page.Document, "AP") is not { } ap)
            return null;
        if (ap.GetOptional("N") is not { } nObj)
            return null;
        var resolved = _page.Document.Resolve(nObj);
        if (resolved is not PdfStream && resolved is PdfDictionary states)
        {
            var asName = widget.ResolveName(_page.Document, "AS");
            var chosen = (asName != null ? states.GetOptional(asName) : null) ?? states.Values.FirstOrDefault();
            resolved = chosen != null ? _page.Document.Resolve(chosen) : null;
        }
        return resolved is PdfStream stream && stream.ResolveName(_page.Document, "Subtype") == "Form" ? stream : null;
    }

    /// <summary>
    /// True when a search of <paramref name="drawn"/> finds <paramref name="text"/>
    /// as typed: the whole of it, or else every word of it. The search is the
    /// one search and redaction use, so "reads" means "a user searching for it
    /// finds it here"; a comb whose cells read as separate words does not.
    /// </summary>
    private static bool AppearanceReads(List<Letter> drawn, string text)
    {
        if (drawn.Count == 0) return false;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;

        var glyphs = new StringBuilder();
        foreach (var letter in drawn)
            foreach (var ch in letter.Value)
                if (!char.IsWhiteSpace(ch)) glyphs.Append(ch);
        // In order: "Smith, John" drawn does not read as "John Smith", which a
        // search for the value would then miss.
        var all = glyphs.ToString();
        var from = 0;
        foreach (var word in words)
        {
            var at = all.IndexOf(word, from, StringComparison.Ordinal);
            if (at < 0) return false;
            from = at + word.Length;
        }

        if (Find(string.Join(' ', words)))
            return true;
        return words.Distinct(StringComparer.Ordinal).All(Find);

        bool Find(string term) =>
            Excise.Content.Text.Search.PageTermSearch.FindTextMatches(drawn, term, MatchRules.Literal).Count > 0;
    }

    /// <summary>
    /// A choice field's <c>/V</c> is a save value; the widget shows the display
    /// text of the <c>[save display]</c> option pair (§12.7.4.4) whose save
    /// value it is. True when the appearance reads that display text.
    /// </summary>
    private bool AppearanceReadsChoiceDisplay(PdfField field, List<Letter> drawn, string value)
    {
        if (field.FieldType != PdfFieldType.Choice || drawn.Count == 0) return false;
        if (field.RawDictionary.ResolveArray(_page.Document, "Opt") is not { } opt)
            return false;
        foreach (var item in opt)
        {
            if (_page.Document.Resolve(item) is PdfArray { Count: >= 2 } pair
                && _page.Document.Resolve(pair[0]) is PdfString save && save.Value == value
                && _page.Document.Resolve(pair[1]) is PdfString display
                && AppearanceReads(drawn, display.Value))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Resolve a widget annotation's <c>/AP/N</c> appearance stream (direct
    /// Form XObject, or an appearance-state sub-dictionary keyed by name —
    /// ISO 32000-2 §12.5.5) and extract its text content by parsing it with
    /// the same machinery used for page-content <c>Do</c> targets
    /// (<see cref="ExtractFormXObjectContent"/>), which already knows how to
    /// walk into a nested Form XObject (the confirmed <c>bug854315.pdf</c>
    /// fixture routes <c>/AP/N</c> → <c>/FRM</c> → further nested forms
    /// before reaching the actual <c>Tj</c> calls).
    /// </summary>
    /// <remarks>
    /// Used for non-widget annotations (#1428) and hidden widgets. A shown
    /// widget's appearance is read at its drawn glyphs instead
    /// (<see cref="ReadWidgetAppearanceLetters"/>, #2039).
    /// Deliberately does NOT try to map the appearance's own coordinate
    /// space (its <c>/BBox</c>/<c>/Matrix</c>) into the widget's <c>/Rect</c>
    /// — that mapping is real work with its own edge cases and buys nothing
    /// here, since the letters this parse produces are positioned in a
    /// throwaway, appearance-local space and then discarded. Only the
    /// decoded text VALUE survives; the caller re-lays it out with
    /// <see cref="EmitMultiLineLettersInRect"/> against the real page-space
    /// <c>/Rect</c>, exactly like the AcroForm value and FreeText annotation
    /// paths already do (#660, #661) — this keeps one positioning convention
    /// instead of two.
    /// </remarks>
    private string ExtractWidgetAppearanceText(PdfDictionary widgetDict)
    {
        if (widgetDict.ResolveDictionary(_page.Document, "AP") is not { } ap)
            return string.Empty;

        var nObj = ap.GetOptional("N");
        if (nObj == null) return string.Empty;

        var nResolved = _page.Document.Resolve(nObj);
        var appearanceStream = nResolved as PdfStream;
        if (appearanceStream == null && nResolved is PdfDictionary states)
        {
            // /AP/N is a sub-dictionary of appearance states (one stream per
            // /AS name) rather than a single stream directly. Prefer the
            // widget's current /AS state; fall back to the first entry when
            // /AS is absent or doesn't match (mirrors the leniency of
            // ExtractWidgetExportValue in PdfAcroFormParser.cs).
            var asName = widgetDict.ResolveName(_page.Document, "AS");
            PdfObject? chosen = asName != null ? states.GetOptional(asName) : null;
            chosen ??= states.Values.FirstOrDefault();
            appearanceStream = chosen != null ? _page.Document.Resolve(chosen) as PdfStream : null;
        }

        if (appearanceStream == null || appearanceStream.ResolveName(_page.Document, "Subtype") != "Form")
            return string.Empty;

        var lettersBefore = _e._letters.Count;
        // fromIdentityCtm: this parse happens after the page's own content
        // stream has already been walked (ExtractLetters calls
        // EmitFormFieldLetters after ParseContentStream), so whatever CTM was
        // left behind is unrelated to the annotation and would just pollute
        // the (already-discarded) positions computed below. The walker restores
        // it afterwards along with everything else.
        _e.RunFormXObject(_e._walker ??= _e.CreateWalker(_e._contentStream), appearanceStream,
            fromIdentityCtm: true);

        if (_e._letters.Count == lettersBefore) return string.Empty;

        var text = string.Concat(_e._letters.Skip(lettersBefore).Select(l => l.Value));
        // These letters were positioned in the appearance's own local space,
        // not the page's — discard them so they don't get returned twice
        // (once here, mispositioned; once properly via EmitMultiLineLettersInRect).
        _e._letters.RemoveRange(lettersBefore, _e._letters.Count - lettersBefore);
        return text;
    }

    /// <summary>
    /// Walk the page's markup annotations and emit synthetic Letters for
    /// FreeText content (§12.5.6.6 — text drawn directly on the page, not a
    /// popup/icon comment). #660: confirmed against mutool that FreeText
    /// content is genuinely visible page text (mutool's renderer draws it),
    /// while a plain `/Text` sticky-note annotation is NOT (mutool's `-F txt`
    /// never surfaces sticky-note `/Contents` — it's an icon+popup UI
    /// element, not inline content) — so only FreeText is in scope here,
    /// deliberately not every annotation subtype with a `/Contents` string.
    /// The synthesized "Annotation:FreeText" font-name prefix mirrors
    /// EmitFormFieldLetters's "AcroForm:" convention: <c>RedactText</c> uses
    /// it to route a match to <c>InteractiveRedactionScrubber</c> (which
    /// removes the whole annotation, /Contents and /AP together) instead of
    /// the content-stream glyph-removal pass, since there's no content-stream
    /// glyph here to remove.
    /// </summary>
    public void EmitMarkupAnnotationLetters()
    {
        IReadOnlyList<Excise.Core.Document.PdfAnnotation> annotations;
        try { annotations = _page.GetAnnotations(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return; }

        foreach (var annot in annotations)
        {
            if (_e.OnlyAsDrawn && annot.Subtype != Excise.Core.Document.PdfAnnotationSubtype.Widget)
            {
                if (IsHidden(annot.RawDictionary)) continue;
                var drawn = ReadWidgetAppearanceLetters(annot.RawDictionary, $"Annotation:{annot.Subtype}");
                _e._letters.AddRange(drawn);
                if (drawn.Count > 0) continue;
            }

            if (annot.Subtype == Excise.Core.Document.PdfAnnotationSubtype.FreeText && !string.IsNullOrEmpty(annot.Contents))
                EmitMultiLineLettersInRect(annot.Contents, annot.Rect, "Annotation:FreeText");

            // #1428: an annotation's /AP /N appearance stream is genuine drawn
            // ink — §12.5.5 renders it verbatim, in precedence over any
            // synthesized appearance — and until this fix it was invisible to
            // extraction, to the term-driven redaction scrub, and to
            // RedactText's own oracle-vs-self verification, on EVERY subtype
            // except FreeText's /Contents path above. Measured leak: a Stamp
            // annotation whose /AP drew "STAMPSECRET" survived
            // RedactText("STAMPSECRET") -- mutool AND pdftotext both still
            // read it in the saved output. Reuses the exact machinery the
            // AcroForm widget path already proved (ExtractWidgetAppearanceText
            // needs only /AP + optional /AS, nothing Widget-specific), so this
            // is the same appearance-stream reader with a wider set of callers,
            // not a new one. Deliberately excludes Widget (its /AP is already
            // extracted via the AcroForm field-value path, EmitFormFieldLetters
            // -- extracting it again here would double-emit).
            if (annot.Subtype == Excise.Core.Document.PdfAnnotationSubtype.Widget) continue;

            var apText = ExtractWidgetAppearanceText(annot.RawDictionary);
            if (!string.IsNullOrEmpty(apText))
                EmitMultiLineLettersInRect(apText, annot.Rect, $"Annotation:{annot.Subtype}");
        }
    }

    /// <summary>
    /// Like <see cref="EmitLettersInRect"/> but word-wraps across multiple
    /// lines within the rect (via the shared <see cref="Excise.Core.Graphics.TextWrapper"/>)
    /// instead of truncating to one line. FreeText comments are commonly
    /// multi-line and can be much longer than a single-line form-field value
    /// — a single-line truncation would drop most of a real fixture's content
    /// (confirmed: a Arabic FreeText comment in the wild runs ~380 characters
    /// across several lines). Lines that don't fit vertically are dropped,
    /// same "truncate what doesn't fit" precedent as EmitLettersInRect's
    /// horizontal truncation.
    /// </summary>
    private void EmitMultiLineLettersInRect(string text, PdfRectangle rect, string fontName)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;

        var fontSize = Math.Min(rect.Height, 10.0);
        if (fontSize <= 0) return;

        var font = Excise.Core.Graphics.PdfFont.Helvetica(fontSize);
        var advance = fontSize * 0.55; // same flat-advance approximation as EmitLettersInRect
        var lineHeight = fontSize * 1.2;

        var lines = Excise.Core.Graphics.TextWrapper.Wrap(text, font, rect.Width);

        var y = rect.Top - fontSize;
        foreach (var line in lines)
        {
            if (y < rect.Bottom) break;
            if (line.Length == 0) { y -= lineHeight; continue; }

            var x = rect.Left;
            foreach (var ch in line)
            {
                var bbox = new PdfRectangle(x, y, x + advance, y + fontSize);
                _e._letters.Add(new Letter(GlyphUnicodeDecoder.ShareSingleChar(ch.ToString()), bbox, fontSize, fontName, x, y, advance, ch));
                x += advance;
            }

            y -= lineHeight;
        }
    }

    private void EmitLettersInRect(string text, PdfRectangle rect, string fontName)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var fontSize = Math.Min(rect.Height * 0.85, 12.0);
        if (fontSize <= 0) return;

        // Approximation: assume average glyph advance of 0.55em. Real PDFs
        // vary, but for search/redaction we just need to land letters within
        // the widget's rect.
        var advance = fontSize * 0.55;
        var maxChars = (int)Math.Floor(rect.Width / advance);
        if (maxChars <= 0) return;

        // Truncate so we never paint outside the widget rect.
        if (text.Length > maxChars) text = text.Substring(0, maxChars);

        var x = rect.Left;
        var baselineY = rect.Bottom + (rect.Height - fontSize) * 0.5;

        foreach (var ch in text)
        {
            var bbox = new PdfRectangle(x, baselineY, x + advance, baselineY + fontSize);
            _e._letters.Add(new Letter(
                GlyphUnicodeDecoder.ShareSingleChar(ch.ToString()),
                bbox,
                fontSize,
                fontName,
                x,
                baselineY,
                advance,
                ch));
            x += advance;
        }
    }
}
