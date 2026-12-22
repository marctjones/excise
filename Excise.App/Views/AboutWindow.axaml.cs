using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
            detail.Children.Add(Help("Select a component…"));
            return;
        }

        detail.Children.Add(new TextBlock
        {
            Text = $"{pkg.Id} {pkg.Version}",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        });

        if (!string.IsNullOrEmpty(pkg.LicenseName))
            detail.Children.Add(Help($"License: {pkg.LicenseName}"));

        if (!string.IsNullOrEmpty(pkg.Copyright))
            detail.Children.Add(Help(pkg.Copyright));

        if (!string.IsNullOrEmpty(pkg.Description))
            detail.Children.Add(new TextBlock
            {
                Text = pkg.Description,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 4),
            });

        if (!string.IsNullOrEmpty(pkg.Url))
        {
            var btn = new Button
            {
                Content = pkg.Url,
                Padding = new Thickness(6, 2),
                Margin = new Thickness(0, 4, 0, 6),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            btn.Click += (_, _) => OpenUrl(pkg.Url);
            detail.Children.Add(btn);
        }

        // #831: the verbatim texts themselves, not links to them.
        foreach (var text in pkg.Texts)
        {
            detail.Children.Add(new TextBlock
            {
                Text = text.Title,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
            detail.Children.Add(new TextBox
            {
                Text = text.Read(),
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas, Menlo, Monaco, monospace"),
                FontSize = 11,
                MaxHeight = 320,
            });
        }
    }

    // The task reports whether the OS took the link; it never throws, so it need not be awaited.
    private void OpenUrl(string? url) => _ = Services.UrlOpener.OpenAsync(url, Launcher);

    // Secondary text takes the shared help style (token colour, platform size)
    // instead of fading with Opacity (#2006).
    private static TextBlock Help(string text)
    {
        var block = new TextBlock { Text = text };
        block.Classes.Add("help");
        return block;
    }
}
