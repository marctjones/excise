using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Dark Pages (#2316): light text on a dark page, for reading at night. It changes only what
/// the screen shows; printing, exports and the file keep the document's colours.
/// </summary>
internal partial class MainWindowViewModel
{
    private bool _isDarkPages;

    public ReactiveCommand<Unit, Unit> ToggleDarkPagesCommand { get; private set; } = null!;

    /// <summary>The reader's choice, kept in window.json.</summary>
    public bool IsDarkPages
    {
        get => _isDarkPages;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _isDarkPages, value);
            this.RaisePropertyChanged(nameof(ShowsDarkPages));
        }
    }

    /// <summary>
    /// What the viewer shows. Redaction mode shows the document's own colours, so the marks are
    /// judged against the page that will be saved.
    /// </summary>
    public bool ShowsDarkPages => IsDarkPages && !IsRedactionMode;
}
