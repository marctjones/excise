using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.App.Services.Recovery;

namespace Excise.App.ViewModels;

internal sealed record DocumentOpenTiming(
    string FilePath,
    int PageCount,
    long DocumentInstancesLoadedElapsedMs,
    long FirstPageVisibleElapsedMs,
    long ThumbnailPlaceholdersReadyElapsedMs,
    long OutlineReadyElapsedMs,
    long SearchIndexStartedElapsedMs,
    long TotalLoadElapsedMs);

/// <summary>
/// Opening a document: <see cref="DocumentOpenActions"/> and <see cref="DocumentLoadActions"/>. These members forward.
/// </summary>
internal partial class MainWindowViewModel
{
    internal DocumentOpenActions DocumentOpen { get; private set; } = null!;

    internal DocumentLoadActions DocumentLoad { get; private set; } = null!;

    /// <summary>
    /// The Open picker, shared by File &gt; Open and by the tab strip's "+"
    /// button (#1628) so both offer the same filters and the same title.
    /// </summary>
    internal Task<IReadOnlyList<string>> PickPdfFilesAsync(bool allowMultiple) =>
        FilePicker.PickDocumentsToOpenAsync(allowMultiple);

    public Task LoadDocumentAsync(string filePath) => LoadDocumentAsync(filePath, recovered: null);

    /// <param name="recovered">The unsaved work a crash left behind, to put back over the file (#2664).</param>
    private Task LoadDocumentAsync(string filePath, RecoveredWork? recovered) =>
        DocumentLoad.LoadDocumentAsync(filePath, recovered);
}
