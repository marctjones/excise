using Excise.Objects.Primitives;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// A text box being typed on the page (#2455), bound by <c>Views/FreeTextEditorView.axaml</c>.
/// One instance exists from the moment a text box is dragged until the user clicks away or
/// presses Escape; nothing is written to the document before then. The view lays a caret over
/// exactly the rect the box was dragged to, in the font size the saved FreeText appearance uses,
/// so the text does not jump when it becomes an annotation.
/// </summary>
/// <remarks>
/// Like <see cref="StickyNotePopupViewModel"/> it holds no document reference: it carries the
/// text and where the box goes, and hands the text to the callback its owner supplied.
/// </remarks>
internal sealed class FreeTextEditorViewModel : ReactiveObject
{
    /// <summary>1-based page the box is on.</summary>
    public int PageNumber { get; }

    /// <summary>The box in PDF content points: the FreeText annotation's /Rect once committed.</summary>
    public PdfRectangle Rect { get; }

    /// <summary>The font size in points that the committed annotation's /DA and appearance use.</summary>
    public double FontSizePoints { get; }

    private double _boxWidthDips = 220;

    /// <summary>On-screen width, set by the window from the viewer's page-rect mapping.</summary>
    public double BoxWidthDips
    {
        get => _boxWidthDips;
        set => this.RaiseAndSetIfChanged(ref _boxWidthDips, value);
    }

    private double _boxHeightDips = 42;

    /// <summary>On-screen height, set with <see cref="BoxWidthDips"/>.</summary>
    public double BoxHeightDips
    {
        get => _boxHeightDips;
        set => this.RaiseAndSetIfChanged(ref _boxHeightDips, value);
    }

    private double _fontSizeDips = 12;

    /// <summary><see cref="FontSizePoints"/> at the current zoom.</summary>
    public double FontSizeDips
    {
        get => _fontSizeDips;
        set => this.RaiseAndSetIfChanged(ref _fontSizeDips, value);
    }

    private string _text = string.Empty;

    /// <summary>The text being typed, two-way bound to the editor.</summary>
    public string Text
    {
        get => _text;
        set => this.RaiseAndSetIfChanged(ref _text, value);
    }

    /// <summary>
    /// Ends editing: the owner writes a FreeText annotation, or discards the box when nothing
    /// was typed. Click-away and Escape both run it.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CommitCommand { get; }

    public FreeTextEditorViewModel(int pageNumber, PdfRectangle rect, double fontSizePoints, Func<string, Task> onCommit)
    {
        ArgumentNullException.ThrowIfNull(onCommit);
        PageNumber = pageNumber;
        Rect = rect;
        FontSizePoints = fontSizePoints;
        CommitCommand = ReactiveCommand.CreateFromTask(() => onCommit(Text));
    }
}
