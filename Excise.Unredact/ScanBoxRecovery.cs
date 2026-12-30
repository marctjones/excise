using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// The words that a scan's searchable text still holds although they are blacked out in its picture. The box is
/// made of pixels, so no channel that reads what the page draws can see it.
/// </summary>
internal static class ScanBoxRecovery
{
    internal const string Carrier = "searchable text of a scan, under a dark box in its picture";

    public readonly record struct Hit(int PageNumber, string Text, PdfRectangle Area, PdfRectangle Box);

    /// <param name="document">The document.</param>
    /// <param name="scanPages">The 1-based numbers of the pages with a scan's searchable text. Only these are drawn.</param>
    /// <param name="drawPage">Draws a page.</param>
    /// <param name="onIncomplete">Told, once, which pages could not be read or drawn.</param>
    /// <param name="beforePage">Called with each page number, for progress and to stop by throwing.</param>
    /// <param name="cancellationToken">Stops the scan.</param>
    public static IEnumerable<Hit> Scan(
        PdfDocument document, IEnumerable<int> scanPages, Func<PdfPage, CancellationToken, ScanPicture> drawPage,
        Action<string> onIncomplete, Action<int> beforePage, CancellationToken cancellationToken)
    {
        var unreadable = new List<int>();
        foreach (var number in scanPages)
        {
            beforePage(number);
            IReadOnlyList<ScanBoxText> found;
            try
            {
                var page = document.GetPage(number);
                var words = page.GetWords().Select(word => new ScanWord(word.Text, word.BoundingBox, IsSideways(word))).ToList();
                found = ScanBoxFinder.Find(drawPage(page, cancellationToken), words, cancellationToken);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                unreadable.Add(number);
                continue;
            }
            foreach (var text in found)
                yield return new Hit(number, text.Text, text.Area, text.Box);
        }
        if (unreadable.Count > 0)
            onIncomplete(RecoveryIncomplete.Pages(unreadable, "could not be drawn in full"));
    }

    private static bool IsSideways(Excise.Content.Text.Word word) =>
        word.Letters.Count > 0 && Math.Abs(Math.Sin(word.Letters[0].BaselineAngle)) > Math.Sqrt(0.5);
}
