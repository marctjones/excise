using Excise.Content;
using Excise.Core.Graphics;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Represents a page in a PDF document.
/// </summary>
public partial class PdfPage
{
    private readonly PdfDocument _document;
    private readonly PdfDictionary _pageDict;

    /// <summary>
    /// The 1-based page number.
    /// </summary>
    public int PageNumber { get; }

    /// <summary>
    /// Creates a new page wrapper.
    /// </summary>
    internal PdfPage(PdfDocument document, PdfDictionary pageDict, int pageNumber, PdfReference? reference)
    {
        _document = document;
        _pageDict = pageDict;
        PageNumber = pageNumber;
        Reference = reference;
    }

    /// <summary>
    /// The reference this page has in its parent's /Kids; null when it is inline.
    /// </summary>
    internal PdfReference? Reference { get; }

    /// <summary>
    /// The underlying page dictionary.
    /// </summary>
    public PdfDictionary Dictionary => _pageDict;

    /// <summary>Builds the named-destination map on first use, once per call.</summary>
    private Func<Dictionary<string, PdfObject>?> LazyNamedDestinations()
    {
        Dictionary<string, PdfObject>? map = null;
        var built = false;
        return () =>
        {
            if (!built)
            {
                map = PdfOutlineParser.BuildNamedDestinations(_document);
                built = true;
            }
            return map;
        };
    }

    /// <summary>
    /// The document this page belongs to.
    /// </summary>
    public PdfDocument Document => _document;

    /// <summary>
    /// All annotations on this page (§12.5).
    /// Covers every subtype: Text, Link, Highlight, Widget, Stamp, Ink, etc.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> GetAnnotations()
    {
        // Lazy (#2077): the map walks the whole catalog name tree, and a page whose annotations name no
        // destination never needs it. Counting redaction marks over a 455-page book built it 455 times.
        return PdfAnnotationParser.ParseWithLazyDestinations(_document, _pageDict, LazyNamedDestinations());
    }

    /// <summary>One of this page's annotations as <see cref="GetAnnotations"/> reads it, without reading the others.</summary>
    internal PdfAnnotation? ReadAnnotation(PdfDictionary annotation) =>
        PdfAnnotationParser.ParseOne(_document, annotation, LazyNamedDestinations());

    /// <summary>The annotations a comment list reads, each with its position in <see cref="GetAnnotations"/> (#2372).</summary>
    internal IReadOnlyList<(int Index, PdfAnnotation Annotation)> GetReviewAnnotations() =>
        PdfAnnotationParser.ParseReviewAnnotations(_document, _pageDict);

    /// <summary>
    /// AcroForm fields whose Widget annotation lives on this page (§12.7).
    /// Returns the document-wide AcroForm filtered to this page, plus any
    /// Widget annotations that live directly in this page's own /Annots array
    /// but were never reachable by walking /AcroForm/Fields (#670) — a Widget
    /// annotation may legally BE its own field dictionary (a "merged"
    /// field/widget, §12.7.3.1), carrying /FT and /V directly, with no entry
    /// anywhere in the /Fields tree pointing at it. Those are surfaced here so
    /// extraction and redaction can see their values; widgets already reached
    /// through /AcroForm/Fields are not duplicated. Returns an empty list only
    /// when the document has no /AcroForm dictionary AND this page's own
    /// /Annots has no merged field/widgets either.
    /// </summary>
    public IReadOnlyList<PdfField> GetFormFields()
    {
        var pageNum = PageNumber;
        return FormFields(f => f.PageNumber == pageNum);
    }

    /// <summary>
    /// #2040: the fields with a widget on this page, whichever of their widgets
    /// it is: <see cref="GetFormFields"/> plus every field one of whose other
    /// widgets this page's <c>/Annots</c> lists (or, outside every
    /// <c>/Annots</c>, whose <c>/P</c> names this page;
    /// <see cref="PdfField.WidgetPageNumbers"/>). A field repeated on several
    /// pages (a name or case number in every header) draws text on each, and
    /// extraction and redaction read a page through this list: keyed by the
    /// first widget's page, the text another page's widget drew was neither
    /// found nor redacted. <see cref="PdfField.Rect"/> is still the FIRST
    /// widget's: a caller placing anything on this page takes the rect of the
    /// field's widget here.
    /// </summary>
    internal IReadOnlyList<PdfField> GetFormFieldsWithWidgetsOnPage()
    {
        var pageNum = PageNumber;
        return FormFields(f => f.PageNumber == pageNum || f.WidgetPageNumbers.Contains(pageNum));
    }

