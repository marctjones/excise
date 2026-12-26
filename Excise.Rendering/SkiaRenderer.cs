using System.Threading;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.ColorSpaces;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Filters;
using Excise.Core.Filters.Jpx;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering.Fonts;
using Excise.Rendering.Paper;
using Excise.Rendering.Transparency;
using SkiaSharp;
using CoreCffParser = Excise.Core.Fonts.CffParser;

namespace Excise.Rendering;

/// <summary>
/// Renders PDF pages to SkiaSharp bitmaps.
/// </summary>
public partial class SkiaRenderer
{
    /// <summary>
    /// #2522: list the installed font families on a background thread, so the
    /// first page with a non-embedded font does not do it inside its render.
    /// Call once at start-up; safe to skip.
    /// </summary>
    public static void WarmInstalledFontFamiliesInBackground()
        => RenderContext.WarmInstalledFontFamiliesInBackground();

    /// <summary>
    /// Render a PDF page to a bitmap with default options (150 DPI).
    /// </summary>
    public SKBitmap RenderPage(PdfPage page)
    {
        return RenderPage(page, new RenderOptions());
    }

    /// <summary>
    /// Render a PDF page to a bitmap with specified options.
    /// </summary>
    public SKBitmap RenderPage(PdfPage page, RenderOptions options)
        => RenderPage(page, options, CancellationToken.None);

    /// <summary>
    /// Render a PDF page to a bitmap, observing a <see cref="CancellationToken"/>.
    /// The token is checked between content-stream operators, so a long render of
    /// a complex or hostile page can be abandoned promptly (companion to the
    /// cancellable parsing added in #346). Throws <see cref="OperationCanceledException"/>
    /// if cancellation is requested.
    /// </summary>
    public SKBitmap RenderPage(PdfPage page, RenderOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.ClipRect.HasValue && options.PixelRect.HasValue)
            throw new ArgumentException("ClipRect and PixelRect cannot be used together.", nameof(options));
        if (options.Turn is not (0 or 90 or 180 or 270))
            throw new ArgumentException("Turn must be 0, 90, 180 or 270.", nameof(options));
        var scale = options.PixelsPerUnit;
        if (!double.IsFinite(scale))
            throw new ArgumentException("The scale must be a finite number.", nameof(options));
        var displayBox = ResolveEffectiveRenderBox(page);
        float s = (float)scale;
        float L = (float)displayBox.Left;
        float B = (float)displayBox.Bottom;
        float R = (float)displayBox.Right;
        float T = (float)displayBox.Top;

        // The page /Rotate entry rotates the page clockwise when displayed.
        // The output bitmap is in *visual* dimensions (W/H swap for 90/270).
        int rot = (page.Rotation + options.Turn) % 360;   // file rotation, then any extra turn
        bool quarter = rot is 90 or 270;
        var fullWidth = CeilingPixelCount((quarter ? displayBox.Height : displayBox.Width) * scale);
        var fullHeight = CeilingPixelCount((quarter ? displayBox.Width : displayBox.Height) * scale);
        if (fullWidth <= 0 || fullHeight <= 0)
            throw new InvalidPageGeometryException(
                $"Page resolves to an invalid bitmap size: {fullWidth} x {fullHeight} pixels.");

        // Map content space (PDF: bottom-left origin, Y up) to device pixels
        // (top-left origin, Y down) of the visible CropBox bitmap, applying /Rotate.
        // The 0° case is the classic scale+flip+translate with the CropBox
        // origin subtracted. SKMatrix args are
        // (scaleX, skewX, transX, skewY, scaleY, transY, persp0, persp1, persp2)
        // where px = scaleX*cx + skewX*cy + transX, py = skewY*cx + scaleY*cy + transY.
        SKMatrix m = rot switch
        {
            90 => new SKMatrix(0, s, -s * B, s, 0, -s * L, 0, 0, 1),
            180 => new SKMatrix(-s, 0, s * R, 0, s, -s * B, 0, 0, 1),
            270 => new SKMatrix(0, -s, s * T, -s, 0, s * R, 0, 0, 1),
            _ => new SKMatrix(s, 0, -s * L, 0, -s, s * T, 0, 0, 1),
        };

        var deviceBounds = options.ClipRect.HasValue
            ? TransformBounds(m, options.ClipRect.Value)
            : new SKRect(0, 0, fullWidth, fullHeight);
        deviceBounds.Intersect(new SKRect(0, 0, fullWidth, fullHeight));
        if (options.PixelRect is { } pixels)
            deviceBounds = pixels;

        var width = (int)Math.Ceiling(deviceBounds.Width);
        var height = (int)Math.Ceiling(deviceBounds.Height);
        if (width <= 0 || height <= 0)
            throw new InvalidPageGeometryException(
                $"Page clip resolves to an invalid bitmap size: {width} x {height} pixels.");

        var pixelCount = (long)width * height;
        if (pixelCount > options.MaxPixelCount)
            throw new RenderResourceLimitException(
                $"Page render would allocate {width} x {height} pixels ({pixelCount:N0}), " +
                $"exceeding the configured limit of {options.MaxPixelCount:N0} pixels.");

        // Create bitmap
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        // The page group composites against a TRANSPARENT initial backdrop and
        // the paper colour is applied LAST (§11.4.7). Clearing to the background
        // colour first — which is what this did — makes every blend mode
        // composite against opaque white, and against Cb = 1 the separable
        // blend functions collapse: B(1, Cs) = 1 for Screen, ColorDodge,
        // Lighten, SoftLight, Overlay, ColorBurn, Hue, Saturation, Color and
        // half of HardLight. NINE OF SIXTEEN blend modes drew nothing at all,
        // with no error and no diagnostic, because the composite genuinely
        // evaluated to white (#890).
        //
        // NO SaveLayer. That is the obvious implementation and it is wrong
        // here: _rootBitmap is read directly by the overprint, blend-window and
        // DeviceCMYK-backdrop paths (SkiaRenderer.Paths.cs, .Images.cs,
        // .XObjects.cs, including a raw pixel span in RootPixels()), and inside
        // a layer those would all sample stale white. Clearing to transparent
        // and filling the paper underneath at the end leaves _rootBitmap as the
        // real page bitmap throughout, so every one of those readers keeps
        // seeing real content.
        //
        // EXCEPT for a page that STARTS in a DeviceCMYK transparency group.
        // There, excise emulates group compositing itself, and
        // SyncDeviceCmykBackdropFromRootBitmap reads _rootBitmap.GetPixel AS
        // THE BACKDROP — so it needs the paper actually present in the bitmap.
        // The retained CMYK backdrop still starts TRANSPARENT (α0 = 0, as
        // §11.4.7 requires, so blend modes see no white); the paper is applied
        // where the CMYK paths write the page bitmap, per pixel, by
        // DeviceCmykBackdropToBitmapRgb. Until #2172 those writes dropped the
        // group alpha, so half-alpha yellow on white was drawn solid
        // (DeviceCmykBlendPathRenderTests pinned (255,242,0) at (267,293);
        // mutool and pdftocairo draw about (255,248,127)).
        bool startsInDeviceCmykGroup =
            IsDeviceCmykTransparencyGroup(page.Dictionary.GetOptional("Group"), page.Document);
        canvas.Clear(startsInDeviceCmykGroup ? options.BackgroundColor : SKColors.Transparent);

        if (options.DrawsPartOfPage)
        {
            m.TransX -= deviceBounds.Left;
            m.TransY -= deviceBounds.Top;
        }
        var unclipped = canvas.Save();
        if (options.PixelRect.HasValue)
            canvas.ClipRect(SKRect.Create(-deviceBounds.Left, -deviceBounds.Top, fullWidth, fullHeight));
        canvas.SetMatrix(m);
        if (options.ClipRect.HasValue)
            canvas.ClipRect(options.ClipRect.Value, SKClipOperation.Intersect, options.AntiAlias);

        // Render content. The facade owns the per-page resource scope; nested
        // contexts borrow it and therefore cannot dispose resources still in
        // use by a sibling form, pattern, mask, or transparency group.
        using var resourceScope = new RenderResourceScope(
            options.ReleaseDecodedImageSamples, options.ImageSampleStreamSink, page.Dictionary);
        using var context = new RenderContext(
            canvas,
            page,
            options,
            resourceScope,
            cancellationToken,
            bitmap,
            startsInDeviceCmykGroup,
            // The PAGE bitmap, cleared to the paper colour just above when the
            // page starts in a DeviceCMYK group — so every pixel carries alpha
            // 255 and the page-flavoured backdrop sync is the correct one
            // (#1510).
            rootBitmapIsTransparencyGroupBitmap: false)
        {
            DrawsOnPageBitmap = true,
            PageInDevice = SKRect.Create(-deviceBounds.Left, -deviceBounds.Top, fullWidth, fullHeight),
            PageGridPhase = options.ClipRect.HasValue
                ? new SKPoint(
                    deviceBounds.Left - MathF.Round(deviceBounds.Left),
                    deviceBounds.Top - MathF.Round(deviceBounds.Top))
                : default,
        };
        try
        {
            context.Render();
        }
        finally
        {
            // #1613: the page's inflated content is not needed once it is
            // drawn; without this every page rendered kept it until close.
            // Same opt-in as the image samples, so the viewer (which keeps its
            // pages warm) is untouched. A later read re-decodes, verified.
            if (options.ReleaseDecodedImageSamples && !resourceScope.AnotherRenderKeepsPage())
                page.ReleaseDecodedContentStreams();
        }

        // Paper last. Everything drawn above composited against a transparent
        // backdrop; DstOver puts the page colour UNDER it, which is the
        // "apply the paper at the end" half of §11.4.7.
        //
        // Done after annotations as well as content, so an annotation using a
        // blend mode gets the same correct backdrop the page content did.
        //
        // Reset the matrix first: content rendering leaves the PDF-space
        // transform on the canvas, and the paper must cover the whole DEVICE
        // bitmap regardless of what the page's own coordinate system was.
        if (options.PixelRect.HasValue)
            canvas.RestoreToCount(unclipped);
        canvas.ResetMatrix();
        using (var paper = new SKPaint
        {
            Color = options.BackgroundColor,
            BlendMode = SKBlendMode.DstOver,
            Style = SKPaintStyle.Fill,
        })
        {
            canvas.DrawRect(new SKRect(0, 0, width, height), paper);
        }

        return bitmap;
    }

    private static SKRect TransformBounds(SKMatrix matrix, SKRect rect)
    {
        var p1 = matrix.MapPoint(new SKPoint(rect.Left, rect.Top));
        var p2 = matrix.MapPoint(new SKPoint(rect.Right, rect.Top));
        var p3 = matrix.MapPoint(new SKPoint(rect.Right, rect.Bottom));
        var p4 = matrix.MapPoint(new SKPoint(rect.Left, rect.Bottom));

        var left = MathF.Min(MathF.Min(p1.X, p2.X), MathF.Min(p3.X, p4.X));
        var top = MathF.Min(MathF.Min(p1.Y, p2.Y), MathF.Min(p3.Y, p4.Y));
        var right = MathF.Max(MathF.Max(p1.X, p2.X), MathF.Max(p3.X, p4.X));
        var bottom = MathF.Max(MathF.Max(p1.Y, p2.Y), MathF.Max(p3.Y, p4.Y));
        return new SKRect(left, top, right, bottom);
    }

    internal static bool IsDeviceCmykTransparencyGroup(PdfObject? groupObject, PdfDocument document)
    {
        if (groupObject == null)
            return false;

        if (document.Resolve(groupObject) is not PdfDictionary group)
            return false;

        if (!string.Equals(group.GetNameOrNull("S"), "Transparency", StringComparison.Ordinal))
            return false;

        var colorSpaceObject = group.GetOptional("CS");
        if (colorSpaceObject == null)
            return false;

        var resolvedColorSpace = document.Resolve(colorSpaceObject);
        if (resolvedColorSpace is PdfName name)
            return string.Equals(name.Value, "DeviceCMYK", StringComparison.Ordinal);

        try
        {
            var colorSpace = PdfColorSpace.Parse(colorSpaceObject, document);
            return colorSpace.Type == PdfColorSpaceType.DeviceCMYK;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    public static PdfRectangle ResolveEffectiveRenderBox(PdfPage page) => page.EffectiveCropBox;

    private static int CeilingPixelCount(double value)
    {
        if (value <= 0)
            return 0;

        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 1e-4)
            return Math.Max(1, (int)rounded);
        return Math.Max(1, (int)Math.Ceiling(value));
    }

    /// <summary>
    /// Render a PDF page and encode it as a PNG into <paramref name="destination"/>.
    /// Convenience for framework-neutral consumers that want bytes/streams rather
    /// than an <see cref="SKBitmap"/> (e.g. a web handler or a non-Skia UI). For an
    /// <see cref="SKImage"/>/<see cref="SKPicture"/> path, call <see cref="RenderPage(PdfPage, RenderOptions)"/>
    /// and use SkiaSharp directly.
    /// </summary>
    public void RenderPageToPng(PdfPage page, Stream destination, RenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var bitmap = RenderPage(page, options ?? new RenderOptions(), cancellationToken);
        using var data = EncodePng(bitmap)
            ?? throw new InvalidOperationException("Could not encode the rendered page as PNG.");
        data.SaveTo(destination);
    }

    // #1471: Skia's default PNG encoder tries every row filter and keeps the
    // best; on rendered pages the Sub filter alone at zlib level 6 was measured
    // faster (49.2 -> 36.0 ms/page) and smaller. PNG filters are reversible and
    // deflate is lossless, so the decoded RGBA cannot change. SKImage.Encode
    // cannot take PNG options, hence the pixmap. The bitmap's pixels are encoded
    // exactly as they are (premultiplied RGBA with its real alpha): nothing here
    // assumes the page is opaque — a ClipRect render is not (see RenderPage).
    private static readonly SKPngEncoderOptions PngEncoderOptions =
        new(SKPngEncoderFilterFlags.Sub, 6);

    internal static SKData? EncodePng(SKBitmap bitmap)
    {
        using (var pixmap = bitmap.PeekPixels())
        {
            var data = pixmap?.Encode(PngEncoderOptions);
            if (data != null)
                return data;
        }

        // No direct pixel access (PeekPixels returned null) or the options
        // encoder refused: fall back to the previous default-settings encode.
        using var image = SKImage.FromBitmap(bitmap);
        return image?.Encode(SKEncodedImageFormat.Png, 100);
    }
}

