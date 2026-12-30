using Avalonia.Media;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;
using System;

namespace Excise.App.ViewModels;

/// <summary>What to place with the click-to-place frame (#2586), and what to do with where it lands.</summary>
/// <param name="ItemName">What is being placed, as a sentence names it: "signature", "check mark".</param>
/// <param name="Preview">The item as it will look, drawn inside the frame.</param>
/// <param name="Width">Starting width in points, as seen on the screen.</param>
/// <param name="Height">Starting height in points, as seen on the screen.</param>
/// <param name="Commit">Writes the item to the page: 1-based page and rectangle in PDF content points.</param>
internal sealed record PlacementRequest(
    string ItemName, IImage? Preview, double Width, double Height, Action<int, PdfRectangle> Commit)
{
    /// <summary>Runs when the item is dropped instead of written.</summary>
    public Action? Cancelled { get; init; }

    /// <summary>Open the frame already put down here (moving an item, or fitting one to a form's box).</summary>
    public (int PageNumber, PdfRectangle Rect)? StartAt { get; init; }

    /// <summary>
    /// A click elsewhere finishes this item and puts the next one down there, until Escape. For
    /// marks placed several at a time.
    /// </summary>
    public bool Repeats { get; init; }

    /// <summary>The item cannot be dragged to another page: it is on this one already.</summary>
    public bool StaysOnPage { get; init; }

    /// <summary>A signature picture, which a flattened copy fixes in place (#2589).</summary>
    public bool IsSignature { get; init; }

    /// <summary>Of a signature picture: it is of initials.</summary>
    public bool IsInitials { get; init; }

    /// <summary>Saving the document drops the item instead of writing it: it is not part of the document (#2557).</summary>
    public bool IsDroppedBySaving { get; init; }

    /// <summary>Told the item's size, in points, when it is written, so the next one starts at it.</summary>
    public Action<double, double>? SizeUsed { get; init; }
}

/// <summary>A corner of the frame, as seen on the screen.</summary>
internal enum PlacementCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// The click-to-place frame (#2586), bound by <c>Views/PagePlacementView.axaml</c>. The item follows
/// the pointer until a click puts it down; then it can be dragged, resized by a corner with its
/// proportions kept, or nudged with the arrow keys. Nothing is in the document until it is finished.
/// </summary>
/// <remarks>
/// The box is held in the page's visual points (<see cref="PdfCoordinateSpace.VisualPoints"/>: as seen,
/// y down, any <c>/Rotate</c> applied), so moving and resizing need no rotation arithmetic.
/// <see cref="PdfCoordinateMapper"/> converts at the edges: pointer positions coming in, the
/// rectangle going out.
/// </remarks>
internal sealed class PagePlacementViewModel : ReactiveObject
{
    /// <summary>The shorter side is never made smaller than this, in points.</summary>
    internal const double MinimumSide = 6;

    private readonly Func<int, PdfPage?> _pageAt;
    private readonly double _aspect;
    private (double X, double Y) _grab;
    private PlacementCorner? _resizing;

    public PagePlacementViewModel(PlacementRequest request, Func<int, PdfPage?> pageAt, int pageNumber)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(pageAt);
        if (!(request.Width > 0) || !(request.Height > 0))
            throw new ArgumentException("The item needs a size.", nameof(request));

        Request = request;
        _pageAt = pageAt;
        PageNumber = pageNumber;
        Width = request.Width;
        Height = request.Height;