    private IReadOnlyList<PdfField> FormFields(Func<PdfField, bool> onThisPage)
    {
        var form = _document.GetAcroForm();
        var pageNum = PageNumber;
        var linked = form?.Fields.Where(onThisPage).ToList()
            ?? new List<PdfField>();

        var orphaned = PdfAcroFormParser.ExtractOrphanedPageWidgetFields(
            _document, _pageDict, pageNum, form?.LinkedWidgets ?? new HashSet<PdfDictionary>());
        if (orphaned.Count == 0)
            return linked;

        var combined = new List<PdfField>(linked.Count + orphaned.Count);
        combined.AddRange(linked);
        combined.AddRange(orphaned);
        return combined;
    }

    /// <summary>
    /// Internal-document link annotations on this page (PDF spec §12.5.6.5).
    /// External / URI links are filtered out; what's returned is only the
    /// kind of link a clickable table-of-contents or back-of-book index
    /// produces — pointers to other pages in this document.
    /// </summary>
    public IReadOnlyList<PdfLink> GetLinks()
    {
        return PdfLinkParser.ParseWithLazyDestinations(_document, _pageDict, LazyNamedDestinations());
    }

    /// <summary>
    /// Page width in points.
    /// </summary>
    public double Width => MediaBox.Width;

    /// <summary>
    /// Page height in points.
    /// </summary>
    public double Height => MediaBox.Height;

    /// <summary>
    /// Page rotation in degrees, always folded into the canonical {0, 90, 180, 270}.
    /// </summary>
    /// <remarks>
    /// The stored /Rotate may be any integer — the spec permits multiples of 90,
    /// and real-world files carry negatives (-90) and values past a full turn
    /// (450). A plain `% 360` preserves sign in C#, so this getter previously
    /// returned -90 for a /Rotate -90 page. Every consumer then had to re-fold it
    /// (SkiaRenderer, PdfViewerControl, PdfCoordinateMapper each carried their own
    /// copy), and any consumer that forgot would fall through a `switch` to the
    /// unrotated case — silently mapping coordinates as if the page were upright.
    /// Normalizing once, here, is what makes that class of bug impossible.
    /// </remarks>
    public int Rotation
    {
        get => (((GetInheritedInt("Rotate", 0) + _viewTurn) % 360) + 360) % 360;
        set
        {
            if (_viewTurn != 0)
                throw new InvalidOperationException("A page turned for viewing only cannot be rotated in the file.");

            // Normalize to 0, 90, 180, or 270
            value = ((value % 360) + 360) % 360;
            if (value != 0 && value != 90 && value != 180 && value != 270)
                throw new ArgumentException("Rotation must be 0, 90, 180, or 270 degrees", nameof(value));

            // Zero must override an inherited /Rotate, not expose it (#1981).
            _pageDict.SetInt("Rotate", value);
        }
    }

    private int _viewTurn;

    /// <summary>
    /// This page as a viewer shows it turned a further <paramref name="degrees"/> clockwise (#2324):
    /// the same dictionary, read through a larger <see cref="Rotation"/>, so drawing it and mapping
    /// points on it agree, and nothing is written. For showing only: anything that edits, prints or
    /// saves takes the document's own page.
    /// </summary>
    internal PdfPage TurnedForView(int degrees)
    {
        if (degrees % 90 != 0)
            throw new ArgumentException("A page turns by quarter turns.", nameof(degrees));
        return degrees % 360 == 0
            ? this
            : new PdfPage(_document, _pageDict, PageNumber, Reference) { _viewTurn = degrees % 360 };
    }

    /// <summary>
    /// The media box (page boundaries).
    /// </summary>
    /// <remarks>
    /// A page with no /MediaBox anywhere in its inheritance chain is malformed:
    /// the spec makes it a required inheritable page attribute. excise
    /// substitutes <see cref="DefaultMediaBox"/> rather than refusing — see
    /// that field for why, and for the correction to the claim that used to
    /// live here.
    ///
    /// The history, because this block twice said the opposite of the code:
    /// the original failure was an unhandled InvalidOperationException on nine
    /// corpus files, counted as crashes by #648's DoS gate. #871 made it a
    /// typed PdfParseException, which fixed the crash. This text then asserted
    /// that refusing was also the right END state, "no reference renderer
    /// renders any of the pdfium-corpus fixtures that hit this" — read off
    /// oracle statuses that actually meant NEVER ASKED (#882). pdftocairo
    /// renders all ten. #884 replaced the refusal with the default; this
    /// remark was left behind still recommending the refusal.
    /// </remarks>
    public PdfRectangle MediaBox =>
        // One without an area is as good as none: every other reader shows such a page at this size.
        // So is one of a size that no page has.
        GetInheritedRectangle("MediaBox") is { } box && HasPositiveArea(box.Normalize())
            && box.Normalize() is { Width: <= MostMediaBoxUnits, Height: <= MostMediaBoxUnits }
                ? box
                : DefaultMediaBox;

    // 14 km. The specification recommends at most 14,400 units, and real maps and drawings go beyond that.
    private const double MostMediaBoxUnits = 40_000_000;

