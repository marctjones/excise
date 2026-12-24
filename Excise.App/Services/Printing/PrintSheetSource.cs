using System;
using System.Collections.Generic;
using System.Threading;
using Excise.Core.Document;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.App.Services.Printing;

/// <summary>
/// One rasterised sheet: the page bitmap and where it goes on the paper. The
/// spooler owns and disposes it.
/// </summary>
internal sealed class PrintSheetRaster : IDisposable
{
    private bool _isBgra;

    internal PrintSheetRaster(int pageIndex, SKBitmap bitmap, PrintPlacement placement)
    {
        PageIndex = pageIndex;
        Bitmap = bitmap ?? throw new ArgumentNullException(nameof(bitmap));
        Placement = placement;
        if (bitmap.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
            throw new ArgumentException($"Unexpected page bitmap format {bitmap.ColorType}.", nameof(bitmap));
        _isBgra = bitmap.ColorType == SKColorType.Bgra8888;
    }

    public int PageIndex { get; }

    /// <summary>
    /// The rendered page. After <see cref="GetBgraPixels"/> its bytes are
    /// BGRA whatever its <see cref="SKBitmap.ColorType"/> says; only the
    /// spooler reads it after that.
    /// </summary>
    public SKBitmap Bitmap { get; }

    public PrintPlacement Placement { get; }

    /// <summary>
    /// The placement is for the sheet turned a quarter left, so what is drawn there has to be turned a
    /// quarter right onto the paper.
    /// </summary>
    public bool Turned { get; set; }

    /// <summary>
    /// The page's pixels as 32-bit BGRA, premultiplied and opaque (the
    /// renderer fills the paper last), top row first, which is GDI's
    /// <c>PixelFormat.Format32bppPArgb</c> byte order. The renderer produces
    /// RGBA, so the swap is done in place: one page-sized buffer, not two.
    /// </summary>
    public unsafe nint GetBgraPixels(out int width, out int height, out int stride)
    {
        width = Bitmap.Width;
        height = Bitmap.Height;
        stride = Bitmap.RowBytes;
        nint pixels = Bitmap.GetPixels();
        if (pixels == 0)
            throw new InvalidOperationException("The page bitmap has no pixels.");
        if (!_isBgra)
        {
            SwapRedBlue(new Span<byte>((void*)pixels, checked(stride * height)));
            _isBgra = true;
        }
        return pixels;
    }

    /// <summary>Swap bytes 0 and 2 of every 4-byte pixel. Internal for tests.</summary>
    internal static void SwapRedBlue(Span<byte> pixels)
    {
        for (int i = 0; i + 3 < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
    }

    public void Dispose() => Bitmap.Dispose();
}

/// <summary>
/// The platform-neutral producer of printed sheets (#1546): for sheet N, the
/// page it carries, the orientation it wants, and its raster placed for the
/// device geometry the spooler reports. Used from one worker thread.
/// </summary>
internal sealed class PrintSheetSource
{
    private readonly PdfDocument _document;
    private readonly IReadOnlyList<int> _sheets;
    private readonly PrintScalingMode _scaling;
    private readonly SkiaRenderer _renderer = new();

    internal PrintSheetSource(PdfDocument document, IReadOnlyList<int> sheets, PrintScalingMode scaling)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _sheets = sheets ?? throw new ArgumentNullException(nameof(sheets));
        _scaling = scaling;
    }

    public int SheetCount => _sheets.Count;

    public int PageIndexOf(int sheet) => _sheets[sheet];

    /// <summary>
    /// The <c>PageSettings.Landscape</c> value for <paramref name="sheet"/>
    /// given the paper's portrait size, or null to keep the dialog's choice.
    /// </summary>
    public bool? ChooseLandscape(int sheet, double portraitPaperWidth, double portraitPaperHeight)
    {
        var page = _document.GetPage(_sheets[sheet] + 1);
        return PrintPageLayout.ChooseLandscape(page.VisualWidth, page.VisualHeight, portraitPaperWidth, portraitPaperHeight);
    }

    /// <summary>Rasterise <paramref name="sheet"/> for <paramref name="device"/>.</summary>
    public PrintSheetRaster Render(int sheet, PrintDeviceGeometry device, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int pageIndex = _sheets[sheet];
        var page = _document.GetPage(pageIndex + 1);
        var placement = PrintPageLayout.Place(page.VisualWidth, page.VisualHeight, device, _scaling);

        var rendered = _renderer.RenderPage(
            page,
            new RenderOptions
            {
                Dpi = placement.RenderDpi,
                // Annotations and field values print; the audit and highlight
                // modes never do (RenderOptions remarks).
                RenderAnnotations = true,
                RevealHiddenAnnotations = false,
                HighlightFormFields = false,
                // #1573: paper is not the screen. §12.5.3 prints an annotation
                // only when its Print flag is set, and a NoView annotation with
                // Print set DOES print — so without this the view rule both
                // printed review markup Acrobat and PDFKit leave off paper and
                // dropped print-only watermarks.
                PrintIntent = true,
                // Each sheet's page is rendered once, then dropped.
                ReleaseDecodedImageSamples = true,
            },
            cancellationToken);
        try
        {
            return new PrintSheetRaster(pageIndex, rendered, placement);
        }
        catch
        {
            rendered.Dispose();
            throw;
        }
    }
}
