using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// Turns a finished <see cref="PageContentWalk"/> into the hidden-text audit:
/// covered or low-contrast runs, dark fills, and readable text on a
/// redaction-shaped box. It does not walk the page again.
/// </summary>
internal static class HiddenTextAudit
{
    /// <summary>No part of a colour above this makes a box dark enough to hide text of its own.</summary>
    private const double DarkBoxMaxComponent = 0.25;

    /// <summary>How dark a fill under readable text has to be to look like a redaction.</summary>
    private const double DarkFillThreshold = 0.35;

    /// <summary>A box this many times larger than the text on it is a background, not a redaction.</summary>
    private const double RedactionBoxAreaRatio = 4.0;

    internal static void Collect(PageContentWalk walk)
    {
        var darkBoxes = walk.Shapes.FindAll(shape => shape.Hides && shape.Color is { } color
            && color.R <= DarkBoxMaxComponent && color.G <= DarkBoxMaxComponent && color.B <= DarkBoxMaxComponent);
        walk.DarkFilledBoxes.AddRange(darkBoxes.Select(box => box.Path.Bounds.Normalize()));
        CollectHiddenText(walk, darkBoxes);
        CollectFailedRedactions(walk);
    }

    private static void CollectHiddenText(PageContentWalk walk, List<PageShape> darkBoxes)
    {
        var whiteBoxes = WhiteBoxesOverText(walk);
        var blocks = new List<AuditBlock>();
        AuditBlock? current = null;
        foreach (var glyph in walk.Glyphs)
        {
            // Nearly white fills are paper-coloured and mostly backgrounds (#2819), unless the text is in a dark
            // box or frame, or the fill is a box of the text's own size (#3010).
            if (glyph.State == PageContentWalk.GlyphState.Visible
                || (glyph.State == PageContentWalk.GlyphState.Covered && glyph.Cover?.Color?.IsNearlyWhite == true
                    && !whiteBoxes.Contains(glyph.Cover)
                    && !darkBoxes.Exists(box => PageContentWalk.IsCovered(glyph.Cell, box))))
            {
                current = null;
                continue;
            }

            // A word blacked out in a scan can still be in its searchable text, so that one is not ordinary.
            var isScanText = glyph.IsScanText && !darkBoxes.Exists(box => PageContentWalk.IsCovered(glyph.Cell, box));
            if (current?.Continues(glyph, isScanText) != true)
            {
                current = new AuditBlock(glyph, isScanText);
                blocks.Add(current);
            }
            current.Add(glyph);
        }
        walk.AuditHits.AddRange(blocks.Select(block => block.Hit));
    }

    /// <summary>
    /// The white fills that look like a redaction in the paper's color: about the size of the text below, with nothing
    /// written on them since. A page that replaces a line, or draws a white band before its text, does write on them.
    /// </summary>
    private static HashSet<PageShape> WhiteBoxesOverText(PageContentWalk walk)
    {
        var boxes = new HashSet<PageShape>(ReferenceEqualityComparer.Instance);
        var covered = walk.Glyphs.Where(glyph => glyph.State == PageContentWalk.GlyphState.Covered
            && glyph.Cover?.Color?.IsNearlyWhite == true && !glyph.Fill.IsNearlyWhite && !string.IsNullOrWhiteSpace(glyph.Text));
        foreach (var under in covered.GroupBy(glyph => glyph.Cover!))
        {
            var bounds = under.Key.Path.Bounds.Normalize();
            var text = under.Select(glyph => glyph.Cell).Aggregate(PlaceList.Union).Normalize();
            if (RecoveryGeometry.IsMarkSized(bounds.Width, bounds.Height)
                && bounds.Width * bounds.Height <= RedactionBoxAreaRatio * text.Width * text.Height
                && !IsWrittenOn(under.Key, walk.Glyphs))
                boxes.Add(under.Key);
        }
        return boxes;
    }

