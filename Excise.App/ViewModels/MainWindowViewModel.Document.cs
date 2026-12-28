using System;
using System.ComponentModel;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// The open document. Its state lives on <see cref="OpenDocument"/>; these members forward to it under
/// the names bindings, scripts and tests use, and its changes are raised again under the same names.
/// </summary>
internal partial class MainWindowViewModel
{
    internal OpenDocument Document { get; }

    /// <inheritdoc cref="OpenDocument.Pdf"/>
    public PdfCoreDocument? PdfCoreDocument
    {
        get => Document.Pdf;
        set => Document.Pdf = value;
    }

    public bool IsDocumentLoaded => Document.IsLoaded;

    public int TotalPages => Document.PageCount;

    public string DocumentName => Document.Name;

    /// <inheritdoc cref="OpenDocument.FilePath"/>
    internal string DocumentPath => Document.FilePath;

    /// <inheritdoc cref="OpenDocument.SuggestionPath"/>
    internal string SuggestionPath => Document.SuggestionPath;

    /// <inheritdoc cref="OpenDocument.RenderVersion"/>
    public long RenderVersion => Document.RenderVersion;

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        this.RaisePropertyChanged(e.PropertyName switch
        {
            nameof(OpenDocument.Pdf) => nameof(PdfCoreDocument),
            nameof(OpenDocument.IsLoaded) => nameof(IsDocumentLoaded),
            nameof(OpenDocument.PageCount) => nameof(TotalPages),
            nameof(OpenDocument.Name) => nameof(DocumentName),
            _ => e.PropertyName, // SaveButtonText and RenderVersion have the same name here
        });

    private void OnDocumentEditsChanged(object? sender, EventArgs e)
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }
}
