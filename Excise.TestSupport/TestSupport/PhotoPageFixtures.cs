using System.Globalization;
using System.Text;

namespace Excise.TestSupport;

/// <summary>One 612 x 792 page with inline 16 x 16 RGB pictures on it (#2615).</summary>
public static class PhotoPageFixtures
{
    public enum Picture
    {
        /// <summary>Every shade from dark to light, all of them red.</summary>
        Photo,

        /// <summary>A few dark strokes on white.</summary>
        OnPaper,
    }

    /// <summary>Content that draws <paramref name="picture"/> with its lower left corner at x, y.</summary>
    public static string Draw(Picture picture, double x, double y, double width, double height)
    {
        var hex = new StringBuilder();
        for (var i = 0; i < 256; i++)
            hex.Append(picture == Picture.Photo ? $"{i:X2}2020" : i % 16 == 5 ? "202020" : "FFFFFF");
        return string.Create(CultureInfo.InvariantCulture, $"q {width} 0 0 {height} {x} {y} cm\n")
            + $"BI /W 16 /H 16 /BPC 8 /CS /RGB /F /AHx ID {hex}> EI Q\n";
    }

    public static byte[] Build(string content)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
