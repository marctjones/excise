using System.Collections.ObjectModel;
using System.ComponentModel;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Reveal hidden text on the main view-model: the scan lives in
/// <see cref="HiddenTextRevealViewModel"/> (#2150). These members forward to it under their
/// original names so XAML bindings, the macOS menu and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : IHiddenTextHost
{
    /// <summary>The hidden-text reveal. Raises the same property names as the forwarding members below.</summary>
    internal HiddenTextRevealViewModel HiddenText { get; }

    /// <inheritdoc cref="HiddenTextRevealViewModel.RevealHiddenText"/>
    public bool RevealHiddenText
    {
        get => HiddenText.RevealHiddenText;
        set => HiddenText.RevealHiddenText = value;
    }

    /// <inheritdoc cref="HiddenTextRevealViewModel.RevealRasterizedHidden"/>
    public bool RevealRasterizedHidden
    {
        get => HiddenText.RevealRasterizedHidden;
        set => HiddenText.RevealRasterizedHidden = value;
    }

    /// <inheritdoc cref="HiddenTextRevealViewModel.HiddenTextHighlights"/>
    public ObservableCollection<HiddenTextHighlight> HiddenTextHighlights => HiddenText.HiddenTextHighlights;

    public bool IsHiddenTextScanInProgress => HiddenText.IsHiddenTextScanInProgress;

    /// <summary>Re-raises the reveal's property changes under the same names.</summary>
    private void OnHiddenTextPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    bool IHiddenTextHost.IsDocumentLoaded => _documentService.IsDocumentLoaded;
    string IHiddenTextHost.CurrentFilePath => _currentFilePath;
    int IHiddenTextHost.CurrentPageIndex => CurrentPageIndex;
}
