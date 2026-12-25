using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Excise.App.Composition;
using Excise.App.Services.Host;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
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

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        // The storage is shared by the whole test run.
        var copies = Path.Combine(Excise.App.Services.AppPaths.DataDir, "opened");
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
        await lease.ViewModel.GoToPageCommand.Execute(3);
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
        await UiWait.UntilAsync(() => session.ViewModel.IsStartScreenVisible, window);
        session.ViewModel.IsStartScreenVisible.Should().BeTrue("the last one leaves the start screen");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AfterTheSystemEndsTheApp_AllDocumentsAreListed_AndLoadWhereTheyWere()
    {
        var (before, first) = await StartAsync();
        await before.OpenAsync(Pdf("lease", pages: 5));
        await before.ViewModel.GoToPageCommand.Execute(2);
        await before.OpenAsync(Pdf("form", pages: 4));
        await before.ViewModel.GoToPageCommand.Execute(1);
        await ShownAsync(before, first);
        before.SavePlaces();
        first.Close();

        var (after, window) = await StartAsync();
        await UiWait.UntilAsync(() => after.Current.IsLoaded, window);

        after.Current.Path.Should().EndWith("form.pdf");
        after.ViewModel.CurrentPageIndex.Should().Be(1);
        after.Documents.Should().HaveCount(2);
        after.Current.View!.DocumentCount.Text.Should().Be("2");
        var lease = after.Documents.Single(document => document != after.Current);
        lease.ViewModel.Should().BeNull("a document costs nothing until it is looked at");

        await OpenListAsync(window);
        await TapAsync(window, "lease.pdf, Page 3");
        await UiWait.UntilAsync(() => lease.IsLoaded, window);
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
        await UiWait.UntilAsync(() => session.Current.IsLoaded, window);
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
        var window = new Window { Content = session.CreateView(), Width = 412, Height = 860 };
        window.Show();
        await UiWait.UntilAsync(() => session.IsRestored, window);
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
