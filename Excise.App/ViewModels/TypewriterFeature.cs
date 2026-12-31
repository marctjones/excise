using Excise.Authoring.Editing;
using System.Collections.ObjectModel;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>Add Text: the boxes typed on a page before a save writes them, and their style.</summary>
internal sealed class TypewriterFeature : ITypewriterHost, ITypewriterStyleHost
{
    private readonly FeatureContext _context;
    private readonly PageNavigationViewModel _navigation;

    internal TypewriterFeature(FeatureContext context, PageViewFeature view)
    {
        _context = context;
        _navigation = view.Navigation;
        Style = new TypewriterStyleInspector(this);
        Typewriter = new TypewriterActions(
            context.Logger, context.Toasts, context.History.Store, context.FileState, Style, this, context.Lifecycle);
    }

    internal TypewriterActions Typewriter { get; }

    internal TypewriterStyleInspector Style { get; }

    /// <summary>A box was added, changed or removed, so what Find reads has changed.</summary>
    internal event EventHandler? TextChanged;

    bool ITypewriterHost.HasViewerDocument => _context.Document.Pdf != null;

    int ITypewriterHost.CurrentPage => _navigation.CurrentPage;

    int ITypewriterHost.CurrentPageIndex
    {
        get => _navigation.CurrentPageIndex;
        set => _navigation.CurrentPageIndex = value;
    }

    int ITypewriterHost.TotalPages => _context.Document.PageCount;

    bool ITypewriterHost.RejectEditWhileApplyingRedactions() => _context.RejectEditWhileApplyingRedactions();

    bool ITypewriterHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    void ITypewriterHost.OnTypewriterEditStateChanged() => _context.Document.RaiseEditsChanged();

    void ITypewriterHost.OnTypedTextChanged() => TextChanged?.Invoke(this, EventArgs.Empty);

    bool ITypewriterStyleHost.IsTypewriterMode => _context.Tool.Is(ActiveTool.Typewriter);

    ObservableCollection<PdfTypewriterTextOperation> ITypewriterStyleHost.TypewriterTextOperations =>
        Typewriter.TypewriterTextOperations;

    int ITypewriterStyleHost.IndexOfTypewriterOperation(Guid operationId) =>
        Typewriter.IndexOfTypewriterOperation(operationId);

    void ITypewriterStyleHost.RecordTypewriterEdit(string description, Action mutate) =>
        Typewriter.RecordTypewriterEdit(description, mutate);

    void ITypewriterStyleHost.RefreshTypewriterEditState() => Typewriter.RefreshTypewriterEditState();
}
