using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Excise.Content;

namespace Excise.Xfa;

/// <summary>One run of styled text inside a rich-text paragraph.</summary>
internal sealed record XfaTextRun(string Text, XfaFontSpec Font)
{
    /// <summary>
    /// Tab stops to advance (<c>xfa-tab-count</c>); 0 for text. Only set in a paragraph that declares
    /// stops: elsewhere <see cref="Text"/>, the spaces the form carries for the tab, is laid out.
    /// </summary>
    public int Tabs { get; init; }
}

/// <summary>A paragraph of runs, with its own alignment.</summary>
internal sealed record XfaParagraph(IReadOnlyList<XfaTextRun> Runs, string? HAlign, double SpaceBefore, double SpaceAfter)
{
    /// <summary>The paragraph's own <c>text-indent</c> and <c>margin-left</c>; null takes the container's <c>para</c>.</summary>
    public double? TextIndent { get; init; }

    public double? MarginLeft { get; init; }

    public XfaTabStops? Tabs { get; init; }
}

/// <summary>
/// A paragraph's tab stops (XFA 3.3 p1205-1207), in points from the left margin: the listed ones, then
/// every multiple of the interval beyond the last. Text is left-aligned at every stop, and leaders are
/// not drawn.
/// </summary>
internal sealed record XfaTabStops(IReadOnlyList<double> Stops, double Interval)
{
    public static XfaTabStops? From(string? list, double? interval)
    {
        var stops = new List<double>();
        // "left 0.25in after leader (dots page 12pt) 5in": a leader's own measurements are not stops.
        int depth = 0;
        foreach (var token in (list ?? string.Empty).Replace("(", " ( ").Replace(")", " ) ")
                     .Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == "(")
                depth++;
            else if (token == ")")
                depth--;
            else if (depth == 0 && char.IsAsciiDigit(token[0]) && XfaMeasure.Parse(token, "pt") is { } at && at > 0)
                stops.Add(at);
        }
        stops.Sort();
        var every = interval is { } i && i > 0 ? i : 0;
        return stops.Count == 0 && every == 0 ? null : new XfaTabStops(stops, every);
    }

    /// <summary>The first stop to the right of <paramref name="x"/>; null when there is none.</summary>
    public double? After(double x)
    {
        const double epsilon = 0.01;
        foreach (var stop in Stops)
        {
            if (stop > x + epsilon)
                return stop;
        }
        return Interval > 0 ? (Math.Floor((x + epsilon) / Interval) + 1) * Interval : null;
    }
}

/// <summary>
/// XFA rich text (an XHTML subset in <c>exData</c>) reduced to paragraphs of
/// styled runs. Only the CSS the layout can honour is read: font family, size,
/// weight, style, horizontal scale, colour, text alignment, indents and tab stops, plus margins between paragraphs.
/// </summary>
internal static class XfaRichText
{
    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";

    /// <summary>The XHTML <c>body</c> (or first XHTML element) under <paramref name="container"/>.</summary>
    public static XElement? FindXhtmlBody(XElement container)
    {
        foreach (var element in container.Elements())
        {
            if (element.Name.NamespaceName == XhtmlNamespace)
                return element;
        }

        // Some producers store the markup as text, in CDATA or escaped (#2628). Only the template's
        // exData says so; a typed value that looks like markup stays text.
        if (container.Name.LocalName == "exData" && !container.HasElements
            && container.Attr("contentType") == "text/html"
            && container.Value.AsSpan().TrimStart().StartsWith("<")
            && XfaXmlCarrier.TryLoadXml(Encoding.UTF8.GetBytes(container.Value.Trim()), out var parsed, out _)
            && parsed.Root is { } root && root.Name.NamespaceName == XhtmlNamespace)
        {
            return root;
        }
        return null;
    }

    /// <summary>The body's text with paragraph breaks as newlines.</summary>
    public static string PlainText(XElement body)
    {
        var sb = new StringBuilder();
        foreach (var paragraph in Paragraphs(body, XfaFontSpec.Default, null))
        {
            if (sb.Length > 0)
                sb.Append('\n');
            foreach (var run in paragraph.Runs)
                sb.Append(run.Text);
        }
        return sb.ToString();
    }

