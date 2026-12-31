using Avalonia.Controls;
using Avalonia.Media;
using Excise.App.Controls;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Views;

internal partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClicked(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e) => Close();

    private void OnVisitGitHubClicked(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is AboutWindowViewModel vm)
            OpenUrl(vm.ProjectUrl);
    }

    /// <summary>
    /// Repaint the detail pane with the selected package's full license
    /// notice, copyright, and primary URL. Building the panel imperatively
    /// here is simpler than templating each field — the layout is fixed
    /// and we want the license text in a read-only TextBox so the user
    /// can copy it.
    /// </summary>
    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var detail = this.FindControl<StackPanel>("DetailPanel");
        if (detail == null) return;
        detail.Children.Clear();

        if ((sender as ListBox)?.SelectedItem is not ThirdPartyPackage pkg)
        {
            detail.Children.Add(LicensePage.Help(Strings.SelectAComponent));
            return;
        }

        detail.Children.Add(new TextBlock
        {
            Text = $"{pkg.Id} {pkg.Version}",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        });
        detail.Children.AddRange(LicensePage.Build(pkg, OpenUrl));
    }

    // The task reports whether the OS took the link; it never throws, so it need not be awaited.
    private void OpenUrl(string? url) => _ = Services.UrlOpener.OpenAsync(url, Launcher);
}
