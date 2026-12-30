using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The start screen (#2547), Reduce motion (#2546) and the translucent sidebar (#2545).
/// </summary>
[Collection("AvaloniaTests")]
public class ModernLookTests
{
    [FixedAvaloniaFact]
    public async Task StartScreen_ListsTheNewestFiles_AndARowOpensItsFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-start-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "START SCREEN");
        var vm = MainWindowViewModelTestFactory.Create();
        vm.RecentFiles.Files.Clear();
        vm.RecentFiles.Files.Add(path);
        for (var i = 0; i < 8; i++)
            vm.RecentFiles.Files.Add($"/nowhere/file{i}.pdf");
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var screen = window.FindControl<Control>("StartScreen")!;
            // It shows once the launch has gone idle, so a PDF given at launch comes first.
            for (var i = 0; i < 100 && !screen.IsEffectivelyVisible; i++)
                await Task.Delay(20);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            screen.IsEffectivelyVisible.Should().BeTrue();
            var rows = screen.GetVisualDescendants().OfType<ItemsControl>()
                .Single(c => c.Name == "StartScreenRecentFiles").GetVisualDescendants().OfType<Button>().ToList();
            rows.Should().HaveCount(6, "the list has to fit a small window");

            rows[0].Command!.Execute(rows[0].CommandParameter);
            for (var i = 0; i < 100 && !vm.IsDocumentLoaded; i++)
                await Task.Delay(50);

            vm.FilePath.Should().Be(path);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            screen.IsEffectivelyVisible.Should().BeFalse("the document takes its place");
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    [Fact]
    public void RecentDocument_ShortensOnlyTheHomeFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows shows the full folder");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        RecentDocument.FromPath(home + "/Taxes/w9.pdf").Folder.Should().Be("~/Taxes");
        RecentDocument.FromPath(home + "/w9.pdf").Folder.Should().Be("~");
        RecentDocument.FromPath(home + "-old/w9.pdf").Folder.Should().Be(home + "-old", "it is a different folder");
        RecentDocument.FromPath(home + "/Taxes/w9.pdf").Name.Should().Be("w9.pdf");
    }

    [FixedAvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Panels_FadeIn_UnlessMotionIsReduced(bool reduce)
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = WithAppStyles(new MainWindow { DataContext = vm, Width = 1200, Height = 800 });
        window.Show();
        try
        {
            vm.Session.ReduceMotion = reduce; // after Show: a new window loads the stored settings
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var bar = window.FindControl<Border>("AnnotationToolbarBorder")!;
            var lowest = 1.0;
            bar.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.OpacityProperty)
                    lowest = Math.Min(lowest, bar.Opacity);
            };

            vm.AnnotationTools.IsAnnotationToolbarVisible = true;
            await Task.Delay(400);
            await KeyboardTestHelpers.FlushDispatcherAsync();

            bar.IsEffectivelyVisible.Should().BeTrue();
            if (reduce)
                lowest.Should().Be(1.0);
            else
                lowest.Should().BeLessThan(1.0);
            bar.Opacity.Should().Be(1.0, "a finished fade leaves the panel fully drawn");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task TranslucentSidebar_StaysOpaque_WhenTheSystemDoesNotGrantTheEffect()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = WithAppStyles(new MainWindow { DataContext = vm, Width = 1200, Height = 800 });
        window.Show();
        try
        {
            vm.Session.TranslucentSidebar = true;
            await KeyboardTestHelpers.FlushDispatcherAsync();

            window.Classes.Should().NotContain("translucent");
            ((ISolidColorBrush)window.Background!).Color.A.Should().Be(255);

            // What the granted effect turns on.
            window.Classes.Add("translucent");
            await KeyboardTestHelpers.FlushDispatcherAsync();
            ((ISolidColorBrush)window.Background!).Color.A.Should().Be(0);
            var sidebar = (ISolidColorBrush)window.FindControl<Border>("LeftSidebarHost")!.Background!;
            sidebar.Color.A.Should().BeInRange(1, 254);
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void Settings_AreOffByDefault_AndRoundTrip()
    {
        new WindowSettings().ReduceMotion.Should().BeFalse();
        new WindowSettings().TranslucentSidebar.Should().BeFalse();

        var main = MainWindowViewModelTestFactory.Create();
        var prefs = new PreferencesViewModel();
        prefs.LoadFromMainViewModel(main);
        prefs.ReduceMotion = true;
        prefs.TranslucentSidebar = true;
        prefs.SaveToMainViewModel(main);
        var settings = new WindowSettings();
        main.PerformancePrefs.WritePreferencesTo(settings);
        settings.ReduceMotion.Should().BeTrue();
        settings.TranslucentSidebar.Should().BeTrue();

        prefs.ResetToDefaultsCommand.Execute().Subscribe();
        prefs.ReduceMotion.Should().BeFalse();
        prefs.TranslucentSidebar.Should().BeFalse();
    }

    private static T WithAppStyles<T>(T window) where T : Window
    {
        var root = new Uri("avares://Excise.App.Shared/");
        window.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri("avares://Excise.App.Shared/Styles/Brushes.axaml") });
        window.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri("avares://Excise.App.Shared/Styles/Icons.axaml") });
        // Brushes.axaml takes its colours from the app's theme; without it they are transparent.
        window.Styles.Add(new global::Avalonia.Themes.Fluent2.Fluent2Theme());
        window.Styles.Add(new StyleInclude(root) { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") });
        return window;
    }
}
