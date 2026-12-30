using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Excise.App.Models;
using Excise.Authoring.Editing;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The type-over style inspector: what <see cref="TypewriterStyleInspector"/> (#2150) reads
/// from the window.
/// </summary>
internal partial class MainWindowViewModel : ITypewriterStyleHost
{
    /// <summary>The style inspector.</summary>
    public TypewriterStyleInspector TypewriterStyle { get; private set; }

    bool ITypewriterStyleHost.IsTypewriterMode => IsTypewriterMode;
    ObservableCollection<PdfTypewriterTextOperation> ITypewriterStyleHost.TypewriterTextOperations => Typewriter.TypewriterTextOperations;
    int ITypewriterStyleHost.IndexOfTypewriterOperation(Guid operationId) => Typewriter.IndexOfTypewriterOperation(operationId);
    void ITypewriterStyleHost.RecordTypewriterEdit(string description, Action mutate) => Typewriter.RecordTypewriterEdit(description, mutate);
    void ITypewriterStyleHost.RefreshTypewriterEditState() => Typewriter.RefreshTypewriterEditState();
}
