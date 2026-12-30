using System;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Integration;

/// <summary>
/// #2709: page pictures are not kept on disk for an encrypted PDF, for an earlier version of a file
/// (such as the one before a redaction), or in the folders of an older cache layout.
/// </summary>
public sealed class ThumbnailCachePrivacyTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-thumb-private-{Guid.NewGuid():N}.pdf");

    private static string Layouts => Path.Combine(AppPaths.ThumbnailCacheRoot, "thumbnails");

    public void Dispose() => TestPdfGenerator.CleanupTestFile(_path);

    [Fact]
    public async Task EncryptedPdf_IsDrawnButWritesNothingToDisk()
    {
        TestPdfGenerator.CreateMultiPagePdf(_path, pageCount: 2);
        Encrypt();
        using var document = PdfDocument.Open(_path, new PdfOpenOptions { UserPassword = "secret" });
        using var cache = new ThumbnailCacheService(_path, document, NullLogger.Instance);

        using (var picture = await cache.GetThumbnailAsync(0))
            picture.Should().NotBeNull();
        await cache.WarmAsync(1);
        // A picture is written after it has been handed over.
        await Task.Delay(500);

        Directory.Exists(cache.CacheDir).Should().BeFalse();
    }

    [Fact]
    public async Task PasswordAddedToAFile_DeletesThePicturesMadeBefore()
    {
        var before = await WarmedFolderAsync();

        Encrypt();
        using var document = PdfDocument.Open(_path, new PdfOpenOptions { UserPassword = "secret" });
        using var cache = new ThumbnailCacheService(_path, document, NullLogger.Instance);

        await ShouldDisappearAsync(before);
    }

    [Fact]
    public async Task ChangedFile_DeletesThePicturesOfTheEarlierVersion_AndKeepsOtherFiles()
    {
        var before = await WarmedFolderAsync();
        var other = _path + ".other.pdf";
        try
        {
            TestPdfGenerator.CreateMultiPagePdf(other, pageCount: 1);
            using var otherDocument = PdfDocument.Open(File.ReadAllBytes(other));
            using var otherCache = new ThumbnailCacheService(other, otherDocument, NullLogger.Instance);
            await otherCache.WarmAsync(0);

            TestPdfGenerator.CreateMultiPagePdf(_path, pageCount: 3);
            using var document = PdfDocument.Open(File.ReadAllBytes(_path));
            using var cache = new ThumbnailCacheService(_path, document, NullLogger.Instance);

            await ShouldDisappearAsync(before);
            Directory.GetFiles(otherCache.CacheDir, "*.webp").Should().ContainSingle();
        }
        finally
        {
            TestPdfGenerator.CleanupTestFile(other);
        }
    }

    [Fact]
    public async Task Forget_DeletesThePicturesOfAReplacedFile()
    {
        var before = await WarmedFolderAsync();

        ThumbnailCacheService.Forget(_path);

        Directory.Exists(before).Should().BeFalse();
    }

    [Fact]
    public async Task OlderCacheLayout_IsDeleted()
    {
        var old = Path.Combine(Layouts, "v3", "0123456789abcdef");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "p00000.webp"), "");

        await WarmedFolderAsync();

        await ShouldDisappearAsync(Path.Combine(Layouts, "v3"));
    }

    private void Encrypt()
    {
        using var plain = PdfDocument.Open(File.ReadAllBytes(_path));
        plain.Save(_path, new PdfEncryptionOptions { UserPassword = "secret", OwnerPassword = "owner" });
    }

    private async Task<string> WarmedFolderAsync()
    {
        TestPdfGenerator.CreateMultiPagePdf(_path, pageCount: 2);
        using var document = PdfDocument.Open(File.ReadAllBytes(_path));
        using var cache = new ThumbnailCacheService(_path, document, NullLogger.Instance);
        await cache.WarmAsync(0);
        Directory.GetFiles(cache.CacheDir, "*.webp").Should().ContainSingle();
        return cache.CacheDir;
    }

    private static async Task ShouldDisappearAsync(string folder)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (Directory.Exists(folder) && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Directory.Exists(folder).Should().BeFalse();
    }
}
