using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Options for PDF page rendering.
/// </summary>
public record RenderOptions
{
    /// <summary>
    /// Maximum output pixels allowed for one rendered page. Prevents hostile or
    /// unusual PDFs from requesting native bitmaps large enough to exhaust memory.
    /// </summary>
    public const long DefaultMaxPixelCount = 256L * 1024L * 1024L;

    /// <summary>
    /// Resolution in dots per inch. Default is 150.
    /// </summary>
    public int Dpi { get; init; } = 150;

    /// <summary>
    /// Pixels to one unit of the page (a point, unless the page has a <c>/UserUnit</c>), for a size that
    /// no whole <see cref="Dpi"/> gives (#2780). Null, the default, leaves the size to <see cref="Dpi"/>.
    /// </summary>
    public double? Scale { get; init; }

    /// <summary><see cref="Scale"/>, or what <see cref="Dpi"/> comes to.</summary>
    internal double PixelsPerUnit => Scale ?? Dpi / 72.0;

    /// <summary>
    /// Extra clockwise turn on top of the page's own <c>/Rotate</c>, in degrees: 0, 90, 180 or 270.
    /// The bitmap and <see cref="PixelRect"/> are then measured on the page as turned.
    /// </summary>
    public int Turn { get; init; }

    /// <summary>
    /// The pixels wanted, counted from the top left of the whole page as it would be drawn (#2780). The
    /// bitmap has exactly this size, and tiles side by side line up. They are the whole page's pixels but
    /// for some at the edges of glyphs and small dots, under one percent on the pages measured. What
    /// lies past the page is <see cref="BackgroundColor"/>. Not to be used together with <see cref="ClipRect"/>.
    /// </summary>
    public SKRectI? PixelRect { get; init; }

    /// <summary>True when only part of the page is drawn.</summary>
    internal bool DrawsPartOfPage => ClipRect.HasValue || PixelRect.HasValue;

    /// <summary>
    /// Background color. Default is white.
    /// </summary>
    public SKColor BackgroundColor { get; init; } = SKColors.White;

    /// <summary>
    /// Whether to use anti-aliasing. Default is true.
    /// </summary>
    public bool AntiAlias { get; init; } = true;

    /// <summary>
    /// Optional clip rectangle, in page points counted from the page's bottom left, as in the PDF itself.
    /// <c>Top</c> is therefore the lower edge. Not together with <see cref="PixelRect"/>, which counts pixels
    /// from the top left.
    /// </summary>
    public SKRect? ClipRect { get; init; }

    /// <summary>
    /// Maximum output pixels allowed for one rendered page.
    /// </summary>
    public long MaxPixelCount { get; init; } = DefaultMaxPixelCount;

    /// <summary>
    /// Whether to draw the page's annotations. Default is <c>true</c>.
    ///
    /// Turning this OFF renders the page content stream alone. That is not a
    /// fidelity setting — annotations are genuinely part of what a conforming
    /// viewer shows (§12.5), and five of the six reference renderers draw them
    /// by default. It exists because "what is actually in the page, and what is
    /// overlaid on top of it" are different questions, and for a redaction tool
    /// the difference matters: a FreeText annotation LOOKS like page content and
    /// is not, while a Widget's value is real text that lives outside the
    /// content stream entirely.
    /// </summary>
    public bool RenderAnnotations { get; init; } = true;

    /// <summary>
    /// Show COMMENT annotations — Text notes, FreeText, the text-markup family,
    /// shapes, Ink, Stamp, FileAttachment, Caret. Review clutter a reader may
    /// reasonably want out of the way (#1021).
    /// </summary>
    /// <remarks>
    /// Two groups rather than one switch or twenty-three: for a redaction tool
    /// the useful split is "content I must decide about" against "review markup
    /// I may want hidden". Field VALUES are content; a reviewer's sticky notes
    /// are not. Per-subtype checkboxes were considered and rejected as more UI
    /// than this audience needs.
    /// </remarks>
    public bool ShowCommentAnnotations { get; init; } = true;

    /// <summary>
    /// Show FORM FIELDS and LINKS — <c>/Widget</c> and <c>/Link</c>. Kept apart
    /// from comments because a field's value is page content a reviewer has to
    /// see, even when review markup is hidden (#1021).
    /// </summary>
    public bool ShowFieldAndLinkAnnotations { get; init; } = true;

