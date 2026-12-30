using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Excise.Authoring.Editing;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The typewriter tool. The pending text boxes and their edits live in <see cref="TypewriterActions"/>
/// (#2381); these members forward to it under their original names so XAML bindings and tests are
/// unchanged.
/// </summary>
internal partial class MainWindowViewModel : ITypewriterHost
{
    public TypewriterActions Typewriter { get; private set; }

    public ObservableCollection<PdfTypewriterTextOperation> TypewriterTextOperations => Typewriter.TypewriterTextOperations;

    public bool IsTypewriterMode
    {
        get => PageTool.Is(ActiveTool.Typewriter);
        set => PageTool.Set(ActiveTool.Typewriter, value);
    }

    private void ToggleTypewriterMode()
    {
        // #642: adding text modifies the document — /P bit 4. Block on
        // entering the mode (clear feedback up front); leaving it is free.
        if (!IsTypewriterMode && !Permissions.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.AddingTextTypewriter))
        {
            return;
        }

        IsTypewriterMode = !IsTypewriterMode;
    }

    public void OnTypewriterTextCreated(PdfRectangle rect, int pageNumber) =>
        Typewriter.OnTypewriterTextCreated(rect, pageNumber);

    public void OnTypewriterTextEdited(Guid operationId, string text, int pageNumber) =>
        Typewriter.OnTypewriterTextEdited(operationId, text, pageNumber);

    public void OnTypewriterTextBoundsChanged(Guid operationId, PdfRectangle rect, int pageNumber) =>
        Typewriter.OnTypewriterTextBoundsChanged(operationId, rect, pageNumber);

    public void OnTypewriterTextDeleted(Guid operationId) => Typewriter.OnTypewriterTextDeleted(operationId);

    /// <inheritdoc cref="TypewriterActions.HasPendingTypewriterEdits"/>
    public bool HasPendingTypewriterEdits => Typewriter.HasPendingTypewriterEdits;

    /// <inheritdoc cref="TypewriterActions.DiscardPendingTypewriterEdits"/>
    public void DiscardPendingTypewriterEdits() => Typewriter.DiscardPendingTypewriterEdits();

    /// <inheritdoc cref="TypewriterActions.GoToNextPendingTypewriterEdit"/>
    public void GoToNextPendingTypewriterEdit() => Typewriter.GoToNextPendingTypewriterEdit();

    private void ClearPendingTypewriterText() => Typewriter.ClearPendingTypewriterText();

    /// <summary>Re-raises the typewriter's property changes under the same names.</summary>
    private void OnTypewriterPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    bool ITypewriterHost.HasViewerDocument => PdfCoreDocument != null;

    bool ITypewriterHost.RejectEditWhileApplyingRedactions() => RejectEditWhileApplyingRedactions();

    bool ITypewriterHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        Permissions.EnsureDocumentPermission(action, actionDescription);

    void ITypewriterHost.OnTypewriterEditStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    void ITypewriterHost.OnTypedTextChanged() => Search.DocumentChanged();
}