/// <summary>
/// Thrown when a page's box and rotation resolve to a non-positive output size.
/// </summary>
public sealed class InvalidPageGeometryException : InvalidOperationException
{
    public InvalidPageGeometryException(string message) : base(message)
    {
    }
}

/// <summary>
/// Thrown when a render request exceeds the configured bitmap resource limit.
/// </summary>
public sealed class RenderResourceLimitException : InvalidOperationException
{
    public RenderResourceLimitException(string message) : base(message)
    {
    }
}

/// <summary>
/// Context for rendering PDF content stream operators.
/// </summary>
internal partial class RenderContext : IDisposable
{
    /// <summary>
    /// Releases the typefaces and the DeviceCMYK state this context owns (#2165).
    /// Idempotent: <see cref="Render"/> already releases them when it finishes, and
    /// every nested context calls <c>DisposeOwnedResources</c> directly.
    /// </summary>
    public void Dispose() => DisposeOwnedResources();

    // SkiaSharp's font subsystem is not safe under concurrent typeface creation:
    // SKTypeface.FromData and SKTypeface.FromFamilyName both reach into a process-wide
    // native font manager whose cache can corrupt or deadlock when two managed threads
    // call them simultaneously. Visual tests previously failed under xUnit parallelism
    // because of this; we serialize all typeface acquisition with a process-wide lock.
    private static readonly object _typefaceLoadLock = new();

    private readonly PageCanvas _canvas;
    private readonly SKBitmap? _rootBitmap;
    private readonly PdfPage _page;
    private readonly RenderOptions _options;
    private readonly Stack<GraphicsState> _stateStack;
    // #1901: the stack depth on entry to the nested stream (form, Type3
    // CharProc, tiling cell) being executed; 0 for the page. A `Q` never pops
    // below it (§8.4.2 q/Q balance within a stream, §8.10.1 implicit q/Q
    // around a `Do`; mutool ignores the stray `Q` too). Same rule as
    // ContentStreamWalker's floor.
    private int _stateStackFloor;
    private GraphicsState _state;
    private SKPath? _currentPath;
    private bool? _pendingClipEvenOdd;
    private SKPath? _pendingTextClipPath;
    private TextState _textState;
    private bool _inTextBlock;

    // Drawing reads walker text state while content is walked (#2813, #2849).
    // The pen (Tm e/f) stays on _textState: a show records the walker's start
    // there, and a synthesized appearance has no walker. /DA fills _textState
    // while the annotation walker runs, then the walker is cleared before the
    // value is drawn, so those reads fall back to the drawing view.
    private bool ReadsWalkedText => _walker != null;
    internal float DrawingFontSize => ReadsWalkedText ? (float)_walker!.TextParameters.FontSize : _textState.FontSize;
    internal float DrawingCharSpacing => ReadsWalkedText ? (float)_walker!.TextParameters.CharSpacing : _textState.CharSpacing;
    internal float DrawingWordSpacing => ReadsWalkedText ? (float)_walker!.TextParameters.WordSpacing : _textState.WordSpacing;
    internal float DrawingHorizontalScale => ReadsWalkedText ? (float)_walker!.TextParameters.HorizontalScaling : _textState.HorizontalScale;
    private float DrawingTextLeading => ReadsWalkedText ? (float)_walker!.TextParameters.Leading : _textState.TextLeading;
    internal float DrawingTextRise => ReadsWalkedText ? (float)_walker!.TextParameters.Rise : _textState.TextRise;
    internal int DrawingRenderMode => ReadsWalkedText ? _walker!.TextParameters.RenderMode : _textState.RenderMode;
    internal float DrawingTextMatrixA => ReadsWalkedText ? (float)_walker!.Tm.A : _textState.TextMatrixA;
    internal float DrawingTextMatrixB => ReadsWalkedText ? (float)_walker!.Tm.B : _textState.TextMatrixB;
    internal float DrawingTextMatrixC => ReadsWalkedText ? (float)_walker!.Tm.C : _textState.TextMatrixC;
    internal float DrawingTextMatrixD => ReadsWalkedText ? (float)_walker!.Tm.D : _textState.TextMatrixD;
    internal float DrawingTextMatrixE => _textState.TextMatrixE;
    internal float DrawingTextMatrixF => _textState.TextMatrixF;

    internal PageCanvas DrawCanvas => _canvas;
    internal RenderOptions DrawOptions => _options;
    internal Fonts.ResolvedRenderFont? DrawFont => _currentFont;
    internal bool InTextBlock => _inTextBlock;
    internal bool DrawTextMarksPage => !IsOptionalContentSuppressed && !_type3ClipOnlyPass;
    internal IReadOnlyList<string>? ShownGlyphText => _shownText;
    internal double[]? WalkedOffsets => _walkedGlyphOffsets;
    internal SKColor DrawFillColor => CurrentFillColor;
    internal SKColor DrawStrokeColor => CurrentStrokeColor;
    internal float DrawFillAlpha => CurrentFillAlpha;
    internal float DrawStrokeAlpha => CurrentStrokeAlpha;
    internal string? DrawFillPatternName => CurrentFillPatternName;
    internal string? DrawStrokePatternName => CurrentStrokePatternName;
    internal SKPathEffect? DrawDashEffect() => CreateDashEffect();
    internal void DrawWithSoftMask(Action draw, SKPaint paint) => RenderWithCurrentSoftMask(draw, paint);
    // The complete resolved state of the font set by the most recent Tf
    // operator — see Fonts/ResolvedRenderFont.cs (#513). Null before the
    // first Tf in a content stream; read sites fall back to the same
    // defaults the old scattered fields had (WinAnsiEncoding, empty widths,
    // no typeface) rather than throwing, matching prior behavior for
    // malformed streams that show text before setting a font.
    private Fonts.ResolvedRenderFont? _currentFont;

    // Form-XObject recursion guards. PDF allows Form XObjects to invoke
    // each other via the `Do` operator, and a malformed file can have
    // a cycle (form A → form B → form A). Without protection that
    // recurses until the stack overflows and SIGABRTs the process —
    // observed on a pdf.js corpus fixture during the differential
    // run on 2026-05-01. The visited-set tracks the call stack so
    // a Do-cycle skips the recursive call; the depth counter is a
    // backstop for pathologically deep but acyclic nests. The set is
    // RenderResourceScope.ActiveContent.
    private int _formXObjectDepth;
    // Form XObject nesting cap. Has to be high enough to satisfy PDF/A-1
    // §6.1.12's "implementation limits" conformance fixtures — those
    // specifically chain a long ladder of Form XObjects to test that a
    // reader supports deep nesting (the spec says 28+ levels of graphic
    // state nesting must work). 64 is still well below any plausible
    // .NET stack overflow point and is the same neighbourhood that
    // mutool / Poppler use; cycle detection via ActiveContent
    // catches genuine self-reference loops independently.
    private const int MaxFormXObjectDepth = 64;
    private const int ComplexGradientSampleCount = 384;
    private const long MaxExpandedSoftMaskPixels = 32L * 1024L * 1024L;

    private sealed class MeshBitReader
    {
        private readonly byte[] _data;
        private int _bitOffset;

        public MeshBitReader(byte[] data)
        {
            _data = data;
        }

        public int RemainingBits => (_data.Length * 8) - _bitOffset;

        public uint Read(int bitCount)
        {
            uint value = 0;
            for (var i = 0; i < bitCount; i++)
            {
                if (_bitOffset >= _data.Length * 8)
                    throw new InvalidOperationException("Mesh stream ended mid-field.");

                var b = _data[_bitOffset / 8];
                var shift = 7 - (_bitOffset % 8);
                value = (value << 1) | (uint)((b >> shift) & 1);
                _bitOffset++;
            }

            return value;
        }
    }

    private readonly record struct MeshVertex(int Flag, SKPoint Point, SKColor Color);

    private sealed class MeshTriangle
    {
        public MeshTriangle(MeshVertex a, MeshVertex b, MeshVertex c)
        {
            A = a;
            B = b;
            C = c;
            MinX = Math.Min(a.Point.X, Math.Min(b.Point.X, c.Point.X));
            MaxX = Math.Max(a.Point.X, Math.Max(b.Point.X, c.Point.X));
            MinY = Math.Min(a.Point.Y, Math.Min(b.Point.Y, c.Point.Y));
            MaxY = Math.Max(a.Point.Y, Math.Max(b.Point.Y, c.Point.Y));
        }

        public MeshVertex A { get; }
        public MeshVertex B { get; }
        public MeshVertex C { get; }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinY { get; }
        public double MaxY { get; }
    }

    // Typefaces loaded from the PDF's own embedded font streams
    // (/FontFile = Type 1, /FontFile2 = TrueType, /FontFile3 = OpenType/CFF).
    // Keyed by the
    // resolved /Font dictionary's reference identity (PdfDocument.Resolve
    // caches by object number, so two ResolveFontFromActiveResources calls
    // for the same indirect ref return the same C# instance). Keying by
    // the dict instead of the resource name correctly distinguishes two
    // different physical fonts that share the same logical name (e.g.
    // /F0) in different /Resources scopes — common in widget annotation
    // appearances where each appearance dict's /Resources defines its
    // own /F0. Disposed at the end of Render().
    private readonly Dictionary<Excise.Core.Primitives.PdfDictionary, SKTypeface> _embeddedTypefaces = new();

    // The fonts this render has resolved or taken from the kept fonts (#2519),
    // so a font is checked against the cache once per render, not at every Tf.
    private readonly Dictionary<Excise.Core.Primitives.PdfDictionary, Fonts.ResolvedRenderFont> _fontsThisRender =
        new(ReferenceEqualityComparer.Instance);

    // Per-font byte→glyphId map extracted from a format-0 cmap subtable when
    // the typeface has no Unicode-mapped subtable Skia's shaper can use
    // (Mac Roman / format-0 subsets from veraPDF Test Builder, LibreOffice
    // and Office). When non-null for the active font, RenderText draws via
    // SKTextEncoding.GlyphId with explicit glyph IDs. Otherwise text would
    // shape to all-.notdef and the page would render blank, even though the
    // parser correctly extracts the Unicode text via /ToUnicode.
    // Cache value of null = "checked, not needed" so we don't re-probe.
    // Keyed by the same fontDict reference as _embeddedTypefaces so two
    // appearance-scoped /F0 entries that point to different fonts get
    // independent byte-cmap probes.
    private readonly Dictionary<Excise.Core.Primitives.PdfDictionary, ushort[]?> _embeddedTypefaceByteToGlyph = new();

    // Font dicts whose embedded program is a raw Type 1 /FontFile (PFA/PFB),
    // as opposed to /FontFile2 TrueType or /FontFile3 CFF/OpenType. Fill-mode
    // text for these faces must keep the pre-#710 DrawText (glyph mask) path:
    // scoping check for FillTextUsingGlyphPath — see the comment there.
    // Keyed by the same fontDict reference as _embeddedTypefaces.
    private readonly HashSet<Excise.Core.Primitives.PdfDictionary> _embeddedRawType1FontDicts = new();

    // Stack of /Resources dictionaries currently active. The page's own
    // /Resources is the bottom; entering a Form XObject pushes its own
    // /Resources (or null when absent — we still push so push/pop pair).
    // Font and XObject lookups walk top-down, falling back to page
    // resources at the bottom of the stack. Without this, annotation
    // appearances and nested Form XObjects can't see the fonts and
    // images defined in their own /Resources, so text in /AP /N streams
    // either rendered with wrong fonts or not at all.
    private readonly Stack<Excise.Core.Primitives.PdfDictionary?> _resourcesStack = new();
    private readonly Stack<bool> _optionalContentVisibilityStack = new();
    private int _hiddenOptionalContentDepth;
    // Depth of _optionalContentVisibilityStack at the start of the content stream now
    // executing. ISO 32000-2 §14.6 confines a marked-content sequence to one content
    // stream, so a form XObject's stray EMC must not close its invoker's span (#1899).
    private int _markedContentFloor;
    // The other reading of the same operators (#2088): ONE stack across every Do, with no
    // floor, as MuPDF and Ghostscript paint. Kept in step always; it decides paint only
    // under RenderOptions.ShowExtendedOptionalContent, where paint is suppressed only when
    // both readings hide it.
    private readonly Stack<bool> _unscopedVisibilityStack = new();
    private int _unscopedHiddenDepth;
    private readonly DeviceCmykExecutionState _deviceCmyk;
    private ImageColorConverter? _cmykPreviewConverter;
    private DeviceCmykInverse? _cmykInverse;
    private bool _cmykPreviewConverterResolved;
    private long _lastCmykC, _lastCmykM, _lastCmykY, _lastCmykK;
    private (double R, double G, double B) _lastCmykRgb;
    private bool _lastCmykMemoValid;

