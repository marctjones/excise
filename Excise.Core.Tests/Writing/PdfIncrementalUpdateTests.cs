using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Excise.Core.Writing;
using Xunit;

namespace Excise.Core.Tests.Writing;

/// <summary>Adding to the end of a file (#2592, ISO 32000-2 §7.5.6).</summary>
public class PdfIncrementalUpdateTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFileStartsWithTheOriginal_AndEndsWithTheSameKindOfSection(bool crossReferenceStream)
    {
        var original = Sample(crossReferenceStream);

        var updated = Update(original, SetTitle);

        updated.AsSpan(0, original.Length).SequenceEqual(original).Should().BeTrue("nothing in the original may move");
        var added = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);
        added.Contains("/Type /XRef", StringComparison.Ordinal).Should().Be(crossReferenceStream);
        added.Contains("trailer", StringComparison.Ordinal).Should().Be(!crossReferenceStream);
        added.Should().Contain($"/Prev {LastStartXRef(original)}");
        added.TrimEnd().Should().EndWith("%%EOF");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStartXRef_PointsAtTheNewSection(bool crossReferenceStream)
    {
        var updated = Update(Sample(crossReferenceStream), SetTitle);

        var section = Encoding.Latin1.GetString(updated, (int)LastStartXRef(updated), 12);

        if (crossReferenceStream)
            section.Should().MatchRegex(@"^\d+ 0 obj");
        else
            section.Should().StartWith("xref\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedAndNewObjects_AreReadBack(bool crossReferenceStream)
    {
        var updated = Update(Sample(crossReferenceStream), update =>
        {
            var note = update.Document.AddIndirectObject(new PdfDictionary { ["Text"] = new PdfString("inner") });
            update.Document.Catalog["ExciseTest"] = update.Document.AddIndirectObject(new PdfArray(note));
            update.Include(update.Document.Catalog);
        });

        using var reopened = PdfDocument.Open(updated);
        reopened.WasRepairedToOpen.Should().BeFalse();
        reopened.PageCount.Should().Be(1);
        var list = reopened.Resolve(reopened.Catalog["ExciseTest"]).Should().BeOfType<PdfArray>().Subject;
        var inner = reopened.Resolve(list[0]).Should().BeOfType<PdfDictionary>().Subject;
        inner.GetString("Text").Should().Be("inner");
    }

    [Fact]
    public void AnUpdateOfAnUpdate_KeepsBoth()
    {
        var first = Update(Sample(crossReferenceStream: false), SetTitle);

        var second = Update(first, update =>
        {
            update.Document.Catalog["Second"] = new PdfInteger(2);
            update.Include(update.Document.Catalog);
        });

        second.AsSpan(0, first.Length).SequenceEqual(first).Should().BeTrue();
        using var reopened = PdfDocument.Open(second);
        reopened.Catalog.GetString("ExciseTitle").Should().Be("added");
        reopened.Catalog.GetInt("Second", 0).Should().Be(2);
    }

    [Fact]
    public void NewObjects_AreNumberedFromTheTrailersSize()
    {
        var original = Sample(crossReferenceStream: false);
        int size, number;
        using (var update = PdfIncrementalUpdate.Open(new MemoryStream(original)))
        {
            size = update.Document.Trailer.GetInt("Size", 0);
            number = update.Document.AddIndirectObject(new PdfDictionary()).ObjectNum;
        }

        number.Should().BeGreaterThanOrEqualTo(size, "a lower number may belong to an object in an earlier section");
    }

    [Fact]
    public void AChangeNobodyNamed_IsNotWritten()
    {
        var original = Sample(crossReferenceStream: false);

        var updated = Update(original, update =>
        {
            update.Document.GetPage(1).Dictionary["Forgotten"] = new PdfInteger(1);
            SetTitle(update);
        });

        Encoding.Latin1.GetString(updated).Should().NotContain("/Forgotten");
    }

    [Fact]
    public void AnObjectInsideAnother_CannotBeNamed()
    {
        using var update = PdfIncrementalUpdate.Open(new MemoryStream(Sample(crossReferenceStream: false)));

        var act = () => update.Include(new PdfDictionary());

        act.Should().Throw<CannotAppendException>().Which.Reason.Should().Be(CannotAppendReason.Damaged);
    }

    [Fact]
    public void TheFirstIdentifierStays_AndTheSecondChanges()
    {
        var once = Update(Sample(crossReferenceStream: false), SetTitle);
        var twice = Update(once, SetTitle);

        var before = LastId(once);
        var after = LastId(twice);

        after.First.Should().Be(before.First);
        after.Second.Should().NotBe(before.Second);
    }

    [Fact]
    public void AProtectedFile_IsRefused()
    {
        using var document = PdfDocument.Open(Sample(crossReferenceStream: false));
        var encrypted = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "test-only" });

        var act = () => PdfIncrementalUpdate.Open(new MemoryStream(encrypted));

        act.Should().Throw<CannotAppendException>().Which.Reason.Should().Be(CannotAppendReason.Encrypted);
    }

    [Fact]
    public void AFileWithBytesBeforeItsHeader_IsRefused()
    {
        byte[] shifted = [.. "junk\n"u8, .. Sample(crossReferenceStream: false)];

        var act = () => PdfIncrementalUpdate.Open(new MemoryStream(shifted));

        act.Should().Throw<CannotAppendException>().Which.Reason.Should().Be(CannotAppendReason.Damaged);
    }

    [Fact]
    public void AFileWithAWrongStartXRef_IsRefused()
    {
        var text = Encoding.Latin1.GetString(Sample(crossReferenceStream: false));
        var damaged = Encoding.Latin1.GetBytes(Regex.Replace(text, @"startxref\n\d+", "startxref\n7"));

        var act = () => PdfIncrementalUpdate.Open(new MemoryStream(damaged));

        act.Should().Throw<CannotAppendException>().Which.Reason.Should().Be(CannotAppendReason.Damaged);
    }

    [Fact]
    public void AHybridFile_IsAddedToWithATable()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "generated-regressions", "hybrid-xrefstm-revision-probe.pdf");
        path.Should().NotBeNull("the fixture is checked in");
        var original = File.ReadAllBytes(path!);

        var updated = Update(original, SetTitle);

        updated.AsSpan(0, original.Length).SequenceEqual(original).Should().BeTrue();
        var added = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);
        added.Should().Contain("trailer").And.NotContain("/XRefStm", "that entry is about the older section");
        using var reopened = PdfDocument.Open(updated);
        reopened.GetPage(1).Height.Should().Be(350, "the older sections are still followed through /Prev");
        reopened.Catalog.GetString("ExciseTitle").Should().Be("added");
    }

    /// <summary>One blank page: written by Excise with a cross-reference stream, or by hand with a table.</summary>
    internal static byte[] Sample(bool crossReferenceStream)
    {
        if (crossReferenceStream)
        {
            using var document = PdfDocument.CreateNew();
            document.Pages.AddBlank();
            return document.SaveToBytes();
        }

        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ];
        var file = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var section = file.Length;
        file.Append("xref\n0 4\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            file.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{section}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(file.ToString());
    }

    private static void SetTitle(PdfIncrementalUpdate update)
    {
        update.Document.Catalog.SetString("ExciseTitle", "added");
        update.Include(update.Document.Catalog);
    }

    private static byte[] Update(byte[] original, Action<PdfIncrementalUpdate> change)
    {
        using var update = PdfIncrementalUpdate.Open(new MemoryStream(original));
        change(update);
        using var result = new MemoryStream();
        update.WriteTo(result).Should().Be(original.Length);
        return result.ToArray();
    }

    private static long LastStartXRef(byte[] file) =>
        long.Parse(Regex.Matches(Encoding.Latin1.GetString(file), @"startxref\s+(\d+)")[^1].Groups[1].Value,
            CultureInfo.InvariantCulture);

    private static (string First, string Second) LastId(byte[] file)
    {
        var match = Regex.Matches(Encoding.Latin1.GetString(file), @"/ID \[<([0-9A-Fa-f]+)> ?<([0-9A-Fa-f]+)>\]")[^1];
        return (match.Groups[1].Value, match.Groups[2].Value);
    }
}