    /// <summary>Whether readable text other than a label, such as "(b)(6)", was drawn on the box after it.</summary>
    private static bool IsWrittenOn(PageShape box, List<PageContentWalk.Glyph> glyphs)
    {
        var text = string.Concat(glyphs
            .Where(glyph => glyph.State == PageContentWalk.GlyphState.Visible && glyph.DrawnBeforeOrder > box.Order
                && PageContentWalk.IsCovered(glyph.Cell, box))
            .Select(glyph => glyph.Text));
        return !string.IsNullOrWhiteSpace(text) && !RedactionLabel.Is(text);
    }

    /// <summary>Readable text on a dark box about its own size: a redaction that only drew the box under the text.</summary>
    private static void CollectFailedRedactions(PageContentWalk walk)
    {
        var runs = new List<TextOnBox>();
        TextOnBox? current = null;
        foreach (var glyph in walk.Glyphs)
        {
            var box = DarkBoxUnder(glyph, walk.Shapes);
            if (box == null)
            {
                current = null;
                continue;
            }
            if (!ReferenceEquals(current?.Box, box))
            {
                current = new TextOnBox(box, glyph);
                runs.Add(current);
            }
            current.Add(glyph);
        }
        var byKind = runs.ToLookup(run => RedactionLabel.Is(run.Hit.Text));
        walk.Labels.AddRange(byKind[true].Select(run => run.Hit));
        walk.FailedRedactions.AddRange(byKind[false].Where(run => run.FitsTheBox).Select(run => run.Hit));
    }

    /// <summary>The dark shape a readable letter stands on, in another colour than its own; null without one.</summary>
    private static PageShape? DarkBoxUnder(PageContentWalk.Glyph glyph, List<PageShape> shapes) =>
        glyph.State != PageContentWalk.GlyphState.Visible ? null : shapes.Find(shape =>
            shape.Order < glyph.DrawnBeforeOrder && shape.Hides && shape.Color is { } color
            && color.IsDark(DarkFillThreshold)
            && PageContentWalk.Distance(glyph.Fill, color) >= PageContentWalk.SameColorDistance
            && PageContentWalk.IsCovered(glyph.Cell, shape) && !StandsOnLight(glyph, shape, shapes));

    /// <summary>Letters in a row on the same dark box.</summary>
    private sealed class TextOnBox(PageShape box, PageContentWalk.Glyph first)
    {
        private readonly TextJoiner _text = new();
        private readonly PdfRectangle _bounds = box.Path.Bounds.Normalize();
        private PdfRectangle _area = first.Cell;

        public PageShape Box => box;

        public void Add(PageContentWalk.Glyph glyph)
        {
            _area = ReferenceEquals(glyph, first) ? _area : PlaceList.Union(_area, glyph.Cell);
            _text.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore);
        }

        /// <summary>
        /// The box is judged against the whole run, not each letter: a box sized to a word is
        /// many times one glyph and still a failed redaction (#1180).
        /// </summary>
        public bool FitsTheBox
        {
            get
            {
                var text = _area.Normalize();
                var textArea = Math.Max(1e-6, text.Width * text.Height);
                return Math.Max(0, _bounds.Width) * Math.Max(0, _bounds.Height) <= RedactionBoxAreaRatio * textArea;
            }
        }

