using System.Collections.ObjectModel;
using System.ComponentModel;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Reveal hidden text: what the scan in <see cref="HiddenTextRevealViewModel"/> (#2150)
/// reads from the window.
/// </summary>
internal partial class MainWindowViewModel : IHiddenTextHost
{
    /// <summary>The hidden-text reveal.</summary>
    public HiddenTextRevealViewModel HiddenText { get; private set; }

    bool IHiddenTextHost.IsDocumentLoaded => _documentService.IsDocumentLoaded;
    string IHiddenTextHost.CurrentFilePath => Document.WorkingPath;
    int IHiddenTextHost.CurrentPageIndex => CurrentPageIndex;
    Task IHiddenTextHost.WaitForAllPagesAsync() => _documentService.WaitForAllPagesAsync();
}
