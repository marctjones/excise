using System.Text;
namespace Excise.Core.Xfa;

/// <summary>A placed run inside a laid-out line; <see cref="X"/> is the offset from the line start.</summary>
internal readonly record struct XfaPlacedRun(string Text, XfaFontSpec Font, double X, double Width);

/// <summary>One laid-out line of text.</summary>
internal sealed record XfaTextLine(IReadOnlyList<XfaPlacedRun> Runs, double Width, double Height, double Descent, string HAlign, bool FirstOfParagraph);

/// <summary>
/// A laid-out block of text with its total height, and the height a box takes that grows to fit it
/// (<see cref="XfaFontSpec.Extent"/>).
/// </summary>
internal sealed record XfaTextBlock(IReadOnlyList<XfaTextLine> Lines, double Height, double Width, double GrownHeight)
{
    public static readonly XfaTextBlock Empty = new(Array.Empty<XfaTextLine>(), 0, 0, 0);

    /// <summary>The same lines with their text set at <paramref name="scale"/> of its width.</summary>
    public XfaTextBlock Narrowed(double scale) => this with
    {
        Width = Width * scale,
        Lines = Lines.Select(line => line with
        {
            Width = line.Width * scale,
            Runs = line.Runs.Select(run => run with
            {
                Font = run.Font with { HorizontalScale = run.Font.HorizontalScale * scale },
                X = run.X * scale,
                Width = run.Width * scale,
            }).ToArray(),
        }).ToArray(),
    };
}

/// <summary>
/// Word-wrapped text layout with base-14 metrics, shared by measurement and
/// emission so the two can never disagree about where a line breaks.
/// </summary>
internal static class XfaText
{
    /// <summary>
    /// How far a word may overhang the line, in ems. Forms size a box to its text, and miss by a little:
    /// IMM 1344's "*Language preference for correspondence" is 0.1pt wider than its caption, whose reserve
    /// holds one line, so wrapping it hid its first half (#1824); Ontario's "a fixed length of time ending
    /// on:" is 0.4pt wider; Kug 101's box for "4." is 0.3pt too narrow for the dot.
    /// </summary>
    private const double WrapTolerance = 0.05;

    /// <summary>Plain text as paragraphs of one run each (hard breaks kept).</summary>
    public static List<XfaParagraph> PlainParagraphs(string? text, XfaFontSpec font)
    {
        var result = new List<XfaParagraph>();
        if (string.IsNullOrEmpty(text))
            return result;
        // Designer writes paragraph breaks in plain text as U+2029.
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Replace('\u2029', '\n').Replace('\u2028', '\n').Replace('\u000B', '\n').Replace('\u0085', '\n');
        foreach (var line in normalized.Split('\n'))
        {
            var runs = line.Length == 0
                ? (IReadOnlyList<XfaTextRun>)Array.Empty<XfaTextRun>()
                : new[] { new XfaTextRun(line.Replace('\t', ' '), font) };
            result.Add(new XfaParagraph(runs, null, 0, 0));
        }
        return result;
    }

    public static double Measure(string text, XfaFontSpec font)
        => font.Width(text);

