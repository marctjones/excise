using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #2167: the IRS W-9 embeds its fonts as <c>/Type1C</c> subsets. Redacting a
/// word deletes the glyphs nothing else draws, and MuPDF and Poppler draw every
/// page as they do with the original programs put back.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class NamedCffRedactionTests : IDisposable
{
    private readonly List<string> _temp = new();

    [Fact]
    public void W9_LosesTheRemovedGlyphs_AndDrawsTheRestAsBefore()
    {
        const string rel = "test-pdfs/smoke/irs-w9.pdf";
        var source = TestRepoLayout.FindFile(rel);
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason("smoke corpus fixture", rel));
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");

        var before = File.ReadAllBytes(source!);
        byte[] after;
        using (var doc = PdfDocument.Open(before))
        {
            var report = doc.RedactText("Taxpayer", RedactionOptions.Default with { DrawBox = false });
            report.VerifiedRemovals.Should().BeGreaterThan(0);
            report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal));
            after = doc.SaveToBytes();
        }

        var originals = Programs(before);
        var edited = Programs(after);
        edited.Should().Contain(p => !p.Value.SequenceEqual(originals[p.Key]), "at least one subset drew a glyph only this word used");

        byte[] control;
        using (var doc = PdfDocument.Open(after))
        {
            foreach (var (name, stream) in ProgramStreams(doc))
            {
                stream.DecodedData = originals[name];
                if (stream.ObjectNumber is { } n) doc.ReplaceIndirectObject(n, stream);
            }
            control = doc.SaveToBytes();
        }
        string afterPath = Write(after), controlPath = Write(control);
        int pages;
        using (var doc = PdfDocument.Open(after)) pages = doc.Pages.Count;
        for (var page = 1; page <= pages; page++)
        {
            AssertSamePixels(MutoolReferenceRenderer.RenderPage(afterPath, page, 100), MutoolReferenceRenderer.RenderPage(controlPath, page, 100), $"MuPDF page {page}");
            AssertSamePixels(PdftocairoReferenceRenderer.RenderPage(afterPath, page, 100), PdftocairoReferenceRenderer.RenderPage(controlPath, page, 100), $"Poppler page {page}");
        }
    }

    private static void AssertSamePixels(SKBitmap? a, SKBitmap? b, string what)
    {
        using (a) using (b)
        {
            a.Should().NotBeNull(what);
            b.Should().NotBeNull(what);
            a!.GetPixelSpan().SequenceEqual(b!.GetPixelSpan()).Should().BeTrue($"{what}: every kept glyph draws as with the original program");
        }
    }

    private static Dictionary<string, byte[]> Programs(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return ProgramStreams(doc).ToDictionary(p => p.Key, p => p.Value.DecodedData.ToArray());
    }

    /// <summary>The /Type1C programs the pages' fonts embed, by font name.</summary>
    private static Dictionary<string, PdfStream> ProgramStreams(PdfDocument doc)
    {
        var streams = new Dictionary<string, PdfStream>();
        for (var n = 1; n <= doc.Pages.Count; n++)
            foreach (var (_, font) in doc.GetPage(n).GetFonts())
                if (font.GetOptional("FontDescriptor") is { } d && doc.Resolve(d) is PdfDictionary descriptor
                    && descriptor.GetOptional("FontFile3") is { } f && doc.Resolve(f) is PdfStream program
                    && program.GetDirectNameOrNull("Subtype") == "Type1C")
                    streams[descriptor.GetDirectNameOrNull("FontName")!] = program;
        return streams;
    }

    private string Write(byte[] pdf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-named-cff-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _temp) File.Delete(path);
    }
}
