using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>What a page draws outside its visible part, one kind at a time.</summary>
internal sealed class OutsideContent
{
    public PdfRectangle? Area { get; private set; }
    public int Count { get; private set; }

    public void Add(PdfRectangle area)
    {
        Area = Area is { } sofar ? PlaceList.Union(sofar, area) : area;
        Count++;
    }

    /// <summary>§14.11.2: a trim or bleed box inside the media box says that the rest is cut off after printing.</summary>
    public static bool HasPrintersMargin(PdfPage page)
    {
        var sheet = page.MediaBox.Normalize();
        return Inside("TrimBox", page.TrimBox) || Inside("BleedBox", page.BleedBox);

        bool Inside(string key, PdfRectangle box) => page.Dictionary.ContainsKey(key)
            && box.Width * box.Height > 0 && box.Width * box.Height < sheet.Width * sheet.Height * 0.995;
    }
}
