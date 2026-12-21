using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// One piece of text found on the current page that is present in the
/// PDF content stream but visually hidden by an overlay. Bounds carry their
/// coordinate space so the viewer can convert them into its current overlay
/// coordinate system.
/// </summary>
public sealed record HiddenTextHighlight(
    string Text,
    PdfPageRect Bounds,
    string HiddenBy)
{
}
