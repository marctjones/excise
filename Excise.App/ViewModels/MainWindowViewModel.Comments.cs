using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Encryption;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The Comments pane (#2372) on the main view-model: it lives in <see cref="CommentsPaneViewModel"/>.</summary>
internal partial class MainWindowViewModel : ICommentsPaneHost
{
    /// <summary>The Comments pane; XAML binds to it directly.</summary>
    public CommentsPaneViewModel CommentsPane { get; private set; }

    /// <inheritdoc cref="CommentsPaneViewModel.HasComments"/>
    public bool HasComments => CommentsPane.HasComments;

    /// <summary>The place of the chosen comment for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedCommentArea => IsCommentsSidebarVisible ? CommentsPane.SelectedArea : null;

    /// <summary>The author written into new comments (#2509); empty writes none.</summary>
    public string CommentAuthorName
    {
        get => _annotationWorkflow.AuthorName;
        set => _annotationWorkflow.AuthorName = value;
    }

    private void OnCommentsPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommentsPaneViewModel.HasComments))
            this.RaisePropertyChanged(nameof(HasComments));
        else if (e.PropertyName == nameof(CommentsPaneViewModel.SelectedArea))
            this.RaisePropertyChanged(nameof(MarkedCommentArea));
    }

    void ICommentsPaneHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    bool ICommentsPaneHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void ICommentsPaneHost.CommentAdded(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd)
    {
        // Nothing on the page changed, so no page, thumbnail or search text is made again.
        AnnotationEdits.AdjustAnnotationBookkeeping(+1);
        AnnotationEdits.RecordAnnotationAdd(description, pageNumber, added, reAdd);
        RefreshAnnotationInventory();
    }

    Task ICommentsPaneHost.DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation) =>
        DeleteAnnotationAsync(pageNumber, annotation);
}
