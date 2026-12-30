using static Excise.TestSupport.PdfPieces;

namespace Excise.TestSupport;

/// <summary>Pages with what a page can use to hide things: masks, layers, transparency, an image and a form.</summary>
internal static class HiddenPageFixtures
{
    internal static byte[] Pdf(string content, byte[]? form = null, string page = "") => Pages(1, content, page.TrimEnd('\0'), form);

    internal static byte[] Pages(int count, string content, string page = "", byte[]? form = null, string catalog = "",
        string layer = "", string properties = "", string font = "null")
    {
        const int first = 10;
        var objects = new List<byte[]>
        {
            Obj($"<< /Type /Catalog /Pages 2 0 R {catalog} >>"),
            Obj($"<< /Type /Pages /Count {count} /Kids [{string.Concat(Enumerable.Range(0, count).Select(i => $"{first + 2 * i} 0 R "))}] >>"),
            Obj("<< /Type /ExtGState /ca 0 /CA 0 >>"),
            Obj("<< /Type /ExtGState /ca 0.5 >>"),
            Obj(HelveticaFont),
            Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", "x"),
            Stream("/Type /XObject /Subtype /Image /Width 8 /Height 1 /BitsPerComponent 1 /ImageMask true", "x"),
            form ?? Obj("null"),
            Obj($"<< /Type /OCG /Name (Draft notes) {layer} >>"),
        };
        for (var i = 0; i < count; i++)
        {
            objects.Add(Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] {page} /Contents {first + 2 * i + 1} 0 R /Resources << " +
                $"/Font << /F1 5 0 R /T3 {font} >> {(font == "null" ? "" : "/Pattern << /P 8 0 R >>")} /XObject << /Im0 6 0 R /Masked 7 0 R /Fm 8 0 R >> /Properties << /L 9 0 R {properties} >> " +
                $"/ExtGState << /Clear 3 0 R /Half 4 0 R /Mult << /BM /Multiply >> {(font == "null" ? "" : "/Masked << /SMask << /S /Luminosity /G 8 0 R >> >>")} >> " +
                "/ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 0.8 0.1] /N 1 >>] >> >> >>"));
            objects.Add(Stream("", content.Replace("{page}", (i + 1).ToString())));
        }
        return Build([.. objects]);
    }
}