    /// <summary>
    /// US Letter, used when a malformed page has no /MediaBox anywhere in its
    /// inheritance chain.
    /// </summary>
    /// <remarks>
    /// /MediaBox is a required inheritable page attribute, so a page without one
    /// is malformed — but refusing it is not what other readers do, and for a
    /// redaction tool showing the page beats showing nothing. Measured:
    /// pdftocairo renders these at exactly 612x792 (checked against
    /// pdfium/bug_451265.pdf at 72dpi), and mutool renders them too. Ten corpus
    /// pages were being refused here while both of those displayed them (#884).
    ///
    /// This supersedes the reasoning in #871, which hardened the same line from
    /// an untyped InvalidOperationException to a typed PdfParseException and
    /// justified refusing by claiming no reference renderer handled these
    /// either. That claim was read off oracle statuses that meant "never asked"
    /// (#882). The typed exception was the right fix for the crash; refusing was
    /// not the right end state.
    ///
    /// The size is a guess, and a guess is the honest position: the document
    /// does not say. Anything derived from it — redaction coordinates, page
    /// geometry — is as trustworthy as the guess, which is why this is a named
    /// constant rather than an inline literal.
    /// </remarks>
    internal static readonly PdfRectangle DefaultMediaBox = new(0, 0, 612, 792);

    /// <summary>
    /// The crop box (visible area). Falls back to MediaBox if not specified.
    /// Setting it hides what lies outside; the page's content is unchanged and
    /// stays in the file, so it is not a way to remove anything (#2375).
    /// </summary>
    public PdfRectangle CropBox
    {
        get => GetInheritedRectangle("CropBox") ?? MediaBox;
        set
        {
            var box = value.Normalize();
            if (!HasPositiveArea(box))
                throw new ArgumentException("The crop box must have a width and a height.", nameof(value));
            _pageDict["CropBox"] = new PdfArray(
                new PdfReal(box.Left), new PdfReal(box.Bottom), new PdfReal(box.Right), new PdfReal(box.Top));
        }
    }

    /// <summary>
    /// #1566 — the scaling factor (§14.11.2, Table 293) that lets a page
    /// represent real-world content larger than the 14,400-unit (200 in)
    /// MediaBox cap: one point in <see cref="MediaBox"/> equals
    /// <c>UserUnit</c>/72 inch instead of the usual 1/72 inch. Default 1.0
    /// (i.e. the usual meaning of a point) when <c>/UserUnit</c> is absent.
    ///
    /// <para><b>This does NOT change the page's own coordinate system.</b>
    /// Content-stream operators, <see cref="MediaBox"/> itself, annotation
    /// <c>/Rect</c>s and everything <c>PdfCoordinateMapper</c> computes stay
    /// in the page's ordinary (unscaled) user-space units — UserUnit only
    /// relabels what one of those units means in the real world. A redaction
    /// glyph rect, an annotation position, or a content-stream coordinate on a
    /// UserUnit page is exactly as correct as on any other page: nothing in
    /// this codebase's coordinate math needs to know UserUnit exists. Only a
    /// PHYSICAL-size computation (a render's pixel dimensions at a given DPI,
    /// a viewer's zoom-percentage-to-real-size correspondence) needs it.</para>
    ///
    /// <para>Not an inheritable page attribute (Table 31 lists it directly on
    /// the page dictionary, unlike MediaBox/CropBox/Rotate/Resources) — read
    /// straight from this page's own dictionary, same as <see cref="Duration"/>.</para>
    /// </summary>
    public double UserUnit
    {
        get => _pageDict.TryGetValue("UserUnit", out var unitObj) && _document.Resolve(unitObj).TryGetNumber(out var unit) && unit > 0
            ? unit
            : 1.0;
        set
        {
            if (!(value > 0))
                throw new ArgumentOutOfRangeException(nameof(value), "UserUnit must be positive.");
            if (value == 1.0)
                _pageDict.Remove("UserUnit"); // 1.0 is the implicit default (§14.11.2) — omit rather than write it out.
            else
                _pageDict.SetNumber("UserUnit", value);
        }
    }

    /// <summary>
    /// The page box that a conforming viewer renders: the intersection of a
    /// valid <see cref="CropBox"/> and <see cref="MediaBox"/>, with a valid
    /// MediaBox used when the crop is empty or disjoint.
    /// </summary>
    /// <remarks>
    /// PDF processors must not display a CropBox outside the MediaBox. Keeping
    /// this normalization on the page contract gives rendering, viewer layout,
    /// and pointer-to-content mapping one source of truth for the visible
    /// origin and extent.
    /// </remarks>
    public PdfRectangle EffectiveCropBox
    {
        get
        {
            var mediaBox = MediaBox.Normalize();
            var cropBox = CropBox.Normalize();

            if (HasPositiveArea(mediaBox))
            {
                if (!HasPositiveArea(cropBox))
                    return mediaBox;

                var intersection = new PdfRectangle(
                    Math.Max(mediaBox.Left, cropBox.Left),
                    Math.Max(mediaBox.Bottom, cropBox.Bottom),
                    Math.Min(mediaBox.Right, cropBox.Right),
                    Math.Min(mediaBox.Top, cropBox.Top));
                return HasPositiveArea(intersection) ? intersection : mediaBox;
            }

            return HasPositiveArea(cropBox) ? cropBox : DefaultMediaBox;
        }
    }

