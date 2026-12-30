using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.HiddenContent;

/// <summary>One glyph of a text-showing operator, by the bytes that show it.</summary>
internal sealed class GlyphMark(int @operator, in WalkedGlyph glyph, bool isSpace)
{
    public int Operator { get; } = @operator;
    public int Element { get; } = glyph.TjElementIndex;
    public int Offset { get; } = glyph.OperandByteOffset;
    public int Length { get; } = glyph.ByteLength;

    /// <summary>§9.4.4: how far it moves the pen, spacing included, in the units of a TJ number.</summary>
    public double Displacement { get; } = Advance(in glyph);

    /// <summary>It draws nothing, so it goes with the text around it.</summary>
    public bool IsSpace { get; } = isSpace;

    /// <summary>§9.3.6: modes 4 to 7 add the glyph to the clip. Without it, what the clip cuts off would appear.</summary>
    public bool Clips { get; } = glyph.TextRenderMode >= 4;

    /// <summary>It has the background's colour and lies on other text, which would come out from under it.</summary>
    public bool PaintsOver { get; set; }

    /// <summary>Taking it out would change what shows.</summary>
    public bool MustStay => Clips || PaintsOver;

    /// <summary>What it is listed as; null when it shows.</summary>
    public HiddenContentKind? Kind { get; set; }

    private static double Advance(in WalkedGlyph glyph)
    {
        var advance = glyph.DisplacementThousandths + (glyph.FontSize != 0 ? glyph.Spacing * 1000.0 / glyph.FontSize : 0);
        return double.IsFinite(advance) ? advance : 0;
    }
}

/// <summary>
/// Where in the content streams the hidden content of a document is drawn from, for taking it out (#2688).
/// <see cref="PageContentWalk"/> fills it in. Operators are counted per stream, as the parser lists them.
/// </summary>
/// <param name="kinds">What to take out.</param>
internal sealed class ContentMarks(IReadOnlySet<HiddenContentKind> kinds)
{
    private readonly List<(PdfStream? Form, GlyphMark Glyph)> _glyphs = [];
    private StreamMarks _page = new();

    /// <summary>
    /// What to take out of each form. A form can be drawn many times: something goes only when it is hidden,
    /// in one of the chosen ways, every time.
    /// </summary>
    public Dictionary<PdfStream, StreamMarks> Forms { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>False when some form was not followed, so what it draws may show there.</summary>
    public bool SawEveryForm { get; set; } = true;

    /// <summary>Some chosen text of the page walked last stays, because what shows depends on it.</summary>
    public bool KeptSomeText { get; private set; }

    public GlyphMark AddGlyph(PdfStream? form, int @operator, in WalkedGlyph glyph, bool isSpace, HiddenContentKind? kind)
    {
        var mark = new GlyphMark(@operator, in glyph, isSpace) { Kind = kind };
        _glyphs.Add((form, mark));
        return mark;
    }

    public void AddPaint(PdfStream? form, int @operator, HiddenContentKind? kind, List<int> path, bool clips) =>
        StreamOf(form).AddPaint(@operator, IsChosen(kind), path, clips);

    /// <summary>The kinds of the page's glyphs are known now.</summary>
    public void EndPage()
    {
        KeptSomeText = _glyphs.Any(g => g.Glyph.MustStay && IsChosen(g.Glyph.Kind));
        foreach (var (form, glyph) in _glyphs)
            StreamOf(form).AddGlyph(glyph, IsChosen(glyph.Kind) && !glyph.MustStay);
        _glyphs.Clear();
    }

    /// <summary>The marks of the page walked last, in its own content.</summary>
    public StreamMarks TakePage()
    {
        var page = _page;
        _page = new StreamMarks();
        _glyphs.Clear(); // of a page that could not be walked to its end
        return page;
    }

    private bool IsChosen(HiddenContentKind? kind) => kind is { } known && kinds.Contains(known);

    private StreamMarks StreamOf(PdfStream? form)
    {
        if (form == null)
            return _page;
        if (!Forms.TryGetValue(form, out var marks))
            Forms[form] = marks = new StreamMarks();
        return marks;
    }
}

/// <summary>What to take out of one content stream.</summary>
internal sealed class StreamMarks
{
    private sealed record Paint(int[] Path, bool Clips)
    {
        public bool Goes { get; set; } = true;
    }

    private sealed class Show
    {
        public Dictionary<(int Element, int Offset), (GlyphMark Glyph, bool Goes)> Glyphs { get; } = [];

        /// <summary>No glyph of it shows, and some are to go: its spaces go too, and with them the width of each word.</summary>
        public bool GoesWhole => Glyphs.Values.Any(g => g.Goes) && Glyphs.Values.All(g => g.Goes || (g.Glyph.IsSpace && !g.Glyph.Clips));

        public bool Changes => Glyphs.Values.Any(g => g.Goes);
    }

    private readonly Dictionary<int, Paint> _paints = [];
    private readonly Dictionary<int, Show> _shows = [];

