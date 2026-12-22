using AwesomeAssertions;
using Xunit;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Adding to the end of a file keeps the old bytes in it (#2592), so a redaction must never be saved
/// that way. Only signing uses it; a new user has to be added here on purpose.
/// </summary>
public class IncrementalUpdateBoundaryTests
{
    private static readonly string[] Users =
    [
        "Excise.Core/Writing/PdfIncrementalUpdate.cs",
        "Excise.Core/Signatures/SignatureApplicationService.cs",
    ];

    [Fact]
    public void OnlySigning_AddsToTheEndOfAFile()
    {
        string[] projects = ["Excise.Core", "Excise.Redaction", "Excise.Rendering", "Excise.Avalonia", "Excise.App", "Excise.Cli"];

        var users = projects.SelectMany(project => RepoText.Files(project, "*.cs"))
            .Where(file => RedactionArchitectureTests.CodeOnly(file.Text).Contains("PdfIncrementalUpdate", StringComparison.Ordinal))
            .Select(file => file.Path);

        users.Should().BeSubsetOf(Users);
    }
}