    // Per-fontDict cache for CFF CID→glyph maps, keyed the same way as
    // _embeddedTypefaces so two different /Font dicts with the same
    // resource name but different physical fonts don't collide.
    private readonly Dictionary<Excise.Core.Primitives.PdfDictionary, Dictionary<int, int>?> _embeddedCffCidToGlyph = new();
    private readonly Dictionary<Excise.Core.Primitives.PdfDictionary, (CidCMap? CMap, bool Vertical)> _type0EncodingCMaps = new();
    private readonly HashSet<Excise.Core.Primitives.PdfStream> _type3GlyphStack = new();
    // wx metric declared by each CharProc's leading d0/d1 operator, peeked
    // once per stream (see PeekType3CharProcWx). Reference-keyed like the
    // other per-stream caches.
    private readonly Dictionary<Excise.Core.Primitives.PdfStream, float?> _type3CharProcWx =
        new(ReferenceEqualityComparer.Instance);
    // True while executing an UNCOLORED (d1) Type 3 glyph CharProc. Colour
    // operators in the CharProc are suppressed and the glyph paints in the
    // text object's fill colour (ISO 32000-1 §9.6.5). Reset per glyph in
    // RenderType3Glyph; set by the d1 operator.
    private bool _type3GlyphColorLocked;
    // Device-space accumulator for the painted coverage of the Type 3 glyph
    // currently executing under a clipping text render mode (Tr 4-7, #514).
    // Type 3 glyphs have no outline to hand the text-clip machinery, so the
    // shapes their CharProcs paint (path fills, stroke outlines, image
    // bounds) are collected here and folded into _pendingTextClipPath when
    // the glyph finishes. Null whenever no clipping Type 3 glyph is running.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: the Type 3 glyph draw that installs a collector owns and disposes it, then restores the saved one.")]
    private SKPath? _type3ClipCollector;
    // True while a CharProc is executed ONLY for its clip contribution
    // (Tr 7, clip-without-paint). Painting operators still contribute their
    // geometry to _type3ClipCollector but must not mark the page.
    private bool _type3ClipOnlyPass;
    // Observability hook for tests: parse-cache hits on the current thread
    // (rendering executes synchronously on the calling thread). Thread-static
    // so parallel test collections cannot interfere with each other's counts.
    [ThreadStatic]
    internal static long ContentStreamParseCacheHits;
    [ThreadStatic]
    internal static long GlyphOutlineCacheHits;
    [ThreadStatic]
    internal static long GlyphOutlineCacheMisses;
    // Decoded-image cache observability (#599). A hit means a repeated image
    // XObject (logo, background, tiled-pattern cell, form-invoked art) reused an
    // already-decoded SKBitmap instead of re-running the SKCodec decode + color
    // conversion. Counted across the whole page render, including child
    // transparency-group / pattern contexts, which share the root cache.
    // Thread-static for the same reason as the glyph counters above.
    [ThreadStatic]
    internal static long ImageBitmapCacheHits;
    [ThreadStatic]
    internal static long ImageBitmapCacheMisses;
    // Largest DeviceCMYK overprint coverage mask (width * height, in pixels)
    // requested by RasterizeDeviceCmykCoverageMask on the current thread.
    // #1924: a stroke (or a dashed fill) used to always request a
    // _rootBitmap-sized mask regardless of the painted geometry's actual
    // extent; this tracks what's actually requested so a test can assert the
    // request stays bounded to the geometry instead of the whole page.
    // Thread-static for the same reason as the counters above; reset by
    // whoever begins measuring (see DeviceCmykOverprintMaskSizeTests).
    [ThreadStatic]
    internal static long RasterizedMaskPeakPixels;
    // Per-page native assets are owned outside the context so every nested
    // context can borrow them without participating in disposal policy.
    private readonly RenderResourceScope _resourceScope;
    private int _tilingPatternDepth;
    // Patterns inside patterns, none repeating: each level costs a dozen stack frames.
    private const int MaxTilingPatternDepth = 16;

    private readonly CancellationToken _cancellationToken;

    public RenderContext(
        SKCanvas canvas,
        PdfPage page,
        RenderOptions options,
        RenderResourceScope resourceScope,
        CancellationToken cancellationToken = default,
        SKBitmap? rootBitmap = null,
        bool startsInDeviceCmykTransparencyGroup = false,
        // #1510: WHAT rootBitmap is, not just whether we are in a CMYK group.
        // It decides which backdrop sync is correct, so it belongs next to the
        // bitmap it describes rather than being assigned by whoever remembers.
        bool rootBitmapIsTransparencyGroupBitmap = false,
        PaperPage? paper = null)
    {
        _canvas = new PageCanvas(canvas, paper);
        _rootBitmap = rootBitmap;
        _isDeviceCmykGroupBitmap = rootBitmapIsTransparencyGroupBitmap;
        _page = page;
        _options = options;
        _resourceScope = resourceScope;
        _cancellationToken = cancellationToken;
        _deviceCmyk = new DeviceCmykExecutionState(
            PdfColorSpace.Parse(PdfName.DeviceCMYK, page.Document),
            rootBitmap,
            startsInDeviceCmykTransparencyGroup);
        _stateStack = new Stack<GraphicsState>();
        _state = new GraphicsState();
        _textState = new TextState();
        _inTextBlock = false;
    }

    public void Render()
    {
        try
        {
            // Page resources sit at the bottom of the stack. Form XObjects
            // (incl. annotation appearances) push their own /Resources on
            // top of this when entered; lookups fall back to the page when
            // a name isn't defined locally.
            _resourcesStack.Push(_page.Resources);
            StartJpxPrefetch();

            _page.TryGetContentStreamBytes(out var contentBytes, out var contentWarnings);
            AddDiagnostics(contentWarnings);

            // Execute page content inside its own save/restore.
            //
            // A content stream is NOT required to leave the graphics state as
            // it found it, and real files don't. pdfium's bug_896366.pdf is
            // exactly one operator long:
            //
            //     1 0 0 -1 0 792 cm
            //
            // — a Y-flip concatenated onto the CTM with no enclosing q/Q. Any
            // unbalanced `q` or trailing `cm` has the same effect.
            //
            // Annotation appearances are positioned by their /Rect in DEFAULT
            // user space (§12.5.5); they do not inherit whatever transform the
            // content stream happened to finish with. Without this bracket the
            // leftover CTM silently relocated every annotation on the page —
            // on bug_896366 excise drew the widget at raster y80..119 while
            // mutool and pdftocairo both drew it at y672..711, mirrored about
            // the page centre.
            // _state.CurrentTransform is a parallel CTM the image and shading
            // paths read, so restoring only the canvas matrix would leave the
            // two disagreeing. Reset both, the same way RenderFormXObjectInner
            // brackets a nested form.
            var baseState = _state.Clone();
            var baseTextState = _textState.Clone();
            _canvas.Save();
            try
            {
                if (contentBytes.Length > 0)
                    ExecutePageContent(contentBytes);
            }
            finally
            {
                _canvas.Restore();
                _stateStack.Clear();
                _state = baseState;
                _textState = baseTextState;
                _inTextBlock = false;
            }

            // Annotations render on top of page content — sticky notes,
            // FreeText callouts, Widget appearances, etc. live in the
            // page's /Annots array as separate Form XObjects rather than
            // in the content stream. Without this pass, pages where the
            // visible text is entirely in annotations (a common veraPDF
            // PDF/UA fixture pattern) come out blank.
            if (_options.RenderAnnotations)
            {
                RenderAnnotations();
            }
        }
        finally
        {
            _resourcesStack.Clear();
            DisposeOwnedResources();
        }
    }

    /// <summary>
    /// Record one recovered malformation. A refusal a user cannot see is
    /// indistinguishable from content that was never there, so anything the
    /// renderer declines to draw says so here (#1383, #1396).
    /// </summary>
    private void AddDiagnostic(string message) => _options.Diagnostics?.Add(message);

    private void AddDiagnostics(IEnumerable<ContentStreamReadWarning> warnings)
    {
        if (_options.Diagnostics == null)
            return;

        foreach (var warning in warnings)
            _options.Diagnostics.Add(warning.ToString());
    }

    /// <summary>
    /// Execute the page's content with the shared content-stream walker (#2386, #992).
    /// The walker owns graphics and text state: before and after every text operator the
    /// renderer takes the text and line matrices from it, so page text lands where text
    /// extraction and redaction put it. Forms, Type 3 glyphs, pattern cells and annotation
    /// appearances are walked the same way.
    /// </summary>
    private void ExecutePageContent(byte[] contentBytes)
    {
        _walker = new ContentStreamWalker([], _page, _resourceScope.WalkerFonts);
        try
        {
            ExecuteWalked(ParseContent(contentBytes));
        }
        finally
        {
            _walker = null;
        }
    }

    // The render's walker (#2386): the page's while its content runs, the annotation pass's
    // while annotations draw, and the invoker's in a child context drawing a group, a mask
    // or a pattern cell. All content is walked content; null between those passes.
    private ContentStreamWalker? _walker;

    private ContentStreamWalker RequireWalker() =>
        _walker ?? throw new InvalidOperationException("Content runs only as walked content (#2386).");

    /// <summary>
    /// Execute operators with the walker running alongside (#2386, #2813): the walker
    /// owns text position, clip and colour, and lays out every shown string before the
    /// renderer draws it. Every operator is walked, including paths that never clip.
    /// </summary>
    private void ExecuteWalked(ContentStream content)
    {
        var walker = _walker!;
        var sink = new PositionOnlySink();
        // Allocated at the first show: most nested streams (tiling cells above all) show none.
        List<WalkedRun>? runs = null;
        foreach (var op in content.Operators)
        {
            var family = ContentOperatorRoute.Resolve(op.Name).Family;
            var isText = family == ContentOperatorFamily.Text;
            if (isText)
                TakeTextStateFrom(walker);
            if (IsTextShow(op.Name))
            {
                // The walker shows the text FIRST and records where it puts each glyph;
                // the renderer then draws every glyph there (ShowTextBytes).
                runs ??= [];
                runs.Clear();
                var recorder = new GlyphRunRecorder(walker, runs, keepsText: _canvas.IsCollecting);
                walker.Execute(op, ref recorder);
                _walkedRuns = runs;
                _walkedRunIndex = 0;
                try
                {
                    ExecuteContentOperator(op);
                }
                finally
                {
                    _walkedRuns = null;
                }
            }
            else if (op.Name is "W" or "W*")
            {
                // The clip is the walker's (step 6g): it intersects after the painting operator.
                walker.Execute(op, ref sink);
            }
            else if (IsPathPainting(op.Name))
            {
                var clipBefore = walker.Clip;
                ExecuteContentOperator(op);
                walker.Execute(op, ref sink);
                if (!ReferenceEquals(walker.Clip, clipBefore) && walker.Clip is { } clip)
                    ApplyWalkedClip(clip);
            }
            else if (family == ContentOperatorFamily.Color)
            {
                // Colour is the walker's (step 6e): convert what it set while the resources it
                // was set under are in scope.
                walker.Execute(op, ref sink);
                DeriveWalkedColors();
                ExecuteContentOperator(op);
            }
            else if (isText)
            {
                // Text position and the Table 103 parameters are the walker's. The renderer
                // draws from that state; it does not step the text machine itself.
                walker.Execute(op, ref sink);
                TakeTextStateFrom(walker);
                ExecuteContentOperator(op);
            }
            else
            {
                ExecuteContentOperator(op);
                walker.Execute(op, ref sink);
                if (op.Name == "gs")
                {
                    CaptureWalkedSoftMask();
                    NoteOverprintExtGState(walker.StrokeOverprint, walker.FillOverprint);
                }
            }

            if (isText)
                TakeTextStateFrom(walker);
        }
    }

    /// <summary>
    /// Execute a nested content stream as walked content (#2386 step 5): <paramref name="enter"/>
    /// brackets it in the walker (<see cref="ContentStreamWalker.EnterNested"/>,
    /// <see cref="ContentStreamWalker.EnterType3Glyph"/>,
    /// <see cref="ContentStreamWalker.EnterTilingPatternCell"/>), the operators run with the
    /// walker alongside, and the walker's frame is restored whatever happens.
    /// The caller still saves and restores the renderer's own state, as it did.
    /// </summary>
    /// <param name="beforeExit">Reads the nested stream's state while its frame is still entered.</param>
    private void ExecuteWalkedNested(
        byte[] contentBytes,
        Func<ContentStreamWalker, ContentStreamWalker.NestedFrame> enter,
        Action? beforeExit = null)
    {
        var walker = RequireWalker();
        var content = ParseContent(contentBytes);
        var frame = enter(walker);
        var outer = SuspendWalkedShow();
        try
        {
            ExecuteWalked(content);
            beforeExit?.Invoke();
        }
        finally
        {
            walker.ExitNested(frame);
            ResumeWalkedShow(outer);
        }
    }

