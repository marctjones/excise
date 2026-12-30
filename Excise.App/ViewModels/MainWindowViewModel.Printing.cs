using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive;
using Excise.App.Services.Printing;
using Excise.Authoring.Editing;
using Excise.Redaction;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Print… lives in <see cref="PrintActions"/> (#2381, #2814). Views, the macOS menu
/// and Preferences use it directly.
/// </summary>
internal partial class MainWindowViewModel : IPrintHost
{
    /// <summary>Print…, its scaling preference, commands and whether it is enabled.</summary>
    public PrintActions Printing { get; private set; }

    string IPrintHost.CurrentFilePath => CurrentFilePath;

    IEnumerable<PdfTypewriterTextOperation> IPrintHost.TypewriterTextOperations => Typewriter.TypewriterTextOperations;

    RedactionOptions IPrintHost.PrintRedactionOptions => RedactionPreferences.ToOptions();

    Task IPrintHost.FinishTypingOnPage() => PageTyping.Finish();

    void IPrintHost.SyncPendingRedactionPages() => SyncPendingRedactionPages();

    private void RaiseContentPermissionsWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument))
            Permissions.RaiseContentPermissionsChanged();   // #1816: the context menu's Copy/annotate items follow /P too
    }
}
