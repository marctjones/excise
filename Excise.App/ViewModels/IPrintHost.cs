using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Excise.Core.Editing;
using Excise.Core.Redaction;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="PrintActions"/> needs from the window's view-model: the edits the printed
/// copy carries and the name the print job takes.
/// </summary>
internal interface IPrintHost : INotifyPropertyChanged
{
    bool IsDocumentLoaded { get; }

    string DocumentName { get; }

    string CurrentFilePath { get; }

    /// <summary>Open a file Excise just saved, from the button of its message.</summary>
    Task OpenSavedFileAsync(string filePath);

    /// <summary>Unsaved type-over text, printed as part of the page.</summary>
    IEnumerable<PdfTypewriterTextOperation> TypewriterTextOperations { get; }

    /// <summary>The redaction options pending marks are applied with on the printed copy.</summary>
    RedactionOptions PrintRedactionOptions { get; }

    /// <summary>The status bar's text, which counts the pages while they are drawn.</summary>
    string OperationStatus { get; set; }

    /// <summary>Put a form field, text box or note still being typed into the document.</summary>
    void FinishTypingOnPage();

    /// <summary>Bring the pending marks' page numbers up to date before they are read.</summary>
    void SyncPendingRedactionPages();
}
