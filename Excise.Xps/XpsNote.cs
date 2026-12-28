using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Xps;

/// <summary>A box that says what could not be shown, in the place where it would be.</summary>
internal static class XpsNote
{
    private const double MaxSize = 16, MinSize = 4;

    /// <summary>The width of Helvetica's letters is about half their size.</summary>
    private const double LetterWidth = 0.52;

    public static void Draw(XpsCanvas canvas, PdfDocument document, XpsBounds box, string text)
    {
        canvas.Save();
        var line = Math.Min(box.Width, box.Height) / 200;
        canvas.Write("w", line);
        canvas.Write("G", 0.6);
        canvas.Write("g", 0.93);
        canvas.Path(XpsGeometry.Rectangle(box.Grow(-line)).Filled);
        canvas.Write("B");

        // The size at which the text fits the box, in lines of whole words.
        var size = MaxSize;
        var lines = Wrap(text, box.Width * 0.9 / (size * LetterWidth));
        while (size > MinSize && (lines.Count * size * 1.2 > box.Height * 0.9 || lines.Max(l => l.Length) * size * LetterWidth > box.Width * 0.95))
        {
            size -= 1;
            lines = Wrap(text, box.Width * 0.9 / (size * LetterWidth));
        }
        if (lines.Count * size * 1.2 <= box.Height)
        {
            var name = HelveticaName(canvas, document);
            canvas.Write("g", 0.25);
            var y = box.Top + (box.Height - lines.Count * size * 1.2) / 2 + size;
            foreach (var words in lines)
            {
                canvas.WriteRaw($"BT {name} {XpsCanvas.Text(size)} Tf");
                canvas.Write("Tm", 1, 0, 0, -1, box.Left + (box.Width - words.Length * size * LetterWidth) / 2, y);
                canvas.WriteRaw($"<{Convert.ToHexString(Encoding.Latin1.GetBytes(words))}> Tj ET");
                y += size * 1.2;
            }
        }
        canvas.Restore();
    }

    /// <summary>The name of a standard Helvetica on <paramref name="canvas"/>.</summary>
    public static string HelveticaName(XpsCanvas canvas, PdfDocument document)
    {
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", "Helvetica");
        font.SetName("Encoding", "WinAnsiEncoding");
        return canvas.Name("Font", document.AddIndirectObject(font));
    }

    private static List<string> Wrap(string text, double letters)
    {
        var lines = new List<string> { "" };
        foreach (var word in text.Split(' '))
        {
            if (lines[^1].Length == 0)
                lines[^1] = word;
            else if (lines[^1].Length + 1 + word.Length <= letters)
                lines[^1] += " " + word;
            else
                lines.Add(word);
        }
        return lines;
    }
}
