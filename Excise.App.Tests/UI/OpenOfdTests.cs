using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Formats.Tests.Ofd;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>An OFD document opens like a PDF, is never written to, and says that its signatures were not checked. What the pages hold is tested in Excise.Formats.Tests.Ofd.</summary>
[Collection("AvaloniaTests")]
public sealed class OpenOfdTests
{
    private const string Text = "<ofd:TextObject ID=\"20\" Boundary=\"10 20 80 10\" Font=\"1\" Size=\"5\"><ofd:TextCode X=\"0\" Y=\"5\">Lease agreement</ofd:TextCode></ofd:TextObject>";

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(0, null)]
    [InlineData(1, "The file you opened holds an electronic signature or seal. *can't check*")]
    [InlineData(2, "The file you opened holds 2 electronic signatures or seals. *can't check*")]
    public async Task AnOfdDocument_Opens_SaysItsSignaturesWereNotChecked_AndSavesAsAPdf(int signatures, string? notice)
    {
        var list = "";
        for (var i = 0; i < signatures; i++)
            list += $"<ofd:Signature ID=\"{i}\" BaseLoc=\"Signature.xml\"/>";
        using var file = new OfdFile { Body = "<ofd:Signatures>Doc_0/Signs/Signatures.xml</ofd:Signatures>" }.Page(Text).Page(Text)
            .Part("Doc_0/Signs/Signatures.xml", $"<ofd:Signatures>{list}</ofd:Signatures>")
            .Part("Doc_0/Signs/Signature.xml", "<ofd:Signature><ofd:SignedInfo/></ofd:Signature>");
        var original = File.ReadAllBytes(file.Save());
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();

        await vm.LoadDocumentAsync(file.FilePath);

        vm.TotalPages.Should().Be(2);
        vm.SaveButtonText.Should().Be("Save as PDF");
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().Be(notice != null);
        if (notice != null)
        {
            vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signatures not checked");
            vm.SignatureNotice.SignatureNoticeMessage.Should().Match(notice);
            vm.SignatureNotice.SignatureNoticeActionLabel.Should().BeNull();
        }

        vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(file.PdfPath);
        await vm.SaveFileCommand.Execute();
        using (var saved = PdfDocument.Open(file.PdfPath))
            saved.GetPage(2).Text.Trim().Should().Be("Lease agreement");
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse("the PDF has no signatures");
        File.ReadAllBytes(file.FilePath).Should().Equal(original);
        window.Close();
    }

    [Fact]
    public void ADamagedFile_IsNamedAsWhatItIs()
    {
        using var file = new OfdFile();
        File.WriteAllText(file.FilePath, "not an OFD document");
        FluentActions.Invoking(() => OpenedImage.Create(file.FilePath)).Should().Throw<InvalidDataException>()
            .WithMessage("document.ofd is damaged or isn't an OFD document Excise can read.");
        PageFiles.Extensions.Should().Contain(".ofd");
    }
}
