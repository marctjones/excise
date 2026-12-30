using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.App.Composition;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Services.Recovery;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Several open documents on one screen, as on Android (#2694).</summary>
[Collection("AvaloniaTests")]
public sealed class SingleViewSessionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-several-").FullName;
    private readonly OpenedCopiesTests.FakeDocuments _documents = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly List<(SingleViewSession Session, ServiceProvider Services)> _started = [];

    public void Dispose()
    {
        foreach (var (session, services) in _started)
        {
            foreach (var document in session.Documents)
                document.Release();
            services.Dispose();
        }
        Directory.Delete(_folder, recursive: true);
        // The storage is shared by the whole test run.
        if (Directory.Exists(AppPaths.RecoveryDir))
            Directory.Delete(AppPaths.RecoveryDir, recursive: true);
        var copies = Path.Combine(AppPaths.DataDir, "opened");
        if (Directory.Exists(copies))
            Directory.Delete(copies, recursive: true);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task EachDocument_KeepsItsPlaceZoomAndChanges_WhileAnotherIsInFront()
    {
        var (session, window) = await StartAsync();
        await session.OpenAsync(Pdf("lease", pages: 6));
        var lease = session.Current;
        await ShownAsync(session, window);
        lease.ViewModel!.ZoomLevel = 1.5;
        await lease.ViewModel.Navigation.GoToPageCommand.Execute(3);
        await UiWait.UntilAsync(() => lease.ViewModel.CurrentPageIndex == 3, window);
        var scroller = lease.View!.Viewer.ContinuousPart.ContinuousScrollViewer;
        scroller.Offset += new Vector(0, 120);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        var place = scroller.Offset;
        Change(lease);

        await session.OpenAsync(Pdf("form", pages: 2));
        var form = session.Current;
        await ShownAsync(session, window);
        Change(form);
        form.Should().NotBeSameAs(lease);
        form.View!.DocumentCount.Text.Should().Be("2");

        await OpenListAsync(window);
        SingleMainViewPagesAndFindTests.Named(window, "lease.pdf, Page 4 of 7, Not saved").Should().NotBeNull();
        SingleMainViewPagesAndFindTests.Named(window, "form.pdf, Page 1 of 3, Not saved").Should().NotBeNull();
        await TapAsync(window, "lease.pdf, Page 4 of 7, Not saved");

        await UiWait.UntilAsync(() => session.Current == lease, window);
        await ShownAsync(session, window);
        session.Current.Should().BeSameAs(lease);
        lease.View.IsEffectivelyVisible.Should().BeTrue();
        lease.View.Panels.IsVisible.Should().BeFalse("the list goes once a document is chosen");
        lease.ViewModel.ZoomLevel.Should().Be(1.5);
        lease.ViewModel.CurrentPageIndex.Should().Be(3);
        lease.View.Viewer.ContinuousPart.ContinuousScrollViewer.Offset.Should().Be(place);
        lease.HasUnsavedChanges.Should().BeTrue();
        form.HasUnsavedChanges.Should().BeTrue();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACross_ClosesAnUnchangedDocumentAtOnce_AndAsksAboutAChangedOne()
    {
        var (session, window) = await StartAsync();
        foreach (var name in new[] { "first", "second", "third" })
            await session.OpenAsync(Pdf(name, pages: 1));
        Change(session.Documents[1]);
        await ShownAsync(session, window);

        await OpenListAsync(window);
        await TapAsync(window, "Close first.pdf");
        session.Documents.Should().HaveCount(2);
        session.Current.View!.Panels.IsVisible.Should().BeTrue("nothing was asked, so the list stays");
        session.Current.View.DocumentCount.Text.Should().Be("2");

        await TapAsync(window, "Close second.pdf");
        await UiWait.UntilAsync(() => SingleMainViewPagesAndFindTests.ButtonWith(session.Current.View!.Panels, "Cancel") != null, window);
        session.Current.Path.Should().EndWith("second.pdf", "the question is asked over the document it is about");
        await SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.ButtonWith(session.Current.View!.Panels, "Cancel"));
        await UiWait.UntilAsync(() => !session.Current.View!.Panels.IsVisible, window);
        session.Documents.Should().HaveCount(2);

        await OpenListAsync(window);
        await TapAsync(window, "Close second.pdf");
        await SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.ButtonWith(session.Current.View!.Panels, "Don't Save"));
        await UiWait.UntilAsync(() => session.Documents.Count == 1, window);
        session.Current.Path.Should().EndWith("third.pdf", "the document that was in front before comes back");

        SingleMainViewTests.PressBack(window).Should().BeTrue();
        await UiWait.UntilAsync(() => session.ViewModel.RecentFiles.IsStartScreenVisible, window);
        session.ViewModel.RecentFiles.IsStartScreenVisible.Should().BeTrue("the last one leaves the start screen");
        window.Close();
    }

    /// <summary>Text still being typed is in the document, so its cross asks before losing it.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TextStillBeingTyped_Counts_WhenTheListOpensOrAnotherDocumentComesForward()
    {
        var (session, window) = await StartAsync();
        var path = Path.Combine(_folder, "form.pdf");
        using (var form = PdfDocument.CreateNew())
        {
            form.Pages.AddBlank();
            form.AddTextField(1, new PdfRectangle(72, 500, 300, 520), "name");
            form.Save(path);
        }
        await session.OpenAsync(path);
        var document = session.Current;
        await ShownAsync(session, window);
        TextBox? Input() => document.View!.Viewer.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Tag is PdfField);
        await UiWait.UntilAsync(() => Input() != null, window);

        Input()!.Focus();
        Input()!.Text = "Jordan";
        document.HasUnsavedChanges.Should().BeFalse("fixture: nothing has taken the text yet");
        document.View!.DocumentsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiWait.UntilAsync(() => SingleMainViewPagesAndFindTests.Named(window, "form.pdf, Page 1 of 1, Not saved") != null, window);
        SingleMainViewPagesAndFindTests.Named(window, "form.pdf, Page 1 of 1, Not saved").Should().NotBeNull();
        SingleMainViewTests.PressBack(window);

        await UiWait.UntilAsync(() => Input() != null, window);
        Input()!.Focus();
        Input()!.Text = "Jordan Ellis";
        await session.OpenAsync(Pdf("other", pages: 1));
        document.ViewModel!.PdfCoreDocument!.GetAcroForm()!.FindField("name")!.Value.Should().Be("Jordan Ellis");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ALongList_LeavesOpenFileOnTheScreen()
    {
        var (session, window) = await StartAsync();
        for (var i = 1; i <= 12; i++)
            await session.OpenAsync(Pdf("document " + i, pages: 1));
        await ShownAsync(session, window);

        await OpenListAsync(window);

        // It waits until the button is on the screen.
        await SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.ButtonWith(session.Current.View!.Panels, "Open File"));
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AfterTheSystemEndsTheApp_AllDocumentsAreListed_AndLoadWhereTheyWere()
    {
        var (before, first) = await StartAsync();
        await before.OpenAsync(Pdf("lease", pages: 5));
        await before.ViewModel.Navigation.GoToPageCommand.Execute(2);
        await before.OpenAsync(Pdf("form", pages: 4));
        await before.ViewModel.Navigation.GoToPageCommand.Execute(1);
        await ShownAsync(before, first);
        before.SavePlaces();
        first.Close();

        var (after, window) = await StartAsync();
        await UiWait.UntilAsync(() => after.Current is { IsLoaded: true, IsLoading: false }, window);

        after.Current.Path.Should().EndWith("form.pdf");
        after.ViewModel.CurrentPageIndex.Should().Be(1);
        after.Documents.Should().HaveCount(2);
        after.Current.View!.DocumentCount.Text.Should().Be("2");
        var lease = after.Documents.Single(document => document != after.Current);
        lease.ViewModel.Should().BeNull("a document costs nothing until it is looked at");

        await OpenListAsync(window);
        await TapAsync(window, "lease.pdf, Page 3");
        await UiWait.UntilAsync(() => lease is { IsLoaded: true, IsLoading: false }, window);
        after.Current.Should().BeSameAs(lease);
        after.ViewModel.CurrentPageIndex.Should().Be(2);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ADocumentThatIsOpenAlready_ComesToTheFront_AndIsNotCopiedOver()
    {
        const string address = "content://files/document/lease";
        var (session, window) = await StartAsync();
        _documents.Contents[address] = File.ReadAllBytes(Pdf("source", pages: 2));
        session.Open(address);
        await UiWait.UntilAsync(() => session.Current is { IsLoaded: true, IsLoading: false }, window);
        var lease = session.Current;
        var opened = File.ReadAllBytes(lease.Path!);
        Change(lease);
        await session.OpenAsync(Pdf("other", pages: 1));

        _documents.Contents[address] = File.ReadAllBytes(Pdf("newer", pages: 4));
        session.Open(address);
        await UiWait.UntilAsync(() => session.Current == lease, window);

        session.Current.Should().BeSameAs(lease);
        session.Documents.Should().HaveCount(2);
        lease.HasUnsavedChanges.Should().BeTrue();
        File.ReadAllBytes(lease.Path!).Should().Equal(opened);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AFileThatDoesNotOpen_LeavesTheDocumentThatWasThere()
    {
        var (session, window) = await StartAsync();
        await session.OpenAsync(Pdf("lease", pages: 1));
        var lease = session.Current;
        var broken = Path.Combine(_folder, "broken.pdf");
        File.WriteAllText(broken, "not a PDF");

        var opening = session.OpenAsync(broken);
        await SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.ButtonWith(window, "OK"));
        await opening;

        session.Documents.Should().ContainSingle().Which.Should().BeSameAs(lease);
        session.Current.Should().BeSameAs(lease);
        await ShownAsync(session, window);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANewActivity_ShowsTheSameDocuments()
    {
        var (session, first) = await StartAsync();
        await session.OpenAsync(Pdf("lease", pages: 1));
        await session.OpenAsync(Pdf("form", pages: 1));
        Change(session.Current);

        var window = new Window { Content = session.CreateView(), Width = 412, Height = 860 };
        window.Show();
        first.Close();
        await ShownAsync(session, window);

        session.Current.View!.DocumentCount.Text.Should().Be("2");
        session.Current.HasUnsavedChanges.Should().BeTrue();
        await OpenListAsync(window);
        await TapAsync(window, "lease.pdf, Page 1 of 1");
        await ShownAsync(session, window);
        session.Current.Path.Should().EndWith("lease.pdf");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task UnsavedChangesInTwoDocuments_ComeBack_AfterTheSystemEndsTheApp()
    {
        const string address = "content://files/document/lease";
        var (before, first) = await StartAsync();
        _documents.Contents[address] = File.ReadAllBytes(Pdf("source", pages: 2));
        before.Open(address);
        await UiWait.UntilAsync(() => before.Current is { IsLoaded: true, IsLoading: false }, first);
        var path = before.Current.Path!;
        Change(before.Current);
        await before.OpenAsync(Pdf("form", pages: 1));
        Change(before.Current);
        before.SavePlaces();
        await EndAsync(before);

        // What is new where the document is kept must not take the place of the copy the changes fit.
        _documents.Contents[address] = File.ReadAllBytes(Pdf("newer", pages: 4));
        var (after, window) = await StartAsync();
        await UiWait.UntilAsync(() => after.Current is { IsLoaded: true, IsLoading: false }, window);
        after.Current.Path.Should().EndWith("form.pdf");
        after.Current.HasUnsavedChanges.Should().BeTrue();
        after.ViewModel.TotalPages.Should().Be(2);

        var lease = after.Documents.Single(document => document.Path == path);
        lease.HasUnsavedChanges.Should().BeTrue("the list says so before it is loaded");
        after.SavePlaces();
        File.Exists(path).Should().BeTrue();
        await after.BringForwardAsync(lease);
        lease.ViewModel!.TotalPages.Should().Be(3);
        lease.HasUnsavedChanges.Should().BeTrue();
        after.ViewModel.RecoveryActions.HasUnsavedWorkToRecover.Should().BeFalse();
        first.Close();
        window.Close();
    }

    /// <summary>#2735: nothing says that the app is about to end.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACrash_KeepsTheListOfDocuments_AndASecondOneAtOnceLeavesTheStartScreen()
    {
        var (_, first) = await StartAsync();
        var session = _started[^1].Session;
        foreach (var name in new[] { "lease", "form", "closed" })
            await session.OpenAsync(Pdf(name, pages: 1));
        await session.CloseAsync(session.Current);
        await UiWait.UntilAsync(() => session.Documents.Count == 2 && session.Current.IsLoaded, first);

        var (after, second) = await StartAsync();
        after.Documents.Select(document => Path.GetFileName(document.Path)).Should().BeEquivalentTo("lease.pdf", "form.pdf");
        after.Current.IsLoaded.Should().BeTrue();

        var (again, window) = await StartAsync();
        await UiWait.UntilAsync(() => again.ViewModel.RecentFiles.IsStartScreenVisible, window);
        again.Documents.Should().OnlyContain(document => !document.IsLoaded, "the document may be what ended the app");
        again.Current.View!.StartDocumentsButton.Content.Should().Be("2 open documents");
        await SingleMainViewPagesAndFindTests.TapAsync(window, () => again.Current.View!.StartDocumentsButton);
        await TapAsync(window, "form.pdf, Page 1");
        await UiWait.UntilAsync(() => again.Current is { IsLoaded: true, IsLoading: false }, window);
        again.Current.Path.Should().EndWith("form.pdf");
        first.Close();
        second.Close();
        window.Close();
    }

    /// <summary>After a second quick end, nothing is opened by itself, and the start screen offers the work.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheStartScreen_ListsTheWork_AndRecoverBringsItBack()
    {
        var (before, first) = await StartAsync();
        await before.OpenAsync(Pdf("lease", pages: 2));
        Change(before.Current);
        before.SavePlaces();
        await EndAsync(before);
        _settings.Update(settings => settings.OpenDocument = null);

        var (after, window) = await StartAsync();
        await UiWait.UntilAsync(() => after.ViewModel.RecentFiles.IsStartScreenVisible, window);
        after.ViewModel.RecoveryActions.HasUnsavedWorkToRecover.Should().BeTrue();
        await TapAsync(window, "Recover unsaved work on lease.pdf");
        await UiWait.UntilAsync(() => after.Current is { IsLoaded: true, IsLoading: false }, window);
        after.ViewModel.TotalPages.Should().Be(3);
        after.Current.HasUnsavedChanges.Should().BeTrue();
        after.Documents.Should().ContainSingle();
        after.ViewModel.RecoveryActions.HasUnsavedWorkToRecover.Should().BeFalse();
        first.Close();
        window.Close();
    }

    /// <summary>The file on the phone does not hold these pages, so the work brings the document with it.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task UnsavedChangesToAPicture_ComeBack()
    {
        var picture = Path.Combine(_folder, "receipt.png");
        using (var bitmap = new SkiaSharp.SKBitmap(60, 80))
        using (var file = File.Create(picture))
            bitmap.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 100);
        var (before, first) = await StartAsync();
        await before.OpenAsync(picture);
        Change(before.Current);
        before.SavePlaces();
        await EndAsync(before);

        var (after, window) = await StartAsync();
        if (!after.Current.IsLoaded)
            await after.BringForwardAsync(after.Documents.Single(document => document.HasUnsavedChanges));
        await UiWait.UntilAsync(() => after.Current is { IsLoaded: true, IsLoading: false }, window);
        after.ViewModel.TotalPages.Should().Be(2);
        after.Current.HasUnsavedChanges.Should().BeTrue();
        first.Close();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WorkThatNoLongerFits_IsSpokenOf_AndTheSwitchReachesEveryDocument()
    {
        var (before, first) = await StartAsync();
        var lease = Pdf("lease", pages: 2);
        await before.OpenAsync(lease);
        Change(before.Current);
        await before.OpenAsync(Pdf("form", pages: 1));
        before.SavePlaces();
        await before.Documents[0].ViewModel!.RecoveryActions.Recovery!.Writing;
        File.Copy(before.Documents[0].ViewModel!.RecoveryActions.Recovery!.CopyPath!, Path.Combine(AppPaths.RecoveryDir, $"{Guid.NewGuid():N}-1.recovery"));
        Pdf("lease", pages: 5);

        var (after, window) = await StartAsync();
        await UiWait.UntilAsync(() => after.Current is { IsLoaded: true, IsLoading: false }, window);
        after.Current.Path.Should().EndWith("form.pdf");
        after.ViewModel.RecoveryActions.UnsavedWork.Should().ContainSingle().Which.CanRecover.Should().BeFalse();
        after.Current.View!.Toast.Title.Should().Be("Unsaved work on “lease.pdf” did not come back");

        after.ViewModel.RecoveryActions.KeepUnsavedWork = false;
        _settings.Update(settings => settings.KeepUnsavedWork = false);
        await after.BringForwardAsync(after.Documents.Single(document => document.Path == lease));
        await ShownAsync(after, window);
        after.ViewModel.RecoveryActions.KeepUnsavedWork.Should().BeFalse();
        first.Close();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task KeepUnsavedWork_SwitchedOff_DeletesTheCopies_AndHoldsForEveryDocument()
    {
        var (session, window) = await StartAsync();
        await session.OpenAsync(Pdf("lease", pages: 1));
        Change(session.Current);
        await session.OpenAsync(Pdf("form", pages: 1));
        Change(session.Current);
        await ShownAsync(session, window);
        session.SavePlaces();
        foreach (var document in session.Documents)
            await document.ViewModel!.RecoveryActions.Recovery!.Writing;
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().HaveCount(2);

        await SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.ButtonWith(session.Current.View!.BottomBar, "More"));
        await TapAsync(window, "Settings");
        await TapAsync(window, "Keep unsaved work");

        _settings.Load().KeepUnsavedWork.Should().BeFalse();
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().BeEmpty();
        await session.BringForwardAsync(session.Documents[0]);
        await ShownAsync(session, window);
        session.ViewModel.RecoveryActions.KeepUnsavedWork.Should().BeFalse();
        Change(session.Current);
        session.SavePlaces();
        await session.ViewModel.RecoveryActions.Recovery!.Writing;
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().BeEmpty();
        window.Close();
    }

    /// <summary>What the end of the process leaves: its recovery copies, under a name that no running app has.</summary>
    private static async Task EndAsync(SingleViewSession session)
    {
        foreach (var document in session.Documents)
        {
            var recovery = document.ViewModel!.RecoveryActions.Recovery!;
            await recovery.Writing;
            File.Copy(recovery.CopyPath!, Path.Combine(AppPaths.RecoveryDir, $"{Guid.NewGuid():N}-1.recovery"));
        }
    }

    /// <summary>The app starts, as in a new process.</summary>
    private async Task<(SingleViewSession Session, Window Window)> StartAsync()
    {
        var provider = new ServiceCollection()
            .AddLogging()
            .AddExciseApplicationServices()
            .UseSingleView(_documents)
            .AddSingleton<ISettingsStore>(_settings)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var session = new SingleViewSession(provider, NullLogger.Instance);
        _started.Add((session, provider));
        var window = new Window { Content = session.CreateView(), Width = 412, Height = 860 };
        window.Show();
        await UiWait.UntilAsync(() => session.IsRestored, window);
        session.EndTimer(); // every start here is one that the app did not get far from
        return (session, window);
    }

    private string Pdf(string name, int pages) =>
        TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_folder, name + ".pdf"), pages);

    private static void Change(SingleDocument document)
    {
        document.ViewModel!.PdfCoreDocument!.Pages.AddBlank(612, 792);
        document.ViewModel.FileState.PageEditsCount = 1;
    }

    private static async Task ShownAsync(SingleViewSession session, Window window) =>
        (await UiWait.UntilAsync(
            () => session.Current.View is { IsEffectivelyVisible: true } view
                && view.Viewer.ContinuousPart.ContinuousSlots?.Count > 0, window)).Should().BeTrue("the document is on the screen");

    private static Task OpenListAsync(Window window) =>
        SingleMainViewPagesAndFindTests.TapAsync(window, () => window.GetVisualDescendants().OfType<SingleMainView>().Single().DocumentsButton);

    private static Task TapAsync(Window window, string name) =>
        SingleMainViewPagesAndFindTests.TapAsync(window, () => SingleMainViewPagesAndFindTests.Named(window, name));
}
