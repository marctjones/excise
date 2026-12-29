using System.Linq;
using System.Text;

namespace Excise.TestSupport;

/// <summary>A made-up scan with invisible searchable text, whose picture can have the word "Holloway" blacked out.</summary>
public static class BlackedOutScanPdf
{
    private const int Width = 400, Height = 300;

    /// <summary>A gray picture of one pixel a point, in which every letter is a thin stroke, under six lines of text.</summary>
    public static byte[] Build(int rotation, bool withBox)
    {
        var gray = Enumerable.Repeat((char)250, Width * Height).ToArray();
        var content = new StringBuilder($"q {Width} 0 0 {Height} 0 0 cm /Im0 Do Q\nBT /F1 10 Tf 3 Tr\n");
        for (var line = 0; line < 6; line++)
        {
            var x = 20;
            var y = 260 - line * 30;
            foreach (var word in "Left at noon for Margaret Holloway on Monday".Split(' '))
            {
                var width = word.Length * 6;
                content.Append($"1 0 0 1 {x} {y} Tm ({word}) Tj\n");
                for (var stroke = x + 1; stroke < x + width; stroke += 4)
                    Paint(stroke, y, stroke + 1, y + 7, 20);
                if (withBox && line == 2 && word == "Holloway")
                    Paint(x - 1, y - 3, x + width + 2, y + 9, 5);
                x += width + 5;
            }
        }
        content.Append("ET\n");
        return RawPdf.FromObjects(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Rotate {rotation} "
                + "/Resources << /Font << /F1 5 0 R >> /XObject << /Im0 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
            $"<< /Type /XObject /Subtype /Image /Width {Width} /Height {Height} /ColorSpace /DeviceGray /BitsPerComponent 8 "
                + $"/Length {gray.Length} >>\nstream\n{new string(gray)}\nendstream",
        ]);

        void Paint(int left, int bottom, int right, int top, int shade)
        {
            for (var row = Height - top; row < Height - bottom; row++)
                for (var x = left; x < right; x++)
                    gray[row * Width + x] = (char)shade;
        }
    }
}
