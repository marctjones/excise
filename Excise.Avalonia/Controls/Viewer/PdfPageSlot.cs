using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Platform;
using global::Avalonia.Reactive;
using global::Avalonia.Threading;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.Avalonia.Controls;


/// <summary>
/// One rendered grid cell of a continuous-view page (#848), in page-local DIPs
/// (the Border's own coordinate space). Immutable: a tile is created only once
/// its bitmap is ready, and its grid position never changes — the whole point of
/// the content-addressed grid is that a cell painted at its position is always
/// correct for that position. Bound one-per-Image by the DataTemplate.
/// </summary>
/// <summary>
/// One page in the continuous (reading) view. Observable so the data-template's
/// Border size and single displayed <see cref="Bitmap"/> update as zoom changes
/// and the page renders. The grid of tiles is rendered and cached per cell
/// (bounded memory, never-stale coverage — #848), but they are COMPOSITED into
/// this one bitmap for display, so there is exactly one Image per page and hence
/// no inter-tile seams.
/// </summary>
internal sealed class PdfPageSlot : INotifyPropertyChanged
{
    private double _displayWidth;
    private double _displayHeight;
    private double _topDip;
    private double _tileDisplayX;
    private double _tileDisplayY;
    private double _tileDisplayWidth;
    private double _tileDisplayHeight;
    private WriteableBitmap? _bitmap;
    private IReadOnlyList<PdfSearchHighlight> _searchRects = Array.Empty<PdfSearchHighlight>();
    private IReadOnlyList<global::Avalonia.Rect> _redactionMarks = [];
    private IReadOnlyList<global::Avalonia.Rect> _photoAreas = [];

    internal PdfPageSlot(int pageNumber, double widthPt, double heightPt, double zoom)
    {
        PageNumber = pageNumber;
        WidthPt = widthPt;
        HeightPt = heightPt;
        ApplyZoom(zoom);
    }

    public int PageNumber { get; }
    public double WidthPt { get; }
    public double HeightPt { get; }

    /// <summary>The page's /Rotate when laid out; a 180° turn keeps the size (#1876).</summary>
    internal int Rotation { get; init; }

    /// <summary>
    /// Text-selection highlight rectangles for this page, in page-local DIPs
    /// (the Border's own coordinate space), bound by the continuous-view
    /// DataTemplate to a Canvas overlay (#815). Populated by the continuous
    /// selection gesture; empty when nothing on this page is selected.
    /// </summary>
    internal System.Collections.ObjectModel.ObservableCollection<PdfSelectionHighlight> SelectionRects { get; } = new();

    /// <summary>
    /// Search-match highlight rectangles for this page, in page-local DIPs (#2523), bound by the
    /// continuous-view DataTemplate to one <see cref="SearchHighlightLayer"/> (#2516). Set whole,
    /// once per change, while the slot is realized, from the viewer's search highlights.
    /// </summary>
    public IReadOnlyList<PdfSearchHighlight> SearchRects
    {
        get => _searchRects;
        internal set => Set(ref _searchRects, value);
    }

    /// <summary>The search-highlight generation and zoom <see cref="SearchRects"/> were built for; -1 = none.</summary>
    internal int SearchRectsVersion { get; set; } = -1;

    internal double SearchRectsZoom { get; set; } = double.NaN;

    /// <summary>The page's areas marked for redaction, in page-local DIPs (#2568), set whole like <see cref="SearchRects"/>.</summary>
    public IReadOnlyList<global::Avalonia.Rect> RedactionMarks
    {
        get => _redactionMarks;
        internal set => Set(ref _redactionMarks, value);
    }

    /// <summary>The photos in <see cref="Bitmap"/>, as fractions of the page, which dark pages leave alone (#2615).</summary>
    public IReadOnlyList<global::Avalonia.Rect> PhotoAreas
    {
        get => _photoAreas;
        internal set => Set(ref _photoAreas, value);
    }

    internal int RedactionMarksVersion { get; set; } = -1;

    /// <summary>The host's notes at boxes of the page, set whole like <see cref="SearchRects"/>.</summary>
    public IReadOnlyList<PlacedMarkNote> MarkNotes
    {
        get => _markNotes;
        internal set => Set(ref _markNotes, value);
    }

    private IReadOnlyList<PlacedMarkNote> _markNotes = [];

    internal int MarkNotesVersion { get; set; }

    internal double MarkNotesZoom { get; set; } = double.NaN;

    /// <summary>What the tools draw on this page; null until one of them needs it.</summary>
    public PageOverlay? Overlay
    {
        get => _overlay;
        internal set => Set(ref _overlay, value);
    }

    private PageOverlay? _overlay;

    internal double RedactionMarksZoom { get; set; } = double.NaN;

    /// <summary>
    /// The fillable AcroForm inputs for this page, positioned in page-local DIPs
    /// (#1807). Filled only while the slot is realized and emptied when it
    /// scrolls away, so a 400-page form never holds 400 pages of text boxes.
    /// </summary>
    internal System.Collections.ObjectModel.ObservableCollection<global::Avalonia.Controls.Control> FormFieldControls { get; } = new();

