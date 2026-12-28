using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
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

    /// <summary>#2680: a long press selects the word, its handle takes more, and Copy copies it.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task LongPress_SelectsAWord_TheHandleExtendsIt_AndATapElsewhereClearsIt()
    {
        var (window, view, vm) = await OpenAsync(path => TestPdfGenerator.CreateTextOnlyPdf(path, "Tenant shall pay the rent"));
        var letters = vm.PdfCoreDocument!.GetPage(1).Letters;
        Point On(int letter) => view.Viewer.TranslatePoint(
            view.Viewer.GetViewerPositionForPageRect(1, letters[letter].GlyphRectangle)!.Value.Center, window)!.Value;

        var finger = window.TouchBegin(On(8)); // the h of "shall"
        (await UiWait.UntilAsync(() => vm.SelectedText.Length > 0, window)).Should().BeTrue();
        vm.SelectedText.Should().Be("shall");
        view.SelectionMenu.IsVisible.Should().BeFalse("the finger is still down");
        // The text itself is read when the finger is lifted.
        (int First, int Last) Selected()
        {
            var ends = view.Viewer.ContinuousPart.SelectionEnds()!.Value;
            int IndexOf(Letter letter) => letters.ToList().FindIndex(l => l.GlyphRectangle.Equals(letter.GlyphRectangle));
            return (IndexOf(ends.First.Letter), IndexOf(ends.Last.Letter));
        }
        window.TouchMove(finger, On(8) + new Vector(0.5, 0));
        Selected().Should().Be((7, 11), "no finger is ever quite still, and shall stays whole");
        window.TouchMove(finger, On(15)); // the y of "pay"
        Selected().Should().Be((7, 15), "shall pay");
        window.TouchMove(finger, On(0));
        Selected().Should().Be((0, 11), "Tenant shall: the word stays whole on the way back too");
        window.TouchMove(finger, On(8));
        Selected().Should().Be((7, 11));
        window.TouchEnd(finger, On(8));
        vm.SelectedText.Should().Be("shall");
        (await UiWait.UntilAsync(() => view.SelectionMenu.IsVisible, window)).Should().BeTrue();

        var handle = view.Viewer.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "LastSelectionHandle");
        var grip = handle.TranslatePoint(new Point(24, 10), window)!.Value;
        var drag = On(15) - On(11); // from the end of "shall" to the end of "pay"
        finger = window.TouchBegin(grip);
        window.TouchMove(finger, grip + (drag / 2));
        window.TouchMove(finger, grip + drag);
        window.TouchEnd(finger, grip + drag);
        vm.SelectedText.Should().Be("shall pay");

        var empty = new Point(200, 500);
        window.TouchEnd(window.TouchBegin(empty), empty);
        vm.SelectedText.Should().BeEmpty();
        view.SelectionMenu.IsVisible.Should().BeFalse();
        await Task.Delay(700);
        view.Bars.IsVisible.Should().BeTrue("the tap was for the selection");
        window.Close();
    }

    /// <summary>#2680</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ATapHidesTheBars_AndADoubleTapGoesCloserAndBackToPageWidth()
    {
        var (window, view, vm) = await OpenAsync(path => TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2));
        var pageWidth = vm.ZoomLevel;
        var at = new Point(200, 400);
        void Tap() => window.TouchEnd(window.TouchBegin(at), at);

        Tap();
        Tap();
        vm.ZoomLevel.Should().BeApproximately(pageWidth * 2, 0.001);
        await Task.Delay(700);
        view.Bars.IsVisible.Should().BeTrue();

        Tap();
        Tap();
        vm.ZoomLevel.Should().BeApproximately(pageWidth, 0.001);
        await Task.Delay(700);

        Tap();
        (await UiWait.UntilAsync(() => !view.Bars.IsVisible, window)).Should().BeTrue();
        window.Close();
    }

    /// <summary>The first lines of a document would be under the upper bar, with nothing above them to scroll to.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheFirstPage_BeginsBelowTheTopBar_AndABarBroughtLaterDoesNotMoveThePage()
    {
        var (window, view, _) = await OpenAsync(path => TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 4));
        view.TopBar.Bounds.Height.Should().BeGreaterThan(40);
        view.Viewer.Margin.Top.Should().Be(view.TopBar.Bounds.Height);

        view.Bars.IsVisible = false;
        window.UpdateLayout();
        view.Viewer.Margin.Top.Should().Be(0);

        view.Viewer.ContinuousPart.ContinuousScrollViewer.Offset = new Vector(0, 300);
        window.UpdateLayout();
        view.Bars.IsVisible = true;
        view.Viewer.Margin.Top.Should().Be(0);
        window.Close();
    }

    /// <summary>A document that opens is not the one an earlier error was about.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnError_GoesWhenADocumentOpens()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("excise-single-").FullName, "document.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 1);
        var vm = MainWindowViewModelTestFactory.Create();
        var view = new SingleMainView { DataContext = vm };
        var window = new Window { Content = view, Width = 412, Height = 860 };
        window.Show();
        vm.ToastService.ShowError("The file could not be read");
        view.Toast.IsOpen.Should().BeTrue();

        await vm.LoadDocumentAsync(path);
        view.Toast.IsOpen.Should().BeFalse();
        window.Close();
    }

    /// <summary>
    /// #2680: a double tap on a page whose picture arrives between the two taps, which then hit different controls.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ADoubleTap_CountsWhenThePageIsDrawnBetweenItsTaps()
    {
        var (window, view, vm) = await OpenAsync(path => TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2));
        var pageWidth = vm.ZoomLevel;
        var at = new Point(200, 400);
        void Tap() => window.TouchEnd(window.TouchBegin(at), at);
        Image? picture = null;
        (await UiWait.UntilAsync(() => (picture = window.InputHitTest(at) as Image) != null, window)).Should().BeTrue();

        picture!.IsHitTestVisible = false; // as before it is drawn
        window.UpdateLayout();
        Tap();
        picture.IsHitTestVisible = true;
        window.UpdateLayout();
        Tap();
        vm.ZoomLevel.Should().BeApproximately(pageWidth * 2, 0.001);
        await Task.Delay(700);
        view.Bars.IsVisible.Should().BeTrue("it was not two single taps");
        window.Close();
    }

    /// <summary>#2680: from field to field, onto the next page too, each on screen between the two bars.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FillingInAForm_ZoomsIn_NextGoesThroughTheFields_AndDoneGoesBack()
    {
        var (window, view, vm) = await OpenAsync(path =>
        {
            using var doc = PdfDocument.CreateNew();
            doc.Pages.AddBlank();
            doc.Pages.AddBlank();
            doc.AddTextField(1, new PdfRectangle(72, 740, 300, 760), "first");
            doc.AddTextField(1, new PdfRectangle(400, 20, 560, 40), "second");
            doc.AddTextField(2, new PdfRectangle(72, 400, 300, 420), "third");
            doc.Save(path);
        });
        var pageWidth = vm.ZoomLevel;
        TextBox? Focused() => window.FocusManager?.GetFocusedElement() as TextBox;
        string? Field() => (Focused()?.Tag as PdfField)?.FullName;
        void OnScreen()
        {
            var box = Focused()!;
            var top = box.TranslatePoint(default, view)!.Value.Y;
            top.Should().BeGreaterThanOrEqualTo(view.TopBar.Bounds.Bottom - 1);
            (top + box.Bounds.Height).Should().BeLessThanOrEqualTo(view.FormBar.Bounds.Top + 1);
        }

        SaveShows(view).Should().BeFalse();
        var at = view.Viewer.TranslatePoint(
            view.Viewer.GetViewerPositionForPageRect(1, new PdfRectangle(72, 740, 300, 760))!.Value.Center, window)!.Value;
        window.TouchEnd(window.TouchBegin(at), at);
        (await UiWait.UntilAsync(() => view.FormBar.IsVisible && vm.ZoomLevel == 1 && Field() == "first", window)).Should().BeTrue();
        OnScreen();

        window.KeyTextInput("Ellis");
        foreach (var name in new[] { "second", "third" })
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            (await UiWait.UntilAsync(() => Field() == name && view.FormFieldName.Text == name, window)).Should().BeTrue($"next is {name}");
            await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(200));
            OnScreen();
        }
        SaveShows(view).Should().BeTrue();
        view.Viewer.MoveToFormField(backward: true).Should().BeTrue();
        (await UiWait.UntilAsync(() => Field() == "second", window)).Should().BeTrue();

        PressBack(window).Should().BeTrue();
        (await UiWait.UntilAsync(() => !view.FormBar.IsVisible, window)).Should().BeTrue();
        vm.IsDocumentLoaded.Should().BeTrue();
        vm.ZoomLevel.Should().BeApproximately(pageWidth, 0.001);
        vm.PdfCoreDocument!.GetAcroForm()!.FindField("first")!.Value.Should().Be("Ellis");
        window.Close();
    }

    /// <summary>#2734: the field keeps the focus, the text typed so far and the caret while two fingers zoom.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZoomingWhileTyping_LeavesTheReaderInTheField(bool typed)
    {
        var (window, view, vm) = await OpenAsync(path =>
        {
            using var doc = PdfDocument.CreateNew();
            for (var page = 1; page <= 8; page++)
            {
                doc.Pages.AddBlank();
                doc.AddTextField(page, new PdfRectangle(72, 400, 300, 420), "field" + page);
            }
            doc.Save(path);
        });
        TextBox? Focused() => window.FocusManager?.GetFocusedElement() as TextBox;
        string? Field() => (Focused()?.Tag as PdfField)?.FullName;
        await vm.GoToPageCommand.Execute(1);
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(300));
        var at = view.Viewer.TranslatePoint(
            view.Viewer.GetViewerPositionForPageRect(2, new PdfRectangle(72, 400, 300, 420))!.Value.Center, window)!.Value;
        window.TouchEnd(window.TouchBegin(at), at);
        (await UiWait.UntilAsync(() => view.FormBar.IsVisible && Field() == "field2", window)).Should().BeTrue();
        if (typed)
        {
            window.KeyTextInput("Elis");
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        }

        // Android puts the keyboard away when nothing to type in has the focus, if only for a moment.
        var lost = 0;
        window.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.OldFocusedElement is not TextBox)
                lost++;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        var before = vm.ZoomLevel;
        foreach (var spread in new[] { 160, -100 })
        {
            Point left = new(180, 300), right = new(spread > 0 ? 220 : 380, 300);
            var (first, second) = (window.TouchBegin(left), window.TouchBegin(right));
            for (var step = 1; step <= 8; step++)
            {
                window.TouchMove(second, right + new Vector(spread * step / 8.0, 0));
                await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(30));
            }
            window.TouchEnd(second, right + new Vector(spread, 0));
            window.TouchEnd(first, left);
            await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(400));
            vm.ZoomLevel.Should().NotBe(before);
            before = vm.ZoomLevel;
            Field().Should().Be("field2");
            view.FormBar.IsVisible.Should().BeTrue();
            lost.Should().Be(0);
        }
        // Nor does scrolling its page out of the list.
        var scroller = view.Viewer.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ContinuousScrollViewer");
        foreach (var y in new[] { scroller.Extent.Height, scroller.Offset.Y })
        {
            scroller.Offset = scroller.Offset.WithY(y);
            await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(400));
            Field().Should().Be("field2");
            lost.Should().Be(0);
        }
        window.KeyTextInput("l");
        Focused()!.Text.Should().Be(typed ? "Ellis" : "l");
        PressBack(window).Should().BeTrue();
        (await UiWait.UntilAsync(() => !view.FormBar.IsVisible, window)).Should().BeTrue();
        vm.PdfCoreDocument!.GetAcroForm()!.FindField("field2")!.Value.Should().Be(typed ? "Ellis" : "l");
        window.Close();
    }

    internal static async Task<(Window Window, SingleMainView View, MainWindowViewModel ViewModel)> OpenAsync(Action<string> write)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("excise-single-").FullName, "document.pdf");
        write(path);
        var host = new SingleViewHost();
        var vm = MainWindowViewModelTestFactory.Create(dialogPresenter: new PanelDialogPresenter(host, new ToastService()));
        var view = host.View = new SingleMainView { DataContext = vm };
        var window = new Window { Content = view, Width = 412, Height = 860 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        await UiWait.UntilAsync(() => view.Viewer.ContinuousPart.ContinuousSlots?.Count > 0 && view.Margins!.IsDone && vm.ZoomLevel < 1, window);
        return (window, view, vm);
    }

    private static bool SaveShows(SingleMainView view) =>
        view.TopBar.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Save").IsVisible;

    /// <summary>What Avalonia raises for Android's Back button. True when the app dealt with it.</summary>
    internal static bool PressBack(TopLevel topLevel)
    {
        topLevel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        topLevel.RaiseEvent(back);
        return back.Handled;
    }
}
