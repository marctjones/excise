using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>
/// A field rectangle suggested by <see cref="PdfFormAutoDetector"/>. The
/// caller decides whether to materialize it as an actual field via
/// <see cref="AcroFormAuthoring"/>.
/// </summary>
public sealed record SuggestedField(
    PdfFieldType FieldType,
    PdfRectangle Rect,
    int PageNumber,
    string SuggestedName,
    string Reason);

/// <summary>
/// Heuristic detector for likely form-field locations in a PDF page that
/// doesn't yet have an AcroForm. Scans the page content stream for shapes
/// that conventionally indicate fillable areas:
///
///   • Long, thin horizontal strokes  → text field above the line
///   • Small rectangle outlines       → checkbox
///
/// This is the equivalent of Acrobat's "Prepare Form" auto-detection and
/// is intentionally pragmatic, not exhaustive — it should hit the common
/// case (Word-exported forms with underline placeholders) and miss
/// gracefully on layouts it doesn't understand. The user is expected to
/// review and adjust the suggestions before committing.
/// The source lives with the content engine while its established document
/// namespace remains unchanged for public API compatibility.
/// </summary>
public static class PdfFormAutoDetector
{
    private const double MinTextFieldLineLength = 50.0;   // pt — anything shorter is probably decoration
    private const double MaxTextFieldLineHeight = 2.0;    // pt — visually a thin line, not a box
    private const double TextFieldHeightAboveLine = 16.0; // pt — typed-in text height
    private const double MinCheckboxSize = 6.0;
    private const double MaxCheckboxSize = 24.0;
    private const double CheckboxAspectTolerance = 0.4;   // 0 = exact square; 0.4 = pretty loose

    /// <summary>
    /// Scan one page. Returns suggested fields in stream order, with the page's <see cref="PdfPage.PageNumber"/>.
    /// </summary>
    public static IReadOnlyList<SuggestedField> ScanPage(PdfPage page)
    {
        int pageNumber = page.PageNumber;
        var ops = page.GetContentStream().Operators;
        if (ops.Count == 0) return Array.Empty<SuggestedField>();

        var suggestions = new List<SuggestedField>();
        int textCounter = 1;
        int checkCounter = 1;

        // Path state (we only need a tiny subset for the heuristic).
        double curX = 0, curY = 0;
        double startX = 0, startY = 0;
        bool isSimpleLine = false;
        var rectPath = new List<(double x, double y, double w, double h)>();
        bool hasNonLineOp = false;

        void ResetPath()
        {
            isSimpleLine = false;
            hasNonLineOp = false;
            rectPath.Clear();
        }

        foreach (var op in ops)
        {
            switch (op.Name)
            {
                case "m":
                    if (op.Operands.Count >= 2)
                    {
                        startX = curX = op.GetNumber(0);
                        startY = curY = op.GetNumber(1);
                        isSimpleLine = true;
                        hasNonLineOp = false;
                        rectPath.Clear();
                    }
                    break;
                case "l":
                    if (op.Operands.Count >= 2)
                    {
                        // After more than one segment, this is no longer a
                        // single horizontal line — disqualify.
                        if (curX != startX || curY != startY)
                        {
                            // already had a previous l — multi-segment path
                            isSimpleLine = false;
                        }
                        curX = op.GetNumber(0);
                        curY = op.GetNumber(1);
                    }
                    break;
                case "re":
                    if (op.Operands.Count >= 4)
                    {
                        rectPath.Add((
                            op.GetNumber(0),
                            op.GetNumber(1),
                            op.GetNumber(2),
                            op.GetNumber(3)));
                    }
                    break;
                case "c":
                case "v":
                case "y":
                case "h":
                    hasNonLineOp = true;
                    break;

                case "S":
                case "s":
                    // Stroke-only paint — what underline/outline glyphs use.
                    var ctm = op.GraphicsTransform!.Value;
                    if (rectPath.Count == 1 && !hasNonLineOp && !isSimpleLine)
                    {
                        var (x, y, w, h) = rectPath[0];
                        if (SuggestCheckBox(new PdfRectangle(x, y, x + w, y + h), ctm, pageNumber, checkCounter) is { } checkBox)
                        {
                            suggestions.Add(checkBox);
                            checkCounter++;
                        }
                    }
                    else if (isSimpleLine && !hasNonLineOp && rectPath.Count == 0 &&
                        SuggestTextField(startX, startY, curX, curY, ctm, pageNumber, textCounter) is { } textField)
                    {
                        suggestions.Add(textField);
                        textCounter++;
                    }
                    ResetPath();
                    break;

                case "f":
                case "F":
                case "f*":
                case "B":
                case "B*":
                case "b":
                case "b*":
                case "n":
                    // Filled or no-op paths aren't form-field placeholders;
                    // they'd be opaque and cover content.
                    ResetPath();
                    break;
            }
        }

        return suggestions;
    }

