using AwesomeAssertions;
using Xunit;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Adding to the end of a file keeps the old bytes in it (#2592), so a redaction must never be saved
/// that way. Only signing, filling in or marking a signed file and making a new PDF use it; a new user has to be added here on purpose.
/// </summary>
public class IncrementalUpdateBoundaryTests
{
    private static readonly string[] Users =
    [
        "Excise.Core/Writing/PdfIncrementalUpdate.cs",
        "Excise.Signatures/SignatureApplicationService.cs",
        "Excise.Signatures/FormAnswers.cs",
        "Excise.Core/Writing/PdfFileInParts.cs", // the pages of a PDF that Excise itself is still making
        "Excise.Pages/OpenedFile.cs", // highlights and notes in a signed file, for Rackmac
        "Excise.Pages/Marks.cs",
    ];

    [Fact]
    public void OnlySigningAndSignedFiles_AddToTheEndOfAFile()
    {
        string[] projects =
        [
            "Excise.Core", "Excise.Commands", "Excise.Signatures", "Excise.Interchange", "Excise.Validation", "Excise.Authoring",
            "Excise.Assembly", "Excise.HiddenContent", "Excise.Unredact", "Excise.Safety",
            "Excise.Objects", "Excise.Fonts", "Excise.Content", "Excise.Xfa",
            "Excise.Drawing", "Excise.Annotations", "Excise.Forms", "Excise.Attachments",
            "Excise.Redaction", "Excise.Rendering", "Excise.Avalonia", "Excise.App", "Excise.Cli", "Excise.Pages",
        ];

        var users = projects.SelectMany(project => RepoText.Files(project, "*.cs"))
            .Where(file => RedactionArchitectureTests.CodeOnly(file.Text).Contains("PdfIncrementalUpdate", StringComparison.Ordinal))
            .Select(file => file.Path);

        users.Should().BeSubsetOf(Users);
    }
}