    /// <summary>
    /// The bleed box. Falls back to CropBox if not specified.
    /// </summary>
    public PdfRectangle BleedBox => GetRectangle("BleedBox") ?? CropBox;

    /// <summary>
    /// The trim box. Falls back to CropBox if not specified.
    /// </summary>
    public PdfRectangle TrimBox => GetRectangle("TrimBox") ?? CropBox;

    /// <summary>
    /// The art box. Falls back to CropBox if not specified.
    /// </summary>
    public PdfRectangle ArtBox => GetRectangle("ArtBox") ?? CropBox;

    /// <summary>
    /// Width of the visible page as displayed, after applying <see cref="Rotation"/>.
    /// </summary>
    public double VisualWidth => Rotation is 90 or 270
        ? EffectiveCropBox.Height
        : EffectiveCropBox.Width;

    /// <summary>
    /// Height of the visible page as displayed, after applying <see cref="Rotation"/>.
    /// </summary>
    public double VisualHeight => Rotation is 90 or 270
        ? EffectiveCropBox.Width
        : EffectiveCropBox.Height;

    /// <summary>
    /// Map a rectangle from <em>visual</em> space — what the viewer sees after
    /// the page <see cref="Rotation"/> is applied: origin at the top-left,
    /// x increasing right, y increasing <b>down</b>, sized
    /// <see cref="VisualWidth"/>×<see cref="VisualHeight"/> — into
    /// content-stream space (PDF default: MediaBox origin at the bottom-left,
    /// y increasing up), which is what <see cref="Excise.Redaction.PdfPageRedactionExtensions.RedactArea(PdfPage, PdfRectangle, Excise.Redaction.RedactionOptions)"/>
    /// and the rest of the engine operate in.
    /// </summary>
    /// <remarks>
    /// This is the single source of truth for the visual↔content mapping on
    /// rotated pages (#356). Callers that have a selection in rendered/visual
    /// coordinates must route it through here rather than applying an ad-hoc
    /// Y-flip, which is only correct at 0° rotation and silently redacts the
    /// wrong region at 90/180/270. The four corners are transformed and the
    /// axis-aligned bounding box returned (a 90° rotation keeps rectangles
    /// axis-aligned, so no area is lost or gained).
    /// </remarks>
    /// <param name="visualRect">Rectangle in visual space; its numeric x range
    /// and y range are interpreted as visual coordinates (y measured downward).</param>
    public PdfRectangle ToContentStreamCoordinates(PdfRectangle visualRect) =>
        VisualToContent.TransformBounds(visualRect);

    /// <summary>
    /// Visual space (x right, y down, top-left origin) to content space (x right,
    /// y up, MediaBox bottom-left origin): the unrotated page image rotated
    /// clockwise by /Rotate degrees. <see cref="PdfCoordinateMapper"/> inverts it
    /// for the other direction.
    /// </summary>
    internal ContentTransform VisualToContent
    {
        get
        {
            var visibleBox = EffectiveCropBox;
            double l = visibleBox.Left, b = visibleBox.Bottom, w = visibleBox.Width, h = visibleBox.Height;
            return Rotation switch
            {
                90 => new ContentTransform(0, 1, 1, 0, l, b),
                180 => new ContentTransform(-1, 0, 0, 1, l + w, b),
                270 => new ContentTransform(0, -1, -1, 0, l + w, b + h),
                _ => new ContentTransform(1, 0, 0, -1, l, b + h),   // 0°
            };
        }
    }

    private static bool HasPositiveArea(PdfRectangle rectangle) =>
        rectangle.Right > rectangle.Left && rectangle.Top > rectangle.Bottom;

    /// <summary>
    /// This page's presentation transition effect (/Trans, ISO 32000-2:2020 §12.4.4),
    /// used by presentation-mode viewers when navigating to this page. /Trans is a
    /// direct (non-inheritable) page entry. Null if the page has no /Trans.
    /// excise parses and round-trips this dictionary; it does not implement
    /// presentation-mode playback (issue #331 — UI integration deferred).
    /// </summary>
    public PdfPageTransition? Transition => PdfPageTransitionParser.Parse(_document, _pageDict);

    /// <summary>
    /// The page's display duration in seconds (/Dur, ISO 32000-2:2020 §12.4.4) —
    /// how long a full-screen presentation-mode viewer should show this page
    /// before automatically advancing. /Dur is a direct (non-inheritable) page
    /// entry. Null if the page has no /Dur.
    /// </summary>
    public double? Duration => _pageDict.TryGetValue("Dur", out var durObj) && _document.Resolve(durObj).TryGetNumber(out var dur)
        ? dur
        : null;

