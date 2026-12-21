using System;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.Unit;

public class FilenameSuggestionServiceTests
{
    private readonly FilenameSuggestionService _service = new();

    [Fact]
    public void SuggestRedactedFilename_AppendsRedacted()
    {
        // Arrange
        // Platform-agnostic: on Windows Path.Combine emits '\\', so the
        // expectation must be built the same way the service builds it.
        var originalPath = Path.Combine("documents", "contract.pdf");

        // Act
        var suggested = _service.SuggestRedactedFilename(originalPath);

        // Assert
        suggested.Should().Be(Path.Combine("documents", "contract_REDACTED.pdf"));
    }

    [Fact]
    public void SuggestRedactedFilename_PreservesDirectory()
    {
        // Arrange
        var dir = Path.Combine("very", "deep", "folder", "structure");
        var originalPath = Path.Combine(dir, "document.pdf");

        // Act
        var suggested = _service.SuggestRedactedFilename(originalPath);

        // Assert
        suggested.Should().StartWith(dir + Path.DirectorySeparatorChar);
        suggested.Should().EndWith("_REDACTED.pdf");
    }

    [Fact]
    public void SuggestRedactedFilename_PreservesExtension()
    {
        // Arrange
        var originalPath = "/documents/contract.PDF"; // Uppercase extension

        // Act
        var suggested = _service.SuggestRedactedFilename(originalPath);

        // Assert
        suggested.Should().EndWith("_REDACTED.PDF");
    }

    [Fact]
    public void SuggestRedactedFilename_HandlesFilenameOnly()
    {
        // Arrange
        var originalPath = "document.pdf";

        // Act
        var suggested = _service.SuggestRedactedFilename(originalPath);

        // Assert
        suggested.Should().Be("document_REDACTED.pdf");
    }

    [Fact]
    public void SuggestRedactedFilename_WithEmptyPath_ThrowsException()
    {
        // Act & Assert
        Action act = () => _service.SuggestRedactedFilename("");
        act.Should().Throw<ArgumentException>();

        Action actNull = () => _service.SuggestRedactedFilename(null!);
        actNull.Should().Throw<ArgumentException>();
    }

    /// <summary>#2497: Save As never proposes the original's own name in its own folder.</summary>
    [Fact]
    public void SuggestCopyFilename_ProposesADistinctName_BesideTheOriginal()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"excise-2497-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var original = Path.Combine(dir, "contract.pdf");
            File.WriteAllText(original, "x");
            var service = new FilenameSuggestionService();

            service.SuggestCopyFilename(original).Should().Be("contract copy.pdf");
            File.WriteAllText(Path.Combine(dir, "contract copy.pdf"), "x");
            service.SuggestCopyFilename(original).Should().Be("contract copy 2.pdf");
            service.SuggestCopyFilename(null).Should().Be("document.pdf");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
