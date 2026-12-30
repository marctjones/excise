using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Unit;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.ReferenceTools;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Opening an image as a document (#2380): it shows, the image is never written to, and Save makes a PDF.
/// </summary>
[Collection("AvaloniaTests")]
public class OpenImageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-openimage-{Guid.NewGuid():N}");
    private readonly string _scan;
    private readonly byte[] _scanBytes;

    public OpenImageTests()
    {
        Directory.CreateDirectory(_dir);
        _scan = Path.Combine(_dir, "scan.tif");
        File.Copy(TiffSamples.Fixture("three-pages.tif"), _scan);
        _scanBytes = File.ReadAllBytes(_scan);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private async Task<(MainWindowViewModel Vm, MainWindow Window, string Copy)> OpenAsync()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        await vm.LoadDocumentAsync(_scan);
        return (vm, window, vm.CurrentFilePath);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnImage_OpensUnderItsOwnName_OnePagePerTiffPage()
    {
        var (vm, window, copy) = await OpenAsync();

        vm.TotalPages.Should().Be(3);
        vm.DocumentName.Should().Be("scan.tif");
        vm.HasUnsavedDocumentChanges.Should().BeFalse("opening is not an edit, so closing asks nothing");
        vm.SaveButtonText.Should().Be("Save as PDF");
        copy.Should().NotBe(_scan);

        await vm.CloseDocumentCommand.Execute();
        File.Exists(copy).Should().BeFalse("the working copy goes when the document closes");
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_AsksForAPdf_AndLeavesTheImageAlone(bool edited)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var (vm, window, copy) = await OpenAsync();
        if (edited)
            await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Seen");
        var output = Path.Combine(_dir, "scan.pdf");
        var asked = 0;
        vm.PickSavePdfPathOverride = () => { asked++; return Task.FromResult<string?>(output); };

        await vm.SaveFileCommand.Execute();

        asked.Should().Be(1);
        QpdfReferenceTool.Check(output)!.Value.Success.Should().BeTrue();
        QpdfReferenceTool.PageCount(output).Should().Be(3);
        File.ReadAllBytes(_scan).Should().Equal(_scanBytes);
        vm.DocumentName.Should().Be("scan.pdf", "it is a PDF of its own now");
        vm.SaveButtonText.Should().Be("Save");
        File.Exists(copy).Should().BeFalse();

        // From here it is an ordinary PDF: an edit saves in place without asking.
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Again");
        await vm.SaveFileCommand.Execute();
        asked.Should().Be(1);
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OpeningAnotherDocument_DropsTheWorkingCopy()
    {
        var (vm, window, copy) = await OpenAsync();
        var pdf = Path.Combine(_dir, "other.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(pdf, "Other");

        await vm.LoadDocumentAsync(pdf);

        vm.DocumentName.Should().Be("other.pdf");
        vm.SaveButtonText.Should().Be("Save");
        File.Exists(copy).Should().BeFalse();
        window.Close();
    }

    [Fact]
    public void ADamagedImage_LeavesNoWorkingCopyBehind()
    {
        var path = Path.Combine(_dir, "notes.png");
        File.WriteAllText(path, "not an image");
        var before = Directory.GetDirectories(Path.GetTempPath(), "excise-image-*");
        FluentActions.Invoking(() => OpenedImage.Create(path)).Should().Throw<InvalidDataException>();
        Directory.GetDirectories(Path.GetTempPath(), "excise-image-*").Should().BeEquivalentTo(before);
    }
}