    /// <summary>
    /// AUDIT MODE: draw annotations that <c>/F</c> Hidden or NoView says to
    /// suppress (§12.5.3).
    /// </summary>
    /// <remarks>
    /// ⚠️ Deliberately renders what NO conforming viewer shows, so it is off by
    /// default and must stay a distinct control rather than part of the normal
    /// visibility toggles. It exists because "there is something here the viewer
    /// is not showing you" is exactly what a person redacting a document needs
    /// to know — closer in purpose to <c>HiddenTextDetector</c> than to
    /// rendering. It must never be set on an export path.
    /// </remarks>
    public bool RevealHiddenAnnotations { get; init; }

    /// <summary>
    /// PRINT INTENT: decide each annotation's `/F` flags by §12.5.3's PRINT
    /// rule instead of the viewer's, for a raster that goes to paper (#1573).
    /// </summary>
    /// <remarks>
    /// <para>§12.5.3 gives printing its own rule, and it is not "what the
    /// viewer shows": an annotation prints only when its <b>Print</b> flag
    /// (bit 3) is set, <b>NoView</b> (bit 6) says nothing about paper, and
    /// <b>Hidden</b> (bit 2) suppresses both. So the view rule gets printing
    /// wrong in both directions — a sticky note with no <c>/F</c> at all (the
    /// common case; excise's own authoring stamps <c>/F Print</c>, most
    /// producers' review markup does not) would be printed although Acrobat
    /// and PDFKit leave it off paper, and a print-only watermark
    /// (<c>NoView | Print</c>) would be dropped although it is the one thing
    /// the author meant to print.</para>
    ///
    /// <para><see cref="RevealHiddenAnnotations"/> is deliberately IGNORED
    /// under print intent: it is an audit mode whose remarks say it must never
    /// reach an export path, and a print raster is one. Under print intent the
    /// flags are the print rule, full stop.</para>
    ///
    /// <para>Layers follow their print setting too (<c>/AS</c>, §8.11.4.5).</para>
    ///
    /// <para>Set by the Windows printer (<c>PrintSheetSource</c>) and by the
    /// print file for macOS and Linux (<see cref="Paper.PaperPdf"/>).</para>
    /// </remarks>
    public bool PrintIntent { get; init; }

    /// <summary>
    /// The viewer's magnification (1 = 100 %) when this render is shown on screen, or null
    /// (print, export, thumbnails). With it, a NoZoom appearance, and every Text note's icon
    /// (§12.5.6.4), keeps the size it has at 100 % whatever the zoom: §12.5.3 Table 167
    /// (#2505). Without it those appearances are drawn at their size on the page, which is the
    /// right size on paper.
    /// </summary>
    public double? AnnotationMagnification { get; init; }

    /// <summary>
    /// Tint form fields so a user can see what is fillable — Acrobat's
    /// "Highlight Existing Fields". Viewer chrome, not page content (#1021).
    /// </summary>
    /// <remarks>
    /// ⚠️ OFF by default, and it must never be set on an export or print path.
    /// A tinted field background baked into an exported raster is invented ink
    /// in a file that will be shared — the thing #1005 removed. A redaction tool
    /// must be able to show the page as it really is.
    /// </remarks>
    public bool HighlightFormFields { get; init; }

    /// <summary>
    /// EXTENDED VIEW of optional content (#2088): paint marked content that either reading
    /// of a form XObject's unbalanced <c>BDC</c>/<c>EMC</c> paints. Off by default.
    /// </summary>
    /// <remarks>
    /// <para>Off, the renderer follows ISO 32000-2 §14.6, as Poppler and PDFium do: a
    /// marked-content sequence lies in one content stream, so a form's stray <c>EMC</c>
    /// cannot close the hidden-layer span its invoker opened, and a span the form leaves
    /// open closes with it. MuPDF and Ghostscript instead keep one stack across every
    /// <c>Do</c>, so the same file shows different text in different viewers.</para>
    ///
    /// <para>On, paint is suppressed only where BOTH readings hide it, so the view shows
    /// anything any of those viewers paints. Text hidden under both readings stays hidden:
    /// this is not "show every layer". The text extractor and visible-only redaction already
    /// treat such text as visible (#1894), so the GUI forces this on in redaction mode and while a mark is pending,
    /// where a reviewer must see whatever a recipient's viewer would show.</para>
    ///
    /// <para>A form met inside hidden content is walked (paint suppressed) instead of
    /// skipped, without transparency-group compositing for anything it reveals. Viewer
    /// setting: no export or print path sets it.</para>
    /// </remarks>
    public bool ShowExtendedOptionalContent { get; init; }

