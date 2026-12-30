using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>What a <see cref="PageMarkNote"/> says about its place.</summary>
public enum PageMarkNoteKind
{
    /// <summary>The text was read from the file. It is drawn in its place, on a solid color that stands out from the page: green, or blue on a green page.</summary>
    Read,

    /// <summary>Something could fit here. The place stays as the page draws it, with a tag below it that can be clicked.</summary>
    Tag,

    /// <summary>A guess tried out in the place: slanted, in a dashed amber frame, never to be taken for text that was read.</summary>
    Trial,

    /// <summary>Only the edges of the place, which can't be told from the page around it, such as a white box. The text is not drawn.</summary>
    Outline,
}

/// <summary>Something a host shows at a box or gap of the page, such as what a redaction left readable.</summary>
/// <param name="Area">The box or gap.</param>
/// <param name="Text">The text in the place, or of the tag.</param>
/// <param name="ToolTip">Shown when the pointer rests on it.</param>
/// <param name="Key">The host's own, to know the note again in <see cref="PdfViewerControl.MarkNotePressed"/>.</param>
public sealed record PageMarkNote(
    PdfPageRect Area,
    PageMarkNoteKind Kind,
    string Text,
    string? ToolTip = null,
    object? Key = null);
