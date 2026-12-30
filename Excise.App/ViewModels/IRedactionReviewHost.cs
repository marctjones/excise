using System.Threading.Tasks;
using System.Collections.Generic;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Redaction;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="RedactionReviewViewModel"/> needs from the window's view-model.</summary>
internal interface IRedactionReviewHost
{
    /// <summary>The open document as edited, or null.</summary>
    PdfDocument? ReviewedDocument { get; }

    /// <summary>The saved redaction settings.</summary>
    RedactionOptions RedactionOptions { get; }

    /// <summary>Unsaved Add Text boxes.</summary>
    IEnumerable<PdfTypewriterTextOperation> TypewriterTextOperations { get; }

    int CurrentPageIndex { get; set; }

    /// <summary>The status bar's progress text.</summary>
    string OperationStatus { get; set; }

    /// <summary>Put a form field, text box or note still being typed into the document.</summary>
    Task FinishTypingOnPage();

    /// <inheritdoc cref="Services.PdfDocumentService.WaitForAllPagesAsync"/>
    Task WaitForAllPagesAsync();

    /// <summary>True, after telling the user, while redactions are being applied.</summary>
    bool RejectEditWhileApplyingRedactions();
}
