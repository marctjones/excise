using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The Android file picker (#2820): a file with no local path is copied in, Save As is the
/// only save that writes a copy back, and a folder picker is refused. These run without a
/// device. A real phone or tablet check stays on #2806.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class SingleViewFilePickerTests : IDisposable
{
    private const string Address = "content://files/document/a%2Fb";

    private readonly OpenedCopiesTests.FakeDocuments _documents = new();
    private readonly OpenedCopies _copies;
    private readonly FakeWindowHost _host = new();
    private readonly ToastService _toasts = new();
    private readonly List<string> _toastMessages = [];
    private readonly SingleViewFilePicker _picker;

    public SingleViewFilePickerTests()
    {
        _copies = new OpenedCopies(_documents, NullLogger<OpenedCopies>.Instance);
        _picker = new SingleViewFilePicker(_host, _copies, _toasts, NullLogger<SingleViewFilePicker>.Instance);
        _toasts.ToastRequested += (_, e) => _toastMessages.Add(e.Message);
    }

    public void Dispose()
    {
        var folder = Path.Combine(AppPaths.DataDir, "opened");
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Open_WithNoStorage_ReturnsNothing()
    {
        var chosen = await _picker.OpenFilesAsync(OpenRequest());
        chosen.Should().BeEmpty();
    }

    [Fact]
    public async Task Open_AFileWithALocalPath_ReturnsThatPath()
    {
        var local = Path.GetTempFileName();
        try
        {
            ArmOpen(StorageFile(localPath: local, address: "content://ignored"));
            var chosen = await _picker.OpenFilesAsync(OpenRequest());
            chosen.Should().Equal(local);
        }
        finally
        {
            File.Delete(local);
        }
    }

    [Fact]
    public async Task Open_AFileWithNoPath_CopiesItIn()
    {
        _documents.Contents[Address] = [0x25, 0x50, 0x44, 0x46];
        ArmOpen(StorageFile(localPath: null, address: Address));

        var chosen = await _picker.OpenFilesAsync(OpenRequest());

        chosen.Should().ContainSingle();
        File.Exists(chosen[0]).Should().BeTrue();
        File.ReadAllBytes(chosen[0]).Should().Equal(_documents.Contents[Address]);
        chosen[0].Should().NotBe(Address);
    }

    [Fact]
    public async Task Open_WhenTheCopyFails_SaysSoAndReturnsNothing()
    {
        ArmOpen(StorageFile(localPath: null, address: Address));

        var chosen = await _picker.OpenFilesAsync(OpenRequest());

        chosen.Should().BeEmpty();
        _toastMessages.Should().Contain("The file could not be read");
    }

    [Fact]
    public async Task Save_ThatIsNotSaveAs_IsNotAvailable()
    {
        var saved = await _picker.SaveFileAsync(new SaveFileRequest { Title = "Save" });

        saved.Should().BeNull();
        _toastMessages.Should().Contain("This is not available on this device yet");
    }

    [Fact]
    public async Task SaveAs_APlaceWithNoPath_MakesACopyForThatAddress()
    {
        ArmSave(StorageFile(localPath: null, address: Address));

        var saved = await _picker.SaveFileAsync(new SaveFileRequest { Title = "Save As", IsSaveAs = true });

        saved.Should().NotBeNull();
        File.Exists(saved).Should().BeFalse("the save itself writes the copy");
        Path.GetFileName(saved).Should().EndWith(".pdf");
    }

    /// <summary>#2933: exported data goes where the user wants it, in the form its name asks for, and is no document to open.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("data.fdf", "%FDF")]
    [InlineData("data.xfdf", "<xfdf")]
    public async Task ExportedFormData_ReachesThePlaceTheUserPicked(string name, string holds)
    {
        var address = "content://files/" + name;
        _documents.Contents[address] = [];
        ArmSave(StorageFile(localPath: null, address));
        var viewModel = await OpenFormAsync();

        await viewModel.FormsData.ExportFormDataCommand.Execute();

        System.Text.Encoding.Latin1.GetString(_documents.Contents[address]).Should().Contain(holds).And.Contain("Ada");
        _toastMessages.Should().BeEmpty();
        Directory.GetFiles(Path.Combine(AppPaths.DataDir, "opened"), "*", SearchOption.AllDirectories)
            .Should().OnlyContain(file => !file.Contains("fdf"), "no copy is kept");
        _documents.Forgotten.Should().Equal(address);
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExportThatFails_SaysSo_AndIsNotTriedAgainAtTheNextStart(bool cutShort)
    {
        const string address = "content://files/data.fdf";
        _documents.Contents[address] = [];
        _documents.FailAfterOpening = cutShort;
        _documents.FailToOpen = !cutShort;
        ArmSave(StorageFile(localPath: null, address));
        var viewModel = await OpenFormAsync();
        var errors = new List<string>();
        viewModel.ToastService.ToastRequested += (_, e) => errors.Add(e.Message);

        await viewModel.FormsData.ExportFormDataCommand.Execute();

        errors.Should().Equal("The file was not exported");
        OpenedCopies.FindUnfinished().Should().BeEmpty();
        _documents.Contents.ContainsKey(address).Should().Be(cutShort, "an empty file made for the export goes");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnExport_DoesNotReplaceTheOpenDocument()
    {
        var viewModel = await OpenFormAsync();
        var before = _documents.Contents[Address];
        _copies.InUse = () => [viewModel.DocumentPath];
        ArmSave(StorageFile(localPath: null, address: Address));

        await viewModel.FormsData.ExportFormDataCommand.Execute();

        _documents.Contents[Address].Should().BeSameAs(before);
        _toastMessages.Should().Equal("That is a document you have open");
    }

    private async Task<MainWindowViewModel> OpenFormAsync()
    {
        using var form = PdfDocument.CreateNew();
        form.Pages.AddBlank();
        form.AddTextField(1, new PdfRectangle(100, 600, 300, 620), "name");
        form.GetAcroForm()!.FindField("name")!.SetValue("Ada");
        _documents.Contents[Address] = form.SaveToBytes();
        var viewModel = MainWindowViewModelTestFactory.Create(filePicker: _picker);
        viewModel.WriteBack.Copies = _copies;
        await viewModel.LoadDocumentAsync(await _copies.CopyInAsync(Address));
        return viewModel;
    }

    [Fact]
    public async Task PickFolder_IsNotAvailable()
    {
        var folder = await _picker.PickFolderAsync("Folder");

        folder.Should().BeNull();
        _toastMessages.Should().Contain("This is not available on this device yet");
    }

    private void ArmOpen(IStorageFile file)
    {
        var provider = new Mock<IStorageProvider>();
        provider.Setup(p => p.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .ReturnsAsync(new[] { file });
        _host.StorageProviderOverride = provider.Object;
    }

    private void ArmSave(IStorageFile file)
    {
        var provider = new Mock<IStorageProvider>();
        provider.Setup(p => p.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .ReturnsAsync(file);
        _host.StorageProviderOverride = provider.Object;
    }

    private static IStorageFile StorageFile(string? localPath, string address)
    {
        var file = new Mock<IStorageFile>();
        // TryGetLocalPath is an extension: a file URI is the local path, a content URI is not.
        file.Setup(f => f.Path).Returns(localPath != null ? new Uri(localPath) : new Uri(address));
        return file.Object;
    }

    private static OpenFilesRequest OpenRequest() => new() { Title = "Open" };
}
