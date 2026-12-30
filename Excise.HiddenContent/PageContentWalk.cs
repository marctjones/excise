using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// Walks what one page draws, in drawing order, and works out which of it does not show (#2687, #2697): a sink
/// on <see cref="ContentStreamWalker"/>, so form XObjects, clipping, transparency and layers are read as the
/// renderer and text extraction read them.
/// </summary>
/// <remarks>
/// <para>A glyph is judged at five points of its cell. It is covered when most of them, the middle one among
/// them, lie under something opaque drawn later; it is in the background's colour when the last thing drawn
/// under it, or the paper, has nearly its colour.</para>
/// <para>Coverage, background colour, outside content and form descent stay on this sink: each is decided
/// from the same drawing-order lists of glyphs and shapes, and a form is how nested drawing enters that
/// order. The remaining file is still that one walk. Colour conversion is <see cref="WalkColour"/>; the
/// audit records are <see cref="HiddenTextAudit"/>; annotation appearances are
/// <see cref="HiddenAnnotationWalk"/>; grouping judged glyphs into blocks is
/// <see cref="HiddenTextCollector"/>.</para>
/// <para>Where the colour behind text is not known, on a picture, a pattern or a blend, the text counts as
/// visible. Text in tiling patterns, soft masks and Type 3 glyph procedures is not judged;
/// <see cref="HasUncheckedDrawing"/> says that there is some.</para>
/// </remarks>
internal sealed class PageContentWalk
{
    /// <summary>
    /// RGB distance below which text cannot be told from its background.
    /// One value for this walk and for <see cref="Excise.HiddenContent.HiddenTextDetector"/>.
    /// </summary>
    internal const double SameColorDistance = Excise.HiddenContent.HiddenTextDetector.SameColorDistance;

    /// <summary>Points. A thinner shape is a rule or an underline: it neither covers text nor lies behind it.</summary>
    private const double MinShapeSize = 3;

    /// <summary>Points. Text smaller than this in both directions draws nothing anyone can see.</summary>
    private const double MinGlyphSize = 0.1;

    private const int MaxFormDepth = 32;

    /// <summary>Forms that draw forms multiply. No real page comes near this.</summary>
    private const int MaxFormRuns = 50_000;

    private const double GridCell = 24;

    private static readonly FillColour Paper = new(1, 1, 1);

    internal PdfDocument Document => _document;
    internal PdfPage Page => _page;
    internal HiddenLayers Layers => _layers;
    internal CancellationToken CancellationToken => _cancellationToken;
    internal PdfRectangle Visible => _visible;
    internal ContentStreamWalker.FontCache Fonts => _fonts;
    internal ContentStreamWalker Walker { get => _walker; set => _walker = value; }
    internal IReadOnlyList<PdfRectangle> Pictures => _pictures;
    internal string? Annotation { get => _annotation; set => _annotation = value; }

    private readonly PdfDocument _document;
    private readonly PdfPage _page;
    private readonly HiddenLayers _layers;
    private readonly CancellationToken _cancellationToken;
    private readonly PdfRectangle _visible;
    private readonly ContentStreamWalker.FontCache _fonts;
    private ContentStreamWalker _walker; // the page's, then the annotations'
    private readonly WalkColour _colour;

    internal enum GlyphState { Visible, Covered, BackgroundColored, Invisible, Clipped }

    internal sealed class Glyph
    {
        public required string Text { get; init; }
        public required PdfRectangle Cell { get; init; }
        public bool SpaceBefore { get; init; }
        public GlyphState State { get; set; }
        public PageShape? Cover { get; set; }
        public bool IsScanText { get; set; }

        /// <summary>Scan text where the page shows nothing.</summary>
        public bool IsOnBlank { get; set; }
        public FillColour Fill { get; init; }
        public int DrawnBeforeOrder { get; init; }
        public int TextRenderMode { get; init; }

        /// <summary>Where it is in the content, when that is asked for.</summary>
        public GlyphMark? Mark { get; set; }
    }

    internal readonly List<Glyph> Glyphs = [];
    private readonly Dictionary<(int, int), List<Glyph>> _uncovered = [];
    private bool _spacePending;

    // Text in the background's colour. Blending over it can bring it out.
    private readonly List<Glyph> _matching = [];

    // Text that only sets a clip (render mode 7) shows through whatever is painted until the Q that ends it.
    private readonly List<(Glyph Glyph, int Depth)> _clippingText = [];

