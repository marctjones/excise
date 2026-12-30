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
}
