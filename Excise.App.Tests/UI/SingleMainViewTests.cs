using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The main screen where there is one screen and no windows, as on Android (#2678).</summary>
[Collection("AvaloniaTests")]
public class SingleMainViewTests
{
    /// <summary>
    /// Android sends its Back button as Escape and then as Back. Escape pressed the panel's Cancel
    /// button, and Back then closed the document as well.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task Back_ClosesTheOpenPanel_AndOnlyThenTheDocument()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("excise-single-").FullName, "document.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2);
        var vm = MainWindowViewModelTestFactory.Create();
        var view = new SingleMainView { DataContext = vm };
        var window = new Window { Content = view, Width = 400, Height = 800 };
        window.Show();
        await vm.LoadDocumentAsync(path);

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var panel = view.Panels.CreateDialog("Question", cancel);
        cancel.Click += (_, _) => panel.Close(false);
        var answer = panel.ShowAsync<bool>();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        PressBack(window).Should().BeTrue();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        (await answer).Should().BeFalse("Back answers as Cancel does");
        vm.IsDocumentLoaded.Should().BeTrue("one press closes one thing");

        PressBack(window).Should().BeTrue();
        await Task.Delay(500);
        vm.IsDocumentLoaded.Should().BeFalse();

        PressBack(window).Should().BeFalse("with nothing left to close, Android leaves the app");
        window.Close();
    }

    /// <summary>What Avalonia raises for Android's Back button. True when the app dealt with it.</summary>
    private static bool PressBack(TopLevel topLevel)
    {
        topLevel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        topLevel.RaiseEvent(back);
        return back.Handled;
    }
}
