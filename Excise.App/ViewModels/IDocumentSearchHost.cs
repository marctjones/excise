using System.Collections.ObjectModel;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Editing;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="DocumentSearchViewModel"/> needs from the window's view-model: the open
/// document and its text index, where to publish status text and highlights, and the current
/// page it navigates. Kept this small so the search is testable without the rest of the window.
/// </summary>
internal interface IDocumentSearchHost
{
    string OperationStatus { get; set; }
    int CurrentPageIndex { get; set; }
    DocumentTextIndex? TextIndex { get; }

    /// <summary>Starts building <see cref="TextIndex"/> in the background (#2311).</summary>
    void RequestTextIndexBuild();
    PdfCoreDocument? PdfCoreDocument { get; }
    string CurrentFilePath { get; }

    /// <summary>The boxes of text typed onto the pages, which a save puts into the document.</summary>
    IReadOnlyList<PdfTypewriterTextOperation> UnsavedTypedText { get; }
    bool HasDocumentService { get; }
}
