using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Redaction;
using Xunit;

namespace Excise.Cli.Tests;

public sealed class RedactCommandHandlerTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"excise-redact-handler-{Guid.NewGuid():N}");

    public RedactCommandHandlerTests()
        => Directory.CreateDirectory(_tempDirectory);

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }

    [Fact]
    public void Execute_ReturnsTypedOutcome_WithoutWritingPresentationChannels()
    {
        var input = Path.Combine(_tempDirectory, "input.pdf");
        var output = Path.Combine(_tempDirectory, "output.pdf");
        File.WriteAllBytes(input, TestPdfBuilder.SinglePage("SECRET PUBLIC"));

        var previousOut = Console.Out;
        var previousError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        TermRedactionResult result;
        try
        {
            result = RedactCommandHandler.Execute(new RedactCommandRequest(
                input,
                output,
                "SECRET"),
                cancellationToken: TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }

        result.Count.Should().Be(1);
        result.InputPath.Should().Be(Path.GetFullPath(input));
        result.OutputPath.Should().Be(Path.GetFullPath(output));
        result.CarrierNotes.Should().NotContain(Excise.Redaction.ImageTextCoverage.RedactionNote,
            "a page with no image has no image text to leave unchecked");
        stdout.ToString().Should().BeEmpty();
        stderr.ToString().Should().BeEmpty(
            "the handler returns diagnostics and leaves presentation to its caller");
    }

    [Fact]
    public void Execute_OnAFileRepairedOnOpen_SaysSoInTheNotes()
    {
        // #2276: an object after the last startxref is a lost newer revision (#2265), so the
        // parser rebuilds the xref by scanning. The run must not read as a plain success.
        var input = Path.Combine(_tempDirectory, "damaged.pdf");
        var output = Path.Combine(_tempDirectory, "output.pdf");
        File.WriteAllBytes(input, [
            .. TestPdfBuilder.SinglePage("SECRET PUBLIC"),
            .. System.Text.Encoding.ASCII.GetBytes("\n90 0 obj\n<< /Unused true >>\nendobj\n"),
        ]);

        var result = RedactCommandHandler.Execute(new RedactCommandRequest(input, output, "SECRET"),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Count.Should().Be(1);
        result.CarrierNotes.Should().ContainSingle(n => n.StartsWith(
            Excise.Redaction.RedactedCopySafetyPolicy.SourceRepairedNotePrefix, StringComparison.Ordinal));
    }

    [Theory]
    // An inline image on the page (§8.9.7).
    [InlineData("q 20 0 0 20 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID ff> EI Q")]
    // An image XObject drawn on the page.
    [InlineData("")]
    public void Execute_OnAFileWithAnImage_SaysImageTextWasNotChecked(string contentSuffix)
    {
        // #2413: excise has no OCR, so a term painted into an image was never
        // searched, and the run must say so rather than read as covering it.
        var input = Path.Combine(_tempDirectory, "image.pdf");
        var output = Path.Combine(_tempDirectory, "output.pdf");
        var bytes = TestPdfBuilder.SinglePage("SECRET PUBLIC", contentSuffix: contentSuffix);
        if (contentSuffix.Length == 0)
        {
            using var doc = Excise.Core.Document.PdfDocument.Open(bytes);
            using (var g = doc.GetPage(1).GetGraphics())
            {
                g.DrawImage(Excise.Core.Graphics.PdfImage.FromRgb(1, 1, [9, 9, 9]), 300, 300, 20, 20);
                g.Flush();
            }
            bytes = doc.SaveToBytes();
        }

        File.WriteAllBytes(input, bytes);

        var result = RedactCommandHandler.Execute(new RedactCommandRequest(input, output, "SECRET"),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Count.Should().Be(1);
        result.CarrierNotes.Should().Contain(Excise.Redaction.ImageTextCoverage.RedactionNote);
    }

    [Fact]
    public void Execute_PreCancelled_DoesNotOpenOrWriteFiles()
    {
        var output = Path.Combine(_tempDirectory, "output.pdf");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => RedactCommandHandler.Execute(new RedactCommandRequest(
            Path.Combine(_tempDirectory, "missing.pdf"),
            output,
            "SECRET"),
            cancellationToken: cancellation.Token);

        act.Should().Throw<OperationCanceledException>();
        File.Exists(output).Should().BeFalse();
    }
}
