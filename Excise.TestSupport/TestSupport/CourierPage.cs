namespace Excise.TestSupport;

/// <summary>One page of Courier, or the objects of any other PDF.</summary>
internal static class CourierPage
{
    internal static byte[] PdfOf(string content)
    {
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            $"<</Length {content.Length}>>\nstream\n{content}\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Courier>>",
        ];
        return PdfOf(objects);
    }

    internal static byte[] PdfOf(string[] objects)
    {
        return RawPdf.FromObjects(objects);
    }
}
