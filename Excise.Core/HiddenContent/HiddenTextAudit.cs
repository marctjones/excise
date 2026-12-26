using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;

namespace Excise.Core.HiddenContent;

/// <summary>
/// Turns a finished <see cref="PageContentWalk"/> into the hidden-text audit:
/// covered or low-contrast runs, dark fills, and readable text on a
/// redaction-shaped box. It does not walk the page again.
/// </summary>
internal static class HiddenTextAudit
{
    internal static void Collect(PageContentWalk walk)
    {
        const double darkBoxMaxComponent = 0.25;
        const double darkFillThreshold = 0.35;
        const double redactionBoxAreaRatio = 4.0;

        var darkBoxes = walk.Shapes.FindAll(shape => shape.Hides && shape.Color is { } color
            && color.R <= darkBoxMaxComponent && color.G <= darkBoxMaxComponent && color.B <= darkBoxMaxComponent);
        foreach (var box in darkBoxes)
            walk.DarkFilledBoxes.Add(box.Path.Bounds.Normalize());

        var blocks = new List<AuditBlock>();
        AuditBlock? current = null;
        foreach (var glyph in walk.Glyphs)
        {
            // Nearly white fills are paper-coloured, not a covering redaction (#2819 keeps this detector rule),
            // unless the text is in a dark box or frame.
            if (glyph.State == PageContentWalk.GlyphState.Visible
                || (glyph.State == PageContentWalk.GlyphState.Covered && glyph.Cover?.Color?.IsNearlyWhite == true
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
        foreach (var block in blocks)
            walk.AuditHits.Add(block.Hit);

        TextJoiner? failedText = null;
        PdfRectangle failedArea = default;
        PdfRectangle failedBox = default;
        string? failedWhy = null;
        PageShape? failedShape = null;

        void FlushFailed()
        {
            if (failedText == null || failedWhy == null)
                return;
            // Judge the box against the whole run, not each letter: a box sized to a word is
            // many times one glyph and still a failed redaction (#1180).
            var text = failedArea.Normalize();
            var textArea = Math.Max(1e-6, text.Width * text.Height);
            var boxArea = Math.Max(0, failedBox.Width) * Math.Max(0, failedBox.Height);
            if (boxArea <= redactionBoxAreaRatio * textArea)
                walk.FailedRedactions.Add(new HiddenTextAuditHit(failedText.ToString(), failedArea, failedWhy, failedBox));
            failedText = null;
            failedWhy = null;
            failedShape = null;
        }

        foreach (var glyph in walk.Glyphs)
        {
            PageShape? on = null;
            FillColour fill = default;
            if (glyph.State == PageContentWalk.GlyphState.Visible)
            {
                foreach (var shape in walk.Shapes)
                {
                    if (shape.Order >= glyph.DrawnBeforeOrder || !shape.Hides || shape.Color is not { } color)
                        continue;
                    if (!color.IsDark(darkFillThreshold))
                        continue;
                    if (PageContentWalk.Distance(glyph.Fill, color) < PageContentWalk.SameColorDistance)
                        continue;
                    if (!PageContentWalk.IsCovered(glyph.Cell, shape) || StandsOnLight(glyph, shape, walk.Shapes, darkFillThreshold))
                        continue;
                    on = shape;
                    fill = color;
                    break;
                }
            }

            if (on == null)
            {
                FlushFailed();
                continue;
            }

            if (failedShape == null || !ReferenceEquals(failedShape, on))
            {
                FlushFailed();
                failedText = new TextJoiner();
                failedArea = glyph.Cell;
                failedBox = on.Path.Bounds.Normalize();
                failedWhy = $"readable text ({glyph.Fill.Describe()}) on a redaction-shaped {fill.Describe()} fill";
                failedShape = on;
            }
            else
            {
                failedArea = PlaceList.Union(failedArea, glyph.Cell);
            }
            failedText!.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore);
        }
        FlushFailed();
    }

    /// <summary>
    /// Whether something light lies between the letter and the dark <paramref name="below"/>: a black box with a
    /// smaller white one on it is a frame (#1669).
    /// </summary>
    private static bool StandsOnLight(PageContentWalk.Glyph glyph, PageShape below, IReadOnlyList<PageShape> shapes, double darkness)
    {
        return PageContentWalk.Points(glyph.Cell).All(point =>
        {
            for (var i = shapes.Count - 1; i >= 0 && shapes[i].Order > below.Order; i--)
                if (shapes[i].Order < glyph.DrawnBeforeOrder && shapes[i].Contains(point.X, point.Y))
                    return shapes[i].Hides && shapes[i].Color is { } color && !color.IsDark(darkness);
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
            _text.Add(first.Text, first.Cell, first.SpaceBefore);
            Hit = MakeHit();
        }

        public bool Continues(PageContentWalk.Glyph glyph, bool isScanText) => isScanText == _isScanText && glyph.State == _last.State && glyph.Cover?.Name == _last.Cover?.Name
            && ((glyph.Cover != null && ReferenceEquals(glyph.Cover, _last.Cover)) || PageContentWalk.IsNear(_area, glyph.Cell));

        public void Add(PageContentWalk.Glyph glyph)
        {
            if (ReferenceEquals(glyph, _first))
                return;
            _last = glyph;
            _area = PlaceList.Union(_area, glyph.Cell);
            _text.Add(glyph.Text, glyph.Cell, glyph.SpaceBefore);
            Hit = MakeHit();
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
            return new HiddenTextAuditHit(_text.ToString(), _area, why, obstruction, _isScanText);
        }
    }
}
