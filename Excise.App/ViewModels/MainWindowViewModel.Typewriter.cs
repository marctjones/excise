using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Excise.Authoring.Editing;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The typewriter tool. The pending text boxes and their edits live in <see cref="TypewriterActions"/> (#2381).
/// </summary>
internal partial class MainWindowViewModel : ITypewriterHost
{
    public TypewriterActions Typewriter { get; private set; }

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
