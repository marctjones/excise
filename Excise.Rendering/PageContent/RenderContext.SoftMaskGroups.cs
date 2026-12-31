using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;
using static Excise.Rendering.Images.ImageSizes;
using static Excise.Rendering.Skia.SkiaColors;

namespace Excise.Rendering.PageContent;

/// <summary>Draws the transparency group of a soft mask in the graphics state (§11.6.5.2).</summary>
internal partial class RenderContext
{
    private bool TryGetLayerBounds(SKRect? preferredBounds, out SKRect bounds)
    {
        bounds = preferredBounds ?? _canvas.LocalClipBounds;
        var clipBounds = _canvas.LocalClipBounds;
        if (bounds.Width > 0 && bounds.Height > 0 && clipBounds.Width > 0 && clipBounds.Height > 0)
        {
            bounds.Intersect(clipBounds);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        if (bounds.Width <= 0 || bounds.Height <= 0)
            bounds = clipBounds;

        if (bounds.Width <= 0 || bounds.Height <= 0)
            bounds = _canvas.DeviceClipBounds;

        return bounds.Width > 0 && bounds.Height > 0;
    }

    private (int Width, int Height) EstimateSoftMaskBitmapSize(SKRect localBounds)
    {
        var deviceBounds = MapRect(_canvas.TotalMatrix, localBounds);
        var targetWidth = Math.Max(1, (int)Math.Ceiling(deviceBounds.Width));
        var targetHeight = Math.Max(1, (int)Math.Ceiling(deviceBounds.Height));
        return ClampBudgetedImageTargetSize(targetWidth, targetHeight, targetWidth, targetHeight);
    }

    private SKBitmap? DecodeSoftMaskBitmap(
        PdfObject maskObj,
        PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        SKRect? maskBounds = null,
        PdfDictionary? maskDictionary = null)
    {
        if (string.Equals(maskStream.ResolveName(_page.Document, "Subtype"), "Form", StringComparison.Ordinal))
            return maskBounds.HasValue
                ? RenderFormSoftMaskBitmap(
                    maskStream, targetWidth, targetHeight, maskBounds.Value, maskDictionary)
                : null;

        var width = maskStream.ResolveInt(_page.Document, "Width", 0);
        var height = maskStream.ResolveInt(_page.Document, "Height", 0);
        if (width <= 0 || height <= 0)
            return null;

        var alpha = _softMasks.GetSoftMaskData(maskObj, maskStream, width, height, targetWidth, targetHeight);
        return alpha != null ? SoftMaskSamples.CreateSoftMaskLumaBitmap(alpha) : null;
    }

    /// <summary>
    /// Rasterise a soft mask's <c>/G</c> transparency group into a luminance
    /// bitmap.
    ///
    /// <para><b>§11.6.5.2: the mask group is rendered INDEPENDENTLY of the
    /// caller.</b> The caller's blend mode and constant alpha belong to the
    /// composite of the masked object, not to the production of the mask, so
    /// they are reset here (#1393). Leaving them in place applied them twice
    /// and, for <c>/BM /Multiply</c> against the mask group's black backdrop,
    /// drove the luminosity to zero — the mask erased exactly the content it
    /// was supposed to reveal.</para>
    ///
    /// <para><b>The backdrop is <c>/BC</c>, not always black.</b> Its
    /// components are in the group's own colour space; the default is black in
    /// that space, which is what a luminosity mask wants when nothing is
    /// painted (fully masked out). A <c>/BC</c> of white inverts that meaning,
    /// so ignoring the entry renders a mask as its own photographic
    /// negative.</para>
    /// </summary>
    private SKBitmap? RenderFormSoftMaskBitmap(
        PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        SKRect maskBounds,
        PdfDictionary? maskDictionary = null)
    {
        if (targetWidth <= 0 || targetHeight <= 0 || maskBounds.Width <= 0 || maskBounds.Height <= 0)
            return null;

        (targetWidth, targetHeight) = ClampBudgetedImageTargetSize(
            Math.Max(1, targetWidth),
            Math.Max(1, targetHeight),
            targetWidth,
            targetHeight);

        // A mask inside a mask; those of the page itself are as many as its content asks for.
        if (_resourceScope.SoftMaskDepth > 0 && !MayDrawAgain(maskStream, targetWidth * targetHeight))
            return null;

        var scaleX = targetWidth / maskBounds.Width;
        var scaleY = targetHeight / maskBounds.Height;
        var matrix = new SKMatrix(
            scaleX,
            0,
            -maskBounds.Left * scaleX,
            0,
            scaleY,
            -maskBounds.Top * scaleY,
            0,
            0,
            1);

        // §11.6.5.1: the mask group is defined in the user space in force when
        // the gs ran, not when the object is painted. `matrix` maps the paint-
        // time user space to the mask bitmap, so prepend paint-time-from-gs-time:
        // bitmap <- local <- device <- gs user space. An image is always painted
        // after a `cm`, so reading the paint-time space drew its mask group in
        // the image's unit square, almost entirely outside the mask (#2172).
        if (CurrentSoftMaskSpace() is { } gsTime &&
            _canvas.TotalMatrix.TryInvert(out var localFromDevice))
        {
            matrix = matrix.PreConcat(localFromDevice).PreConcat(gsTime.DeviceMatrix);
        }

        return RenderFormSoftMaskIntoBitmap(
            maskStream,
            targetWidth,
            targetHeight,
            matrix,
            maskDictionary,
            alphaSubtype: IsAlphaSoftMask(maskDictionary));
    }

    /// <summary>
    /// True for an <c>/SMask</c> dictionary whose subtype is <c>/Alpha</c>
    /// (§11.6.5.1): the mask value is the group's computed ALPHA, not its
    /// luminosity. Reading luminosity instead turned an opaque
    /// <c>0 0.4 0.6 rg</c> mask shape into a 0.33 mask (#2172).
    /// </summary>
    private bool IsAlphaSoftMask(PdfDictionary? maskDictionary)
        => maskDictionary != null &&
           string.Equals(maskDictionary.ResolveName(_page.Document, "S"), "Alpha", StringComparison.Ordinal);

    /// <summary>
    /// The shared core of soft-mask group rasterisation: render <paramref name="maskStream"/>
    /// through <paramref name="matrix"/> into a <paramref name="width"/>x<paramref name="height"/>
    /// bitmap, in a child context that has NO root bitmap (so no DeviceCMYK
    /// direct-write path can run while a mask is built) and none of the
    /// caller's compositing parameters (§11.6.5.2, #1393).
    ///
    /// <para>A luminosity mask (<paramref name="alphaSubtype"/> false) is
    /// rendered over its opaque <c>/BC</c> backdrop, exactly as before this was
    /// factored out. An alpha mask is rendered over a transparent backdrop so
    /// the group's own alpha survives to be read (#1395's DeviceCMYK group
    /// path; the Skia layer path still treats every mask as luminosity).</para>
    /// </summary>
    private SKBitmap? RenderFormSoftMaskIntoBitmap(
        PdfStream maskStream,
        int width,
        int height,
        SKMatrix matrix,
        PdfDictionary? maskDictionary,
        bool alphaSubtype)
    {
#pragma warning disable CA2000 // #2363: returned to the caller, or disposed below
        var bitmap = new SKBitmap(
            width,
            height,
            SKColorType.Rgba8888,
            alphaSubtype ? SKAlphaType.Premul : SKAlphaType.Opaque);
#pragma warning restore CA2000
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(alphaSubtype
                ? SKColors.Transparent
                : ResolveSoftMaskBackdropColor(maskStream, maskDictionary));
            canvas.SetMatrix(matrix);

#pragma warning disable CA2000 // #2363: released by child.DisposeOwnedResources() in the finally below
            var child = new RenderContext(canvas, _page, _options, _resourceScope, _cancellationToken);
#pragma warning restore CA2000
            child._resourcesStack.Push(_page.Resources);
            // The mask group is walked content (#2386 step 5): it runs through the render's
            // walker in a nested frame, as any form does, and starts from the text state at
            // the paint on both sides. mutool, pdftocairo and Ghostscript all give the group
            // the text state in force at the gs; pdftocairo and Ghostscript ignore text
            // parameters set between the gs and the paint, mutool applies them (#2432).
            child.ContinueWalkOf(this);
            // §11.6.5.2: the caller's compositing parameters are not part of producing the
            // mask (#1393); the walker's EnterSoftMaskGroup starts the group without them.

            _resourceScope.SoftMaskDepth++;
            try
            {
                child.RenderFormXObjectAsGroup(maskStream, WalkedFormEntry.SoftMaskGroup);
            }
            finally
            {
                _resourceScope.SoftMaskDepth--;
                child._resourcesStack.Clear();
                child.DisposeOwnedResources();
            }

            return bitmap;
        }
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex))
        {
            bitmap.Dispose();
            return null;
        }
    }

    /// <summary>
    /// The initial backdrop a luminosity soft mask's group is composited
    /// against (§11.6.5.2 <c>/BC</c>). Components are in the <c>/G</c> group's
    /// own colour space (<c>/Group /CS</c>); the default when <c>/BC</c> is
    /// absent is black in that space, which for every device space is
    /// <see cref="SKColors.Black"/> — a fully masked-out backdrop, so anything
    /// the group does not paint stays hidden.
    ///
    /// <para>Anything unparseable falls back to black, i.e. to the behaviour
    /// before <c>/BC</c> was read at all. A mask defaulting to "hide" is the
    /// safe direction: it cannot reveal content the document meant to
    /// mask.</para>
    /// </summary>
    private SKColor ResolveSoftMaskBackdropColor(
        PdfStream maskStream,
        PdfDictionary? maskDictionary)
    {
        // §11.6.5.2: "This entry shall be consulted only if the subtype S is
        // Luminosity." An /Alpha mask has no backdrop colour.
        if (maskDictionary == null ||
            !string.Equals(maskDictionary.ResolveName(_page.Document, "S"), "Luminosity", StringComparison.Ordinal))
        {
            return SKColors.Black;
        }

        var backdropObj = maskDictionary.GetOptional("BC");
        if (backdropObj == null)
            return SKColors.Black;

        if (_page.Document.Resolve(backdropObj) is not PdfArray components ||
            components.Count == 0)
        {
            return SKColors.Black;
        }

        var values = new double[components.Count];
        for (var i = 0; i < components.Count; i++)
        {
            if (!TryGetResolvedNumber(_page.Document.Resolve(components[i]), out var v))
                return SKColors.Black;
            values[i] = v;
        }

        var groupObj = maskStream.GetOptional("Group");
        var group = groupObj != null
            ? _page.Document.Resolve(groupObj) as PdfDictionary
            : null;
        var colorSpaceObj = group?.GetOptional("CS");

        try
        {
            var colorSpace = colorSpaceObj != null
                ? _imageColorSpaces.Resolve(colorSpaceObj)
                : (values.Length >= 4 ? PdfColorSpace.DeviceCMYK
                    : values.Length >= 3 ? PdfColorSpace.DeviceRGB
                    : PdfColorSpace.DeviceGray);
            var (r, g, b) = colorSpace.ToRgb(values);
            return RgbToColor(r, g, b);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return SKColors.Black;
        }
    }
}