    public void AddPaint(int @operator, bool goes, List<int> path, bool clips)
    {
        if (!_paints.TryGetValue(@operator, out var paint))
            _paints[@operator] = paint = new Paint([.. path], clips);
        paint.Goes &= goes;
    }

    public void AddGlyph(GlyphMark glyph, bool goes)
    {
        if (!_shows.TryGetValue(glyph.Operator, out var show))
            _shows[glyph.Operator] = show = new Show();
        var key = (glyph.Element, glyph.Offset);
        show.Glyphs[key] = (glyph, goes && (!show.Glyphs.TryGetValue(key, out var before) || before.Goes));
    }

    public bool ChangesAnything => _paints.Values.Any(p => p.Goes) || _shows.Values.Any(s => s.Changes);

    /// <summary>
    /// The operators without what is to go, and the marked-content sequences that have nothing left in them.
    /// Null when these are not the operators that were walked.
    /// </summary>
    /// <remarks>
    /// Taken-out text leaves one gap as wide as all of it, or nothing at all when the text after it is placed
    /// on its own, so the rest of the page stays where it is.
    /// </remarks>
    public (List<ContentOperator> Operators, HashSet<ContentOperator> Emptied)? Apply(IReadOnlyList<ContentOperator> operators)
    {
        if (_paints.Keys.Any(i => i >= operators.Count || !IsPaint(operators[i]))
            || _shows.Keys.Any(i => i >= operators.Count || operators[i].Name is not ("Tj" or "TJ" or "'" or "\"")))
            return null;

        var pathsToDrop = _paints.Values.Where(p => p is { Goes: true, Clips: false }).SelectMany(p => p.Path).ToHashSet();
        var kept = new List<ContentOperator>(operators.Count);
        var emptied = new HashSet<ContentOperator>();
        var stillUsed = new HashSet<ContentOperator>();
        for (var i = 0; i < operators.Count; i++)
        {
            var op = operators[i];
            if (_shows.TryGetValue(i, out var show) && show.Changes)
            {
                if (Without(operators, i, show) is not { } replacement)
                {
                    IsIncomplete = true;
                    kept.Add(op);
                    stillUsed.UnionWith(op.EnclosingSpans);
                    continue;
                }
                kept.AddRange(replacement);
                (show.GoesWhole ? emptied : stillUsed).UnionWith(op.EnclosingSpans);
            }
            else if (_paints.TryGetValue(i, out var paint) && paint.Goes)
            {
                if (paint.Clips)
                    kept.Add(new ContentOperator("n"));
                emptied.UnionWith(op.EnclosingSpans);
            }
            else if (!pathsToDrop.Contains(i))
            {
                kept.Add(op);
                if (IsPaint(op) || (show != null && show.Glyphs.Values.Any(g => !g.Glyph.IsSpace)))
                    stillUsed.UnionWith(op.EnclosingSpans);
            }
        }
        emptied.ExceptWith(stillUsed);
        return (kept, emptied);
    }

    /// <summary>Some text could not be taken out of its operator.</summary>
    public bool IsIncomplete { get; private set; }

    private static bool IsPaint(ContentOperator op) =>
        op.Name is "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "sh" or "Do" or "BI";

    private IReadOnlyList<ContentOperator>? Without(IReadOnlyList<ContentOperator> operators, int index, Show show)
    {
        var op = operators[index];
        var whole = show.GoesWhole;
        if (whole && !IsPenUsedAfter(operators, index))
        {
            var operands = op.ExecutedOperands;
            switch (op.Name)
            {
                case "Tj" or "TJ":
                    return [];
                case "'":
                    return [new ContentOperator("T*")];
                case "\"" when operands.Count == 3 && operands[0].TryGetNumber(out _) && operands[1].TryGetNumber(out _):
                    // §9.4.3: aw ac string " sets both spacings for good.
                    return [new ContentOperator("Tw", [operands[0]]), new ContentOperator("Tc", [operands[1]]), new ContentOperator("T*")];
            }
        }

        var gone = show.Glyphs.Values.Where(g => g.Goes || whole).Select(g => new LetterMatch
        {
            CharacterIndex = -1,
            Letter = new Letter("", default, 0, "", 0, 0, 0, 0, g.Glyph.Length)
            {
                OperandByteOffset = g.Glyph.Offset,
                TjElementIndex = g.Glyph.Element,
                DisplacementThousandths = g.Glyph.Displacement,
            },
        }).ToList();
        return op.Name is "Tj" or "TJ"
            ? OperandGlyphSplitter.TrySplit(op, gone) is { } split ? [split] : null
            : OperandGlyphSplitter.TrySplitQuote(op, gone);
    }

    /// <summary>Whether text that stays starts where the text of this operator ends.</summary>
    private bool IsPenUsedAfter(IReadOnlyList<ContentOperator> operators, int index)
    {
        for (var i = index + 1; i < operators.Count; i++)
            switch (operators[i].Name)
            {
                case "Td" or "TD" or "Tm" or "T*" or "'" or "\"" or "BT" or "ET":
                    return false;
                case "Tj" or "TJ" when !(_shows.TryGetValue(i, out var next) && next.GoesWhole):
                    return true;
            }
        return false;
    }
}