    /// <summary>A field of the page has a value its composite does not draw yet (#2537).</summary>
    internal bool FieldsAwaitDrawing { get; set; }

    /// <summary>Zoom the current <see cref="FormFieldControls"/> were laid out for; NaN = none built.</summary>
    internal double FormFieldsBuiltForZoom { get; set; } = double.NaN;

    /// <summary>Cheap identity of the field set the controls were built from, to notice a changed page.</summary>
    internal int FormFieldsSignature { get; set; }

    internal double TopDip { get => _topDip; private set => Set(ref _topDip, value); }
    public double DisplayWidth { get => _displayWidth; private set => Set(ref _displayWidth, value); }
    public double DisplayHeight { get => _displayHeight; private set => Set(ref _displayHeight, value); }

    /// <summary>The composited band bitmap and where it sits in page-local DIPs.</summary>
    public WriteableBitmap? Bitmap { get => _bitmap; private set => Set(ref _bitmap, value); }
    public double TileDisplayX { get => _tileDisplayX; private set => Set(ref _tileDisplayX, value); }
    public double TileDisplayY { get => _tileDisplayY; private set => Set(ref _tileDisplayY, value); }
    public double TileDisplayWidth { get => _tileDisplayWidth; private set => Set(ref _tileDisplayWidth, value); }
    public double TileDisplayHeight { get => _tileDisplayHeight; private set => Set(ref _tileDisplayHeight, value); }

    /// <summary>
    /// Full tile key of the band the current <see cref="Bitmap"/> was composited
    /// for (the top-left cell's key stands in for the band + zoom). Lets the
    /// recompose skip rebuilding an identical band.
    /// </summary>
    internal PdfViewerControl.ContinuousTileKey CompositeKey { get; private set; }

    /// <summary>
    /// Overscan cells the current composite was published without (#2359): a
    /// page at a new zoom shows its viewport before its overscan has rendered.
    /// </summary>
    internal int CompositeMissingCells { get; private set; }

    /// <summary>Whether the composite still waits for overscan cells (#2359).</summary>
    internal bool CompositeIsPartial => CompositeMissingCells > 0;

    internal void ApplyZoom(double zoom)
    {
        var width = WidthPt * PdfViewerControl.PointsToDip * zoom;
        // #1975: a previous band remains visible until new tiles are ready.
        // Its placement must scale with the page, not clip at the old zoom.
        var scale = DisplayWidth > 0 ? width / DisplayWidth : 1;
        if (scale != 1)
        {
            // #2309: so must the form inputs, until the render pass rebuilds them for this zoom.
            foreach (var input in FormFieldControls)
            {
                Canvas.SetLeft(input, Canvas.GetLeft(input) * scale);
                Canvas.SetTop(input, Canvas.GetTop(input) * scale);
                input.Width *= scale;
                input.Height *= scale;
            }
        }
        if (Bitmap != null)
        {
            TileDisplayX *= scale;
            TileDisplayY *= scale;
            TileDisplayWidth *= scale;
            TileDisplayHeight *= scale;
        }
        Overlay?.ApplyZoom(zoom);
        DisplayWidth = width;
        DisplayHeight = HeightPt * PdfViewerControl.PointsToDip * zoom;
    }

    /// <summary>What the page list leaves free around the page: the gap below it, or the room above a page shown alone.</summary>
    public Thickness Surroundings { get => _surroundings; private set => Set(ref _surroundings, value); }

    private static readonly Thickness GapBelow = new(0, 0, 0, PdfViewerControl.PageGapDip);
    private Thickness _surroundings = GapBelow;

    /// <summary>Place the page as the only one shown, <paramref name="topDip"/> below the view's top.</summary>
    internal void PlaceAlone(double topDip)
    {
        TopDip = topDip;
        Surroundings = new Thickness(0, topDip, 0, 0);
    }

    internal void ApplyLayout(double topDip, double zoom)
    {
        TopDip = topDip;
        Surroundings = GapBelow;
        ApplyZoom(zoom);
        RowHeightDip = DisplayHeight;
        RowWidthDip = DisplayWidth;
        RowOffsetDip = 0;
    }

    /// <summary>The two-page row this slot sits in (#2313), or null in the one-page layout.</summary>
    internal PdfSpreadRow? Row { get; set; }

    /// <summary>Height of the slot's row: its own height, or the taller page of a two-page row (#2313).</summary>
    internal double RowHeightDip { get; private set; }

    /// <summary>Width of the slot's row, both pages and the gap between them (#2313).</summary>
    internal double RowWidthDip { get; private set; }

    /// <summary>The page's left edge within its row (#2313); 0 in the one-page layout.</summary>
    internal double RowOffsetDip { get; private set; }

