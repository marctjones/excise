using System.Threading.Tasks;
using Excise.App.Models;
using Excise.Objects.Encryption;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="DocumentScriptingApi"/> needs from the window's view-model beyond the services
/// and state objects it is given directly: the current path and document (which it replaces after a
/// load or save), the redaction preferences and permissions in force, the GUI open it can fall back
/// on, the recent-files list, and a way to announce that bound properties changed.
/// </summary>
internal interface IDocumentScriptingHost
{
    string CurrentFilePath { get; set; }
    PdfCoreDocument? PdfCoreDocument { get; set; }
    RedactionPreferences RedactionPreferences { get; }
    PdfPermissions CurrentDocumentPermissions { get; }
    bool IgnoreDocumentPermissions { get; }
    Task LoadDocumentAsync(string filePath);
    void AddToRecentFiles(string filePath);
    void SyncPendingRedactionPages();
    void NotifyPropertyChanged(string propertyName);
}
