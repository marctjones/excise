using System;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The open document's unapplied <c>/Redact</c> annotations, counted for the notice that
/// reports them (#1021, #2077). Moved out of the main view-model (#2381).
/// </summary>
internal sealed class RedactAnnotationMarks : ViewModelBase
{
    private readonly PdfDocumentService _documentService;

    public RedactAnnotationMarks(PdfDocumentService documentService)
    {
        _documentService = documentService;
    }

    private int _redactAnnotationCount;

    /// <summary>
    /// How many <c>/Redact</c> annotations the open document carries — regions
    /// somebody has MARKED for redaction but not applied (§12.5.6.23).
    /// </summary>
    /// <remarks>
    /// ⚠️ Reported, never acted on (#1021). A <c>/Redact</c> annotation is an
    /// instruction to a processor, and applying somebody else's marks is
    /// destructive and irreversible — excise will not do it silently or
    /// otherwise. Surfacing the count is the "surface, don't guess" carrier
    /// policy: the reviewer learns the marks exist and decides.
    /// </remarks>
    public int Count
    {
        get => _redactAnnotationCount;
        private set => this.RaiseAndSetIfChanged(ref _redactAnnotationCount, value);
    }

    /// <summary>
    /// A sentence for the UI when the document carries redaction marks, or null
    /// when it does not. Null rather than an empty string so a binding can hide
    /// the whole notice.
    /// </summary>
    public string? Notice => Count <= 0
        ? null
        : $"This document contains {Count} redaction mark" +
          (Count == 1 ? "" : "s") +
          " that have not been applied. excise does not apply them for you.";

    /// <summary>
    /// Recount <c>/Redact</c> annotations. Cheap (a dictionary read per
    /// annotation, no rendering) but not free on a large document, so it runs
    /// when the document changes rather than on every property read.
    /// </summary>
    internal void Refresh() =>
        Publish(CountRedactAnnotations(_documentService.GetCurrentDocument()));

    /// <summary>
    /// The count, taken off the UI thread (#2077). Walking the annotations of every page of a 455-page book
    /// held the UI thread for ~350 ms on open; the result is published on the UI context, and only if the
    /// document it was counted for is still the open one.
    /// </summary>
    internal async Task RefreshAsync()
    {
        var doc = _documentService.GetCurrentDocument();
        var count = await Task.Run(() => CountRedactAnnotations(doc));
        if (ReferenceEquals(doc, _documentService.GetCurrentDocument()))
            Publish(count);
    }

    private static int CountRedactAnnotations(Excise.Core.Document.PdfDocument? doc)
    {
        var count = 0;
        try
        {
            if (doc != null)
            {
                for (var p = 1; p <= doc.PageCount; p++)
                    foreach (var a in doc.GetPage(p).GetAnnotations())
                        if (a.Subtype == Excise.Core.Document.PdfAnnotationSubtype.Redact) count++;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A document excise cannot fully parse must not break opening it;
            // the notice is information, not a gate.
            count = 0;
        }

        return count;
    }

    private void Publish(int count)
    {
        Count = count;
        this.RaisePropertyChanged(nameof(Notice));
    }
}
