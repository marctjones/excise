using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.App.Services;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.App.SingleView;

/// <summary>
/// The Sign panel, and putting what was chosen in it on the page with a finger (#2693). It is down from the
/// start: there is no pointer for it to follow.
/// </summary>
internal partial class SingleMainView
{
    private PagePlacementViewModel? _placement;

    // ── the panel ───────────────────────────────────────────────────────────

    private void OnSignClicked(object? sender, RoutedEventArgs e) => ShowSignSheet();

    private void ShowSignSheet()
    {
        if (_connected is not { } viewModel)
            return;

        Action close = () => { };
        var sign = new SignSheet(
            viewModel,
            choose: next =>
            {
                close();
                _ = next();
            },
            AddTextAsync,
            edit: async () =>
            {
                await viewModel.Signatures.ManageAsync();
                if (viewModel.Placement == null && viewModel.IsDocumentLoaded)
                    ShowSignSheet(); // with what was changed
            });
        var sheet = Panels.CreateSheet("Sign", sign);
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    private async Task AddTextAsync()
    {
        var panel = new AddTextPanel();
        var dialog = Panels.CreateDialog("Add Text", panel);
        panel.Finished += (_, text) => dialog.Close(text);
        dialog.Opened += (_, _) => panel.FocusText();
        var typed = await dialog.ShowAsync<string?>();
        if (typed != null && _connected is { } viewModel)
            await viewModel.PlaceTextAsync(typed);
    }

    // ── placing ─────────────────────────────────────────────────────────────

    private void ConnectPlacement(MainWindowViewModel viewModel)
    {
        EventHandler<(PlacementCorner? Corner, Point At)> started = (_, drag) =>
        {
            if (viewModel.Placement is { } placement && PagePointAt(drag.At) is { } p)
                placement.BeginDrag(p.Page, p.X, p.Y, drag.Corner);
        };
        EventHandler<Point> dragged = (_, at) =>
        {
            if (viewModel.Placement is { } placement && PagePointAt(at) is { } p)
                placement.PointerAt(p.Page, p.X, p.Y);
        };
        EventHandler ended = (_, _) => viewModel.Placement?.EndDrag();
        Frame.DragStarted += started;
        Frame.Dragged += dragged;
        Frame.DragEnded += ended;
        // Scrolling, zooming and turning the phone all move the page, and all end in a layout pass.
        Viewer.LayoutUpdated += OnLayoutWithPlacement;
        _disconnect.Add(() =>
        {
            Frame.DragStarted -= started;
            Frame.Dragged -= dragged;
            Frame.DragEnded -= ended;
            Viewer.LayoutUpdated -= OnLayoutWithPlacement;
            Watch(null);
        });
        ShowPlacement(viewModel);
    }

    private void Watch(PagePlacementViewModel? placement)
    {
        if (_placement != null)
            _placement.FrameChanged -= OnLayoutWithPlacement;
        _placement = placement;
        if (_placement != null)
            _placement.FrameChanged += OnLayoutWithPlacement;
    }

    /// <summary>Opens or closes the frame and its bar, to match the view model.</summary>
    private void ShowPlacement(MainWindowViewModel viewModel)
    {
        if (ReferenceEquals(_placement, viewModel.Placement))
            return;
        if (viewModel.Placement != null && FormBar.IsVisible)
            FinishFillingIn();
        Watch(viewModel.Placement);
        var open = _placement != null;
        if (open)
        {
            Viewer.ClearTextSelection();
            Bars.IsVisible = true;
        }
        Viewer.OnlyScrolls = open;
        UpdateHeldLeft(viewModel);
        PlacementBar.IsVisible = open;
        Frame.IsVisible = false; // until its place is known
        UpdateLayout();
        Arrange();
        UpdateLayout();
        if (_placement is { IsPlaced: false } placement)
            PutDownInView(placement);
        PlaceFrame();
    }

    /// <summary>On the signature line if one is on the screen, and otherwise in the middle of the screen.</summary>
    private void PutDownInView(PagePlacementViewModel placement)
    {
        if (placement.Request.IsSignature && SignatureLineInView(placement.Request.ItemName == "initials") is { } found)
        {
            var (page, line) = found;
            if (placement.Width > line.Width)
                placement.ScaleBy(line.Width / placement.Width);
            // The start of the line, as one signs, and a little below it, as the tails of letters are.
            placement.PutDownAt(page, line.Left + (placement.Width / 2), line.Bottom + (placement.Height * 0.4));
            return;
        }
        var middle = Viewer.Bounds.Center;
        if (PagePointAt(middle) is { } p)
            placement.PutDownAt(p.Page, p.X, p.Y);
        else
            placement.PutDown(); // the middle is between two pages: in the middle of the one being read
    }

    /// <summary>A form's own signature field, or a line for a signature, that nothing has been put on yet.</summary>
    private (int Page, PdfRectangle Line)? SignatureLineInView(bool initials)
    {
        if (_connected is not { PdfCoreDocument: { } document } viewModel)
            return null;
        for (var number = 1; number <= document.PageCount; number++)
        {
            var page = document.GetPage(number);
            if (OnScreen(number, page.EffectiveCropBox) is not { } whole || !whole.Intersects(new Rect(Viewer.Bounds.Size)))
                continue;
            try
            {
                var fields = initials || page.Rotation != 0 || !viewModel.HasFormFields ? [] : viewModel.FormFieldsForPage(number)
                    .Where(f => f.FieldType == PdfFieldType.Signature && !f.RawDictionary.ContainsKey("V"))
                    .Select(f => f.Rect?.Normalize()).OfType<PdfRectangle>()
                    .Select(box => box with { Top = box.Bottom });
                var signed = page.GetAnnotations().Where(PdfSignaturePictures.IsSignaturePicture).Select(a => a.Rect.Normalize()).ToList();
                foreach (var line in fields.Concat(SignatureLineFinder.Find(page, initials)))
                {
                    var room = line with { Top = line.Bottom + 20 };
                    if (OnScreen(number, room) is { } at && new Rect(Viewer.Bounds.Size).Contains(at)
                        && !signed.Any(room.IntersectsWith))
                        return (number, line);
                }
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // A page that cannot be read has no line to find; the middle of the screen will do.
            }
        }
        return null;
    }

    private Rect? OnScreen(int page, PdfRectangle rect) => Viewer.GetViewerPositionForPageRect(page, rect);

    /// <summary>The point of a page at <paramref name="at"/>, which is in this view's coordinates. Null between pages.</summary>
    private (int Page, double X, double Y)? PagePointAt(Point at) =>
        Viewer.TryGetPagePoint(at - Viewer.Bounds.Position, out var page, out var x, out var y) ? (page, x, y) : null;

    private void OnLayoutWithPlacement(object? sender, EventArgs e) => PlaceFrame();

    private void PlaceFrame()
    {
        if (_placement is not { IsPlaced: true } placement)
        {
            Frame.IsVisible = false;
            return;
        }
        // The whole page gives the scale and the origin, as in the main window: a small rectangle is enlarged.
        if (_connected?.PdfCoreDocument is not { } document || placement.PageNumber > document.PageCount
            || document.GetPage(placement.PageNumber) is not { } page
            || OnScreen(placement.PageNumber, page.EffectiveCropBox) is not { Width: > 0 } whole)
        {
            Frame.IsVisible = false;
            return;
        }
        var scale = whole.Width / PagePlacementViewModel.VisualSize(page).Width;
        Frame.Show(placement.Preview, placement.AccessibleName, new Rect(
            Viewer.Bounds.X + whole.X + (placement.X * scale), Viewer.Bounds.Y + whole.Y + (placement.Y * scale),
            placement.Width * scale, placement.Height * scale));
        Frame.IsVisible = true;
    }

    /// <summary>After the phone is turned, which shows another part of the page.</summary>
    private void BringPlacedIntoView()
    {
        if (_placement is { IsPlaced: true, ContentRect: { } at } placement)
            Viewer.RevealPageArea(PdfPageRect.FromContentPoints(placement.PageNumber, at));
    }

    private void OnPlacementDoneClicked(object? sender, RoutedEventArgs e) => _connected?.Placing.Finish();

    private void OnPlacementCancelClicked(object? sender, RoutedEventArgs e) => _connected?.Placing.Cancel();
}
