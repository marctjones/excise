using System.Collections.Generic;
using System.ComponentModel;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Invoices;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The Hidden Content pane (#2687) on the main view-model: it lives in <see cref="HiddenContentPaneViewModel"/>.
/// Menu commands live on <see cref="HiddenContentActions"/>.
/// </summary>
internal partial class MainWindowViewModel : IHiddenContentHost
{
    internal HiddenContentActions HiddenReview { get; private set; } = null!;

    /// <summary>The Hidden Content pane; XAML binds to it directly.</summary>
    public HiddenContentPaneViewModel HiddenContent { get; private set; }

    /// <summary>The chosen place in the pane for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedHiddenContentArea => IsHiddenContentSidebarVisible ? HiddenContent.SelectedArea : null;

    private Task ShowInvoiceDataAsync() => HiddenReview.ShowInvoiceDataAsync();

    private InvoiceData? FindInvoice() => HiddenReview.FindInvoice();

    private void ReviewHiddenContent() => HiddenReview.ReviewHiddenContent();

    private void OnHiddenContentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HiddenContentPaneViewModel.SelectedArea))
            this.RaisePropertyChanged(nameof(MarkedHiddenContentArea));
    }

    void IHiddenContentHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    bool IHiddenContentHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    (int, int) IHiddenContentHost.ContentRevision => (FileState.UnsavedEditCount, _history.Revision);

    int? IHiddenContentHost.MarkForRedaction(IReadOnlyList<(PdfPageRect Area, string Text)> places)
    {
        if (RejectEditWhileApplyingRedactions())
            return null;
        return RedactionWorkflow.MarkAreas(places);
    }
}
