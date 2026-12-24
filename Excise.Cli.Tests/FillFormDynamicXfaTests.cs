using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Cli;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// #2029 through <c>excise fill-form</c>: a dynamic XFA form is laid out, filled by AcroForm name or by
/// SOM path, laid out again and saved; a field the form makes read-only is refused with its reason and
/// nothing is written. The independent-oracle checks (pdf.js, qpdf, mutool) are in
/// Excise.Rendering.Tests, XfaDynamicFillOracleTests.
/// </summary>
public class FillFormDynamicXfaTests : IDisposable
{
    private const string Old = "Quillfeather";
    private readonly List<string> _temp = new();

    public void Dispose()
    {
        foreach (var f in _temp)
            if (File.Exists(f)) try { File.Delete(f); } catch (IOException) { }
    }

    private string TempPath(string tag)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-cli-2029-{tag}-{Guid.NewGuid():N}.pdf");
        _temp.Add(path);
        return path;
    }

    /// <summary>One page, never laid out: FullName (holding the old value), Shadow (a hidden dataRef copy) and Locked (readOnly).</summary>
    private static byte[] DynamicForm()
    {
        const string xdp =
            "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">"
            + "<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"><subform name=\"form1\" layout=\"position\">"
            + "<pageSet><pageArea name=\"Page1\" id=\"Page1\"><contentArea x=\"0.25in\" y=\"0.25in\" w=\"8in\" h=\"10.5in\"/>"
            + "<medium stock=\"letter\" short=\"8.5in\" long=\"11in\"/></pageArea></pageSet>"
            + "<field name=\"FullName\" x=\"1in\" y=\"1in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui></field>"
            + "<field name=\"Shadow\" presence=\"hidden\" x=\"1in\" y=\"3in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui>"
            + "<bind match=\"dataRef\" ref=\"$record.FullName\"/></field>"
            + "<field name=\"Locked\" access=\"readOnly\" x=\"1in\" y=\"5in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui></field>"
            + "</subform></template>"
            + "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><FullName>Jane " + Old
            + "</FullName><Locked>fixed</Locked></form1></xfa:data></xfa:datasets>"
            + "</xdp:xdp>";
        const string placeholder = "BT /F1 12 Tf 72 700 Td (Please wait for the form to load) Tj ET";
        static string Stream(string data) => $"<< /Length {Encoding.UTF8.GetByteCount(data)} >>\nstream\n{data}\nendstream";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R /NeedsRendering true >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 6 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Fields [] /XFA 7 0 R >>",
            Stream(placeholder),
            Stream(xdp),
        };
        var output = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.UTF8.GetByteCount(output.ToString()));
            output.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = Encoding.UTF8.GetByteCount(output.ToString());
        output.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            output.Append(offset.ToString("D10")).Append(" 00000 n \n");
        output.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.UTF8.GetBytes(output.ToString());
    }

    private static async Task<(int Exit, string Err)> RunAsync(params string[] args)
    {
        var prevErr = Console.Error;
        var capturedErr = new StringWriter();
        Console.SetError(capturedErr);
        try
        {
            return (await Program.RunAsync(args), capturedErr.ToString());
        }
        finally
        {
            Console.SetError(prevErr);
        }
    }

    [Theory]
    [InlineData("form1[0].FullName[0]")]
    [InlineData("xfa.form.form1.FullName")]
    [InlineData("$form.form1.FullName[0]")]
    public async Task FillForm_DynamicXfa_ByNameOrSomPath_WritesTheDatasets_AndLeavesNoTraceOfTheOldValue(string name)
    {
        var input = TempPath("in");
        var output = TempPath("out");
        File.WriteAllBytes(input, DynamicForm());

        var (exit, err) = await RunAsync("fill-form", input, output, "--field", $"{name}=Grace Hopper");

        exit.Should().Be(0, err);
        var saved = File.ReadAllBytes(output);
        SavedPdfLeakScanner.FindTerm(saved, Old).Should().BeEmpty("the datasets, the visible widget and the hidden dataRef copy all changed");
        using var document = PdfDocument.Open(saved);
        document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken).Status.Should().Be(XfaLayoutStatus.AlreadyLaidOut);
        document.GetAcroForm()!.FindField("form1[0].FullName[0]")!.Value.Should().Be("Grace Hopper");
        document.GetAcroForm()!.FindField("form1[0].Shadow[0]")!.Value.Should().Be("Grace Hopper");
    }

    [Fact]
    public async Task FillForm_DynamicXfa_ReadOnlyField_IsRefusedWithItsReason_AndNothingIsWritten()
    {
        var input = TempPath("in");
        var output = TempPath("out");
        File.WriteAllBytes(input, DynamicForm());

        var (exit, err) = await RunAsync("fill-form", input, output, "--field", "xfa.form.form1.Locked=changed");

        exit.Should().Be(1);
        err.Should().Contain("readOnly");
        File.Exists(output).Should().BeFalse("a refused fill writes no output");
    }

    /// <summary>#2689, #2690: the notes speak of the form as the last fill left it, and of the form's own check.</summary>
    [Fact]
    public async Task FillForm_DynamicXfa_ReportsAFormulaThatFailsInTheEnd_AndWhatTheFormsCheckSays()
    {
        static string Field(string name, int row, string inner = "")
            => $"<field name=\"{name}\" x=\"1in\" y=\"{row}in\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui>{inner}</field>";
        var input = TempPath("in");
        File.WriteAllBytes(input, XfaTestForms.BuildPdf(XfaTestForms.Template(
            Field("Count", 1, "<validate scriptTest=\"error\"><message><text name=\"scriptTest\">Too many.</text></message>"
                + "<script contentType=\"application/x-formcalc\">$.rawValue &lt; 10</script></validate>")
            + Field("Each", 2, "<calculate><script contentType=\"application/x-formcalc\">100 / Count</script></calculate>"),
            layout: "position"), XfaTestForms.Data("<Count>4</Count>")));

        var (exit, err) = await RunAsync("fill-form", input, TempPath("out"), "--field", "form1.Count=0", "--field", "form1.Count=20");
        exit.Should().Be(0, err);
        err.Should().NotContain("a formula of the form failed").And.Contain("Too many.");

        (exit, err) = await RunAsync("fill-form", input, TempPath("out2"), "--field", "form1.Count=0");
        exit.Should().Be(0, err);
        err.Should().Contain("a formula of the form failed").And.Contain("Each").And.NotContain("Too many.");
    }
}