    /// <summary>Convenience: scan every page.</summary>
    public static IReadOnlyList<SuggestedField> Scan(PdfDocument doc)
    {
        var all = new List<SuggestedField>();
        for (int p = 1; p <= doc.PageCount; p++)
            all.AddRange(ScanPage(doc.GetPage(p)));
        return all;
    }

    /// <summary>
    /// Apply <paramref name="suggestions"/> to <paramref name="document"/>,
    /// materialising each as a real form field via <see cref="AcroFormAuthoring"/>.
    /// Returns the count of fields actually created.
    /// </summary>
    public static int Apply(PdfDocument document, IEnumerable<SuggestedField> suggestions)
    {
        int count = 0;
        foreach (var s in suggestions)
        {
            try
            {
                _ = s.FieldType switch
                {
                    PdfFieldType.Text => document.AddTextField(s.PageNumber, s.Rect, s.SuggestedName),
                    PdfFieldType.Button => document.AddCheckBox(s.PageNumber, s.Rect, s.SuggestedName),
                    _ => throw new NotSupportedException($"Auto-detect doesn't materialise {s.FieldType}."),
                };
                count++;
            }
            catch (ArgumentException)
            {
                // Duplicate names or bad rects — skip and keep going.
            }
        }
        return count;
    }

    /// <summary>A checkbox where one rectangle was outlined, or null when it isn't a small square.</summary>
    private static SuggestedField? SuggestCheckBox(PdfRectangle outline, ContentTransform ctm, int pageNumber, int number)
    {
        var box = ctm.TransformBounds(outline);
        if (!LooksLikeCheckbox(box))
            return null;
        return new SuggestedField(
            PdfFieldType.Button,
            box,
            pageNumber,
            SuggestedName: $"Checkbox{number}",
            Reason: $"square outline {box.Width:0.#}x{box.Height:0.#}pt");
    }

    /// <summary>A text field just above one drawn line, or null when the line is short or not level.</summary>
    private static SuggestedField? SuggestTextField(
        double startX, double startY, double endX, double endY, ContentTransform ctm, int pageNumber, int number)
    {
        var (a, b) = ctm.TransformPoint(startX, startY);
        var (c, d) = ctm.TransformPoint(endX, endY);
        double minX = Math.Min(a, c), maxX = Math.Max(a, c);
        double minY = Math.Min(b, d), maxY = Math.Max(b, d);
        double length = maxX - minX;
        if (!(length >= MinTextFieldLineLength && maxY - minY <= MaxTextFieldLineHeight))
            return null;

        return new SuggestedField(
            PdfFieldType.Text,
            new PdfRectangle(
                Left: minX,
                Bottom: maxY + 1,
                Right: maxX,
                Top: maxY + 1 + TextFieldHeightAboveLine),
            pageNumber,
            SuggestedName: $"Text{number}",
            Reason: $"underline {length:0.#}pt long");
    }

    private static bool LooksLikeCheckbox(PdfRectangle r)
    {
        var w = r.Width;
        var h = r.Height;
        if (w < MinCheckboxSize || h < MinCheckboxSize) return false;
        if (w > MaxCheckboxSize || h > MaxCheckboxSize) return false;
        if (w == 0 || h == 0) return false;
        var aspect = Math.Abs(w / h - 1.0);
        return aspect <= CheckboxAspectTolerance;
    }
}
