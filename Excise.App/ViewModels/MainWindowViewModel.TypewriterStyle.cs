using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using Excise.Core.Editing;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The type-over style inspector on the main view-model: it lives in
/// <see cref="TypewriterStyleInspector"/> (#2150). These members forward to it under their
/// original names so XAML bindings and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : ITypewriterStyleHost
{
    /// <summary>The style inspector. Raises the same property names as the forwarding members below.</summary>
    internal TypewriterStyleInspector TypewriterStyle { get; }

    /// <inheritdoc cref="TypewriterStyleInspector.IsTypewriterStyleInspectorVisible"/>
    public bool IsTypewriterStyleInspectorVisible => TypewriterStyle.IsTypewriterStyleInspectorVisible;

    public double TypewriterFontSize
    {
        get => TypewriterStyle.TypewriterFontSize;
        set => TypewriterStyle.TypewriterFontSize = value;
    }

    public Color TypewriterColor
    {
        get => TypewriterStyle.TypewriterColor;
        set => TypewriterStyle.TypewriterColor = value;
    }

    /// <inheritdoc cref="TypewriterStyleInspector.TypewriterColorBrush"/>
    public IBrush TypewriterColorBrush => TypewriterStyle.TypewriterColorBrush;

    public int TypewriterAlignmentIndex
    {
        get => TypewriterStyle.TypewriterAlignmentIndex;
        set => TypewriterStyle.TypewriterAlignmentIndex = value;
    }

    /// <inheritdoc cref="TypewriterStyleInspector.SetTypewriterColor"/>
    public void SetTypewriterColor(string? hex) => TypewriterStyle.SetTypewriterColor(hex);

    /// <summary>Re-raises the inspector's property changes under the same names.</summary>
    private void OnTypewriterStylePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    bool ITypewriterStyleHost.IsTypewriterMode => IsTypewriterMode;
    ObservableCollection<PdfTypewriterTextOperation> ITypewriterStyleHost.TypewriterTextOperations => TypewriterTextOperations;
    int ITypewriterStyleHost.IndexOfTypewriterOperation(Guid operationId) => IndexOfTypewriterOperation(operationId);
    void ITypewriterStyleHost.RecordTypewriterEdit(string description, Action mutate) => RecordTypewriterEdit(description, mutate);
    void ITypewriterStyleHost.RefreshTypewriterEditState() => RefreshTypewriterEditState();
}
