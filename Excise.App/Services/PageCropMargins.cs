using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Services;

/// <summary>A page's own /CropBox entry as it is in the file; null when the page has none.</summary>
internal sealed record PageCropBox(int PageIndex, PdfObject? Box);

/// <summary>
/// How much a crop trims from each edge of a page as it is shown, in points (#2375). Margins, not a
/// rectangle, so one crop fits pages of another size or rotation: the scanned edge the user cut off
/// one page is cut off the same edge of the others.
/// </summary>
internal readonly record struct PageCropMargins(double Left, double Top, double Right, double Bottom)
{
    /// <summary>A crop smaller than this, a sixth of an inch, is a slip of the pointer.</summary>
    internal const double MinimumSide = 12;

    /// <param name="page">The page the area was drawn on.</param>
    /// <param name="keep">The area to keep, in the page's content points.</param>
    public static PageCropMargins FromKeptArea(PdfPage page, PdfRectangle keep)
    {
        var box = page.EffectiveCropBox;
        double left = Math.Max(0, keep.Left - box.Left), right = Math.Max(0, box.Right - keep.Right);
        double bottom = Math.Max(0, keep.Bottom - box.Bottom), top = Math.Max(0, box.Top - keep.Top);
        // /Rotate turns the page clockwise: at 90 the content's left edge is shown at the top.
        return page.Rotation switch
        {
            90 => new(Left: bottom, Top: left, Right: top, Bottom: right),
            180 => new(Left: right, Top: bottom, Right: left, Bottom: top),
            270 => new(Left: top, Top: right, Right: bottom, Bottom: left),
            _ => new(left, top, right, bottom),
        };
    }

    /// <summary>What these margins leave of <paramref name="page"/>, in its content points; null when too little is left.</summary>
    public PdfRectangle? KeptArea(PdfPage page)
    {
        double width = page.VisualWidth - Left - Right, height = page.VisualHeight - Top - Bottom;
        if (width < MinimumSide || height < MinimumSide)
            return null;
        // Visual space: origin top-left, y down.
        return page.ToContentStreamCoordinates(new PdfRectangle(Left, Top, Left + width, Top + height)).Normalize();
    }
}
