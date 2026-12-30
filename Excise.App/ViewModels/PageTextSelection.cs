using System;
using System.Collections.Generic;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The text selected on the page: where it is, what it says, and how it is formatted. The viewer
/// supplies it; copying, markup, find and redaction read it.
/// </summary>
internal sealed class PageTextSelection : ViewModelBase
{
    private PdfPageRect? _pageArea;
    private string _text = string.Empty;

    /// <summary>
    /// The viewer's selection runs over more than one page (#2618), so it has text but no area:
    /// Copy works on it, and markup and redaction, which need one page's area, do not.
    /// </summary>
    private bool _spansPages;

    /// <summary>Where the selection is, in viewer coordinates; null when it is on no single page.</summary>
    public PdfPageRect? PageArea
    {
        get => _pageArea;
        set
        {
            this.RaiseAndSetIfChanged(ref _pageArea, value);
            // The line rectangles describe the area they arrived with (#2009); a new area
            // starts without them until the viewer supplies its own.
            LineRectangles = Array.Empty<PdfRectangle>();
            _spansPages = false;
            RaiseAvailability();
        }
    }

    /// <summary>
    /// The selection as one content-space rectangle per line run (#2009), set by the viewer after
    /// <see cref="PageArea"/>. Empty when the viewer gave none, in which case markup falls back to
    /// the area's single rectangle.
    /// </summary>
    public IReadOnlyList<PdfRectangle> LineRectangles { get; set; } = Array.Empty<PdfRectangle>();

    /// <summary>The selected text; empty when nothing is selected.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (value != _text) Format = null;
            this.RaiseAndSetIfChanged(ref _text, value);
            RaiseAvailability();
        }
    }

    /// <summary>Makes the formatted version of <see cref="Text"/> (#2621); null when it has none.</summary>
    public Func<FormattedSelection>? Format { get; private set; }

    /// <summary>Text is selected on one page, so it can be marked up, searched for or redacted.</summary>
    public bool HasText => PageArea is { Width: > 0, Height: > 0 } && !string.IsNullOrWhiteSpace(Text);

    /// <summary>Selected text that Copy can take: on one page, or across several (#2618).</summary>
    public bool IsCopyable => HasText || (_spansPages && !string.IsNullOrWhiteSpace(Text));

    /// <summary>The viewer finished a selection. The order matters: the area resets the lines, and the text the format.</summary>
    public void Set(
        PdfPageRect? pageArea, IReadOnlyList<PdfRectangle> lineRectangles, string? text, Func<FormattedSelection>? format)
    {
        PageArea = pageArea;
        LineRectangles = lineRectangles; // #2009: markup writes one quad per line
        _spansPages = pageArea is null; // #2618; empty text below still means no selection
        Text = string.IsNullOrEmpty(text) ? string.Empty : text;
        Format = format; // #2621
    }

    public void Clear()
    {
        PageArea = null;
        Text = string.Empty;
    }

    private void RaiseAvailability()
    {
        this.RaisePropertyChanged(nameof(HasText));
        this.RaisePropertyChanged(nameof(IsCopyable));
    }
}