    /// <summary>
    /// This page's additional actions (/AA, ISO 32000-2:2020 §12.6.3, Table 203).
    /// Keys are trigger names: "O" (page opened / becomes visible), "C" (page closed /
    /// no longer visible). Empty if the page has no /AA. Never executed by excise —
    /// parsed for round-trip and inspection only.
    /// </summary>
    public IReadOnlyDictionary<string, PdfAction> AdditionalActions =>
        PdfActionParser.ParseAdditionalActions(_document, _pageDict.GetOptional("AA"));

    /// <summary>
    /// This page's embedded thumbnail image stream (/Thumb, ISO 32000-2:2020 §12.3.4),
    /// if present. The stream is a small preview image (typically DeviceGray or
    /// DeviceRGB, possibly DCT- or Flate-encoded) that a viewer may show in a
    /// thumbnail panel instead of rendering the full page. excise parses and
    /// preserves this stream on save but does not decode/render it — a thumbnail
    /// strip should fall back to the renderer when this is null (issue #331).
    /// </summary>
    public PdfStream? ThumbnailStream => _pageDict.ResolveStream(_document, "Thumb");

    /// <summary>
    /// Get the page resources dictionary.
    /// </summary>
    public PdfDictionary? Resources => GetInheritedDictionary("Resources");

    /// <summary>
    /// Gets a graphics context for drawing on this page.
    /// </summary>
    public PdfGraphics GetGraphics()
    {
        // Return a fresh graphics context each call. Caching a single
        // instance bit us when callers used `using var g = …` — once
        // disposed, subsequent calls handed back the same dead instance.
        return new PdfGraphics(this);
    }

    /// <summary>
    /// Get a font from the page resources.
    /// </summary>
    public PdfDictionary? GetFont(string fontName)
    {
        // /Font is often an indirect reference (most browsers/Word/WeasyPrint
        // emit `/Font N 0 R`), and Resources is sometimes one too. Resolve
        // both, otherwise the font lookup silently misses and the renderer
        // falls back to a default fallback typeface.
        var fontsObj = Resources?.GetOptional("Font");
        if (fontsObj == null) return null;
        var fonts = _document.Resolve(fontsObj) as PdfDictionary;
        if (fonts == null) return null;

        var fontObj = fonts.GetOptional(fontName);
        if (fontObj == null)
            return null;

        return _document.Resolve(fontObj) as PdfDictionary;
    }

    /// <summary>
    /// Get all fonts used on this page.
    /// </summary>
    public IEnumerable<(string Name, PdfDictionary Font)> GetFonts()
    {
        var fonts = Resources?.ResolveDictionary(_document, "Font");
        if (fonts == null)
            yield break;

        foreach (var kvp in fonts)
        {
            var fontDict = _document.Resolve(kvp.Value) as PdfDictionary;
            if (fontDict != null)
            {
                yield return (kvp.Key.Value, fontDict);
            }
        }
    }

    /// <summary>
    /// Adds a font to the page resources if not already present.
    /// Returns the font resource name (e.g., "F1", "F2").
    /// </summary>
    public string AddFont(PdfFont font)
    {
        // Get or create Resources dictionary
        var resources = EnsureResources();

        // Get or create Font dictionary within Resources
        if (resources.ResolveDictionary(_document, "Font") is not { } fontDict)
        {
            fontDict = new PdfDictionary();
            resources["Font"] = fontDict;
        }

        // #1445: an embedded font this document has already built (on any page)
        // is shared by reference rather than built again. Reused only while the
        // reference still resolves to a font dictionary.
        var fontProgramIdentity = font.PreferIndirectFontDictionary ? font.FontProgramIdentity : null;
        PdfReference? sharedFont = null;
        if (fontProgramIdentity != null
            && _document.TryGetEmbeddedFontObject(fontProgramIdentity, out var cachedFont)
            && _document.Resolve(cachedFont) is PdfDictionary)
        {
            sharedFont = cachedFont;
        }

        // A standard font is reused only under the same /Encoding: EncodeString writes WinAnsi bytes,
        // which a same-named page font with another encoding would draw as different glyphs.
        var wantedEncoding = font.IsStandard14 ? font.CreateFontDictionary().ResolveName(_document, "Encoding") : null;

        // Check if this font is already registered by base font name
        foreach (var kvp in fontDict)
        {
            if (sharedFont != null && kvp.Value is PdfReference existingRef
                && existingRef.ObjectNum == sharedFont.ObjectNum
                && existingRef.Generation == sharedFont.Generation)
            {
                return kvp.Key.Value;
            }

            var existingFont = _document.Resolve(kvp.Value) as PdfDictionary;
            if (existingFont != null)
            {
                var existingBaseFont = existingFont.ResolveName(_document, "BaseFont");
                if (fontProgramIdentity == null
                    // An embedded font of that name may hold only the letters the page itself uses (#2757).
                    && ((existingBaseFont == font.BaseFont && !(font.IsStandard14 && existingFont.ContainsKey("FontDescriptor")))
                        || (font.IsStandard14 && existingBaseFont?.StartsWith("EXCISE+", StringComparison.Ordinal) == true
                            && existingBaseFont == PdfAUpkeep.EmbeddedNameOf(font.BaseFont)))
                    && (!font.IsStandard14 || existingFont.ResolveName(_document, "Encoding") == wantedEncoding))
                {
                    return kvp.Key.Value; // Return existing name
                }
            }
        }

        // Find next available font name
        var fontName = font.Name;
        int counter = 1;
        while (fontDict.ContainsKey(fontName))
        {
            fontName = $"F{counter++}";
        }

        if (sharedFont != null)
        {
            fontDict[fontName] = sharedFont;
            return fontName;
        }

        // Add the font dictionary (embedded fonts register their own indirect
        // stream objects in the document and return a Type0 dictionary).
        var builtFont = font.BuildFontDictionary(_document);
        if (font.IsStandard14)
            PdfAUpkeep.FontAdded(_document, builtFont);
        if (font.PreferIndirectFontDictionary)
        {
            var reference = _document.AddIndirectObject(builtFont);
            fontDict[fontName] = reference;
            if (fontProgramIdentity != null)
                _document.RememberEmbeddedFontObject(fontProgramIdentity, reference);
        }
        else
        {
            fontDict[fontName] = builtFont;
        }

        return fontName;
    }

