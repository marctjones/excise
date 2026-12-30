using Excise.Content;
using Excise.Content.Layers;
using Excise.Content.Text;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>What the readers of a page's content and text ask of it.</summary>
public partial class PdfPage : IPdfPageContent
{
    IPdfObjectSource IPdfPageContent.Document => _document;

    byte[] IPdfPageContent.GetReadableContentStreamBytes()
    {
        TryGetContentStreamBytes(out var content, out _);
        return content;
    }

    IPdfPageContent? IPdfPageContent.PageAt(int pageNumber) =>
        pageNumber >= 1 && pageNumber <= _document.PageCount ? _document.GetPage(pageNumber) : null;

    bool IPdfPageContent.IsLayerVisible(PdfObject? layer) => OptionalContentVisibility.IsVisibleByDefault(_document, layer);

    IReadOnlyList<(PdfRectangle Rect, string Uri)> IPdfPageContent.WebLinks() =>
        GetLinks().Where(link => link is { Kind: PdfLinkKind.ExternalUri, Uri: not null }).Select(link => (link.Rect, link.Uri!)).ToList();

    IReadOnlyList<PdfStructElement> IPdfPageContent.TaggedTables() => PdfStructTreeParser.TablesOn(this);

    Dictionary<int, TaggedListItem> IPdfPageContent.TaggedListItems() => PdfStructTreeParser.ListItemsOn(this);

    Dictionary<int, PdfDictionary> IPdfPageContent.TaggedParagraphs() => PdfStructTreeParser.ParagraphsOn(this);

    IFormAnnotationLetters IPdfPageContent.FormLettersFor(TextExtractor extractor) => new FormAnnotationLetters(extractor, this);
}
