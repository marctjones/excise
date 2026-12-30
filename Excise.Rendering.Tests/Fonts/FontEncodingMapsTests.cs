using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Fonts;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

public class FontEncodingMapsTests
{
    [Fact]
    public void ADifferencesNameBehindAReference_IsDrawn_LikeOneThatIsWrittenThere()
    {
        // #2901: a Type 3 font finds the procedure to draw by this name. The entry was passed over, and the names
        // after it moved up by one code.
        using var document = PdfDocument.CreateNew();
        var font = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type3"),
            ["Encoding"] = new PdfDictionary
            {
                ["Differences"] = new PdfArray(new PdfInteger(65), document.AddIndirectObject(new PdfName("one")), new PdfName("two")),
            },
        };

        var maps = FontEncodingMaps.Build(document, PdfFontResolver.Resolve("F", font, document));

        maps.CodeToGlyphName![65].Should().Be("one");
        maps.CodeToGlyphName[66].Should().Be("two");
        maps.CodeToUnicode![65].Should().Be('1');
    }
}
