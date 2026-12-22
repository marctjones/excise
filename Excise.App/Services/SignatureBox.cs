using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Writing;
using Excise.Rendering.Fonts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Excise.App.Services;

/// <summary>What a certificate signature shows on the page (#2557).</summary>
internal enum SignatureShows { NameAndDate, PictureNameAndDate, Nothing }

/// <summary>
/// The box of a certificate signature (#2557): who signed and when, the reason and place when given, and
/// a signature picture beside them when wanted. It fits any size, with the lines broken to suit.
/// </summary>
/// <remarks>
/// A line the standard PDF fonts cannot write, such as a Greek name, is drawn as outlines
/// (<see cref="TextOutline"/>). It looks the same; the name as text is in the signature itself.
/// </remarks>
internal sealed class SignatureBox
{
    /// <summary>Smaller text than this, in points, is hard to read in print.</summary>
    internal const double ReadableTextSize = 5;

    // All in text sizes.
    private const double LineHeight = 1.25;
    private const double Margin = 0.4;
    private const double Gap = 0.7;
    private const double PictureHeight = 4.5;
    private const double PictureWidth = 14;

    /// <summary>How long a line may be, in letters, in a box of the usual proportions.</summary>
    private const int UsualLineLength = 44;

    private static readonly int[] LineLengths = [int.MaxValue, 64, UsualLineLength, 30, 20];
    private static readonly PdfFont Font = PdfFont.Helvetica(1);

    private readonly IReadOnlyList<string> _texts;
    private readonly DecodedStampImage? _picture;
    private readonly Dictionary<int, Layout> _layouts = [];

    public SignatureBox(string signer, DateTimeOffset time, string? reason, string? location, DecodedStampImage? picture)
    {
        _texts = new[]
        {
            $"Digitally signed by {signer}",
            string.Create(CultureInfo.InvariantCulture, $"Date: {time:yyyy-MM-dd HH:mm zzz}"),
            string.IsNullOrWhiteSpace(reason) ? null : $"Reason: {reason.Trim()}",
            string.IsNullOrWhiteSpace(location) ? null : $"Location: {location.Trim()}",
        }.OfType<string>().ToList();
        _picture = picture;
    }

    /// <summary>The box's size, in points, for text of a size.</summary>
    public (double Width, double Height) SizeFor(double textSize)
    {
        var layout = For(UsualLineLength);
        return (layout.Width * textSize, layout.Height * textSize);
    }

    /// <summary>How large the text is in a box of this size, as the reader sees it.</summary>
    public double TextSizeIn(double width, double height) => Best(width, height).TextSize;

    /// <summary>The appearance stream (ISO 32000-2 §12.5.5) for a box of this size.</summary>
    public PdfStream Draw(PdfDocument document, double width, double height)
    {
        var (layout, size) = Best(width, height);
        var content = new StringBuilder();
        var resources = new PdfDictionary
        {
            ["Font"] = new PdfDictionary { ["Helv"] = document.AddIndirectObject(Font.CreateFontDictionary()) },
        };

        var left = Margin * size;
        if (_picture is { } picture)
        {
            resources["XObject"] = new PdfDictionary
            {
                ["Pic"] = PdfImageXObject.AddRgb(document, picture.Rgb, picture.Width, picture.Height, picture.Alpha),
            };
            var (w, h) = (layout.PictureWidth * size, layout.PictureWidth * size * picture.Height / picture.Width);
            content.Append(CultureInfo.InvariantCulture, $"q {Num(w)} 0 0 {Num(h)} {Num(left)} {Num((height - h) / 2)} cm /Pic Do Q\n");
            left += w + Gap * size;
        }

        // The middle of a line's letters is about a third of their size above the baseline.
        var y = height / 2 + ((layout.Lines.Count - 1) / 2.0 * LineHeight - 0.35) * size;
        content.Append("0 g\n");
        foreach (var line in layout.Lines)
        {
            if (line.Outline is { } outline)
            {
                var scale = size / TextOutline.UnitsPerEm;
                content.Append(CultureInfo.InvariantCulture,
                    $"q {scale.ToString("0.########", CultureInfo.InvariantCulture)} 0 0 {scale.ToString("0.########", CultureInfo.InvariantCulture)} {Num(left)} {Num(y)} cm\n{outline.Operators}f Q\n");
            }
            else
            {
                content.Append(CultureInfo.InvariantCulture,
                    $"BT /Helv {Num(size)} Tf {Num(left)} {Num(y)} Td {Font.EncodeString(line.Text)} Tj ET\n");
            }
            y -= LineHeight * size;
        }

        var appearance = PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(content.ToString()));
        appearance.SetName("Type", "XObject");
        appearance.SetName("Subtype", "Form");
        appearance["BBox"] = PdfArray.FromRectangle(0, 0, width, height);
        appearance["Resources"] = resources;
        return appearance;
    }

    /// <summary>The box as the page renderer draws it, from a page of its own.</summary>
    public IImage Preview()
    {
        var (width, height) = SizeFor(24);
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(width, height);
        document.AddStampAnnotation(1, new PdfRectangle(0, 0, width, height), Draw(document, width, height), "Signature");
        return SignaturePictures.ToPreview(document.GetPage(1));
    }

    /// <summary>The way to break the lines that gives the largest text; of equals, the longest lines.</summary>
    private (Layout Layout, double TextSize) Best(double width, double height) => LineLengths
        .Select(length => For(length))
        .Select(layout => (layout, Math.Min(width / layout.Width, height / layout.Height)))
        .MaxBy(fit => fit.Item2);

    private Layout For(int lineLength)
    {
        if (_layouts.TryGetValue(lineLength, out var known))
            return known;

        var lines = _texts.SelectMany(text => Break(text, lineLength)).Select(Line.Of).OfType<Line>().ToList();
        var height = lines.Count * LineHeight;
        var width = lines.Count == 0 ? 0 : lines.Max(l => l.Width);
        var pictureWidth = 0.0;
        if (_picture is { } picture)
        {
            height = Math.Max(height, PictureHeight);
            pictureWidth = Math.Min(height * picture.Width / picture.Height, PictureWidth);
            width += pictureWidth + Gap;
        }
        return _layouts[lineLength] = new Layout(lines, width + 2 * Margin, height + 2 * Margin, pictureWidth);
    }

    /// <summary>Broken at spaces only: a word longer than a line keeps one to itself.</summary>
    private static IEnumerable<string> Break(string text, int lineLength)
    {
        var line = string.Empty;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > lineLength)
            {
                yield return line;
                line = string.Empty;
            }
            line = line.Length == 0 ? word : $"{line} {word}";
        }
        if (line.Length > 0)
            yield return line;
    }

    private static string Num(double value) => PdfNumberFormatter.Format(value);

    private sealed record Layout(IReadOnlyList<Line> Lines, double Width, double Height, double PictureWidth);

    /// <param name="Width">In text sizes.</param>
    private sealed record Line(string Text, TextOutline? Outline, double Width)
    {
        internal static Line? Of(string text)
        {
            if (Font.CanEncodeFully(text))
                return new Line(text, null, Font.MeasureWidth(text));
            if (TextOutline.Of(text) is { } outline)
                return new Line(text, outline, outline.Width);
            // No font on this computer has some letter: leave it out, never write another in its place.
            var known = string.Concat(text.EnumerateRunes().Select(r => r.ToString()).Where(Font.CanEncodeFully)).Trim();
            return known.Length == 0 ? null : new Line(known, null, Font.MeasureWidth(known));
        }
    }
}