    /// <summary>
    /// Let go of the image sample bytes this render decoded, once they are no
    /// longer needed (#1468). Off by default.
    /// </summary>
    /// <remarks>
    /// <para>An image XObject's decoded samples live on its stream object, and
    /// the document caches that object until it closes — so without this every
    /// image a caller has ever rendered stays inflated in memory. For a caller
    /// that renders each page once and moves on (thumbnail pre-warm, a one-page
    /// export) that is pure retention: Altona's single page pins ~1 GiB.</para>
    ///
    /// <para>With it set, an image or mask stream this render caused to decode
    /// is released as soon as its bitmap is cached for the render, and any
    /// still held are released when the render ends. Streams that were already
    /// decoded when the render started are left alone, and so is any stream
    /// whose bytes were written by something other than the decoder — a
    /// redacted image is never reverted. Output pixels do not change; the cost
    /// is decoding again if the same image is needed again.</para>
    ///
    /// <para>⚠️ Leave it off where the same page is rendered repeatedly. The
    /// interactive viewer draws a page as several band renders, and releasing
    /// after each would inflate a large image once per band.</para>
    /// </remarks>
    /// <para><b>Defaults to TRUE since #1468.</b> It used to default to false,
    /// and that default was the defect: three callers remembered to opt in (the
    /// CLI, the thumbnail cache, the Windows printer) and two did not — the GUI's
    /// image export (<c>PageImageRenderer</c>) and the bare <c>RenderPage</c>
    /// public API both silently held every decoded image on a page until the
    /// document closed. A caller that wants the samples KEPT now has to say so,
    /// which is one place to look instead of five places to remember.</para>
    public bool ReleaseDecodedImageSamples { get; init; } = true;

    /// <summary>
    /// Optional sink that receives every image and mask stream whose samples
    /// this render read (#1492) — an image XObject, its <c>/SMask</c> or
    /// explicit <c>/Mask</c>, wherever it was drawn from: page content, a form,
    /// a pattern, a soft-mask group, an annotation appearance. Filled once, when
    /// the render ends (also when it throws), on the rendering thread.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="ReleaseDecodedImageSamples"/> this records a stream
    /// whether or not it was already decoded: it answers "which samples does
    /// this page use", which is what lets the interactive viewer keep a
    /// realized page's samples pinned across its band renders and release them
    /// once the page is no longer realized. Recording the render's actual reads
    /// means no static walk has to mirror form, pattern, Type3, appearance and
    /// mask resolution, or optional content.
    /// </remarks>
    internal ICollection<Excise.Objects.Primitives.PdfStream>? ImageSampleStreamSink { get; init; }

    /// <summary>
    /// Optional sink that receives where the page's pictures that may be photos were drawn (#2615).
    /// Scans and stencils are left out. Filled on the rendering thread.
    /// </summary>
    internal ICollection<DrawnPicture>? PhotoSink { get; init; }

    /// <summary>
    /// Optional diagnostic sink for recoverable rendering warnings, such as
    /// malformed page content skipped on best-effort viewer paths.
    /// </summary>
    internal ICollection<string>? Diagnostics { get; init; }

    /// <summary>Called for a picture that can't be decoded, or only in part, so that the drawn page doesn't show all of it.</summary>
    internal Action? PictureMissing { get; init; }

    /// <summary>
    /// Optional sink for the names of fonts that are not in the file and whose characters no available
    /// font has (#2940), once each. Text that is not shown is left out.
    /// </summary>
    internal ICollection<string>? MissingFontSink { get; init; }

    /// <summary>
    /// Test seam (#1363): turns off system-font fallback in the synthesised
    /// FreeText typesetter. With it set, only the <c>/DA</c> typeface is tried,
    /// so the "no font covers this script, draw nothing" branch can be tested
    /// on a machine whose system fonts cover every script. No product path
    /// sets it.
    /// </summary>
    internal bool DisableSystemFontFallback { get; init; }

    /// <summary>
    /// Leave text out, to find out by comparison which text can be seen
    /// (<see cref="Paper.PaperPageFilter.HideUnseenText"/>).
    /// </summary>
    internal bool OmitText { get; init; }
}
