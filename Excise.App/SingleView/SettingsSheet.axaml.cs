using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>The Settings panel (#2695). A change counts at once, for every open document, and is kept.</summary>
internal partial class SettingsSheet : UserControl
{
    public SettingsSheet(MainWindowViewModel viewModel)
    {
        var preferences = new PreferencesViewModel();
        preferences.LoadFromMainViewModel(viewModel);
        DataContext = preferences;
        InitializeComponent();
        preferences.PropertyChanged += (_, _) => viewModel.PerformancePrefs.ApplySavedPreferences(preferences);
    }
}
