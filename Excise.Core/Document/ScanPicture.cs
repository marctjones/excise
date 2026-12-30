using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// A page as it looks, in shades of gray, for comparing a scan's picture with its searchable text. The libraries
/// that compare them do not draw pages, so the caller hands them a function that does.
/// </summary>
/// <param name="Gray">One byte a pixel, 0 for black, the top row first. The page's own <c>/Rotate</c> is not applied.</param>
/// <param name="Width">Pixels in a row.</param>
/// <param name="Height">Rows.</param>
/// <param name="PixelsPerUnit">Pixels to one unit of the page.</param>
/// <param name="Area">The part of the page that is drawn, in page space.</param>
internal sealed record ScanPicture(byte[] Gray, int Width, int Height, double PixelsPerUnit, PdfRectangle Area);

/// <summary>Draws a page without its comments and form fields, unturned.</summary>
internal delegate ScanPicture DrawPage(PdfPage page, CancellationToken cancellationToken);
