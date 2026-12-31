using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Controls;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Xfa;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1547 — opening an XFA form shows a banner that says what excise
/// can and cannot do with it. A dynamic XFA form otherwise shows only its
/// placeholder page with no explanation.
/// </summary>
[Collection("AvaloniaTests")]
public class XfaFormNoticeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"excise-xfa-{Guid.NewGuid():N}");

    public XfaFormNoticeTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private enum Shape { Plain, Static, Dynamic }

    private string Pdf(Shape shape)
    {
        var basePath = Path.Combine(_tempDir, $"base-{shape}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(basePath, "Please wait...");
        if (shape == Shape.Plain)
            return basePath;

        var path = Path.Combine(_tempDir, $"{shape}.pdf");
        using (var doc = PdfDocument.Open(basePath))
        {
            if (shape == Shape.Static)
                doc.AddTextField(1, new PdfRectangle(72, 700, 300, 720), "name");
            else
                doc.Catalog["NeedsRendering"] = PdfBoolean.True;

            if (doc.Resolve(doc.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is not PdfDictionary acroForm)
            {
                acroForm = new PdfDictionary { ["Fields"] = new PdfArray() };
                doc.Catalog["AcroForm"] = doc.AddIndirectObject(acroForm);
            }
            acroForm["XFA"] = doc.AddIndirectObject(new PdfStream(Encoding.UTF8.GetBytes(
                "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template/></xdp:xdp>")));
            doc.Save(path);
        }
        return path;
    }

    [FixedAvaloniaFact]
    public async Task DynamicXfa_ShowsWarningBannerInTheWindow()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(Pdf(Shape.Dynamic));
            Dispatcher.UIThread.RunJobs();

            vm.XfaNotice.XfaFormKind.Should().Be(PdfXfaFormKind.Dynamic);
            vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue();

            var banner = window.GetVisualDescendants().OfType<Excise.App.Controls.NoticeBar>()
                .Single(b => b.Name == "XfaFormInfoBar");
            banner.IsOpen.Should().BeTrue("the banner must be visible, not just the view-model flag");
            banner.Severity.Should().Be(Excise.App.Models.NoticeSeverity.Warning);
            banner.Title.Should().Be(XfaNoticeViewModel.DynamicXfaNoticeTitle);
            banner.Message.Should().Contain("Adobe Acrobat Reader").And.Contain("Firefox");

            // Closable: the user's close writes back to the view model.
            banner.IsOpen = false;
            vm.XfaNotice.IsXfaNoticeOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task LaidOutDynamicXfa_ShowsTheForm_AndAnInformationalNotice()
    {
        var path = Path.Combine(_tempDir, "laid-out.pdf");
        File.WriteAllBytes(path, Excise.TestSupport.XfaTestForms.BuildPdf(
            Excise.TestSupport.XfaTestForms.PositionedTemplate()));
        var vm = MainWindowViewModelTestFactory.Create();

        await vm.LoadDocumentAsync(path);

        vm.XfaNotice.XfaFormKind.Should().Be(PdfXfaFormKind.Dynamic);
        vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue();
        vm.PdfCoreDocument!.HasXfaLayoutPages().Should().BeTrue(
            "the view model shows the laid-out pages, not the placeholder");
        vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue();
        vm.XfaNotice.XfaNoticeSeverity.Should().Be(NoticeSeverity.Informational);
        vm.XfaNotice.XfaNoticeTitle.Should().Be(XfaNoticeViewModel.LaidOutXfaNoticeTitle);
        vm.XfaNotice.XfaNoticeMessage.Should().Be(XfaNoticeViewModel.LaidOutXfaNoticeMessage);
        vm.XfaNotice.XfaNoticeMessage.Should().Contain("can't run every script");
        vm.HasUnsavedDocumentChanges.Should().BeFalse("laying out the form is not an edit");
    }

    [FixedAvaloniaFact]
    public async Task StaticXfa_ShowsInformationalNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(Pdf(Shape.Static));

        vm.XfaNotice.XfaFormKind.Should().Be(PdfXfaFormKind.Static);
        vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue();
        vm.XfaNotice.XfaNoticeSeverity.Should().Be(NoticeSeverity.Informational);
        vm.XfaNotice.XfaNoticeTitle.Should().Be(XfaNoticeViewModel.StaticXfaNoticeTitle);
        // #2044: a fill keeps the XFA datasets in step, so the notice must not warn of a differing XFA copy.
        vm.XfaNotice.XfaNoticeMessage.Should().Be(XfaNoticeViewModel.StaticXfaNoticeMessage)
            .And.NotContain("may show");
    }

    [FixedAvaloniaFact]
    public async Task ClippedDynamicXfa_ShowsIncompleteContentWarning_AndClearsOnPlainPdf()
    {
        // #1824: a successful layout can still clip an indivisible oversized box.
        var path = Path.Combine(_tempDir, "clipped.pdf");
        File.WriteAllBytes(path, Excise.TestSupport.XfaTestForms.BuildPdf(
            Excise.TestSupport.XfaTestForms.Template(
                "<subform name=\"Oversized\" layout=\"position\" w=\"8in\" h=\"20in\">"
                + "<draw name=\"LowerContent\" y=\"18in\" w=\"2in\" h=\"0.3in\">"
                + "<value><text>Content below the page</text></value></draw></subform>")));
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            Dispatcher.UIThread.RunJobs();

            vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue("layout success must not hide an omission warning");
            var banner = window.GetVisualDescendants().OfType<Excise.App.Controls.NoticeBar>()
                .Single(b => b.Name == "XfaFormInfoBar");
            banner.IsOpen.Should().BeTrue();
            banner.Severity.Should().Be(Excise.App.Models.NoticeSeverity.Warning);
            banner.Title.Should().Contain("incomplete");
            banner.Message.Should().Contain("missing").And.Contain("clipped")
                .And.Contain("Adobe Acrobat Reader");
            vm.HasUnsavedDocumentChanges.Should().BeFalse("a diagnostic is not an edit");

            await vm.LoadDocumentAsync(Pdf(Shape.Plain));
            Dispatcher.UIThread.RunJobs();
            banner.IsOpen.Should().BeFalse("a previous form's warning must not describe a plain PDF");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaTheory]
    [InlineData("ohio-expense-report.pdf")]
    [InlineData("imm5257e.pdf")]
    [InlineData("imm1295e.pdf")]
    [InlineData("hsbc-cloture-compte.pdf")]
    public async Task RealDynamicXfa_DoesNotPresentExperimentalLayoutAsComplete(string fixture)
    {
        var path = Excise.TestSupport.TestRepoLayout.FindFile("test-pdfs", "xfa-real", fixture);
        Assert.SkipUnless(path != null, "Run scripts/download-xfa-real-corpus.sh for the pinned real XFA corpus");
        var documents = new PdfDocumentService(Microsoft.Extensions.Logging.Abstractions.NullLogger<PdfDocumentService>.Instance);
        var vm = MainWindowViewModelTestFactory.Create(documentService: documents);
        try
        {
            await vm.LoadDocumentAsync(path!);
            vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue("these real forms must still open, not fall back to placeholders");
            vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue();
            vm.XfaNotice.XfaNoticeMessage.Should().Contain("missing").And.Contain("moved between pages")
                .And.Contain("Adobe Acrobat Reader").And.Contain("You can fill its fields here")
                .And.Contain("excise can't run every script", "#2030: the user is told what filling here cannot update");
            if (fixture == "ohio-expense-report.pdf")
            {
                // #1824 draws the logo. The banner can still warn: ElectCollect asks for getDeltas()
                // and ViewerVariation for xfa.host.variation, which excise does not give scripts.
                documents.XfaLayout!.Omissions.Should().BeEmpty(
                    "its logo, the one thing excise left out, is drawn since #1824");
            }
        }
        finally
        {
            await vm.CloseDocumentCommand.Execute();
        }
    }

    [FixedAvaloniaFact]
    public async Task PlainPdf_ShowsNoNotice_AndOpeningOneClearsAPreviousNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(Pdf(Shape.Dynamic));
        vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue("precondition");

        await vm.LoadDocumentAsync(Pdf(Shape.Plain));

        vm.XfaNotice.XfaFormKind.Should().Be(PdfXfaFormKind.None);
        vm.XfaNotice.IsXfaNoticeOpen.Should().BeFalse("the notice describes the previous document");
    }

    [FixedAvaloniaFact]
    public async Task CloseDocument_ClearsTheNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(Pdf(Shape.Dynamic));
        vm.XfaNotice.IsXfaNoticeOpen.Should().BeTrue("precondition");

        await vm.CloseDocumentCommand.Execute();

        vm.XfaNotice.IsXfaNoticeOpen.Should().BeFalse();
        vm.XfaNotice.XfaFormKind.Should().Be(PdfXfaFormKind.None);
    }

    private const string TwoFields =
        "<field name=\"A\" access=\"{1}\" x=\"1in\" y=\"1in\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui><caption reserve=\"1in\"><value><text>Family name:</text></value></caption>{0}</field>"
        + "<field name=\"B\" x=\"1in\" y=\"2in\" w=\"3in\" h=\"0.3in\" access=\"{1}\"><ui><textEdit/></ui></field>"
        + "<field name=\"C\" x=\"1in\" y=\"3in\" w=\"3in\" h=\"0.3in\" access=\"{1}\"><ui><textEdit/></ui></field>";

    /// <summary>
    /// #2640: a form that scripts build up as it opens, or that keeps its fields locked, cannot be finished here, and
    /// "You can fill its fields here" said otherwise. A script that waits for a button or an answer does not count.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData("validate", "open", true, "add sections")]
    [InlineData("initialize", "open", true, "add sections")]
    [InlineData("change", "open", false, "You can fill its fields here")]
    [InlineData("click", "open", false, "You can fill its fields here")]
    [InlineData(null, "readOnly", true, "None of the form's fields can be filled here")]
    public async Task AFormThatCannotBeFinishedHere_SaysSo(string? scriptOn, string access, bool warns, string says)
    {
        const string Script = "<script contentType=\"application/x-javascript\">_Row.addInstance(1);</script>";
        var script = scriptOn switch
        {
            null => "",
            "validate" => $"<validate>{Script}</validate>",
            _ => $"<event activity=\"{scriptOn}\">{Script}</event>",
        };
        var path = Path.Combine(_tempDir, "unfinished.pdf");
        File.WriteAllBytes(path, Excise.TestSupport.XfaTestForms.BuildPdf(
            Excise.TestSupport.XfaTestForms.Template(string.Format(System.Globalization.CultureInfo.InvariantCulture, TwoFields, script, access), layout: "position")));
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(path);

        vm.XfaNotice.XfaNoticeMessage.Should().Contain(says).And.Contain("Adobe Acrobat Reader");
        (vm.XfaNotice.XfaNoticeTitle == XfaNoticeViewModel.CannotCompleteXfaNoticeTitle).Should().Be(warns);
        vm.XfaNotice.XfaNoticeSeverity.Should().Be(warns ? NoticeSeverity.Warning : NoticeSeverity.Informational);
        if (warns)
            vm.XfaNotice.XfaNoticeMessage.Should().NotContain("You can fill its fields here");
    }

    /// <summary>#2641: a refused value names the field by its caption, not by its path in the form.</summary>
    [FixedAvaloniaFact]
    public async Task ARefusedValue_NamesTheFieldByItsCaption()
    {
        var path = Path.Combine(_tempDir, "refused.pdf");
        File.WriteAllBytes(path, Excise.TestSupport.XfaTestForms.BuildPdf(
            Excise.TestSupport.XfaTestForms.Template(string.Format(System.Globalization.CultureInfo.InvariantCulture, TwoFields, "", "open"), layout: "position")));
        var toasts = new Excise.App.Services.ToastService();
        var seen = new System.Collections.Generic.List<string>();
        toasts.ToastRequested += (_, e) => seen.Add(e.Message + " | " + e.Details);
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts);
        await vm.LoadDocumentAsync(path);

        vm.FormFields.OnFormFieldEditRejected("form1[0].A[0]", "Field 'form1[0].A[0]': a number was expected.");
        vm.FormFields.OnFormFieldEditRejected("form1[0].B[0]", "Field 'form1[0].B[0]' of the XFA form was not filled: its dataRef '$..x' contains '..'");

        seen.Should().HaveCount(2);
        seen[0].Should().Contain("Value for 'Family name' was NOT saved").And.Contain("a number was expected");
        seen[1].Should().Contain("Value for 'B' was NOT saved").And.NotContain("dataRef");
        string.Concat(seen).Should().NotContain("form1[0]");
    }
}
