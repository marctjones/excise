using System;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="CommentsPaneViewModel"/> needs from the window's view-model.</summary>
internal interface ICommentsPaneHost
{
    /// <summary>Go to a 0-based page as a jump, so Go Back returns (#2314).</summary>
    void JumpToPage(int pageIndex);

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>
    /// A comment was added that draws nothing on the page: count the edit, record it for undo
    /// (redo runs <paramref name="reAdd"/>) and read the comments again.
    /// </summary>
    void CommentAdded(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd);

    /// <summary>Delete an annotation with its replies, undoably.</summary>
    Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation);
}
