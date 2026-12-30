using System.Collections.Generic;
using System.ComponentModel;
using Excise.App.Models;
using Excise.Authoring.Editing;
using Excise.Redaction;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>Reviewing search matches before they are marked (#2568): see <see cref="RedactionReviewViewModel"/>.</summary>
internal partial class MainWindowViewModel : IRedactionReviewHost
{
    /// <summary>The review of the searched text, shown in place of the search results.</summary>
    public RedactionReviewViewModel RedactionReview { get; }

    private void OnRedactionReviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RedactionReviewViewModel.IsOpen))
            RaiseTaskPanel();
    }

    private void RemovePendingRedactionGroup(PendingRedactionGroup group) => RedactionWorkflow.RemoveGroup(group);

    PdfCoreDocument? IRedactionReviewHost.ReviewedDocument => _documentService.GetCurrentDocument();

    RedactionOptions IRedactionReviewHost.RedactionOptions => RedactionPreferences.ToOptions();

    IEnumerable<PdfTypewriterTextOperation> IRedactionReviewHost.TypewriterTextOperations => Typewriter.TypewriterTextOperations;

    Task IRedactionReviewHost.FinishTypingOnPage() => PageTyping.Finish();

    Task IRedactionReviewHost.WaitForAllPagesAsync() => _documentService.WaitForAllPagesAsync();

    bool IRedactionReviewHost.RejectEditWhileApplyingRedactions() => RejectEditWhileApplyingRedactions();
}