    /// <summary>Place the slot in a two-page row (#2313). <see cref="ApplyZoom"/> must have run first.</summary>
    internal void ApplyRowGeometry(double topDip, double rowHeightDip, double rowOffsetDip, double rowWidthDip)
    {
        TopDip = topDip;
        Surroundings = GapBelow;
        RowHeightDip = rowHeightDip;
        RowOffsetDip = rowOffsetDip;
        RowWidthDip = rowWidthDip;
    }

    /// <summary>
    /// Publish a freshly composited band bitmap and its page-local DIP placement.
    /// The slot takes ownership of <paramref name="bitmap"/>; the composite it
    /// replaces is released once the binding has moved off it (#1466).
    /// </summary>
    internal void SetComposite(WriteableBitmap bitmap, PdfViewerControl.ContinuousTileKey compositeKey,
        double xDip, double yDip, double widthDip, double heightDip, int missingCells = 0)
    {
        var previous = _bitmap;
        CompositeKey = compositeKey;
        CompositeMissingCells = missingCells;
        TileDisplayX = xDip;
        TileDisplayY = yDip;
        TileDisplayWidth = widthDip;
        TileDisplayHeight = heightDip;
        Bitmap = bitmap;
        ReleaseAfterBindingMoves(previous, bitmap);
    }

    /// <summary>Keep showing the composite, but let the next recompose replace it even for the same band (#1876).</summary>
    internal void MarkCompositeStale() => CompositeKey = default;

    /// <summary>Stop showing a composite and release it once the binding has moved off it (#1466).</summary>
    internal void ClearComposite()
    {
        var previous = _bitmap;
        Bitmap = null;
        CompositeKey = default;
        CompositeMissingCells = 0;
        ReleaseAfterBindingMoves(previous, null);
    }

    /// <summary>
    /// Dispose a composite this slot no longer shows (#1466), but never
    /// synchronously.
    /// </summary>
    /// <remarks>
    /// A composite is bound to an Image (<c>{Binding Bitmap}</c>,
    /// PdfViewerControl.axaml), and Avalonia 12's <c>Bitmap.Dispose</c> releases
    /// its <c>IRef&lt;IBitmapImpl&gt;</c>: an Image still pointing at the
    /// disposed wrapper throws <see cref="ObjectDisposedException"/> on its next
    /// measure or render. By the time this runs, <see cref="Bitmap"/> has already
    /// changed and raised PropertyChanged, which the binding applies to
    /// <c>Image.Source</c> synchronously on the UI thread. The dispose is still
    /// posted at <see cref="DispatcherPriority.Background"/>, below the layout
    /// and render passes, so anything that picked up the old wrapper earlier in
    /// the same dispatcher turn finishes first. Frames the compositor already
    /// recorded are unaffected: render data holds its own cloned, ref-counted
    /// <c>IRef</c> to the pixels.
    /// <para>
    /// Every composite passes through <see cref="_bitmap"/> once —
    /// RecomposeSlotCore allocates a new one for each SetComposite — so each is
    /// posted at most once, and re-publishing the current instance posts
    /// nothing. If the dispatcher never runs the job (application shutdown), the
    /// bitmap falls back to the finalizer, as every composite did before.
    /// </para>
    /// </remarks>
    private static void ReleaseAfterBindingMoves(WriteableBitmap? previous, WriteableBitmap? current)
    {
        if (previous == null || ReferenceEquals(previous, current)) return;
        Dispatcher.UIThread.Post(previous.Dispose, DispatcherPriority.Background);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// One row of the two-page continuous layout (#2313): a left and a right page, either of
/// which may be missing (the cover page, or an odd last page). Both columns are
/// <see cref="ColumnWidth"/> wide so the spine stays put; each page is centred in its column.
/// </summary>
internal sealed class PdfSpreadRow : INotifyPropertyChanged
{
    private double _columnWidth;

    internal PdfSpreadRow(PdfPageSlot? left, PdfPageSlot? right)
    {
        Left = left;
        Right = right;
        if (left != null) left.Row = this;
        if (right != null) right.Row = this;
    }

    public PdfPageSlot? Left { get; }
    public PdfPageSlot? Right { get; }

    public double ColumnWidth
    {
        get => _columnWidth;
        internal set
        {
            if (_columnWidth.Equals(value)) return;
            _columnWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ColumnWidth)));
        }
    }

    internal IEnumerable<PdfPageSlot> Slots
    {
        get
        {
            if (Left != null) yield return Left;
            if (Right != null) yield return Right;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Group slots into rows. With a cover, page 1 sits alone on the right; an odd page
    /// left over at the end sits alone on the left.
    /// </summary>
    internal static List<PdfSpreadRow> Build(IReadOnlyList<PdfPageSlot> slots, bool coverAlone)
    {
        var rows = new List<PdfSpreadRow>((slots.Count / 2) + 1);
        var i = 0;
        if (coverAlone && slots.Count > 0)
        {
            rows.Add(new PdfSpreadRow(null, slots[0]));
            i = 1;
        }

        for (; i < slots.Count; i += 2)
            rows.Add(new PdfSpreadRow(slots[i], i + 1 < slots.Count ? slots[i + 1] : null));
        return rows;
    }
}