        public HiddenTextAuditHit Hit => new(_text.ToString(), _area,
            $"readable text ({first.Fill.Describe()}) on a redaction-shaped {box.Color!.Value.Describe()} fill", _bounds);
    }

    /// <summary>
    /// Whether something light lies between the letter and the dark <paramref name="below"/>: a black box with a
    /// smaller white one on it is a frame (#1669).
    /// </summary>
    private static bool StandsOnLight(PageContentWalk.Glyph glyph, PageShape below, List<PageShape> shapes)
    {
        return PageContentWalk.Points(glyph.Cell).All(point =>
        {
            for (var i = shapes.Count - 1; i >= 0 && shapes[i].Order > below.Order; i--)
                if (shapes[i].Order < glyph.DrawnBeforeOrder && shapes[i].Contains(point.X, point.Y))
                    return shapes[i].Hides && shapes[i].Color is { } color && !color.IsDark(DarkFillThreshold);
            return false;
        });
    }

    private static string DescribeCover(PageShape? cover)
    {
        if (cover == null)
            return "a later drawing";
        if (cover.IsPicture)
            return cover.AuditName ?? "image";
        if (cover.Path.IsRectangle && cover.Color is { } color)
            return $"{color.Describe()} filled rectangle";
        return cover.Name;
    }

    private sealed class AuditBlock
    {
        private readonly TextJoiner _text = new();
        private readonly List<HiddenWord> _words = [];
        private PdfRectangle _area;
        private readonly PageContentWalk.Glyph _first;
        private PageContentWalk.Glyph _last;
        private readonly bool _isScanText;

        public HiddenTextAuditHit Hit { get; private set; }

        public AuditBlock(PageContentWalk.Glyph first, bool isScanText)
        {
            _isScanText = isScanText;
            _first = first;
            _last = first;
            _area = first.Cell;
            AddText(first);
            Hit = MakeHit();
        }

        public bool Continues(PageContentWalk.Glyph glyph, bool isScanText) => isScanText == _isScanText && glyph.State == _last.State && glyph.Cover?.Name == _last.Cover?.Name
            && ((glyph.Cover != null && ReferenceEquals(glyph.Cover, _last.Cover)) || PageContentWalk.IsNear(_area, glyph.Cell) || IsOnNextLine(glyph.Cell));

        /// <summary>A passage that begins in the middle of a line goes on at the left, where nothing of it stood so far.</summary>
        private bool IsOnNextLine(PdfRectangle cell) =>
            cell.Right < _last.Cell.Left && cell.Top <= _last.Cell.Top && cell.Top >= _last.Cell.Bottom - 2 * Math.Max(cell.Height, 1);

        public void Add(PageContentWalk.Glyph glyph)
        {
            if (ReferenceEquals(glyph, _first))
                return;
            _last = glyph;
            _area = PlaceList.Union(_area, glyph.Cell);
            AddText(glyph);
            Hit = MakeHit();
        }

        private void AddText(PageContentWalk.Glyph glyph)
        {
            var before = _text.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore);
            if (_isScanText)
                return;
            var cover = glyph.Cover?.Path.Bounds.Normalize();
            if (_words.Count > 0 && before == null && _words[^1] is var word && word.Cover == cover)
            {
                _words[^1] = word with { Text = word.Text + glyph.Text, Area = PlaceList.Union(word.Area, glyph.Cell) };
                return;
            }
            var cell = glyph.Cell.Normalize();
            var from = before == ' ' && _words[^1].Area.Right < cell.Left ? _words[^1].Area.Right : cell.Left;
            _words.Add(new HiddenWord(glyph.Text, new PdfRectangle(from, cell.Bottom, cell.Right, cell.Top), cover));
        }

        private HiddenTextAuditHit MakeHit()
        {
            var why = _last.State switch
            {
                PageContentWalk.GlyphState.Covered => DescribeCover(_last.Cover),
                PageContentWalk.GlyphState.BackgroundColored =>
                    $"low-contrast text ({_last.Fill.Describe()}) on the background",
                PageContentWalk.GlyphState.Clipped => "clipped away: outside the area its part of the page draws in",
                _ => _last.TextRenderMode == 7
                    ? "invisible text (render mode 7, clip only) — extractable, never painted"
                    : "invisible text (render mode 3) — extractable, never painted; the shape of an OCR layer",
            };
            var obstruction = _last.Cover?.Path.Bounds.Normalize();
            return new HiddenTextAuditHit(_text.ToString(), _area, why, obstruction, _isScanText)
            {
                Words = _words,
                IsUnderWhite = _last.State == PageContentWalk.GlyphState.Covered && _last.Cover?.Color?.IsNearlyWhite == true,
            };
        }
    }
}
