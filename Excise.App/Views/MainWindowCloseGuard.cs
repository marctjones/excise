using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Closing the window (#1233, #2840): ask about unsaved changes, then persist window state.
/// </summary>
internal sealed class MainWindowCloseGuard
{
    private readonly MainWindow _window;

    /// <summary>
    /// Set once the user has answered the unsaved-changes prompt and chosen to
    /// proceed, so the programmatic re-close does not ask again. Without it the
    /// re-issued <see cref="Window.Close"/> would re-enter this handler and
    /// prompt forever.
    /// </summary>
    private bool _closeApproved;

    internal MainWindowCloseGuard(MainWindow window) => _window = window;

    /// <summary>
    /// #1233. <see cref="Window.Closing"/> is synchronous and the prompt is
    /// not, so the only workable shape is: cancel this close, ask, and re-issue
    /// the close if the answer allows it.
    /// </summary>
    /// <remarks>
    /// This stays in code-behind because cancelling a routed window event and
    /// re-invoking <c>Close()</c> is view mechanics that a ViewModel has no
    /// handle on. Every DECISION — whether anything is dirty, how a save is
    /// routed so an original is preserved, what a failed save means — belongs
    /// to <see cref="MainWindowViewModel.ConfirmDiscardUnsavedChangesAsync"/>
    /// and is tested there.
    /// </remarks>
    internal void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_closeApproved)
            _ = (_window.DataContext as MainWindowViewModel)?.FinishTypingOnPage();

        if (!_closeApproved && HasUnsavedChanges)
        {
            e.Cancel = true;

            // Fire-and-forget deliberately: the handler must return
            // synchronously with Cancel set, and the continuation re-enters
            // Close() on the UI thread once the user has answered.
            _ = PromptThenCloseAsync();
            return;
        }

        // #1546: a Windows print job still being sent is aborted, best
        // effort, rather than left for the process exit to cut short.
        (_window.DataContext as MainWindowViewModel)?.Printing.CancelPrintInProgress();
        PersistWindowStateOnClose();
    }

    /// <summary>
    /// Whether closing would lose changes: in any of this window's tabs (#1554), or in the one
    /// session it shows. A window whose tabs were all merged elsewhere holds nothing, even though
    /// it still shows the last of them until it closes.
    /// </summary>
    private bool HasUnsavedChanges => _window.SessionBinding.HasUnsavedChanges;

    private async System.Threading.Tasks.Task PromptThenCloseAsync()
    {
        try
        {
            var proceed = _window.SessionBinding.DocumentTabs is { } tabs
                ? await tabs.ConfirmDiscardAllAsync(Strings.CloseThisWindow)
                : _window.DataContext is not MainWindowViewModel { HasUnsavedDocumentChanges: true } viewModel
                    || await viewModel.ConfirmDiscardUnsavedChangesAsync(Strings.CloseThisWindow);
            if (!proceed)
                return;

            _closeApproved = true;
            _window.Close();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // Nothing awaits this continuation, so an escaping exception would
            // be an unobserved task: the window would silently stay open with
            // no diagnostic. Fail toward keeping the document (do NOT set
            // _closeApproved) but say why.
            System.Diagnostics.Debug.WriteLine($"Unsaved-changes close prompt failed: {ex}");
        }
#pragma warning restore CA1031
    }

    private void PersistWindowStateOnClose()
    {
        // Through the store, never by saving the startup snapshot: saving that
        // would revert a Preferences save and every document state written since.
        var viewModel = _window.DataContext as MainWindowViewModel;

        _window.SettingsStore.Update(settings =>
        {
            viewModel?.PerformancePrefs.WriteWindowStateTo(settings);
            settings.CaptureFrom(_window);
        });
        // Cancel any pending toast auto-dismiss so nothing is left queued on
        // the dispatcher when the window/test tears down.
        _window.ToastSurface.Stop();
    }
}
