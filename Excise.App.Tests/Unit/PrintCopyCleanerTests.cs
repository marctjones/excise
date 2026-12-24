using System.Linq;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Excise.Rendering;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2685: the copy handed to the print system holds what appears on paper and nothing else.</summary>
[Collection("AvaloniaTests")]
public class PrintCopyCleanerTests
{
    [Fact]
    public void WhatIsNotOnPaper_IsGone_AndTheRestStays()
    {
        var original = UnsafeFeatureFixtures.HiddenContent();
        var copy = Clean(original);

        using var scope = new AssertionScope();
        foreach (var hidden in UnsafeFeatureFixtures.NotOnPaper)
        {
            SavedPdfLeakScanner.FindTerm(original, hidden).Should().NotBeEmpty($"{hidden} is in the document");
            SavedPdfLeakScanner.FindTerm(copy, hidden).Should().BeEmpty($"{hidden} does not appear on paper");
        }
        foreach (var shown in UnsafeFeatureFixtures.OnPaper)
            SavedPdfLeakScanner.FindTerm(copy, shown).Should().NotBeEmpty($"{shown} appears on paper");
    }

    [Fact]
    public void ThePaperLooksTheSame()
    {
        var original = UnsafeFeatureFixtures.HiddenContent();

        using var before = Paper(original);
        using var after = Paper(Clean(original));

        before.Pixels.Distinct().Count().Should().BeGreaterThan(2, "the page has text and a highlight on it");
        after.Pixels.SequenceEqual(before.Pixels).Should().BeTrue("the copy prints what the document prints");
    }

    [Fact]
    public void FieldsKeepOnlyTheBoxesThatPrint()
    {
        using var copy = PdfDocument.Open(Clean(UnsafeFeatureFixtures.HiddenContent()));

        var fields = copy.GetAcroForm()!.Fields;

        fields.Select(f => f.Value).Should().BeEquivalentTo(
            UnsafeFeatureFixtures.FieldValue, "PaperOnlyAnswer", "SharedAnswer");
        fields.Single(f => f.Value == "SharedAnswer").Widgets.Should().ContainSingle("its other box does not print");
    }

    private static byte[] Clean(byte[] bytes)
    {
        using var document = PdfDocument.Open(bytes);
        PrintCopyCleaner.Clean(document).Should().BeEmpty("nothing was refused");
        return document.SaveToBytes();
    }

    private static SKBitmap Paper(byte[] bytes)
    {
        using var document = PdfDocument.Open(bytes);
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { PrintIntent = true });
    }
}
