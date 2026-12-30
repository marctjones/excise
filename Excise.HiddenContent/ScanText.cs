using System.Threading;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.HiddenContent;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Whether letters are the searchable text of a scan, whose visible form is ink in a picture: text that is invisible,
/// or that a picture was laid over. Text drawn on top of a picture is seen as text, and goes as text.
/// </summary>
internal sealed class ScanText(PdfPage page)
{
    private readonly Lazy<List<PdfRectangle>> _hidden = new(() => HiddenLetters(page));

    public bool Contains(IReadOnlyList<Letter> word) =>
        word.Any(l => l.IsInvisible) || word.Any(l => _hidden.Value.Exists(cell => IsSamePlace(cell, l.GlyphRectangle.Normalize())));

    /// <summary>Asked only when a page with pictures has a match in a visible text mode, because it reads the page again.</summary>
    private static List<PdfRectangle> HiddenLetters(PdfPage page) =>
        PageContentWalk.Run(page, [], new HiddenLayers(page.Document), new ContentStreamWalker.FontCache(), CancellationToken.None)
            .Glyphs.Where(g => g.State is not PageContentWalk.GlyphState.Visible).Select(g => g.Cell.Normalize()).ToList();

    private static bool IsSamePlace(PdfRectangle cell, PdfRectangle letter)
    {
        double x = (letter.Left + letter.Right) / 2, y = (letter.Bottom + letter.Top) / 2;
        return cell.Contains(x, y);
    }
}
