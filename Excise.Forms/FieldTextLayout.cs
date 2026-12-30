using Excise.Fonts;

namespace Excise.Forms;

/// <summary>One run of character codes, and where its baseline starts in the field's box.</summary>
internal readonly record struct PlacedText(double X, double Y, byte[] Codes);

/// <summary>
/// Where a field's answer goes in its box (ISO 32000-2 §12.7.4.3), and at what size when the field
/// leaves the size open (<c>0 Tf</c>). Coordinates count from the box's bottom left.
/// </summary>
internal sealed class FieldTextLayout
{
    /// <summary>Default size for an auto-sized (<c>0 Tf</c>) multiline field, before shrinking to fit.</summary>
    private const double AutoSizeMultilineStart = 12;
    private const double AutoSizeMinimum = 2;

    private readonly SimpleFontMetrics _metrics;
    private readonly int _quadding;
    private readonly double _ascent, _descent, _lineFactor;
    private readonly double _padding, _textWidth, _textHeight;

    /// <param name="inset">What the border takes from each side.</param>
    /// <param name="quadding">0 left, 1 centred, 2 right.</param>
    internal FieldTextLayout(double width, double height, double inset, SimpleFontMetrics metrics, int quadding)
    {
        (Width, Height, Inset, _metrics, _quadding) = (width, height, inset, metrics, quadding);
        _ascent = metrics.Ascent / 1000.0;
        _descent = metrics.Descent / 1000.0; // negative
        _lineFactor = Math.Max(1.0, _ascent - _descent);
        _padding = inset + 2;
        _textWidth = Math.Max(0, width - 2 * _padding);
        _textHeight = Math.Max(0, height - 2 * inset);
    }

    internal double Width { get; }
    internal double Height { get; }
    internal double Inset { get; }

    /// <summary>The largest size, from <paramref name="size"/> down, at which the last line is inside the box.</summary>
    internal double SizeThatFits(byte[] codes, double size, bool multiline)
    {
        while (size > AutoSizeMinimum)
        {
            var fits = multiline
                ? Wrap(codes, size).Count is var count
                    && Height - Inset - 1 - _ascent * size - (count - 1) * size * _lineFactor >= Inset
                : _metrics.Width(codes) * size / 1000 <= _textWidth + 1;
            if (fits) return size;
            size = Math.Max(AutoSizeMinimum, size - 0.5);
        }
        return size;
    }

    /// <summary>One character centred in each of <paramref name="cells"/> equal cells; what is left over is not drawn.</summary>
    internal (double Size, List<PlacedText> Runs) Comb(byte[] codes, double size, int cells)
    {
        var cellWidth = Width / cells;
        var shown = codes.Length > cells ? codes[..cells] : codes;
        if (size <= 0)
        {
            var widest = shown.Max(c => _metrics.Width(c));
            size = Math.Max(AutoSizeMinimum, Math.Min(_textHeight / _lineFactor, widest > 0 ? cellWidth * 1000 / widest : _textHeight));
        }

        var baseline = CentredBaseline(size);
        var runs = new List<PlacedText>(shown.Length);
        for (var i = 0; i < shown.Length; i++)
        {
            var glyphWidth = _metrics.Width(shown[i]) * size / 1000;
            runs.Add(new(i * cellWidth + (cellWidth - glyphWidth) / 2, baseline, [shown[i]]));
        }
        return (size, runs);
    }

    /// <summary>Wrapped lines from the top of the box down.</summary>
    internal (double Size, List<PlacedText> Runs) Multiline(byte[] codes, double size)
    {
        var isAutoSized = size <= 0;
        if (isAutoSized) size = AutoSizeMultilineStart;
        var lines = Wrap(codes, size);
        while (isAutoSized && size > AutoSizeMinimum && lines.Count * size * _lineFactor > _textHeight)
        {
            size = Math.Max(AutoSizeMinimum, size - 0.5);
            lines = Wrap(codes, size);
        }

        var lineHeight = size * _lineFactor;
        var y = Height - Inset - 1 - _ascent * size;
        var runs = new List<PlacedText>(lines.Count);
        foreach (var line in lines)
        {
            runs.Add(new(AlignedX(line, size), y, line));
            y -= lineHeight;
        }
        return (size, runs);
    }

    /// <summary>One line, halfway up the box.</summary>
    internal (double Size, List<PlacedText> Runs) SingleLine(byte[] codes, double size)
    {
        if (size <= 0)
        {
            var units = _metrics.Width(codes);
            var byHeight = _textHeight / _lineFactor;
            var byWidth = units > 0 ? _textWidth * 1000 / units : byHeight;
            size = Math.Max(AutoSizeMinimum, Math.Min(byHeight, byWidth));
        }
        return (size, [new(AlignedX(codes, size), CentredBaseline(size), codes)]);
    }

    private double CentredBaseline(double size) => (Height - (_ascent - _descent) * size) / 2 - _descent * size;

    private double AlignedX(byte[] line, double size)
    {
        var lineWidth = _metrics.Width(line) * size / 1000;
        return _quadding switch
        {
            1 => _padding + (_textWidth - lineWidth) / 2,
            2 => _padding + _textWidth - lineWidth,
            _ => _padding,
        };
    }

    private List<byte[]> Wrap(byte[] codes, double size)
    {
        var lines = new List<byte[]>();
        var maxUnits = size > 0 ? _textWidth * 1000 / size : double.MaxValue;
        foreach (var paragraph in SplitParagraphs(codes))
        {
            if (paragraph.Count == 0) { lines.Add(Array.Empty<byte>()); continue; }

            var line = new List<byte>();
            double lineUnits = 0;
            var i = 0;
            while (i < paragraph.Count)
            {
                // The next word, with the spaces that precede it.
                var start = i;
                while (i < paragraph.Count && paragraph[i] == (byte)' ') i++;
                while (i < paragraph.Count && paragraph[i] != (byte)' ') i++;
                var word = paragraph.GetRange(start, i - start);
                var wordUnits = word.Sum(c => _metrics.Width(c));

                if (line.Count == 0 || lineUnits + wordUnits <= maxUnits)
                {
                    line.AddRange(word);
                    lineUnits += wordUnits;
                }
                else
                {
                    lines.Add(line.ToArray());
                    var trimmed = word.SkipWhile(c => c == (byte)' ').ToList();
                    line = trimmed;
                    lineUnits = trimmed.Sum(c => _metrics.Width(c));
                }

                // A word wider than the line is broken between characters.
                while (lineUnits > maxUnits && line.Count > 1)
                {
                    var take = 0;
                    double units = 0;
                    while (take < line.Count && units + _metrics.Width(line[take]) <= maxUnits) units += _metrics.Width(line[take++]);
                    take = Math.Max(1, take);
                    lines.Add(line.GetRange(0, take).ToArray());
                    line = line.GetRange(take, line.Count - take);
                    lineUnits = line.Sum(c => _metrics.Width(c));
                }
            }
            lines.Add(line.ToArray());
        }
        return lines;
    }

    private static IEnumerable<List<byte>> SplitParagraphs(byte[] codes)
    {
        var current = new List<byte>();
        for (var i = 0; i < codes.Length; i++)
        {
            var c = codes[i];
            if (c == (byte)'\r' || c == (byte)'\n')
            {
                if (c == (byte)'\r' && i + 1 < codes.Length && codes[i + 1] == (byte)'\n') i++;
                yield return current;
                current = new List<byte>();
                continue;
            }
            current.Add(c);
        }
        yield return current;
    }
}
