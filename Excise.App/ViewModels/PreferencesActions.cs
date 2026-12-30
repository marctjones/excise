using System.Reactive;
using ReactiveUI;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Preferences (#2000, #2814).
/// </summary>
internal sealed class PreferencesActions
{
    private readonly MainWindowViewModel _vm;

    internal PreferencesActions(MainWindowViewModel vm)
    {
        _vm = vm;
        ShowPreferencesCommand = ReactiveCommand.Create(() => ShowPreferences());
    }

    public ReactiveCommand<Unit, Unit> ShowPreferencesCommand { get; }

    /// <param name="section">The heading to open at, or null for the top.</param>
    internal void ShowPreferences(string? section = null)
    {
        _vm._logger.LogInformation("Show preferences dialog");

        var preferencesViewModel = new PreferencesViewModel
        {
            Assistant = _vm.CreateAssistantPreferences(),
            StartSection = section,
        };
        preferencesViewModel.LoadFromMainViewModel(_vm);
        // #2000: changes apply as they are made and once more when the window
        // closes, always on the UI thread (the viewer's cache setters VerifyAccess)
        // and always through the one path the old Save button used.
        preferencesViewModel.ApplyRequested = () => _vm.PerformancePrefs.ApplySavedPreferences(preferencesViewModel);
        preferencesViewModel.ConfirmReset = () => _vm._dialogService.ShowConfirmAsync(
            Strings.ResetToDefaults,
            Strings.RestoreEveryPreferenceToItsDefault);

        if (_vm._dialogs.HasOwner)
        {
            // Not awaited: the command returns once the dialog is shown (tests
            // await Execute() and then look for the owned window).
            _ = _vm._dialogs.ShowDialogAsync(preferencesViewModel);
        }
        else
        {
            _vm._logger.LogWarning("Could not find main window to show preferences dialog");
        }
    }
}
