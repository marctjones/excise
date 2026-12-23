using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where each rendered page has photos, as fractions of the page as shown (#2615). Every render
/// records them, whether pages are dark or not, so turning dark pages on renders nothing again.
/// UI thread only.
/// </summary>
/// <remarks>
/// Keyed weakly by the page's own dictionary: the areas follow a page that moves and go with the
/// document. Kept per resolution, as the bitmaps are, because a photo's edges sit on that
/// resolution's pixels. Never cleared, because either view may still show a bitmap it cached; after
/// <see cref="PagesChanged"/> a page's next render replaces them.
/// </remarks>
internal sealed class PagePhotos
{
    // Pieces of cut-up pictures add up. Past this a page keeps the areas it has.
    private const int MaxAreas = 256;
    private const int MaxResolutions = 16;

    private readonly ConditionalWeakTable<PdfDictionary, List<Drawn>> _pages = new();
    private int _generation;

    /// <summary>What the renders of one page at one resolution and rotation drew.</summary>
    private sealed class Drawn(int dpi, int rotation)
    {
        internal int Dpi { get; } = dpi;
        internal int Rotation { get; } = rotation;
        internal int Generation { get; set; }
        internal List<(Rect Area, PhotoVerdict Verdict)> Pictures { get; } = [];
        internal IReadOnlyList<Rect> Shown { get; set; } = [];
    }

    /// <param name="wholePage">The render drew all of the page; false for a band, which adds to what is known.</param>
    internal void Record(PdfPage page, int dpi, ICollection<DrawnPicture> pictures, bool wholePage)
    {
        var renders = _pages.GetValue(page.Dictionary, static _ => []);
        var drawn = renders.Find(d => d.Dpi == dpi && d.Rotation == page.Rotation);
        if (drawn == null)
        {
            if (renders.Count == MaxResolutions)
                renders.RemoveAt(0);
            renders.Add(drawn = new Drawn(dpi, page.Rotation) { Generation = _generation });
        }
        if (wholePage || drawn.Generation != _generation)
            drawn.Pictures.Clear();
        drawn.Generation = _generation;

        foreach (var picture in pictures)
        {
            // Bands cut a picture differently as the reader scrolls: keep only its largest pieces.
            var area = new Rect(picture.Area.Left, picture.Area.Top, picture.Area.Width, picture.Area.Height);
            if (drawn.Pictures.Exists(p => p.Verdict == picture.Verdict && p.Area.Contains(area)))
                continue;
            drawn.Pictures.RemoveAll(p => p.Verdict == picture.Verdict && area.Contains(p.Area));
            if (drawn.Pictures.Count < MaxAreas)
                drawn.Pictures.Add((area, picture.Verdict));
        }
    }

    /// <summary>The page's photos at this resolution. The same list while they are the same, so nothing redraws for it.</summary>
    internal IReadOnlyList<Rect> On(PdfPage page, int dpi)
    {
        if (!_pages.TryGetValue(page.Dictionary, out var renders))
            return [];
        // A placeholder comes from the other view, which may use another resolution.
        var drawn = renders.Find(d => d.Dpi == dpi && d.Rotation == page.Rotation)
            ?? renders.FindLast(d => d.Rotation == page.Rotation);
        if (drawn == null)
            return [];
        var photos = drawn.Pictures.Where(p => p.Verdict.IsPhoto).Select(p => p.Area).ToList();
        if (!drawn.Shown.SequenceEqual(photos))
            drawn.Shown = photos;
        return drawn.Shown;
    }

    /// <summary>Pages may have new content: their next render replaces what is known.</summary>
    internal void PagesChanged() => _generation++;
}
