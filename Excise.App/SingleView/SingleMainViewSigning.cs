using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.Annotations;
using Excise.App.Services;
using Excise.App.ViewModels;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.SingleView;

/// <summary>
/// The Sign panel, and putting what was chosen in it on the page with a finger (#2693). It is down from the
/// start: there is no pointer for it to follow.
/// </summary>
internal sealed class SingleMainViewSigning
{
    private readonly SingleMainView _view;

    internal SingleMainViewSigning(SingleMainView view) => _view = view;

    internal PagePlacementViewModel? Placement { get; private set; }

    // ── the panel ───────────────────────────────────────────────────────────

    internal void OnSignClicked(object? sender, RoutedEventArgs e) => ShowSignSheet();

    internal void ShowSignSheet()
    {
        if (_view.Connected is not { } viewModel)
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
                if (viewModel.Placing.Placement == null && viewModel.IsDocumentLoaded)
                    ShowSignSheet(); // with what was changed
            });
        var sheet = _view.Panels.CreateSheet(Strings.Sign, sign);
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    internal async Task AddTextAsync()
    {
        var panel = new AddTextPanel();
        var dialog = _view.Panels.CreateDialog(Strings.AddText, panel);
        panel.Finished += (_, text) => dialog.Close(text);
        dialog.Opened += (_, _) => panel.FocusText();
        var typed = await dialog.ShowAsync<string?>();
        if (typed != null && _view.Connected is { } viewModel)
            await viewModel.Comments.PlaceTextAsync(typed);
    }

    // ── placing ─────────────────────────────────────────────────────────────

    internal void ConnectPlacement(MainWindowViewModel viewModel)
    {
        EventHandler<(PlacementCorner? Corner, Point At)> started = (_, drag) =>
        {
            if (viewModel.Placing.Placement is { } placement && PagePointAt(drag.At) is { } p)
                placement.BeginDrag(p.Page, p.X, p.Y, drag.Corner);
        };
        EventHandler<Point> dragged = (_, at) =>
        {
            if (viewModel.Placing.Placement is { } placement && PagePointAt(at) is { } p)
                placement.PointerAt(p.Page, p.X, p.Y);
        };
        EventHandler ended = (_, _) => viewModel.Placing.Placement?.EndDrag();
        _view.Frame.DragStarted += started;
        _view.Frame.Dragged += dragged;
        _view.Frame.DragEnded += ended;
        // Scrolling, zooming and turning the phone all move the page, and all end in a layout pass.
        _view.Viewer.LayoutUpdated += OnLayoutWithPlacement;
        _view.Disconnect.Add(() =>
        {
            _view.Frame.DragStarted -= started;
            _view.Frame.Dragged -= dragged;
            _view.Frame.DragEnded -= ended;
            _view.Viewer.LayoutUpdated -= OnLayoutWithPlacement;
            Watch(null);
        });
        ShowPlacement(viewModel);
    }

    private void Watch(PagePlacementViewModel? placement)
    {
        if (Placement != null)
            Placement.FrameChanged -= OnLayoutWithPlacement;
        Placement = placement;
        if (Placement != null)
            Placement.FrameChanged += OnLayoutWithPlacement;
    }

    /// <summary>Opens or closes the frame and its bar, to match the view model.</summary>
    internal void ShowPlacement(MainWindowViewModel viewModel)
    {
        if (ReferenceEquals(Placement, viewModel.Placing.Placement))
            return;
        if (viewModel.Placing.Placement != null && _view.FormBar.IsVisible)
            _view.FinishFillingIn();
        Watch(viewModel.Placing.Placement);
        var open = Placement != null;
        if (open)
        {
            _view.Viewer.ClearTextSelection();
            _view.Bars.IsVisible = true;
        }
        _view.Viewer.OnlyScrolls = open;
        _view.UpdateHeldLeft(viewModel);
        _view.PlacementBar.IsVisible = open;
        _view.Frame.IsVisible = false; // until its place is known
        _view.UpdateLayout();
        _view.Arrange();
        _view.UpdateLayout();
        if (Placement is { IsPlaced: false } placement)
            PutDownInView(placement);
        PlaceFrame();
    }

    /// <summary>On the signature line if one is on the screen, and otherwise in the middle of the screen.</summary>
    internal void PutDownInView(PagePlacementViewModel placement)
    {
        if (placement.Request.IsSignature && SignatureLineInView(placement.Request.IsInitials) is { } found)
        {
            var (page, line) = found;
            if (placement.Width > line.Width)
                placement.ScaleBy(line.Width / placement.Width);
            // The start of the line, as one signs, and a little below it, as the tails of letters are.
            placement.PutDownAt(page, line.Left + (placement.Width / 2), line.Bottom + (placement.Height * 0.4));
            return;
        }
        var middle = _view.Viewer.Bounds.Center;
        if (PagePointAt(middle) is { } p)
            placement.PutDownAt(p.Page, p.X, p.Y);
        else
            placement.PutDown(); // the middle is between two pages: in the middle of the one being read
    }

    /// <summary>A form's own signature field, or a line for a signature, that nothing has been put on yet.</summary>
    internal (int Page, PdfRectangle Line)? SignatureLineInView(bool initials)
    {
        if (_view.Connected is not { PdfCoreDocument: { } document } viewModel)
            return null;
        for (var number = 1; number <= document.PageCount; number++)
        {
            var page = document.GetPage(number);
            if (OnScreen(number, page.EffectiveCropBox) is not { } whole || !whole.Intersects(new Rect(_view.Viewer.Bounds.Size)))
                continue;
            try
            {
                var fields = initials || page.Rotation != 0 || !viewModel.FormFields.HasFormFields ? [] : viewModel.FormFields.FormFieldsForPage(number)
                    .Where(f => f.FieldType == PdfFieldType.Signature && !f.RawDictionary.ContainsKey("V"))
                    .Select(f => f.Rect?.Normalize()).OfType<PdfRectangle>()
                    .Select(box => box with { Top = box.Bottom });
                var signed = page.GetAnnotations().Where(PdfSignaturePictures.IsSignaturePicture).Select(a => a.Rect.Normalize()).ToList();
                foreach (var line in fields.Concat(SignatureLineFinder.Find(page, initials)))
                {
                    var room = line with { Top = line.Bottom + 20 };
                    if (OnScreen(number, room) is { } at && new Rect(_view.Viewer.Bounds.Size).Contains(at)
                        && !signed.Any(room.IntersectsWith))
                        return (number, line);
                }
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                // A page that cannot be read has no line to find; the middle of the screen will do.
            }
        }
        return null;
    }

    internal Rect? OnScreen(int page, PdfRectangle rect) => _view.Viewer.GetViewerPositionForPageRect(page, rect);

    /// <summary>The point of a page at <paramref name="at"/>, which is in this view's coordinates. Null between pages.</summary>
    internal (int Page, double X, double Y)? PagePointAt(Point at) =>
        _view.Viewer.TryGetPagePoint(at - _view.Viewer.Bounds.Position, out var page, out var x, out var y) ? (page, x, y) : null;

    internal void OnLayoutWithPlacement(object? sender, EventArgs e) => PlaceFrame();

    internal void PlaceFrame()
    {
        if (Placement is not { IsPlaced: true } placement)
        {
            _view.Frame.IsVisible = false;
            return;
        }
        // The whole page gives the scale and the origin, as in the main window: a small rectangle is enlarged.
        if (_view.Connected?.PdfCoreDocument is not { } document || placement.PageNumber > document.PageCount
            || document.GetPage(placement.PageNumber) is not { } page
            || OnScreen(placement.PageNumber, page.EffectiveCropBox) is not { Width: > 0 } whole)
        {
            _view.Frame.IsVisible = false;
            return;
        }
        var scale = whole.Width / PagePlacementViewModel.VisualSize(page).Width;
        _view.Frame.Show(placement.Preview, placement.AccessibleName, new Rect(
            _view.Viewer.Bounds.X + whole.X + (placement.X * scale), _view.Viewer.Bounds.Y + whole.Y + (placement.Y * scale),
            placement.Width * scale, placement.Height * scale));
        _view.Frame.IsVisible = true;
    }

    /// <summary>After the phone is turned, which shows another part of the page.</summary>
    internal void BringPlacedIntoView()
    {
        if (Placement is { IsPlaced: true, ContentRect: { } at } placement)
            _view.Viewer.RevealPageArea(PdfPageRect.FromContentPoints(placement.PageNumber, at));
    }

    internal void OnPlacementDoneClicked(object? sender, RoutedEventArgs e) => _view.Connected?.Placing.Finish();

    internal void OnPlacementCancelClicked(object? sender, RoutedEventArgs e) => _view.Connected?.Placing.Cancel();
}
