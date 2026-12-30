using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Content;

/// <summary>
/// A page as the readers of its content see it: what the operators in it can name, and what the file says about
/// its text. <c>PdfPage</c> is one. Other libraries can't make their own, because some members are internal.
/// </summary>
public interface IPdfPageContent
{
    /// <summary>The file that the page belongs to.</summary>
    IPdfObjectSource Document { get; }

    /// <summary>The page's resource dictionary, its own or inherited (ISO 32000-2 §7.8.3).</summary>
    PdfDictionary? Resources { get; }

    /// <summary>The font with this name in the page's resources.</summary>
    PdfDictionary? GetFont(string fontName);

    /// <summary>The form or image with this name in the page's resources.</summary>
    PdfObject? GetXObject(string name);

    /// <summary>The page's decoded content. Throws when a part of it can't be decoded.</summary>
    byte[] GetContentStreamBytes();

    /// <summary>The page's decoded content without the parts that can't be decoded.</summary>
    internal byte[] GetReadableContentStreamBytes();

    /// <summary>The letters of the page, fields and notes included.</summary>
    internal IReadOnlyList<Letter> Letters { get; }

    /// <summary>The 1-based page number.</summary>
    internal int PageNumber { get; }

    internal PdfRectangle CropBox { get; }

    /// <summary>Another page of the same file; null when there is none with this number.</summary>
    internal IPdfPageContent? PageAt(int pageNumber);

    /// <summary>Whether content in the layer or layers that <paramref name="layer"/> names shows when the file is opened.</summary>
    internal bool IsLayerVisible(PdfObject? layer);

    /// <summary>The links that lead out of the file, with the place of each.</summary>
    internal IReadOnlyList<(PdfRectangle Rect, string Uri)> WebLinks();

    /// <summary>The outermost tagged tables with content on the page.</summary>
    internal IReadOnlyList<PdfStructElement> TaggedTables();

    /// <summary>The tagged list item that each marked-content sequence of the page belongs to.</summary>
    internal Dictionary<int, TaggedListItem> TaggedListItems();

    /// <summary>The tagged paragraph, heading, list item or cell that each marked-content sequence of the page belongs to.</summary>
    internal Dictionary<int, PdfDictionary> TaggedParagraphs();

    /// <summary>The reader of the text in the page's fields and notes, which adds to <paramref name="extractor"/>'s letters.</summary>
    internal IFormAnnotationLetters FormLettersFor(TextExtractor extractor);
}
