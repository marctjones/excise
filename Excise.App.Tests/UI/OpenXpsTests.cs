using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Unit;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Formats.Tests.Xps;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>An XPS document opens like a PDF, is never written to, and Save makes a PDF. What the pages hold is tested in Excise.Formats.Tests.Xps.</summary>
[Collection("AvaloniaTests")]
public sealed class OpenXpsTests
{
    private const string Text =
        $"<Glyphs FontUri=\"{XpsFile.FontPart}\" FontRenderingEmSize=\"20\" OriginX=\"20\" OriginY=\"60\" UnicodeString=\"Lease agreement\" Fill=\"#000000\"/>";

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(XpsFile.Xps, "document.xps", 1)]
    [InlineData(XpsFile.Oxps, "document.oxps", 0)]
    public async Task AnXpsDocument_Opens_IsSearched_SaysItsSignatureWasNotChecked_AndSavesAsAPdf(string ns, string name, int signatures)
    {
        using var file = new XpsFile(ns).WithFont().Page(Text).Page(Text);
        if (signatures > 0)
            file.Signed(signatures);
        var original = File.ReadAllBytes(file.Save());
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();

        await vm.LoadDocumentAsync(file.FilePath);

        vm.TotalPages.Should().Be(2);
        vm.DocumentName.Should().Be(name);
        vm.SaveButtonText.Should().Be("Save as PDF");
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().Be(signatures > 0);
        if (signatures > 0)
        {
            vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signatures not checked");
            vm.SignatureNotice.SignatureNoticeMessage.Should().Be("The file you opened holds an electronic signature or seal. Excise can't check whether it is genuine.");
        }
        vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(file.PdfPath);
        await vm.SaveFileCommand.Execute();
        using (var saved = PdfDocument.Open(file.PdfPath))
            saved.GetPage(2).Text.Trim().Should().Be("Lease agreement");
        File.ReadAllBytes(file.FilePath).Should().Equal(original);
        window.Close();
    }

    [Fact]
    public void APictureInTiff_IsReadByTheAppsOwnReader()
    {
        using var file = new XpsFile().Part("/Resources/fax.tif", File.ReadAllBytes(TiffSamples.Fixture("g4.tif")))
            .Page("<Path Data=\"M 0,0 H 400 V 300 H 0 z\"><Path.Fill><ImageBrush ImageSource=\"/Resources/fax.tif\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,100,100\" Viewport=\"0,0,400,300\"/></Path.Fill></Path>");
        using var document = PageFiles.ToDocument(file.Save())!;
        document.Save(file.PdfPath);
        using var saved = PdfDocument.Open(file.PdfPath);
        (saved.GetPage(1).Text ?? "").Should().BeEmpty("there is no note that the picture can't be shown");
        saved.GetPage(1).Resources!.ContainsKey("XObject").Should().BeTrue();
    }

    [Fact]
    public void ADamagedFile_IsNamedAsWhatItIs()
    {
        using var file = new XpsFile();
        File.WriteAllText(file.FilePath, "not an XPS document");
        FluentActions.Invoking(() => OpenedImage.Create(file.FilePath)).Should().Throw<InvalidDataException>()
            .WithMessage("document.xps is damaged or isn't an XPS document Excise can read.");
        PageFiles.Opens(file.FilePath).Should().BeTrue();
        PageFiles.Extensions.Should().Contain([".xps", ".oxps"]);
    }
}
