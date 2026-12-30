using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Forms;
using Excise.TestSupport;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

[Collection("AvaloniaTests")]
public class FormWorkflowTests
{
    private static string WriteTempFormPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-form-workflow-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BuildFormPdf());
        return path;
    }

    private static byte[] BuildFormPdf()
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [5 0 R] >>",
            RawPdf.Stream(""),
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Alice) /Rect [72 700 300 720] /P 3 0 R >>",
        ]);
    }

    [FixedAvaloniaFact]
    public async Task SaveFileAsAsync_PreservesFilledInteractiveFormValue()
    {
        var inputPath = WriteTempFormPdf();
        var outputPath = Path.Combine(Path.GetTempPath(), $"excise-form-filled-{Guid.NewGuid():N}.pdf");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            await vm.LoadDocumentAsync(inputPath);

            var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField("Name")!;
            field.SetValue("Bob");
            vm.FormFields.OnFormFieldEdited(field, "Bob", oldValue: null);

            await vm.SaveFileAsAsync(outputPath);

            using var reopened = PdfDocument.Open(outputPath);
            var form = reopened.GetAcroForm();
            form.Should().NotBeNull("Save As should preserve an interactive form");
            form!.FindField("Name")!.Value.Should().Be("Bob");
            form.NeedsAppearances.Should().BeTrue();
            vm.FileState.HasUnsavedChanges.Should().BeFalse();
        }
        finally
        {
            try { File.Delete(inputPath); } catch { }
            try { File.Delete(outputPath); } catch { }
        }
    }

    [FixedAvaloniaFact]
    public async Task SaveFlattenedFormCopyAsAsync_BakesFormValueAndRemovesAcroForm()
    {
        var inputPath = WriteTempFormPdf();
        var outputPath = Path.Combine(Path.GetTempPath(), $"excise-form-flat-{Guid.NewGuid():N}.pdf");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            await vm.LoadDocumentAsync(inputPath);

            var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField("Name")!;
            field.SetValue("Carol");
            vm.FormFields.OnFormFieldEdited(field, "Carol", oldValue: null);

            await vm.FormFields.SaveFlattenedFormCopyAsAsync(outputPath);

            using var reopened = PdfDocument.Open(outputPath);
            reopened.GetAcroForm().Should().BeNull("flattened form copies should not retain interactive form fields");
            Encoding.Latin1.GetString(reopened.GetPage(1).GetContentStreamBytes())
                .Should().Contain("(Carol) Tj");
            reopened.GetPage(1).GetAnnotations().Should().BeEmpty();
            vm.FileState.HasUnsavedChanges.Should().BeTrue("the filled form stays open and is not saved yet (#2589)");
        }
        finally
        {
            try { File.Delete(inputPath); } catch { }
            try { File.Delete(outputPath); } catch { }
        }
    }
}