    private int _order;
    internal readonly List<PageShape> Shapes = [];
    private readonly Dictionary<FillColour, List<PageShape>> _shapesByColor = [];
    private readonly List<PdfRectangle> _pictures = [];

    private readonly Dictionary<ClipSetting, ClipArea> _clips = new(ReferenceEqualityComparer.Instance);
    private ClipArea? _formBox;

    // §14.6 confines marked content to its stream, so a form's EMC cannot close its invoker's layer; MuPDF and
    // Ghostscript keep one stack for everything. Excise shows what the first reading shows (#1899, #2088).
    private readonly List<HiddenLayer?> _marked = [];
    private readonly List<bool> _markedUnscoped = [];
    private int _markedFloor;
    private HiddenLayer? _layer; // the outermost one that is off
    private int _hiddenUnscoped;
    private int _insideHiddenForm;

    private readonly HashSet<PdfStream> _formPath = new(ReferenceEqualityComparer.Instance);
    private int _formRuns;

    // What a transparency group is drawn with, on top of what its content sets.
    private double _groupAlpha = 1;
    private bool _groupBlends;

    // While an annotation's appearance is walked: what to call it. Its own text is not page text.
    private string? _annotation;

    // Where in the content everything was drawn from, for removing it. Null for a scan, which does not ask.
    private readonly ContentMarks? _marks;
    private PdfStream? _form; // null in the page's own content
    private int _operator = -1;
    private readonly List<int> _pathOperators = [];
    private bool _pathClips;
    private bool _pathDone;
    private readonly HiddenContentKind _drawingKind;

    private PageContentWalk(
        PdfPage page, HiddenLayers layers, ContentStreamWalker.FontCache fonts, CancellationToken cancellationToken, ContentMarks? marks)
    {
        _marks = marks;
        _drawingKind = OutsideContent.HasPrintersMargin(page) ? HiddenContentKind.PrinterMarks : HiddenContentKind.DrawingOutsidePage;
        _document = page.Document;
        _page = page;
        _layers = layers;
        _cancellationToken = cancellationToken;
        _visible = page.EffectiveCropBox.Normalize();
        _fonts = fonts;
        _colour = new WalkColour(page.Document);
        _unchecked = new UncheckedTextFinder(page, fonts, MaxFormDepth, cancellationToken);
        _walker = new ContentStreamWalker(page.GetContentStreamBytes(), page, fonts);
        if (page.Resources is { } resources)
            _walker.PushResources(resources);
    }

    /// <summary>Hidden text, in drawing order.</summary>
    public List<HiddenTextBlock> HiddenText { get; } = [];

    /// <summary>
    /// The same visibility answer, as runs the hidden-text audit reports: covered, matching the
    /// background, clipped, or invisible, including a scan's searchable text.
    /// </summary>
    internal List<HiddenTextAuditHit> AuditHits { get; } = [];

    /// <summary>Dark opaque fills that can hide text, in page space.</summary>
    internal List<PdfRectangle> DarkFilledBoxes { get; } = [];

    /// <summary>Readable text sitting on a dark box sized to that text: a redaction that did not take.</summary>
    internal List<HiddenTextAuditHit> FailedRedactions { get; } = [];

    /// <summary>What is printed on dark boxes to say why they are there, such as "(b)(6)" (#3011).</summary>
    internal List<HiddenTextAuditHit> Labels { get; } = [];

    /// <summary>The searchable text of a scan; null when the page is not one.</summary>
    public PdfRectangle? ScanText { get; internal set; }

    /// <summary>The words of <see cref="ScanText"/>.</summary>
    public string? ScanWords { get; internal set; }

    /// <summary>Pictures that would be on the visible page if they were not fully transparent.</summary>
    public List<TransparentPicture> TransparentPictures { get; } = [];

    /// <summary>What Show Extended Layer Content reveals; null for nothing.</summary>
    public PdfRectangle? ExtendedContent { get; private set; }

    public OutsideContent TextOutside { get; } = new();
    public OutsideContent PicturesOutside { get; } = new();
    public OutsideContent DrawingsOutside { get; } = new();
    public string OutsideText => _outsideText.ToString();
    private readonly TextJoiner _outsideText = new();

    /// <summary>Everything the page draws could be read.</summary>
    public bool IsComplete
    {
        get => field && !_unchecked.CouldNotRead;
        private set;
    } = true;

    /// <summary>The page draws text in a tiling pattern, a soft mask or a Type 3 glyph, which this walk does not check (#2740).</summary>
    public bool HasUncheckedDrawing => _unchecked.Found;