    /// <summary>
    /// The page's show operator in progress: its walked runs, the next one to draw, and the
    /// pens of the string being drawn. Nested content can run in the middle of a show (a
    /// Type 3 glyph procedure, a pattern painting a glyph), so it is set aside whole and put
    /// back whole: nested text must neither claim the show's runs nor move its place in them.
    /// </summary>
    private readonly record struct WalkedShow(List<WalkedRun>? Runs, int RunIndex, double[]? GlyphOffsets);

    private WalkedShow SuspendWalkedShow()
    {
        var show = new WalkedShow(_walkedRuns, _walkedRunIndex, _walkedGlyphOffsets);
        _walkedRuns = null;
        _walkedGlyphOffsets = null;
        return show;
    }

    private void ResumeWalkedShow(WalkedShow show) =>
        (_walkedRuns, _walkedRunIndex, _walkedGlyphOffsets) = (show.Runs, show.RunIndex, show.GlyphOffsets);

    private static bool IsTextShow(string name) => name is "Tj" or "TJ" or "'" or "\"";

    /// <summary>One string a text-showing operator showed, as the walker laid it out.</summary>
    private sealed class WalkedRun(double startE, double startF)
    {
        public double StartE { get; } = startE;
        public double StartF { get; } = startF;
        public int ByteCount { get; set; } = -1;
        public bool Vertical { get; set; }

        /// <summary>
        /// The walker's advances are the font's own (<see cref="ContentStreamWalker.FontFixesAdvances"/>).
        /// When they are a guess, the renderer lays the string out by the face it draws.
        /// </summary>
        public bool FontFixesAdvances { get; init; }

        /// <summary>Each glyph's pen, in unscaled text space along the text matrix's x axis from <see cref="StartE"/>.</summary>
        public List<double> Offsets { get; } = new();

        /// <summary>Each glyph's text; only when the page is collected for paper.</summary>
        public List<string>? Text { get; init; }
    }

    // The page's runs for the show operator now executing, and the next one to draw.
    private List<WalkedRun>? _walkedRuns;
    private int _walkedRunIndex;

    // The run ShowTextBytes is drawing: each glyph's pen offset, or null to use the
    // renderer's own advance (vertical writing, nested content, a run that did not match).
    private double[]? _walkedGlyphOffsets;

    /// <summary>
    /// Claim the walker's next run for a string of <paramref name="byteCount"/> bytes: move the
    /// pen to where the walker started it and hand back its glyph offsets. A run whose byte count
    /// differs means the two sides split the operator differently; stop following the walker for
    /// the rest of the operator rather than draw glyphs at another string's positions.
    /// </summary>
    private double[]? TakeWalkedRun(int byteCount)
    {
        _shownText = null;
        var runs = _walkedRuns;
        if (runs == null)
            return null;
        while (_walkedRunIndex < runs.Count && runs[_walkedRunIndex].ByteCount == 0)
            _walkedRunIndex++;
        if (_walkedRunIndex < runs.Count && runs[_walkedRunIndex].ByteCount == byteCount)
        {
            var run = runs[_walkedRunIndex++];
            _textState.TextMatrixE = (float)run.StartE;
            _textState.TextMatrixF = (float)run.StartF;
            _shownText = run.Text;
            return run.Vertical || !run.FontFixesAdvances ? null : run.Offsets.ToArray();
        }

        _walkedRuns = null;
        return null;
    }

    /// <summary>Records, per shown string, where the walker puts each glyph's pen (§9.4.4).</summary>
    private struct GlyphRunRecorder(ContentStreamWalker walker, List<WalkedRun> runs, bool keepsText) : IContentStreamSink
    {
        private WalkedRun? _current;

        public void OnStringBegin()
        {
            var tm = walker.Tm;
            _current = new WalkedRun(tm.E, tm.F)
            {
                FontFixesAdvances = walker.FontFixesAdvances,
                Text = keepsText ? [] : null,
            };
            runs.Add(_current);
        }

        public void OnGlyph(in WalkedGlyph glyph)
        {
            // The walker brackets every string's glyphs in OnStringBegin/OnStringEnd.
            var run = _current!;
            if (glyph.IsVerticalWriting)
                run.Vertical = true;
            run.Text?.Add(glyph.Unicode);
            // OnGlyph arrives before the walker advances, so Tm's origin is this glyph's pen.
            var tm = walker.Tm;
            var norm = tm.A * tm.A + tm.B * tm.B;
            run.Offsets.Add(norm > 1e-18
                ? ((tm.E - run.StartE) * tm.A + (tm.F - run.StartF) * tm.B) / norm
                : 0);
        }

        public void OnStringEnd(int byteCount)
        {
            if (_current != null)
                _current.ByteCount = byteCount;
            _current = null;
        }

        public static bool ObservesOperators => false;
        public void OnOperator(string name, List<PdfObject> operands) { }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }

    /// <summary>
    /// Copy the walker's text state onto the renderer's before and after a text-family
    /// operator: the text and line matrices (step 3) and the Table 103 parameters (step 6).
    /// </summary>
    private void TakeTextStateFrom(ContentStreamWalker walker)
    {
        var tm = walker.Tm;
        var (lineE, lineF) = walker.TextLineOrigin;
        _textState.TextMatrixA = (float)tm.A;
        _textState.TextMatrixB = (float)tm.B;
        _textState.TextMatrixC = (float)tm.C;
        _textState.TextMatrixD = (float)tm.D;
        _textState.TextMatrixE = (float)tm.E;
        _textState.TextMatrixF = (float)tm.F;
        _textState.LineMatrixE = (float)lineE;
        _textState.LineMatrixF = (float)lineF;

        // #2386 step 6: the walker's text state parameters are the ones drawn with.
        var p = walker.TextParameters;
        _textState.FontSize = (float)p.FontSize;
        _textState.CharSpacing = (float)p.CharSpacing;
        _textState.WordSpacing = (float)p.WordSpacing;
        _textState.HorizontalScale = (float)p.HorizontalScaling;
        _textState.TextLeading = (float)p.Leading;
        _textState.TextRise = (float)p.Rise;
        _textState.RenderMode = p.RenderMode;
    }

    /// <summary>The renderer draws from its own operator loop; it needs only the walker's state.</summary>
    private readonly struct PositionOnlySink : IContentStreamSink
    {
        public static bool ObservesOperators => false;
        public void OnOperator(string name, List<PdfObject> operands) { }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }

    private ContentStream ParseContent(byte[] contentBytes)
    {
        // Parsed-operator cache for repeatedly executed content streams (#598).
        // A Form XObject invoked N times on a page, a Type 3 CharProc executed
        // per glyph occurrence, and a tiling pattern cell stamped per tile all
        // hand this method the SAME byte[] instance (PdfStream caches its
        // decoded bytes), and re-parsing it per execution was the tractable
        // share of the form-execution hot path in the #597 render trace.
        // This caches the PARSE only — never the drawn result: the cached
        // ContentOperator list is immutable data the renderer only reads, and
        // every execution still runs the full operator interpreter under the
        // invocation's own graphics state / CTM / clip / resource scope.
        // Keying by byte[] REFERENCE gives natural invalidation (replacing a
        // stream's data via SetDecodedData/SetEncodedData or the DecodedData
        // setter produces a new array instance and therefore a cache miss),
        // and the cache lives only for this top-level page render,
        // so a stream mutated between renders can never serve stale operators.
        if (!_resourceScope.TryGetParsedContent(contentBytes, out var content))
        {
            // Metadata-free parse (#598): the walker owns graphics and text
            // state, and the renderer never reads the parser-computed
            // BoundingBox/TextContent, so skip the parser's own state-tracking
            // pass (font resolution, ToUnicode CMaps, glyph-width advances,
            // bounds accumulation).
            content = new ContentStreamParser(contentBytes, _page)
            { ComputeOperatorMetadata = false }
                .Parse(_cancellationToken);
            _resourceScope.CacheParsedContent(contentBytes, content);
        }
        else
        {
            ContentStreamParseCacheHits++;
        }

        return content!;
    }

    private bool IsOptionalContentSuppressed =>
        _hiddenOptionalContentDepth > 0
        && (!_options.ShowExtendedOptionalContent || _unscopedHiddenDepth > 0);

    private void BeginMarkedContent(bool visible)
    {
        _optionalContentVisibilityStack.Push(visible);
        _unscopedVisibilityStack.Push(visible);
        if (!visible)
        {
            _hiddenOptionalContentDepth++;
            _unscopedHiddenDepth++;
        }
    }

    private void EndMarkedContent()
    {
        if (_unscopedVisibilityStack.Count > 0 && !_unscopedVisibilityStack.Pop())
            _unscopedHiddenDepth--;

        if (_optionalContentVisibilityStack.Count <= _markedContentFloor)
            return;

        if (!_optionalContentVisibilityStack.Pop())
            _hiddenOptionalContentDepth--;
    }

    /// <summary>
    /// Renders a form in a transparency-group child context, sharing the unscoped
    /// marked-content stack with it (#2267). MuPDF and Ghostscript keep one stack across every
    /// <c>Do</c>, groups included: a stray <c>EMC</c> inside the group closes the invoker's
    /// span, and that must still hold when the group's own bitmap is done. The §14.6
    /// per-stream stack is not shared; the group's content is a stream of its own.
    /// </summary>
    private void RenderFormInGroupChild(RenderContext child, Excise.Core.Primitives.PdfStream formStream)
    {
        CopyUnscopedMarkedContent(this, child);
        // The group's own context draws it, but it is still the invoker's walked content
        // (#2386 step 5): the form enters this walker's nested frame as it would here.
        child._walker = _walker;
        try
        {
            child.RenderFormXObjectAsGroup(formStream);
        }
        finally
        {
            child._walker = null;
            CopyUnscopedMarkedContent(child, this);
        }
    }

    private static void CopyUnscopedMarkedContent(RenderContext from, RenderContext to)
    {
        to._unscopedVisibilityStack.Clear();
        foreach (var visible in from._unscopedVisibilityStack.Reverse())
            to._unscopedVisibilityStack.Push(visible);
        to._unscopedHiddenDepth = from._unscopedHiddenDepth;
    }

    /// <summary>
    /// Closes every span the stream just finished left open, so an unclosed hidden BDC in a
    /// form XObject ends with the form instead of hiding its invoker's later content (#1899).
    /// </summary>
    private void UnwindMarkedContentTo(int floor)
    {
        while (_optionalContentVisibilityStack.Count > floor)
        {
            if (!_optionalContentVisibilityStack.Pop())
                _hiddenOptionalContentDepth--;
        }
    }

    private bool ResolveMarkedContentVisibility(ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        var tag = Name(operands, 0);
        if (tag != "OC" || operands.Count < 2)
            return true;

        var propertyObject = ResolveMarkedContentPropertyObject(operands[1]);
        if (propertyObject == null)
            return true;

        return IsOptionalContentObjectVisible(propertyObject);
    }

    private Excise.Core.Primitives.PdfObject? ResolveMarkedContentPropertyObject(Excise.Core.Primitives.PdfObject propertyObject)
    {
        if (propertyObject is PdfName propertyName)
            return ResolvePropertyFromActiveResources(propertyName.Value);

        return propertyObject;
    }

    private bool IsOptionalContentObjectVisible(Excise.Core.Primitives.PdfObject optionalContentObject)
        => IsOptionalContentObjectVisible(optionalContentObject, new OptionalContentWalkGuard());

