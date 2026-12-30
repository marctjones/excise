using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>The redact-a-file workflow the app and the CLI share (#2821).</summary>
public class TermRedactionRunnerTests
{
    private const string Term = "Quillfeather";

    // Keep the helper above the tests. RedactionOracleTests treats everything from
    // one [Fact] to the next as that method, so a helper after the last test is
    // read as part of it.
    private static byte[] PageWith(string text)
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank();
        using (var graphics = page.GetGraphics())
            graphics.DrawString(text, PdfFont.Helvetica(12), PdfBrush.Black, 72, 700);
        page.Text.Should().Contain(text);
        return document.SaveToBytes();
    }

    [Fact]
    public void Execute_RemovesTheTerm_AndWritesTheOutput()
    {
        var directory = Directory.CreateTempSubdirectory("excise-term-runner-");
        try
        {
            var input = Path.Combine(directory.FullName, "in.pdf");
            var output = Path.Combine(directory.FullName, "out.pdf");
            File.WriteAllBytes(input, PageWith(Term));

            var result = TermRedactionRunner.Execute(new TermRedactionRequest(
                input, output, Term, RedactionOptions.Default),
                cancellationToken: TestContext.Current.CancellationToken);

            result.Count.Should().BeGreaterThan(0);
            File.Exists(output).Should().BeTrue();
            SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(output), Term).Should().BeEmpty();
            using var saved = PdfDocument.Open(output);
            saved.GetPage(1).Text.Should().NotContain(Term);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Data that can't be unpacked is named once, and the redaction isn't called clean.</summary>
    [Fact]
    public void Execute_NamesOnceWhatItCouldNotRead()
    {
        var directory = Directory.CreateTempSubdirectory("excise-term-runner-");
        try
        {
            var input = Path.Combine(directory.FullName, "in.pdf");
            File.WriteAllBytes(input, RawPdf.FromObjects([
                "<< /Type /Catalog /Pages 2 0 R /Mystery 4 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
                RawPdf.Stream("not compressed at all", "/Filter /FlateDecode")]));

            var result = TermRedactionRunner.Execute(new TermRedactionRequest(
                input, Path.Combine(directory.FullName, "out.pdf"), Term, RedactionOptions.Default),
                cancellationToken: TestContext.Current.CancellationToken);

            result.CarrierNotes.Where(note => note.Contains("another part of the file", StringComparison.Ordinal))
                .Should().ContainSingle().Which.Should().StartWith("Excise could not check 1 place");
            result.CarrierNotes.Should().Contain(note => note.Contains("NOT clean", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A place no scrub knows: the file is written, and the note says where the word still is.</summary>
    [Fact]
    public void Execute_NamesAPlaceThatStillHoldsTheTerm()
    {
        var directory = Directory.CreateTempSubdirectory("excise-term-runner-");
        try
        {
            var input = Path.Combine(directory.FullName, "in.pdf");
            var output = Path.Combine(directory.FullName, "out.pdf");
            var pdf = new RawPdf(Term);
            pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /Acme_Client 10 0 R >>");
            pdf.Set(10, $"({Term})");
            File.WriteAllBytes(input, pdf.Build());

            var result = TermRedactionRunner.Execute(new TermRedactionRequest(
                input, output, Term, RedactionOptions.Default),
                cancellationToken: TestContext.Current.CancellationToken);

            SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(output), Term).Should().NotBeEmpty();
            result.CarrierNotes.Should().ContainSingle(note => note.Contains("whole file", StringComparison.Ordinal))
                .Which.Should().Contain("another part of the file (object 10)");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Execute_MissingInput_ThrowsAndWritesNothing()
    {
        var directory = Directory.CreateTempSubdirectory("excise-term-runner-");
        try
        {
            var input = Path.Combine(directory.FullName, "missing.pdf");
            var output = Path.Combine(directory.FullName, "out.pdf");

            var act = () => TermRedactionRunner.Execute(new TermRedactionRequest(
                input, output, Term, RedactionOptions.Default),
                cancellationToken: TestContext.Current.CancellationToken);

            act.Should().Throw<FileNotFoundException>();
            File.Exists(output).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
