using Excise.Core.Primitives;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// A page as it looks, in shades of gray, for finding dark boxes that are part of a scan's picture. Core does not
/// draw pages, so the caller hands this over (<see cref="RecoveryScanOptions.DrawPage"/>).
/// </summary>
/// <param name="Gray">One byte a pixel, 0 for black, the top row first. The page's own <c>/Rotate</c> is not applied.</param>
/// <param name="Width">Pixels in a row.</param>
/// <param name="Height">Rows.</param>
/// <param name="PixelsPerUnit">Pixels to one unit of the page.</param>
/// <param name="Area">The part of the page that is drawn, in page space.</param>
internal sealed record ScanPicture(byte[] Gray, int Width, int Height, double PixelsPerUnit, PdfRectangle Area);
