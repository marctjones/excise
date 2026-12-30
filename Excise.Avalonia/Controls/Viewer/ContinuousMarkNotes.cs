using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>A note laid out on its page, in the slot's DIPs.</summary>
/// <param name="Box">The box or gap it belongs to.</param>
/// <param name="Target">What the pointer finds: the box, or the tag below it.</param>
internal sealed record PlacedMarkNote(PageMarkNote Note, Rect Box, Rect Target, FormattedText Text);

/// <summary>The host's <see cref="PageMarkNote"/>s, on every page the continuous view shows.</summary>
internal sealed class ContinuousMarkNotes
{
    private const double TagPadding = 3;

    // In points, so that they grow with the page.
    private const double LargestText = 14;
    private const double SmallestText = 4;
    private const double TagText = 7;

    private static readonly Typeface Upright = new(FontFamily.Default);
    private static readonly Typeface Slanted = new(FontFamily.Default, FontStyle.Italic);

    private readonly ContinuousPageView _view;
    private Func<int, IReadOnlyList<PageMarkNote>>? _notes;
    private int _version;

    internal ContinuousMarkNotes(ContinuousPageView view) => _view = view;

    internal void Set(Func<int, IReadOnlyList<PageMarkNote>>? notes)
    {
        if (_notes == null && notes == null)
            return;
        _notes = notes;
        _version++;
        if (_view.Slots == null)
            return;
        foreach (var slot in _view.RealizedSlots())
            Sync(slot);
    }

    /// <summary>Build (or keep) one realized slot's notes at the current zoom.</summary>
    internal void Sync(PdfPageSlot slot)
    {
        if (slot.MarkNotesVersion == _version && slot.MarkNotesZoom.Equals(_view.ZoomLevel))
            return;
        slot.MarkNotesVersion = _version;
        slot.MarkNotesZoom = _view.ZoomLevel;
        slot.MarkNotes = On(slot);
    }

    /// <summary>The topmost note at a point of the page, in the slot's DIPs.</summary>
    internal PageMarkNote? At(int pageNumber, Point point) =>
        _notes != null && _view.Slots is { } slots && pageNumber >= 1 && pageNumber <= slots.Count
            ? slots[pageNumber - 1].MarkNotes.LastOrDefault(n => n.Target.Contains(point))?.Note
            : null;

    private IReadOnlyList<PlacedMarkNote> On(PdfPageSlot slot)
    {
        if (_notes == null || _view.Document is not { } document || _view.ZoomLevel <= 0 ||
            slot.PageNumber < 1 || slot.PageNumber > document.PageCount ||
            _notes(slot.PageNumber) is not { Count: > 0 } notes)
            return [];
        var page = _view.ShownPage(document, slot.PageNumber);
        var perPoint = PdfViewerControl.PointsToDip * _view.ZoomLevel;
        var width = page.VisualWidth * perPoint;
        return notes.Select(note => Place(note, _view.PageRectToSlot(page, note.Area), perPoint, width))
            // Tags last: they are drawn over the notes beside them, and are what a click is for.
            .OrderBy(placed => placed.Note.Kind == PageMarkNoteKind.Tag).ToList();
    }

    private static PlacedMarkNote Place(PageMarkNote note, Rect box, double perPoint, double pageWidth)
    {
        if (note.Kind == PageMarkNoteKind.Tag)
        {
            var label = Shape(note.Text, Upright, TagText * perPoint);
            var padding = TagPadding * perPoint / PdfViewerControl.PointsToDip;
            var size = new Size(label.Width + 2 * padding, label.Height);
            var left = Math.Max(0, Math.Min(box.Left, pageWidth - size.Width));
            return new PlacedMarkNote(note, box, new Rect(new Point(left, box.Bottom), size), label);
        }

        // The text fills its box and never leaves it: beside the box it would hide what the page says there.
        var room = new Size(Math.Max(1, box.Width - 2), Math.Max(1, box.Height));
        var typeface = note.Kind == PageMarkNoteKind.Trial ? Slanted : Upright;
        var fontSize = Math.Min(box.Height * 0.8, LargestText * perPoint);
        var text = Shape(note.Text, typeface, fontSize, room);
        while ((text.Height > room.Height || text.WidthIncludingTrailingWhitespace > room.Width) && fontSize * 0.9 >= SmallestText * perPoint)
            text = Shape(note.Text, typeface, fontSize *= 0.9, room);
        if (text.Height > room.Height)
            text.MaxTextHeight = room.Height;
        return new PlacedMarkNote(note, box, box, text);
    }

