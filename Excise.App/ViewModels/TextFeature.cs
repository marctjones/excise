using Excise.Authoring.Editing;
using Excise.App.Services;
using Excise.App.Services.Host;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>The document's text: finding it, copying it, and showing where some of it is hidden.</summary>
internal sealed class TextFeature : IDocumentSearchHost, IHiddenTextHost
{
    private readonly FeatureContext _context;
    private readonly PageNavigationViewModel _navigation;
    private readonly TypewriterActions _typewriter;

    internal TextFeature(
        FeatureContext context, PageViewFeature view, TypewriterFeature typing, PdfTextExtractionService textExtraction,
        DocumentSearchSession searchSession, DocumentTextIndexSession index, ITextClipboard clipboard)
    {
        _context = context;
        _navigation = view.Navigation;
        _typewriter = typing.Typewriter;
        Index = index;
        Index.WorkTracker = context.Reclaimer; // #2384
        Search = new DocumentSearchViewModel(searchSession, context.Logger, this, context.UiThread);
        SelectionFind = new SelectionFindActions(context.TextSelection, Search);
        typing.TextChanged += (_, _) => Search.DocumentChanged();
        HiddenText = new HiddenTextRevealViewModel(context.Logger, this, context.UiThread);
        CopyHistory = new CopyHistoryViewModel(context.Lifecycle, entry => Copy!.CopyAgainAsync(entry));
        Copy = new TextCopyActions(
            context.Logger, context.DocumentService, textExtraction, clipboard, context.Toasts, context.Permissions,
            CopyHistory, context.TextSelection, context.Document, _navigation);
    }

    internal DocumentTextIndexSession Index { get; }

    internal DocumentSearchViewModel Search { get; }

    internal SelectionFindActions SelectionFind { get; }

    internal HiddenTextRevealViewModel HiddenText { get; }

    internal CopyHistoryViewModel CopyHistory { get; }

    internal TextCopyActions Copy { get; }

    internal void ClearSearch()
    {
        Search.SearchText = string.Empty;
        // #1562: ClearSearch (not SearchMatches.Clear()) so the per-page match
        // index is emptied too.
        Search.ClearSearch();
        Search.IsSearchVisible = false;
    }

    string IDocumentSearchHost.OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    int IDocumentSearchHost.CurrentPageIndex
    {
        get => _navigation.CurrentPageIndex;
        set => _navigation.CurrentPageIndex = value;
    }

    DocumentTextIndex? IDocumentSearchHost.TextIndex => Index.Current;

    void IDocumentSearchHost.RequestTextIndexBuild() => Index.RequestBuild();

    PdfCoreDocument? IDocumentSearchHost.PdfCoreDocument => _context.Document.Pdf;

    string IDocumentSearchHost.CurrentFilePath => _context.Document.WorkingPath;

    IReadOnlyList<PdfTypewriterTextOperation> IDocumentSearchHost.UnsavedTypedText => _typewriter.UnsavedText();

    bool IDocumentSearchHost.HasDocumentService => _context.DocumentService != null;

    bool IHiddenTextHost.IsDocumentLoaded => _context.Document.IsLoaded;

    string IHiddenTextHost.CurrentFilePath => _context.Document.WorkingPath;

    int IHiddenTextHost.CurrentPageIndex => _navigation.CurrentPageIndex;

    Task IHiddenTextHost.WaitForAllPagesAsync() => _context.DocumentService.WaitForAllPagesAsync();
}