    /// <summary>
    /// Name of a page <c>/Font</c> entry for a font the document already holds, added when the page has none.
    /// </summary>
    internal string AddFontResource(PdfObject font)
    {
        var resources = EnsureResources();
        var fonts = resources.ResolveDictionary(_document, "Font");
        if (fonts == null)
        {
            fonts = new PdfDictionary();
            resources["Font"] = fonts;
        }
        foreach (var (name, value) in fonts)
        {
            if (value.Equals(font))
                return name.Value;
        }
        int n = 1;
        while (fonts.ContainsKey($"F{n}"))
            n++;
        fonts[$"F{n}"] = font;
        return $"F{n}";
    }

    /// <summary>
    /// Name of a page ExtGState that sets exactly the given stroking (<c>/CA</c>) and
    /// non-stroking (<c>/ca</c>) alpha (<c>null</c> omits that key), reusing an equal
    /// entry already on the page so a value is written once per page, not per draw.
    /// </summary>
    internal string AddOpacityState(double? strokeAlpha, double? fillAlpha)
    {
        var resources = EnsureResources();
        var states = resources.ResolveDictionary(_document, "ExtGState");
        if (states == null)
        {
            states = new PdfDictionary();
            resources["ExtGState"] = states;
        }

        foreach (var kvp in states)
        {
            if (_document.Resolve(kvp.Value) is PdfDictionary existing
                && existing.Keys.All(k => k.Value is "Type" or "CA" or "ca")
                && HasAlpha(existing, "CA", strokeAlpha)
                && HasAlpha(existing, "ca", fillAlpha))
            {
                return kvp.Key.Value;
            }
        }

        var state = new PdfDictionary();
        if (strokeAlpha is { } stroke)
            state.SetNumber("CA", stroke);
        if (fillAlpha is { } fill)
            state.SetNumber("ca", fill);

        int n = 1;
        while (states.ContainsKey($"GS{n}"))
            n++;
        states[$"GS{n}"] = state;
        return $"GS{n}";

        bool HasAlpha(PdfDictionary state, string key, double? alpha) =>
            alpha is { } a
                ? state.GetOptional(key) is { } value && _document.Resolve(value).TryGetNumber(out var n) && n == a
                : !state.ContainsKey(key);
    }

    /// <summary>
    /// Name of a page <c>/XObject</c> holding <paramref name="image"/>: the document's one
    /// XObject for an equal image, under the name this page already gives it, else added as
    /// <c>Im{n}</c> (the first name not already in use).
    /// </summary>
    internal string AddImage(PdfImage image) => AddImageResource(_document.GetOrAddDrawnImage(image));

    /// <summary><see cref="AddImage"/> for an image the document already holds.</summary>
    internal string AddImageResource(PdfReference reference)
    {
        var xobjects = Resources?.ResolveDictionary(_document, "XObject");
        if (xobjects == null)
        {
            xobjects = new PdfDictionary();
            EnsureResources()["XObject"] = xobjects;
        }
        foreach (var (name, value) in xobjects)
            if (value is PdfReference existing && existing == reference)
                return name.Value;
        int n = 1;
        while (xobjects.ContainsKey($"Im{n}"))
            n++;
        xobjects[$"Im{n}"] = reference;
        return $"Im{n}";
    }

