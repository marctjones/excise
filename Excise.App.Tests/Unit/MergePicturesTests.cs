using System;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>Pictures combined with PDFs into one file (#2375), judged by qpdf and mutool.</summary>
public sealed class MergePicturesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-merge-pictures-{Guid.NewGuid():N}");

    public MergePicturesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    [Fact]
    public void Merge_TakesPdfsAndImagesInOrder_AndKeepsThePdfsProtection()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var image = Path.Combine(_dir, "receipt.jpg");
        using (var bitmap = new SKBitmap(300, 200))
        {
            bitmap.Erase(SKColors.Red);
            using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
            File.WriteAllBytes(image, jpeg.ToArray());
        }
        var pdf = Path.Combine(_dir, "protected.pdf");
        using (var document = PdfDocument.CreateNew())
        {
            document.Pages.AddBlank();
            document.Save(pdf, new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner" });
        }
        var output = Path.Combine(_dir, "merged.pdf");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);

        service.MergeDocumentsToPdf([image, pdf, image], output).PageCount.Should().Be(3);

        QpdfReferenceTool.PageCount(output).Should().Be(3);
        QpdfReferenceTool.IsEncrypted(output).Should().BeTrue("the image has no protection to conflict with the PDF's");
        ShowsRed(output, 1).Should().BeTrue();
        ShowsRed(output, 2).Should().BeFalse();
        ShowsRed(output, 3).Should().BeTrue();
    }

    private static bool ShowsRed(string pdf, int page)
    {
        using var drawn = MutoolReferenceRenderer.RenderPage(pdf, page, 72)!;
        var middle = drawn.GetPixel(drawn.Width / 2, drawn.Height / 2);
        return middle is { Red: > 200, Green: < 60, Blue: < 60 };
    }
}
