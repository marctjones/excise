using System.Text.Json;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.Core.Document;
using Xunit;

namespace Excise.Cli.Tests;

public sealed class AuditInspectionHandlerTests : IDisposable
{
    private readonly string _cleanPdfPath = Path.Combine(
        Path.GetTempPath(),
        $"excise-audit-clean-{Guid.NewGuid():N}.pdf");
    private readonly string _coveredPdfPath = Path.Combine(
        Path.GetTempPath(),
        $"excise-audit-covered-{Guid.NewGuid():N}.pdf");

    public AuditInspectionHandlerTests()
    {
        File.WriteAllBytes(_cleanPdfPath, TestPdfBuilder.SinglePage("VISIBLE"));
        File.WriteAllBytes(
            _coveredPdfPath,
            TestPdfBuilder.SinglePage(
                "SECRET",
                contentSuffix: "0 0 0 rg 90 680 200 40 re f"));
    }

    public void Dispose()
    {
        if (File.Exists(_cleanPdfPath)) File.Delete(_cleanPdfPath);
        if (File.Exists(_coveredPdfPath)) File.Delete(_coveredPdfPath);
    }

    [Fact]
    public void Execute_Audit_ReturnsStructuralLeaks()
    {
        var result = AuditInspectionHandler.Execute(
            new AuditInspectionRequest(_coveredPdfPath, Password: null),
            TestContext.Current.CancellationToken);

        result.StructuralHits.Should().Contain(hit => hit.Text.Contains("SECRET"));
        result.TotalHitCount.Should().Be(result.StructuralHits.Count);
    }

    [Fact]
    public async Task RunAsync_ShallowJson_PreservesAuditSchemaAndFindingExitCode()
    {
        var result = await RunCliCaptureAsync(["audit", _coveredPdfPath, "--json"]);

        result.ExitCode.Should().Be(2);
        using var document = JsonDocument.Parse(result.StdOut);
        var root = document.RootElement;
        root.GetProperty("structural").GetArrayLength().Should().BeGreaterThan(0);
        root.GetProperty("structural")[0].TryGetProperty("hidden_by", out _).Should().BeTrue();
        root.GetProperty("not_checked").GetArrayLength().Should().Be(0,
            "a file with no image has no image text to leave unchecked");
    }

    [Fact]
    public async Task RunAsync_CleanFileWithAnImage_SaysImageTextWasNotChecked()
    {
        // #2413: excise has no OCR. A clean audit of a file that holds an image
        // must not read as covering the text inside it.
        var path = Path.Combine(Path.GetTempPath(), $"excise-audit-image-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, TestPdfBuilder.SinglePage(
            "VISIBLE",
            contentSuffix: "q 20 0 0 20 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID ff> EI Q"));
        try
        {
            var human = await RunCliCaptureAsync(["audit", path]);
            human.ExitCode.Should().Be(0);
            human.StdOut.Should().Contain(Excise.Redaction.ImageTextCoverage.AuditNote);

            var json = await RunCliCaptureAsync(["audit", path, "--json"]);
            using var document = JsonDocument.Parse(json.StdOut);
            document.RootElement.GetProperty("not_checked")[0].GetString()
                .Should().Be(Excise.Redaction.ImageTextCoverage.AuditNote);
        }
        finally { File.Delete(path); }
    }

    private static async Task<CliCaptureResult> RunCliCaptureAsync(string[] args)
    {
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        var capturedOut = new StringWriter();
        var capturedErr = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedErr);
        try
        {
            var exitCode = await Program.RunAsync(args);
            return new CliCaptureResult(exitCode, capturedOut.ToString(), capturedErr.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            Environment.ExitCode = 0;
        }
    }

    private sealed record CliCaptureResult(int ExitCode, string StdOut, string StdErr);
}
