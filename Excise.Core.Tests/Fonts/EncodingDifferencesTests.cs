using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.Redaction.Fonts;
using Excise.Redaction;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>One reader for a font's changed letters, which follows references (#2901).</summary>
public class EncodingDifferencesTests
{
    [Fact]
    public void NamesCountUpFromTheLastCode_AlsoBehindReferences()
    {
        using var document = PdfDocument.CreateNew();
        var name = document.AddIndirectObject(new PdfName("b"));
        var encoding = Encoding(new PdfInteger(65), new PdfName("a"), name, document.AddIndirectObject(new PdfInteger(90)), new PdfName("z"));

        var differences = EncodingDifferences.Read(document.Resolve, encoding);

        differences.IsDamaged.Should().BeFalse();
        differences.Entries.Select(e => (e.Code, e.Name)).Should().Equal((65, "a"), (66, "b"), (90, "z"));
        differences.Entries[1].Item.Should().BeSameAs(name, "an editor writes back what stood there");
    }

    [Fact]
    public void ADamagedArray_IsReadAsFarAsPossible_ButNotEdited()
    {
        using var document = PdfDocument.CreateNew();
        var encoding = Encoding(new PdfName("first"), new PdfInteger(65), PdfNull.Instance, new PdfName("a"));

        var differences = EncodingDifferences.Read(document.Resolve, encoding);

        differences.IsDamaged.Should().BeTrue();
        differences.Entries.Select(e => (e.Code, e.Name)).Should().Equal((0, "first"), (65, "a"));
        FontGlyphDifferencesEditor.EditDifferences(document, encoding, [65], [65], out var refusal).Should().BeNull();
        refusal.Should().NotBeNull();
    }

    [Fact]
    public void AnEncodingWithoutDifferences_HasNoEntries()
    {
        using var document = PdfDocument.CreateNew();

        var differences = EncodingDifferences.Read(document.Resolve, new PdfDictionary());

        differences.IsDamaged.Should().BeFalse();
        differences.Entries.Should().BeEmpty();
    }

    private static PdfDictionary Encoding(params PdfObject[] items) => new() { ["Differences"] = new PdfArray(items) };
}
