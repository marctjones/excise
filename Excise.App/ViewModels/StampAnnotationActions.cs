using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;

namespace Excise.App.ViewModels;

/// <summary>
/// Standard rubber stamps and image stamps from a dragged rectangle.
/// </summary>
internal sealed class StampAnnotationActions
{
    private readonly AnnotationCommandSupport _support;
    private readonly ShapeAnnotationActions _shapes;

    public StampAnnotationActions(AnnotationCommandSupport support, ShapeAnnotationActions shapes)
    {
        _support = support;
        _shapes = shapes;
    }

    /// <summary>
    /// Standard rubber stamp from the drag rectangle (#934 row B).
    ///
    /// Takes the stamp NAME as a parameter rather than having fifteen commands:
    /// the menu offers the fixed set, and one command id serves automation.
    /// Core validates the name against ISO 32000-1 Table 181 and throws on
    /// anything else, so an invalid name is reported rather than silently
    /// producing a nameless stamp.
    /// </summary>
    public async Task AddStampAnnotationFromDragAsync(string stampName)
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a stamp annotation"))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(stampName))
            return;

        if (!_shapes.TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo("Drag a box on the page before adding a stamp.");
            return;
        }

        var name = stampName.Trim();
        await _support.CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.Stamp,
                pageNumber,
                contentRect,
                name),
            "stamp");
    }

    /// <summary>The stamp names the menu offers — Core's standard set (#934).</summary>
    public static IReadOnlyList<string> StandardStampNames =>
        PdfAnnotationAuthoring.StandardStampNames;

    // Test seam mirroring SetRedactedSavePathProviderForTests: headless UI tests
    // have no desktop lifetime and no interactive picker, so the real command
    // would bail before the authoring path runs. Every step after path
    // resolution — decode, author, mirror, record — runs unchanged.
    private Func<Task<string?>>? _imageStampPathProviderForTests;

    public void SetImageStampPathProviderForTests(Func<Task<string?>>? provider)
        => _imageStampPathProviderForTests = provider;

    // #2494: the image chosen when the tool was armed. Every box dragged while it stays armed
    // places this image, so a signature can go on several pages without picking it again.
    private string? _stagedImageStampPath;

    /// <summary>The file name of the image the armed Image Stamp tool places, or null.</summary>
    public string? StagedImageStampName =>
        _stagedImageStampPath is null ? null : System.IO.Path.GetFileName(_stagedImageStampPath);

    /// <summary>
    /// #2494: Image Stamp asks for the image before the tool is armed, not after the first box.
    /// Returns false when the picker is cancelled or the file is not an image the viewer reads,
    /// and the tool then stays unarmed.
    /// </summary>
    public async Task<bool> StageImageStampAsync()
    {
        var path = await ResolveImageStampPathAsync();
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (!ImageStampDecoder.TryDecode(path!, out _))
        {
            await ShowUnreadableImageAsync(path!);
            return false;
        }
        _stagedImageStampPath = path;
        return true;
    }

    private Task ShowUnreadableImageAsync(string path) =>
        _support.Dialogs.ShowMessageAsync(
            "Add Image Stamp",
            $"“{System.IO.Path.GetFileName(path)}” isn't an image Excise can read. " +
            "Choose a PNG, JPEG or similar picture.");

    /// <summary>
    /// Image stamp from the drag rectangle plus a file picker (#934 row C) —
    /// signature placement, in practice.
    ///
    /// Core takes raw RGB, so the image is decoded here rather than in the
    /// service: SkiaSharp already ships with the app for rendering, and keeping
    /// the decode at the UI boundary means Core never grows an image-format
    /// dependency for an annotation feature.
    ///
    /// One-shot picker by design. A persisted stamp library is the obvious next
    /// want for a signature placed repeatedly, and is deliberately not built
    /// here — it is storage surface, not wiring.
    /// </summary>
    public async Task AddImageStampAnnotationFromDragAsync(string? imagePathOverride = null)
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding an image stamp"))
        {
            return;
        }

        if (!_shapes.TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo("Drag a box on the page before adding an image stamp.");
            return;
        }

        var path = imagePathOverride ?? _stagedImageStampPath ?? await ResolveImageStampPathAsync();
        if (string.IsNullOrWhiteSpace(path))
            return;                                  // cancelled picker

        try
        {
            if (!ImageStampDecoder.TryDecode(path!, out var image))
            {
                await ShowUnreadableImageAsync(path!);
                return;
            }

            // A scan or photo of a signature on white paper: offer to drop the paper, keeping the ink.
            if (ImageStampDecoder.LooksLikeInkOnWhite(image) &&
                await _support.Dialogs.ShowConfirmAsync(
                    "Add Image Stamp",
                    "This image has a white background. Make the white transparent so only the ink shows on the page?"))
            {
                image = ImageStampDecoder.RemoveLightBackground(image);
            }

            // Keep the picture's proportions inside the dragged box instead of stretching it to fill it.
            var placed = ImageStampDecoder.FitInside(contentRect, image.Width, image.Height);
            var (rgb, alpha, w, h) = (image.Rgb, image.Alpha, image.Width, image.Height);

            var annotation = _support.Workflow.AddImageStamp(
                pageNumber,
                placed,
                rgb,
                w,
                h,
                alphaPixels: alpha);
            await _support.MarkAnnotationChangedAsync("Image stamp added");
            _support.Host.RecordAnnotationAdd("Add image stamp", pageNumber, annotation,
                () => _support.Workflow.AddImageStamp(pageNumber, placed, rgb, w, h, alphaPixels: alpha));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _support.Logger.LogError(ex, "Error adding image stamp annotation");
            _support.Toasts.ShowError("Failed to add image stamp", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task<string?> ResolveImageStampPathAsync()
    {
        if (_imageStampPathProviderForTests != null)
            return await _imageStampPathProviderForTests();

        var files = await _support.FilePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Choose a stamp image",
            AllowMultiple = false,
            Filters = new[] { FilePickerFilters.Images },
        });

        return files.Count == 0 ? null : files[0];
    }
}
