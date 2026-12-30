using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.Avalonia.Controls;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>Ink, line, arrow, polygon and polyline from a drawn stroke.</summary>
internal sealed class PathAnnotationActions
{
    private readonly AnnotationCommandSupport _support;

    public PathAnnotationActions(AnnotationCommandSupport support) => _support = support;

    /// <summary>
    /// Called by MainWindow when the viewer raises AnnotationPathDrawn — the
    /// user has drawn a free-form stroke on the page (#934 D).
    ///
    /// The points arrive already in PDF content coordinates: the control
    /// converts them through the same mapper the redaction drag uses, so there
    /// is no second DIP→content transform here to drift out of step with it.
    /// </summary>
    public async Task OnAnnotationPathDrawnAsync(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber, PathAnnotationKind kind)
    {
        if (!_support.Documents.IsDocumentLoaded || strokes == null || strokes.Count == 0)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAnInkAnnotation))
        {
            return;
        }

        // A click on the first corner closes the shape; /Vertices does not repeat it.
        if (kind == PathAnnotationKind.Polygon && strokes[0] is { Count: > 3 } corners && corners[0] == corners[^1])
            strokes = [corners.Take(corners.Count - 1).ToList()];

        try
        {
            var request = new AnnotationPathRequest(
                ToWorkflowPathKind(kind),
                pageNumber,
                strokes);
            var result = _support.Workflow.AddPath(request);
            if (!result.WasAdded)
            {
                if (result.ValidationMessage is not null)
                {
                    await _support.Dialogs.ShowMessageAsync(
                        Strings.AddPolygon2,
                        result.ValidationMessage);
                }
                return;
            }

            await _support.MarkAnnotationChangedAsync(pageNumber, result.SuccessMessage);
            _support.Host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation!,
                () => _support.Workflow.ReplayPath(result.Request));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _support.Logger.LogError(ex, "Error adding {Kind} annotation", kind);
            _support.Toasts.ShowError(UiText.Format(Strings.FailedToAdd, NameOf(kind)), ex.Message);
        }
#pragma warning restore CA1031
    }

    private static string NameOf(PathAnnotationKind kind) => kind switch
    {
        PathAnnotationKind.Line => Strings.Line2,
        PathAnnotationKind.Arrow => Strings.Arrow2,
        PathAnnotationKind.Polygon => Strings.Polygon,
        PathAnnotationKind.PolyLine => Strings.Polyline2,
        _ => Strings.Ink,
    };

    private static AnnotationPathKind ToWorkflowPathKind(PathAnnotationKind kind) => kind switch
    {
        PathAnnotationKind.Line => AnnotationPathKind.Line,
        PathAnnotationKind.Arrow => AnnotationPathKind.Arrow,
        PathAnnotationKind.Polygon => AnnotationPathKind.Polygon,
        PathAnnotationKind.PolyLine => AnnotationPathKind.PolyLine,
        _ => AnnotationPathKind.Ink
    };
}
