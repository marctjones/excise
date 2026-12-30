using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Controls;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Moving and adding pages says what happened and offers Undo (#2598); extracting them offers to
/// open the new file (#2603).
/// </summary>
[Collection("AvaloniaTests")]
public class PageChangeMessageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-pagemessage-{Guid.NewGuid():N}");
    private readonly List<ToastService.ToastEventArgs> _toasts = [];
    private readonly List<ToastService.ToastEventArgs> _dismissed = [];

    public PageChangeMessageTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private async Task<MainWindowViewModel> OpenAsync(int pageCount)
    {
        var path = Path.Combine(_dir, "base.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount);
        var toasts = new ToastService();
        toasts.ToastRequested += (_, toast) => _toasts.Add(toast);
        toasts.ToastDismissed += (_, toast) => _dismissed.Add(toast);
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts, thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(path);
        _toasts.Clear();
        return vm;
    }

    private static string Order(MainWindowViewModel vm) => string.Join(",", Enumerable.Range(1, vm.TotalPages)
        .Select(page => Enumerable.Range(1, 9).First(n => vm.PdfCoreDocument!.GetPage(page).Text.Contains($"Page {n} Content"))));

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(new[] { 2 }, 7, "Page 3 moved after page 7")]
    [InlineData(new[] { 6 }, 2, "Page 7 moved after page 2")]
    [InlineData(new[] { 6 }, 0, "Page 7 moved to the start")]
    [InlineData(new[] { 2 }, 9, "Page 3 moved to the end")]
    [InlineData(new[] { 0, 4 }, 7, "2 pages moved after page 7")]
    [InlineData(new[] { 0, 4 }, 5, "2 pages moved after page 4")] // page 5 moves too, so it names no place
    [InlineData(new[] { 0, 4 }, 1, "2 pages moved to the start")]
    public async Task MovingPages_SaysWhichWentWhere_InTheNumbersBeforeTheMove(int[] pages, int gap, string expected)
    {
        var vm = await OpenAsync(9);

        await vm.PageOrganization.MovePagesToAsync(pages, gap);

        var toast = _toasts.Should().ContainSingle().Subject;
        toast.Message.Should().Be(expected);
        toast.Action!.Label.Should().Be("Undo");
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(0, "1 page added at the start")]
    [InlineData(2, "1 page added after page 2")]
    [InlineData(3, "1 page added at the end")]
    public async Task InsertingPages_SaysWhereTheyAre(int insertAt, string expected)
    {
        var vm = await OpenAsync(3);
        var source = Path.Combine(_dir, "insert.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Inserted");

        await vm.InsertDroppedFilesAsync([source], insertAt);

        var toast = _toasts.Should().ContainSingle().Subject;
        toast.Message.Should().Be(expected);
        await toast.Action!.RunAsync();
        Order(vm).Should().Be("1,2,3");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task SeveralPagesAndABlankOne_AreCounted()
    {
        var vm = await OpenAsync(3);
        var source = Path.Combine(_dir, "insert.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 4);

        await vm.InsertDroppedFilesAsync([source], 1);
        vm.CurrentPageIndex = 0;
        await vm.PageOrganization.InsertBlankPageAfterCommand.Execute();

        _toasts.Select(t => t.Message).Should().Equal("4 pages added after page 1", "1 page added after page 1");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Undo_TakesBackThatMoveOnly_AndTheMessageGoesOnceItIsNotTheLatestStep()
    {
        var vm = await OpenAsync(4);
        await vm.PageOrganization.MovePagesToAsync([0], 4);
        var first = _toasts.Single();
        _dismissed.Should().BeEmpty();

        await vm.PageOrganization.MovePagesToAsync([0], 2);
        Order(vm).Should().Be("3,2,4,1");
        _dismissed.Should().Equal(first);
        await first.Action!.RunAsync();
        Order(vm).Should().Be("3,2,4,1", "the first move is no longer the latest step");

        await _toasts[^1].Action!.RunAsync();
        Order(vm).Should().Be("2,3,4,1");
        _dismissed.Should().HaveCount(2);
        _toasts.Should().HaveCount(2, "undoing says nothing");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task OnePlaceEarlierOrLater_AndAMoveToTheSamePlace_StayQuiet()
    {
        var vm = await OpenAsync(3);

        await vm.PageOrganization.MovePagesLaterCommand.Execute();
        await vm.PageOrganization.MovePagesEarlierCommand.Execute();
        await vm.PageOrganization.MovePagesToAsync([1], 2);

        _toasts.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ExtractingPages_OffersToOpenTheNewFile()
    {
        var vm = await OpenAsync(3);
        var extracted = Path.Combine(_dir, "extracted.pdf");

        await vm.PageOrganization.ExtractPagesToFileAsync(extracted, [1, 2]);

        var toast = _toasts.Should().ContainSingle().Subject;
        (toast.Message, toast.Details, toast.Action!.Label).Should().Be(("Pages extracted", "Saved to extracted.pdf", "Open"));
        vm.TotalPages.Should().Be(3, "nothing opens until the button is pressed");
        await toast.Action.RunAsync();
        Order(vm).Should().Be("2,3");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task OpeningANewFileThatIsGone_SaysSo_AndKeepsTheDocument()
    {
        var vm = await OpenAsync(3);
        var extracted = Path.Combine(_dir, "extracted.pdf");
        await vm.PageOrganization.ExtractPagesToFileAsync(extracted, [1]);
        File.Delete(extracted);

        await _toasts.Single().Action!.RunAsync();

        _toasts[^1].Severity.Should().Be(ToastService.ToastSeverity.Error);
        vm.TotalPages.Should().Be(3);
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task TheUndoButton_InTheWindow_UndoesAndCloses_AndAPlainMessageHasNoButton()
    {
        // The app's theme and styles: without them a notice has no template, and so no buttons.
        var theme = new Styles
        {
            new global::Avalonia.Themes.Fluent2.Fluent2Theme(),
            new StyleInclude(new Uri("avares://Excise.App.Shared/")) { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") },
        };
        Application.Current!.Styles.Add(theme);
        var vm = await OpenAsync(3);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            var notice = window.FindControl<NoticeBar>("ToastInfoBar")!;
            Button? Action() => notice.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Name == NoticeBar.ActionButtonPart);

            await vm.PageOrganization.MovePagesToAsync([0], 3);
            await SettleAsync(window, () => notice.IsOpen && Action() is { IsVisible: true, Bounds.Width: > 0 });
            Action()!.Content.Should().Be("Undo");

            var at = Action()!.TranslatePoint(new Point(Action()!.Bounds.Width / 2, Action()!.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            await SettleAsync(window, () => Order(vm) == "1,2,3");
            notice.IsOpen.Should().BeFalse();

            vm.ToastService.ShowInfo("Something else");
            await SettleAsync(window, () => notice.IsOpen);
            Action()!.IsVisible.Should().BeFalse("the button belonged to the message before");
        }
        finally
        {
            window.Close();
            Application.Current!.Styles.Remove(theme);
        }
    }

    private static async Task SettleAsync(Window window, Func<bool> until)
    {
        for (var i = 0; i < 100 && !until(); i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        until().Should().BeTrue();
    }
}
