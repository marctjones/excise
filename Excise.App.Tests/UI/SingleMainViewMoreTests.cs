using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.App.Composition;
using Excise.App.Models;
using Excise.App.Services.Host;
using Excise.App.Services.Printing;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The More panel on a phone, and what its rows open (#2695).</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewMoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-more-").FullName;
    private readonly OpenedCopiesTests.FakeDocuments _documents = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly FakePrinter _printer = new();
    private SingleViewSession _session = null!;
    private ServiceProvider _services = null!;
    private Window _window = null!;

    public void Dispose()
    {
        _window.Close();
        foreach (var document in _session.Documents)
            document.Release();
        _services.Dispose();
        Directory.Delete(_folder, recursive: true);
        if (Directory.Exists(_documents.ShareFolder))
            Directory.Delete(_documents.ShareFolder, recursive: true);
    }

    /// <summary>The two switches belong to the screen, so every open document and the next start has them.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheSwitches_CountForEveryDocument_AndAreKept()
    {
        await StartAsync(Text("lease"));
        var lease = _session.Current;
        await _session.OpenAsync(Text("form"));
        await ShownAsync();
        await UiWait.UntilAsync(() => View.Margins!.IsDone, _window);
        var cropped = Model.ZoomLevel;

        await OpenMoreAsync();
        await TapAsync("Crop Margins, on");
        Model.ZoomLevel.Should().BeLessThan(cropped, "the whole page is as wide as the screen now");
        await TapAsync("Dark Pages, off");
        SingleMainViewPagesAndFindTests.Named(_window, "Crop Margins, off").Should().NotBeNull("the panel stays open");
        SingleMainViewPagesAndFindTests.Named(_window, "Dark Pages, on").Should().NotBeNull();
        View.Viewer.InvertPages.Should().BeTrue();

        var kept = _settings.Load();
        kept.CropMargins.Should().BeFalse();
        kept.DarkPages.Should().BeTrue();
        await _session.BringForwardAsync(lease);
        await ShownAsync();
        Model.Navigation.CropsMargins.Should().BeFalse();
        Model.PageDisplay.IsDarkPages.Should().BeTrue();
        Model.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task GoToPage_SaysWhenThereIsNoSuchPage_AndGoesToOneThereIs()
    {
        await StartAsync(TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_folder, "long.pdf"), 9));
        await OpenMoreAsync();
        await TapAsync("Go to Page");
        GoToPagePanel? Panel() => View.Panels.GetVisualDescendants().OfType<GoToPagePanel>().SingleOrDefault();
        await UiWait.UntilAsync(() => Panel()?.Typed.IsFocused == true, _window);
        var panel = Panel()!;

        panel.Typed.Text = "99";
        await TapButtonAsync("Go");
        panel.Problem.IsVisible.Should().BeTrue();
        panel.Typed.Text = "7";
        await TapButtonAsync("Go");

        await UiWait.UntilAsync(() => Model.CurrentPageIndex == 6, _window);
        Model.CurrentPageIndex.Should().Be(6);
        View.Panels.IsVisible.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASetting_CountsAtOnce_ForEveryDocument_AndIsKept()
    {
        await StartAsync(Text("lease"));
        var lease = Model;
        await _session.OpenAsync(Text("form"));
        await ShownAsync();
        await OpenMoreAsync();
        await TapAsync("Settings");
        CheckBox? Calculations() => View.Panels.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault();
        await SingleMainViewPagesAndFindTests.TapAsync(_window, Calculations);

        Model.Session.RunFormCalc.Should().BeFalse();
        lease.Session.RunFormCalc.Should().BeFalse();
        _settings.Load().RunFormCalc.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Help_OpensEveryTopic_AndTheLicences()
    {
        await StartAsync(Text("lease"));
        await OpenMoreAsync();
        await TapAsync("Help");
        var guide = HelpSheet.Guide();
        guide.Topics.Should().HaveCountGreaterThan(4);
        foreach (var topic in guide.Topics)
        {
            await TapAsync(topic.Title);
            await UiWait.UntilAsync(() => Shows(topic.Title), _window);
            SingleMainViewTests.PressBack(_window).Should().BeTrue();
        }

        await TapAsync("About Excise");
        var package = new AboutWindowViewModel().Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).First();
        await TapAsync($"{package.Id} {package.Version}");
        await UiWait.UntilAsync(() => Shows($"License: {package.LicenseName}"), _window);
        Shows($"License: {package.LicenseName}").Should().BeTrue();
    }

    /// <summary>#2933</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task CommentsAndFormData_HaveAPanel_WhoseRowsStartTheCommands()
    {
        await StartAsync(Text("lease"));
        await OpenMoreAsync();
        await TapAsync("Comments and Form Data");

        await TapButtonAsync("Export Comments");

        await UiWait.UntilAsync(() => Shows("This PDF has no comments to export."), _window);
        Shows("This PDF has no comments to export.").Should().BeTrue();
    }

    // ── Share ───────────────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Share_GivesAnUnchangedDocumentAsItIs()
    {
        var path = Text("lease");
        await StartAsync(path);

        var shared = await ShareAsync();

        Path.GetFileName(shared).Should().Be("lease.pdf");
        shared.Should().StartWith(_documents.ShareFolder);
        File.ReadAllBytes(shared).Should().Equal(File.ReadAllBytes(path));
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Share_GivesTextStillBeingTyped_AndLeavesTheDocumentUnsaved(bool encrypted)
    {
        var path = Form(encrypted);
        await StartAsync(path);
        var original = File.ReadAllBytes(path);
        await TypeAsync("Jordan");
        var document = Model.PdfCoreDocument;

        var shared = await ShareAsync();

        using (var copy = PdfDocument.Open(shared))
        {
            copy.GetAcroForm()!.FindField("name")!.Value.Should().Be("Jordan");
            copy.IsEncrypted.Should().Be(encrypted);
        }
        File.ReadAllBytes(path).Should().Equal(original);
        Model.HasUnsavedDocumentChanges.Should().BeTrue();
        Model.PdfCoreDocument.Should().BeSameAs(document);
        Model.DocumentPath.Should().Be(path);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Share_AddsAnswersToASignedForm_AndAsksBeforeItBreaksTheSignature()
    {
        var path = Path.Combine(_folder, "signed.pdf");
        using (var certificate = SigningCertificateFactory.CreateSelfSigned("Share Test"))
        using (var form = PdfDocument.Open(Form(encrypted: false)))
            File.WriteAllBytes(path, new SignatureApplicationService(null).SignDocument(form, certificate));
        await StartAsync(path);
        await TypeAsync("Jordan");

        var signed = File.ReadAllBytes(path);
        File.ReadAllBytes(await ShareAsync()).Take(signed.Length).Should().Equal(signed, "the answer comes after what was signed");

        Model.FileState.PageEditsCount = 1;
        await OpenMoreAsync();
        await TapAsync("Share");
        await TapButtonAsync("Cancel");
        await UiWait.UntilAsync(() => !View.Panels.IsVisible, _window);
        _documents.Shared.Should().ContainSingle();
        Directory.GetDirectories(_documents.ShareFolder).Should().ContainSingle("what is not shared is not kept");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASharedCopy_GoesAfterADay()
    {
        await StartAsync(Text("lease"));
        var old = await ShareAsync();
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(old)!, DateTime.UtcNow.AddDays(-2));
        _documents.Shared.Clear();
        var recent = await ShareAsync();

        await _services.GetRequiredService<SharedCopies>().TidyAsync();

        File.Exists(old).Should().BeFalse();
        File.Exists(recent).Should().BeTrue();
    }

    // ── Print ───────────────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_GivesTheSystemTextStillBeingTyped_AndKeepsNoCopy()
    {
        await StartAsync(Form(encrypted: true));
        await TypeAsync("Jordan");

        await OpenMoreAsync();
        await TapAsync("Print");
        (await UiWait.UntilAsync(() => _printer.Request != null, _window)).Should().BeTrue();

        using (var copy = PdfDocument.Open(_printer.Request!.PdfPath))
        {
            copy.GetPage(1).Text.Should().Contain("Jordan");
            copy.GetAcroForm().Should().BeNull("Excise has drawn the pages, so the system has nothing to draw its own way");
            copy.IsEncrypted.Should().BeFalse("the system's print service has no password");
        }
        _printer.Done.SetResult(DocumentPrintResult.Printed);
        (await UiWait.UntilAsync(() => !File.Exists(_printer.Request.PdfPath), _window)).Should().BeTrue();
        Model.HasUnsavedDocumentChanges.Should().BeTrue();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingADocument_StopsItsPrinting(bool another)
    {
        await StartAsync(Form(encrypted: false));
        if (another)
        {
            var other = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_folder, "other.pdf"), 1);
            await _session.OpenAsync(other);
        }
        var printing = Model.Printing.PrintAsync();
        printing.IsCompleted.Should().BeFalse();

        _session.TryClose(_session.Current).Should().Be(another);

        await printing;
        _printer.Request.Should().BeNull("a print screen would come up over something else");
    }

    private sealed class FakePrinter : IDocumentPrinter
    {
        internal DocumentPrintRequest? Request { get; private set; }

        internal TaskCompletionSource<DocumentPrintResult> Done { get; } = new();

        public bool IsSupported => true;

        public string UnsupportedReason => "";

        public bool DrawsPages => false;

        public Task<DocumentPrintResult> PrintAsync(DocumentPrintRequest request)
        {
            Request = request;
            return Done.Task;
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private MainWindowViewModel Model => _session.ViewModel;

    private SingleMainView View => _session.Current.View!;

    private async Task StartAsync(string path)
    {
        _services = new ServiceCollection()
            .AddLogging()
            .AddExciseApplicationServices()
            .UseSingleView(_documents, _ => _printer)
            .AddSingleton<ISettingsStore>(_settings)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _session = new SingleViewSession(_services, NullLogger.Instance);
        _window = new Window { Content = _session.CreateView(), Width = 412, Height = 860 };
        _window.Show();
        await UiWait.UntilAsync(() => _session.IsRestored, _window);
        await _session.OpenAsync(path);
        await ShownAsync();
    }

    private async Task ShownAsync() =>
        (await UiWait.UntilAsync(
            () => View.IsEffectivelyVisible && View.Viewer.ContinuousPart.ContinuousSlots?.Count > 0, _window)).Should().BeTrue();

    private string Text(string name)
    {
        var path = Path.Combine(_folder, name + ".pdf");
        TestPdfGenerator.CreateTextOnlyPdf(path, "Tenant shall pay the rent");
        return path;
    }

    private string Form(bool encrypted)
    {
        var path = Path.Combine(_folder, "form.pdf");
        using var form = PdfDocument.CreateNew();
        form.Pages.AddBlank();
        form.AddTextField(1, new PdfRectangle(72, 500, 300, 520), "name");
        form.Save(path, encrypted ? new PdfEncryptionOptions { OwnerPassword = "owner" } : null);
        return path;
    }

    private async Task TypeAsync(string text)
    {
        TextBox? Input() => View.Viewer.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Tag is PdfField);
        await UiWait.UntilAsync(() => Input() != null, _window);
        Input()!.Focus();
        Input()!.Text = text;
    }

    private async Task OpenMoreAsync()
    {
        SingleMainViewPagesAndFindTests.ButtonWith(View.BottomBar, "More")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiWait.UntilAsync(() => SingleMainViewPagesAndFindTests.Named(_window, "Share") != null, _window);
    }

    private async Task<string> ShareAsync()
    {
        var before = _documents.Shared.Count;
        await OpenMoreAsync();
        await TapAsync("Share");
        (await UiWait.UntilAsync(() => _documents.Shared.Count > before, _window)).Should().BeTrue("the copy was handed over");
        return _documents.Shared[^1];
    }

    private bool Shows(string text) =>
        View.Panels.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    private Task TapAsync(string name) =>
        SingleMainViewPagesAndFindTests.TapAsync(_window, () => SingleMainViewPagesAndFindTests.Named(_window, name));

    private Task TapButtonAsync(string content) =>
        SingleMainViewPagesAndFindTests.TapAsync(_window, () => SingleMainViewPagesAndFindTests.ButtonWith(View.Panels, content));
}
