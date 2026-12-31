using Excise.App.Models;
using Excise.Objects.Encryption;
using Excise.Redaction;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// The scripting API on the main view-model: the work lives in <see cref="DocumentScriptingApi"/>
/// (#2150). These members forward to it under their original names so Roslyn <c>.csx</c> scripts and
/// tests run unchanged.
/// </summary>
internal partial class MainWindowViewModel : IDocumentScriptingHost
{
    internal DocumentScriptingApi Scripting { get; }

    /// <summary>
    /// Timeout for loading documents in scripting mode.
    /// Set to 0 or negative to disable timeout (default: 30 seconds). Issue #93.
    /// </summary>
    public int LoadDocumentTimeoutSeconds
    {
        get => Scripting.LoadDocumentTimeoutSeconds;
        set => Scripting.LoadDocumentTimeoutSeconds = value;
    }

    /// <summary>Scripting-friendly view of the loaded document; null when none is loaded.</summary>
    public CurrentDocumentInfo? CurrentDocument => Scripting.CurrentDocument;

    /// <summary>The file path of the currently loaded document.</summary>
    public string FilePath => Document.WorkingPath;

    /// <summary>Pending redaction areas (marked but not yet applied).</summary>
    public System.Collections.ObjectModel.ObservableCollection<PendingRedaction> PendingRedactions =>
        Scripting.PendingRedactions;

    /// <summary>What the last scripted text save or flatten reported, one result per term (#1501).</summary>
    public System.Collections.Generic.IReadOnlyList<TermRedactionResult> LastTextRedactionResults =>
        Scripting.LastTextRedactionResults;

    /// <summary>Test seam for #1501 item 4: substitutes the document load a script waits on.</summary>
    internal Func<string, Task>? LoadDocumentOverrideForTests
    {
        get => Scripting.LoadDocumentOverrideForTests;
        set => Scripting.LoadDocumentOverrideForTests = value;
    }

    /// <summary>Parse a document for a Roslyn script WITHOUT driving the viewer (#1540); the GUI open is <see cref="LoadDocumentAsync"/>.</summary>
    public Task LoadDocumentHeadlessAsync(string filePath) => Scripting.LoadDocumentHeadlessAsync(filePath);

    /// <summary>
    /// Former name of <see cref="LoadDocumentHeadlessAsync"/>, kept so existing <c>.csx</c> scripts keep
    /// running (#1540). The name was the defect: it looked like "the way to open a document" but parses
    /// without thumbnails, rendering or layout.
    /// </summary>
    [System.Obsolete("Renamed to LoadDocumentHeadlessAsync: this parses the file without driving the viewer. " +
                     "For a real GUI open — thumbnails, rendering, layout — use LoadDocumentAsync (#1540).")]
    public Task LoadDocumentCommand(string filePath) => LoadDocumentHeadlessAsync(filePath);

    /// <summary>Redact all occurrences of text (for Roslyn scripts); completes when they are queued.</summary>
    public Task RedactTextCommand(string text) => Scripting.RedactTextCommand(text);

    /// <summary>Apply all pending redactions to the in-memory document (for Roslyn scripts).</summary>
    public Task ApplyRedactionsCommand() => Scripting.ApplyRedactionsCommand();

    /// <summary>Save the document (for Roslyn scripts), applying queued redactions first.</summary>
    public Task SaveDocumentCommand(string filePath) => Scripting.SaveDocumentCommand(filePath);

    /// <summary>All text of the loaded document, gated on the /P extract permission (#642).</summary>
    public string ExtractAllText(bool forAccessibility = false) => Scripting.ExtractAllText(forAccessibility);

    string IDocumentScriptingHost.CurrentFilePath
    {
        get => Document.WorkingPath;
        set => Document.WorkingPath = value;
    }

    PdfCoreDocument? IDocumentScriptingHost.PdfCoreDocument
    {
        get => PdfCoreDocument;
        set => PdfCoreDocument = value;
    }

    RedactionPreferences IDocumentScriptingHost.RedactionPreferences => RedactionPreferences;
    PdfPermissions IDocumentScriptingHost.CurrentDocumentPermissions => Permissions.CurrentDocumentPermissions;
    bool IDocumentScriptingHost.IgnoreDocumentPermissions => Permissions.IgnoreDocumentPermissions;
    Task IDocumentScriptingHost.LoadDocumentAsync(string filePath) => LoadDocumentAsync(filePath);
    void IDocumentScriptingHost.AddToRecentFiles(string filePath) => AddToRecentFiles(filePath);
    void IDocumentScriptingHost.SyncPendingRedactionPages() => _unwritten.SyncPendingRedactionPages();

    void IDocumentScriptingHost.NotifyPropertyChanged(string propertyName)
    {
        switch (propertyName)
        {
            // The features listen to the document, and the window passes these on.
            case nameof(IsDocumentLoaded):
                Document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));
                break;
            case nameof(TotalPages):
                Document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
                break;
            case nameof(DocumentName):
                Document.RaisePropertyChanged(nameof(OpenDocument.Name));
                break;
            default:
                this.RaisePropertyChanged(propertyName);
                break;
        }
    }
}