    /// <summary>
    /// Lay out <paramref name="paragraphs"/> in <paramref name="maxWidth"/>
    /// points. <paramref name="wrap"/> false keeps each paragraph on one line.
    /// </summary>
    public static XfaTextBlock Layout(
        IReadOnlyList<XfaParagraph> paragraphs,
        double maxWidth,
        bool wrap,
        XfaParaSpec para,
        XfaFontSpec baseFont,
        XfaBudget budget)
    {
        if (paragraphs.Count == 0)
            return XfaTextBlock.Empty;

        var lines = new List<XfaTextLine>();
        double height = para.SpaceAbove;
        double widest = 0;
        double firstExtent = 0;
        double available = maxWidth - para.MarginLeft - para.MarginRight;

        foreach (var paragraph in paragraphs)
        {
            budget.Tick();
            height += paragraph.SpaceBefore;
            var align = paragraph.HAlign ?? para.HAlign;
            var runs = new List<XfaPlacedRun>();
            // Line starts, from the container's own left margin. A hanging first line that would begin
            // left of the box moves right, and the lines under it with it: Adobe's cached positions
            // start such lines at the box edge (Kug 101), and pdf.js pads the same way (#2627).
            double hanging = (paragraph.MarginLeft ?? para.MarginLeft) - para.MarginLeft;
            double indent = paragraph.TextIndent ?? para.TextIndent;
            hanging += Math.Max(0, -(para.MarginLeft + hanging + indent));
            double x = hanging + indent;
            double maxSize = 0;
            double extent = 0;
            double descent = 0;
            bool first = true;

            void EndLine()
            {
                var size = maxSize > 0 ? maxSize : baseFont.Size;
                if (lines.Count == 0)
                    firstExtent = Math.Max(0, (maxSize > 0 ? extent : baseFont.Extent) - size);
                // The block's first line is as high as its font; only the lines after it take the line
                // height. Designer's cached positions show it at every alignment.
                var lineHeight = lines.Count == 0 ? size : para.LineHeight ?? size * 1.2;
                // Trailing spaces do not count toward alignment.
                var trimmed = TrimTrailingSpace(runs);
                double width = trimmed.Count == 0 ? 0 : trimmed[^1].X + trimmed[^1].Width;
                lines.Add(new XfaTextLine(trimmed, width, lineHeight, maxSize > 0 ? descent : baseFont.Descent, align, first));
                // Run offsets already include the first line's indent.
                widest = Math.Max(widest, width);
                height += lineHeight;
                runs = new List<XfaPlacedRun>();
                x = hanging;
                maxSize = 0;
                descent = 0;
                extent = 0;
                first = false;
            }

            foreach (var run in paragraph.Runs)
            {
                var font = run.Font;
                if (run.Tabs > 0)
                {
                    maxSize = Math.Max(maxSize, font.Size);
                    descent = Math.Max(descent, font.Descent);
                    extent = Math.Max(extent, font.Extent);
                    for (int t = 0; t < run.Tabs && paragraph.Tabs?.After(x + para.MarginLeft) is { } stop; t++)
                        x = stop - para.MarginLeft;
                    continue;
                }
                foreach (var token in Tokens(run.Text))
                {
                    budget.Tick();
                    bool isSpace = token == " ";
                    if (isSpace && runs.Count == 0 && !first)
                        continue;

                    var width = font.Width(token);
                    if (wrap && available > 0 && !isSpace && runs.Count > 0 && x + width > available + WrapTolerance * font.Size)
                    {
                        EndLine();
                    }

                    if (wrap && available > 0 && !isSpace && runs.Count == 0 && width > available - hanging + WrapTolerance * font.Size && token.Length > 1)
                    {
                        // A word wider than the line: break it by characters.
                        foreach (var piece in BreakWord(token, font, Math.Max(available - x, 1)))
                        {
                            if (runs.Count > 0)
                                EndLine();
                            var pieceWidth = font.Width(piece);
                            runs.Add(new XfaPlacedRun(piece, run.Font, x, pieceWidth));
                            x += pieceWidth;
                            maxSize = Math.Max(maxSize, font.Size);
                            descent = Math.Max(descent, font.Descent);
                            extent = Math.Max(extent, font.Extent);
                        }
                        continue;
                    }

                    runs.Add(new XfaPlacedRun(token, run.Font, x, width));
                    x += width;
                    maxSize = Math.Max(maxSize, font.Size);
                    descent = Math.Max(descent, font.Descent);
                    extent = Math.Max(extent, font.Extent);
                }
            }

            EndLine();
            height += paragraph.SpaceAfter;
        }

        height += para.SpaceBelow;
        return new XfaTextBlock(Merge(lines), height, widest + para.MarginLeft + para.MarginRight, height + firstExtent);
    }

    private static IEnumerable<string> Tokens(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ')
            {
                if (i > start)
                    yield return text[start..i];
                yield return " ";
                start = i + 1;
            }
        }
        if (start < text.Length)
            yield return text[start..];
    }

    private static IEnumerable<string> BreakWord(string word, XfaFontSpec font, double width)
    {
        int start = 0;
        for (int i = 1; i <= word.Length; i++)
        {
            if (i == word.Length || font.Width(word[start..(i + 1)]) > width)
            {
                if (i == word.Length)
                {
                    yield return word[start..];
                    yield break;
                }
                yield return word[start..i];
                start = i;
            }
        }
    }

    private static List<XfaPlacedRun> TrimTrailingSpace(List<XfaPlacedRun> runs)
    {
        while (runs.Count > 0 && runs[^1].Text == " ")
            runs.RemoveAt(runs.Count - 1);
        return runs;
    }

    /// <summary>Join adjacent runs with the same font into one, so each line emits few text objects.</summary>
    private static List<XfaTextLine> Merge(List<XfaTextLine> lines)
    {
        var result = new List<XfaTextLine>(lines.Count);
        // #2653: the open run's text is built here; joining strings costs the square of a long line.
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            var merged = new List<XfaPlacedRun>();
            foreach (var run in line.Runs)
            {
                // A tab leaves a gap no text fills, so the runs around it stay apart.
                if (merged.Count > 0 && merged[^1].Font == run.Font
                    && Math.Abs(merged[^1].X + merged[^1].Width - run.X) < 0.01)
                {
                    var last = merged[^1];
                    text.Append(run.Text);
                    merged[^1] = last with { Width = run.X + run.Width - last.X };
                }
                else
                {
                    CloseRun(merged, text);
                    text.Append(run.Text);
                    merged.Add(run);
                }
            }
            CloseRun(merged, text);
            result.Add(line with { Runs = merged });
        }
        return result;
    }

    private static void CloseRun(List<XfaPlacedRun> merged, StringBuilder text)
    {
        if (merged.Count > 0)
            merged[^1] = merged[^1] with { Text = text.ToString() };
        text.Clear();
    }
}