    /// <summary>Split the body into paragraphs, inheriting <paramref name="baseFont"/>.</summary>
    public static List<XfaParagraph> Paragraphs(XElement body, XfaFontSpec baseFont, XfaBudget? budget)
    {
        var paragraphs = new List<XfaParagraph>();
        var runs = new List<XfaTextRun>();
        string? align = null;
        double spaceBefore = 0, spaceAfter = 0;
        bool afterLineBreak = false;
        double? indent = null, marginLeft = null;
        XfaTabStops? tabs = null;

        XfaParagraph Paragraph(double after) => new(runs.ToList(), align, spaceBefore, after)
        {
            TextIndent = indent,
            MarginLeft = marginLeft,
            Tabs = tabs,
        };

        void Flush()
        {
            paragraphs.Add(Paragraph(spaceAfter));
            runs.Clear();
            align = null;
            spaceBefore = spaceAfter = 0;
            afterLineBreak = false;
        }

        // A <br> ends a line of its paragraph, so the lines after it keep the paragraph's alignment.
        // The space after the paragraph belongs to its last line.
        void LineBreak()
        {
            paragraphs.Add(Paragraph(0));
            runs.Clear();
            spaceBefore = 0;
            afterLineBreak = true;
        }

        // A <br> just before the end of its block opens no further line, as in HTML (#1824).
        void EndBlock()
        {
            if (runs.Count > 0 || !afterLineBreak)
            {
                Flush();
                return;
            }
            paragraphs[^1] = paragraphs[^1] with { SpaceAfter = spaceAfter };
            align = null;
            spaceAfter = 0;
            afterLineBreak = false;
        }

        void Walk(XElement element, XfaFontSpec font, int depth)
        {
            budget?.Tick();
            XfaBudget.CheckDepth(depth);

            var style = ParseStyle(element.Attribute("style")?.Value);
            var local = element.Name.LocalName;
            if (local is "b" or "strong")
                font = font with { Bold = true };
            if (local is "i" or "em")
                font = font with { Italic = true };
            if (local == "u")
                font = font with { Underline = true };
            font = ApplyStyle(font, style);

            bool block = local is "p" or "div" or "li" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            if (block)
            {
                if (runs.Count > 0)
                    Flush();
                afterLineBreak = false;
                if (style.TryGetValue("text-align", out var ta))
                    align = ta;
                indent = Length(style, "text-indent");
                marginLeft = Length(style, "margin-left");
                tabs = XfaTabStops.From(style.GetValueOrDefault("xfa-tab-stops") ?? style.GetValueOrDefault("tab-stops"),
                    Length(style, "tab-interval"));
                spaceBefore = Length(style, "margin-top") ?? Length(style, "space-before") ?? 0;
                spaceAfter = Length(style, "margin-bottom") ?? Length(style, "space-after") ?? 0;
            }

            if (tabs != null && int.TryParse(style.GetValueOrDefault("xfa-tab-count"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                // What the span holds stands in for the tab and is not content (p1206).
                runs.Add(new XfaTextRun(element.Value.Length > 0 ? element.Value : " ", font) { Tabs = Math.Min(count, 100) });
                return;
            }

            foreach (var node in element.Nodes())
            {
                switch (node)
                {
                    case XText text:
                        var value = Collapse(text.Value);
                        // Whitespace between block elements is markup
                        // indentation, not content.
                        if (value.Length > 0 && !(runs.Count == 0 && value == " "))
                            runs.Add(new XfaTextRun(value, font));
                        break;
                    case XElement child when child.Name.LocalName == "br":
                        LineBreak();
                        break;
                    case XElement child:
                        Walk(child, font, depth + 1);
                        break;
                }
            }

            if (block)
                EndBlock();
        }

        Walk(body, ApplyStyle(baseFont, ParseStyle(body.Attribute("style")?.Value)), 0);
        if (runs.Count > 0)
            Flush();

        // Trim leading/trailing whitespace of each paragraph; drop empty ones
        // at the end (a trailing block leaves one).
        var result = new List<XfaParagraph>();
        foreach (var p in paragraphs)
        {
            var trimmed = TrimRuns(p.Runs);
            result.Add(p with { Runs = trimmed });
        }
        while (result.Count > 0 && result[^1].Runs.Count == 0)
            result.RemoveAt(result.Count - 1);
        return result;
    }

    private static List<XfaTextRun> TrimRuns(IReadOnlyList<XfaTextRun> runs)
    {
        var list = runs.ToList();
        if (list.Count > 0 && list[0].Tabs == 0)
            list[0] = list[0] with { Text = list[0].Text.TrimStart() };
        if (list.Count > 0)
            list[^1] = list[^1] with { Text = list[^1].Text.TrimEnd() };
        list.RemoveAll(r => r.Text.Length == 0);
        return list;
    }

    private static string Collapse(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) && c != ' ')
            {
                if (!space)
                    sb.Append(' ');
                space = true;
            }
            else
            {
                sb.Append(c);
                space = false;
            }
        }
        return sb.ToString();
    }

    private static Dictionary<string, string> ParseStyle(string? style)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(style))
            return result;
        foreach (var declaration in style.Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = declaration[..colon].Trim();
            var value = declaration[(colon + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0)
                result[key] = value;
        }
        return result;
    }

    private static XfaFontSpec ApplyStyle(XfaFontSpec font, Dictionary<string, string> style)
    {
        if (style.TryGetValue("font-family", out var family))
            font = font with { Typeface = family.Split(',')[0].Trim().Trim('\'', '"') };
        if (Length(style, "font-size") is { } size && size > 0)
            font = font with { Size = size };
        if (XfaFontSpec.ParseScale(style.GetValueOrDefault("xfa-font-horizontal-scale")) is { } scale)
            font = font with { HorizontalScale = scale };
        if (style.TryGetValue("font-weight", out var weight))
            font = font with { Bold = weight is "bold" or "bolder" || (int.TryParse(weight, out var w) && w >= 600) };
        if (style.TryGetValue("font-style", out var fontStyle))
            font = font with { Italic = fontStyle is "italic" or "oblique" };
        if (style.TryGetValue("text-decoration", out var decoration))
            font = font with { Underline = decoration.Contains("underline", StringComparison.OrdinalIgnoreCase) };
        if (style.TryGetValue("color", out var color) && XfaColor.TryParseCss(color, out var parsed))
            font = font with { Color = parsed };
        if (style.TryGetValue("font", out var shorthand))
        {
            // "font: bold 10pt Arial" — pick up what we can.
            foreach (var part in shorthand.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "bold")
                    font = font with { Bold = true };
                else if (part is "italic")
                    font = font with { Italic = true };
                else if (XfaMeasure.Parse(part, "pt") is { } s && char.IsAsciiDigit(part[0]))
                    font = font with { Size = s };
            }
        }
        return font;
    }

    private static double? Length(Dictionary<string, string> style, string key)
    {
        if (!style.TryGetValue(key, out var value))
            return null;
        value = value.Trim();
        if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var px))
        {
            return px;
        }
        return XfaMeasure.Parse(value, "pt");
    }
}
