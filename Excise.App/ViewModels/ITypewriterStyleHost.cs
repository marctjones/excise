using System;
using System.Collections.ObjectModel;
using Excise.Authoring.Editing;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="TypewriterStyleInspector"/> needs from the window's view-model: whether the
/// type-over tool is active, the boxes it restyles, and the window's way to find a box, record a
/// restyle as one undoable edit, and refresh the edit state afterwards.
/// </summary>
internal interface ITypewriterStyleHost
{
    bool IsTypewriterMode { get; }
    ObservableCollection<PdfTypewriterTextOperation> TypewriterTextOperations { get; }
    int IndexOfTypewriterOperation(Guid operationId);
    void RecordTypewriterEdit(string description, Action mutate);
    void RefreshTypewriterEditState();
}
