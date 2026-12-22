using System.Globalization;
using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Writing;

namespace Excise.Core.Document;

/// <summary>What fills in a form that has no fields (#2588).</summary>
internal enum PdfQuickMark { Check, Cross, Dot, Date }

/// <summary>
/// Quick marks (#2588): Stamp annotations (ISO 32000-2 §12.5.6.12) drawn as lines or text, in black.
/// </summary>
internal static class PdfQuickMarks
{
    // The date's line height and side margin, in font sizes.
    private const double LineHeight = 1.2;
    private const double SideMargin = 0.05;

    /// <summary>Width over height, as seen: square, except the date, which is as wide as its text.</summary>
    internal static double Aspect(PdfQuickMark mark, string label) => mark == PdfQuickMark.Date
        ? (PdfFont.Helvetica(1).MeasureWidth(label) + 2 * SideMargin) / LineHeight
        : 1;

    /// <summary>
    /// Add a mark filling <paramref name="rect"/>, upright as the page is seen. No author is written.
    /// </summary>
    /// <param name="label">What a screen reader says (<c>/Contents</c>); for a date, the text drawn.</param>
    internal static PdfAnnotation AddQuickMark(
        this PdfDocument document, int pageNumber, PdfRectangle rect, PdfQuickMark mark, string label)
    {
        var rotation = document.GetPage(pageNumber).Rotation;
        var box = rect.Normalize();
        var (width, height) = rotation is 90 or 270 ? (box.Height, box.Width) : (box.Width, box.Height);

        var appearance = new PdfStream(Encoding.ASCII.GetBytes(mark == PdfQuickMark.Date
            ? DateContent(label, height)
            : ShapeContent(mark, width, height)));
        appearance.SetName("Type", "XObject");
        appearance.SetName("Subtype", "Form");
        appearance["BBox"] = PdfArray.FromRectangle(0, 0, width, height);
        if (mark == PdfQuickMark.Date)
        {
            var fonts = new PdfDictionary { ["Helv"] = document.AddIndirectObject(PdfFont.Helvetica(1).CreateFontDictionary()) };
            appearance["Resources"] = new PdfDictionary { ["Font"] = fonts };
        }

        var annotation = document.AddStampAnnotation(pageNumber, box, appearance, label);
        PdfSignaturePictures.KeepUpright(document, annotation, rotation);
        return annotation;
    }

    private static string ShapeContent(PdfQuickMark mark, double width, double height)
    {
        // Drawn in a unit square, scaled to the box. J 1 j 1: round ends and joins.
        var shape = mark switch
        {
            PdfQuickMark.Check => "0.12 w 1 J 1 j 0.12 0.48 m 0.38 0.16 l 0.88 0.86 l S",
            PdfQuickMark.Cross => "0.12 w 1 J 0.15 0.15 m 0.85 0.85 l S 0.15 0.85 m 0.85 0.15 l S",
            PdfQuickMark.Dot => "0.8 0.5 m 0.8 0.6657 0.6657 0.8 0.5 0.8 c 0.3343 0.8 0.2 0.6657 0.2 0.5 c "
                + "0.2 0.3343 0.3343 0.2 0.5 0.2 c 0.6657 0.2 0.8 0.3343 0.8 0.5 c f",
            _ => throw new ArgumentOutOfRangeException(nameof(mark)),
        };
        return string.Create(CultureInfo.InvariantCulture, $"0 G 0 g {Num(width)} 0 0 {Num(height)} 0 0 cm {shape}\n");
    }

    private static string DateContent(string text, double height)
    {
        var font = PdfFont.Helvetica(height / LineHeight);
        return string.Create(CultureInfo.InvariantCulture,
            $"BT 0 g /Helv {Num(font.Size)} Tf {Num(font.Size * SideMargin)} {Num(font.Size * 0.26)} Td {font.EncodeString(text)} Tj ET\n");
    }

    private static string Num(double value) => PdfNumberFormatter.Format(value);
}
