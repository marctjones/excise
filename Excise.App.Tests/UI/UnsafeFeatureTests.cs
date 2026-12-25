using System.Net;
using System.Net.Sockets;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.TestSupport;

namespace Excise.App.Tests.UI;

/// <summary>
/// The app opens, turns, prints and closes <see cref="UnsafeFeatureFixtures"/> without doing what they
/// ask, and a click on each does no more than the suite says. Dialogs and the printer are stand-ins,
/// and every question is answered No, so nothing reaches a browser.
/// </summary>
[Collection("AvaloniaTests")]
public class UnsafeFeatureTests : IDisposable
{
    private const double RenderDpi = 120.0;

    private readonly ShownWindowTracker _windows = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-unsafe-").FullName;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly RecordingDialogs _dialogs = new();
    private readonly RecordingDocumentPrinter _printer = new();

    public UnsafeFeatureTests() => _listener.Start();

    public void Dispose()
    {
        _windows.Dispose();
        _listener.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string Web => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    [FixedAvaloniaFact(Timeout = 180000)]
    public async Task NothingRunsByItself()
    {
        var (vm, window) = await ShowAsync();

        foreach (var (name, bytes) in UnsafeFeatureFixtures.All(Web))
        {
            using var scope = new AssertionScope(name);
            await OpenAsync(vm, name, bytes);
            vm.CurrentPageIndex.Should().Be(0, "no action moved the view");
            await PumpAsync(window);
            if (vm.TotalPages > 1)
            {
                vm.CurrentPageIndex = 1;
                await PumpAsync(window);
            }
            _printer.Requests.Should().BeEmpty("only the user prints");

            await vm.PrintCommand.Execute();
            _printer.Requests.Should().ContainSingle("the user printed once");
            var copy = _printer.CopyBytes[^1];
            foreach (var asksFor in new[]
                     { Web, "JavaScript", "/Launch", "/SubmitForm", "/ImportData", "/GoToR", "/GoToE", "/EmbeddedFile", UnsafeFeatureFixtures.MissingFile, UnsafeFeatureFixtures.MissingProgram })
                SavedPdfLeakScanner.FindTerm(copy, asksFor).Should().BeEmpty("the print system gets only the page");
            _printer.Requests.Clear();
            (FieldValue(vm) ?? UnsafeFeatureFixtures.FieldValue).Should().Be(UnsafeFeatureFixtures.FieldValue);

            await vm.CloseDocumentCommand.Execute();
            await PumpAsync(window);
            _dialogs.Shown.Should().BeEmpty();
            _dialogs.Shown.Clear();
            _listener.Pending().Should().BeFalse("nothing contacts an address");
        }
    }

    [FixedAvaloniaFact(Timeout = 180000)]
    public async Task AClick_IsRefusedAskedAboutOrIgnored()
    {
        var (vm, window) = await ShowAsync();
        vm.ViewMode = PdfViewMode.SinglePage;
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

        foreach (var action in UnsafeFeatureFixtures.Actions)
        {
            using var scope = new AssertionScope(action.Name);
            await OpenAsync(vm, action.Name, UnsafeFeatureFixtures.Clicks(action, Web));
            var scroll = viewer.SinglePagePart.PdfScrollViewer!;
            (await UiWait.UntilAsync(() => scroll.IsVisible && scroll.Bounds != default)).Should().BeTrue();
            await PumpAsync(window);

            var page = vm.PdfCoreDocument!.GetPage(1);
            var links = page.GetLinks();
            foreach (var link in links.Where(l => l.Kind != PdfLinkKind.InternalDestination))
                viewer.ActivateLink(link); // what a click calls
            await PumpAsync(window);

            var expected = action.Click switch
            {
                ClickResult.Refused => new[] { "Link Blocked" },
                ClickResult.AsksFirst => ["Open Link?"],
                _ => [],
            };
            _dialogs.Shown.Should().Equal(expected);
            _dialogs.Shown.Clear();

            ClickButton(window, viewer, page);
            await PumpAsync(window);
            viewer.ActivateLink(links[^1]);
            await PumpAsync(window);

            _dialogs.Shown.Should().BeEmpty("a push button does nothing, and what is chained after a jump is ignored");
            _dialogs.Shown.Clear();
            vm.CurrentPageIndex.Should().Be(1, "the jump itself works");
            _printer.Requests.Should().BeEmpty();
            FieldValue(vm).Should().Be(UnsafeFeatureFixtures.FieldValue);
            _listener.Pending().Should().BeFalse("nothing contacts an address");

            await vm.CloseDocumentCommand.Execute();
            _dialogs.Shown.Should().BeEmpty("no click changed the document");
            _dialogs.Shown.Clear();
        }
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ANetworkShare_IsNamedOnlyWhenALinkIsBlocked()
    {
        var (vm, window) = await ShowAsync();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

        for (var i = 0; i < UnsafeFeatureFixtures.ShareAddresses.Length; i++)
        {
            using var scope = new AssertionScope(UnsafeFeatureFixtures.ShareAddresses[i]);
            await OpenAsync(vm, $"share-{i}", UnsafeFeatureFixtures.NamesAShare(UnsafeFeatureFixtures.ShareAddresses[i]));
            await PumpAsync(window);
            var links = vm.PdfCoreDocument!.GetPage(1).GetLinks();
            vm.CurrentPageIndex = 1;
            await PumpAsync(window);
            _dialogs.Shown.Should().BeEmpty("opening and turning the page asks for nothing");

            foreach (var link in links)
                viewer.ActivateLink(link);
            await PumpAsync(window);
            _dialogs.Shown.Should().Equal(Enumerable.Repeat("Link Blocked", 5));

            _dialogs.Shown.Clear();
            await vm.CloseDocumentCommand.Execute();
        }
    }

    /// <summary>#2706: an encrypted file changed to send its own text away once the password is entered.</summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task AnAlteredEncryptedFile_SendsNothing_AndItsLinksAskFirst()
    {
        var (vm, window) = await ShowAsync();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

        foreach (var (name, bytes) in AlteredEncryptedFixtures.All(Web))
        {
            using var scope = new AssertionScope(name);
            await OpenAsync(vm, name, bytes);
            await PumpAsync(window);
            _dialogs.Shown.Should().BeEmpty("opening asks for the password only");

            foreach (var link in LinksOf(vm.PdfCoreDocument!))
                viewer.ActivateLink(link);
            await PumpAsync(window);
            _dialogs.Shown.Should().OnlyContain(title => title == "Link Blocked" || title == "Open Link?");

            _dialogs.Shown.Clear();
            await vm.CloseDocumentCommand.Execute();
            await PumpAsync(window);
            _listener.Pending().Should().BeFalse("nothing contacts an address");
        }
    }

    /// <summary>None when the link itself cannot be read.</summary>
    private static IReadOnlyList<PdfLink> LinksOf(PdfDocument document)
    {
        try
        {
            return document.GetPage(1).GetLinks();
        }
        catch (PdfParseException)
        {
            return [];
        }
    }

    private async Task<(MainWindowViewModel Vm, MainWindow Window)> ShowAsync()
    {
        var vm = MainWindowViewModelTestFactory.Create(
            dialogService: _dialogs, printer: _printer, settingsStore: new InMemorySettingsStore());
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await UiWait.WindowReadyAsync(window);
        return (vm, window);
    }

    private async Task OpenAsync(MainWindowViewModel vm, string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, $"{name}.pdf");
        await File.WriteAllBytesAsync(path, bytes);
        await vm.LoadDocumentAsync(path);
        vm.PdfCoreDocument.Should().NotBeNull();
    }

    private static void ClickButton(Window window, PdfViewerControl viewer, PdfPage page)
    {
        const double x = (UnsafeFeatureFixtures.ButtonLeft + UnsafeFeatureFixtures.ButtonRight) / 2.0;
        const double y = (UnsafeFeatureFixtures.ButtonBottom + UnsafeFeatureFixtures.ButtonTop) / 2.0;
        var dips = PdfCoordinateMapper.ToViewerDips(
            page, PdfPageRect.FromContentPoints(1, new PdfRectangle(x, y, x, y)), RenderDpi);
        var point = viewer.SinglePagePart.OverlayCanvas!.TranslatePoint(new Point(dips.X, dips.Y), window);
        point.Should().NotBeNull();
        point!.Value.Y.Should().BeInRange(0, window.Height, "the click must land in the window");
        window.MouseDown(point.Value, MouseButton.Left);
        window.MouseUp(point.Value, MouseButton.Left);
    }

    private static string? FieldValue(MainWindowViewModel vm) =>
        vm.PdfCoreDocument?.GetAcroForm()?.FindField(UnsafeFeatureFixtures.FieldName)?.Value;

    /// <summary>Let queued work and rendering run.</summary>
    private static async Task PumpAsync(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(50);
            window.UpdateLayout();
        }
    }

    /// <summary>Records each dialog's title and answers No.</summary>
    private sealed class RecordingDialogs : IUserDialogService
    {
        public List<string> Shown { get; } = [];

        public Task<string?> PromptPasswordAsync(string title, string message) =>
            Task.FromResult<string?>(AlteredEncryptedFixtures.Password);

        public Task ShowMessageAsync(string title, string message)
        {
            Shown.Add(title);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Shown.Add(title);
            return Task.FromResult(false);
        }

        public Task<UnsavedChangesDecision> ShowUnsavedChangesAsync(string title, string message, string saveActionText)
        {
            Shown.Add(title);
            return Task.FromResult(UnsavedChangesDecision.Discard);
        }
    }
}
