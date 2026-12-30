using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Primitives;

namespace Excise.Core.HiddenContent;

/// <summary>
/// Says whether a page draws text through a tiling pattern, a soft mask or a glyph of a Type 3 font (#2740).
/// <see cref="PageContentWalk"/> does not judge whether such text shows, so the report names the page. A pattern
/// that only draws lines, or a Type 3 letter drawn as a shape, is not such text.
/// </summary>
internal sealed class UncheckedTextFinder(
    PdfPage page, ContentStreamWalker.FontCache fonts, int maxDepth, CancellationToken cancellationToken)
{
    private readonly PdfDocument _document = page.Document;
    private readonly Dictionary<PdfStream, bool> _drawsText = new(ReferenceEqualityComparer.Instance);

    /// <summary>There is such text.</summary>
    public bool Found { get; private set; }

    /// <summary>Something that may draw such text could not be read.</summary>
    public bool CouldNotRead { get; private set; }

    /// <summary>The page paints with the colours and the mask that are set now.</summary>
    public void Painted(ContentStreamWalker walker, bool usesColors = true)
    {
        if (Found)
            return;
        if (usesColors)
        {
            CheckPattern(walker, walker.FillPatternName);
            CheckPattern(walker, walker.StrokePatternName);
        }
        if (walker.SoftMask is { } mask && _document.Resolve(mask.Mask) is PdfDictionary dictionary
            && dictionary.ResolveStream(_document, "G") is { } group)
            Found |= DrawsText(walker, group, 0);
    }

    /// <summary>The page shows a glyph of the current font.</summary>
    public void Shown(ContentStreamWalker walker, int charCode)
    {
        if (!Found && walker.TryGetType3CharProc(charCode, out var procedure))
            Found = DrawsText(walker, procedure, 0, walker.CurrentFont);
        Painted(walker);
    }

    private void CheckPattern(ContentStreamWalker walker, string? name)
    {
        if (name != null && walker.ResolveResource("Pattern", name) is { } entry && _document.Resolve(entry) is PdfStream pattern)
            Found |= DrawsText(walker, pattern, 0);
    }

    /// <summary>Whether <paramref name="stream"/>, or a form in it, shows any letters.</summary>
    /// <param name="font">The Type 3 font <paramref name="stream"/> is a glyph of, whose resources it draws with.</param>
    private bool DrawsText(ContentStreamWalker walker, PdfStream stream, int depth, PdfDictionary? font = null)
    {
        if (_drawsText.TryGetValue(stream, out var known))
            return known;
        _drawsText[stream] = false; // a form that draws itself adds nothing
        if (depth >= maxDepth || (stream.IsFiltered && !stream.TryEnsureDecoded()))
        {
            CouldNotRead = true;
            return false;
        }

        var inner = new ContentStreamWalker(stream.DecodedData, page, fonts);
        // Outermost first: a stream without resources of its own draws with those around it.
        foreach (var around in walker.ActiveResources.Reverse())
            inner.PushResources(around);
        if ((font ?? stream).ResolveDictionary(_document, "Resources") is { } own)
            inner.PushResources(own);
        var sink = new TextSink(new TextSearch(inner, _document));
        inner.Walk(ref sink, cancellationToken);
        return _drawsText[stream] = sink.Search.Found || sink.Search.Forms.Exists(form => DrawsText(walker, form, depth + 1));
    }

    private sealed class TextSearch(ContentStreamWalker walker, PdfDocument document)
    {
        public PdfDocument Document { get; } = document;
        public ContentStreamWalker Walker { get; } = walker;
        public bool Found { get; set; }
        public List<PdfStream> Forms { get; } = [];
    }

    private readonly struct TextSink(TextSearch search) : IContentStreamSink
    {
        public TextSearch Search { get; } = search;

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "Do" && operands is [.., PdfName xobject]
                && Search.Walker.ResolveXObject(xobject.Value) is PdfStream form && form.ResolveName(Search.Document, "Subtype") == "Form")
                Search.Forms.Add(form);
        }

        public void OnGlyph(in WalkedGlyph glyph) => Search.Found |= !string.IsNullOrWhiteSpace(glyph.Unicode);
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }
}