    /// <summary>
    /// Ensures the page has a Resources dictionary, creating one if needed.
    /// </summary>
    internal PdfDictionary EnsureResources()
    {
        var resources = Resources;
        if (resources != null)
            return resources;

        // Create a new Resources dictionary
        resources = new PdfDictionary();
        _pageDict["Resources"] = resources;
        return resources;
    }

    /// <summary>
    /// Get an XObject (form or image) from the page resources.
    /// </summary>
    public PdfObject? GetXObject(string name) => GetXObject(name, null);

    /// <summary>
    /// Get an XObject, consulting <paramref name="preferredResources"/> before
    /// the page's — §8.10.1: a form XObject carries its own <c>/Resources</c>,
    /// and a <c>Do</c> INSIDE a form resolves against those first.
    ///
    /// <para>⚠️ #1666. Every caller used the page-only lookup, so a form-in-form
    /// whose child is named only in the wrapper's resources — which is where the
    /// spec puts it — was never resolved, and a covering box inside it was not a
    /// mark. Measured on identical bytes at identical nesting: child in the form
    /// only, not found; child also on the page, found. Not a depth limit.</para>
    ///
    /// <para>Falling back to the page is deliberate and also §8.10.1: a form may
    /// omit <c>/Resources</c> and inherit the page's.</para>
    /// </summary>
    /// <param name="containingStream">
    /// The form XObject whose content stream holds this <c>Do</c>, or null at
    /// page level. Its <c>/Resources</c> are resolved here rather than by the
    /// caller, so every caller gets the same §8.10.1 order.
    /// </param>
    public PdfObject? GetXObject(string name, PdfDictionary? containingStream)
    {
        var formResources = containingStream?.ResolveDictionary(_document, "Resources");
        var scoped = formResources?.ResolveDictionary(_document, "XObject");
        if (scoped?.GetOptional(name) is { } inner)
            return _document.Resolve(inner);

        var xobjects = Resources?.ResolveDictionary(_document, "XObject");
        if (xobjects == null)
            return null;

        var obj = xobjects.GetOptional(name);
        return obj != null ? _document.Resolve(obj) : null;
    }

    /// <summary>
    /// Get a graphics state from the page resources.
    /// </summary>
    public PdfDictionary? GetExtGState(string name)
    {
        var extGState = Resources?.ResolveDictionary(_document, "ExtGState");
        if (extGState == null)
            return null;

        var obj = extGState.GetOptional(name);
        return obj != null ? _document.Resolve(obj) as PdfDictionary : null;
    }

    /// <summary>
    /// Get a shading dictionary from the page resources.
    /// </summary>
    public PdfDictionary? GetShading(string name)
    {
        var shadings = Resources?.ResolveDictionary(_document, "Shading");
        if (shadings == null)
            return null;

        var obj = shadings.GetOptional(name);
        return obj != null ? _document.Resolve(obj) as PdfDictionary : null;
    }

    /// <summary>
    /// Get a color space object from the page resources.
    /// Returns the raw PdfObject (name or array) for parsing into PdfColorSpace.
    /// </summary>
    public PdfObject? GetColorSpaceObject(string name)
    {
        var colorSpaces = Resources?.ResolveDictionary(_document, "ColorSpace");
        if (colorSpaces == null)
            return null;

        var obj = colorSpaces.GetOptional(name);
        return obj != null ? _document.Resolve(obj) : null;
    }

    #region Inherited Properties

    /// <summary>The page attributes ISO 32000-2 §7.7.3.4 lets a /Pages ancestor supply.</summary>
    internal static readonly string[] InheritableKeys = ["Resources", "MediaBox", "CropBox", "Rotate"];

    /// <summary>
    /// The raw value (reference or inline) of <paramref name="key"/> from the
    /// nearest node on the page's own dictionary or its ancestors that carries
    /// it. Raw so an indirect /Resources stays shared when a caller copies it
    /// (cloner memo, flattening) instead of being duplicated.
    /// </summary>
    internal PdfObject? GetInheritedRaw(string key)
    {
        foreach (var node in SelfAndAncestors())
        {
            if (node.GetOptional(key) is { } value)
                return value;
        }
        return null;
    }

    private int GetInheritedInt(string key, int defaultValue)
        => GetInheritedRaw(key) is { } value && Document.Resolve(value).TryGetNumber(out var n) ? (int)n : defaultValue;