    private bool IsOptionalContentObjectVisible(
        Excise.Core.Primitives.PdfObject optionalContentObject, OptionalContentWalkGuard guard)
    {
        // A self-referencing OCMD / VE / wrapper is malformed (#2262): a cycle is
        // visible, like an unresolvable reference.
        if (!guard.TryEnter(optionalContentObject))
            return true;

        try
        {
            Excise.Core.Primitives.PdfObject resolved;
            try { resolved = _page.Document.Resolve(optionalContentObject); }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return true; }

            // A bare name rather than an OCG dict: look it up by name, as Core does.
            if (resolved is PdfName directName)
                return !_page.Document.GetOptionalContentGroupConfig().OffByDefault.Contains(directName.Value);

            if (resolved is not Excise.Core.Primitives.PdfDictionary dict)
                return true;

            var type = dict.GetNameOrNull("Type");
            return type switch
            {
                "OCG" => IsOptionalContentGroupVisible(optionalContentObject, dict),
                "OCMD" => IsOptionalContentMembershipVisible(dict, guard),
                _ => dict.GetOptional("OC") is { } nested
                    ? IsOptionalContentObjectVisible(nested, guard)
                    : true,
            };
        }
        finally
        {
            guard.Exit();
        }
    }

    private bool IsOptionalContentMembershipVisible(
        Excise.Core.Primitives.PdfDictionary membership, OptionalContentWalkGuard guard)
    {
        if (membership.GetOptional("VE") is { } visibilityExpression)
            return EvaluateOptionalContentVisibilityExpression(visibilityExpression, guard);

        var ocgsObj = membership.GetOptional("OCGs");
        if (ocgsObj == null)
            return true;

        var visibilities = new List<bool>();
        var resolvedOcgs = _page.Document.Resolve(ocgsObj);
        if (resolvedOcgs is Excise.Core.Primitives.PdfArray ocgArray)
        {
            foreach (var ocg in ocgArray)
                visibilities.Add(IsOptionalContentObjectVisible(ocg, guard));
        }
        else
        {
            visibilities.Add(IsOptionalContentObjectVisible(ocgsObj, guard));
        }

        if (visibilities.Count == 0)
            return true;

        var policy = membership.GetNameOrNull("P") ?? "AnyOn";
        return policy switch
        {
            "AllOn" => visibilities.All(v => v),
            "AnyOff" => visibilities.Any(v => !v),
            "AllOff" => visibilities.All(v => !v),
            _ => visibilities.Any(v => v),
        };
    }

    private bool EvaluateOptionalContentVisibilityExpression(
        Excise.Core.Primitives.PdfObject expressionObject, OptionalContentWalkGuard guard)
    {
        Excise.Core.Primitives.PdfObject resolved;
        try { resolved = _page.Document.Resolve(expressionObject); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return true; }

        // Pass the reference, not the resolved dictionary, so OCG identity and the
        // cycle guard see the object the file named.
        if (resolved is Excise.Core.Primitives.PdfDictionary)
            return IsOptionalContentObjectVisible(expressionObject, guard);

        if (resolved is not Excise.Core.Primitives.PdfArray expression || expression.Count == 0)
            return true;

        var op = expression[0] as PdfName;
        if (op == null)
            return true;

        if (!guard.TryEnter(expressionObject))
            return true;

        try
        {
            return op.Value switch
            {
                "And" => EvaluateVisibilityOperands(expression, guard).All(v => v),
                "Or" => EvaluateVisibilityOperands(expression, guard).Any(v => v),
                "Not" => expression.Count < 2 || !EvaluateOptionalContentVisibilityExpression(expression[1], guard),
                _ => true,
            };
        }
        finally
        {
            guard.Exit();
        }
    }

    private IEnumerable<bool> EvaluateVisibilityOperands(
        Excise.Core.Primitives.PdfArray expression, OptionalContentWalkGuard guard)
    {
        for (var i = 1; i < expression.Count; i++)
            yield return EvaluateOptionalContentVisibilityExpression(expression[i], guard);
    }

    private bool IsOptionalContentGroupVisible(
        Excise.Core.Primitives.PdfObject ocgObject,
        Excise.Core.Primitives.PdfDictionary ocg)
    {
        var defaultConfig = GetOptionalContentDefaultConfig();
        if (defaultConfig == null)
            return true;

        if (_options.PrintIntent && PrintStateFromUsage(defaultConfig, ocgObject, ocg) is { } prints)
            return prints;

        if (IsOcgListed(defaultConfig.GetOptional("OFF"), ocgObject, ocg))
            return false;

        if (IsOcgListed(defaultConfig.GetOptional("ON"), ocgObject, ocg))
            return true;

        return !string.Equals(defaultConfig.GetNameOrNull("BaseState"), "OFF", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a layer prints, from the usage settings the configuration applies when printing
    /// (<c>/AS</c>, §8.11.4.4 and §8.11.4.5). Null when they say nothing about this layer, whose normal
    /// state then holds. One OFF outweighs any ON.
    /// </summary>
    private bool? PrintStateFromUsage(
        Excise.Core.Primitives.PdfDictionary config,
        Excise.Core.Primitives.PdfObject ocgObject,
        Excise.Core.Primitives.PdfDictionary ocg)
    {
        if (Resolved(config, "AS") is not Excise.Core.Primitives.PdfArray applications ||
            Resolved(ocg, "Usage") is not Excise.Core.Primitives.PdfDictionary usage)
        {
            return null;
        }

        bool? prints = null;
        foreach (var item in applications)
        {
            if (_page.Document.Resolve(item) is not Excise.Core.Primitives.PdfDictionary application ||
                application.GetNameOrNull("Event") != "Print" ||
                !IsOcgListed(application.GetOptional("OCGs"), ocgObject, ocg) ||
                Resolved(application, "Category") is not Excise.Core.Primitives.PdfArray categories)
            {
                continue;
            }

            foreach (var category in categories)
            {
                var state = (category as PdfName)?.Value switch
                {
                    "Print" => (Resolved(usage, "Print") as Excise.Core.Primitives.PdfDictionary)?.GetNameOrNull("PrintState"),
                    "View" => (Resolved(usage, "View") as Excise.Core.Primitives.PdfDictionary)?.GetNameOrNull("ViewState"),
                    "Export" => (Resolved(usage, "Export") as Excise.Core.Primitives.PdfDictionary)?.GetNameOrNull("ExportState"),
                    _ => null,
                };
                if (state == "OFF")
                    return false;
                if (state == "ON")
                    prints = true;
            }
        }
        return prints;

        Excise.Core.Primitives.PdfObject Resolved(Excise.Core.Primitives.PdfDictionary owner, string key) =>
            _page.Document.Resolve(owner.GetOptional(key) ?? PdfNull.Instance);
    }

    private Excise.Core.Primitives.PdfDictionary? GetOptionalContentDefaultConfig()
    {
        var ocPropsObj = _page.Document.Catalog.GetOptional("OCProperties");
        if (_page.Document.Resolve(ocPropsObj ?? PdfNull.Instance) is not Excise.Core.Primitives.PdfDictionary ocProps)
            return null;

        return _page.Document.Resolve(ocProps.GetOptional("D") ?? PdfNull.Instance)
            as Excise.Core.Primitives.PdfDictionary;
    }

    private bool IsOcgListed(
        Excise.Core.Primitives.PdfObject? listObject,
        Excise.Core.Primitives.PdfObject ocgObject,
        Excise.Core.Primitives.PdfDictionary ocg)
    {
        if (_page.Document.Resolve(listObject ?? PdfNull.Instance) is not Excise.Core.Primitives.PdfArray list)
            return false;

        foreach (var item in list)
        {
            if (ReferencesSameObject(item, ocgObject, ocg))
                return true;
        }

        return false;
    }

    private bool ReferencesSameObject(
        Excise.Core.Primitives.PdfObject item,
        Excise.Core.Primitives.PdfObject ocgObject,
        Excise.Core.Primitives.PdfDictionary ocg)
    {
        if (item is PdfReference itemRef && ocgObject is PdfReference ocgRef)
            return itemRef == ocgRef;

        if (item is PdfReference refItem &&
            ocg.ObjectNumber == refItem.ObjectNum &&
            ocg.GenerationNumber == refItem.Generation)
            return true;

        var resolvedItem = _page.Document.Resolve(item);
        if (resolvedItem is Excise.Core.Primitives.PdfDictionary itemDict)
        {
            if (itemDict.ObjectNumber.HasValue && ocg.ObjectNumber.HasValue)
                return itemDict.ObjectNumber == ocg.ObjectNumber &&
                       itemDict.GenerationNumber == ocg.GenerationNumber;

            return ReferenceEquals(itemDict, ocg);
        }

        return false;
    }

    private bool SuppressHiddenOptionalContentPaint(ContentOperatorKind kind)
    {
        switch (kind)
        {
            case ContentOperatorKind.StrokePath:
            case ContentOperatorKind.CloseAndStrokePath:
            case ContentOperatorKind.FillPath:
            case ContentOperatorKind.FillPathLegacy:
            case ContentOperatorKind.FillPathEvenOdd:
            case ContentOperatorKind.FillAndStrokePath:
            case ContentOperatorKind.FillAndStrokePathEvenOdd:
            case ContentOperatorKind.CloseFillAndStrokePath:
            case ContentOperatorKind.CloseFillAndStrokePathEvenOdd:
                DiscardCurrentPath();
                return true;
            case ContentOperatorKind.PaintXObject:
            case ContentOperatorKind.PaintInlineImage:
            case ContentOperatorKind.PaintShading:
                return true;
            default:
                return false;
        }
    }

    private void DiscardCurrentPath()
    {
        _pendingClipEvenOdd = null;
        _currentPath?.Dispose();
        _currentPath = null;
    }

    private static double Number(IReadOnlyList<PdfObject> operands, int index)
        => index >= 0 && index < operands.Count && operands[index].TryGetNumber(out var value)
            ? value
            : 0;

    private static string Name(IReadOnlyList<PdfObject> operands, int index)
        => index >= 0 && index < operands.Count && operands[index] is PdfName name
            ? name.Value
            : string.Empty;

    #region State Management

    private void SaveState()
    {
        // §8.4.1 Table 52 puts the TEXT parameters (font + size, Tc, Tw, Tz,
        // TL, Ts, Tr) in the GRAPHICS state, so `q` saves them and `Q` restores
        // them. The renderer did not until #986 — the third state machine
        // carrying #983's defect, after ContentStreamParser and TextExtractor
        // (one machine since #992). MEASURED on the #983 fixture at 72 dpi,
        // `q BT /F1 36 Tf 2 Tc … ET Q` followed by an unstyled run: excise drew
        // the post-Q line 76 px wide and 28 px tall where mutool, pdftocairo
        // and Ghostscript all draw it 26 px wide and 10 px tall — the leaked
        // 36 pt and 2 Tc, still applied.
        Excise.Core.Content.ContentStreamWalker.ThrowIfTooManySavedStates(_stateStack.Count);
        var saved = _state.Clone();
        saved.SavedTextParameters = CaptureTextParameters();
        _stateStack.Push(saved);
        _canvas.Save();
    }

    private void RestoreState()
    {
        if (_stateStack.Count > _stateStackFloor)
        {
            _state = _stateStack.Pop();
            if (_state.SavedTextParameters is { } restored)
                RestoreTextParameters(restored);
            _canvas.Restore();
        }
    }

    /// <summary>Set the #1901 floor for a nested stream; returns the invoker's floor to restore.</summary>
    private int EnterNestedStateStackFloor()
    {
        var invokerFloor = _stateStackFloor;
        _stateStackFloor = _stateStack.Count;
        return invokerFloor;
    }

    /// <summary>
    /// The Table 52 text parameters in force right now, for the <c>q</c> that
    /// is about to push. The text matrix is deliberately not part of this — see
    /// <see cref="TextParameterSnapshot"/>.
    /// </summary>
    private TextParameterSnapshot CaptureTextParameters() => new(
        _textState.FontName,
        DrawingFontSize,
        DrawingCharSpacing,
        DrawingWordSpacing,
        DrawingHorizontalScale,
        DrawingTextLeading,
        DrawingTextRise,
        DrawingRenderMode,
        _currentFont);

    private void RestoreTextParameters(in TextParameterSnapshot s)
    {
        _textState.FontName = s.FontName;
        _textState.FontSize = s.FontSize;
        _textState.CharSpacing = s.CharSpacing;
        _textState.WordSpacing = s.WordSpacing;
        _textState.HorizontalScale = s.HorizontalScale;
        _textState.TextLeading = s.TextLeading;
        _textState.TextRise = s.TextRise;
        _textState.RenderMode = s.RenderMode;
        _currentFont = s.Font;
    }

    private void ApplyTransform(ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        // Only non-finite and astronomically large components are limited:
        // veraPDF A019-pdfa2-pass-* puts ±FLT_MAX in `cm` to check the reader
        // neither overflows Skia's float CTM into NaN/Inf nor freezes. The
        // limit is the path-coordinate one (#2237): ±32767 is not a limit on
        // reals in ISO 32000-2 Annex C, and clamping a legal
        // `18600 0 0 19725 0 -39452.8 cm` to it moved an image ~143 px
        // (pdfjs 22060_A1_01_Plans); MuPDF, Ghostscript and Poppler do not.
        var a = ClampMatrix(Number(operands, 0));
        var b = ClampMatrix(Number(operands, 1));
        var c = ClampMatrix(Number(operands, 2));
        var d = ClampMatrix(Number(operands, 3));
        var e = ClampMatrix(Number(operands, 4));
        var f = ClampMatrix(Number(operands, 5));

        var matrix = new SKMatrix(a, c, e, b, d, f, 0, 0, 1);
        _canvas.Concat(in matrix);
    }

    private static SKMatrix Concat(SKMatrix first, SKMatrix second)
    {
        return new SKMatrix(
            first.ScaleX * second.ScaleX + first.SkewX * second.SkewY,
            first.ScaleX * second.SkewX + first.SkewX * second.ScaleY,
            first.ScaleX * second.TransX + first.SkewX * second.TransY + first.TransX,
            first.SkewY * second.ScaleX + first.ScaleY * second.SkewY,
            first.SkewY * second.SkewX + first.ScaleY * second.ScaleY,
            first.SkewY * second.TransX + first.ScaleY * second.TransY + first.TransY,
            0,
            0,
            1);
    }

    private const float MatrixComponentMax = PathCoordinateMax;
    private static float ClampMatrix(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return 0f;
        if (v > MatrixComponentMax) return MatrixComponentMax;
        if (v < -MatrixComponentMax) return -MatrixComponentMax;
        return (float)v;
    }

    #endregion

    #region Color Conversion

    private static SKColor GrayToColor(double gray)
    {
        var g = (byte)Math.Clamp(gray * 255, 0, 255);
        return new SKColor(g, g, g);
    }

    private static SKColor RgbToColor(double r, double g, double b)
    {
        return new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255));
    }

    private SKColor DeviceCmykToColor(DeviceCmykColor color, byte alpha = 255)
    {
        var (r, g, b) = DeviceCmykToRgb(color);
        return new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255),
            alpha);
    }

    /// <summary>
    /// #1425: routes through the same cached interpolation lattice the
    /// image-decode path already uses (Excise.Rendering/ImageColorConverter,
    /// #1350/#949) instead of calling PreviewColorSpace.ToRgb -- and, for an
    /// ICC-backed (OutputIntent) preview space, PdfIccProfile.ToRgb -- fresh
    /// per pixel. Called from every DeviceCMYK transparency-group composite
    /// and blend-mode paint pixel (see SkiaRenderer.XObjects.cs and
    /// SkiaRenderer.Paths.cs call sites). #949 only audited the image paths;
    /// this closes the gap it left on the vector side. Falls back to the
    /// original per-call path when no lattice is available (PreviewColorSpace
    /// is never Lab-PCS or an unusual component count in practice -- DeviceCMYK
    /// is always 4 components -- but the fallback keeps this correct either way).
    /// </summary>
    private (double R, double G, double B) DeviceCmykToRgb(DeviceCmykColor color)
    {
        // The preview space never changes for a context, so resolve its converter once
        // instead of a ConditionalWeakTable lookup for every pixel of every group sync.
        if (!_cmykPreviewConverterResolved)
        {
            _cmykPreviewConverter = ImageColorConverter.For(_deviceCmyk.PreviewColorSpace);
            _cmykPreviewConverterResolved = true;
        }

        var converter = _cmykPreviewConverter;
        if (converter != null)
        {
            // A group sync converts the retained backdrop pixel by pixel, and most
            // neighbours are the same ink (paper, a flat fill). Reuse the last result
            // when all four components are bit-identical, so the answer is exactly what
            // the lattice would return, never an approximation of it.
            var cBits = BitConverter.DoubleToInt64Bits(color.C);
            var mBits = BitConverter.DoubleToInt64Bits(color.M);
            var yBits = BitConverter.DoubleToInt64Bits(color.Y);
            var kBits = BitConverter.DoubleToInt64Bits(color.K);
            if (_lastCmykMemoValid &&
                cBits == _lastCmykC && mBits == _lastCmykM && yBits == _lastCmykY && kBits == _lastCmykK)
            {
                return _lastCmykRgb;
            }

            Span<double> values = stackalloc double[4] { color.C, color.M, color.Y, color.K };
            var (r, g, b) = converter.ToRgb(values);
            _lastCmykRgb = (r / 255.0, g / 255.0, b / 255.0);
            _lastCmykC = cBits;
            _lastCmykM = mBits;
            _lastCmykY = yBits;
            _lastCmykK = kBits;
            _lastCmykMemoValid = true;
            return _lastCmykRgb;
        }

        return _deviceCmyk.PreviewColorSpace.ToRgb(new[] { color.C, color.M, color.Y, color.K });
    }

    /// <summary>
    /// The colour a retained DeviceCMYK backdrop pixel shows in THIS context's
    /// bitmap. A group bitmap stores the group's own colour and alpha, so the
    /// colour is written as it is and the alpha travels in the pixel (the
    /// enclosing composite applies it). The page bitmap is opaque paper, so
    /// there the page group's result has to be composited with the paper here,
    /// in the group's blending space (ISO 32000-2 §11.4.7):
    /// <c>C = (1 - αg) × W + αg × Cg</c>, where the page group itself starts
    /// from a TRANSPARENT backdrop (α0 = 0), which is why an unpainted backdrop
    /// pixel has alpha 0. Writing <c>Cg</c> without <c>αg</c> drew a
    /// <c>/ca 0.5</c> black fill as solid black on every DeviceCMYK page group
    /// (#2172).
    /// </summary>
    private (double R, double G, double B) DeviceCmykBackdropToBitmapRgb(DeviceCmykColor color, double alpha)
    {
        if (_isDeviceCmykGroupBitmap || alpha >= 1)
            return DeviceCmykToRgb(color);

        var a = Math.Clamp(alpha, 0, 1);
        var paper = _options.BackgroundColor;
        var w = RgbToDeviceCmyk(paper.Red / 255.0, paper.Green / 255.0, paper.Blue / 255.0);
        return DeviceCmykToRgb(new DeviceCmykColor(
            (a * color.C) + ((1 - a) * w.C),
            (a * color.M) + ((1 - a) * w.M),
            (a * color.Y) + ((1 - a) * w.Y),
            (a * color.K) + ((1 - a) * w.K)));
    }

    private static SKColor CmykToColor(double c, double m, double y, double k)
    {
        var (r, g, b) = PdfColorSpace.ConvertDeviceCmykToRgb(c, m, y, k);
        return RgbToColor(r, g, b);
    }

    #endregion

    #region Extended Graphics State (gs operator)

    private void ApplyExtGState(string nameOperand)
    {
        // Remove leading / if present
        var name = nameOperand.TrimStart('/');
        var extGState = ResolveExtGStateFromActiveResources(name);
        if (extGState == null)
            return;

        // Every other entry is the walker's (#2386 step 6): ExecuteWalked reads it after the gs.

        // /Font — §8.4.5 Table 58: [ fontRef size ]. Equivalent to Tf, except
        // the font arrives as a DIRECT REFERENCE to a font dictionary rather
        // than as a name to look up in /Resources /Font.
        //
        // Nine corpus pages (veraPDF 6-1-12-t02 x5, TWG A001 x4) rendered blank
        // because of this. Their content streams carry no Tf at all and their
        // pages carry no /Font resource — the font and its size come solely
        // from the ExtGState. Nothing was missing from the font machinery:
        // their subsets have an ordinary (3,1) cmap that resolves the glyph
        // with an outline. The state key was simply never read, so the text
        // had no font and drew nothing.
        //
        // Those nine were filed under #886 ("code->GID mapping fails on
        // embedded subsets") because the clustering script matched /FontFile in
        // the document. They are not font-program bugs.
        if (extGState.ContainsKey("Font") &&
            ResolveArray(extGState, "Font") is { Count: >= 2 } fontEntry)
        {
            if (_page.Document.Resolve(fontEntry[0]) is Excise.Core.Primitives.PdfDictionary gsFontDict &&
                TryGetResolvedNumber(_page.Document.Resolve(fontEntry[1]), out var gsFontSize))
            {
                _textState.FontSize = (float)gsFontSize;
                _currentFont = ResolveKeptRenderFont(_textState.FontName ?? string.Empty, gsFontDict);
            }
        }
    }

    /// <summary>What an <c>/SMask</c> graphics-state value resolves to.</summary>
    private enum SoftMaskResolution
    {
        /// <summary>A mask dictionary with <c>/S /None</c>: no mask applies.</summary>
        Disabled,

        /// <summary>No <c>/G</c>, or <c>/G</c> is not a stream: nothing can be rendered.</summary>
        Unusable,

        /// <summary>The mask stream resolved.</summary>
        Usable,
    }

    /// <summary>
    /// Resolve an <c>/SMask</c> value ONCE for both the Skia layer path
    /// (<see cref="RenderWithCurrentSoftMask"/>) and the DeviceCMYK group path
    /// (#1395), so the two cannot come to disagree about what a mask is.
    /// <paramref name="maskLookupObject"/> is the unresolved <c>/G</c> value for a
    /// mask dictionary, or the resolved object itself otherwise — exactly what
    /// the soft-mask decoder was handed before this was factored out.
    /// </summary>
    private SoftMaskResolution ResolveSoftMask(
        Excise.Core.Primitives.PdfObject softMaskSource,
        out Excise.Core.Primitives.PdfObject maskLookupObject,
        out Excise.Core.Primitives.PdfStream? maskStream,
        out Excise.Core.Primitives.PdfDictionary? maskDictionary)
    {
        var resolvedSoftMask = _page.Document.Resolve(softMaskSource) ?? softMaskSource;
        maskLookupObject = resolvedSoftMask;
        maskStream = null;
        maskDictionary = null;
        if (resolvedSoftMask is Excise.Core.Primitives.PdfDictionary softMaskDictionary)
        {
            maskDictionary = softMaskDictionary;
            var smaskMode = softMaskDictionary.GetNameOrNull("S");
            if (string.Equals(smaskMode, "None", StringComparison.Ordinal))
                return SoftMaskResolution.Disabled;

            var softMaskStreamObj = softMaskDictionary.GetOptional("G");
            if (softMaskStreamObj == null)
                return SoftMaskResolution.Unusable;

            resolvedSoftMask = _page.Document.Resolve(softMaskStreamObj) ?? softMaskStreamObj;
            maskLookupObject = softMaskStreamObj;
        }

        if (resolvedSoftMask is not Excise.Core.Primitives.PdfStream stream)
            return SoftMaskResolution.Unusable;

        maskStream = stream;
        return SoftMaskResolution.Usable;
    }

    /// <summary>
    /// Draw <paramref name="drawAction"/> through the current soft mask.
    ///
    /// <para><paramref name="layerAlpha"/> is the constant alpha the finished
    /// layer is composited back with. It defaults to 1 because every path and
    /// text caller passes the SAME <see cref="SKPaint"/> it draws with, so the
    /// object's <c>/ca</c> is already inside the layer — putting it on the
    /// layer as well applied it TWICE (#1393). Measured on a red rect under a
    /// 0.25 luminosity mask with <c>/ca 0.5</c>: excise produced alpha 0.0625
    /// where Ghostscript, mutool and pdftocairo all produce 0.125.</para>
    ///
    /// <para>The form-group caller is the exception and passes it explicitly:
    /// there the group's contents are drawn at full alpha (its
    /// <c>DrawFormContent</c> resets <c>FillAlpha</c>/<c>StrokeAlpha</c> to 1)
    /// precisely because the group's alpha applies to the composited group as a
    /// whole, not per object inside it.</para>
    /// </summary>
    internal void RenderWithCurrentSoftMask(
        Action drawAction,
        SKPaint sourcePaint,
        SKRect? preferredBounds = null,
        bool seedBackdrop = false,
        float layerAlpha = 1f,
        bool removeBackdropUnderBlend = false)
    {
        if (GoesOnPaperAsPicture(preferredBounds ?? CurrentInkBounds(sourcePaint), sourcePaint.BlendMode, sourcePaint.Color.Alpha / 255f))
            return;

        if (CurrentSoftMask == null)
        {
            drawAction();
            return;
        }

        var resolution = ResolveSoftMask(
            CurrentSoftMask,
            out var maskLookupObject,
            out var resolvedMaskStream,
            out var maskDictionary);
        if (resolution == SoftMaskResolution.Disabled)
        {
            drawAction();
            return;
        }

        if (resolution != SoftMaskResolution.Usable ||
            resolvedMaskStream is not Excise.Core.Primitives.PdfStream maskStream)
        {
            drawAction();
            return;
        }

        if (!TryGetLayerBounds(preferredBounds, out var maskBounds))
        {
            drawAction();
            return;
        }

        var (maskWidth, maskHeight) = EstimateSoftMaskBitmapSize(maskBounds);
        var maskKey = new SoftMaskBitmapKey(
            CurrentSoftMask,
            maskStream,
            maskDictionary,
            maskWidth,
            maskHeight,
            maskBounds,
            _canvas.TotalMatrix,
            CurrentSoftMaskSpace());
        // An /Alpha mask is the group's own alpha, already in the bitmap's
        // alpha channel (RenderFormSoftMaskIntoBitmap renders it over a
        // transparent backdrop); only a /Luminosity mask needs the luma
        // conversion (#2172).
        var isAlphaMask = IsAlphaSoftMask(maskDictionary) &&
            string.Equals(maskStream.GetNameOrNull("Subtype"), "Form", StringComparison.Ordinal);
        var maskBitmap = AcquireSoftMaskBitmap(
            maskKey,
            () =>
            {
                using var decoded = DecodeSoftMaskBitmap(
                    maskLookupObject,
                    maskStream,
                    maskWidth,
                    maskHeight,
                    maskBounds,
                    maskDictionary);
                // §11.6.5.2 /TR maps the computed mask value to the actual one;
                // /Identity and an absent /TR leave it as computed.
                return decoded == null
                    ? null
                    : CreateSoftMaskAlphaPlane(decoded, luminosity: !isAlphaMask, CreateSoftMaskTransferTable(maskDictionary));
            },
            out var ownsMaskBitmap);
        using var ownedMaskBitmap = ownsMaskBitmap ? maskBitmap : null;

        if (maskBitmap == null)
        {
            drawAction();
            return;
        }

        // The mask value reaches the blend as the source ALPHA of this draw.
        void DrawMask(SKBlendMode blendMode, SKBlender? blender = null)
        {
            // The plane is the mask value as alpha (black, so only alpha reaches the blend).
            using var maskPaint = new SKPaint
            {
                BlendMode = blendMode,
                IsAntialias = _options.AntiAlias
            };
            // Setting a null Blender would reset the mode to SrcOver.
            if (blender != null)
                maskPaint.Blender = blender;
            _canvas.DrawBitmap(maskBitmap, maskBounds, maskPaint);
        }

        // #2244: a non-isolated group under a non-Normal invocation /BM
        // whose contents blend too. The mask is applied to the
        // backdrop-removed group like any isolated group's.
        if (removeBackdropUnderBlend)
        {
            using var invocationPaint = new SKPaint
            {
                BlendMode = sourcePaint.BlendMode,
                Color = SKColors.White.WithAlpha((byte)Math.Clamp(layerAlpha * 255f, 0f, 255f)),
                IsAntialias = sourcePaint.IsAntialias,
            };
            if (TryRenderNonIsolatedGroupUnderBlend(drawAction, maskBounds, invocationPaint, DrawMask))
                return;
        }

        // A non-isolated group's backdrop is the PARENT layer's pixels in
        // maskBounds: the backdrop of a nested group as well as of a
        // page-level one (#2234).
        if (seedBackdrop &&
            SoftMaskBackdropLerp.TryCreateRestoreBlender(layerAlpha, out var restoreBlender))
        {
            RenderNonIsolatedThroughSoftMask(drawAction, maskBounds, restoreBlender!, DrawMask);
            return;
        }

        using var layerPaint = new SKPaint
        {
            BlendMode = sourcePaint.BlendMode,
            // Only the ALPHA of a SaveLayer paint matters; the RGB is unused.
            Color = SKColors.White.WithAlpha(
                (byte)Math.Clamp(layerAlpha * 255f, 0f, 255f)),
            IsAntialias = sourcePaint.IsAntialias
        };

        // Soft-mask compositing is the same as images: draw content in an
        // offscreen layer, then apply mask luminance with DstIn. For an
        // isolated group SrcOver of the masked layer is §11.4.4. The seed is
        // only reached when the lerp blenders failed to compile, and then
        // over-covers a partial backdrop as described above.
        var layerSaveCount = SaveGroupLayer(maskBounds, layerPaint, seedBackdrop);
        try
        {
            drawAction();
            DrawMask(SKBlendMode.DstIn);
        }
        finally
        {
            _canvas.RestoreToCount(layerSaveCount);
        }
    }

    /// <summary>
    /// #2243: composite a NON-isolated group through a soft mask exactly.
    /// §11.4.4 for a Normal invocation, with the group's objects composited
    /// onto the backdrop B to give L and f = ca × mask per pixel, reduces in
    /// premultiplied form to the lerp
    ///
    /// <code>    result = B + f·(L − B)</code>
    ///
    /// for any blend modes inside the group and any backdrop alpha a0 (the
    /// same reduction #2234 uses for constant alpha). Masking L with DstIn and
    /// restoring with SrcOver gives f·L + (1 − f·aL)·B instead, which counts B
    /// twice wherever aL &lt; 1: a backdrop of alpha 0.5 the group does not
    /// paint went from 0.5 to 0.625 at f = 0.5.
    ///
    /// <para>No single Skia blend can be the lerp: a blender sees one source
    /// and one destination pixel (runtime blenders have no
    /// <c>sk_FragCoord</c> to sample the mask with), and the lerp needs f·L
    /// and f next to B — five numbers in four channels. So the per-pixel
    /// difference L − B is carried instead, which is four numbers:</para>
    /// <list type="number">
    /// <item>The outer layer is seeded with B (so the inner one can be).</item>
    /// <item>The inner layer is seeded with B and the group is drawn into it,
    ///   giving L. It restores onto the outer layer through
    ///   <see cref="SoftMaskBackdropLerp.Difference"/>: D = (L − B)/2 + k,
    ///   k = 128/255, which keeps the signed difference inside [0, 1] (Skia
    ///   clamps a negative layer value even in an F16 layer).</item>
    /// <item>The mask is drawn onto the outer layer through
    ///   <see cref="SoftMaskBackdropLerp.ScaleByMask"/>:
    ///   (D − k)·m + k = m·(L − B)/2 + k.</item>
    /// <item>The outer layer restores onto B through the restore blender:
    ///   B + 2·ca·(src − k) = B + ca·m·(L − B).</item>
    /// </list>
    /// <para>k is 128/255, not 0.5, so that it is an exact 8-bit value: where
    /// L = B, or m = 0, every step returns B byte for byte. The halving costs
    /// one bit, so a pixel the group paints can be up to two levels off the
    /// exact value (measured on 2,000 random backdrop, group and mask
    /// values).</para>
    /// </summary>
    private void RenderNonIsolatedThroughSoftMask(
        Action drawAction,
        SKRect maskBounds,
        SKBlender restoreBlender,
        Action<SKBlendMode, SKBlender?> drawMask)
    {
        using var restorePaint = new SKPaint { Blender = restoreBlender };
        var outerSaveCount = SaveGroupLayer(maskBounds, restorePaint, initializeWithBackdrop: true);
        try
        {
            using var differencePaint = new SKPaint { Blender = SoftMaskBackdropLerp.Difference };
            var innerSaveCount = _canvas.SaveLayer(new SKCanvasSaveLayerRec
            {
                Paint = differencePaint,
                Flags = SKCanvasSaveLayerRecFlags.InitializeWithPrevious,
            });
            try
            {
                drawAction();
            }
            finally
            {
                _canvas.RestoreToCount(innerSaveCount);
            }

            drawMask(SKBlendMode.SrcOver, SoftMaskBackdropLerp.ScaleByMask);
        }
        finally
        {
            _canvas.RestoreToCount(outerSaveCount);
            restoreBlender.Dispose();
        }
    }

    /// <summary>
    /// #2244: composite a NON-isolated group under a non-Normal invocation
    /// blend mode, exactly. §11.4.4 composites the group's elements onto the
    /// backdrop (a0, C0), giving (an, Cn), removes the backdrop,
    ///
    /// <code>    C = Cn + (Cn − C0)·(a0/agn − a0)</code>
    ///
    /// and composites (agn, C) with the invocation's /BM, /ca and mask. With
    /// premultiplied P0 = a0·C0 and Pn = an·Cn, and an = a0 + agn − a0·agn,
    /// multiplying by agn gives, for any a0,
    ///
    /// <code>    agn·C = (Pn − P0) + agn·P0</code>
    ///
    /// so the backdrop-removed group is an ordinary premultiplied pixel and
    /// Skia's own blend mode and the DstIn mask finish the job as they do for
    /// an isolated group. agn is the group's alpha alone: blend modes never
    /// change alpha, so a second, transparent-backdrop pass of the group gives
    /// it. The isolated layer used before is the same thing with Pn − P0
    /// replaced by the isolated colour, exact only when the contents are all
    /// Normal: a Multiply inside then saw no backdrop.
    ///
    /// <para>The signed Pn − P0 (|Pn − P0| ≤ agn) travels biased, as in
    /// <see cref="RenderNonIsolatedThroughSoftMask"/>:</para>
    /// <list type="number">
    /// <item>X, seeded with P0, restored with the invocation paint.</item>
    /// <item>Y inside X, seeded with P0, restored through
    ///   <see cref="GroupBackdropRemoval.Removal"/>.</item>
    /// <item>Z inside Y, seeded, the group drawn (Pn), restored through
    ///   <see cref="GroupBackdropRemoval.Difference"/>: E = h·(Pn − P0) + k,
    ///   opaque.</item>
    /// <item>W inside Y, transparent, the group drawn again (agn), restored
    ///   through <see cref="GroupBackdropRemoval.GroupAlpha"/>:
    ///   (h·(Pn − P0) + k·agn, agn), valid premultiplied since k − h ≥ 0 and
    ///   k + h ≤ 1.</item>
    /// <item>Y onto X: ((src − agn·k)/h + agn·P0, agn), replacing the seed.</item>
    /// </list>
    /// <para>Where the group paints nothing every step gives (0, 0), so X
    /// restores nothing there and the backdrop stays byte for byte.</para>
    /// </summary>
    private bool TryRenderNonIsolatedGroupUnderBlend(
        Action drawAction,
        SKRect bounds,
        SKPaint invocationPaint,
        Action<SKBlendMode, SKBlender?>? drawMask)
    {
        // In the alpha-only pass of an enclosing group only agn is read, and
        // no blend mode changes alpha, so a nested group's isolated layer is
        // exact there. Recursing would draw N nested groups 2^N times.
        if (_groupAlphaPassDepth > 0 ||
            GroupBackdropRemoval.Difference == null ||
            GroupBackdropRemoval.GroupAlpha == null ||
            GroupBackdropRemoval.Removal == null)
        {
            return false;
        }

        var outerSaveCount = SaveGroupLayer(bounds, invocationPaint, initializeWithBackdrop: true);
        try
        {
            using var removalPaint = new SKPaint { Blender = GroupBackdropRemoval.Removal };
            _canvas.SaveLayer(new SKCanvasSaveLayerRec
            {
                Paint = removalPaint,
                Flags = SKCanvasSaveLayerRecFlags.InitializeWithPrevious,
            });

            using var differencePaint = new SKPaint { Blender = GroupBackdropRemoval.Difference };
            using var alphaPaint = new SKPaint { Blender = GroupBackdropRemoval.GroupAlpha };
            RunPassesReusingSoftMasks(
                firstPass: () =>
                {
                    var differenceSaveCount = _canvas.SaveLayer(new SKCanvasSaveLayerRec
                    {
                        Paint = differencePaint,
                        Flags = SKCanvasSaveLayerRecFlags.InitializeWithPrevious,
                    });
                    try
                    {
                        drawAction();
                    }
                    finally
                    {
                        _canvas.RestoreToCount(differenceSaveCount);
                    }
                },
                secondPass: () =>
                {
                    var alphaSaveCount = _canvas.SaveLayer(alphaPaint);
                    _groupAlphaPassDepth++;
                    try
                    {
                        drawAction();
                    }
                    finally
                    {
                        _groupAlphaPassDepth--;
                        _canvas.RestoreToCount(alphaSaveCount);
                    }
                });

            // Y onto X.
            _canvas.Restore();
            drawMask?.Invoke(SKBlendMode.DstIn, null);
        }
        finally
        {
            _canvas.RestoreToCount(outerSaveCount);
        }

        return true;
    }

    /// <summary>Nesting depth of <see cref="TryRenderNonIsolatedGroupUnderBlend"/>'s alpha-only pass.</summary>
    private int _groupAlphaPassDepth;

    /// <summary>
    /// The three runtime blenders of <see cref="TryRenderNonIsolatedGroupUnderBlend"/>
    /// (#2244). h = k − 1/255 = 127/255 keeps every carrier inside [0, 1]
    /// with k + h = 1; k = 128/255 is an exact 8-bit level, so an unpainted
    /// pixel comes out exactly (0, 0).
    /// </summary>
    private static class GroupBackdropRemoval
    {
        private const string K = "(128.0 / 255.0)";
        private const string H = "(127.0 / 255.0)";

        public static readonly SKBlender? Difference = Compile(
            $"half4 main(half4 src, half4 dst) {{ return half4((src.rgb - dst.rgb) * {H} + {K}, 1.0); }}");

        public static readonly SKBlender? GroupAlpha = Compile(
            $"half4 main(half4 src, half4 dst) {{ return half4(dst.rgb - {K} * (1.0 - src.a), src.a); }}");

        public static readonly SKBlender? Removal = Compile(
            $"half4 main(half4 src, half4 dst) {{ return half4((src.rgb - src.a * {K}) / {H} + src.a * dst.rgb, src.a); }}");

        private static SKBlender? Compile(string sksl)
#pragma warning disable CA2000 // #2363: a process-lifetime static; disposing the effect would release it from the blender
            => SKRuntimeEffect.CreateBlender(sksl, out _)?.ToBlender();
#pragma warning restore CA2000
    }

    /// <summary>
    /// The three runtime blenders of <see cref="RenderNonIsolatedThroughSoftMask"/>
    /// (#2243), compiled once. Null when the runtime effect does not compile,
    /// and the caller then keeps the old DstIn/SrcOver composite.
    /// </summary>
    private static class SoftMaskBackdropLerp
    {
        // 128/255: an exact 8-bit level, so L = B and m = 0 are byte-exact.
        private const string Bias = "(128.0 / 255.0)";

        public static readonly SKBlender? Difference = Compile(
            $"half4 main(half4 src, half4 dst) {{ return (src - dst) * 0.5 + {Bias}; }}");

        public static readonly SKBlender? ScaleByMask = Compile(
            $"half4 main(half4 src, half4 dst) {{ return (dst - {Bias}) * src.a + {Bias}; }}");

        private static readonly SKRuntimeEffect? RestoreEffect = SKRuntimeEffect.CreateBlender(
            $"uniform half ca; half4 main(half4 src, half4 dst) {{ return dst + (src - {Bias}) * (2.0 * ca); }}",
            out _);

        public static bool TryCreateRestoreBlender(float ca, out SKBlender? blender)
        {
            blender = null;
            if (Difference == null || ScaleByMask == null || RestoreEffect == null)
                return false;

#pragma warning disable CA2000 // #2363: disposing the builder disposes RestoreEffect, the shared static effect (checked against SkiaSharp 3.119)
            var builder = new SKRuntimeBlenderBuilder(RestoreEffect);
#pragma warning restore CA2000
            builder.Uniforms["ca"] = Math.Clamp(ca, 0f, 1f);
            blender = builder.Build();
            return blender != null;
        }

        private static SKBlender? Compile(string sksl)
#pragma warning disable CA2000 // #2363: a process-lifetime static; disposing the effect would release it from the blender
            => SKRuntimeEffect.CreateBlender(sksl, out _)?.ToBlender();
#pragma warning restore CA2000
    }

    /// <summary>
    /// §11.6.5.2 <c>/TR</c>, the function mapping a soft mask's computed value to the actual
    /// one, as a 256-entry table on the 8-bit mask value. Null when there is nothing to apply:
    /// <c>/TR</c> absent, a name (<c>/Identity</c>), or a function that fails to evaluate,
    /// because a mask that silently becomes something else is worse than a mask left alone.
    /// </summary>
    private byte[]? CreateSoftMaskTransferTable(Excise.Core.Primitives.PdfDictionary? maskDictionary)
    {
        var transferObj = maskDictionary?.GetOptional("TR");
        if (transferObj == null)
            return null;

        var resolved = _page.Document.Resolve(transferObj) ?? transferObj;
        if (resolved is Excise.Core.Primitives.PdfName)
            return null;   // /Identity (or any name): no transform.

        var table = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var input = i / 255.0;
            var evaluated = PdfFunctionEvaluator.Evaluate(transferObj, new[] { input }, _page.Document);
            if (evaluated is not { Length: >= 1 })
                return null;

            table[i] = (byte)Math.Clamp(Math.Round(evaluated[0] * 255.0), 0, 255);
        }

        return table;
    }

    /// <summary>
    /// #2357: the soft mask as an 8-bit alpha plane, ready to composite with no colour
    /// filter. A /Luminosity mask's value is its luminosity (§11.6.5.2, Rec. 709 weights,
    /// those of <c>SKColorFilter.CreateLumaColor</c>), an /Alpha mask's its alpha; then
    /// <paramref name="transfer"/> (<c>/TR</c>) applies.
    ///
    /// <para>Skia's luma filter runs its float pipeline over every composited pixel, about
    /// four times the cost of the plain draw. Rounding the mask to 8 bits first moves some
    /// composited bytes by one level (Marc accepted that on #2357); it cannot move one
    /// further, because the rounded value is within half a level of the exact one.</para>
    /// </summary>
    internal static SKBitmap CreateSoftMaskAlphaPlane(SKBitmap mask, bool luminosity, byte[]? transfer)
    {
        var width = mask.Width;
        var height = mask.Height;
        var plane = new SKBitmap(new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul));
        var output = SkiaBitmapPixelBuffer.GetWritableSpan(plane);
        var outputRowBytes = plane.RowBytes;
        var info = mask.Info;
        var pixels = mask.GetPixelSpan();
        // The luma filter reads UNPREMULTIPLIED colour: a translucent premultiplied pixel goes
        // through GetPixel, which un-premultiplies.
        var direct = !pixels.IsEmpty && info.ColorType is SKColorType.Rgba8888 or SKColorType.Bgra8888;
        var premultiplied = info.AlphaType == SKAlphaType.Premul;
        var redOffset = info.ColorType == SKColorType.Bgra8888 ? 2 : 0;
        var blueOffset = 2 - redOffset;
        var rowBytes = mask.RowBytes;
        for (var y = 0; y < height; y++)
        {
            var row = y * rowBytes;
            var outputRow = y * outputRowBytes;
            for (var x = 0; x < width; x++)
            {
                byte value;
                var offset = row + (x * 4);
                if (direct && (!luminosity || !premultiplied || pixels[offset + 3] == 255))
                {
                    value = luminosity
                        ? Luminosity(pixels[offset + redOffset], pixels[offset + 1], pixels[offset + blueOffset])
                        : info.AlphaType == SKAlphaType.Opaque ? (byte)255 : pixels[offset + 3];
                }
                else
                {
                    var color = mask.GetPixel(x, y);
                    value = luminosity ? Luminosity(color.Red, color.Green, color.Blue) : color.Alpha;
                }

                output[outputRow + x] = transfer == null ? value : transfer[value];
            }
        }

        return plane;

        static byte Luminosity(byte red, byte green, byte blue)
            => (byte)Math.Min(255, (int)((0.2126f * red) + (0.7152f * green) + (0.0722f * blue) + 0.5f));
    }

    /// <summary>
    /// Open a group layer over <paramref name="localBounds"/>, optionally
    /// initialised with the pixels beneath it — the parent layer's, or the
    /// page's — which is a non-isolated group's backdrop (§11.4.4, #2234).
    /// Returns the save count to <c>RestoreToCount</c>.
    ///
    /// <para>⚠️ The layer is bounded by a device-space clip, NOT by
    /// <c>SKCanvasSaveLayerRec.Bounds</c>: in SkiaSharp 3.119.4 a layer opened
    /// with <c>Bounds</c> set composites nothing back for any paint without a
    /// blender (measured on a 20x20 raster: a red rect drawn into it never
    /// reached the canvas, with or without <c>InitializeWithPrevious</c>).
    /// The clip is rounded out in device space so an antialiased edge pixel
    /// of the group is not cut.</para>
    /// </summary>
    private int SaveGroupLayer(SKRect localBounds, SKPaint paint, bool initializeWithBackdrop)
    {
        var saveCount = _canvas.Save();
        var matrix = _canvas.TotalMatrix;
        var device = matrix.MapRect(localBounds);
        var deviceRect = new SKRect(
            MathF.Floor(device.Left), MathF.Floor(device.Top),
            MathF.Ceiling(device.Right), MathF.Ceiling(device.Bottom));
        _canvas.ResetMatrix();
        _canvas.ClipRect(deviceRect, SKClipOperation.Intersect, antialias: false);
        _canvas.SetMatrix(in matrix);
        _canvas.SaveLayer(new SKCanvasSaveLayerRec
        {
            Paint = paint,
            Flags = initializeWithBackdrop
                ? SKCanvasSaveLayerRecFlags.InitializeWithPrevious
                : SKCanvasSaveLayerRecFlags.None,
        });
        return saveCount;
    }

    private static SKBlendMode MapBlendMode(string pdfName) => pdfName switch
    {
        "Multiply" => SKBlendMode.Multiply,
        "Screen" => SKBlendMode.Screen,
        "Overlay" => SKBlendMode.Overlay,
        "Darken" => SKBlendMode.Darken,
        "Lighten" => SKBlendMode.Lighten,
        "ColorDodge" => SKBlendMode.ColorDodge,
        "ColorBurn" => SKBlendMode.ColorBurn,
        "HardLight" => SKBlendMode.HardLight,
        "SoftLight" => SKBlendMode.SoftLight,
        "Difference" => SKBlendMode.Difference,
        "Exclusion" => SKBlendMode.Exclusion,
        "Hue" => SKBlendMode.Hue,
        "Saturation" => SKBlendMode.Saturation,
        "Color" => SKBlendMode.Color,
        "Luminosity" => SKBlendMode.Luminosity,
        _ => SKBlendMode.SrcOver,
    };

    #endregion

    #region Clipping Path (W, W* operators) - Issue #295

    private void SetClippingPath(bool evenOdd)
    {
        if (_currentPath == null)
        {
            _pendingClipEvenOdd = evenOdd;
            return;
        }

        _currentPath.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

        // Apply the clipping path to the canvas
        _canvas.ClipPath(_currentPath, SKClipOperation.Intersect, _options.AntiAlias);

        // Note: The path is NOT disposed here - it will be used by the following
        // path-painting operator (like n, S, f) which will dispose it
    }

    private static bool IsPathPainting(string name) => name is
        "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n";

    /// <summary>
    /// Intersect the canvas clip with the walker's newest clipping path (§8.5.4, #2386 step 6g).
    /// The canvas matrix is still the CTM the path was built in.
    /// </summary>
    private void ApplyWalkedClip(Excise.Core.Content.ClipSetting clip)
    {
        using var path = new SKPath
        {
            FillType = clip.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding,
        };
        var p = clip.Points;
        var at = 0;
        foreach (var verb in clip.Verbs)
        {
            switch (verb)
            {
                case Excise.Core.Content.PathVerb.MoveTo:
                    path.MoveTo((float)p[at], (float)p[at + 1]);
                    at += 2;
                    break;
                case Excise.Core.Content.PathVerb.LineTo:
                    path.LineTo((float)p[at], (float)p[at + 1]);
                    at += 2;
                    break;
                case Excise.Core.Content.PathVerb.CurveTo:
                    path.CubicTo((float)p[at], (float)p[at + 1], (float)p[at + 2], (float)p[at + 3], (float)p[at + 4], (float)p[at + 5]);
                    at += 6;
                    break;
                default:
                    path.Close();
                    break;
            }
        }
        _canvas.ClipPath(path, SKClipOperation.Intersect, _options.AntiAlias);
    }

    private void ApplyPendingClipToCurrentPath()
    {
        if (!_pendingClipEvenOdd.HasValue || _currentPath == null)
            return;

        _currentPath.FillType = _pendingClipEvenOdd.Value
            ? SKPathFillType.EvenOdd
            : SKPathFillType.Winding;
        _canvas.ClipPath(_currentPath, SKClipOperation.Intersect, _options.AntiAlias);
        _pendingClipEvenOdd = null;
    }

    #endregion

    #region Inline Images (BI, ID, EI operators) - Issue #297

    private void RenderInlineImage(PdfDictionary imageParams, byte[] dataBytes)
    {
        var dict = NormalizeInlineImageDictionary(imageParams);
        if (!dict.ContainsKey("Width") || !dict.ContainsKey("Height"))
            return;

        // Inline image data may be filter-encoded the same way an
        // image XObject's stream is (FlateDecode for raw RGB, DCTDecode
        // for JPEG, etc.). Build a synthetic PdfStream so the existing
        // RenderImageXObject pipeline handles colour-space resolution
        // and rasterization uniformly.
        var stream = new PdfStream(dict, dataBytes);
        try
        {
            // PdfStream constructed in-process has no cached decoded
            // bytes; PdfStream.DecodedData throws InvalidOperationException
            // until something runs the filter chain. Run it now —
            // RenderImageXObject reads DecodedData when the filter is
            // FlateDecode / RunLength / etc., and EncodedData when it's
            // DCTDecode / JPXDecode (JPEG path stays pass-through).
            if (stream.IsFiltered)
                new Excise.Core.Filters.StreamDecompressor().Decompress(stream);
            RenderImageXObject(stream);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // Single bad inline image shouldn't kill the page.
        }
    }

    private static PdfDictionary NormalizeInlineImageDictionary(PdfDictionary imageParams)
    {
        var dict = new PdfDictionary();
        foreach (var (keyObj, value) in imageParams)
        {
            var key = NormalizeInlineKey(keyObj.Value);
            dict[key] = NormalizeInlineImageValue(key, value);
        }
        return dict;
    }

    private static PdfObject NormalizeInlineImageValue(string key, PdfObject value)
    {
        if (value is PdfName name)
        {
            var expanded = key switch
            {
                "Filter" => ExpandInlineFilter(name.Value),
                "ColorSpace" => ExpandInlineColorSpace(name.Value),
                _ => name.Value,
            };
            return new PdfName(expanded);
        }

        if (value is PdfArray array)
        {
            var normalized = new PdfArray();
            foreach (var item in array)
                normalized.Add(NormalizeInlineImageValue(key, item));
            return normalized;
        }

        if (value is PdfDictionary dict)
        {
            var normalized = new PdfDictionary();
            foreach (var (childKey, childValue) in dict)
                normalized[childKey] = NormalizeInlineImageValue(childKey.Value, childValue);
            return normalized;
        }

        return value;
    }

    /// <summary>
    /// Per Table 91, inline image dicts may use one-or-two-letter
    /// abbreviations in place of the full names — normalize to full so
    /// downstream code (which expects /Width, /Filter, etc.) works.
    /// </summary>
    private static string NormalizeInlineKey(string abbr) => abbr switch
    {
        "W" => "Width",
        "H" => "Height",
        "CS" => "ColorSpace",
        "BPC" => "BitsPerComponent",
        "F" => "Filter",
        "DP" => "DecodeParms",
        "D" => "Decode",
        "IM" => "ImageMask",
        "I" => "Interpolate",
        "L" => "Length",
        _ => abbr,
    };

    private static string ExpandInlineFilter(string abbr) => abbr switch
    {
        "A" => "ASCIIHexDecode",
        "AHx" => "ASCIIHexDecode",
        "A85" => "ASCII85Decode",
        "LZW" => "LZWDecode",
        "Fl" => "FlateDecode",
        "RL" => "RunLengthDecode",
        "CCF" => "CCITTFaxDecode",
        "DCT" => "DCTDecode",
        _ => abbr,
    };

    private static string ExpandInlineColorSpace(string abbr) => abbr switch
    {
        "G" => "DeviceGray",
        "RGB" => "DeviceRGB",
        "CMYK" => "DeviceCMYK",
        "I" => "Indexed",
        _ => abbr,
    };

    #endregion

}