    private static FormattedText Shape(string text, Typeface typeface, double size, Size? room = null)
    {
        var shaped = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, Math.Max(1, size), Brushes.Black);
        if (room is { } within)
        {
            shaped.MaxTextWidth = within.Width;
            shaped.Trimming = TextTrimming.CharacterEllipsis;
        }
        return shaped;
    }
}

/// <summary>Draws one page's notes in one pass. The viewer's own pointer handling finds them, as it finds links.</summary>
internal sealed class MarkNoteLayer : Control
{
    /// <summary>The notes drawn; never null.</summary>
    public static readonly DirectProperty<MarkNoteLayer, IReadOnlyList<PlacedMarkNote>> NotesProperty =
        AvaloniaProperty.RegisterDirect<MarkNoteLayer, IReadOnlyList<PlacedMarkNote>>(
            nameof(Notes), o => o.Notes, (o, v) => o.Notes = v);

    /// <summary>The page as drawn, for colors that stand out from it. Its place is the slot's.</summary>
    public static readonly StyledProperty<WriteableBitmap?> PageProperty =
        AvaloniaProperty.Register<MarkNoteLayer, WriteableBitmap?>(nameof(Page));

    private static readonly IImmutableSolidColorBrush Amber = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xCC));
    private static readonly IPen GuessEdge = new ImmutablePen(
        new ImmutableSolidColorBrush(Color.FromRgb(0xB3, 0x6B, 0x00)), 1.5, new ImmutableDashStyle([3, 2], 0));

    private IReadOnlyList<PlacedMarkNote> _notes = [];

    static MarkNoteLayer()
    {
        IsHitTestVisibleProperty.OverrideDefaultValue<MarkNoteLayer>(false);
        AffectsRender<MarkNoteLayer>(NotesProperty, PageProperty);
    }

    public IReadOnlyList<PlacedMarkNote> Notes
    {
        get => _notes;
        set => SetAndRaise(NotesProperty, ref _notes, value ?? []);
    }

    public WriteableBitmap? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        foreach (var (note, box, target, text) in _notes)
        {
            if (note.Kind == PageMarkNoteKind.Outline)
            {
                context.DrawRectangle(null, new ImmutablePen(ColorsAt(box).Fill, 1.5), box.Inflate(1));
                continue;
            }
            if (note.Kind == PageMarkNoteKind.Read)
            {
                var colors = ColorsAt(box);
                // A little larger than the box, whose own edge would show around it.
                context.DrawRectangle(colors.Fill, colors.Edge, target.Inflate(1));
                text.SetForegroundBrush(colors.Text);
            }
            else
            {
                if (note.Kind == PageMarkNoteKind.Tag)
                    context.DrawRectangle(null, GuessEdge, box);
                context.DrawRectangle(Amber, GuessEdge, target);
            }
            context.DrawText(text, new Point(
                note.Kind == PageMarkNoteKind.Tag ? target.X + (target.Width - text.Width) / 2 : target.X + 1,
                target.Y + Math.Max(0, (target.Height - text.Height) / 2)));
        }
    }

    internal ReadTextColors ColorsAt(Rect box) => ReadTextColors.On(DataContext is PdfPageSlot slot
        ? ReadTextColors.Around(Page, new Rect(slot.TileDisplayX, slot.TileDisplayY, slot.TileDisplayWidth, slot.TileDisplayHeight), box)
        : Colors.White);
}