        if (request.StartAt is { } start && pageAt(start.PageNumber) is { } page)
        {
            PageNumber = start.PageNumber;
            var box = PdfCoordinateMapper.ToVisualPoints(page, PdfPageRect.FromContentPoints(start.PageNumber, start.Rect.Normalize()));
            (X, Y, Width, Height) = (box.X, box.Y, box.Width, box.Height);
            IsPlaced = true;
        }
        else if (pageAt(pageNumber) is { } shown)
        {
            var (pageWidth, pageHeight) = VisualSize(shown);
            FitToPage(pageWidth, pageHeight);
            CenterOn(pageWidth / 2, pageHeight / 2);
        }
        _aspect = Width / Height;
    }

    public PlacementRequest Request { get; }

    /// <summary>1-based page the frame is on.</summary>
    public int PageNumber { get; private set; }

    /// <summary>The frame's left edge, in the page's visual points.</summary>
    public double X { get; private set; }

    /// <summary>The frame's top edge, in the page's visual points.</summary>
    public double Y { get; private set; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    /// <summary>Whether the item has been put down; until then it follows the pointer.</summary>
    public bool IsPlaced { get; private set; }

    /// <summary>Whether a drag that began on the frame is moving or resizing it.</summary>
    public bool IsDragging { get; private set; }

    public IImage? Preview => Request.Preview;

    /// <summary>The frame's accessible name.</summary>
    public string AccessibleName => UiText.Format(Strings.Placing, Request.ItemName);

    /// <summary>What the status bar says while the frame is open.</summary>
    public string Instructions => (IsPlaced, Request.Repeats) switch
    {
        (false, true) => UiText.Format(Strings.ClickWhereTheGoesEscTo, Request.ItemName),
        (false, false) => UiText.Format(Strings.ClickWhereTheGoesEscToCancel, Request.ItemName),
        (true, true) => Strings.ClickForAnotherDragToMove,
        _ => Strings.DragToMoveDragACornerToResize,
    };

    private double _widthDips;

    /// <summary>On-screen width, set by the window.</summary>
    public double WidthDips { get => _widthDips; set => this.RaiseAndSetIfChanged(ref _widthDips, value); }

    private double _heightDips;

    /// <summary>On-screen height, set by the window.</summary>
    public double HeightDips { get => _heightDips; set => this.RaiseAndSetIfChanged(ref _heightDips, value); }

    /// <summary>Raised when the frame moved, changed size, changed page or was put down.</summary>
    public event EventHandler? FrameChanged;

    /// <summary>The frame in PDF content points: the annotation's <c>/Rect</c>. Null when its page is gone.</summary>
    public PdfRectangle? ContentRect => _pageAt(PageNumber) is { } page
        ? PdfCoordinateMapper.ToContentPoints(page, PdfPageRect.VisualPoints(PageNumber, X, Y, Width, Height)).ToPdfRectangle()
        : null;

    /// <summary>
    /// The pointer is over content point (<paramref name="pdfX"/>, <paramref name="pdfY"/>): the item
    /// follows it, or the drag in progress moves or resizes the frame.
    /// </summary>
    public void PointerAt(int pageNumber, double pdfX, double pdfY)
    {
        if (IsPlaced && !IsDragging)
            return;
        // A resize stays on the page it began on; a move may go to the next page.
        if ((_resizing != null || Request.StaysOnPage) && pageNumber != PageNumber)
            return;
        if (_pageAt(pageNumber) is not { } page)
            return;

        var (x, y) = ToVisual(page, pageNumber, pdfX, pdfY);
        PageNumber = pageNumber;
        if (_resizing is { } corner)
            ResizeTo(page, corner, x, y);
        else
            MoveCenterTo(page, x + _grab.X, y + _grab.Y);
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Put the item down where it is.</summary>
    public void PutDown()
    {
        IsPlaced = true;
        IsDragging = false;
        _grab = default;
        _resizing = null;
        RaisePlacedChanged();
    }

    /// <summary>Put the next item down with its middle at a content point, at the size of the last.</summary>
    public void PutDownAt(int pageNumber, double pdfX, double pdfY)
    {
        IsPlaced = false;
        _grab = default;
        PointerAt(pageNumber, pdfX, pdfY);
        PutDown();
    }

    /// <summary>Pick the item up again, so it follows the pointer.</summary>
    public void PickUp()
    {
        IsPlaced = false;
        IsDragging = false;
        _grab = default;
        _resizing = null;
        RaisePlacedChanged();
    }

    /// <summary>A press on the frame, or on one of its corners, begins a drag.</summary>
    public void BeginDrag(int pageNumber, double pdfX, double pdfY, PlacementCorner? corner)
    {
        if (!IsPlaced || pageNumber != PageNumber || _pageAt(pageNumber) is not { } page)
            return;
        var (x, y) = ToVisual(page, pageNumber, pdfX, pdfY);
        _resizing = corner;
        _grab = corner == null ? (X + Width / 2 - x, Y + Height / 2 - y) : default;
        IsDragging = true;
    }

    public void EndDrag()
    {
        IsDragging = false;
        _resizing = null;
        _grab = default;
    }

    /// <summary>Move by an amount as seen on the screen, in points. An item not yet put down is put down.</summary>
    public void Nudge(double right, double down)
    {
        if (_pageAt(PageNumber) is not { } page)
            return;
        if (!IsPlaced)
            PutDown();
        MoveCenterTo(page, X + Width / 2 + right, Y + Height / 2 + down);
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Grow or shrink about the middle: the keyboard's way to resize.</summary>
    public void ScaleBy(double factor)
    {
        if (_pageAt(PageNumber) is not { } page)
            return;
        if (!IsPlaced)
            PutDown();
        var (pageWidth, pageHeight) = VisualSize(page);
        var (centerX, centerY) = (X + Width / 2, Y + Height / 2);
        SetWidth(Width * factor, pageWidth, pageHeight);
        MoveCenterTo(page, centerX, centerY);
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ResizeTo(PdfPage page, PlacementCorner corner, double x, double y)
    {
        var (pageWidth, pageHeight) = VisualSize(page);
        var right = X + Width;
        var bottom = Y + Height;
        var left = corner is PlacementCorner.TopLeft or PlacementCorner.BottomLeft;
        var top = corner is PlacementCorner.TopLeft or PlacementCorner.TopRight;

        // The opposite corner stays; the frame reaches the pointer on whichever side is farther.
        var wantWidth = left ? right - x : x - X;
        var wantHeight = top ? bottom - y : y - Y;
        SetWidth(
            Math.Max(wantWidth, wantHeight * _aspect),
            left ? right : pageWidth - X,
            top ? bottom : pageHeight - Y);
        if (left)
            X = right - Width;
        if (top)
            Y = bottom - Height;
    }

    /// <summary>Set the width, and the height with it, within a limit for each and the smallest size.</summary>
    private void SetWidth(double width, double maximumWidth, double maximumHeight)
    {
        var smallest = MinimumSide * Math.Max(1, _aspect);
        var largest = Math.Min(maximumWidth, maximumHeight * _aspect);
        Width = Math.Min(Math.Max(width, smallest), Math.Max(largest, smallest));
        Height = Width / _aspect;
    }

    private void MoveCenterTo(PdfPage page, double x, double y)
    {
        var (pageWidth, pageHeight) = VisualSize(page);
        CenterOn(x, y);
        X = Math.Clamp(X, 0, Math.Max(0, pageWidth - Width));
        Y = Math.Clamp(Y, 0, Math.Max(0, pageHeight - Height));
    }

    private void CenterOn(double x, double y)
    {
        X = x - Width / 2;
        Y = y - Height / 2;
    }

    private void FitToPage(double pageWidth, double pageHeight)
    {
        var scale = Math.Min(1, Math.Min(pageWidth / Width, pageHeight / Height));
        Width *= scale;
        Height *= scale;
    }

    private static (double X, double Y) ToVisual(PdfPage page, int pageNumber, double pdfX, double pdfY)
    {
        var point = PdfCoordinateMapper.ToVisualPoints(
            page, PdfPageRect.FromContentPoints(pageNumber, new PdfRectangle(pdfX, pdfY, pdfX, pdfY)));
        return (point.X, point.Y);
    }

    /// <summary>The page's size as seen: its visible box, turned by <c>/Rotate</c>.</summary>
    internal static (double Width, double Height) VisualSize(PdfPage page)
    {
        var box = page.EffectiveCropBox;
        return page.Rotation is 90 or 270 ? (box.Height, box.Width) : (box.Width, box.Height);
    }

    private void RaisePlacedChanged()
    {
        this.RaisePropertyChanged(nameof(IsPlaced));
        this.RaisePropertyChanged(nameof(Instructions));
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }
}
