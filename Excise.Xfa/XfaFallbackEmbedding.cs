using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// The fallback font (<see cref="XfaFallbackFont"/>) in one document, whose pages every fill lays out again
/// (#2629). The font file, often tens of megabytes, stays loaded while the document is open. Each layout has a
/// font object of its own, so that a saved subset names no character of an earlier value, and it is built once
/// all pages are drawn.
/// </summary>
/// <param name="beside">The pages are drawn for another document, which builds the font (<see cref="Take"/>).</param>
internal sealed class XfaFallbackEmbedding(PdfDocument document, bool beside = false)
{
    /// <param name="First">The first of its objects' numbers.</param>
    /// <param name="End">The number after the last.</param>
    private sealed record Embedded(PdfReference Resource, int First, int End, Action Finish);

    // Newest last. The one before may still be drawn: a page render can be under way.
    private readonly List<Embedded> _embedded = new();
    private (PdfTrueTypeFont Font, PdfReference Resource)? _current;
    private bool _registered;

    /// <summary>What was read from the font file. Kept only so that it is not read again.</summary>
    public object? Loaded { get; private set; }

    /// <summary>The font to draw a new layout with, and what its pages name it by; null when no font was found.</summary>
    public (PdfFont Font, PdfReference Resource)? Begin()
    {
        var font = XfaFallbackFont.ForDocument(10, out var loaded);
        Loaded = loaded;
        _current = font == null ? null : (font, document.AddIndirectObject(new PdfDictionary()));
        return _current;
    }

    /// <summary>All of the layout's text is drawn: build the font, and drop the one no page uses any more.</summary>
    public void Complete()
    {
        if (beside || _current is not var (font, resource))
            return;
        _current = null;
        int first = document.NextFreeObjectNumber;
        document.ReplaceIndirectObject(resource.ObjectNum, font.BuildFontDictionary(document, out var finish));
        _embedded.Add(new Embedded(resource, first, document.NextFreeObjectNumber, finish));
        if (_embedded.Count > 2)
            Remove(0);

        if (_registered)
            return;
        _registered = true;
        document.RegisterPreSaveAction(() => _embedded.LastOrDefault()?.Finish());
    }

    /// <summary>Build the font that the pages drawn beside this document use. They and its empty font object are here now.</summary>
    public void Take(XfaFallbackEmbedding other)
    {
        Loaded = other.Loaded ?? Loaded;
        _current = other._current;
        Complete();
    }

    /// <summary>The layout failed, and the pages are as they were.</summary>
    public void Abandon()
    {
        if (_current is var (_, resource))
        {
            document.RemoveObject(resource.ObjectNum);
            _current = null;
        }
        else
        {
            Remove(_embedded.Count - 1);
        }
    }

    private void Remove(int index)
    {
        var old = _embedded[index];
        _embedded.RemoveAt(index);
        document.RemoveObject(old.Resource.ObjectNum);
        for (int number = old.First; number < old.End; number++)
            document.RemoveObject(number);
    }
}
