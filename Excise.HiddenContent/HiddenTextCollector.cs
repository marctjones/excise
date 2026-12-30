using Excise.Core.Document;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// Turns a finished drawing-order walk into hidden-text blocks. Coverage,
/// background colour and outside content are decided on
/// <see cref="PageContentWalk"/>; this owner groups the glyphs that walk
/// already judged.
/// </summary>
internal static class HiddenTextCollector
{
    /// <summary>What a page hides beyond this goes in one block for each way of hiding.</summary>
    private const int MaxBlocksPerPage = 50;

    /// <summary>Letters beyond which a scan's words are cut. A page of small print has about 10,000 letters.</summary>
    private const int MostScanWords = 30_000;

    internal static void Collect(PageContentWalk walk, DrawPage? drawPage)
    {
        // A scan: pictures at least half as wide as the page that together fill half of it. The invisible text on
        // them, or the text they are laid over, is what makes the scan searchable, not something hidden.
        var pageArea = walk.Visible.Width * walk.Visible.Height;
        var scans = walk.Pictures.Where(p => p.Width >= walk.Visible.Width / 2).ToList();
        var isScan = scans.Sum(p => p.Width * p.Height) >= pageArea / 2;

        if (isScan)
            CollectScanText(walk, [.. walk.Glyphs.Where(g => g.State != PageContentWalk.GlyphState.Visible && IsScanText(g, scans))], drawPage);

        var blocks = new List<Block>();
        var rest = new Dictionary<(PageContentWalk.GlyphState, bool, string?), Block>();
        Block? current = null;
        foreach (var glyph in walk.Glyphs)
        {
            if (glyph.State == PageContentWalk.GlyphState.Visible)
                continue;
            if (glyph is { IsScanText: true, IsOnBlank: false })
                continue;

            if (current?.Continues(glyph) != true)
            {
                // Past the limit, what is hidden in the same way is one row wherever it is.
                var way = (glyph.State, glyph.IsOnBlank, glyph.Cover?.Name);
                if (blocks.Count < MaxBlocksPerPage || !rest.TryGetValue(way, out current))
                {
                    current = new Block(glyph);
                    if (blocks.Count >= MaxBlocksPerPage)
                        rest[way] = current;
                    blocks.Add(current);
                }
            }
            current.Add(glyph);
            glyph.Mark?.Kind = KindOf(glyph);
        }
        walk.HiddenText.AddRange(blocks.Select(b => b.ToHiddenText()));
    }

    private static void CollectScanText(PageContentWalk walk, List<PageContentWalk.Glyph> glyphs, DrawPage? drawPage)
    {
        if (glyphs.Count == 0)
            return;
        var text = new TextJoiner(MostScanWords);
        var area = glyphs[0].Cell;
        var words = new List<List<PageContentWalk.Glyph>>();
        foreach (var glyph in glyphs)
        {
            glyph.IsScanText = true;
            glyph.Mark?.Kind = HiddenContentKind.ScanTextLayer;
            area = PlaceList.Union(area, glyph.Cell);
            if (text.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore) != null || words.Count == 0)
                words.Add([]);
            words[^1].Add(glyph);
        }
        (walk.ScanText, walk.ScanWords) = (area, text.ToString());
        if (drawPage != null)
            BlankScanWords.Mark(words, drawPage(walk.Page, walk.CancellationToken));
    }

    private static HiddenContentKind KindOf(PageContentWalk.Glyph glyph) => glyph.State switch
    {
        _ when glyph.IsOnBlank => HiddenContentKind.ScanTextOnBlank,
        PageContentWalk.GlyphState.Covered => HiddenContentKind.CoveredText,
        PageContentWalk.GlyphState.BackgroundColored => HiddenContentKind.BackgroundColoredText,
        PageContentWalk.GlyphState.Clipped => HiddenContentKind.ClippedText,
        _ => HiddenContentKind.InvisibleText,
    };

    private sealed class Block(PageContentWalk.Glyph first)
    {
        private readonly TextJoiner _text = new();
        private PdfRectangle _area = first.Cell;
        private PageContentWalk.Glyph _last = first;

        public bool Continues(PageContentWalk.Glyph glyph) => glyph.State == _last.State
            && glyph.IsOnBlank == _last.IsOnBlank && glyph.Cover?.Name == _last.Cover?.Name
            && ((glyph is { Cover: not null, IsOnBlank: false } && ReferenceEquals(glyph.Cover, _last.Cover)) || PlaceList.IsNear(_area, glyph.Cell));

        public void Add(PageContentWalk.Glyph glyph)
        {
            _last = glyph;
            _area = PlaceList.Union(_area, glyph.Cell);
            _text.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore);
        }

        public HiddenTextBlock ToHiddenText()
        {
            var why = _last.State switch
            {
                _ when _last.IsOnBlank => Messages.TheScanShowsNoTextHere,
                PageContentWalk.GlyphState.Covered => MessageText.Format(Messages.CoveredBy, _last.Cover?.Name),
                PageContentWalk.GlyphState.BackgroundColored => Messages.NearlyTheSameColorAsWhat,
                PageContentWalk.GlyphState.Clipped => Messages.OutsideTheAreaItsPartOf,
                _ => Messages.SetToBeInvisible,
            };
            return new HiddenTextBlock(KindOf(_last), why, _text.ToString(), _area);
        }
    }

    private static bool IsScanText(PageContentWalk.Glyph glyph, List<PdfRectangle> scans)
    {
        if (glyph.State == PageContentWalk.GlyphState.Covered)
            return glyph.Cover is { IsPicture: true } cover && scans.Any(cover.Path.Bounds.Contains);
        double x = (glyph.Cell.Left + glyph.Cell.Right) / 2, y = (glyph.Cell.Bottom + glyph.Cell.Top) / 2;
        return glyph.State == PageContentWalk.GlyphState.Invisible && scans.Any(s => s.Contains(x, y));
    }
}
