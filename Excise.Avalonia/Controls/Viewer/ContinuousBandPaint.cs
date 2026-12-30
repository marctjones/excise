using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Paints one continuous band (#855, #2855). A fresh <see cref="SkiaRenderer"/>
/// per pass: it carries per-render instance state and is not reentrant.
/// </summary>
internal static class ContinuousBandPaint
{
    internal static Task<SKBitmap> RenderAsync(
        ContinuousPageView view,
        Excise.Core.Document.PdfPage page,
        int pageNumber,
        int dpi,
        double exactDpi,
        SKRect clip,
        List<Excise.Objects.Primitives.PdfStream> imageSamples,
        List<DrawnPicture> photos,
        CancellationToken token)
    {
        // Read the styled property HERE, on the UI thread. Avalonia
        // properties are not thread-affine-safe to read from the render
        // task, and capturing it also pins the value for this pass.
        var showAnnotations = view.ShowAnnotations;
        var magnification = view.ZoomLevel;
        var showComments = view.ShowCommentAnnotations;
        var showFields = view.ShowFieldAndLinkAnnotations;
        var revealHidden = view.RevealHiddenAnnotations;
        var highlightFields = view.HighlightFormFields;
        var extendedOptionalContent = view.ShowExtendedOptionalContent;
        var renderStarting = view.ContinuousBandRenderStartingForTests;
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            renderStarting?.Invoke(pageNumber);
            var renderer = new SkiaRenderer();
            // Render-ahead passes its own token: a page turn elsewhere
            // abandons it mid-page. A visible band passes the document
            // token (#2384): a document change or cache invalidation
            // abandons it mid-page instead of finishing a page whose
            // cells are thrown away, while it keeps the old document.
            return renderer.RenderPage(page, new RenderOptions
            {
                Dpi = dpi,
                Scale = exactDpi / 72.0,
                ClipRect = clip,
                RenderAnnotations = showAnnotations,
                // #2505: note icons and NoZoom appearances keep their 100 % size on screen.
                AnnotationMagnification = magnification,
                ShowCommentAnnotations = showComments,
                ShowFieldAndLinkAnnotations = showFields,
                RevealHiddenAnnotations = revealHidden,
                HighlightFormFields = highlightFields,
                ShowExtendedOptionalContent = extendedOptionalContent,
                // #1468: the ONE caller that opts OUT, and deliberately.
                // The viewer draws a page as several band renders, so
                // releasing after each would re-inflate a large image once
                // per band. It pins the samples here and releases them
                // later off the UI thread through the sink below (#1492),
                // which is why it must not also release eagerly.
                ReleaseDecodedImageSamples = false,
                ImageSampleStreamSink = imageSamples,
                PhotoSink = photos,
            }, token);
        }, token);
    }
}
