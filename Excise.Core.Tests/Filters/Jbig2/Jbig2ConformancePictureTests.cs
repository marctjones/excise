using System.Security.Cryptography;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Filters.Jbig2;

/// <summary>
/// The JBIG2 conformance files in the pdf.js corpus (bitmap*.pdf, from SerenityOS). Each stores the same
/// 399 x 400 picture with a different part of T.88, so one known picture checks them all.
/// </summary>
public class Jbig2ConformancePictureTests
{
    private const int Width = 399, Height = 400, Stride = (Width + 7) / 8;

    /// <summary>SHA-256 of the picture as pdftocairo and mutool draw it, 0 is black, each row's last bit cleared.</summary>
    private const string PictureHash = "68729CD515C668992C596DF83A7437956A7F5A9DF0D603E26B43AA3FC4A88F28";

    /// <summary>Uses coding contexts kept from another symbol dictionary, which Excise refuses (#656).</summary>
    private const string Refused = "bitmap-symbol-context-reuse.pdf";

    [Fact]
    public void EveryFile_DecodesToTheSamePicture()
    {
        var corpus = TestRepoLayout.FindDirectory("test-pdfs/pdfjs");
        var files = corpus == null ? [] : Directory.GetFiles(corpus, "bitmap*.pdf");
        Assert.SkipWhen(files.Length == 0, TestRepoLayout.AbsenceReason("pdf.js corpus", "test-pdfs/pdfjs")); // [requires: corpus:pdfjs]

        var wrong = files.Order(StringComparer.Ordinal)
            .Select(file => (Name: Path.GetFileName(file), Hash: PictureOf(file)))
            .Where(picture => picture.Name == Refused ? picture.Hash != null : picture.Hash != PictureHash)
            .Select(picture => $"{picture.Name}: {(picture.Hash == null ? "not decoded" : "a different picture")}");

        files.Length.Should().BeGreaterThan(90);
        wrong.Should().BeEmpty();
    }

    /// <summary>The hash of the file's one JBIG2 picture, or null when it was not decoded.</summary>
    private static string? PictureOf(string file)
    {
        using var document = PdfDocument.Open(File.ReadAllBytes(file));
        var image = document.SnapshotInUseObjectNumbers().Select(document.GetObject).OfType<PdfStream>()
            .Single(stream => stream.GetDirectNameOrNull("Subtype") == "Image");
        image.TryEnsureDecoded();
        if (!image.IsDecoded)
            return null;

        var samples = image.DecodedData.ToArray();
        samples.Length.Should().Be(Stride * Height, file);
        // 399 pixels leave one bit over in each row, which nothing draws.
        for (var last = Stride - 1; last < samples.Length; last += Stride)
            samples[last] &= 0xFE;
        return Convert.ToHexString(SHA256.HashData(samples));
    }
}
