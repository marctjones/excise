using System.IO;
using AwesomeAssertions;
using Excise.Cli;
using Excise.Cli.Commands;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>Command-line input that has no effect or no meaning is refused, and nothing is written.</summary>
public sealed class RefusedCommandInputTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("excise-refused-").FullName;

    private string Input => Path.Combine(_directory, "input.pdf");
    private string Output => Path.Combine(_directory, "output.pdf");

    public RefusedCommandInputTests() => File.WriteAllBytes(Input, TestPdfBuilder.SinglePage("SECRET DATA"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ---- redact --------------------------------------------------------

    [Theory]
    [InlineData("--carrier-policy", "info=report-only")]
    [InlineData("--carrier-policy", "xmp=report-only")]
    [InlineData("--carrier-policy", "embedded-files=report-only")]
    [InlineData("--box-color", "white", "--close-width")]
    [InlineData("--box-color", "white", "--quantize-gap")]
    public async Task Redact_RefusesASettingThatWouldDoNothing(params string[] options)
    {
        var result = await Run(["redact", Input, Output, "SECRET", .. options]);

        result.ExitCode.Should().NotBe(0);
        result.StdErr.Should().Contain(options[0]);
        File.Exists(Output).Should().BeFalse();
    }

    [Theory]
    [InlineData("uri=report-only")]
    [InlineData("all=report-only")]
    public async Task Redact_KeepsReportOnlyWhereItWorks(string policy)
    {
        var result = await Run(["redact", Input, Output, "SECRET", "--carrier-policy", policy]);

        result.ExitCode.Should().Be(0, result.StdErr);
        File.Exists(Output).Should().BeTrue();
    }

    // ---- split ---------------------------------------------------------

    [Theory]
    [InlineData("1,5x", "5x")]
    [InlineData("0", "'0'")]
    [InlineData("1,,2", "empty")]
    [InlineData("1,2", "page 2")]
    public async Task Split_NamesABoundaryThatIsNoPage(string boundaries, string named)
    {
        var target = Path.Combine(_directory, "parts");

        var result = await Run(["split", Input, "--output", target, "--boundaries", boundaries]);

        result.ExitCode.Should().NotBe(0);
        result.StdErr.Should().Contain(named);
        (Directory.Exists(target) && Directory.EnumerateFiles(target).Any()).Should().BeFalse();
    }

    // ---- encrypt -------------------------------------------------------

    [Theory]
    [InlineData("all", -4)]
    [InlineData("none", -4 & ~(4 | 8 | 16 | 32 | 256 | 1024 | 2048))]
    [InlineData("print, copy", -4 & ~(8 | 32 | 256 | 1024))]
    [InlineData("Print-Low-Quality", -4 & ~(8 | 16 | 32 | 256 | 1024 | 2048))]
    [InlineData("-3392", -3392)]
    [InlineData("4294963904", -3392)]
    public void Permissions_AreNamesOrTheNumberInTheFile(string text, int expected)
    {
        PermissionList.TryParse(text, out var permissions, out var error).Should().BeTrue(error);

        permissions.Should().Be(expected);
    }

    [Theory]
    [InlineData("printing")]
    [InlineData("print,all")]
    [InlineData("4294967296")]
    [InlineData("")]
    public void Permissions_RefuseEverythingElse(string text) =>
        PermissionList.TryParse(text, out _, out _).Should().BeFalse();

    [Theory]
    [InlineData("open", null)]
    [InlineData("open", "open")]
    [InlineData("open", "")]
    public void Encrypt_RestrictionsNeedTheirOwnPassword(string? user, string? owner)
    {
        var encrypt = () => EncryptionCommandTestDriver.RunEncrypt(
            Input, Output, user, owner, -4 & ~16, PdfEncryptionAlgorithm.Aes256, encryptMetadata: true);

        encrypt.Should().Throw<ArgumentException>().WithMessage("*--owner-password*");
        File.Exists(Output).Should().BeFalse();
    }

    [Fact]
    public async Task Encrypt_WritesTheNamedPermissions()
    {
        var result = await Run(["encrypt", Input, Output, "--user-password", "open", "--owner-password", "owner",
            "--permissions", "print"]);

        result.ExitCode.Should().Be(0, result.StdErr);
        using var document = PdfDocument.Open(Output, new PdfOpenOptions { UserPassword = "open" });
        document.Permissions.RawValue.Should().Be(-4 & ~(8 | 16 | 32 | 256 | 1024));
    }

    // ---- batch ---------------------------------------------------------

    [Theory]
    [InlineData("""{"id":"t","command":"text.extract","input":"input.pdf","pages":"1"}""", "pages")]
    [InlineData("""{"id":"t","command":"text.extract","input":"input.pdf","dpi":72}""", "dpi")]
    public async Task Batch_RefusesASettingItCannotUse_BeforeAnyStepRuns(string step, string named)
    {
        var workflow = Workflow($$"""
            {"id":"r","command":"render.page","input":"input.pdf","output":"page.png"},{{step}}
            """);

        var result = await Run(["batch", workflow, "--json"]);

        result.ExitCode.Should().Be(2);
        result.StdOut.Should().Contain("INVALID_WORKFLOW").And.Contain(named);
        File.Exists(Path.Combine(_directory, "page.png")).Should().BeFalse("the step before it must not run");
    }

    [Fact]
    public async Task Batch_NeverRepeatsTheValueOfARefusedSetting()
    {
        var result = await Run(["batch",
            Workflow("""{"id":"t","command":"document.info","input":"input.pdf","pasword":"hunter2"}"""), "--json"]);

        result.ExitCode.Should().Be(2);
        (result.StdOut + result.StdErr).Should().Contain("pasword").And.NotContain("hunter2");
    }

    [Fact]
    public async Task Batch_LeavesNamesForOtherProgramsAlone()
    {
        var path = Path.Combine(_directory, "workflow.json");
        File.WriteAllText(path,
            """{"$schema":"x","schemaVersion":1,"steps":[{"id":"i","command":"document.info","input":"input.pdf"}]}""");

        (await Run(["batch", path, "--json"])).ExitCode.Should().Be(0);
    }

    [Fact]
    public async Task Batch_FormStepsOpenAFileWithTheStepsPassword_AndKeepIt()
    {
        EncryptionCommandTestDriver.RunEncrypt(Input, Path.Combine(_directory, "locked.pdf"), "open", null, -4,
            PdfEncryptionAlgorithm.Aes256, encryptMetadata: true);
        var workflow = Workflow("""
            {"id":"a","command":"form.addField","input":"locked.pdf","output":"field.pdf","password":"open","type":"Text","name":"Name","page":1,"rect":"72,600,300,620"},
            {"id":"f","command":"form.fillForm","input":"field.pdf","output":"filled.pdf","password":"open","field":["Name=Ada"]}
            """);

        var result = await Run(["batch", workflow, "--json"]);

        result.ExitCode.Should().Be(0, result.StdOut);
        var filled = Path.Combine(_directory, "filled.pdf");
        using var document = PdfDocument.Open(filled, new PdfOpenOptions { UserPassword = "open" });
        document.GetAcroForm()!.FindField("Name")!.Value.Should().Be("Ada");
        var withoutPassword = () => PdfDocument.Open(filled).Dispose();
        withoutPassword.Should().Throw<Exception>("the copy stays encrypted");
    }

    // ---- add-field -----------------------------------------------------

    [Theory]
    [InlineData("Checkbox", "true", null)]
    [InlineData("Signature", "x", null)]
    [InlineData("Text", null, "one")]
    public void AddField_RefusesAValueTheTypeCannotUse(string type, string? value, string? option)
    {
        var add = () => FormMutationTestDriver.RunAddField(Input, Output, type, "F", page: 1,
            rectStr: "72,600,90,620", value: value, options: option is null ? [] : [option]);

        add.Should().Throw<ArgumentException>();
        File.Exists(Output).Should().BeFalse();
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("Off", false)]
    [InlineData(null, false)]
    public void AddField_CheckboxValue_IsYesOrOff(string? value, bool ticked)
    {
        FormMutationTestDriver.RunAddField(Input, Output, "Checkbox", "Agree", page: 1,
            rectStr: "72,600,90,620", value: value, options: []);

        using var document = PdfDocument.Open(File.ReadAllBytes(Output));
        (document.GetAcroForm()!.FindField("Agree")!.Value == "Yes").Should().Be(ticked);
    }

    private string Workflow(string steps)
    {
        var path = Path.Combine(_directory, "workflow.json");
        File.WriteAllText(path, $$"""{"schemaVersion":1,"steps":[{{steps}}]}""");
        return path;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> Run(string[] args)
    {
        var (previousOut, previousErr) = (Console.Out, Console.Error);
        using var capturedOut = new StringWriter();
        using var capturedErr = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedErr);
        Environment.ExitCode = 0;
        try
        {
            var exitCode = await Program.RunAsync(args);
            return (exitCode == 0 ? Environment.ExitCode : exitCode, capturedOut.ToString(), capturedErr.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            Environment.ExitCode = 0;
        }
    }
}