    /// <summary>
    /// The page dictionary, then each /Parent up the page tree, never revisiting a node.
    /// </summary>
    /// <remarks>
    /// A /Parent chain is attacker-controlled data and is not guaranteed to be
    /// acyclic. Without this guard a node whose /Parent points at itself makes
    /// every inherited-attribute lookup spin forever — pdfium's
    /// bug_517126568.pdf is 577 bytes, draws one blue rectangle, and cost
    /// excise over 120 seconds of CPU while pdftocairo and Ghostscript both
    /// render it immediately (#881).
    ///
    /// That is a denial-of-service primitive for a tool whose entire input is
    /// documents someone else produced, and the file does not even look
    /// malformed. Descent through /Kids already had cycle detection; the
    /// ascent through /Parent did not. A repeated node ends the walk as though
    /// the tree ended, which yields the same answer an acyclic tree would for
    /// an absent key.
    /// </remarks>
    private IEnumerable<PdfDictionary> SelfAndAncestors()
    {
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var node = _pageDict;
        while (node != null && visited.Add(node))
        {
            yield return node;
            var parentRef = node.GetReferenceOrNull("Parent");
            node = parentRef == null ? null : _document.GetObject(parentRef) as PdfDictionary;
        }
    }

    private PdfDictionary? GetInheritedDictionary(string key)
    {
        foreach (var node in SelfAndAncestors())
        {
            if (node.ResolveDictionary(_document, key) is { } dict)
                return dict;
        }
        return null;
    }

    private PdfRectangle? GetInheritedRectangle(string key)
    {
        foreach (var node in SelfAndAncestors())
        {
            if (GetRectangleFromDict(node, key) is { } rect)
                return rect;
        }
        return null;
    }

    /// <summary>
    /// Get a rectangle from this page's dictionary (non-inherited).
    /// </summary>
    private PdfRectangle? GetRectangle(string key)
    {
        return GetRectangleFromDict(_pageDict, key);
    }

    /// <summary>
    /// Get a rectangle from a dictionary.
    /// </summary>
    private PdfRectangle? GetRectangleFromDict(PdfDictionary dict, string key)
    {
        var obj = dict.GetOptional(key);
        if (obj == null)
            return null;

        var resolved = _document.Resolve(obj);
        if (resolved is not PdfArray arr || arr.Count != 4)
            return null;

        Span<double> sides = stackalloc double[4];
        for (int i = 0; i < sides.Length; i++)
        {
            // A side may be an indirect reference. One that is not a number makes
            // the box unusable, like an array of the wrong length.
            if (!_document.Resolve(arr[i]).TryGetNumber(out sides[i]))
                return null;
        }

        return new PdfRectangle(sides[0], sides[1], sides[2], sides[3]);
    }

    #endregion

    /// <inheritdoc />
    public override string ToString() => $"Page {PageNumber} ({Width}x{Height} pts)";
}

/// <summary>
/// A recoverable problem encountered while assembling page content streams for
/// best-effort viewing. Strict editing/redaction paths still reject these cases.
/// </summary>
internal readonly record struct ContentStreamReadWarning(
    string Code,
    string Message,
    int ObjectNumber,
    int GenerationNumber,
    string? Detail = null)
{
    public const string ImageOnlyFilterInContentStreamCode = "IMAGE_ONLY_FILTER_IN_CONTENT_STREAM";
    public const string UndecodedFilteredContentStreamCode = "UNDECODED_FILTERED_CONTENT_STREAM";
    public const string TooMuchContentCode = "TOO_MUCH_CONTENT";

    internal static ContentStreamReadWarning ImageOnlyFilter(
        int objectNumber,
        int generationNumber,
        string filter)
        => new(
            ImageOnlyFilterInContentStreamCode,
            $"Page content stream {FormatObjectId(objectNumber, generationNumber)} uses /{filter}; PDF restricts JBIG2Decode to image XObjects, so the stream was skipped for best-effort rendering.",
            objectNumber,
            generationNumber,
            filter);

    internal static ContentStreamReadWarning UndecodedFilter(
        int objectNumber,
        int generationNumber,
        IReadOnlyList<string> filters,
        string? reason = null)
    {
        var detail = filters.Count == 0 ? null : string.Join(",", filters);
        return new(
            UndecodedFilteredContentStreamCode,
            $"Page content stream {FormatObjectId(objectNumber, generationNumber)} was filtered but not decoded" +
            (reason is null ? "" : $" ({reason})") +
            ", so it was skipped for best-effort rendering.",
            objectNumber,
            generationNumber,
            detail);
    }

    internal static ContentStreamReadWarning TooMuchContent(int objectNumber, int generationNumber)
        => new(
            TooMuchContentCode,
            $"The page's content is over the {Excise.Objects.Filters.StreamDecodeLimits.MaxDecompressedBytes:N0}-byte limit from stream {FormatObjectId(objectNumber, generationNumber)} on; the rest was skipped for best-effort rendering.",
            objectNumber,
            generationNumber);

    public override string ToString()
        => string.IsNullOrWhiteSpace(Detail) ? $"{Code}: {Message}" : $"{Code}: {Message} ({Detail})";

    private static string FormatObjectId(int objectNumber, int generationNumber)
        => objectNumber > 0 ? $"{objectNumber} {generationNumber} R" : "(direct)";
}