    private readonly UncheckedTextFinder _unchecked;

    public static PageContentWalk Run(
        PdfPage page, IReadOnlyList<PdfAnnotation> annotations, HiddenLayers layers,
        ContentStreamWalker.FontCache fonts, CancellationToken cancellationToken, ContentMarks? marks = null, DrawPage? drawPage = null)
    {
        var walk = new PageContentWalk(page, layers, fonts, cancellationToken, marks);
        var sink = new Sink(walk);
        walk._walker.Walk(ref sink, cancellationToken);
        HiddenAnnotationWalk.Walk(walk, annotations);
        HiddenTextCollector.Collect(walk, drawPage);
        walk.CollectAudit();
        marks?.EndPage();
        return walk;
    }

    private readonly struct Sink(PageContentWalk owner) : IContentStreamSink
    {
        public void OnOperator(string name, List<PdfObject> operands) => owner.OnOperator(name, operands);
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData)
        {
            owner._operator++;
            owner.AddPicture(imageParams, isInline: true, "inline image");
        }
        public void OnGlyph(in WalkedGlyph glyph) => owner.AddGlyph(in glyph);
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }

    // ── Operators ─────────────────────────────────────────────────────────

    private void OnOperator(string name, List<PdfObject> operands)
    {
        _operator++;
        if (_marks != null)
            FollowPath(name);
        switch (name)
        {
            case "f" or "F":
                Fill(evenOdd: false);
                break;
            case "f*":
                Fill(evenOdd: true);
                break;
            case "B" or "b":
                Fill(evenOdd: false);
                Stroke(close: name == "b");
                break;
            case "B*" or "b*":
                Fill(evenOdd: true);
                Stroke(close: name == "b*");
                break;
            case "S" or "s":
                Stroke(close: name == "s");
                break;
            case "sh":
                AddShading();
                break;
            case "Do":
                if (operands is [.., PdfName xobject])
                    Draw(xobject.Value);
                break;
            case "BMC":
                BeginMarked(null);
                break;
            case "BDC":
                BeginMarked(operands is [.., PdfName { Value: "OC" }, var property] ? _layers.Find(LayerEntry(property)) : null);
                break;
            case "EMC":
                EndMarked();
                break;
            case "Q" when _clippingText.Count > 0:
                EndClippingText(_walker.GraphicsStateDepth);
                break;
        }
    }

    /// <summary>Which operators make up the path that is being drawn, and whether it is also a clip.</summary>
    private void FollowPath(string name)
    {
        switch (name)
        {
            case "m" or "l" or "c" or "v" or "y" or "re" or "h":
                if (_pathOperators.Count == 0 || _pathDone)
                {
                    _pathOperators.Clear();
                    (_pathClips, _pathDone) = (false, false);
                }
                _pathOperators.Add(_operator);
                break;
            case "W" or "W*":
                _pathClips = true;
                break;
            case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                _pathDone = true; // the next construction operator starts another
                break;
        }
    }

    /// <summary>Notes, for removing it, whether what the current operator paints shows.</summary>
    private void MarkPaint(HiddenContentKind? kind, bool isPath)
    {
        if (_annotation == null)
            _marks?.AddPaint(_form, _operator, kind, isPath ? _pathOperators : [], isPath && _pathClips);
    }

    private HiddenContentKind LayerKind(HiddenLayer layer) =>
        _hiddenUnscoped == 0 && _insideHiddenForm == 0 ? HiddenContentKind.ExtendedLayerContent
        : layer.Prints ? HiddenContentKind.LayerOnlyPrinted : HiddenContentKind.LayerNotShown;

    /// <summary>The <c>/OC</c> entry, unresolved, that a BDC names in <c>/Properties</c> or holds itself.</summary>
    private PdfObject? LayerEntry(PdfObject property)
    {
        if (property is not PdfName name)
            return property;
        foreach (var resources in _walker.ActiveResources)
            if (resources.ResolveDictionary(_document, "Properties") is { } properties
                && properties.GetOptional(name.Value) is { } entry)
                return entry;
        return null;
    }

    private void BeginMarked(HiddenLayer? layer)
    {
        _marked.Add(layer);
        _markedUnscoped.Add(layer != null);
        _layer ??= layer;
        if (layer != null)
            _hiddenUnscoped++;
    }

    private void EndMarked()
    {
        if (_markedUnscoped.Count > 0)
        {
            if (_markedUnscoped[^1])
                _hiddenUnscoped--;
            _markedUnscoped.RemoveAt(_markedUnscoped.Count - 1);
        }
        if (_marked.Count > _markedFloor)
            TrimMarked(_marked.Count - 1);
    }

    internal void TrimMarked(int count)
    {
        var hadLayer = false;
        while (_marked.Count > count)
        {
            hadLayer |= _marked[^1] != null;
            _marked.RemoveAt(_marked.Count - 1);
        }
        if (hadLayer)
            _layer = _marked.Find(l => l != null);
    }

    /// <summary>Notes something drawn in a layer that is off. False when it is not in one.</summary>
    private bool AddToLayer(PdfRectangle area)
    {
        if (_layer is not { } layer)
            return false;
        layer.Places.Add(_page.PageNumber, area);
        if (_hiddenUnscoped == 0 && _insideHiddenForm == 0)
            ExtendedContent = ExtendedContent is { } sofar ? PlaceList.Union(sofar, area) : area;
        return true;
    }

    private void EndClippingText(int depth) => _clippingText.RemoveAll(t => t.Depth >= depth);

    // ── Forms and pictures ────────────────────────────────────────────────

    private void Draw(string name)
    {
        if (_walker.ResolveXObject(name) is not PdfStream stream)
            return;
        var subtype = stream.ResolveName(Document, "Subtype");
        if (subtype is not ("Form" or "Image"))
            return;

        var off = _layers.Find(stream.GetOptional("OC"));
        var outer = _layer;
        _layer ??= off;
        if (off != null)
            _insideHiddenForm++;
        try
        {
            if (subtype == "Image")
                AddPicture(stream, isInline: false, $"image /{name}");
            else
                RunForm(stream, Matrix(stream), fromIdentity: false);
        }
        finally
        {
            _layer = outer;
            if (off != null)
                _insideHiddenForm--;
        }
    }

    private double[]? Matrix(PdfStream form) =>
        form.ResolveArray(_document, "Matrix").TryGetNumbers(_document, 6, out var m) ? m : null;

    internal void RunForm(PdfStream form, double[]? matrix, bool fromIdentity)
    {
        if (_formPath.Contains(form))
            return; // a form that draws itself draws nothing more
        if (_formPath.Count >= MaxFormDepth || ++_formRuns > MaxFormRuns || (form.IsFiltered && !form.TryEnsureDecoded()))
        {
            IsComplete = false;
            if (_marks != null)
                _marks.SawEveryForm = false;
            return;
        }

        var (savedBox, savedAlpha, savedBlends, savedFloor) = (_formBox, _groupAlpha, _groupBlends, _markedFloor);
        var (savedForm, savedOperator) = (_form, _operator);
        (_form, _operator) = (form, -1);
        if (form.ResolveArray(_document, "BBox").TryGetNumbers(_document, 4, out var box))
        {
            var ctm = fromIdentity ? ContentTransform.Identity : _walker.Ctm;
            if (matrix != null)
                ctm = new ContentTransform(matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5]).Multiply(ctm);
            _formBox = new ClipArea(PagePath.Quad(new PdfRectangle(box[0], box[1], box[2], box[3]), ctm), _formBox);
        }
        if (form.ContainsKey("Group") && !fromIdentity)
        {
            _groupAlpha *= _walker.FillAlpha;
            _groupBlends |= _walker.BlendMode != "Normal" || _walker.SoftMask != null;
        }

        _formPath.Add(form);
        _markedFloor = _marked.Count;
        try
        {
            var resources = form.ResolveDictionary(_document, "Resources");
            var sink = new Sink(this);
            _walker.RunNested(form.DecodedData, resources, matrix, fromIdentity, ref sink);
        }
        finally
        {
            TrimMarked(_markedFloor);
            EndClippingText(_walker.GraphicsStateDepth + 1);
            _formPath.Remove(form);
            (_formBox, _groupAlpha, _groupBlends, _markedFloor) = (savedBox, savedAlpha, savedBlends, savedFloor);
            (_form, _operator) = (savedForm, savedOperator);
            _pathOperators.Clear(); // §8.10.1: a form is drawn between paths
        }
    }

    private void AddPicture(PdfDictionary image, bool isInline, string auditName)
    {
        var path = PagePath.Quad(new PdfRectangle(0, 0, 1, 1), _walker.Ctm);
        if (_walker.FillAlpha * _groupAlpha <= 0.01 || PictureTransparency.IsMaskedAway(_document, image) == true)
        {
            if (_annotation == null && AreaOf(path, Clip()) is { } area
                && IsOnPage(area, HiddenContentKind.TransparentPicture, HiddenContentKind.PictureOutsidePage, PicturesOutside, isWhite: false, isPath: false))
                TransparentPictures.Add(TransparentPicture.From(_document, image, isInline, area));
            return;
        }
        if (Paint(path, null, hides: PictureTransparency.IsOpaque(_document, image) && IsPlain(_walker.FillAlpha), _walker.FillAlpha,
                Messages.APicture, PicturesOutside, isPicture: true, isPath: false, auditName: auditName))
            _pictures.Add(Intersect(path.Bounds, _visible));
    }

    // ── Painting ──────────────────────────────────────────────────────────

    private void Fill(bool evenOdd)
    {
        var path = _walker.CurrentPath;
        if (path.IsEmpty || PagePath.Create(path.Verbs, path.Points, _walker.Ctm, evenOdd) is not { } shape)
            return;
        PaintPath(shape, _colour.Fill(_walker), _walker.FillAlpha, isPattern: _walker.FillPatternName != null);
    }

    private void Stroke(bool close)
    {
        var path = _walker.CurrentPath;
        if (path.IsEmpty)
            return;
        var verbs = close ? [.. path.Verbs, PathVerb.Close] : path.Verbs;
        if (PagePath.Create(verbs, path.Points, _walker.Ctm, false, _walker.LineWidth) is not { } shape)
            return;
        // A dashed line leaves gaps.
        PaintPath(shape, _walker.Dash.Array is { Length: > 0 } ? null : _colour.Stroke(_walker), _walker.StrokeAlpha,
            isPattern: _walker.StrokePatternName != null);
    }

    private void PaintPath(PagePath path, FillColour? color, double alpha, bool isPattern)
    {
        if (color is { } plain && !isPattern)
        {
            // Black multiplied with anything is black.
            var blackensAll = _walker.BlendMode is "Multiply" or "Darken" && !_groupBlends && _walker.SoftMask == null
                && alpha * _groupAlpha >= 0.99 && plain.IsDark(0.05);
            var isPlain = blackensAll || IsPlain(alpha);
            var hides = isPlain || IsAlmostPlain(alpha);
            Paint(path, hides ? plain : null, hides, alpha, plain.IsNearlyWhite ? Messages.AWhiteShape
                : plain.Describe() == "black" ? Messages.ABlackShape : Messages.AColoredShape, DrawingsOutside, isColorExact: isPlain);
        }
        else
        {
            Paint(path, null, hides: false, alpha, Messages.AShape, DrawingsOutside);
        }
    }

    private void AddShading()
    {
        // §8.7.4.2: sh paints the current clipping area.
        var area = Clip() is { } clip ? Intersect(clip.Bounds, _visible) : _visible;
        if (_formBox != null)
            area = Intersect(area, _formBox.Bounds);
        if (area.Right > area.Left && area.Top > area.Bottom)
            Paint(PagePath.Rectangle(area), null, hides: false, _walker.FillAlpha, Messages.AShape, DrawingsOutside, isPath: false);
    }

    /// <summary>Drawn at full strength: nothing below it shows.</summary>
    private bool IsPlain(double alpha) => alpha * _groupAlpha >= 0.99 && PaintsOver;

    /// <summary>Slightly see-through: even black on white below it differs too little to be read.</summary>
    private bool IsAlmostPlain(double alpha) =>
        (1 - alpha * _groupAlpha) * FillColour.Distance(new FillColour(0, 0, 0), Paper) < SameColorDistance && PaintsOver;

    /// <summary>No blend or mask changes what is painted.</summary>
    private bool PaintsOver => !_groupBlends && _walker.SoftMask == null && _walker.BlendMode is "Normal" or "Compatible";

    /// <returns>True when it was painted on the visible page.</returns>
    private bool Paint(PagePath path, FillColour? color, bool hides, double alpha, string name, OutsideContent outside,
        bool isPicture = false, bool isPath = true, string? auditName = null, bool isColorExact = true)
    {
        if (alpha * _groupAlpha <= 0.01)
            return false;
        _unchecked.Painted(_walker, usesColors: !isPicture);
        var clip = Clip();
        if (AreaOf(path, clip) is not { } area)
            return false; // clipped away

        if (_annotation != null)
        {
            if (_layer != null)
                return false;
        }
        else if (!IsOnPage(area, null, isPicture ? HiddenContentKind.PictureOutsidePage : _drawingKind, outside, color?.IsNearlyWhite == true, isPath))
        {
            return false;
        }
        if (_annotation == null && _clippingText.Count > 0 && color?.IsNearlyWhite != true)
        {
            foreach (var (glyph, _) in _clippingText)
                if (IsColored(glyph.Cell, path))
                    glyph.State = GlyphState.Visible;
            return true; // it fills letters, not its own area
        }
        if (area.Width < MinShapeSize || area.Height < MinShapeSize || path.StrokeWidth is > 0 and < MinShapeSize)
            return !IsOutside(area);

        var shape = new PageShape(_order++, path, clip, _formBox, color, hides, _annotation ?? name, isPicture, auditName);
        Shapes.Add(shape);
        if (color is { } known && isColorExact)
        {
            if (!_shapesByColor.TryGetValue(known, out var same))
                _shapesByColor[known] = same = [];
            same.Add(shape);
        }
        if (hides)
            Cover(shape, area);
        if (_matching.Count > 0 && (_groupBlends || _walker.SoftMask != null || _walker.BlendMode is not ("Normal" or "Compatible")))
            BringOut(shape);
        return true;
    }

    /// <summary>The bounds of what clipping leaves of a path; null for nothing.</summary>
    private PdfRectangle? AreaOf(PagePath path, ClipArea? clip)
    {
        var area = clip == null ? path.Bounds : Intersect(path.Bounds, clip.Bounds);
        if (_formBox != null)
            area = Intersect(area, _formBox.Bounds);
        return area.Right < area.Left || area.Top < area.Bottom ? null : area;
    }

    /// <summary>Notes what is painted: in a layer that is off, outside the page, or else on it as <paramref name="kind"/>.</summary>
    /// <returns>True when it is on the page.</returns>
    private bool IsOnPage(
        PdfRectangle area, HiddenContentKind? kind, HiddenContentKind outsideKind, OutsideContent outside, bool isWhite, bool isPath)
    {
        if (AddToLayer(area))
        {
            MarkPaint(LayerKind(_layer!), isPath);
            return false;
        }
        var isOutside = IsOutside(area);
        MarkPaint(isOutside ? outsideKind : kind, isPath);
        if (isOutside && !isWhite)
            outside.Add(area);
        return !isOutside;
    }

    /// <summary>
    /// A blend works on what is below it, and bare paper is not the same to it as white letters: a gradient
    /// can color the one and leave the other white.
    /// </summary>
    private void BringOut(PageShape shape) => _matching.RemoveAll(glyph =>
    {
        if (!Points(glyph.Cell).Any(p => shape.Contains(p.X, p.Y)))
            return false;
        glyph.State = GlyphState.Visible;
        return true;
    });

    private static bool IsColored(PdfRectangle cell, PagePath path) => Points(cell).Any(p => path.Contains(p.X, p.Y));

    private bool IsOutside(PdfRectangle area) =>
        area.Right <= _visible.Left || area.Left >= _visible.Right || area.Top <= _visible.Bottom || area.Bottom >= _visible.Top;

    private bool IsInside(double x, double y) =>
        x >= _visible.Left && x <= _visible.Right && y >= _visible.Bottom && y <= _visible.Top;

    private ClipArea? Clip() => _walker.Clip is { } setting ? Clip(setting) : null;

    private ClipArea Clip(ClipSetting setting)
    {
        // Oldest first, and not by recursion: a stream can clip any number of times.
        var chain = new Stack<ClipSetting>();
        ClipArea? area = null;
        for (var s = setting; s != null && !_clips.TryGetValue(s, out area); s = s.Previous)
            chain.Push(s);
        while (chain.TryPop(out var next))
            _clips[next] = area = new ClipArea(PagePath.Create(next.Verbs, next.Points, next.Ctm, next.EvenOdd), area);
        return area!;
    }

    private static PdfRectangle Intersect(PdfRectangle a, PdfRectangle b) => new(
        Math.Max(a.Left, b.Left), Math.Max(a.Bottom, b.Bottom), Math.Min(a.Right, b.Right), Math.Min(a.Top, b.Top));

    // ── Text ──────────────────────────────────────────────────────────────

    private void AddGlyph(in WalkedGlyph glyph)
    {
        if (_annotation != null)
            return;
        _unchecked.Shown(_walker, glyph.CharCode);
        if (string.IsNullOrWhiteSpace(glyph.Unicode))
        {
            _marks?.AddGlyph(_form, _operator, in glyph, isSpace: !string.IsNullOrEmpty(glyph.Unicode), kind: null);
            _spacePending = true;
            return;
        }

        var cell = glyph.Cell.Normalize();
        if (AddToLayer(cell))
        {
            _marks?.AddGlyph(_form, _operator, in glyph, isSpace: false, LayerKind(_layer!));
            return;
        }
        var space = _spacePending;
        _spacePending = false;
        if (IsOutside(cell) && !IsInside(cell.Left, cell.Bottom)) // a cell without a size is on the page
        {
            _marks?.AddGlyph(_form, _operator, in glyph, isSpace: false, HiddenContentKind.TextOutsidePage);
            TextOutside.Add(cell);
            _outsideText.Add(glyph.Unicode, cell, space);
            return;
        }

        var added = new Glyph
        {
            Text = glyph.Unicode,
            Cell = cell,
            SpaceBefore = space,
            State = StateOf(in glyph, cell),
            Fill = _colour.Fill(_walker) ?? Paper,
            DrawnBeforeOrder = _order,
            TextRenderMode = glyph.TextRenderMode,
        };
        if (added.State == GlyphState.BackgroundColored && IsOnItself(added))
            added.State = GlyphState.Visible;
        Glyphs.Add(added);
        added.Mark = _marks?.AddGlyph(_form, _operator, in glyph, isSpace: false, kind: null); // Collect says what it is
        if (glyph.TextRenderMode == 7 && added.State == GlyphState.Invisible)
            _clippingText.Add((added, _walker.GraphicsStateDepth));
        if (added.State == GlyphState.BackgroundColored)
        {
            _matching.Add(added);
            if (added.Mark is { } mark)
                mark.PaintsOver = PaintsOverText(cell);
        }
        if (added.State == GlyphState.Visible)
            foreach (var key in Cells(cell))
            {
                if (!_uncovered.TryGetValue(key, out var glyphs))
                    _uncovered[key] = glyphs = [];
                glyphs.Add(added);
            }
    }

    /// <summary>
    /// White letters drawn on wider black ones make outlined text: the same letter in the same place, already visible.
    /// </summary>
    private bool IsOnItself(Glyph glyph)
    {
        var reach = Math.Max(glyph.Cell.Height, 1) * 0.15;
        return Cells(glyph.Cell).Any(key => _uncovered.TryGetValue(key, out var others) && others.Exists(o =>
            o.State == GlyphState.Visible && o.Text == glyph.Text
            && Math.Abs(o.Cell.Left - glyph.Cell.Left) <= reach && Math.Abs(o.Cell.Bottom - glyph.Cell.Bottom) <= reach));
    }

    /// <summary>White letters on white can still wipe out part of the text below them.</summary>
    private bool PaintsOverText(PdfRectangle cell) =>
        Cells(cell).Any(key => _uncovered.TryGetValue(key, out var others) && others.Exists(o => o.State == GlyphState.Visible
            && (Points(cell).Any(p => o.Cell.Contains(p.X, p.Y)) || Points(o.Cell).Any(p => cell.Contains(p.X, p.Y)))));

    private GlyphState StateOf(in WalkedGlyph glyph, PdfRectangle cell)
    {
        // §9.3.6: 3 draws nothing, 7 only clips, 1 and 5 stroke, 2 and 6 fill and stroke.
        var mode = glyph.TextRenderMode;
        var fills = mode is not (1 or 5);
        var strokes = mode is 1 or 2 or 5 or 6;
        if (mode is 3 or 7
            || (cell.Width < MinGlyphSize && cell.Height < MinGlyphSize)
            || ((!fills || _walker.FillAlpha * _groupAlpha <= 0.01) && (!strokes || _walker.StrokeAlpha * _groupAlpha <= 0.01)))
            return GlyphState.Invisible;

        var clip = Clip();
        if (!Points(cell).Append(NearBaseline(in glyph)).Any(p => clip?.Contains(p.X, p.Y) != false && _formBox?.Contains(p.X, p.Y) != false))
            return GlyphState.Clipped;

        // A Type 3 glyph's procedure can set its own colours, and a mask or a blend changes any.
        if (_groupBlends || _walker.SoftMask != null || _walker.BlendMode is not ("Normal" or "Compatible")
            || _walker.CurrentFont?.ResolveName(Document, "Subtype") == "Type3"
            || (fills && _walker.FillPatternName != null) || (strokes && _walker.StrokePatternName != null))
            return GlyphState.Visible;
        var matches = (!fills || (_colour.Fill(_walker) is { } fill && IsColorBehind(fill, cell)))
            && (!strokes || (_colour.Stroke(_walker) is { } stroke && IsColorBehind(stroke, cell)));
        return matches ? GlyphState.BackgroundColored : GlyphState.Visible;
    }

    /// <summary>
    /// A point in the lower half of the letter, whatever height its font claims. Some fonts claim ten times
    /// their own, which puts the middle of the cell far from the letter.
    /// </summary>
    private static (double X, double Y) NearBaseline(in WalkedGlyph glyph)
    {
        var (sin, cos) = Math.SinCos(glyph.BaselineAngle);
        double along = glyph.Width / 2, up = glyph.Width * 0.3;
        return (glyph.X + along * cos - up * sin, glyph.Y + along * sin + up * cos);
    }

    /// <summary>
    /// Whether what lies behind <paramref name="cell"/>, or else the paper, has this colour: at its middle, and at
    /// two more of its points, since a letter that crosses a line of its own colour still shows.
    /// </summary>
    private bool IsColorBehind(FillColour color, PdfRectangle cell)
    {
        var points = Points(cell);
        return IsColorAt(color, points[0].X, points[0].Y)
            && points.Skip(1).Count(p => IsColorAt(color, p.X, p.Y)) >= 2;
    }

    private bool IsColorAt(FillColour color, double x, double y)
    {
        // Most text has the colour of nothing drawn so far, and this ends there. Only when a shape of its
        // colour lies under it is it worth asking what else lies on top of that shape.
        var last = FillColour.Distance(color, Paper) < SameColorDistance ? -1 : (int?)null;
        foreach (var (shapeColor, shapes) in _shapesByColor)
        {
            if (FillColour.Distance(color, shapeColor) >= SameColorDistance)
                continue;
            for (var i = shapes.Count - 1; i >= 0 && !(shapes[i].Order < last); i--)
                if (shapes[i].Contains(x, y))
                {
                    last = shapes[i].Order;
                    break;
                }
        }
        if (last is not { } behind)
            return false;
        for (var i = Shapes.Count - 1; i >= 0 && Shapes[i].Order > behind; i--)
            if (Shapes[i].Contains(x, y))
                return false;
        return true;
    }

    private void Cover(PageShape shape, PdfRectangle area)
    {
        if (_uncovered.Count == 0)
            return;
        foreach (var key in Cells(Intersect(area, _visible)))
        {
            if (!_uncovered.TryGetValue(key, out var glyphs))
                continue;
            for (var i = glyphs.Count - 1; i >= 0; i--)
            {
                var glyph = glyphs[i];
                if (glyph.State == GlyphState.Visible)
                {
                    if (!IsCovered(glyph.Cell, shape))
                        continue;
                    glyph.State = GlyphState.Covered;
                    glyph.Cover = shape;
                }
                glyphs[i] = glyphs[^1]; // covered here, or by way of another cell
                glyphs.RemoveAt(glyphs.Count - 1);
            }
        }
    }

    internal static bool IsCovered(PdfRectangle cell, PageShape shape)
    {
        var points = Points(cell);
        if (!shape.Contains(points[0].X, points[0].Y))
            return false;
        var under = 1;
        for (var i = 1; i < points.Length; i++)
            if (shape.Contains(points[i].X, points[i].Y))
                under++;
        return under >= 3;
    }

    /// <summary>The middle of a glyph's cell, then the middles of its quarters.</summary>
    internal static (double X, double Y)[] Points(PdfRectangle cell)
    {
        double w = cell.Right - cell.Left, h = cell.Top - cell.Bottom;
        return
        [
            (cell.Left + w / 2, cell.Bottom + h / 2),
            (cell.Left + w / 4, cell.Bottom + h / 4),
            (cell.Left + w * 3 / 4, cell.Bottom + h / 4),
            (cell.Left + w / 4, cell.Bottom + h * 3 / 4),
            (cell.Left + w * 3 / 4, cell.Bottom + h * 3 / 4),
        ];
    }

    private IEnumerable<(int, int)> Cells(PdfRectangle area)
    {
        var inside = Intersect(area, _visible);
        int left = (int)(inside.Left / GridCell), right = (int)(inside.Right / GridCell);
        int bottom = (int)(inside.Bottom / GridCell), top = (int)(inside.Top / GridCell);
        for (var x = left; x <= right; x++)
            for (var y = bottom; y <= top; y++)
                yield return (x, y);
    }

    /// <summary>Turns this walk's glyphs and shapes into the audit's records, without a second walk.</summary>
    private void CollectAudit() => HiddenTextAudit.Collect(this);
}
